using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Maps and sets: made empty or from a literal, their values read and written by key, the members that add and
/// remove, and for over them in the order keys were added. Each program runs on the VM, and every object it makes
/// must be gone when it ends.
/// </summary>
public sealed class MapTests(ITestOutputHelper output)
{
    private const string Types = """
        class Item {
            var power: int
            constructor(power: int) { this.power = power }
        }

        struct Vec { var x: int; var y: int }

        enum Color { Red, Green, Blue }

        class Inventory {
            var counts: Map<string, int> = [:]
            fn total() -> int {
                var n = 0
                for (_, c) in counts { n += c }
                return n
            }
        }

        var shared: Map<int, int> = [1: 10, 2: 20]

        fn sum(m: Map<int, int>) -> int {
            var total = 0
            for (k, v) in m { total += k * v }
            return total
        }

        fn squares(n: int) -> Map<int, int> {
            var result = Map<int, int>()
            for i in 0..n { result[i] = i * i }
            return result
        }

        fn grow(m: Map<int, int>) -> int {
            for i in 100..200 { m[i] = i }
            return 1
        }

        fn wipe(m: Map<int, Item>) -> int {
            m.clear()
            return 1
        }

        fn drop(m: Map<int, int>) -> int {
            m.remove(1)
            return 5
        }

        fn order(m: Map<int, int>) -> int {
            var n = 0
            for (k, _) in m { n = n * 10 + k }
            return n
        }

        fn fail() -> int {
            let m: Map<int, int> = [:]
            return m[1]
        }


        """;

    private static long Run(string source)
    {
        using var script = new CompiledScript(Types + source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    [Theory]
    // Making maps and sets.
    [InlineData("public fn run() -> int { let m = [1: 2, 3: 4]; return m.length * 100 + m[1] * 10 + m[3] }", 224)]
    [InlineData("public fn run() -> int { let m: Map<int, int> = [:]; return m.length }", 0)]
    [InlineData("public fn run() -> int { let m = Map<string, int>(); m[\"a\"] = 3; return m[\"a\"] }", 3)]
    [InlineData("public fn run() -> int { let m: Map<int, int> = Map(); m[4] = 5; return m[4] }", 5)]
    [InlineData("public fn run() -> int { let m = [1: 2.5, 2: 1]; return int(m[1] * 2.0) + int(m[2]) }", 6)]
    [InlineData("""public fn run() -> int { let m = ["one": Item(1), "two": Item(2)]; return m["one"].power + m["two"].power }""", 3)]
    [InlineData("public fn run() -> int { let m = [1: Vec(1, 2)]; return m[1].x * 10 + m[1].y }", 12)]
    [InlineData("public fn run() -> int { let s: Set<int> = [1, 2, 2, 3]; return s.length }", 3)]
    [InlineData("public fn run() -> int { let s = Set<string>(); s.add(\"a\"); return s.length }", 1)]
    [InlineData("public fn run() -> int { let s: Set<int> = Set(); return s.length }", 0)]
    [InlineData("public fn run() -> int { let m: Map<int, Item?> = [1: null, 2: Item(4)]; return m[2]?.power ?? 0 }", 4)]
    // Values.
    [InlineData("public fn run() -> int { let m = [1: 1, 2: 2]; m[1] = 10; m[2] += 5; m[1]++; return m[1] + m[2] }", 18)]
    [InlineData("public fn run() -> int { let m = [1: Vec(1, 2)]; m[1].x = 7; m[1].y += 1; return m[1].x * 10 + m[1].y }", 73)]
    [InlineData("public fn run() -> int { let m = [1: Item(1)]; m[1] = Item(5); m[1].power += 1; return m[1].power }", 6)]
    [InlineData("public fn run() -> int { var k = 1; let m = [1: 10, 2: 20]; let x = m[k++]; return x + m[k] }", 30)]
    [InlineData("public fn run() -> int => squares(5)[4]", 16)]
    [InlineData("public fn run() -> int { shared[3] = 30; return sum(shared) }", 140)]
    [InlineData("public fn run() -> int { let m = squares(1000); var n = 0; for i in 0..1000 { n += m[i] % 7 }; return n + m.length }", 3001)]
    // Keys: strings by contents, floats with one zero and one NaN, enums, bools, chars and objects by identity.
    [InlineData("""public fn run() -> int { let m: Map<string, int> = [:]; let a = "ab"; m[a + "c"] = 1; m["abc"] += 1; return m.length * 10 + m["abc"] }""", 12)]
    [InlineData("public fn run() -> int { let m: Map<f64, int> = [:]; m[0.0] = 1; m[-0.0] += 1; let nan = 0.0 / 0.0; m[nan] = 5; m[nan] += 1; return m.length * 100 + m[0.0] * 10 + m[nan] }", 226)]
    [InlineData("public fn run() -> int { let m = [Color.Red: 1, Color.Blue: 3]; return m[.Blue] * 10 + m.length }", 32)]
    [InlineData("public fn run() -> int { let m = [true: 1, false: 2]; let c = ['a': 3]; return m[false] * 10 + c['a'] }", 23)]
    [InlineData("public fn run() -> int { let a = Item(1); let b = Item(1); let m = [a: 1, b: 2]; return m.length * 10 + m[b] }", 22)]
    [InlineData("public fn run() -> int { let m: Map<i8, int> = [-1: 4]; let k: i8 = -1; return m[k] }", 4)]
    // Members.
    [InlineData("public fn run() -> int { let m = [1: 2]; return (m.get(1) ?? 0) * 10 + (m.get(5) ?? 7) }", 27)]
    [InlineData("public fn run() -> int { let m = [1: 2]; return (m.containsKey(1) ? 10 : 0) + (m.containsKey(2) ? 1 : 0) }", 10)]
    [InlineData("public fn run() -> int { let m = [1: 2]; let a = m.add(1, 5); let b = m.add(2, 6); return (a ? 100 : 0) + (b ? 10 : 0) + m[1] * 0 + m[2] }", 16)]
    [InlineData("public fn run() -> int { let m = [1: 2, 3: 4]; let r = m.remove(1) ?? 0; let n = m.remove(1) ?? 9; return r * 100 + n * 10 + m.length }", 291)]
    [InlineData("public fn run() -> int { let m = [1: Item(2), 3: Item(4)]; let it = m.remove(3); return (it?.power ?? 0) + m.length * 10 }", 14)]
    [InlineData("public fn run() -> int { let m = [1: Item(2)]; m.clear(); m[5] = Item(7); return m.length * 10 + m[5].power }", 17)]
    [InlineData("public fn run() -> int { let s: Set<int> = [1]; let a = s.add(1); let b = s.add(2); return (a ? 10 : 0) + (b ? 1 : 0) + s.length * 100 }", 201)]
    [InlineData("public fn run() -> int { let s: Set<int> = [1, 2]; let a = s.remove(1); let b = s.remove(1); return (a ? 10 : 0) + (b ? 1 : 0) + (s.contains(2) ? 100 : 0) }", 110)]
    [InlineData("public fn run() -> int { let s = Set<string>(); s.add(\"x\"); s.clear(); return s.length + (s.contains(\"x\") ? 1 : 0) }", 0)]
    [InlineData("public fn run() -> int { let m = Map<int, int>(); for i in 0..1000 { m[i] = i }; for i in 0..1000 { if i % 3 != 0 { m.remove(i) } }; return m.length + m[999] }", 1333)]
    [InlineData("public fn run() -> int { let m = [1: 1]; m.remove(1); m[2] = 2; return m.length * 10 + m[2] }", 12)]
    // Order: the order keys were added, which removing one and adding it again changes.
    [InlineData("public fn run() -> int => order([3: 0, 1: 0, 2: 0])", 312)]
    [InlineData("public fn run() -> int { let m = [3: 0, 1: 0, 2: 0]; m.remove(3); m[3] = 1; m[1] = 5; return order(m) }", 123)]
    [InlineData("public fn run() -> int { let m = Map<int, int>(); for i in 1..10 { m[i] = i }; for i in 1..9 { m.remove(i) }; m[5] = 0; return order(m) }", 95)]
    // Stores whose value changes the map: the value first, then the entry found again.
    [InlineData("public fn run() -> int { let m = [1: 1]; m[1] = grow(m) + 6; return m[1] + m.length }", 108)]
    [InlineData("public fn run() -> int { let m = [1: 2]; m[1] += drop(m); return m[1] }", 7)]
    [InlineData("public fn run() -> int { let m = [1: 2]; m[1] += grow(m); return m[1] }", 3)]
    // An object of a map is read before the value, as the map was.
    [InlineData("public fn run() -> int { let m = [1: Item(9)]; let it = m[1]; m[1].power = wipe(m) + 10; return it.power + m.length }", 11)]
    [InlineData("public fn run() -> int { let m = [1: Item(9)]; let it = m[1]; m[1].power += wipe(m); return it.power + m.length }", 10)]
    // A value that throws adds no key.
    [InlineData("public fn run() -> int { let m: Map<int, Item> = [:]; m[1] = Item(fail()); return 0 }", -1)]
    // For.
    [InlineData("public fn run() -> int => sum([1: 2, 3: 4])", 14)]
    [InlineData("public fn run() -> int { let inv = Inventory(); inv.counts[\"a\"] = 2; inv.counts[\"b\"] = 3; inv.counts[\"a\"] += 1; return inv.total() }", 6)]
    [InlineData("public fn run() -> int { var n = 0; for e in [1: 2, 3: 4] { n += e.0 * e.1 }; return n }", 14)]
    [InlineData("public fn run() -> int { var n = 0; let s: Set<int> = [5, 6]; for x in s { n += x }; return n }", 11)]
    [InlineData("public fn run() -> int { var n = 0; let m = [1: 2, 3: 4]; for (k, v) in m { m[k] = v * 10; n += v }; return n + m[3] }", 46)]
    [InlineData("public fn run() -> int { var n = 0; let m = [1: Item(1), 2: Item(2)]; for (_, it) in m { if it.power == 1 { continue }; n += it.power }; return n }", 2)]
    [InlineData("public fn run() -> int { var n = 0; let m = [1: 1, 2: 2, 3: 3]; m.remove(2); for (k, v) in m { if v == 3 { break }; n += v }; return n }", 1)]
    public void Values(string source, long expected)
    {
        if (expected == -1)
        {
            using var script = new CompiledScript(Types + source);
            int before = script.Instance.LiveBlocks;
            Assert.Equal(Thrud.Runtime.Status.Exception, script.TryCall("run", out _));
            script.Instance.Release(script.Instance.TakeException());
            Assert.Equal(before, script.Instance.LiveBlocks);
            return;
        }

        Assert.Equal(expected, Run(source));
    }

    [Theory]
    [InlineData("public fn run() -> int { let m = [1: 2]; return m[2] }", "KeyNotFoundException")]
    [InlineData("""public fn run() -> int { let m = ["a": 2]; m["b"] += 1; return 0 }""", "KeyNotFoundException")]
    [InlineData("public fn run() -> int { let m = [1: Vec(1, 2)]; m[2].x = 1; return 0 }", "KeyNotFoundException")]
    [InlineData("public fn run() -> int { let m = [1: 2, 5: 6]; for (k, v) in m { m[k + 1] = v }; return 0 }", "InvalidOperationException")]
    [InlineData("public fn run() -> int { let m = [1: 2, 2: 3]; var n = 0; for (k, v) in m { n += drop(m) }; return n }", "InvalidOperationException")]
    [InlineData("public fn run() -> int { let s: Set<int> = [1, 2]; for x in s { s.add(x + 10) }; return 0 }", "InvalidOperationException")]
    [InlineData("public fn run() -> int { let m = [1: Item(1), 2: Item(2)]; for (k, _) in m { m.clear() }; return 0 }", "InvalidOperationException")]
    public void Throws(string source, string exception)
    {
        using var script = new CompiledScript(Types + source);
        int before = script.Instance.LiveBlocks;
        Assert.Equal(Thrud.Runtime.Status.Exception, script.TryCall("run", out _));
        ulong thrown = script.Instance.TakeException();
        Assert.Equal(exception, script.Instance.TypeNameOf(thrown));
        script.Instance.Release(thrown);
        Assert.Equal(before, script.Instance.LiveBlocks);
    }

    [Theory]
    [InlineData("fn f() { let m: Map<(int, int), int> = [:] }", "keys of type (int, int)")]
    [InlineData("fn f() { let m: Map<int?, int> = [:] }", "keys of type int?")]
    [InlineData("fn f() { let m = [1: 2]; let k = m.keys }", "Map.keys")]
    [InlineData("fn f() { let s: Set<int> = [1]; let t = s.union(s) }", "Set.union")]
    [InlineData("fn f() { let m = [1: 2]; let n = [..m] }", "spreads")]
    [InlineData("fn f(m: Map<int, int>) { for ref x in m { } }", "for ref over a map or a set")]
    [InlineData("fn f() -> Map<int, int> => [1: 2]\nfn g() { f()[1] = 1 }", "assigning a value of a map")]
    [InlineData("fn g(x: ref int) { }\nfn f(m: Map<int, int>) { g(ref m[0]) }", "a ref to a value of a map")]
    public void NotYet(string source, string what)
    {
        var diagnostics = CompiledScript.Compile(source).Diagnostics;
        Assert.Contains(diagnostics, d => d.Code == "TH2001" && d.ToString().Contains(what, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("fn f() { let m = [:] }", "TH2121")]
    [InlineData("fn f() { let m = Map() }", "TH2121")]
    [InlineData("fn f() { let s = Set() }", "TH2119")]
    [InlineData("fn f() { let m = [1: null] }", "TH2121")]
    [InlineData("""fn f() { let m = [1: 2, 2: "a"] }""", "TH2122")]
    [InlineData("""fn f() { let m = ["a": 2, "a": 3] }""", "TH2123")]
    [InlineData("fn f() { let s: Set<int> = [1: 2] }", "TH2124")]
    [InlineData("fn f(m: Map<int, int>?) { for (k, v) in m { } }", "TH2079")]
    [InlineData("fn f(m: Map<int, int>?) -> int => m.length", "TH2079")]
    [InlineData("fn f(m: Map<int, int>) { m.length = 3 }", "TH2015")]
    [InlineData("fn f(m: Map<int, int>) -> int => m.entries.length", "TH2042")]
    [InlineData("fn f(m: Map<int, int>) { m[\"a\"] = 1 }", "TH2008")]
    [InlineData("fn f(m: Map<int, int>) { m.add(1) }", "TH2021")]
    [InlineData("fn f(s: Set<int>) -> int => s[0]", "TH2109")]
    public void Errors(string source, string code) => Assert.Contains(code, CompiledScript.Codes(source));

    [Fact]
    public void Listing()
    {
        string listing = CompiledScript.Disassemble(Types + """
            public fn run() -> int {
                let m = Map<int, int>()
                for i in 0..100 { m[i] = i }
                var n = 0
                for (k, v) in m { n += v }
                for i in 0..100 { n += m[i] }
                m[3] += 1
                return n + (m.get(7) ?? 0)
            }
            """);
        output.WriteLine(listing);
    }
}
