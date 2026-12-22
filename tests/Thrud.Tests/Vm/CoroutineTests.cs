using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Vm;

public sealed unsafe class CoroutineTests
{
    private const string Counter = """
        class Guard {
          x: i32
        }
        ; Yields n, n-1… 1 and returns 100. Each value sent is added to the next one.
        public co fn count(n: i32) -> (i32) {
          strong guard
          var v, extra
          New guard, Guard
          ZeroN extra, 1
        loop:
          Add32 v, n, extra
          Yield v, 1, 0
          Mov extra, v
          AddK32 n, n, -1
          JmpGtSK32 n, 0, loop
          LoadK32 v, 100
          Ret1 v
        }
        public fn start(n: i32) -> (ref) {
          strong c
          window 3
          LoadFunc w0, count
          ZeroN w1, 1
          Mov w2, n
          CoCreate c, w0, 1
          RefTake w0, c
          Ret1 w0
        }

        """;

    [Fact]
    public void ValuesTravelBothWays()
    {
        using var script = new Script(Counter + """
            public fn f(n: i32) -> (i32) {
              strong c
              var sum
              window 3
              Mov w0, n
              Call w0, start
              RefMove c, w0
              LoadK32 sum, 0
            loop:
              LoadK32 w0, 1000
              CoResume w0, c, 1
              MulK32 sum, sum, 2
              Add32 sum, sum, w1
              JmpIfNot w0, loop
              Ret1 sum
            }
            """);

        // 3, 1002, 1001, 100: the first value sent is lost, because no yield is waiting for it.
        Assert.Equal((((3ul * 2) + 1002) * 2 + 1001) * 2 + 100, script.Call("f", 3));
        script.AssertNoLeaks();
    }

    [Fact]
    public void TheHostResumes()
    {
        using var script = new Script(Counter);
        ulong coroutine = script.Call("start", 2);
        Span<ulong> results = stackalloc ulong[1];
        Assert.Equal(Status.Ok, script.Instance.Resume(coroutine, [], results, out bool isFinished));
        Assert.Equal((2ul, false), (results[0], isFinished));
        Assert.Equal(Status.Ok, script.Instance.Resume(coroutine, [5], results, out isFinished));
        Assert.Equal((6ul, false), (results[0], isFinished));
        Assert.Equal(Status.Ok, script.Instance.Resume(coroutine, [5], results, out isFinished));
        Assert.Equal((100ul, true), (results[0], isFinished));

        // It has ended: it cannot be resumed.
        Assert.Equal(Status.Exception, script.Instance.Resume(coroutine, [], results, out isFinished));
        ulong exception = script.Instance.TakeException();
        Assert.Equal("InvalidCoroutineException", script.Instance.TypeNameOf(exception));
        script.Instance.Release(exception);
        script.Instance.Release(coroutine);
        script.AssertNoLeaks();
    }

    [Fact]
    public void AbandonedCoroutinesReleaseWhatTheyHold()
    {
        using var script = new Script(Counter);
        ulong neverStarted = script.Call("start", 2), suspended = script.Call("start", 2);
        script.Instance.Resume(suspended, [], [], out _);
        script.Instance.Release(neverStarted);
        script.Instance.Release(suspended);
        script.AssertNoLeaks();
    }

    private const string Deep = """
        class Guard {
          x: i32
        }
        co fn dive(n: i32) -> (i32) {
          strong guard
          var a, b, c, d, e
          New guard, Guard
          JmpGtSK32 n, 0, deeper
          LoadK32 a, 7
          Yield a, 1, 0
          Ret1 n
        deeper:
          AddK32 w0, n, -1
          Call w0, dive
          Add32 n, n, w0
          Ret1 n
        }
        public fn start(n: i32) -> (ref) {
          strong c
          window 3
          LoadFunc w0, dive
          ZeroN w1, 1
          Mov w2, n
          CoCreate c, w0, 1
          RefTake w0, c
          Ret1 w0
        }

        """;

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(300)]
    [InlineData(5000)]
    public void StacksGrowAndSurviveSuspension(int depth)
    {
        using var script = new Script(Deep);
        ulong coroutine = script.Call("start", (uint)depth);
        Span<ulong> results = stackalloc ulong[1];
        Assert.Equal(Status.Ok, script.Instance.Resume(coroutine, [], results, out bool isFinished));
        Assert.Equal((7ul, false), (results[0], isFinished));
        Assert.Equal(Status.Ok, script.Instance.Resume(coroutine, [0], results, out isFinished));
        Assert.Equal(((ulong)depth * ((ulong)depth + 1) / 2, true), (results[0], isFinished));
        script.Instance.Release(coroutine);

        coroutine = script.Call("start", (uint)depth);
        script.Instance.Resume(coroutine, [], results, out _);
        script.Instance.Release(coroutine);
        script.AssertNoLeaks();
    }

    [Fact]
    public void RecursionHasALimitInsideToo()
    {
        using var script = new Script(Deep, new InstanceOptions { CallDepth = 200 });
        ulong coroutine = script.Call("start", 1000);
        Assert.Equal(Status.StackOverflow, script.Instance.Resume(coroutine, [], [], out bool isFinished));
        Assert.True(isFinished);
        script.Instance.Release(coroutine);
        script.AssertNoLeaks();
    }

    [Fact]
    public void ErrorsReachTheResumer()
    {
        using var script = new Script("""
            co fn fail(n: i32) {
              var zero
              Mov w0, n
              Yield w0, 1, 0
              LoadK32 zero, 0
              DivS32 n, n, zero
              Ret0
            }
            public fn f(n: i32) -> (i32) {
              strong c, e
              var states
              window 4
              LoadFunc w0, fail
              ZeroN w1, 1
              Mov w2, n
              CoCreate c, w0, 1
              LoadK32 states, 0
            start:
              CoResume w0, c, 0
              Jmp start
            end:
              Ret1 states
            handler:
              AddK32 states, states, 1
              JmpLtSK32 states, 3, start     ; the second and third times, because it has ended
              Ret1 states
              try start..end catch any -> handler, e
            }
            public fn leak(n: i32) {
              strong c
              window 3
              LoadFunc w0, fail
              ZeroN w1, 1
              Mov w2, n
              CoCreate c, w0, 1
              CoResume w0, c, 0
              CoResume w0, c, 0
              Ret0
            }
            """);
        Assert.Equal(3ul, script.Call("f", 1));
        string description = script.Fails("DivideByZeroException", "leak", 1);
        Assert.Contains("at test.fail", description, StringComparison.Ordinal);
        Assert.Contains("at test.leak", description, StringComparison.Ordinal);
        script.AssertNoLeaks();
    }

    [Fact]
    public void ReferencesSurviveInsideACoroutine()
    {
        using var script = new Script("""
            class Env {
              text: ref
            }
            co fn speak(a: ref) -> (ref) {
              strong s, t
              var env
              Yield w0, 0, 0
              LdEnv env
              LdFldRef t, env, Env.text
              Mov w0, a
              Mov w1, t
              CallIntrinsic w0, string.concat
              RefMove s, w0
              RefTake w0, s
              Ret1 w0
            }
            public fn f() -> (ref) {
              strong c, text, env
              window 4
              LoadStr text, "hola "
              New env, Env
              StFldRef text, env, Env.text
              RefRelease text
              LoadK32 w0, 42
              CallIntrinsic w0, string.from_i32
              RefMove text, w0
              LoadFunc w0, speak
              Mov w1, env
              Mov w2, text
              CoCreate c, w0, 1
              RefRelease env
              RefRelease text
              CoResume w0, c, 0
              CoResume w0, c, 0
              RefMove text, w1
              RefTake w0, text
              Ret1 w0
            }
            """);
        Assert.Equal("42hola ", script.CallString("f"));
        script.AssertNoLeaks();
    }

    private const string Cancelled = """
        import type std.Exception
        global log: i32
        public fn note(x: i32) {
          var v
          LdGlob32 v, log
          MulK32 v, v, 10
          Add32 v, v, x
          StGlob32 v, log
          Ret0
        }
        ; Two nested calls, each with a finally that notes its number. The inner one also has a catch, which a
        ; cancellation does not reach.
        co fn inner(what: i32) {
          strong e
          var zero
          window 3
        start:
          Yield w0, 0, 0
        end:
          Ret0
        caught:
          LoadK32 w0, 9
          Call w0, note
          Ret0
        cleanup:
          LoadK32 w0, 1
          Call w0, note
          JmpEqK32 what, 1, fails
          JmpEqK32 what, 2, waits
          Rethrow e
        fails:
          LoadK32 zero, 0
          DivS32 zero, what, zero
          Rethrow e
        waits:
          Yield w0, 0, 0
          Rethrow e
          try start..end catch Exception -> caught, e
          try start..end catch any -> cleanup, e
        }
        co fn outer(what: i32) {
          strong e
          window 3
        start:
          Mov w0, what
          Call w0, inner
        end:
          Ret0
        cleanup:
          LoadK32 w0, 2
          Call w0, note
          Rethrow e
          try start..end catch any -> cleanup, e
        }
        public fn f(what: i32, resumes: i32) -> (i32, i32) {
          strong c
          var v
          window 3
          LoadFunc w0, outer
          ZeroN w1, 1
          Mov w2, what
          CoCreate c, w0, 1
          JmpEqK32 resumes, 0, cancel
          CoResume w0, c, 0
        cancel:
          Mov w0, c
          CallIntrinsic w0, coroutine.cancel
          Mov w0, c
          CallIntrinsic w0, coroutine.cancel
          Mov w0, c
          CallIntrinsic w0, coroutine.state
          Mov w1, w0
          LdGlob32 v, log
          Mov w0, v
          Ret w0, 2
        }
        """;

    [Theory]
    [InlineData(1, 12)]
    [InlineData(0, 0)]
    public void CancellingRunsOnlyThePendingCleanup(int resumes, ulong log)
    {
        using var script = new Script(Cancelled);
        Span<ulong> results = stackalloc ulong[2];
        Assert.Equal(Status.Ok, script.Instance.Invoke(script.Instance.GetFunction("test", "f"), [0, (ulong)resumes], results));

        // Cancelling again does nothing.
        Assert.Equal((log, 2ul), (results[0], results[1]));
        script.AssertNoLeaks();
    }

    [Theory]
    [InlineData(1, "DivideByZeroException")]
    [InlineData(2, "InvalidCoroutineException")]
    public void AFailureOfTheCleanupReachesWhoCancels(int what, string exception)
    {
        using var script = new Script(Cancelled);
        script.Fails(exception, "f", (ulong)what, 1);
        script.AssertNoLeaks();
    }

    [Fact]
    public void ARunningCoroutineCannotBeCancelled()
    {
        using var script = new Script("""
            global own: ref
            co fn suicide() {
              var c
              window 1
              LdGlobRefB c, own
              Mov w0, c
              CallIntrinsic w0, coroutine.cancel
              Ret0
            }
            public fn f() {
              strong c
              window 3
              LoadFunc w0, suicide
              ZeroN w1, 1
              CoCreate c, w0, 0
              StGlobRef c, own
              CoResume w0, c, 0
              Ret0
            }
            """);
        script.Fails("InvalidCoroutineException", "f");
    }

    private static Status CallBack(HostContext* context, ulong* window)
    {
        Instance instance = context->Instance;
        return instance.Invoke(instance.GetFunction("test", "inner"), [], []);
    }

    [Fact]
    public void CannotSuspendAcrossTheHost()
    {
        var runtime = new ThrudRuntime();
        runtime.Register("game", "call_back", "()", &CallBack);
        using var script = new Script("""
            import host game.call_back()
            public co fn inner() {
              Yield w0, 0, 0
              Ret0
            }
            co fn outer() {
              CallHost w0, call_back
              Ret0
            }
            public fn f() {
              strong c
              window 2
              LoadFunc w0, outer
              ZeroN w1, 1
              CoCreate c, w0, 0
              CoResume w0, c, 0
              Ret0
            }
            """, runtime: runtime);
        script.Fails("InvalidCoroutineException", "inner");
        script.Fails("InvalidCoroutineException", "f");
        script.AssertNoLeaks();
    }

    [Fact]
    public void CoroutinesResumeOtherCoroutines()
    {
        using var script = new Script(Counter + """
            co fn outer(n: i32) -> (i32) {
              strong c
              var sum
              window 3
              Mov w0, n
              Call w0, start
              RefMove c, w0
              LoadK32 sum, 0
            loop:
              LoadK32 w0, 0
              CoResume w0, c, 1
              Add32 sum, sum, w1
              Mov n, w0
              Yield w0, 2, 0
              JmpIfNot n, loop
              Ret1 sum
            }
            public fn f(n: i32) -> (i32) {
              strong c
              window 4
              LoadFunc w0, outer
              ZeroN w1, 1
              Mov w2, n
              CoCreate c, w0, 1
            loop:
              CoResume w0, c, 0
              JmpIfNot w0, loop
              Ret1 w1
            }
            """);
        Assert.Equal(3ul + 2 + 1 + 100, script.Call("f", 3));
        script.AssertNoLeaks();
    }

    [Fact]
    public void WeakParametersStayValid()
    {
        using var script = new Script("""
            class Guard {
              x: i32
            }
            co fn is_gone(target: weak) -> (bool) {
              strong t
              Yield w0, 0, 0
              WeakUpgrade t, target
              IsNull w0, t
              Ret1 w0
            }
            public fn f() -> (bool) {
              strong c, guard, other
              weak target
              window 3
              New guard, Guard
              WeakFromRef target, guard
              LoadFunc w0, is_gone
              ZeroN w1, 1
              Mov w2, target
              CoCreate c, w0, 1
              CoResume w0, c, 0
              WeakRelease target
              RefRelease guard
              New other, Guard              ; would take the memory of the first one if it were free
              CoResume w0, c, 0
              Ret1 w1
            }
            """);
        Assert.Equal(1ul, script.Call("f"));
        script.AssertNoLeaks();
    }
}
