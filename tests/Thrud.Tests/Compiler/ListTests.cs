using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Lists: made empty or from a literal, their items read, written and counted, the members that add and
/// remove, and for over them. Each program runs on the VM, and every object it makes must be gone when it ends.
/// </summary>
public sealed class ListTests(ITestOutputHelper output)
{
    private const string Types = """
        class Item {
            var power: int
            constructor(power: int) { this.power = power }
        }

        struct Vec { var x: int; var y: int }

        class Bag {
            var items: List<Item> = []
            fn total() -> int {
                var n = 0
                for it in items { n += it.power }
                return n
            }
        }

        var shared: List<int> = [1, 2, 3]

        fn sum(xs: List<int>) -> int {
            var total = 0
            for x in xs { total += x }
            return total
        }

        fn squares(n: int) -> List<int> {
            var result = List<int>()
            for i in 0..n { result.add(i * i) }
            return result
        }

        fn grow(xs: List<int>) -> int {
            for i in 0..100 { xs.add(i) }
            return 1
        }

        fn fill(xs: List<Vec>) -> int {
            for i in 0..100 { xs.add(Vec(i, i)) }
            return 5
        }

        fn wipe(xs: List<Item>) -> int {
            xs.clear()
            return 1
        }

        fn empty(xs: List<int>) -> int {
            xs.clear()
            return 1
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
    // Making lists.
    [InlineData("public fn run() -> int { let l = [1, 2, 3]; return l.length }", 3)]
    [InlineData("public fn run() -> int { let l: List<int> = []; return l.length }", 0)]
    [InlineData("public fn run() -> int { let l = List<int>(); return l.length }", 0)]
    [InlineData("public fn run() -> int { let l: List<int> = List(); l.add(4); return l[0] }", 4)]
    [InlineData("public fn run() -> int { let l: List<int> = [2: 5, 0: 1]; return l.length * 100 + l[0] * 10 + l[1] + l[2] }", 315)]
    [InlineData("public fn run() -> int { let l = [1, 2.5]; return int(l[1] * 2.0) }", 5)]
    [InlineData("public fn run() -> int { let l = [Item(3), Item(4)]; return l[0].power + l[1].power }", 7)]
    [InlineData("public fn run() -> int { let l = [Vec(1, 2), Vec(3, 4)]; return l[1].x * 10 + l[1].y }", 34)]
    [InlineData("""public fn run() -> int { let l = ["a", "bc"]; return l[0].byteLength + l[1].byteLength }""", 3)]
    [InlineData("public fn run() -> int { let l = [[1, 2], [3]]; return l[0].length * 10 + l[1][0] }", 23)]
    [InlineData("public fn run() -> int { let l: List<Item?> = [null, Item(2)]; return l[1]?.power ?? 0 }", 2)]
    // Items.
    [InlineData("public fn run() -> int { var l = [1, 2, 3]; l[1] = 20; l[2] += 5; l[0]++; return l[0] + l[1] + l[2] }", 30)]
    [InlineData("public fn run() -> int { let l = [Vec(1, 2)]; l[0].x = 7; l[0].y += 1; return l[0].x * 10 + l[0].y }", 73)]
    [InlineData("public fn run() -> int { let l = [Item(1)]; l[0] = Item(5); l[0].power += 1; return l[0].power }", 6)]
    [InlineData("public fn run() -> int { var i = 0; let l = [10, 20, 30]; let x = l[i++]; return x + l[i] + i }", 31)]
    [InlineData("public fn run() -> int => squares(4)[3]", 9)]
    [InlineData("public fn run() -> int { shared[0] = 10; return sum(shared) }", 15)]
    // Stores whose index or value makes the list grow: into its new array.
    [InlineData("public fn run() -> int { let l = [5, 6]; l[grow(l)] = 7; return l[1] }", 7)]
    [InlineData("public fn run() -> int { let l = [5, 6]; l[1] = grow(l) + 6; return l[1] }", 7)]
    [InlineData("public fn run() -> int { let l = [5, 6]; l[1] += grow(l); return l[1] }", 7)]
    [InlineData("public fn run() -> int { let l = [Vec(1, 2)]; l[0].x = fill(l); return l[0].x * 1000 + l.length }", 5101)]
    [InlineData("public fn run() -> int { let l = [Vec(1, 2)]; l[0].y += fill(l); return l[0].y }", 7)]
    // An object of a list is read before the value, as the list was.
    [InlineData("public fn run() -> int { let l = [Item(9)]; let it = l[0]; l[0].power = wipe(l) + 10; return it.power + l.length }", 11)]
    [InlineData("public fn run() -> int { let l = [Item(9)]; let it = l[0]; l[0].power += wipe(l); return it.power + l.length }", 10)]
    // Members.
    [InlineData("public fn run() -> int { let l = [1, 2]; return (l.isEmpty ? 1 : 0) + (List<int>().isEmpty ? 10 : 0) }", 10)]
    [InlineData("public fn run() -> int { let l = [4, 5, 6]; return (l.first ?? 0) * 10 + (l.last ?? 0) }", 46)]
    [InlineData("public fn run() -> int { let l = List<int>(); return (l.first ?? 7) + (l.last ?? 8) }", 15)]
    [InlineData("public fn run() -> int { var l = List<int>(); for i in 0..1000 { l.add(i) }; return l.length + l[999] }", 1999)]
    [InlineData("public fn run() -> int { let l = [1, 2, 3]; let a = l.pop() ?? 0; let b = l.pop() ?? 0; return a * 10 + b + l.length * 100 }", 132)]
    [InlineData("public fn run() -> int { let l = List<int>(); return l.pop() ?? -1 }", -1)]
    [InlineData("public fn run() -> int { let l = [Item(1), Item(2)]; let it = l.pop(); return (it?.power ?? 0) + l.length * 10 }", 12)]
    [InlineData("public fn run() -> int { let l = [Item(1), Item(2)]; l.clear(); l.add(Item(7)); return l.length * 10 + l[0].power }", 17)]
    [InlineData("public fn run() -> int { let l = [1, 2, 3]; l.insert(0, 9); l.insert(4, 8); l.insert(2, 7); return l[0] * 100000 + l[1] * 10000 + l[2] * 1000 + l[3] * 100 + l[4] * 10 + l[5] }", 917238)]
    [InlineData("public fn run() -> int { let l = [1, 2, 3, 4]; l.removeAt(1); return l[0] * 100 + l[1] * 10 + l[2] + l.length * 1000 }", 3134)]
    [InlineData("public fn run() -> int { let l = [1, 2, 3, 4]; l.removeSwap(0); return l[0] * 100 + l[1] * 10 + l[2] + l.length * 1000 }", 3423)]
    [InlineData("public fn run() -> int { let l = [Item(1), Item(2), Item(3)]; l.removeAt(0); l.removeSwap(0); return l[0].power + l.length * 10 }", 13)]
    [InlineData("public fn run() -> int { let l = List<int>(); l.reserve(50); for i in 0..50 { l.add(1) }; return l.length }", 50)]
    [InlineData("public fn run() -> int { let l = [1, 2, 3]; let a = l.toArray(); l[0] = 9; return a[0] * 10 + a.length }", 13)]
    [InlineData("public fn run() -> int { let l = [Item(3)]; let a = l.toArray(); l.clear(); return a[0].power }", 3)]
    [InlineData("public fn run() -> int { let l = [Vec(1, 2)]; l.add(Vec(3, 4)); l.insert(0, Vec(5, 6)); return l[0].x + l[2].y * 10 }", 45)]
    // For.
    [InlineData("public fn run() -> int => sum([1, 2, 3, 4])", 10)]
    [InlineData("public fn run() -> int { let b = Bag(); b.items.add(Item(2)); b.items.add(Item(3)); return b.total() }", 5)]
    [InlineData("public fn run() -> int { var n = 0; for v in [Vec(1, 2), Vec(3, 4)] { n += v.x * v.y }; return n }", 14)]
    [InlineData("public fn run() -> int { var n = 0; var l = [1, 2]; for x in l { l = [5, 6, 7]; n += x }; return n + l.length }", 6)]
    [InlineData("public fn run() -> int { var n = 0; let l = [1, 2, 3]; for x in l { l[2] = 10; n += x }; return n }", 13)]
    [InlineData("public fn run() -> int { var n = 0; let l = [Item(1), Item(2)]; for it in l { if it.power == 1 { continue }; n += it.power }; return n }", 2)]
    [InlineData("public fn run() -> int { var n = 0; let l = [1, 2, 3]; for x in l { if x == 2 { break }; n += x }; return n }", 1)]
    [InlineData("public fn run() -> int { var n = 0; let l = [[1, 2], [3]]; for inner in l { for x in inner { n += x } }; return n }", 6)]
    public void Values(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int { let l = [1, 2]; return l[2] }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let l = [1, 2]; l[-1] = 3; return 0 }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let l = List<int>(); l.reserve(8); return l[0] }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let l = [1]; l.removeAt(1); return 0 }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let l = [1]; l.insert(2, 5); return 0 }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let l = [1, 2]; l[0] = empty(l); return 0 }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let l = [1, 2]; l[1] += empty(l); return 0 }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let l = [1, 2]; for x in l { l.add(x) }; return 0 }", "InvalidOperationException")]
    [InlineData("public fn run() -> int { let l = [1, 2]; var n = 0; for x in l { n += grow(l) }; return n }", "InvalidOperationException")]
    [InlineData("public fn run() -> int { let l = [Item(1), Item(2)]; for x in l { l.removeAt(0) }; return 0 }", "InvalidOperationException")]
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
    [InlineData("fn f() { let l = [1, 2]; let m = [..l] }", "spreads")]
    [InlineData("fn f() { let l = [1, 2]; let m = l[0..1] }", "slices")]
    [InlineData("fn f() { let l = [1, 2]; l.sort() }", "List.sort")]
    [InlineData("fn f() { let l = [1, 2]; let b = l.contains(1) }", "List.contains")]
    [InlineData("fn f(l: List<int>) { for ref x in l { } }", "for ref")]
    [InlineData("fn f() -> List<int> => [1]\nfn g() { f()[0] = 1 }", "assigning an item of a list")]
    [InlineData("fn f() { let m = [1: 2] }", "maps")]
    [InlineData("fn g(x: ref int) { }\nfn f(l: List<int>) { g(ref l[0]) }", "a ref to an item of a list")]
    public void NotYet(string source, string what)
    {
        var diagnostics = CompiledScript.Compile(source).Diagnostics;
        Assert.Contains(diagnostics, d => d.Code == "TH2001" && d.ToString().Contains(what, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("fn f() { let l = [] }", "TH2119")]
    [InlineData("fn f() { let l = List() }", "TH2119")]
    [InlineData("fn f() { let l = [null] }", "TH2119")]
    [InlineData("""fn f() { let l = [1, "a"] }""", "TH2120")]
    [InlineData("fn f(l: List<int>?) { for x in l { } }", "TH2079")]
    [InlineData("fn f(l: List<int>?) -> int => l.length", "TH2079")]
    [InlineData("fn f(l: List<int>?) -> int => l[0]", "TH2079")]
    [InlineData("fn f(l: List<int>) { l.length = 3 }", "TH2015")]
    [InlineData("fn f(l: List<int>) -> int => l.items.length", "TH2042")]
    [InlineData("fn f(l: List<int>) { l.add(\"a\") }", "TH2008")]
    [InlineData("fn f(l: List<int>) { l.add(1, 2) }", "TH2021")]
    [InlineData("fn f(l: List<int>) { let x = l.add(1) }", "TH2034")]
    public void Errors(string source, string code) => Assert.Contains(code, CompiledScript.Codes(source));

    [Fact]
    public void Listing()
    {
        string listing = CompiledScript.Disassemble(Types + """
            public fn run() -> int {
                let l = List<int>()
                for i in 0..100 { l.add(i) }
                var n = 0
                for x in l { n += x }
                for i in 0..l.length { n += l[i] }
                return n
            }
            """);
        output.WriteLine(listing);
    }
}
