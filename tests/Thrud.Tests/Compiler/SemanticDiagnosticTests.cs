using Thrud.Compiler.Diagnostics;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Each diagnostic of the binder and the flow analysis, given by a small mistake.</summary>
public sealed class SemanticDiagnosticTests
{
    [Theory]
    [InlineData("TH2001", "struct S { }")]
    [InlineData("TH2002", "let a = 1\na + 1")]
    [InlineData("TH2003", "fn f() -> int => b")]
    [InlineData("TH2004", "let a = 1\nlet a = 2")]
    [InlineData("TH2005", "fn f(a: int) { }\nfn f(b: int) { }")]
    [InlineData("TH2006", "fn f(a: int) { let a = 1 }")]
    [InlineData("TH2007", "let g = 1\nfn f(a: g) { }")]
    [InlineData("TH2008", "fn f() -> int { let a: i64 = 1; return a }")]
    [InlineData("TH2009", "fn f() -> bool => bool(1)")]
    [InlineData("TH2010", "fn f() -> int { let a = true; return a + 1 }")]
    [InlineData("TH2011", "fn f(a: int, b: u32) -> int => a + b")]
    [InlineData("TH2012", "fn f() -> int { let a = true; return -a }")]
    [InlineData("TH2013", "fn f() { if 1 { } }")]
    [InlineData("TH2014", "fn f() -> i8 => 300")]
    [InlineData("TH2015", "fn f() { var a = 1; (a + 1) = 2 }")]
    [InlineData("TH2016", "const A = 1\nfn f() { A = 2 }")]
    [InlineData("TH2017", "fn f(a: int) { a = 2 }")]
    [InlineData("TH2018", "let g = 1\nfn f() { g = 2 }")]
    [InlineData("TH2019", "let g = 1\nfn f() -> int => g()")]
    [InlineData("TH2020", "fn g(a: int) -> int => a\nfn f() -> int => g(1, 2)")]
    [InlineData("TH2021", "fn g(a: int) -> int => a\nfn g(a: i8) -> int => a\nfn f() -> int => g(true)")]
    [InlineData("TH2022", "fn g(a: i64, b: int) -> int => 1\nfn g(a: int, b: i64) -> int => 2\nfn f() -> int => g(1, 2)")]
    [InlineData("TH2023", "fn g(a: int) -> int => a\nfn f() -> int => g(b: 1)")]
    [InlineData("TH2024", "fn g(a: int) -> int => a\nfn f() -> int => g(1, a: 2)")]
    [InlineData("TH2025", "fn g(a: int, b: int) -> int => a\nfn f() -> int => g(b: 1)")]
    [InlineData("TH2026", "fn g(a: int, b: int) -> int => a\nfn f() -> int => g(a: 1, 2)")]
    [InlineData("TH2027", "fn f() { return 1 }")]
    [InlineData("TH2028", "fn f() -> int { return }")]
    [InlineData("TH2029", "fn f() { break }")]
    [InlineData("TH2030", "fn f() { while true { break outer } }")]
    [InlineData("TH2031", "fn f() { a: while true { a: while true { break a } } }")]
    [InlineData("TH2032", "fn seed() -> int => 1\nvar g = seed()")]
    [InlineData("TH2033", "fn f() { var a }")]
    [InlineData("TH2034", "fn g() { }\nfn f() -> int { let a = g(); return 1 }")]
    [InlineData("TH2035", "static fn f() { }")]
    [InlineData("TH2036", "fn f() -> int")]
    [InlineData("TH2037", "fn f(a: int, a: int) { }")]
    [InlineData("TH2038", "fn f() { for i in 0.0..1.0 { } }")]
    [InlineData("TH2039", "fn f(a: void) { }")]
    [InlineData("TH2040", "fn f() { let a = 1; a++ }")]
    [InlineData("TH3001", "fn f(c: bool) -> int { var a: int; if c { a = 1 }; return a }")]
    [InlineData("TH3002", "fn f(c: bool) { let a: int; if c { a = 1 }; a = 2 }")]
    [InlineData("TH3003", "fn f(c: bool) -> int { if c { return 1 } }")]
    [InlineData("TH4001", "fn seed() -> int => 1\nconst A = seed()")]
    [InlineData("TH4002", "const A = B\nconst B = A")]
    [InlineData("TH4003", "const A = 1 / 0")]
    [InlineData("TH4004", "const A = -2147483648 / -1")]
    [InlineData("TH9002", "fn f() -> int { return 1; let a = 2 }")]
    [InlineData("TH9003", "fn f(a: int) { a + 1 }")]
    public void MistakeGivesItsCode(string code, string source)
    {
        string[] codes = CompiledScript.Codes(source);
        Assert.True(codes.Contains(code), $"Expected {code}, got [{string.Join(", ", codes)}].");
    }

    [Fact]
    public void EveryBinderAndFlowCodeHasACase()
    {
        HashSet<string> tested = [.. typeof(SemanticDiagnosticTests).GetMethod(nameof(MistakeGivesItsCode))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false)
            .Cast<InlineDataAttribute>()
            .Select(a => (string)a.Data[0]!)];
        string[] missing = [.. Codes.All
            .Where(d => d.Number >= 2000 && d != Codes.DocCommentWithoutDeclaration)
            .Select(d => d.Code)
            .Where(c => !tested.Contains(c))];
        Assert.Empty(missing);
    }

    [Theory]
    [InlineData("fn f() -> int { var a = 1; a += 2; return a }")]
    [InlineData("fn f(c: bool) -> int { let a: int; if c { a = 1 } else { a = 2 }; return a }")]
    [InlineData("fn f() -> int { while true { } }")]
    [InlineData("fn f() -> int { var i = 0; while true { i++; if i > 3 { return i } } }")]
    [InlineData("fn g() -> int => 1\nfn f() { _ = g() }")]
    [InlineData("fn f(a: int) -> int { if a > 0 { return 1 } else { return 2 } }")]
    public void CorrectCodeHasNoDiagnostics(string source) => Assert.Empty(CompiledScript.Codes(source));
}
