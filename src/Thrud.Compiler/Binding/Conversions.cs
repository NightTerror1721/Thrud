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
        (to.IsNullable && to.IsReference && (from == to.Underlying || from.Special == SpecialType.Null || (to.IsView && !from.IsNullable && from.Widens(to.Underlying!))))
        || from.FitsIn(to)
        || (from == TypeSymbol.F32 && to == TypeSymbol.F64)
        || (from.IsInteger && from.Bits <= 32 && to.IsFloat)
        || IsUpcast(from, to);

    /// <summary>
    /// A class to a parent or to an interface it implements, and an interface to one it extends: the same
    /// reference, nothing runs. Into a nullable type from either form; out of a nullable only into one. Also what
    /// converts because it can only be read.
    /// </summary>
    public static bool IsUpcast(TypeSymbol from, TypeSymbol to)
    {
        if (!from.CanLendTo(to))
        {
            // Never out of a view, nor into a constant.
            return false;
        }

        if (to.NonNull.IsAny)
        {
            // Any reference is one: also a T that may be null, only to any?.
            return from.Special is not (SpecialType.Null or SpecialType.Environment or SpecialType.Error) && !from.NonNull.IsAny && (to.IsNullable || !from.IsNullable)
                && (from.NonNull.Parameter is { } generic ? to.IsNullable || !generic.MayBeNull : from.IsReference);
        }

        StructSymbol? source = from.Class ?? (from.IsNullable ? from.Underlying!.Class : null);
        StructSymbol? target = to.Class ?? (to.IsNullable ? to.Underlying!.Class : null);
        if (target is not null && from.NonNull.Parameter is { } parameter)
        {
            // A T to what its constraints say it is.
            return ((to.IsNullable || !from.IsNullable) && parameter.IsSubtypeOf(target)) || VariantTypes.SeenConverts(from, to);
        }

        if (target?.GeneratorElement is { } wanted && source?.GeneratorElement is { } given)
        {
            // It only gives values, so those of the first must be of the second.
            return source != target && (to.IsNullable || !from.IsNullable) && Binder.KeepsRepresentation(given, wanted);
        }

        if (target?.CoroutineResult is { } asked && source?.CoroutineResult is { } result)
        {
            // The same with its result.
            return source != target && (to.IsNullable || !from.IsNullable) && !asked.IsVoid && !result.IsVoid && Binder.KeepsRepresentation(result, asked);
        }

        return (source is not null && target is not null && source != target && (to.IsNullable || !from.IsNullable) && source.IsSubtypeOf(target))
            || VariantTypes.SeenConverts(from, to);
    }

    /// <summary>
    /// A struct or an enum, or its nullable form, to an interface it implements, or any value to <c>any</c>: a copy of
    /// it goes to a new object. Out of a nullable only into one.
    /// </summary>
    public static bool IsBoxing(TypeSymbol from, TypeSymbol to) =>
        to.NonNull.IsAny ? from.NonNull.IsHeldInBox && (to.IsNullable || !from.IsNullable) && from.CanLendTo(to)
        : from.NonNull.Struct is { Interfaces.Count: > 0 } value && ClassOf(to) is { IsInterface: true } contract
        && (to.IsNullable || !from.IsNullable) && value.IsSubtypeOf(contract) && from.CanLendTo(to);

    /// <summary>Whether its values are objects of classes, or null: a class or an interface, or a type parameter that is one.</summary>
    public static bool IsObject(TypeSymbol type) => type.NonNull is { IsClass: true } or { Parameter.IsObject: true };

    /// <summary>Whether every object of the first type is of the second, a class or a type parameter.</summary>
    public static bool IsAlways(TypeSymbol from, TypeSymbol to) =>
        from.NonNull.Writable == to.NonNull.Writable || VariantTypes.SeenConverts(from.NonNull, to.NonNull) || (to.NonNull.Class is { } target && (from.NonNull.Class?.IsSubtypeOf(target) ?? from.NonNull.Parameter?.IsSubtypeOf(target) ?? false));

    /// <summary>The class of a reference type or of its nullable form; null for other types.</summary>
    public static StructSymbol? ClassOf(TypeSymbol type) => type.Class ?? (type.IsNullable ? type.Underlying!.Class : null);

    /// <summary>Any other between numbers, between char and integers, and an enum without data to a number.</summary>
    public static bool IsExplicit(TypeSymbol from, TypeSymbol to) =>
        (from.IsNumeric && to.IsNumeric)
        || (from.IsSimpleEnum && to.IsNumeric)
        || (from == TypeSymbol.Char && to.IsInteger)
        || (from.IsInteger && to == TypeSymbol.Char);

    /// <summary>Whether a conversion to <paramref name="better"/> fits an argument better than one to <paramref name="other"/>.</summary>
    public static bool IsBetterTarget(TypeSymbol better, TypeSymbol other) =>
        better != other && ((other.NonNull.IsAny && !better.NonNull.IsAny) || IsImplicit(better, other) || IsBoxing(better, other) || VariantTypes.ValueConverts(better, other)) && !IsImplicit(other, better) && !(better.NonNull.IsAny && !other.NonNull.IsAny);
}
