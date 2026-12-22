using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Functions as values: a function named without a call, stored anywhere a value can be, compared, null, and
/// called with CallFunc. Each program runs on the VM, and every object it makes must be gone when it ends.
/// </summary>
public sealed class FunctionValueTests
{
    private static long Run(string source, string function = "run")
    {
        using var script = new CompiledScript(Types + source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call(function);
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    private const string Types = """
        fn add(a: int, b: int) -> int => a + b
        fn sub(a: int, b: int) -> int => a - b
        fn twice(x: int) -> int => x * 2
        fn neg(x: int) -> int => -x
        fn pick(n: int) -> fn(int) -> int => n > 0 ? twice : neg
        fn apply(f: fn(int) -> int, x: int) -> int => f(x)
        fn compose(f: fn(int) -> int, g: fn(int) -> int, x: int) -> int => g(f(x))
        fn scale(x: f64) -> f64 => x * 1.5
        fn bump(ref x: int) { x += 1 }
        fn fill(out x: int) { x = 41 }
        fn half(x: int) -> int => x / 2
        fn half(x: f64) -> f64 => x / 2.0

        class Box {
            var value: int
            constructor(value: int) { this.value = value }
        }

        class Unit {
            var hp: int = 10
            var onHit: fn(int) -> int = neg
            var maybe: (fn(int) -> int)? = null
            fn twice(x: int) -> int => x * 20
        }

        struct Rule { var name: int; var check: fn(int) -> int }

        fn makeBox(v: int) -> Box => Box(v)
        fn boxValue(b: Box) -> int => b.value
        fn sameBox(b: Box) -> Box => b

        var handler: fn(int) -> int = twice
        var optional: (fn(int) -> int)? = null

        """;

    [Theory]
    // Locals and parameters.
    [InlineData("public fn run() -> int { let f: fn(int, int) -> int = add; return f(3, 4) }", 7)]
    [InlineData("public fn run() -> int { let f = twice; return f(21) }", 42)]
    [InlineData("public fn run() -> int { var f: fn(int, int) -> int = add; f = sub; return f(10, 3) }", 7)]
    [InlineData("public fn run() -> int => apply(twice, 5) + apply(neg, 1)", 9)]
    [InlineData("public fn run() -> int => compose(twice, neg, 4)", -8)]
    [InlineData("public fn run() -> int => pick(1)(5) + pick(0)(5)", 5)]
    [InlineData("public fn run() -> int { let f = scale; return f(4.0) == 6.0 ? 1 : 0 }", 1)]
    // The expected type chooses the overload.
    [InlineData("public fn run() -> int { let f: fn(int) -> int = half; return f(9) }", 4)]
    [InlineData("public fn run() -> int { let f: fn(f64) -> f64 = half; return f(9.0) == 4.5 ? 1 : 0 }", 1)]
    // ref and out parameters.
    [InlineData("public fn run() -> int { let f: fn(ref int) = bump; var x = 1; f(ref x); f(ref x); return x }", 3)]
    [InlineData("public fn run() -> int { let f: fn(out int) = fill; var x = 0; f(out x); return x + 1 }", 42)]
    // Fields, globals, arrays, lists, maps, structs, tuples.
    [InlineData("public fn run() -> int { let u = Unit(); let a = u.onHit(3); u.onHit = twice; return a + u.onHit(3) }", 3)]
    [InlineData("public fn run() -> int { let r = Rule(1, twice); return r.check(8) }", 16)]
    [InlineData("public fn run() -> int { handler = neg; let a = handler(2); handler = twice; return a + handler(2) }", 2)]
    [InlineData("public fn run() -> int { let fs = [twice, neg, twice]; var s = 0; for f in fs { s += f(10) }; return s }", 30)]
    [InlineData("public fn run() -> int { let fs: (fn(int) -> int)[] = [twice, neg]; return fs[0](4) + fs[1](1) }", 7)]
    [InlineData("public fn run() -> int { var fs: List<fn(int) -> int> = []; fs.add(twice); fs.add(neg); return fs[0](3) + fs[1](3) + fs.length }", 5)]
    [InlineData("public fn run() -> int { var ops: Map<int, fn(int, int) -> int> = [:]; ops[1] = add; ops[2] = sub; return ops[1](5, 2) * ops[2](5, 2) }", 21)]
    [InlineData("public fn run() -> int { let t = (twice, 3); return t.0(t.1) }", 6)]
    // A method wins over a global function of the same name; a field of function type is called.
    [InlineData("public fn run() -> int { let u = Unit(); return u.twice(1) }", 20)]
    // == and !=.
    [InlineData("public fn run() -> int { let f = twice; let g: fn(int) -> int = twice; let h = neg; return (f == g ? 1 : 0) + (f != h ? 10 : 0) + (f == h ? 100 : 0) }", 11)]
    [InlineData("public fn run() -> int => pick(1) == twice ? 1 : 0", 1)]
    // Nullable function values.
    [InlineData("public fn run() -> int { let f: (fn(int) -> int)? = null; return f == null ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { let f: (fn(int) -> int)? = twice; return f != null ? f(4) : 0 }", 8)]
    [InlineData("public fn run() -> int { let f: (fn(int) -> int)? = twice; return f!(5) }", 10)]
    [InlineData("public fn run() -> int { if let f = optional { return f(1) }; optional = neg; if let f = optional { return f(1) }; return 0 }", -1)]
    [InlineData("public fn run() -> int { let f = optional ?? twice; return f(6) }", 12)]
    [InlineData("public fn run() -> int { let u = Unit(); let f = u.maybe else { return 3 }; return f(1) }", 3)]
    [InlineData("public fn run() -> int { let u = Unit(); u.maybe = twice; let f = u.maybe else { return 3 }; return f(7) }", 14)]
    [InlineData("public fn run() -> int { var f: (fn(int) -> int)? = null; f = neg; return f == neg ? 1 : 0 }", 1)]
    // Results and arguments that hold objects.
    [InlineData("public fn run() -> int { let make: fn(int) -> Box = makeBox; let read: fn(Box) -> int = boxValue; return read(make(9)) }", 9)]
    [InlineData("public fn run() -> int { let same: fn(Box) -> Box = sameBox; let b = Box(4); return same(same(b)).value }", 4)]
    public void Runs(string source, long expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void ParametersAcceptMoreAndResultsGiveLess()
    {
        // fn(Base) -> Derived stands for fn(Derived) -> Base: the same registers, nothing runs.
        const string source = """
            class Base { var n: int = 1 }
            class Derived : Base { constructor() { n = 2 } }
            fn upgrade(b: Base) -> Derived => Derived()
            public fn run() -> int {
                let f: fn(Derived) -> Base = upgrade
                return f(Derived()).n
            }
            """;
        Assert.Equal(2, Run(source));
    }

    [Fact]
    public void CallingAPlainFunctionValueAllocatesNothing()
    {
        const string source = """
            public fn run() -> int {
                var s = 0
                var f: fn(int) -> int = twice
                for i in 0..1000 {
                    s += f(i)
                    f = i % 2 == 0 ? neg : twice
                }
                return s
            }
            """;
        // No instruction of the function allocates, and running it allocates nothing on the managed heap either.
        string listing = CompiledScript.Disassemble(Types + source);
        string run = listing[listing.IndexOf("fn run()", StringComparison.Ordinal)..];
        Assert.DoesNotMatch(@"\bNew(Array|ArrayDyn|Dyn)?\b", run);

        using var script = new CompiledScript(Types + source);
        FunctionHandle handle = script.Instance.GetFunction("test", "run");
        Span<ulong> results = stackalloc ulong[1];
        for (int i = 0; i < 50; i++)
        {
            // Past tiering, whose compilations allocate on the thread too.
            script.Instance.Invoke(handle, [], results);
        }

        int blocks = script.Instance.LiveBlocks;
        long allocated = long.MaxValue;
        for (int round = 0; round < 5 && allocated != 0; round++)
        {
            // The first rounds can still find .NET at work on the methods; if the calls allocate, all the rounds do.
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                script.Instance.Invoke(handle, [], results);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
        Assert.Equal(blocks, script.Instance.LiveBlocks);
    }

    [Fact]
    public void AnUnwrappedNullFunctionTraps()
    {
        using var script = new CompiledScript(Types + "public fn run() -> int { return optional!(1) }");
        Assert.NotEqual(Status.Ok, script.TryCall("run", out _));
    }

    [Theory]
    [InlineData("public fn run() -> int { let f = half; return 0 }", "TH2140")]
    [InlineData("public fn run() -> int { let f: fn(bool) -> int = half; return 0 }", "TH2140")]
    [InlineData("public fn run() -> int { let f: fn(int) -> int = add; return 0 }", "TH2008")]
    [InlineData("public fn run() -> int { let f: (fn(int) -> int)? = twice; return f(1) }", "TH2079")]
    [InlineData("public fn run() -> int { let f: fn(int) -> int = twice; return f(1, 2) }", "TH2020")]
    [InlineData("public fn run() -> int { let f: fn(int) -> int = twice; return f(true) }", "TH2008")]
    [InlineData("public fn run() -> int { let f: fn(int) -> int = twice; return f < f ? 1 : 0 }", "TH2010")]
    [InlineData("public fn run() -> int { let f: fn(ref int) = twice; return 0 }", "TH2008")]
    [InlineData("public fn run() -> int { let x = 3; return x(1) }", "TH2019")]
    public void ReportsErrors(string source, string code) =>
        Assert.Contains(code, CompiledScript.Codes(Types + source));
}
