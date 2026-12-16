using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>The parts of calls and returns that are not worth having inside the interpreter's loop.</summary>
internal static unsafe class Frames
{
    private const int FirstChunkBytes = 1024;
    private const int MaxChunkBytes = 64 * 1024;
    private const int FirstCallRecords = 8;

    /// <summary>Zeroes the owned registers and the memory area.</summary>
    public static void Prepare(ulong* frame, RuntimeFunction* f)
    {
        ulong* p = frame + f->FirstOwned;
        for (int i = f->Cleanup; i > 0; i--)
        {
            *p++ = 0;
        }
    }

    /// <summary>Releases everything that the frame owns.</summary>
    public static void Release(ExecState* s, ulong* frame, RuntimeFunction* f)
    {
        ulong* p = frame + f->FirstOwned;
        for (int i = f->StrongCount; i > 0; i--)
        {
            Heap.Release(s, *p++);
        }

        for (int i = f->WeakCount; i > 0; i--)
        {
            Heap.WeakRelease(s, *p++);
        }

        byte* memory = (byte*)(frame + f->FirstMemory);
        for (int i = 0; i < f->MemoryRefCount; i++)
        {
            Heap.Release(s, *(ulong*)(memory + f->MemoryRefs[i]));
        }

        for (int i = 0; i < f->MemoryWeakCount; i++)
        {
            Heap.WeakRelease(s, *(ulong*)(memory + f->MemoryWeakRefs[i]));
        }
    }

    /// <summary>
    /// Pushes a call that did not fit. The main stacks have a fixed size, so there it is a stack overflow; a
    /// coroutine gets more space. <c>s-&gt;CallTop</c> must be up to date.
    /// </summary>
    /// <param name="window">Where the frame would go.</param>
    /// <param name="arguments">Where the arguments are: in the window, except when the host calls.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status PushSlow(
        ExecState* s, RuntimeFunction* f, ulong* window, ulong* arguments, nuint returnIp, ulong* callerBase, ulong environment)
    {
        StackContext* context = s->Context;
        if (context == &s->Main)
        {
            return Status.StackOverflow;
        }

        if (s->CallTop + 1 >= s->CallEnd)
        {
            Status status = GrowCallStack(s, context);
            if (status != Status.Ok)
            {
                return status;
            }
        }

        if (window + f->FrameSize > s->StackEnd)
        {
            if (!NextChunk(s, context, f->FrameSize))
            {
                return Status.OutOfMemory;
            }

            ulong* start = StackChunk.Registers(context->Chunk);
            window = start;
            returnIp |= ReturnTag.Chunk;
        }

        new Span<ulong>(arguments, f->ParameterCount).CopyTo(new Span<ulong>(window, f->ParameterCount));

        CallRecord* record = ++s->CallTop;
        record->ReturnIp = returnIp;
        record->Function = f;
        record->CallerBase = callerBase;
        record->Environment = environment;
        s->Base = window;
        return Status.Ok;
    }

    /// <summary>Leaves the current chunk, keeping it for the next call that needs it.</summary>
    public static void PopChunk(ExecState* s)
    {
        StackContext* context = s->Context;
        StackChunk* chunk = context->Chunk;
        if (chunk->Next != null)
        {
            FreeChunk(s, chunk->Next);
            chunk->Next = null;
        }

        context->Chunk = chunk->Previous;
        context->StackEnd = s->StackEnd = End(context->Chunk);
    }

    /// <summary>Gives a new coroutine its first chunk and its call stack.</summary>
    public static bool TryCreateStacks(ExecState* s, StackContext* context, int registers)
    {
        StackChunk* chunk = NewChunk(s, FirstChunkBytes, registers);
        if (chunk == null)
        {
            return false;
        }

        context->Chunk = chunk;
        context->StackEnd = End(chunk);
        int records = Math.Min(FirstCallRecords, s->MaxCallDepth + 1);
        context->CallStart = (CallRecord*)Heap.Allocate(s, records * sizeof(CallRecord));
        if (context->CallStart == null)
        {
            FreeChunk(s, chunk);
            context->Chunk = null;
            return false;
        }

        context->CallEnd = context->CallStart + records;
        context->CallTop = context->CallStart;
        return true;
    }

    public static void FreeStacks(ExecState* s, StackContext* context)
    {
        StackChunk* chunk = context->Chunk;
        if (chunk == null)
        {
            return;
        }

        if (chunk->Next != null)
        {
            FreeChunk(s, chunk->Next);
        }

        while (chunk != null)
        {
            StackChunk* previous = chunk->Previous;
            FreeChunk(s, chunk);
            chunk = previous;
        }

        Heap.Free(s, context->CallStart, (context->CallEnd - context->CallStart) * sizeof(CallRecord));
        context->Chunk = null;
        context->CallStart = null;
    }

    public static ulong* End(StackChunk* chunk) => StackChunk.Registers(chunk) + chunk->Capacity;

    private static Status GrowCallStack(ExecState* s, StackContext* context)
    {
        long used = s->CallEnd - context->CallStart;
        long records = Math.Min(used * 2, s->MaxCallDepth + 1);
        if (records <= used)
        {
            return Status.StackOverflow;
        }

        var start = (CallRecord*)Heap.Allocate(s, records * sizeof(CallRecord));
        if (start == null)
        {
            return Status.OutOfMemory;
        }

        NativeMemory.Copy(context->CallStart, start, (nuint)(used * sizeof(CallRecord)));
        Heap.Free(s, context->CallStart, used * sizeof(CallRecord));
        s->CallTop = start + (s->CallTop - context->CallStart);
        context->CallStart = start;
        context->CallEnd = s->CallEnd = start + records;
        return Status.Ok;
    }

    private static bool NextChunk(ExecState* s, StackContext* context, int registers)
    {
        StackChunk* current = context->Chunk;
        StackChunk* next = current->Next;
        if (next != null && next->Capacity < registers)
        {
            FreeChunk(s, next);
            current->Next = next = null;
        }

        if (next == null)
        {
            long bytes = Math.Min((long)Size(current) * 2, MaxChunkBytes);
            next = NewChunk(s, bytes, registers);
            if (next == null)
            {
                return false;
            }

            next->Previous = current;
            current->Next = next;
        }

        context->Chunk = next;
        context->StackEnd = s->StackEnd = End(next);
        return true;
    }

    private static StackChunk* NewChunk(ExecState* s, long bytes, int registers)
    {
        bytes = Math.Max(bytes, sizeof(StackChunk) + ((long)registers * sizeof(ulong)));
        var chunk = (StackChunk*)Heap.Allocate(s, bytes);
        if (chunk != null)
        {
            chunk->Capacity = (int)((bytes - sizeof(StackChunk)) / sizeof(ulong));
        }

        return chunk;
    }

    private static void FreeChunk(ExecState* s, StackChunk* chunk) => Heap.Free(s, chunk, Size(chunk));

    private static int Size(StackChunk* chunk) => sizeof(StackChunk) + (chunk->Capacity * sizeof(ulong));
}
