using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Fixed arrays, <c>T[N]</c>: values of N elements in locals, parameters, fields and globals, read and written by
/// constant and variable index, walked with for and for ref, and seen as spans; span literals and params, which
/// the frame holds. Each program runs on the VM, and every object it makes must be gone when it ends.
/// </summary>
public sealed class FixedArrayTests(ITestOutputHelper output)
{
    private const string Types = """
        class Enemy {
            var hp: int = 5
        }

        class Bag {
            var items: int[3]
        }

        struct Vec { var x: int; var y: int }

        struct Inventory {
            var slots: int[4]
            var count: int
            fn get(i: int) -> int => slots[i]
            fn put(i: int, v: int) { slots[i] = v; count += 1 }
        }

        fn sum(xs: Span<int>) -> int {
            var total = 0
            for x in xs { total += x }
            return total
        }

        fn total(params xs: Span<int>) -> int => sum(xs)

        fn scaled(k: int, params xs: Span<int>) -> int => sum(xs) * k

        fn pick(x: int) -> int => 1

        fn pick(params xs: Span<int>) -> int => 2

        fn hits(params es: Span<Enemy>) -> int {
            var n = 0
            for e in es { e.hp -= 1; n += e.hp }
            return n
        }

        struct Slots { var slots: int[4] = [0, 0, 0, 0]; var n: int = 0 }

        fn grow(l: List<Slots>) -> int {
            for k in 0..20 { l.add(Slots()) }
            return 9
        }

        fn at(a: int[4], i: int) -> int => a[i]

        fn length(a: int[4]) -> int => a.length

        var table: int[3] = [7, 8, 9]


        """;

    private static long Run(string source)
    {
        using var script = new CompiledScript(Types + source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    [Theory]
    [InlineData("public fn run() -> int { let a: int[3] = [1, 2, 3]; return a[0] + a[1] * 10 + a[2] * 100 }", 321)]
    [InlineData("public fn run() -> int { var a: int[3]; a[1] = 4; return a[0] + a[1] + a[2] }", 4)]
    [InlineData("public fn run() -> int { var a: int[4] = [0: 5, 3: 6]; return a[0] * 10 + a[3] + a[1] + a[2] }", 56)]
    [InlineData("public fn run() -> int { var a: int[4] = [1, 2, 3, 4]; var i = 2; a[i] += 10; return a[i] }", 13)]
    [InlineData("public fn run() -> int { let a: int[4] = [1, 2, 3, 4]; var t = 0; for i in 0..a.length { t += a[i] }; return t }", 10)]
    [InlineData("public fn run() -> int { var a: int[3] = [1, 2, 3]; for ref x in a { x *= 2 }; return sum(a) }", 12)]
    [InlineData("public fn run() -> int { let a: int[3] = [1, 2, 3]; var t = 0; for x in a { t += x }; return t + sum(a) }", 12)]
    [InlineData("public fn run() -> int { var a: int[3] = [1, 2, 3]; let b = a; a[0] = 9; return b[0] * 10 + a[0] }", 19)]
    [InlineData("public fn run() -> int { var a: int[5] = [1, 2, 3, 4, 5]; return sum(a[1..3]) + sum(a[3..]) * 10 }", 95)]
    [InlineData("public fn run() -> int { let a: int[4] = [1, 2, 3, 4]; return at(a, 3) * 10 + length(a) }", 44)]
    [InlineData("public fn run() -> int { var g: int[3][3]; for y in 0..3 { for x in 0..3 { g[y][x] = y * 3 + x } }; return g[2][1] * 10 + g[1][2] }", 75)]
    [InlineData("public fn run() -> int { var v: Vec[2]; let i = 1; v[i].x = 3; v[0].y = 4; return v[1].x * 10 + v[0].y }", 34)]
    [InlineData("public fn run() -> int { var inv = Inventory([1, 2, 3, 4], 0); inv.put(1, 20); inv.put(3, 30); return inv.get(1) + inv.get(3) * 100 + inv.count * 10000 }", 23020)]
    [InlineData("public fn run() -> int { let bag = Bag(); let i = 2; bag.items[i] = 6; for ref x in bag.items { x += 1 }; return sum(bag.items) }", 9)]
    [InlineData("public fn run() -> int { table[1] = 80; var t = 0; for x in table { t += x }; return t }", 96)]
    [InlineData("public fn run() -> int { var es: Enemy[2] = [Enemy(), Enemy()]; let i = 1; es[i] = Enemy(); es[i].hp = 7; return es[0].hp + es[1].hp }", 12)]
    [InlineData("public fn run() -> int { var es: (Enemy, int)[2] = [(Enemy(), 1), (Enemy(), 2)]; for ref e in es { e.1 += e.0.hp }; return es[0].1 + es[1].1 }", 13)]
    [InlineData("public fn run() -> int { var a: int[2] = [1, 2]; let n = 1; g(ref a[n]); g(ref a[0]); return a[0] * 10 + a[1] }\nfn g(ref x: int) { x += 5 }", 67)]
    [InlineData("public fn run() -> int { let a = [Slots(), Slots()]; let i = 1; let j = 2; a[i].slots[j] = 5; var vs: Slots[2]; for ref v in vs { v.slots[j] = 7 }; return a[1].slots[2] + vs[1].slots[2] * 10 }", 75)]
    [InlineData("public fn run() -> int { let l: List<Slots> = [Slots(), Slots()]; let i = 1; let j = 2; l[i].slots[j] = grow(l); l[i].slots[j] += grow(l); l[i].slots[1] = grow(l); return l[1].slots[2] + l[1].slots[1] * 100 }", 918)]
    [InlineData("public fn run() -> int { let m: Map<int, Slots> = [1: Slots()]; let j = 2; m[1].slots[j] = 5; m[1].slots[0] = 6; var t = 0; for x in m[1].slots { t += x }; return t }", 11)]
    public void Values(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int { let s: Span<int> = [1, 2, 3]; return sum(s) }", 6)]
    [InlineData("public fn run() -> int => sum([4, 5]) + sum([])", 9)]
    [InlineData("public fn run() -> int { var t = 0; for i in 0..3 { t += sum([i, i, i]) }; return t }", 9)]
    [InlineData("public fn run() -> int => total(1, 2, 3) + total() + total(4) * 10", 46)]
    [InlineData("public fn run() -> int { let l: List<int> = [1, 2]; let a = [3, 4]; return total(l) + total(a) * 10 + total([5]) * 100 }", 573)]
    [InlineData("public fn run() -> int => scaled(2, 1, 1) * 10 + scaled(3)", 40)]
    [InlineData("public fn run() -> int => pick(1) + pick(1, 2) * 10 + pick() * 100", 221)]
    [InlineData("public fn run() -> int { let e = Enemy(); return hits(e, Enemy(), e) }", 11)]
    public void Frame(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int { let a: int[2] = [1, 2]; let n = 2; return a[n] }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { var a: int[2] = [1, 2]; let n = -1; a[n] = 0; return 0 }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { var a: int[2] = [1, 2]; return sum(a[1..3]) }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let l: List<Slots> = [Slots(), Slots()]; let i = 2; let j = 1; l[i].slots[j] = 4; return 0 }", "IndexOutOfRangeException")]
    public void Throws(string source, string exception)
    {
        using var script = new CompiledScript(Types + source);
        Assert.Equal(Thrud.Runtime.Status.Exception, script.TryCall("run", out _));
        ulong thrown = script.Instance.TakeException();
        Assert.Equal(exception, script.Instance.TypeNameOf(thrown));
        script.Instance.Release(thrown);
    }

    [Theory]
    [InlineData("fn f() { let a: int[0] }", "TH2129")]
    [InlineData("fn f(n: int) { let a: int[n] }", "TH4001")]
    [InlineData("fn f() { let a: i64[5000] }", "TH2130")]
    [InlineData("struct A { var x: B[4000] }\nstruct B { var y: int; var z: int }", "TH2130")]
    [InlineData("struct A { var x: int[1000000000] }\nfn f(a: A) -> A { var b = a; b.x[1] = 2; return b }", "TH2130")]
    [InlineData("struct A { var x: int[1000000000] = [1, 2] }\nfn f(i: int) -> int { let a = A(x: [0: 1]); for x in a.x { }; return a.x[i] + a.x.length }", "TH2130")]
    [InlineData("class A { prop x: int[1000000000] { get; set }; static var y: A2 = A2() }\nclass A2 { }", "TH2130")]
    [InlineData("enum A { None, One(x: int[1000000000]) }\nfn f(a: A) -> bool => a is .None", "TH2130")]
    [InlineData("struct Q<T> { var x: T[3000] }\nfn f(a: Q<Vec>) -> int { let b = a; return b.x[1].y }", "TH2159")]
    [InlineData("fn f() -> int { let a: int[2] = [1, 2]; return a[-1] }", "TH2131")]
    [InlineData("fn f() { let a: int[3] = [1, 2] }", "TH2132")]
    [InlineData("fn f() { let a: int[2] = [1, 2, 3] }", "TH2132")]
    [InlineData("fn f() -> int { let a: Enemy[2]; return a[0].hp }", "TH3001")]
    [InlineData("fn f() { let a: int[2] = [1, 2]; a[0] = 3 }", "TH2045")]
    [InlineData("fn f() { let a: int[2] = [1, 2]; let i = 0; a[i] = 3 }", "TH2045")]
    [InlineData("fn f() { let a: int[2] = [1, 2]; for ref x in a { } }", "TH2045")]
    [InlineData("fn f() { let a: int[2] = [1, 2]; let n = 1; g(ref a[n]) }\nfn g(ref x: int) { }", "TH2045")]
    [InlineData("fn f() -> Span<int> { var a: int[2] = [1, 2]; return a }", "TH2127")]
    [InlineData("fn f() -> Span<int> => [1, 2]", "TH2127")]
    [InlineData("fn f(params xs: Span<int>, y: int) { }", "TH2133")]
    [InlineData("fn f(params xs: int[]) { }", "TH2133")]
    [InlineData("fn f(params xs: Span<int> = []) { }", "TH2133")]
    [InlineData("fn f(params xs: Span<Nothing>) { }\nfn g() { f(1, 2) }", "TH2020")]
    [InlineData("fn f(params xs: Span<int>) { }\nfn g() { f(1, true) }", "TH2008")]
    public void Errors(string source, string code) => Assert.Contains(code, CompiledScript.Codes(Types + source));

    /// <summary>The size of the element is not known yet where the array is written.</summary>
    [Fact]
    public void ElementsDeclaredFurtherOn()
    {
        using var script = new CompiledScript("""
            struct Outer { var parts: Part[2]; var other: Pair<Part>[2] }
            struct Pair<T> { var items: T[2] }
            struct Part { var n: int; var x: f64 }

            public fn run() -> int {
                let part = Part(1, 2.0)
                let pair = Pair([part, Part(5, 6.0)])
                var a = Outer(parts: [part, Part(3, 4.0)], other: [pair, pair])
                a.parts[1].x = 9.0
                return a.parts[1].n * 100 + int(a.parts[1].x) * 10 + a.other[1].items[1].n
            }
            """);
        Assert.Equal(395, (int)script.Call("run"));
    }

    [Theory]
    [InlineData("struct S { var a: Enemy[2]; fn f(i: int) { a[i] = Enemy() } }", "views of the fixed arrays of this")]
    public void NotYet(string source, string what)
    {
        var diagnostics = CompiledScript.Compile(Types + source).Diagnostics;
        Assert.Contains(diagnostics, d => d.Code == "TH2001" && d.ToString().Contains(what, StringComparison.Ordinal));
    }

    [Fact]
    public void Listing()
    {
        string listing = CompiledScript.Disassemble(Types + """
            public fn run() -> int {
                var a: int[4] = [1, 2, 3, 4]
                let i = 2
                a[i] = 5
                return sum(a) + total(1, 2, 3)
            }
            """);
        output.WriteLine(listing);
        Assert.Contains("ViewPtr", listing, StringComparison.Ordinal);
        Assert.Contains("FramePtr", listing, StringComparison.Ordinal);
        Assert.DoesNotContain("NewArray", listing, StringComparison.Ordinal);
    }
}
