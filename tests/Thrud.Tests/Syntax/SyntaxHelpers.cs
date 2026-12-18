using System.Text;
using Thrud.Compiler.Syntax;
using Xunit;

namespace Thrud.Tests.Syntax;

internal static class SyntaxHelpers
{
    public static string Root => FindRoot();

    private static string FindRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "Thrud.slnx")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return dir ?? throw new InvalidOperationException("Thrud.slnx not found.");
    }

    /// <summary>Every ```thrud block of a document, with the line it starts on.</summary>
    public static IEnumerable<(int Line, string Code)> CodeBlocks(string document)
    {
        string text = File.ReadAllText(Path.Combine(Root, "docs", document)).Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim() != "```thrud")
            {
                continue;
            }

            int start = i + 1;
            var code = new StringBuilder();
            i++;
            while (i < lines.Length && lines[i].Trim() != "```")
            {
                code.Append(lines[i]).Append('\n');
                i++;
            }

            yield return (start + 1, code.ToString());
        }
    }

    /// <summary>Checks that the tokens of the tree cover the text exactly, in order, with no gap or overlap.</summary>
    public static void AssertCoversText(SyntaxTree tree)
    {
        int position = 0;
        foreach (SyntaxToken token in tree.Root.DescendantTokens())
        {
            Assert.True(token.FullStart == position, $"Token '{token.Text}' ({token.Kind}) starts its trivia at {token.FullStart}, expected {position}.");
            Assert.True(token.Start >= token.FullStart && token.End >= token.Start, $"Token '{token.Text}' has a bad span.");
            position = token.End;
        }

        Assert.Equal(tree.Source.Length, position);
        Assert.Equal(tree.Source.Text, tree.Root.ToFullString());
    }

    /// <summary>A compact form of a tree for tests: node kinds with their tokens, in brackets.</summary>
    public static string Dump(SyntaxNode node)
    {
        var builder = new StringBuilder();
        Write(builder, node);
        return builder.ToString();
    }

    private static void Write(StringBuilder builder, SyntaxElement element)
    {
        switch (element)
        {
            case SyntaxToken token:
                builder.Append(token.IsMissing ? "<missing>" : token.Text);
                break;
            case SyntaxNode node when node.Kind is SyntaxKind.List or SyntaxKind.SeparatedList:
            {
                bool first = true;
                foreach (SyntaxElement child in node.Children)
                {
                    if (!first)
                    {
                        builder.Append(' ');
                    }

                    Write(builder, child);
                    first = false;
                }

                break;
            }

            case SyntaxNode node:
            {
                builder.Append('(').Append(node.Kind);
                foreach (SyntaxElement child in node.Children)
                {
                    if (child is SyntaxNode { Kind: SyntaxKind.List or SyntaxKind.SeparatedList } list && !list.Children.Any())
                    {
                        continue;
                    }

                    builder.Append(' ');
                    Write(builder, child);
                }

                builder.Append(')');
                break;
            }
        }
    }
}
