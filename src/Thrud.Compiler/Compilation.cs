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
    private readonly SyntaxTree[] _trees;
    private readonly SyntaxTree[] _hosts;

    private Compilation(SyntaxTree[] trees, SyntaxTree[] hosts)
    {
        _trees = trees;
        _hosts = hosts;
    }

    public IReadOnlyList<SyntaxTree> SyntaxTrees => _trees;

    public static Compilation Create(IEnumerable<SourceText> sources) =>
        new([.. sources.Select(SyntaxTree.Parse)], []);

    public static Compilation Create(params SourceText[] sources) => Create((IEnumerable<SourceText>)sources);

    /// <summary>
    /// Scripts that can import the modules of the host: the declarations of its <c>extern</c> functions and of
    /// the types they use, which the host registers when it creates the runtime. Host modules emit no file.
    /// </summary>
    public static Compilation Create(IEnumerable<SourceText> sources, IEnumerable<SourceText> hostModules) =>
        new([.. sources.Select(SyntaxTree.Parse)], [.. hostModules.Select(SyntaxTree.Parse)]);

    public CompileResult Emit()
    {
        var diagnostics = new List<Diagnostic>();
        ModuleContext? context = null;
        if (_hosts.Length > 0)
        {
            var hosts = new Dictionary<string, ModuleSymbol>(StringComparer.Ordinal);
            foreach (SyntaxTree tree in _hosts)
            {
                var bag = new DiagnosticBag();
                foreach (Diagnostic diagnostic in tree.Diagnostics)
                {
                    bag.Add(diagnostic);
                }

                ModuleSymbol host = ModuleBinder.Bind(tree, DefaultName(tree.Source.Path), bag, isHost: true).Module;
                if (!hosts.TryAdd(host.Name, host))
                {
                    bag.Add(Codes.DuplicateModule, tree.Source, default, host.Name);
                }

                diagnostics.AddRange(bag.Items.OrderBy(d => d.Span.Start));
            }

            context = new ModuleContext(hosts, _trees.Select(t => ModuleBinder.ModuleName(t, DefaultName(t.Source.Path))).ToHashSet(StringComparer.Ordinal));
        }

        var modules = new List<(BoundModule Module, List<LoweredFunction> Functions, LoweredFunction? Initializer)>();
        foreach (SyntaxTree tree in _trees)
        {
            var bag = new DiagnosticBag();
            foreach (Diagnostic diagnostic in tree.Diagnostics)
            {
                bag.Add(diagnostic);
            }

            BoundModule module = ModuleBinder.Bind(tree, DefaultName(tree.Source.Path), bag, context);
            var functions = new List<LoweredFunction>();
            foreach (FunctionSymbol function in module.Module.Functions)
            {
                if (module.Bodies.TryGetValue(function, out BoundBlock? body))
                {
                    if (module.Instances?.TryGetValue(function, out FunctionSymbol? instance) == true)
                    {
                        // What it warns of, its definition did.
                        var found = new DiagnosticBag();
                        functions.Add(FlowAnalysis.Analyze(Lowerer.Lower(function, body), found, tree.Source));
                        ModuleBinder.ReportInstance(instance, found, bag);
                        continue;
                    }

                    functions.Add(FlowAnalysis.Analyze(Lowerer.Lower(function, body), bag, tree.Source));
                    StackOnlyWaits.Check(functions[^1], bag, tree.Source);
                }
            }

            LoweredFunction? initializer = Lowerer.LowerInitializer(module.Module);
            diagnostics.AddRange(bag.Items.OrderBy(d => d.Span.Start));
            modules.Add((module, functions, initializer));
        }

        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return new CompileResult(diagnostics, []);
        }

        var output = new List<CompiledModule>();
        foreach ((BoundModule module, List<LoweredFunction> functions, LoweredFunction? initializer) in modules)
        {
            output.Add(new CompiledModule(module.Module.Name, ModuleEmitter.Emit(module, functions, initializer)));
        }

        return new CompileResult(diagnostics, output);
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
