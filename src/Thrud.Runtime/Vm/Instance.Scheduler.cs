using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

public sealed unsafe partial class Instance
{
    /// <summary>Whether woken coroutines are running, so that a call from one of their failures does not run them again.</summary>
    private bool _isRunningCoroutines;

    /// <summary>
    /// Receives how a coroutine that nobody waits for ended when it was not normally: with
    /// <see cref="Status.Exception"/>, its exception, which is only lent; with any other status, 0, and the details are
    /// in <see cref="LastTrap"/>. It is called at the end of the frame or of the call in which it ended.
    /// </summary>
    public Action<Instance, Status, ulong>? CoroutineFailed { get; set; }

    /// <summary>
    /// Runs a frame: the coroutines whose wait has ended, each until its next wait. Does not allocate managed memory.
    /// </summary>
    /// <param name="seconds">Time of the game since the last frame: 0 during a pause.</param>
    /// <param name="realSeconds">Real time since the last frame.</param>
    /// <exception cref="InvalidOperationException">A script of the instance is running.</exception>
    public void RunFrame(double seconds, double realSeconds)
    {
        ExecState* s = State;
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        ArgumentOutOfRangeException.ThrowIfNegative(realSeconds);
        if (s->HostDepth != 0 || _isRunningCoroutines)
        {
            throw new InvalidOperationException("The instance is running.");
        }

        if (_hasReleases)
        {
            ReleaseQueued(s);
        }

        RunCoroutines(s, Scheduler.BeginFrame(s, seconds, realSeconds));
    }

    /// <summary>
    /// Creates a coroutine and runs it until its first wait, as <c>start</c> does. From then on <see cref="RunFrame"/>
    /// runs it.
    /// </summary>
    /// <param name="coroutine">Receives the coroutine, with a count for the caller, or 0 if there was no memory for it.</param>
    /// <returns>
    /// Ok, also if it ended with an exception, which goes to <see cref="CoroutineFailed"/>; or what stopped it.
    /// </returns>
    public Status Start(FunctionHandle function, ReadOnlySpan<ulong> arguments, out ulong coroutine)
    {
        ExecState* s = State;
        RuntimeFunction* f = function.Function;
        if (function.Owner != this || f is null || arguments.Length != f->ParameterCount)
        {
            ThrowInvalidCall(function);
        }

        bool isOutermost = s->HostDepth == 0;
        if (isOutermost)
        {
            s->Budget = Options.InstructionBudget;
            if (_hasReleases)
            {
                ReleaseQueued(s);
            }
        }

        if (s->Exception != null)
        {
            Unwinder.SetException(s, null);
        }

        ObjectHeader* o;
        Status status;
        fixed (ulong* values = arguments)
        {
            status = Coroutines.Create(s, f, function.Environment, values, arguments.Length, &o);
        }

        coroutine = (ulong)o;
        if (status == Status.Ok)
        {
            nuint nativeLimit = s->NativeLimit;
            ulong hostEnvironment = s->Host.CurrentEnvironment;
            if (Options.Translator is not null)
            {
                s->NativeLimit = CompiledCode.KnownLimit();
            }

            try
            {
                status = Schedule(s, o);
            }
            finally
            {
                s->NativeLimit = nativeLimit;
                s->Host.CurrentEnvironment = hostEnvironment;
            }
        }

        if (isOutermost && s->Scheduler.HasWork)
        {
            RunCoroutines(s, WaitQueue.None);
        }

        return status;
    }

    /// <summary>Gives a new coroutine to the scheduler and runs it until its first wait.</summary>
    /// <returns>Ok, or what stopped it that scripts cannot catch.</returns>
    internal Status Schedule(ExecState* s, ObjectHeader* o)
    {
        if (o == null)
        {
            return Status.NullReference;
        }

        if (s->Types[o->Type]->Kind != TypeKind.Coroutine)
        {
            return Status.InvalidCoroutine;
        }

        StackContext* context = Coroutines.ContextOf(o);
        WaitState* wait = Scheduler.StateOf(o);
        if (context->State != CoroutineState.Suspended || context->Started || wait->IsScheduled)
        {
            return Status.InvalidCoroutine;
        }

        wait->IsScheduled = true;
        o->Strong++;
        s->Budget -= Interpreter.CallCost;
        return Continue(s, o);
    }

    /// <summary>Runs a coroutine until its next wait or its end, as a call of the host from where the script is.</summary>
    /// <returns>Ok, or what stopped it that scripts cannot catch.</returns>
    private Status Continue(ExecState* s, ObjectHeader* o)
    {
        WaitState* wait = Scheduler.StateOf(o);
        wait->Kind = WaitKind.Frame;
        wait->IsWoken = false;
        wait->CanResume = true;
        Instruction* ip = s->Ip;
        ulong* callerBase = s->Base;
        Status status = Push(s, _continueStub, 0, [(ulong)o]);
        if (status == Status.Ok)
        {
            s->HostDepth++;
            try
            {
                s->Ip = _continueStub->Code;
                status = Interpreter.Run(s);
            }
            finally
            {
                s->HostDepth--;
            }
        }

        s->Ip = ip;
        s->Base = callerBase;
        StackContext* context = Coroutines.ContextOf(o);
        if (context->State == CoroutineState.Suspended)
        {
            if (status == Status.Ok && !wait->IsCancelRequested)
            {
                Scheduler.Suspended(s, o);
                return Status.Ok;
            }

            if (status == Status.Ok)
            {
                status = Coroutines.CleanUp(s, o);
                status = status == Status.Ok ? Status.Cancelled : status;
            }

            if (context->State == CoroutineState.Suspended)
            {
                // There was no room for the call, so it has not run.
                Coroutines.Dispose(s, context);
            }
        }

        Scheduler.Ended(s, o, status);
        return status is Status.Exception or Status.Cancelled ? Status.Ok : status;
    }

    /// <summary>
    /// Runs the coroutines of a list, each with its own budget, and then those that are woken. Those together have one
    /// budget more, so that two that wake each other do not hold the frame: the rest wait for the next time.
    /// </summary>
    private void RunCoroutines(ExecState* s, WaitQueue due)
    {
        if (_isRunningCoroutines)
        {
            return;
        }

        // The host still has to see how its call ended.
        ObjectHeader* exception = Unwinder.TakeException(s);
        TrapInfo trap = LastTrap;
        long left = s->Budget;
        nuint nativeLimit = s->NativeLimit;
        _isRunningCoroutines = true;
        try
        {
            if (Options.Translator is not null)
            {
                s->NativeLimit = CompiledCode.KnownLimit();
            }

            SchedulerState* scheduler = &s->Scheduler;
            if (due != WaitQueue.None)
            {
                while (Scheduler.TakeFirst(scheduler, due) is var next && next != null)
                {
                    ContinueAlone(s, next);
                }
            }

            long shared = Options.InstructionBudget;
            while (shared > 0 && Scheduler.TakeFirst(scheduler, WaitQueue.Woken) is var next && next != null)
            {
                ContinueAlone(s, next);
                shared -= Options.InstructionBudget - s->Budget + Interpreter.CallCost;
            }

            scheduler->HasWork = scheduler->Woken.First != null;
            for (ObjectHeader* last = scheduler->Failed.Last; last != null;)
            {
                // Not those that fail meanwhile, which a failure could make endless.
                ObjectHeader* failed = Scheduler.TakeFirst(scheduler, WaitQueue.Failed);
                WaitState* wait = Scheduler.StateOf(failed);
                bool isLast = failed == last;
                if (!wait->IsObserved)
                {
                    wait->IsObserved = true;
                    CoroutineFailed?.Invoke(this, Status.Exception, (ulong)wait->Exception);
                }

                Heap.Release(s, (ulong)failed);
                if (isLast)
                {
                    break;
                }
            }
        }
        finally
        {
            _isRunningCoroutines = false;
            s->NativeLimit = nativeLimit;
            s->Budget = left;
            LastTrap = trap;
            Unwinder.SetException(s, exception);
        }
    }

    private void ContinueAlone(ExecState* s, ObjectHeader* o)
    {
        s->Budget = Options.InstructionBudget;
        Status status = Continue(s, o);
        if (status != Status.Ok)
        {
            CoroutineFailed?.Invoke(this, status, 0);
        }
    }
}
