using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>contentEquals</c>, tests of <c>any</c> against type parameters, and how long the array of a span lives.</summary>
public sealed class ContentEqualityTests
{
    /// <summary>What <c>run</c> prints; every object must be gone at the end.</summary>
    private static string Run(string source)
    {
        using var script = new CompiledScript(source);
        var lines = new List<string>();
        script.Instance.Output = (_, line) => lines.Add(line);
        int before = script.Instance.LiveBlocks;
        script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return string.Join(' ', lines);
    }

    [Fact]
    public void ListsArraysFixedArraysAndSpans() => Assert.Equal("true true false false true true false true false true true true false true false true false true true true true true false false true", Run("""
        struct P { var x: int; var y: float }
        enum Rarity { Common, Epic }
        enum Shape { Circle(r: float), Dot }

        public fn run() -> int {
            let a = [1, 2, 3].toArray()
            let l = [1, 2, 3]
            print($"{a.contentEquals(l)} {l.contentEquals(a)} {l.contentEquals([1, 2, 4])} {l.contentEquals([1, 2])} {l.contentEquals(l)}")
            let e: List<int> = List<int>()
            print($"{e.contentEquals(List<int>())} {e.contentEquals(l)}")
            let s = ["a", "b"]
            print($"{s.contentEquals(["a", "b"])} {s.contentEquals(["a", "c"])}")
            let f = [0.0 / 0.0, 1.0]
            print($"{f.contentEquals([0.0 / 0.0, 1.0])} {[0.0].contentEquals([-0.0])}")
            let p = [P(1, 2.0), P(3, 4.0)]
            print($"{p.contentEquals([P(1, 2.0), P(3, 4.0)])} {p.contentEquals([P(1, 2.0), P(3, 5.0)])}")
            let r = [Rarity.Epic, Rarity.Common]
            print($"{r.contentEquals([Rarity.Epic, Rarity.Common])} {r.contentEquals([Rarity.Epic, Rarity.Epic])}")
            let sh = [Shape.Circle(1.0), Shape.Dot]
            print($"{sh.contentEquals([Shape.Circle(1.0), Shape.Dot])} {sh.contentEquals([Shape.Circle(2.0), Shape.Dot])}")
            let fx: int[3] = [1, 2, 3]
            print($"{fx.contentEquals(l)} {l.contentEquals(fx)} {l[0..2].contentEquals([1, 2])} {a[1..3].contentEquals(l[1..3])}")
            let n: List<int?> = [1, null]
            print($"{n.contentEquals([1, null])} {n.contentEquals([null, 1])}")
            let nested = [[1], [2]]
            print($"{nested.contentEquals([[1], [2]])} {nested.contentEquals(nested)}")
            return 0
        }
        """));

    [Fact]
    public void MapsAndSets() => Assert.Equal("false true true false true false true true false 1 true 1 5 true false", Run("""
        struct K { var a: int; var b: int }
        struct Empty { }

        public fn run() -> int {
            let m = Map<string, int>()
            m["a"] = 1; m["b"] = 2; m["c"] = 3
            let n = Map<string, int>()
            n["b"] = 2; n["a"] = 1
            print($"{m.contentEquals(n)}")
            m.remove("c")
            print($"{m.contentEquals(n)} {n.contentEquals(m)}")
            n["a"] = 5
            print($"{m.contentEquals(n)}")
            let s = Set<K>()
            s.add(K(1, 2)); s.add(K(3, 4))
            let t = Set<K>()
            t.add(K(3, 4)); t.add(K(1, 2))
            print($"{s.contentEquals(t)}")
            t.remove(K(1, 2)); t.add(K(1, 3))
            print($"{s.contentEquals(t)} {Set<int>().contentEquals(Set<int>())}")
            let e = Set<Empty>()
            print($"{e.add(Empty())} {e.add(Empty())} {e.length} {e.contains(Empty())}")
            let em = Map<Empty, int>()
            em[Empty()] = 4
            em[Empty()] = 5
            print($"{em.length} {em[Empty()]} {e.remove(Empty())} {e.contains(Empty())}")
            return 0
        }
        """));

    [Fact]
    public void ElementsWithTheirOwnEquality() => Assert.Equal("true false true true true false true false true true false true true true true false true true true true false true true false", Run("""
        struct Empty { }
        struct E2: Named { fn name() -> string => "x" }
        interface Named { fn name() -> string }
        class C { var id: int
         constructor(id: int) { this.id = id }
         public override fn equals(other: any) -> bool => other is C c && c.id == id
         public override fn hash() -> int => id }
        interface I { }
        class D: I { constructor() { } }
        fn same<T>(a: List<T>, b: List<T>) -> bool => a.contentEquals(b)
        fn sameM<K, V>(a: Map<K, V>, b: Map<K, V>) -> bool => a.contentEquals(b)
        fn ro(a: readonly List<int>, b: readonly int[]) -> bool => a.contentEquals(b)
        fn sp(a: Span<string>) -> bool => a.contentEquals(["a"])
        fn side(l: List<int>) -> List<int> { l.add(9); return l }
        class H { var l: List<int> = [1]
         constructor() { } }
        public fn run() -> int {
            let l = [Empty(), Empty()]
            print($"{l.contentEquals([Empty(), Empty()])} {l.contentEquals([Empty()])}")
            let m = Map<int, Empty>(); m[1] = Empty()
            let n = Map<int, Empty>(); n[1] = Empty()
            print($"{m.contentEquals(n)}")
            print($"{[C(1), C(2)].contentEquals([C(1), C(2)])} {same<C>([C(1)], [C(1)])} {same<C>([C(1)], [C(3)])}")
            let d = D()
            let li: List<I> = [d]
            print($"{li.contentEquals([d])} {li.contentEquals([D()])}")
            print($"{same<int>([1, 2], [1, 2])} {same<string>(["q"], ["q"])} {same<float>([1.0], [2.0])}")
            let ma = Map<string, C>(); ma["a"] = C(4)
            let mb = Map<string, C>(); mb["a"] = C(4)
            print($"{ma.contentEquals(mb)} {sameM<string, C>(ma, mb)}")
            print($"{ro([1, 2], [1, 2].toArray())} {sp(["a"])} {sp(["b"])}")
            let q = [1]
            print($"{q.contentEquals(side(q))} {side(q).contentEquals([1, 9, 9])}")
            let h = H(); let g = H()
            print($"{h.l.contentEquals(g.l)}")
            let u: List<any> = [1, "a"]
            print($"{u.contentEquals([1, "a"])} {u.contentEquals([1, "b"])}")
            let tu = [(1, "a")]
            print($"{tu.contentEquals([(1, "a")])} {[true, false].contentEquals([true, false])} {['a'].contentEquals(['b'])}")
            return 0
        }
        """));

    [Fact]
    public void TheArgumentRunsBeforeTheComparison() => Assert.Equal("true true true true", Run("""
        class D { var n: int
         constructor(n: int) { this.n = n }
         public override fn equals(other: any) -> bool => other is D d && d.n == n
         public override fn hash() -> int => n }
        fn side(l: List<D>) -> List<D> { l.add(D(9)); return l }
        fn sideI(l: List<int>) -> List<int> { l.add(9); return l }
        public fn run() -> int {
            let q = [D(1)]
            print($"{q.contentEquals(side(q))} {side(q).contentEquals([D(1), D(9), D(9)])} {q.contentEquals([D(1), D(9), D(9)])}")
            let r = [1]
            print($"{r.contentEquals(sideI(r))}")
            return 0
        }
        """));

    [Fact]
    public void TestsAgainstATypeParameterOutOfAny() => Assert.Equal("true false true true false true false true true 4 9 s o 4 4 null 3.5 two 7 true", Run("""
        class A { constructor() { } }
        class B: A { constructor(): super() { } }
        struct P { var x: int; var y: int }

        fn is_<T>(x: any) -> bool => x is T
        fn or_<T>(x: any, other: T) -> T {
            if x is T v { return v }
            return other
        }
        fn first<T>(xs: List<any>, other: T) -> T {
            for x in xs { match x { case is T v => return v
                case _ => { } } }
            return other
        }

        public fn run() -> int {
            print($"{is_<int>(1)} {is_<int>("a")} {is_<string>("a")} {is_<P>(P(1, 2))} {is_<P>(1)} {is_<A>(B())} {is_<B>(A())} {is_<int?>(1)} {is_<A?>(A())}")
            print($"{or_<int>(4, 9)} {or_<int>("s", 9)} {or_<string>("s", "o")} {or_<string>(3, "o")} {or_<P>(P(3, 4), P(0, 0)).y}")
            let n: int? = null
            let r = or_<int?>(4, n)
            let q = or_<int?>("x", n)
            print($"{r} {q}")
            let xs: List<any> = [1, "two", 3.5, P(7, 8)]
            print($"{first<float>(xs, 0.0)} {first<string>(xs, "none")} {first<P>(xs, P(0, 0)).x} {first<bool>(xs, true)}")
            return 0
        }
        """));

    [Fact]
    public void CastsToATypeParameterOutOfAny() => Assert.Equal("3 null a null true true true 3 q 6 8 ok threw threw threw ok ok threw", Run("""
        class A { constructor() { } }
        struct P { var x: int; var y: int }
        fn as_<T>(x: any) -> T? => x as T
        fn must<T>(x: any) -> T => x as! T
        fn tr<T>(x: any) -> string {
            try { let v = must<T>(x); return "ok" } catch e: Exception { return "threw" }
        }
        public fn run() -> int {
            print($"{as_<int>(3)} {as_<int>("a")} {as_<string>("a")} {as_<string>(3)} {as_<P>(P(1, 2)) == P(1, 2)} {as_<A>(A()) != null} {as_<A>(1) == null}")
            print($"{must<int>(3)} {must<string>("q")} {must<P>(P(5, 6)).y} {must<int?>(8)}")
            print($"{tr<int>(3)} {tr<int>("a")} {tr<string>(3)} {tr<A>(3)} {tr<P>(P(1, 1))} {tr<P?>(P(1, 1))} {tr<P?>(1)}")
            return 0
        }
        """));

    [Fact]
    public void TypeParametersOfClassesAndLambdas() => Assert.Equal("2 1 3 1 s s 1 true true false true true true true false true false false false false true 1.5 2 2 7 7 b", Run("""
        class Bag<T> { var xs: List<any> = List<any>()
         constructor() { }
         public fn count() -> int { var n = 0; for x in xs { if x is T { n += 1 } }; return n }
         public fn get() -> T? { for x in xs { if x is T v { return v } }; return null }
         public fn last(o: T) -> T { let f = (x: any) => x as! T; return f(xs[xs.length - 1]) } }
        class A { constructor() { } }
        class B: A { constructor(): super() { } }
        enum R { X, Y }
        enum Sh { C(r: float), N }
        fn is_<T>(x: any) -> bool => x is T
        fn no<T>(x: any?) -> bool => x is T
        fn len<T>(x: any) -> T? { let r = x as T; return r }
        fn pick<T>(x: any, y: any, o: T) -> T {
          if x is T a && y is T b { return b }
          return o
        }
        public fn run() -> int {
            let b = Bag<int>(); b.xs.add(1 as! any); b.xs.add("s"); b.xs.add(3 as! any)
            print($"{b.count()} {b.get()} {b.last(0)}")
            let c = Bag<string>(); c.xs.add(1 as! any); c.xs.add("s")
            print($"{c.count()} {c.get()} {c.last("")}")
            let d = Bag<A>(); d.xs.add(B()); d.xs.add("s")
            print($"{d.count()} {d.get() != null}")
            print($"{is_<R>(R.X as! any)} {is_<R>(1 as! any)} {is_<Sh>(Sh.C(1.0) as! any)} {is_<(int, string)>((1, "a") as! any)} {is_<int[]>([1].toArray())} {is_<List<int>>([1])} {is_<List<int>>("a")} {is_<any>("a")}")
            print($"{no<int>(null)} {no<string>(null)} {no<A>(null)} {no<int?>(null)} {no<int>(4 as! any)}")
            print($"{len<float>(1.5 as! any)} {len<List<int>>([1, 2])?.length}")
            print($"{pick<int>(1 as! any, 2 as! any, 7)} {pick<int>(1 as! any, "q", 7)} {pick<int>("q", 2 as! any, 7)} {pick<string>("a", "b", "c")}")
            return 0
        }
        """));

    [Fact]
    public void AnEqualsThatChangesTheListAndReadOnlyLists() => Assert.Equal("true 50 true 50 true null false true true true", Run("""
        var gl: List<C>? = null
        class C { var id: int
         constructor(id: int) { this.id = id }
         public override fn equals(other: any) -> bool { if gl != null { gl!.clear(); gl!.add(C(50)) }; let z = C(77); return other is C c && c.id == id }
         public override fn hash() -> int => id }
        class Z { var a: int
         constructor(a: int) { this.a = a } }
        fn ro(a: readonly List<Z>, b: List<Z>) -> bool => a.contentEquals(b) && b.contentEquals(a)
        fn opt(a: List<int>?, b: List<int>) -> bool? => a?.contentEquals(b)
        public fn run() -> int {
            let a = [C(1)]; let b = [C(1)]
            gl = a
            print($"{a.contentEquals(b)} {a[0].id}")
            gl = b
            print($"{[C(2)].contentEquals([C(2)])} {b[0].id}")
            gl = null
            let z = Z(1)
            print($"{ro([z], [z])} {opt(null, [1])} {opt([1], [2])} {opt([1], [1])}")
            let fx: int[3] = [1, 2, 3]
            print($"{fx.contentEquals([1, 2, 3])}")
            var v = [1]
            print($"{v.contentEquals([v[0]])}")
            return 0
        }
        """));

    [Fact]
    public void OnNullableReceivers() => Assert.Equal("false a none 0 2 false true true", Run("""
        fn f(x: int[3]) -> bool => x.contentEquals([1, 2])
        public fn run() -> int { let x: int[3] = [1, 2, 3]; print($"{f(x)}"); k(); return 0 }
        fn len(s: string?) -> string => s?.toString() ?? "none"
        fn g(l: List<int>?) -> int { l?.add(4); return l?.length ?? 0 }
        fn h(m: Map<int, int>?) -> bool => m?.containsKey(1) ?? false
        fn sm<K, V>(a: Map<K, V>?, b: Map<K, V>) -> bool => a?.contentEquals(b) ?? false
        fn k() { print($"{len("a")} {len(null)} {g(null)} {g([1])} {h(null)} {h([1: 1])} {sm<int, string>([1: "a"], [1: "a"])}") }
        """));

    [Fact]
    public void TheArrayOfASpanLivesUntilItsBlockEndsWithAReturn() => Assert.Equal("true false", Run("""
        interface I { }
        class D: I { constructor() { } }
        public fn run() -> int {
            let d = D()
            let li: List<I> = [d]
            print($"{li.contentEquals([d])} {li.contentEquals([D()])}")
            return 0
        }
        """));

    [Fact]
    public void AndWithOtherExits() => Assert.Equal("307 308 109 56", Run("""
        class D { var n: int
         constructor(n: int) { this.n = n } }
        fn one(a: Span<D>, b: List<D>) -> int => a[0].n * 100 + b[0].n
        fn mk(n: int) -> List<D> => [D(n)]
        fn t() -> int {
            let li = [D(3)]
            return one(li, mk(7))
        }
        fn u(c: bool) -> int {
            if c { let li = [D(3)]
                return one(li, mk(8)) }
            for i in 0..3 {
                let li = [D(i)]
                let v = one(li, mk(9))
                if i == 1 { return v }
                continue
            }
            return 0
        }
        fn w() -> int {
            let s: Span<D> = mk(5)
            let o = mk(6)
            return s[0].n * 10 + o[0].n
        }
        public fn run() -> int {
            print($"{t()} {u(true)} {u(false)} {w()}")
            return 0
        }
        """));

    [Theory]
    [InlineData("fn f(a: List<int>) -> bool => a.contentEquals()", "TH2020")]
    [InlineData("fn f(a: List<int>) -> bool => a.contentEquals(3)", "TH2008")]
    [InlineData("fn f(a: List<int>) -> bool => a.contentEquals([\"a\"])", "TH2008")]
    [InlineData("fn f(a: List<int>, b: List<float>) -> bool => a.contentEquals(b)", "TH2008")]
    [InlineData("fn f(a: Map<int, int>, b: List<int>) -> bool => a.contentEquals(b)", "TH2008")]
    [InlineData("fn f(a: List<int>, b: Set<int>) -> bool => a.contentEquals(b)", "TH2008")]
    [InlineData("fn f(a: List<int>, b: List<int>?) -> bool => a.contentEquals(b)", "TH2008")]
    [InlineData("fn f() -> bool => \"a\".contentEquals(\"a\")", "TH2042")]
    [InlineData("interface I { }\nfn f<T>(x: I) -> bool => x is T", "TH2001")]
    [InlineData("fn f<T>(x: any) -> bool => x is T?", "TH2001")]
    [InlineData("fn f<T>(x: any) -> bool => x is T\nfn g() -> bool => f<List<string>>(\"a\")", "TH2159")]
    public void MistakesAreReportedOnce(string source, string code) => Assert.Equal([code], CompiledScript.Codes(source));

    /// <summary>Values with the same bytes when they are equal are compared at once; floating-point numbers are not, since 0.0 == -0.0.</summary>
    [Theory]
    [InlineData("int", true)]
    [InlineData("bool", true)]
    [InlineData("char", true)]
    [InlineData("float", false)]
    [InlineData("string", false)]
    [InlineData("int?", false)]
    public void NumbersAreComparedAtOnce(string element, bool atOnce) => Assert.Equal(atOnce,
        CompiledScript.Disassemble($"fn f(a: List<{element}>, b: List<{element}>) -> bool => a.contentEquals(b)").Contains("array.equals", StringComparison.Ordinal));

    /// <summary>A generic function that nothing uses leaves nothing in the module.</summary>
    [Fact]
    public void AGenericDefinitionMakesNoFunction() =>
        Assert.DoesNotContain("<contents", CompiledScript.Disassemble("fn f<T>(a: List<T>) -> bool => a.contentEquals(a)\nfn g() { }"), StringComparison.Ordinal);
}
