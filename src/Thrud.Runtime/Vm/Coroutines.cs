using System.Runtime.CompilerServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>Creation of coroutines and switching between their stacks.</summary>
internal static unsafe class Coroutines
{
    /// <summary>The <see cref="StackContext.HostDepth"/> of one being cancelled: no real one, so it cannot suspend again.</summary>
    private const int CancelledDepth = -1;

    /// <param name="f">Function to run.</param>
    /// <param name="arguments">Its <paramref name="count"/> arguments.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status Create(
        ExecState* s, RuntimeFunction* f, ulong environment, ulong* arguments, int count, ObjectHeader** result)
    {
        *result = null;
        if (f == null || f->Host != null || count != f->ParameterCount)
        {
            return Status.InvalidCoroutine;
        }

        s->Budget -= Interpreter.CallCost + (f->FrameSize >> Interpreter.FrameCostShift);
        ObjectHeader* o = Heap.New(s, s->Types[(int)StandardType.Coroutine]);
        if (o == null)
        {
            return Status.OutOfMemory;
        }

        // The references that the coroutine keeps alive go before its first frame: its parameters are
        // borrowed, and their registers can be overwritten.
        StackContext* context = ContextOf(o);
        int retained = count + 1;
        if (!Frames.TryCreateStacks(s, context, retained + f->FrameSize))
        {
            Heap.Release(s, (ulong)o);
            return Status.OutOfMemory;
        }

        ulong* registers = StackChunk.Registers(context->Chunk);
        ulong* frame = registers + retained;
        context->Retained = registers;
        context->RetainedCount = retained;
        registers[0] = environment;
        Heap.Retain(environment);
        for (int i = 0; i < count; i++)
        {
            frame[i] = arguments[i];
            registers[i + 1] = f->Parameters[i] is RegisterKind.Ref or RegisterKind.Weak ? arguments[i] : 0;
            if (f->Parameters[i] == RegisterKind.Weak)
            {
                Heap.WeakRetain(registers[i + 1]);
            }
            else
            {
                Heap.Retain(registers[i + 1]);
            }
        }

        Frames.Prepare(frame, f);
        CallRecord* record = ++context->CallTop;
        record->ReturnIp = ReturnTag.Coroutine;
        record->Function = f;
        record->CallerBase = null;
        record->Environment = environment;
        context->Base = frame;
        context->Ip = f->Code;
        *result = o;
        return Status.Ok;
    }

    /// <summary>Switches to the coroutine in B of the <see cref="OpCode.CoResume"/> at <c>s-&gt;Ip</c>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status Resume(ExecState* s)
    {
        Instruction ins = *s->Ip;
        var o = (ObjectHeader*)s->Base[ins.B];
        if (o == null || s->Types[o->Type]->Kind != TypeKind.Coroutine)
        {
            return Status.InvalidCoroutine;
        }

        StackContext* context = ContextOf(o);
        if (context->State != CoroutineState.Suspended)
        {
            return Status.InvalidCoroutine;
        }

        WaitState* wait = Scheduler.StateOf(o);
        if (wait->IsScheduled)
        {
            // What it waits for resumes it, and nobody else.
            if (!wait->CanResume)
            {
                return Status.InvalidCoroutine;
            }

            wait->CanResume = false;
        }

        if (context->Started)
        {
            // The values arrive at the registers of the Yield that suspended it. The first time there is
            // no such instruction, and the values are ignored.
            int target = context->Ip->A;
            if (target + ins.C > context->CallTop->Function->FrameSize)
            {
                return Status.InvalidCoroutine;
            }

            new Span<ulong>(s->Base + ins.A, ins.C).CopyTo(new Span<ulong>(context->Base + target, ins.C));
            context->Ip++;
        }

        o->Strong++;
        context->Started = true;
        context->State = CoroutineState.Active;
        context->HostDepth = s->HostDepth;
        context->Resumer = s->Context;
        SaveCurrent(s);
        SwitchTo(s, context);
        return Status.Ok;
    }

    /// <summary>Suspends the current coroutine at the <see cref="OpCode.Yield"/> at <c>s-&gt;Ip</c>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status Yield(ExecState* s)
    {
        StackContext* context = s->Context;
        Instruction ins = *s->Ip;
        if (context == &s->Main || context->HostDepth != s->HostDepth || !CanSuspend(s)
            || (ins.B > 0 && Scheduler.StateOf(context)->IsScheduled)
            || !TryDeliver(context->Resumer, 0, s->Base + ins.A, ins.B))
        {
            Scheduler.Forget(s);

            // Not in a coroutine, or the game's own frames or those of a normal function are in between. The references
            // came counted, for a resumer that will not get them.
            for (int i = 0; i < 16; i++)
            {
                if ((ins.C >> i & 1) != 0)
                {
                    Heap.Release(s, s->Base[ins.A + i]);
                }
            }

            return Status.InvalidCoroutine;
        }

        SaveCurrent(s);
        context->State = CoroutineState.Suspended;
        SwitchTo(s, context->Resumer);
        s->Ip++;
        Heap.Release(s, (ulong)ObjectOf(context));
        return Status.Ok;
    }

    /// <summary>
    /// Ends the current coroutine, whose last frame is already gone, and goes back to its resumer. After a
    /// normal end <c>s-&gt;Ip</c> is the instruction that follows the resume; after an error, the resume.
    /// </summary>
    /// <param name="results">Its results, or null if it ended with an error.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status Finish(ExecState* s, ulong* results, int count)
    {
        StackContext* context = s->Context;
        Status status = Status.Ok;
        WaitState* wait = Scheduler.StateOf(context);
        if (results != null && wait->IsScheduled)
        {
            // They are for whoever asks later, not for the scheduler.
            status = Scheduler.TryKeep(s, wait, results, context->CallStart[1].Function->Results, count) ? Status.Ok : Status.OutOfMemory;
            count = 0;
        }

        if (results != null && status == Status.Ok && !TryDeliver(context->Resumer, 1, results, count))
        {
            status = Status.InvalidCoroutine;
        }

        SwitchTo(s, context->Resumer);
        if (results != null && status == Status.Ok)
        {
            s->Ip++;
        }

        End(s, context);
        Heap.Release(s, (ulong)ObjectOf(context));
        return status;
    }

    /// <summary>
    /// Ends a suspended coroutine, running its pending <c>finally</c> blocks; one that has ended stays as it is. The
    /// execution point must be in <paramref name="s"/>, because those blocks run from there as if the host called.
    /// </summary>
    /// <returns>
    /// Ok, or the failure of one of those blocks. For one that is running or waiting for another,
    /// <see cref="Status.InvalidCoroutine"/>, or Ok if it is of the scheduler, which ends it at its next wait.
    /// </returns>
    public static Status Cancel(ExecState* s, ObjectHeader* o)
    {
        if (o == null)
        {
            return Status.NullReference;
        }

        if (s->Types[o->Type]->Kind != TypeKind.Coroutine)
        {
            return Status.InvalidCoroutine;
        }

        StackContext* context = ContextOf(o);
        WaitState* wait = Scheduler.StateOf(o);
        if (context->State != CoroutineState.Suspended)
        {
            // In one that has ended, it says nothing.
            wait->IsCancelRequested = wait->IsScheduled;
            return context->State == CoroutineState.Finished || wait->IsScheduled ? Status.Ok : Status.InvalidCoroutine;
        }

        if (!wait->IsScheduled)
        {
            return CleanUp(s, o);
        }

        // Its count is the one that the scheduler had, which goes with it.
        Scheduler.Withdraw(s, o);
        Status status = CleanUp(s, o);
        if (context->State == CoroutineState.Suspended)
        {
            // There was no room for its blocks.
            Dispose(s, context);
        }

        // What its blocks threw is for whoever cancels.
        Scheduler.Ended(s, o, Status.Cancelled);
        return status;
    }

    /// <summary>Ends a suspended coroutine, with its pending <c>finally</c> blocks.</summary>
    /// <returns>Ok, or the failure of one of those blocks or of the call that runs them.</returns>
    public static Status CleanUp(ExecState* s, ObjectHeader* o)
    {
        StackContext* context = ContextOf(o);
        s->Budget -= Interpreter.CallCost;
        if (!context->Started || !HasCleanup(s, context))
        {
            // One that never started has nothing to clean, whatever is around its first instruction.
            Dispose(s, context);
            return Status.Ok;
        }

        // The blocks can release what holds it.
        o->Strong++;
        Status status = s->Host.Instance.RunCleanup(o);
        Heap.Release(s, (ulong)o);
        return status;
    }

    /// <summary>
    /// Continues a suspended coroutine as if its <see cref="OpCode.Yield"/> had failed with the coroutine itself as the
    /// exception: only handlers of any type take it, which are those of <c>finally</c> blocks and throw it again. The
    /// <see cref="OpCode.CoResume"/> at <c>s-&gt;Ip</c> ends with it, without an error.
    /// </summary>
    public static Status Interrupt(ExecState* s, ObjectHeader* o)
    {
        StackContext* context = ContextOf(o);
        o->Strong += 2;
        context->State = CoroutineState.Active;
        context->HostDepth = CancelledDepth;
        context->Resumer = s->Context;
        SaveCurrent(s);
        SwitchTo(s, context);
        Unwinder.SetException(s, o);
        return Unwinder.Propagate(s, Status.Exception);
    }

    /// <summary>Whether the exception is what ends the current coroutine because it was cancelled.</summary>
    public static bool IsCancellation(ExecState* s, ObjectHeader* exception) =>
        exception != null && s->Context->HostDepth == CancelledDepth && ObjectOf(s->Context) == exception;

    /// <summary>Unwinds and frees a coroutine that nobody can resume any more.</summary>
    public static void Dispose(ExecState* s, StackContext* context)
    {
        if (context->Chunk == null)
        {
            return;
        }

        ulong* frame = context->Base;
        for (CallRecord* record = context->CallTop; record > context->CallStart; record--)
        {
            Frames.Release(s, frame, record->Function);
            frame = record->CallerBase;
        }

        End(s, context);
    }

    public static StackContext* ContextOf(ObjectHeader* o) => &((CoroutineData*)(o + 1))->Context;

    public static ObjectHeader* ObjectOf(StackContext* context) =>
        (ObjectHeader*)((byte*)context - sizeof(ulong)) - 1;

    /// <summary>
    /// Whether every active call of the coroutine is to a <c>co fn</c>. The others can be compiled, and then
    /// they have frames in the .NET stack; a virtual call or a function value can reach a <c>co fn</c> from them.
    /// Looking at many calls is charged, so that it cannot be a way around the budget.
    /// </summary>
    private static bool CanSuspend(ExecState* s)
    {
        CallRecord* record = s->CallTop;
        while (record->Function->IsCoroutine && (record->ReturnIp & ReturnTag.Compiled) != ReturnTag.Coroutine)
        {
            record--;
        }

        s->Budget -= (s->CallTop - record) >> 3;
        return record->Function->IsCoroutine;
    }

    /// <summary>Whether a call of a suspended coroutine is inside a handler of any type: that of a <c>finally</c>.</summary>
    private static bool HasCleanup(ExecState* s, StackContext* context)
    {
        Instruction* ip = context->Ip;
        for (CallRecord* record = context->CallTop; record > context->CallStart; record--)
        {
            RuntimeFunction* f = record->Function;
            int position = (int)(ip - f->Code);
            for (int i = 0; i < f->HandlerCount; i++)
            {
                HandlerEntry* handler = &f->Handlers[i];
                if (handler->Type == null && position >= handler->Start && position < handler->End)
                {
                    return true;
                }
            }

            ip = (Instruction*)(record->ReturnIp & ~ReturnTag.Mask) - 1;
        }

        s->Budget -= (context->CallTop - context->CallStart) >> 3;
        return false;
    }

    private static void End(ExecState* s, StackContext* context)
    {
        context->State = CoroutineState.Finished;

        // The environment and the parameters. The first record still says which function it was.
        RegisterKind* parameters = context->CallStart[1].Function->Parameters;
        for (int i = 0; i < context->RetainedCount; i++)
        {
            if (i > 0 && parameters[i - 1] == RegisterKind.Weak)
            {
                Heap.WeakRelease(s, context->Retained[i]);
            }
            else
            {
                Heap.Release(s, context->Retained[i]);
            }
        }

        context->RetainedCount = 0;
        Frames.FreeStacks(s, context);
    }

    /// <summary>Writes the state and the values in the window of the resume that is waiting.</summary>
    private static bool TryDeliver(StackContext* resumer, ulong state, ulong* values, int count)
    {
        int window = resumer->Ip->A;
        if (window + 1 + count > resumer->CallTop->Function->FrameSize)
        {
            return false;
        }

        ulong* target = resumer->Base + window;
        target[0] = state;
        new Span<ulong>(values, count).CopyTo(new Span<ulong>(target + 1, count));
        return true;
    }

    private static void SaveCurrent(ExecState* s)
    {
        StackContext* current = s->Context;
        current->Ip = s->Ip;
        current->Base = s->Base;
        current->CallTop = s->CallTop;
    }

    private static void SwitchTo(ExecState* s, StackContext* context)
    {
        s->Context = context;
        s->Ip = context->Ip;
        s->Base = context->Base;
        s->CallTop = context->CallTop;
        s->StackEnd = context->StackEnd;
        s->CallEnd = context->CallEnd;
    }
}
