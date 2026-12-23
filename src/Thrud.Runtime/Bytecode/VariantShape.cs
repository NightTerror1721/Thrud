namespace Thrud.Runtime.Bytecode;

[Flags]
public enum ShapeFlags : byte
{
    None = 0,

    /// <summary>A pointer to an object, or null: it is an <c>any</c> too.</summary>
    Reference = 1,

    /// <summary>Its nullable form has other registers, so one does not convert to the other. For what is not a reference nor a function.</summary>
    Value = 2,

    /// <summary>Its instances convert however they are seen: an interface, or a type that can only be read.</summary>
    Always = 4,

    /// <summary><c>any</c>.</summary>
    Any = 8,
}

/// <summary>How the instances of a type convert by one of its arguments.</summary>
public enum ArgumentRule : byte
{
    /// <summary>Only the same.</summary>
    Same,

    /// <summary><c>out T</c>: from one that converts to the other.</summary>
    Out,

    /// <summary><c>in T</c>: from one to which the other converts.</summary>
    In,
}

/// <summary>A type as the argument of another.</summary>
/// <param name="Shape">Its index in <see cref="ThrudModule.Shapes"/>.</param>
/// <param name="IsReadonly">Whether it is seen as <c>readonly</c>: then its instances convert, <see cref="ShapeFlags.Always"/> or not.</param>
/// <param name="IsConst">Whether it is seen as <c>const</c>, which only another one that is can give. It is <c>readonly</c> too, if its type can change.</param>
public readonly record struct ShapeArgument(int Shape, ArgumentRule Rule, bool IsNullable, bool IsReadonly, bool IsConst = false);

/// <summary>
/// What the linker needs of a type to know whether an instance of a type with <c>in T</c> or <c>out T</c> converts to
/// another (language.md, "Variance"): modules compiled apart can have one each, and only when both are loaded are the
/// two known. Shapes are of types without <c>?</c> and without <c>readonly</c>, which the uses of them say.
/// </summary>
/// <param name="Name">As in <see cref="TypeDefinition.Name"/> for a shared type, with the <c>readonly</c> of its arguments.</param>
/// <param name="Head">Two instances of the same generic type, and only they, have the same.</param>
/// <param name="Arguments">Only if one of them converts.</param>
/// <param name="Bases">The parent and the interfaces, as they are written.</param>
public sealed record VariantShape(string Name, string Head, ShapeFlags Flags, ShapeArgument[] Arguments, int[] Bases);
