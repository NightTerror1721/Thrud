using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Lambdas and closures: lambdas that capture nothing, copies of lets and parameters, shared vars, this, weak
/// captures, nested lambdas, and methods taken with their object. Each program runs on the VM, and every object
/// it makes, environments included, must be gone when it ends.
/// </summary>
public sealed class LambdaTests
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
        fn apply(f: fn(int) -> int, x: int) -> int => f(x)
        fn apply2(f: fn(int, int) -> int, a: int, b: int) -> int => f(a, b)
        fn times(n: int, f: fn(int)) { for i in 0..n { f(i) } }
        fn run0(f: fn()) { f() }
        fn make(k: int) -> fn(int) -> int => x => x + k
        fn counter() -> fn() -> int {
            var n = 0
            return () => { n += 1; return n }
        }

        class Unit {
            var hp: int = 10
            var onHit: (fn(int) -> int)? = null
            fn damage(x: int) -> int { hp -= x; return hp }
            fn healer() -> fn(int) -> int => x => { hp += x; return hp }
            fn scaled(k: int) -> fn(int) -> int => x => x * k + hp
            fn weakly() -> fn() -> int => [weak this] () => this?.hp ?? -1
            fn own() -> fn(int) -> int => damage
            fn self() -> fn() -> Unit => () => this
            static fn make(hp: int) -> Unit { let u = Unit(); u.hp = hp; return u }
            static fn twice(x: int) -> int => x * 2
        }

        interface Shape { fn area() -> int }
        class Square: Shape {
            var side: int = 0
            fn area() -> int => side * side
        }

        fn half(x: int) -> int => x / 2
        fn half(x: f64) -> f64 => x / 2.0

        struct Point {
            var x: int
            var y: int
            readonly fn sum() -> int => x + y
            readonly fn adder() -> fn(int) -> int => d => x + y + d
        }

        """;

    [Theory]
    // Lambdas that capture nothing.
    [InlineData("public fn run() -> int { let f: fn(int) -> int = x => x * 2; return f(21) }", 42)]
    [InlineData("public fn run() -> int => apply(x => x + 1, 41)", 42)]
    [InlineData("public fn run() -> int => apply2((a, b) => a * b, 6, 7)", 42)]
    [InlineData("public fn run() -> int { let f = (x: int) => x - 1; return f(43) }", 42)]
    [InlineData("public fn run() -> int { let f = (x: int, y: int) => { if x > y { return x }; return y }; return f(42, 7) }", 42)]
    [InlineData("public fn run() -> int { let f: fn(int) -> int = x => { let y = x * 2; return y }; return f(21) }", 42)]
    [InlineData("public fn run() -> int { let f = () => 42; return f() }", 42)]
    // Copies of lets and parameters.
    [InlineData("public fn run() -> int { let k = 40; let f = (x: int) => x + k; return f(2) }", 42)]
    [InlineData("public fn run() -> int => make(40)(2)", 42)]
    [InlineData("public fn run() -> int { let a = 10; let b = 30; return apply(x => x + a + b, 2) }", 42)]
    [InlineData("public fn run() -> int { let f = make(1); let g = make(2); return f(10) + g(29) }", 42)]
    // Shared vars.
    [InlineData("public fn run() -> int { var n = 0; times(42, i => { n += 1 }); return n }", 42)]
    [InlineData("public fn run() -> int { var n = 0; let f = () => n; n = 42; return f() }", 42)]
    [InlineData("public fn run() -> int { let c = counter(); c(); c(); return c() * 14 }", 42)]
    [InlineData("public fn run() -> int { var n = 40; run0(() => { n += 1 }); run0(() => { n += 1 }); return n }", 42)]
    [InlineData("public fn run() -> int { var total = 0; let k = 2; times(21, i => { total += k }); return total }", 42)]
    [InlineData("fn len(s: string) -> int => s.byteLength\npublic fn run() -> int { var s = \"abc\"; let f = () => { s = \"a long text that is new\" }; let t = s; f(); return len(t) + len(s) + 16 }", 42)]
    [InlineData("fn bump(ref x: int) { x += 1 }\npublic fn run() -> int { var n = 40; let f = () => n; bump(ref n); bump(ref n); return f() }", 42)]
    [InlineData("public fn run() -> int { var fs: (fn() -> int)[] = Array(3, i => () => i); var s = 0; for f in fs { s += f() }; return s * 14 }", 42)]
    [InlineData("public fn run() -> int { let fs = Array(3, i => { var c = i; return () => { c += 10; return c } }); return fs[0]() + fs[1]() + fs[2]() + 9 }", 42)]
    [InlineData("public fn run() -> int { var s = 0; for i in 0..4 { run0(() => { s += i }) }; return s * 7 }", 42)]
    [InlineData("public fn run() -> int { let u: Unit? = Unit(); if u != null { let f = () => u.hp; return f() + 32 }; return 0 }", 42)]
    [InlineData("public fn run() -> int { let u = Unit(); let f = () => u; u.hp = 42; return f().hp }", 42)]
    [InlineData("public fn run() -> int { let u = Unit(); let me = u.self(); u.hp = 42; return me().hp }", 42)]
    // Nested lambdas.
    [InlineData("public fn run() -> int { let k = 40; let f = (x: int) => apply(y => y + k, x); return f(2) }", 42)]
    [InlineData("public fn run() -> int { var n = 0; let f = () => run0(() => { n += 42 }); f(); return n }", 42)]
    [InlineData("public fn run() -> int { let a = 2; let outer = (x: int) => { let b = 10; return apply(y => y + a + b, x) }; return outer(30) }", 42)]
    // this.
    [InlineData("public fn run() -> int { let u = Unit(); let h = u.healer(); h(2); return h(30) }", 42)]
    [InlineData("public fn run() -> int { let u = Unit(); u.hp = 2; return u.scaled(4)(10) }", 42)]
    [InlineData("public fn run() -> int { let u = Unit(); let f = u.weakly(); return f() + 32 }", 42)]
    [InlineData("fn mk() -> fn() -> int => Unit().weakly()\npublic fn run() -> int { let f = mk(); return f() + 43 }", 42)]
    [InlineData("public fn run() -> int { let p = Point(x: 10, y: 30); return p.adder()(2) }", 42)]
    // Methods with their object, and static functions.
    [InlineData("public fn run() -> int { let u = Unit(); let f = u.damage; f(3); return f(-35) }", 42)]
    [InlineData("public fn run() -> int { let u = Unit(); return apply(u.damage, -32) }", 42)]
    [InlineData("public fn run() -> int { let u = Unit(); let f = u.own(); return f(-32) }", 42)]
    [InlineData("public fn run() -> int { let p = Point(x: 40, y: 2); let f = p.sum; return f() }", 42)]
    [InlineData("public fn run() -> int { var p = Point(x: 40, y: 2); let f = p.sum; p.x = 0; return f() }", 42)]
    [InlineData("public fn run() -> int { let s = Square(); s.side = 6; let sh: Shape = s; let f = sh.area; return f() + 6 }", 42)]
    [InlineData("public fn run() -> int { let f = Unit.twice; return f(21) }", 42)]
    [InlineData("public fn run() -> int => apply(Unit.twice, 21)", 42)]
    [InlineData("public fn run() -> int { let f: fn(int) -> int = half; return f(84) }", 42)]
    [InlineData("public fn run() -> int { let f = Unit.make; return f(42).hp }", 42)]
    // Array(n, f).
    [InlineData("public fn run() -> int { let a = Array(7, i => i * 2); return a[6] * 3 + a.length - 1 }", 42)]
    [InlineData("public fn run() -> int { let a: int[] = Array(5, i => i); var s = 0; for x in a { s += x }; return s * 4 + 2 }", 42)]
    [InlineData("public fn run() -> int { let k = 6; let a = Array(8, i => i * k); return a[7] }", 42)]
    [InlineData("public fn run() -> int { let a = Array(3, Unit.twice); return a[2] * 10 + 2 }", 42)]
    [InlineData("public fn run() -> int { let a = Array(4, i => Unit.make(i * 14)); return a[3].hp }", 42)]
    [InlineData("public fn run() -> int { let a = Array(0, i => i); return a.length + 42 }", 42)]
    public void Runs(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int { var n = 0; let f = () => n; return 0 }", null)]
    [InlineData("public fn run() -> int { let s = Point(x: 1, y: 2); var p = s; let f = p.sum; return 0 }", null)]
    [InlineData("public fn run() -> int { var p = Point(x: 1, y: 2); let f = () => p.x; return 0 }", null)]
    [InlineData("struct Q { var x: int; fn bump() { x += 1 } }\npublic fn run() -> int { let q = Q(x: 1); let f = q.bump; return 0 }", "TH2143")]
    [InlineData("struct Q { var x: int; fn get() -> fn() -> int => () => x }\npublic fn run() -> int { return 0 }", "TH2143")]
    [InlineData("fn g(s: Span<int>) -> int { let f = () => s.length; return f() }\npublic fn run() -> int { return 0 }", "TH2143")]
    [InlineData("public fn run() -> int { let f = (x: int) => x; return f(true) }", "TH2008")]
    [InlineData("public fn run() -> int { let a = Array(3, (x: bool) => 1); return 0 }", "TH2021")]
    [InlineData("public fn run() -> int { let a: int[] = Array(3, i => true); return 0 }", "TH2008")]
    [InlineData("public fn run() -> int { let f: fn(int) -> int = x => true; return 0 }", "TH2008")]
    [InlineData("class C { var f: (fn() -> int)? = null; var n: int = 1; fn arm() { f = () => n } }\npublic fn run() -> int { return 0 }", "TH9006")]
    [InlineData("class C { var f: (fn() -> int)? = null; var n: int = 1; fn arm() { this.f = () => this.n } }\npublic fn run() -> int { return 0 }", "TH9006")]
    [InlineData("class C { var n: int = 1; fn arm() -> fn() -> int => [weak this] () => n }\npublic fn run() -> int { return 0 }", "TH2079")]
    [InlineData("public fn run() -> int { let f = co () => 1; return f() }", "TH2176")]
    [InlineData("public fn run() -> int { let f = [weak q] () => 1; return 0 }", "TH2143")]
    public void Checks(string source, string? code)
    {
        string[] codes = CompiledScript.Codes(Types + source);
        if (code is null)
        {
            Assert.DoesNotContain(codes, c => c.StartsWith("TH2", StringComparison.Ordinal) || c.StartsWith("TH3", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(code, codes);
        }
    }

    [Fact]
    public void LambdasWithoutCapturesAndMethodValuesDoNotAllocate()
    {
        // The values are kept in globals, so any environment they had would still be alive.
        using var script = new CompiledScript(Types + """
            var u: Unit? = null
            var f: (fn(int) -> int)? = null
            var g: (fn(int) -> int)? = null
            var h: (fn(int) -> int)? = null
            public fn setup() { u = Unit() }
            public fn run() -> int {
                let x = u!
                f = x.damage
                g = (k: int) => k * 2
                h = x.healer()
                return f!(0) + g!(1) + h!(0)
            }
            public fn capture() -> int {
                let k = 3
                g = (v: int) => v * k
                return g!(14)
            }
            """);
        script.Call("setup");
        int blocks = script.Instance.LiveBlocks;
        Assert.Equal(22, (long)script.Call("run"));
        Assert.Equal(blocks, script.Instance.LiveBlocks);

        // A lambda that keeps a value that is not an object has one: one block, the environment.
        Assert.Equal(42, (long)script.Call("capture"));
        Assert.Equal(blocks + 1, script.Instance.LiveBlocks);
    }
}
