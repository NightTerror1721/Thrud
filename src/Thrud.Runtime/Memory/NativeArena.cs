using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Thrud.Runtime.Memory;

/// <summary>
/// Bloque de memoria no administrada de capacidad fija que reparte espacio avanzando un cursor.
/// No crece, así que los punteros son válidos hasta <see cref="Reset"/> o <see cref="Dispose"/>.
/// No es seguro para varios hilos.
/// </summary>
public sealed unsafe class NativeArena : IDisposable
{
    /// <summary>Alineación del bloque y máxima que se puede pedir: una línea de caché.</summary>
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

    /// <summary>Reserva <paramref name="count"/> elementos puestos a cero.</summary>
    /// <exception cref="InsufficientMemoryException">No queda espacio en la arena.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T* Allocate<T>(int count) where T : unmanaged
    {
        if (!TryAllocate(count, out T* result))
        {
            ThrowExhausted();
        }

        return result;
    }

    /// <summary>Como <see cref="Allocate{T}"/>, pero devuelve <c>false</c> si no hay espacio.</summary>
    public bool TryAllocate<T>(int count, out T* result) where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_start is null, this);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        // El tamaño es múltiplo de la alineación, así que su bit más bajo es una cota segura de ella.
        nuint size = (nuint)sizeof(T);
        nuint alignment = Math.Min(size & (~size + 1), MaxAlignment);
        nuint offset = (_used + alignment - 1) & ~(alignment - 1);

        // En 64 bits a propósito: en plataformas de 32 bits el producto podría desbordar.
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

    /// <summary>Libera todo de golpe. Los punteros entregados antes dejan de ser válidos.</summary>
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
        throw new InsufficientMemoryException("La arena no tiene espacio suficiente.");
}
