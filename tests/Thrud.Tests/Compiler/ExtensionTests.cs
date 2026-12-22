using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Extensions: members added to the types of a program and to those of the language, compiled and run on the VM.</summary>
public sealed class ExtensionTests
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
    public void MembersOfAClass() => Assert.Equal("true false 20 23 x 22 true 5 22 40 8 99 5 -1 24", Run("""
        class Creature {
            public var hp: int
            public let maxHp: int
            private var secret: int = 7
            public constructor(hp: int, maxHp: int) { this.hp = hp; this.maxHp = maxHp }
            public fn hurt(n: int) { hp -= n }
        }
        class Orc: Creature { public constructor(): super(10, 40) { } }
        extend Creature {
            public prop isWounded: bool => hp < maxHp / 2
            public prop half: int { get => hp / 2 set { hp = value * 2 } }
            public fn healFully() { hp = maxHp }
            public fn healBy(n: int, times: int = 2) -> int { for i in 0..times { hp += n }; return hp }
            public fn healBy(s: string) -> int { print(s); hurt(1); return this.hp }
            public static fn make(n: int) -> Creature => Creature(n, n * 2)
            public static prop standard: int => 99
        }
        public fn run() -> int {
            let c = Creature(3, 10)
            print(c.isWounded)
            c.healFully()
            print(c.isWounded)
            print(c.healBy(5))
            print(c.healBy(1, times: 3))
            print(c.healBy("x"))
            let o = Orc()
            print(o.isWounded)
            print(o.half)
            o.half = 9
            o.half += 1
            o.half++
            print(o.hp)
            let f = o.healFully
            f()
            print(o.hp)
            print(Creature.make(4).maxHp)
            print(Creature.standard)
            print(Orc.make(5).hp)
            let n: Creature? = null
            n?.healFully()
            print(n?.half ?? -1)
            let m: Creature? = c
            print(m?.healBy(1) ?? -1)
            return 1
        }
        """));

    [Fact]
    public void MembersOfValuesChangeThem() => Assert.Equal("6 1 7 11 9 22 5 6 12 5 0 south north north 7 10 7", Run("""
        struct P { public var x: int
         public var y: int }
        enum Dir { north, south, east }
        extend P {
            fn move(dx: int) { x += dx; this.y = 1 }
            fn reset() { this = P(0, 0) }
            readonly fn sum() -> int => x + y
            prop twice: int { get => x * 2 set => x = value / 2 }
            prop this[i: int]: int { get => i == 0 ? x : y set { if i == 0 { x = value } else { y = value } } }
        }
        extend Dir { readonly fn next() -> Dir => this == Dir.north ? .south : .north
          fn turn() { this = next() } }
        class Box { public var p: P = P(1, 2) }
        public fn run() -> int {
            var p = P(1, 2)
            p.move(5)
            print(p.x)
            print(p.y)
            print(p.sum())
            p.twice = 20
            p.twice += 2
            p[1] = 8
            p[1] += 1
            print(p[0])
            print(p[1])
            print(p.twice)
            let b = Box()
            b.p.move(3)
            b.p[0]++
            print(b.p.x)
            print(b.p.sum())
            let a = [P(1, 1), P(2, 2)]
            a[1].move(10)
            print(a[1].x)
            let l: List<P> = [P(1, 1)]
            l[0].move(4)
            print(l[0].x)
            p.reset()
            print(p.sum())
            var d = Dir.north
            d.turn()
            print(d)
            print(d.next())
            print(Dir.east.next())
            let q = P(3, 4)
            print(q.sum())
            print(P(5, 5).sum())
            let g = q.sum
            print(g())
            return 1
        }
        """));

    [Fact]
    public void TypesOfTheLanguage() => Assert.Equal("5 10 10 false 0 10 1 1.5 a! 2 b!b! 6 21 4 6 3 2 1 1 0 7", Run("""
        extend int { readonly fn double() -> int => this * 2
          fn bump() { this += 1 }
          prop isEven: bool => this % 2 == 0
          static fn zero() -> int => 0
          static prop ten: int => 10 }
        extend float { readonly fn half() -> float => this / 2.0 }
        extend bool { readonly fn toInt() -> int => this ? 1 : 0 }
        extend string { fn shout() -> string => this + "!"
          prop size: int => byteLength
          fn twice() -> string => shout() + this.shout() }
        extend List<int> { fn total() -> int { var t = 0; for x in this { t += x }; return t }
          fn addTwice(x: int) { add(x); this.add(x) }
          prop size: int => length
          static fn three() -> List<int> => [1, 2, 3] }
        extend int[] { fn total() -> int { var t = 0; for x in this { t += x }; return t } }
        extend (int, int) { readonly fn plus() -> int => this.0 + this.1 }
        extend Map<string, int> { fn bump(k: string) { this[k] = (get(k) ?? 0) + 1 } }
        extend Span<int> { fn firstOr(n: int) -> int => length > 0 ? this[0] : n
          fn zero() { for i in 0..length { this[i] = 0 } } }
        extend fn(int) -> int { fn twice(x: int) -> int => this(this(x)) }
        public fn run() -> int {
            var n = 4
            n.bump()
            print(n)
            print(n.double())
            print(5.double())
            print(n.isEven)
            print(int.zero())
            print(int.ten)
            print(true.toInt())
            print((3.0).half())
            print("a".shout())
            print("ab".size)
            print("b".twice())
            let l = [1, 2, 3]
            let k: List<int> = [4, 5]
            k.addTwice(6)
            print(l.total())
            print(k.total())
            print(k.size)
            print(List<int>.three().total())
            print((1, 2).plus())
            let m: Map<string, int> = ["a": 1]
            m.bump("a"); m.bump("b")
            print(m["a"])
            print(m["b"])
            let s: Span<int> = l
            print(s.firstOr(9))
            s.zero()
            print(l.total())
            let f = (x: int) => x + 3
            print(f.twice(1))
            return 1
        }
        """));

    [Fact]
    public void ConversionsAreWritten() => Assert.Equal("3 102 8 vec 4", Run("""
        struct Color { public var r: int }
        struct Vec { public var x: int }


        extend Vec { operator Color(v: Vec) => Color(v.x)
          operator Vec(c: Color) => Vec(c.r + 100)
          operator int(v: Vec) => v.x
          operator string(v: Vec) => "vec" }
        extend string {
         operator int(s: string) => s.byteLength }
        public fn run() -> int {
            print(Color(Vec(3)).r)
            print(Vec(Color(2)).x)
            print(int(Vec(8)))
            print(string(Vec(1)))
            print(int("abcd"))
            return 1
        }
        """));

    [Fact]
    public void GenericTypes() => Assert.Equal("2 4 7 11 4 2 h 4 4 1 w z 5 18 8 b true r 2 a b 18 18 12 14", Run("""
        interface Shape { fn area() -> int }
        class Pool<T> { public var items: List<T> = []
          public fn put(x: T) { items.add(x) } }
        class Sub: Pool<string> { }
        struct Pair<A, B> { public var a: A
         public var b: B }
        class Sorted<T: Shape> { public var one: T
          public constructor(one: T) { this.one = one } }
        class Sq: Shape { public fn area() -> int => 9 }
        struct Dot: Shape { public var n: int
          public fn area() -> int => n }
        extend Pool<T> { fn putTwice(x: T) { put(x); this.put(x) }
          prop size: int => items.length
          prop this[i: int]: T { get => items[i] set => items[i] = value }
          fn mapped<U>(f: fn(T) -> U) -> List<U> { let r: List<U> = []; for x in items { r.add(f(x)) }; return r }
          static fn of(x: T) -> Pool<T> { let p = Pool<T>(); p.put(x); return p } }
        extend Pair<A, B> { fn swap() -> Pair<B, A> => Pair<B, A>(b, a)
          fn setA(x: A) { a = x } }
        extend Pool<int> { fn sum() -> int { var t = 0; for x in items { t += x }; return t }
          }
        extend Sorted<X> { fn twice() -> int => one.area() * 2 }
        extend List<T> { fn second() -> T => this[1]
          fn isKind(x: T) -> bool => this[0] == x
          fn each(f: fn(T)) { for x in this { f(x) } } }
        extend T[] { fn second() -> T => this[1] }
        extend Shape { fn dbl() -> int => area() * 2 }
        fn use<T>(p: Pool<T>, x: T) -> int { p.putTwice(x); return p.size }
        fn dbl2<T: Shape>(x: T) -> int => x.dbl()
        public fn run() -> int {
            let p = Pool<int>()
            p.putTwice(4); p[1] = 6; p[1] += 1
            print(p.size)
            print(p[0])
            print(p[1])
            print(p.sum())
            print(use(p, 3))
            let s = Sub()
            s.putTwice("h")
            print(s.size)
            print(s[1])
            print(use(s, "k"))
            print(p.mapped(x => x + 1).length)
            print(Pool<int>.of(3).size)
            print(Pool.of("w")[0])
            var q = Pair(1, "z")
            q.setA(5)
            print(q.swap().a)
            print(q.swap().b)
            print(Sorted(Sq()).twice())
            print(Sorted(Dot(4)).twice())
            let l: List<string> = ["a", "b"]
            print(l.second())
            print(l.isKind("a"))
            print(["q", "r"].second())
            print([1, 2].second())
            l.each(x => print(x))
            print(Sq().dbl())
            print(dbl2(Sq()))
            print(dbl2(Dot(6)))
            print(Dot(7).dbl())
            return 1
        }
        """));

    [Fact]
    public void TheNearestTypeWins() => Assert.Equal("1 2 2 10 5 6 1 2 6 1", Run("""
        class A { public var n: int = 1 }
        class B: A { }
        class D: B { }
        interface I { fn i() -> int }
        interface J { fn j() -> int }
        class IJ: I, J { public fn i() -> int => 1
          public fn j() -> int => 2 }
        extend A { fn who() -> int => 1
          fn onlyA() -> int => 10 }
        extend B { fn who() -> int => 2 }
        extend List<int> { fn kind() -> int => 5 }
        extend List<T> { fn kind() -> int => 6 }
        extend I { fn both() -> int => i() }
        extend J { fn mine() -> int => j() }
        public fn run() -> int {
            print(A().who())
            print(B().who())
            print(D().who())
            print(D().onlyA())
            let l: List<int> = [1]
            let s: List<string> = ["a"]
            print(l.kind())
            print(s.kind())
            print(IJ().both())
            print(IJ().mine())
            let fs = s.kind
            print(fs())
            let up: A = D()
            print(up.who())
            return 1
        }
        """));

    [Fact]
    public void GenericValuesConversionsAndStatics() => Assert.Equal("hi 14 7 1 14 zy 43 5 9 s mk", Run("""
        struct Box<T> { public var v: T }
        struct Wrap<T> { public var w: T }
        struct M { public var x: float }
        extend Box<T> { operator Wrap<T>(b: Box<T>) => Wrap<T>(b.v)
          static fn make(v: T) -> Box<T> => Box<T>(v)
          static prop count: int => 7
          prop value: T { get => v set => v = value }
          prop this[i: int]: T { get => v set => v = value }
          fn swapWith(ref o: Box<T>) { let t = v; v = o.v; o.v = t } }
        extend M { operator int(m: M) => 5
          operator M(n: int) => M(float(n)) }
        class Holder { public var b: Box<string> = Box("q")
          public var list: List<Box<int>> = [] }
        fn f(x: Box<string>) -> string => x.value
        public fn run() -> int {
            let w = Wrap<string>(Box("hi"))
            print(w.w)
            var b = Box<int>.make(4)
            b.value += 3
            b[0] *= 2
            print(b.v)
            print(Box<int>.count)
            var c = Box(1)
            b.swapWith(ref c)
            print(b.v)
            print(c.v)
            let h = Holder()
            h.b.value = "z"
            h.b[0] += "y"
            print(h.b.v)
            h.list.add(Box(2))
            h.list[0].value += 40
            h.list[0][0]++
            print(h.list[0].v)
            print(int(M(1.0)))
            print(M(9).x)
            print(f(Box<string>.make("s")))
            let mk = Box<string>.make
            print(mk("mk").v)
            return 1
        }
        """));

    [Fact]
    public void ConstraintsAndMoreTypesOfTheLanguage() => Assert.Equal("2 true 5 2 abc true hello true 0 1 2 8 0 15 2 1 8 1 none", Run("""
        class Animal { public var n: int = 1
        }
        class Cat: Animal { public fn meow() -> string => "m" }
        class Cell<T: Animal> { public var it: T
          public constructor(it: T) { this.it = it } }
        extend Cell<T> { fn num() -> int => it.n + 1
          fn same(o: T) -> bool => it === o }
        extend Animal { readonly fn look() -> int => n
          fn grow() { n++ }
          prop next: int => n + 1 }
        extend string { fn first3() -> string => slice(0..3)
          fn isLong() -> bool => byteLength > 3 && this.byteLength > 2
          static fn hello() -> string => "hello"
          fn chain() -> string => first3().first3() }
        extend char { readonly fn isVowel() -> bool => this == 'a' || this == 'e' }
        extend int { readonly fn times(f: fn(int)) { for i in 0..this { f(i) } }
          static fn max2(a: int, b: int) -> int => a > b ? a : b
          readonly fn clampTo(lo: int, hi: int) -> int => this < lo ? lo : this > hi ? hi : this }
        extend int[3] { fn sum3() -> int => this[0] + this[1] + this[2]
          fn set0(x: int) { this[0] = x } }
        extend Set<string> { fn addBoth(a: string, b: string) { add(a); add(b) } }
        extend Map<K, V> { fn count2() -> int => length
          fn getOr(k: K, d: V) -> V => get(k) ?? d }
        fn g<T: Animal>(x: T) -> int { x.grow(); return x.look() + x.next }
        public fn run() -> int {
            print(Cell(Cat()).num())
            let c = Cat()
            print(Cell(c).same(c))
            print(g(c))
            let r: readonly Animal = c
            print(r.look())
            print("abcdef".chain())
            print("abcdef".isLong())
            print(string.hello())
            print('a'.isVowel())
            3.times(i => print(i))
            print(int.max2(3, 8))
            print((-4).clampTo(0, 5))
            var a: int[3] = [1, 2, 3]
            a.set0(10)
            print(a.sum3())
            let s: Set<string> = Set<string>()
            s.addBoth("a", "b")
            print(s.length)
            let m: Map<string, int> = ["a": 1]
            print(m.count2())
            print(m.getOr("zz", 8))
            print(m.getOr("a", 8))
            let n: string? = null
            print(n?.first3() ?? "none")
            return 1
        }
        """));

    [Fact]
    public void ReferencesAreCountedAndExceptionsPass() => Assert.Equal("rxy x y rxy get rxy b2a1 a1b2! a1b2! sr qpk two2 a1b2!a1b2! a1b2!a1b2!", Run("""
        class Node { public var s: string
          public var kids: List<Node> = []
          public constructor(s: string) { this.s = s } }
        extend Node { fn all(f: fn(Node)) { f(this); for k in kids { k.all(f) } }
          fn adder() -> fn(string) => (t: string) => { s += t; this.kids.add(Node(t)) }
          fn boom() -> int { throw Exception(s) }
          prop bad: string { get { throw Exception("get " + s) } } }
        struct V { public var a: string
          public var b: string }
        extend V { fn swap() { let t = a; a = b; b = t }
          fn fail() { a = "changed"; throw Exception("f") }
          readonly fn both() -> string => a + b
          prop joined: string { get => a + b set { a = value; b = value } } }
        extend List<V> { fn swapAll() { for i in 0..length { this[i].swap() } } }
        extend (string, int) { readonly fn show() -> string => this.0
          fn put(s: string) { this.0 = s } }
        fn mod(ref v: V) { v.swap(); v.joined += "!" }
        public fn run() -> int {
            let n = Node("r")
            let add = n.adder()
            add("x"); add("y")
            n.all(k => print(k.s))
            try { _ = n.boom() } catch e: Exception { print(e.message) }
            try { print(n.bad) } catch e: Exception { print(e.message) }
            var v = V("a" + "1", "b" + "2")
            v.swap()
            print(v.both())
            mod(ref v)
            print(v.a)
            try { v.fail() } catch e: Exception { print(v.a) }
            let l: List<V> = [V("p", "q"), V("r", "s")]
            l.swapAll()
            print(l[1].both())
            l[0].joined += "k"
            print(l[0].b)
            var t = ("one", 1)
            t.put("two" + "2")
            print(t.show())
            let g = v.both
            v.swap()
            print(g())
            let w: readonly V = v
            print(w.both())
            return 1
        }
        """));

    [Fact]
    public void EnumsAndVirtualMethods() => Assert.Equal("b true true 5 6 true 20", Run("""
        enum Kind { a, b
          static fn first() -> Kind => .a }
        enum Res { ok(v: int), bad }
        [Flags] enum Fl { x = 1, y = 2 }
        extend Kind { static fn last() -> Kind => .b
          static fn only() -> Kind => b
          readonly fn isLast() -> bool => this == .b
          readonly fn viaFirst() -> bool => this == first() }
        extend Res { readonly fn orZero() -> int => match this { case .ok(v) => v
         case .bad => 0 }
          operator int(r: Res) => r.orZero() }
        extend Fl { readonly fn hasX() -> bool => this.has(.x) }
        class Base { public virtual fn v() -> int => 1 }
        class Der: Base { public override fn v() -> int => 2
          public fn t() -> int => super.v() }
        extend Base { fn vv() -> int => v() * 10 }
        public fn run() -> int {
            print(Kind.last())
            print(Kind.only().isLast())
            print(Kind.a.viaFirst())
            print(Res.ok(5).orZero())
            print(int(Res.ok(6)))
            print((Fl.x | Fl.y).hasX())
            print(Der().vv())
            return 1
        }
        """));

    /// <summary>Generic code uses what its definition chose, whatever the actual types have.</summary>
    [Fact]
    public void InstancesUseWhatTheDefinitionChose() => Assert.Equal("66 66 6666 6666 66 66 11 15", Run("""
        interface Shape { fn area() -> int }
        struct Dot: Shape { public var n: int
         public fn area() -> int => n
         public fn dbl() -> int => 100
         public prop two: int => 100
         public prop cb: fn() -> int => () => 7 }
        struct Bx<T> { public var v: T }
        extend Shape { prop cb: fn() -> int => () => 5
         fn dbl() -> int => 1
         prop two: int => 1 }
        extend List<int> { fn kind() -> int => 5
         prop pk: int => 5 }
        extend List<T> { fn kind() -> int => 6
         prop pk: int => 6 }
        extend Bx<int> { readonly fn k() -> int => 5
         prop p: int => 5
         prop this[i: int]: int => 5
         static fn s() -> int => 5
         static prop sp: int => 5 }
        extend Bx<T> { readonly fn k() -> int => 6
         prop p: int => 6
         prop this[i: int]: int => 6
         static fn s() -> int => 6
         static prop sp: int => 6 }
        fn g<T>(l: List<T>) -> int => l.kind() * 10 + l.pk
        fn h<T>(b: Bx<T>) -> int { var c = b; let f = c.k; return c.k() * 1000 + c.p * 100 + c[0] * 10 + f() }
        fn st<T>(b: Bx<T>) -> int => Bx<T>.s() * 10 + Bx<T>.sp
        fn sh<T: Shape>(x: T) -> int => x.dbl() * 10 + x.two
        fn cb<T: Shape>(x: T) -> int => x.cb() + 10
        public fn run() -> int {
          let a: List<int> = [1]
          let b: List<string> = ["a"]
          print(g(a))
          print(g(b))
          print(h(Bx(1)))
          print(h(Bx("a")))
          print(st(Bx(1)))
          print(st(Bx("a")))
          print(sh(Dot(3)))
          print(cb(Dot(3)))
          return 1
        }
        """));

    [Fact]
    public void MembersOfTheLanguageAlone() => Assert.Equal("9 2 false 16 40 3 93", Run("""
        extend List<int> { fn a() -> int { let f = () => length + (first ?? 0); add(9); return f() }
         fn b() -> string => $"{length} {isEmpty}"
         fn c() -> int { var t = 0; for i in 0..length { t += this[i] }; return t }
         fn d() -> int { let length = 40; return length }
         fn e(first: int) -> int => first }
        extend (a: int, b: int) { readonly fn s() -> int => a * 10 + b
         fn z() { a = 9; b += 1 } }
        extend string { fn t() -> int => byteLength }
        public fn run() -> int {
          let l: List<int> = [7]
          print(l.a())
          print(l.b())
          print(l.c())
          print(l.d())
          print(l.e(3))
          var p = (a: 1, b: 2)
          p.z()
          print(p.s())
          return 1 }
        """));

    [Fact]
    public void TuplesWithOtherNamesAreExtendedApart() => Assert.Equal("1 4 1 1 1", Run("""
        extend int { readonly fn a() -> int => 1 }
        extend int { readonly fn b() -> int => a() }
        extend (x: int, y: int) { fn mv() { (x, y) = (y, x) } }
        extend (x: int, y: int) { fn mv2() { mv() } }
        extend (a: int, b: int) { readonly fn q() -> int => a }
        public fn run() -> int { print(1.b()); var t = (3, 4); t.mv2(); print(t.0); let u = (x: 1, y: 2); print(u.x); print((1, 2).q()); let w = (a: 1, b: 2); print(w.q()); return 1 }
        """));

    [Theory]
    [InlineData("class C { }\nextend C { var x = 1 }", "TH2172")]
    [InlineData("class C { }\nextend C { constructor() { } }", "TH2172")]
    [InlineData("class C { }\nextend C { event e() }", "TH2172")]
    [InlineData("class C { }\nextend C { prop p: int { get => field\n set => field = value } }", "TH2172")]
    [InlineData("class C { }\nextend C { operator +(a: C, b: C) -> C => a }", "TH2172")]
    [InlineData("class C { }\nextend C { implicit operator int(c: C) => 1 }", "TH2172")]
    [InlineData("class C { }\nextend C { virtual fn v() { } }", "TH2035")]
    [InlineData("class C { }\nextend C { protected fn v() { } }", "TH2035")]
    [InlineData("class C { }\npublic extend C { fn v() { } }", "TH2035")]
    [InlineData("class C { }\nextend C { fn v() { } }\nextend C { fn v() { } }", "TH2005")]
    [InlineData("class C { }\nextend C? { fn v() { } }", "TH2171")]
    [InlineData("class C { }\nextend readonly C { fn v() { } }", "TH2171")]
    [InlineData("extend T { fn v() { } }", "TH2001")]
    [InlineData("class C { private var p = 1 }\nextend C { fn v() -> int => p }", "TH2043")]
    [InlineData("class C { private var p = 1 }\nextend C { fn v() -> int => this.p }", "TH2043")]
    [InlineData("class C { protected var p = 1 }\nextend C { fn v() -> int => p }", "TH2103")]
    [InlineData("class C { }\nextend C { private fn v() { } }\nfn f(c: C) { c.v() }", "TH2043")]
    [InlineData("class C { }\nextend C { fn v() { } }\nfn f() { C.v() }", "TH2054")]
    [InlineData("class C { }\nextend C { static fn v() { } }\nfn f(c: C) { c.v() }", "TH2053")]
    [InlineData("class C { }\nextend C { fn v() { } }\nfn f(c: readonly C) { c.v() }", "TH2045")]
    [InlineData("struct S { }\nextend S { fn v() { } }\nfn f(s: S) { s.v() }", "TH2045")]
    [InlineData("class C { }\nextend C { fn v() { } }\nfn f(c: C?) { c.v() }", "TH2079")]
    [InlineData("extend List<T> { fn v() { } }\nextend List<U> { fn v() { } }\nfn f(l: List<int>) { l.v() }", "TH2022")]
    [InlineData("interface I { }\ninterface J { }\nclass C: I, J { }\nextend I { prop p: int => 1 }\nextend J { prop p: int => 2 }\nfn f(c: C) -> int => c.p", "TH2022")]
    [InlineData("interface I { }\ninterface J { }\nclass C: I, J { }\nextend I { prop this[i: int]: int => 1 }\nextend J { prop this[i: int]: int => 2 }\nfn f(c: C) -> int => c[0]", "TH2022")]
    [InlineData("class P<T> { }\nextend P<P<T>> { fn v() { } }\nfn f(p: P<int>) { p.v() }", "TH2042")]
    [InlineData("extend List<T> { fn v() { [this].v() } }\nfn f(l: List<int>) { l.v() }", "TH2157")]
    [InlineData("class C { }\nextend C { operator int(c: C) => 1 }\nfn f(c: C) -> int => c", "TH2008")]
    public void MistakesAreReported(string source, string code) => Assert.Contains(code, CompiledScript.Codes(source));

    /// <summary>The members of a type win over those of its extensions, also those of the language that are not built yet.</summary>
    [Theory]
    [InlineData("class C { fn v() -> int => 1 }\nextend C { fn v() -> int => 2 }")]
    [InlineData("class B { fn v() -> int => 1 }\nclass C: B { }\nextend C { fn v() -> int => 2 }")]
    [InlineData("class C { }\nextend C { fn hash() -> int => 2 }")]
    [InlineData("extend int { fn abs() -> int => 2 }")]
    [InlineData("extend List<T> { fn sum() -> int => 2 }")]
    [InlineData("extend Map<K, V> { fn get(a: int) -> int => 2 }")]
    public void AMemberOfTheTypeWinsWithAWarning(string source) => Assert.Equal(["TH9011"], CompiledScript.Codes(source));

    [Fact]
    public void TheHiddenMemberIsNotCalled() => Assert.Equal("1 1", Run("""
        class C { public fn v() -> int => 1 }
        extend C { fn v() -> int => 2
          fn w() -> int => v() }
        public fn run() -> int {
            print(C().v())
            print(C().w())
            return 1
        }
        """));
}
