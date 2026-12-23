using System.Globalization;
using System.Text;
using Thrud.Compiler.Diagnostics;
using Xunit;

namespace Thrud.Tests.Syntax;

/// <summary>
/// docs/diagnostics.md is generated from <see cref="Codes.All"/>. To regenerate it after changing the list, run the
/// tests with THRUD_WRITE_DOCS=1.
/// </summary>
public sealed class DiagnosticsDocumentTests
{
    private static readonly (int From, string Title)[] Groups =
    [
        (0, "Lexer"),
        (1000, "Parser"),
        (2000, "Names and types"),
        (3000, "Flow"),
        (4000, "Constants"),
        (5000, "Host"),
        (9000, "Warnings"),
    ];

    [Fact]
    public void DocumentMatchesTheCodes()
    {
        string path = Path.Combine(SyntaxHelpers.Root, "docs", "diagnostics.md");
        string expected = Generate();
        if (Environment.GetEnvironmentVariable("THRUD_WRITE_DOCS") == "1")
        {
            File.WriteAllText(path, expected);
        }

        string actual = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CodesAreUniqueAndOrdered()
    {
        int[] numbers = [.. Codes.All.Select(d => d.Number)];
        Assert.Equal(numbers.Order(), numbers);
        Assert.Equal(numbers.Length, numbers.Distinct().Count());
        Assert.All(Codes.All, d => Assert.Equal(d.Number >= 9000, d.Severity == DiagnosticSeverity.Warning));
    }

    private static string Generate()
    {
        var text = new StringBuilder();
        text.Append("# Diagnostics\n\n");
        text.Append("Every error and warning of the compiler, by code. This file is generated from `Codes.All` in ");
        text.Append("`src/Thrud.Compiler/Diagnostics/Codes.cs`, and a test checks that it is up to date: change the list, ");
        text.Append("then run the tests with `THRUD_WRITE_DOCS=1`. A code is never reused for another meaning.\n\n");
        text.Append("`{0}` and `{1}` in a message are filled in with the details of each case. The name of a warning is what `[Suppress]` takes.\n");
        for (int g = 0; g < Groups.Length; g++)
        {
            int from = Groups[g].From;
            int to = g + 1 < Groups.Length ? Groups[g + 1].From : int.MaxValue;
            DiagnosticDescriptor[] group = [.. Codes.All.Where(d => d.Number >= from && d.Number < to)];
            if (group.Length == 0)
            {
                continue;
            }

            text.Append(CultureInfo.InvariantCulture, $"\n## {Groups[g].Title}\n\n");
            bool named = group[0].Name is not null;
            text.Append(named ? "| Code | Name | Message |\n|---|---|---|\n" : "| Code | Severity | Message |\n|---|---|---|\n");
            foreach (DiagnosticDescriptor d in group)
            {
                string message = d.Message.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal)
                    .Replace("|", "\\|", StringComparison.Ordinal);
                string severity = named ? $"`{d.Name}`" : d.Severity == DiagnosticSeverity.Error ? "error" : "warning";
                text.Append(CultureInfo.InvariantCulture, $"| {d.Code} | {severity} | {message} |\n");
            }
        }

        return text.ToString();
    }
}
