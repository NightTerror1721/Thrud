using Thrud.Compiler.Text;
using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Programs compiled from Thrud and run on the VM.</summary>
public sealed class CompilerTests
{
    /// <summary>Runs <c>run</c> and reads its result by the type it returns: 32-bit signed results are sign-extended.</summary>
    private static long Run(string source, string function = "run", params ulong[] arguments)
    {
        using var script = new CompiledScript(source);
        ulong value = script.Call(function, arguments);
        bool signed32 = source.Contains("-> int", StringComparison.Ordinal) || source.Contains("-> i8", StringComparison.Ordinal)
            || source.Contains("-> i16", StringComparison.Ordinal) || source.Contains("-> i32", StringComparison.Ordinal);
        return signed32 ? (int)(uint)value : (long)value;
    }

    private static string Fails(CompiledScript script, string function, params ulong[] arguments)
    {
        Assert.Equal(Status.Exception, script.TryCall(function, out _, arguments));
        ulong exception = script.Instance.TakeException();
        string type = script.Instance.TypeNameOf(exception);
        script.Instance.Release(exception);
        return type;
    }

    [Theory]
    [InlineData("public fn run() -> int => 1 + 2 * 3", 7)]
    [InlineData("public fn run() -> int { let a = 10; let b = 3; return a / b + a % b }", 4)]
    [InlineData("public fn run() -> int { var x = 5; x += 3; x *= 2; x -= 1; return x }", 15)]
    [InlineData("public fn run() -> int { var x = 5; x++; ++x; x--; return x }", 6)]
    [InlineData("public fn run() -> int { var x = 5; let y = x++; return y * 10 + x }", 56)]
    [InlineData("public fn run() -> int { let a = -7; return a >> 1 }", -4)]
    [InlineData("public fn run() -> u32 { let a: u32 = 0xFFFF_FFFE; return a >> 1 }", 0x7FFF_FFFF)]
    [InlineData("public fn run() -> int { let a = 6; return a & 3 | 8 ^ 1 }", 11)]
    [InlineData("public fn run() -> int { let a = 5; return ~a }", -6)]
    [InlineData("public fn run() -> i64 { let a: i64 = 3_000_000_000; return a * 2 }", 6_000_000_000)]
    [InlineData("public fn run() -> i64 { let a = 70000; return i64(a) * a }", 4_900_000_000)]
    [InlineData("public fn run() -> int { let a = 70000; return a * a }", 605_032_704)]
    public void Arithmetic(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> i8 { let a: i8 = 127; return a + 1 }", -128)]
    [InlineData("public fn run() -> u8 { let a: u8 = 200; return a * 2 }", 144)]
    [InlineData("public fn run() -> u8 { let a: u8 = 1; return a << 9 }", 2)]
    [InlineData("public fn run() -> u16 { let a: u16 = 1; return ~a }", 0xFFFE)]
    [InlineData("public fn run() -> i16 { let a: i16 = -32768; return -a }", -32768)]
    [InlineData("public fn run() -> u8 { var a: u8 = 255; a++; return a }", 0)]
    [InlineData("public fn run() -> u8 { let a: u8 = 1; var s = 9; return a << s }", 2)]
    public void SmallIntegersWrap(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int => int(3.7)", 3)]
    [InlineData("public fn run() -> int => int(-3.7)", -3)]
    [InlineData("public fn run() -> u8 { let f = 300.0; return u8(f) }", 255)]
    [InlineData("public fn run() -> i8 { let a = 300; return i8(a) }", 44)]
    [InlineData("public fn run() -> int { let a: i64 = 0x1_0000_0005; return int(a) }", 5)]
    [InlineData("public fn run() -> i64 { let a: u32 = 0xFFFF_FFFF; return a }", 0xFFFF_FFFF)]
    [InlineData("public fn run() -> i64 { let a = -1; return a }", -1)]
    [InlineData("public fn run() -> int { let c = 'A'; return int(c) + 1 }", 66)]
    [InlineData("public fn run() -> char { let n = 66; return char(n) }", 66)]
    public void Conversions(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> float { let a = 1.5; return a * 2.0 + 0.25 }", 3.25)]
    [InlineData("public fn run() -> f64 { let a: f64 = 1.0; return a / 4.0 }", 0.25)]
    [InlineData("public fn run() -> f64 { let a = 3; return a / 2.0 }", 1.5)]
    public void Floats(string source, double expected)
    {
        using var script = new CompiledScript(source);
        ulong bits = script.Call("run");
        double value = source.Contains("-> float", StringComparison.Ordinal) ? BitConverter.UInt32BitsToSingle((uint)bits) : BitConverter.UInt64BitsToDouble(bits);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("public fn run(a: int, b: int) -> bool => a < b", 1, 2, 1)]
    [InlineData("public fn run(a: int, b: int) -> bool => a > b", 1, 2, 0)]
    [InlineData("public fn run(a: int, b: int) -> bool => a >= b && b >= 0", 3, 2, 1)]
    [InlineData("public fn run(a: int, b: int) -> bool => a == 1 || b == 1", 0, 1, 1)]
    [InlineData("public fn run(a: int, b: int) -> bool => !(a != b)", 4, 4, 1)]
    [InlineData("public fn run(a: u32, b: u32) -> bool => a < b", 1, 0xFFFF_FFFF, 1)]
    [InlineData("public fn run(a: int, b: int) -> int { if a < b { return 1 } else if a == b { return 2 }; return 3 }", 5, 5, 2)]
    [InlineData("public fn run(a: int, b: int) -> int { if 10 > a && b != 0 { return a / b }; return -1 }", 9, 3, 3)]
    [InlineData("public fn run(a: float, b: float) -> bool => a < b", 0x3F80_0000, 0x4000_0000, 1)]
    [InlineData("public fn run(a: float, b: float) -> int { if !(a < b) { return 1 }; return 0 }", 0x7FC0_0000, 0x4000_0000, 1)]
    public void Comparisons(string source, ulong a, ulong b, long expected) => Assert.Equal(expected, Run(source, "run", a, b));

    [Theory]
    [InlineData("public fn run() -> int { var s = 0; for i in 0..10 { s += i }; return s }", 45)]
    [InlineData("public fn run() -> int { var s = 0; for i in 1..=10 { s += i }; return s }", 55)]
    [InlineData("public fn run() -> int { var s = 0; for i in 5..5 { s += 1 }; return s }", 0)]
    [InlineData("public fn run() -> int { var s = 0; for i in 5..=5 { s += 1 }; return s }", 1)]
    [InlineData("public fn run() -> int { var s = 0; for i in 0..=255u8 { s += 1 }; return s }", 256)]
    [InlineData("public fn run() -> int { var s = 0; var i = 0; while i < 5 { i++; s += i }; return s }", 15)]
    [InlineData("public fn run() -> int { var i = 10; do { i++ } while i < 5; return i }", 11)]
    [InlineData("public fn run() -> int { var s = 0; for i in 0..100 { if i == 7 { break }; if i % 2 == 0 { continue }; s += i }; return s }", 9)]
    [InlineData("public fn run() -> int { var s = 0; outer: for i in 0..10 { for j in 0..10 { if j == 3 { continue outer }; if i == 4 { break outer }; s += 1 } }; return s }", 12)]
    [InlineData("public fn run() -> int { var i = 0; while true { i++; if i == 6 { return i } } }", 6)]
    public void Loops(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("fn fib(n: int) -> int { if n < 2 { return n }; return fib(n - 1) + fib(n - 2) }\npublic fn run() -> int => fib(20)", 6765)]
    [InlineData("fn add(a: int, b: int) -> int => a + b\npublic fn run() -> int => add(add(1, 2), add(3, add(4, 5)))", 15)]
    [InlineData("fn sub(a: int, b: int = 10) -> int => a - b\npublic fn run() -> int => sub(b: 1, a: 5) * 100 + sub(30)", 420)]
    [InlineData("fn f(a: int) -> int => 1\nfn f(a: i64) -> int => 2\npublic fn run() -> int => f(1) * 10 + f(1i64)", 12)]
    [InlineData("fn f(a: float) -> int => 1\nfn f(a: f64) -> int => 2\npublic fn run() -> int => f(1) * 10 + f(1.0)", 11)]
    [InlineData("fn g(a: int) -> int => a * 2\nfn h() -> int => 3\npublic fn run() -> int => g(1) + g(h()) * h()", 20)]
    [InlineData("fn noop() { }\npublic fn run() -> int { noop(); return 4 }", 4)]
    public void Calls(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("const A = 3\nconst B = A * 4\npublic fn run() -> int => B + 1", 13)]
    [InlineData("const A: i64 = 1 << 40\npublic fn run() -> i64 => A", 1L << 40)]
    [InlineData("var counter = 5\npublic fn run() -> int { counter += 2; return counter }", 7)]
    [InlineData("let base: int = seed() * 2\nfn seed() -> int => 21\npublic fn run() -> int => base", 42)]
    [InlineData("var flag = false\nvar small: i8 = -3\npublic fn run() -> int { flag = !flag; if flag { return int(small) }; return 0 }", -3)]
    [InlineData("var big: i64 = 0\npublic fn run() -> i64 { big = 1 << 40; big += 1; return big }", (1L << 40) + 1)]
    public void GlobalsAndConstants(string source, long expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void ModulesWithoutAModuleLineAreNamedAfterTheirPath()
    {
        string Name(string path) => global::Thrud.Compiler.Compilation.Create(SourceText.From("public fn run() -> int => 1", path)).Emit().Modules[0].Name;
        Assert.Equal("ai.boss", Name("ai/boss.thrud"));
        Assert.Equal("main", Name(""));
        Assert.Equal("boss", Name(Path.Combine(Path.GetTempPath(), "boss.thrud")));
    }

    [Fact]
    public void DivisionTraps()
    {
        using var script = new CompiledScript("public fn div(a: int, b: int) -> int => a / b");
        Assert.Equal("DivideByZeroException", Fails(script, "div", 1, 0));
        Assert.Equal("OverflowException", Fails(script, "div", unchecked((uint)int.MinValue), unchecked((uint)-1)));
    }

    [Fact]
    public void InvalidCharTraps()
    {
        using var script = new CompiledScript("public fn c(a: int) -> char => char(a)\npublic fn w(a: i64) -> char => char(a)");
        Assert.Equal("InvalidCharException", Fails(script, "c", 0xD800));
        Assert.Equal("InvalidCharException", Fails(script, "w", 0x1_0000_0041));
        Assert.Equal("InvalidCharException", Fails(script, "w", unchecked((ulong)-1)));
        Assert.Equal(0x41UL, script.Call("w", 0x41));
        Assert.Equal(0x10FFFFUL, script.Call("w", 0x10FFFF));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(4, 8)]
    [InlineData(-3, 0)]
    public void RangeEndFromParameter(int n, long expected) =>
        Assert.Equal(expected, Run("public fn run(n: int) -> int { var s = 0; for i in 0..n { s += 2 }; return s }", "run", unchecked((uint)n)));

    [Fact]
    public void ManyLocalsSpanSeveralWordsOfTheFlowSets()
    {
        // 150 locals: the sets of the flow analysis and of the register allocator take three words.
        string body = string.Concat(Enumerable.Range(1, 150).Select(i => $"let v{i} = v{i - 1} + {i}; "));
        Assert.Equal(150 * 151 / 2, Run($"public fn run() -> int {{ let v0 = 0; {body}return v150 }}"));
        Assert.Contains("TH3001", CompiledScript.Codes($"fn f(c: bool) -> int {{ let v0 = 0; {body}var late: int; if c {{ late = 1 }}; return late + v150 }}"));
    }

    [Fact]
    public void LongJumpsAreRelaxed()
    {
        // A body longer than the 16-bit offset of a fused compare-and-jump.
        string body = string.Concat(Enumerable.Repeat("s = s * 3 + i; ", 20000));
        long expected = 0;
        for (int i = 0; i < 3; i++)
        {
            for (int r = 0; r < 20000; r++)
            {
                expected = (int)(expected * 3 + i);
            }
        }

        Assert.Equal(expected, Run($"public fn run() -> int {{ var s = 0; for i in 0..3 {{ {body} }}; return s }}"));
    }

    [Fact]
    public void DeepRecursionStopsWithStackOverflow()
    {
        using var script = new CompiledScript("fn down(n: int) -> int => down(n + 1) + 1\npublic fn run() -> int => down(0)");
        Assert.Equal(Status.StackOverflow, script.TryCall("run", out _));
    }

    [Theory]
    [InlineData("n(4) + s(\"abc\").byteLength", 7)]
    [InlineData("n(4) + a(3).length", 7)]
    [InlineData("n(4) + a(3)[n(1)]", 5)]
    [InlineData("n(4) + (n(1) == 1 ? n(2) : n(3))", 6)]
    [InlineData("n(4) < s(\"abc\").byteLength ? 1 : 2", 2)]
    [InlineData("n(4) + (m(5) ?? 1)", 9)]
    public void AResultOutlivesTheCallAfterIt(string expression, int expected)
    {
        using var script = new CompiledScript($"""
            fn n(x: int) -> int => x
            fn m(x: int) -> int? => x
            fn s(x: string) -> string => x
            fn a(x: int) -> int[] => [1, 1, 1]
            public fn run() -> int => {expression}
            """);
        Assert.Equal(expected, (int)script.Call("run"));
    }
}
