using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// <c>stack struct</c>: values of the stack only, with fields of spans and of other stack structs. They live in
/// locals, parameters and results, and the compiler checks that the spans they hold never outlive the memory
/// those point to. Each program runs on the VM, and every object it makes must be gone when it ends.
/// </summary>
public sealed class StackStructTests(ITestOutputHelper output)
{
    private const string Types = """
        class Enemy { var hp: int = 5 }

        stack struct Window {
            let items: Span<int>
            var pos: int
            fn next() -> int { let x = items[pos]; pos += 1; return x }
            readonly fn hasMore() -> bool => pos < items.length
            readonly fn rest() -> Span<int> => items[pos..]
        }

        stack struct Pair { var a: Window; var b: Window }

        stack struct Held { var k: int; var s: Span<int>; var m: i8 }

        stack struct Nested { var x: i64; var h: Held; var t: Span<int> }

        stack struct Mixed { var e: Enemy; var es: Span<Enemy> }

        stack struct Slot {
            var s: Span<int>
            constructor(x: Span<int>) { s = x }
            fn set(x: Span<int>) { s = x }
        }

        readonly stack struct Frozen { let s: Span<int> }

        fn sum(xs: readonly Span<int>) -> int {
            var total = 0
            for x in xs { total += x }
            return total
        }

        fn drain(w: Window) -> int {
            var t = 0
            var v = w
            while v.hasMore() { t += v.next() }
            return t
        }

        fn make(xs: Span<int>) -> Window => Window(xs, 1)

        fn first(p: Pair) -> Window => p.a

        fn double(n: Nested) {
            for ref x in n.h.s { x *= 2 }
            n.t[0] = 100
        }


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
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4]; var w = Window(a, 0); return w.next() + w.next() * 10 }", 21)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4]; var w = Window(a, 2); var t = 0; for x in w.rest() { t += x }; return t }", 7)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4]; let w = make(a); return drain(w) * 10 + w.pos }", 91)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3]; let p = Pair(Window(a, 2), make(a)); return drain(p.a) + drain(first(p)) * 10 + drain(p.b) * 100 }", 533)]
    [InlineData("public fn run() -> int { var a = [1, 2, 3]; var b = [10, 20]; var n = Nested(5, Held(7, a, 1), b); double(n); n.h.s = n.t; n.h.s[1] += 1; return sum(a) + b[0] * 10 + b[1] * 10000 + n.h.k * 1000000 }", 7211012)]
    [InlineData("public fn run() -> int { let l: List<int> = [1, 2, 3]; var w = Window(l, 0); l.add(4); return drain(w) * 10 + l[3] }", 64)]
    [InlineData("public fn run() -> int { var f: int[3] = [4, 5, 6]; let w = Window(f, 1); f[2] = 9; return drain(w) }", 14)]
    [InlineData("public fn run() -> int => drain(Window([1, 2, 3], 0))", 6)]
    [InlineData("public fn run() -> int { let a = [1]; let b = [2, 3]; var s = Slot(a); s.set(b); return sum(s.s) }", 5)]
    [InlineData("public fn run() -> int { let e = Enemy(); let es = [Enemy(), e]; let m = Mixed(e, es); m.es[0].hp = 1; return m.e.hp * 10 + es[0].hp }", 51)]
    [InlineData("public fn run() -> int { let a = [3, 4]; let f = Frozen(a); return sum(f.s) }", 7)]
    [InlineData("public fn run() -> int { let a = [1, 2]; let b = [5]; let sb: Span<int> = b; var w = Window(a, 0); if a[0] == 1 { w = Window(sb, 0) }; return drain(w) }", 5)]
    public void Values(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("struct S { var w: Window }", "TH2125")]
    [InlineData("class C { var w: Window }", "TH2125")]
    [InlineData("var g: Window", "TH2125")]
    [InlineData("fn f() { let l: List<Window> = [] }", "TH2125")]
    [InlineData("fn f() { let a: Window[2] }", "TH2125")]
    [InlineData("fn f() { let t: (Window, int) }", "TH2125")]
    [InlineData("fn f() { let s: Span<Window> }", "TH2125")]
    [InlineData("fn f() -> Window { let a = [1, 2]; return Window(a, 0) }", "TH2127")]
    [InlineData("fn f() -> Pair { let a = [1]; return Pair(make(a), make(a)) }", "TH2127")]
    [InlineData("fn f(w: Window) -> Span<int> { let a = [1]; let v = Window(a, 0); return v.rest() }", "TH2127")]
    [InlineData("fn f(xs: Span<int>) { var s = Slot(xs); if true { let a = [3]; s.set(a) } }", "TH2126")]
    [InlineData("fn f(xs: Span<int>) { var s = Slot(xs); if true { let a = [3]; s.s = a } }", "TH2126")]
    [InlineData("fn f(xs: Span<int>) { var p = Pair(make(xs), make(xs)); if true { let a = [3]; p.a = make(a) } }", "TH2126")]
    [InlineData("stack struct T { var s: Span<int>; fn put() { let a = [1]; s = a } }", "TH2126")]
    [InlineData("stack struct T { var s: Span<int>; constructor() { let a = [1]; s = a } }", "TH2126")]
    [InlineData("fn f() -> int { let h: Held; return h.k }", "TH3001")]
    [InlineData("fn f() { let a = [1]; var f = Frozen(a); f.s = a }", "TH2044")]
    public void Errors(string source, string code) => Assert.Contains(code, CompiledScript.Codes(Types + source));

    [Theory]
    [InlineData("fn f(ref w: Window) { }", "a ref, in or out stack struct")]
    [InlineData("stack struct T { var s: Span<int> = [] }", "initial values of fields of stack-only types")]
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
                let a: int[] = [1, 2, 3]
                var w = Window(a, 0)
                return w.next() + drain(w)
            }
            """);
        output.WriteLine(listing);
        Assert.Contains("ArrayView", listing, StringComparison.Ordinal);
        Assert.DoesNotContain("New ", listing, StringComparison.Ordinal);
    }
}
