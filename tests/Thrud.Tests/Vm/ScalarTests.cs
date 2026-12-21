using Thrud.Runtime;
using Xunit;
using static Thrud.Tests.Vm.Script;

namespace Thrud.Tests.Vm;

public sealed class ScalarTests
{
    private const uint Min32 = 0x8000_0000;
    private const ulong Min64 = 0x8000_0000_0000_0000;
    private const ulong Garbage = 0xDEAD_BEEF_0000_0000;

    public static TheoryData<string, ulong, ulong, ulong> Binary => new()
    {
        { "Add32", uint.MaxValue, 2, 1 },
        { "Sub32", 1, 2, uint.MaxValue },
        { "Mul32", 0x10001, 0x10001, 0x20001 },
        { "DivS32", U(-7), 2, U(-3) },
        { "DivU32", U(-7), 2, 0x7FFFFFFC },
        { "DivS8", U(-128), 2, U(-64) },
        { "DivS16", U(-32768), 2, U(-16384) },
        { "RemS32", U(-7), 2, U(-1) },
        { "RemS32", Min32, U(-1), 0 },
        { "RemU32", U(-7), 10, 9 },
        { "And32", 0b1100, 0b1010, 0b1000 },
        { "Or32", 0b1100, 0b1010, 0b1110 },
        { "Xor32", 0b1100, 0b1010, 0b0110 },
        { "Shl32", 1, 33, 2 },
        { "ShrS32", Min32, 35, 0xF000_0000 },
        { "ShrU32", Min32, 35, 0x1000_0000 },
        { "Add64", ulong.MaxValue, 2, 1 },
        { "Sub64", 1, 2, ulong.MaxValue },
        { "Mul64", 1ul << 40, 1ul << 23, 1ul << 63 },
        { "DivS64", L(-7), 2, L(-3) },
        { "DivU64", L(-7), 2, 0x7FFF_FFFF_FFFF_FFFC },
        { "RemS64", Min64, L(-1), 0 },
        { "RemS64", L(-7), 2, L(-1) },
        { "RemU64", 17, 5, 2 },
        { "And64", 0b1100, 0b1010, 0b1000 },
        { "Or64", 0b1100, 0b1010, 0b1110 },
        { "Xor64", 0b1100, 0b1010, 0b0110 },
        { "Shl64", 1, 65, 2 },
        { "ShrS64", Min64, 67, 0xF000_0000_0000_0000 },
        { "ShrU64", Min64, 67, 0x1000_0000_0000_0000 },
        { "AddF32", F32(1.5f), F32(2.25f), F32(3.75f) },
        { "SubF32", F32(1.5f), F32(2.25f), F32(-0.75f) },
        { "MulF32", F32(1.5f), F32(2f), F32(3f) },
        { "DivF32", F32(1f), F32(0f), F32(float.PositiveInfinity) },
        { "RemF32", F32(-7.5f), F32(2f), F32(-1.5f) },
        { "MinF32", F32(0f), F32(-0f), F32(-0f) },
        { "MaxF32", F32(-0f), F32(0f), F32(0f) },
        { "AddF64", F64(0.1), F64(0.2), F64(0.1 + 0.2) },
        { "SubF64", F64(1.5), F64(2.25), F64(-0.75) },
        { "MulF64", F64(1.5), F64(2), F64(3) },
        { "DivF64", F64(-1), F64(0), F64(double.NegativeInfinity) },
        { "RemF64", F64(-7.5), F64(2), F64(-1.5) },
        { "MinF64", F64(3), F64(2), F64(2) },
        { "MaxF64", F64(3), F64(2), F64(3) },
        { "Eq32", Garbage | 5, 5, 1 },
        { "Ne32", Garbage | 5, 5, 0 },
        { "LtS32", U(-1), 0, 1 },
        { "LeS32", 0, 0, 1 },
        { "LtU32", U(-1), 0, 0 },
        { "LeU32", 1, 0, 0 },
        { "Eq64", Garbage | 5, 5, 0 },
        { "Ne64", Garbage | 5, 5, 1 },
        { "LtS64", L(-1), 0, 1 },
        { "LeS64", 1, 0, 0 },
        { "LtU64", L(-1), 0, 0 },
        { "LeU64", 0, 0, 1 },
        { "EqF32", F32(0f), F32(-0f), 1 },
        { "EqF32", F32(float.NaN), F32(float.NaN), 0 },
        { "NeF32", F32(float.NaN), F32(float.NaN), 1 },
        { "LtF32", F32(1), F32(2), 1 },
        { "LeF32", F32(float.NaN), F32(2), 0 },
        { "EqF64", F64(1), F64(1), 1 },
        { "NeF64", F64(double.NaN), F64(1), 1 },
        { "LtF64", F64(2), F64(1), 0 },
        { "LeF64", F64(1), F64(1), 1 },
    };

    public static TheoryData<string, ulong, ulong> Unary => new()
    {
        { "Neg32", Min32, Min32 },
        { "Neg32", 1, U(-1) },
        { "Not32", 0, uint.MaxValue },
        { "Neg64", 1, ulong.MaxValue },
        { "Not64", 0, ulong.MaxValue },
        { "Wrap8S", 0x1FF, U(-1) },
        { "Wrap8U", 0x1FF, 0xFF },
        { "Wrap16S", 0x1FFFF, U(-1) },
        { "Wrap16U", 0x1FFFF, 0xFFFF },
        { "NegF32", F32(0f), F32(-0f) },
        { "AbsF32", F32(-2f), F32(2f) },
        { "SqrtF32", F32(9f), F32(3f) },
        { "FloorF32", F32(-1.5f), F32(-2f) },
        { "CeilF32", F32(-1.5f), F32(-1f) },
        { "RoundF32", F32(2.5f), F32(2f) },
        { "TruncF32", F32(-1.9f), F32(-1f) },
        { "NegF64", F64(1), F64(-1) },
        { "AbsF64", F64(-2), F64(2) },
        { "SqrtF64", F64(9), F64(3) },
        { "FloorF64", F64(-1.5), F64(-2) },
        { "CeilF64", F64(-1.5), F64(-1) },
        { "RoundF64", F64(3.5), F64(4) },
        { "TruncF64", F64(1.9), F64(1) },
        { "NotB", 1, 0 },
        { "ExtS32To64", U(-2), L(-2) },
        { "ExtU32To64", U(-2), U(-2) },
        { "Wrap64To32", Garbage | 7, 7 },
        { "ConvS32ToF32", U(-2), F32(-2) },
        { "ConvS32ToF64", U(-2), F64(-2) },
        { "ConvU32ToF32", uint.MaxValue, F32(4294967296f) },
        { "ConvU32ToF64", uint.MaxValue, F64(4294967295) },
        { "ConvS64ToF32", L(-2), F32(-2) },
        { "ConvS64ToF64", L(-2), F64(-2) },
        { "ConvU64ToF32", ulong.MaxValue, F32(18446744073709551616f) },
        { "ConvU64ToF64", ulong.MaxValue, F64(18446744073709551616.0) },
        { "ConvF32ToS32", F32(-1.9f), U(-1) },
        { "ConvF32ToS32", F32(float.NaN), 0 },
        { "ConvF32ToS32", F32(1e20f), int.MaxValue },
        { "ConvF32ToS32", F32(-1e20f), Min32 },
        { "ConvF32ToU32", F32(-1f), 0 },
        { "ConvF32ToU32", F32(1e20f), uint.MaxValue },
        { "ConvF32ToS64", F32(1e30f), long.MaxValue },
        { "ConvF32ToU64", F32(1e30f), ulong.MaxValue },
        { "ConvF64ToS32", F64(-2147483648.9), Min32 },
        { "ConvF64ToS32", F64(2147483647.9), int.MaxValue },
        { "ConvF64ToU32", F64(4294967295.5), uint.MaxValue },
        { "ConvF64ToU32", F64(double.NaN), 0 },
        { "ConvF64ToS64", F64(-1e30), Min64 },
        { "ConvF64ToS64", F64(double.NaN), 0 },
        { "ConvF64ToU64", F64(double.NegativeInfinity), 0 },
        { "ConvF32ToF64", F32(1.5f), F64(1.5) },
        { "ConvF64ToF32", F64(0.1), F32(0.1f) },
        { "Sat8S", 1000, 127 },
        { "Sat8S", U(-1000), U(-128) },
        { "Sat8U", U(-1), 0 },
        { "Sat16S", 40000, 32767 },
        { "Sat16U", 70000, 65535 },
        { "CheckChar", 0x10FFFF, 0x10FFFF },
        { "IsNull", 0, 1 },
    };

    public static TheoryData<string, ulong, int, ulong> Immediate => new()
    {
        { "AddK32", 1, -3, U(-2) },
        { "MulK32", 5, -2, U(-10) },
        { "AndK32", U(-1), -256, 0xFFFF_FF00 },
        { "OrK32", 1, -2, U(-1) },
        { "XorK32", 1, -1, U(-2) },
        { "ShlK32", 1, 4, 16 },
        { "ShrSK32", Min32, 31, U(-1) },
        { "ShrUK32", Min32, 31, 1 },
        { "AddK64", 1, -3, L(-2) },
        { "MulK64", 5, -2, L(-10) },
        { "AndK64", L(-1), -256, L(-256) },
        { "OrK64", 1, -2, L(-1) },
        { "XorK64", 1, -1, L(-2) },
        { "ShlK64", 1, 40, 1ul << 40 },
        { "ShrSK64", Min64, 63, L(-1) },
        { "ShrUK64", Min64, 63, 1 },
    };

    /// <summary>Comparison, operands and whether it jumps.</summary>
    public static TheoryData<string, ulong, ulong, bool> Jumps => new()
    {
        { "JmpEq32", Garbage | 1, 1, true },
        { "JmpNe32", 1, 1, false },
        { "JmpLtS32", U(-1), 0, true },
        { "JmpLeS32", 1, 0, false },
        { "JmpLtU32", U(-1), 0, false },
        { "JmpLeU32", 0, 0, true },
        { "JmpEq64", Garbage | 1, 1, false },
        { "JmpNe64", Garbage | 1, 1, true },
        { "JmpLtS64", L(-1), 0, true },
        { "JmpLeS64", 0, 0, true },
        { "JmpLtU64", L(-1), 0, false },
        { "JmpLeU64", 1, 0, false },
        { "JmpEqF32", F32(float.NaN), F32(float.NaN), false },
        { "JmpNeF32", F32(float.NaN), F32(float.NaN), true },
        { "JmpLtF32", F32(1), F32(2), true },
        { "JmpLeF32", F32(3), F32(2), false },
        { "JmpNotLtF32", F32(float.NaN), F32(2), true },
        { "JmpNotLeF32", F32(1), F32(2), false },
        { "JmpEqF64", F64(1), F64(1), true },
        { "JmpNeF64", F64(1), F64(1), false },
        { "JmpLtF64", F64(double.NaN), F64(1), false },
        { "JmpLeF64", F64(1), F64(1), true },
        { "JmpNotLtF64", F64(1), F64(2), false },
        { "JmpNotLeF64", F64(double.NaN), F64(2), true },
    };

    public static TheoryData<string, int, short, bool> ConstantJumps => new()
    {
        { "JmpEqK32", -5, -5, true },
        { "JmpNeK32", -5, -5, false },
        { "JmpLtSK32", -6, -5, true },
        { "JmpLeSK32", -4, -5, false },
        { "JmpGtSK32", -4, -5, true },
        { "JmpGeSK32", -6, -5, false },
    };

    [Theory]
    [MemberData(nameof(Binary))]
    public void BinaryOperations(string op, ulong left, ulong right, ulong expected)
    {
        using var script = new Script($$"""
            public fn f(a: i64, b: i64) -> (i64) {
              {{op}} a, a, b
              Ret1 a
            }
            """);
        Assert.Equal(expected, script.Call("f", left, right));
    }

    [Theory]
    [MemberData(nameof(Unary))]
    public void UnaryOperations(string op, ulong value, ulong expected)
    {
        using var script = new Script($$"""
            public fn f(a: i64) -> (i64) {
              var t
              {{op}} t, a
              Ret1 t
            }
            """);
        Assert.Equal(expected, script.Call("f", value));
    }

    [Theory]
    [MemberData(nameof(Immediate))]
    public void ImmediateOperations(string op, ulong value, int constant, ulong expected)
    {
        using var script = new Script($$"""
            public fn f(a: i64) -> (i64) {
              {{op}} a, a, {{constant}}
              Ret1 a
            }
            """);
        Assert.Equal(expected, script.Call("f", value));
    }

    [Theory]
    [MemberData(nameof(Jumps))]
    public void FusedJumps(string op, ulong left, ulong right, bool jumps)
    {
        using var script = new Script($$"""
            public fn f(a: i64, b: i64) -> (i32) {
              {{op}} a, b, yes
              LoadK32 a, 0
              Ret1 a
            yes:
              LoadK32 a, 1
              Ret1 a
            }
            """);
        Assert.Equal(jumps ? 1ul : 0, script.Call("f", left, right));
    }

    [Theory]
    [MemberData(nameof(ConstantJumps))]
    public void FusedJumpsWithConstant(string op, int value, short constant, bool jumps)
    {
        using var script = new Script($$"""
            public fn f(a: i32) -> (i32) {
              {{op}} a, {{constant}}, yes
              LoadK32 a, 0
              Ret1 a
            yes:
              LoadK32 a, 1
              Ret1 a
            }
            """);
        Assert.Equal(jumps ? 1ul : 0, script.Call("f", U(value)));
    }

    [Theory]
    [InlineData("DivS32", 1, 0, "DivideByZeroException")]
    [InlineData("DivU32", 1, 0, "DivideByZeroException")]
    [InlineData("DivS8", 1, 0, "DivideByZeroException")]
    [InlineData("DivS16", 1, 0, "DivideByZeroException")]
    [InlineData("RemS32", 1, 0, "DivideByZeroException")]
    [InlineData("RemU32", 1, 0, "DivideByZeroException")]
    [InlineData("DivS64", 1, 0, "DivideByZeroException")]
    [InlineData("DivU64", 1, 0, "DivideByZeroException")]
    [InlineData("RemS64", 1, 0, "DivideByZeroException")]
    [InlineData("RemU64", 1, 0, "DivideByZeroException")]
    [InlineData("DivS32", int.MinValue, -1, "OverflowException")]
    [InlineData("DivS64", long.MinValue, -1, "OverflowException")]
    [InlineData("DivS8", -128, -1, "OverflowException")]
    [InlineData("DivS16", -32768, -1, "OverflowException")]
    public void DivisionErrors(string op, long left, long right, string exception)
    {
        using var script = new Script($$"""
            public fn f(a: i64, b: i64) -> (i64) {
              {{op}} a, a, b
              Ret1 a
            }
            """);
        script.Fails(exception, "f", (ulong)left, (ulong)right);
        script.AssertNoLeaks();
    }

    /// <summary>Checked operations at both sides of each limit; no expected value when they overflow.</summary>
    public static TheoryData<string, ulong, ulong, ulong?> Checked => new()
    {
        { "AddChkS32", int.MaxValue - 1, 1, int.MaxValue },
        { "AddChkS32", int.MaxValue, 1, null },
        { "AddChkS32", Min32, U(-1), null },
        { "AddChkS32", Garbage | U(-5), 3, U(-2) },
        { "AddChkU32", uint.MaxValue - 1, 1, uint.MaxValue },
        { "AddChkU32", Garbage | uint.MaxValue, 1, null },
        { "SubChkS32", U(-2), int.MaxValue, null },
        { "SubChkS32", U(-1), int.MaxValue, Min32 },
        { "SubChkS32", Min32, 1, null },
        { "SubChkS32", 0, Min32, null },
        { "SubChkU32", 5, 5, 0 },
        { "SubChkU32", 5, 6, null },
        { "MulChkS32", 65536, U(-32768), Min32 },
        { "MulChkS32", 65536, 32768, null },
        { "MulChkS32", Min32, U(-1), null },
        { "MulChkU32", 65535, 65537, uint.MaxValue },
        { "MulChkU32", 65536, 65536, null },
        { "AddChkS64", long.MaxValue - 1, 1, long.MaxValue },
        { "AddChkS64", long.MaxValue, 1, null },
        { "AddChkS64", Min64, L(-1), null },
        { "AddChkU64", ulong.MaxValue - 1, 1, ulong.MaxValue },
        { "AddChkU64", ulong.MaxValue, 1, null },
        { "SubChkS64", L(-1), long.MaxValue, Min64 },
        { "SubChkS64", Min64, 1, null },
        { "SubChkS64", 0, Min64, null },
        { "SubChkU64", 5, 5, 0 },
        { "SubChkU64", 5, 6, null },
        { "MulChkS64", 1ul << 32, L(-(1L << 31)), Min64 },
        { "MulChkS64", 1ul << 32, 1ul << 31, null },
        { "MulChkS64", Min64, L(-1), null },
        { "MulChkS64", L(-3), 5, L(-15) },
        { "MulChkU64", uint.MaxValue, (1ul << 32) + 1, ulong.MaxValue },
        { "MulChkU64", 1ul << 32, 1ul << 32, null },
    };

    public static TheoryData<string, ulong, int, ulong?> CheckedImmediate => new()
    {
        { "AddKChkS32", int.MaxValue - 1, 1, int.MaxValue },
        { "AddKChkS32", int.MaxValue, 1, null },
        { "AddKChkS32", Min32, -1, null },
        { "AddKChkU32", 1, -1, 0 },
        { "AddKChkU32", 0, -1, null },
        { "AddKChkU32", uint.MaxValue, 1, null },
        { "AddKChkS64", long.MaxValue - 1, 1, long.MaxValue },
        { "AddKChkS64", long.MaxValue, 1, null },
        { "AddKChkS64", Min64, -1, null },
        { "AddKChkU64", 1, -1, 0 },
        { "AddKChkU64", 0, -1, null },
        { "AddKChkU64", ulong.MaxValue, 0, ulong.MaxValue },
        { "AddKChkU64", ulong.MaxValue, 1, null },
    };

    public static TheoryData<string, ulong, ulong?> CheckedUnary => new()
    {
        { "Chk8S", 127, 127 },
        { "Chk8S", U(-128), U(-128) },
        { "Chk8S", 128, null },
        { "Chk8S", U(-129), null },
        { "Chk8U", Garbage | 255, 255 },
        { "Chk8U", 256, null },
        { "Chk8U", U(-1), null },
        { "Chk16S", 32767, 32767 },
        { "Chk16S", U(-32768), U(-32768) },
        { "Chk16S", 32768, null },
        { "Chk16U", 65535, 65535 },
        { "Chk16U", 65536, null },
        { "Chk16U", U(-1), null },
        { "ChkSign32", Garbage | int.MaxValue, int.MaxValue },
        { "ChkSign32", Min32, null },
        { "ChkSign64", long.MaxValue, long.MaxValue },
        { "ChkSign64", Min64, null },
        { "Chk64ToS32", L(int.MinValue), Min32 },
        { "Chk64ToS32", int.MaxValue, int.MaxValue },
        { "Chk64ToS32", 1ul << 31, null },
        { "Chk64ToS32", L(int.MinValue - 1L), null },
        { "Chk64ToU32", uint.MaxValue, uint.MaxValue },
        { "Chk64ToU32", 1ul << 32, null },
        { "Chk64ToU32", L(-1), null },
        { "ConvChkF64ToS32", F64(2147483647.9), int.MaxValue },
        { "ConvChkF64ToS32", F64(-2147483648.9), Min32 },
        { "ConvChkF64ToS32", F64(2147483648), null },
        { "ConvChkF64ToS32", F64(-2147483649), null },
        { "ConvChkF64ToS32", F64(double.NaN), null },
        { "ConvChkF64ToU32", F64(4294967295.9), uint.MaxValue },
        { "ConvChkF64ToU32", F64(-0.9), 0 },
        { "ConvChkF64ToU32", F64(-1), null },
        { "ConvChkF64ToU32", F64(4294967296), null },
        { "ConvChkF64ToU32", F64(double.NaN), null },
        { "ConvChkF64ToS64", F64(-9223372036854775808.0), Min64 },
        { "ConvChkF64ToS64", F64(9223372036854775808.0), null },
        { "ConvChkF64ToS64", F64(double.NaN), null },
        { "ConvChkF64ToU64", F64(9223372036854775808.0), Min64 },
        { "ConvChkF64ToU64", F64(-0.9), 0 },
        { "ConvChkF64ToU64", F64(18446744073709551616.0), null },
        { "ConvChkF64ToU64", F64(double.PositiveInfinity), null },
        { "ConvChkF64ToU64", F64(double.NaN), null },
    };

    [Theory]
    [MemberData(nameof(Checked))]
    public void CheckedOperations(string op, ulong left, ulong right, ulong? expected) =>
        AssertChecked($"{op} a, b, c", expected, left, right);

    [Theory]
    [MemberData(nameof(CheckedImmediate))]
    public void CheckedImmediateOperations(string op, ulong value, int constant, ulong? expected) =>
        AssertChecked($"{op} a, b, {constant}", expected, value, 0);

    [Theory]
    [MemberData(nameof(CheckedUnary))]
    public void CheckedConversions(string op, ulong value, ulong? expected) =>
        AssertChecked($"{op} a, b", expected, value, 0);

    private static void AssertChecked(string instruction, ulong? expected, ulong left, ulong right)
    {
        using var script = new Script($$"""
            public fn f(b: i64, c: i64) -> (i64) {
              var a
              {{instruction}}
              Ret1 a
            }
            """);
        if (expected is { } value)
        {
            Assert.Equal(value, script.Call("f", left, right));
        }
        else
        {
            script.Fails("OverflowException", "f", left, right);
            script.AssertNoLeaks();
        }
    }

    [Theory]
    [InlineData(0xD800)]
    [InlineData(0xDFFF)]
    [InlineData(0x110000)]
    public void CheckCharRejectsWhatIsNotACharacter(uint value)
    {
        using var script = new Script("""
            public fn f(a: u32) -> (char) {
              CheckChar a, a
              Ret1 a
            }
            """);
        script.Fails("InvalidCharException", "f", value);
    }

    [Fact]
    public void FusedMultiplyAddRoundsOnce()
    {
        using var script = new Script("""
            public fn f32(a: f32, b: f32, c: f32) -> (f32) {
              FmaF32 a, b, c
              Ret1 a
            }
            public fn f64(a: f64, b: f64, c: f64) -> (f64) {
              FmaF64 a, b, c
              Ret1 a
            }
            """);
        Assert.Equal(F32(MathF.FusedMultiplyAdd(1.1f, 1.3f, -1.43f)), script.Call("f32", F32(-1.43f), F32(1.1f), F32(1.3f)));
        Assert.Equal(F64(Math.FusedMultiplyAdd(1.1, 1.3, -1.43)), script.Call("f64", F64(-1.43), F64(1.1), F64(1.3)));
    }

    [Fact]
    public void MovesAndConstants()
    {
        using var script = new Script("""
            const point = f32 1.5, -2.0, 3.0
            public fn f(which: i32) -> (i64) {
              var a, b, c, d
              Switch which, other, zero, one, two, three
            zero:
              LoadK64 a, 0x123456789ABCDEF0
              Ret1 a
            one:
              LoadKS64 a, -5
              Ret1 a
            two:
              LoadConstN b, point
              MovN a, b, 3          ; overlapping, towards lower registers
              MovN b, a, 3          ; and back
              Ret1 c
            three:
              LoadK32 a, 1.5
              Mov b, a
              ZeroN a, 1
              Add64 a, a, b
              Ret1 a
            other:
              LoadK64 a, 2.5
              Ret1 a
            }
            """);
        Assert.Equal(0x123456789ABCDEF0ul, script.Call("f", 0));
        Assert.Equal(L(-5), script.Call("f", 1));
        Assert.Equal(F32(-2), script.Call("f", 2));
        Assert.Equal(F32(1.5f), script.Call("f", 3));
        Assert.Equal(F64(2.5), script.Call("f", 4));
        Assert.Equal(F64(2.5), script.Call("f", U(-1)));
    }

    private static ulong U(int value) => (uint)value;

    private static ulong L(long value) => (ulong)value;
}
