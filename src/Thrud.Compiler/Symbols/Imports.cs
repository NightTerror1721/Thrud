using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Symbols;

/// <summary>The name that <c>import shop.items</c> or <c>import shop.items as it</c> gives to a module.</summary>
public sealed class ModuleNameSymbol(string name, SourceText source, TextSpan location, ModuleSymbol module) : Symbol(name, source, location)
{
    public override SymbolKind Kind => SymbolKind.Module;

    public ModuleSymbol Module { get; } = module;
}

/// <summary>A name that an <c>import</c> makes visible in a module.</summary>
internal sealed class Import(SyntaxToken alias, bool isPublic)
{
    /// <summary>The name it has in the module that imports it.</summary>
    public SyntaxToken Alias { get; } = alias;

    /// <summary>With <c>public import</c>: whoever imports the module can use it too.</summary>
    public bool IsPublic { get; } = isPublic;

    /// <summary>The module and the name it comes from; null for the name of a whole module.</summary>
    public (ModuleSymbol Module, SyntaxToken Name)? From { get; init; }

    /// <summary>Whether the module that imports is of the host.</summary>
    public bool IsOfHost { get; init; }

    /// <summary>What it stands for: empty when the module does not offer it, null until it is looked for.</summary>
    public IReadOnlyList<Symbol>? Symbols { get; set; }

    /// <summary>Why it stands for nothing: the module has the name, but keeps it for itself.</summary>
    public bool IsHidden { get; private set; }

    /// <summary>Whether the module names it.</summary>
    public bool IsUsed { get; set; }

    private bool _isResolving;

    /// <summary>What it stands for, looked for the first time through the <c>public import</c>s of other modules, which can form cycles.</summary>
    public IReadOnlyList<Symbol> Resolve()
    {
        if (Symbols is null && !_isResolving)
        {
            _isResolving = true;
            (ModuleSymbol module, SyntaxToken name) = From!.Value;
            Symbols = module.Offered(name.ValueText, IsOfHost, out bool isHidden);
            IsHidden = isHidden;
        }

        return Symbols ?? [];
    }
}
