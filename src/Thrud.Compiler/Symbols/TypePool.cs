namespace Thrud.Compiler.Symbols;

/// <summary>
/// The tuple, function and event types of a compilation, each made once: types are compared by identity, and a
/// signature of another module has the same types as one written in this.
/// </summary>
public sealed class TypePool
{
    /// <summary>
    /// Whether the compilation has more than one script. In one alone, each module file defines every type it uses, and
    /// what no code of the module does, nobody does.
    /// </summary>
    internal bool HasOthers { get; init; }

    /// <summary>
    /// Whether there are modules that the compilation does not know, because its files say how to be compiled against or
    /// it uses others that do: they can derive from any class that they see, and give it what they make.
    /// </summary>
    internal bool IsOpen { get; init; }

    /// <summary>Whether a class of a module not known, or of one bound later, can derive from one of the name and say itself when two are equal.</summary>
    internal bool MayHaveEqualityBelow(string name, bool isPrivate, bool isSealed) => IsOpen ? !isPrivate && !isSealed : EqualityBelow?.Contains(name) == true;

    /// <summary>The same for its text.</summary>
    internal bool MayHaveTextBelow(string name, bool isPrivate, bool isSealed) => IsOpen ? !isPrivate && !isSealed : TextBelow?.Contains(name) == true;

    /// <summary>Whether a type of some script says itself when two values are equal, or their hash.</summary>
    internal bool HasEquality { get; init; }

    /// <summary>Whether one does with values of any type.</summary>
    internal bool HasAnyEquality { get; init; }

    /// <summary>Whether a type of some script has its own <c>toString()</c>.</summary>
    internal bool HasText { get; init; }

    /// <summary>The classes of <c>std</c> that some module has named.</summary>
    internal Dictionary<string, StructSymbol> Standard { get; } = new(StringComparer.Ordinal);

    /// <summary><c>Closeable</c> and <c>Comparable&lt;T&gt;</c>, made with the first module that names each.</summary>
    internal StructSymbol? Closeable { get; set; }

    /// <inheritdoc cref="Closeable"/>
    internal StructSymbol? Comparable { get; set; }

    /// <summary><c>Attribute</c>, which the classes of attributes implement, made as <see cref="Closeable"/>.</summary>
    internal StructSymbol? Attribute { get; set; }

    /// <summary>Whether some module declares an operator or a conversion: without them, nothing looks for one.</summary>
    internal bool HasOperators { get; set; }

    /// <summary>The types, without their arguments, that some conversion makes; null for none.</summary>
    internal HashSet<StructSymbol>? ConversionTargets { get; set; }

    /// <summary>The names of the events that types declare; null for none.</summary>
    internal HashSet<string>? EventNames { get; set; }

    /// <summary>The interfaces of the compiler for objects whose class the code does not know: see <c>ModuleBinder.Equality</c>.</summary>
    internal StructSymbol? EqualityContract { get; set; }

    /// <inheritdoc cref="EqualityContract"/>
    internal StructSymbol? TextContract { get; set; }

    /// <summary>
    /// With several scripts, the names of the classes from which one with its own equality may derive, which the module of
    /// the class does not see; null for one alone.
    /// </summary>
    internal HashSet<string>? EqualityBelow { get; init; }

    /// <summary>The same for a <c>toString()</c>.</summary>
    internal HashSet<string>? TextBelow { get; init; }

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
