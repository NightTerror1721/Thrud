using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Symbols;

/// <summary>A module: one file, with the symbols it declares.</summary>
public sealed class ModuleSymbol(string name, SyntaxTree tree)
{
    private readonly Dictionary<string, List<Symbol>> _members = new(StringComparer.Ordinal);

    public string Name { get; } = name;

    public SyntaxTree Tree { get; } = tree;

    public List<FunctionSymbol> Functions { get; } = [];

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
    public TypeSymbol FunctionType(TypeSymbol[] parameters, RefKind[] kinds, TypeSymbol result)
    {
        var signature = new FunctionSignature(parameters, kinds, result);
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

    /// <summary>The tuple types made so far, for the types of the module file.</summary>
    public IReadOnlyList<TypeSymbol> Tuples => _tuples;

    /// <summary>A method, a constructor or a static function of a struct: a function of the module that is found through its struct.</summary>
    internal void AddMember(FunctionSymbol function)
    {
        function.Index = Functions.Count;
        Functions.Add(function);
    }

    private Dictionary<string, List<Symbol>>? _imports;

    /// <summary>A module that the host registers: it can declare <c>extern</c> functions, and emits no file.</summary>
    public bool IsHost { get; init; }

    /// <summary>The symbols with this name: several functions, or one global or constant; its own, else imported ones.</summary>
    public IReadOnlyList<Symbol> Lookup(string name) =>
        _members.TryGetValue(name, out List<Symbol>? found) ? found : _imports?.TryGetValue(name, out List<Symbol>? imported) == true ? imported : [];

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
                function.Index = Functions.Count;
                Functions.Add(function);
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
