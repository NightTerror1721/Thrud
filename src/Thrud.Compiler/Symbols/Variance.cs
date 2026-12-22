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
    /// Whether a value converts to a stricter view of its type, or to another instance of its <c>readonly struct</c>,
    /// both nullable or neither: the same registers.
    /// </summary>
    public static bool ValueConverts(TypeSymbol from, TypeSymbol to) => from.Widens(to) || InstanceConverts(from, to);

    private static bool InstanceConverts(TypeSymbol from, TypeSymbol to) =>
        from.CanLendTo(to) && to.NonNull.Struct is { IsReadonly: true, Generic: not null } target && from.IsNullable == to.IsNullable
        && from.NonNull.Struct is { } source && source != target && Converts(source, target);
}
