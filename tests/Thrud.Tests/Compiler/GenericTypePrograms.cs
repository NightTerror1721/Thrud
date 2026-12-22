using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Small programs that mix generic types with the rest of the language, each with one result to check.</summary>
public class GenericTypePrograms
{
    private static int Run(string source)
    {
        using var script = new CompiledScript(source);
        return (int)script.Call("run");
    }

    [Fact]
    public void TypeArgumentsOfTheTypeAndOfTheFunction() => Assert.Equal(212101, Run("""
        class Entity { var id: int; constructor(id: int) { this.id = id } }
        class Enemy: Entity { constructor(id: int): super(id) { } }
        class Item: Entity { constructor(id: int): super(id) { } }
        interface Check<T: class> { fn check(x: Entity) -> bool => x is T }
        class A<T: class>: Check<T> { }
        class B: Check<Item> { }
        class C<T: class> { fn both<U: class>(x: Entity) -> int => (x is T ? 1 : 0) + (x is U ? 2 : 0)
          static fn s<U: class>(x: Entity) -> int => (x is T ? 1 : 0) + (x is U ? 2 : 0)
          fn via<U: class>(x: Entity) -> int => both<U>(x) * 10 + C<U>.s<T>(x) }
        public fn run() -> int {
          let a: Check<Enemy> = A<Enemy>(); let b: Check<Item> = B()
          let r = (a.check(Enemy(1)) ? 1 : 0) + (b.check(Enemy(1)) ? 10 : 0) + (b.check(Item(1)) ? 100 : 0)
          let f = (x: Entity) => C<Enemy>.s<Item>(x)
          return r + C<Enemy>().via<Item>(Enemy(1)) * 1000 + f(Item(2)) * 100000
        }
        """));

    [Fact]
    public void NodesAndEvents() => Assert.Equal(3245, Run("""
        class Node<T> { var v: T; let kids: List<Node<T>> = []; weak var parent: Node<T>? = null
          constructor(v: T) { this.v = v }
          constructor(v: T, p: Node<T>): this(v) { parent = p; p.kids.add(this) }
          static fn leaf(v: T) -> Node<T> => Node(v)
          fn count() -> int { var n = 1; for k in kids { n += k.count() }; return n }
          fn add(v: T) -> Node<T> => Node(v, this) }
        class Bus<K, T> { event sent(k: K, x: T); static event all(x: T); fn send(k: K, x: T) { sent(k, x); all(x) } }
        class Sub<T>: Bus<string, T> { var n = 0; constructor() { sent += got }; fn got(k: string, x: T) { n += k.byteLength } }
        public fn run() -> int {
          let r = Node.leaf(1); r.add(2).add(3); let s = Node.leaf("a"); s.add("b")
          let b = Sub<int>(); b.send("abc", 1); var m = 0
          let h = (x: int) => { m += x }
          Bus<string, int>.all += h; b.send("a", 4); Bus<string, int>.all -= h; b.send("a", 5)
          return r.count() * 1000 + s.count() * 100 + b.n + m * 10
        }
        """));

    [Fact]
    public void ValuesOfGenericStructsAndEnums() => Assert.Equal(7314, Run("""
        struct Vec<T> { var x: T; var y: T; constructor(x: T, y: T) { this.x = x; this.y = y }; constructor(v: T): this(v, v) { }
          prop first: T { get => x; set { x = value } }
          static fn of(v: T) -> Vec<T> => Vec(v)
          readonly fn map<U>(f: fn(readonly T) -> U) -> Vec<U> => Vec(f(x), f(y)) }
        struct Big<T> { var v: Vec<T>[2]; var t: (T, Vec<T>); var o: Vec<T>? = null }
        enum Shape<T> { Dot(at: Vec<T>), Line(a: Vec<T>, b: Vec<T>), Empty
          fn clear() { this = .Empty }
          static fn dot(v: T) -> Shape<T> => Shape.Dot(Vec(v))
          readonly fn size() -> int => match this { case .Dot => 1; case .Line => 2; case .Empty => 0 } }
        public fn run() -> int {
          var v = Vec.of(3); v.first += 4
          let w = v.map(x => "abc")
          var s = Shape<int>.dot(4); let n = s.size(); s.clear()
          let l = Shape.Line(Vec(1.5), Vec(2.5))
          var z = 0
          if l is Shape.Line(a, { y }) { z = int(a.x + y) }
          return v.x * 1000 + w.y.byteLength * 100 + n * 10 + s.size() + z
        }
        """));

    [Fact]
    public void OverridesReachTheirInstance() => Assert.Equal(4489, Run("""
        class Entity { var id: int; constructor(id: int) { this.id = id } }
        class Enemy: Entity { constructor(id: int): super(id) { } }
        abstract class Repo<K, T: Entity> { abstract fn key(x: T) -> K; let items: List<T> = []; virtual fn add(x: T) -> bool { items.add(x); return true }
          fn find(k: K) -> T? { for x in items { if key(x) == k { return x } }; return null } }
        sealed class ById<T: Entity>: Repo<int, T> { override fn key(x: T) -> int => x.id; override fn add(x: T) -> bool { if x.id < 0 { return false }; return super.add(x) } }
        class ByName: Repo<string, Enemy> { override fn key(x: Enemy) -> string => x.id > 5 ? "big" : "small" }
        fn fill<K, T: Entity>(r: Repo<K, T>, x: T) -> int => r.add(x) ? 1 : 0
        fn direct<T: Entity>(r: ById<T>, x: T) -> int => r.add(x) ? 1 : 0
        public fn run() -> int {
          let a = ById<Enemy>(); let b = ByName(); let c = ById<Entity>()
          var n = fill(a, Enemy(4)) + fill(b, Enemy(8)) + fill(a, Enemy(-1)) + direct(a, Enemy(5)) + direct(c, Entity(9))
          return n * 1000 + (a.find(4)?.id ?? 0) * 100 + (b.find("big")?.id ?? 0) * 10 + (c.find(9)?.id ?? 0)
        }
        """));

    [Fact]
    public void WhatATypeParameterCanDo() => Assert.Equal(121311, Run("""
        class Same<T> { fn eq(a: T, b: T) -> bool => a == b; fn id(xs: List<T>, m: Map<int, T>) -> T { let t = (xs[0], m[1]); return t.0 }
          fn opt(x: T?) -> T? { if x != null { return x }; return null }
          fn arr(x: T) -> T[] { let a = Array<T>(2, i => x); return a } 
          fn span(xs: Span<T>) -> int { var n = 0; for x in xs { n += 1 }; return n } }
        class Wrap<T> { var it: Same<T> = Same<T>(); static let one: Same<T> = Same<T>(); static fn use() -> Same<T> => one }
        fn text(a: string, b: string) -> string => a + b
        public fn run() -> int {
          let s = Same<string>(); let i = Wrap<int>()
          return (s.eq("ab", text("a", "b")) ? 1 : 0) + (i.it.eq(3, 3) ? 10 : 0) + s.arr("abc")[1].byteLength * 100 + (i.it.opt(null) == null ? 1000 : 0) + s.span(["a", "b"]) * 10000 + (Wrap<string>.use().eq("a", "a") ? 100000 : 0)
        }
        """));

    [Fact]
    public void TypesInsideTypes() => Assert.Equal(243317, Run("""
        class Entity { var id: int; constructor(id: int) { this.id = id } }
        class Enemy: Entity { constructor(id: int): super(id) { } }
        class Event2<T> { let subs: List<fn(T)> = []; fn on(f: fn(T)) { subs.add(f) }; fn fire(x: T) { for s in subs { s(x) } } }
        class Game { let hit: Event2<Enemy> = Event2<Enemy>(); var total = 0; constructor() { hit.on(e => { total += e.id }) } }
        class Cache<K, V: class> { let vals: Map<int, V> = [:]; let keys: List<K> = []
          fn get(i: int, k: K, make: fn(K) -> V) -> V { if !vals.containsKey(i) { vals[i] = make(k); keys.add(k) }; return vals[i] } }
        class Pool<T: constructor()> { var made = 0; fn many(n: int) -> List<T> { let xs: List<T> = []; for i in 0..n { xs.add(T()); made += 1 }; return xs } }
        class Cell { var v = 3 }
        struct Zero { var v = 4 }
        class Outer<T> { let inner: Pool<Cell> = Pool<Cell>(); let p: List<Outer<T>[]> = []; var t: T? = null }
        fn deep<T>(x: T, n: int) -> int { let o = Outer<T>(); o.t = x; return n == 0 ? o.inner.many(2).length : deep<T>(x, n - 1) }
        public fn run() -> int {
          let g = Game(); g.hit.fire(Enemy(3)); g.hit.fire(Enemy(4))
          let c = Cache<string, Enemy>(); let a = c.get(1, "abc", k => Enemy(k.byteLength)); let b = c.get(1, "z", k => Enemy(100))
          return g.total + (a === b ? 10 : 0) + b.id * 100 + Pool<Cell>().many(2)[1].v * 1000 + Pool<Zero>().many(2)[1].v * 10000 + deep("a", 3) * 100000
        }
        """));

    [Fact]
    public void ActualTypesReachLambdasPropertiesAndEvents() => Assert.Equal(121213, Run("""
        class Entity { }
        class Enemy: Entity { }
        class Item: Entity { }
        class A<T: class> { virtual fn is1(x: Entity) -> bool => x is T; fn lam() -> fn(Entity) -> bool => x => this.is1(x); prop p: bool => Global.e is T; event e(x: Entity); constructor() { e += h }; fn h(x: Entity) { if x is T { n += 1 } }; var n = 0; fn go(x: Entity) { e(x) }
           fn nested() -> bool { let f = () => { let g = () => Global.e is T; return g() }; return f() }
           fn mv() -> fn(Entity) -> bool => is1 }
        class Global { static let e: Entity = Enemy() }
        class B<X, U: class>: A<U> { override fn is1(x: Entity) -> bool => super.is1(x) || false; fn both(x: Entity) -> bool => x is X2<U> }
        class X2<T>: Entity { }
        class C: B<int, Item> { }
        fn b(x: bool, n: int) -> int => x ? n : 0
        public fn run() -> int {
          let a = A<Enemy>(); let c = C(); a.go(Enemy()); a.go(Item()); c.go(Item()); c.go(Item())
          return b(a.lam()(Enemy()), 1) + b(c.lam()(Enemy()), 2) + b(a.p, 4) + b(c.p, 8) + b(a.nested(), 16) + b(c.nested(), 32) + b(a.mv()(Enemy()), 64) + b(c.mv()(Item()), 128) + a.n * 1000 + c.n * 10000 + b(c.both(X2<Item>()), 100000) + b(c.both(X2<Enemy>()), 200000)
        }
        """));

    [Fact]
    public void InterfacesOfInterfaces() => Assert.Equal(743, Run("""
        interface Shape { fn area() -> int }
        class Sq: Shape { fn area() -> int => 4 }
        interface Conv<A, B> { fn conv(a: A) -> B; prop count: int { get } }
        interface Twice<T>: Conv<T, T> { fn two(x: T) -> T => conv(conv(x)) }
        class Inc: Twice<int> { prop count: int { get; private set } = 0; fn conv(a: int) -> int { count += 1; return a + 1 } }
        class Len<T: Shape>: Conv<T, int> { prop count: int => 9; fn conv(a: T) -> int => a.area() }
        fn go<A, B>(c: Conv<A, B>, x: A) -> B => c.conv(x)
        public fn run() -> int {
          let i = Inc(); let t: Twice<int> = i; let r = t.two(3) + go(i, 1)
          return r * 100 + go(Len<Sq>(), Sq()) * 10 + i.count
        }
        """));

    [Fact]
    public void ArraysAndTrees() => Assert.Equal(61513936, Run("""
        struct Pt { var x: int; var y: int }
        class Arr<T> { var data: T[]; var n = 0; constructor(cap: int, fill: T) { data = Array<T>(cap, i => fill) }
          fn add(x: T) { data[n] = x; n += 1 }
          fn each(f: fn(T)) { for i in 0..n { f(data[i]) } }
          prop this[i: int]: T { get => data[i]; set { data[i] = value } }
          fn swap(ref a: T, i: int) { let t = a; a = data[i]; data[i] = t }
          fn total(f: fn(Span<T>) -> int) -> int => f(data[0..n])
        }
        class Tree<K, V> { let root: TNode<K, V>? = null; let cmp: fn(K, K) -> int; var r: TNode<K, V>? = null; constructor(cmp: fn(K, K) -> int) { this.cmp = cmp }
          fn put(k: K, v: V) { r = ins(r, k, v) }
          private fn ins(n: TNode<K, V>?, k: K, v: V) -> TNode<K, V> { if n == null { return TNode(k, v) }; let c = cmp(k, n.k); if c < 0 { n.l = ins(n.l, k, v) } else if c > 0 { n.r = ins(n.r, k, v) } else { n.v = v }; return n }
          fn get(k: K) -> V? { var n = r; while n != null { let c = cmp(k, n.k); if c == 0 { return n.v }; n = c < 0 ? n.l : n.r }; return null } }
        class TNode<K, V> { let k: K; var v: V; var l: TNode<K, V>? = null; var r: TNode<K, V>? = null; constructor(k: K, v: V) { this.k = k; this.v = v } }
        public fn run() -> int {
          let a = Arr(4, Pt(x: 0, y: 0)); a.add(Pt(x: 1, y: 2)); a.add(Pt(x: 3, y: 4)); var s = 0; a.each(p => { s += p.y })
          var p = Pt(x: 9, y: 9); a.swap(ref p, 1); s += p.x * 10 + a[1].x * 100
          let b = Arr(2, "zz"); b.add("a"); b[1] = "abc"; s += b[1].byteLength * 1000 + b.total(x => x.length) * 10000
          let t = Tree<int, string>((x, y) => x - y); for i in [5, 2, 8, 1, 9] { t.put(i, $"n{i}") }; t.put(8, "eight")
          let u = Tree<string, Pt>((x, y) => x.byteLength - y.byteLength); u.put("a", Pt(x: 1, y: 1)); u.put("bbb", Pt(x: 7, y: 6))
          return s + (t.get(8) ?? "").byteLength * 100000 + (t.get(7) == null ? 1000000 : 0) + (u.get("ccc")?.y ?? 0) * 10000000
        }
        """));

    [Fact]
    public void VirtualsOfClassesThatAreNeverCreated() => Assert.Equal(5024321, Run("""
        abstract class Animal { abstract fn legs() -> int }
        class Dog: Animal { override fn legs() -> int => 4 }
        class Bird: Animal { override fn legs() -> int => 2 }
        // never created, but its virtual is called through the base
        class Base<T: Animal> { virtual fn make() -> T? => null; virtual fn n() -> int => make()?.legs() ?? 0; virtual prop w: int => 1 }
        class Mid<T: Animal>: Base<T> { override prop w: int => super.w + 10 }
        class Dogs: Mid<Dog> { override fn make() -> Dog? => Dog(); override prop w: int => super.w + 100 }
        class Birds<X>: Mid<Bird> { let x: X; constructor(x: X) { this.x = x }; override fn make() -> Bird? => Bird() }
        fn total<T: Animal>(b: Base<T>) -> int => b.n() * 1000 + b.w
        class Never<T> { virtual fn f(x: T) -> int => 1 }
        class Never2: Never<Dog> { override fn f(x: Dog) -> int => super.f(x) + x.legs() }
        fn use(n: Never<Dog>?, d: Dog) -> int => n == null ? 5 : n.f(d)
        public fn run() -> int => total(Dogs()) + total(Birds("a")) * 10 + total(Base<Dog>()) * 100 + use(null, Dog()) * 1000000
        """));

    [Fact]
    public void ExceptionsAndWeakReferences() => Assert.Equal(101011, Run("""
        class Err<T>: Exception { let v: T; constructor(v: T): super("e") { this.v = v } }
        class Res<T> { var open = true; var v: T; constructor(v: T) { this.v = v }; fn close() { open = false } }
        class Weak<T: class> { weak var r: T? = null; fn alive() -> bool => r != null; fn set(x: T) { r = x } }
        class E1 { var k = 3 }
        fn thrower<T>(x: T) { throw Err<T>(x) }
        fn guard<T>(x: T) -> bool { try { thrower(x) } catch e: Err<T> { return true } catch e: Exception { return false }; return false }
        class Catch<T: class> { fn go(f: fn()) -> bool { try { f() } catch e: Err<T> { return true } catch e: Exception { return false }; return false } }
        public fn run() -> int {
          let r = Res("abc"); defer { r.close() }
          let w = Weak<E1>(); if true { let e = E1(); w.set(e); if !w.alive() { return -1 } }
          let c = Catch<E1>()
          return (guard(1) ? 1 : 0) + (guard("a") ? 10 : 0) + (w.alive() ? 100 : 0) + (c.go(() => { thrower(E1()) }) ? 1000 : 0) + (c.go(() => { thrower("a") }) ? 10000 : 0) + (r.open ? 100000 : 0)
        }
        """));

    [Fact]
    public void EnumsInMatch() => Assert.Equal(7153620, Run("""
        enum Msg<T> { Text(s: string), Data(items: List<T>, n: int), Pair(a: T, b: T), None }
        enum Tri { A, B(x: Msg<int>), C(y: Msg<string>?) }
        fn sz<T>(m: Msg<T>) -> int => match m { case .Text(s) => s.byteLength; case .Data(xs, n) if n > 1 => xs.length * n; case .Data(_, _) => 1; case .Pair(_, _) => 2; case .None => 0 }
        fn eq<T>(m: Msg<T>, x: T) -> bool { if m is .Pair(a, _) { return a == x }; return false }
        public fn run() -> int {
          let xs: Msg<int>[] = [Msg<int>.Text("abc"), .Data([1, 2], 3), .Pair(1, 2), .None]; var t = 0; for x in xs { t = t * 10 + sz(x) }
          let q: Tri = .C(.Pair("u", "v")); let k = match q { case .C(let_) => 7; case _ => 0 }
          let o: Msg<string>? = .Data(["z"], 5)
          if (o ?? .None) is .Data(ys, n) { t += ys.length * 10000 * n }
          return t + (eq(Msg.Pair("a", "b"), "a") ? 100000 : 0) + k * 1000000
        }
        """));

    [Fact]
    public void StaticFieldsAndFixedArrays() => Assert.Equal(3325412, Run("""
        const N = 3
        class Mat<T> { static let Size: int = 4; static let zero: int = Size * N; let xs: T[] ; constructor(x: T) { xs = Array<T>(Size, i => x) } }
        struct W<T> { var a: T[2]; static fn k() -> int => 2 }
        class U<T> { static fn n() -> int => 1; static fn m() -> int => n() + U<T>.n() + U<int>.n(); let q: int = m(); let w: int = U<T>.m() }
        public fn run() -> int { var w = W<int>(a: [1, 2]); w.a[1] = 5; return Mat<int>.zero + Mat<string>("x").xs.length * 100 + w.a[1] * 1000 + W<string>.k() * 10000 + U<string>().q * 100000 + U<bool>().w * 1000000 }
        """));
}
