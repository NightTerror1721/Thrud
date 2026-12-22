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
        Compilation.Create([SourceText.From("module test\n" + script, "test.thrud")], [SourceText.From(Api, "game/api.d.thrud")]).Emit();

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
    [InlineData("fn f() { }", "TH2001")]
    [InlineData("var g = 1", "TH2001")]
    [InlineData("class C { }", "TH2001")]
    [InlineData("struct S { var x: int; fn f() { } }", "TH2001")]
    [InlineData("extern fn f(s: string)", "TH2001")]
    [InlineData("extern fn f() -> Span<int>", "TH2001")]
    [InlineData("extern fn f(callback: fn(int) -> int)", "TH2001")]
    [InlineData("extern fn f() -> fn() -> int", "TH2001")]
    [InlineData("extern fn f(x: int)\nextern fn f(x: f32)", "TH2001")]
    public void HostErrors(string declaration, string code)
    {
        CompileResult result = Compilation.Create([SourceText.From("module test", "test.thrud")], [SourceText.From("module game.api\n" + declaration, "api.d.thrud")]).Emit();
        Assert.Contains(code, result.Diagnostics.Select(d => d.Code));
    }

    [Fact]
    public void HostModulesHaveOneName()
    {
        CompileResult result = Compilation.Create([SourceText.From("module test", "test.thrud")], [SourceText.From(Api, "a.d.thrud"), SourceText.From(Api, "b.d.thrud")]).Emit();
        Assert.Contains("TH2139", result.Diagnostics.Select(d => d.Code));
    }

    [Fact]
    public void ScriptModulesAreNotImportedYet()
    {
        CompileResult result = Compilation.Create([SourceText.From("module a\nimport b.{f}", "a.thrud"), SourceText.From("module b\npublic fn f() { }", "b.thrud")], [SourceText.From(Api, "api.d.thrud")]).Emit();
        Assert.Contains(result.Diagnostics, d => d.Code == "TH2001" && d.ToString().Contains("imports of script modules", StringComparison.Ordinal));
    }
}
