using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>==</c>, <c>equals</c> and <c>hash()</c>, those of the compiler and those of a type, and the keys that use them.</summary>
public sealed class EqualityTests
{
    private static int Run(string source)
    {
        using var script = new CompiledScript(source, hashesAddresses: true);
        int before = script.Instance.LiveBlocks;
        int result = (int)script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return result;
    }

    [Fact]
    public void HashesNeverOverflow() => Assert.Equal(15, Run("""
        struct Q { let a: i64
         let b: u32 }
        struct V { let x: int
         let y: int
         fn equals(in other: V) -> bool => x == other.x
         fn hash() -> int => x }
        public fn run() -> int { var r = 0
         let big = 0x7fff_ffff_ffffi64
         let u = 0xffff_ffffu32
         checked { if big.hash() == big.hash() && u.hash() == u.hash() && Q(big, u).hash() == Q(big, u).hash() { r += 1 } }
         checked { let s: Set<Q> = [Q(big, u)]
          if s.contains(Q(big, u)) { r += 2 } }
         if checked(big.hash()) == big.hash() { r += 4 }
         if V(1, 2) == V(1, 3) && V(1, 2) != V(2, 2) { r += 8 }
         return r }
        """));

    [Fact]
    public void ValuesCompareByTheirParts() => Assert.Equal(32767, Run("""
        public struct V { var x: float; var y: float }
        public struct Big { var a: int; var b: string; var c: V; var d: V; var e: i64; var f: int?; var g: bool }
        enum Shape { Dot, Circle(r: float), Named(name: string, at: V) }
        fn nan() -> float { let z = 0.0; return z / z }
        fn big(i: int, s: string) -> Big => Big(i, s, V(1.0, 2.0), V(3.0, 4.0), 5i64, null, true)
        public fn run() -> int {
            var r = 0
            let a = V(1.0, 2.0); let b = V(1.0, 2.0); let c = V(1.0, 3.0)
            if a == b { r += 1 }
            if a != c { r += 2 }
            let n = V(nan(), 0.0)
            if n == n { r += 4 }
            if nan() != nan() { r += 8 }
            if V(0.0, 0.0) == V(-0.0, 0.0) { r += 16 }
            if big(1, "ab") == big(1, "a" + "b") { r += 32 }
            if big(1, "ab") != big(1, "ac") { r += 64 }
            if (1, "x") == (1, "x") && (1, "x") != (2, "x") { r += 128 }
            let s1: Shape = .Circle(2.0); let s2: Shape = .Circle(2.0); let s3: Shape = .Named("q", a); let s4: Shape = .Named("q", b); let s5: Shape = .Dot
            if s1 == s2 && s1 != s3 && s3 == s4 && s5 == .Dot && s5 != s1 { r += 256 }
            var o: V? = null; let p: V? = a
            if o != p && p == a && o == null { r += 512 }
            o = b
            if o == p { r += 1024 }
            if a.equals(b) && !a.equals(c) && 1.equals(1) && "a".equals("a") { r += 2048 }
            if a.hash() == b.hash() && a.hash() != c.hash() && V(0.0, 0.0).hash() == V(-0.0, 0.0).hash() && n.hash() == V(nan(), 0.0).hash() { r += 4096 }
            if big(1, "ab").hash() == big(1, "a" + "b").hash() && s3.hash() == s4.hash() && s1.hash() != s3.hash() { r += 8192 }
            if nan().equals(nan()) && 7.hash() == 7 && true.hash() == 1 && 5i64.hash() == 5 { r += 16384 }
            return r
        }
        """));

    [Fact]
    public void ClassesUseTheirOwnEquals() => Assert.Equal(4095, Run("""
        class Account {
            let id: int
            constructor(id: int) { this.id = id }
            override fn equals(other: Account) -> bool => id == other.id
            override fn hash() -> int => id
        }
        class Savings : Account {
            let rate: int
            constructor(id: int, rate: int) : super(id) { this.rate = rate }
            override fn equals(other: Account) -> bool => super.equals(other) && other is Savings s && s.rate == rate
            override fn hash() -> int => super.hash() * 31 + rate
        }
        class Plain { var x: int = 0 }
        class Kid : Plain { override fn equals(other: Kid) -> bool => x == other.x
         override fn hash() -> int => x }
        fn same<T>(a: T, b: T) -> bool => a == b
        fn hashOf<T>(a: T) -> int => a.hash()
        public fn run() -> int {
            var r = 0
            let a = Account(1); let b = Account(1); let c: Account = Savings(1, 2); let d: Account = Savings(1, 2); let e = Savings(1, 3)
            if a == b { r += 1 }
            if a !== b { r += 2 }
            if c == d && c != e { r += 4 }
            if a == c && c != a { r += 8 }
            var n: Account? = null
            if n != a && a != n && n == null { r += 16 }
            n = b
            if n == a { r += 32 }
            if same(a, b) && same(c, d) && !same(c, e) && same("x", "x") && same(3, 3) { r += 64 }
            let k: Plain = Kid(); let l: Plain = Kid()
            if k == l && Plain() != Plain() && k != Plain() { r += 128 }
            if hashOf(a) == 1 && hashOf(c) == 33 && c.hash() == 33 && k.hash() == 0 { r += 256 }
            let p = Plain()
            if p == p && p.hash() == p.hash() && same(p, p) && !same(p, Plain()) { r += 512 }
            if hashOf("ab") == "ab".hash() { r += 1024 }
            if (a, 1) == (b, 1) && (a, 1).hash() == (b, 1).hash() { r += 2048 }
            return r
        }
        """));

    [Fact]
    public void AnyTypeIsAKey() => Assert.Equal(4095, Run("""
        struct P { var x: int; var y: int }
        struct Id { var n: int; var junk: int
          fn equals(other: Id) -> bool => n == other.n
          fn hash() -> int => n }
        class Money { let v: int
          constructor(v: int) { this.v = v }
          override fn equals(other: Money) -> bool => v == other.v
          override fn hash() -> int => v }
        interface Named { fn name() -> int }
        struct Box : Named { var v: int
         fn name() -> int => v }
        class Thing : Named { fn name() -> int => 9 }
        enum E { A, B(x: int), C(s: string) }
        fn count<K, V>(m: Map<K, V>, k: K) -> int => m.containsKey(k) ? 1 : 0
        fn put<K>(k: K, k2: K) -> int { let m: Map<K, int> = Map(); m[k] = 1; m[k2] = 2; return m.length * 10 + m[k] }
        public fn run() -> int {
            var r = 0
            let m: Map<P, string> = [P(1, 2): "a", P(3, 4): "b"]
            if m[P(1, 2)] == "a" && m.containsKey(P(3, 4)) && !m.containsKey(P(4, 3)) { r += 1 }
            m[P(1, 2)] = "c"
            m[P(7, 7)] = "d"
            if m.length == 3 && m[P(1, 2)] == "c" && (m.remove(P(3, 4)) ?? "") == "b" && m.length == 2 { r += 2 }
            let ids: Set<Id> = [Id(1, 1), Id(1, 2), Id(2, 0)]
            if ids.length == 2 && ids.contains(Id(2, 99)) && ids.remove(Id(1, 5)) && !ids.remove(Id(1, 5)) { r += 4 }
            let ms: Map<Money, int> = Map()
            for i in 0..100 { ms[Money(i % 10)] = (ms.get(Money(i % 10)) ?? 0) + 1 }
            if ms.length == 10 && ms[Money(3)] == 10 { r += 8 }
            if count(ms, Money(4)) == 1 && count(ms, Money(40)) == 0 { r += 16 }
            if put(Money(1), Money(1)) == 12 && put("a", "a") == 12 && put(1, 2) == 21 && put(P(1, 1), P(1, 1)) == 12 { r += 32 }
            let ns: Set<Named> = [Box(1), Box(1), Box(2), Thing(), Thing()]
            if ns.length == 4 && ns.contains(Box(2)) { r += 64 }
            let es: Map<E, int> = [.A: 1, .B(2): 2, .C("x"): 3]
            if es[.C("x")] == 3 && es[.B(2)] == 2 && es.get(.B(3)) == null && es[.A] == 1 { r += 128 }
            let os: Set<int?> = [null, 1, null, 1]
            if os.length == 2 && os.contains(null) { r += 256 }
            let ts: Map<(int, string), int> = [(1, "a"): 5]
            ts[(1, "a")] += 3
            if ts[(1, "a")] == 8 { r += 512 }
            var sum = 0
            for (k, v) in ts { sum += k.0 + v }
            if sum == 9 { r += 1024 }
            try { sum = m[P(100, 100)].byteLength } catch e: KeyNotFoundException { r += 2048 }
            return r
        }
        """));

    [Fact]
    public void EqualityOfGenericTypesUsesThatOfTheirArguments() => Assert.Equal(1023, Run("""
        struct Pair<A, B> { var a: A; var b: B }
        class Money { let v: int
          constructor(v: int) { this.v = v }
          override fn equals(other: Money) -> bool => v == other.v
          override fn hash() -> int => v }
        class Cell<T> { let v: T
          constructor(v: T) { this.v = v }
          override fn equals(other: Cell<T>) -> bool => v == other.v
          override fn hash() -> int => v.hash() + 1 }
        fn eq<T>(a: T, b: T) -> bool => Pair(a, 1) == Pair(b, 1)
        fn h<T>(a: T) -> int => Pair(a, 1).hash()
        fn distinct<T>(items: List<T>) -> int { let s: Set<T> = Set(); for i in items { s.add(i) }
         return s.length }
        fn f1() -> int => 1
        public fn run() -> int {
            var r = 0
            if eq(Money(1), Money(1)) && !eq(Money(1), Money(2)) && eq("a", "a") && eq(1.5, 1.5) { r += 1 }
            if h(Money(3)) == Pair(Money(3), 1).hash() && h("ab") == Pair("ab", 1).hash() { r += 2 }
            if Cell(1) == Cell(1) && Cell("a") == Cell("a") && Cell(Money(1)) == Cell(Money(1)) && Cell(Money(1)) != Cell(Money(2)) { r += 4 }
            if Cell(5).hash() == 6 && Cell(Money(8)).hash() == 9 { r += 8 }
            if distinct([Money(1), Money(1), Money(2)]) == 2 && distinct(["a", "b", "a"]) == 2 && distinct([1, 1, 1]) == 1 && distinct([Cell(1), Cell(1)]) == 1 { r += 16 }
            let f: fn() -> int = f1
            let fs: Set<fn() -> int> = [f, f1]
            if fs.length == 1 && fs.contains(f1) { r += 32 }
            var a: int[4] = [1, 2, 3, 4]; var b = a
            if a == b { r += 64 }
            b[2] = 9
            if a != b && a.hash() != b.hash() { r += 128 }
            var c: float[12] = [0: 1.0]; var d = c
            if c == d && c.hash() == d.hash() { r += 256 }
            d[11] = 3.0
            if c != d && c.hash() != d.hash() { r += 512 }
            return r
        }
        """));

    [Fact]
    public void PartsThatAreObjectsCompareWithTheirEquals() => Assert.Equal(1023, Run("""
        class Node { let name: string
          var next: Node? = null
          constructor(name: string) { this.name = name }
          override fn equals(other: Node) -> bool => name == other.name && next == other.next
          override fn hash() -> int => name.hash() * 3 + (next?.hash() ?? 0) }
        struct Wrap { var n: Node?; var m: Node; var s: string? }
        enum Ev { None, Hit(who: Node, power: int), Text(t: string?), Deep(w: Wrap, o: Ev2) }
        enum Ev2 { X, Y(n: Node) }
        fn node(s: string) -> Node => Node(s + "!")
        fn w(s: string) -> Wrap => Wrap(null, node(s), "z" + s)
        var calls = 0
        fn made(i: int) -> (int, Node) { calls = calls * 10 + i
         return (i, node("q")) }
        public fn run() -> int {
            var r = 0
            let a = node("a"); let b = node("a")
            if a == b { r += 1 }
            a.next = node("n"); 
            if a != b { r += 2 }
            b.next = node("n")
            if a == b && a.hash() == b.hash() { r += 4 }
            if w("a") == w("a") && w("a") != w("b") && w("a").hash() == w("a").hash() { r += 8 }
            let e1: Ev = .Hit(node("k"), 3); let e2: Ev = .Hit(node("k"), 3); let e3: Ev = .Deep(w("v"), .Y(node("t"))); let e4: Ev = .Deep(w("v"), .Y(node("t"))); let e5: Ev = .None; let e6: Ev = .Text(null)
            if e1 == e2 && e3 == e4 && e1 != e3 && e5 == .None && e6 == .Text(null) && e6 != e5 && e6 != .Text("") { r += 16 }
            if e1.hash() == e2.hash() && e3.hash() == e4.hash() && e5.hash() == e5.hash() { r += 32 }
            if made(1) != made(2) && calls == 12 { r += 64 }
            let items = [node("a"), node("b")]
            if items[0] == node("a") && items[1] != node("a") { r += 128 }
            let x: (int, Ev)? = (1, e1); let y: (int, Ev)? = (1, e2)
            if x == y && x != null && x!.hash() == y!.hash() { r += 256 }
            let m: Map<Ev, Node> = Map()
            m[e1] = a
            m[e3] = b
            m[e2] = b
            if m.length == 2 && m[e4] == a && m.containsKey(e1) { r += 512 }
            return r
        }
        """));

    [Fact]
    public void ValuesOfInterfacesCompareByTheirClass() => Assert.Equal(31, Run("""
        interface Shape { fn area() -> int }
        struct Sq : Shape { var s: int
         fn area() -> int => s * s }
        class Ci : Shape { let r: int
         constructor(r: int) { this.r = r }
         fn area() -> int => 3 * r
         override fn equals(other: Ci) -> bool => r == other.r
         override fn hash() -> int => r }
        class Id : Shape { fn area() -> int => 0 }
        fn find(items: List<Shape>, s: Shape) -> int { var i = 0
         for x in items { if x == s { return i }
          i += 1 }
         return -1 }
        fn eq<T: Shape>(a: T, b: T) -> bool => a == b
        fn eqc<T: Ci>(a: T, b: T) -> bool => a == b
        struct Hold { var s: Shape; var n: Shape? }
        public fn run() -> int { var r = 0
         let i = Id()
         let l: List<Shape> = [Sq(1) as! Shape, Sq(2) as! Shape, Ci(4), i]
         if find(l, Sq(2) as! Shape) == 1 && find(l, Ci(4)) == 2 && find(l, i) == 3 && find(l, Id()) == -1 && find(l, Ci(5)) == -1 { r += 1 }
         if eq(Sq(1), Sq(1)) && eq(Ci(1), Ci(1)) && !eq(Id(), Id()) && eqc(Ci(2), Ci(2)) { r += 2 }
         let a = Hold(Ci(1), null); let b = Hold(Ci(1), null)
         if a == b && a.hash() == b.hash() && a != Hold(Ci(1), Ci(1)) { r += 4 }
         let c: Shape = Ci(7)
         if Ci(7) == c && c == Ci(7) && c.equals(Ci(7)) && c.hash() == 7 { r += 8 }
         if c === c && c !== Ci(7) { r += 16 }
         return r }
        """));

    [Fact]
    public void AnEqualsThatChangesItsMapIsSafe() => Assert.Equal(55, Run("""
        class Bad { let v: int
         constructor(v: int) { this.v = v }
         override fn equals(other: Bad) -> bool { grow()
          return v == other.v }
         override fn hash() -> int => 1 }
        var m: Map<Bad, int> = Map()
        var on = false
        fn grow() { if on { on = false
         for i in 0..50 { m[Bad(100 + i)] = i }
         m.remove(Bad(1)) } }
        public fn run() -> int {
         m[Bad(1)] = 1
         m[Bad(2)] = 2
         m[Bad(3)] = 3
         on = true
         var r = 0
         try { m[Bad(4)] = 4 } catch e: InvalidOperationException { r += 1000 }
         on = true
         try { r += m.get(Bad(2)) ?? 0 } catch e: InvalidOperationException { r += 1000 }
         r += m.length
         m = Map()
         return r }
        """));

    [Fact]
    public void EveryKindOfPartCounts() => Assert.Equal(511, Run("""
        struct S { var a: float; var b: bool; var c: char; var d: u8; var e: i64; var f: u64; var g: f64; var h: i16 }
        struct None0 { }
        enum Lv { Lo, Hi }
        public fn run() -> int { var r = 0
         let s = S(1.0, true, 'x', 200u8, -5i64, 7u64, 2.0, 3i16)
         let t = S(1.0, true, 'x', 200u8, -5i64, 7u64, 2.0, 3i16)
         if s == t && s.hash() == t.hash() { r += 1 }
         if None0() == None0() && None0().hash() == None0().hash() { r += 2 }
         if Lv.Lo.hash() != Lv.Hi.hash() && Lv.Lo.equals(.Lo) { r += 4 }
         let n: float? = 0.0 / 1.0; 
         if n == 0.0 && n == -0.0 { r += 8 }
         if ((1, 2), (3, "a")) == ((1, 2), (3, "a")) { r += 16 }
         let arr: (int, int)[3] = [(1, 2), (3, 4), (5, 6)]; let arr2 = arr
         if arr == arr2 && arr.hash() == arr2.hash() { r += 32 }
         var big: (int, int)[8] = [0: (1, 2)]; let big2 = big
         if big == big2 && big.hash() == big2.hash() { r += 64 }
         big[7].1 = 1
         if big != big2 { r += 128 }
         let l1 = [1]; let l2 = [1]
         if l1 != l2 && l1 == l1 && l1.hash() == l1.hash() { r += 256 }
         return r }
        """));

    [Fact]
    public void LargeValuesWithReferences() => Assert.Equal(15, Run("""
        class M { let v: string
         constructor(v: string) { this.v = v }
         override fn equals(other: M) -> bool => v == other.v
         override fn hash() -> int => v.hash() }
        struct S { var ms: M[10]; var t: string[9] }
        fn s(k: string) -> S { let x = M(k)
         let y = M(k + "?")
         return S([x, x, x, x, x, x, x, x, x, y], [k, k, k, k, k, k, k, k, k + "z"]) }
        public fn run() -> int { var r = 0
         if s("a") == s("a") && s("a").hash() == s("a").hash() { r += 1 }
         if s("a") != s("b") { r += 2 }
         var q = s("a")
         q.t[8] = "no"
         if q != s("a") && q.hash() != s("a").hash() { r += 4 }
         let m: Map<S, int> = [s("a"): 1, s("b"): 2, q: 3]
         if m[s("a")] == 1 && m[s("b")] == 2 && m[q] == 3 { r += 8 }
         m.clear()
         return r }
        """));

    [Fact]
    public void EqualityAlongAChainOfClasses() => Assert.Equal(1023, Run("""
        class A { let v: int
         constructor(v: int) { this.v = v }
         fn other(o: A) -> bool => this == o
         override fn equals(other: A) -> bool { other2 = other2 + 1
          return v == other.v }
         override fn hash() -> int => v }
        var other2 = 0
        sealed class B : A { constructor(v: int) : super(v) { }
         sealed override fn equals(other: A) -> bool => super.equals(other) && other is B }
        class C { }
        class D : C { override fn hash() -> int => super.hash()
         override fn equals(other: D) -> bool => super.equals(other) }
        readonly class R { let v: int
         constructor(v: int) { this.v = v }
         override fn equals(other: R) -> bool => v == other.v
         override fn hash() -> int => v }
        fn ro(a: readonly A, b: readonly A) -> bool => a == b && a.equals(b) && a.hash() == b.hash()
        fn arr(a: A[], i: int) -> A { log = log * 10 + i
         return a[i] }
        var log = 0
        abstract class Abs { abstract readonly fn n() -> int
         override fn equals(other: Abs) -> bool => n() == other.n()
         override fn hash() -> int => n() }
        class A1 : Abs { override readonly fn n() -> int => 3 }
        class A2 : Abs { override readonly fn n() -> int => 3 }
        public fn run() -> int { var r = 0
         if A(1).other(A(1)) { r += 1 }
         if B(1) == B(1) && A(1) == B(1) && B(1) != A(1) { r += 2 }
         let d = D()
         if d == d && d != D() && d.hash() == d.hash() { r += 4 }
         let c: C = d
         if c == d && c != D() && c.hash() == d.hash() { r += 8 }
         if R(2) == R(2) && ro(A(1), A(1)) { r += 16 }
         let a: A[] = [A(0), A(1), A(2)]
         if arr(a, 2) != arr(a, 1) && log == 21 { r += 32 }
         if arr(a, 1) === arr(a, 1) { r += 64 }
         r += (A1() as! Abs) == A2() ? 128 : 0
         let m: Map<Abs, int> = Map()
         m[A1()] = 1
         m[A2()] = 2
         if m.length == 1 && m[A1()] == 2 { r += 256 }
         var n: Abs? = null
         let k: Set<Abs?> = [null, A1(), n, A2()]
         if k.length == 2 { r += 512 }
         return r }
        """));

    [Fact]
    public void TypesOfValuesWithTheirOwnEquals() => Assert.Equal(255, Run("""
        enum P { A = 1, B, C
         fn equals(other: P) -> bool => (int(this) == 3) == (int(other) == 3)
         fn hash() -> int => 0 }
        struct G<T> { var v: T
         var n: int
         fn equals(other: G<T>) -> bool => v == other.v
         fn hash() -> int => v.hash() }
        interface HasId { readonly fn hash() -> int }
        class R : HasId { override fn hash() -> int => 3 }
        struct H<T: class> { var v: T
         fn equals(other: H<T>) -> bool => o is T && other.v.hash() == v.hash()
         fn hash() -> int => 3 }
        let o: HasId = R()
        class R2 : HasId { override fn hash() -> int => 3 }
        fn gh<T: class>(a: T, b: T) -> bool => H(a) == H(b)
        fn vs<T: HasId>(t: T) -> int => t.hash()
        fn g<T>(a: T, b: T) -> bool => G(a, 1) == G(b, 2)
        fn opt<T>(a: T?, b: T?) -> bool => a == b
        fn opt2<T>(a: T, b: T) -> bool { let f = () => a == b && a.hash() == b.hash()
         return f() }
        struct Q { var a: P
         var b: float? }
        public fn run() -> int { var r = 0
         if P.A == P.B && P.A != P.C { r += 1 }
         if G(1, 2) == G(1, 3) && g("a", "a") && g(1, 1) && !g("a", "b") && !g(R(), R()) { r += 2 }
         if gh(R(), R()) && !gh(R2(), R2()) && vs(R()) == 3 && R().hash() == 3 { r += 4 }
         if opt(1, 1) && !opt(1, null) && opt<string>(null, null) && opt("a", "a") { r += 8 }
         if opt2("a", "a") && opt2(2, 2) && !opt2(1.0, 2.0) && opt2(G("x", 1), G("x", 3)) { r += 16 }
         let m: Map<P, int> = [.A: 1]
         m[.B] = 7
         if m.length == 1 && m[.A] == 7 { r += 32 }
         let z = 0.0
         if Q(.A, z / z) == Q(.B, z / z) && Q(.A, 0.0).hash() == Q(.B, -0.0).hash() { r += 64 }
         let nn: float? = z / z
         if nn != nn { r += 128 }
         return r }
        """));

    [Fact]
    public void SharedCodeAndNullKeys() => Assert.Equal(255, Run("""
        struct P { var x: int
         var y: int }
        class M { let v: int
         constructor(v: int) { this.v = v }
         override fn equals(other: M) -> bool => v == other.v
         override fn hash() -> int => v }
        class Box<T> { public var item: T
         public var maybe: T? = null
         constructor(item: T) { this.item = item }
         fn has(x: T) -> bool => item == x || maybe == x
         fn both() -> int => item.hash() + (maybe == null ? 0 : 1) }
        enum Tree<T> { Leaf
         Item(v: T, n: int) }
        fn tree<T>(a: T, b: T) -> bool { let x: Tree<T> = .Item(a, 1)
         let y: Tree<T> = .Item(b, 1)
         return x == y && x.hash() == y.hash() && x != .Leaf }
        fn index<T>(items: List<T>) -> Map<T, int> { let m: Map<T, int> = Map()
         for i in items { m[i] = (m.get(i) ?? 0) + 1 }
         return m }
        fn pairs<T>(a: T, b: T) -> int { let m: Map<(T, int), int> = Map()
         m[(a, 1)] = 1
         m[(b, 1)] = 2
         return m.length }
        fn arr(a: int[], b: int[]) -> bool => a == b
        public fn run() -> int { var r = 0
         if Box(M(1)).has(M(1)) && !Box(M(1)).has(M(2)) && Box("a").has("a") && Box(P(1, 2)).has(P(1, 2)) && Box(1.5).has(1.5) { r += 1 }
         if tree(M(1), M(1)) && !tree(M(1), M(2)) && tree("a", "a") && tree(P(1, 1), P(1, 1)) && tree(3, 3) { r += 2 }
         let m = index([M(1), M(2), M(1)])
         if m.length == 2 && m[M(1)] == 2 && m.remove(M(2)) != null && !m.containsKey(M(2)) { r += 4 }
         let s = index(["a", "b", "a"])
         if s.length == 2 && s["a"] == 2 { r += 8 }
         if pairs(M(1), M(1)) == 1 && pairs(M(1), M(2)) == 2 && pairs("x", "x") == 1 && pairs(P(1, 1), P(1, 1)) == 1 { r += 16 }
         let a: int[] = [1]
         if arr(a, a) && !arr(a, [1]) { r += 32 }
         let q: Map<M?, int> = Map()
         q[null] = 1
         q[M(1)] = 2
         q[null] = 3
         if q.length == 2 && q[null] == 3 && index<M?>([null, M(1), null])[null] == 2 { r += 64 }
         for i in 0..200 { q[M(i)] = i }
         for i in 0..200 { if i % 3 == 0 { q.remove(M(i)) } }
         var n = 0
         for (k, v) in q { n += 1 }
         if n == q.length && n == 134 && q[M(100)] == 100 && !q.containsKey(M(99)) { r += 128 }
         return r }
        """));

    [Fact]
    public void PlacesOfMapsWithKeysOfTheScript() => Assert.Equal(23, Run("""
        struct P { var x: int
         var y: int }
        class H { var m: Map<P, int> = Map()
         var n: Map<P, int?> = Map()
         fn set(p: P, v: int) { m[p] = v }
         fn get(p: P) -> int => m[p] }
        public fn run() -> int { var r = 0
         let m: Map<P, int> = Map()
         (m[P(1, 1)]) = 3
         if m[P(1, 1)] == 3 { r += 1 }
         let h = H()
         h.set(P(2, 2), 4)
         h.m[P(3, 3)] = 5
         if h.get(P(2, 2)) == 4 && h.m[P(3, 3)] == 5 { r += 2 }
         h.n[P(1, 1)] = null
         h.n[P(1, 1)] = 8
         if h.n[P(1, 1)] == 8 { r += 4 }
         m[P(4, 4)] = r > 3 ? 1 : 2
         m[P(4, 4)]++
         if m[P(4, 4)] == 2 { r += 16 }
         return r }
        """));

    [Theory]
    [InlineData("class A { override fn equals(other: A) -> bool => true }", "TH2170")]
    [InlineData("struct A { var x: int\n fn equals(other: A) -> bool => true }", "TH2170")]
    [InlineData("class A { fn hash() -> int => 1 }", "TH2169")]
    [InlineData("class A { virtual fn hash() -> int => 1 }", "TH2169")]
    [InlineData("class A { override fn hash() -> float => 1.0 }", "TH2169")]
    [InlineData("class A { override fn equals(other: A) -> int => 1\n override fn hash() -> int => 1 }", "TH2169")]
    [InlineData("class A { override fn equals(other: A?) -> bool => true\n override fn hash() -> int => 1 }", "TH2169")]
    [InlineData("class A { }\nclass B: A { override fn equals(other: A) -> bool => true\n override fn hash() -> int => 1 }", "TH2169")]
    [InlineData("struct A { var x: int\n fn equals(other: A) -> bool { x = 1; return true }\n fn hash() -> int => 1 }", "TH2045")]
    [InlineData("struct A { var x: int }\nfn f(a: A) -> bool => a === a", "TH2081")]
    [InlineData("struct A { var x: int }\nfn f(a: A) -> bool => a < a", "TH2010")]
    [InlineData("fn f(a: Span<int>) -> bool => a == a", "TH2010")]
    [InlineData("class A { }\nclass B { }\nfn f(a: A, b: B) -> bool => a == b", "TH2010")]
    public void MistakesAreReportedOnce(string source, string code) => Assert.Equal([code], CompiledScript.Codes(source));

    [Fact]
    public void AnOverloadOfASubclassGivesAWarning() => Assert.Equal(["TH9010"], CompiledScript.Codes("""
        class A { override fn equals(other: A) -> bool => true
         override fn hash() -> int => 1 }
        class B: A { fn equals(other: B) -> bool => true }
        """));
}
