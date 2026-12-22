using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>The operators, the increments and the conversions that types define, and the references they take.</summary>
public sealed class OperatorTests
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
    public void OperatorsAreCallsOfTheirFunctions() => Assert.Equal(177, Run("""
        struct Money {
            let amount: i64
            operator +(a: Money, b: Money) -> Money => Money(a.amount + b.amount)
            operator *(a: Money, n: i64) -> Money => Money(a.amount * n)
            operator *(n: i64, a: Money) -> Money => Money(a.amount * n + 1)
            operator -(a: Money) -> Money => Money(-a.amount)
            operator -(a: Money, b: Money) -> Money => Money(a.amount - b.amount)
            operator <<(a: Money, n: int) -> Money => Money(a.amount << n)
        }
        struct Version {
            var major: int
            var minor: int
            operator ++(v: Version) -> Version => Version(v.major, v.minor + 1)
            operator prefix --(ref v: Version) -> Version { v.minor -= 1; return v }
            operator postfix --(ref v: Version) -> Version { let old = v; v.minor -= 1; return old }
        }
        class Vec {
            public var x: int
            constructor(x: int) { this.x = x }
            operator +(a: Vec, b: Vec) -> Vec => Vec(a.x + b.x)
            operator ++(a: Vec) -> Vec => Vec(a.x + 1)
            operator postfix --(ref a: Vec) { a.x -= 1 }
        }
        class Vec3: Vec { constructor(x: int): super(x) { } }
        enum Shape { Circle(r: int)
         Dot
         operator |(a: Shape, b: Shape) -> Shape => match a { case .Dot => b
         case .Circle(r) => .Circle(r + 1) } }
        class Holder { public var v: Version = Version(0, 5)
         public prop p: Version { get; set } = Version(0, 7)
         public var l: List<Version> = [Version(0, 1), Version(0, 2)] }
        public fn run() -> int {
            var m = Money(3) + Money(4) * 2 - -Money(1)
            m += Money(10)
            m *= 2
            m <<= 1
            let k = 2 * m
            return int(k.amount)
        }
        """));

    [Fact]
    public void IncrementsGiveTheOldOrTheNewValue() => Assert.Equal(57755, Run("""
        struct Money {
            let amount: i64
            operator +(a: Money, b: Money) -> Money => Money(a.amount + b.amount)
            operator *(a: Money, n: i64) -> Money => Money(a.amount * n)
            operator *(n: i64, a: Money) -> Money => Money(a.amount * n + 1)
            operator -(a: Money) -> Money => Money(-a.amount)
            operator -(a: Money, b: Money) -> Money => Money(a.amount - b.amount)
            operator <<(a: Money, n: int) -> Money => Money(a.amount << n)
        }
        struct Version {
            var major: int
            var minor: int
            operator ++(v: Version) -> Version => Version(v.major, v.minor + 1)
            operator prefix --(ref v: Version) -> Version { v.minor -= 1; return v }
            operator postfix --(ref v: Version) -> Version { let old = v; v.minor -= 1; return old }
        }
        class Vec {
            public var x: int
            constructor(x: int) { this.x = x }
            operator +(a: Vec, b: Vec) -> Vec => Vec(a.x + b.x)
            operator ++(a: Vec) -> Vec => Vec(a.x + 1)
            operator postfix --(ref a: Vec) { a.x -= 1 }
        }
        class Vec3: Vec { constructor(x: int): super(x) { } }
        enum Shape { Circle(r: int)
         Dot
         operator |(a: Shape, b: Shape) -> Shape => match a { case .Dot => b
         case .Circle(r) => .Circle(r + 1) } }
        class Holder { public var v: Version = Version(0, 5)
         public prop p: Version { get; set } = Version(0, 7)
         public var l: List<Version> = [Version(0, 1), Version(0, 2)] }
        public fn run() -> int {
            var v = Version(0, 5)
            let a = v++
            let b = ++v
            let c = v--
            let d = --v
            v++
            --v
            return a.minor * 10000 + b.minor * 1000 + c.minor * 100 + d.minor * 10 + v.minor
        }
        """));

    [Fact]
    public void IncrementsOfPropertiesItemsAndValues() => Assert.Equal(578623123, Run("""
        struct Money {
            let amount: i64
            operator +(a: Money, b: Money) -> Money => Money(a.amount + b.amount)
            operator *(a: Money, n: i64) -> Money => Money(a.amount * n)
            operator *(n: i64, a: Money) -> Money => Money(a.amount * n + 1)
            operator -(a: Money) -> Money => Money(-a.amount)
            operator -(a: Money, b: Money) -> Money => Money(a.amount - b.amount)
            operator <<(a: Money, n: int) -> Money => Money(a.amount << n)
        }
        struct Version {
            var major: int
            var minor: int
            operator ++(v: Version) -> Version => Version(v.major, v.minor + 1)
            operator prefix --(ref v: Version) -> Version { v.minor -= 1; return v }
            operator postfix --(ref v: Version) -> Version { let old = v; v.minor -= 1; return old }
        }
        class Vec {
            public var x: int
            constructor(x: int) { this.x = x }
            operator +(a: Vec, b: Vec) -> Vec => Vec(a.x + b.x)
            operator ++(a: Vec) -> Vec => Vec(a.x + 1)
            operator postfix --(ref a: Vec) { a.x -= 1 }
        }
        class Vec3: Vec { constructor(x: int): super(x) { } }
        enum Shape { Circle(r: int)
         Dot
         operator |(a: Shape, b: Shape) -> Shape => match a { case .Dot => b
         case .Circle(r) => .Circle(r + 1) } }
        class Holder { public var v: Version = Version(0, 5)
         public prop p: Version { get; set } = Version(0, 7)
         public var l: List<Version> = [Version(0, 1), Version(0, 2)] }
        public fn run() -> int {
            let h = Holder()
            var s = 0
            s = s * 10 + (h.v++).minor
            s = s * 10 + (h.p++).minor
            s = s * 10 + (h.p--).minor
            s = s * 10 + (--h.p).minor
            s = s * 10 + (h.l[1]++).minor
            s = s * 10 + (h.l[1]--).minor
            s = s * 10 + (--h.l[1]).minor
            h.l[0]++
            h.p++
            h.p--
            s = s * 10 + h.l[0].minor
            let m = ["a": Version(0, 3)]
            s = s * 10 + (m["a"]--).minor
            return s
        }
        """));

    [Fact]
    public void ClassesInheritOperatorsAndEnumsHaveThem() => Assert.Equal(377214, Run("""
        struct Money {
            let amount: i64
            operator +(a: Money, b: Money) -> Money => Money(a.amount + b.amount)
            operator *(a: Money, n: i64) -> Money => Money(a.amount * n)
            operator *(n: i64, a: Money) -> Money => Money(a.amount * n + 1)
            operator -(a: Money) -> Money => Money(-a.amount)
            operator -(a: Money, b: Money) -> Money => Money(a.amount - b.amount)
            operator <<(a: Money, n: int) -> Money => Money(a.amount << n)
        }
        struct Version {
            var major: int
            var minor: int
            operator ++(v: Version) -> Version => Version(v.major, v.minor + 1)
            operator prefix --(ref v: Version) -> Version { v.minor -= 1; return v }
            operator postfix --(ref v: Version) -> Version { let old = v; v.minor -= 1; return old }
        }
        class Vec {
            public var x: int
            constructor(x: int) { this.x = x }
            operator +(a: Vec, b: Vec) -> Vec => Vec(a.x + b.x)
            operator ++(a: Vec) -> Vec => Vec(a.x + 1)
            operator postfix --(ref a: Vec) { a.x -= 1 }
        }
        class Vec3: Vec { constructor(x: int): super(x) { } }
        enum Shape { Circle(r: int)
         Dot
         operator |(a: Shape, b: Shape) -> Shape => match a { case .Dot => b
         case .Circle(r) => .Circle(r + 1) } }
        class Holder { public var v: Version = Version(0, 5)
         public prop p: Version { get; set } = Version(0, 7)
         public var l: List<Version> = [Version(0, 1), Version(0, 2)] }
        public fn run() -> int {
            var v: Vec = Vec3(4)
            var s = 0
            if v is Vec3 { v += Vec(3) }
            let o = v++
            v--
            s = v.x * 10 + o.x
            let a = [Vec(1), Vec(2)]
            a[0]++
            a[1]--
            let q: Shape = .Dot | .Circle(3)
            let q2: Shape = q | .Dot
            let n = match q2 { case .Circle(r) => r
             case .Dot => 0 }
            let t = Vec3(1) + Vec3(2)
            return s * 1000 + a[0].x * 100 + a[1].x * 10 + n + t.x * 100000
        }
        """));

    [Fact]
    public void ConversionsInBothDirections() => Assert.Equal(461306, Run("""
        struct Money {
            let amount: i64
            operator +(a: Money, b: Money) -> Money => Money(a.amount + b.amount)
            operator *(a: Money, n: i64) -> Money => Money(a.amount * n)
            operator *(n: i64, a: Money) -> Money => Money(a.amount * n + 1)
            operator -(a: Money) -> Money => Money(-a.amount)
            operator -(a: Money, b: Money) -> Money => Money(a.amount - b.amount)
            operator <<(a: Money, n: int) -> Money => Money(a.amount << n)
        }
        struct Version {
            var major: int
            var minor: int
            operator ++(v: Version) -> Version => Version(v.major, v.minor + 1)
            operator prefix --(ref v: Version) -> Version { v.minor -= 1; return v }
            operator postfix --(ref v: Version) -> Version { let old = v; v.minor -= 1; return old }
        }
        class Vec {
            public var x: int
            constructor(x: int) { this.x = x }
            operator +(a: Vec, b: Vec) -> Vec => Vec(a.x + b.x)
            operator ++(a: Vec) -> Vec => Vec(a.x + 1)
            operator postfix --(ref a: Vec) { a.x -= 1 }
        }
        class Vec3: Vec { constructor(x: int): super(x) { } }
        enum Shape { Circle(r: int)
         Dot
         operator |(a: Shape, b: Shape) -> Shape => match a { case .Dot => b
         case .Circle(r) => .Circle(r + 1) } }
        class Holder { public var v: Version = Version(0, 5)
         public prop p: Version { get; set } = Version(0, 7)
         public var l: List<Version> = [Version(0, 1), Version(0, 2)] }
        struct Angle { let radians: float
         implicit operator float(a: Angle) => a.radians
         implicit operator Angle(r: float) => Angle(r)
         operator int(a: Angle) => int(a.radians) * 2
         operator string(a: Angle) => "angle" }
        struct Deg { let d: int
         operator Angle(d: Deg) => Angle(float(d.d) * 2.0)
         operator Deg(a: Angle) => Deg(int(a.radians) + 100)
         operator Vec(d: Deg) => Vec(d.d + 1) }
        fn half(x: float) -> float => x / 2.0
        fn pick(a: Angle) -> int => 1
        fn pick(a: float) -> int => 2
        fn turn(a: Angle) -> float => a.radians
        fn opt(a: float?) -> float => a ?? -1.0
        public fn run() -> int {
            let a = Angle(8.0)
            let b: float = a
            let c: Angle = 6.0
            var s = int(half(a)) * 10 + int(turn(6.0))
            s = s * 10 + pick(a)
            s = s * 100 + int(a)
            s = s * 10 + (string(a) == "angle" ? 5 : 0)
            s = s + int(Angle(Deg(3)).radians) + Deg(a).d + Vec(Deg(4)).x + int(opt(a))
            return s + int(b) + int(c.radians)
        }
        """));

    [Fact]
    public void GenericTypesHaveOperatorsAndConversions() => Assert.Equal(1122120, Run("""
        struct Money {
            let amount: i64
            operator +(a: Money, b: Money) -> Money => Money(a.amount + b.amount)
            operator *(a: Money, n: i64) -> Money => Money(a.amount * n)
            operator *(n: i64, a: Money) -> Money => Money(a.amount * n + 1)
            operator -(a: Money) -> Money => Money(-a.amount)
            operator -(a: Money, b: Money) -> Money => Money(a.amount - b.amount)
            operator <<(a: Money, n: int) -> Money => Money(a.amount << n)
        }
        struct Version {
            var major: int
            var minor: int
            operator ++(v: Version) -> Version => Version(v.major, v.minor + 1)
            operator prefix --(ref v: Version) -> Version { v.minor -= 1; return v }
            operator postfix --(ref v: Version) -> Version { let old = v; v.minor -= 1; return old }
        }
        class Vec {
            public var x: int
            constructor(x: int) { this.x = x }
            operator +(a: Vec, b: Vec) -> Vec => Vec(a.x + b.x)
            operator ++(a: Vec) -> Vec => Vec(a.x + 1)
            operator postfix --(ref a: Vec) { a.x -= 1 }
        }
        class Vec3: Vec { constructor(x: int): super(x) { } }
        enum Shape { Circle(r: int)
         Dot
         operator |(a: Shape, b: Shape) -> Shape => match a { case .Dot => b
         case .Circle(r) => .Circle(r + 1) } }
        class Holder { public var v: Version = Version(0, 5)
         public prop p: Version { get; set } = Version(0, 7)
         public var l: List<Version> = [Version(0, 1), Version(0, 2)] }
        struct Pair<T> { let a: T
         let b: T
         operator +(x: Pair<T>, y: Pair<T>) -> Pair<T> => Pair(x.a, y.b)
         operator +(x: Pair<T>, y: T) -> Pair<T> => Pair(x.a, y)
         operator ++(x: Pair<T>) -> Pair<T> => Pair(x.b, x.a)
         implicit operator T[](x: Pair<T>) => [x.a, x.b] }
        struct Wrap<T> { let v: T
         operator Pair<T>(w: Wrap<T>) => Pair(w.v, w.v) }
        fn mix<T>(p: Pair<T>, x: T) -> Pair<T> { var r = p + x
         r += p
         let o = r++
         return o + p }
        fn len<T>(xs: T[]) -> int => xs.length
        fn conv<T>(p: Pair<T>) -> T[] => p
        public fn run() -> int {
            let p = mix(Pair(1, 2), 7)
            let q = mix(Pair("a", "bc"), "xyz")
            let w = Pair(Wrap(5)).b + Pair<int>(Wrap(6)).a
            return p.a * 100 + p.b * 10 + (q.b == "xyz" ? 3 : 0) + conv(p).length * 1000 + conv(q).length * 10000 + w * 100000
        }
        """));

    [Fact]
    public void ACollectionMayGrowInsideAnOperator() => Assert.Equal(404060603, Run("""
        struct Cell { var x: int
         operator +(c: Cell, l: List<Row>) -> Cell { for i in 0..100 { l.add(Row([Cell(0), Cell(0)])) }
          return Cell(c.x + l.length) }
         operator postfix ++(ref c: Cell) -> int { c.x += 1
          grow()
          c.x += 1
          return c.x }
         operator --(c: Cell) -> Cell { grow()
          return Cell(c.x - 1) }
        }
        struct Row { var a: Cell[2] }
        let rows: List<Row> = [Row([Cell(1), Cell(2)])]
        fn grow() { for i in 0..100 { rows.add(Row([Cell(0), Cell(0)])) } }
        public fn run() -> int {
         rows[0].a[1] += rows
         let a = rows[0].a[1].x
         let r = rows[0].a[1]++
         let b = rows[0].a[1].x
         let o = rows[0].a[1]--
         --rows[0].a[1]
         rows[0].a[0]++
         let c = rows[0].a[1].x
         return a * 1000000 + r * 10000 + b * 100 + c + (o.x - b) + rows[0].a[0].x * 100000000 }
        """));

    [Fact]
    public void StackStructsHaveOperators() => Assert.Equal(67, Run("""
        stack struct View { let s: Span<int>
         operator +(v: View, n: int) -> View => View(v.s[n..])
         operator ++(v: View) -> View => View(v.s[1..]) }
        fn bad(v: View) -> View { var o = v
         { let xs = [1, 2, 3]
          o += 1
          o++ }
         return o }
        public fn run() -> int { let xs = [5, 6, 7, 8]
         var v = View(xs)
         v += 1
         let old = v++
         return old.s[0] * 10 + v.s[0] }
        """));

    [Fact]
    public void OperandsTakeTheTypeOfTheirParameter() => Assert.Equal(-13687798, Run("""
        struct Sig { let n: int
         operator +(s: Sig, f: fn(int) -> int) -> int => f(s.n)
         operator +(s: string, x: Sig) -> string => s + "!"
         operator <<(s: Sig, xs: int[]) -> int => xs.length + s.n
         operator *(in a: Sig, in b: Sig) -> Sig => Sig(a.n * b.n)
         operator ++(in a: Sig) -> Sig => Sig(a.n + 1) }
        class Acc { public prop v: Sig { get; set } = Sig(3)
         var w: Sig = Sig(4)
         static var t: Sig = Sig(5)
         fn go() -> int { w *= w
          t++
          let o = w++
          let f = () => w++
          let p = f()
          return w.n + t.n * 100 + o.n * 1000 + p.n * 100000 } }
        let g: Sig = Sig(2) * Sig(3)
        public fn run() -> int { let s = Sig(4)
         var l = Sig(1)
         let inc = () => { l++ }
         inc()
         inc()
         let a = Acc()
         a.v *= s
         var t = "a"
         t += s
         return (s + (x => x * 2)) + (s << [1, 2]) * 10 + l.n * 100 + a.v.n + g.n + (t == "a!" ? 1000 : 0) + Acc().go() * 10000 }
        """));

    [Fact]
    public void PlacesInsideItemsThatMove() => Assert.Equal(1699786338, Run("""
        struct Ve { var x: int
         operator +(a: Ve, b: int) -> Ve { rows.add(Row([Ve(9), Ve(9)], Ve(9)))
         rows.add(Row([Ve(9), Ve(9)], Ve(9)))
         rows.add(Row([Ve(9), Ve(9)], Ve(9)))
         return Ve(a.x + b + rows.length) }
         operator ++(a: Ve) -> Ve => a + 1
         operator prefix --(ref a: Ve) -> int { a = a + -1
         return a.x } }
        struct In { var v: Ve }
        struct Row { var a: Ve[2]
         var v: Ve
         fn bump() -> int { v += 1
          a[0] += 1
          let o = a[1]++
          --v
          return o.x } }
        let rows: List<Row> = [Row([Ve(1), Ve(2)], Ve(3))]
        struct Row2 { var a: In[2] }
        let rows2: List<Row2> = [Row2([In(Ve(1)), In(Ve(2))])]
        public fn run() -> int {
         rows[0].v += 1
         rows[0].v++
         let o = rows[0].v++
         let p = --rows[0].v
         var r = rows[0]
         let q = r.bump()
         rows2[0].a[1].v += 1
         let m = ["k": Ve(1)]
         m["k"] += 1
         let z = m["k"]++
         return ((((((((rows[0].v.x * 7 + o.x) * 7 + p) * 7 + q) * 7 + r.v.x) * 7 + r.a[0].x) * 7 + r.a[1].x) * 7 + rows2[0].a[1].v.x) * 7 + z.x) * 7 + m["k"].x }
        """));

    [Fact]
    public void ImplicitConversionsWhereAValueIsExpected() => Assert.Equal(6977, Run("""
        struct A { let n: int
         implicit operator B(a: A) => B(a.n + 1) }
        struct B { let n: int }
        struct C { let n: int
         implicit operator C(b: B) => C(b.n * 2)
         implicit operator C(k: int) => C(k + 100)
         implicit operator bool(c: C) => c.n > 0 }
        class An { public let n: int
         constructor(n: int) { this.n = n } }
        class Dog: An { constructor(n: int): super(n) { }
         implicit operator Dog(k: B) => Dog(k.n) }
        fn takeAn(a: Dog?) -> int => a == null ? -1 : a.n
        fn takeC(c: C) -> int => c.n
        fn two(a: C, b: C) -> int => a.n * b.n
        fn gen<T>(x: T, y: T) -> T => y
        fn ret(a: A) -> B { return a }
        fn all(params xs: Span<C>) -> int { var s = 0
         for x in xs { s += x.n }
         return s }
        public fn run() -> int {
         let a = A(1)
         var b: B = a
         b = A(5)
         let l: List<B> = [a, b, A(9)]
         l.add(A(4))
         let t: (B, C) = (a, 7)
         let c: C? = b
         let f: fn(A) -> B = x => x
         let cs: C = 5
         let d: Dog? = b
         let u: C = true ? 3 : 4
        if bool(cs) { b = f(a) }
         return b.n + l[0].n * 10 + l[2].n * 100 + l[3].n * 1000 + t.1.n + takeAn(b) + takeC(8) + two(b, 1) + ret(a).n + all(1, 2, b) + (c == null ? 0 : 7) + C(9).n + u.n + (d == null ? 0 : d.n) }
        """));

    [Fact]
    public void ConversionsOfEnumsAndAbstractClasses() => Assert.Equal(143803, Run("""
        struct Km { let v: float
         implicit operator Km(m: Mi) => Km(m.v * 2.0) }
        struct Mi { let v: float
         operator Mi(k: Km) => Mi(k.v / 2.0)
         implicit operator string(m: Mi) => "mi" }
        abstract class Sh { public abstract fn area() -> int
         implicit operator Sh(k: Km) => Sq(int(k.v)) }
        class Sq: Sh { let s: int
         constructor(s: int) { this.s = s }
         public override fn area() -> int => s * s }
        enum Lv: u8 { Lo
         Hi
         operator Lv(k: Km) => k.v > 5.0 ? .Hi : .Lo
         operator Km(l: Lv) => Km(float(int(l)) + 10.0) }
        enum Js { Num(v: float)
         Txt(s: string)
         Nul
         implicit operator Js(f: float) => .Num(f)
         implicit operator Js(s: string) => .Txt(s) }
        fn js(j: Js) -> int => match j { case .Num(v) => int(v)
         case .Txt(s) => 50
         case .Nul => 0 }
        public fn run() -> int {
         let k: Km = Mi(3.0)
         let m = Mi(k)
         let s: Sh = k
         let a = Sh(Km(2.0)).area()
         let l = Lv(k)
         let m2 = ["a": Js.Nul]
         m2["b"] = "x"
         m2["c"] = 4.0
         let arr: Js[] = [1.0, "z", .Nul]
         let x = Km(l).v
         return int(k.v) + int(m.v) * 10 + s.area() * 100 + a * 10000 + (l == .Hi ? 100000 : 0) + js("q") + js(2.5) + js(m2["b"]) + js(m2["c"]) + js(arr[1]) + int(x) }
        """));

    [Fact]
    public void GenericCodeKeepsWhatItsDefinitionChose() => Assert.Equal(180613, Run("""
        struct Pair<T> { let a: T
         let b: T }
        struct Wrap<T> { let v: T
         operator Pair<T>(w: Wrap<T>) => Pair(w.v, w.v)
         implicit operator T[](w: Wrap<T>) => [w.v]
         implicit operator Box<T>(w: Wrap<T>) => Box(w)
         operator +(a: Wrap<T>, b: T) -> Wrap<T> => Wrap(b)
         operator prefix ++(ref a: Wrap<T>) -> T => a.v
         operator postfix ++(ref a: Wrap<T>) -> T { let o = a.v
          a = a + o
          return o } }
        struct Box<T> { let w: Wrap<T> }
        class Mon { public let c: int
         constructor(c: int) { this.c = c }
         operator +(a: Mon, b: Mon) -> Mon => Mon(a.c + b.c)
         operator <<(a: Mon, b: int) -> Mon => Mon(a.c << b) }
        class Eur: Mon { constructor(c: int): super(c) { } }
        fn add<T: Mon>(a: T, b: T) -> int { let r = a + b
         let s = r << 1
         return s.c }
        fn go<T>(x: T) -> T { let w = Wrap(x)
         let p = Pair(w)
         let p2 = Pair<T>(w)
         let xs: T[] = w
         let b: Box<T> = w
         var q = w + x
         q += p.a
         let i = q++
         let j = ++q
         let ys = [w]
         let k = ys[0]++
         ys[0] += j
         return true ? xs[0] : p2.b }
        public fn run() -> int {
         let s = go("ab")
         return go(3) + (s == "ab" ? 10 : 0) + add(Mon(1), Mon(2)) * 100 + add(Eur(4), Eur(5)) * 10000 }
        """));

    [Fact]
    public void IncrementsThroughReferences() => Assert.Equal(780443, Run("""
        enum E { A
         B(n: int)
         static fn mk() -> E => .A
         operator +(a: E, b: E) -> E => match a { case .B(x) => .B(x + 1)
          case .A => b } 
         operator ++(e: E) -> E => e + .B(5) }
        class N { public var e: E = .A
         public let f: Map<string, E> = ["x": .A]
         operator prefix ++(ref n: N) -> int { n.e++
          return 3 } 
         operator postfix ++(ref n: N) -> N { let o = n
          n = N()
          n.e = .B(77)
          return o } }
        fn val(e: E) -> int => match e { case .A => 0
         case .B(n) => n }
        fn by(ref n: N, ref e: E) -> int { n++
         ++n
         e++
         e += .A
         return val(n.e) * 100 + val(e) }
        public fn run() -> int {
         var n = N()
         let old = n++
         let z = ++n
         var e = E.A
         e += .B(1)
         e = e + .A
         n.f["x"]++
         n.f["x"] += .A
         let r = by(ref n, ref e)
         for ref q in [e] { q++ }
         return val(old.e) + z + val(e) * 10 + r * 100 + val(n.f["x"]) * 1000000 }
        """));

    [Fact]
    public void NumbersAdaptToTheParametersOfOperators() => Assert.Equal(10128040, Run("""
        struct V { let x: float
         let y: float
         operator +(a: V, b: V) -> V => V(a.x + b.x, a.y + b.y)
         operator *(a: V, k: float) -> V => V(a.x * k, a.y * k)
         operator *(k: float, a: V) -> V => a * k
         operator /(a: V, k: float) -> V => V(a.x / k, a.y / k)
         operator %(a: V, k: int) -> V => a
         operator %(a: V, k: float) -> V => V(0.0, 0.0) }
        public fn run() -> int {
         let a = V(1.0, 2.0)
         var b = 2 * a + a * 3 + (a + a) / 2
         b += a * 2.0
         b *= 0.5
         let c = a % 3
         let n: V? = a
         var t = 0
         if n != null { t = int((n + a).x) }
         let xs = [a, b]
         for i in 0..2 { xs[i] += a
          xs[i] *= 2 }
         return int(b.x * 10.0) + int(b.y * 10.0) * 100 + t * 10000 + int(c.x) * 100000 + int(xs[1].x) * 1000000 }
        """));

    [Fact]
    public void IncrementsInGenericCodeInsideFixedArrays() => Assert.Equal(9106414, Run("""
        struct Cell<T> { var x: T
         var n: int
         operator +(c: Cell<T>, y: T) -> Cell<T> => Cell(y, c.n + 1)
         operator ++(c: Cell<T>) -> Cell<T> => Cell(c.x, c.n + 10)
         operator postfix --(ref c: Cell<T>) -> int { c.n -= 1
          return c.n } }
        struct Row<T> { var a: Cell<T>[2] }
        fn go<T>(l: List<Row<T>>, v: T) -> int { l[0].a[1] += v
         let o = l[0].a[1]++
         let p = l[0].a[1]--
         l[0].a[0]--
         return o.n * 1000 + p * 100 + l[0].a[1].n + l[0].a[0].n * 100000 }
        public fn run() -> int { let l: List<Row<int>> = [Row([Cell(1, 2), Cell(3, 4)])]
         let r = go(l, 9)
         return r + l[0].a[1].x * 1000000 }
        """));

    [Fact]
    public void ReferencesToCapturedVariables() => Assert.Equal(1036, Run("""
        struct C { var x: int }
        fn set(ref c: C) { c.x += 1 }
        fn one(ref c: int) { c += 1 }
        fn see(in c: C) -> int => c.x
        class H { public var c: C = C(5) }
        public fn run() -> int {
         var c = C(1)
         var n = 0
         let h = H()
         let f = () => { set(ref c)
          one(ref n)
          one(ref c.x)
          set(ref h.c)
          n += see(in c)
          n += see(h.c) }
         f()
         return n * 100 + c.x * 10 + h.c.x }
        """));

    [Fact]
    public void ReferencesWhoseIndexBranches() => Assert.Equal(25, Run("""
        struct C { var x: int }
        fn set(ref c: C) { c.x += 1 }
        fn see(in c: C) -> int => c.x
        fn pick(k: int) -> int => k
        public fn run() -> int {
         let a: C[] = [C(1), C(2)]
         let b = true
         set(ref a[pick(b ? 1 : 0)])
         set(ref a[match b { case true => 1
          case false => 0 }])
         let f = () => { set(ref a[0])
          set(ref a[b ? 1 : 0]) }
         f()
         return a[0].x * 10 + see(in a[b ? 1 : 0]) }
        """));

    [Fact]
    public void ReferencesBeforeAnArgumentThatBranches() => Assert.Equal(5714234, Run("""
        struct C { var x: int }
        class H { public var c: C = C(5) }
        fn set(ref c: C, k: int) { c.x += k }
        fn see(in c: C, k: int) -> int => c.x * k
        fn mk(k: int) -> C => C(k)
        public fn run() -> int {
         let b = true
         var c = C(1)
         set(ref c, b ? 3 : 4)
         let a: C[] = [C(1), C(2)]
         var i = 0
         set(ref a[i], b ? (i = 1) + 1 : 4)
         var h = H()
         let old = h
         let s = see(in c, b ? 2 : 1) + see(mk(3), b ? 2 : 1)
         set(ref h.c, b ? other(ref h) : 1)
         return c.x + a[0].x * 10 + a[1].x * 100 + s * 1000 + old.c.x * 100000 + h.c.x * 1000000 }
        fn other(ref h: H) -> int { h = H()
         return 2 }
        """));

    /// <summary>The operators and conversions of a class are more, not instead of those of its parents.</summary>
    [Fact]
    public void AClassAddsToThoseOfItsParents() => Assert.Equal(7314, Run("""
        class A { public let n: int
         constructor(n: int) { this.n = n }
         operator +(a: A, b: A) -> int => a.n + b.n
         operator int(a: A) => a.n * 100
         implicit operator string(a: A) => "a" }
        class B: A { constructor(n: int): super(n) { }
         operator +(a: B, b: int) -> int => a.n + b + 10
         operator -(a: B, b: A) -> int => 1
         operator -(a: B, b: B) -> int => 3
         operator float(b: B) => 7000.0 }
        public fn run() -> int { let b = B(2)
         let s: string = b
         return (b + b) + (b + 1) - (b - b) + int(b) + int(float(b)) + (s == "a" ? 100 : 0) }
        """));

    /// <summary>What gives the object runs once, whatever changes in it.</summary>
    [Fact]
    public void ThePlaceOfAnIncrementIsReadOnce() => Assert.Equal(5261032, Run("""
        class H { public var x: int = 0 
         public var v: V = V(0) }
        struct V { let n: int
         operator ++(a: V) -> V => V(a.n + 1) 
         operator +(a: V, b: int) -> V => V(a.n + b)
         operator postfix --(ref a: V) -> int { a = V(a.n - 3)
          return 5 } }
        let h: H = H()
        var calls = 0
        fn get() -> H { calls += 1
         return h }
        public fn run() -> int { get().x++
         let a = get().x++
         let c1 = calls
         get().v++
         let b = get().v++
         get().v += 4
         let d = get().v--
         return c1 * 100000 + calls * 10000 + b.n * 1000 + h.v.n * 10 + h.x + d * 1000000 }
        """));

    /// <summary>Also when the object and the value branch, and in a struct of the object.</summary>
    [Fact]
    public void ThePlaceOfACompoundAssignmentIsReadOnce() => Assert.Equal(5534359, Run("""
        struct P { var a: int
         var b: int }
        class H { public var x: int = 1
         public var p: P = P(1, 2)
         public var o: int? = null
         public var next: H? = null }
        let h: H = H()
        var calls = 0
        fn get(k: int) -> H { calls += 1
         return h }
        public fn run() -> int { let c = true
         get(c ? 1 : 2).x += c ? 4 : 5
         get(1).p.b += 3
         get(1).p.a++
         let q = ++get(1).p.a
         let r = get(1).p.b--
         return calls * 1000000 + h.x * 100000 + h.p.a * 10000 + h.p.b * 1000 + q * 100 + r * 10 + 9 }
        """));

    /// <summary>In the order written, once, for every kind of place. Each check that fails is a bit of the result.</summary>
    [Fact]
    public void ThePlaceComesBeforeAValueThatBranches() => Assert.Equal(0, Run("""
        struct P { var a: int }
        class H { public var x: int = 1
         public var p: P = P(1)
         public var a: int[] = [1, 2, 3]
         public var m: Map<int, int> = [1: 1, 2: 2]
         public prop q: int { get => x
          set { x = value } }
         public prop this[i: int]: int { get => a[i]
          set { a[i] = value } } }
        let h: H = H()
        var log = 0
        fn get(k: int) -> H { log = log * 10 + k
         return h }
        fn at(k: int) -> int { log = log * 10 + k
         return 1 }
        fn v(k: int) -> int { log = log * 10 + k
         return 5 }
        fn took() -> int { let r = log
         log = 0
         return r }
        fn check(want: int, value: int, expected: int) -> int => took() == want && value == expected ? 0 : 1
        public fn run() -> int { let c = true
         var bad = 0
         get(1).x += c ? v(2) : 0
         bad += check(12, h.x, 6)
         get(1).p.a = c ? v(2) : 0
         bad = bad * 2 + check(12, h.p.a, 5)
         get(c ? 3 : 4).x = 9
         bad = bad * 2 + check(3, h.x, 9)
         get(1).q = c ? v(2) : 0
         bad = bad * 2 + check(12, h.x, 5)
         get(1).q += c ? v(2) : 0
         bad = bad * 2 + check(12, h.x, 10)
         get(1)[at(3)] += c ? v(2) : 0
         bad = bad * 2 + check(132, h.a[1], 7)
         get(1)[at(3)] = c ? v(2) : 0
         bad = bad * 2 + check(132, h.a[1], 5)
         get(1).a[at(3)] += c ? v(2) : 0
         bad = bad * 2 + check(132, h.a[1], 10)
         get(1).a[at(3)] = c ? v(2) : 0
         bad = bad * 2 + check(132, h.a[1], 5)
         let m = h.m
         m[at(3)] = c ? v(2) : 0
         bad = bad * 2 + check(32, h.m[1], 5)
         m[at(3)] += c ? v(2) : 0
         bad = bad * 2 + check(32, h.m[1], 10)
         let u = (get(1).q = c ? v(2) : 0)
         bad = bad * 2 + check(12, u, 5)
         get(1).x += v(2)
         bad = bad * 2 + check(12, h.x, 10)
         get(1).x = v(2)
         bad = bad * 2 + check(12, h.x, 5)
         get(1).q = v(2)
         bad = bad * 2 + check(12, h.x, 5)
         return bad }
        """));

    /// <summary>A key that is new, and an index that the calls of the value must not overwrite.</summary>
    [Fact]
    public void AValueThatBranchesGoesIntoAMapOrAnItem() => Assert.Equal(1955, Run("""
        struct P { var a: int }
        class H { public var x: int = 1
         public var p: P = P(1)
         public var a: int[] = [1, 2, 3]
         public var m: Map<int, int> = [1: 1, 2: 2]
         public prop q: int { get => x
          set { x = value } }
         public prop this[i: int]: int { get => a[i]
          set { a[i] = value } } }
        let h: H = H()
        var log = 0
        fn get(k: int) -> H { log = log * 10 + k
         return h }
        fn at(k: int) -> int { log = log * 10 + k
         return 1 }
        fn v(k: int) -> int { log = log * 10 + k
         return 5 }
        fn took() -> int { let r = log
         log = 0
         return r }
        fn check(want: int, value: int, expected: int) -> int => took() == want && value == expected ? 0 : 1
        public fn run() -> int { let c = true
         var bad = 0
         let m: Map<int, int> = [:]
         for i in 0..20 { m[i * 3] = c ? i : 0 }
         let l: List<P> = [P(0), P(0)]
         l[at(1)].a = c ? v(1) : 0
         l[0].a = match c { case true => v(1)
          case false => 0 }
         return m[57] * 100 + l[1].a * 10 + l[0].a }
        """));

    /// <summary>Each check that fails is a bit of the result.</summary>
    [Fact]
    public void AnIndexThatBranchesComesAfterItsArray() => Assert.Equal(0, Run("""
        var log = 0
        class H { public var x: int = 0
         public var a: int[] = [0, 0, 0] }
        var g = H()
        fn arr(k: int, a: int[]) -> int[] { log = log * 10 + k
         return a }
        fn lst(k: int, a: List<int>) -> List<int> { log = log * 10 + k
         return a }
        fn mp(k: int, a: Map<int, int>) -> Map<int, int> { log = log * 10 + k
         return a }
        fn f(k: int) -> int { log = log * 10 + k
         return 1 }
        fn swap() -> int { g = H()
         return 5 }
        fn took() -> int { let r = log
         log = 0
         return r }
        public fn run() -> int { let c = true
         var bad = 0
         let a: int[] = [1, 2, 3]
         let l = [1, 2, 3]
         arr(1, a)[c ? f(2) : 0] += 1
         if took() != 12 { bad += 1 }
         arr(1, a)[c ? f(2) : 0] = f(3)
         if took() != 123 { bad += 2 }
         arr(1, a)[c ? f(2) : 0]++
         if took() != 12 { bad += 4 }
         arr(1, a)[c ? f(2) : 0] += c ? f(3) : 1
         if took() != 123 { bad += 8 }
         let old = g
         g.x = c ? swap() : 1
         if old.x != 5 { bad += 16 }
         let old2 = g
         g.x = swap()
         if old2.x != 5 { bad += 32 }
         let old3 = g
         g.x += c ? swap() : 1
         if old3.x != 5 { bad += 64 }
         let old4 = g
         g.a[1] = c ? swap() : 1
         if old4.a[1] != 5 { bad += 128 }
         var h = H()
         let old5 = h
         let re = () => { h = H()
          return 7 }
         h.x = c ? re() : 1
         if old5.x != 7 { bad += 256 }
         let old6 = h
         h.x = re()
         if old6.x != 7 { bad += 512 }
         arr(1, a)[c ? f(2) : 0]++
         if took() != 12 { bad += 1024 }
         arr(1, a)[c ? f(2) : 0] = c ? f(3) : 1
         if took() != 123 { bad += 2048 }
         return bad }
        """));

    /// <summary>Also with indexers and captured variables.</summary>
    [Fact]
    public void AnObjectIsReadBeforeWhatPutsAnotherInItsPlace() => Assert.Equal(0, Run("""
        var log = 0
        class H { public var x: int = 0
         public var a: int[] = [0, 0, 0]
         public prop this[i: int]: int { get => a[i]
          set { a[i] = value } } }
        var g = H()
        let gm: Map<int, int> = [0: 0, 1: 1]
        fn arr(k: int, a: int[]) -> int[] { log = log * 10 + k
         return a }
        fn get(k: int) -> H { log = log * 10 + k
         return g }
        fn f(k: int) -> int { log = log * 10 + k
         return 1 }
        fn swap() -> int { g = H()
         return 5 }
        fn took() -> int { let r = log
         log = 0
         return r }
        public fn run() -> int { let c = true
         var bad = 0
         let a: int[] = [1, 2, 3]
         arr(1, a)[c ? f(2) : 0] = 7
         if took() != 12 { bad += 1 }
         let z = arr(1, a)[c ? f(2) : 0]
         if took() != 12 || z != 7 { bad += 2 }
         get(1)[c ? f(2) : 0] += 1
         if took() != 12 { bad += 4 }
         get(1)[c ? f(2) : 0] = c ? f(3) : 1
         if took() != 123 { bad += 8 }
         get(1)[c ? f(2) : 0]++
         if took() != 12 { bad += 16 }
         get(1).a[c ? f(2) : 0] += c ? f(3) : 1
         if took() != 123 { bad += 32 }
         let old = g
         g.x += swap()
         if old.x != 5 { bad += 64 }
         var h = H()
         let old2 = h
         let re = () => { h = H()
          return 7 }
         h.x += c ? re() : 1
         if old2.x != 7 { bad += 128 }
         let old3 = g
         g.a[1] += c ? swap() : 1
         if old3.a[1] != 5 { bad += 256 }
         let old4 = g
         g.a[c ? swap() - 4 : 0] = 9
         if old4.a[1] != 9 { bad += 512 }
         let old5 = g
         g[1] += c ? swap() : 1
         if old5.a[1] != 5 { bad += 1024 }
         return bad }
        """));

    private const string Types = """

        struct M { let n: i64
         operator +(a: M, b: M) -> M => a
         implicit operator float(m: M) => 1.0 }
        struct N { let n: i64
         implicit operator float(m: N) => 1.0
         implicit operator M(n: N) => M(n.n) }
        class P { }
        class Q: P { }
        interface I { }
        class K: I { }
        """;

    [Theory]
    [InlineData("operator ==(a: S, b: S) -> bool => true", "TH2167")]
    [InlineData("operator !=(a: S, b: S) -> bool => true", "TH2167")]
    [InlineData("operator <(a: S, b: S) -> bool => true", "TH2167")]
    [InlineData("operator >=(a: S, b: S) -> bool => true", "TH2167")]
    [InlineData("operator !(a: S) -> S => a", "TH2167")]
    [InlineData("operator +(a: S) -> S => a", "TH2167")]
    [InlineData("operator -(a: S, b: S, c: S) -> S => a", "TH2167")]
    [InlineData("operator ~(a: S, b: S) -> S => a", "TH2167")]
    [InlineData("operator *(a: int, b: int) -> int => a", "TH2167")]
    [InlineData("operator *(a: S?, b: int) -> int => b", "TH2167")]
    [InlineData("operator -(a: S, b: S) { }", "TH2167")]
    [InlineData("operator ++(a: S) -> int => 1", "TH2167")]
    [InlineData("operator prefix ++(a: S) -> S => a", "TH2167")]
    [InlineData("operator postfix --(ref a: int) -> int => a", "TH2167")]
    [InlineData("operator prefix +(a: S, b: S) -> S => a", "TH2167")]
    [InlineData("operator %(ref a: S, b: S) -> S => a", "TH2167")]
    [InlineData("operator /(a: S, b: int = 2) -> S => a", "TH2167")]
    [InlineData("operator &(a: S, b: S) -> S", "TH2036")]
    [InlineData("static operator |(a: S, b: S) -> S => a", "TH2035")]
    [InlineData("implicit operator |(a: S, b: S) -> S => a", "TH2035")]
    [InlineData("operator ^(a: S, b: S) -> S => a\n operator ^(a: S, b: S) -> S => b", "TH2005")]
    [InlineData("operator S(x: i64) => S(x)", "TH2168")]
    [InlineData("operator int(x: S, y: S) => 1", "TH2168")]
    [InlineData("operator int(x: string) => 1", "TH2168")]
    [InlineData("operator S?(x: string) => null", "TH2168")]
    [InlineData("operator int(x: S?) => 1", "TH2168")]
    [InlineData("operator int(ref x: S) => 1", "TH2168")]
    [InlineData("operator List<int>(m: S) => [1]", "TH2001")]
    [InlineData("operator int[](m: S) => [1]", "TH2168")]
    [InlineData("implicit operator S(m: S) => m", "TH2168")]
    [InlineData("implicit operator I(m: S) => K()", "TH2168 TH9009")]
    [InlineData("implicit operator K(m: S) => K()", "TH9009")]
    [InlineData("implicit operator int(m: S) { if m.n > 1 { throw Exception(\"x\") }\n return 1 }", "TH9008")]
    [InlineData("operator int(m: S) { if m.n > 1 { throw Exception(\"x\") }\n return 1 }", "")]
    [InlineData("operator int(m: S) => 1\n operator int(m: S) => 2", "TH2005")]
    [InlineData("operator int(m: S) => 1\n operator u8(m: S) => 2\n implicit operator S(x: i64) => S(x)", "")]
    public void DeclarationsAreChecked(string member, string codes) =>
        Assert.Equal(codes, string.Join(' ', CompiledScript.Codes($"struct S {{ let n: i64\n {member} }}" + Types)));

    [Theory]
    [InlineData("readonly struct R { let a: int\n operator prefix ++(ref r: R) -> R => r }", "TH2167")]
    [InlineData("readonly struct R { let a: int\n operator ++(r: R) -> R => r }", "")]
    [InlineData("interface J { operator +(a: J, b: J) -> J => a }", "TH2093")]
    [InlineData("[Flags] enum F { A, B\n operator |(a: F, b: F) -> F => a }", "TH2167")]
    [InlineData("enum E { A, B\n operator int(e: E) => 3 }", "TH2168")]
    [InlineData("class R: P { operator R(p: P) => R() }", "TH2168")]
    [InlineData("class R: I { operator I(p: R) => p }", "TH2168")]
    public void TypesLimitWhatTheyDeclare(string source, string codes) => Assert.Equal(codes, string.Join(' ', CompiledScript.Codes(source + Types)));

    [Theory]
    [InlineData("let a = m - m", "TH2010")]
    [InlineData("let a = m + 1", "TH2010")]
    [InlineData("let a = -m", "TH2012")]
    [InlineData("let a = ~m", "TH2012")]
    [InlineData("var a = m; a++", "TH2012")]
    [InlineData("var a = m; a += 1.0", "TH2010")]
    [InlineData("m += m", "TH2017")]
    [InlineData("m + m", "TH9003")]
    [InlineData("let a = n + n", "TH2010")]
    [InlineData("let a = n + m", "")]
    [InlineData("let a: M = n", "")]
    [InlineData("let a: M? = n", "")]
    [InlineData("let a: float? = n", "")]
    [InlineData("let a: string = n", "TH2008")]
    [InlineData("let a: int = n", "TH2008")]
    [InlineData("let a = float(n) + float(m)", "")]
    [InlineData("let a = u8(n)", "TH2009")]
    [InlineData("let a = m + 1.0", "TH2010")]
    [InlineData("let o: N? = n; let a: M? = o", "TH2008")]
    [InlineData("var a = n; r(ref a)", "TH2008")]
    [InlineData("two(n)", "TH2022")]
    [InlineData("one(n)", "")]
    [InlineData("if n { }", "TH2013")]
    [InlineData("let a = n as M", "TH2101")]
    [InlineData("let l: List<N> = [n]; let a: List<M> = l", "TH2008")]
    [InlineData("let l: List<M> = [n, m]", "")]
    public void UsesAreChecked(string body, string codes) => Assert.Equal(codes, string.Join(' ', CompiledScript.Codes(
        $"fn two(x: M) {{ }}\nfn two(x: float) {{ }}\nfn one(x: N) {{ }}\nfn one(x: float) {{ }}\nfn r(ref x: M) {{ }}\nfn f(m: M, n: N) {{ {body} }}" + Types)));

    /// <summary>A conversion that goes on to another, or two that are as good, is an error where it is used.</summary>
    [Theory]
    [InlineData("struct A { implicit operator B(a: A) => B() }\nstruct B { implicit operator C(b: B) => C() }\nstruct C { }\nfn f(a: A) { let c: C = a }", "TH2008")]
    [InlineData("struct A { implicit operator B(a: A) => B() }\nstruct B { implicit operator B(a: A) => B() }\nfn f(a: A) { let b: B = a }", "TH2022")]
    [InlineData("struct A { operator B(a: A) => B() }\nstruct B { operator B(a: A) => B() }\nfn f(a: A) { let b = B(a) }", "TH2022")]
    [InlineData("struct A { operator B(a: A) => B() }\nstruct B { }\nfn f(a: A) { let b: B = a }", "TH2008")]
    public void ConversionsDoNotChain(string source, string code) => Assert.Equal([code], CompiledScript.Codes(source));

    /// <summary>An operator is a call and nothing else: the same instructions as with a function.</summary>
    [Fact]
    public void AnOperatorCostsWhatItsFunctionDoes()
    {
        const string Program = "struct V { let x: float\n let y: float\n operator +(a: V, b: V) -> V => V(a.x + b.x, a.y + b.y)\n static fn add(a: V, b: V) -> V => V(a.x + b.x, a.y + b.y) }\n";
        Assert.Equal(Count("V.add(v, w)"), Count("v + w"));

        static int Count(string sum) => CompiledScript.Disassemble(Program + $"public fn run() -> int {{ var v = V(1.0, 2.0)\n let w = V(3.0, 4.0)\n v = {sum}\n return int(v.y) }}")
            .Split('\n').Count(l => l.StartsWith("     ", StringComparison.Ordinal));
    }
}
