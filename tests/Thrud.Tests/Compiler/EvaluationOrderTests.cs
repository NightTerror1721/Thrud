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

    /// <summary>A method that changes an item stores it back where the item is after the arguments, which may move it.</summary>
    [Fact]
    public void ItemsAreFoundAgainAfterTheArguments() => Assert.Equal(0, Run("""
        struct P { var v: int
         fn put(x: int, y: int) { v = x * 10 + y } }
        class H { public let ps: List<P> = [P(0)]
         public let m: Map<int, P> = [1: P(0)]
         public fn grow() -> int { for i in 0..50 { ps.add(P(i))
           m[i + 10] = P(i) }
          return 3 } }
        fn set(ref p: P, x: int, y: int) { p.v = x * 10 + y }
        fn cl<T: Comparable<T>>(xs: List<T>) -> int { var c = 0
         let first = xs[0]
         let f = (x: T) => { if x > first { c += 1 } }
         for x in xs { f(x) }
         return c }
        class Base<T: Comparable<T>> { public virtual fn lt(a: T, b: T) -> bool => a < b }
        class Sub<T: Comparable<T>>: Base<T> { public override fn lt(a: T, b: T) -> bool => !super.lt(a, b) }
        var bad = 0
        fn ck(a: int, b: int, n: int) { if a != b { bad += 1
          print($"{n}: {a} / {b}") } }
        public fn run() -> int {
         let yes = bad == 0
         var h = H()
         h.ps[0].put(yes ? h.grow() : 1, 4)
         ck(h.ps[0].v, 34, 1)
         h = H()
         h.ps[0].put(h.grow(), 4)
         ck(h.ps[0].v, 34, 2)
         h = H()
         h.ps[0].put(y: h.grow(), x: 4)
         ck(h.ps[0].v, 43, 3)
         h = H()
         h.m[1].put(yes ? h.grow() : 1, 4)
         ck(h.m[1].v, 34, 4)
         h = H()
         h.m[1].put(h.grow(), 4)
         ck(h.m[1].v, 34, 5)
         h = H()
         let ps = [P(0), P(0)]
         let ar: P[] = [P(0), P(0)]
         var i = 0
         ps[i].put(7, i++)
         ck(ps[0].v, 70, 7)
         i = 0
         ar[i].put(7, i++)
         ck(ar[0].v, 70, 8)
         i = 0
         i = 0
         ps[i].put(y: i++, x: 9)
         ck(ps[0].v, 90, 10)
         i = 0
         set(ref ar[i], yes ? 8 : 1, i++)
         ck(ar[0].v, 80, 11)
         i = 0
         ps[i].put(y: 1, x: i++ + 3)
         ck(ps[0].v, 31, 16)
         ck(cl(["b", "a", "c", "d"]), 2, 12)
         ck(cl([2, 1, 3]), 1, 13)
         let s = Sub<string>()
         let b: Base<string> = s
         ck(b.lt("a", "b") ? 1 : 0, 0, 14)
         ck(Sub<int>().lt(2, 1) ? 1 : 0, 1, 15)
         return bad }
        """));

    /// <summary>The same with references in the item, setters, and calls that give the index.</summary>
    [Fact]
    public void ItemsWithReferencesAreStoredBack() => Assert.Equal(0, Run("""
        struct Q { var v: int
         var n: string
         var w: string = "w"
         fn put(x: int, y: int) -> string { v = x * 10 + y
          n = $"{v}"
          return $"r{v}" }
         prop s: string { get => n
          set { n = value
           v += 1 } } }
        struct O { var a: int
         var q: Q }
        class K { public let xs: List<Q> = [Q(0, "a")]
         public let m: Map<string, Q> = ["k": Q(0, "a")]
         public fn grow() -> int { for i in 0..40 { xs.add(Q(i, $"{i}"))
           m[$"{i}"] = Q(i, "z") }
          return 3 }
         public fn drop() -> int { xs.clear()
          m.clear()
          return 1 } }
        fn f(n: int) -> int => n
        fn mk(a: Q[]) -> Q[] => a
        fn last(a: Q[], n: int) -> string { return a[f(n)].put(5, 6) }
        var bad = 0
        fn ck(a: string, b: string, n: int) { if a != b { bad += 1
          print($"{n}: {a} / {b}") } }
        public fn run() -> int {
         let a: Q[] = [Q(0, "a"), Q(0, "b")]
         ck(a[1].put(3, 4) + a[1].n, "r3434", 1)
         ck(a[f(1)].put(3, 5) + a[1].n, "r3535", 2)
         ck(mk(a)[f(0)].put(3, f(6)) + a[0].n, "r3636", 3)
         a[f(1)].s = $"t{f(1)}"
         ck(a[1].n + $"{a[1].v}" + a[1].w, "t136w", 4)
         a[f(1)].s += $"t{f(1)}"
         ck(a[1].n, "t1t1", 5)
         var os: O[] = [O(1, Q(0, "x"))]
         os[f(0)].q.put(4, 5)
         ck(os[0].q.n, "45", 6)
         let k = K()
         k.xs[0].put(k.grow(), 4)
         ck(k.xs[0].n, "34", 7)
         k.xs[f(0)].s = $"g{k.grow()}"
         ck(k.xs[0].n, "g3", 8)
         k.m["k"].put(k.grow(), 5)
         ck(k.m["k"].n, "35", 9)
         k.m["k"].s += $"g{k.grow()}"
         ck(k.m["k"].n, "35g3", 10)
         k.m[$"{f(7)}"].put(1, 2)
         ck(k.m["7"].n, "12", 11)
         var e = 0
         try { k.xs[0].put(k.drop(), 4) } catch x: IndexOutOfRangeException { e += 1 }
         k.grow()
         try { k.m["7"].put(k.drop(), 4) } catch x: KeyNotFoundException { e += 2 }
         ck($"{e}", "3", 12)
         a[f(1)].put(7, 7)
         ck(a[1].n + last(a, 0) + a[0].n, "77r5656", 13)
         let z: Q[] = []
         try { z[f(0)].put(1, 1) } catch x: IndexOutOfRangeException { e += 4 }
         k.xs[k.grow()].put(k.grow(), k.xs.length)
         ck($"{e}{k.xs[3].v}{k.xs.length}", "711080", 14)
         return bad }
        """));

    /// <summary>The object, the indexes and the value of a store in a property run once, in that order, also when the value changes a variable used before it.</summary>
    [Fact]
    public void PartsOfAPropertyRunOnce() => Assert.Equal(0, Run("""
        struct P { var v: int
         var w: int
         prop s: int { get => v
          set { v = value } }
         prop this[i: int]: int { get => i == 0 ? v : w
          set { if i == 0 { v = value } else { w = value } } } }
        class C { public var v: int = 0
         public var w: int = 0
         public prop this[i: int]: int { get => i == 0 ? v : w
          set { if i == 0 { v = value } else { w = value } } } }
        var g = 0
        fn f() -> int { g += 1
         return g - 1 }
        var a: P[] = []
        var l: List<P> = []
        var m: Map<int, P> = [:]
        var c = C()
        var bad = 0
        fn new() { g = 0
         a = [P(0, 0), P(0, 0)]
         l = [P(0, 0), P(0, 0)]
         m = [0: P(0, 0), 1: P(0, 0)]
         c = C() }
        fn ck(x: string, y: string) { if x != y { bad += 1
          print($"{x} / {y}") }
         new() }
        public fn run() -> int {
         new()
         var i = 0
         var z = 0
         a[f()].s += 5
         ck($"{g} {a[0]}", "1 P(v: 5, w: 0)")
         a[f()].s++
         ck($"{g} {a[0]}", "1 P(v: 1, w: 0)")
         z = a[f()].s++
         ck($"{g} {a[0]} {z}", "1 P(v: 1, w: 0) 0")
         z = a[f()].s = 7
         ck($"{g} {a[0]} {z}", "1 P(v: 7, w: 0) 7")
         z = l[f()][f()]--
         ck($"{g} {l[0]} {z}", "2 P(v: 0, w: -1) 0")
         z = --m[f()].s
         ck($"{g} {m[0]} {z}", "1 P(v: -1, w: 0) -1")
         c[f()]++
         ck($"{g} {c.v}", "1 1")
         z = ++a[f()][i++]
         ck($"{g} {a[0]} {i} {z}", "1 P(v: 1, w: 0) 1 1")
         i = 0
         a[0][i] = i++ + 5
         ck($"{a[0]}", "P(v: 5, w: 0)")
         i = 0
         a[0][i] += i++ + 5
         ck($"{a[0]}", "P(v: 5, w: 0)")
         i = 0
         c[i] += i++ + 5
         ck($"{c.v} {c.w}", "5 0")
         i = 0
         z = c[i] = i++ + 5
         ck($"{c.v} {c.w} {z}", "5 0 5")
         var d = C()
         let e = d
         let four = () => { d = C()
          return 4 }
         z = d[0] = four()
         ck($"{e.v} {d.v}", "4 0")
         a = []
         l = []
         m = [:]
         c = C()
         return bad }
        """));
}
