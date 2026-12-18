using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Syntax;
using Xunit;

namespace Thrud.Tests.Syntax;

/// <summary>Every example of the language documents parses, and its tree holds its whole text.</summary>
public sealed class DocumentationTests
{
    public static TheoryData<string, int> Examples()
    {
        var data = new TheoryData<string, int>();
        foreach (string document in (string[])["language.md", "language-reference.md"])
        {
            foreach ((int line, _) in SyntaxHelpers.CodeBlocks(document))
            {
                data.Add(document, line);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void ExampleParses(string document, int line)
    {
        string code = SyntaxHelpers.CodeBlocks(document).Single(b => b.Line == line).Code;
        SyntaxTree tree = SyntaxTree.Parse(code, $"{document}:{line}");
        SyntaxHelpers.AssertCoversText(tree);

        // An error is allowed only on a line that leaves code out with … or that a comment marks as an error.
        string[] unexpected = [.. tree.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (Diagnostic: d, Line: LineOf(code, d.Span.Start)))
            .Where(e => !IsExcused(e.Line))
            .Select(e => $"{e.Diagnostic} | {e.Line}")];
        Assert.True(unexpected.Length == 0, string.Join("\n", unexpected));
    }

    private static bool IsExcused(string line)
    {
        if (line.Contains('…'))
        {
            return true;
        }

        int comment = line.IndexOf("//", StringComparison.Ordinal);
        return comment >= 0 && line[comment..].Contains("error", StringComparison.OrdinalIgnoreCase);
    }

    private static string LineOf(string code, int position)
    {
        int start = code.LastIndexOf('\n', Math.Max(0, position - 1)) + 1;
        int end = code.IndexOf('\n', position);
        return code[start..(end < 0 ? code.Length : end)].Trim();
    }
}
