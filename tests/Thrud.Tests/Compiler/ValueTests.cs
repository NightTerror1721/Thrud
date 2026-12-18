using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Structs, tuples, references and <c>if</c> as an expression, compiled and run on the VM.</summary>
public sealed class ValueTests
{
    private static long Run(string source, string function = "run")
    {
        using var script = new CompiledScript(source);
        ulong value = script.Call(function);
        return source.Contains("-> int", StringComparison.Ordinal) ? (int)(uint)value : (long)value;
    }

    private const string Vec = """
        struct Vec {
            var x: int
            var y: int = 0

            readonly fn sum() -> int => x + y
            fn scale(k: int) { x *= k; y *= k }
            fn bump() -> int { x += 1; return x }
            static fn of(v: int) -> Vec => Vec(v, v)
        }

        """;

    [Theory]
    [InlineData("public fn run() -> int { let v = Vec(3, 4); return v.x * 10 + v.y }", 34)]
    [InlineData("public fn run() -> int { let v = Vec(5); return v.x * 10 + v.y }", 50)]
    [InlineData("public fn run() -> int { let v = Vec(y: 2, x: 7); return v.x * 10 + v.y }", 72)]
    [InlineData("public fn run() -> int { let v: Vec = { x: 1, y: 2 }; return v.sum() }", 3)]
    [InlineData("public fn run() -> int { var v = Vec(1, 2); v.x = 9; v.y += 1; return v.sum() }", 12)]
    [InlineData("public fn run() -> int { var v = Vec(1, 2); v.scale(3); return v.x * 10 + v.y }", 36)]
    [InlineData("public fn run() -> int { var v = Vec(1, 2); let a = v.bump(); return a * 100 + v.x * 10 + v.y }", 222)]
    [InlineData("public fn run() -> int { let v = Vec.of(4); return v.sum() }", 8)]
    [InlineData("public fn run() -> int { let v = Vec(1, 2); let w = v with { y: 5 }; return v.y * 10 + w.y }", 25)]
    [InlineData("public fn run() -> int { var v = Vec(1, 2); v = Vec(v.y, v.x); return v.x * 10 + v.y }", 21)]
    [InlineData("fn swap(v: Vec) -> Vec => Vec(v.y, v.x)\npublic fn run() -> int { let v = swap(Vec(1, 2)); return v.x * 10 + v.y }", 21)]
    [InlineData("fn get() -> Vec => Vec(6, 7)\npublic fn run() -> int => get().y", 7)]
    public void Structs(string source, long expected) => Assert.Equal(expected, Run(Vec + source));

    [Theory]
    [InlineData("""
        struct Box { var a: Vec; var b: Vec }
        public fn run() -> int { var b = Box(Vec(1, 2), Vec(3, 4)); b.a.y = 9; b.b.scale(2); return b.a.sum() * 100 + b.b.sum() }
        """, 1014)]
    [InlineData("""
        struct Counter {
            var n: int
            constructor(start: int) : n = start * 2 { n += 1 }
            constructor() : this(10);
        }
        public fn run() -> int { let a = Counter(1); let b = Counter(); return a.n * 100 + b.n }
        """, 321)]
    [InlineData("""
        struct P { let a: int; let b: int = 4 }
        public fn run() -> int { let p = P(4); return p.a * 10 + p.b }
        """, 44)]
    public void NestedAndConstructors(string source, long expected) => Assert.Equal(expected, Run(Vec + source));

    [Theory]
    [InlineData("public fn run() -> int { let t = (1, 2); return t.0 * 10 + t.1 }", 12)]
    [InlineData("public fn run() -> int { let t = (a: 3, b: 4); return t.a * 10 + t.b }", 34)]
    [InlineData("public fn run() -> int { let (a, b) = (5, 6); return a * 10 + b }", 56)]
    [InlineData("public fn run() -> int { var a = 1; var b = 2; (a, b) = (b, a); return a * 10 + b }", 21)]
    [InlineData("fn two() -> (int, int) => (7, 8)\npublic fn run() -> int { let (a, b) = two(); return a * 10 + b }", 78)]
    [InlineData("fn two() -> (q: int, r: int) => (q: 9, r: 1)\npublic fn run() -> int { let t = two(); return t.q * 10 + t.r }", 91)]
    [InlineData("public fn run() -> int { let (a, (b, c)) = (1, (2, 3)); return a * 100 + b * 10 + c }", 123)]
    [InlineData("public fn run() -> int { var a = 0; (a, _) = (4, 5); return a }", 4)]
    [InlineData("public fn run() -> int { var a: i64 = 0; var b = 0; (a, (_, b)) = (4, (5, 6)); return int(a) * 10 + b }", 46)]
    [InlineData("public fn run() -> i64 { let t: (i64, int) = (1, 2); return t.0 + t.1 }", 3)]
    public void Tuples(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("fn inc(ref x: int) { x += 1 }\npublic fn run() -> int { var a = 1; inc(ref a); inc(ref a); return a }", 3)]
    [InlineData("fn get(out x: int) { x = 5 }\npublic fn run() -> int { get(out let a); return a }", 5)]
    [InlineData("fn get(out x: int) { x = 5 }\npublic fn run() -> int { var a = 0; get(out a); return a }", 5)]
    [InlineData("fn get(out x: int) { x = 5 }\npublic fn run() -> int { get(out _); return 1 }", 1)]
    [InlineData("fn read(in v: Vec) -> int => v.x + v.y\npublic fn run() -> int { let v = Vec(2, 3); return read(v) + read(Vec(1, 1)) }", 7)]
    [InlineData("fn move(ref v: Vec, d: int) { v.x += d; v.y -= d }\npublic fn run() -> int { var v = Vec(5, 5); move(ref v, 2); return v.x * 10 + v.y }", 73)]
    [InlineData("fn inc(ref x: int) { x += 1 }\npublic fn run() -> int { var v = Vec(5, 5); inc(ref v.y); return v.x * 10 + v.y }", 56)]
    [InlineData("fn inc(ref x: int) { x += 1 }\nvar g = 4\npublic fn run() -> int { inc(ref g); return g }", 5)]
    public void References(string source, long expected) => Assert.Equal(expected, Run(Vec + source));

    [Theory]
    [InlineData("var g = Vec(1, 2)\npublic fn run() -> int { g.x += 5; g.scale(2); return g.sum() }", 16)]
    [InlineData("struct S { static var count = 3 }\npublic fn run() -> int { S.count += 1; return S.count }", 4)]
    [InlineData("var t: (int, int) = (1, 2)\npublic fn run() -> int { t.1 = 7; return t.0 + t.1 }", 8)]
    [InlineData("struct W { var x: int; static let Zero = W(5) }\npublic fn run() -> int => W.Zero.x", 5)]
    [InlineData("struct W { var x: int = if 2 > 1 => 3 else => 4 }\nfn pick(c: bool) -> int => if c => 1 else => 2\npublic fn run() -> int { let w = W(); return w.x * 10 + pick(false) }", 32)]
    public void Globals(string source, long expected) => Assert.Equal(expected, Run(Vec + source));

    [Theory]
    [InlineData("fn f(a: int) -> int => if a > 0 => 1 else => 2\npublic fn run() -> int => f(5) * 10 + f(-5)", 12)]
    [InlineData("fn f(a: int) -> int => a > 0 ? a : -a\npublic fn run() -> int => f(5) * 10 + f(-3)", 53)]
    [InlineData("fn f(a: int) -> int { let r = if a == 0 { 10 } else if a == 1 { let b = 3; b * 7 } else { 30 }; return r }\npublic fn run() -> int => f(0) + f(1) + f(2)", 61)]
    [InlineData("fn f(a: int) -> Vec => a > 0 ? Vec(a, 1) : Vec(1, a)\npublic fn run() -> int => f(3).x * 10 + f(-2).y", 28)]
    [InlineData("fn g() -> int => 4\nfn f(a: int) -> int => a + (a > 0 ? g() : 0) * 2\npublic fn run() -> int => f(1) * 10 + f(-1)", 89)]
    public void IfExpressions(string source, long expected) => Assert.Equal(expected, Run(Vec + source));
}
