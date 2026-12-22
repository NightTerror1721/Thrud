using System.Collections.Concurrent;
using System.Diagnostics;
using Thrud.Runtime;

namespace Thrud.Jit;

/// <summary>
/// Compiles functions one after another, in a thread of the pool that only has work while there are some, so that the
/// game never waits for the JIT.
/// </summary>
internal sealed unsafe class BackgroundCompiler : IThreadPoolWorkItem
{
    private readonly ConcurrentQueue<(Instance Instance, nint Function)> _requests = [];
    private int _isRunning;

    /// <remarks>Without locks: the thread of the game must not wait for one that runs with less priority.</remarks>
    public void Add(Instance instance, RuntimeFunction* function)
    {
        _requests.Enqueue((instance, (nint)function));
        Start();
    }

    public void Execute()
    {
        // The threads of the game go first when there are not enough processors for all.
        Thread thread = Thread.CurrentThread;
        ThreadPriority priority = thread.Priority;
        thread.Priority = ThreadPriority.BelowNormal;
        try
        {
            while (_requests.TryDequeue(out (Instance Instance, nint Function) request))
            {
                try
                {
                    IlTranslator.CompileNow(request.Instance, (RuntimeFunction*)request.Function);
                }
                catch (Exception e)
                {
                    // Here it would close the game, and the function works on the interpreter.
                    Debug.Fail(e.ToString());
                }
            }
        }
        finally
        {
            thread.Priority = priority;
        }

        Volatile.Write(ref _isRunning, 0);
        Interlocked.MemoryBarrier();
        if (!_requests.IsEmpty)
        {
            // Added after the last look at the queue, when this thread still seemed to be running.
            Start();
        }
    }

    private void Start()
    {
        if (Interlocked.Exchange(ref _isRunning, 1) == 0)
        {
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
        }
    }
}
