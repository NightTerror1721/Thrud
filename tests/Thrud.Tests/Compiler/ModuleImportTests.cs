using Thrud.Compiler;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Scripts that import each other. The module under test is <c>test</c>; the others are given with their names.</summary>
public sealed class ModuleImportTests
{
    private const string Items = """
        const Base = 10
        const Rate: float = 0.5
        var stock = 3
        let label: string = "sword" + "s"
        var counts: (int, i64) = (1, 2)
        fn price(level: int) -> int => Base * level
        fn price(name: string) -> int => name.byteLength
        fn half(x: float) -> float => x * Rate
        fn swap(ref a: int, ref b: int) { let t = a; a = b; b = t }
        fn sum(params xs: Span<int>) -> int { var s = 0; for x in xs { s += x }; return s }
        fn rename(name: string) -> string { kept = name; return name + "!" }
        var kept: string = ""
        fn apply(f: fn(int) -> int, x: int) -> int => f(x)
        fn twice() -> fn(int) -> int { var calls = 0; return (x: int) => { calls += 1; return x * 2 + calls } }
        fn fail(x: int) -> int { if x > 1 { throw Exception("too many") }; return x }
        fn optional(x: int?) -> int => x ?? -1
        private fn secret() -> int => 1
        private const Hidden = 2
        """;

    [Theory]
    [InlineData("import shop.items", "items.price(4)", 40)]
    [InlineData("import shop.items as it", "it.price(4) + it.Base", 50)]
    [InlineData("import shop.items.{price, Base as B}", "price(2) + B + price(\"four\")", 34)]
    [InlineData("import shop.items.{price as cost}", "cost(level: 3)", 30)]
    [InlineData("import shop.items", "{ items.stock += 2; items.stock++; return items.stock }", 6)]
    [InlineData("import shop.items.{stock}", "{ stock = 7; stock -= 1; return stock }", 6)]
    [InlineData("import shop.items", "items.label.byteLength", 6)]
    [InlineData("import shop.items", "{ items.counts.0 = 5; items.counts.1 += 1; let (a, b) = items.counts; return a * 10 + int(b) }", 53)]
    [InlineData("import shop.items.{counts}", "{ counts = (4, 6); return counts.0 + int(counts.1) }", 10)]
    [InlineData("import shop.items.{half}", "int(half(9.0) * 10.0)", 45)]
    [InlineData("import shop.items", "{ var a = 1; var b = 2; items.swap(ref a, ref b); return a * 10 + b }", 21)]
    [InlineData("import shop.items", "{ var a = 9; items.swap(ref a, ref items.stock); return a * 10 + items.stock }", 39)]
    [InlineData("import shop.items.{sum}", "sum(1, 2, 3) + sum()", 6)]
    [InlineData("import shop.items", "{ let s = items.rename(\"axe\"); return s.byteLength * 10 + items.kept.byteLength }", 43)]
    [InlineData("import shop.items", "{ items.kept = \"old\" + \"er\"; let s = items.rename(items.kept); return s.byteLength + items.kept.byteLength }", 11)]
    [InlineData("import shop.items.{kept, rename}", "{ kept = \"a\" + \"b\"; let k = kept; rename(\"other\"); return k.byteLength }", 2)]
    [InlineData("import shop.items", "items.apply(x => x + 1, 4)", 5)]
    [InlineData("import shop.items.{price, apply}", "apply(price, 4)", 40)]
    [InlineData("import shop.items", "{ let f: fn(int) -> int = items.price; return f(3) }", 30)]
    [InlineData("import shop.items", "{ let f = items.twice(); f(1); return f(5) }", 12)]
    [InlineData("import shop.items", "{ try { return items.fail(2) } catch e: Exception { return e.message.byteLength } }", 8)]
    [InlineData("import shop.items.{optional}", "optional(null) + optional(5)", 4)]
    [InlineData("import shop.items.{Base}", "{ var xs: int[Base]; xs[Base - 1] = 3; return xs.length + xs[9] }", 13)]
    [InlineData("import shop.items", "{ let f = () => items.price(items.stock); return f() }", 30)]
    [InlineData("import shop.items", "(items.price)(2)", 20)]
    [InlineData("import shop.items", "{ let items = 4; return items }", 4, true)]
    public void UsesWhatAnotherModuleOffers(string import, string body, long expected, bool warns = false)
    {
        CompileResult result = Compile(import + "\npublic fn run() -> int " + (body.StartsWith('{') ? body : "=> " + body), ("shop.items", Items));
        Assert.Equal(warns ? ["TH9013"] : [], result.Diagnostics.Select(d => d.Code).Where(c => c is not "TH9002").ToArray());
        using var script = new CompiledScript(result);
        int before = script.Instance.LiveBlocks;
        Assert.Equal(expected, (int)script.Call("run"));
        if (!body.Contains("+=", StringComparison.Ordinal) && !body.Contains("ref items.stock", StringComparison.Ordinal))
        {
            // Again, with the variables as they were left.
            Assert.Equal(expected, (int)script.Call("run"));
        }

        Assert.InRange(script.Instance.LiveBlocks, before - 2, before + 2);
    }

    [Theory]
    [InlineData("var big: int[100]", "{ other.big[99] = 3; other.big[70] += 4; var i = 98; other.big[i] = 5; return other.big[99] + other.big[70] + other.big[98] }", 12)]
    [InlineData("var big: (int[100], string, int) = (fill(), \"\", 1)\nfn fill() -> int[100] { var a: int[100]; return a }", "{ other.big.2 = 3; other.big.1 = \"a\" + \"b\"; other.big.0[99] = 4; return other.big.2 + other.big.1.byteLength + other.big.0[99] }", 9)]
    [InlineData("var big: string[100]", "{ other.big[99] = \"ab\" + \"c\"; let s = other.big[99]; other.big[99] = \"\"; return s.byteLength }", 3)]
    [InlineData("const Base = 3\nfn f(x: int = Base * 2, y: int = Base) -> int => x * 10 + y", "other.f() + other.f(y: 1)", 124)]
    [InlineData("var f: fn(int) -> int = x => x * 3", "{ other.f = x => x * 4; return other.f(2) }", 8)]
    [InlineData("var f: (fn(int) -> int)? = null", "{ let n = 5; other.f = x => x * n; let g = other.f; other.f = null; return g != null ? g(2) : 0 }", 10)]
    [InlineData("var text: string? = null", "{ other.text = \"a\" + \"b\"; let t = other.text; other.text = null; return t != null ? t.byteLength : 0 }", 2)]
    [InlineData("var text: string = \"\"\nfn clear() -> int { text = \"\"; return 1 }", "{ other.text = \"a\" + \"b\"; return use(other.text) }\nfn use(s: string) -> int { other.clear(); return s.byteLength }", 2)]
    [InlineData("var text: string = \"\"\nfn clear() -> int { text = \"\"; return 1 }", "{ other.text = \"a\" + \"b\"; let s = other.text; let n = other.clear(); return s.byteLength + n }", 3)]
    [InlineData("var n: i64 = 5\nvar b = true\nvar d: f64 = 1.5\nvar c: u8 = 200", "{ other.n *= 2; other.b = !other.b; other.d += 1.0; other.c += 5; return int(other.n) + (other.b ? 1000 : 0) + int(other.d * 2.0) + int(other.c) }", 220)]
    public void KeepsWhatAnotherModuleHolds(string other, string body, long expected)
    {
        CompileResult result = Compile("import other\npublic fn run() -> int " + (body.StartsWith('{') ? body : "=> " + body), ("other", other));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(expected, (int)script.Call("run"));
    }

    [Fact]
    public void ALocalThatHidesAGlobalIsPassedWithModule()
    {
        Assert.Equal(11, Run("var a = 4\nfn f() -> int => 6\nfn id<T>(x: T) -> T => x\nenum K { X, Y }\npublic fn run() -> int { let a = 1; module.a += 0; return a + module.a + module.id<int>(module.f()) + (module.K.X == K.X ? 0 : 1) }"));
        Assert.Equal(3, Run("public fn run() -> int { let module = \"abc\"; return module.byteLength }"));
    }

    [Fact]
    public void ModulesInACycleSeeEachOther()
    {
        CompileResult result = Compile("""
            import other
            const Limit = other.Step * 5
            var calls = 0
            fn even(n: int) -> bool { calls += 1; return n == 0 || other.odd(n - 1) }
            public fn run() -> int => (even(Limit) ? 100 : 0) + calls + other.seen
            """, ("other", """
            import test.{even, calls, Limit}
            const Step = 2
            const Double = Limit * 2
            let seen: int = Double
            fn odd(n: int) -> bool => n != 0 && even(n - 1) && calls > 0
            """));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(126u, script.Call("run"));
    }

    [Fact]
    public void ConstantsInACycleOfModulesAreAnError() =>
        Assert.Equal(["TH4002"], Codes("import b\nconst A = b.B", ("b", "import test\nconst B = test.A")).Distinct());

    [Fact]
    public void ModulesAreInTheOrderOfTheirImports()
    {
        string[] Order(params (string Name, string Text)[] modules)
        {
            CompileResult result = Compilation.Create(modules.Select(m => SourceText.From($"module {m.Name}\n{m.Text}", m.Name + ".thrud"))).Emit();
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            return [.. result.Modules.Select(m => m.Name)];
        }

        Assert.Equal(["b", "z", "a"], Order(("a", "public import z"), ("z", ""), ("b", "")));
        Assert.Equal(["d", "b", "c", "a"], Order(("a", "public import b"), ("c", "public import b"), ("b", "public import c\npublic import d"), ("d", "")));
        Assert.Equal(["x", "y", "z"], Order(("z", ""), ("x", ""), ("y", "")));
    }

    [Fact]
    public void ValuesOfOtherModulesAreSetBefore()
    {
        // 'a' is before 'z' by name, but needs it.
        CompileResult result = Compile("import a.{text}\npublic fn run() -> int => text.byteLength",
            ("a", "import z\nlet text: string = z.word + \"!\""), ("z", "let word: string = \"ab\" + \"c\""));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(4u, script.Call("run"));
    }

    [Theory]
    [InlineData("import front", "front.f() + front.N", 12)]
    [InlineData("import front.{f, N as M}", "f() + M", 12)]
    [InlineData("import front", "front.back.f() + front.b.N", 12)]
    [InlineData("import front.{b}", "b.f() + b.N", 12)]
    public void PublicImportsAreOfferedAgain(string import, string body, long expected)
    {
        CompileResult result = Compile(import + "\npublic fn run() -> int => " + body,
            ("front", "public import back.{f, N}\npublic import back\npublic import back as b"), ("back", "fn f() -> int => 5\nconst N = 7"));
        Assert.Empty(result.Diagnostics);
        using var script = new CompiledScript(result);
        Assert.Equal((ulong)expected, script.Call("run"));
    }

    [Theory]
    [InlineData("fn g(f: fn(int) -> int) { }\nfn f() { g(x => items.nothing) }")]
    [InlineData("fn f() { let g = (x: int) => items.nothing }")]
    [InlineData("fn g(a: int) { }\nfn g(a: string) { }\nfn f() { g(items.nothing) }")]
    [InlineData("fn f<T>(x: T) { items.nothing() }\nfn h() { f(1) }")]
    [InlineData("fn f() { items.nothing += 1 }")]
    public void AMistakeIsReportedOnceEvenInWhatIsBoundTwice(string source) =>
        Assert.Equal(["TH2137"], Codes("import shop.items\n" + source, ("shop.items", Items)));

    [Theory]
    [InlineData("fn g(f: fn(int) -> int) { }\nfn g(f: fn(int) -> string) { }\nfn f() { g(x => NAME) }")]
    [InlineData("fn g<T>(f: fn(int) -> T) { }\nfn f() { g(x => NAME(x)) }")]
    [InlineData("fn g<T>(a: T, f: fn(T) -> int) { }\nfn f() { g(1, x => NAME) }")]
    [InlineData("fn g<T>(a: T, b: T) { }\nfn f() { g(1, NAME) }")]
    public void AMistakeCountsAsThatOfANameAlone(string source)
    {
        string[] alone = Codes(source.Replace("NAME", "nothing", StringComparison.Ordinal));
        Assert.NotEmpty(alone);
        Assert.Equal(alone, Codes("import shop.items\n" + source.Replace("NAME", "items.nothing", StringComparison.Ordinal), ("shop.items", Items)).Select(c => c == "TH2137" ? "TH2003" : c));
    }

    [Fact]
    public void AnUnusedImportWithUnderscoreIsMeant() => Assert.Empty(Codes("import other as _other", ("other", "")));

    [Fact]
    public void PublicImportsInACycleEnd()
    {
        Assert.Equal(["TH2137", "TH2137"], Codes("public import b.{x}", ("b", "public import test.{x}")));
        Assert.Equal(["TH2137"], Codes("public import b.{x, y}", ("b", "public import test.{z}\npublic import c.{y}\nfn x() { }"), ("c", "fn y() { }")));
    }

    [Fact]
    public void ScriptsOfferTheFunctionsOfTheHost()
    {
        CompileResult result = Compilation.Create(
            [SourceText.From("module test\nimport middle.{count}\nimport game.api\npublic fn run() -> int => count() + api.count()", "test.thrud"), SourceText.From("module middle\npublic import game.api.{count}", "middle.thrud")],
            [SourceText.From("module game.api\nextern fn count() -> int", "api.d.thrud")]).Emit();
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void CoroutinesOfOtherModulesRun()
    {
        CompileResult result = Compile("""
            import other.{tick, count, steps, changed}
            var seen = 0
            co fn main() {
                changed += v => { seen += v }
                await2()
                let c = start tick(3)
                waitFor(c)
                for s in start steps(3) { seen += s * 100 }
            }
            co fn await2() { tick(2) }
            public fn begin() { start main() }
            public fn run() -> int => count + seen
            """, ("other", """
            var count = 0
            event changed(v: int)
            co fn tick(n: int) { for i in 0..n { waitFrame(); count += 1; changed(10) } }
            co fn steps(n: int) yields int { for i in 0..n { yield i } }
            """));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        script.Call("begin");
        for (int i = 0; i < 8; i++)
        {
            script.Frame();
        }

        Assert.Empty(script.Failures);
        Assert.Equal(355u, script.Call("run"));
    }

    [Theory]
    [InlineData("event", "{ changed += add; other.changed += add; other.raise(2); changed -= add; other.raise(3); return got }", 7)]
    [InlineData("value", "{ join(other.changed); other.raise(2); return got }", 2)]
    public void EventsOfOtherModules(string name, string body, long expected)
    {
        _ = name;
        CompileResult result = Compile($$"""
            import other
            import other.{changed}
            var got = 0
            fn add(v: int) { got += v }
            fn join(e: event(v: int)) { e += add }
            fn keep() { changed -= add }
            public fn run() -> int {{body}}
            """, ("other", "event changed(v: int)\nfn raise(v: int) { changed(v) }"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal((ulong)expected, script.Call("run"));
    }

    [Theory]
    [InlineData("TH2136", "import nowhere")]
    [InlineData("TH2137", "import shop.items.{nothing}")]
    [InlineData("TH2137", "import shop.items\nfn f() -> int => items.nothing")]
    [InlineData("TH2137", "import shop.items\nfn f() -> int => items.nothing()")]
    [InlineData("TH2137", "import shop.items\nfn f() { items.nothing = 1 }")]
    [InlineData("TH2185", "import shop.items.{secret}")]
    [InlineData("TH2185", "import shop.items\nfn f() -> int => items.secret()")]
    [InlineData("TH2185", "import shop.items\nfn f() -> int => items.Hidden")]
    [InlineData("TH2186", "import test")]
    [InlineData("TH2189", "import shop.items\nfn f() { let x = items }")]
    [InlineData("TH2189", "import shop.items\nfn f() { items() }")]
    [InlineData("TH2138", "import shop.items\nimport shop.items.{price as items}\nfn f() -> int => items.Base")]
    [InlineData("TH2004", "import shop.items.{price}\nfn price() { }")]
    [InlineData("TH2004", "import shop.items\nvar items = 1")]
    [InlineData("TH2018", "import shop.items\nfn f() { items.label = \"a\" }")]
    [InlineData("TH2016", "import shop.items.{Base}\nfn f() { Base = 1 }")]
    [InlineData("TH9013", "import shop.items")]
    [InlineData("TH9013", "import shop.items.{Base, price}\nfn f() -> int => price(1)")]
    [InlineData("TH2007", "import shop.items\nfn f(a: items) { }")]
    public void Mistakes(string code, string source) => Assert.Contains(code, Codes(source, ("shop.items", Items)));

    [Theory]
    [InlineData("class S { var x: int = 0 }", "import other.{S}")]
    [InlineData("class S { var x: int = 0 }\nfn f() -> S => S()", "import other.{f}")]
    [InlineData("fn f(x: int[]) { }", "import other\nfn g() { other.f([1]) }")]
    [InlineData("fn f(x: any) { }", "import other.{f}")]
    [InlineData("var f: List<int> = []", "import other.{f}")]
    [InlineData("fn f<T>(x: T) { }", "import other.{f}")]
    [InlineData("enum S { A }\nconst f = S.A", "import other.{f}")]
    public void TypesOfOtherModulesAreNotUsedYet(string other, string source) =>
        Assert.Contains("TH2001", Codes(source, ("other", other)));

    [Fact]
    public void OnlyOneModuleOfACycleSetsValuesWhenLoading() =>
        Assert.Equal(["TH2001"], Codes("import b\nlet x: int = f()\nfn f() -> int => b.y", ("b", "import test\nlet y: int = g()\nfn g() -> int => test.x")));

    [Fact]
    public void NamesOfModules()
    {
        static string[] Of(params (string Path, string Text)[] files) =>
            [.. Compilation.Create(files.Select(f => SourceText.From(f.Text, f.Path))).Emit().Diagnostics.Select(d => d.Code)];
        Assert.Equal(["TH2139"], Of(("a.thrud", ""), ("b.thrud", "module a")));
        Assert.Equal(["TH2187"], Of(("shop/items.thrud", ""), ("Shop/items.thrud", "")));
        Assert.Equal(["TH2188"], Of(("my-shop/items.thrud", "")));
        Assert.Equal(["TH2188"], Of(("match.thrud", "")));
        Assert.Empty(Of(("my-shop/items.thrud", "module shop"), ("ñandú/été.thrud", "")));
    }

    [Fact]
    public void TheHostSeesOnlyWhatIsPublic()
    {
        CompileResult result = Compile("import other\npublic fn run() -> int => other.inside() + other.n", ("other", "fn inside() -> int => 1\nvar n = 2"));
        using var script = new CompiledScript(result);
        Assert.True(script.Instance.GetFunction("other", "inside").IsNull);
        ThrudModule module = ThrudModule.Load(result.Modules[0].File);
        Assert.Equal(FunctionFlags.Internal, module.Functions[0].Flags);
        Assert.True(module.Globals[0] is { IsInternal: true, IsPublic: false });
        Assert.Equal(3u, script.Call("run"));
    }

    [Fact]
    public void AModuleThatChangedItsSignatureDoesNotLoad()
    {
        CompileResult first = Compile("import other\npublic fn run() -> int => other.f(1)", ("other", "fn f(x: int) -> int => x"));
        CompileResult second = Compile("import other\npublic fn run() -> int => other.f(1)", ("other", "fn f(x: i64) -> int => 1"));
        using Instance instance = Backends.CreateInstance();
        Assert.Throws<ModuleLoadException>(() => instance.Load(ThrudModule.Load(second.Modules[0].File), ThrudModule.Load(first.Modules[1].File)));
    }

    private static CompileResult Compile(string test, params (string Name, string Text)[] others) =>
        Compilation.Create([SourceText.From("module test\n" + test, "test.thrud"), .. others.Select(o => SourceText.From($"module {o.Name}\n{o.Text}", o.Name + ".thrud"))]).Emit();

    private static string[] Codes(string test, params (string Name, string Text)[] others) => [.. Compile(test, others).Diagnostics.Select(d => d.Code)];

    private static int Run(string source)
    {
        using var script = new CompiledScript(source);
        return (int)script.Call("run");
    }
}
