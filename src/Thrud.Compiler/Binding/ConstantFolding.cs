using Thrud.Compiler.Symbols;

namespace Thrud.Compiler.Binding;

/// <summary>Why an operation on constants was not folded: running it would throw.</summary>
public enum FoldError : byte
{
    None,
    DivideByZero,
    Overflow,
    InvalidChar,
}

/// <summary>
/// Computes operations on constants with exactly the rules of the VM (docs/opcodes.md): wrapping integers,
/// shift counts masked to the width, division that throws on zero and on MIN / -1, remainder by -1 that gives
/// 0, IEEE floating point at the precision of the type, and saturating conversions from floating point.
/// </summary>
public static class ConstantFolding
{
    /// <param name="isChecked">Whether the negation of an integer that does not fit throws, instead of wrapping.</param>
    public static ConstantValue? Unary(UnaryOperator op, ConstantValue value, bool isChecked, out FoldError error)
    {
        error = FoldError.None;
        if (isChecked)
        {
            return Binary(BinaryOperator.Subtract, value.Type, ConstantValue.Integer(value.Type, 0), value, isChecked, out error);
        }

        return Unary(op, value);
    }

    public static ConstantValue? Unary(UnaryOperator op, ConstantValue value)
    {
        TypeSymbol type = value.Type;
        return op switch
        {
            UnaryOperator.LogicalNot => ConstantValue.Boolean(!value.AsBool),
            UnaryOperator.BitwiseNot => ConstantValue.Integer(type, ~value.AsExtended),
            UnaryOperator.Negate when type == TypeSymbol.F32 => ConstantValue.Single(-value.AsSingle),
            UnaryOperator.Negate when type == TypeSymbol.F64 => ConstantValue.Double(-value.AsDouble),
            UnaryOperator.Negate => ConstantValue.Integer(type, 0 - value.AsExtended),
            UnaryOperator.SquareRoot when type == TypeSymbol.F32 => ConstantValue.Single(MathF.Sqrt(value.AsSingle)),
            UnaryOperator.SquareRoot => ConstantValue.Double(Math.Sqrt(value.AsDouble)),
            _ => null,
        };
    }

    /// <param name="isChecked">Whether an integer result that does not fit throws, instead of wrapping.</param>
    public static ConstantValue? Binary(BinaryOperator op, TypeSymbol type, ConstantValue left, ConstantValue right, bool isChecked, out FoldError error)
    {
        ConstantValue? value = Binary(op, type, left, right, out error);
        if (!isChecked || value is not { } wrapped)
        {
            return value;
        }

        Int128 x = Exact(left), y = Exact(right);
        Int128 exact = op switch
        {
            BinaryOperator.Add => x + y,
            BinaryOperator.Subtract => x - y,
            _ => x * y,
        };
        return InRange(wrapped, exact, out error);
    }

    /// <summary>The value of an integer constant. A product of two that wraps 128 bits is out of the range of any type too.</summary>
    private static Int128 Exact(ConstantValue value) => value.Type.IsSigned ? value.AsInt64 : value.AsExtended;

    /// <summary>The constant when it is the exact value of the operation, without wrapping or saturating.</summary>
    private static ConstantValue? InRange(ConstantValue value, Int128 exact, out FoldError error)
    {
        bool fits = Exact(value) == exact;
        error = fits ? FoldError.None : FoldError.Overflow;
        return fits ? value : null;
    }

    /// <param name="type">The type of the result.</param>
    public static ConstantValue? Binary(BinaryOperator op, TypeSymbol type, ConstantValue left, ConstantValue right, out FoldError error)
    {
        error = FoldError.None;
        TypeSymbol operands = left.Type;
        if (op is >= BinaryOperator.Equal and <= BinaryOperator.GreaterOrEqual)
        {
            return ConstantValue.Boolean(Compare(op, left, right));
        }

        if (operands == TypeSymbol.Bool)
        {
            return op switch
            {
                BinaryOperator.And or BinaryOperator.LogicalAnd => ConstantValue.Boolean(left.AsBool & right.AsBool),
                BinaryOperator.Or or BinaryOperator.LogicalOr => ConstantValue.Boolean(left.AsBool | right.AsBool),
                BinaryOperator.Xor => ConstantValue.Boolean(left.AsBool ^ right.AsBool),
                _ => null,
            };
        }

        if (operands == TypeSymbol.F32)
        {
            float a = left.AsSingle, b = right.AsSingle;
            return op switch
            {
                BinaryOperator.Add => ConstantValue.Single(a + b),
                BinaryOperator.Subtract => ConstantValue.Single(a - b),
                BinaryOperator.Multiply => ConstantValue.Single(a * b),
                BinaryOperator.Divide => ConstantValue.Single(a / b),
                BinaryOperator.Remainder => ConstantValue.Single(a % b),
                _ => null,
            };
        }

        if (operands == TypeSymbol.F64)
        {
            double a = left.AsDouble, b = right.AsDouble;
            return op switch
            {
                BinaryOperator.Add => ConstantValue.Double(a + b),
                BinaryOperator.Subtract => ConstantValue.Double(a - b),
                BinaryOperator.Multiply => ConstantValue.Double(a * b),
                BinaryOperator.Divide => ConstantValue.Double(a / b),
                BinaryOperator.Remainder => ConstantValue.Double(a % b),
                _ => null,
            };
        }

        ulong x = left.AsExtended, y = right.AsExtended;
        switch (op)
        {
            case BinaryOperator.Add:
                return ConstantValue.Integer(type, x + y);
            case BinaryOperator.Subtract:
                return ConstantValue.Integer(type, x - y);
            case BinaryOperator.Multiply:
                return ConstantValue.Integer(type, x * y);
            case BinaryOperator.And:
                return ConstantValue.Integer(type, x & y);
            case BinaryOperator.Or:
                return ConstantValue.Integer(type, x | y);
            case BinaryOperator.Xor:
                return ConstantValue.Integer(type, x ^ y);
            case BinaryOperator.ShiftLeft:
                return ConstantValue.Integer(type, x << ShiftCount(type, right));
            case BinaryOperator.ShiftRight:
                int count = ShiftCount(type, right);
                return ConstantValue.Integer(type, type.IsSigned ? (ulong)(left.AsInt64 >> count) : x >> count);
            case BinaryOperator.Divide or BinaryOperator.Remainder:
                if (y == 0)
                {
                    error = FoldError.DivideByZero;
                    return null;
                }

                if (!type.IsSigned)
                {
                    return ConstantValue.Integer(type, op == BinaryOperator.Divide ? x / y : x % y);
                }

                long a = left.AsInt64, b = right.AsInt64;
                if (b == -1)
                {
                    if (op == BinaryOperator.Remainder)
                    {
                        return ConstantValue.Integer(type, 0);
                    }

                    if (a == type.MinValue)
                    {
                        error = FoldError.Overflow;
                        return null;
                    }
                }

                return ConstantValue.Integer(type, (ulong)(op == BinaryOperator.Divide ? a / b : a % b));
            default:
                return null;
        }
    }

    /// <summary>The count a shift uses: masked to the width of the type, as the compiler masks small integers.</summary>
    public static int ShiftCount(TypeSymbol type, ConstantValue count) => (int)((uint)count.AsExtended & (uint)(type.Bits - 1));

    private static bool Compare(BinaryOperator op, ConstantValue left, ConstantValue right)
    {
        TypeSymbol type = left.Type;
        int order;
        if (type.IsFloat)
        {
            double a = type == TypeSymbol.F32 ? left.AsSingle : left.AsDouble;
            double b = type == TypeSymbol.F32 ? right.AsSingle : right.AsDouble;
            return op switch
            {
                BinaryOperator.Equal => a == b,
                BinaryOperator.NotEqual => !(a == b),
                BinaryOperator.Less => a < b,
                BinaryOperator.LessOrEqual => a <= b,
                BinaryOperator.Greater => a > b,
                _ => a >= b,
            };
        }

        order = type.IsSigned ? left.AsInt64.CompareTo(right.AsInt64) : left.AsExtended.CompareTo(right.AsExtended);
        return op switch
        {
            BinaryOperator.Equal => order == 0,
            BinaryOperator.NotEqual => order != 0,
            BinaryOperator.Less => order < 0,
            BinaryOperator.LessOrEqual => order <= 0,
            BinaryOperator.Greater => order > 0,
            _ => order >= 0,
        };
    }

    /// <param name="isChecked">Whether an integer result that does not fit throws, instead of wrapping or saturating.</param>
    public static ConstantValue? Convert(ConstantValue value, TypeSymbol target, bool isChecked, out FoldError error)
    {
        ConstantValue? converted = Convert(value, target, out error);
        if (!isChecked || converted is not { } known)
        {
            return converted;
        }

        if (!value.Type.IsFloat)
        {
            return InRange(known, Exact(value), out error);
        }

        // Losing the decimals is fine; what is left must be in the range, and NaN is in none.
        double whole = Math.Truncate(value.Type == TypeSymbol.F32 ? value.AsSingle : value.AsDouble);
        if (!(Math.Abs(whole) <= 18446744073709551616.0))
        {
            error = FoldError.Overflow;
            return null;
        }

        return InRange(known, (Int128)whole, out error);
    }

    public static ConstantValue? Convert(ConstantValue value, TypeSymbol target, out FoldError error)
    {
        error = FoldError.None;
        TypeSymbol source = value.Type;
        if (source == target)
        {
            return value;
        }

        if (target == TypeSymbol.Char)
        {
            ulong character = value.AsExtended;
            if (character > 0x10FFFF || character - 0xD800 < 0x800)
            {
                error = FoldError.InvalidChar;
                return null;
            }

            return new ConstantValue(TypeSymbol.Char, character);
        }

        if (source.IsInteger || source == TypeSymbol.Char)
        {
            if (target.IsInteger)
            {
                return ConstantValue.Integer(target, value.AsExtended);
            }

            bool signed = source.IsSigned;
            long s = value.AsInt64;
            ulong u = value.AsExtended;
            return target == TypeSymbol.F32
                ? ConstantValue.Single(signed ? (float)s : (float)u)
                : ConstantValue.Double(signed ? (double)s : (double)u);
        }

        double x = source == TypeSymbol.F32 ? value.AsSingle : value.AsDouble;
        if (target == TypeSymbol.F32)
        {
            return ConstantValue.Single((float)x);
        }

        if (target == TypeSymbol.F64)
        {
            return ConstantValue.Double(x);
        }

        // Floating point to an integer: saturate to 32 or 64 bits, then clamp to a smaller type.
        return target.Special switch
        {
            SpecialType.I64 => ConstantValue.Integer(target, (ulong)ToS64(x)),
            SpecialType.U64 => ConstantValue.Integer(target, ToU64(x)),
            SpecialType.U32 => ConstantValue.Integer(target, ToU32(x)),
            SpecialType.I32 => ConstantValue.Integer(target, (ulong)ToS32(x)),
            _ => ConstantValue.Integer(target, (ulong)Math.Clamp(ToS32(x), target.MinValue, (long)target.MaxValue)),
        };
    }

    // The same formulas as the interpreter.
    private static int ToS32(double x) => x >= 2147483648.0 ? int.MaxValue : x > -2147483649.0 ? (int)x : double.IsNaN(x) ? 0 : int.MinValue;

    private static uint ToU32(double x) => x >= 4294967296.0 ? uint.MaxValue : x > 0.0 ? (uint)x : 0;

    private static long ToS64(double x) => x >= 9223372036854775808.0 ? long.MaxValue : x >= -9223372036854775808.0 ? (long)x : double.IsNaN(x) ? 0 : long.MinValue;

    private static ulong ToU64(double x) => x >= 18446744073709551616.0 ? ulong.MaxValue : x > 0.0 ? (ulong)x : 0;
}
