using Thrud.Compiler;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Text;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>What a declaration can mention, and the visibility of the members that override or implement others.</summary>
public sealed class VisibilityTests
{
    [Theory]
    // What a public declaration mentions is public.
    [InlineData("public fn f() -> S? => null", "TH2190")]
    [InlineData("public fn f(x: List<(int, S?)>) { }", "TH2190")]
    [InlineData("public fn f(x: fn(S) -> int) { }", "TH2190")]
    [InlineData("public fn f<T: S>(x: T) { }", "TH2190")]
    [InlineData("public co fn f() yields S { yield S() }", "TH2190")]
    [InlineData("public var g: S = S()", "TH2190")]
    [InlineData("public event e(x: S)", "TH2190")]
    [InlineData("enum E { A }\npublic const C = E.A", "TH2190")]
    [InlineData("public class D: S { }", "TH2190")]
    [InlineData("public class D { public var x: S? = null }", "TH2190")]
    [InlineData("public class D { public prop x: S? => null }", "TH2190")]
    [InlineData("public class D { protected fn f(x: S) { } }", "TH2190")]
    [InlineData("public class D { public constructor(x: S) { } }", "TH2190")]
    [InlineData("public enum D { A(x: S), B }", "TH2190")]
    [InlineData("public interface D { fn f(x: S) }", "TH2190")]
    [InlineData("public struct D { let n: int; operator +(a: D, b: S) -> D => a }", "TH2190")]
    [InlineData("public class D<T> { public var x: T? = null }\npublic fn f() -> D<S>? => null", "TH2190")]
    // And what an internal one does is not private.
    [InlineData("fn f() -> P? => null", "TH2190")]
    [InlineData("class D { fn f(x: P) { } }", "TH2190")]
    // What is not seen can mention anything, and a member goes no further than its type.
    [InlineData("fn f() -> S? => null", null)]
    [InlineData("private fn f() -> P? => null", null)]
    [InlineData("class D { public fn f(x: S) { } }", null)]
    [InlineData("private class D { public fn f(x: P) { } }", null)]
    [InlineData("public class D { fn f(x: S) { }; private var p: P? = null; private fn g(x: P) { } }", null)]
    [InlineData("public class D { public prop n: int => P().n }", null)]
    [InlineData("public fn f(x: List<int>, e: Exception, a: any) { }", null)]
    [InlineData("extend P { fn f(x: P) { } }", null)]
    // An override has the visibility of what it overrides.
    [InlineData("class A { protected virtual fn f() { } }\nclass B: A { override fn f() { } }\nfn g() { B().f() }", "TH2103")]
    [InlineData("class A { protected virtual fn f() { } }\nclass B: A { protected override fn f() { } }", null)]
    [InlineData("class A { protected virtual fn f() { } }\nclass B: A { public override fn f() { } }", "TH2191")]
    [InlineData("class A { public virtual fn f() { } }\nclass B: A { override fn f() { } }\nclass C: B { public override fn f() { } }", null)]
    [InlineData("class A { virtual fn f() { } }\nclass B: A { public override fn f() { } }", "TH2191")]
    [InlineData("class A { protected virtual prop n: int => 1 }\nclass B: A { override prop n: int => 2 }\nfn g() -> int => B().n", "TH2103")]
    [InlineData("class A { public override fn toString() -> string => \"\" }", null)]
    // One that implements an interface is seen at least as much.
    [InlineData("interface I { fn f() }\nclass A: I { protected fn f() { } }", "TH2191")]
    [InlineData("public interface I { fn f() }\npublic class A: I { internal fn f() { } }", "TH2191")]
    [InlineData("public interface I { fn f() }\nclass A: I { internal fn f() { } }", null)]
    [InlineData("public interface I { fn f() }\npublic struct A: I { let n: int; fn f() { } }", null)]
    [InlineData("interface I { fn f() }\nclass A: I { public fn f() { } }", null)]
    public void Mentions(string source, string? code)
    {
        string[] codes = [.. Compile(source).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code)];
        Assert.Equal(code is null ? [] : [code], codes);
    }

    [Fact]
    public void WhatTakesThePlaceOfAPublicMemberIsPublic()
    {
        CompileResult result = Compile("""
            public interface I { fn i() -> int }
            public class A { public virtual fn f() -> int => 1; virtual fn h() -> int => 1 }
            public class B: A, I { override fn f() -> int => 2; override fn h() -> int => 2; fn i() -> int => 3 }
            """);
        Assert.Empty(result.Diagnostics);
        var module = Thrud.Runtime.Bytecode.ThrudModule.Load(result.Modules[0].File);
        Assert.Equal(["A.f", "B.f", "B.i"], module.Functions.Where(f => f.Flags.HasFlag(Thrud.Runtime.Bytecode.FunctionFlags.Public) && !f.Name.EndsWith("constructor", StringComparison.Ordinal)).Select(f => f.Name).Order(StringComparer.Ordinal));
    }

    private static CompileResult Compile(string source) =>
        Compilation.Create([SourceText.From("module test\nclass S { }\nprivate class P { let n: int = 1 }\n" + source, "test.thrud")]).Emit();
}
