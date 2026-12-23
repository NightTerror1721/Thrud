using Thrud.Compiler.Symbols;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Binding;

/// <summary>
/// What a module sees of the rest of its compilation: the types made so far, and the modules it can import, which
/// are those of the host, those of the groups bound before, and those of its own group.
/// </summary>
internal sealed class ModuleContext(TypePool? types = null)
{
    private readonly Dictionary<string, ModuleSymbol> _modules = new(StringComparer.Ordinal);

    private readonly HashSet<SourceText> _hosts = [];

    public TypePool Types { get; } = types ?? new TypePool();

    /// <summary>The binders of the modules that are being bound together, by their files; null for a module alone.</summary>
    public Dictionary<SourceText, ModuleBinder>? Group { get; set; }

    /// <summary>The binder of every module bound so far, by its file: code of a generic is bound with the names of the module that declares it.</summary>
    public Dictionary<SourceText, ModuleBinder> Binders { get; } = [];

    /// <summary>The errors found while completing instances of generic types, which count only when their definition has none.</summary>
    public List<(StructSymbol Type, Diagnostics.DiagnosticBag Found)> TypeErrors { get; } = [];

    /// <summary>
    /// The package of each script, by its file; null when all are of the same, as in most compilations, and then nothing
    /// that is <c>internal</c> is hidden.
    /// </summary>
    public Dictionary<SourceText, string>? Packages { get; set; }

    /// <summary>With <see cref="Packages"/>, the members that are public without saying it, because what they implement is.</summary>
    public HashSet<Symbol> PublicByContract => field ??= [];

    public ModuleSymbol? Find(string name) => _modules.GetValueOrDefault(name);

    public bool TryAdd(ModuleSymbol module)
    {
        if (module.IsHost)
        {
            _hosts.Add(module.Tree.Source);
        }

        return _modules.TryAdd(module.Name, module);
    }

    /// <summary>Whether a file is a module of the host.</summary>
    public bool IsHost(SourceText source) => _hosts.Contains(source);
}
