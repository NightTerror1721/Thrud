using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Spans: made from arrays and lists, sliced, read and written by index, walked with for and for ref, and copied
/// out with toArray and toList; for ref over arrays and lists too. Each program runs on the VM, and every object
/// it makes must be gone when it ends.
/// </summary>
public sealed class SpanTests(ITestOutputHelper output)
{
    private const string Types = """
        class Enemy {
            var hp: int = 5
        }

        struct Vec { var x: int; var y: int }

        fn sum(xs: Span<int>) -> int {
            var total = 0
            for x in xs { total += x }
            return total
        }

        fn twice(xs: Span<int>) {
            for ref x in xs { x *= 2 }
        }

        fn hit(es: Span<Enemy>) {
            for e in es { e.hp -= 1 }
        }

        fn firstHalf(xs: Span<int>) -> Span<int> => xs[..xs.length / 2]

        fn tail(xs: Span<int>) -> Span<int> {
            if xs.isEmpty { return xs }
            return xs[1..]
        }

        fn grow(l: List<int>) { l.add(0) }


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
    [InlineData("public fn run() -> int => sum([1, 2, 3])", 6)]
    [InlineData("public fn run() -> int { let l: List<int> = [1, 2, 3]; l.add(4); return sum(l) }", 10)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4, 5]; return sum(a[1..3]) }", 5)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4, 5]; return sum(a[1..=3]) }", 9)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4, 5]; return sum(a[..2]) + sum(a[3..]) * 10 }", 93)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4, 5]; return sum(a[..]) }", 15)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4, 5]; return sum(a[2..2]) }", 0)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4, 5, 6]; return sum(firstHalf(a)) }", 6)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3]; let s: Span<int> = a; return s.length * 10 + s[2] }", 33)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3]; let s: Span<int> = a; s[0] = 7; s[1] += 5; return a[0] * 10 + a[1] }", 77)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3]; let s: Span<int> = a; return s[1..].isEmpty ? 1 : 0 }", 0)]
    [InlineData("public fn run() -> int { let a: int[] = []; let s: Span<int> = a; return s.isEmpty ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4]; var s: Span<int> = a; var n = 0; while !s.isEmpty { n = n * 10 + s[0]; s = tail(s) }; return n }", 1234)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4]; twice(a[1..3]); return a[0] + a[1] * 10 + a[2] * 100 + a[3] * 1000 }", 4641)]
    [InlineData("public fn run() -> int { var a = [1, 2, 3]; for ref x in a { x += 10 }; return a[0] + a[2] }", 24)]
    [InlineData("public fn run() -> int { let l: List<int> = [1, 2, 3]; for ref x in l { x *= 3 }; return l[0] + l[1] + l[2] }", 18)]
    [InlineData("public fn run() -> int { let l: List<int> = [1, 2]; var n = 0; for ref x in l { x += 1; n += x }; return n * 100 + l[1] }", 503)]
    [InlineData("public fn run() -> int { let vs = [Vec(1, 2), Vec(3, 4)]; for ref v in vs { v.x += v.y }; return vs[0].x + vs[1].x * 10 }", 73)]
    [InlineData("public fn run() -> int { let es: List<Enemy> = [Enemy(), Enemy(), Enemy()]; hit(es); hit(es[1..]); return es[0].hp * 100 + es[1].hp * 10 + es[2].hp }", 433)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3, 4]; let b = a[1..3].toArray(); b[0] = 9; return a[1] * 10 + b[0] + b.length * 100 }", 229)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3]; let l = a[1..].toList(); l.add(5); return l.length * 100 + l[0] + l[2] * 10 }", 352)]
    [InlineData("public fn run() -> int { let es = [Enemy(), Enemy()]; let copy = es[..].toArray(); copy[0].hp = 1; return es[0].hp }", 1)]
    [InlineData("public fn run() -> int { var a = [1, 2]; let s: Span<int> = a; a = [5, 6, 7]; return s[1] + a.length * 10 }", 32)]
    [InlineData("public fn run() -> int { let l: List<int> = [1, 2]; let s: Span<int> = l; l.add(3); return s.length }", 2)]
    [InlineData("public fn run() -> int { var n = 0; for x in [1, 2, 3][1..] { n += x }; return n }", 5)]
    [InlineData("fn g(ref x: int) { x = 9 }\npublic fn run() -> int { let a = [1, 2]; let s: Span<int> = a; g(ref s[1]); return a[1] }", 9)]
    [InlineData("fn both(a: Span<int>, b: Span<int>) -> int => sum(a) * 10 + sum(b)\nfn make(n: int) -> int[] => [n, n]\nvar g: int = both(make(1), make(2))\nclass C { var total: int = both(make(3)[1..], make(4)) }\npublic fn run() -> int => g * 1000 + C().total", 24038)]
    public void Values(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int { let a = [1, 2]; let s: Span<int> = a; return s[2] }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let a = [1, 2]; let s: Span<int> = a; return s[-1] }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let a = [1, 2]; return sum(a[1..3]) }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let a = [1, 2]; let n = 2; return sum(a[n..1]) }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let a = [1, 2]; let n = -1; return sum(a[n..]) }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let l: List<int> = [1, 2]; for ref x in l { grow(l) }; return 0 }", "InvalidOperationException")]
    public void Throws(string source, string exception)
    {
        using var script = new CompiledScript(Types + source);
        Assert.Equal(Thrud.Runtime.Status.Exception, script.TryCall("run", out _));
        ulong thrown = script.Instance.TakeException();
        Assert.Equal(exception, script.Instance.TypeNameOf(thrown));
        script.Instance.Release(thrown);
    }

    [Theory]
    [InlineData("fn f(a: int[]) { let s: Span<int> = a; let m = s.indexOf(1) }", "'indexOf' of spans")]
    [InlineData("fn g(ref s: Span<int>) { }", "a ref, in or out span")]
    [InlineData("fn g(ref s: Span<int>) { }\nfn f(a: int[]) { var s: Span<int> = a; g(ref s) }", "a ref, in or out span")]
    public void NotYet(string source, string what)
    {
        var diagnostics = CompiledScript.Compile(source).Diagnostics;
        Assert.Contains(diagnostics, d => d.Code == "TH2001" && d.ToString().Contains(what, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("struct S { var s: Span<int> }", "TH2125")]
    [InlineData("var g: Span<int>", "TH2125")]
    [InlineData("fn f(a: int[]) { let t = (a[..], 1) }", "TH2125")]
    [InlineData("fn f() { let l: List<Span<int>> = [] }", "TH2125")]
    [InlineData("fn f() { let a: Span<int>[] = [] }", "TH2125")]
    [InlineData("fn f(a: int[]) { var s: Span<int> = a; if true { let b = [1]; s = b } }", "TH2126")]
    [InlineData("fn f(a: int[]) -> Span<int> => a", "TH2127")]
    [InlineData("fn f() -> Span<int> { let l: List<int> = [1]; return l[..] }", "TH2127")]
    [InlineData("fn f(s: Span<int>) -> Span<int> { let a = [1]; return a }", "TH2127")]
    [InlineData("fn f() { for ref i in 0..3 { } }", "TH2128")]
    [InlineData("fn f(m: Map<int, int>) { for ref x in m { } }", "TH2128")]
    [InlineData("fn f(s: Set<int>) { for ref x in s { } }", "TH2128")]
    [InlineData("fn f(a: int[]) { let s: Span<int> = a; s.length = 1 }", "TH2045")]
    [InlineData("fn f(a: int[]) { a[0..1] = a }", "TH2015")]
    [InlineData("fn f(a: i64[]) { let s: Span<int> = a }", "TH2008")]
    public void Errors(string source, string code) => Assert.Contains(code, CompiledScript.Codes(source));

    [Fact]
    public void Listing()
    {
        string listing = CompiledScript.Disassemble(Types + """
            public fn run() -> int {
                let a = [1, 2, 3, 4, 5, 6]
                twice(a[1..4])
                return sum(firstHalf(a))
            }
            fn heal(es: List<Enemy>) {
                for e in es[1..] { e.hp += 1 }
            }
            fn scale(vs: Vec[], k: int) {
                for ref v in vs { v.x *= k; v.y *= k }
            }
            """);
        output.WriteLine(listing);
        Assert.Contains("ArrayView", listing, StringComparison.Ordinal);
        Assert.Contains("ViewSlice", listing, StringComparison.Ordinal);
        Assert.Contains("ViewPtr", listing, StringComparison.Ordinal);
    }
}
