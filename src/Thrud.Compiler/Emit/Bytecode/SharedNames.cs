using Thrud.Compiler.Symbols;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>
/// The names in module files of the types that the compiler makes, such as <c>List&lt;shop.items::Sword&gt;</c>: an
/// instance has one type for each, so they say the module of every type declared in one, and leave out what makes no
/// other type, which are the names of the elements of a tuple and views.
/// </summary>
internal static class SharedNames
{
    /// <param name="withViews">With the <c>readonly</c> of the types in it, which the runtime does not tell apart.</param>
    public static string Of(TypeSymbol type, bool withViews = false)
    {
        if (!withViews)
        {
            type = type.WithoutViews;
        }
        else if (!type.IsNullable && type.IsView)
        {
            return "readonly " + Of(type.Writable, true);
        }

        if ((type.Struct ?? type.Class) is { } structure)
        {
            return Of(structure, withViews);
        }

        if (type.IsNullable)
        {
            return type.Underlying!.IsFunction ? $"({Of(type.Underlying, withViews)})?" : Of(type.Underlying, withViews) + "?";
        }

        if (type.IsArray)
        {
            // Not before the element, where it would be of the array.
            return withViews && type.ElementType is { IsView: true, IsNullable: false } seen ? Of(seen.Writable, true) + "[readonly ]" : Of(type.ElementType!, withViews) + "[]";
        }

        if (type.IsFixedArray)
        {
            return $"{Of(type.ElementType!, withViews)}[{type.FixedLength.ToString(System.Globalization.CultureInfo.InvariantCulture)}]";
        }

        if (type.IsTuple)
        {
            return $"({string.Join(", ", type.Elements.Select(t => Of(t, withViews)))})";
        }

        if (type.Signature is { } signature)
        {
            IEnumerable<string> parameters = signature.Parameters.Select((p, i) => signature.Kinds[i] == RefKind.None ? Of(p, withViews) : $"{signature.Kinds[i].ToString().ToLowerInvariant()} {Of(p, withViews)}");
            string word = signature.Sort switch { FunctionSort.Event => "event", FunctionSort.Coroutine => "co fn", _ => "fn" };
            return $"{word}({string.Join(", ", parameters)}){(signature.Result.IsVoid ? "" : $" -> {Of(signature.Result, withViews)}")}";
        }

        return type.Name;
    }

    private static string Of(StructSymbol structure, bool withViews)
    {
        if (structure.Boxed is { } held)
        {
            return Of(held, withViews) + ".<box>";
        }

        if (structure.EntryOf is { } map)
        {
            return Of(map, withViews) + ".Entry";
        }

        if (structure.ListElement is { } element)
        {
            return $"List<{Of(element, withViews)}>";
        }

        if (structure.MapKey is { } key)
        {
            return structure.MapValue is { } value ? $"Map<{Of(key, withViews)}, {Of(value, withViews)}>" : $"Set<{Of(key, withViews)}>";
        }

        if (structure.GeneratorElement is { } given)
        {
            return $"Generator<{Of(given, withViews)}>";
        }

        if (structure.CoroutineResult is { } result)
        {
            return $"Coroutine<{Of(result, withViews)}>";
        }

        string name = OfDefinition(structure);
        return structure.Generic is { } generic ? $"{name}<{string.Join(", ", generic.Arguments.Select(t => Of(t, withViews)))}>" : name;
    }

    /// <summary>That of a type of a script without its type arguments.</summary>
    public static string OfDefinition(StructSymbol structure)
    {
        StructSymbol definition = structure.Definition;
        return definition is { IsOfLibrary: false, Module: { } home } ? $"{home.Name}::{definition.Name}" : definition.Name;
    }
}
