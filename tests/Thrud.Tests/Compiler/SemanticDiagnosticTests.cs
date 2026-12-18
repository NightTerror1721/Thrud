using Thrud.Compiler.Diagnostics;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Each diagnostic of the binder and the flow analysis, given by a small mistake.</summary>
public sealed class SemanticDiagnosticTests
{
    [Theory]
    [InlineData("TH2001", "struct S<T> { }")]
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
    [InlineData("TH2041", "struct A { var b: B }\nstruct B { var a: A }")]
    [InlineData("TH2042", "struct S { var x: int }\nfn f(s: S) -> int => s.y")]
    [InlineData("TH2043", "struct S { var x: int; private var y: int = 0 }\nfn f(s: S) -> int => s.y")]
    [InlineData("TH2044", "struct S { let x: int }\nfn f() { var s = S(1); s.x = 2 }")]
    [InlineData("TH2045", "struct S { var x: int }\nfn f(s: S) { s.x = 2 }")]
    [InlineData("TH2046", "struct S { private var x: int }")]
    [InlineData("TH2047", "fn f() -> int { let (a, b) = (1, 2, 3); return a }")]
    [InlineData("TH2048", "fn g(ref a: int) { }\nfn f() { var a = 1; g(a) }")]
    [InlineData("TH2049", "fn g(ref a: int) { }\nfn f() { g(ref 1) }")]
    [InlineData("TH2050", "fn f() -> int { let a = this; return 1 }")]
    [InlineData("TH2051", "fn f() -> int { let a = 1 with { x: 2 }; return a }")]
    [InlineData("TH2052", "struct S { let x: int; constructor(x: int) : x = x; }\nfn f(s: S) -> S => s with { x: 2 }")]
    [InlineData("TH2053", "struct S { static var n = 1 }\nfn f(s: S) -> int => s.n")]
    [InlineData("TH2054", "struct S { var x: int }\nfn f() -> int => S.x")]
    [InlineData("TH2055", "fn f(c: bool) -> int { let a = c ? 1 : true; return 1 }")]
    [InlineData("TH2056", "fn f(c: bool) -> int { let a = if c { 1 } else { let b = 2 }; return a }")]
    [InlineData("TH2057", "struct S { var x: int; fn x() { } }")]
    [InlineData("TH2058", "fn f() -> int { let (a, b) = 1; return a }")]
    [InlineData("TH2059", "enum E { A, B, C }\nfn f(e: E) -> int => match e { case .A => 1\n case .B => 2 }")]
    [InlineData("TH2060", "fn f(n: int) -> int => match n { case 0 => 1\n case 1 => 2 }")]
    [InlineData("TH2061", "fn f(n: int) -> int => match n { case _ => 1\n case 0 => 2 }")]
    [InlineData("TH2062", "fn f(n: int) -> int => match n { case .A => 1\n case _ => 2 }")]
    [InlineData("TH2063", "enum E { A, B, C }\nfn f(e: E) -> int => match e { case .Z => 1\n case _ => 2 }")]
    [InlineData("TH2064", "enum D { None, Hit(n: int), Heal(n: int) }\nfn f(d: D) -> int => match d { case .Hit(a, b) => a\n case _ => 2 }")]
    [InlineData("TH2065", "enum D { None, Hit(n: int), Heal(n: int) }\nfn f() -> D => D.None(1)")]
    [InlineData("TH2066", "enum D { None, Hit(n: int), Heal(n: int) }\nfn f(d: D) -> int => match d { case .Hit(a) | .Heal(b) => 1\n case _ => 2 }")]
    [InlineData("TH2067", "fn f(t: (int, int)) -> int => match t { case (a, a) => a\n case _ => 2 }")]
    [InlineData("TH2068", "enum E { A = 1, B = 1 }")]
    [InlineData("TH2069", "enum E: u8 { A = 255, B }")]
    [InlineData("TH2070", "enum E: bool { A }")]
    [InlineData("TH2071", "enum E: u8 { A(n: int) }")]
    [InlineData("TH2072", "enum E { A\n var x: int }")]
    [InlineData("TH2073", "enum D { None, Hit(n: int), Heal(n: int) }\nfn f() -> D => D.Hit")]
    [InlineData("TH2074", "enum E { A, B, C }\nfn f() -> E => E.A | E.B")]
    [InlineData("TH2075", "enum E { A, B, C }\nfn f() -> bool { let x = .A; return true }")]
    [InlineData("TH2076", "[Flags]\nenum E { A(n: int) }")]
    [InlineData("TH3001", "fn f(c: bool) -> int { var a: int; if c { a = 1 }; return a }")]
    [InlineData("TH3002", "fn f(c: bool) { let a: int; if c { a = 1 }; a = 2 }")]
    [InlineData("TH3003", "fn f(c: bool) -> int { if c { return 1 } }")]
    [InlineData("TH3004", "fn f(c: bool, out x: int) { if c { x = 1 } }")]
    [InlineData("TH3005", "struct S { var x: int; var y: int; constructor(c: bool) { x = 1; if c { y = 2 } } }")]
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
    [InlineData("struct S { let x: int; var y: int; constructor(c: bool) : x = 1 { if c { y = 2 } else { y = 3 } } }")]
    [InlineData("fn g(out x: int) { x = 1 }\nfn f() -> int { g(out let a); return a }")]
    [InlineData("struct S { var x: int }\nfn f() -> int { var s: S; s.x = 1; return s.x }")]
    [InlineData("enum E { A, B, C }\nfn f(e: E) -> int => match e { case .A => 1\n case .B => 2\n case .C => 3 }")]
    [InlineData("enum D { None, Hit(n: int), Heal(n: int) }\nfn f(d: D) -> int { match d { case .Hit(n) | .Heal(n) => return n\n case .None => return 0 } }")]
    [InlineData("enum D { None, Hit(n: int), Heal(n: int) }\nfn f(d: D) -> int { if d is .Hit(n) { return n }; return 0 }")]
    [InlineData("fn f(b: bool, c: bool) -> int => match (b, c) { case (true, true) => 1\n case (false, _) => 2\n case (_, false) => 3 }")]
    [InlineData("[Flags]\nenum K { A, B }\nfn f(k: K) -> int => match k { case .A => 1\n case _ => 0 }")]
    public void CorrectCodeHasNoDiagnostics(string source) => Assert.Empty(CompiledScript.Codes(source));
}
