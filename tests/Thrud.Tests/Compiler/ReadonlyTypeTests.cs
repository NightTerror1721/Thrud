using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>readonly class</c>, <c>readonly struct</c> and <c>readonly enum</c>, and the variance of what can only be read.</summary>
public sealed class ReadonlyTypeTests
{
    private const string Types = """
        class Creature { public var id: int = 1; constructor(id: int) { this.id = id }
         public readonly fn show() -> int => id
         public fn hit() { id -= 1 } }
        class Orc: Creature { constructor(id: int) : super(id) {} }
        class Goblin: Creature { constructor() : super(9) {} }
        interface Named { readonly fn name() -> int }
        interface Source<out T> { readonly fn next() -> T }
        class Box<out T> { public var item: T; public var many: List<T> = []; constructor(i: T) { item = i }
         public readonly fn get() -> T => item
         public readonly fn all() -> List<T> => many
         public fn put(x: T) { item = x } }
        class OrcBox: Box<Orc> { constructor(o: Orc): super(o) { } }
        struct Pack<out T> { var item: T; var n: int
         readonly fn get() -> T => item
         fn put(x: T) { item = x } }
        enum Maybe<out T> { Some(v: T), None }
        readonly class Slot<out T>: Named { public let item: T; public let list: List<T>; public prop auto: int { get } = 3
         constructor(i: T, l: List<T>) { item = i; list = l }
         public fn get() -> readonly T => item
         public fn size() -> int => list.length
         public fn name() -> int => 5 + size() }
        readonly enum Option<out T> { Some(v: T), None
         fn has() -> bool => match this { case .Some(_) => true; case .None => false } }
        readonly struct V3 { let x: int; let y: int; fn sum() -> int => x + y }
        struct W { var x: int; var y: int }
        readonly struct HasW { let w: W; let o: Orc }

        """;

    private static int Run(string source, bool hashesAddresses = false)
    {
        using var script = new CompiledScript(Types + source, hashesAddresses: hashesAddresses);
        int before = script.Instance.LiveBlocks;
        int result = (int)script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return result;
    }

    [Fact]
    public void WhatIsOnlyReadConverts() => Assert.Equal(8606, Run("""
        fn a(b: readonly Box<Creature>) -> int => b.item.id + b.get().show() + b.all().length + b.many.length
        fn l(b: readonly List<Creature>) -> int { var s = 0
         for c in b { s += c.id }
         return s + b[0].id + b.length + (b.first?.id ?? 0) }
        fn r(b: readonly Creature[]) -> int { var s = 0
         for c in b { s += c.id }
         return s + sp(b) }
        fn sp(b: readonly Span<Creature>) -> int => b[0].id + b.length
        fn m(b: readonly Map<int, Creature>) -> int { var s = b[1].id
         for (k, v) in b { s += k + v.id }
         return s + (b.get(1)?.id ?? 0) }
        fn p(b: readonly Pack<Creature>) -> int => b.get().id + b.item.id + b.n
        fn e(b: readonly Maybe<Creature>) -> int => match b { case .Some(v) => v.id; case .None => 100 }
        fn s(b: Slot<Creature>) -> int => b.get().id + b.item.id + b.size() + b.list[0].id + b.auto + b.name()
        fn o(b: Option<Creature>) -> int => match b { case .Some(v) => v.id; case .None => 100 }
        fn n(b: readonly Box<Creature?>) -> int => b.item?.id ?? 50
        fn nn(b: readonly List<Creature>?) -> int => b?.length ?? 70
        public fn run() -> int {
         let orc = Orc(4)
         let b = Box(orc); b.many.add(orc)
         let list: List<Orc> = [orc, Orc(2)]
         let arr: Orc[] = [Orc(3), orc]
         let map: Map<int, Orc> = [1: orc]
         let pk = Pack(orc, 2)
         let fx: Orc[2] = [orc, orc]
         let sl = Slot(orc, list)
         let op = Option<Orc>.Some(orc)
         let h = HasW(W(1, 2), orc)
         var w = h.w
         w.x = 10
         let ll: readonly List<List<Creature>> = [[orc], [Orc(1)]]
         let ob: readonly Box<Creature> = OrcBox(orc)
         let t1 = a(b); let t2 = a(ob); let t3 = l(list); let t4 = r(arr); let t5 = m(map)
         let t6 = p(pk); let t7 = e(Maybe<Orc>.Some(orc)); let t8 = s(sl); let t9 = o(op) + o(Option<Orc>.None)
         let u1 = sp(list) + sp(fx) + sp(arr); let u2 = n(b) + nn(list) + nn(null); let u3 = w.x + h.w.y + ll[0].length
         let nm: Named = sl
         let u4 = nm.name() + (op.has() ? 1 : 0) + V3(1, 2).sum()
         print1(t1, t2); print1(t3, t4); print1(t5, t6); print1(t7, t8); print1(t9, u1); print1(u2, u3)
         return t1 + t2 * 3 + t3 * 7 + t4 * 11 + t5 * 13 + t6 * 17 + t7 * 19 + t8 * 23 + t9 * 29 + u1 * 31 + u2 * 37 + u3 * 41 + u4 * 43 }
        fn print1(a: int, b: int) { }
        """));

    [Fact]
    public void TestsFollowTheConversions() => Assert.Equal(112107084, Run("""
        class Any { }
        class B2<out T>: Any { public let v: T; constructor(v: T) { this.v = v } }
        class B3: B2<Orc> { constructor(): super(Orc(6)) { } }
        interface Show { readonly fn show() -> int }
        struct P2<out T>: Show { let v: T; readonly fn show() -> int => 1 }
        readonly class R1 { public let c: Creature; constructor(c: Creature) { this.c = c } }
        readonly class R2<out T>: R1 { public let v: T; constructor(v: T): super(Creature(1)) { this.v = v } }
        fn t(a: readonly Any) -> int { var s = 0
         if a is B2<Creature> { s += 1 }
         if a is B2<Orc> { s += 2 }
         if a is B2<Goblin> { s += 4 }
         if a is B3 { s += 8 }
         let c = a as B2<Creature>
         if c != null { s += c.v.id * 16 }
         return s }
        fn t2(a: Any) -> int { var s = 0
         if a is B2<Creature> { s += 1 }
         if a is B2<Orc> { s += 2 }
         if a is B2<Goblin> { s += 4 }
         return s }
        fn q(a: readonly Show) -> int { var s = 0
         if a is P2<Creature> p { s += p.v.id }
         if a is P2<Goblin> { s += 100 }
         return s }
        fn q2(a: Show) -> int => a is P2<Creature> ? 1 : 0
        fn r(a: R1) -> int { var s = 0
         if a is R2<Creature> x { s += x.v.id + x.c.id }
         if a is R2<Goblin> { s += 100 }
         return s }
        fn z(a: readonly B2<Creature>) -> int => a is B2<Orc> ? 1 : 0
        public fn run() -> int {
         let sh: Show = P2(Orc(3)) as! Show
         return t(B2(Orc(5))) + t(B3()) * 1000 + t2(B2(Orc(5))) * 1000000 + q(sh) * 10000000 + q2(sh) + r(R2(Orc(7))) * 100000000 / 10 + z(B2(Orc(1))) + z(B2(Goblin())) * 5 }
        """));

    [Fact]
    public void SetsOfObjects() => Assert.Equal(5, Run("""
        fn sum(b: readonly Set<Creature>) -> int { var s = b.length
         for c in b { s += c.id }
         return s }
        public fn run() -> int { let s: Set<Orc> = [Orc(1), Orc(2)]; return sum(s) }
        """, hashesAddresses: true));

    [Fact]
    public void ReadonlyTypesInPrograms() => Assert.Equal(6148105, Run("""
        fn first<T>(l: readonly List<T>, x: T) -> readonly T => l.length > 0 ? l[0] : x
        fn pick(f: bool, a: readonly List<Orc>, b: readonly List<Creature>) -> readonly List<Creature> => f ? a : b
        fn look<T: Creature>(b: readonly Box<T>) -> int => sum2(b) + b.item.show()
        fn sum2(b: readonly Box<Creature>) -> int => b.get().id
        fn conv<T: Creature>(b: List<T>) -> readonly List<Creature> => b
        class Hold { public var b: Box<Orc> = Box(Orc(3)); public var l: List<Orc> = [Orc(8)]
         readonly fn w() -> readonly Box<Creature> => b
         readonly fn w2() -> int { let x: readonly List<Creature> = l; return x[0].id + sum2(b) } }
        readonly class Ev { public event e(n: int)
         fn fire(n: int) { e(n) } }
        readonly class Node<T> { public let v: T; public let next: Node<T>?; constructor(v: T, n: Node<T>?) { this.v = v; next = n }
         fn len() -> int => 1 + (next?.len() ?? 0)
         fn push(x: T) -> Node<T> => Node(x, this)
         fn f() -> fn() -> int => () => len() }
        abstract readonly class Sh { abstract fn area() -> int
         public virtual fn k() -> int => 1 }
        readonly class Sq: Sh { let s: int; constructor(s: int) { this.s = s }
         override fn area() -> int => s * s }
        readonly class Cell { public weak let c: Creature? ; public prop z: int => 4; constructor(c: Creature) { this.c = c } }
        var g: readonly List<Creature> = [Orc(1)]
        fn put2(x: readonly Creature) -> Option<Creature> => .Some(x)
        readonly struct Tw { let a: (int, Orc); let g: int[2]; let f: fn(int) -> int; let n: Orc? }
        public fn run() -> int {
         let os: List<Orc> = [Orc(4)]
         let a = first(os, Creature(2)).id + first(List<Creature>(), Creature(2)).id
         let b = pick(true, os, [Creature(1)])[0].id
         let c = look(Box(Orc(5)))
         g = os
         let d = g[0].id + conv(os).length + 2
         let h = Hold()
         let e = h.w().item.id + h.w2()
         var hit = 0
         let ev = Ev(); ev.e += (n: int) => { hit += n }
         ev.fire(6)
         let nd = Node(1, null).push(2).push(3)
         let s: Sh = Sq(5)
         let cr = Creature(12)
         let ce = Cell(cr)
         let o = put2(cr)
         let tw = Tw((1, Orc(2)), [3, 4], (x: int) => x + 1, null)
         let tv = tw.a.1.id + tw.g[1] + tw.f(1) + (tw.n?.id ?? 5)
         return a + b * 10 + c * 100 + d * 1000 + e * 10000 + hit * 1000000 + nd.f()() + s.area() + s.k() + (ce.c?.id ?? 0) + ce.z + (o.has() ? 1 : 0) + tv }
        """));

    /// <summary>A method that is not virtual is that of the view; a virtual one is that of the object.</summary>
    [Fact]
    public void WhatAMethodOfAViewMakes() => Assert.Equal(110, Run("""
        class Bx<out T> { var item: T?; constructor(i: T?) { item = i }
         readonly fn copy() -> Bx<T> => Bx<T>(null)
         virtual readonly fn copy2() -> Bx<T> => Bx<T>(null) }
        public fn run() -> int { let b: readonly Bx<Creature> = Bx(Orc(1))
         let ll: List<List<Orc>> = [[Orc(1)]]
         let lc: readonly List<List<Creature>> = ll
         return (b.copy() is Bx<Orc> ? 1 : 0) + (b.copy2() is Bx<Orc> ? 10 : 0) + lc[0].length * 100 }
        """));

    [Theory]
    [InlineData("fn a1(b: Box<Orc>) { let c: Box<Creature> = b }", "TH2008")]
    [InlineData("fn a2(b: List<Orc>) { let c: List<Creature> = b }", "TH2008")]
    [InlineData("fn a3(b: readonly List<Creature>) { let c: readonly List<Orc> = b }", "TH2008")]
    [InlineData("fn a4(b: Pack<Orc>) { let c: Pack<Creature> = b }", "TH2008")]
    [InlineData("fn a5(b: Maybe<Orc>) { let c: Maybe<Creature> = b }", "TH2008")]
    [InlineData("fn a6(b: Slot<Orc>) { b.item.hit() }", "TH2045")]
    [InlineData("fn a7(b: Option<Orc>) { match b { case .Some(v) => { v.hit() }\n case _ => { } } }", "TH2045")]
    [InlineData("fn a8(b: Slot<Orc>) { b.get().id = 1; b.list.add(Orc(1)) }", "TH2045 TH2045")]
    [InlineData("fn a9(b: HasW) { b.o.id = 1 }", "TH2045")]
    [InlineData("readonly class X1 { var a: int = 1 }", "TH2035")]
    [InlineData("readonly class X2 { public let c: Creature; constructor(c: Creature) { this.c = c }\n fn g() -> Creature => c }", "TH2008")]
    [InlineData("readonly class X3: Creature { constructor(): super(1) { } }", "TH2084 TH2094")]
    [InlineData("readonly class X2 { public let c: Creature; constructor(c: Creature) { this.c = c } }\nclass X4: X2 { constructor(): super(Orc(1)) { } }", "TH2084 TH2094")]
    [InlineData("readonly class X5<out T> { public let l: List<T>; constructor(l: List<T>) { this.l = l }\n fn g() -> List<T> => [] }", "TH2165")]
    [InlineData("class X6<out T> { public let b: Box<Box<T>>; constructor(b: Box<Box<T>>) { this.b = b } }", "TH2165")]
    [InlineData("class X7<out T>: Source<List<T>> { readonly fn next() -> List<T> => [] }", "TH2165")]
    [InlineData("class X8<out T> { public readonly fn each(f: fn(List<T>)) { } }", "TH2165")]
    [InlineData("readonly interface X9 { }", "TH2035")]
    [InlineData("readonly class Y1 { public prop p: int { get; set } = 1 }", "TH2035")]
    [InlineData("readonly class Y2 { public prop p: Creature { get } = Orc(1)\n fn f() { p.hit() } }", "TH2045")]
    [InlineData("fn b1(b: readonly Map<Orc, int>) { let c: readonly Map<Creature, int> = b }", "TH2008")]
    [InlineData("fn b2(b: readonly List<int>) { let c: readonly List<i64> = b }", "TH2008")]
    [InlineData("fn b3(b: readonly List<Orc>?) { let c: readonly List<Creature> = b }", "TH2008")]
    [InlineData("fn b4(b: Slot<Creature>) { let c: Slot<Orc> = b }", "TH2008")]
    [InlineData("fn b5(b: Orc[]) { let c: Span<Creature> = b }", "TH2008")]
    [InlineData("fn b6(o: readonly Orc) { let s = Option<Orc>.Some(o); let h = HasW(W(1, 2), o) }", "")]
    [InlineData("fn b7(o: Option<readonly Orc>) { let s: Option<Orc> = o }", "TH2008")]
    [InlineData("readonly class Y3 { public var x: int = 1\n static var n: int = 0\n fn f() { n = 2 } }", "TH2035")]
    [InlineData("class Y4<out T> { public prop it: T { get; set }; constructor(i: T) { it = i } }", "")]
    [InlineData("class Hold { public var b: Box<Orc> = Box(Orc(3)); public var l: List<Orc> = [Orc(8)]\n readonly fn w() -> Box<Creature> => b\n readonly fn w1() -> List<Creature> => l\n readonly fn w2() -> Box<Creature> { let x: readonly Box<Creature> = b; return x } }", "TH2008 TH2008 TH2008")]
    [InlineData("readonly class Y2 { public prop p: int { get => field; set { field = value } } = 1 }", "TH2035")]
    [InlineData("readonly struct Y3 { prop p: int { get; set } = 1 }", "TH2035")]
    [InlineData("readonly class Y4 { public prop p: int { get; private set } = 1 }", "TH2035")]
    [InlineData("fn c(b: readonly Box<Creature>) { let x = b as! Box<Goblin>; x.put(Goblin()); let y: Box<Creature> = x }", "TH2045 TH2008")]
    [InlineData("fn c(b: readonly Box<Creature>) { }\nfn d(b: Box<Orc>) { let f: fn() -> Creature = b.get; let g: fn(readonly Box<Orc>) = c; let h: fn(Box<Orc>) = c }", "")]
    [InlineData("interface Sh2<out T> { fn a() -> readonly List<T>\n fn b() -> List<T> }", "TH2165")]
    [InlineData("readonly class Y5: Source<Creature> { let c: Creature; constructor(c: Creature) { this.c = c }\n fn next() -> readonly Creature => c }", "TH2092")]
    [InlineData("readonly class Y6: Source<readonly Creature> { let c: Creature; constructor(c: Creature) { this.c = c }\n fn next() -> readonly Creature => c }", "")]
    [InlineData("fn z(a: readonly Orc[], f: bool) { var x: readonly Creature[] = a; x[0] = Orc(1); x[0].hit() }", "TH2045 TH2045")]
    public void OnlyWhatIsReadConverts(string source, string codes) =>
        Assert.Equal(codes, string.Join(' ', CompiledScript.Compile(Types + source).Diagnostics.Where(d => d.Severity == Thrud.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code)));
}
