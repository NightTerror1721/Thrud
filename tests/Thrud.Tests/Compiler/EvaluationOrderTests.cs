using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>What runs, and in which order: the right side of <c>&amp;&amp;</c> and <c>||</c> only when needed, and operands as written.</summary>
public sealed class EvaluationOrderTests
{
    private static int Run(string source)
    {
        using var script = new CompiledScript(source);
        int before = script.Instance.LiveBlocks;
        int result = (int)script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return result;
    }

    [Fact]
    public void WhatIsNotNeededDoesNotRun() => Assert.Equal(63, Run("""
        var log = ""
        fn a(n: int) -> int { log += $"a{n}"
         return n }
        class C { public let xs: List<int> = []
         public fn grow() -> int { xs.add(7)
          return 1 } }
        fn two(x: int, y: int) -> bool => x < y
        fn before(xs: List<int>, k: int) -> bool => k > 0 && xs[k - 1] > xs[k]
        fn sort(xs: List<int>) { for i in 1..xs.length { var j = i
          while j > 0 && xs[j] < xs[j - 1] { let t = xs[j]
           xs[j] = xs[j - 1]
           xs[j - 1] = t
           j -= 1 } } }
        public fn run() -> int { var r = 0
         let c = C()
         if c.grow() + c.xs[0] == 8 { r += 1 }
         if !before([1, 2], 0) && before([2, 1], 1) { r += 2 }
         let s = [5, 2, 9, 1]
         sort(s)
         if s[0] * 1000 + s[1] * 100 + s[2] * 10 + s[3] == 1259 { r += 4 }
         let k = 0
         let m = ["x": 1]
         let xs = [1]
         if k > 0 && two(y: a(2), x: a(1)) || k > 0 && xs[a(5)] > 0 || k > 0 && m["y"] > 0 { r += 1000 }
         if k == 0 || xs[4] > 0 { r += 8 }
         if log == "" { r += 16 }
         let d = two(a(5), a(6)) == two(y: a(8), x: a(7))
         if d && log == "a5a6a8a7" { r += 32 }
         log = ""
         return r }
        """));

    [Fact]
    public void OperandsRunAsWritten() => Assert.Equal(5, Run("""
        var log = ""
        fn a(n: int) -> int { log += $"a{n}"
         return n }
        class C { public let xs: List<int> = []
         public fn grow() -> int { xs.add(7)
          return 1 } }
        fn two(x: int, y: int) -> bool => x < y
        struct P { var v: int
         fn put(x: int, y: int) { v = x * 10 + y } }
        struct Q { let a: int
         let b: int }
        fn x3(r: int) -> int { log = ""
         return r }
        fn inc() -> int {
         return 0 }
        fn pair(x: int, y: int) -> int => x * 10 + y
        var g = 0
        fn bump() -> int { g += 1
         return g }
        var bad = 0
        var n = 0
        fn ck(a: string, b: string) { n += 1
         if a != b { bad += 1 } }
        public fn run() -> int {
         let ps = [P(0), P(0)]
         let ar: P[] = [P(0), P(0)]
         ps[a(1)].put(y: a(2), x: a(3))
         ar[a(1)].put(y: a(4), x: a(5))
         ck($"{log} {ps[1].v} {ar[1].v}", "a1a2a3a1a4a5 32 54")
         log = ""
         var i = 0
         ps[i].put(a(0) == 0 ? 7 : 8, i++)
         ar[i].put(a(0) == 0 ? 7 : 8, i++)
         ar[i - 2].put(i++, 4)
         ck($"{log} {ps[0].v} {ar[0].v} {ar[1].v} {i}", "a0a0 70 24 71 3")
         ck($"{pair(y: g, x: bump())} {pair(y: g + 1, x: bump())}", "10 22")
         log = ""
         let q = a(9) + Q(b: a(1), a: a(2)).a
         ck($"{log} {q}", "a9a1a2 11")
         log = ""
         let k = 0
         let fs = [bump]
         if k > 0 && fs[3] == bump { return 1 }
         if k > 0 && ps[9].v > 0 || k < 0 && pair(ps[8].v, 1) > 2 { return 2 }
         let xs = [1, 2, 3]
         var s = 0
         for j in 0..5 { if j < xs.length && xs[j] > 1 { s += xs[j] } }
         xs[xs[0]] = xs[2]
         xs[0] += xs[xs[0]]
         ck($"{s} {xs[0]} {xs[1]}", "5 4 3")
         return bad * 100 + n }
        """));
}
