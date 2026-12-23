using Thrud.Compiler.Binding;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Emit.Bytecode;
using Thrud.Compiler.Flow;
using Thrud.Compiler.Lowering;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler;

/// <summary>A module file the compiler wrote.</summary>
public sealed record CompiledModule(string Name, byte[] File);

/// <summary>What <see cref="Compilation.Emit"/> produced: diagnostics, and the modules if there were no errors.</summary>
public sealed class CompileResult(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<CompiledModule> modules)
{
    public IReadOnlyList<Diagnostic> Diagnostics { get; } = diagnostics;

    public IReadOnlyList<CompiledModule> Modules { get; } = modules;

    public bool Success => !Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

/// <summary>
/// Source files compiled together. Each file is a module, named by its <c>module</c> line, or else by its path
/// with the extension removed and the folders joined with dots.
/// </summary>
public sealed class Compilation
{
    /// <summary>The files to compile: the modules of the host that have code, and the scripts.</summary>
    private readonly SyntaxTree[] _trees;

    /// <summary>How many of them are of the host.</summary>
    private readonly int _hostCount;

    /// <summary>The modules of the host that only declare, which emit nothing.</summary>
    private readonly SyntaxTree[] _declarations;
    private readonly ModuleReference[] _references;
    private readonly CompilationOptions _options;

    private Compilation(SyntaxTree[] trees, SyntaxTree[] hosts, ModuleReference[] references, CompilationOptions? options)
    {
        SyntaxTree[] withCode = Array.FindAll(hosts, HostModules.HasCode);
        _trees = withCode.Length == 0 ? trees : [.. withCode, .. trees];
        _hostCount = withCode.Length;
        _declarations = withCode.Length == 0 ? hosts : Array.FindAll(hosts, h => !withCode.Contains(h));
        _references = references;
        _options = options ?? new CompilationOptions();
    }

    public IReadOnlyList<SyntaxTree> SyntaxTrees => _hostCount == 0 ? _trees : _trees[_hostCount..];

    public static Compilation Create(IEnumerable<SourceText> sources) =>
        new([.. sources.Select(SyntaxTree.Parse)], [], [], null);

    public static Compilation Create(params SourceText[] sources) => Create((IEnumerable<SourceText>)sources);

    /// <summary>
    /// Scripts that can import the modules of the host: the declarations of its <c>extern</c> functions and of
    /// the types they use, which the host registers when it creates the runtime. Those with code of their own emit a
    /// file, which is among the results before those of the scripts that import it; the others emit none.
    /// </summary>
    public static Compilation Create(IEnumerable<SourceText> sources, IEnumerable<SourceText> hostModules) =>
        new([.. sources.Select(SyntaxTree.Parse)], [.. hostModules.Select(SyntaxTree.Parse)], [], null);

    /// <summary>
    /// Scripts that can also import modules compiled before. A script takes the place of a reference with its name, and
    /// those that nothing imports cost nothing.
    /// </summary>
    public static Compilation Create(
        IEnumerable<SourceText> sources, IEnumerable<SourceText> hostModules, IEnumerable<ModuleReference> references, CompilationOptions? options = null) =>
        new([.. sources.Select(SyntaxTree.Parse)], [.. hostModules.Select(SyntaxTree.Parse)], [.. references.DistinctBy(r => r.Name, StringComparer.Ordinal)], options);

    public CompileResult Emit()
    {
        var diagnostics = new List<Diagnostic>();
        bool isOpen = _references.Length > 0 || _options.Metadata;
        var context = new ModuleContext(ProgramFacts.Of(_trees, isOpen)) { Package = _options.Package ?? "", Reflects = _options.Reflection || Array.Exists(_trees, UsesTypeof) };
        foreach (SyntaxTree tree in _declarations)
        {
            DiagnosticBag bag = BagOf(tree);
            ModuleBinder.Bind(tree, ModuleBinder.ModuleName(tree, DefaultName(tree.Source.Path)), bag, context, isDeclarations: true);
            diagnostics.AddRange(context.Reported(bag.Items).OrderBy(d => d.Span.Start));
        }

        // The modules in the order of their imports, which is also that of the result: each one finds complete those
        // it imports, or is bound together with those that import it back.
        DiagnosticBag[] bags = [.. _trees.Select(BagOf)];
        string[] names = NameModules(bags);
        var modules = new List<(BoundModule Module, List<LoweredFunction> Functions, LoweredFunction? Initializer)>(_trees.Length);
        List<int[]> groups;
        List<ModuleSymbol> references = [];
        if (_references.Length == 0)
        {
            if (_hostCount > 0)
            {
                context.Packages = [];
                for (int i = 0; i < _trees.Length; i++)
                {
                    context.Packages.Add(_trees[i].Source, PackageOf(i));
                }
            }

            groups = ModuleGraph.Order(_trees, names);
        }
        else
        {
            groups = [];
            BindReferences(names, bags, groups, references, context);
        }

        for (int next = 0; next < groups.Count; next++)
        {
            int[] group = groups[next];
            BoundModule[] bound = ModuleBinder.Bind([.. group.Select(i => (_trees[i], names[i], bags[i]))], context, isHost: _hostCount == 0 ? null : i => group[i] < _hostCount, hasMetadata: _options.Metadata);
            for (int i = 0; i < group.Length; i++)
            {
                DiagnosticBag bag = bags[group[i]];
                modules.Add((bound[i], Lower(bound[i], bag), null));
            }
        }

        foreach (DiagnosticBag bag in bags)
        {
            diagnostics.AddRange(context.Reported(bag.Items).OrderBy(d => d.Span.Start));
        }

        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return new CompileResult(diagnostics, []);
        }

        // What runs when they are loaded, once the code of all is known.
        var values = new InitialValues(diagnostics, references.Count > 0);
        int first = 0;
        foreach (int[] group in groups)
        {
            LoweredFunction?[] initializers = values.Order([.. modules.Skip(first).Take(group.Length).Select(m => (m.Module.Module, m.Functions))]);
            foreach (LoweredFunction? initializer in initializers)
            {
                modules[first] = modules[first] with { Initializer = initializer };
                first++;
            }
        }

        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return new CompileResult(diagnostics, []);
        }

        byte[][] files = ModuleEmitter.Emit(modules, references, _options.Metadata ? values.FindRunOthers() : null, _options.Package);
        return new CompileResult(diagnostics, [.. files.Select((file, i) => new CompiledModule(modules[i].Module.Module.Name, file))]);
    }

    /// <summary>
    /// Binds the references that the scripts import, and those that these import, and puts the scripts in order after
    /// them. What is wrong in one is that it was compiled with others that are not as they were.
    /// </summary>
    private void BindReferences(string[] names, DiagnosticBag[] bags, List<int[]> groups, List<ModuleSymbol> bound, ModuleContext context)
    {
        // Only those reached, each one read then.
        var available = _references.ToDictionary(r => r.Name, StringComparer.Ordinal);
        List<SyntaxTree> trees = [.. _trees];
        List<string> all = [.. names];
        List<ModuleReference> used = [];
        List<SyntaxTree> importers = [];
        foreach (string name in names)
        {
            available.Remove(name);
        }

        for (int i = 0; i < trees.Count; i++)
        {
            foreach (ImportDeclarationSyntax import in trees[i].Root.Items.Items.OfType<ImportDeclarationSyntax>())
            {
                if (available.Remove(ModuleBinder.PathOf(import), out ModuleReference? reference))
                {
                    used.Add(reference);
                    trees.Add(reference.Tree);
                    all.Add(reference.Name);
                    importers.Add(i < _trees.Length ? trees[i] : importers[i - _trees.Length]);
                }
            }
        }

        context.Reflects |= used.Exists(r => r.Reflects);
        string package = _options.Package ?? "";
        if (_hostCount > 0 || used.Exists(r => r.Metadata.Package != package))
        {
            context.Packages = [];
            for (int i = 0; i < trees.Count; i++)
            {
                context.Packages.Add(trees[i].Source, i < _trees.Length ? PackageOf(i) : used[i - _trees.Length].Metadata.Package);
            }
        }

        var failed = new HashSet<string>(StringComparer.Ordinal);
        foreach (int[] group in ModuleGraph.Order(trees, all))
        {
            int[] before = [.. group.Where(i => i >= _trees.Length)];
            int[] sources = [.. group.Where(i => i < _trees.Length)];
            if (before.Length == 0)
            {
                groups.Add(sources);
                continue;
            }

            if (sources.Length > 0)
            {
                // What it imports does not exist here, and would only give more errors.
                bags[sources[0]].Add(Codes.CycleWithReference, _trees[sources[0]].Source, default, names[sources[0]], all[before[0]]);
                groups.Clear();
                return;
            }

            DiagnosticBag[] found = [.. before.Select(i => BagOf(trees[i]))];
            BoundModule[] modules = ModuleBinder.Bind([.. before.Select((i, n) => (trees[i], all[i], found[n]))], context, isHost: n => used[before[n] - _trees.Length].IsHost, reference: n => used[before[n] - _trees.Length], hasMetadata: true);
            bound.AddRange(modules.Select(m => m.Module));
            for (int n = 0; n < before.Length; n++)
            {
                if (found[n].Items.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is not { } error)
                {
                    continue;
                }

                // One that imports another with errors has them for that.
                failed.Add(all[before[n]]);
                if (!trees[before[n]].Root.Items.Items.OfType<ImportDeclarationSyntax>().Any(s => ModuleBinder.PathOf(s) is var other && other != all[before[n]] && failed.Contains(other)))
                {
                    SyntaxTree importer = importers[before[n] - _trees.Length];
                    bags[Array.IndexOf(_trees, importer)].Add(Codes.ReferenceOutOfDate, importer.Source, default, all[before[n]], error.Message);
                }
            }
        }
    }

    /// <summary>The package of a file to compile.</summary>
    private string PackageOf(int tree) => tree < _hostCount ? HostModules.Package : _options.Package ?? "";

    /// <summary>Whether a script has a <c>typeof</c>. Almost none has the word, so few are read again.</summary>
    private static bool UsesTypeof(SyntaxTree tree) =>
        tree.Source.Text.Contains("typeof", StringComparison.Ordinal) && SyntaxTree.Lex(tree.Source, out _).Any(t => t.Kind == SyntaxKind.TypeofKeyword);

    private static DiagnosticBag BagOf(SyntaxTree tree)
    {
        var bag = new DiagnosticBag();
        foreach (Diagnostic diagnostic in tree.Diagnostics)
        {
            bag.Add(diagnostic);
        }

        return bag;
    }

    /// <summary>The names of the scripts, which must be valid, and different in more than their case.</summary>
    private string[] NameModules(DiagnosticBag[] bags)
    {
        var names = new string[_trees.Length];
        var known = new Dictionary<string, string>(names.Length, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < names.Length; i++)
        {
            string fromPath = DefaultName(_trees[i].Source.Path);
            names[i] = ModuleBinder.ModuleName(_trees[i], fromPath);
            if (ReferenceEquals(names[i], fromPath) && !fromPath.Split('.').All(Lexer.IsName))
            {
                bags[i].Add(Codes.InvalidModuleName, _trees[i].Source, default, fromPath);
            }

            if (!known.TryAdd(names[i], names[i]) && known[names[i]] is var other && other != names[i])
            {
                bags[i].Add(Codes.ModuleNamesDifferInCase, _trees[i].Source, default, other, names[i]);
            }
        }

        return names;
    }

    private static List<LoweredFunction> Lower(BoundModule module, DiagnosticBag bag)
    {
        SourceText own = module.Module.Tree.Source;
        var functions = new List<LoweredFunction>();
        foreach (FunctionSymbol function in module.Module.Functions)
        {
            if (module.Bodies.TryGetValue(function, out BoundBlock? body))
            {
                // Code of a generic of another module is in the file of that one.
                SourceText source = module.Module.HasOthers ? function.Source ?? own : own;
                if (module.Instances?.TryGetValue(function, out FunctionSymbol? instance) == true)
                {
                    // What it warns of, its definition did.
                    var found = new DiagnosticBag();
                    functions.Add(FlowAnalysis.Analyze(Lowerer.Lower(function, body), found, source));
                    module.Report(instance, found);
                    continue;
                }

                functions.Add(FlowAnalysis.Analyze(Lowerer.Lower(function, body), bag, source));
                StackOnlyWaits.Check(functions[^1], bag, source);
            }
        }

        return functions;
    }

    /// <summary>
    /// <c>ai/boss.thrud</c> is <c>ai.boss</c>; an absolute path gives only its file name, and a text without a
    /// path is <c>main</c>.
    /// </summary>
    internal static string DefaultName(string path)
    {
        if (path.Length == 0)
        {
            return "main";
        }

        if (Path.IsPathRooted(path))
        {
            return Path.GetFileNameWithoutExtension(path);
        }

        string withoutExtension = Path.ChangeExtension(path, null) ?? path;
        return withoutExtension.Replace('\\', '/').Trim('/').Replace('/', '.');
    }
}
