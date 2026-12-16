using System.Numerics;
using Thrud.Runtime.Memory;
using Xunit;

namespace Thrud.Tests.Memory;

public sealed unsafe class NativeArenaTests
{
    [Fact]
    public void AlignsEachAllocationForItsType()
    {
        using var arena = new NativeArena(256);
        arena.Allocate<byte>(1);
        Assert.Equal(0u, (nuint)arena.Allocate<double>(1) % 8);
        arena.Allocate<byte>(1);
        Assert.Equal(0u, (nuint)arena.Allocate<Vector4>(1) % 16);
    }

    [Fact]
    public void ReusedMemoryIsZeroed()
    {
        using var arena = new NativeArena(64);
        long* first = arena.Allocate<long>(8);
        new Span<long>(first, 8).Fill(-1);
        arena.Reset();

        long* second = arena.Allocate<long>(8);

        Assert.Equal((nint)first, (nint)second);
        Assert.True(new Span<long>(second, 8).IndexOfAnyExcept(0L) < 0);
    }

    [Fact]
    public void FailsWithoutConsumingSpaceWhenExhausted()
    {
        using var arena = new NativeArena(64);
        arena.Allocate<byte>(60);

        Assert.False(arena.TryAllocate(1, out long* _));
        Assert.Throws<InsufficientMemoryException>(() => { arena.Allocate<int>(int.MaxValue); });
        Assert.Equal(60, arena.Used);
        Assert.True(arena.TryAllocate(1, out int* _));
    }

    [Fact]
    public void RejectsUseAfterDispose()
    {
        var arena = new NativeArena(64);
        arena.Dispose();
        arena.Dispose();
        Assert.Throws<ObjectDisposedException>(() => { arena.Allocate<int>(1); });
    }

    [Fact]
    public void DoesNotAllocateOnTheManagedHeap()
    {
        using var arena = new NativeArena(1024);
        arena.Allocate<int>(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            arena.Reset();
            arena.Allocate<int>(64);
        }

        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }
}
