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

    private Compilation(SyntaxTree[] trees) => _trees = trees;

    public IReadOnlyList<SyntaxTree> SyntaxTrees => _trees;

    public static Compilation Create(IEnumerable<SourceText> sources) =>
        new([.. sources.Select(SyntaxTree.Parse)]);

    public static Compilation Create(params SourceText[] sources) => Create((IEnumerable<SourceText>)sources);

    public CompileResult Emit()
    {
        var diagnostics = new List<Diagnostic>();
        var modules = new List<(BoundModule Module, List<LoweredFunction> Functions, LoweredFunction? Initializer)>();
        foreach (SyntaxTree tree in _trees)
        {
            var bag = new DiagnosticBag();
            foreach (Diagnostic diagnostic in tree.Diagnostics)
            {
                bag.Add(diagnostic);
            }

            BoundModule module = ModuleBinder.Bind(tree, DefaultName(tree.Source.Path), bag);
            var functions = new List<LoweredFunction>();
            foreach (FunctionSymbol function in module.Module.Functions)
            {
                if (module.Bodies.TryGetValue(function, out BoundBlock? body))
                {
                    LoweredFunction lowered = Lowerer.Lower(function, body);
                    FlowAnalysis.Analyze(lowered, bag, tree.Source);
                    functions.Add(lowered);
                }
            }

            GlobalSymbol[] initialized = [.. module.Module.Globals.Where(g => g.Initializer is { Constant: null })];
            LoweredFunction? initializer = initialized.Length > 0 ? Lowerer.LowerInitializer(initialized) : null;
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
