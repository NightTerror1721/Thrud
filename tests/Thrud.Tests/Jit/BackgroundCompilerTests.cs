using Thrud.Compiler.Assembly;
using Thrud.Jit;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Thrud.Tests.Compiler;
using Xunit;

namespace Thrud.Tests.Jit;

/// <summary>
/// Compiling only what runs often, in another thread. With THRUD_BACKEND=hot, all the other tests do it too.
/// </summary>
public sealed unsafe class BackgroundCompilerTests
{
    private const string Counter = """
        module m
        fn half(n: i32) -> (i32) {
          LoadK32 w0, 2
          DivS32 n, n, w0
          Ret1 n
        }
        public fn f(n: i32) -> (i32) {
          Mov w0, n
          Call w0, half
          Ret1 w0
        }
        public fn loop(n: i32) -> (i32) {
          var total
          LoadK32 total, 0
        next:
          Mov w0, n
          Call w0, half
          Add32 total, total, w0
          AddK32 n, n, -1
          JmpNeK32 n, 0, next
          Ret1 total
        }
        """;

    [Fact]
    public void AFunctionIsCompiledAfterEnoughCalls()
    {
        using Instance instance = Create(10);
        FunctionHandle f = instance.GetFunction("m", "f");
        for (int i = 0; i < 9; i++)
        {
            Assert.Equal(20ul, Call(instance, f, 40));
        }

        Assert.Equal(1, f.Function->CallsLeft);
        Assert.Equal(20ul, Call(instance, f, 40));
        Assert.Equal(0, f.Function->CallsLeft);
        WaitFor(f);
        Assert.Equal(20ul, Call(instance, f, 40));
    }

    [Fact]
    public void ACallThatWorksALotCountsAsMany()
    {
        using Instance instance = Create(30);
        FunctionHandle loop = instance.GetFunction("m", "loop");
        FunctionHandle f = instance.GetFunction("m", "f");
        Assert.Equal(2_500ul, Call(instance, loop, 100));
        Assert.Equal(29, loop.Function->CallsLeft);
        Assert.Equal(25_000_000ul, Call(instance, loop, 10_000));
        WaitFor(loop);
        Assert.Equal(25_000_000ul, Call(instance, loop, 10_000));

        // It calls the same function as the loop, but nobody has called this one.
        Assert.Equal(30, f.Function->CallsLeft);
    }

    [Fact]
    public void ModulesCanBeLoadedAndInstancesClosedMeanwhile()
    {
        var translator = new IlTranslator { CallsBeforeCompiling = 1 };
        Parallel.For(0, 200, i =>
        {
            using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions { Translator = translator });
            for (int m = 0; m < 1 + (i % 8); m++)
            {
                Assert.Equal(Status.Ok, instance.Load(Assembler.Assemble(Counter.Replace("module m", $"module m{m}"))));
                Assert.Equal(25ul * 100, Call(instance, instance.GetFunction($"m{m}", "loop"), 100));
                Assert.Equal(20ul, Call(instance, instance.GetFunction($"m{m}", "f"), 40));
            }
        });
    }

    /// <summary>The code changes while the script is inside of the functions, at any point.</summary>
    [Fact]
    public void TheCodeCanChangeWhileItRuns()
    {
        const string Source = """
            class Node {
                var next: Node? = null
                let value: int
                constructor(value: int) { this.value = value }
                virtual fn weigh(by: int) -> int => value % by
            }
            class Heavy: Node {
                constructor(value: int) : super(value) {}
                override fn weigh(by: int) -> int => value / by
            }
            fn chain(n: int) -> Node {
                let node = n % 2 == 0 ? Node(n) : Heavy(n)
                if n > 0 { node.next = chain(n - 1) }
                return node
            }
            fn measure(node: Node?, by: int) -> int {
                if node == null { return 0 }
                return node.weigh(by) + measure(node.next, by)
            }
            public fn run(n: int) -> i64 {
                var total: i64 = 0
                for i in 0..n {
                    try { total += i64(measure(chain(i % 30), i % 7)) } catch e { total += 1 }
                }
                return total
            }
            """;
        Thrud.Compiler.CompileResult compiled = CompiledScript.Compile(Source);
        Assert.Empty(compiled.Diagnostics);
        using ThrudModule module = ThrudModule.Load(compiled.Modules[0].File);
        (ulong, long, int) expected = Run(null);
        for (int calls = 1; calls < 2_000; calls = (calls * 3) + 1)
        {
            Assert.Equal(expected, Run(new IlTranslator { CallsBeforeCompiling = calls }));
        }

        (ulong Result, long Budget, int Blocks) Run(CodeTranslator? translator)
        {
            using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions { Translator = translator });
            Assert.Equal(Status.Ok, instance.Load(module));
            ulong result = Call(instance, instance.GetFunction("test", "run"), 3_000);
            return (result, instance.RemainingBudget, instance.LiveBlocks);
        }
    }

    private static Instance Create(int calls)
    {
        Instance instance = new ThrudRuntime().CreateInstance(
            new InstanceOptions { Translator = new IlTranslator { CallsBeforeCompiling = calls } });
        Assert.Equal(Status.Ok, instance.Load(Assembler.Assemble(Counter)));
        return instance;
    }

    private static ulong Call(Instance instance, FunctionHandle function, uint n)
    {
        var results = new ulong[1];
        Assert.Equal(Status.Ok, instance.Invoke(function, [n], results));
        return results[0];
    }

    private static void WaitFor(FunctionHandle function) =>
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref function.Function->Reach) == CompiledCode.Reach, 30_000));
}
