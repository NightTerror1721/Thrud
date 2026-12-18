using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Syntax;

/// <summary>The syntax tree of one file, with the diagnostics of lexing and parsing it.</summary>
public sealed class SyntaxTree
{
    private SyntaxTree(SourceText source, CompilationUnitSyntax root, Diagnostic[] diagnostics)
    {
        Source = source;
        Root = root;
        Diagnostics = diagnostics;
    }

    public SourceText Source { get; }

    public CompilationUnitSyntax Root { get; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public bool HasErrors => Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    public static SyntaxTree Parse(SourceText source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var diagnostics = new DiagnosticBag();
        CompilationUnitSyntax root = Parser.ParseFile(source, diagnostics);
        Diagnostic[] sorted = [.. diagnostics.Items.OrderBy(d => d.Span.Start)];
        return new SyntaxTree(source, root, sorted);
    }

    public static SyntaxTree Parse(string text, string path = "") => Parse(SourceText.From(text, path));

    /// <summary>Only the tokens of a text, with the lexer's diagnostics. For tools and tests.</summary>
    public static IReadOnlyList<SyntaxToken> Lex(SourceText source, out IReadOnlyList<Diagnostic> diagnostics)
    {
        var bag = new DiagnosticBag();
        List<SyntaxToken> tokens = Lexer.Lex(source, bag);
        diagnostics = bag.ToArray();
        return tokens;
    }
}
