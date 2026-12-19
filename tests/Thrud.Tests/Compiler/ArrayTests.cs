using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Arrays: made with Array, with a fill or from a literal; their elements read, written and passed by
/// reference; for over them. Each program runs on the VM, and every object it makes must be gone when it ends.
/// </summary>
public sealed class ArrayTests(ITestOutputHelper output)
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

        struct Vec { var x: float; var y: float; var z: float }

        struct Slot { var item: Item?; var count: int }

        enum Mood { Calm, Angry }

        class Bag {
            var items: Item[] = [Item(1), Item(2)]
            var counts: int[] = Array<int>(4)
        }

        var shared: int[] = [5, 6, 7]

        fn sum(xs: int[]) -> int {
            var total = 0
            for x in xs { total += x }
            return total
        }

        fn bump(ref v: int) { v += 100 }

        fn squares(n: int) -> int[] {
            let a = Array<int>(n)
            for i in 0..n { a[i] = i * i }
            return a
        }


        """;

    [Theory]
    // Making them: zeros, a fill, literals, indexed literals, length.
    [InlineData("public fn run() -> int { let a = Array<int>(5); return a.length }", 5)]
    [InlineData("public fn run() -> int { let a: int[] = Array(3); return a.length + a[2] }", 3)]
    [InlineData("public fn run() -> int { let a = Array(4, fill: 7); return sum(a) }", 28)]
    [InlineData("public fn run() -> int { let a: int[] = [1, 2, 3]; return sum(a) }", 6)]
    [InlineData("public fn run() -> int { let a: int[] = []; return a.length }", 0)]
    [InlineData("public fn run() -> int { let a: int[] = [0: 10, 3: 40]; return a.length * 1000 + a[0] + a[1] + a[3] }", 4050)]
    [InlineData("public fn run() -> int => sum(squares(4))", 14)]
    [InlineData("public fn run() -> int => sum([4, 5])", 9)]
    // Elements: write, compound, increment, of every width.
    [InlineData("public fn run() -> int { let a = Array<int>(3); a[1] = 5; a[1] += 2; a[1]++; return a[1] }", 8)]
    [InlineData("public fn run() -> int { let a = Array<u8>(2); a[0] = 250; a[0] += 10; return a[0] }", 4)]
    [InlineData("public fn run() -> int { let a = Array<i16>(2); a[1] = -3; return a[1] * 2 }", -6)]
    [InlineData("public fn run() -> int { let a = Array<i64>(2); a[1] = 5_000_000_000; return int(a[1] / 1_000_000_000) }", 5)]
    [InlineData("public fn run() -> int { let a = Array<bool>(2); a[1] = true; return a[1] ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { let a = Array<Mood>(2); a[1] = .Angry; return a[0] == .Calm && a[1] == .Angry ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { let a = Array<int>(3); var i = 0; a[i++] += 5; a[i++] = 6; return a[0] * 10 + a[1] + i * 100 }", 256)]
    [InlineData("public fn run() -> int { let a = Array<int>(3); var i = 1; let old = a[i]++; return old * 10 + a[1] }", 1)]
    [InlineData("public fn run() -> int { let a = Array<int>(2); bump(ref a[1]); return a[1] }", 100)]
    [InlineData("public fn run() -> int { let a = Array<int>(3); var i = 0; a[i] = i++ + 5; a[i] = (i = 2) + 10; return a[0] * 100 + a[1] * 10 + a[2] + i }", 622)]
    [InlineData("public fn run() -> int { let a = Array<Vec>(3); var i = 0; a[i] = Vec(float(i++), 1.0, 2.0); return int(a[0].y) * 10 + i }", 11)]
    // Structs and values with parts.
    [InlineData("public fn run() -> int { let a = Array<Vec>(2); a[1].y = 2.5; a[1].x += 1.0; let v = a[1]; return int(v.x * 10.0 + v.y) }", 12)]
    [InlineData("public fn run() -> int { let a: Vec[] = [Vec(1.0, 2.0, 3.0), Vec(4.0, 5.0, 6.0)]; a[0] = a[1]; return int(a[0].z + a[1].x) }", 10)]
    [InlineData("public fn run() -> int { let a = Array<(int, int)>(2); a[0] = (3, 4); return a[0].0 * a[0].1 }", 12)]
    [InlineData("public fn run() -> int { let a = Array<int?>(2); a[1] = 9; return (a[0] ?? 1) + a[1]! }", 10)]
    // References: objects, arrays of arrays, structs with references, fields and globals.
    [InlineData("public fn run() -> int { let a: Item[] = [Item(3), Item(4)]; a[0] = a[1]; return a[0].power + a[1].power }", 8)]
    [InlineData("public fn run() -> int { let a = Array<Item?>(3); a[2] = Item(6); return a[2]!.power + (a[0]?.power ?? 1) }", 7)]
    [InlineData("public fn run() -> int { let g: int[][] = [[1, 2], [3]]; g[1][0] += 10; return g[0][1] + g[1][0] + g.length }", 17)]
    [InlineData("public fn run() -> int { let a = Array<Slot>(2); a[0].item = Item(5); a[1] = a[0]; a[0].item = null; return a[1].item!.power }", 5)]
    [InlineData("public fn run() -> int { let b = Bag(); b.counts[2] = 3; b.items[1] = Item(8); return b.items[0].power + b.items[1].power + b.counts[2] }", 12)]
    [InlineData("public fn run() -> int { shared[0] += 1; return sum(shared) }", 19)]
    [InlineData("public fn run() -> int { var a: int[] = [1]; a = [a[0] + 1, 5]; return a[0] + a.length }", 4)]
    [InlineData("public fn run() -> int { var a: int[]? = null; a = [3]; return a?.length ?? 0 }", 1)]
    [InlineData("public fn run() -> int { let names = Array(3, fill: Item(2)); names[0].power = 9; return names[1].power }", 9)]
    // == on arrays is identity.
    [InlineData("public fn run() -> int { let a: int[] = [1]; let b = a; let c: int[] = [1]; return (a == b ? 10 : 0) + (a == c ? 1 : 0) }", 10)]
    // for over arrays.
    [InlineData("public fn run() -> int { var n = 0; let vs: Vec[] = [Vec(1.0, 0.0, 0.0), Vec(2.0, 0.0, 0.0)]; for v in vs { n += int(v.x) }; return n }", 3)]
    [InlineData("public fn run() -> int { var n = 0; let a: Item[] = [Item(1), Item(2), Item(3)]; for it in a { if it.power == 2 => continue; n += it.power }; return n }", 4)]
    [InlineData("public fn run() -> int { var n = 0; for _ in Array<int>(7) { n++ }; return n }", 7)]
    // The element of a for is borrowed only when the body stores no reference.
    [InlineData("public fn run() -> int { var n = 0; let a: Item[] = [Item(1), Item(2)]; shared[0] = 0; for it in a { a[1] = Item(9); n += it.power }; return n }", 10)]
    [InlineData("public fn run() -> int { var n = 0; let a: Item[] = [Item(1), Item(2)]; shared[0] = 0; for it in a { n += it.power }; return n }", 3)]
    // Values read once before a loop: the length of a let, never that of a var; constants stored in a loop.
    [InlineData("public fn run() -> int { var a: int[] = [1]; var n = 0; while n < 10 { if a.length < 3 { a = [1, 2, 3] }; n += a.length }; return n }", 12)]
    [InlineData("public fn run() -> int { var n = 0; for k in 1..4 { let a = Array<int>(k); var j = 0; while j < a.length { a[j] = 7; j += 1 }; n += sum(a) }; return n }", 42)]
    [InlineData("public fn run() -> int { var n = 0; for k in 0..3 { let m: int[]? = k > 0 ? squares(k) : null; if let a = m { for i in 0..a.length { a[i] = 1 }; n += sum(a) } }; return n }", 3)]
    [InlineData("public fn run() -> int { let b = Bag(); for i in 0..4 { b.counts[i] = 2; shared[i % 3] = 1 }; return sum(b.counts) + sum(shared) }", 11)]
    public void Values(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int { let a = Array<int>(2); return a[2] }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let a = Array<int>(2); a[-1] = 1; return 0 }", "IndexOutOfRangeException")]
    [InlineData("public fn run() -> int { let n = -1; return Array<int>(n).length }", "IndexOutOfRangeException")]
    public void Throws(string source, string exception)
    {
        using var script = new CompiledScript(Types + source);
        Assert.Equal(Thrud.Runtime.Status.Exception, script.TryCall("run", out _));
        ulong thrown = script.Instance.TakeException();
        Assert.Equal(exception, script.Instance.TypeNameOf(thrown));
        script.Instance.Release(thrown);
    }

    [Theory]
    [InlineData("fn f() { let a: int[] = [1, 2]; let b: int[] = [..a] }", "spreads")]
    [InlineData("fn f() { let a: int[] = [1, 2]; let b = a[0..1] }", "slices")]
    [InlineData("fn f() { let a = [1, 2] }", "lists")]
    [InlineData("fn f() { let a: int[] = Array(3, i => i) }", "functions as values")]
    [InlineData("fn f(a: int[]) { for ref x in a { } }", "for ref")]
    [InlineData("fn f() { let a: int[3] = [1, 2, 3] }", "fixed arrays")]
    [InlineData("fn f(a: int[]) { for (x, y) in a { } }", "destructuring")]
    public void NotYet(string source, string what)
    {
        var diagnostics = CompiledScript.Compile(source).Diagnostics;
        Assert.Contains(diagnostics, d => d.Code == "TH2001" && d.ToString().Contains(what, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("fn f(a: int[]?) { for x in a { } }", "TH2079")]
    [InlineData("fn f(a: int[]?) -> int => a.length", "TH2079")]
    [InlineData("fn f(a: int[]?) -> int => a[0]", "TH2079")]
    [InlineData("fn f(a: int[]) { a.length = 3 }", "TH2045")]
    public void Errors(string source, string code) => Assert.Contains(code, CompiledScript.Codes(source));

    [Fact]
    public void Listing()
    {
        string listing = CompiledScript.Disassemble(Types + """
            public fn run() -> int => sum(squares(4))
            fn step(ps: Vec[], vs: Vec[], dt: float) {
                for i in 0..ps.length {
                    ps[i].x += vs[i].x * dt
                    ps[i].y += vs[i].y * dt
                }
            }
            fn grid(g: int[][], x: int, y: int) { g[y][x] += 1 }
            fn powers(items: Item[]) -> i64 {
              var sum: i64 = 0
              for round in 0..10 {
                for it in items { sum += it.power }
              }
              return sum
            }
            fn sieve() -> i64 {
              let composite = Array<bool>(100000)
              var count = 0
              for i in 2..composite.length {
                if !composite[i] {
                  count += 1
                  var j = i + i
                  while j < composite.length {
                    composite[j] = true
                    j += i
                  }
                }
              }
              return count
            }
            """);
        output.WriteLine(listing);
    }
}
