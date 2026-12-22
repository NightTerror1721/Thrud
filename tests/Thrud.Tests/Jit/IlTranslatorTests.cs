using Thrud.Compiler.Assembly;
using Thrud.Jit;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Thrud.Tests.Compiler;
using Thrud.Tests.Vm;
using Xunit;

namespace Thrud.Tests.Jit;

/// <summary>
/// What only the translation to IL can get wrong: running out of something at any point, and the calls between
/// compiled code, the interpreter and the game. All the other tests use both backends too, through <see cref="Twin"/>.
/// </summary>
public sealed unsafe class IlTranslatorTests
{
    /// <summary>A little of everything, so that a limit can stop it in many different places.</summary>
    private const string Mixture = """
        interface Named { fn name() -> string }
        abstract class Shape {
            var next: Shape? = null
            abstract fn area() -> float
        }
        class Square: Shape, Named {
            let side: float
            constructor(side: float) { this.side = side }
            override fn area() -> float => side * side
            fn name() -> string => "square of {side}"
        }
        class Circle: Shape, Named {
            let radius: float
            constructor(radius: float) { this.radius = radius }
            override fn area() -> float => radius * radius * 3.0
            fn name() -> string => "circle"
        }
        class Failure: Exception {
            let code: int
            constructor(code: int): super("failure") { this.code = code }
        }

        fn make(i: int) -> Shape {
            if i % 2 == 0 { return Square(float(i)) }
            return Circle(float(i))
        }

        fn fib(n: int) -> int => n < 2 ? n : fib(n - 1) + fib(n - 2)

        fn risky(n: int) -> int {
            let guard = [n, n + 1]
            if n % 3 == 0 { throw Failure(n) }
            if n % 5 == 0 { return guard[n] }
            return guard[1]
        }

        fn careful(n: int) -> int {
            var total = 0
            try {
                total = risky(n)
            } catch e: Failure {
                total = e.code * 2
            } finally {
                total += 1
            }
            return total
        }

        public fn run(n: int) -> i64 {
            var first: Shape? = null
            var total: i64 = 0
            for i in 0..n {
                let s = make(i)
                s.next = first
                first = s
                try { total += i64(careful(i)) } catch { total -= 1 }
            }
            var s: Shape? = first
            while s != null {
                let shape = s
                total += i64(shape.area())
                if let named = shape as Named { total += named.name() == "square of 4" ? 1 : 2 }
                s = shape.next
            }
            let add = (x: int) => x + n
            let numbers = List<int>()
            for i in 0..n { numbers.add(add(i)) }
            for x in numbers { total += i64(x) }
            return total + i64(fib(6))
        }
        """;

    [Fact]
    public void CompilesWhenTheModuleIsLoaded()
    {
        // Without this, all the other tests would pass even if everything stayed on the interpreter.
        using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions { Translator = Backends.Il });
        instance.Load(Assembler.Assemble("module m\npublic fn f() {\n  Ret0\n}\npublic co fn g() {\n  Ret0\n}\n"));
        Assert.Equal(CompiledCode.Reach, instance.GetFunction("m", "f").Function->Reach);

        // Coroutines stay on the interpreter.
        Assert.NotEqual(CompiledCode.Reach, instance.GetFunction("m", "g").Function->Reach);
    }

    [Fact]
    public void TheBudgetEndsAtTheSamePoint()
    {
        using var whole = new CompiledScript(Mixture, new InstanceOptions { InstructionBudget = 1_000_000 });
        Assert.NotEqual(0ul, whole.Call("run", 7));
        int cost = (int)(1_000_000 - whole.Instance.RemainingBudget);
        for (int budget = 1; budget < cost; budget += 1 + (cost / 200))
        {
            using var script = new CompiledScript(Mixture, new InstanceOptions { InstructionBudget = budget });
            Assert.Equal(Status.BudgetExhausted, script.TryCall("run", out _, 7));
        }
    }

    [Fact]
    public void MemoryEndsAtTheSamePoint()
    {
        var statuses = new HashSet<Status>();
        for (int size = 64; size <= 400; size += 8)
        {
            using var script = new CompiledScript(Mixture, new InstanceOptions { HeapBytes = size * 1024 });
            statuses.Add(script.TryCall("run", out _, 2000));
        }

        Assert.Equal([Status.Ok, Status.OutOfMemory], statuses.Order());
    }

    private const string Recursion = """
        class Failure: Exception {
            let code: int
            constructor(code: int): super("failure") { this.code = code }
        }
        public fn sum(n: int) -> int {
            let guard = [n]
            return n == 0 ? 0 : sum(n - 1) % 1000 + guard[0]
        }
        fn dive(n: int) -> int {
            let guard = [n]
            if n == 0 { throw Failure(guard[0]) }
            try {
                return dive(n - 1)
            } catch e: Failure if n % 100 == 0 {
                throw Failure(e.code + n % 7)
            }
        }
        public fn fail(n: int) -> int {
            try { return dive(n) } catch e: Failure { return e.code }
        }
        """;

    [Theory]
    [InlineData(10_000, 5_000)]
    [InlineData(100_000, 90_000)]
    [InlineData(100_000, 100_001)]
    public void DeepRecursionDoesNotDependOnTheThread(int callDepth, int depth)
    {
        Exception? error = null;
        var thread = new Thread(Run, 512 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);

        void Run()
        {
            try
            {
                using var script = new CompiledScript(
                    Recursion, new InstanceOptions { CallDepth = callDepth, StackBytes = 32 * 1024 * 1024 });
                Status status = depth < callDepth ? Status.Ok : Status.StackOverflow;
                Assert.Equal(status, script.TryCall("sum", out _, (uint)depth));
                Assert.Equal(status, script.TryCall("fail", out _, (uint)depth));
            }
            catch (Exception e)
            {
                error = e;
            }
        }
    }

    /// <summary>The limit of the stack is remembered for each thread, and must not be used in another.</summary>
    [Fact]
    public void DeepRecursionOfOneInstanceInSeveralThreads()
    {
        using var script = new CompiledScript(
            Recursion, new InstanceOptions { CallDepth = 100_000, StackBytes = 32 * 1024 * 1024 });
        Exception? error = null;
        foreach (int kilobytes in (int[])[4096, 256, 1024, 256, 512])
        {
            var thread = new Thread(Run, kilobytes * 1024);
            thread.Start();
            thread.Join();
            Assert.Null(error);
        }

        void Run()
        {
            try
            {
                Assert.Equal(Status.Ok, script.TryCall("sum", out _, 5));
                Below(20);
                Assert.Equal(Status.Ok, script.TryCall("fail", out _, 50_000));
            }
            catch (Exception e)
            {
                error = e;
            }
        }

        void Below(int frames)
        {
            Span<byte> space = stackalloc byte[1024];
            space.Fill(1);
            if (frames > 0)
            {
                Below(frames - 1);
            }
            else
            {
                Assert.Equal(Status.Ok, script.TryCall("sum", out _, 50_000));
            }

            Assert.Equal(1, space[^1]);
        }
    }

    /// <summary>Short functions, whose code goes in the place of the calls, inside of one another.</summary>
    private const string Short = """
        struct Vector {
            var x: int
            var y: int
            readonly fn dot(other: Vector) -> int => x * other.x + y * other.y
            readonly fn turned() -> Vector => Vector(-y, x)
        }
        class Node {
            var next: Node? = null
            weak var back: Node? = null
            let items: int[]
            constructor(items: int[]) { this.items = items }
            fn at(i: int) -> int => items[i]
            fn share(i: int, by: int) -> int => at(i) / by
            fn link(node: Node) { next = node; node.back = this }
            fn after() -> Node? => next
        }
        interface Meter { fn read(i: int, by: int) -> int }
        abstract class Gauge: Meter {
            let values: int[]
            constructor() { values = [4, 5, 6] }
            virtual fn level(i: int) -> int => values[i]
            abstract fn read(i: int, by: int) -> int
        }
        class Ratio: Gauge { override fn read(i: int, by: int) -> int => values[i] / by }
        class Rest: Gauge { override fn read(i: int, by: int) -> int => values[i] % by }
        class Sum: Gauge { override fn read(i: int, by: int) -> int => values[i] + by }
        class Loud: Sum { override fn level(i: int) -> int => values[i] * 100 }
        class Quiet: Sum { }
        fn gauge(i: int) -> Gauge {
            if i % 5 == 0 { return Ratio() }
            if i % 5 == 1 { return Rest() }
            if i % 5 == 2 { return Sum() }
            if i % 5 == 3 { return Loud() }
            return Quiet()
        }
        // Five types, but two functions for level and three for read.
        fn measure(i: int, by: int) -> int {
            let gauge = gauge(i)
            let meter: Meter = gauge
            return gauge.level(i % 4) + gauge.read(i % 4, by) * 3 + meter.read(i % 4, by) * 7
        }
        fn swap(a: int, b: int) -> (int, int) => (b, a)
        fn half(x: float) -> float => x * 0.5
        fn quarter(x: float) -> float => half(half(x))
        fn fresh(size: int) -> int[] => Array(size)

        fn work(i: int, by: int) -> int {
            let node = Node(fresh(4))
            node.link(Node([i, i + 1, i + 2]))
            var total = node.after()!.share(i % 4, by)
            let (a, b) = swap(i, total)
            total += a * 3 + b
            let v = Vector(a, b)
            let w = v.turned()
            total += v.dot(w.turned()) + int(quarter(float(i)))
            return total
        }
        public fn run(n: int) -> i64 {
            var total: i64 = 0
            for i in 0..n {
                try { total += i64(work(i, i % 5)) } catch e { total = total * 3 + (e.message == "" ? 1 : 2) }
                try { total += i64(measure(i, i % 6)) } catch e { total = total * 5 + 1 }
            }
            return total
        }
        public fn fail(i: int, by: int) -> int => work(i, by)
        public fn level(i: int, by: int) -> int => measure(i, by)
        public fn deep(n: int) -> int => n == 0 ? work(1, 1) + measure(1, 1) : deep(n - 1)
        """;

    [Fact]
    public void ShortFunctionsFailAsIfTheyHadBeenCalled()
    {
        // The twin compares the traces, the budget and the objects alive.
        using var script = new CompiledScript(Short);
        Assert.Equal(Status.Ok, script.TryCall("fail", out _, 1, 1));
        Assert.Equal(Status.Exception, script.TryCall("fail", out _, 3, 1));
        Assert.Equal(Status.Exception, script.TryCall("fail", out _, 1, 0));
        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(i % 4 == 3 ? Status.Exception : Status.Ok, script.TryCall("level", out _, (uint)i, 2));
            Assert.Equal(i % 4 == 3 || i % 5 < 2 ? Status.Exception : Status.Ok, script.TryCall("level", out _, (uint)i, 0));
        }

        Assert.NotEqual(0ul, script.Call("run", 50));
    }

    [Fact]
    public void ShortFunctionsHaveTheSameLimits()
    {
        using var whole = new CompiledScript(Short, new InstanceOptions { InstructionBudget = 1_000_000 });
        Assert.NotEqual(0ul, whole.Call("run", 7));
        int cost = (int)(1_000_000 - whole.Instance.RemainingBudget);
        for (int budget = 1; budget < cost; budget += 1 + (cost / 200))
        {
            using var script = new CompiledScript(Short, new InstanceOptions { InstructionBudget = budget });
            Assert.Equal(Status.BudgetExhausted, script.TryCall("run", out _, 7));
        }

        var statuses = new HashSet<Status>();
        for (int depth = 1; depth <= 8; depth++)
        {
            using var script = new CompiledScript(Short, new InstanceOptions { CallDepth = depth });
            statuses.Add(script.TryCall("fail", out _, 1, 1));
            statuses.Add(script.TryCall("level", out _, 1, 1));
        }

        Assert.Equal([Status.Ok, Status.StackOverflow], statuses.Order());

        // From every distance to the end of the value stack.
        statuses.Clear();
        for (int size = 1024; size < 1088; size += 8)
        {
            using var script = new CompiledScript(Short, new InstanceOptions { StackBytes = size });
            for (int n = 0; n < 130; n++)
            {
                statuses.Add(script.TryCall("deep", out _, (uint)n));
            }
        }

        Assert.Equal([Status.Ok, Status.StackOverflow], statuses.Order());
    }

    [Fact]
    public void VirtualCallsFindClassesThatWereLoadedLater()
    {
        using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions { Translator = Backends.Il });
        ThrudModule zoo = Assembler.Assemble("""
            module zoo
            public interface Loud {
              volume(f64, i32) -> (i32)
            }
            public abstract class Animal {
              virtual noise
              impl Loud = virtual noise
            }
            class Cat : Animal {
              override noise = cat
            }
            ; Uses nothing of what it receives, so the caller could forget to pass it to the others.
            fn cat(self: ref, x: f64, n: i32) -> (i32) {
              LoadK32 w0, 1
              Ret1 w0
            }
            public fn ask(animal: ref, x: f64, n: i32) -> (i32) {
              var a
              Mov w0, animal
              AddF64 w1, x, x
              AddK32 w2, n, 1
              CallVirt w0, Animal.noise, Animal
              Mov a, w0
              Mov w0, animal
              Mov w1, x
              Mov w2, n
              CallIface w0, Loud, Loud.volume
              Add32 a, a, w0
              Ret1 a
            }
            public fn own() -> (i32) {
              strong cat
              New cat, Cat
              Mov w0, cat
              LoadK64 w1, 2.0
              LoadK32 w2, 3
              Call w0, ask
              Ret1 w0
            }
            """);
        instance.Load(zoo);
        var results = new ulong[1];
        Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("zoo", "own"), [], results));
        Assert.Equal(2ul, results[0]);
        instance.Load(Assembler.Assemble("""
            module mod
            import type zoo.Animal
            import fn zoo.ask(ref, f64, i32) -> (i32)
            class Dog : Animal {
              override 0 = dog
            }
            fn dog(self: ref, x: f64, n: i32) -> (i32) {
              ConvF64ToS32 w0, x
              MulK32 w0, w0, 100
              Add32 w0, w0, n
              Ret1 w0
            }
            public fn other() -> (i32) {
              strong dog
              New dog, Dog
              Mov w0, dog
              LoadK64 w1, 2.0
              LoadK32 w2, 3
              Call w0, ask
              Ret1 w0
            }
            """, zoo));
        Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("mod", "other"), [], results));
        Assert.Equal(400ul + 4 + 200 + 3, results[0]);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(400)]
    [InlineData(700)]
    public void ShortFunctionsDoNotMakeTheirCallerTooLongToCompile(int calls)
    {
        using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions { Translator = Backends.Il });
        instance.Load(Assembler.Assemble($$"""
            module m
            fn one(n: i32) -> (i32) {
              DivS32 n, n, n
              DivS32 n, n, n
              DivS32 n, n, n
              DivS32 n, n, n
              Ret1 n
            }
            public fn f(n: i32) -> (i32) {
              Mov w0, n
            {{string.Concat(Enumerable.Repeat("  Call w0, one\n", calls))}}  Ret1 w0
            }
            """));
        FunctionHandle f = instance.GetFunction("m", "f");
        Assert.Equal(CompiledCode.Reach, f.Function->Reach);
        var results = new ulong[1];
        Assert.Equal(Status.Ok, instance.Invoke(f, [7], results));
        Assert.Equal(1ul, results[0]);
    }

    [Fact]
    public void CoroutinesCallCompiledFunctions()
    {
        using var script = new Script("""
            class Guard {
              x: i32
            }
            fn half(n: i32, by: i32) -> (i32) {
              strong guard
              New guard, Guard
              DivS32 n, n, by
              Ret1 n
            }
            co fn halves(n: i32) -> (i32) {
              var by, result
              LoadK32 by, 2
            loop:
              Mov w0, n
              Mov w1, by
              Call w0, half
              Mov result, w0
              Yield result, 1, 0
              AddK32 by, by, -1
              JmpGeSK32 by, 0, loop
              Ret1 n
            }
            fn start(n: i32) -> (ref) {
              strong c
              window 3
              LoadFunc w0, halves
              ZeroN w1, 1
              Mov w2, n
              CoCreate c, w0, 1
              RefTake w0, c
              Ret1 w0
            }
            fn next(c: ref) -> (i32) {
              window 2
              ZeroN w0, 1
              CoResume w0, c, 1
              Ret1 w1
            }
            ; 12/2 + 12/1, and then a division by 0 that goes through the coroutine
            public fn f(n: i32) -> (i32) {
              strong c, e
              var sum
              Mov w0, n
              Call w0, start
              RefMove c, w0
              LoadK32 sum, 0
            loop:
              Mov w0, c
              Call w0, next
            end:
              Add32 sum, sum, w0
              Jmp loop
            failed:
              Ret1 sum
              try loop..end catch any -> failed, e
            }
            """);
        Assert.Equal(18ul, script.Call("f", 12));
        script.AssertNoLeaks();
    }

    [Fact]
    public void ACoroutineCannotStopInsideAnOrdinaryFunction()
    {
        using var script = new Script("""
            co fn inner(n: i32) -> (i32) {
              Mov w0, n
              Yield w0, 1, 0
              Ret1 n
            }
            fn middle(n: i32) -> (i32) {
              var function, environment
              window 1
              LoadFunc function, inner
              ZeroN environment, 1
              Mov w0, n
              CallFunc w0, function
              Ret1 w0
            }
            co fn outer(n: i32) -> (i32) {
              Mov w0, n
              Call w0, middle
              Ret1 w0
            }
            public fn f(n: i32) -> (i32) {
              strong c
              window 3
              LoadFunc w0, outer
              ZeroN w1, 1
              Mov w2, n
              CoCreate c, w0, 1
              ZeroN w0, 1
              CoResume w0, c, 1
              Ret1 w1
            }
            """);
        script.Fails("InvalidCoroutineException", "f", 1);
        script.AssertNoLeaks();
    }

    private sealed class Game
    {
        public FunctionHandle Callback;
    }

    private static Status CallBack(HostContext* context, ulong* window)
    {
        Span<ulong> results = stackalloc ulong[1];
        Status status = context->Instance.Invoke(((Game)context->UserData!).Callback, [window[0]], results);
        window[0] = results[0];
        return status;
    }

    [Theory]
    [InlineData(5, 1_000_000, Status.Ok)]
    [InlineData(-5, 1_000_000, Status.Exception)]
    [InlineData(5, 10, Status.BudgetExhausted)]
    [InlineData(100_000, 100_000_000, Status.StackOverflow)]
    public void CallsThroughTheGameEndTheSame(int n, long budget, Status expected)
    {
        var outcomes = new List<(ulong, TrapInfo, string, long, int)>();
        foreach (CodeTranslator? translator in (CodeTranslator?[])[null, Backends.Il])
        {
            var game = new Game();
            var runtime = new ThrudRuntime();
            runtime.Register("game", "call_back", "(i32) -> (i32)", &CallBack);
            using Instance instance = runtime.CreateInstance(
                new InstanceOptions { UserData = game, InstructionBudget = budget, Translator = translator });
            instance.Load(Assembler.Assemble("""
                module test
                import host game.call_back(i32) -> (i32)
                class Guard {
                  x: i32
                }
                public fn f(n: i32) -> (i32) {
                  strong guard
                  New guard, Guard
                  JmpEqK32 n, 0, end
                  JmpEqK32 n, -8, fail
                  AddK32 w0, n, -1
                  CallHost w0, call_back
                  Add32 n, n, w0
                end:
                  Ret1 n
                fail:
                  LoadK32 w0, 0
                  DivS32 n, n, w0
                  Ret1 n
                }
                """));
            game.Callback = instance.GetFunction("test", "f");
            var results = new ulong[1];
            Assert.Equal(expected, instance.Invoke(game.Callback, [(uint)n], results));
            ulong exception = instance.TakeException();
            outcomes.Add((results[0], instance.LastTrap, instance.DescribeException(exception), instance.RemainingBudget, instance.LiveBlocks));
            instance.Release(exception);
        }

        // How many calls through the game fit in the .NET stack is the only thing that can change.
        if (expected != Status.StackOverflow)
        {
            Assert.Equal(outcomes[0], outcomes[1]);
        }
    }
}
