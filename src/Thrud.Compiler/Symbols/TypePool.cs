namespace Thrud.Compiler.Symbols;

/// <summary>
/// The tuple, function and event types of a compilation, each made once: types are compared by identity, and a
/// signature of another module has the same types as one written in this.
/// </summary>
public sealed class TypePool
{
    private readonly List<TypeSymbol> _tuples = [];

    /// <summary>The tuple type with these elements and names; the same object each time it is asked for.</summary>
    public TypeSymbol TupleType(TypeSymbol[] elements, string?[] names)
    {
        foreach (TypeSymbol tuple in _tuples)
        {
            if (tuple.Elements.Count == elements.Length && Same(tuple, elements, names))
            {
                return tuple;
            }
        }

        var type = new TypeSymbol(elements, names);
        _tuples.Add(type);
        return type;

        static bool Same(TypeSymbol tuple, TypeSymbol[] elements, string?[] names)
        {
            for (int i = 0; i < elements.Length; i++)
            {
                if (!ReferenceEquals(tuple.Elements[i], elements[i]) || tuple.ElementNames[i] != names[i])
                {
                    return false;
                }
            }

            return true;
        }
    }

    private readonly List<TypeSymbol> _functionTypes = [];

    /// <summary>A function type, made once for each signature.</summary>
    public TypeSymbol FunctionType(TypeSymbol[] parameters, RefKind[] kinds, TypeSymbol result, FunctionSort sort = FunctionSort.Function)
    {
        var signature = new FunctionSignature(parameters, kinds, result, sort);
        foreach (TypeSymbol type in _functionTypes)
        {
            if (type.Signature!.IsSameAs(signature))
            {
                return type;
            }
        }

        var made = new TypeSymbol(signature);
        _functionTypes.Add(made);
        return made;
    }

    private List<TypeSymbol>? _eventTypes;

    /// <summary>Whether something has an event type, so that <c>+=</c> can be a subscription through a value.</summary>
    internal bool HasEventTypes => _eventTypes is not null;

    /// <summary>The type of the events with these subscribers and names; the same object each time it is asked for.</summary>
    public TypeSymbol EventType(TypeSymbol handler, IReadOnlyList<string?> names)
    {
        _eventTypes ??= [];
        foreach (TypeSymbol type in _eventTypes)
        {
            if (ReferenceEquals(type.Signature!.Handler, handler) && type.Signature.Names!.SequenceEqual(names))
            {
                return type;
            }
        }

        FunctionSignature signature = handler.Signature!;
        var made = new TypeSymbol(new FunctionSignature(signature.Parameters, signature.Kinds, TypeSymbol.Void, FunctionSort.Event) { Handler = handler, Names = names });
        _eventTypes.Add(made);
        return made;
    }
}
