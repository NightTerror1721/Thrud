using Thrud.Compiler;
using Thrud.Compiler.Binding;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Compiles the modules of the tests.</summary>
/// <remarks>
/// With the variable THRUD_APART each group of modules that import each other is compiled alone, against the files of
/// those before it, and not against their sources: every test of modules also says that both ways do the same.
/// </remarks>
internal static class Modules
{
    public static bool AreApart { get; } = Environment.GetEnvironmentVariable("THRUD_APART") is "1";

    private static readonly CompilationOptions s_options = new() { Metadata = true };

    public static CompileResult Compile(string test, params (string Name, string Text)[] others) =>
        Compile([SourceText.From("module test\n" + test, "test.thrud"), .. others.Select(o => SourceText.From($"module {o.Name}\n{o.Text}", o.Name + ".thrud"))]);

    public static CompileResult Compile(IReadOnlyList<SourceText> sources, params SourceText[] hosts)
    {
        CompileResult together = Compilation.Create(sources, hosts).Emit();
        return AreApart && together.Success ? new CompileResult(together.Diagnostics, CompileApart(sources, hosts)) : together;
    }

    /// <summary>The files of modules without errors, each group compiled against the files of the others.</summary>
    public static IReadOnlyList<CompiledModule> CompileApart(IReadOnlyList<SourceText> sources, params SourceText[] hosts)
    {
        SyntaxTree[] trees = [.. sources.Select(SyntaxTree.Parse)];
        List<ModuleReference> references = [];
        List<CompiledModule> modules = [];
        foreach (int[] group in ModuleGraph.Order(trees, [.. trees.Select(NameOf)]))
        {
            CompileResult result = Compilation.Create(group.Select(i => sources[i]), hosts, references, s_options).Emit();
            Assert.True(result.Success, "Apart: " + string.Join("\n", result.Diagnostics));
            modules.AddRange(result.Modules);
            foreach (CompiledModule module in result.Modules)
            {
                ModuleReference reference = ModuleReference.From(module.File);
                Assert.Equal(reference.Metadata.Outline, reference.Outline.Text);
                references.Add(reference);
            }
        }

        return modules;
    }

    private static string NameOf(SyntaxTree tree) =>
        tree.Root.Items.Items.OfType<ModuleDeclarationSyntax>().FirstOrDefault() is { } module ? string.Join('.', module.Path.Names.Items.Select(n => n.ValueText)) : tree.Source.Path;
}
