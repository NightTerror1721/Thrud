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

    private readonly HashSet<SourceText> _declarations = [];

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

    /// <summary>The package that the scripts are compiled for; empty for none.</summary>
    public string Package { get; init; } = "";

    /// <summary>Whether the files say what reflection reads: some script of the program uses it, or it was asked for.</summary>
    public bool Reflects { get; set; }

    /// <summary>With <see cref="Packages"/>, the members that are public without saying it, because what they implement is.</summary>
    public HashSet<Symbol> PublicByContract => field ??= [];

    /// <summary>What the uses of the declarations with <c>[Obsolete]</c> or <c>[MustUse]</c> are warned of, by the place of their names; null for none.</summary>
    public Dictionary<(SourceText, int), UseNote>? Notes { get; set; }

    /// <summary>The warnings that <c>[Suppress]</c> silences, and where; null for none.</summary>
    public List<(SourceText Source, TextSpan Where, Diagnostics.DiagnosticDescriptor What)>? Suppressed { get; set; }

    /// <summary>
    /// What is reported of a file: without the warnings that its attributes silence, and one for each use of something
    /// obsolete, though more than one symbol of it is looked at.
    /// </summary>
    public IEnumerable<Diagnostics.Diagnostic> Reported(IReadOnlyList<Diagnostics.Diagnostic> found)
    {
        if (Suppressed is not { } suppressed)
        {
            return found;
        }

        var uses = new HashSet<(SourceText, int)>();
        return found.Where(d => !suppressed.Exists(s => s.What == d.Descriptor && s.Source == d.Source && s.Where.Start <= d.Span.Start && d.Span.End <= s.Where.End)
            && (d.Descriptor != Diagnostics.Codes.Obsolete || uses.Add((d.Source, d.Span.Start))));
    }

    public ModuleSymbol? Find(string name) => _modules.GetValueOrDefault(name);

    public bool TryAdd(ModuleSymbol module)
    {
        if (module.IsDeclarations)
        {
            _declarations.Add(module.Tree.Source);
        }

        return _modules.TryAdd(module.Name, module);
    }

    /// <summary>Whether a file is a module of the host without code, whose types are in the file of each script that uses them.</summary>
    public bool IsDeclarations(SourceText source) => _declarations.Contains(source);
}
