using Thrud.Compiler.Assembly;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Vm;

public sealed unsafe class CallTests
{
    private const string Fib = """
        public fn fib(n: i32) -> (i32) {
          var a
          JmpGeSK32 n, 2, more
          Ret1 n
        more:
          AddK32 w0, n, -1
          Call w0, fib
          Mov a, w0
          AddK32 w0, n, -2
          Call w0, fib
          Add32 a, a, w0
          Ret1 a
        }

        """;

    [Fact]
    public void Recursion()
    {
        using var script = new Script(Fib);
        Assert.Equal(6765ul, script.Call("fib", 20));
    }

    [Fact]
    public void SeveralResults()
    {
        using var script = new Script("""
            fn divide(a: i32, b: i32) -> (i32, i32) {
              var q, m
              DivS32 q, a, b
              RemS32 m, a, b
              Ret q, 2
            }
            public fn f(a: i32, b: i32) -> (i32) {
              Mov w0, a
              Mov w1, b
              Call w0, divide
              MulK32 w0, w0, 100
              Add32 w0, w0, w1
              Ret1 w0
            }
            """);
        Assert.Equal(302ul, script.Call("f", 17, 5));
    }

    [Fact]
    public void EndlessRecursionIsStopped()
    {
        const string Text = """
            class C {
              x: i32
            }
            public fn f() {
              strong c
              New c, C
              Call w0, f
              Ret0
            }
            """;
        using var byDepth = new Script(Text, new InstanceOptions { CallDepth = 100 });
        Assert.Equal(Status.StackOverflow, byDepth.TryCall("f", out _));
        byDepth.AssertNoLeaks();
        using var bySize = new Script(Text, new InstanceOptions { StackBytes = 1024 });
        Assert.Equal(Status.StackOverflow, bySize.TryCall("f", out _));
        Assert.Equal("test.f", bySize.Instance.LastTrap.Function);
        bySize.AssertNoLeaks();
    }

    [Theory]
    [InlineData("Jmp loop")]
    [InlineData("JmpEq32 a, a, loop")]
    [InlineData("AddK32 a, a, 1\nJmpIfNot b, loop")]
    [InlineData("Call w0, nothing\nJmp loop")]
    public void EndlessLoopsAreStopped(string loop)
    {
        using var script = new Script($$"""
            fn nothing() {
              Ret0
            }
            public fn f() {
              var a, b
              ZeroN a, 2
            loop:
              {{loop}}
              Ret0
            }
            """, new InstanceOptions { InstructionBudget = 10_000 });
        Assert.Equal(Status.BudgetExhausted, script.TryCall("f", out _));
        Assert.Equal(Status.BudgetExhausted, script.Instance.LastTrap.Status);

        // Each call from the host starts with the whole budget.
        Assert.Equal(Status.BudgetExhausted, script.TryCall("f", out _));
    }

    [Fact]
    public void TheBudgetChargesLoopBodiesAndCalls()
    {
        using var script = new Script("""
            fn nothing() {
              Ret0
            }
            public fn f(n: i32) {
            loop:
              Call w0, nothing
              AddK32 n, n, -1
              JmpGtSK32 n, 0, loop
              Ret0
            }
            """, new InstanceOptions { InstructionBudget = 1000 });
        script.Call("f", 10);

        // Ten calls at 4, and nine jumps back over 3 instructions.
        Assert.Equal(1000 - 40 - 27, script.Instance.RemainingBudget);
    }

    [Fact]
    public void MemoryLimitStopsTheScript()
    {
        using var script = new Script("""
            array Bytes = u8
            array Refs = ref
            public fn big() {
              strong a
              var n
              LoadK32 n, 10000000
              NewArray a, n, Bytes
              Ret0
            }
            public fn f(n: i32, size: i32) {
              strong a, b
              var zero
              ZeroN zero, 1
            loop:
              NewArray b, size, Refs
              StElemRef a, b, zero
              RefMove a, b
              AddK32 n, n, -1
              JmpGtSK32 n, 0, loop
              Ret0
            }
            """, new InstanceOptions { HeapBytes = 1024 * 1024 });
        Assert.Equal(Status.OutOfMemory, script.TryCall("big", out _));
        Assert.Equal(Status.OutOfMemory, script.TryCall("f", out _, 1_000_000, 10));
        script.AssertNoLeaks();

        // Most of the limit in one size after another: the pages of the first one must come back.
        foreach (uint size in (uint[])[2, 10, 60, 150, 400])
        {
            script.Call("f", 600_000 / (16 + (size * 8)), size);
        }

        script.AssertNoLeaks();
    }

    [Fact]
    public void InvokeDoesNotAllocateManagedMemory()
    {
        using var script = new Script(Fib);
        FunctionHandle fib = script.Instance.GetFunction("test", "fib", "(i32) -> (i32)");
        Span<ulong> results = stackalloc ulong[1];
        // On the stack: without optimizations, the compiler builds [5] as a new array on every call.
        Span<ulong> arguments = stackalloc ulong[1];
        arguments[0] = 5;
        script.Instance.Invoke(fib, arguments, results);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            script.Instance.Invoke(fib, arguments, results);
        }

        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        Assert.Equal(5ul, results[0]);
    }

    [Fact]
    public void RejectsWrongCalls()
    {
        using var script = new Script(Fib);
        using var other = new Script(Fib);
        FunctionHandle fib = script.Instance.GetFunction("test", "fib");
        Assert.True(script.Instance.GetFunction("test", "nope").IsNull);
        Assert.True(script.Instance.GetFunction("test", "fib", "(f32) -> (i32)").IsNull);
        Assert.Throws<ArgumentException>(() => script.Instance.Invoke(fib, [], new ulong[1]));
        Assert.Throws<ArgumentException>(() => script.Instance.Invoke(fib, [1], []));
        Assert.Throws<ArgumentException>(() => script.Instance.Invoke(default, [], []));
        Assert.Throws<ArgumentException>(() => other.Instance.Invoke(fib, [1], new ulong[1]));
    }

    // ---- Host functions ----

    private sealed class Game
    {
        public HandleTable<string> Creatures { get; } = new();

        public FunctionHandle Callback { get; set; }

        public int Calls { get; set; }
    }

    private static Status NameLength(HostContext* context, ulong* window)
    {
        var game = (Game)context->UserData!;
        game.Calls++;
        if (game.Creatures.Get(window[0]) is not { } name)
        {
            return Status.InvalidHandle;
        }

        window[0] = (uint)name.Length;
        return Status.Ok;
    }

    private static Status Fail(HostContext* context, ulong* window) => window[0] switch
    {
        0 => context->Fail("no puede ser"),
        1 => throw new InvalidOperationException("roto"),
        _ => context->Throw(context->Instance.CreateString("cualquier objeto")),
    };

    private static Status CallBack(HostContext* context, ulong* window)
    {
        var game = (Game)context->UserData!;
        Span<ulong> results = stackalloc ulong[1];
        Status status = context->Instance.Invoke(game.Callback, [window[0]], results);
        window[0] = results[0];
        return status;
    }

    private static Status Swallow(HostContext* context, ulong* window)
    {
        context->Instance.Invoke(((Game)context->UserData!).Callback, [window[0]], stackalloc ulong[1]);
        return Status.Ok;
    }

    private static Script CreateHosted(string text, Game game, InstanceOptions? options = null)
    {
        var runtime = new ThrudRuntime();
        runtime.Register("game", "name_length", "(handle) -> (i32)", &NameLength);
        runtime.Register("game", "fail", "(i32) -> ()", &Fail);
        runtime.Register("game", "call_back", "(i32) -> (i32)", &CallBack);
        runtime.Register("game", "swallow", "(i32) -> ()", &Swallow);
        return new Script(text, (options ?? new InstanceOptions()) with { UserData = game }, runtime);
    }

    [Fact]
    public void HostFunctionsAndHandles()
    {
        var game = new Game();
        using Script script = CreateHosted("""
            import host game.name_length(handle) -> (i32)
            public fn f(creature: handle) -> (i32) {
              Mov w0, creature
              CallHost w0, name_length
              AddK32 w0, w0, 1
              Ret1 w0
            }
            public fn value(creature: handle) -> (i32) {
              var fp, fe
              window 1
              LoadHostFunc fp, name_length
              ZeroN fe, 1
              Mov w0, creature
              CallFunc w0, fp
              Ret1 w0
            }
            """, game);
        ulong goblin = game.Creatures.Add("goblin");
        Assert.Equal(7ul, script.Call("f", goblin));
        Assert.Equal(6ul, script.Call("value", goblin));
        Assert.True(game.Creatures.Remove(goblin));
        ulong ogre = game.Creatures.Add("ogre");
        Assert.Equal((uint)goblin, (uint)ogre);
        script.Fails("InvalidHandleException", "f", goblin);
        script.Fails("InvalidHandleException", "f", 0);
        Assert.Equal(5ul, script.Call("f", ogre));
        Assert.Equal(5, game.Calls);
        script.AssertNoLeaks();
    }

    [Fact]
    public void HostErrorsBecomeExceptions()
    {
        using Script script = CreateHosted("""
            import host game.fail(i32) -> ()
            public fn f(x: i32) {
              Mov w0, x
              CallHost w0, fail
              Ret0
            }
            """, new Game());
        Assert.StartsWith("HostException: no puede ser\n  at test.f, line 5", script.Fails("HostException", "f", 0), StringComparison.Ordinal);
        Assert.StartsWith("HostException (System.InvalidOperationException): roto", script.Fails("HostException", "f", 1), StringComparison.Ordinal);
        script.Fails("ascii_string", "f", 2);
        script.AssertNoLeaks();
    }

    [Fact]
    public void ScriptsAndHostCanCallEachOther()
    {
        var game = new Game();
        using Script script = CreateHosted("""
            import host game.call_back(i32) -> (i32)
            import host game.swallow(i32) -> ()
            class Guard {
              x: i32
            }
            ; factorial, with every other call through the host
            public fn fact(n: i32) -> (i32) {
              strong guard
              New guard, Guard
              JmpGtSK32 n, 1, more
              LoadK32 n, 1
              Ret1 n
            more:
              AddK32 w0, n, -1
              CallHost w0, call_back
              Mul32 n, n, w0
              Ret1 n
            }
            public fn fail(n: i32) -> (i32) {
              strong guard
              New guard, Guard
              JmpGtSK32 n, 0, more
              DivS32 n, n, n
            more:
              AddK32 w0, n, -1
              CallHost w0, call_back
              Ret1 w0
            }
            public fn spin(n: i32) -> (i32) {
            loop:
              Jmp loop
            }
            public fn evade(n: i32) -> (i32) {
            loop:
              Mov w0, n
              CallHost w0, swallow
              Jmp loop
            }
            """, game, new InstanceOptions { InstructionBudget = 100_000 });
        game.Callback = script.Instance.GetFunction("test", "fact");
        Assert.Equal(3628800ul, script.Call("fact", 10));

        // Too many levels would exhaust the .NET stack, so they count as a stack overflow.
        Assert.Equal(Status.StackOverflow, script.TryCall("fact", out _, 1000));

        game.Callback = script.Instance.GetFunction("test", "fail");
        string description = script.Fails("DivideByZeroException", "fail", 5);
        Assert.Contains("Division by zero", description, StringComparison.Ordinal);

        // A host that ignores the error does not give the script more budget.
        game.Callback = script.Instance.GetFunction("test", "spin");
        Assert.Equal(Status.BudgetExhausted, script.TryCall("evade", out _, 1));
        script.AssertNoLeaks();
    }

    [Fact]
    public void MissingOrForbiddenImportsFailTheLoad()
    {
        const string Text = """
            module m
            import host game.fail(i32) -> ()
            fn f() {
              Ret0
            }
            """;
        using ThrudModule module = Assembler.Assemble(Text);
        using ThrudModule wrong = Assembler.Assemble(Text.Replace("i32", "f32", StringComparison.Ordinal));
        Assert.Throws<ModuleLoadException>(() => new ThrudRuntime().CreateInstance().Load(module));

        var runtime = new ThrudRuntime();
        runtime.Register("game", "fail", "(i32)", &Fail);
        Assert.Equal(Status.Ok, runtime.CreateInstance().Load(module));
        Assert.Throws<ModuleLoadException>(() => runtime.CreateInstance().Load(wrong));
        var options = new InstanceOptions { AllowedHostModules = new HashSet<string> { "other" } };
        Assert.Throws<ModuleLoadException>(() => runtime.CreateInstance(options).Load(module));
        Assert.Throws<InvalidOperationException>(() => runtime.Register("game", "late", "()", &Fail));
    }

    // ---- Debugging ----

    [Fact]
    public void BreakpointsStopAndThenRunTheOriginalInstruction()
    {
        using var script = new Script(Fib, new InstanceOptions { IsDebuggable = true });
        using var other = new Script(Fib);
        var hits = new List<BreakpointHit>();
        script.Instance.BreakpointReached = (_, hit) => hits.Add(hit);
        FunctionHandle fib = script.Instance.GetFunction("test", "fib");
        script.Instance.SetBreakpoint(fib, 0);
        Assert.Equal(2ul, script.Call("fib", 3));
        Assert.Equal(5, hits.Count);
        script.Instance.SetBreakpoint(fib, 0, isEnabled: false);
        Assert.Equal(2ul, script.Call("fib", 3));
        Assert.Equal(5, hits.Count);
        Assert.Throws<InvalidOperationException>(() => other.Instance.SetBreakpoint(other.Instance.GetFunction("test", "fib"), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => script.Instance.SetBreakpoint(fib, 100));
    }

    [Fact]
    public void ADebuggerCanCallScriptsAtABreakpoint()
    {
        using var script = new Script(Fib + """
            co fn body() -> (i32) {
              LoadK32 w0, 10
              Call w0, fib
              Ret1 w0
            }
            public fn f() -> (i32) {
              strong c
              window 2
              LoadFunc w0, body
              ZeroN w1, 1
              CoCreate c, w0, 0
              CoResume w0, c, 0
              Ret1 w1
            }
            """, new InstanceOptions { IsDebuggable = true, InstructionBudget = 1_000_000 });
        Instance instance = script.Instance;
        FunctionHandle fib = instance.GetFunction("test", "fib");
        Assert.Equal(55ul, script.Call("f"));
        long spent = 1_000_000 - instance.RemainingBudget;

        // The call makes the coroutine's call stack grow, and it shares the budget.
        bool isInside = false;
        instance.BreakpointReached = (_, _) =>
        {
            if (!isInside)
            {
                isInside = true;
                Assert.Equal(Status.Ok, instance.Invoke(fib, [12], new ulong[1]));
            }
        };
        instance.SetBreakpoint(fib, 0);
        Assert.Equal(55ul, script.Call("f"));
        Assert.True(1_000_000 - instance.RemainingBudget > spent * 2);
        Assert.Throws<ArgumentException>(() => instance.SetBreakpoint(default, 0));
        script.AssertNoLeaks();
    }
}
