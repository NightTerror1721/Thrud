using System.Globalization;
using System.Text;
using Thrud.Compiler;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Attributes: where they go, what the module keeps of them, and what those of the language do.</summary>
public sealed class AttributeTests
{
    private const string Classes = """
        class Tag: Attribute { }
        [Usage(.Field | .Property)]
        class Range: Attribute { let min: float; let max: float; constructor(min: float, max: float = 1.0) { this.min = min; this.max = max } }
        [Usage(.Type, many: true)]
        class Author: Attribute { constructor(name: string) { } }
        [Usage(keep: false)]
        class Hint: Attribute { constructor(n: int) { } }
        enum Mode { Slow, Fast }
        [Flags] enum Access { Read, Write }

        """;

    /// <summary>The attributes that the host reads of a module.</summary>
    private static string[] Kept(ThrudModule module) => [.. module.Attributes.Select(a =>
        $"{a.Target} {a.Name}{(a.Parameter.Length > 0 ? $"({a.Parameter})" : "")}: {(a.Module.Length > 0 ? a.Module + "::" : "")}{a.Class}({string.Join(", ", a.Arguments.Select(v => $"{v.Name}: {Show(v.Value)}"))})")];

    private static string Show(object? value) => value switch
    {
        null => "null",
        object?[] items => $"[{string.Join(", ", items.Select(Show))}]",
        string text => $"\"{text}\"",
        AttributeEnumValue e => $"{e.Type}.{e.Case}={e.Value}",
        _ => $"{Convert.ToString(value is Rune c ? c.ToString() : value, CultureInfo.InvariantCulture)} {value.GetType().Name}",
    };

    private static string[] Kept(string source) => Kept(Loaded(source));

    private static ThrudModule Loaded(string source)
    {
        CompileResult result = CompiledScript.Compile(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return ThrudModule.Load(result.Modules[^1].File);
    }

    private static string[] Found(string source) => [.. CompiledScript.Compile(source).Diagnostics.Select(d => $"{d.Code} {d.Position}: {d.Message}")];

    [Theory]
    [InlineData("[Tag] fn f() { }", "Function f: test::Tag()")]
    [InlineData("[Tag] let g = 1", "Global g: test::Tag()")]
    [InlineData("[Tag] const C = 1", "Constant C: test::Tag()")]
    [InlineData("[Tag] event e()", "Event e: test::Tag()")]
    [InlineData("[Tag] class C { }", "Class C: test::Tag()")]
    [InlineData("[Tag] struct S { let x: int }", "Struct S: test::Tag()")]
    [InlineData("[Tag] interface I { }", "Interface I: test::Tag()")]
    [InlineData("[Tag] enum E { A }", "Enum E: test::Tag()")]
    [InlineData("enum E { [Tag] A, B }", "Case E.A: test::Tag()")]
    [InlineData("enum E { A([Tag] n: int), B }", "Parameter E.A(n): test::Tag()")]
    [InlineData("class C { [Tag] var x: int = 1 }", "Field C.x: test::Tag()")]
    [InlineData("class C { [Tag] static var x: int = 1 }", "Field C.x: test::Tag()")]
    [InlineData("class C { [Tag] prop x: int => 1 }", "Property C.x: test::Tag()")]
    [InlineData("class C { prop x: int { [Tag] get; set } = 1 }", "Function C.x.get: test::Tag()")]
    [InlineData("class C { [Tag] fn m() { } }", "Function C.m: test::Tag()")]
    [InlineData("abstract class C { [Tag] abstract fn m() }", "Function C.m: test::Tag()")]
    [InlineData("class C { [Tag] constructor() { } }", "Constructor C.constructor: test::Tag()")]
    [InlineData("class C { [Tag] event e() }", "Event C.e: test::Tag()")]
    [InlineData("struct S { let x: int; [Tag] operator +(a: S, b: S) -> S => a }", "Function S.operator +: test::Tag()")]
    [InlineData("fn f([Tag] a: int, b: int) { }", "Parameter f(a): test::Tag()")]
    [InlineData("fn f<T>([Tag] a: T) { }\nfn g() { f(1); f(2.0) }", "Parameter f(a): test::Tag()")]
    [InlineData("class B<T> { [Tag] var x: T; constructor(v: T) { x = v } }\nfn g() { let _a = B(1); let _b = B(\"\") }", "Field B.x: test::Tag()")]
    [InlineData("extend int { [Tag] fn m() { } }", "Function extend int.m: test::Tag()")]
    public void EachDeclarationHasIts(string source, string kept) => Assert.Equal([kept], Kept(Classes + source));

    [Fact]
    public void TheModuleHasItsOwn()
    {
        CompileResult result = Compilation.Create(SourceText.From("[module: Tag]\nclass Tag: Attribute { }", "a.thrud"), SourceText.From("[module: Tag, Hint(2)]\nmodule b\nclass Tag: Attribute { }\nclass Hint: Attribute { constructor(n: int) { } }", "x.thrud")).Emit();
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(["Module : a::Tag()", "Module : b::Tag()", "Module : b::Hint(n: 2 Int32)"], result.Modules.OrderBy(m => m.Name, StringComparer.Ordinal).SelectMany(m => Kept(ThrudModule.Load(m.File))));
    }

    [Theory]
    [InlineData("n: int", "3", "3 Int32")]
    [InlineData("n: int", "Max * 2", "14 Int32")]
    [InlineData("n: int", "n: -1", "-1 Int32")]
    [InlineData("n: i8", "-3", "-3 SByte")]
    [InlineData("n: i16", "-3", "-3 Int16")]
    [InlineData("n: i64", "-3", "-3 Int64")]
    [InlineData("n: u8", "200", "200 Byte")]
    [InlineData("n: u16", "60000", "60000 UInt16")]
    [InlineData("n: u32", "4000000000", "4000000000 UInt32")]
    [InlineData("n: u64", "9223372036854775807", "9223372036854775807 UInt64")]
    [InlineData("n: float", "3", "3 Single")]
    [InlineData("n: f64", "0.5", "0.5 Double")]
    [InlineData("n: bool", "!false", "True Boolean")]
    [InlineData("n: char", "'ñ'", "ñ Rune")]
    [InlineData("n: string", "\"a\\nñ\"", "\"a\nñ\"")]
    [InlineData("n: string?", "null", "null")]
    [InlineData("n: string?", "\"x\"", "\"x\"")]
    [InlineData("n: int?", "4", "4 Int32")]
    [InlineData("n: Mode", ".Fast", "test::Mode.Fast=1")]
    [InlineData("n: Mode", "Mode.Slow", "test::Mode.Slow=0")]
    [InlineData("n: Access", ".Read | .Write", "test::Access.=3")]
    [InlineData("n: int[]", "[1, Max]", "[1 Int32, 7 Int32]")]
    [InlineData("n: List<string>", "[\"a\", \"b\"]", "[\"a\", \"b\"]")]
    [InlineData("n: List<Mode>", "[]", "[]")]
    [InlineData("n: List<float[]>", "[[1, 2.5], []]", "[[1 Single, 2.5 Single], []]")]
    [InlineData("n: int = 5", "", "5 Int32")]
    public void ArgumentsAreData(string parameter, string argument, string value) =>
        Assert.Equal([$"Global x: test::With(n: {value})"], Kept($"{Classes}const Max = 7\nclass With: Attribute {{ constructor({parameter}) {{ }} }}\n[With({argument})] let x = 1"));

    [Fact]
    public void TheyComeInTheOrderOfTheSource()
    {
        Assert.Equal(
            [
                "Class P: test::Author(name: \"a\")", "Class P: Serializable()", "Class P: test::Author(name: \"b\")", "Field P.hp: test::Range(min: 0 Single, max: 100 Single)",
                "Field P.hp: FormerlyNamed(name: \"life\")", "Field P.hp: FormerlyNamed(name: \"health\")", "Property P.s: NonSerialized()", "Function f: Test()", "Function g: Obsolete(message: \"use f\")",
                "Function h: Obsolete(message: \"\")",
            ],
            Kept(Classes + """
                [Author("a"), Serializable]
                [Author("b")]
                class P {
                    [Range(max: 100, min: 0), FormerlyNamed("life"), FormerlyNamed("health"), Hint(1)] var hp: float = 1
                    [NonSerialized] prop s: int { get; set } = 1
                }
                [Test, MustUse, Suppress("boxing")] fn f() -> int => 1
                [Obsolete("use f")] fn g() { }
                [Obsolete] fn h() { }
                """));
    }

    [Fact]
    public void AnOverloadIsToldApartByItsFunction()
    {
        ThrudModule module = Loaded("class N: Attribute { constructor(n: int) { } }\n[N(1)] fn f(a: int) { }\n[N(2)] fn f(a: string) { }\ninterface I { [N(3)] fn m() }\nstruct S { [N(4)] var x: int = 1 }");
        Assert.Equal(["(i32) -> ()", "(ref) -> ()"], module.Attributes.Take(2).Select(a => module.Functions[a.Function].Signature.ToString()));
        Assert.Equal([1, 2, 3, 4], module.Attributes.Select(a => (int)a["n"]!));
        Assert.Equal([-1, -1], module.Attributes.Skip(2).Select(a => a.Function));
        Assert.Null(module.Attributes[0]["other"]);
    }

    /// <summary>The index is that of the code; what has none here, as an accessor that only is the storage, has -1.</summary>
    [Theory]
    [InlineData("class C { prop x: int { [T] get => 1 } }", "C.x.get")]
    [InlineData("class C { prop x: int { [T] get; set } = 1 }", null)]
    [InlineData("class C { [T] fn m() { } }", "C.m")]
    [InlineData("class C { [T] static fn m() { } }", "C.m")]
    [InlineData("class C { [T] constructor() { } }", "C.constructor")]
    [InlineData("abstract class C { [T] abstract fn m() }", null)]
    [InlineData("[T] fn m<U>(_a: U) { }\nfn n() { m(1) }", null)]
    [InlineData("class C<U> { [T] fn m() { } }\nfn n(c: C<int>) { c.m() }", null)]
    [InlineData("extend int { [T] fn m() { } }", "extend int.m")]
    public void ItsFunctionIsThatOfTheCode(string source, string? name)
    {
        ThrudModule module = Loaded("class T: Attribute { }\n" + source);
        int function = Assert.Single(module.Attributes).Function;
        Assert.Equal(name, function < 0 ? null : module.Functions[function].Name);
    }

    [Fact]
    public void AModuleWithoutThemIsTheSame()
    {
        const string Source = "fn f() -> int => 1\nclass C { var x: int = 1 }";
        CompileResult without = Compilation.Create(SourceText.From(Source, "a.thrud")).Emit();
        CompileResult with = Compilation.Create(SourceText.From("[MustUse] " + Source, "a.thrud")).Emit();
        Assert.Empty(ThrudModule.Load(without.Modules[0].File).Attributes);
        Assert.Empty(ThrudModule.Load(with.Modules[0].File).Attributes);
        Assert.Equal(without.Modules[0].File.Length, with.Modules[0].File.Length);
    }

    /// <summary>The class is one as any other: code can make its objects, and <c>Attribute</c> is their type.</summary>
    [Fact]
    public void AClassOfAttributesCanBeUsed()
    {
        using var script = new CompiledScript(Classes + """
            class Rate: Attribute { let n: int; constructor(n: int) { this.n = n } }
            [Rate(3)] fn marked() -> Attribute => Rate(4)
            public fn run() -> int { let a: Attribute = marked(); return a is Rate r ? r.n : 0 }
            """);
        Assert.Equal(4ul, script.Call("run"));
    }

    [Theory]
    [InlineData("class C { }\n[C] fn f() { }", "TH2195 2:2: 'C' is not an attribute: attributes are classes that implement Attribute, neither abstract nor generic.")]
    [InlineData("struct C: Attribute { }\n[C] fn f() { }", "TH2195 2:2: 'C' is not an attribute: attributes are classes that implement Attribute, neither abstract nor generic.")]
    [InlineData("abstract class C: Attribute { }\n[C] fn f() { }", "TH2195 2:2: 'C' is not an attribute: attributes are classes that implement Attribute, neither abstract nor generic.")]
    [InlineData("class C<T>: Attribute { }\n[C] fn f() { }", "TH2195 2:2: 'C' is not an attribute: attributes are classes that implement Attribute, neither abstract nor generic.")]
    [InlineData("fn g() { }\n[g] fn f() { }", "TH2195 2:2: 'g' is not an attribute: attributes are classes that implement Attribute, neither abstract nor generic.")]
    [InlineData("[Usage(.Field)] class C { }", "TH2195 1:2: 'C' is not an attribute: attributes are classes that implement Attribute, neither abstract nor generic.")]
    [InlineData("[Usage(.Field | .Case)] class C: Attribute { }\n[C] fn f() { }", "TH2196 2:2: [C] cannot go on a function: it goes on cases of enums and fields.")]
    [InlineData("[Test] class C { }", "TH2196 1:2: [Test] cannot go on a class: it goes on functions.")]
    [InlineData("[Flags] class C { }", "TH2196 1:2: [Flags] cannot go on a class: it goes on enums.")]
    [InlineData("fn f() { [Test] let _a = 1 }", "TH2196 1:11: [Test] cannot go on a local variable: it goes on functions.")]
    [InlineData("class C: Attribute { }\n[C, C] fn f() { }", "TH2197 2:5: [C] is here twice, and it is not one that can repeat.")]
    [InlineData("[Test]\n[Test] fn f() { }", "TH2197 2:2: [Test] is here twice, and it is not one that can repeat.")]
    [InlineData("fn g() -> int => 1\nclass C: Attribute { constructor(n: int) { } }\n[C(g())] fn f() { }", "TH2198 3:4: The arguments of an attribute are kept as data: write a constant, a string, a case of an enum, a type, or a list of them.")]
    [InlineData("fn g() -> int => 1\nclass C: Attribute { constructor(n: int[]) { } }\n[C([1, g()])] fn f() { }", "TH2198 3:8: The arguments of an attribute are kept as data: write a constant, a string, a case of an enum, a type, or a list of them.")]
    [InlineData("[Test(1)] fn f() { }", "TH2199 1:2: [Test] takes no arguments.")]
    [InlineData("[Obsolete(1)] fn f() { }", "TH2199 1:2: [Obsolete] takes a text between quotes, its message, or nothing.")]
    [InlineData("class C { [FormerlyNamed] var a: int = 1 }", "TH2199 1:12: [FormerlyNamed] takes a text between quotes, its name.")]
    [InlineData("[Usage(many: 1)] class C: Attribute { }", "TH2199 1:8: [Usage] takes where the attribute goes, as .Field | .Property, and 'many' and 'keep', true or false.")]
    [InlineData("[Suppress(\"nothing\")] fn f() { }", "TH2200 1:2: There is no warning named 'nothing'.")]
    [InlineData("[Usage(.Fields)] class C: Attribute { }", "TH2201 1:8: '.Fields' is not something that an attribute can go on: Module, Class, Struct, Interface, Enum, Case, Field, Property, Function, Constructor, Event, Global, Constant, Parameter or Type.")]
    [InlineData("[Inline] fn f() { }", "TH4001-later")]
    [InlineData("[Nothing] fn f() { }", "TH2001-name")]
    public void MistakesAreSaid(string source, string message)
    {
        string[] found = [.. Compilation.Create(SourceText.From(source, "a.thrud")).Emit().Diagnostics.Select(d => $"{d.Code} {d.Position}: {d.Message}")];
        if (message.Contains("-later", StringComparison.Ordinal))
        {
            Assert.Contains("[Inline]", Assert.Single(found), StringComparison.Ordinal);
        }
        else if (message.Contains("-name", StringComparison.Ordinal))
        {
            Assert.Contains("Nothing", Assert.Single(found), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal([message], found);
        }
    }

    [Theory]
    [InlineData("class C: Attribute { constructor(n: int) { } }\n[C] fn f() { }", "TH2020")]
    [InlineData("class C: Attribute { constructor(n: int) { } }\n[C(\"a\")] fn f() { }", "TH2008")]
    [InlineData("class C: Attribute { private constructor() { } }\n[C] fn f() { }", "TH2043")]
    [InlineData("[Test] extend int { fn f() { } }", "TH2196")]
    [InlineData("fn f() { }\n[module: Test] fn g() { }", "TH1016")]
    [InlineData("[Test]\n[module: Test] fn g() { }", "TH1016")]
    public void ArgumentsAreThoseOfItsConstructor(string source, string code) =>
        Assert.Contains(code, Compilation.Create(SourceText.From(source, "a.thrud")).Emit().Diagnostics.Select(d => d.Code));

    private const string Old = """
        [Obsolete("use New")] class Old { constructor() { }; static fn make() -> int => 1 }
        class Has {
            constructor() { }
            [Obsolete] constructor(n: int) { }
            [Obsolete] var field: int = 1
            [Obsolete] prop prop_: int { get; set } = 1
            [Obsolete] fn method() { }
            [Obsolete] static fn shared() { }
            [Obsolete] static var stored: int = 1
            [Obsolete] event raised()
        }
        enum Color { [Obsolete] Red, Green }
        [Obsolete] fn called() { }
        [Obsolete] fn generic<T>(_x: T) { }
        [Obsolete] var global: int = 1
        [Obsolete] const Const = 1
        [Obsolete] event happened()
        [Obsolete] class Box<T> { }

        """;

    [Theory]
    [InlineData("fn f(_o: Old) { }", "'Old' is obsolete: use New")]
    [InlineData("fn f() { let _o = Old() }", "'Old' is obsolete: use New")]
    [InlineData("fn f(_o: List<Old>) { }", "'Old' is obsolete: use New")]
    [InlineData("class D: Old { }", "'Old' is obsolete: use New")]
    [InlineData("fn f() -> int => Old.make()", "'Old' is obsolete: use New")]
    [InlineData("fn f(o: any) -> bool => o is Old", "'Old' is obsolete: use New")]
    [InlineData("fn f() { let _h = Has(1) }", "'Has.constructor' is obsolete.")]
    [InlineData("fn f(h: Has) -> int => h.field", "'field' is obsolete.")]
    [InlineData("fn f(h: Has) { h.field = 2 }", "'field' is obsolete.")]
    [InlineData("fn f(h: Has) { h.field += 2 }", "'field' is obsolete.")]
    [InlineData("fn f(h: Has) -> int => h.prop_", "'prop_' is obsolete.")]
    [InlineData("fn f(h: Has) { h.prop_ = 2 }", "'prop_' is obsolete.")]
    [InlineData("fn f(h: Has) { h.method() }", "'method' is obsolete.")]
    [InlineData("fn f(h: Has) { let _m = h.method }", "'method' is obsolete.")]
    [InlineData("fn f(h: Has?) { h?.method() }", "'method' is obsolete.")]
    [InlineData("fn f() { Has.shared() }", "'shared' is obsolete.")]
    [InlineData("fn f() -> int => Has.stored", "'stored' is obsolete.")]
    [InlineData("fn f(h: Has) { h.raised += () => { } }", "'raised' is obsolete.")]
    [InlineData("fn f() -> Color => Color.Red", "'Red' is obsolete.")]
    [InlineData("fn f() -> Color => .Red", "'Red' is obsolete.")]
    [InlineData("fn f() { called() }", "'called' is obsolete.")]
    [InlineData("fn f() { let _c = called }", "'called' is obsolete.")]
    [InlineData("fn f() { generic(1); }", "'generic' is obsolete.")]
    [InlineData("fn f() -> int => global", "'global' is obsolete.")]
    [InlineData("fn f() { global = 3 }", "'global' is obsolete.")]
    [InlineData("fn f() -> int => Const", "'Const' is obsolete.")]
    [InlineData("fn f() { happened() }", "'happened' is obsolete.")]
    [InlineData("fn f() { happened += () => { } }", "'happened' is obsolete.")]
    [InlineData("fn f(_b: Box<int>) { }", "'Box' is obsolete.")]
    [InlineData("fn f() { let _b = Box<int>() }", "'Box' is obsolete.")]
    [InlineData("fn f<T>(_x: T) { called() }\nfn g() { f(1); f(\"\") }", "'called' is obsolete.")]
    public void UsingSomethingObsoleteIsAWarning(string source, string message)
    {
        CompileResult result = CompiledScript.Compile(Old + source);
        Assert.Equal([message], result.Diagnostics.Select(d => d.Message));
        Assert.Equal("TH9014", result.Diagnostics[0].Code);
        Assert.True(result.Success);
    }

    [Theory]
    [InlineData("field")]
    [InlineData("this.field")]
    [InlineData("field = 1")]
    [InlineData("size")]
    [InlineData("size = 1")]
    [InlineData("method()")]
    [InlineData("this.method()")]
    [InlineData("shared()")]
    [InlineData("C.shared()")]
    [InlineData("stored")]
    [InlineData("stored = 2")]
    [InlineData("raised()")]
    [InlineData("this.raised()")]
    [InlineData("raised += () => { }")]
    [InlineData("this.raised += () => { }")]
    public void TheTypeItselfIsWarnedToo(string use)
    {
        string source = $"class C {{ [Obsolete] var field: int = 1; [Obsolete] prop size: int {{ get; set }} = 1; [Obsolete] fn method() {{ }}; [Obsolete] static fn shared() {{ }}; [Obsolete] static var stored: int = 1; [Obsolete] event raised()\nfn f() {{ {(use.Contains('=', StringComparison.Ordinal) || use.Contains('(', StringComparison.Ordinal) ? use : $"let _x = {use}")} }} }}";
        Assert.Equal(["TH9014"], CompiledScript.Codes(source));
    }

    [Theory]
    [InlineData("[Obsolete] fn f(_o: Old) { called() }")]
    [InlineData("[Obsolete] class G { fn f(_o: Old) { called() } }")]
    [InlineData("[Suppress(\"obsolete\")] fn f(_o: Old) { called() }")]
    [InlineData("fn f(c: Color) -> int => match c { case .Red => 1\n case .Green => 2 }")]
    [InlineData("class Has2 { fn f() -> Color => Color.Green }")]
    public void ItIsNoneInCodeThatIsToo(string source) => Assert.Empty(Found(Old + source));

    /// <summary>Only what is chosen is used: the other overloads, and the other accessor, say nothing.</summary>
    [Theory]
    [InlineData("free(\"\")", 0)]
    [InlineData("free(1)", 1)]
    [InlineData("c.m(\"\")", 0)]
    [InlineData("c.m(1)", 1)]
    [InlineData("C.s(\"\")", 0)]
    [InlineData("C.s(1)", 1)]
    [InlineData("let _x = C()", 0)]
    [InlineData("let _x = C(1)", 1)]
    [InlineData("let _x: fn(string) = free", 0)]
    [InlineData("let _x: fn(int) = free", 1)]
    [InlineData("let _x: fn(string) = c.m", 0)]
    [InlineData("let _x: fn(int) = c.m", 1)]
    [InlineData("let _x = c.p", 0)]
    [InlineData("c.p = 1", 1)]
    [InlineData("c.p += 1", 1)]
    [InlineData("let _x = c.q", 0)]
    [InlineData("c.q = 1", 1)]
    [InlineData("let _x = c + c", 1)]
    [InlineData("let _x = c[0]", 1)]
    [InlineData("let _x = 1.twice()", 1)]
    [InlineData("each(() => { free(1) })", 1)]
    public void WhatIsNotChosenIsNotUsed(string use, int warnings)
    {
        const string Declared = """
            [Obsolete] fn free(_n: int) { }
            fn free(_s: string) { }
            fn each(f: fn()) { f() }
            fn each(f: fn() -> int) { _ = f() }
            class C {
                constructor() { }
                [Obsolete] constructor(_n: int) { }
                [Obsolete] fn m(_n: int) { }
                fn m(_s: string) { }
                [Obsolete] static fn s(_n: int) { }
                static fn s(_s: string) { }
                prop p: int { get; [Obsolete] set } = 1
                prop q: int { get => 1; [Obsolete] set { } }
                [Obsolete] operator +(a: C, _b: C) -> C => a
                [Obsolete] prop this[i: int]: int => i
            }
            extend int { [Obsolete] readonly fn twice() -> int => this * 2 }

            """;
        Assert.Equal(Enumerable.Repeat("TH9014", warnings), CompiledScript.Codes($"{Declared}fn t(c: C) {{ {use} }}").Where(c => c != "TH9003"));
    }

    private const string Must = """
        [MustUse] fn f() -> int => 1
        class C { [MustUse] fn m() -> int => 1; [MustUse] fn over(_n: int) -> int => 1; fn over(_s: string) -> int => 1 }

        """;

    [Theory]
    [InlineData("fn t() { f() }", "TH9015 4:10: The result of 'f' must be used.")]
    [InlineData("fn t(c: C) { c.m() }", "TH9015 4:14: The result of 'm' must be used.")]
    [InlineData("fn t(c: C?) { c?.m() }", "TH9015 4:15: The result of 'm' must be used.")]
    [InlineData("fn t(c: C) { c.over(1); c.over(\"\") }", "TH9015 4:14: The result of 'over' must be used.")]
    [InlineData("fn t(c: C) -> int { let a = c.m(); _ = f(); return a + f() }", null)]
    [InlineData("[Suppress(\"must-use\")] fn t() { f() }", null)]
    public void TheResultOfOneMustBeUsed(string source, string? message) =>
        Assert.Equal(message is null ? [] : [message], Found(Must + source));

    [Fact]
    public void SuppressSilencesOneWarningWhereItIs()
    {
        const string Bad = "fn a(n: int) { n + 1 }\n[Suppress(\"unused-value\")] fn b(n: int) { n + 1; return; n + 2 }";
        Assert.Equal(["TH9003", "TH9002"], CompiledScript.Codes(Bad));
        Assert.Equal(["TH9002"], Compilation.Create(SourceText.From("[module: Suppress(\"unused-value\")]\n" + Bad, "a.thrud")).Emit().Diagnostics.Select(d => d.Code));
        Assert.Equal(["TH9007"], CompiledScript.Codes("interface I { }\nstruct S: I { }\nfn f(s: S) { [Suppress(\"boxing\")] let _a: I = s; let _b: I = s }"));
    }

    [Fact]
    public void EveryWarningHasANameOfItsOwn()
    {
        string?[] names = [.. Codes.All.Where(d => d.Severity == DiagnosticSeverity.Warning).Select(d => d.Name)];
        Assert.All(names, n => Assert.Matches("^[a-z]+(-[a-z]+)*$", n));
        Assert.Equal(names.Length, names.Distinct().Count());
        Assert.All(Codes.All.Where(d => d.Severity == DiagnosticSeverity.Error), d => Assert.Null(d.Name));
    }

    /// <summary>What a host module declares is warned of too.</summary>
    [Fact]
    public void ThoseOfAHostModuleAreRead()
    {
        CompileResult result = Compilation.Create(
            [SourceText.From("import game.api.{old, made}\nfn f() { old(); made() }", "a.thrud")],
            [SourceText.From("module game.api\n[Obsolete(\"no\")] public extern fn old()\n[MustUse] public extern fn made() -> int", "game/api.d.thrud")]).Emit();
        Assert.Equal(["TH9014 2:10: 'old' is obsolete: no", "TH9015 2:17: The result of 'made' must be used."], result.Diagnostics.Select(d => $"{d.Code} {d.Position}: {d.Message}"));
    }

    // Between modules.

    private const string Library = """
        module lib
        [Usage(.Function)] public class Mark: Attribute { public constructor(level: int = 2, mode: Mode = .Slow) { } }
        public class Own: Attribute { constructor() { } }
        public enum Mode { Slow, Fast }
        [Obsolete("use two"), Mark]
        public fn one() -> int => 1
        [MustUse,
         Mark(5)] public fn two() -> int => 2
        public class Data { [Obsolete, Tag] public var old: int = 1; [Tag] public var good: int = 1 }
        class Tag: Attribute { }
        [Obsolete("no")] public class Gone<T> { }
        """;

    private static byte[] Built(string source)
    {
        CompileResult result = Compilation.Create([SourceText.From(source, "lib.thrud")], [], [], new CompilationOptions { Metadata = true }).Emit();
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Modules[0].File;
    }

    private static CompileResult Compile(string source, bool isApart, string package = "")
    {
        SourceText text = SourceText.From("module test\n" + source, "test.thrud");
        return isApart
            ? Compilation.Create([text], [], [ModuleReference.From(Built(Library))], new CompilationOptions { Metadata = true, Package = package }).Emit()
            : Compilation.Create(SourceText.From(Library, "lib.thrud"), text).Emit();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnotherModuleSeesThem(bool isApart)
    {
        CompileResult result = Compile("""
            import lib.{Mark, one, two, Data, Gone}
            import lib as l
            [Mark(level: 3)] fn f(d: Data, _g: Gone<int>) -> int { two(); return one() + d.old + d.good }
            [l.Mark(4, .Fast)] fn g() { }
            """, isApart);
        Assert.Equal(["TH9014 4:36", "TH9015 4:56", "TH9014 4:70", "TH9014 4:80"], result.Diagnostics.Select(d => $"{d.Code} {d.Position}"));
        Assert.Equal(
            ["Function f: lib::Mark(level: 3 Int32, mode: lib::Mode.Slow=0)", "Function g: lib::Mark(level: 4 Int32, mode: lib::Mode.Fast=1)"],
            Kept(ThrudModule.Load(result.Modules.Single(m => m.Name == "test").File)));
    }

    [Theory]
    [InlineData("import lib.{Mark}\n[Mark] class C { }", "TH2196")]
    [InlineData("import lib.{Data}\n[Data] class C { }", "TH2195")]
    public void WhatUsageSaysHoldsThereToo(string source, string code)
    {
        Assert.Equal([code], Compile(source, isApart: false).Diagnostics.Select(d => d.Code));
        Assert.Equal([code], Compile(source, isApart: true).Diagnostics.Select(d => d.Code));
    }

    [Fact]
    public void AnInternalConstructorIsNotForOtherPackages()
    {
        const string Source = "import lib.{Own}\n[Own] fn f() { }";
        Assert.Empty(Compile(Source, isApart: true).Diagnostics);
        Assert.Equal(["TH2194"], Compile(Source, isApart: true, package: "other").Diagnostics.Select(d => d.Code));
    }

    /// <summary>The outline has only what says something to others, each line in its place, and gives itself again.</summary>
    [Fact]
    public void TheOutlineLeavesOutTheOthers()
    {
        string outline = ModuleMetadata.Read(Built(Library))!.Outline;
        Assert.DoesNotContain("[Mark", outline, StringComparison.Ordinal);
        Assert.DoesNotContain("Tag]", outline, StringComparison.Ordinal);
        Assert.Contains("[Obsolete(\"use two\")]\npublic fn one", outline, StringComparison.Ordinal);
        Assert.Contains("[MustUse]\npublic fn two", outline, StringComparison.Ordinal);
        Assert.Contains("[Obsolete] public var old", outline, StringComparison.Ordinal);
        CompileResult again = Compilation.Create([SourceText.From(Library, "lib.thrud")], [], [], new CompilationOptions { Metadata = true }).Emit();
        Assert.Equal(outline, ModuleMetadata.Read(again.Modules[0].File)!.Outline);
    }

    /// <summary>The module that uses one is out of date when its constructor changes, as if it called it.</summary>
    [Fact]
    public void AnotherConstructorMakesItOutOfDate()
    {
        byte[] test = Compile("import lib.{Mark}\n[Mark] public fn f() { }", isApart: true).Modules.Single(m => m.Name == "test").File;
        Assert.Equal(Status.Ok, Load(Library));
        Assert.Equal(Status.Ok, Load(Library.Replace("Mark(5)", "Mark(6)", StringComparison.Ordinal)));
        Assert.Equal(Status.Ok, Load(Library.Replace("[Usage(.Function)] public class Mark", "[Usage(.Function | .Type), Obsolete] public class Mark", StringComparison.Ordinal)));
        Assert.Throws<ModuleLoadException>(() => Load(Library.Replace("level: int = 2", "level: int = 3", StringComparison.Ordinal)));

        Status Load(string library)
        {
            CompileResult result = Compilation.Create([SourceText.From(library, "lib.thrud")], [], [], new CompilationOptions { Metadata = true }).Emit();
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions());
            return instance.Load(ThrudModule.Load(result.Modules[0].File), ThrudModule.Load(test));
        }
    }

    // The file.

    [Fact]
    public void DamagedAttributesAreFoundWhenTheyAreRead()
    {
        byte[] file = Compilation.Create(SourceText.From(Classes + "[Author(\"a\")] class P { [Range(0)] var hp: float = 1 }\nclass L: Attribute { constructor(n: List<Mode?>) { } }\n[L([.Fast, null])] fn f() { }", "a.thrud")).Emit().Modules[0].File;
        Assert.Equal(3, ThrudModule.Load(file).Attributes.Count);

        // The last section, whose place the header has after the others.
        int start = BitConverter.ToInt32(file, 8 + (7 * 8)), size = BitConverter.ToInt32(file, 8 + (7 * 8) + 4);
        Assert.Equal(file.Length, start + size);
        int refused = 0;
        for (int i = start; i < start + size; i++)
        {
            foreach (byte change in (byte[])[1, 0x80, 0xFF])
            {
                byte[] damaged = [.. file];
                damaged[i] ^= change;
                using ThrudModule module = ThrudModule.Load(damaged);
                try
                {
                    _ = module.Attributes.Count;
                }
                catch (InvalidModuleException)
                {
                    refused++;
                }
            }
        }

        Assert.True(refused > size, $"{refused} of {size}");
        BitConverter.GetBytes(size - 1).CopyTo(file, 8 + (7 * 8) + 4);
        using ThrudModule shorter = ThrudModule.Load(file);
        Assert.Throws<InvalidModuleException>(() => shorter.Attributes);
    }
}
