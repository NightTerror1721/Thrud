using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Vm;

public sealed unsafe class SchedulerTests
{
    /// <summary><c>log(n)</c> adds a digit to a global, which <c>read</c> gives and clears.</summary>
    private const string Log = """
        class Guard {
          x: i32
        }
        global steps: i32
        global task: ref
        fn log(n: i32) {
          var v
          LdGlob32 v, steps
          MulK32 v, v, 10
          Add32 v, v, n
          StGlob32 v, steps
          Ret0
        }
        public fn read() -> (i32) {
          var v, zero
          LdGlob32 v, steps
          ZeroN zero, 1
          StGlob32 zero, steps
          Ret1 v
        }

        """;

    /// <summary>A function that starts a <c>co fn</c> with a number.</summary>
    private static string Starts(string function) => $$"""
        public fn start_{{function}}(n: i32) {
          strong c
          window 3
          LoadFunc w0, {{function}}
          ZeroN w1, 1
          Mov w2, n
          CoCreate c, w0, 1
          Mov w0, c
          CallIntrinsic w0, coroutine.start
          Ret0
        }

        """;

    [Fact]
    public void AStartedCoroutineRunsAFrameAtATime()
    {
        using var script = new Script(Log + """
            co fn walk(n: i32) {
              strong guard
              window 1
              New guard, Guard
            loop:
              Mov w0, n
              Call w0, log
              Yield w0, 0, 0
              AddK32 n, n, -1
              JmpGtSK32 n, 0, loop
              Ret0
            }

            """ + Starts("walk"));
        script.Call("start_walk", 3);
        Assert.Equal(3ul, script.Call("read"));
        script.Frame();
        script.Frame();
        Assert.Equal(21ul, script.Call("read"));
        script.Frame();
        script.Frame();
        Assert.Equal(0ul, script.Call("read"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void TimeAndOrder()
    {
        // Each waits for its number of seconds, frames or real seconds, and then notes it.
        const string Wait = """
            co fn {0}(n: i32) {
              var t
              window 1
              {1}
              CallIntrinsic w0, coroutine.wait_{2}
              Yield w0, 0, 0
              Mov w0, n
              Call w0, log
              Ret0
            }

            """;
        string Waiter(string name, string request, string load) => Wait.Replace("{0}", name).Replace("{1}", load).Replace("{2}", request);
        using var script = new Script(Log
            + Waiter("time", "time", "ConvS32ToF64 w0, n") + Starts("time")
            + Waiter("real", "real_time", "ConvS32ToF64 w0, n") + Starts("real")
            + Waiter("frames", "frames", "Mov w0, n") + Starts("frames"));
        foreach (uint n in (uint[])[4, 2, 3, 1, 2, 5, 9, 6])
        {
            script.Call("start_time", n);
        }

        script.Frame();
        Assert.Equal(1ul, script.Call("read"));
        script.Frame(0);
        Assert.Equal(0ul, script.Call("read"));
        script.Frame(3);
        Assert.Equal(2234ul, script.Call("read"));
        script.Frame(5);
        Assert.Equal(569ul, script.Call("read"));

        script.Call("start_real", 2);
        script.Call("start_frames", 3);
        script.Call("start_frames", 1);
        script.Call("start_time", 0);
        script.Call("start_frames", unchecked((uint)-7));
        script.Frame(0, 0.5);
        Assert.Equal(100u - 7, (uint)script.Call("read"));
        script.Frame(0, 1.5);
        Assert.Equal(2ul, script.Call("read"));
        script.Frame(0, 0);
        Assert.Equal(3ul, script.Call("read"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void ManyTimersComeInOrder()
    {
        using var script = new Script(Log + """
            global wrong: i32
            co fn sleep(n: i32) {
              var last
              window 1
              ConvS32ToF64 w0, n
              CallIntrinsic w0, coroutine.wait_time
              Yield w0, 0, 0
              LdGlob32 last, steps
              JmpLeS32 last, n, good
              LoadK32 last, 1
              StGlob32 last, wrong
            good:
              StGlob32 n, steps
              Ret0
            }
            public fn is_wrong() -> (i32) {
              var v
              LdGlob32 v, wrong
              Ret1 v
            }

            """ + Starts("sleep"));
        var random = new Random(5);
        for (int i = 0; i < 500; i++)
        {
            script.Call("start_sleep", (ulong)random.Next(1, 100));
        }

        for (int i = 1; i <= 10; i++)
        {
            script.Frame(10);
            Assert.InRange(script.Call("read"), (ulong)((i - 1) * 10), (ulong)(i * 10));
        }

        Assert.Equal(0ul, script.Call("is_wrong"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void AnExceptionThatNobodySeesGoesToTheHost()
    {
        using var script = new Script(Log + """
            co fn fail(n: i32) {
              strong guard
              var zero
              window 1
              New guard, Guard
              ZeroN zero, 1
            loop:
              JmpEqK32 n, 0, now
              AddK32 n, n, -1
              Yield w0, 0, 0
              Jmp loop
            now:
              DivS32 zero, n, zero
              Ret0
            }

            """ + Starts("fail"));
        script.Call("start_fail", 0);
        Assert.StartsWith("DivideByZeroException", Assert.Single(script.Failures));
        script.Call("start_fail", 1);
        Assert.Single(script.Failures);
        script.Frame();
        Assert.Equal(2, script.Failures.Count);
        script.AssertNoLeaks();
    }

    [Fact]
    public void TheBudgetIsForEachStretch()
    {
        using var script = new Script(Log + """
            co fn spin(n: i32) {
              var i
              window 1
              Yield w0, 0, 0
              LoadK32 i, 0
            loop:
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              Mov w0, n
              LoadK32 w0, 1
              Call w0, log
              Ret0
            }

            """ + Starts("spin"), new InstanceOptions { InstructionBudget = 10_000 });
        script.Call("start_spin", 2_000);
        script.Call("start_spin", 100_000);
        script.Call("start_spin", 2_000);
        script.Frame();
        Assert.Equal(11ul, script.Call("read"));
        Assert.Contains("BudgetExhausted", Assert.Single(script.Failures));
        script.AssertNoLeaks();
    }

    [Fact]
    public void OnlyTheSchedulerResumesItsCoroutines()
    {
        using var script = new Script(Log + """
            public co fn wait_twice(n: i32) -> (i32) {
              window 1
              Yield w0, 0, 0
              Yield w0, 0, 0
              Ret1 n
            }
            public co fn gives() {
              var v
              LoadK32 v, 1
              Yield v, 1, 0
              Ret0
            }
            public co fn wait_alone() {
              window 1
              LoadK64 w0, 0
              CallIntrinsic w0, coroutine.wait_time
              Ret0
            }
            public fn state(c: ref) -> (i32) {
              window 1
              Mov w0, c
              CallIntrinsic w0, coroutine.outcome
              Ret1 w0
            }
            public fn cancel(c: ref) {
              window 1
              Mov w0, c
              CallIntrinsic w0, coroutine.cancel
              Ret0
            }
            public fn again(c: ref) {
              window 1
              Mov w0, c
              CallIntrinsic w0, coroutine.start
              Ret0
            }

            """);
        Instance instance = script.Instance;
        Assert.Equal(Status.Ok, instance.Start(instance.GetFunction("test", "wait_twice"), [7], out ulong coroutine));
        Assert.Equal(0ul, script.Call("state", coroutine));
        Assert.Equal(Status.Exception, instance.Resume(coroutine, [], [], out _));
        Assert.Equal("InvalidCoroutineException", instance.TypeNameOf(Taken()));
        script.Fails("InvalidCoroutineException", "again", coroutine);
        instance.RunFrame(1, 1);
        Assert.Equal(0ul, script.Call("state", coroutine));
        instance.RunFrame(1, 1);
        Assert.Equal(1ul, script.Call("state", coroutine));
        instance.Release(coroutine);

        // It yields values, which are for nobody, and one that asks for a wait without being of the scheduler.
        Assert.Equal(Status.Ok, instance.Start(instance.GetFunction("test", "gives"), [], out coroutine));
        Assert.StartsWith("InvalidCoroutineException", Assert.Single(script.Failures));
        Assert.Equal(2ul, script.Call("state", coroutine));
        instance.Release(coroutine);
        script.Fails("InvalidCoroutineException", "wait_alone");
        script.AssertNoLeaks();

        ulong Taken()
        {
            ulong exception = instance.TakeException();
            instance.ReleaseDeferred(exception);
            return exception;
        }
    }

    /// <summary>
    /// <c>job</c> waits as it is told, inside a <c>finally</c> that logs 9 and then fails if it is told to, and
    /// <c>watch</c> waits for it and logs how it ended.
    /// </summary>
    private const string Jobs = Log + """
        co fn job(n: i32) {
          strong c
          strong e
          var v
          window 1
        start:
          CallIntrinsic w0, coroutine.current
          RefMove c, w0
          StGlobRef c, task
          JmpEqK32 n, 0, next
          JmpEqK32 n, 1, time
          JmpEqK32 n, 3, own
          LoadK32 w0, 5
          CallIntrinsic w0, coroutine.wait_frames
          Jmp next
        time:
          LoadK32 v, 2
          ConvS32ToF64 w0, v
          CallIntrinsic w0, coroutine.wait_time
          Jmp next
        own:
          LdGlobRef c, task
          Mov w0, c
          CallIntrinsic w0, coroutine.cancel
          LoadK32 w0, 4
          Call w0, log
        next:
          Yield w0, 0, 0
        end:
          LoadK32 w0, 7
          Call w0, log
          Ret0
        cleanup:
          LoadK32 w0, 9
          Call w0, log
          LoadK32 v, 0
          JmpNeK32 n, 2, done
          DivS32 v, n, v
        done:
          Rethrow e
          try start..end catch any -> cleanup, e
        }
        co fn watch(n: i32) {
          strong c
          window 1
          LdGlobRef c, task
          Mov w0, c
          CallIntrinsic w0, coroutine.await
          LoadK32 w0, 0
          CallIntrinsic w0, coroutine.wait_ends
          JmpEqK32 w0, 0, ended
          Yield w0, 0, 0
        ended:
          LdGlobRef c, task
          Mov w0, c
          CallIntrinsic w0, coroutine.outcome
          Call w0, log
          Ret0
        }
        public fn cancel() {
          strong c
          window 1
          LdGlobRef c, task
          Mov w0, c
          CallIntrinsic w0, coroutine.cancel
          LoadK32 w0, 1
          Call w0, log
          Ret0
        }
        public fn clear() {
          var zero
          ZeroN zero, 1
          StGlobRef zero, task
          Ret0
        }

        """;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void CancellingOneThatWaitsRunsItsCleanupAndWakesWhoWaitsForIt(int wait)
    {
        using var script = new Script(Jobs + Starts("job") + Starts("watch"));
        script.Call("start_job", (ulong)wait);
        script.Call("start_watch", 0);
        script.Call("cancel");

        // Its cleanup, what follows the cancellation, and then the one that waited: it was cancelled.
        Assert.Equal(913ul, script.Call("read"));
        script.Call("cancel");
        for (int i = 0; i < 6; i++)
        {
            script.Frame();
        }

        Assert.Equal(1ul, script.Call("read"));
        script.Call("clear");
        Assert.Empty(script.Failures);
        script.AssertNoLeaks();
    }

    [Fact]
    public void OneThatCancelsItselfGoesOnUntilItsNextWait()
    {
        using var script = new Script(Jobs + Starts("job") + Starts("watch"));
        script.Call("start_job", 3);
        script.Call("start_watch", 0);
        Assert.Equal(493ul, script.Call("read"));
        script.Frame();
        Assert.Equal(0ul, script.Call("read"));
        script.Call("clear");
        Assert.Empty(script.Failures);
        script.AssertNoLeaks();
    }

    [Fact]
    public void WhatTheCleanupThrowsIsForWhoeverCancels()
    {
        using var script = new Script(Jobs + Starts("job") + Starts("watch"));
        script.Call("start_job", 2);
        script.Call("start_watch", 0);
        script.Fails("DivideByZeroException", "cancel");
        Assert.Equal(93ul, script.Call("read"));
        script.Call("clear");
        Assert.Empty(script.Failures);
        script.AssertNoLeaks();
    }

    [Fact]
    public void RunningAFrameDoesNotAllocateManagedMemory()
    {
        using var script = new Script(Log + """
            co fn walk(n: i32) {
              var one
              window 1
              LoadK32 one, 1
            loop:
              ConvS32ToF64 w0, one
              CallIntrinsic w0, coroutine.wait_time
              Yield w0, 0, 0
              Yield w0, 0, 0
              AddK32 n, n, -1
              JmpGtSK32 n, 0, loop
              Ret0
            }

            """ + Starts("walk"));
        script.Call("start_walk", 2_000);
        script.Call("start_walk", 2_000);
        Instance instance = script.Instance;
        Frames(1_000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Frames(1_000);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        void Frames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                instance.RunFrame(1, 1);
            }
        }
    }
}
