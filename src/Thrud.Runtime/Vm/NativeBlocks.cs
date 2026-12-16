using System.Runtime.InteropServices;

namespace Thrud.Runtime;

/// <summary>Zeroed unmanaged memory for what lives as long as its instance: descriptors, tables and code copies.</summary>
internal sealed unsafe class NativeBlocks
{
    private const int BlockSize = 16 * 1024;

    private readonly List<nint> _blocks = [];
    private byte* _next;
    private long _left;

    public T* Allocate<T>(int count) where T : unmanaged => (T*)AllocateBytes((long)count * sizeof(T));

    public T** AllocatePointers<T>(int count) where T : unmanaged => (T**)AllocateBytes((long)count * sizeof(void*));

    public void* AllocateBytes(long size)
    {
        size = (size + 15) & ~15;
        if (size > BlockSize / 4)
        {
            return NewBlock(size);
        }

        if (size > _left)
        {
            _next = NewBlock(BlockSize);
            _left = BlockSize;
        }

        byte* result = _next;
        _next += size;
        _left -= size;
        return result;
    }

    public void Free()
    {
        foreach (nint block in _blocks)
        {
            NativeMemory.AlignedFree((void*)block);
        }

        _blocks.Clear();
        _left = 0;
    }

    private byte* NewBlock(long size)
    {
        byte* block = (byte*)NativeMemory.AlignedAlloc((nuint)size, 64);
        _blocks.Add((nint)block);
        NativeMemory.Clear(block, (nuint)size);
        return block;
    }
}
