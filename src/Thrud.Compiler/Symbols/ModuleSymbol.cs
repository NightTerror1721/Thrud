using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Symbols;

/// <summary>A module: one file, with the symbols it declares.</summary>
public sealed class ModuleSymbol(string name, SyntaxTree tree)
{
    private readonly Dictionary<string, List<Symbol>> _members = new(StringComparer.Ordinal);

    public string Name { get; } = name;

    public SyntaxTree Tree { get; } = tree;

    public List<FunctionSymbol> Functions { get; } = [];

    /// <summary>The generic functions as declared, which are no functions of the module file: their instances are.</summary>
    public List<FunctionSymbol> Generics { get; } = [];

    public List<GlobalSymbol> Globals { get; } = [];

    /// <summary>The static constructors of its types, in order: the initializer calls them after giving the globals their values.</summary>
    public List<FunctionSymbol> StaticConstructors { get; } = [];

    public List<ConstantSymbol> Constants { get; } = [];

    public List<StructSymbol> Structs { get; } = [];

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

    /// <summary>A function type, made once in the module for each signature.</summary>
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

    private List<StructSymbol>? _closures;

    /// <summary>
    /// The class of the environments of closures that keep these values: one field for each, in order. Closures
    /// that keep the same types share it, so a module has few such classes however many lambdas it has.
    /// </summary>
    internal StructSymbol ClosureClass(IReadOnlyList<CaptureSlot> slots)
    {
        _closures ??= [];
        foreach (StructSymbol known in _closures)
        {
            if (Fits(known))
            {
                return known;
            }
        }

        var name = new System.Text.StringBuilder("<closure");
        var fields = new (string, TypeSymbol, bool)[slots.Count];
        for (int i = 0; i < fields.Length; i++)
        {
            fields[i] = ($"v{i}", slots[i].Type, slots[i].IsWeak);
            name.Append(i == 0 ? " " : ", ").Append(slots[i].IsWeak ? "weak " : "").Append(slots[i].Type.Name);
        }

        // The name is for listings only: two types of different modules may share theirs.
        StructSymbol made = StructSymbol.MakeHidden(name.Append(' ').Append(_closures.Count).Append('>').ToString(), fields);
        _closures.Add(made);
        return made;

        bool Fits(StructSymbol known)
        {
            if (known.Fields.Count != slots.Count)
            {
                return false;
            }

            for (int i = 0; i < slots.Count; i++)
            {
                if (known.Fields[i].IsWeak != slots[i].IsWeak || !known.Fields[i].Type.IsSameAs(slots[i].Type))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private Dictionary<TypeSymbol, StructSymbol>? _boxes;

    /// <summary>The class of the objects that shared <c>var</c>s of this type live in: one field, <c>value</c>.</summary>
    internal StructSymbol BoxOf(TypeSymbol type)
    {
        _boxes ??= [];
        if (!_boxes.TryGetValue(type, out StructSymbol? box))
        {
            box = StructSymbol.MakeHidden($"<var {type.Name}>", [("value", type, false)]);
            _boxes.Add(type, box);
        }

        return box;
    }

    private Dictionary<TypeSymbol, StructSymbol>? _valueBoxes;

    /// <summary>
    /// The class of the objects that hold a value of this type as <c>any</c> or as an interface. The names of the
    /// elements of a tuple are not part of its type, so they are not of the object either.
    /// </summary>
    internal StructSymbol BoxFor(TypeSymbol type)
    {
        if (type.Struct is { } structure)
        {
            return structure.Box;
        }

        type = WithoutNames(type.Named);
        _valueBoxes ??= [];
        if (!_valueBoxes.TryGetValue(type, out StructSymbol? box))
        {
            box = StructSymbol.MakeBox(type.Name, type, []);
            _valueBoxes.Add(type, box);
        }

        return box;
    }

    private TypeSymbol WithoutNames(TypeSymbol type) =>
        type.IsTuple ? TupleType([.. type.Elements.Select(WithoutNames)], new string?[type.Elements.Count])
        : type.IsFixedArray ? WithoutNames(type.ElementType!).FixedArrayOf(type.FixedLength)
        : type.IsValueNullable ? WithoutNames(type.Underlying!).Nullable
        : type;

    /// <summary>How many lambdas the module has made so far, which names the next one.</summary>
    internal int LambdaCount { get; set; }

    /// <summary>The tuple types made so far, for the types of the module file.</summary>
    public IReadOnlyList<TypeSymbol> Tuples => _tuples;

    /// <summary>A method, a constructor or a static function of a struct: a function of the module that is found through its struct.</summary>
    internal void AddMember(FunctionSymbol function)
    {
        if (function.IsGenericDefinition)
        {
            Generics.Add(function);
            return;
        }

        function.Index = Functions.Count;
        Functions.Add(function);
    }

    private Dictionary<string, List<Symbol>>? _imports;

    /// <summary>A module that the host registers: it can declare <c>extern</c> functions, and emits no file.</summary>
    public bool IsHost { get; init; }

    /// <summary>
    /// The symbols with this name: several functions, or one global or constant; its own, else imported ones,
    /// else a class of <c>std</c>.
    /// </summary>
    public IReadOnlyList<Symbol> Lookup(string name) =>
        _members.TryGetValue(name, out List<Symbol>? found) ? found
        : _imports?.TryGetValue(name, out List<Symbol>? imported) == true ? imported
        : StandardClasses.IsStandard(name) ? [Standard(name)!]
        : [];

    private Dictionary<string, StructSymbol>? _standard;

    /// <summary>A class of <c>std</c>, made the first time the module names it; null for a name that is none.</summary>
    internal StructSymbol? Standard(string name)
    {
        if (!StandardClasses.IsStandard(name))
        {
            return null;
        }

        _standard ??= new Dictionary<string, StructSymbol>(StringComparer.Ordinal);
        if (!_standard.TryGetValue(name, out StructSymbol? made))
        {
            made = StandardClasses.Make(this, name);
            _standard.Add(name, made);
        }

        return made;
    }

    /// <summary>
    /// <c>Closeable</c>, the interface of <c>using</c>, when the module names it: an interface of the module, made
    /// from the declaration of the library, since a script module sees no other script module yet.
    /// </summary>
    internal StructSymbol? Closeable { get; set; }

    /// <summary><c>Comparable&lt;T&gt;</c>, the interface of <c>&lt;</c> and <c>&gt;</c>, when the module names it, as <see cref="Closeable"/>.</summary>
    internal StructSymbol? Comparable { get; set; }

    /// <summary><c>Exception</c>, the class of everything that can be thrown.</summary>
    internal StructSymbol ExceptionClass => Standard("Exception")!;

    /// <summary>The symbols imported with this name, if any.</summary>
    public IReadOnlyList<Symbol>? Imported(string name) => _imports?.GetValueOrDefault(name);

    /// <summary>Makes the symbols of another module visible with a name of this one; false if the name is imported already.</summary>
    internal bool AddImport(string name, IReadOnlyList<Symbol> symbols)
    {
        _imports ??= new Dictionary<string, List<Symbol>>(StringComparer.Ordinal);
        return _imports.TryAdd(name, [.. symbols]);
    }

    internal void Add(Symbol symbol)
    {
        if (!_members.TryGetValue(symbol.Name, out List<Symbol>? list))
        {
            list = [];
            _members.Add(symbol.Name, list);
        }

        list.Add(symbol);
        switch (symbol)
        {
            case FunctionSymbol function:
                AddMember(function);
                break;
            case GlobalSymbol global:
                Globals.Add(global);
                break;
            case ConstantSymbol constant:
                Constants.Add(constant);
                break;
            case StructSymbol structure:
                Structs.Add(structure);
                break;
        }
    }

    public override string ToString() => Name;
}
