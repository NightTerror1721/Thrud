using System.Runtime.InteropServices;
using Thrud.Compiler;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Host modules: the host's declarations of its extern functions and of the types they use, compiled with the
/// scripts that import them. A call of an extern function is a <c>CallHost</c> to the function the host
/// registered under the module and the name, with the registers of its signature.
/// </summary>
public sealed unsafe class HostModuleTests
{
    private const string Api = """
        module game.api

        public struct Vec2 {
            var x: f32
            var y: f32
        }

        public enum Team { Red, Blue }

        public const Limit = 4

        extern fn count() -> int
        extern fn position(i: int) -> Vec2
        extern fn setPosition(i: int, p: Vec2)
        extern fn bump(ref v: int, by: int)
        extern fn total(xs: Span<int>) -> i64
        extern fn teamOf(i: int) -> Team
        extern fn explode(kind: int) -> int
        """;

    private sealed class World
    {
        public Vec2[] Positions { get; } = [new(1, 2), new(3, 4), new(5, 6)];

        public int Calls { get; set; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct Vec2(float X, float Y);

    private static World Of(HostContext* context) => (World)context->UserData!;

    private static Status Count(HostContext* context, ulong* window)
    {
        World world = Of(context);
        world.Calls++;
        window[0] = (uint)world.Positions.Length;
        return Status.Ok;
    }

    private static Status Position(HostContext* context, ulong* window)
    {
        World world = Of(context);
        world.Calls++;
        Vec2 p = world.Positions[(int)window[0]];
        window[0] = BitConverter.SingleToUInt32Bits(p.X);
        window[1] = BitConverter.SingleToUInt32Bits(p.Y);
        return Status.Ok;
    }

    private static Status SetPosition(HostContext* context, ulong* window)
    {
        World world = Of(context);
        world.Calls++;
        world.Positions[(int)window[0]] = new Vec2(BitConverter.UInt32BitsToSingle((uint)window[1]), BitConverter.UInt32BitsToSingle((uint)window[2]));
        return Status.Ok;
    }

    private static Status Bump(HostContext* context, ulong* window)
    {
        *(int*)window[0] += (int)window[1];
        return Status.Ok;
    }

    private static Status Total(HostContext* context, ulong* window)
    {
        var xs = new ReadOnlySpan<int>((int*)window[0], (int)window[1]);
        long sum = 0;
        foreach (int x in xs)
        {
            sum += x;
        }

        window[0] = (ulong)sum;
        return Status.Ok;
    }

    private static Status TeamOf(HostContext* context, ulong* window)
    {
        window[0] = window[0] % 2;
        return Status.Ok;
    }

    private static Status Explode(HostContext* context, ulong* window) => window[0] switch
    {
        0 => context->Fail("no puede ser"),
        1 => throw new InvalidOperationException("roto"),
        _ => Status.Ok,
    };

    private static ThrudRuntime Runtime()
    {
        var runtime = new ThrudRuntime();
        runtime.Register("game.api", "count", "() -> (i32)", &Count);
        runtime.Register("game.api", "position", "(i32) -> (f32, f32)", &Position);
        runtime.Register("game.api", "setPosition", "(i32, f32, f32) -> ()", &SetPosition);
        runtime.Register("game.api", "bump", "(ptr, i32) -> ()", &Bump);
        runtime.Register("game.api", "total", "(ptr, i32) -> (i64)", &Total);
        runtime.Register("game.api", "teamOf", "(i32) -> (i32)", &TeamOf);
        runtime.Register("game.api", "explode", "(i32) -> (i32)", &Explode);
        return runtime;
    }

    private static CompileResult Compile(string script) =>
        Modules.Compile([SourceText.From("module test\n" + script, "test.thrud")], SourceText.From(Api, "game/api.d.thrud"));

    private static (Instance Instance, World World) Load(string script)
    {
        CompileResult result = Compile(script);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Single(result.Modules);
        var world = new World();
        Instance instance = Runtime().CreateInstance(new InstanceOptions { UserData = world, Translator = Backends.First });
        Status status = instance.Load(ThrudModule.Load(result.Modules[0].File));
        Assert.True(status == Status.Ok, $"{status}: {instance.LastTrap}");
        return (instance, world);
    }

    private static long Run(string script, out World world)
    {
        (Instance instance, world) = Load(script);
        using (instance)
        {
            FunctionHandle run = instance.GetFunction("test", "run");
            var results = new ulong[1];
            Status status = instance.Invoke(run, [], results);
            Assert.True(status == Status.Ok, $"{status}: {instance.LastTrap}");
            return (long)results[0];
        }
    }

    [Theory]
    [InlineData("import game.api.{count}\npublic fn run() -> int => count() * 10", 30)]
    [InlineData("import game.api.{count as n}\npublic fn run() -> int => n() + 1", 4)]
    [InlineData("import game.api.{position, Vec2}\npublic fn run() -> int { let p: Vec2 = position(2); return int(p.x * 10 + p.y) }", 56)]
    [InlineData("import game.api.{bump}\npublic fn run() -> int { var v = 5; bump(ref v, 3); return v }", 8)]
    [InlineData("import game.api.{total}\npublic fn run() -> i64 { let a = [1, 2, 3]; return total(a) + total([4, 5]) + total(a[1..]) }", 20)]
    [InlineData("import game.api.{Limit, Team, teamOf}\npublic fn run() -> int { var n = 0; for i in 0..Limit { if teamOf(i) == Team.Blue { n += 1 } }; return n }", 2)]
    // Extern functions as values: LoadHostFunc, then CallFunc, which runs the host function as CallHost would.
    [InlineData("import game.api.{count}\npublic fn run() -> int { let f: fn() -> int = count; return f() * 2 }", 6)]
    // A failure of the host, or a .NET exception it lets escape, is a HostException the script catches like its own.
    [InlineData("import game.api.{explode}\npublic fn run() -> int { try { return explode(0) } catch e: HostException { return e.message == \"no puede ser\" ? 1 : 0 } }", 1)]
    [InlineData("import game.api.{explode}\npublic fn run() -> int { try { return explode(1) } catch e: HostException if e.hostType == \"System.InvalidOperationException\" { return 2 } }", 2)]
    [InlineData("import game.api.{explode}\npublic fn run() -> int { let n = try? explode(1); return n ?? 3 }", 3)]
    [InlineData("import game.api.{teamOf, Team}\nfn countOf(of: fn(int) -> Team, t: Team) -> int { var n = 0; for i in 0..4 { if of(i) == t { n += 1 } }; return n }\npublic fn run() -> int => countOf(teamOf, Team.Red)", 2)]
    [InlineData("import game.api.{bump}\npublic fn run() -> int { let f = bump; var v = 1; f(ref v, 4); return v }", 5)]
    [InlineData("import game.api.{count}\nfn local() -> int => 3\npublic fn run() -> int { let f = count; let g: fn() -> int = local; return f == g ? 0 : f() + g() }", 6)]
    [InlineData("import game.api.{position, Vec2, Team}\nextend Vec2 { readonly fn sum() -> int => int(x + this.y)\n fn grow() { x += 10 }\n static fn one() -> Vec2 => Vec2(1, 1) }\nextend Team { readonly fn next() -> Team => this == .Red ? .Blue : .Red }\npublic fn run() -> int { var p = position(2); p.grow(); return p.sum() + Vec2.one().sum() + int(Team.Red.next()) }", 24)]
    public void Calls(string script, long expected) => Assert.Equal(expected, Run(script, out _));

    [Fact]
    public void MovesHostObjects()
    {
        long result = Run("""
            import game.api.{count, position, setPosition, Vec2}
            public fn run() -> int {
                for i in 0..count() {
                    let p = position(i)
                    setPosition(i, Vec2(p.x + 1, p.y * 2))
                }
                return count()
            }
            """, out World world);
        Assert.Equal(3, result);
        Assert.Equal([new(2, 4), new(4, 8), new(6, 12)], world.Positions);
        Assert.Equal(8, world.Calls);
    }

    [Fact]
    public void BatchedEntry()
    {
        (Instance instance, World world) = Load("""
            import game.api.{Vec2}
            public fn move(ps: Span<Vec2>, dx: f32) {
                for ref p in ps { p.x += dx }
            }
            """);
        using (instance)
        {
            fixed (Vec2* first = world.Positions)
            {
                FunctionHandle move = instance.GetFunction("test", "move");
                Status status = instance.Invoke(move, [(ulong)first, (ulong)world.Positions.Length, BitConverter.SingleToUInt32Bits(0.5f)], []);
                Assert.True(status == Status.Ok, $"{status}: {instance.LastTrap}");
            }
        }

        Assert.Equal([new(1.5f, 2), new(3.5f, 4), new(5.5f, 6)], world.Positions);
        Assert.Equal(0, world.Calls);
    }

    [Fact]
    public void ListingUsesCallHost()
    {
        CompileResult result = Compile("import game.api.{count}\npublic fn run() -> int => count()");
        string listing = Disassembler.Disassemble(ThrudModule.Load(result.Modules[0].File));
        Assert.Contains("CallHost", listing, StringComparison.Ordinal);
    }

    [Fact]
    public void ListingLoadsTheHostFunction()
    {
        CompileResult result = Compile("import game.api.{count}\npublic fn run() -> int { let f = count; return f() }");
        string listing = Disassembler.Disassemble(ThrudModule.Load(result.Modules[0].File));
        Assert.Contains("LoadHostFunc", listing, StringComparison.Ordinal);
        Assert.Contains("CallFunc", listing, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("extern fn f()", "TH2134")]
    [InlineData("import game.other.{f}", "TH2136")]
    [InlineData("import game.api.{nothing}", "TH2137")]
    [InlineData("import game.api.{count, count}", "TH2138")]
    [InlineData("import game.api.{count}\nfn count() -> int => 1", "TH2004")]
    [InlineData("import game.api.{Vec2}\nfn f() { let v = Vec2(1, 2); v.x = 3 }", "TH2045")]
    public void Errors(string script, string code) => Assert.Contains(code, Compile(script).Diagnostics.Select(d => d.Code));

    [Fact]
    public void ExternOutsideHostIsOneError() => Assert.Equal(["TH2134"], Compile("extern fn f()").Diagnostics.Select(d => d.Code));

    [Theory]
    [InlineData("extern fn f() { }", "TH2135")]
    [InlineData("class C { }\nextern class D { }", "TH2001")]
    [InlineData("extern fn f(x: C)\npublic class C { }", "TH2001")]
    [InlineData("extern fn f(x: S)\nstruct S { var x: int }", "TH2190")]
    [InlineData("import test", "TH2202")]
    [InlineData("import test.{f}\nfn g() => f()", "TH2202")]
    [InlineData("extern fn f(s: string)", "TH2001")]
    [InlineData("extern fn f() -> Span<int>", "TH2001")]
    [InlineData("extern fn f(callback: fn(int) -> int)", "TH2001")]
    [InlineData("extern fn f() -> fn() -> int", "TH2001")]
    [InlineData("extern fn f(x: int)\nextern fn f(x: f32)", "TH2001")]
    public void HostErrors(string declaration, string code)
    {
        CompileResult result = Compilation.Create([SourceText.From("module test\npublic fn f() { }", "test.thrud")], [SourceText.From("module game.api\n" + declaration, "api.d.thrud")]).Emit();
        Assert.Contains(code, result.Diagnostics.Select(d => d.Code));
    }

    private const string Code = """
        module game.lib
        import game.api.{count, position, setPosition, Vec2, Team}
        import game.base.{Named, Export, twice}

        /// Every kind of thing a module can have.
        public extern fn bump(ref v: int, by: int)
        internal extern fn hidden() -> int

        public const Size = Step * 2
        const Step = 5
        public var made: int = first()
        public let start: int = count()
        fn first() -> int => start + 1

        public class Creature: Named {
            [Export("Life")] public var hp: int = 10
            internal var secret: int = 3
            public prop name: string => "creature"
            public constructor(hp: int = 10) { this.hp = hp; made += 1 }
            public virtual fn hit(n: int) { hp -= n; if hp < 0 { hp = 0; died(this) } }
            public event died(who: Creature)
        }

        public struct Area { public var from: Vec2
         public var to: Vec2
         public readonly fn width() -> f32 => to.x - from.x }

        public enum Kind { None, Of(team: Team)
         public readonly fn isNone() -> bool => this is .None }

        public class Pool<T> { public let items: List<T> = []
         public static var all: int = 0
         public fn add(x: T) -> int { items.add(x); Pool<T>.all += 1; return items.length + step() } }
        internal fn step() -> int => Step

        extend Vec2 { public readonly fn sum() -> f32 => x + y }
        public fn move(i: int, dx: f32) { var p = position(i); p.x += dx; setPosition(i, p) }
        public fn best<T: Named>(x: T) -> string => x.name + $"{twice(hidden())}"
        public class DoorLocked: Exception { public constructor(at: int) : super($"locked {at}") { } }
        public fn open(at: int) { throw DoorLocked(at) }
        """;

    private const string Base = """
        module game.base
        public interface Named { prop name: string { get } }
        [Usage(.Field)] public class Export: Attribute { public let text: string
         public constructor(text: string) { this.text = text } }
        internal fn twice(n: int) -> int => n * 2
        """;

    private static Status Hidden(HostContext* context, ulong* window)
    {
        window[0] = 21;
        return Status.Ok;
    }

    private static CompileResult WithCode(string script, string code = Code) => Modules.Compile(
        [SourceText.From("module test\n" + script, "test.thrud")],
        SourceText.From(code, "game/lib.thrud"), SourceText.From(Api, "game/api.d.thrud"), SourceText.From(Base, "game/base.thrud"));

    [Theory]
    [InlineData("import game.lib.{Size, made, start}\npublic fn run() -> int => Size * 100 + made * 10 + start", 1043)]
    [InlineData("import game.lib.{bump}\npublic fn run() -> int { var v = 5; bump(ref v, 3); return v }", 8)]
    [InlineData("import game.lib.{Creature, made}\nclass Boss: Creature { public override fn hit(n: int) { super.hit(n / 2) } }\npublic fn run() -> int { made = 0; let c: Creature = Boss(); var n = 0; c.died += who => { n += 100 }; c.hit(4); c.hit(50); return c.hp + made + n }", 101)]
    [InlineData("import game.lib.{Area, Kind}\nimport game.api.{Vec2, Team}\npublic fn run() -> int { let a = Area(Vec2(1, 2), Vec2(5, 5)); let k = Kind.Of(Team.Blue); return int(a.width() + a.to.sum()) + (k.isNone() ? 100 : 1) }", 15)]
    [InlineData("import game.lib.{Pool}\npublic fn run() -> int { let p = Pool<string>(); Pool<string>.all = 0; p.add(\"a\"); return p.add(\"b\") * 10 + Pool<string>.all }", 72)]
    [InlineData("import game.lib as g\npublic fn run() -> int { g.move(0, 1.5); return g.best(g.Creature()) == \"creature42\" ? 1 : 0 }", 1)]
    [InlineData("import game.lib.{open, DoorLocked}\npublic fn run() -> int { try { open(7) } catch e: DoorLocked { return e.message == \"locked 7\" ? 1 : 0 }; return 2 }", 1)]
    [InlineData("import game.lib.{Creature}\nimport game.base.{Export}\npublic fn run() -> int { let t = typeof(Creature); return t.fields.length * 10 + (t.fields[0].attribute<Export>()?.text == \"Life\" ? 1 : 0) }", 11)]
    [InlineData("import game.base.{Export}\nclass Mine { [Export(\"x\")] public var n: int = 1 }\npublic fn run() -> int => typeof(Mine).fields[0].attributes.length", 1)]
    [InlineData("import game.base.{Named}\nimport game.lib.{best}\nclass Me: Named { public prop name: string => \"me\" }\npublic fn run() -> int => best(Me()) == \"me42\" ? 1 : 0", 1)]
    public void RunsItsOwnCode(string script, long expected)
    {
        CompileResult result = WithCode(script);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(["game.base", "game.lib", "test"], result.Modules.Select(m => m.Name));
        ThrudRuntime runtime = Runtime();
        runtime.Register("game.lib", "bump", "(ptr, i32) -> ()", &Bump);
        runtime.Register("game.lib", "hidden", "() -> (i32)", &Hidden);
        using Instance instance = runtime.CreateInstance(new InstanceOptions { UserData = new World(), Translator = Backends.First });
        Assert.Equal(Status.Ok, instance.Load([.. result.Modules.Select(m => ThrudModule.Load(m.File))]));
        var results = new ulong[1];
        Status status = instance.Invoke(instance.GetFunction("test", "run"), [], results);
        Assert.True(status == Status.Ok, $"{status}: {instance.DescribeException(instance.TakeException())}");
        Assert.Equal(expected, (long)results[0]);
    }

    /// <summary>A script sees what is public, whether the host's modules are compiled with it, or before.</summary>
    [Theory]
    [InlineData("import game.lib.{hidden}", "TH2194")]
    [InlineData("import game.lib.{step}", "TH2194")]
    [InlineData("import game.lib.{Step}", "TH2194")]
    [InlineData("import game.lib.{Creature}\nfn f(c: Creature) -> int => c.secret", "TH2194")]
    [InlineData("import game.lib.{nothing}", "TH2137")]
    [InlineData("import game.lib.{open}\nextern fn f()", "TH2134")]
    public void ItsInternalsAreHidden(string script, string code)
    {
        SourceText test = SourceText.From("module test\n" + script, "test.thrud");
        SourceText[] hosts = [SourceText.From(Code, "game/lib.thrud"), SourceText.From(Base, "game/base.thrud")];
        SourceText api = SourceText.From(Api, "game/api.d.thrud");
        CompileResult host = Compilation.Create([], [.. hosts, api], [], new() { Metadata = true }).Emit();
        Assert.True(host.Success, string.Join("\n", host.Diagnostics));
        ModuleReference[] references = [.. host.Modules.Select(m => ModuleReference.From(m.File))];
        Assert.All(references, r => Assert.True(r.IsHost && r.Package is null));
        Assert.Contains(code, Compilation.Create([test], [.. hosts, api]).Emit().Diagnostics.Select(d => d.Code));
        Assert.Contains(code, Compilation.Create([test], [api], references).Emit().Diagnostics.Select(d => d.Code));
    }

    private static SourceText Of(string name, string text) => SourceText.From($"module {name}\n{text}", name + ".thrud");

    private static string[] ErrorsOf(SourceText[] scripts, SourceText[] hosts, params byte[][] references) =>
        [.. Compilation.Create(scripts, hosts, references.Select(r => ModuleReference.From(r))).Emit().Diagnostics.Select(d => $"{d.Code} {d.Source?.Path}")];

    [Fact]
    public void HostModulesImportOnlyEachOther()
    {
        SourceText a = Of("a", "import b.{B}\npublic class A { public var b: B? = null }"), b = Of("b", "import a.{A}\npublic class B { public var a: A? = null }");
        CompileResult cycle = Compilation.Create([Of("t", "import a.{A}\nfn f() -> A => A()")], [a, b]).Emit();
        Assert.Equal(["a", "b", "t"], cycle.Modules.Select(m => m.Name));

        // With a script in between, or a library compiled before.
        Assert.Equal(["TH2202 b.thrud"], ErrorsOf([Of("t", "import b.{g}\npublic fn f() => g()")], [Of("b", "import t\npublic fn g() { }")]));
        byte[] library = Compilation.Create([Of("lib", "public fn f() { }")], [], [], new() { Metadata = true }).Emit().Modules[0].File;
        Assert.False(ModuleReference.From(library).IsHost);
        Assert.Equal(["TH2202 b.thrud"], ErrorsOf([Of("t", "")], [Of("b", "import lib\npublic fn g() { }")], library));
        Assert.Contains("TH2139 t.thrud", ErrorsOf([Of("t", "")], [Of("t", "public fn g() { }")]));
    }

    [Fact]
    public void AScriptKnowsTheVersionOfTheHost()
    {
        byte[] first = Host("int = 1"), second = Host("int = 2");
        CompiledModule script = Assert.Single(Compilation.Create([Of("t", "import h.{put}\npublic fn f() => put()")], [], [ModuleReference.From(first)], new() { Metadata = true, Package = "mod" }).Emit().Modules);
        Assert.Null(Load(first));
        Assert.Contains("compiled with another version of 'h', where 'put' was not the same", Load(second), StringComparison.Ordinal);

        static byte[] Host(string by) => Compilation.Create([], [Of("h", $"extern fn put(by: {by})\npublic fn twice() {{ put(); put() }}")], [], new() { Metadata = true }).Emit().Modules[0].File;

        string? Load(byte[] host)
        {
            var runtime = new ThrudRuntime();
            runtime.Register("h", "put", "(i32) -> ()", &Put);
            using Instance instance = runtime.CreateInstance(new InstanceOptions());
            return Record.Exception(() => instance.Load([ThrudModule.Load(host), ThrudModule.Load(script.File)]))?.Message;
        }
    }

    private static Status Put(HostContext* context, ulong* window) => Status.Ok;

    /// <summary>Its name is the one the host has it by, also when Thrud functions share it.</summary>
    [Fact]
    public void AnExternFunctionCanHaveThrudOverloads()
    {
        byte[] first = Host("int = 1"), second = Host("int = 2");
        byte[] script = Compilation.Create([Of("t", "import h.{put}\npublic fn f() { put(); put(\"a\"); put(true) }")], [], [ModuleReference.From(first)], new() { Metadata = true }).Emit().Modules[0].File;
        Assert.Null(Load(first));
        Assert.Contains("where 'put' was not the same", Load(second), StringComparison.Ordinal);

        static byte[] Host(string by)
        {
            CompileResult result = Compilation.Create([], [Of("h", $"extern fn put(by: {by})\npublic fn put(text: string) {{ put(text.byteLength) }}\npublic fn put(b: bool) {{ }}")], [], new() { Metadata = true }).Emit();
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            return result.Modules[0].File;
        }

        string? Load(byte[] host)
        {
            var runtime = new ThrudRuntime();
            runtime.Register("h", "put", "(i32) -> ()", &Put);
            using Instance instance = runtime.CreateInstance(new InstanceOptions { Translator = Backends.First });
            string? failure = Record.Exception(() => instance.Load([ThrudModule.Load(host), ThrudModule.Load(script)]))?.Message;
            if (failure is null)
            {
                Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("t", "f"), [], []));
            }

            return failure;
        }
    }

    /// <summary>What is internal in a module of declarations is for the other modules of the host.</summary>
    [Fact]
    public void HostModulesSeeTheInternalsOfDeclarations()
    {
        SourceText api = Of("api", "internal extern fn raw(p: P) -> int\nstruct P { var x: int }\nconst Two = 2\npublic struct V { var x: int }\nprivate extern fn none()");
        SourceText lib = Of("lib", "import api.{raw, P, Two}\nimport api as a\npublic import api.{V, Two as Double}\npublic fn f(v: V) -> int => raw(P(v.x)) + Two + a.raw(a.P(1))");
        Assert.Empty(ErrorsOf([Of("t", "import lib.{f, V}\npublic fn g() -> int => f(V(1))")], [api, lib]));
        foreach (string hidden in (string[])["api.{raw}", "api.{P}", "api.{Two}", "lib.{Double}"])
        {
            Assert.Equal(["TH2185 t.thrud"], ErrorsOf([Of("t", $"import {hidden}")], [api, lib]));
        }
    }

    /// <summary>Adding code to a module changes nothing of what its declarations mean.</summary>
    [Fact]
    public void DeclarationsWithCodeAreTheSame()
    {
        CompileResult result = Compilation.Create(
            [Of("t", "import h.{old, V, E, Max}\npublic fn f() -> int { let o = old; return o(V(1), E.B) + Max }")],
            [Of("h", "[Obsolete(\"no\"), Mark] public extern fn old(v: V, e: E) -> int\npublic struct V { public var x: int }\npublic enum E { A, B }\npublic const Max = 3\nclass Mark: Attribute { }")]).Emit();
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(["TH9014"], result.Diagnostics.Select(d => d.Code));
        AttributeDefinition kept = Assert.Single(ThrudModule.Load(result.Modules[0].File).Attributes, a => a.Module == "h");
        Assert.Equal(("Mark", "old", -1), (kept.Class, kept.Name, kept.Function));
    }

    [Fact]
    public void NobodyElseIsOfThePackageOfTheHost() => Assert.Throws<ArgumentException>(() => new CompilationOptions { Package = "<host>" });

    [Fact]
    public void HostModulesHaveOneName()
    {
        CompileResult result = Compilation.Create([SourceText.From("module test", "test.thrud")], [SourceText.From(Api, "a.d.thrud"), SourceText.From(Api, "b.d.thrud")]).Emit();
        Assert.Contains("TH2139", result.Diagnostics.Select(d => d.Code));
    }
}
