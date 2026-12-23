using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Syntax;
using Xunit;

namespace Thrud.Tests.Syntax;

/// <summary>Each diagnostic of the lexer and the parser, given by a small mistake.</summary>
public sealed class SyntaxDiagnosticTests
{
    [Theory]
    [InlineData("TH0001", "let a = 1 # 2")]
    [InlineData("TH0002", "/* never closed")]
    [InlineData("TH0003", "let s = \"open")]
    [InlineData("TH0004", "let c = 'a")]
    [InlineData("TH0005", "let s = \"\\q\"")]
    [InlineData("TH0006", "let s = \"\\xFF\"")]
    [InlineData("TH0007", "let s = \"\\u{110000}\"")]
    [InlineData("TH0008", "let c = 'ab'")]
    [InlineData("TH0009", "let b = b'é'")]
    [InlineData("TH0010", "let n = 012")]
    [InlineData("TH0011", "let n = 1__0")]
    [InlineData("TH0012", "let n = 0b102")]
    [InlineData("TH0013", "let n = 0x")]
    [InlineData("TH0014", "let n = 10q8")]
    [InlineData("TH0015", "let n = 10L")]
    [InlineData("TH0016", "let n = 1.5i32")]
    [InlineData("TH0017", "let n = 99999999999999999999")]
    [InlineData("TH0018", "let n = 0XFF")]
    [InlineData("TH0019", "let n = 1e")]
    [InlineData("TH0020", "let s = \"\"\"")]
    [InlineData("TH0021", "let s = \"\"\"abc\n\"\"\"")]
    [InlineData("TH0022", "let s = \"\"\"\n  ab\n    \"\"\"")]
    [InlineData("TH0023", "let `x = 1")]
    [InlineData("TH0024", "let s = $\"a {b")]
    [InlineData("TH0025", "let s = $\"a } b\"")]
    [InlineData("TH0026", "let f = 1e400")]
    [InlineData("TH0027", "let `_` = 1")]
    [InlineData("TH1001", "fn f(a: int { }")]
    [InlineData("TH1002", "let a = 1 let b = 2")]
    [InlineData("TH1003", "let a = )")]
    [InlineData("TH1004", "let a: = 1")]
    [InlineData("TH1005", "public 1")]
    [InlineData("TH1006", "let x = a < b < c")]
    [InlineData("TH1007", "if a = b { }")]
    [InlineData("TH1009", "match x { case + => 1 }")]
    [InlineData("TH1010", "let v = if a { 1 }")]
    [InlineData("TH1011", "if a =>\n  go()")]
    [InlineData("TH1012", "struct S { 1 }")]
    [InlineData("TH1013", "import a\nmodule m")]
    [InlineData("TH1014", "fn f() {}\nimport a")]
    [InlineData("TH1015", "let x = _")]
    [InlineData("TH1016", "fn f() {}\n[module: A]\nfn g() {}")]
    [InlineData("TH9001", "fn f() {\n  /// doc\n}")]
    public void MistakeGivesItsCode(string code, string source)
    {
        SyntaxTree tree = SyntaxTree.Parse(source);
        SyntaxHelpers.AssertCoversText(tree);
        Assert.Contains(tree.Diagnostics, d => d.Code == code);
    }

    // NestingTooDeep needs a long text: it has its own test below.
    [Fact]
    public void EveryLexerAndParserCodeHasACase()
    {
        HashSet<string> tested = [.. typeof(SyntaxDiagnosticTests).GetMethod(nameof(MistakeGivesItsCode))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false)
            .Cast<InlineDataAttribute>()
            .Select(a => (string)a.Data[0]!)];
        string[] missing = [.. Codes.All
            .Where(d => (d.Number < 2000 || d == Codes.DocCommentWithoutDeclaration) && d != Codes.NestingTooDeep)
            .Select(d => d.Code)
            .Where(c => !tested.Contains(c))];
        Assert.Empty(missing);
    }

    [Fact]
    public void NestingTooDeepIsReportedWithoutOverflow()
    {
        string source = "let x = " + new string('(', 5000) + "1" + new string(')', 5000);
        SyntaxTree tree = SyntaxTree.Parse(source);
        SyntaxHelpers.AssertCoversText(tree);
        Assert.Contains(tree.Diagnostics, d => d.Code == "TH1008");
    }
}
