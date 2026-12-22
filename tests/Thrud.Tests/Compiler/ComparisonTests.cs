using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>Comparable</c>, <c>compareTo</c> and the operators <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c> and <c>&gt;=</c> that come from it.</summary>
public sealed class ComparisonTests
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
    public void TypesWithAnOrderCompare() => Assert.Equal(22, Run("""
        struct V: Comparable<V> { let n: int
         fn compareTo(other: V) -> int => n - other.n }
        struct Big: Comparable<Big>, Comparable<int> { let n: int
         fn compareTo(other: Big) -> int => n.compareTo(other.n)
         fn compareTo(other: int) -> int => n.compareTo(other) }
        class A: Comparable<A> { public let n: int
         constructor(n: int) { this.n = n }
         public virtual fn compareTo(other: A) -> int => n - other.n }
        class B: A { constructor(n: int): super(n) { }
         public override fn compareTo(other: A) -> int => other.n - n }
        enum Lv: Comparable<Lv> { Lo
         Hi
         fn compareTo(other: Lv) -> int => int(this).compareTo(int(other)) }
        interface Ranked: Comparable<Ranked> { readonly fn rank() -> int }
        class R: Ranked { public let k: int
         constructor(k: int) { this.k = k }
         public readonly fn rank() -> int => k
         public fn compareTo(other: Ranked) -> int => k - other.rank() }
        fn max<T: Comparable<T>>(a: T, b: T) -> T => if a > b { a } else { b }
        fn cmp<T: Comparable<T>>(a: T, b: T) -> int => a.compareTo(b)
        fn sort<T>(xs: List<T>) where T: Comparable<T> { for i in 1..xs.length { var j = i
          while j > 0 && xs[j] < xs[j - 1] { let t = xs[j]
           xs[j] = xs[j - 1]
           xs[j - 1] = t
           j -= 1 } } }
        class Heap<T: Comparable<T>> { let l: List<T> = []
         public fn push(x: T) { l.add(x) }
         public virtual fn top() -> T { var b = l[0]
          for x in l { if x >= b { b = x } }
          return b } }
        struct Box<T: Comparable<T>>: Comparable<Box<T>> { let v: T
         fn compareTo(other: Box<T>) -> int => v.compareTo(other.v) }
        fn low<T: A>(a: T, b: T) -> bool => a < b
        fn seen(a: readonly V, b: readonly V, c: readonly A, d: readonly A) -> bool => a < b && c < d
        var bad = 0
        var n = 0
        fn ck(x: bool) { n += 1
         if !x { bad += 1 } }
        let nan: float = 0.0 / 0.0
        public fn run() -> int {
         ck(V(1) < V(2) && !(V(2) < V(2)) && V(2) <= V(2) && V(3) > V(2) && V(3) >= V(3))
         ck(Big(3) < 4 && Big(3) < Big(4) && !(Big(3) > 3))
         let a: A = B(1)
         ck(A(1) < A(2) && a > A(2))
         ck(Lv.Lo < Lv.Hi && .Lo < Lv.Hi && Lv.Hi > .Lo)
         ck(R(1) < R(2))
         let r: Ranked = R(5)
         ck(r > R(2))
         ck(max(3, 7) == 7 && max(2.5, 1.0) == 2.5 && max("a", "b") == "b" && max('a', 'z') == 'z' && max(V(3), V(1)).n == 3 && max(A(3), A(9)).n == 9 && max(3u8, 200u8) == 200u8)
         ck(cmp(3, 7) == -1 && cmp("b", "a") == 1 && cmp(2.0, 2.0) == 0 && cmp(nan, nan) == 0 && cmp(nan, 1.0) == -1 && cmp(1.0, nan) == 1 && cmp(0.0, -0.0) == 0)
         let xs = [5, 2, 9, 1]
         sort(xs)
         ck($"{xs[0]}{xs[1]}{xs[2]}{xs[3]}" == "1259")
         let ss = ["pear", "fig", "apple"]
         sort(ss)
         ck(ss[0] + ss[1] + ss[2] == "applefigpear")
         let vs = [V(3), V(1), V(2)]
         sort(vs)
         ck(vs[0].n * 100 + vs[1].n * 10 + vs[2].n == 123)
         let hs = [A(3), A(1), A(2)]
         sort(hs)
         ck(hs[0].n * 100 + hs[1].n * 10 + hs[2].n == 123)
         let h = Heap<string>()
         h.push("a")
         h.push("q")
         h.push("c")
         ck(h.top() == "q")
         let hi = Heap<int>()
         hi.push(4)
         hi.push(3)
         ck(hi.top() == 4)
         let ha = Heap<A>()
         ha.push(A(4))
         ha.push(A(3))
         ck(ha.top().n == 4)
         ck(Box(1) < Box(2) && Box("a") < Box("b") && Box(A(1)) < Box(A(2)) && max(Box("x"), Box("y")).v == "y")
         ck(low(A(1), A(2)) && !low(B(1), B(2)))
         ck(seen(V(1), V(2), A(1), A(2)))
         ck((5).compareTo(3) == 1 && "a".compareTo("b") == -1)
         var k = 0
         let f = () => { k += 1
          return k }
         ck(f().compareTo(f()) == -1 && k == 2)
         let c: Comparable<A> = A(3)
         ck(c.compareTo(A(4)) < 0 && c < A(4))
         let cv: Comparable<V> = V(3) as! Comparable<V>
         ck(cv < V(4))
         return bad * 100 + n }
        """));

    [Theory]
    [InlineData("struct M: Comparable<M> { let n: int }", "TH2092")]
    [InlineData("struct O: Comparable<O> { var n: int\n fn compareTo(other: O) -> float => 0.0 }", "TH2092")]
    [InlineData("struct W: Comparable<W> { var n: int\n fn compareTo(other: W) -> int { n += 1\n return 0 } }", "TH2045")]
    [InlineData("struct N { let n: int }\nfn f() -> bool => N(1) < N(2)", "TH2010")]
    [InlineData("struct N { let n: int }\nfn f() -> int => N(1).compareTo(N(2))", "TH2042")]
    [InlineData("struct N { let n: int }\nfn g<T: Comparable<T>>(a: T) { }\nfn f() { g(N(1)) }", "TH2152")]
    [InlineData("fn g<T: Comparable<T>>(a: T) { }\nfn f() { g(true) }", "TH2152")]
    [InlineData("fn g<T>(a: T, b: T) -> bool => a < b", "TH2010")]
    [InlineData("struct V: Comparable<V> { let n: int\n fn compareTo(other: V) -> int => 0 }\nfn f(a: V?, b: V) -> bool => a < b", "TH2010")]
    public void WrongComparisonsAreReported(string source, string code) => Assert.Contains(code, CompiledScript.Codes(source));

    [Fact]
    public void ANameOfTheProgramComesFirst() =>
        Assert.Empty(CompiledScript.Codes("interface Comparable { fn size() -> int }\nclass A: Comparable { public fn size() -> int => 1 }"));
}
