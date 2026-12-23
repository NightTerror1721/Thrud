using Thrud.Compiler.Symbols;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>
/// The names in module files of the types that the compiler makes, such as <c>List&lt;shop.items::Sword&gt;</c>: an
/// instance has one type for each, so they say the module of every type declared in one, and leave out what makes no
/// other type, which is the names of the elements of a tuple. The view of a type inside another stays: a
/// <c>Box&lt;const Item&gt;</c> is not a <c>Box&lt;Item&gt;</c>, also between modules compiled apart.
/// </summary>
internal static class SharedNames
{
    /// <summary>That of the type at run time, where a value has no view of its own.</summary>
    public static string Of(TypeSymbol type) => WithView(type.WithoutViews);

    /// <summary>With its own view, and those of the items of a collection.</summary>
    public static string WithView(TypeSymbol type)
    {
        if (!type.IsNullable && type.Writable != type)
        {
            return Prefix(type) + WithView(type.Writable);
        }

        if ((type.Struct ?? type.Class) is { } structure)
        {
            return Of(structure);
        }

        if (type.IsNullable)
        {
            return type.Underlying!.IsFunction ? $"({WithView(type.Underlying)})?" : WithView(type.Underlying) + "?";
        }

        if (type.IsArray)
        {
            // Not before the element, where it would be of the array.
            return type.ElementType is { IsView: true, IsNullable: false } seen ? $"{WithView(seen.Writable)}[{Prefix(seen)}]" : WithView(type.ElementType!) + "[]";
        }

        if (type.IsFixedArray)
        {
            return $"{WithView(type.ElementType!)}[{type.FixedLength.ToString(System.Globalization.CultureInfo.InvariantCulture)}]";
        }

        if (type.IsTuple)
        {
            return $"({string.Join(", ", type.Elements.Select(t => WithView(t)))})";
        }

        if (type.Signature is { } signature)
        {
            IEnumerable<string> parameters = signature.Parameters.Select((p, i) => signature.Kinds[i] == RefKind.None ? WithView(p) : $"{signature.Kinds[i].ToString().ToLowerInvariant()} {WithView(p)}");
            string word = signature.Sort switch { FunctionSort.Event => "event", FunctionSort.Coroutine => "co fn", _ => "fn" };
            return $"{word}({string.Join(", ", parameters)}){(signature.Result.IsVoid ? "" : $" -> {WithView(signature.Result)}")}";
        }

        return type.Name;
    }

    private static string Prefix(TypeSymbol view) => view.View == ViewKind.Const ? "const " : "readonly ";

    private static string Of(StructSymbol structure)
    {
        if (structure.Boxed is { } held)
        {
            return Of(held) + ".<box>";
        }

        if (structure.EntryOf is { } map)
        {
            return Of(map) + ".Entry";
        }

        if (structure.ListElement is { } element)
        {
            return $"List<{WithView(element)}>";
        }

        if (structure.MapKey is { } key)
        {
            return structure.MapValue is { } value ? $"Map<{WithView(key)}, {WithView(value)}>" : $"Set<{WithView(key)}>";
        }

        if (structure.GeneratorElement is { } given)
        {
            return $"Generator<{WithView(given)}>";
        }

        if (structure.CoroutineResult is { } result)
        {
            return $"Coroutine<{WithView(result)}>";
        }

        string name = OfDefinition(structure);
        return structure.Generic is { } generic ? $"{name}<{string.Join(", ", generic.Arguments.Select(t => WithView(t)))}>" : name;
    }

    /// <summary>That of a type of a script without its type arguments.</summary>
    public static string OfDefinition(StructSymbol structure)
    {
        StructSymbol definition = structure.Definition;
        return definition is { IsOfLibrary: false, Module: { } home } ? $"{home.Name}::{definition.Name}" : definition.Name;
    }
}
