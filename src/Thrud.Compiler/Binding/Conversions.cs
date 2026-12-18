using Thrud.Compiler.Symbols;

namespace Thrud.Compiler.Binding;

public enum ConversionKind : byte
{
    None,
    Identity,
    Implicit,
    Explicit,
}

/// <summary>Which conversions exist between two types (language.md, "Conversions").</summary>
public static class Conversions
{
    public static ConversionKind Classify(TypeSymbol from, TypeSymbol to)
    {
        if (from == to || from.IsError || to.IsError)
        {
            return ConversionKind.Identity;
        }

        if (IsImplicit(from, to))
        {
            return ConversionKind.Implicit;
        }

        return IsExplicit(from, to) ? ConversionKind.Explicit : ConversionKind.None;
    }

    /// <summary>
    /// A reference, or null, to its nullable type; an integer to a wider integer that holds all its values; <c>float</c> to <c>f64</c>; integers of up to
    /// 32 bits to <c>float</c> or <c>f64</c>.
    /// </summary>
    public static bool IsImplicit(TypeSymbol from, TypeSymbol to) =>
        (to.IsNullable && to.IsReference && (from == to.Underlying || from.Special == SpecialType.Null))
        || from.FitsIn(to)
        || (from == TypeSymbol.F32 && to == TypeSymbol.F64)
        || (from.IsInteger && from.Bits <= 32 && to.IsFloat);

    /// <summary>Any other between numbers, between char and integers, and an enum without data to a number.</summary>
    public static bool IsExplicit(TypeSymbol from, TypeSymbol to) =>
        (from.IsNumeric && to.IsNumeric)
        || (from.IsSimpleEnum && to.IsNumeric)
        || (from == TypeSymbol.Char && to.IsInteger)
        || (from.IsInteger && to == TypeSymbol.Char);

    /// <summary>Whether a conversion to <paramref name="better"/> fits an argument better than one to <paramref name="other"/>.</summary>
    public static bool IsBetterTarget(TypeSymbol better, TypeSymbol other) =>
        better != other && IsImplicit(better, other) && !IsImplicit(other, better);
}
