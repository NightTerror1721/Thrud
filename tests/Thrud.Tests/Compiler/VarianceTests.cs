using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>in T</c> and <c>out T</c>: instances of an interface or of a <c>readonly struct</c> that convert to others.</summary>
public class VarianceTests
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
    public void InterfacesConvertByTheirArguments() => Assert.Equal(95110021, Run("""
        class Creature { public var id: int = 1; constructor(id: int) { this.id = id } }
        class Orc: Creature { constructor(id: int) : super(id) {} }
        class Goblin: Creature { constructor() : super(9) {} }
        interface Source<out T> { fn next() -> T }
        interface Sink<in T> { fn put(item: T) }

        class Orcs: Source<Orc> { var n: int = 0; public fn next() -> Orc { n += 1
         return Orc(n) } }
        class Log: Sink<Creature> { public var sum: int = 0; public fn put(item: Creature) { sum += item.id } }
        class One<T>: Source<T> { let v: T; constructor(v: T) { this.v = v }
         public fn next() -> T => v }
        fn take(s: Source<Creature>) -> int => s.next().id
        fn give(s: Sink<Orc>) { s.put(Orc(70)) }
        fn both<T>(a: Source<T>, b: Source<T>) -> T { a.next()
         return b.next() }
        public fn run() -> int {
         let orcs: Source<Orc> = Orcs()
         let c: Source<Creature> = orcs
         let log = Log()
         give(log)
         let l2: Sink<Creature> = log
         let l3: Sink<Orc> = l2
         l3.put(Orc(30))
         let one: Source<Creature>? = One(Orc(5))
         return take(orcs) + c.next().id * 10 + log.sum * 100 + take(Orcs()) * 100000 + one!.next().id * 1000000 + both(orcs, One(Goblin()) as! Source<Creature>).id * 10000000 }
        """));

    [Fact]
    public void TestsAndCastsFollowVariance() => Assert.Equal(191014101, Run("""
        class Creature { public var id: int = 1; constructor(id: int) { this.id = id } }
        class Orc: Creature { constructor(id: int) : super(id) {} }
        class Goblin: Creature { constructor() : super(9) {} }
        interface Source<out T> { fn next() -> T }
        interface Sink<in T> { fn put(item: T) }

        class Orcs: Source<Orc> { public fn next() -> Orc => Orc(3) }
        class Ints: Source<int> { public fn next() -> int => 3 }
        class Gob: Source<Goblin> { public fn next() -> Goblin => Goblin() }
        interface Any { }
        class Two: Source<Orc>, Sink<Creature>, Any { public fn next() -> Orc => Orc(4)
         public fn put(item: Creature) { } }
        fn test<T: class>(x: Any) -> bool => x is Source<T>
        fn kind(x: Source<Creature>) -> int => match x { case is Source<Orc> => 1
         case is Source<Goblin> g => g.next().id
         case _ => 3 }
        public fn run() -> int {
         let t: Any = Two()
         let a = t is Source<Creature> ? 1 : 0
         let b = t is Source<Goblin> ? 1 : 0
         let c = t is Sink<Orc> ? 1 : 0
         let d = (t as! Source<Creature>).next().id
         let e = (t as Sink<Goblin>) != null ? 1 : 0
         let f = (t as Source<Item>) != null ? 1 : 0
         return a + b * 10 + c * 100 + d * 1000 + e * 10000 + f * 100000 + kind(Orcs()) * 1000000 + kind(Gob()) * 10000000 + (test<Creature>(t) ? 100000000 : 0) + (test<Goblin>(t) ? 1000000000 : 0) }
        class Item {}
        """));

    [Fact]
    public void ResultsCanBeMoreSpecific() => Assert.Equal(646089, Run("""
        class Creature { public var id: int = 1; constructor(id: int) { this.id = id } }
        class Orc: Creature { constructor(id: int) : super(id) {} }
        class Goblin: Creature { constructor() : super(9) {} }
        interface Source<out T> { fn next() -> T }
        interface Sink<in T> { fn put(item: T) }

        interface Shape { readonly fn made() -> Creature; prop boss: Creature { get } }
        class A: Shape { public readonly fn made() -> Orc => Orc(2); public let boss: Orc = Orc(3) }
        class B: Shape { public readonly fn made() -> Goblin => Goblin(); public prop boss: Orc { get => Orc(5) } }
        struct C: Shape { readonly fn made() -> Orc => Orc(4); let boss: Orc = Orc(6) }
        fn g<T: Shape>(t: T) -> int { let c = t.made()
         return c.id + t.boss.id * 10 }
        fn i(s: Shape) -> int => s.made().id + s.boss.id * 10
        public fn run() -> int => g(A()) + g(B()) * 100 + g(C()) * 10000 + i(A()) + i(B()) + i(C() as! Shape) + A().made().id
        """));

    [Fact]
    public void StructsAndConstraints() => Assert.Equal(116587, Run("""
        class Creature { public var id: int = 1; constructor(id: int) { this.id = id } }
        class Orc: Creature { constructor(id: int) : super(id) {} }
        class Goblin: Creature { constructor() : super(9) {} }
        interface Source<out T> { fn next() -> T }
        interface Sink<in T> { fn put(item: T) }

        struct S: Source<Orc> { let n: int; readonly fn next() -> Orc => Orc(n) }
        fn g<T: Source<Creature>>(t: T) -> int => t.next().id
        interface Comparable<in T> { fn compareTo(other: T) -> int }
        class Beast: Comparable<Beast> { public let w: int; constructor(w: int) { this.w = w }
         public fn compareTo(other: Beast) -> int => w - other.w }
        class Wolf: Beast { constructor(w: int) : super(w) {} }
        fn max<T: Comparable<T>>(a: T, b: T) -> T => a.compareTo(b) > 0 ? a : b
        class Cell<T: class> { let v: T; constructor(v: T) { this.v = v }
         public fn src() -> Source<T> => Give(v) }
        class Give<T>: Source<T> { let v: T; constructor(v: T) { this.v = v }
         public fn next() -> T => v }
        public fn run() -> int { let s: Source<Creature> = S(8) as! Source<Creature>
         let t: Source<Creature> = Cell(Orc(6)).src()
         return g(S(7)) + s.next().id * 10 + max(Wolf(3), Wolf(5)).w * 100 + t.next().id * 1000 + (s is S ? 10000 : 0) + (s is Source<Orc> ? 100000 : 0) }
        """));

    [Fact]
    public void ReadonlyStructsConvert() => Assert.Equal(119444108, Run("""
        class Creature { public var id: int = 1; constructor(id: int) { this.id = id } }
        class Orc: Creature { constructor(id: int) : super(id) {} }
        class Goblin: Creature { constructor() : super(9) {} }
        interface Source<out T> { fn next() -> T }
        interface Sink<in T> { fn put(item: T) }

        readonly struct Pair<out A, out B> { let a: A; let b: B
         fn first() -> readonly A => a }
        fn f(p: Pair<Creature, int>) -> int => p.a.id + p.first().id + p.b
        struct Hold { var p: Pair<Creature, int>? = null }
        interface Show { fn show() -> int }
        readonly struct Box<out T: Creature>: Show { let v: T; fn show() -> int => v.id }
        public fn run() -> int {
         let p = Pair(Orc(4), 100)
         let c: Pair<Creature, int> = p
         var h = Hold()
         h.p = p
         let q: Pair<Orc, int>? = p
         let r: Pair<Creature, int>? = q
         let arr: Pair<Creature, int>[] = [p, Pair(Goblin(), 1)]
         let b: Show = Box(Orc(3)) as! Show
         let isC = b is Box<Creature> ? 1 : 0
         let isG = b is Box<Goblin> ? 1 : 0
         let v = (b as! Box<Creature>).v.id
         return f(p) + c.a.id * 1000 + h.p!.a.id * 10000 + r!.a.id * 100000 + arr[1].a.id * 1000000 + isC * 10000000 + isG * 100000000 + (v == 3 ? 100000000 : 0) }
        """));

    [Fact]
    public void EventsPropertiesFunctionsAndTwoParameters() => Assert.Equal(944884144, Run("""
        interface N<in T> { }
        class C: N<N<C>> { }
        class P { public let k: int = 4 }
        class Q: P { }
        interface Ev<out T> { event got(x: T); prop last: T? { get }; prop this[i: int]: T { get } }
        class EvQ: Ev<Q> { public event got(x: Q); public prop last: Q? { get => null }; public prop this[i: int]: Q { get => Q() }
         public fn go() { got(Q()) } }
        interface Conv<in A, out B> { fn of(a: A) -> B; fn twice(a: A) -> B { of(a)
         return of(a) } }
        class PQ: Conv<P, Q> { public fn of(a: P) -> Q => Q() }
        struct SQ: Conv<P, Q> { let n: int = 0; fn of(a: P) -> Q => Q() }
        fn use<T: Conv<Q, P>>(t: T) -> int { var u = t
         return u.of(Q()).k + u.twice(Q()).k }
        fn pick<T>(a: Conv<T, P>, b: Conv<T, P>, x: T) -> int => a.of(x).k
        interface Drop<in T> { fn d(x: T) }
        class DP: Drop<P> { public fn d(x: P) { } }
        class DQ: Drop<Q> { public fn d(x: Q) { } }
        fn all<T>(a: Drop<T>, b: Drop<T>, x: T) -> int { a.d(x)
         b.d(x)
         return 1 }
        public fn run() -> int {
         let c: N<N<N<C>>>? = null
         let e = EvQ()
         let ev: Ev<P> = e
         var sum = 0
         ev.got += (x: P) => { sum += x.k }
         e.go()
         let f: fn(Conv<P, Q>) -> P = (c) => c.of(P())
         let g: fn(Conv<P, Q>) -> P = f
         let h: Conv<Q, P> = PQ()
         let list: List<Conv<Q, P>> = [PQ(), SQ() as! Conv<Q, P>]
         let m: fn(Q) -> P = h.of
         return sum + ev[0].k * 10 + (ev.last == null ? 100 : 0) + g(PQ()).k * 1000 + use(PQ()) * 10000 + use(SQ()) * 100000 + h.twice(Q()).k * 1000000 + list[1].twice(Q()).k * 10000000 + all(DP(), DQ(), Q()) * 100000000 + m(Q()).k * 200000000 }
        """));

    [Fact]
    public void ParentsNullablesAndNestedArguments() => Assert.Equal(1503072415, Run("""
        interface Source<out T> { fn next() -> T }
        class A { public let k: int = 1 }
        class B: A { }
        abstract class Base<T>: Source<T> { public abstract fn next() -> T }
        class Mid: Base<B> { public override fn next() -> B => B() }
        class Leaf: Mid { public override fn next() -> B { calls += 1
         return B() } }
        var calls: int = 0
        interface Wide<out T>: Source<T> { fn two() -> T => next() }
        class W: Wide<B> { public fn next() -> B => B() }
        struct SW: Wide<B> { let q: int = 2; readonly fn next() -> B => B() }
        fn f(s: Source<A>) -> int => s.next().k
        fn w(s: Wide<A>) -> int => s.two().k + s.next().k
        fn gw<T: Wide<A>>(s: T) -> int { var t = s
         return t.two().k + t.next().k }
        fn opt(s: Source<A?>) -> int => s.next()?.k ?? 7
        class Nul: Source<B?> { public fn next() -> B? => null }
        class Str: Source<string> { public fn next() -> string => "abc" }
        fn st(s: Source<string?>) -> int => s.next() == "abc" ? 3 : 0
        class Fn: Source<fn(A) -> B> { public fn next() -> fn(A) -> B => (a: A) => B() }
        fn fun(s: Source<fn(B) -> A>) -> int => s.next()(B()).k
        class Ls: Source<List<int>> { public fn next() -> List<int> => [1, 2] }
        fn nest(s: Source<Source<A>>) -> int => s.next().next().k
        class Ne: Source<Mid> { public fn next() -> Mid => Leaf() }
        public fn run() -> int {
         let r = f(Mid()) + f(Leaf()) * 10 + calls * 100 + w(W()) * 1000 + w(SW() as! Wide<A>) * 10000 + gw(W()) * 100000 + gw(SW()) * 1000000
         let r2 = opt(Nul()) + opt(Mid()) * 10 + st(Str()) * 100 + fun(Fn()) * 1000 + nest(Ne()) * 10000
         return r + r2 * 10000000 % 1000000000 + (r2 == 11317 ? 1000000000 : 0) }
        """));

    [Fact]
    public void ATreeSeenAsOneOfTheParent() => Assert.Equal(11131032, Run("""
        interface Tree<out T> { prop value: T { get }; prop left: Tree<T>? { get }; fn map(f: fn(T) -> int) -> int => f(value) + (left?.map(f) ?? 0) }
        class A { public let k: int = 1 }
        class B: A { public let z: int = 5 }
        class Node<T>: Tree<T> { public let value: T; public let left: Tree<T>?
         constructor(v: T, l: Tree<T>?) { value = v
         left = l } }
        fn count(t: Tree<A>) -> int { var n = 0
         var c: Tree<A>? = t
         while c != null { n += c.value.k
         c = c.left }
         return n }
        fn firstOf<T: class>(t: Tree<T>) -> T => t.value
        public fn run() -> int {
         let t = Node(B(), Node(B(), null))
         let m: Tree<A> = Node(A(), t)
         let tt: Tree<A> = b(t, m)
         return count(t) + count(m) * 10 + (t as! Tree<B>).map((x) => x.z) * 100 + m.map((x) => x.k) * 10000 + firstOf(tt).k * 100000 + (tt is Node<B> ? 1000000 : 0) + (m is Tree<B> ? 0 : 10000000) }
        fn b(x: Tree<B>, y: Tree<A>) -> Tree<A> => y.value.k == 1 ? x : y
        """));

    [Fact]
    public void ReadonlyStructsInEveryPlace() => Assert.Equal(1111111811, Run("""
        interface Source<out T> { fn next() -> T }
        interface Named { readonly fn name() -> int }
        class A: Named { public let k: int = 1; public readonly fn name() -> int => 8 }
        class B: A { }
        readonly struct Opt<out T> { let v: T?; fn has() -> bool => v != null; fn get() -> readonly T => v!; fn me() -> Opt<T> => this }
        readonly struct Two<out T> { let a: Opt<T>; let n: i64; let b: Opt<T> }
        struct Free: Source<Opt<A>> { var o: Opt<A>; readonly fn next() -> Opt<B> => Opt(B()) }
        class Keep { public var o: Opt<A> = Opt<A>(null); public var t: Two<A>? = null }
        fn pass(o: Opt<A>) -> Opt<A> => o
        fn inn(in o: Opt<A>) -> int => o.has() ? 1 : 0
        fn dflt(o: Opt<Named?>) -> int => o.has() ? o.get()!.name() : 0
        fn gen<T: A>(o: Opt<T>) -> Opt<A> => o
        fn same<T>(a: Opt<T>, b: Opt<T>) -> readonly T => b.has() ? b.get() : a.get()
        var glob: Opt<A> = Opt(B())
        public fn run() -> int {
         let b = Opt(B())
         let k = Keep()
         k.o = b
         k.t = Two(b, 5, b)
         var arr: Opt<A>[] = [b, Opt(A())]
         arr[1] = b
         var o: Opt<A> = b
         o = Opt(B())
         let r = pass(b).get().k + inn(b) * 10 + dflt(b) * 100 + gen(b).me().get().k * 1000 + same(b, Opt(A())).k * 10000
         let t = (1, b)
         let f: fn() -> Opt<A> = () => b
         let c: Opt<A> = k.o.has() ? b : Opt(A())
         let m: Map<int, Opt<A>> = [1: b]
         let q = match b { case { v } if v == null => 0
          case _ => 1 }
         return r + (k.o.has() ? 100000 : 0) + k.t!.b.get().k * 1000000 + (arr[1].get() is B ? 10000000 : 0) + (Free(b).next().has() && f().get() is B ? 100000000 : 0) + (glob.get() is B && c.has() && m.length == 1 && q == 1 ? 1000000000 : 0) }
        """));

    [Fact]
    public void ParentsDefaultsAndOneResultForTwoInterfaces() => Assert.Equal(21211111, Run("""
        interface Source<out T> { fn next() -> T }
        interface Named { fn name() -> int }
        class A: Named { public fn name() -> int => 1 }
        class B: Named { public fn name() -> int => 2 }
        interface SrcA: Source<A> { fn a() -> int => next().name() }
        class Pair: Source<A>, Holder { public fn next() -> A => A() ; public fn held() -> C => C() }
        class C: A, Also { }
        interface Also { }
        interface Holder { fn held() -> A }
        interface Holder2 { fn held() -> Also }
        class Both: Holder, Holder2 { public fn held() -> C => C() }
        class Ext: SrcA { public fn next() -> C => C() }
        class E2<T>: Source<T> where T: Named { let v: T; constructor(v: T) { this.v = v }
         public virtual fn next() -> T => v }
        class E3: E2<B> { constructor() : super(B()) { }
         public override fn next() -> B { n += 1
         return super.next() } }
        var n: int = 0
        fn f(s: Source<Named>) -> int => s.next().name()
        fn h(x: Holder2) -> int => x.held() is A ? 1 : 0
        public fn run() -> int {
         let p = Pair()
         let both = Both()
         let e: Source<Named> = E3()
         return f(p) + h(both) * 10 + (both as! Holder).held().name() * 100 + f(Ext()) * 1000 + Ext().next().name() * 10000 + f(e) * 100000 + n * 1000000 + (e as! E2<B>).next().name() * 10000000 }
        """));

    [Fact]
    public void InstancesMadeInGenericCode() => Assert.Equal(254312121, Run("""
        interface Sink<in T> { fn put(x: T) -> int }
        class P { }
        class Q { }
        interface Two<out T> { fn get() -> T }
        interface N { fn id() -> int }
        class X: N { public fn id() -> int => 1 }
        class Y: N { public fn id() -> int => 2 }
        abstract class Src { }
        class M: Two<X>, Sink<P>, Sink<Q> { public fn get() -> X => X(); public fn put(x: P) -> int => 3; public fn put(x: Q) -> int => 4 }
        class Late<T>: Two<T> where T: class { var v: T?; constructor(v: T?) { this.v = v }
         public fn get() -> T => v! }
        fn wrap<T: class>(x: T) -> Two<T> => Late(x)
        fn up<T: N>(x: Two<T>) -> int => x.get().id()
        fn asN(x: Two<N>) -> int => x.get().id() * 10
        fn check<T: class>(x: Two<N>) -> bool => x is Two<T>
        public fn run() -> int { let m = M()
         let l: List<Two<N>> = [m, wrap(Y()), wrap(X())]
         var r = 0
         for s in l { r = r * 10 + s.get().id() }
         let t: Two<N>[] = [wrap(Y())]
         return r + up(wrap(Y())) * 1000 + asN(wrap(X())) * 1000 + m.put(P()) * 100000 + (m as! Sink<Q>).put(Q()) * 1000000 + (check<X>(l[0]) ? 10000000 : 0) + (check<Y>(l[0]) ? 20000000 : 0) + (check<N>(l[1]) ? 40000000 : 0) + t[0].get().id() * 100000000 }
        """));

    [Fact]
    public void TheFirstInterfaceWrittenRuns() => Assert.Equal(444343, Run("""
        interface Sink<in T> { fn put(x: T) -> int }
        interface N { }
        class P { }
        class R: P, N { }
        class M: Sink<N>, Sink<P> { public fn put(x: N) -> int => 3; public fn put(x: P) -> int => 4 }
        class O: Sink<P>, Sink<N> { public fn put(x: N) -> int => 3; public fn put(x: P) -> int => 4 }
        struct V: Sink<P>, Sink<N> { let q: int = 0; readonly fn put(x: N) -> int => 3; readonly fn put(x: P) -> int => 4 }
        fn f(s: Sink<R>) -> int => s.put(R())
        fn g<T: Sink<R>>(s: T) -> int => s.put(R())
        public fn run() -> int => f(M()) + f(O()) * 10 + g(M()) * 100 + g(O()) * 1000 + g(V()) * 10000 + f(V() as! Sink<R>) * 100000
        """));

    private const string Types = """

        interface Source<out T> { fn next() -> T }
        interface Sink<in T> { fn put(x: T) }
        class A { }
        class B: A { }
        """;

    /// <summary>Every position that suits the variance, through functions, tuples, collections seen as read-only and other interfaces.</summary>
    [Theory]
    [InlineData("interface I<out T> { fn a() -> T?; fn b() -> (T, int); fn c(f: fn(T)); fn d(s: Sink<T>); fn e() -> Source<T>; fn f() -> fn(int) -> T; prop p: T { get }; event g(x: T) }")]
    [InlineData("interface I<in T> { fn a(x: T, in y: T?); fn b(s: Source<T>); fn c() -> Sink<T>; fn d(f: fn() -> T); prop p: T { set }; fn e() -> fn(T) }")]
    [InlineData("interface I<out T>: Source<T>, Source<Source<T>> { }")]
    [InlineData("class C<out T> { var x: T; var l: List<T> = []; var m: Map<int, T[]> = [:]; constructor(x: T) { this.x = x }\n fn put(x: T) { this.x = x }\n readonly fn get() -> T => x\n prop p: T { get => x\n set { x = value } } }")]
    [InlineData("struct S<in T> { let n: int = 0; readonly fn f(x: T) { } }")]
    [InlineData("enum E<out T> { One(x: T), None }")]
    [InlineData("readonly struct S<out T> { let a: T; let b: Source<T>?; let c: T[2] }")]
    [InlineData("readonly struct S<out T> { let l: List<T> }")]
    public void ParametersAreUsedWhereTheyCanBe(string source) => Assert.Empty(CompiledScript.Codes(source + Types));

    /// <summary>A position that receives an <c>out T</c>, gives an <c>in T</c>, or does both.</summary>
    [Theory]
    [InlineData("interface I<out T> { fn f(x: T) }", "TH2165")]
    [InlineData("interface I<out T> { fn f(ref x: T) }", "TH2165")]
    [InlineData("interface I<out T> { fn f(out x: T) }", "TH2165")]
    [InlineData("interface I<out T> { fn f() -> List<T> }", "TH2165")]
    [InlineData("interface I<out T> { fn f() -> T[] }", "TH2165")]
    [InlineData("interface I<out T> { prop p: T { get set } }", "TH2165")]
    [InlineData("interface I<out T> { fn f() -> Sink<T> }", "TH2165")]
    [InlineData("interface I<out T> { fn f(g: fn() -> T) }", "TH2165")]
    [InlineData("interface I<out T> { fn f() -> fn(ref T) }", "TH2165")]
    [InlineData("interface I<out T>: Sink<T> { }", "TH2165")]
    [InlineData("interface I<in T> { fn f() -> T? }", "TH2165")]
    [InlineData("interface I<in T> { event e(x: T) }", "TH2165")]
    [InlineData("interface I<in T> { fn f(s: Sink<T>) }", "TH2165")]
    [InlineData("interface I<in T> { prop this[i: T]: T { get } }", "TH2165")]
    [InlineData("class C<out T> { readonly fn f(x: T) { } }", "TH2165")]
    [InlineData("class C<in T> { var x: T?  = null }", "TH2165")]
    [InlineData("interface V<T> { }\nclass C<out T> { var m: V<T>? = null }", "TH2165")]
    [InlineData("enum E<in T> { One(x: T), None }", "TH2165")]
    [InlineData("class C<out T> { readonly fn f<U: Source<T>>(u: U) { } }", "TH2165")]
    [InlineData("fn f<out T>(x: T) { }", "TH2035")]
    public void ParametersInTheWrongPositionAreReported(string source, string code) => Assert.Equal([code], CompiledScript.Codes(source + Types));

    /// <summary>Numbers, boxed structs and types that may be values do not convert; nor do classes, except the other way around.</summary>
    [Theory]
    [InlineData("fn f(s: Source<int>) { let x: Source<i64> = s }", "TH2008")]
    [InlineData("fn f(s: Source<int>) { let x: Source<int?> = s }", "TH2008")]
    [InlineData("interface I { }\nstruct V: I { }\nfn f(s: Source<V>) { let x: Source<I> = s }", "TH2008")]
    [InlineData("fn f(s: Source<A>) { let x: Source<B> = s }", "TH2008")]
    [InlineData("fn f(s: Sink<B>) { let x: Sink<A> = s }", "TH2008")]
    [InlineData("fn f(s: Source<A?>) { let x: Source<A> = s }", "TH2008")]
    [InlineData("interface Inv<T> { }\nfn f(s: Inv<B>) { let x: Inv<A> = s }", "TH2008")]
    [InlineData("class C<out T> { }\nfn f(s: C<B>) { let x: C<A> = s }", "TH2008")]
    [InlineData("struct S<out T> { }\nfn f(s: S<B>) { let x: S<A> = s }", "TH2008")]
    [InlineData("interface I { }\nfn f<T: I>(s: Source<T>) { let x: Source<I> = s }", "TH2008")]
    [InlineData("fn f<T>(s: Source<T>) { let x: Source<T?> = s }", "TH2008")]
    [InlineData("fn f(s: Source<B>[]) { let x: Source<A>[] = s }", "TH2008")]
    [InlineData("class C: Source<A>, Source<B> { fn next() -> B => B() }", "TH2166")]
    [InlineData("class P: Sink<A> { public fn put(x: A) { } }\nclass C: P, Sink<B> { public fn put(x: B) { } }", "TH2166")]
    [InlineData("interface I: Source<A>, Source<B> { }", "TH2166")]
    [InlineData("struct S: Sink<A>, Sink<B> { fn put(x: A) { }\n fn put(x: B) { } }", "TH2166")]
    [InlineData("interface I { fn f() -> A }\nclass C: I { public fn f() -> A? => null }", "TH2092")]
    [InlineData("interface I { prop p: A { get set } }\nclass C: I { public var p: B = B() }", "TH2092")]
    [InlineData("interface I { fn f() -> i64 }\nclass C: I { public fn f() -> int => 1 }", "TH2092")]
    public void OnlyConversionsThatKeepTheRepresentationCount(string source, string code) => Assert.Equal([code], CompiledScript.Codes(source + Types));

    /// <summary>A class that implements an interface of itself could ask the same question without end.</summary>
    [Fact]
    public void ARecursiveInterfaceHasAnAnswer() =>
        Assert.Equal(["TH2008"], CompiledScript.Codes("interface N<in T> { }\nclass C: N<N<C>> { }\nfn f(c: C) { let x: N<C> = c }"));

    /// <summary>A conversion adds no instruction: only the interface of the class is noted.</summary>
    [Fact]
    public void AConversionEmitsNothing()
    {
        const string Program = "interface Source<out T> { fn next() -> T }\nclass A { public let k: int = 3 }\nclass B: A { }\nclass S: Source<B> { public fn next() -> B => B() }\n";
        Assert.Equal(Count("A"), Count("B"));

        static int Count(string type)
        {
            string source = Program + $"fn f(s: Source<{type}>) -> int => s.next().k\npublic fn run() -> int {{ let s: Source<B> = S()\n return f(s) }}";
            Assert.Equal(3, Run(source));
            return CompiledScript.Disassemble(source).Split('\n').Count(l => l.StartsWith("     ", StringComparison.Ordinal));
        }
    }
}
