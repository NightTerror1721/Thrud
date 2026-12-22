using System.Runtime.CompilerServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>What happens when a script fails: exceptions, handler search and frame cleanup.</summary>
internal static unsafe class Unwinder
{
    private const int MaxTraceFrames = 64;

    /// <summary>What an exception takes from the budget. A handler can be before the code that fails, as a loop.</summary>
    private const int ExceptionCost = 100;

    /// <summary>
    /// Unwinds from the instruction at <c>s-&gt;Ip</c>, which failed with <paramref name="status"/>.
    /// </summary>
    /// <returns>
    /// Ok if a handler takes over, with the execution point set to it; otherwise, the status for the host,
    /// with every frame up to the host's call already gone.
    /// </returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status Unwind(ExecState* s, Status status) => Propagate(s, Begin(s, status));

    /// <summary>
    /// The first part of a failure, before leaving any frame: charges it, creates the exception and leaves it in
    /// <c>s-&gt;Exception</c>, or describes the error for the host.
    /// </summary>
    /// <returns><see cref="Status.Exception"/>, or a status that scripts cannot catch.</returns>
    public static Status Begin(ExecState* s, Status status)
    {
        if (status < Status.BudgetExhausted && (s->Budget -= ExceptionCost) < 0)
        {
            SetException(s, null);
            status = Status.BudgetExhausted;
        }

        if (status < Status.BudgetExhausted)
        {
            ObjectHeader* exception = TakeException(s);
            if (status != Status.Exception || exception == null)
            {
                Heap.Release(s, (ulong)exception);
                exception = CreateException(s, status == Status.Exception ? Status.HostError : status);
            }

            s->Exception = exception;
            return Status.Exception;
        }

        s->Host.Instance.RecordTrap(status);
        return status;
    }

    /// <summary>
    /// The rest of <see cref="Unwind"/>: looks for a handler from the instruction at <c>s-&gt;Ip</c>, for a failure
    /// that has begun there or in compiled code called from there.
    /// </summary>
    public static Status Propagate(ExecState* s, Status status)
    {
        ObjectHeader* exception = status == Status.Exception ? TakeException(s) : null;
        while (true)
        {
            CallRecord* record = s->CallTop;
            RuntimeFunction* f = record->Function;
            if (exception != null && FindHandler(s, f, exception) >= 0)
            {
                return Status.Ok;
            }

            Frames.Release(s, s->Base, f);
            nuint returnIp = record->ReturnIp;
            s->CallTop--;
            if ((returnIp & ReturnTag.Chunk) != 0)
            {
                Frames.PopChunk(s);
            }

            if ((returnIp & ReturnTag.Host) != 0)
            {
                s->Exception = exception;
                return status;
            }

            if ((returnIp & ReturnTag.Coroutine) != 0)
            {
                bool isCancellation = Coroutines.IsCancellation(s, exception);
                Coroutines.Finish(s, null, 0);
                if (isCancellation)
                {
                    // It has done its work: whoever cancelled goes on.
                    Heap.Release(s, (ulong)exception);
                    s->Ip++;
                    return Status.Ok;
                }
            }
            else
            {
                s->Ip = (Instruction*)(returnIp & ~ReturnTag.Mask) - 1;
                s->Base = record->CallerBase;
            }
        }
    }

    /// <summary>Like <see cref="Propagate"/>, but only for the current frame, which runs compiled code.</summary>
    /// <returns>The index of the handler that takes over, or <c>~status</c> if the frame is gone.</returns>
    public static int LeaveCompiled(ExecState* s, Status status)
    {
        RuntimeFunction* f = s->CallTop->Function;
        if (status == Status.Exception && f->HandlerCount > 0)
        {
            ObjectHeader* exception = TakeException(s);
            int handler = FindHandler(s, f, exception);
            if (handler >= 0)
            {
                return handler;
            }

            s->Exception = exception;
        }

        Frames.Release(s, s->Base, f);
        s->CallTop--;
        return ~(int)status;
    }

    /// <summary>Prepares <see cref="OpCode.Throw"/>: takes the exception and gives it its stack trace.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status Throw(ExecState* s, ulong* register, bool keepTrace)
    {
        var exception = (ObjectHeader*)*register;
        if (exception == null)
        {
            return Status.NullReference;
        }

        *register = 0;
        SetException(s, exception);
        var data = (ExceptionData*)(exception + 1);
        if (!keepTrace && TypeSystem.IsInstance(s, (ulong)exception, s->Types[(int)StandardType.Exception]))
        {
            Heap.Release(s, data->Trace);
            data->Trace = (ulong)CaptureTrace(s);
        }

        return Status.Exception;
    }

    /// <summary>Stores the exception in flight, taking over its count.</summary>
    public static void SetException(ExecState* s, ObjectHeader* exception)
    {
        ObjectHeader* old = s->Exception;
        s->Exception = exception;
        Heap.Release(s, (ulong)old);
    }

    public static ObjectHeader* TakeException(ExecState* s)
    {
        ObjectHeader* exception = s->Exception;
        s->Exception = null;
        return exception;
    }

    /// <summary>Gives the exception to the first handler of a function that takes it.</summary>
    /// <returns>Its index, or -1.</returns>
    private static int FindHandler(ExecState* s, RuntimeFunction* f, ObjectHeader* exception)
    {
        int position = (int)(s->Ip - f->Code);
        for (int i = 0; i < f->HandlerCount; i++)
        {
            HandlerEntry* handler = &f->Handlers[i];
            if (position >= handler->Start && position < handler->End
                && (handler->Type == null || TypeSystem.IsInstance(s, (ulong)exception, handler->Type)))
            {
                ulong* register = s->Base + handler->Register;
                ulong old = *register;
                *register = (ulong)exception;
                Heap.Release(s, old);
                s->Ip = f->Code + handler->Target;
                return i;
            }
        }

        return -1;
    }

    private static ObjectHeader* CreateException(ExecState* s, Status status)
    {
        StandardType type = StandardTypes.ExceptionFor(status);
        ObjectHeader* exception = Heap.New(s, s->Types[(int)type]);
        if (exception == null)
        {
            // All the exceptions of the VM fit in the spare one. If the script still holds it from an earlier
            // failure, it keeps describing that one: there is nothing better without memory.
            exception = s->SpareException;
            exception->Strong++;
            if (exception->Strong == 2)
            {
                exception->Type = (int)type;
                var spare = (ExceptionData*)(exception + 1);
                ulong message = s->Host.Instance.MessageFor(status);
                Heap.Retain(message);
                Heap.Release(s, spare->Message);
                spare->Message = message;
            }

            return exception;
        }

        var data = (ExceptionData*)(exception + 1);
        if (status == Status.HostError)
        {
            s->Host.Instance.DescribeHostError(data);
        }
        else
        {
            data->Message = s->Host.Instance.MessageFor(status);
            Heap.Retain(data->Message);
        }

        data->Trace = (ulong)CaptureTrace(s);
        return exception;
    }

    /// <summary>Two 32-bit values for each active call: function and instruction.</summary>
    private static ObjectHeader* CaptureTrace(ExecState* s)
    {
        int count = 0;
        Walk(s, null, ref count);
        ObjectHeader* trace = Heap.NewArray(s, s->Types[(int)StandardType.TraceArray], count * 2);
        if (trace != null)
        {
            count = 0;
            Walk(s, (int*)(trace + 1), ref count);
        }

        return trace;
    }

    private static void Walk(ExecState* s, int* output, ref int count)
    {
        StackContext* context = s->Context;
        Instruction* ip = s->Ip;
        CallRecord* record = s->CallTop;
        while (count < MaxTraceFrames)
        {
            if (output != null)
            {
                output[count * 2] = record->Function->Id;
                output[(count * 2) + 1] = (int)(ip - record->Function->Code);
            }

            count++;
            nuint caller = record->ReturnIp & ReturnTag.Compiled;
            if (caller == ReturnTag.Host)
            {
                return;
            }

            if (caller == ReturnTag.Coroutine)
            {
                context = context->Resumer;
                ip = context->Ip;
                record = context->CallTop;
            }
            else
            {
                ip = (Instruction*)(record->ReturnIp & ~ReturnTag.Mask) - 1;
                record--;
            }
        }
    }
}
