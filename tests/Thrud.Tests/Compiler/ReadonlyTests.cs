using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>readonly T</c>, and the read-only <c>this</c> of a <c>readonly fn</c> and of getters.</summary>
public class ReadonlyTests
{
    private const string Types = """
        class Part { public var n: int = 1; constructor(n: int) { this.n = n } }
        interface Named { readonly fn name() -> int
         fn rename(n: int) }
        class Item: Named { public var hp: int = 5; public var part: Part = Part(2); public var parts: List<Part> = []; public var grid: int[4]; public var pair: (int, Part) = (1, Part(3)); public var next: Item? = null
         constructor(hp: int) { this.hp = hp }
         public prop p: Part { get => part; set { part = value } }
         public prop auto: Part { get; set } = Part(8)
         public readonly fn get() -> Part => part
         public readonly fn me() -> Item => this
         public readonly fn both() -> (int, Part) => (hp, part)
         public readonly fn copy() -> Part[] => parts.toArray()
         public readonly fn name() -> int => hp
         public fn rename(n: int) { hp = n }
         public fn hit(n: int) { hp -= n } }
        class Orc: Item { constructor(): super(9) { } }
        struct Bag { var a: Part; var k: int; readonly fn first() -> Part => a
         fn grow() { k += 1 } }
        struct V { var x: int; var y: int; fn add(n: int) { x += n }
         readonly fn sum() -> int => x + y }
        enum Shape { Dot(p: Part), Flat(v: V), None }


        """;

    private static int Run(string source)
    {
        using var script = new CompiledScript(Types + source);
        int before = script.Instance.LiveBlocks;
        int result = (int)script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return result;
    }

    [Fact]
    public void ReadingThroughAView() => Assert.Equal(1344, Run("""
        fn show(e: readonly Item) -> int {
         let x = e.part
         var t = e.hp + x.n + e.get().n + e.p.n + e.auto.n + e.both().1.n + e.me().hp + e.name() + e.grid[1] + e.pair.1.n
         for q in e.parts { t += q.n }
         t += e.parts.length + (e.parts.first?.n ?? 0) + e.copy().length
         if e.next == null { t += 1000 }
         if let z = e.next { t += z.hp }
         if e is Orc o { t += o.hp * 2 }
         let r = e as Orc
         return t + (r?.hp ?? 0) }
        fn all(l: readonly List<Item>) -> int { var s = 0
         for i in l { s += i.hp }
         return s + l[0].hp + l.length }
        fn arr(l: readonly int[]) -> int { var s = 0
         for i in l { s += i }
         return s + l[0] + l.length }
        fn sp(l: readonly Span<int>) -> int { var s = 0
         for i in l { s += i }
         return s + sp2(l[0..1]) }
        fn sp2(l: readonly Span<int>) -> int => l.length
        public fn run() -> int {
         let i = Item(4); i.parts.add(Part(6)); i.grid[1] = 3; i.next = Orc()
         let o: readonly Orc = Orc()
         let n: readonly Item? = o
         let l = [i, Item(3)]
         let c: readonly int[] = [10, 20, 40]
         let g: int[3] = [1, 2, 3]
         let b: List<readonly Item> = []
         b.add(i); b.add(o)
         let nm: readonly Named = i
         return show(i) + show(o) + (n?.hp ?? 0) + all(l) + arr(c) + sp(c) + sp(g) + sp([7, 8]) + b[1].hp + b.length + nm.name() }
        """));

    [Fact]
    public void GenericsAndCopies() => Assert.Equal(1178, Run("""
        class Box<T> { var item: T; constructor(i: T) { item = i }
         readonly fn get() -> T => item
         prop p: T { get => item }
         fn set(i: T) { item = i } }
        fn id<T>(x: T) -> T => x
        fn see<T>(x: readonly T) -> int => 3
        fn look<T>(b: readonly Box<T>) -> readonly T => b.get()
        class Holder { var v: V = V(1, 2); var b: Bag = Bag(Part(4), 2); var s: Shape = Shape.Dot(Part(3));
         readonly fn sum() -> int => v.sum() + b.first().n + b.a.n + (match s { case .Dot(p) => p.n; case .Flat(v) => v.x; case .None => 0 })
         readonly fn vv() -> V { var c = v; c.add(5); return c }
         readonly fn bag() -> Bag => b
         readonly fn fnv() -> fn() -> int => v.sum
         readonly fn boxed() -> int { let f = () => this.v.x + b.k; return f() } }
        fn kv(m: readonly Map<Item, V>, i: readonly Item) -> int { var t = m[i].x + (m.get(i)?.y ?? 0) + (m.containsKey(i) ? 100 : 0)
         for (k, v) in m { t += k.hp + v.x }
         return t }
        public fn run() -> int {
         let r: readonly Item = Item(4)
         let b = Box(r)
         let c: readonly Box<Item> = Box(Item(6))
         let f = r.get
         let h: readonly Holder = Holder()
         let k = Item(2)
         let m: Map<Item, V> = [k: V(3, 4)]
         let q = id(r)
         let w: V = h.v
         return b.get().hp + c.get().hp + c.p.hp + f().n + h.sum() + h.vv().x + h.bag().k + h.fnv()() + h.boxed() + kv(m, k) + q.hp + see(5) + see(r) + see(k) + look(c).hp + w.x + (r == q ? 1000 : 0) + (r == k ? 5000 : 0) }
        """));

    [Fact]
    public void ConversionsToAView() => Assert.Equal(112196, Run("""
        fn a(x: readonly Item, y: Item) -> readonly Item => x.hp > 2 ? x : y
        fn b(x: readonly Part?) -> int => x?.n ?? 7
        fn c(x: readonly (Part, int)) -> int => x.0.n + x.1
        fn d(x: readonly Part[2]) -> int { var s = 0
         for p in x { s += p.n }
         return s + x[1].n }
        fn e(x: readonly V) -> int { let v: V = x
         var w: V = v; w.x = 9
         return w.sum() + x.sum() }
        fn f(x: readonly Bag?) -> int => x?.k ?? 3
        fn g(x: readonly fn(int) -> int) -> int => x(2)
        fn h(x: readonly string, y: readonly int) -> int => x.byteLength + y
        fn i(x: List<(readonly Part, int)>) -> int { x.add((Part(5), 1))
         return x[0].0.n }
        fn overA(x: Part) -> int => 1
        fn overB(x: readonly Part) -> int => 2
        fn over2(x: readonly Item) -> int => 1
        fn over2(x: Orc) -> int => 2
        fn j(x: readonly Set<int>, y: readonly Map<string, Part>) -> int => (x.contains(3) ? 1 : 0) + y["a"].n + y.length + (y.get("b")?.n ?? 4)
        fn k(params x: readonly Span<Part>) -> int => x.length
        class Node { var kids: Node[] = []; weak var up: Node? = null; let id: int = 3; static var root: readonly Node? = null
         readonly fn deep() -> int { var s = id
          for q in kids { s += q.deep() }
          return s }
         readonly fn find(n: int) -> Node? { if id == n { return this }
          for q in kids { if let z = q.find(n) { return z } }
          return null }
         prop first: Node? { get => kids.length > 0 ? kids[0] : null } }
        fn l(x: fn(Part) -> int, y: fn() -> Part) -> int { let g: fn() -> readonly Part = y
         return x(g2(g)) }
        fn g2(x: fn() -> readonly Part) -> Part => Part(x().n)
        public fn run() -> int {
         let it = Item(5); let p = Part(3)
         let t: readonly Part = p
         let see: fn(readonly Part) -> int = x => x.n
         let n = Node(); n.kids = [Node(), Node()]; Node.root = n
         let r: readonly Node = n
         let bag: readonly Bag? = Bag(p, 1)
         let boxed: readonly Named = Item(3)
         let all = a(it, it).hp + b(t) + b(null) + c((p, 4)) + d([p, p]) + e(V(1, 2)) + f(bag) + g(x => x * 2) + h("ab", 4) + i([]) + overA(p) * 100 + overB(t) * 1000 + over2(Orc()) + over2(it) + j(Set<int>(), ["a": p]) + r.deep() + (r.find(3)?.id ?? 0) + (n.find(3)?.id ?? 0) + (r.first?.id ?? 0) + l(see, () => p) + (Node.root?.id ?? 0) + (r == n ? 10000 : 0) + (boxed is Item ? 100000 : 0)
         Node.root = null
         return all }
        """));

    [Fact]
    public void InterfacesOverridesAndLambdas() => Assert.Equal(264, Run("""
        interface Source<out T> { readonly fn next() -> T }
        interface Shape2 { readonly fn area() -> int => side() * side()
         readonly fn side() -> int
         readonly fn self() -> Shape2 => this
         prop part: Part { get } }
        struct Sq: Shape2 { var a: int; var part: Part
         readonly fn side() -> int => a }
        class Cl: Shape2 { public var a: int = 3; public prop part: Part { get; set } = Part(9)
         public readonly fn side() -> int => a }
        class One<T>: Source<T> { let v: T; constructor(v: T) { this.v = v }
         public readonly fn next() -> T => v }
        abstract class Base { abstract readonly fn give() -> Part
         virtual readonly fn view() -> readonly Part => give()
         public event changed(p: readonly Part)
         fn fire(p: Part) { changed(p) } }
        class Der: Base { let p: Part = Part(6); override readonly fn give() -> Part => p
         override readonly fn view() -> readonly Part => p
         fn shoot() { fire(p) } }
        class Res: Closeable { public readonly fn close() { } }
        struct Early { let next: readonly Later[]; let l: readonly List<Later>; let v: readonly Later }
        struct Later { let x: int; let y: V }
        fn sum(e: readonly Early) -> int => e.next[0].x + e.l[0].y.x + e.v.y.y
        fn src(s: Source<readonly Item>) -> int => s.next().hp
        fn src2(s: readonly Source<Item>) -> int => s.next().hp
        fn area<T: Shape2>(x: T) -> int => x.area() + x.part.n
        fn pick<T>(a: T, b: T, c: bool) -> T => c ? a : b
        fn first<T>(l: readonly List<T>) -> readonly T => l[0]
        fn first2<T>(l: List<T>) -> T => l[0]
        fn count<T>(s: readonly Span<T>) -> int => s.length
        class Cap { var it: Item = Item(7); var arr: Item[] = [Item(1), Item(2)]
         readonly fn run() -> int { var x = it; let f = () => { x = arr[0]; return x.hp }
          let t = (it, 4)
          let (a, b) = t
          let z = pick(it, arr[1], true)
          return f() + x.hp + a.hp + b + z.hp + 2 + t.0.hp }
         readonly fn two() -> (Item, int) { let t = (it, 4); return t }
         readonly fn may(b: bool) -> Item? => b ? it : null
         prop big: Item? { get { for i in arr { if i.hp == 2 { return i } }
          return null } } }
        public fn run() -> int {
         let s: readonly Shape2 = Sq(4, Part(2)); let c: readonly Shape2 = Cl()
         let d = Der(); var n = 0
         d.changed += p => { n += p.n }
         let rd: readonly Base = d
         rd.changed += p => { n += p.n * 10 }
         d.shoot()
         using u: readonly Res = Res()
         let e = Early([Later(1, V(2, 3))], [Later(4, V(5, 6))], Later(7, V(8, 9)))
         let one = One(Item(3))
         let cap: readonly Cap = Cap()
         let l: readonly List<Item> = [Item(8)]
         return coal(null, l[0], null) + wea(l[0]) + thr(true) + s.area() + c.area() + s.self().area() + c.part.n + s.part.n + rd.give().n + rd.view().n + n + sum(e) + src(one) + src2(one) + area(Sq(2, Part(1))) + area(Cl()) + first(l).hp + first2([l[0]]).hp + cap.run() + cap.two().0.hp + (cap.may(true)?.hp ?? 0) + (cap.big?.hp ?? 0) }
        fn coal(a: Item?, b: readonly Item, c: readonly Item?) -> int => (a ?? b).hp + (c ?? Item(2)).hp + (c ?? b).hp + (a?.part ?? b.part).n
        fn wea(a: readonly Item) -> int { weak let w = a
         return w?.hp ?? 0 }
        fn thr(b: bool) -> int { try { if b { throw Exception("x") } } catch e: Exception { let q: readonly Exception = e; return q.message.byteLength }
         return 0 }
        """));

    /// <summary>Nothing changes through a read-only view, however it is reached.</summary>
    [Theory]
    [InlineData("fn f1(e: readonly Item) { e.hp = 0 }", "TH2045")]
    [InlineData("fn f2(e: readonly Item) { e.hit(2) }", "TH2045")]
    [InlineData("fn f3(e: readonly Item) { e.part.n = 2 }", "TH2045")]
    [InlineData("fn f4(e: readonly Item) { e.p = Part(1) }", "TH2045")]
    [InlineData("fn f5(e: readonly Item) { e.p.n = 1 }", "TH2045")]
    [InlineData("fn f6(e: readonly Item) { e.parts.add(Part(1)) }", "TH2045")]
    [InlineData("fn f7(e: readonly Item) { e.parts[0] = Part(1) }", "TH2045")]
    [InlineData("fn f8(e: readonly Item) { e.parts[0].n = 1 }", "TH2045")]
    [InlineData("fn f9(e: readonly Item) { e.grid[1] = 2 }", "TH2045")]
    [InlineData("fn g1(e: readonly Item) { e.pair.0 = 2 }", "TH2045")]
    [InlineData("fn g2(e: readonly Item) { e.pair.1.n = 2 }", "TH2045")]
    [InlineData("fn g3(e: readonly Item) { let x: Item = e }", "TH2008")]
    [InlineData("fn g4(e: readonly Item) { e.get().n = 3 }", "TH2045")]
    [InlineData("fn g5(e: readonly Item) { e.me().hit(1) }", "TH2045")]
    [InlineData("fn g6(e: readonly Item) { let x: Part = e.both().1 }", "TH2008")]
    [InlineData("fn g7(e: readonly Item) { for q in e.parts { q.n = 1 } }", "TH2045")]
    [InlineData("fn g8(e: readonly Item) { for ref q in e.parts { q = Part(2) } }", "TH2045")]
    [InlineData("fn g9(e: readonly Item) { if e is Orc o { o.hp = 1 } }", "TH2045")]
    [InlineData("fn h1(e: readonly Item) { let q = e as! Orc; q.hp = 1 }", "TH2045")]
    [InlineData("fn h2(e: readonly Item) { if e is Orc { e.hit(1) } }", "TH2045")]
    [InlineData("fn h3(e: readonly Item) { let q = e.hit }", "TH2045")]
    [InlineData("fn h4(e: readonly Item) { let q = e.get; q().n = 1 }", "TH2045")]
    [InlineData("fn h5(e: readonly Item) { if let z = e.next { z.hp = 1 } }", "TH2045")]
    [InlineData("fn h6(e: readonly int[]) { e[0] = 1 }", "TH2045")]
    [InlineData("fn h7(e: readonly int[]) { let s: Span<int> = e }", "TH2008")]
    [InlineData("fn h8(e: readonly Bag) { e.grow() }", "TH2045")]
    [InlineData("fn h9(e: readonly Bag) { e.a.n = 1 }", "TH2045")]
    [InlineData("fn i1(e: readonly Bag) { var c = e; c.k = 1 }", "TH2045")]
    [InlineData("fn i2(e: readonly Bag) { var c: Bag = e }", "TH2008")]
    [InlineData("fn i3(e: readonly Map<int, Part>) { e[1] = Part(1); e.remove(1) }", "TH2045 TH2045")]
    [InlineData("fn i4(e: readonly Map<int, Part>) { e[1].n = 2; for (k, v) in e { v.n = 1 } }", "TH2045 TH2045")]
    [InlineData("fn i5(s: readonly Shape) { match s { case .Dot(p) => { p.n = 1 }\n case _ => { } } }", "TH2045")]
    [InlineData("fn i6(e: readonly Item) { e.hp += 1; e.part ??= Part(1); e.hp++ }", "TH2045 TH2045 TH2045")]
    [InlineData("fn i7(e: readonly Named) { e.rename(2) }", "TH2045")]
    [InlineData("fn i8(e: readonly Item) { let f = () => e; f().hp = 1 }", "TH2045")]
    [InlineData("fn take(ref e: int) { }\nfn i9(e: readonly Item) { take(ref e.hp) }", "TH2045")]
    public void AViewCannotChange(string source, string codes) =>
        Assert.Equal(codes, string.Join(' ', CompiledScript.Compile(Types + source).Diagnostics.Where(d => d.Severity == Thrud.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code)));

    /// <summary>A read-only view never converts to its type, and what a <c>readonly fn</c> reaches only does as its result.</summary>
    [Theory]
    [InlineData("fn c3<T: readonly Named>(x: T) { x.rename(1) }", "TH2045")]
    [InlineData("fn c1<T: Item>(x: T) { }\nfn t1(e: readonly Item) { c1(e) }", "TH2152")]
    [InlineData("fn c2<T: Named>(x: T) { }\nfn t2(e: readonly Item) { c2(e) }", "TH2152")]
    [InlineData("fn c4<T>(x: T) -> T => x\nfn t4(e: readonly Item) { c4(e).hp = 1 }", "TH2045")]
    [InlineData("class Res: Closeable { public fn close() { } }\nfn t5(e: readonly Res) { using x = e }", "TH2045")]
    [InlineData("fn t6(e: readonly List<Item>) { let l: List<Item> = e }", "TH2008")]
    [InlineData("fn t7(e: List<Item>) { let l: List<readonly Item> = e }", "TH2008")]
    [InlineData("fn t8(e: readonly Item) { let l: Item[] = [e] }", "TH2008")]
    [InlineData("fn t9(e: readonly Orc) { let l: Item = e }", "TH2008")]
    [InlineData("fn u1(e: readonly Item?) { let l: Item? = e }", "TH2008")]
    [InlineData("fn u2(e: readonly Item?) { let l = e!; l.hp = 1 }", "TH2045")]
    [InlineData("fn u3(e: readonly Item?) { let l = e ?? Item(2); l.hp = 1 }", "TH2045")]
    [InlineData("fn u4(e: readonly Item, f: bool) { let l = f ? e : Item(2); l.hp = 1 }", "TH2045")]
    [InlineData("fn u5(e: readonly Item, f: fn(Item) -> int) { f(e) }", "TH2008")]
    [InlineData("fn u6(f: fn() -> readonly Item) { let g: fn() -> Item = f }", "TH2008")]
    [InlineData("fn u7(f: fn(Item)) { let g: fn(readonly Item) = f }", "TH2008")]
    [InlineData("fn u8(e: readonly Item) { let (a, b) = (e, 2); a.hp = 1 }", "TH2045")]
    [InlineData("fn u9(e: readonly Item) { var x = e; let f = () => { x.hp = 1 } }", "TH2045")]
    [InlineData("struct S: Named { var p: Part; public readonly fn name() -> int => 1\n public fn rename(n: int) { p.n = n } }\nfn v2(e: readonly S) { let n: Named = e }", "TH2008")]
    [InlineData("struct S: Named { var p: Part; public readonly fn name() -> int => 1\n public fn rename(n: int) { p.n = n } }\nfn v3(e: readonly S) { let n: readonly Named = e; if n is S s { s.p.n = 1 } }", "TH2045")]
    [InlineData("struct S: Named { var p: Part; public readonly fn name() -> int => 1\n public fn rename(n: int) { p.n = n } }\nfn v4(e: readonly S) { let n: readonly Named = e; let s = n as! S; s.p.n = 1; (n as S)!.p.n = 2 }", "TH2045 TH2045")]
    [InlineData("class C { var it: Item = Item(1); var arr: Part[] = []\n readonly fn a() { set(it) } }\nfn set(i: Item) { }\nfn other(c: C) { }", "TH2008")]
    [InlineData("class C { var it: Item = Item(1); var arr: Part[] = []\n readonly fn b(o: C) { o.it = it } }\nfn set(i: Item) { }\nfn other(c: C) { }", "TH2008")]
    [InlineData("class C { var it: Item = Item(1); var arr: Part[] = []\n readonly fn c(o: List<Item>) { o.add(it) } }\nfn set(i: Item) { }\nfn other(c: C) { }", "TH2008")]
    [InlineData("class C { var it: Item = Item(1); var arr: Part[] = []\n readonly fn d() { let s: Span<Part> = arr } }\nfn set(i: Item) { }\nfn other(c: C) { }", "TH2008")]
    [InlineData("class C { var it: Item = Item(1); var arr: Part[] = []\n readonly fn e() { for ref q in arr { } } }\nfn set(i: Item) { }\nfn other(c: C) { }", "TH2045")]
    [InlineData("class C { var it: Item = Item(1); var arr: Part[] = []\n readonly fn f() { set(this.it); other(this) } }\nfn set(i: Item) { }\nfn other(c: C) { }", "TH2008 TH2008")]
    [InlineData("class C { var it: Item = Item(1); var arr: Part[] = []\n readonly fn g() { var x = it; x = Item(2); x.hp = 1 } }\nfn set(i: Item) { }\nfn other(c: C) { }", "TH2045")]
    [InlineData("class C { var it: Item = Item(1); var arr: Part[] = []\n readonly fn h() -> Item { let x = [it]; return x[0] } }\nfn set(i: Item) { }\nfn other(c: C) { }", "TH2008")]
    public void AViewStaysReadOnly(string source, string codes) =>
        Assert.Equal(codes, string.Join(' ', CompiledScript.Compile(Types + source).Diagnostics.Where(d => d.Severity == Thrud.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code)));

    /// <summary><c>this</c> in a <c>readonly fn</c> and in getters.</summary>
    [Theory]
    [InlineData("class Box { var item: Part = Part(1); var items: List<Part> = []; var opt: Part? = null; var m: Map<string, Part> = [:]\n readonly fn a() { item.n = 2 } }", "TH2045")]
    [InlineData("class Box { var item: Part = Part(1); var items: List<Part> = []; var opt: Part? = null; var m: Map<string, Part> = [:]\n readonly fn d() -> Part[] { let l = items.toArray(); return l } }", "TH2008")]
    [InlineData("class Box { var item: Part = Part(1); var items: List<Part> = []; var opt: Part? = null; var m: Map<string, Part> = [:]\n readonly fn e(o: readonly Part) -> Part => o }", "TH2008")]
    [InlineData("class Box { var item: Part = Part(1); var items: List<Part> = []; var opt: Part? = null; var m: Map<string, Part> = [:]\n readonly fn g() { let f = () => item; f().n = 1 } }", "TH2045")]
    [InlineData("class Box { var item: Part = Part(1); var items: List<Part> = []; var opt: Part? = null; var m: Map<string, Part> = [:]\n readonly fn h() -> fn() -> Part => () => item }", "TH2008")]
    [InlineData("class Box { var item: Part = Part(1); var items: List<Part> = []; var opt: Part? = null; var m: Map<string, Part> = [:]\n readonly fn i() { items.add(Part(1)) } }", "TH2045")]
    [InlineData("class Box { var item: Part = Part(1); var items: List<Part> = []; var opt: Part? = null; var m: Map<string, Part> = [:]\n prop q: int { get { item = Part(2); return 1 } } }", "TH2045")]
    public void ThisIsReadOnly(string source, string codes) =>
        Assert.Equal(codes, string.Join(' ', CompiledScript.Compile(Types + source).Diagnostics.Where(d => d.Severity == Thrud.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code)));

    [Theory]
    [InlineData(" readonly fn r1() { let f = () => { this.hp = 1 } }", "", "TH2045")]
    [InlineData(" readonly fn r2() { let f = () => { hit() } }", "", "TH2045")]
    [InlineData(" readonly fn r5() { hurt(part) }", "", "TH2008")]
    [InlineData(" readonly fn r7() { defer { hp = 1 } }", "", "TH2045")]
    [InlineData(" readonly fn r9() -> fn() { return hit }", "", "TH2045")]
    [InlineData(" readonly fn r4() { hurt += (p: Part) => { } }", "", "")]
    [InlineData("", "fn f(e: readonly K) { e.hurt += (p: Part) => { } }", "")]
    [InlineData("", "fn f(e: readonly K) { let s: Span<int> = e.nums[0..1] }", "TH2008")]
    [InlineData("", "fn f(e: readonly K) { e.nums[0..1][0] = 2 }", "TH2045")]
    [InlineData("", "fn f(e: readonly K) { e[0].n = 1 }", "TH2045")]
    [InlineData("", "fn f(e: readonly K) { e[0] = Part(1) }", "TH2045")]
    [InlineData("", "fn f(e: readonly K) { e.map[\"a\"].add(Part(1)) }", "TH2045")]
    [InlineData("", "fn f(e: readonly K) { if let l = e.map.get(\"a\") { l.clear() } }", "TH2045")]
    [InlineData("", "fn f(e: readonly K) { e.set.add(1) }", "TH2045")]
    [InlineData("", "fn f(e: readonly K) { (e.hp, e.nums[0]) = (1, 2) }", "TH2045 TH2045")]
    [InlineData("", "fn f(e: readonly K) { let l = [e.part: 1]; for (k, v) in l { k.n = 1 } }", "TH2045")]
    [InlineData("", "fn f(e: readonly K) { let f: fn(int) = (x: int) => { e.hp = x } }", "TH2045")]
    public void WhatAnObjectHoldsStaysReadOnly(string member, string function, string codes) =>
        Assert.Equal(codes, string.Join(' ', CompiledScript.Compile(Types + $$"""
            class K { public var hp: int = 5; public var part: Part = Part(1); public var arr: Part[] = []; public var nums: int[] = [1, 2]; public var set: Set<int> = []; public var map: Map<string, List<Part>> = [:]
             public event hurt(p: Part)
             public prop this[i: int]: Part { get => arr[i]; set { arr[i] = value } }
             public fn hit() { hp -= 1 }
            {{member}} }
            {{function}}
            """).Diagnostics.Where(d => d.Severity == Thrud.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code)));

    [Fact]
    public void WhatThisReachesCanBeReturned() => Assert.Equal(28, Run("""
        class Box { var item: Part = Part(1); var items: List<Part> = []; var opt: Part? = null; var m: Map<string, Part> = [:]
         readonly fn b() -> Part { let x = item; return x }
         readonly fn c(o: Part) -> Part => o.n > 0 ? item : o
         readonly fn f() -> Part? => opt
         readonly fn j() -> (Part, Part)[] => []
         readonly fn k() -> Part => m["a"]
         readonly fn l() -> Part { if let p = opt { return p }; return item }
         readonly fn n() -> Part => opt ?? item
         prop r: Part { get => items[0] }
         fn free() -> Part { item.n = 5
          return item } }
        public fn run() -> int {
         let b = Box(); let p = Part(3)
         b.items.add(Part(4)); b.m["a"] = Part(6)
         b.b().n = 2; b.r.n += 1
         return b.b().n + b.c(p).n + (b.f()?.n ?? 7) + b.j().length + b.k().n + b.l().n + b.n().n + b.r.n - 1 + b.free().n - 2 }
        """));

    /// <summary>A view is only a type: the code is that of the same program without it.</summary>
    [Fact]
    public void AViewAddsNoInstructions()
    {
        const string Source = """
            class Gem { var power = 1
             var next: Gem? = null
             readonly fn total() -> int => power + (next?.power ?? 0) }
            class Sack { var items: List<Gem> = []
             var costs: int[] = [1, 2]
             var byName: Map<string, Gem> = [:]
             var held = Gem()
             prop best: Gem => held
             prop size: int => items.length
             readonly fn first() -> Gem? => items.first
             readonly fn weight() -> int { var sum = costs[0]
              for i in items { sum += i.total() }
              return sum }
             readonly fn find(name: string) -> Gem { if let found = byName.get(name) { return found }
              return held }
             fn add(item: Gem) { items.add(item) } }
            fn show(b: readonly Sack, extra: readonly Gem?) -> int { let best = b.best
             var sum = best.power + b.size + b.weight()
             if let e = extra { sum += e.total() }
             for c in b.costs { sum += c }
             return sum + (b.first() ?? best).power + b.find("a").total() }
            fn all(bags: readonly List<Sack>, costs: readonly Span<int>) -> int { var sum = costs.length
             for b in bags { sum += show(b, b.held) }
             return sum }
            public fn run() -> int { let bag = Sack(); bag.add(Gem())
             let seen: readonly Sack = bag
             return all([bag], bag.costs) + show(seen, null) }
            """;
        Assert.Equal(CompiledScript.Disassemble(Types + Source.Replace("readonly ", "         ")), CompiledScript.Disassemble(Types + Source));
    }
}
