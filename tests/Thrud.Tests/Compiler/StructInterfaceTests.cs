using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Structs and enums that implement interfaces: called directly in generic code, and copied to an object only when
/// they are stored as the interface.
/// </summary>
public class StructInterfaceTests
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
    public void GenericCodeWorksOnTheStructItself() => Assert.Equal(303, Run("""
        interface Damageable {
          prop hp: int { get }
          fn damage(amount: int)
          readonly fn isDead() -> bool => hp <= 0
          fn twice(amount: int) { damage(amount); this.damage(amount) }
        }
        struct Barrel : Damageable {
          public var hp: int = 10
          public fn damage(amount: int) { hp -= amount }
        }
        fn blast<T: Damageable>(ref t: T) -> int { t.damage(5); t.twice(1); return t.isDead() ? 100 : t.hp }
        public fn run() -> int { var b = Barrel(); return blast(ref b) * 100 + b.hp }
        """));

    [Fact]
    public void AnInterfaceHoldsACopy() => Assert.Equal(310, Run("""
        interface Damageable {
          prop hp: int { get }
          fn damage(amount: int)
          readonly fn isDead() -> bool => hp <= 0
          fn twice(amount: int) { damage(amount); this.damage(amount) }
        }
        struct Barrel : Damageable {
          public var hp: int = 10
          public fn damage(amount: int) { hp -= amount }
        }
        fn blastAny(t: Damageable) -> int { t.damage(5); t.twice(1); return t.isDead() ? 100 : t.hp }
        public fn run() -> int { var b = Barrel(); return blastAny(b) * 100 + b.hp }
        """));

    [Fact]
    public void TestsAndCastsGiveBackTheStruct() => Assert.Equal(66661, Run("""
        interface Damageable {
          prop hp: int { get }
          fn damage(amount: int)
          readonly fn isDead() -> bool => hp <= 0
          fn twice(amount: int) { damage(amount); this.damage(amount) }
        }
        struct Barrel : Damageable {
          public var hp: int = 10
          public fn damage(amount: int) { hp -= amount }
        }
        public fn run() -> int {
          let d: Damageable = Barrel(7) as! Damageable
          d.damage(1)
          var n = 0
          if d is Barrel { n += 1 }
          if d is Barrel b { n += b.hp * 10 }
          let c = d as Barrel
          if c != null { n += c.hp * 100 }
          n += (d as! Barrel).hp * 1000
          match d {
         case is Barrel x => n += x.hp * 10000
         case _ => n = 0 }
          return n }
        """));

    [Fact]
    public void ClassesAndStructsShareTheConstraint() => Assert.Equal(60, Run("""
        interface Damageable {
          prop hp: int { get }
          fn damage(amount: int)
          readonly fn isDead() -> bool => hp <= 0
          fn twice(amount: int) { damage(amount); this.damage(amount) }
        }
        struct Barrel : Damageable {
          public var hp: int = 10
          public fn damage(amount: int) { hp -= amount }
        }
        class Wall : Damageable { public prop hp: int { get; set } = 50; public fn damage(amount: int) { hp -= amount } }
        fn f<T: Damageable>(t: T) -> int => t.hp
        fn g<T: Damageable>(t: T) { t.damage(1) }
        public fn run() -> int { g(Wall()); return f(Barrel()) + f(Wall()) }
        """));

    [Fact]
    public void AListHoldsBothClassesAndStructs() => Assert.Equal(74600, Run("""
        interface Damageable {
          prop hp: int { get }
          fn damage(amount: int)
          readonly fn isDead() -> bool => hp <= 0
          fn twice(amount: int) { damage(amount); this.damage(amount) }
        }
        struct Barrel : Damageable {
          public var hp: int = 10
          public fn damage(amount: int) { hp -= amount }
        }
        class Wall : Damageable { public prop hp: int { get; set } = 50; public fn damage(amount: int) { hp -= amount } }
        public fn run() -> int { let all: List<Damageable> = [Barrel(), Wall(), Barrel(3)]
         var n = 0
         for d in all { d.damage(4); n = n * 100 + d.hp + (d is Barrel ? 1 : 0) }
         return n }
        """));

    [Fact]
    public void EnumsImplementInterfaces() => Assert.Equal(303486, Run("""
        interface Named { readonly fn name() -> int; readonly fn describe() -> int => name() * 2 }
        enum Rarity : u8, Named { Common, Epic = 5
          public readonly fn name() -> int => this == .Epic ? 4 : 1 }
        enum Shape : Named { Dot, Box(w: int, label: string)
          public readonly fn name() -> int => match this {
            case .Dot => 7
            case .Box(w, _) => w } }
        fn n<T: Named>(t: T) -> int => t.describe()
        public fn run() -> int {
          let a: Named = Rarity.Epic
          let b: Named = Shape.Box(3, "hello")
          let r = a as! Rarity
          let c = b as Shape
          return n(Rarity.Common) * 1000 + n(Shape.Dot) * 100 + a.describe() * 10 + b.describe() + (r == .Epic ? 100000 : 0) + (c != null ? 200000 : 0) }
        """));

    [Fact]
    public void UsingClosesAStruct() => Assert.Equal(144, Run("""
        var log: int = 0
        struct File : Closeable { var id: int; public fn close() { log = log * 10 + id; id = 0 } }
        fn use<T: Closeable>(t: T) { using f = t
         log += 1 }
        public fn run() -> int {
          if true {
            using f = File(3)
            log += 1
          }
          use(File(4))
          return log }
        """));

    [Fact]
    public void GenericInterfacesAndTheirDefaults() => Assert.Equal(36547, Run("""
        interface Source<T> { fn next() -> T; fn peek() -> T => next() }
        struct Counter : Source<int> { var n: int; public fn next() -> int { n += 1; return n } }
        struct Rep<T> : Source<T> { let v: T; public fn next() -> T => v }
        fn sum<S: Source<int>>(ref s: S) -> int { var t = 0
         for i in 0..4 { t += s.next() + s.peek() }
         return t }
        public fn run() -> int { var c = Counter(0); var r = Rep(5)
          let b: Source<int> = r
          let d: Source<string> = Rep("abc")
          return sum(ref c) * 1000 + sum(ref r) + b.peek() * 100 + (d.peek() == "abc" ? 7 : 0) }
        """));

    [Fact]
    public void EveryPlaceThatTakesAnInterface() => Assert.Equal(9181642, Run("""
        interface Damageable {
          prop hp: int { get }
          fn damage(amount: int)
          readonly fn isDead() -> bool => hp <= 0
          fn twice(amount: int) { damage(amount); this.damage(amount) }
        }
        struct Barrel : Damageable {
          public var hp: int = 10
          public fn damage(amount: int) { hp -= amount }
        }
        fn over(d: Damageable) -> int => 1
        fn over(b: Barrel) -> int => 2
        fn ret() -> Damageable => Barrel(4)
        fn opt(b: Barrel?) -> Damageable? => b
        struct Holder { var d: Damageable }
        public fn run() -> int {
          let h = Holder(Barrel(6))
          let g: Damageable? = null
          let none = opt(null)
          let some = opt(Barrel(8))
          var arr: Damageable[] = [Barrel(1), Barrel(2)]
          arr[0].damage(1)
          let t: (Damageable, int) = (Barrel(9), 1)
          return over(Barrel()) + ret().hp * 10 + h.d.hp * 100 + (none == null ? 1000 : 0) + (some?.hp ?? 0) * 10000 + (arr[0].isDead() ? 100000 : 0) + (g == null ? 0 : 5) + t.0.hp * 1000000 }
        """));

    [Fact]
    public void StructsWithReferences() => Assert.Equal(8632, Run("""
        interface Damageable {
          prop hp: int { get }
          fn damage(amount: int)
          readonly fn isDead() -> bool => hp <= 0
          fn twice(amount: int) { damage(amount); this.damage(amount) }
        }
        struct Barrel : Damageable {
          public var hp: int = 10
          public fn damage(amount: int) { hp -= amount }
        }
        struct Bag : Damageable { var names: string[]; public prop hp: int => names.length; public fn damage(amount: int) { names = ["x"] } }
        class K { var n: int = 0 }
        struct R : Damageable { let k: K; public prop hp: int { get => k.n }
          public fn damage(amount: int) { k.n += amount } }
        fn all<T: Damageable>(items: T[]) -> int { var s = 0
         for i in 0..items.length { items[i].damage(2); s += items[i].hp }
         return s }
        public fn run() -> int {
          let k = K()
          let r: Damageable = R(k)
          r.twice(3)
          let b: Damageable = Bag(["a", "b", "c"])
          let before = b.hp
          b.damage(1)
          let back = b as! Bag
          return all([Barrel(5), Barrel(7)]) * 1000 + r.hp * 100 + before * 10 + b.hp + back.names.length }
        """));

    [Fact]
    public void DefaultsUseThisAsAValueAndInLambdas() => Assert.Equal(5101613, Run("""
        interface Damageable {
          prop hp: int { get }
          fn damage(amount: int)
          readonly fn isDead() -> bool => hp <= 0
          fn twice(amount: int) { damage(amount); this.damage(amount) }
        }
        struct Barrel : Damageable {
          public var hp: int = 10
          public fn damage(amount: int) { hp -= amount }
        }
        fn later<T: Damageable>(t: T) -> fn() -> int { let x = t
         return () => x.hp + (x.isDead() ? 1 : 0) }
        fn meth<T: Damageable>(t: T) -> fn() -> bool => t.isDead
        interface Self { fn me() -> Self => this; readonly fn id() -> int; fn lam() -> int { let f = () => id() * 2
         return f() }
         readonly fn lam2() -> int { let f = () => id() * 3
         return f() } }
        struct Q : Self { let v: int; public readonly fn id() -> int => v }
        fn z<T: Self>(ref t: T) -> int => t.me().id() + t.lam2()
        public fn run() -> int { var q = Q(4)
         let s: Self = Q(5)
         return later(Barrel(3))() + (meth(Barrel(0))() ? 10 : 0) + z(ref q) * 100 + s.lam() * 10000 + s.me().id() * 1000000 }
        """));

    [Fact]
    public void IndexersPropertiesAndCallers() => Assert.Equal(6931206, Run("""
        interface Damageable {
          prop hp: int { get }
          fn damage(amount: int)
          readonly fn isDead() -> bool => hp <= 0
          fn twice(amount: int) { damage(amount); this.damage(amount) }
        }
        struct Barrel : Damageable {
          public var hp: int = 10
          public fn damage(amount: int) { hp -= amount }
        }
        interface Grid { prop this[i: int]: int { get set }; prop size: int { get }; prop w: int { get set }
         fn this(x: int) -> int => x + size }
        struct G : Grid { var a: int = 1; var b: int = 2; var w: int = 5
          public prop this[i: int]: int { get => i == 0 ? a : b; set { if i == 0 { a = value } else { b = value } } }
          public prop size: int => 2 }
        fn u<T: Grid>(ref g: T) -> int { g[0] += 5; g[1] = g[0] * 2; g.w += 3; g.w++; return g[0] + g[1] * 100 + g(1) * 10000 }
        fn v(g: Grid) -> int { g[0] += 5; g[1] = g[0] * 2; g.w += 3; g.w++; return g[0] + g[1] * 100 + g(1) * 10000 + g.w * 100000 }
        public fn run() -> int { var g = G(); let x = u(ref g); if x != v(G()) - 900000 { return -1 }
         return x + g.w * 100000 + g.a * 1000000 }
        """));

    [Fact]
    public void ReferencesAndTheDefaultsOfTheInterface() => Assert.Equal(414567, Run("""
        interface Damageable {
          prop hp: int { get }
          fn damage(amount: int)
          readonly fn isDead() -> bool => hp <= 0
          fn twice(amount: int) { damage(amount); this.damage(amount) }
        }
        struct Barrel : Damageable {
          public var hp: int = 10
          public fn damage(amount: int) { hp -= amount }
        }
        interface Swap { fn swap(ref a: int, out b: int, in c: int); fn sum(params xs: Span<int>) -> int => 0; fn opt(a: int = 4, b: int = 5) -> int }
        struct S : Swap { var n: int; public fn swap(ref a: int, out b: int, in c: int) { b = a + c; a = n; n = 9 }
         public fn opt(x: int = 1, y: int = 2) -> int => x * 10 + y }
        fn go<T: Swap>(ref s: T) -> int { var a = 3; s.swap(ref a, out let b, in 4); return a * 10 + b + s.opt() * 100 + s.opt(b: 1) * 10000 }
        fn no(s: Swap) -> int { var a = 3; s.swap(ref a, out let b, in 4); return a * 10 + b + s.opt() * 100 + s.opt(b: 1) * 10000 }
        public fn run() -> int { var s = S(6); let x = go(ref s); return x == no(S(6) as! Swap) && s.n == 9 ? x : -x }
        """));

    [Fact]
    public void GenericTypesWithStructArguments() => Assert.Equal(10588099, Run("""
        interface Shape { readonly fn area() -> int }
        struct Sq : Shape { let s: int; public readonly fn area() -> int => s * s }
        class Box<T: Shape> { public var item: T
          constructor(item: T) { this.item = item }
          public fn a() -> int => item.area()
          public fn asShape() -> Shape => item }
        class Circle : Shape { public readonly fn area() -> int => 3 }
        struct Two<T: Shape, U: Shape> : Shape { let t: T; let u: U; public readonly fn area() -> int => t.area() + u.area() }
        fn big<T: Shape>(items: List<T>) -> int { var s = 0
          for i in items { s += i.area() }
          return s }
        public fn run() -> int {
          let b = Box(Sq(3))
          let t = Two(Sq(2), Two(Sq(1), Circle()))
          let s: Shape = t
          let back = s as! Two<Sq, Two<Sq, Circle>>
          return b.a() + b.asShape().area() * 10 + t.area() * 1000 + s.area() * 10000 + back.u.t.area() * 10000000 + big([Sq(1), Sq(2)]) * 100000 }
        """));

    [Fact]
    public void PropertiesOfEnums() => Assert.Equal(75010, Run("""
        interface Named { prop name: string { get }; prop n: int { get set } }
        enum Rarity : u8, Named { Common, Epic = 5
          public prop name: string => this == .Epic ? "epic" : "common"
          public prop n: int { get => int(this); set { this = value == 5 ? .Epic : .Common } }
          static prop count: int { get; set } = 3
          prop this[i: int]: int => int(this) + i }
        fn n<T: Named>(ref t: T) -> int { let a = t.name == "epic" ? 1 : 0
         t.n = 5
         return a + (t.name == "epic" ? 10 : 0) }
        public fn run() -> int { var r = Rarity.Common
          let x = n(ref r)
          r.n = 0
          let d = Rarity.Epic as! Named
          return x + r.n * 100 + d.n * 1000 + Rarity.Epic[2] * 10000 }
        """));

    [Fact]
    public void PlacesOfEveryKind() => Assert.Equal(810734, Run("""
        interface Acc { fn add(n: int); prop total: int { get } }
        struct Sum : Acc { var total: int = 0; public fn add(n: int) { total += n } }
        class Holder { public var s: Sum = Sum(); public var arr: Sum[] = [Sum(), Sum()] }
        fn fill<A: Acc>(ref a: A) { a.add(1); a.add(2) }
        class G<A> where A: Acc, constructor() { public var a: A = A()
          public fn go() -> int { a.add(5); let c = a; return c.total } }
        fn mk<A: Acc>(a: A) -> A { var b = a
         b.add(7)
         return b }
        public fn run() -> int { let h = Holder()
          fill(ref h.s); fill(ref h.arr[1]); h.s.add(1)
          let o: Acc? = null
          o?.add(1)
          let p: Acc? = Sum(3)
          p?.add(4)
          let g = G<Sum>()
          g.go()
          return h.s.total + h.arr[1].total * 10 + (p?.total ?? 0) * 100 + g.go() * 1000 + mk(Sum(1)).total * 100000 }
        """));

    [Fact]
    public void GenericEnums() => Assert.Equal(6004, Run("""
        enum Opt<T>: Lens<T> { None, Some(v: T)
          public readonly fn len() -> int => this is .None ? 0 : 1
          public prop first: T? => match this { case .Some(v) => v
           case .None => null } }
        interface Lens<T> { readonly fn len() -> int; prop first: T? { get } }
        fn ln<T: Lens<int>>(t: T) -> int => t.len() + (t.first ?? 100)
        public fn run() -> int { let a = Opt<int>.Some(3)
         let b: Lens<int> = Opt<int>.None
         let o = b as Opt<int>
         return ln(a) + b.len() * 10 + (b.first == null ? 1000 : 0) + (o == null ? 0 : 5000) }
        """));

    [Fact]
    public void BoxesOfNullsAndOfFunctions() => Assert.Equal(3211300, Run("""
        interface I { fn a() -> int }
        struct S : I { let v: string; public fn a() -> int => v == "x" ? 1 : 2 }
        fn f(i: I?) -> int => i == null ? 0 : i.a()
        fn pick(b: bool) -> I => b ? S("x") : S("y")
        fn tn(i: I) -> int { if i is S { var s = i as! S
         return s.a() + 10 }
         return 0 }
        public fn run() -> int { var n = 0
          for i in 0..100 { n += f(S("x")) + tn(pick(false)) }
          let m: Map<string, I> = ["a": S("x")]
          let q: I? = m["a"]
          let fnn: fn() -> I = () => S("y")
          let e = S("x") as I
          let nn: S? = null
          let ee = nn as I
          return n + (q?.a() ?? 0) * 10000 + fnn().a() * 100000 + (e != null ? 1000000 : 0) + (ee == null ? 2000000 : 0) }
        """));

    [Fact]
    public void InterfacesThatExtendOthers() => Assert.Equal(1133, Run("""
        interface A { readonly fn f() -> int => 1 }
        interface B { readonly fn f() -> int => 2 }
        struct T : A, B { public readonly fn f() -> int => 3 }
        interface D : A { readonly fn g() -> int => f() * 10 }
        struct U : D { }
        fn a<X: A>(x: X) -> int => x.f()
        fn b<X: B>(x: X) -> int => x.f()
        fn d<X: D>(x: X) -> int => x.f() + x.g()
        public fn run() -> int => a(T()) + b(T()) * 10 + d(U()) * 100
        """));

    [Fact]
    public void ComparableStructsAndCopiedDefaults() => Assert.Equal(2049, Run("""
        interface Cmp<T> { readonly fn cmp(o: T) -> int }
        struct V : Cmp<V> { let n: int; public readonly fn cmp(o: V) -> int => n - o.n }
        fn max<T: Cmp<T>>(items: T[]) -> T { var best = items[0]
          for i in 1..items.length { if items[i].cmp(best) > 0 { best = items[i] } }
          return best }
        interface Counter { fn next() -> int; fn two() -> int { let a = next()
           let f = () => a + 1
           return f() + next() }
        }
        struct K : Counter { var n: int = 0; public fn next() -> int { n += 1
          return n } }
        fn go<C: Counter>(ref c: C) -> int => c.two()
        public fn run() -> int { var k = K()
          return max([V(3), V(9), V(4)]).n + go(ref k) * 10 + k.n * 1000 }
        """));

    [Fact]
    public void MatchOnAnInterface() => Assert.Equal(9174151, Run("""
        interface I { readonly fn v() -> int }
        struct S : I { let n: int; public readonly fn v() -> int => n }
        class C : I { public readonly fn v() -> int => 50 }
        fn sum(items: I[]) -> int { var t = 0
          for i in items { t += match i { case is S s if s.n > 5 => 100
            case is S s => s.n
            case is C => i.v()
            case _ => 0 } }
          return t }
        fn pick<T: I>(a: T, b: T, f: bool) -> T => f ? a : b
        fn th() -> int { let i: I = C()
          try { let s = i as! S
            return s.n } catch e: Exception { return 7 } }
        public fn run() -> int {
          let c = (S(1) as! I) is S
          let r = readonlyOne(S(9))
          return sum([S(1), S(9), C()]) + pick(S(3), S(4), false).v() * 1000 + th() * 10000 + (c ? 100000 : 0) + r * 1000000 }
        fn readonlyOne(i: I) -> int => i.v()
        """));

    [Fact]
    public void StructsInsideStructsWithFixedArrays() => Assert.Equal(74051, Run("""
        interface Hit { fn hit(n: int); prop hp: int { get } }
        struct B : Hit { var hp: int; let big: int[8]; public fn hit(n: int) { hp -= n + big[2] } }
        struct W { var b: B; let tag: string }
        struct WW : Hit { var w: W; public prop hp: int => w.b.hp; public fn hit(n: int) { w.b.hit(n * 2) } }
        fn two<T: Hit>(ref t: T) { t.hit(1); t.hit(2) }
        public fn run() -> int { var ww = WW(W(B(100, [1, 2, 3, 4, 5, 6, 7, 8]), "t"))
          two(ref ww); two(ref ww.w.b); ww.hit(1)
          let h: Hit = ww
          h.hit(10)
          let back = h as! WW
          return ww.hp * 1000 + back.w.b.hp }
        """));

    [Fact]
    public void GenericCodeThatBoxes() => Assert.Equal(561371, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; fn rec(n: int) -> int => n == 0 ? v() : rec(n - 1) + 1 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        fn r<T: I>(t: T) -> I => t
        fn q<T: I>(t: T) -> int { let i: I = t
         i.bump()
         return i.v() * 10 + t.v() }
        public fn run() -> int => r(S(1)).v() + q(S(2)) * 10 + q(C()) * 1000 + r(C()).v()
        """));

    [Fact]
    public void DefaultsThatCallThemselves() => Assert.Equal(101058, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; fn rec(n: int) -> int => n == 0 ? v() : rec(n - 1) + 1 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        fn all(params xs: Span<I>) -> int { var t = 0
         for x in xs { t += x.rec(2) }
         return t }
        fn rr<T: I>(ref t: T) -> int => t.rec(3)
        public fn run() -> int { let l: List<I> = []
         l.add(S(1))
         l.add(C())
         let s = S(4)
         var m = S(7)
         return all(s, C()) + l[0].v() * 1000 + rr(ref m) * 10000 }
        """));

    [Fact]
    public void TwoInterfacesInOneConstraint() => Assert.Equal(33003, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; fn rec(n: int) -> int => n == 0 ? v() : rec(n - 1) + 1 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        interface J { fn w() -> int; fn this(k: int) -> int => w() * k }
        struct SJ : I, J { var n: int; public readonly fn v() -> int => n; public fn w() -> int { n += 1
         return n } }
        fn both<T: I>(ref t: T) -> int where T: J { let a = t.v()
         let b = t.w()
         let f = () => a + b
         return f() + t(10) * 100 + t.v() * 10000 }
        public fn run() -> int { var s = SJ(1)
         return both(ref s) }
        """));

    [Fact]
    public void BoxesThatShareAClass() => Assert.Equal(1701, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; fn rec(n: int) -> int => n == 0 ? v() : rec(n - 1) + 1 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        struct H : I { let c: C; let name: string; public readonly fn v() -> int => c.n; public fn bump() { c.n += 10 } }
        class Own { public var h: I; public var o: I? = null
         constructor(h: I) { this.h = h } }
        public fn run() -> int { let c = C()
         let o = Own(H(c, "abc"))
         o.h.bump(); o.o = o.h; o.o?.bump()
         o.h = S(1)
         let same = o.o
         let h = same as H
         o.o = null
         return c.n * 10 + (h?.name == "abc" ? 1 : 0) + o.h.v() * 1000 }
        """));

    [Fact]
    public void ForRefAndFieldsOfAParameterType() => Assert.Equal(7332, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; fn rec(n: int) -> int => n == 0 ? v() : rec(n - 1) + 1 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        fn f<T: I>(xs: T[]) { for ref x in xs { x.bump() } }
        fn g<T: I>(x: T) -> T { var y = x
         y.bump(); y.bump()
         return y }
        struct W<T: I> { var t: T
          public fn go() { t.bump() }
          public readonly fn see() -> int => t.v() }
        public fn run() -> int { let a: S[] = [S(1), S(2)]
         f(a)
         var w = W(S(5)); w.go(); w.t.bump()
         return a[0].v() + a[1].v() * 10 + g(S(1)).v() * 100 + w.see() * 1000 }
        """));

    [Fact]
    public void BoxesInsideBoxes() => Assert.Equal(306, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; fn rec(n: int) -> int => n == 0 ? v() : rec(n - 1) + 1 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        interface P { fn mk() -> P }
        struct T1 : P { let v: int; public fn mk() -> P => T1(v + 1) }
        interface Tree { readonly fn sum() -> int }
        struct Leaf : Tree { let v: int; public readonly fn sum() -> int => v }
        struct Pair : Tree { let a: Tree; let b: Tree; public readonly fn sum() -> int => a.sum() + b.sum() }
        public fn run() -> int { let x: P = T1(1)
         let y = x.mk().mk() as! T1
         let t: Tree = Pair(Pair(Leaf(1), Leaf(2)), Leaf(3))
         return y.v * 100 + t.sum() }
        """));

    [Fact]
    public void NullableStructsInGenericCode() => Assert.Equal(1003109067, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; readonly fn dbl() -> int => v() * 2 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        fn f<T: I>(t: T?) -> int => t?.dbl() ?? 7
        fn g<T: I>(t: T?) -> int { if t == null { return 1 }
         return t.dbl() + t.v() }
        fn h<T: I>(t: T?) -> int => t == null ? 0 : t.v()
        public fn run() -> int { let n: S? = null
         let s: S? = S(3)
         return f(n) + f(s) * 10 + g(s) * 1000 + g(n) * 100000 + h(s) * 1000000 + f<C>(C()) * 10000000 }
        """));

    [Fact]
    public void CloseableAsAValue() => Assert.Equal(123, Run("""
        var log: int = 0
        struct F : Closeable { var id: int; public fn close() { log = log * 10 + id } }
        fn end(c: Closeable) { c.close() }
        public fn run() -> int { log = 0
         let c = F(1) as! Closeable
         c.close(); end(F(2))
         if true { using d = F(3) as! Closeable
          log += 0 }
         return log }
        """));

    [Fact]
    public void BoxesInGlobalsAndFields() => Assert.Equal(91265, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; readonly fn dbl() -> int => v() * 2 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        let one: I = S(4)
        var two: I? = null
        class K { public var i: I = S(5); static let st: I = S(6)
         public static fn get() -> I => st }
        public fn run() -> int { one.bump(); two = S(9); let k = K(); k.i.bump()
         let r = one.v() + k.i.v() * 10 + K.get().dbl() * 100 + (two?.v() ?? 0) * 10000
         one.bump(); two = null
         return r }
        """));

    [Fact]
    public void GenericCollectionsOfStructs() => Assert.Equal(4215315, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; readonly fn dbl() -> int => v() * 2 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class Q<T: I> { var items: List<T> = []; public fn add(t: T) { items.add(t) }
          public fn all() -> int { var s = 0
           for i in 0..items.length { items[i].bump(); s += items[i].dbl() }
           for x in items { s += x.v() }
           return s }
          public fn first() -> I => items[0]
          public fn m() -> fn() -> int => items[0].dbl }
        public fn run() -> int { let q = Q<S>(); q.add(S(1)); q.add(S(2))
         let c = Q<C>(); c.add(C())
         return q.all() + c.all() * 100 + q.first().v() * 100000 + q.m()() * 1000000 }
        """));

    [Fact]
    public void BoxesWithSeveralFields() => Assert.Equal(150512221, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; readonly fn dbl() -> int => v() * 2 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        fn t<T: I>(a: T, b: T) -> (T, int) => (a, b.v())
        fn m<T: I>(xs: Map<int, T>) -> int { var s = 0
         for (k, x) in xs { s += k * x.dbl() }
         return s }
        struct Big : I { let a: string; let s: S; let o: C?; public readonly fn v() -> int => s.n + (o?.n ?? 0) }
        public fn run() -> int { let r = t(S(1), S(2))
         let mm: Map<int, S> = [1: S(3), 2: S(4)]
         let b: I = Big("x", S(1), C())
         let bb = b as! Big
         let q = b as Big
         return r.0.v() + r.1 * 10 + m(mm) * 100 + b.v() * 10000 + (bb.o?.n ?? 0) * 1000000 + (q != null ? q.s.n : 0) * 100000000 }
        """));

    [Fact]
    public void TestsOfANullableInterface() => Assert.Equal(73920, Run("""
        interface I { readonly fn v() -> int; fn bump() { }; readonly fn dbl() -> int => v() * 2 }
        struct S : I { var n: int; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        class C : I { public var n: int = 50; public readonly fn v() -> int => n; public fn bump() { n += 1 } }
        fn sw(i: I?) -> int { if i == null { return 0 }
         match i {
          case is S s => { return s.n }
          case _ => { return 9 } } }
        fn neg(i: I) -> int { if i is S s { return s.n }
         return 0 }
        fn both(i: I) -> int { if i is S s && s.n > 2 { return s.n }
         return 0 }
        public fn run() -> int => sw(null) + sw(S(2)) * 10 + sw(C()) * 100 + both(S(3)) * 1000 + both(C()) + neg(S(7)) * 10000
        """));

    private const string Types = """

        interface Hit { prop hp: int { get }; fn damage(amount: int); readonly fn isDead() -> bool => hp <= 0 }
        struct Barrel: Hit { var hp: int = 10; fn damage(amount: int) { hp -= amount } }
        class Wall: Hit { var hp: int = 50; fn damage(amount: int) { hp -= amount } }

        """;

    private static string[] Codes(string source) => CompiledScript.Codes(Types + source);

    [Fact]
    public void GenericCodeMakesNoObject()
    {
        string code = CompiledScript.Disassemble(Types + """
            fn blast<T: Hit>(ref target: T) -> bool { target.damage(5); return target.isDead() }
            public fn run() -> bool { var b = Barrel(); return blast(ref b) }
            """);
        Assert.DoesNotContain("<box>", code);
        // Only the default method of the interface itself has one, for the objects that take it.
        Assert.Equal(1, code.Split("CallIface").Length - 1);
    }

    [Theory]
    [InlineData("fn f(x: Hit) { }\nfn g(b: Barrel) { f(b) }", "TH9007")]
    [InlineData("fn f(x: Hit) { }\nfn g(b: Barrel) { f(b as! Hit) }", "")]
    [InlineData("fn f(x: Hit) { }\nfn g(w: Wall) { f(w) }", "")]
    [InlineData("fn f<T: Hit>(x: T) -> int => x.hp\nfn g(b: Barrel) { _ = f(b) }", "")]
    [InlineData("fn f<T: Hit>(x: T) { let h: Hit = x; h.damage(1) }\nfn g(w: Wall) { f(w) }", "")]
    [InlineData("fn f<T: Hit>(x: T) { let h: Hit = x; h.damage(1) }\nfn g(b: Barrel) { f(b) }", "TH9007")]
    [InlineData("fn f<T: Hit>(x: T) { let b: Hit = Barrel(); b.damage(x.hp) }\nfn g(b: Barrel) { f(b) }", "TH9007")]
    [InlineData("fn f<T: Hit>(x: T) { x.damage(1) }\nfn g(w: Wall) { f(w) }", "")]
    [InlineData("fn f<T: Hit>(x: T) { x.damage(1) }\nfn g(b: Barrel) { f(b) }", "TH2159")]
    [InlineData("struct P { }\nfn f(x: P) -> Hit => x", "TH2008")]
    [InlineData("fn f(x: Barrel?) -> Hit => x", "TH2008")]
    [InlineData("struct P { }\nfn f(h: Hit) -> bool => h is P", "TH2101")]
    [InlineData("class C { }\nfn f(c: C) -> bool => c is Barrel", "TH2098")]
    [InlineData("interface Other { }\nfn f(o: Other) -> bool => o is Barrel", "TH2098")]
    [InlineData("struct P { }\nfn f<T: Hit>(x: T) { }\nfn g(p: P) { f(p) }", "TH2152")]
    [InlineData("class C { }\nstruct P: C { }", "TH2084")]
    [InlineData("enum E: Hit, int { A }", "TH2092 TH2092 TH2084")]
    [InlineData("interface A { }\nenum E: int, A { X }", "")]
    [InlineData("interface A { }\nstack struct P: A { }", "TH2084")]
    [InlineData("interface A { event e: fn() }\nstruct P: A { }", "TH1001 TH1001 TH2084")]
    [InlineData("interface A { prop n: int { get set } }\nstruct P: A { let n: int }", "TH2092")]
    [InlineData("interface A { readonly fn f(); fn g() }\nstruct P: A { fn f() { }; readonly fn g() { } }", "TH2163")]
    [InlineData("interface A { readonly fn f() }\nclass P: A { fn f() { } }", "TH2163")]
    [InlineData("interface A { readonly fn f() { g() }; fn g() }", "TH2045")]
    [InlineData("interface A { readonly fn f() { n = 1 }; prop n: int { get set } }", "TH2045")]
    [InlineData("class A { var n: int = 0; readonly fn f(o: A) { o.n = 1; n = 1 } }", "TH2045")]
    [InlineData("interface A { fn f() { } }\ninterface B { fn f() { } }\nstruct P: A, B { }", "TH2164")]
    [InlineData("interface A { fn f() { } }\ninterface B { fn f() { } }\nstruct P: A, B { fn f() { } }", "")]
    [InlineData("interface A { fn f() { } }\ninterface B: A { fn f() { } }\nclass P: B { }", "")]
    [InlineData("enum E { A; prop n: int { get; set } }", "TH2072")]
    public void Diagnostics(string source, string expected) => Assert.Equal(expected, string.Join(" ", Codes(source)));

    [Fact]
    public void AnErrorOfADefaultIsReportedOnce() => Assert.Equal(["TH2008"], CompiledScript.Codes("""
        interface A { fn f() -> int => "x" }
        struct S: A { }
        fn g<T: A>(ref x: T) -> int => x.f()
        fn h() { var s = S(); _ = g(ref s) }
        """));

    /// <summary>The defaults that a call leaves out go after the arguments written.</summary>
    [Theory]
    [InlineData("fn f(a: int = 4, b: int = 5) -> int => a * 10 + b\npublic fn run() -> int => f(b: 1)", 41)]
    [InlineData("fn f(a: int, b: int = 5, c: int = 6) -> int => a * 100 + b * 10 + c\npublic fn run() -> int => f(1, c: 2)", 152)]
    [InlineData("var n: int = 0\nfn t() -> int { n += 1; return n }\nfn f(a: int = 9, b: int, c: int) -> int => a * 100 + b * 10 + c\npublic fn run() -> int => f(c: t(), b: t())", 921)]
    public void NamedArgumentsThatSkipADefault(string source, int expected) => Assert.Equal(expected, Run(source));
}
