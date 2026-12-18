using System.Diagnostics;
using Thrud.Compiler.Syntax;
using Xunit;

namespace Thrud.Tests.Syntax;

/// <summary>
/// Broken text never makes the lexer or the parser throw, hang or lose text. Deterministic: every run tries the same
/// inputs, from fixed seeds.
/// </summary>
public sealed class FuzzTests
{
    private static readonly string[] Pieces =
    [
        "fn", "let", "var", "const", "if", "else", "match", "case", "for", "in", "while", "do", "return", "break",
        "struct", "class", "enum", "interface", "extend", "prop", "event", "on", "operator", "import", "module", "try",
        "catch", "finally", "throw", "defer", "using", "co", "yield", "start", "is", "as", "with", "where", "weak",
        "x", "y", "List", "T", "_", "0", "1.5", "0xFF", "'a'", "\"s\"", "$\"a {x} b\"", "\"\"\"\n  t\n  \"\"\"",
        "(", ")", "[", "]", "{", "}", "<", ">", ",", ".", "?.", "?", ":", ";", "=", "==", "=>", "->", "+", "-", "*",
        "&&", "||", "!", "??", "..", "..=", "|", "&", "@", "#", "`n`", "//c\n", "/*c*/", "///d\n", "\n", " ", "\t",
        "$\"{", "}\"", "\"", "'", "/*", "\\",
    ];

    private const string Noise = "(){}[]<>\"'`$:;,.=?!\n";

    [Fact]
    public void RandomPiecesNeverBreakTheParser()
    {
        var random = new Random(1721);
        for (int i = 0; i < 3000; i++)
        {
            int count = random.Next(1, 60);
            var text = new System.Text.StringBuilder();
            for (int j = 0; j < count; j++)
            {
                text.Append(Pieces[random.Next(Pieces.Length)]).Append(random.Next(3) == 0 ? "" : " ");
            }

            Check(text.ToString());
        }
    }

    [Fact]
    public void MutatedExamplesNeverBreakTheParser()
    {
        string[] examples = [.. new[] { "language.md", "language-reference.md" }
            .SelectMany(SyntaxHelpers.CodeBlocks)
            .Select(b => b.Code)];
        var random = new Random(4007);
        for (int i = 0; i < 3000; i++)
        {
            char[] text = examples[random.Next(examples.Length)].ToCharArray();
            var list = new List<char>(text);
            int edits = random.Next(1, 6);
            for (int e = 0; e < edits && list.Count > 0; e++)
            {
                int at = random.Next(list.Count);
                switch (random.Next(3))
                {
                    case 0:
                        list.RemoveAt(at);
                        break;
                    case 1:
                        list.Insert(at, Noise[random.Next(Noise.Length)]);
                        break;
                    default:
                        int length = Math.Min(random.Next(1, 20), list.Count - at);
                        list.RemoveRange(at, length);
                        break;
                }
            }

            Check(new string([.. list]));
        }
    }

    [Fact]
    public void EveryPrefixOfAnExampleParses()
    {
        string example = SyntaxHelpers.CodeBlocks("language.md").OrderByDescending(b => b.Code.Length).First().Code;
        for (int length = 0; length <= example.Length; length += 7)
        {
            Check(example[..length]);
        }
    }

    private static void Check(string text)
    {
        var watch = Stopwatch.StartNew();
        SyntaxTree tree;
        try
        {
            tree = SyntaxTree.Parse(text);
        }
        catch (Exception exception)
        {
            Assert.Fail($"Parsing threw {exception.GetType().Name}: {exception.Message}\nInput:\n{text}\n{exception.StackTrace}");
            return;
        }

        Assert.True(watch.ElapsedMilliseconds < 2000, $"Parsing took {watch.ElapsedMilliseconds} ms.\nInput:\n{text}");
        SyntaxHelpers.AssertCoversText(tree);
    }
}
