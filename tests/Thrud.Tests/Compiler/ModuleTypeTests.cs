using Thrud.Compiler;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Types of other modules. Each program runs with the module that declares them compiled before, and again in a cycle
/// with the one that uses them.
/// </summary>
public sealed class ModuleTypeTests
{
    [Theory]
    // Structs.
    [InlineData("struct P { var x: int; var y: int = 5 }", "{ var p = other.P(3); p.x += 1; return p.x * 10 + p.y }", 45)]
    [InlineData("struct P { var x: int; readonly fn twice() -> int => x * 2; fn grow(n: int) { x += n } }", "{ var p: other.P = other.P(3); p.grow(2); return p.twice() }", 10)]
    [InlineData("struct P { let x: int; constructor(a: int) { x = a * 2 }; static fn of(a: int) -> P => P(a); static var made: int = 7 }", "{ let p = other.P.of(4); other.P.made += 1; return p.x + other.P(1).x + other.P.made }", 18, false)]
    [InlineData("struct P { let name: string; let n: int = start() }\nfn start() -> int { calls += 1; return calls }\nvar calls = 0", "{ let p = other.P(\"a\" + \"b\"); let q = p; return q.name.byteLength * 10 + (q.n > 0 ? 1 : 0) }", 21)]
    [InlineData("struct P { let f: fn(int) -> int = x => x + secret() }\nprivate fn secret() -> int => 40", "{ let p = other.P(); let f = p.f; return f(2) }", 42)]
    [InlineData("struct V { var x: float; var y: float; operator +(a: V, b: V) -> V => V(a.x + b.x, a.y + b.y); implicit operator V(x: float) => V(x, x) }", "{ var v = other.V(1.0, 2.0) + other.V(3.0, 4.0); v += 1.0; return int(v.x * 10.0 + v.y) }", 57)]
    [InlineData("struct In { var a: int; var b: string }\nstruct Out { var i: In; var t: (int, In) }\nfn make() -> Out => Out(In(1, \"x\" + \"y\"), (2, In(3, \"z\" + \"w\")))", "{ var o = other.make(); o.t.1.a += o.i.a; let t = o.t; return t.1.a * 10 + t.1.b.byteLength + o.i.b.byteLength }", 44)]
    [InlineData("struct P { var x: int }\nvar all: P[2]\nvar one: P = P(1)", "{ other.all[1].x = 4; other.one = other.all[1]; other.one.x += 1; return other.all[1].x * 10 + other.one.x }", 45)]
    [InlineData("struct P { var x: int; prop half: int { get => x / 2; set { x = value * 2 } }; prop kept: int { get; private set } = 3 }", "{ var p = other.P(8); p.half += 1; return p.half * 10 + p.kept }", 53)]
    [InlineData("readonly struct Id { let n: int }\nfn next(i: Id) -> Id => Id(i.n + 1)", "{ let i = other.next(other.Id(4)); return i.n }", 5)]
    [InlineData("struct P { private var x: int = 2; private let s: string = \"a\" + \"b\"; readonly fn sum() -> int => x + s.byteLength }", "{ let p = other.P(); let q = p; return q.sum() }", 4)]
    // Classes.
    [InlineData("class S { var x: int; constructor(a: int) { x = a }; fn hit(n: int) -> int { x -= n; return x } }", "{ let s = other.S(9); s.hit(2); s.x += 1; return s.x }", 8)]
    [InlineData("class S { var x: int = 4; var name: string = \"a\" + \"b\" }", "{ let s = other.S(); return s.x + s.name.byteLength }", 6)]
    [InlineData("class S { }\nfn same(a: S, b: S) -> bool => a === b", "{ let s = other.S(); return (other.same(s, s) ? 1 : 0) + (other.same(s, other.S()) ? 10 : 0) }", 1)]
    [InlineData("class Node { var next: Node? = null; weak var back: Node? = null; var n: int = 1 }", "{ let a = other.Node(); let b = other.Node(); a.next = b; b.back = a; return b.back?.n ?? 7 }", 1)]
    [InlineData("class S { static var count: int = 0; static let tag: string = \"t\" + \"g\"; static constructor { count = 5 }; constructor() { count += 1 } }", "{ let n = other.S.count; let s = other.S(); return other.S.count - n + other.S.tag.byteLength }", 3)]
    [InlineData("class S { prop level: int { get; set } = 3; static prop limit: int { get; set } = 9; prop this[i: int]: int => i * level }", "{ let s = other.S(); s.level = 4; other.S.limit = 10; return s[5] + s.level + other.S.limit }", 34)]
    [InlineData("class S { event hit(n: int); fn raise(n: int) { hit(n) }; static event any(n: int); static fn raiseAny(n: int) { any(n) } }", "{ var got = 0; let s = other.S(); let f = (n: int) => { got += n }; s.hit += f; s.raise(3); s.hit -= f; s.raise(4); other.S.any += f; other.S.raiseAny(10); other.S.any -= f; return got }", 13)]
    [InlineData("readonly class S { let n: int; constructor(a: int) { n = a } }", "{ let s = other.S(4); let v: readonly other.S = s; return v.n }", 4)]
    [InlineData("class S { var n: int = 1; fn add(k: int) -> int { n += k; return n } }", "{ let s = other.S(); let f = s.add; f(2); return f(3) }", 6)]
    // Enums.
    [InlineData("enum Color { Red, Green = 5, Blue }\nconst Best = Color.Blue", "{ let c = other.Best; return (c == other.Color.Blue ? 100 : 0) + int(other.Color.Green) + match c { case other.Color.Red => 1; case .Green => 2; case .Blue => 3 } }", 108)]
    [InlineData("enum Shape { Dot, Circle(r: int), Rect(w: int, h: int), Named(name: string) }\nfn of(n: int) -> Shape => n == 0 ? Shape.Dot : n == 1 ? Shape.Circle(4) : Shape.Named(\"a\" + \"b\")", "{ var t = 0; for i in 0..3 { t = t * 10 + match other.of(i) { case .Dot => 1; case .Circle(r) => r; case .Rect(w, h) => w * h; case .Named(s) => s.byteLength } }; let made = other.Shape.Rect(w: 2, h: 3); return t + (made is other.Shape.Rect ? 1000 : 0) + (made is other.Shape.Rect(w: 2, h: 3) ? 1000 : 0) }", 2142)]
    [InlineData("[Flags] enum Side { Left, Right }", "{ let s = other.Side.Left | other.Side.Right; return int(s) }", 3)]
    [InlineData("enum Level: u8 { Low, High; readonly fn next() -> Level => this == Level.Low ? Level.High : Level.Low; static fn top() -> Level => Level.High }", "{ return (other.Level.Low.next() == other.Level.top() ? 1 : 0) }", 1)]
    // Inheritance.
    [InlineData("abstract class Unit { var hp: int = 10; abstract fn power() -> int; virtual fn name() -> string => \"unit\"; fn total() -> int => power() + name().byteLength }", "{ let k: other.Unit = Knight(); return k.total() + k.hp }\nclass Knight: other.Unit { override fn power() -> int => 5; override fn name() -> string => super.name() + \"!\" }", 20)]
    [InlineData("class A { let n: int; constructor(a: int) { n = a }; virtual fn f() -> int => n }\nclass B: A { constructor(a: int): super(a + 1) { }; override fn f() -> int => super.f() * 2 }", "{ let c: other.A = C(3); return c.f() + other.B(1).f() }\nclass C: other.B { let m: int = 5; constructor(a: int): super(a) { }; override fn f() -> int => super.f() + m }", 17)]
    [InlineData("class A { constructor() { start() }; virtual fn start() { } }", "{ let b = B(); return b.n }\nclass B: other.A { var n: int = 4; override fn start() { n *= 3 } }", 12)]
    [InlineData("class A { protected var n: int = 2; protected fn up() { n += 1 } }", "{ let b = B(); return b.go() }\nclass B: other.A { fn go() -> int { up(); return n } }", 3)]
    [InlineData("abstract class A { abstract prop size: int { get } }\nfn read(a: A) -> int => a.size", "other.read(B())\nclass B: other.A { override prop size: int => 6 }", 6)]
    [InlineData("sealed class A { fn f() -> int => 3 }\nclass Base { }", "{ let b: other.Base = D(); return (b is D ? 1 : 0) + (b is other.Base ? 2 : 0) + (b as D != null ? 4 : 0) }\nclass D: other.Base { }", 7)]
    // Interfaces.
    [InlineData("interface Hit { fn hit(n: int) -> int; fn twice(n: int) -> int => hit(n) + hit(n) }\nfn run2(h: Hit) -> int => h.twice(3)", "other.run2(Wall())\nclass Wall: other.Hit { fn hit(n: int) -> int => n + 1 }", 8)]
    [InlineData("interface Hit { fn hit(n: int) -> int }\nclass Wall: Hit { fn hit(n: int) -> int => n + 1 }\nstruct Net: Hit { let k: int; readonly fn hit(n: int) -> int => n * k }", "{ let a: other.Hit = other.Wall(); let b: other.Hit = other.Net(5); return a.hit(1) * 100 + b.hit(3) }", 215)]
    [InlineData("interface Hit { fn hit(n: int) -> int; fn both() -> int => hit(1) + hit(2) }\nfn use(h: Hit) -> int => h.both()\nstruct Net: Hit { let k: int; readonly fn hit(n: int) -> int => n * k }\nfn boxed() -> Hit => Net(2)", "{ let h: other.Hit = Mine(\"abc\" + \"d\"); let b = other.boxed(); return other.use(h) * 10 + b.both() + (b is other.Net n ? n.k : 0) + (h is Mine ? 100 : 0) }\nstruct Mine: other.Hit { let s: string; readonly fn hit(n: int) -> int => s.byteLength * n }", 228)]
    [InlineData("interface Named { prop name: string { get } }\nclass Thing { let name: string = \"th\" + \"ing\" }\nclass Auto { prop name: string { get; set } = \"au\" + \"to\" }", "{ let a: other.Named = T(); let b: other.Named = U(); return a.name.byteLength * 10 + b.name.byteLength }\nclass T: other.Thing, other.Named { }\nclass U: other.Auto, other.Named { }", 54)]
    [InlineData("interface A { fn a() -> int }\ninterface B: A { fn b() -> int }\nfn sum(x: B) -> int => x.a() + x.b()\nfn first(x: A) -> int => x is B b ? b.b() : 0", "{ let c = C(); return other.sum(c) * 10 + other.first(c) }\nclass C: other.B { fn a() -> int => 1; fn b() -> int => 2 }", 32)]
    [InlineData("enum E: I { X, Y; fn n() -> int => int(this) + 3 }\ninterface I { fn n() -> int }", "{ let i: other.I = other.E.Y; return i.n() }", 4)]
    // Own generic code with them.
    [InlineData("class S { let n: int; constructor(a: int) { n = a } }\nstruct P { let n: int }", "{ let a = Box<other.S>(other.S(3)); let b = Box<other.P>(other.P(4)); return first(a.v).n * 10 + first(b.v).n }\nclass Box<T> { let v: T; constructor(a: T) { v = a } }\nfn first<T>(x: T) -> T => x", 34)]
    [InlineData("interface I { fn n() -> int }\nstruct P: I { let k: int; readonly fn n() -> int => k }\nclass C: I { fn n() -> int => 2 }", "sum(other.P(3)) * 10 + sum(other.C())\nfn sum<T: other.I>(x: T) -> int => x.n() + 1", 43)]
    // Coroutines, and values that a virtual method of another module changes.
    [InlineData("class S { var n: int = 0; co fn up(k: int) yields int { for i in 0..k { n += i; yield n } } }", "{ let s = other.S(); var t = 0; for x in start s.up(4) { t = t * 10 + x }; return t + s.n }", 142)]
    [InlineData("abstract class S { abstract co fn go() -> int }\nfn begin(s: S) { start s.go() }", "{ let m = M(); other.begin(m); return m.n }\nclass M: other.S { var n: int = 1; override co fn go() -> int { n = 6; return n } }", 6)]
    [InlineData("class Box { var item: Item? = Item() }\nclass Item { var n: int = 3 }\nclass S { virtual fn change(b: Box) { } }\nfn read(s: S, b: Box) -> int { let i = b.item; s.change(b); return i?.n ?? 0 }", "other.read(T(), other.Box())\nclass T: other.S { override fn change(b: other.Box) { b.item = null; let x = other.Item(); x.n = 9 } }", 3)]
    [InlineData("class Box { var item: Item? = Item() }\nclass Item { var n: int = 3 }\ninterface S { fn change(b: Box) }\nfn read(s: S, b: Box) -> int { let i = b.item; s.change(b); return i?.n ?? 0 }", "other.read(T(), other.Box())\nclass T: other.S { fn change(b: other.Box) { b.item = null; let x = other.Item(); x.n = 9 } }", 3)]
    // Extensions of this module.
    [InlineData("class S { var n: int = 4 }\nstruct P { var x: int = 2 }\nenum E { A, B }", "{ var p = other.P(); p.grow(); return other.S().twice() * 100 + p.x * 10 + (other.E.B.isLast() ? 1 : 0) }\nextend other.S { fn twice() -> int => n * 2 }\nextend other.P { fn grow() { x += 1 } }\nextend other.E { readonly fn isLast() -> bool => this == other.E.B }", 831)]
    // Exceptions.
    [InlineData("class Bad: Exception { let code: int; constructor(c: int): super(\"bad\") { code = c } }\nfn fail(n: int) { throw Bad(n) }", "{ var t = 0; try { other.fail(4) } catch e: other.Bad { t = e.code * 10 + e.message.byteLength }; try { throw Worse() } catch e: other.Bad { t += e.code * 100 }; try { other.fail(1) } catch e: Exception { t += 1000 }; return t }\nclass Worse: other.Bad { constructor(): super(7) { } }", 1743)]
    // The types of the language that hold them.
    [InlineData("struct P { var x: int }\nclass S { var n: int = 2 }\nfn list() -> List<P> => [P(1), P(2)]\nfn all(xs: S[]) -> int { var t = 0; for x in xs { t += x.n }; return t }\nfn put(m: Map<string, P>) { m[\"a\"] = P(6) }", "{ let xs = other.list(); xs.add(other.P(4)); var t = 0; for x in xs { t += x.x }; let m = Map<string, other.P>(); other.put(m); return t * 100 + other.all([other.S(), other.S()]) * 10 + m[\"a\"].x }", 746)]
    [InlineData("struct P { let x: int; let y: int }\nfn has(s: Set<P>) -> bool => s.contains(P(1, 2))\nfn at(m: Map<P, int>) -> int => m[P(3, 4)]", "{ let s: Set<other.P> = [other.P(1, 2)]; let m: Map<other.P, int> = [other.P(3, 4): 9]; var t = 0; for (k, v) in m { t += k.x + v }; return (other.has(s) ? 100 : 0) + other.at(m) + t }", 121)]
    [InlineData("struct P { let x: int }\nfn box(n: int) -> any => P(n)\nfn open(a: any) -> int => a is P p ? p.x : -1", "{ let a = other.box(3); let b: any = other.P(5); return (a is other.P p ? p.x : -1) * 10 + other.open(b) + (a is other.P ? 100 : 0) + other.open(1) }", 134)]
    [InlineData("fn box(n: int) -> any { if n == 0 { return 7 }; if n == 1 { return (1, \"a\" + \"b\") }; return \"text\" }\nfn open(a: any) -> int { if a is int i { return i }; if a is string s { return s.byteLength }; let t = a as! (int, string); return t.0 + t.1.byteLength }", "{ var t = 0; for i in 0..3 { let a = other.box(i); t = t * 10 + (a is int n ? n : a is string ? 1 : (a as! (int, string)).1.byteLength) }; return t * 1000 + other.open(5) * 100 + other.open((3, \"ab\" + \"c\")) * 10 + other.open(\"a\" + \"b\") }", 721562)]
    [InlineData("struct P { let x: int }\nfn pair(p: P) -> (P, string) => (p, \"a\" + \"b\")\nfn maybe(n: int) -> P? => n > 0 ? P(n) : null\nvar row: P[3]", "{ let (p, s) = other.pair(other.P(4)); let q = other.maybe(6); other.row[2] = p; let r = other.row; return p.x * 100 + s.byteLength * 10 + (q?.x ?? 0) + (other.maybe(0) == null ? 1000 : 0) + r[2].x }", 1430)]
    [InlineData("class S { let n: int; constructor(a: int) { n = a } }\nstruct P { let x: int }\nfn map(f: fn(P) -> S, p: P) -> S => f(p)\nfn later(p: P) -> fn() -> int { var c = p; return () => c.x + 1 }", "{ let k = 2; let s = other.map(p => other.S(p.x * k), other.P(4)); let f = other.later(other.P(8)); var held = other.P(5); let g = () => { held = other.P(held.x + 1); return held.x }; g(); return s.n * 100 + f() * 10 + g() }", 897)]
    // Equality, hashes and text.
    [InlineData("struct P { let x: int; let s: string }\nfn same(a: P, b: P) -> bool => a == b\nfn text(a: P) -> string => $\"{a}\"", "{ let a = other.P(1, \"a\" + \"b\"); let b = other.P(1, \"ab\"); return (a == b ? 1 : 0) + (other.same(a, b) ? 10 : 0) + ($\"{a}\" == other.text(b) ? 100 : 0) + (a == other.P(2, \"ab\") ? 1000 : 0) }", 111)]
    [InlineData("class K { let n: int; constructor(a: int) { n = a }; override fn equals(o: K) -> bool => n == o.n; override fn hash() -> int => n; override fn toString() -> string => $\"K{n}\" }\nfn has(s: Set<K>, n: int) -> bool => s.contains(K(n))\nfn eq(a: any, b: any) -> bool => a == b", "{ let s: Set<other.K> = [other.K(1), other.K(2), other.K(1)]; let a: any = other.K(3); let b: any = other.K(3); return s.length + (other.has(s, 2) ? 10 : 0) + (a == b ? 100 : 0) + (other.eq(a, b) ? 1000 : 0) + (other.K(5) == other.K(5) ? 10000 : 0) + $\"{a}{other.K(44)}\".byteLength }", 11117)]
    [InlineData("class Base { }\nfn eq(a: Base, b: Base) -> bool => a == b\nfn text(a: Base) -> string => $\"{a}\"\nfn find(m: Map<Base, int>, k: Base) -> int => m[k]", "{ let m = Map<other.Base, int>(); m[K(4)] = 6; return (other.eq(K(1), K(1)) ? 1 : 0) + (other.eq(K(1), K(2)) ? 10 : 0) + other.text(K(1)).byteLength * 100 + other.find(m, K(4)) * 1000 }\nclass K: other.Base { let n: int; constructor(a: int) { n = a }; override fn equals(o: K) -> bool => n == o.n; override fn hash() -> int => n; override fn toString() -> string => \"four\" }", 6401)]
    [InlineData("fn eq(a: any, b: any) -> bool => a == b\nfn text(a: any) -> string => $\"{a}\"\nfn count(xs: List<any>) -> int { let s = Set<any>(); for x in xs { s.add(x) }; return s.length }", "{ return (other.eq(P(1, \"a\" + \"b\"), P(1, \"ab\")) ? 1 : 0) + (other.eq(P(1, \"a\"), P(2, \"a\")) ? 10 : 0) + other.count([P(1, \"a\"), P(1, \"a\"), 3, 3, \"x\", (1, 2), (1, 2)]) * 100 + (other.text(P(1, \"q\")) == $\"{P(1, \"q\")}\" ? 1000 : 0) }\nstruct P { let x: int; let s: string }", 1401)]
    [InlineData("fn make(n: int) -> any => P(n, \"a\" + \"b\")\nstruct P { let x: int; let s: string }", "{ return (other.make(1) == other.make(1) ? 1 : 0) + (other.make(1) == other.make(2) ? 10 : 0) + $\"{other.make(1)}\".byteLength * 100 }", 1401)]
    [InlineData("enum E { A(n: int), B }\nstruct W { let e: E; let o: E? }", "{ let a = other.W(other.E.A(1), null); let b = other.W(other.E.A(1), other.E.B); return (a == b ? 1 : 0) + (a == other.W(other.E.A(1), null) ? 10 : 0) + $\"{other.E.B}\".byteLength * 100 }", 110)]
    // Interfaces of the library.
    [InlineData("var closed = 0\nclass File: Closeable { fn close() { closed += 1 } }\nstruct Lock: Closeable { let n: int; fn close() { closed += n } }\nfn end(c: Closeable) { c.close() }", "{ let from = other.closed; { using f = other.File(); using l = other.Lock(10) }; other.end(Mine()); return other.closed - from }\nclass Mine: Closeable { fn close() { other.closed += 100 } }", 111)]
    [InlineData("struct V: Comparable<V> { let n: int; fn compareTo(o: V) -> int => n - o.n }", "{ return (other.V(1) < other.V(2) ? 1 : 0) + (other.V(1) >= other.V(2) ? 10 : 0) }", 1)]
    [InlineData("struct V: Comparable<V> { let n: int; fn compareTo(o: V) -> int => n - o.n }\nfn less(a: V, b: V) -> bool => a < b", "{ return max(other.V(4), other.V(2)).n + max(3, 1) * 10 + (other.less(other.V(1), other.V(2)) ? 100 : 0) }\nfn max<T: Comparable<T>>(a: T, b: T) -> T => a > b ? a : b", 134)]
    public void Uses(string other, string body, long expected, bool balanced = true)
    {
        Check(other, "import other\npublic fn run() -> int " + (body.StartsWith('{') ? body : "=> " + body), expected, balanced);
    }

    [Theory]
    [InlineData("import other.{P, C as K, E}", "{ let p = P(2); let k: K = K(); let e = E.A(3); return p.x + k.n + match e { case E.A(n) => n; case .B => 0 } }", 9)]
    [InlineData("import other as o", "{ let p: o.P? = o.P(2); let ps: o.P[] = [o.P(5)]; let f: fn(o.P) -> int = p => p.x; let e: any = o.C(); return (p?.x ?? 0) + f(ps[0]) + (e is o.C c ? c.n : 0) + (o.E.B is o.E.B ? 10 : 0) }", 21)]
    [InlineData("import front", "{ let p = front.P(2); let q: front.inner.P = p; let e = front.inner.E.A(4); return q.x + (e is front.inner.E.A(4) ? 10 : 0) + front.inner.C().n }", 16)]
    [InlineData("import front.{inner}", "{ let q: inner.P = inner.P(3); return q.x + (inner.E.A(1) is inner.E.A ? 1 : 0) }", 4)]
    public void AreNamedAsAnythingElse(string import, string body, long expected)
    {
        CompileResult result = Compile(import + "\npublic fn run() -> int " + body,
            ("other", "struct P { let x: int }\nclass C { let n: int = 4 }\nenum E { A(n: int), B }"), ("front", "public import other.{P}\npublic import other as inner"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(expected, (int)script.Call("run"));
    }

    [Fact]
    public void TypesWithTheSameNameInTwoModulesAreDifferent()
    {
        CompileResult result = Compile("""
            import a
            import b
            struct P { let x: int }
            fn take(p: a.P) -> int => 1
            fn take(p: b.P) -> int => 2
            fn take(p: P) -> int => 3
            fn boxed(x: any) -> int => x is P ? 3 : x is b.P ? 2 : x is a.P ? 1 : 0
            fn lists(x: any) -> int => x is List<P> ? 3 : x is List<b.P> ? 2 : x is List<a.P> ? 1 : 0
            fn tuples(x: any) -> int => x is List<(int, P)> ? 3 : x is List<(int, b.P)> ? 2 : x is List<(int, a.P)> ? 1 : 0
            public fn run() -> int {
                let xs: List<a.P> = [a.P(1)]
                let ys: List<b.P> = [b.P("s")]
                let ts: List<(int, b.P)> = [(1, b.P("s"))]
                return take(a.P(1)) * 100000 + take(b.P("s")) * 10000 + boxed(a.any1()) * 1000 + boxed(b.any1()) * 100 + (lists(xs) * 3 + lists(ys)) * 10 + tuples(ts) + take(P(1)) - 3
            }
            """, ("a", "struct P { let x: int }\nfn any1() -> any => P(1)"), ("b", "struct P { let s: string }\nfn any1() -> any => P(\"b\" + \"c\")"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(121252u, script.Call("run"));
    }

    [Fact]
    public void ManyModulesShareTheTypesOfTheLanguage()
    {
        CompileResult result = Compile("""
            import left
            import right
            public fn run() -> int {
                let m = left.make()
                right.fill(m)
                let same = left.box(3) == right.box(3)
                return m["a"].1.n * 100 + m["b"].1.n * 10 + (same ? 1 : 0) + ((left.box(3) as! (int, int)).1 == 4 ? 5000 : 0) + (right.unit() is left.base.Unit ? 1000 : 0)
            }
            """,
            ("base", "class Unit { let n: int; constructor(a: int) { n = a } }"),
            ("left", "public import base\nfn make() -> Map<string, (int, base.Unit)> => [\"a\": (1, base.Unit(2))]\nfn box(n: int) -> any => (n, n + 1)"),
            ("right", "import base.{Unit}\nfn fill(m: Map<string, (int, Unit)>) { m[\"b\"] = (2, Unit(3)) }\nfn box(n: int) -> any => (n, n + 1)\nfn unit() -> any => Unit(1)"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(6231u, script.Call("run"));
    }

    [Theory]
    [InlineData("fn f<T>(x: T) { }", "import other.{f}")]
    [InlineData("class Pool<T> { }", "import other.{Pool}")]
    [InlineData("class Pool<T> { }", "import other\nfn f(p: other.Pool<int>) { }")]
    [InlineData("class Pool<T> { }\nfn f() -> Pool<int> => Pool<int>()", "import other.{f}")]
    [InlineData("class Pool<T> { }\nclass S { let p: Pool<int> = Pool<int>() }", "import other.{S}")]
    [InlineData("class Pool<T> { }\nclass S { let p: Pool<int> = Pool<int>() }\nfn f() -> List<S?> => []", "import other\nfn g() { let x = other.f() }")]
    [InlineData("class Pool<T> { }\nclass S { let p: Pool<int> = Pool<int>() }", "import other\nfn g(s: other.S) { }")]
    public void GenericCodeOfOtherModulesIsNotUsedYet(string other, string test)
    {
        Assert.Contains("TH2001", Codes(test, ("other", other)));
        Assert.Contains("TH2001", Codes(test, ("other", "import test as _test\n" + other)));
    }

    [Theory]
    [InlineData("class Pool<T> { let v: T; constructor(a: T) { v = a } }\nclass S { private let p: Pool<int> = Pool<int>(4); fn n() -> int => p.v }", "other.S().n()", 4)]
    [InlineData("struct Pair<T> { let a: T; let b: T }\nstruct S { private let p: Pair<string> = Pair<string>(\"a\" + \"b\", \"c\"); readonly fn n() -> int => p.a.byteLength }", "{ let s = other.S(); let t = s; let a: any = s; return t.n() + (s == t ? 10 : 0) + (a == other.S() ? 100 : 0) }", 112)]
    public void PrivateMembersCanBeOfAnyType(string other, string body, long expected) => Uses(other, body, expected);

    [Theory]
    [InlineData("private struct P { }", "import other\nfn f(p: other.P) { }", "TH2185")]
    [InlineData("", "import other\nfn f(p: other.P) { }", "TH2137")]
    [InlineData("", "import other\nfn f(p: nowhere.P) { }", "TH2007")]
    [InlineData("fn P() { }", "import other\nfn f(p: other.P) { }", "TH2007")]
    [InlineData("class A: test.B { }", "import other\nclass B: other.A { }", "TH2085")]
    [InlineData("interface I { fn n() -> int => 1 }", "import other\nstruct P: other.I { let x: int }\nfn g() -> int => use(P(1))\nfn use<T: other.I>(x: T) -> int => x.n()", "TH2159")]
    [InlineData("abstract class A { abstract fn f() }", "import other\nclass B: other.A { }", "TH2090")]
    [InlineData("class A { private let n: int = 1; protected let m: int = 2 }", "import other\nfn f() -> int => other.A().n", "TH2043")]
    public void Mistakes(string other, string test, string code)
    {
        Assert.Contains(code, Codes(test, ("other", (other.Contains("test.", StringComparison.Ordinal) ? "import test\n" : "") + other)));
    }

    private static void Check(string other, string test, long expected, bool balanced = true)
    {
        foreach (string cycle in new[] { "", "import test as _test\n" })
        {
            CompileResult result = Compile(test, ("other", cycle + other));
            Assert.True(result.Success, cycle + string.Join("\n", result.Diagnostics));
            using var script = new CompiledScript(result);
            Assert.Equal(expected, (int)script.Call("run"));
            int before = script.Instance.LiveBlocks;
            long again = (int)script.Call("run");
            if (balanced)
            {
                Assert.Equal(expected, again);
            }

            Assert.Equal(before, script.Instance.LiveBlocks);
        }
    }

    [Fact]
    public void StructsOfTheHostAreSharedToo()
    {
        CompileResult result = Compilation.Create(
            [
                SourceText.From("module test\nimport game.api.{Vec2, Team}\nimport other\npublic fn run() -> int { let a = other.make(3); let v = other.vec(4); return (a is Vec2 u ? int(u.x) : 0) * 10 + int(v.y) + (a == other.make(3) ? 100 : 0) + (other.team is Team.Blue ? 1000 : 0) }", "test.thrud"),
                SourceText.From("module other\nimport game.api.{Vec2, Team}\nvar team: Team = Team.Blue\nfn make(n: int) -> any => vec(n)\nfn vec(n: int) -> Vec2 => Vec2(n, n + 1)", "other.thrud"),
            ],
            [SourceText.From("module game.api\npublic struct Vec2 { var x: f32; var y: f32 }\npublic enum Team { Red, Blue }", "api.d.thrud")]).Emit();
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(1135u, script.Call("run"));
    }

    [Theory]
    [InlineData("struct P { let x: int }", "struct P { let x: int; let y: int = 0 }", "{ let ps = [other.P(1)]; return ps[0].x }")]
    [InlineData("struct P { let x: int; let y: int = 0 }", "struct P { let x: int; let y: int = 1 }", "{ let ps = [other.P(1)]; return ps[0].x }")]
    [InlineData("class C { let x: int = 0 }", "class C { let x: int = 1 }", "other.C().x")]
    [InlineData("class C { let x: int = 1 }", "class C { let x: int = 1; virtual fn f() { } }", "other.C().x")]
    [InlineData("interface I { fn f() }\nfn g() -> I? => null", "interface I { fn f(); fn h() }\nfn g() -> I? => null", "{ if other.g() is other.I { return 1 }; return 0 }")]
    public void ATypeThatChangedDoesNotLoad(string before, string after, string body)
    {
        string test = "import other\npublic fn run() -> int " + (body.StartsWith('{') ? body : "=> " + body);
        CompileResult first = Compile(test, ("other", before)), second = Compile(test, ("other", after));
        Assert.True(first.Success && second.Success, string.Join("\n", first.Diagnostics.Concat(second.Diagnostics)));
        using Instance instance = Backends.CreateInstance();
        Assert.Throws<ModuleLoadException>(() => instance.Load(ThrudModule.Load(second.Modules[0].File), ThrudModule.Load(first.Modules[1].File)));
    }

    [Fact]
    public void AnExtensionIsOnlyOfTheModulesThatHaveIt()
    {
        CompileResult result = Compilation.Create(
            [
                SourceText.From("module a\nclass S { }", "a.thrud"),
                SourceText.From("module b\nimport a.{S}\nextend S { fn f() -> int => 1 }\nfn g() -> int => S().f()", "b.thrud"),
                SourceText.From("module c\nimport a.{S}\nimport b as _b\nfn g() -> int => S().f()", "c.thrud"),
            ]).Emit();
        Assert.Equal(["TH2042"], result.Diagnostics.Select(d => d.Code));
    }

    [Fact]
    public void ATypeWithAnotherNameIsTheSame()
    {
        // The module of A sees nothing of the class that derives from it by a name that a third one gives.
        CompileResult result = Compilation.Create(
            [
                SourceText.From("module a\nclass A { var n: int = 1 }\nfn same(x: A, y: A) -> bool => x == y\nfn text(x: A) -> string => $\"{x}\"", "a.thrud"),
                SourceText.From("module b\npublic import a.{A as Other}", "b.thrud"),
                SourceText.From("module test\nimport a\nimport b.{Other}\nclass B: Other { override fn equals(o: B) -> bool => o.n == n; override fn hash() -> int => n; override fn toString() -> string => \"four\" }\npublic fn run() -> int => (a.same(B(), B()) ? 10 : 0) + a.text(B()).byteLength", "test.thrud"),
            ]).Emit();
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(14u, script.Call("run"));
    }

    [Fact]
    public void AFailedLoadLeavesNothingBehind()
    {
        // The two modules share types with the one that fails: some only it makes, and some it completes.
        const string First = "module first\npublic fn test(x: any) -> int { if x is List<int> { return 1 }; let p = x as! (int, int); return p.1 }";
        const string Second = "import other\npublic fn run() -> int { let t: any = (4, other.P(5).x); let l: any = [other.P(1)]; let u: any = other.P(2); return first.test(t) * 10 + (l as! List<other.P>)[0].x + (u is other.P ? 100 : 0) + (u == (other.P(2) as! any) ? 1000 : 0) }";
        CompileResult good = Compilation.Create([SourceText.From(First, "first.thrud"), SourceText.From("module test\nimport first\n" + Second, "test.thrud"), SourceText.From("module other\nstruct P { let x: int }", "other.thrud")]).Emit();
        CompileResult changed = Compile("import other\npublic fn run() -> int => other.P(1).x", ("other", "struct P { let x: int; let y: int = 0 }"));
        Assert.True(good.Success && changed.Success, string.Join("\n", good.Diagnostics.Concat(changed.Diagnostics)));
        ThrudModule[] files = [.. good.Modules.Select(m => ThrudModule.Load(m.File))];
        ThrudModule Named(string name) => files.Single(f => f.Name == name);
        using Instance instance = Backends.CreateInstance();
        Assert.Equal(Status.Ok, instance.Load(Named("first")));
        for (int i = 0; i < 2; i++)
        {
            using ThrudModule wrong = ThrudModule.Load(changed.Modules.Single(m => m.Name == "other").File);
            using ThrudModule test = ThrudModule.Load(good.Modules.Single(m => m.Name == "test").File);
            Assert.Throws<ModuleLoadException>(() => instance.Load(wrong, test));
        }

        Assert.Equal(Status.Ok, instance.Load(Named("other"), Named("test")));
        var results = new ulong[1];
        int before = instance.LiveBlocks;
        Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("test", "run"), [], results));
        Assert.Equal(1151ul, results[0]);
        Assert.Equal(before, instance.LiveBlocks);
    }

    private static string[] Codes(string test, params (string Name, string Text)[] others) => [.. Compile(test, others).Diagnostics.Select(d => d.Code)];

    private static CompileResult Compile(string test, params (string Name, string Text)[] others) =>
        Compilation.Create([SourceText.From("module test\n" + test, "test.thrud"), .. others.Select(o => SourceText.From($"module {o.Name}\n{o.Text}", o.Name + ".thrud"))]).Emit();
}
