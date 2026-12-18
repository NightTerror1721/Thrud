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

    public List<ConstantSymbol> Constants { get; } = [];

    /// <summary>The symbols with this name: several functions, or one global or constant.</summary>
    public IReadOnlyList<Symbol> Lookup(string name) => _members.TryGetValue(name, out List<Symbol>? found) ? found : [];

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
        }
    }

    public override string ToString() => Name;
}
