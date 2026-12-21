using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>checked(…)</c> and <c>checked { … }</c>: integer operations and conversions that throw instead of wrapping.</summary>
public sealed class CheckedTests
{
    private const long Threw = -999;

    /// <summary>Runs an expression with <c>x</c> and <c>y</c> of the given type, as an i64; <see cref="Threw"/> when it overflows.</summary>
    private static long Eval(string expression, string type, string x, string y = "0")
    {
        using var script = new CompiledScript($$"""
            fn f(x: {{type}}, y: {{type}}) -> i64 { return i64({{expression}}) }
            public fn run() -> i64 { try { return f({{x}}, {{y}}) } catch e: OverflowException { return {{Threw}} } }
            """);
        return (long)script.Call("run");
    }

    private static long Run(string source)
    {
        using var script = new CompiledScript(source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    [Theory]
    [InlineData("i8", "-128", "127")]
    [InlineData("u8", "0", "255")]
    [InlineData("i16", "-32768", "32767")]
    [InlineData("u16", "0", "65535")]
    [InlineData("i32", "-2147483648", "2147483647")]
    [InlineData("u32", "0", "4294967295")]
    [InlineData("i64", "-9223372036854775808", "9223372036854775807")]
    public void ArithmeticAtTheLimits(string type, string min, string max)
    {
        long low = long.Parse(min), high = long.Parse(max);
        Assert.Equal(high, Eval("checked(x + y)", type, $"{max} - 1", "1"));
        Assert.Equal(Threw, Eval("checked(x + y)", type, max, "1"));
        Assert.Equal(high, Eval("checked(x + 1)", type, $"{max} - 1"));
        Assert.Equal(Threw, Eval("checked(x + 1)", type, max));
        Assert.Equal(Threw, Eval("checked(1 + x)", type, max));
        Assert.Equal(low, Eval("checked(x - y)", type, $"{min} + 1", "1"));
        Assert.Equal(Threw, Eval("checked(x - y)", type, min, "1"));
        Assert.Equal(low, Eval("checked(x - 1)", type, $"{min} + 1"));
        Assert.Equal(Threw, Eval("checked(x - 1)", type, min));
        Assert.Equal(Threw, Eval("checked(x * y)", type, max, "2"));
        Assert.Equal(Threw, Eval("checked(x * 2)", type, max));
        Assert.Equal(Threw, Eval("checked(x * y)", type, max, max));
        Assert.Equal(high, Eval("checked(x * y)", type, max, "1"));
        Assert.Equal(low, Eval("x + y", type, max, "1"));
        if (low < 0)
        {
            Assert.Equal(Threw, Eval("checked(-x)", type, min));
            Assert.Equal(-high, Eval("checked(-x)", type, max));
            Assert.Equal(Threw, Eval("checked(x * y)", type, min, "-1"));
        }
    }

    [Theory]
    [InlineData("checked(x + y)", "18446744073709551615u64", "1", Threw)]
    [InlineData("checked(x + y)", "18446744073709551614u64", "1", -1)]
    [InlineData("checked(x - y)", "1", "2", Threw)]
    [InlineData("checked(x - 1)", "0", "0", Threw)]
    [InlineData("checked(x - 1)", "1", "0", 0)]
    [InlineData("checked(x + 1)", "18446744073709551615u64", "0", Threw)]
    [InlineData("checked(x + 18446744073709551615u64)", "1", "0", Threw)]
    [InlineData("checked(x + 18446744073709551615u64)", "0", "0", -1)]
    [InlineData("checked(x * y)", "4294967296", "4294967296", Threw)]
    [InlineData("checked(x * 3)", "5", "0", 15)]
    public void UnsignedLong(string expression, string x, string y, long expected) => Assert.Equal(expected, Eval(expression, "u64", x, y));

    /// <summary>Every pair of integer types, with the limits of both: the value, or an exception when it is out of range.</summary>
    [Fact]
    public void ConversionsBetweenIntegers()
    {
        (string Name, Int128 Min, Int128 Max)[] types =
        [
            ("i8", sbyte.MinValue, sbyte.MaxValue), ("u8", 0, byte.MaxValue), ("i16", short.MinValue, short.MaxValue), ("u16", 0, ushort.MaxValue),
            ("i32", int.MinValue, int.MaxValue), ("u32", 0, uint.MaxValue), ("i64", long.MinValue, long.MaxValue), ("u64", 0, ulong.MaxValue),
        ];
        var source = new System.Text.StringBuilder();
        foreach (var from in types)
        {
            foreach (var to in types)
            {
                source.AppendLine($"public fn {from.Name}_{to.Name}(x: {from.Name}) -> {to.Name} {{ return checked({to.Name}(x)) }}");
            }
        }

        using var script = new CompiledScript(source.ToString());
        foreach (var from in types)
        {
            foreach (var to in types)
            {
                foreach (Int128 value in types.SelectMany(t => new[] { t.Min - 1, t.Min, t.Max, t.Max + 1 }).Where(v => v >= from.Min && v <= from.Max).Distinct())
                {
                    string name = $"{from.Name}_{to.Name}";
                    Status status = script.TryCall(name, out ulong result, Register(from.Name, value));
                    bool fits = value >= to.Min && value <= to.Max;
                    Assert.True(status == (fits ? Status.Ok : Status.Exception), $"{name}({value}): {status}");
                    if (fits)
                    {
                        Assert.True(result == Register(to.Name, value), $"{name}({value}) = {result:x}");
                    }
                }
            }
        }

        static ulong Register(string type, Int128 value) => type is "i64" or "u64" ? (ulong)value : (uint)value;
    }

    [Theory]
    [InlineData("checked(u8(x))", "255.9", 255)]
    [InlineData("checked(u8(x))", "-0.5", 0)]
    [InlineData("checked(u8(x))", "256.0", Threw)]
    [InlineData("checked(i8(x))", "-128.5", -128)]
    [InlineData("checked(i8(x))", "-129.0", Threw)]
    [InlineData("checked(i32(x))", "3000000000.0", Threw)]
    [InlineData("checked(u32(x))", "3000000000.0", 3000000000)]
    [InlineData("checked(u32(x))", "-1.0", Threw)]
    [InlineData("checked(i64(x))", "-5.7", -5)]
    [InlineData("checked(i64(x))", "1e19", Threw)]
    [InlineData("checked(u64(x))", "1e20", Threw)]
    [InlineData("checked(i32(x))", "0.0 / 0.0", Threw)]
    [InlineData("i32(x)", "3000000000.0", 2147483647)]
    public void ConversionsFromFloats(string expression, string x, long expected)
    {
        Assert.Equal(expected, Eval(expression, "f64", x));
        Assert.Equal(expected, Eval(expression, "f32", x));
    }

    [Theory]
    // The block: compound assignments, ++ and --, on locals, fields, elements and properties.
    [InlineData("public fn run() -> int { var x: u8 = 250; try { checked { while true { x += 1 } } } catch e: OverflowException { return x }; return 0 }", 255)]
    [InlineData("public fn run() -> int { var x: i8 = -120; try { checked { while true { x-- } } } catch e: OverflowException { return x }; return 0 }", -128)]
    [InlineData("public fn run() -> int { var x: u32 = 3; var n = 0; try { checked { while true { x--; n++ } } } catch { return n }; return 0 }", 3)]
    [InlineData("class C { var v: u8 = 254 }\npublic fn run() -> int { let c = C(); try { checked { c.v++; c.v++ } } catch e: OverflowException { return c.v }; return 0 }", 255)]
    [InlineData("public fn run() -> int { let a: u16[] = [65534]; try { checked { a[0]++; a[0] += 1 } } catch e: OverflowException { return a[0] }; return 0 }", 65535)]
    [InlineData("class C { var w: int = 2147483646; prop v: int { get => w; set { w = value } } }\npublic fn run() -> int { let c = C(); try { checked { c.v++; let old = c.v++ } } catch e: OverflowException { return c.v - 2147483640 }; return 0 }", 7)]
    // A variable keeps its value when the operation that would write it throws.
    [InlineData("fn f(big: i64) -> int { var x: u8 = 7; try { x = checked(u8(big)) } catch { }; return x }\npublic fn run() -> int => f(300)", 7)]
    [InlineData("fn f(n: i16) -> int { var x: i16 = n; try { x = checked(x * x) } catch { }; return x }\npublic fn run() -> int => f(200) + f(20)", 600)]
    // Only what is written inside: not the functions called, nor what follows; a lambda is written inside.
    [InlineData("fn next(x: u8) -> u8 { return x + 1 }\npublic fn run() -> int { let m: u8 = 255; return checked(next(m)) }", 0)]
    [InlineData("public fn run() -> int { var x: u8 = 255; checked { let y = x }; x++; return x }", 0)]
    [InlineData("public fn run() -> int { var f: fn(u8) -> u8; checked { f = (x: u8) => x + 1 }; try { return f(255) } catch e: OverflowException { return 5 } }", 5)]
    [InlineData("public fn run() -> int { let m: u8 = 255; let a = checked(m - 1) + 2; return a }", 0)]
    // Floats, the bits and the shifts do not change, and dividing by zero is its own exception.
    [InlineData("public fn run() -> int { let x: u8 = 255; let f: f32 = 3.0e38; checked { let g = f * 10.0; return int(x << 1) + (g > f ? 1 : 0) } }", 255)]
    [InlineData("public fn run() -> int { let z = 0; try { return checked(5 / z) } catch e: DivideByZeroException { return 4 } }", 4)]
    [InlineData("public fn run() -> int { let z = -2147483648; let m = -1; try { return checked(z / m) } catch e: OverflowException { return 6 } }", 6)]
    // Constants: folded when they fit, thrown when they run otherwise.
    [InlineData("const K: u8 = checked(200 + 55)\npublic fn run() -> int => K", 255)]
    [InlineData("public fn run() -> int { let m = 2147483647; try { return checked(2147483647 + 1) } catch e: OverflowException { return 8 } }", 8)]
    [InlineData("public fn run() -> int { try { return checked(u8(300)) } catch e: OverflowException { return 9 } }", 9)]
    // The end of a block is a way out like any other.
    [InlineData("public fn run() -> int { var n = 0; { checked { defer { n += 1 }; n = 10 } }; return n }", 11)]
    // A character always fits in 32 bits, and may not in fewer.
    [InlineData("fn f(c: char) -> int { try { return checked(u8(c)) } catch e: OverflowException { return checked(int(c)) } }\npublic fn run() -> int => f('A') + f('\\u{1F600}')", 128577)]
    public void Programs(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("const K: u8 = checked(200u8 + 56u8)")]
    [InlineData("const K: i32 = checked(-(-2147483648))")]
    [InlineData("const K: u8 = checked(u8(300))")]
    [InlineData("const K: u8 = checked(u8(-1.5))")]
    [InlineData("const K: u64 = checked(18446744073709551615u64 * 18446744073709551615u64)")]
    public void ConstantsThatOverflow(string source) => Assert.Equal(["TH4004"], CompiledScript.Codes(source));

    [Fact]
    public void Bytecode()
    {
        string listing = CompiledScript.Disassemble("""
            public fn add(a: int, b: int) -> int => checked(a + b)
            public fn step(a: u64) -> u64 => checked(a - 1)
            public fn small(a: u8, b: u8) -> u8 => checked(a + b)
            public fn narrow(a: i64) -> u8 => checked(u8(a))
            public fn fits(a: u8) -> int => checked(int(a) + 0 * 5)
            """);
        foreach (string expected in (string[])["AddChkS32", "AddKChkU64", "Add32", "Chk8U", "Chk64ToU32"])
        {
            Assert.Contains(expected, listing);
        }
    }
}
