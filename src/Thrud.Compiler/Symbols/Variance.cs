using Thrud.Compiler.Binding;

namespace Thrud.Compiler.Symbols;

/// <summary>How the instances of a generic type convert by a parameter: <c>out T</c>, <c>in T</c>, or not at all.</summary>
public enum Variance : byte
{
    /// <summary>Only the same argument.</summary>
    None,

    /// <summary><c>out T</c>: it only gives values, so <c>Source&lt;Orc&gt;</c> is a <c>Source&lt;Creature&gt;</c>.</summary>
    Out,

    /// <summary><c>in T</c>: it only receives values, so <c>Sink&lt;Creature&gt;</c> is a <c>Sink&lt;Orc&gt;</c>.</summary>
    In,
}

/// <summary>
/// The conversions between instances of a generic type (language.md, "Variance"). Only arguments that keep their
/// representation convert, so an instance runs the code of the other and the conversion emits nothing.
/// </summary>
internal static class VariantTypes
{
    /// <summary>
    /// Types inside types that a conversion looks at. A type that implements an interface of itself, as in
    /// <c>class C: Sink&lt;Sink&lt;C&gt;&gt;</c>, can ask the same question without end: past this, the answer is no.
    /// </summary>
    private const int MaxDepth = 16;

    [ThreadStatic]
    private static int s_depth;

    /// <summary>
    /// Whether a value of the first type is also one of the second, another instance of the same definition. Always
    /// for interfaces; for other types see <see cref="ValueConverts"/>.
    /// </summary>
    public static bool Converts(StructSymbol from, StructSymbol to)
    {
        if (from.Definition != to.Definition || from.Generic is not { HasVariance: true } source || s_depth == MaxDepth)
        {
            return false;
        }

        s_depth++;
        try
        {
            TypeSymbol[] given = source.Arguments, wanted = to.Generic!.Arguments;
            for (int i = 0; i < given.Length; i++)
            {
                bool fits = source.Parameters[i].Variance switch
                {
                    Variance.Out => Binder.KeepsRepresentation(given[i], wanted[i]),
                    Variance.In => Binder.KeepsRepresentation(wanted[i], given[i]),
                    _ => given[i].IsSameAs(wanted[i]),
                };
                if (!fits)
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            s_depth--;
        }
    }

    /// <summary>
    /// Whether a value converts to a stricter view of its type, or to another instance of its struct that can only be
    /// read, both nullable or neither: the same registers.
    /// </summary>
    public static bool ValueConverts(TypeSymbol from, TypeSymbol to) => from.Widens(to) || InstanceConverts(from, to);

    private static bool InstanceConverts(TypeSymbol from, TypeSymbol to) =>
        from.IsNullable == to.IsNullable
        && (to.NonNull.Struct is { Generic: not null } target
            ? from.CanLendTo(to) && (target.IsReadonly || to.View >= ViewKind.Readonly) && from.NonNull.Struct is { } source && source != target && Converts(source, target)
            : to.NonNull.IsSpan && SeenConverts(from, to));

    /// <summary>
    /// Whether a value converts because it can only be read through the other type: an array, a collection or a span
    /// to a <c>readonly</c> one of wider elements, and a class to a <c>readonly</c> view of another instance of it or
    /// of its parent, or to another instance when it is a <c>readonly class</c>. The same reference or registers.
    /// </summary>
    public static bool SeenConverts(TypeSymbol from, TypeSymbol to)
    {
        if (!from.CanLendTo(to) || (to.View < ViewKind.Readonly && to.NonNull.Class is not { IsReadonly: true }) || (from.IsNullable && !to.IsNullable))
        {
            return false;
        }

        (from, to) = (from.NonNull, to.NonNull);
        if (to.Class is { IsOfLanguage: false } target)
        {
            return !target.IsInterface && AncestorSeenAs(from.Class ?? from.Parameter?.Base, target) is not null;
        }

        // What is read from both is read-only, whatever is inside.
        from = from.As(ViewKind.Readonly);
        return to switch
        {
            { IsArray: true } => from.IsArray && Binder.KeepsRepresentation(from.ElementType!, to.ElementType!),
            { IsSpan: true } => from.IsSpan && Binder.KeepsRepresentation(from.ElementType!, to.ElementType!),
            { IsList: true } => from.IsList && Binder.KeepsRepresentation(from.ListElement!, to.ListElement!),
            { IsSet: true } => from.IsSet && Binder.KeepsRepresentation(from.MapKey!, to.MapKey!),
            { IsMap: true } => from.IsMap && from.MapKey!.IsSameAs(to.MapKey!) && Binder.KeepsRepresentation(from.MapValue!, to.MapValue!),
            _ => false,
        };
    }

    /// <summary>The class or its nearest parent that is another instance of the target and converts to it, only to read; null for none.</summary>
    public static StructSymbol? AncestorSeenAs(StructSymbol? type, StructSymbol target)
    {
        if (target.Generic is not { HasVariance: true })
        {
            return null;
        }

        for (; type is not null; type = type.Parent)
        {
            if (type != target && Converts(type, target))
            {
                return type;
            }
        }

        return null;
    }
}
