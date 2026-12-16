using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Thrud.Runtime.Memory;

/// <summary>
/// A fixed-capacity block of unmanaged memory that hands out space by advancing a cursor.
/// It never grows, so pointers stay valid until <see cref="Reset"/> or <see cref="Dispose"/>.
/// Not thread-safe.
/// </summary>
public sealed unsafe class NativeArena : IDisposable
{
    /// <summary>Alignment of the block and the largest one supported: a cache line.</summary>
    public const int MaxAlignment = 64;

    private byte* _start;
    private readonly nuint _capacity;
    private nuint _used;

    public NativeArena(int capacityInBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacityInBytes);
        _capacity = (nuint)capacityInBytes;
        _start = (byte*)NativeMemory.AlignedAlloc(_capacity, MaxAlignment);
    }

    ~NativeArena() => Free();

    public int Capacity => (int)_capacity;

    public int Used => (int)_used;

    /// <summary>Allocates <paramref name="count"/> zeroed elements.</summary>
    /// <exception cref="InsufficientMemoryException">The arena has no space left.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T* Allocate<T>(int count) where T : unmanaged
    {
        if (!TryAllocate(count, out T* result))
        {
            ThrowExhausted();
        }

        return result;
    }

    /// <summary>Like <see cref="Allocate{T}"/>, but returns <c>false</c> when there is no space.</summary>
    public bool TryAllocate<T>(int count, out T* result) where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_start is null, this);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        // The size is a multiple of the alignment, so its lowest set bit is a safe upper bound for it.
        nuint size = (nuint)sizeof(T);
        nuint alignment = Math.Min(size & (~size + 1), MaxAlignment);
        nuint offset = (_used + alignment - 1) & ~(alignment - 1);

        // Deliberately 64-bit: the product could overflow on 32-bit platforms.
        ulong bytes = (ulong)(uint)count * size;
        if (offset > _capacity || bytes > _capacity - offset)
        {
            result = null;
            return false;
        }

        result = (T*)(_start + offset);
        NativeMemory.Clear(result, (nuint)bytes);
        _used = offset + (nuint)bytes;
        return true;
    }

    /// <summary>Frees everything at once. Pointers handed out before are no longer valid.</summary>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_start is null, this);
        _used = 0;
    }

    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    private void Free()
    {
        NativeMemory.AlignedFree(_start);
        _start = null;
        _used = 0;
    }

    [DoesNotReturn]
    private static void ThrowExhausted() =>
        throw new InsufficientMemoryException("The arena does not have enough space.");
}
