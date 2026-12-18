using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Nullable value types: a flag and the value, in registers, in memory, in objects and in globals. Each
/// program runs on the VM, and every object it makes must be gone when it ends.
/// </summary>
public sealed class NullableValueTests(ITestOutputHelper output)
{
    private static long Run(string source, string function = "run")
    {
        using var script = new CompiledScript(Types + source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call(function);
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    private const string Types = """
        class Item {
            var power: int
            constructor(power: int) { this.power = power }
        }

        struct Vec { var x: int; var y: int }

        struct Slot { var item: Item; var count: int }

        enum Mood { Calm, Angry }

        class Unit {
            var hp: int? = null
            var at: Vec? = null
            var slot: Slot? = null
        }

        var best: int? = null
        var spot: Vec? = null

        fn find(n: int) -> int? => n > 0 ? n * 2 : null
        fn place(n: int) -> Vec? {
            if n == 0 => return null
            return Vec(n, n + 1)
        }
        fn orZero(v: int?) -> int => v ?? 0
        fn fill(out v: int?) { v = 7 }
        fn bump(ref v: int?) { if v != null { v = v! + 1 } }


        """;

    [Theory]
    // Locals, null and values, ?? and !.
    [InlineData("public fn run() -> int { let a: int? = null; return a ?? 5 }", 5)]
    [InlineData("public fn run() -> int { let a: int? = 3; return a ?? 5 }", 3)]
    [InlineData("public fn run() -> int { let a: int? = 3; return a! + 1 }", 4)]
    [InlineData("public fn run() -> int { var a: int? = null; a = 9; return a ?? 0 }", 9)]
    [InlineData("public fn run() -> int { let a: i64? = 4; return a == 4i64 && (a ?? 0i64) > 3i64 ? 4 : 0 }", 4)]
    // Results and parameters.
    [InlineData("public fn run() -> int => (find(3) ?? 0) + (find(0) ?? 100)", 106)]
    [InlineData("public fn run() -> int => orZero(null) + orZero(5)", 5)]
    [InlineData("public fn run() -> int => find(2)!", 4)]
    // == and != with null, and narrowing.
    [InlineData("public fn run() -> int { let a = find(0); if a == null { return 1 }; return 2 }", 1)]
    [InlineData("public fn run() -> int { let a = find(1); if a != null { return a + 10 }; return 0 }", 12)]
    [InlineData("public fn run() -> int { let a = find(0); if a == null => return 3; return a }", 3)]
    [InlineData("public fn run() -> int { let a = find(4); if a == null => return 3; return a }", 8)]
    [InlineData("public fn run() -> int { let a = find(4); return a != null && a > 5 ? 1 : 0 }", 1)]
    // == with values.
    [InlineData("public fn run() -> int { let a = find(2); return a == 4 ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { let a = find(0); return a == 0 ? 1 : 0 }", 0)]
    [InlineData("public fn run() -> int { let a = find(0); return a != 4 ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { let a = find(2); let b = find(2); let c = find(0); return (a == b ? 1 : 0) + (a == c ? 10 : 0) + (c == find(0) ? 100 : 0) }", 101)]
    [InlineData("public fn run() -> int { let m: Mood? = .Angry; return m == .Angry ? 1 : 0 }", 1)]
    // if let, let else, while let.
    [InlineData("public fn run() -> int { if let v = find(5) { return v }; return 0 }", 10)]
    [InlineData("public fn run() -> int { if let v = find(0) { return v }; return 7 }", 7)]
    [InlineData("public fn run() -> int { let v = find(3) else { return 0 }; return v + 1 }", 7)]
    [InlineData("public fn run() -> int { let v = find(0) else { return 9 }; return v }", 9)]
    [InlineData("public fn run() -> int { var n = 4; var t = 0; while let v = find(n) { t += v; n -= 1 }; return t }", 20)]
    // Structs.
    [InlineData("public fn run() -> int { let p = place(2); return p!.x * 10 + p!.y }", 23)]
    [InlineData("public fn run() -> int { let p = place(2); return p?.y ?? 0 }", 3)]
    [InlineData("public fn run() -> int { let p = place(0); return p?.y ?? 50 }", 50)]
    [InlineData("public fn run() -> int { let p = place(3); if let q = p { return q.x }; return 0 }", 3)]
    [InlineData("public fn run() -> int { let p = place(3); if p != null { return p.y }; return 0 }", 4)]
    // ?. on a reference with a member of a value type.
    [InlineData("public fn run() -> int { let i: Item? = Item(6); let n: Item? = null; return (i?.power ?? 0) + (n?.power ?? 30) }", 36)]
    // In objects and globals.
    [InlineData("public fn run() -> int { let u = Unit(); let a = u.hp ?? 1; u.hp = 5; return a * 10 + u.hp! }", 15)]
    [InlineData("public fn run() -> int { let u = Unit(); u.at = Vec(1, 2); return u.at?.y ?? 0 }", 2)]
    [InlineData("public fn run() -> int { let a = best ?? 2; best = 8; let b = best!; best = null; return a * 10 + b + (best ?? 0) }", 28)]
    [InlineData("public fn run() -> int { spot = place(4); let y = spot?.y ?? 0; spot = null; return y }", 5)]
    // ??= on a local, a field and a global.
    [InlineData("public fn run() -> int { var a: int? = null; a ??= 4; a ??= 9; return a! }", 4)]
    [InlineData("public fn run() -> int { let u = Unit(); u.hp ??= 3; u.hp ??= 8; return u.hp! }", 3)]
    [InlineData("public fn run() -> int { best ??= 6; let b = best!; best = null; return b }", 6)]
    // ref and out.
    [InlineData("public fn run() -> int { var a: int? = null; fill(out a); return a ?? 0 }", 7)]
    [InlineData("public fn run() -> int { var a: int? = 2; bump(ref a); var b: int? = null; bump(ref b); return (a ?? 0) * 10 + (b ?? 0) }", 30)]
    // With references inside: counted like the value.
    [InlineData("public fn run() -> int { var s: Slot? = Slot(Item(3), 2); let p = s!.item.power; s = null; return p }", 3)]
    [InlineData("public fn run() -> int { let u = Unit(); u.slot = Slot(Item(4), 1); let p = u.slot?.item?.power ?? 0; u.slot = null; return p }", 4)]
    [InlineData("public fn run() -> int { let s: Slot? = null; return s?.count ?? 11 }", 11)]
    [InlineData("var g = 1\nfn bump() -> int? { g = 5; return 5 }\npublic fn run() -> int => g == bump() ? 1 : 0", 0)]
    [InlineData("var g = 1\nfn bump() -> int? { g = 5; return 5 }\npublic fn run() -> int => bump() == g ? 1 : 0", 1)]
    public void Values(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int { let a: int? = null; return a! }")]
    [InlineData("public fn run() -> int => place(0)!.x")]
    public void NullPanics(string source)
    {
        using var script = new CompiledScript(Types + source);
        Assert.Equal(Thrud.Runtime.Status.Exception, script.TryCall("run", out _));
        ulong exception = script.Instance.TakeException();
        Assert.Equal("NullReferenceException", script.Instance.TypeNameOf(exception));
        script.Instance.Release(exception);
    }

    [Fact]
    public void Listing()
    {
        string listing = CompiledScript.Disassemble(Types + """
            public fn run() -> int { let a = find(3); if a != null { return a }; return a ?? 1 }
            fn use(u: Unit, n: int) -> int {
                let a = find(n)
                var total = a ?? 0
                if let v = place(n) { total += v.x * v.y }
                u.at = place(n)
                total += u.at?.y ?? 1
                u.hp ??= 3
                if a == 4 { total -= 1 }
                best = best == null ? total : null
                return total
            }
            """);
        output.WriteLine(listing);
    }
}

