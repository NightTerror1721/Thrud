using Thrud.Compiler.Symbols;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>
/// The names in module files of the types that the compiler makes, such as <c>List&lt;shop.items::Sword&gt;</c>: an
/// instance has one type for each, so they say the module of every type declared in one, and leave out what makes no
/// other type, which are the names of the elements of a tuple and views.
/// </summary>
internal static class SharedNames
{
    public static string Of(TypeSymbol type)
    {
        type = type.WithoutViews;
        if ((type.Struct ?? type.Class) is { } structure)
        {
            return Of(structure);
        }

        if (type.IsNullable)
        {
            return type.Underlying!.IsFunction ? $"({Of(type.Underlying)})?" : Of(type.Underlying) + "?";
        }

        if (type.IsArray)
        {
            return Of(type.ElementType!) + "[]";
        }

        if (type.IsFixedArray)
        {
            return $"{Of(type.ElementType!)}[{type.FixedLength.ToString(System.Globalization.CultureInfo.InvariantCulture)}]";
        }

        if (type.IsTuple)
        {
            return $"({string.Join(", ", type.Elements.Select(Of))})";
        }

        if (type.Signature is { } signature)
        {
            IEnumerable<string> parameters = signature.Parameters.Select((p, i) => signature.Kinds[i] == RefKind.None ? Of(p) : $"{signature.Kinds[i].ToString().ToLowerInvariant()} {Of(p)}");
            string word = signature.Sort switch { FunctionSort.Event => "event", FunctionSort.Coroutine => "co fn", _ => "fn" };
            return $"{word}({string.Join(", ", parameters)}){(signature.Result.IsVoid ? "" : $" -> {Of(signature.Result)}")}";
        }

        return type.Name;
    }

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
            return $"List<{Of(element)}>";
        }

        if (structure.MapKey is { } key)
        {
            return structure.MapValue is { } value ? $"Map<{Of(key)}, {Of(value)}>" : $"Set<{Of(key)}>";
        }

        if (structure.GeneratorElement is { } given)
        {
            return $"Generator<{Of(given)}>";
        }

        if (structure.CoroutineResult is { } result)
        {
            return $"Coroutine<{Of(result)}>";
        }

        StructSymbol definition = structure.Definition;
        string name = definition is { IsOfLibrary: false, Module: { } home } ? $"{home.Name}::{definition.Name}" : definition.Name;
        return structure.Generic is { } generic ? $"{name}<{string.Join(", ", generic.Arguments.Select(Of))}>" : name;
    }
}
