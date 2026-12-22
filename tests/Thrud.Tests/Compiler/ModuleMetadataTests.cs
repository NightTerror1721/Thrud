using Thrud.Compiler;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>What the files of modules say to those compiled against them, and which files are out of date.</summary>
public sealed class ModuleMetadataTests
{
    private static readonly CompilationOptions s_options = new() { Metadata = true };

    // The outline.

    [Theory]
    [InlineData("fn f(a: int) -> int {\n  let b = a\n  return b\n}\nfn g() => 1", "module m\nfn f(a: int) -> int { }\n\n\n\nfn g() { }")]
    [InlineData("/// Doc.\nlet x: int = 4 // four\nvar y = 5\nconst Z = 6 + 1", "module m\n\nlet x: int = 0\nvar y = 5\nconst Z = 6 + 1")]
    [InlineData("fn id<T>(x: T) -> T { return x } // same", "module m\nfn id<T>(x: T) -> T { return x }")]
    [InlineData("class C {\n  var n: int = two()\n  static var s: int = 3\n  constructor(a: int) { n = a }\n  fn f() { n = 1 }\n}\nfn two() -> int => 2", "module m\nclass C {\nvar n: int = two()\nstatic var s: int = 0\nconstructor(a: int) { }\nfn f() { }\n}\nfn two() -> int { }")]
    [InlineData("class C { prop p: int { get => field; set { field = value } } = 1; prop q: int => 4 }", "module m\nclass C { prop p: int { get => field; set => (field) } = 1; prop q: int => 0 }")]
    [InlineData("interface I { fn f() -> int => 1; fn g() }", "module m\ninterface I { fn f() -> int => 1; fn g() }")]
    [InlineData("\nenum E: u8 { A = 1, B }", "module m\n\nenum E: u8 { A = 1, B }")]
    public void TheOutlineHasTheDeclarations(string source, string outline)
    {
        ModuleMetadata metadata = ModuleMetadata.Read(Emit([Source("m", source)])[0].File)!;
        Assert.Equal(outline, Trim(metadata.Outline));
        Assert.Equal("m.thrud", metadata.SourcePath);

        // Where the spaces go does not matter, but the lines do.
        static string Trim(string text) => string.Join('\n', text.Split('\n').Select(l => l.Trim())).TrimEnd('\n');
    }

    [Fact]
    public void ImportsThatOnlyBodiesNeedAreLeftOut()
    {
        CompiledModule[] modules = Emit([Source("inner", "fn one() -> int => 1"), Source("middle", "import inner\nfn two() -> int => inner.one() + 1")]);
        Assert.DoesNotContain("import", ModuleMetadata.Read(modules[1].File)!.Outline, StringComparison.Ordinal);

        // So the file of 'inner' is not needed to compile, only to run.
        CompiledModule test = Emit([Source("test", "import middle\npublic fn run() -> int => middle.two()")], modules[1])[0];
        Assert.Equal(2, Run(modules[0], modules[1], test));
    }

    [Fact]
    public void AFileWithoutMetadataIsNotAReference()
    {
        byte[] file = Compilation.Create([Source("m", "fn f() { }")]).Emit().Modules[0].File;
        Assert.Null(ModuleMetadata.Read(file));
        Assert.Throws<InvalidModuleException>(() => ModuleReference.From(file));
    }

    [Fact]
    public void DamagedMetadataIsAnError()
    {
        byte[] file = Emit([Source("m", "class C<T> { let x: T; constructor(x: T) { this.x = x } }\nclass Open { constructor() { f() }; virtual fn f() { } }\nfn call(f: fn()) { f() }")])[0].File;
        var random = new Random(5);
        for (int i = 0; i < 2000; i++)
        {
            byte[] damaged = i % 2 == 0 ? file[..random.Next(file.Length)] : [.. file];
            if (i % 2 == 1)
            {
                damaged[random.Next(file.Length)] = (byte)random.Next(256);
            }

            try
            {
                ModuleMetadata.Read(damaged);
                using ThrudModule _ = ThrudModule.Load(damaged);
            }
            catch (InvalidModuleException)
            {
            }
        }
    }

    // Files out of date.

    [Theory]
    [InlineData("const N = 4", "const N = 5", "other.N")]
    [InlineData("const N = M\nprivate const M = 4", "const N = M\nprivate const M = 5", "other.N")]
    [InlineData("enum E { A = 1, B = 2 }", "enum E { A = 1, B = 3 }", "int(other.E.B)")]
    [InlineData("fn f(a: int = 1) -> int => a", "fn f(a: int = 2) -> int => a", "other.f()")]
    [InlineData("fn f() -> int => 1", "fn f() -> i64 => 1", "int(other.f())")]
    [InlineData("fn f<T>(x: T) -> T => x", "fn f<T>(x: T) -> T { return x }", "other.f(3)")]
    [InlineData("fn f<T>(x: T) -> int => g(x)\nprivate fn g<T>(x: T) -> int => 1", "fn f<T>(x: T) -> int => g(x)\nprivate fn g<T>(x: T) -> int => 2", "other.f(3)")]
    [InlineData("class C<T> { fn f() -> int => 1 }", "class C<T> { fn f() -> int => 2 }", "other.C<int>().f()")]
    [InlineData("struct P { let x: int; let y: int }", "struct P { let y: int; let x: int }", "other.P(x: 1, y: 2).x")]
    [InlineData("struct P { let x: int = 1 }", "struct P { let x: int = 2 }", "other.P().x")]
    [InlineData("class C { var a: int = 1 }", "class C { var b: int = 1; var a: int = 1 }", "other.C().a")]
    [InlineData("class C { virtual fn a() -> int => 1; virtual fn b() -> int => 2 }", "class C { virtual fn b() -> int => 2; virtual fn a() -> int => 1 }", "other.C().a()")]
    [InlineData("class A { var x: int = 1 }\nclass B: A { }", "class A { var y: int = 1; var x: int = 1 }\nclass B: A { }", "other.B().x")]
    [InlineData("let x: int = 1", "let x: i64 = 1", "int(other.x)")]
    [InlineData("class A { let n: int; constructor(k: int) { n = k }; virtual fn v() { } }", "class A { let n: int; constructor(k: int) { n = k; v() }; virtual fn v() { } }", "B().n\nclass B: other.A { constructor(): super(1) { } }")]
    [InlineData("fn f(g: fn() -> int) -> int => 1", "fn f(g: fn() -> int) -> int => g()", "other.f(() => 2)")]
    [InlineData("fn f(x: f64 = 1.5) -> f64 => x", "fn f(x: f64 = 2.5) -> f64 => x", "int(other.f())")]
    [InlineData("class C { prop p: int { get => field; set => field = value } = 1 }", "class C { prop p: int { get => field + 1; set => field = value } = 1 }", "other.C().p")]
    [InlineData("struct C { prop p: int { get => field } = 1 }", "struct C { prop p: int { get => field + 1 } = 1 }", "other.C().p")]
    [InlineData("class C { static prop p: int { get; set } = 1 }", "class C { static prop p: int { get => field + 1; set => field = value } = 1 }", "other.C.p")]
    [InlineData("class C { static prop p: int { get => field + 1; set => field = value } = 1 }", "class C { static prop p: int { get; set } = 1 }", "other.C.p")]
    [InlineData("extend List<T> { fn f() -> int => 1 }", "extend List<T> { fn f() -> int => 2 }", "[1, 2].f()")]
    [InlineData("interface I { fn f() -> int => 1 }", "interface I { fn f() -> int => 2 }", "f(C())\nfn f(x: other.I) -> int => x.f()\nclass C: other.I { }")]
    public void AFileOutOfDateDoesNotLoad(string before, string after, string body)
    {
        (CompiledModule old, CompiledModule changed, CompiledModule test) = Change(before, after, body);
        Run(old, test);
        var error = Assert.Throws<ModuleLoadException>(() => Run(changed, test));
        Assert.Contains("compile", error.Message, StringComparison.Ordinal);

        // Compiled again, it does.
        Run(changed, Emit([Source("test", Test(body))], changed)[0]);
    }

    [Theory]
    [InlineData("fn f() -> int => 1", "fn f() -> int { return 2 }", "other.f()", 2)]
    [InlineData("fn f() -> int => 1", "fn g() -> int => 5\nfn f() -> int => 2", "other.f()", 2)]
    [InlineData("var x: int = 1", "// More.\nvar x: int = 2", "other.x", 2)]
    [InlineData("const N = 4\nconst K = 1", "const N = 4\nconst K = 2", "other.N", 4)]
    [InlineData("class C { fn f() -> int => 1 }", "class C { fn g() -> int => 1; fn f() -> int => 2 }", "other.C().f()", 2)]
    [InlineData("fn f<T>(x: T) -> T => x\nfn g<T>(x: T) -> int => 1", "fn f<T>(x: T)   -> T => x // Same.\nfn g<T>(x: T) -> int => 2", "other.f(3)", 3)]
    [InlineData("class A { var n: int = 1 }\nclass B { var n: int = 1 }", "class A { var n: int = 1 }\nclass C { var k: int = 1 }", "other.A().n", 1)]
    public void AChangeThatOthersDoNotSeeKeepsTheirFiles(string before, string after, string body, int expected)
    {
        (_, CompiledModule changed, CompiledModule test) = Change(before, after, body);
        Assert.Equal(expected, Run(changed, test));
    }

    [Theory]
    [InlineData("class C { fn get() -> base.P => base.P(1, 2) }", "other.C().get().x")]
    [InlineData("struct C { let p: base.P = base.P(1, 2) }", "other.C().p.x")]
    [InlineData("class C { fn all() -> List<base.P> => [base.P(1, 2)] }\nfn c() -> C => C()", "other.c().all()[0].x")]
    [InlineData("public import base.{P as Q}", "other.Q(1, 2).x")]
    public void ATypeThatAnotherModuleGivesIsADependencyToo(string other, string body)
    {
        // The test never names 'base': what it has of P comes through 'other'.
        CompiledModule[] first = Emit([Source("base", "struct P { let x: int; let y: int }"), Source("other", "import base\n" + other)]);
        CompiledModule[] second = Emit([Source("base", "struct P { let y: int; let x: int }"), Source("other", "import base\n" + other)]);
        CompiledModule test = Emit([Source("test", Test(body))], first)[0];
        Assert.Equal(1, Run([.. first, test]));
        string error = Assert.Throws<ModuleLoadException>(() => Run([.. second, test])).Message;
        Assert.Contains("'P'", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("const N = 1", "const N = 2", "import base.{N as M}\nconst K = M", "other.K")]
    [InlineData("const N = 1", "const N = 2", "import base as b\nconst K = b.N", "other.K")]
    [InlineData("struct P { let x: int = 1 }", "struct P { let x: int = 2 }", "import base.{P as Q}\nfn f<T>(t: T) -> int => Q().x", "other.f(1)")]
    [InlineData("struct P { let x: int = 1; let y: int = 5 }", "struct P { let y: int = 5; let x: int = 1 }", "import base.{P as Q}\nfn get() -> Q => Q()", "other.get().x")]
    public void NamesThatAnImportChangesLeadToTheirDeclarations(string before, string after, string other, string body)
    {
        CompiledModule[] first = Emit([Source("base", before), Source("other", other)]), second = Emit([Source("base", after), Source("other", other)]);
        CompiledModule test = Emit([Source("test", Test(body))], first)[0];
        Assert.Equal(1, Run([.. first, test]));
        Assert.Throws<ModuleLoadException>(() => Run([.. second, test]));
    }

    [Fact]
    public void AnImportPassedOnThatChangesIsADependency()
    {
        const string Base = "struct A { let x: int = 1 }\nstruct B { let x: int = 2 }";
        CompiledModule[] first = Emit([Source("base", Base), Source("other", "public import base.{A as Q}")]), second = Emit([Source("base", Base), Source("other", "public import base.{B as Q}")]);
        CompiledModule test = Emit([Source("test", Test("other.Q().x"))], first)[0];
        Assert.Equal(1, Run([.. first, test]));
        Assert.Throws<ModuleLoadException>(() => Run([.. second, test]));
    }

    [Fact]
    public void FilesOfTheSameCompilationAreCheckedToo()
    {
        CompiledModule[] first = Emit([Source("other", "const N = 4"), Source("test", Test("other.N"))]), second = Emit([Source("other", "const N = 5"), Source("test", Test("other.N"))]);
        Assert.Equal(4, Run(first));
        Assert.Throws<ModuleLoadException>(() => Run(second[0], first[1]));
    }

    // References.

    [Fact]
    public void AReferenceOutOfDateIsAnError()
    {
        CompiledModule[] old = Emit([Source("base", "class A { }"), Source("other", "import base\nclass B: base.A { }")]);
        CompiledModule changed = Emit([Source("base", "class C { }")])[0];
        CompileResult result = Compile([Source("test", Test("0\nclass D: other.B { }"))], changed, old[1]);
        Assert.Equal(["TH2192"], result.Diagnostics.Select(d => d.Code));
        Assert.Contains("'other'", result.Diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Equal("test.thrud", result.Diagnostics[0].Source.Path);
        Assert.Equal(["TH2192"], Compile([Source("test", Test("0"))], old[1]).Diagnostics.Where(d => d.Severity == Thrud.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code));
    }

    [Fact]
    public void AModuleCannotImportOneThatImportsIt()
    {
        CompiledModule[] modules = Emit([Source("other", "import test\nfn f(x: test.C) { }"), Source("test", "import other as _o\nclass C { }")]);
        Assert.Equal(["TH2193"], Compile([Source("test", "import other as _o\nclass C { }")], modules.Single(m => m.Name == "other")).Diagnostics.Select(d => d.Code));
    }

    [Fact]
    public void ASourceTakesThePlaceOfAReference()
    {
        CompiledModule old = Emit([Source("other", "fn f() -> int => 1")])[0];
        CompiledModule[] modules = Emit([Source("other", "fn f() -> int => 2"), Source("test", Test("other.f()"))], old);
        Assert.Equal(2, Run(modules));
    }

    [Fact]
    public void ReferencesAreReadOnceForManyCompilations()
    {
        CompiledModule other = Emit([Source("other", "class Box<T> { let x: T; constructor(x: T) { this.x = x } }\nfn f<T>(x: T) -> Box<T> => Box(x)")])[0];
        ModuleReference reference = ModuleReference.From(other.File);
        byte[]? first = null;
        for (int i = 0; i < 3; i++)
        {
            CompileResult result = Compilation.Create([Source("test", Test("other.f(3).x"))], [], [reference], s_options).Emit();
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            first ??= result.Modules[0].File;
            Assert.Equal(first, result.Modules[0].File);
        }
    }

    [Fact]
    public void AnOpenConstructorIsKnownFromTheFile()
    {
        // The constructor of A calls a method that B gives, before B has its fields.
        CompiledModule other = Emit([Source("other", "class A { constructor() { f() }; virtual fn f() { } }")])[0];
        const string Text = "class B: other.A { let n: int; constructor(k: int): super() { n = k }; override fn f() { } }";
        string[] together = [.. Compilation.Create([Source("other", "class A { constructor() { f() }; virtual fn f() { } }"), Source("test", Test("0\n" + Text))]).Emit().Diagnostics.Select(d => d.ToString())];
        Assert.NotEmpty(together);
        Assert.Equal(together, Compile([Source("test", Test("0\n" + Text))], other).Diagnostics.Select(d => d.ToString()));
    }

    // Initial values: what code of a reference can run is only known from its file.

    [Theory]
    [InlineData("fn call(f: fn() -> int) -> int => f()", "let a: int = other.call(() => b)\nlet b: int = seven()", 77)]
    [InlineData("class Base { virtual fn f() -> int => 1 }\nfn call(x: Base) -> int => x.f()", "let a: int = other.call(Own())\nlet b: int = seven()\nclass Own: other.Base { override fn f() -> int => b }", 77)]
    [InlineData("interface I { fn f() -> int }\nfn call(x: I) -> int => x.f()", "let a: int = other.call(Own())\nlet b: int = seven()\nclass Own: other.I { fn f() -> int => b }", 77)]
    [InlineData("fn call(f: fn() -> int) -> int => second(f)\nprivate fn second(f: fn() -> int) -> int => f()", "let a: int = other.call(() => b)\nlet b: int = seven()", 77)]
    public void InitialValuesAreInOrderThroughAReference(string other, string values, int expected)
    {
        string test = $"import other\n{values}\nfn seven() -> int => 7\npublic fn run() -> int => a * 10 + b";
        CompiledModule reference = Emit([Source("other", other)])[0];
        Assert.Equal(expected, Run(Compilation.Create([Source("other", other), Source("test", test)]).Emit().Modules));
        Assert.Equal(expected, Run(reference, Emit([Source("test", test)], reference)[0]));
    }

    private static SourceText Source(string name, string text) => SourceText.From($"module {name}\n{text}", name + ".thrud");

    private static string Test(string body) => "import other\npublic fn run() -> int => " + body;

    private static CompileResult Compile(SourceText[] sources, params CompiledModule[] references) =>
        Compilation.Create(sources, [], references.Select(r => ModuleReference.From(r.File)), s_options).Emit();

    private static CompiledModule[] Emit(SourceText[] sources, params CompiledModule[] references)
    {
        CompileResult result = Compile(sources, references);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return [.. result.Modules];
    }

    private static (CompiledModule Old, CompiledModule Changed, CompiledModule Test) Change(string before, string after, string body)
    {
        CompiledModule old = Emit([Source("other", before)])[0];
        return (old, Emit([Source("other", after)])[0], Emit([Source("test", Test(body))], old)[0]);
    }

    private static int Run(params IReadOnlyList<CompiledModule> modules)
    {
        using Instance instance = Backends.CreateInstance();
        Assert.Equal(Status.Ok, instance.Load([.. modules.Select(m => ThrudModule.Load(m.File))]));
        var results = new ulong[1];
        Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("test", "run"), [], results));
        return (int)results[0];
    }
}
