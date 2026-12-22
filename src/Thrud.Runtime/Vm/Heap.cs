using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

internal unsafe struct HeapState
{
    /// <summary>Units of 16 bytes up to 512, then four larger classes.</summary>
    public const int ClassCount = 37;

    /// <summary>Bytes taken from the limit. Whole pages are charged, so allocating a small object charges nothing.</summary>
    public long Used;
    public long Limit;
    public ObjectHeader* Pending;
    public bool IsDraining;
    public LargeBlock* Large;
    public HeapPage* FreePages;
    public HeapSegment* Segments;
    public fixed ulong Free[ClassCount];
    public fixed ulong Pages[ClassCount];
}

[StructLayout(LayoutKind.Sequential, Size = 64)]
internal unsafe struct HeapPage
{
    public HeapPage* Next;
    public int FreeBlocks;
}

[StructLayout(LayoutKind.Sequential, Size = 64)]
internal unsafe struct HeapSegment
{
    public HeapSegment* Next;
    public void* Memory;
}

[StructLayout(LayoutKind.Sequential, Size = 32)]
internal unsafe struct LargeBlock
{
    public LargeBlock* Previous;
    public LargeBlock* Next;
    public long Size;
}

/// <summary>
/// The unmanaged heap of an instance and its reference counting. Small blocks come from pages split into
/// blocks of one size; the rest, from the system. Everything is freed at once when the instance closes.
/// </summary>
internal static unsafe class Heap
{
    private const int PageSize = 16 * 1024;
    private const int PagesPerSegment = 8;
    private const int MaxSmall = 2048;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Retain(ulong reference)
    {
        if (reference != 0)
        {
            ((ObjectHeader*)reference)->Strong++;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Release(ExecState* s, ulong reference)
    {
        if (reference != 0 && --((ObjectHeader*)reference)->Strong == 0)
        {
            Destroy(s, (ObjectHeader*)reference);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WeakRetain(ulong reference)
    {
        if (reference != 0)
        {
            ((ObjectHeader*)reference)->Weak++;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WeakRelease(ExecState* s, ulong reference)
    {
        if (reference != 0 && --((ObjectHeader*)reference)->Weak == 0)
        {
            FreeObject(s, (ObjectHeader*)reference);
        }
    }

    /// <summary>Creates a zeroed object with one strong count, or returns null if there is no memory.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ObjectHeader* New(ExecState* s, TypeDescriptor* type)
    {
        ulong* free = &s->Heap.Free[type->SizeClass];
        var o = (ObjectHeader*)*free;
        if (o == null)
        {
            // There are no free blocks, which is always so for class 0.
            return Create(s, type, type->Size, 0);
        }

        *free = *(ulong*)o;
        o->Strong = 1;
        o->Weak = 1;
        o->Type = type->Id;
        o->Length = 0;
        ulong* p = (ulong*)(o + 1);
        for (int size = type->Size; size > 0; size -= 16)
        {
            p[0] = 0;
            p[1] = 0;
            p += 2;
        }

        return o;
    }

    /// <summary>Like <see cref="New"/>, for arrays and strings.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ObjectHeader* NewArray(ExecState* s, TypeDescriptor* type, int length) =>
        Create(s, type, (long)type->Size * length, length);

    /// <summary>
    /// Destroys an object whose strong count reached 0, and every object that only it kept alive. It works
    /// through a list threaded through the dead objects, so it uses neither recursion nor extra memory.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Destroy(ExecState* s, ObjectHeader* o)
    {
        TypeDescriptor* own = s->Types[o->Type];
        if (own->RefCount + own->WeakCount == 0 && own->Kind != TypeKind.Coroutine)
        {
            // Such as a string: nothing to release inside.
            Drop(s, o, own);
            return;
        }

        HeapState* heap = &s->Heap;
        AddPending(s, o);
        if (heap->IsDraining)
        {
            return;
        }

        heap->IsDraining = true;
        while (heap->Pending != null)
        {
            o = heap->Pending;
            heap->Pending = *(ObjectHeader**)(o + 1);
            TypeDescriptor* type = s->Types[o->Type];
            if (type->Kind == TypeKind.Coroutine)
            {
                Coroutines.Dispose(s, Coroutines.ContextOf(o));
                Scheduler.Dispose(s, Scheduler.StateOf(o));
            }
            else
            {
                ReleaseContents(s, o, type);
            }

            Drop(s, o, type);
        }

        heap->IsDraining = false;
    }

    /// <summary>Returns zeroed memory aligned to 16 bytes, or null.</summary>
    public static void* Allocate(ExecState* s, long size)
    {
        HeapState* heap = &s->Heap;
        if (size > MaxSmall)
        {
            return AllocateLarge(heap, size);
        }

        int sizeClass = ClassOf((int)size);
        ulong block = heap->Free[sizeClass];
        if (block == 0)
        {
            if (!AddPage(heap, sizeClass))
            {
                return null;
            }

            block = heap->Free[sizeClass];
        }

        heap->Free[sizeClass] = *(ulong*)block;
        ulong* p = (ulong*)block;
        ulong* end = (ulong*)(block + (uint)BlockSize(sizeClass));
        do
        {
            p[0] = 0;
            p[1] = 0;
            p += 2;
        }
        while (p < end);
        return (void*)block;
    }

    public static void Free(ExecState* s, void* block, long size)
    {
        HeapState* heap = &s->Heap;
        if (size > MaxSmall)
        {
            FreeLarge(heap, (LargeBlock*)block - 1);
            return;
        }

        int sizeClass = ClassOf((int)size);
        *(ulong*)block = heap->Free[sizeClass];
        heap->Free[sizeClass] = (ulong)block;
    }

    /// <summary>Takes memory that lives outside the heap from its limit.</summary>
    public static bool TryCharge(HeapState* heap, long bytes)
    {
        if (bytes > heap->Limit - heap->Used)
        {
            ReclaimPages(heap);
            if (bytes > heap->Limit - heap->Used)
            {
                return false;
            }
        }

        heap->Used += bytes;
        return true;
    }

    public static void FreeAll(HeapState* heap)
    {
        while (heap->Large != null)
        {
            FreeLarge(heap, heap->Large);
        }

        while (heap->Segments != null)
        {
            HeapSegment* segment = heap->Segments;
            heap->Segments = segment->Next;
            NativeMemory.AlignedFree(segment->Memory);
        }
    }

    /// <summary>Number of objects alive, to detect leaks. Walks the whole heap, so it is only for diagnostics.</summary>
    public static int CountBlocks(HeapState* heap)
    {
        int count = 0;
        for (LargeBlock* block = heap->Large; block != null; block = block->Next)
        {
            count++;
        }

        for (int i = 0; i < HeapState.ClassCount; i++)
        {
            for (var page = (HeapPage*)heap->Pages[i]; page != null; page = page->Next)
            {
                count += BlocksPerPage(i);
            }

            for (ulong block = heap->Free[i]; block != 0; block = *(ulong*)block)
            {
                count--;
            }
        }

        return count;
    }

    private static ObjectHeader* Create(ExecState* s, TypeDescriptor* type, long size, int length)
    {
        var o = (ObjectHeader*)Allocate(s, sizeof(ObjectHeader) + size);
        if (o != null)
        {
            o->Strong = 1;
            o->Weak = 1;
            o->Type = type->Id;
            o->Length = length;
        }

        return o;
    }

    /// <summary>Takes from a dead object the weak count that all the strong ones had together.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Drop(ExecState* s, ObjectHeader* o, TypeDescriptor* type)
    {
        if (--o->Weak != 0)
        {
            return;
        }

        if (type->SizeClass != 0)
        {
            ulong* free = &s->Heap.Free[type->SizeClass];
            *(ulong*)o = *free;
            *free = (ulong)o;
            return;
        }

        FreeObject(s, o);
    }

    private static void FreeObject(ExecState* s, ObjectHeader* o)
    {
        TypeDescriptor* type = s->Types[o->Type];
        long size = type->Kind is TypeKind.Array or TypeKind.String ? (long)type->Size * o->Length : type->Size;
        Free(s, o, sizeof(ObjectHeader) + size);
    }

    private static void AddPending(ExecState* s, ObjectHeader* o)
    {
        while (true)
        {
            TypeDescriptor* type = s->Types[o->Type];
            if (type->RefCount + type->WeakCount == 0 && type->Kind != TypeKind.Coroutine)
            {
                Drop(s, o, type);
                return;
            }

            // The link overwrites the first 8 bytes of the data, so a reference there is released now.
            ulong* link = (ulong*)(o + 1);
            ulong first = 0;
            if (type->Kind != TypeKind.Array || o->Length > 0)
            {
                if (type->RefAtZero)
                {
                    first = *link;
                }
                else if (type->WeakAtZero)
                {
                    WeakRelease(s, *link);
                }
            }

            *link = (ulong)s->Heap.Pending;
            s->Heap.Pending = o;
            if (first == 0 || --((ObjectHeader*)first)->Strong != 0)
            {
                return;
            }

            o = (ObjectHeader*)first;
        }
    }

    private static void ReleaseContents(ExecState* s, ObjectHeader* o, TypeDescriptor* type)
    {
        byte* data = (byte*)(o + 1);
        if (type->Kind != TypeKind.Array && type->WeakCount == 0)
        {
            // The loop below for the usual objects.
            int* end = type->Refs + type->RefCount;
            for (int* offset = type->Refs + (type->RefAtZero ? 1 : 0); offset < end; offset++)
            {
                var child = *(ObjectHeader**)(data + *offset);
                if (child != null && --child->Strong == 0)
                {
                    AddPending(s, child);
                }
            }

            return;
        }

        int count = type->Kind == TypeKind.Array ? o->Length : 1;
        for (int e = 0; e < count; e++, data += type->Size)
        {
            for (int i = e == 0 && type->RefAtZero ? 1 : 0; i < type->RefCount; i++)
            {
                ulong child = *(ulong*)(data + type->Refs[i]);
                if (child != 0 && --((ObjectHeader*)child)->Strong == 0)
                {
                    AddPending(s, (ObjectHeader*)child);
                }
            }

            for (int i = e == 0 && type->WeakAtZero ? 1 : 0; i < type->WeakCount; i++)
            {
                WeakRelease(s, *(ulong*)(data + type->WeakRefs[i]));
            }
        }
    }

    /// <summary>For <see cref="TypeDescriptor.SizeClass"/>.</summary>
    internal static byte SizeClassOf(TypeDescriptor* type) =>
        type->Kind is TypeKind.Class or TypeKind.Boxed or TypeKind.Coroutine && type->Size <= MaxSmall - sizeof(ObjectHeader)
            ? (byte)ClassOf(sizeof(ObjectHeader) + type->Size)
            : (byte)0;

    private static int ClassOf(int size) => size switch
    {
        <= 32 => 2,
        <= 512 => (size + 15) >> 4,
        <= 768 => 33,
        <= 1024 => 34,
        <= 1536 => 35,
        _ => 36,
    };

    private static int BlockSize(int sizeClass) => sizeClass switch
    {
        <= 32 => sizeClass << 4,
        33 => 768,
        34 => 1024,
        35 => 1536,
        _ => 2048,
    };

    private static int BlocksPerPage(int sizeClass) => (PageSize - sizeof(HeapPage)) / BlockSize(sizeClass);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool AddPage(HeapState* heap, int sizeClass)
    {
        if (!TryCharge(heap, PageSize))
        {
            return false;
        }

        if (heap->Free[sizeClass] != 0)
        {
            // Charging reclaimed pages, and one of this class had free blocks left.
            heap->Used -= PageSize;
            return true;
        }

        if (heap->FreePages == null && !AddSegment(heap))
        {
            heap->Used -= PageSize;
            return false;
        }

        HeapPage* page = heap->FreePages;
        heap->FreePages = page->Next;
        page->Next = (HeapPage*)heap->Pages[sizeClass];
        heap->Pages[sizeClass] = (ulong)page;

        int size = BlockSize(sizeClass);
        ulong first = (ulong)(page + 1);
        ulong next = 0;
        for (int i = BlocksPerPage(sizeClass) - 1; i >= 0; i--)
        {
            ulong block = first + (ulong)((long)i * size);
            *(ulong*)block = next;
            next = block;
        }

        heap->Free[sizeClass] = next;
        return true;
    }

    private static bool AddSegment(HeapState* heap)
    {
        // The header goes after the pages, which must be aligned so that a block can find its own.
        byte* memory = (byte*)TrySystemAllocate((PagesPerSegment * PageSize) + sizeof(HeapSegment), PageSize);
        if (memory == null)
        {
            return false;
        }

        for (int i = PagesPerSegment - 1; i >= 0; i--)
        {
            var page = (HeapPage*)(memory + (i * PageSize));
            page->Next = heap->FreePages;
            heap->FreePages = page;
        }

        var segment = (HeapSegment*)(memory + (PagesPerSegment * PageSize));
        segment->Next = heap->Segments;
        segment->Memory = memory;
        heap->Segments = segment;
        return true;
    }

    private static void* AllocateLarge(HeapState* heap, long size)
    {
        long total = size + sizeof(LargeBlock);
        if (!TryCharge(heap, total))
        {
            return null;
        }

        var block = (LargeBlock*)TrySystemAllocate(total, 16);
        if (block == null)
        {
            heap->Used -= total;
            return null;
        }

        NativeMemory.Clear(block, (nuint)total);
        block->Size = total;
        block->Next = heap->Large;
        if (heap->Large != null)
        {
            heap->Large->Previous = block;
        }

        heap->Large = block;
        return block + 1;
    }

    private static void FreeLarge(HeapState* heap, LargeBlock* block)
    {
        heap->Used -= block->Size;
        if (block->Next != null)
        {
            block->Next->Previous = block->Previous;
        }

        if (block->Previous != null)
        {
            block->Previous->Next = block->Next;
        }
        else
        {
            heap->Large = block->Next;
        }

        NativeMemory.AlignedFree(block);
    }

    private static void* TrySystemAllocate(long size, int alignment)
    {
        try
        {
            return NativeMemory.AlignedAlloc((nuint)size, (nuint)alignment);
        }
        catch (OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// Takes completely free pages back from their size class. Without this, a script could fill its limit
    /// with one size, free it all and be unable to allocate another size.
    /// </summary>
    private static void ReclaimPages(HeapState* heap)
    {
        for (int i = 0; i < HeapState.ClassCount; i++)
        {
            if (heap->Pages[i] == 0)
            {
                continue;
            }

            int blocks = BlocksPerPage(i);
            for (var page = (HeapPage*)heap->Pages[i]; page != null; page = page->Next)
            {
                page->FreeBlocks = 0;
            }

            for (ulong block = heap->Free[i]; block != 0; block = *(ulong*)block)
            {
                PageOf(block)->FreeBlocks++;
            }

            ulong* link = &heap->Free[i];
            while (*link != 0)
            {
                if (PageOf(*link)->FreeBlocks == blocks)
                {
                    *link = *(ulong*)*link;
                }
                else
                {
                    link = (ulong*)*link;
                }
            }

            var previous = (HeapPage**)&heap->Pages[i];
            while (*previous != null)
            {
                HeapPage* page = *previous;
                if (page->FreeBlocks == blocks)
                {
                    *previous = page->Next;
                    page->Next = heap->FreePages;
                    heap->FreePages = page;
                    heap->Used -= PageSize;
                }
                else
                {
                    previous = &page->Next;
                }
            }
        }
    }

    private static HeapPage* PageOf(ulong block) => (HeapPage*)(block & ~(ulong)(PageSize - 1));
}
