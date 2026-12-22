using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Thrud.Runtime;

namespace Thrud.Jit;

/// <summary>
/// Compiles functions one after another, in a thread of the pool that only has work while there are some, so that the
/// game never waits for the JIT.
/// </summary>
internal sealed unsafe class BackgroundCompiler : IThreadPoolWorkItem
{
    private readonly Queue<(Instance Instance, nint Function)> _requests = [];
    private bool _isRunning;

    public void Add(Instance instance, RuntimeFunction* function)
    {
        lock (_requests)
        {
            _requests.Enqueue((instance, (nint)function));
            if (_isRunning)
            {
                return;
            }

            _isRunning = true;
        }

        ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
    }

    public void Execute()
    {
        // The threads of the game go first when there are not enough processors for all.
        Thread thread = Thread.CurrentThread;
        ThreadPriority priority = thread.Priority;
        thread.Priority = ThreadPriority.BelowNormal;
        try
        {
            while (Next(out Instance? instance, out RuntimeFunction* function))
            {
                try
                {
                    IlTranslator.CompileNow(instance, function);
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
    }

    private bool Next([NotNullWhen(true)] out Instance? instance, out RuntimeFunction* function)
    {
        lock (_requests)
        {
            _isRunning = _requests.TryDequeue(out (Instance Instance, nint Function) request);
            instance = request.Instance;
            function = (RuntimeFunction*)request.Function;
            return _isRunning;
        }
    }
}
