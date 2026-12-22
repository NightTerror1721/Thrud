using System.Runtime.CompilerServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>
/// Calls to and from code compiled by a <see cref="CodeTranslator"/>, and what that code needs from the runtime.
/// docs/vm.md, "Translation to IL", explains the convention.
/// </summary>
/// <remarks>
/// Compiled code uses the .NET stack, whose size depends on the thread, while the limit of calls does not. So
/// every compiled function checks the space left, and when it is short the call runs on the interpreter, which
/// does not use the .NET stack for calls. The result is the same, only slower.
/// </remarks>
internal static unsafe class CompiledCode
{
    /// <summary>The <see cref="RuntimeFunction.Reach"/> of compiled functions: more than any stack has.</summary>
    public const long Reach = 1L << 40;

    /// <summary>
    /// .NET says whether at least 128 KiB are left. Compiled code takes the first half, and the other one is for the
    /// function that is running at the limit and for the methods of the runtime and of the game that it calls.
    /// </summary>
    private const int UsableStack = 64 * 1024;

    /// <summary>An execution counts as one call more for each 1,024 units of budget.</summary>
    private const int WorkPerCallShift = 10;

    /// <summary>
    /// The last limit found for this thread, or 0. Its stack does not move, so what was true of an address still is.
    /// </summary>
    [ThreadStatic]
    private static nuint t_limit;

    /// <summary>
    /// A limit for what is called from here: the last one of this thread if this is above it, because asking .NET costs
    /// more. It can be higher than <see cref="CurrentLimit"/>, and then <see cref="EnterPastLimit"/> lowers it.
    /// </summary>
    public static nuint KnownLimit()
    {
        byte here;
        nuint limit = t_limit;
        if (limit == 0 || (nuint)(&here) < limit)
        {
            t_limit = limit = CurrentLimit();
        }

        return limit;
    }

    /// <summary>The <see cref="ExecState.NativeLimit"/> for what is called from here.</summary>
    public static nuint CurrentLimit()
    {
        byte here;
        return RuntimeHelpers.TryEnsureSufficientExecutionStack() ? (nuint)(&here) - UsableStack : nuint.MaxValue;
    }

    /// <summary>Whether compiled code can run now, perhaps after moving the limit.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool HasStack(ExecState* s)
    {
        byte here;
        return (nuint)(&here) >= s->NativeLimit || RuntimeHelpers.TryEnsureSufficientExecutionStack();
    }

    /// <summary>Runs a function on the interpreter. Its record is at the top of the call stack.</summary>
    public static Status Interpret(ExecState* s, ulong* frame)
    {
        RuntimeFunction* f = s->CallTop->Function;
        s->Ip = f->Code;
        s->Base = frame;
        if (f->Cleanup != 0)
        {
            s->Budget -= f->Cleanup >> Interpreter.FrameCostShift;
            Frames.Prepare(frame, f);
        }

        return Interpreter.Run(s);
    }

    /// <summary>
    /// <see cref="Interpret"/> for a function that may be compiled later. The work that it does counts too, because one
    /// that the game calls once per frame can take most of the time.
    /// </summary>
    public static Status InterpretAndCount(ExecState* s, ulong* frame)
    {
        RuntimeFunction* f = s->CallTop->Function;

        // Before running it, so that recursion does not use the .NET stack for more calls than these.
        Count(s, f, 1);
        long budget = s->Budget;
        Status status = Interpret(s, frame);
        if (f->CallsLeft > 0)
        {
            Count(s, f, (budget - s->Budget) >> WorkPerCallShift);
        }

        return status;
    }

    /// <summary>Counts calls to a function, and asks for its compiled code when there are enough.</summary>
    private static void Count(ExecState* s, RuntimeFunction* f, long calls)
    {
        if (f->CallsLeft > calls)
        {
            f->CallsLeft -= (int)calls;
            return;
        }

        // From here on it is like any other function of the interpreter, until another thread changes both.
        f->CallsLeft = 0;
        f->Entry = &Interpret;
        f->Reach = f->FrameSize;
        Instance instance = s->Host.Instance;
        instance.Options.Translator!.Request(instance, f);
    }

    /// <summary>What a compiled function does instead of starting if the .NET stack is below the limit.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status EnterPastLimit(ExecState* s, ulong* frame)
    {
        nuint limit = CurrentLimit();
        if (limit == nuint.MaxValue)
        {
            return Interpret(s, frame);
        }

        nuint previous = s->NativeLimit;
        s->NativeLimit = limit;
        Status status = s->CallTop->Function->Entry(s, frame);
        s->NativeLimit = previous;
        return status;
    }

    /// <summary>A call from compiled code. The budget goes in and out through <c>s-&gt;Budget</c>.</summary>
    /// <param name="frame">The caller's frame.</param>
    /// <param name="ip">The call instruction.</param>
    /// <returns>Ok, with the results in the window, or a failure that has already begun.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Status Call(
        ExecState* s, ulong* frame, ulong* window, RuntimeFunction* f, int frameSize, ulong environment, long budget, Instruction* ip)
    {
        CallRecord* record = s->CallTop + 1;
        if (window + frameSize <= s->StackEnd && record < s->CallEnd && budget >= Interpreter.CallCost)
        {
            record->ReturnIp = (nuint)(ip + 1) | ReturnTag.Compiled;
            record->Function = f;
            record->CallerBase = frame;
            record->Environment = environment;
            s->CallTop = record;
            s->Budget = budget - Interpreter.CallCost;
            return f->Entry(s, window);
        }

        s->Ip = ip;
        s->Base = frame;
        s->Budget = budget;
        return CallSlow(s, f, window, environment);
    }

    /// <summary>
    /// Calls a function through its <see cref="RuntimeFunction.Entry"/>, with the same checks and in the same order
    /// as the interpreter. The execution point must be in <paramref name="s"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status CallSlow(ExecState* s, RuntimeFunction* f, ulong* window, ulong environment)
    {
        if ((s->Budget -= Interpreter.CallCost) < 0)
        {
            return Unwinder.Begin(s, Status.BudgetExhausted);
        }

        nuint returnIp = (nuint)(s->Ip + 1) | ReturnTag.Compiled;
        CallRecord* record = s->CallTop + 1;
        if (window + f->FrameSize <= s->StackEnd && record < s->CallEnd)
        {
            record->ReturnIp = returnIp;
            record->Function = f;
            record->CallerBase = s->Base;
            record->Environment = environment;
            s->CallTop = record;
            return f->Entry(s, window);
        }

        Status status = Frames.PushSlow(s, f, window, window, returnIp, s->Base, environment);
        if (status != Status.Ok)
        {
            return Unwinder.Begin(s, status);
        }

        ulong* frame = s->Base;
        bool isOwnChunk = TakeChunk(s->CallTop);
        status = f->Entry(s, frame);
        if (frame != window && status == Status.Ok)
        {
            new Span<ulong>(frame, f->ResultCount).CopyTo(new Span<ulong>(window, f->ResultCount));
        }

        if (isOwnChunk)
        {
            Frames.PopChunk(s);
        }

        return status;
    }

    /// <summary>
    /// Makes the caller responsible for the stack chunk that a call has just added, because compiled functions do
    /// not look at the tags of their record when they return.
    /// </summary>
    /// <returns>Whether there is one, for <see cref="Frames.PopChunk"/>.</returns>
    public static bool TakeChunk(CallRecord* record)
    {
        bool isChunk = (record->ReturnIp & ReturnTag.Chunk) != 0;
        record->ReturnIp &= ~ReturnTag.Chunk;
        return isChunk;
    }

    /// <summary>A call from compiled code to a game function. The call is already charged.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status CallHost(
        ExecState* s, ulong* frame, ulong* window, RuntimeFunction* f, ulong environment, long budget, Instruction* ip)
    {
        s->Ip = ip;
        s->Base = frame;
        s->Budget = budget;
        try
        {
            // As in Interpreter.CallHost. It is not called from here because one call less is noticeable.
            s->Host.CurrentEnvironment = environment;
            return f->Host(&s->Host, window);
        }
        catch (Exception e)
        {
            return s->Host.Instance.SetHostError(e.GetType().FullName ?? "", e.Message);
        }
    }

    /// <summary>An instruction of a compiled function has failed.</summary>
    /// <returns>As <see cref="Unwinder.LeaveCompiled"/>. The budget is in <c>s-&gt;Budget</c>.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Fail(ExecState* s, ulong* frame, Status status, long budget, Instruction* ip)
    {
        s->Ip = ip;
        s->Base = frame;
        s->Budget = budget;
        return Unwinder.LeaveCompiled(s, Unwinder.Begin(s, status));
    }

    /// <summary>
    /// Makes the record of a call that was replaced by the code of the function, because that code has failed. From
    /// here on, everything is as if it had been called. The method has already checked that there is room.
    /// </summary>
    /// <param name="frame">The frame of the caller.</param>
    /// <param name="ip">The call.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PushInlined(ExecState* s, ulong* frame, RuntimeFunction* f, Instruction* ip)
    {
        CallRecord* record = ++s->CallTop;
        record->ReturnIp = (nuint)(ip + 1) | ReturnTag.Compiled;
        record->Function = f;
        record->CallerBase = frame;
        record->Environment = 0;
    }

    /// <summary>A function that a compiled one was calling has failed, and its frame is gone.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Propagate(ExecState* s, ulong* frame, Status status, Instruction* ip)
    {
        s->Ip = ip;
        s->Base = frame;
        return Unwinder.LeaveCompiled(s, status);
    }

    /// <summary><see cref="OpCode.Throw"/> and <see cref="OpCode.Rethrow"/>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Throw(ExecState* s, ulong* frame, ulong* register, bool keepTrace, long budget, Instruction* ip)
    {
        s->Ip = ip;
        s->Base = frame;
        s->Budget = budget;
        return Unwinder.LeaveCompiled(s, Unwinder.Begin(s, Unwinder.Throw(s, register, keepTrace)));
    }
}
