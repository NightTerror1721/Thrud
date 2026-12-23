using Thrud.Compiler;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Conversions by variance between types of modules that no compilation saw together: the linker decides them.</summary>
public sealed class ModuleVarianceTests
{
    private static readonly CompilationOptions s_options = new() { Metadata = true };

    private const string Base = """
        module base
        interface Named { }
        interface Known: Named { }
        class A { }
        class B: A, Known { }
        class G<T> { }
        class V<out T> { }
        readonly class R<out T> { }
        readonly class RB: R<B> { }
        readonly struct S<out T> { let v: T? }
        struct N { let n: int }
        enum E { One, Two }
        interface Source<out T> { }
        interface Sink<in T> { }
        interface Both<in A, out B, C> { }
        class SourceOfB: Source<B> { }
        class Own: Sink<Sink<Own>> { }
        """;

    private static readonly string[] s_types =
    [
        "any", "any?", "Named", "Known", "A", "B", "B?", "readonly A", "readonly B", "readonly B?", "int", "int?", "i64", "string", "N", "E", "G<A>", "G<B>",
        "V<A>", "V<B>", "readonly V<A>", "readonly V<B>", "R<A>", "R<B>", "RB", "S<A>", "S<B>", "S<B>?", "B[]", "A[]", "readonly A[]", "List<A>", "List<B>", "readonly List<A>",
        "readonly List<B>", "readonly List<any>", "Map<string, B>", "readonly Map<string, A>", "readonly Map<int, A>", "Set<B>", "readonly Set<A>", "Source<A>", "Source<B>", "Source<Named>",
        "SourceOfB", "Sink<A>", "Sink<B>", "Source<Source<A>>", "Source<Sink<B>>", "Sink<Source<B>>", "Own", "Sink<Own>", "fn()", "fn(A) -> B", "fn(B) -> A", "(fn(B) -> A)?", "fn(in A)", "fn(ref B)",
        "fn(out B)", "(A, int)", "(B, int)", "Generator<A>", "Generator<B>", "Coroutine<B>", "Coroutine<A>", "event(A)", "event(B)", "Both<A, B, int>", "Both<B, A, int>", "Both<B, A, i64>",
        "const A", "const B", "const B?", "const R<A>", "const R<B>", "const V<B>", "const S<B>", "const any", "const Named", "List<const A>", "List<const B>", "readonly List<const A>", "const List<B>",
        "const List<A>", "const B[]", "(const A)[]", "const Map<string, B>", "Map<const A, B>", "readonly Map<const A, B>", "const Set<A>", "G<const A>", "V<const B>", "V<List<const B>>", "Source<const B>",
        "Source<readonly B>", "List<readonly B>", "fn(readonly A) -> B", "const Source<B>", "Sink<const B>", "Generator<const B>", "fn(const A) -> B", "fn(B) -> const A", "(const B, int)",
    ];

    /// <summary>
    /// For every two types: whether an object made in a module is of an interface that another module names is what
    /// the compiler says when it sees both.
    /// </summary>
    [Theory]
    [InlineData("Source<{0}>")]
    [InlineData("Sink<{0}>")]
    [InlineData("Both<{0}, A, {0}>")]
    [InlineData("Source<Source<{0}>>")]
    [InlineData("Source<Sink<{0}>>")]
    [InlineData("Source<fn({0}) -> A>")]
    [InlineData("Source<readonly List<{0}>>")]
    public void TheLinkerConvertsWhatTheCompilerDoes(string shape)
    {
        SourceText types = SourceText.From(Base + "\nvar made: List<any> = []\n", "base.thrud");
        const string Import = "import base.{Named, Known, A, B, G, V, R, RB, S, N, E, Source, Sink, Both, SourceOfB, Own, made}\n";
        string[] all = [.. s_types.Select(t => string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, t))];

        // What the compiler says: a function for each two, that compiles or not, in a line of its own.
        var pairs = new System.Text.StringBuilder("module pairs\n" + Import);
        for (int i = 0; i < all.Length * all.Length; i++)
        {
            pairs.Append(System.Globalization.CultureInfo.InvariantCulture, $"fn f{i}(x: {all[i / all.Length]}) -> {all[i % all.Length]} => x\n");
        }

        var source = SourceText.From(pairs.ToString(), "pairs.thrud");
        var refused = new HashSet<int>();
        foreach (Diagnostic diagnostic in Compilation.Create([types, source]).Emit().Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
        {
            Assert.True(diagnostic.Code == "TH2008", $"{diagnostic}\n{all[(source.GetLinePosition(diagnostic.Span.Start).Line - 3) / all.Length]}");
            refused.Add(source.GetLinePosition(diagnostic.Span.Start).Line - 3);
        }

        CompiledModule home = Emit([types])[0];
        string classes = string.Concat(all.Select((t, i) => $"class M{i}: {t} {{ }}\n")), adds = string.Concat(all.Select((_, i) => $"made.add(M{i}())\n"));
        string tests = string.Concat(all.Select((t, i) => $"if n == {i} {{ return made[of] is {t} }}\n"));
        CompiledModule maker = Emit([SourceText.From($"module maker\n{Import}{classes}public fn make() -> int {{\n{adds}return made.length }}", "maker.thrud")], home)[0];
        CompiledModule tester = Emit([SourceText.From($"module tester\n{Import}public fn is_(of: int, n: int) -> bool {{\n{tests}return false }}", "tester.thrud")], home)[0];
        foreach (CompiledModule[] order in new[] { new[] { home, maker, tester }, [home, tester, maker] })
        {
            using Instance instance = Backends.CreateInstance();
            foreach (CompiledModule module in order)
            {
                Assert.Equal(Status.Ok, instance.Load(ThrudModule.Load(module.File)));
            }

            var results = new ulong[1];
            Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("maker", "make"), [], results));
            var wrong = new List<string>();
            for (int i = 0; i < all.Length * all.Length; i++)
            {
                Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("tester", "is_"), [(ulong)(i / all.Length), (ulong)(i % all.Length)], results));
                if (results[0] != 0 != !refused.Contains(i))
                {
                    wrong.Add($"{all[i / all.Length]} to {all[i % all.Length]}: {results[0] != 0}");
                }
            }

            Assert.True(wrong.Count == 0, $"{wrong.Count}\n" + string.Join("\n", wrong));
        }
    }

    /// <summary>Types that ask about themselves to convert stop neither the compiler nor the linker, also when each question brings four more.</summary>
    [Theory]
    [InlineData("class C: Sink<Sink<C>> { }", "Sink<C>")]
    [InlineData("class C: Two<Two<C, C>, Two<C, C>> { }", "Two<C, C>")]
    [InlineData("class C: Two<Two<Two<C, C>, Two<C, C>>, Two<Two<C, C>, Two<C, C>>> { }", "Two<C, C>")]
    public void TypesThatAskAboutThemselvesEnd(string declaration, string target)
    {
        CompiledModule home = Emit([SourceText.From($"module base\ninterface Sink<in T> {{ }}\ninterface Two<in A, in B> {{ }}\n{declaration}\npublic fn make() -> any => C()", "base.thrud")])[0];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(0UL, Run(home, $"import base.{{Sink, Two, C, make}}\npublic fn test() -> int => make() is {target} ? 1 : 0"));
        Assert.InRange(clock.ElapsedMilliseconds, 0, 5_000);
    }

    /// <summary>A long line of classes is no limit: each one is of the types of all those above.</summary>
    [Fact]
    public void ALongHierarchyConverts()
    {
        string classes = string.Concat(Enumerable.Range(1, 60).Select(i => $"class C{i}: C{i - 1} {{ }}\n"));
        CompiledModule home = Emit([SourceText.From($"module base\ninterface Source<out T> {{ }}\nclass C0 {{ }}\n{classes}class Made: Source<C60> {{ }}\npublic fn make() -> any => Made()", "base.thrud")])[0];
        Assert.Equal(1UL, Run(home, "import base.{Source, C0, make}\npublic fn test() -> int => make() is Source<C0> ? 1 : 0"));
    }

    /// <summary>What a module that did not load brought is forgotten, and the same module loads later.</summary>
    [Fact]
    public void AFailedLoadLeavesNoConversions()
    {
        CompiledModule home = Emit([SourceText.From("module base\ninterface Source<out T> { fn get() -> T }\nclass A { }\nclass B: A { }\nclass Made: Source<B> { fn get() -> B => B() }\npublic fn make() -> any => Made()", "base.thrud")])[0];
        CompiledModule extra = Emit([SourceText.From("module extra\npublic fn more() -> int => 1", "extra.thrud")])[0];
        CompiledModule wrong = Emit([SourceText.From("module wrong\nimport base.{Source, A, make}\nimport extra.{more}\npublic fn test() -> int => (make() as! Source<A>).get() is A ? more() : 0", "wrong.thrud")], home, extra)[0];
        CompiledModule good = Emit([SourceText.From("module good\nimport base.{Source, A, make}\npublic fn test() -> int => (make() as! Source<A>).get() is A ? 1 : 0", "good.thrud")], home)[0];
        using Instance instance = Backends.CreateInstance();
        Assert.Equal(Status.Ok, instance.Load(ThrudModule.Load(home.File)));
        for (int i = 0; i < 3; i++)
        {
            Assert.Throws<ModuleLoadException>(() => instance.Load(ThrudModule.Load(wrong.File)));
        }

        Assert.Equal(Status.Ok, instance.Load(ThrudModule.Load(good.File)));
        var results = new ulong[1];
        Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("good", "test"), [], results));
        Assert.Equal(1UL, results[0]);
        Assert.Equal(Status.Ok, instance.Load(ThrudModule.Load(extra.File), ThrudModule.Load(wrong.File)));
        Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("wrong", "test"), [], results));
        Assert.Equal(1UL, results[0]);
    }

    /// <summary>A file damaged anywhere is refused or loads, but nothing else happens.</summary>
    [Fact]
    public void DamagedShapesNeverCrashTheLoader()
    {
        byte[] file = Emit([SourceText.From("module base\ninterface Source<out T> { }\nclass A { }\nclass B: A { }\nclass Made: Source<B> { }\npublic fn test() -> bool { let x: any = Made(); return x is Source<A> }", "base.thrud")])[0].File;
        ThrudModule module = ThrudModule.Load(file);
        Assert.NotEmpty(module.Shapes);
        int loaded = 0;
        for (int at = 12; at < file.Length; at++)
        {
            foreach (byte change in new byte[] { 1, 0x80, 0xFF })
            {
                byte[] damaged = [.. file];
                damaged[at] ^= change;
                try
                {
                    ThrudModule read = ThrudModule.Load(damaged);
                    using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions { HeapBytes = 64 * 1024, CallDepth = 10, StackBytes = 1024 });
                    loaded += instance.Load(read) == Status.Ok ? 1 : 0;
                }
                catch (Exception e) when (e is InvalidModuleException or ModuleLoadException)
                {
                }
            }
        }

        Assert.NotEqual(0, loaded);
    }

    private static ulong Run(CompiledModule home, string code)
    {
        CompiledModule user = Emit([SourceText.From("module user\n" + code, "user.thrud")], home)[0];
        using Instance instance = Backends.CreateInstance();
        Assert.Equal(Status.Ok, instance.Load(ThrudModule.Load(home.File)));
        Assert.Equal(Status.Ok, instance.Load(ThrudModule.Load(user.File)));
        var results = new ulong[1];
        Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("user", "test"), [], results));
        return results[0];
    }

    private static CompiledModule[] Emit(SourceText[] sources, params CompiledModule[] references)
    {
        CompileResult result = Compilation.Create(sources, [], references.Select(r => ModuleReference.From(r.File)), s_options).Emit();
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return [.. result.Modules];
    }
}
