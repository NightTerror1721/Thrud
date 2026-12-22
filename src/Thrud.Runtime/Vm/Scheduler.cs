using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>What a coroutine asks for before it suspends.</summary>
internal enum WaitKind : byte
{
    /// <summary>The next frame: what a <see cref="OpCode.Yield"/> alone means.</summary>
    Frame,
    Frames,
    Time,
    RealTime,

    /// <summary>Only what it was registered with: an event, or the end of other coroutines.</summary>
    Signal,
}

/// <summary>Where a waiting coroutine is. The first ones are lists; the rest, heaps.</summary>
internal enum WaitQueue : byte
{
    None,

    /// <summary>The two lists of those that wait for the next frame: one is run while the other fills.</summary>
    EvenFrame,
    OddFrame,

    /// <summary>What they waited for has happened, and they run before the current call of the host ends.</summary>
    Woken,

    /// <summary>They ended with an exception that nobody has seen yet.</summary>
    Failed,
    Frames,
    Time,
    RealTime,
}

/// <summary>That a coroutine waits for the end of another, which it keeps alive.</summary>
internal unsafe struct WaitNode
{
    public ObjectHeader* Waiter;
    public ObjectHeader* Target;

    // In the list of who waits for the target.
    public WaitNode* Next;
    public WaitNode* Previous;

    // In the list of those that the waiter waits for, from the last to the first.
    public WaitNode* NextAwaited;
    public WaitNode* LaterAwaited;

    /// <summary>Which one it is of those that the waiter waits for.</summary>
    public int Position;
}

/// <summary>What the scheduler knows of a coroutine. All zeros in one that it does not run, such as a generator.</summary>
internal unsafe struct WaitState
{
    // In its queue. In a heap, Next and Previous are its siblings, and the first child has its parent as Previous.
    public ObjectHeader* Next;
    public ObjectHeader* Previous;
    public ObjectHeader* Child;

    /// <summary>What it asks for: how many frames or seconds. In a heap, until when.</summary>
    public double Due;

    /// <summary>Of two for the same moment, the one that asked first goes first.</summary>
    public ulong Order;

    /// <summary>The coroutines that it waits for.</summary>
    public WaitNode* Awaited;

    public WaitNode* FirstWaiter;
    public WaitNode* LastWaiter;

    /// <summary>What the event it waited for gave, or its results once it has ended.</summary>
    public ulong* Values;
    public RegisterKind* ValueKinds;
    public int ValueCount;

    /// <summary>What woke it: the position of the coroutine that ended, 0 for an event, or -1 if the time passed.</summary>
    public int Woken;

    public ObjectHeader* Exception;
    public WaitKind Kind;
    public WaitQueue Queue;
    public bool IsScheduled;

    /// <summary>What it waits for has already happened.</summary>
    public bool IsWoken;

    /// <summary>The scheduler is about to resume it. Nobody else can.</summary>
    public bool CanResume;
    public bool IsCancelled;

    /// <summary>It was cancelled while it was running: it ends at its next wait.</summary>
    public bool IsCancelRequested;

    /// <summary>It waits for the end of all those it awaits, not of any.</summary>
    public bool WaitsForAll;

    /// <summary>Someone has waited for it or has read its exception.</summary>
    public bool IsObserved;
}

internal unsafe struct CoroutineList
{
    public ObjectHeader* First;
    public ObjectHeader* Last;
}

/// <summary>The coroutines that wait. Its lists and heaps go through the coroutines, so waiting takes no memory.</summary>
internal unsafe struct SchedulerState
{
    /// <summary>Indexed by <see cref="WaitQueue"/>.</summary>
    public CoroutineList None;
    public CoroutineList EvenFrame;
    public CoroutineList OddFrame;
    public CoroutineList Woken;
    public CoroutineList Failed;

    // The roots of the heaps, in the order of WaitQueue.
    public ObjectHeader* Frames;
    public ObjectHeader* Timed;
    public ObjectHeader* RealTimed;

    public double Frame;
    public double Time;
    public double RealTime;
    public ulong Order;

    /// <summary>The list that those who wait for the next frame join.</summary>
    public WaitQueue NextFrame;

    /// <summary>Whether some are woken or failed. Each call of the host looks at it.</summary>
    public bool HasWork;
}

/// <summary>
/// Which coroutine runs, and when: the queues of those that wait, and what happens when one suspends or ends.
/// <see cref="Instance"/> runs them.
/// </summary>
internal static unsafe class Scheduler
{
    public const int NoOutcome = 0;
    public const int HasResult = 1;
    public const int HasException = 2;
    public const int WasCancelled = 3;

    public static WaitState* StateOf(ObjectHeader* o) => &((CoroutineData*)(o + 1))->Wait;

    public static WaitState* StateOf(StackContext* context) => &((CoroutineData*)((byte*)context - sizeof(ulong)))->Wait;

    // ---- What scripts ask ----

    /// <summary>Leaves what the current coroutine waits for until its next <see cref="OpCode.Yield"/>.</summary>
    public static Status Request(ExecState* s, WaitKind kind, double due)
    {
        if (Current(s) is null)
        {
            return Status.InvalidCoroutine;
        }

        WaitState* wait = StateOf(s->Context);
        if (kind != WaitKind.Signal && !(due > 0))
        {
            // Also for something that is not a number.
            kind = WaitKind.Frame;
        }

        wait->Kind = kind;
        wait->Due = due;
        return Status.Ok;
    }

    /// <summary>The current coroutine could not suspend: what it asked for is not for its next wait.</summary>
    public static void Forget(ExecState* s)
    {
        if (Current(s) != null)
        {
            WaitState* wait = StateOf(s->Context);
            wait->Kind = WaitKind.Frame;
            wait->IsWoken = false;
            ForgetAwaited(s, wait);
        }
    }

    /// <summary>Adds a coroutine to those whose end the current one waits for.</summary>
    public static Status Await(ExecState* s, ObjectHeader* target)
    {
        Status status = Check(s, target);
        ObjectHeader* current = Current(s);
        if (status != Status.Ok || current == null || current == target)
        {
            Forget(s);
            return status != Status.Ok ? status : Status.InvalidCoroutine;
        }

        WaitState* wait = StateOf(current);
        WaitNode* last = wait->Awaited;
        int position = last == null ? 0 : last->Position + 1;
        if (OutcomeOf(target) != NoOutcome)
        {
            StateOf(target)->IsObserved = true;
            if (!wait->IsWoken)
            {
                wait->IsWoken = true;
                wait->Woken = position;
            }

            return Status.Ok;
        }

        var node = (WaitNode*)Heap.Allocate(s, sizeof(WaitNode));
        if (node == null)
        {
            Forget(s);
            return Status.OutOfMemory;
        }

        WaitState* other = StateOf(target);
        target->Strong++;
        node->Waiter = current;
        node->Target = target;
        node->Position = position;
        node->NextAwaited = last;
        if (last != null)
        {
            last->LaterAwaited = node;
        }

        node->Previous = other->LastWaiter;
        if (other->LastWaiter == null)
        {
            other->FirstWaiter = node;
        }
        else
        {
            other->LastWaiter->Next = node;
        }

        other->LastWaiter = node;
        wait->Awaited = node;
        return Status.Ok;
    }

    /// <summary>What <c>coroutine.wait_ends</c> does.</summary>
    public static Status TryWaitForEnds(ExecState* s, bool all, out bool waits)
    {
        waits = false;
        if (Current(s) == null)
        {
            return Status.InvalidCoroutine;
        }

        WaitState* wait = StateOf(s->Context);
        waits = wait->Awaited != null && (all || !wait->IsWoken);
        if (!waits)
        {
            ForgetAwaited(s, wait);
        }

        wait->IsWoken = false;
        wait->WaitsForAll = all;
        wait->Kind = waits ? WaitKind.Signal : WaitKind.Frame;
        return Status.Ok;
    }

    /// <summary>
    /// Called by the function that waits for an event, with the coroutine as its environment and the event's data as
    /// its parameters: keeps the data for the coroutine and wakes it. Only the first time counts.
    /// </summary>
    public static Status WakeByEvent(ExecState* s)
    {
        CallRecord* record = s->CallTop;
        var o = (ObjectHeader*)record->Environment;
        Status status = Check(s, o);
        if (status != Status.Ok)
        {
            return status;
        }

        WaitState* wait = StateOf(o);
        if (wait->IsWoken || OutcomeOf(o) != NoOutcome)
        {
            return Status.Ok;
        }

        RuntimeFunction* f = record->Function;
        ulong* values = s->Base;
        for (int i = 0; i < f->ParameterCount; i++)
        {
            switch (f->Parameters[i])
            {
                case RegisterKind.Ref:
                    Heap.Retain(values[i]);
                    break;
                case RegisterKind.Weak:
                    Heap.WeakRetain(values[i]);
                    break;
            }
        }

        if (!TryKeep(s, wait, values, f->Parameters, f->ParameterCount))
        {
            return Status.OutOfMemory;
        }

        Wake(s, o, 0);
        return Status.Ok;
    }

    /// <returns>
    /// <see cref="NoOutcome"/>, <see cref="HasResult"/>, <see cref="HasException"/> or <see cref="WasCancelled"/>.
    /// </returns>
    public static int OutcomeOf(ObjectHeader* o)
    {
        WaitState* wait = StateOf(o);
        return wait->Exception != null ? HasException
            : wait->IsCancelled ? WasCancelled
            : Coroutines.ContextOf(o)->State == CoroutineState.Finished ? HasResult
            : NoOutcome;
    }

    /// <summary>Whether a reference is a coroutine of the scheduler.</summary>
    public static Status Check(ExecState* s, ObjectHeader* o) =>
        o == null ? Status.NullReference
        : s->Types[o->Type]->Kind != TypeKind.Coroutine || !StateOf(o)->IsScheduled ? Status.InvalidCoroutine
        : Status.Ok;

    /// <summary>The running coroutine, or null if it is none of the scheduler.</summary>
    public static ObjectHeader* Current(ExecState* s) =>
        s->Context != &s->Main && StateOf(s->Context)->IsScheduled ? Coroutines.ObjectOf(s->Context) : null;

    // ---- What happens to a coroutine ----

    /// <summary>After it has suspended: puts it where what it asked for will find it.</summary>
    public static void Suspended(ExecState* s, ObjectHeader* o)
    {
        SchedulerState* scheduler = &s->Scheduler;
        WaitState* wait = StateOf(o);
        if (wait->IsWoken)
        {
            Append(scheduler, WaitQueue.Woken, o);
            return;
        }

        DropValues(s, wait);
        switch (wait->Kind)
        {
            case WaitKind.Frame:
                Append(scheduler, scheduler->NextFrame, o);
                break;
            case WaitKind.Frames:
                Insert(scheduler, WaitQueue.Frames, o, scheduler->Frame);
                break;
            case WaitKind.Time:
                Insert(scheduler, WaitQueue.Time, o, scheduler->Time);
                break;
            case WaitKind.RealTime:
                Insert(scheduler, WaitQueue.RealTime, o, scheduler->RealTime);
                break;
        }
    }

    /// <summary>Before ending one that waits: it is in no queue and waits for nothing any more.</summary>
    public static void Withdraw(ExecState* s, ObjectHeader* o)
    {
        Remove(&s->Scheduler, o);
        ForgetAwaited(s, StateOf(o));
    }

    /// <summary>After it has ended: keeps how, and wakes those that wait for it.</summary>
    /// <param name="status">Ok, <see cref="Status.Exception"/>, or what stopped it, which cancels it.</param>
    public static void Ended(ExecState* s, ObjectHeader* o, Status status)
    {
        WaitState* wait = StateOf(o);
        ForgetAwaited(s, wait);
        if (status == Status.Exception)
        {
            DropValues(s, wait);
            wait->Exception = Unwinder.TakeException(s);
        }

        if (status != Status.Ok && wait->Exception == null)
        {
            DropValues(s, wait);
            wait->IsCancelled = true;
        }

        while (wait->FirstWaiter != null)
        {
            // Whoever waits for it takes care of its exception.
            wait->IsObserved = true;
            WaitNode* node = wait->FirstWaiter;
            WaitState* waiter = StateOf(node->Waiter);
            if (waiter->WaitsForAll && waiter->Awaited->NextAwaited != null)
            {
                // Others are still running.
                Forget(s, waiter, node);
            }
            else
            {
                Wake(s, node->Waiter, node->Position);
            }
        }

        if (wait->Exception != null && !wait->IsObserved)
        {
            // With the count that the scheduler had.
            Append(&s->Scheduler, WaitQueue.Failed, o);
            return;
        }

        Heap.Release(s, (ulong)o);
    }

    /// <summary>What a coroutine waits for has happened: it will run soon, and forgets anything else it waited for.</summary>
    public static void Wake(ExecState* s, ObjectHeader* o, int position)
    {
        WaitState* wait = StateOf(o);
        ForgetAwaited(s, wait);
        if (wait->IsWoken)
        {
            return;
        }

        wait->IsWoken = true;
        wait->Woken = position;
        if (Coroutines.ContextOf(o)->State == CoroutineState.Suspended)
        {
            Remove(&s->Scheduler, o);
            Append(&s->Scheduler, WaitQueue.Woken, o);
        }
    }

    /// <summary>
    /// Begins a frame: those whose time has come join, in order, the ones that waited for it.
    /// </summary>
    /// <returns>The list to run.</returns>
    public static WaitQueue BeginFrame(ExecState* s, double seconds, double realSeconds)
    {
        SchedulerState* scheduler = &s->Scheduler;
        scheduler->Frame++;
        scheduler->Time += seconds;
        scheduler->RealTime += realSeconds;
        WaitQueue due = scheduler->NextFrame;
        scheduler->NextFrame = due == WaitQueue.EvenFrame ? WaitQueue.OddFrame : WaitQueue.EvenFrame;
        TakeDue(s, &scheduler->Frames, scheduler->Frame, due);
        TakeDue(s, &scheduler->Timed, scheduler->Time, due);
        TakeDue(s, &scheduler->RealTimed, scheduler->RealTime, due);
        return due;
    }

    /// <summary>Takes the first of a list, or gives null.</summary>
    public static ObjectHeader* TakeFirst(SchedulerState* scheduler, WaitQueue queue)
    {
        ObjectHeader* o = ListOf(scheduler, queue)->First;
        if (o != null)
        {
            Remove(scheduler, o);
        }

        return o;
    }

    /// <summary>Keeps the results of a coroutine, whose references come counted. Without memory, releases them.</summary>
    public static bool TryKeep(ExecState* s, WaitState* wait, ulong* values, RegisterKind* kinds, int count)
    {
        DropValues(s, wait);
        if (count == 0)
        {
            return true;
        }

        var kept = (ulong*)Heap.Allocate(s, (long)count * sizeof(ulong));
        if (kept == null)
        {
            Release(s, values, kinds, count);
            return false;
        }

        new Span<ulong>(values, count).CopyTo(new Span<ulong>(kept, count));
        wait->Values = kept;
        wait->ValueKinds = kinds;
        wait->ValueCount = count;
        return true;
    }

    /// <summary>Frees what the scheduler added to a coroutine that is being destroyed.</summary>
    public static void Dispose(ExecState* s, WaitState* wait)
    {
        ForgetAwaited(s, wait);
        DropValues(s, wait);
        Heap.Release(s, (ulong)wait->Exception);
        wait->Exception = null;
    }

    private static void DropValues(ExecState* s, WaitState* wait)
    {
        if (wait->Values != null)
        {
            ulong* values = wait->Values;
            wait->Values = null;
            Release(s, values, wait->ValueKinds, wait->ValueCount);
            Heap.Free(s, values, (long)wait->ValueCount * sizeof(ulong));
        }
    }

    private static void Release(ExecState* s, ulong* values, RegisterKind* kinds, int count)
    {
        for (int i = 0; i < count; i++)
        {
            switch (kinds[i])
            {
                case RegisterKind.Ref:
                    Heap.Release(s, values[i]);
                    break;
                case RegisterKind.Weak:
                    Heap.WeakRelease(s, values[i]);
                    break;
            }
        }
    }

    private static void ForgetAwaited(ExecState* s, WaitState* wait)
    {
        while (wait->Awaited != null)
        {
            Forget(s, wait, wait->Awaited);
        }
    }

    private static void Forget(ExecState* s, WaitState* wait, WaitNode* node)
    {
        if (node->LaterAwaited == null)
        {
            wait->Awaited = node->NextAwaited;
        }
        else
        {
            node->LaterAwaited->NextAwaited = node->NextAwaited;
        }

        if (node->NextAwaited != null)
        {
            node->NextAwaited->LaterAwaited = node->LaterAwaited;
        }

        WaitState* target = StateOf(node->Target);
        if (node->Previous == null)
        {
            target->FirstWaiter = node->Next;
        }
        else
        {
            node->Previous->Next = node->Next;
        }

        if (node->Next == null)
        {
            target->LastWaiter = node->Previous;
        }
        else
        {
            node->Next->Previous = node->Previous;
        }

        ObjectHeader* o = node->Target;
        Heap.Free(s, node, sizeof(WaitNode));
        Heap.Release(s, (ulong)o);
    }

    // ---- Lists ----

    private static CoroutineList* ListOf(SchedulerState* scheduler, WaitQueue queue) => &scheduler->None + (int)queue;

    private static void Append(SchedulerState* scheduler, WaitQueue queue, ObjectHeader* o)
    {
        CoroutineList* list = ListOf(scheduler, queue);
        WaitState* wait = StateOf(o);
        wait->Queue = queue;
        wait->Next = null;
        wait->Previous = list->Last;
        if (list->Last == null)
        {
            list->First = o;
        }
        else
        {
            StateOf(list->Last)->Next = o;
        }

        list->Last = o;
        scheduler->HasWork |= queue is WaitQueue.Woken or WaitQueue.Failed;
    }

    /// <summary>Takes a coroutine out of the queue where it waits, if any.</summary>
    private static void Remove(SchedulerState* scheduler, ObjectHeader* o)
    {
        WaitState* wait = StateOf(o);
        WaitQueue queue = wait->Queue;
        wait->Queue = WaitQueue.None;
        if (queue == WaitQueue.None)
        {
            return;
        }

        if (queue >= WaitQueue.Frames)
        {
            RemoveFromHeap(HeapOf(scheduler, queue), o);
            return;
        }

        CoroutineList* list = ListOf(scheduler, queue);
        if (wait->Previous == null)
        {
            list->First = wait->Next;
        }
        else
        {
            StateOf(wait->Previous)->Next = wait->Next;
        }

        if (wait->Next == null)
        {
            list->Last = wait->Previous;
        }
        else
        {
            StateOf(wait->Next)->Previous = wait->Previous;
        }
    }

    // ---- Pairing heaps ----

    private static ObjectHeader** HeapOf(SchedulerState* scheduler, WaitQueue queue) => &scheduler->Frames + (queue - WaitQueue.Frames);

    private static void Insert(SchedulerState* scheduler, WaitQueue queue, ObjectHeader* o, double now)
    {
        WaitState* wait = StateOf(o);
        wait->Queue = queue;
        wait->Due += now;
        wait->Order = scheduler->Order++;
        wait->Next = wait->Previous = wait->Child = null;
        ObjectHeader** root = HeapOf(scheduler, queue);
        *root = Meld(*root, o);
    }

    private static void TakeDue(ExecState* s, ObjectHeader** root, double now, WaitQueue due)
    {
        while (*root != null && StateOf(*root)->Due <= now)
        {
            ObjectHeader* o = *root;
            RemoveFromHeap(root, o);
            WaitState* wait = StateOf(o);
            ForgetAwaited(s, wait);
            wait->IsWoken = true;
            wait->Woken = -1;
            Append(&s->Scheduler, due, o);
        }
    }

    private static void RemoveFromHeap(ObjectHeader** root, ObjectHeader* o)
    {
        WaitState* wait = StateOf(o);
        ObjectHeader* rest = MeldAll(wait->Child);
        if (*root == o)
        {
            *root = rest;
            return;
        }

        WaitState* previous = StateOf(wait->Previous);
        if (previous->Child == o)
        {
            previous->Child = wait->Next;
        }
        else
        {
            previous->Next = wait->Next;
        }

        if (wait->Next != null)
        {
            StateOf(wait->Next)->Previous = wait->Previous;
        }

        *root = Meld(*root, rest);
    }

    /// <summary>Joins two heaps, whose roots have no siblings.</summary>
    private static ObjectHeader* Meld(ObjectHeader* a, ObjectHeader* b)
    {
        if (a == null || b == null)
        {
            return a == null ? b : a;
        }

        WaitState* first = StateOf(a);
        WaitState* second = StateOf(b);
        if (second->Due < first->Due || (second->Due == first->Due && second->Order < first->Order))
        {
            ObjectHeader* later = a;
            a = b;
            b = later;
            first = StateOf(a);
            second = StateOf(b);
        }

        second->Previous = a;
        second->Next = first->Child;
        if (first->Child != null)
        {
            StateOf(first->Child)->Previous = b;
        }

        first->Child = b;
        return a;
    }

    /// <summary>Joins the children of a root that is gone: in pairs, and then all, from the last pair to the first.</summary>
    private static ObjectHeader* MeldAll(ObjectHeader* child)
    {
        ObjectHeader* pairs = null;
        while (child != null)
        {
            ObjectHeader* first = child;
            ObjectHeader* second = StateOf(first)->Next;
            child = second == null ? null : StateOf(second)->Next;
            Detach(first);
            if (second != null)
            {
                Detach(second);
            }

            ObjectHeader* pair = Meld(first, second);
            StateOf(pair)->Next = pairs;
            pairs = pair;
        }

        ObjectHeader* root = null;
        while (pairs != null)
        {
            ObjectHeader* next = StateOf(pairs)->Next;
            Detach(pairs);
            root = Meld(root, pairs);
            pairs = next;
        }

        return root;

        static void Detach(ObjectHeader* o)
        {
            WaitState* wait = StateOf(o);
            wait->Next = null;
            wait->Previous = null;
        }
    }
}
