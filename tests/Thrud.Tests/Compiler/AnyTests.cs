using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>The type <c>any</c>, which holds a value of any type, and equality between values of different types.</summary>
public sealed class AnyTests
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
    public void EveryTypeIsHeldAndFoundAgain() => Assert.Equal("int 1 f64 2.5 string hi bool true char c Vec 1 2.5 Barrel 7 Color Blue Hit Of(n: 3) tuple 1 z fixed 3 list 2 list 0 fn 20 Orc 3 Boss 3 null ? 1 2.5 hi true c Vec(x: 1, y: 2.5) Barrel(n: 7) Blue Of(n: 3) (1, z) [1, 2, 3] List<int> List<int> fn(int) -> int Orc boss null 3 map 1", Run("""
        interface Damageable { fn hp() -> int }
        struct Barrel: Damageable { var n: int
          public readonly fn hp() -> int => n }
        struct Vec { public var x: int
         public var y: float }
        enum Color { Red, Blue }
        enum Hit { Miss, Of(n: int) }
        class Orc { public var n = 3 }
        class Boss: Orc { override fn toString() -> string => "boss" }
        fn name(x: any?) -> string {
          if x is int i { return $"int {i}" }
          if x is f64 d { return $"f64 {d}" }
          if x is string s { return $"string {s}" }
          if x is bool b { return $"bool {b}" }
          if x is char c { return $"char {c}" }
          if x is Vec v { return $"Vec {v.x} {v.y}" }
          if x is Barrel b { return $"Barrel {b.hp()}" }
          if x is Color c { return $"Color {c}" }
          if x is Hit h { return $"Hit {h}" }
          if let t = x as (a: int, b: string) { return $"tuple {t.a} {t.b}" }
          if let f = x as (int[3]) { return $"fixed {f[2]}" }
          if x is int[] f { return $"array {f.length}" }
          if x is List<int> f { return $"list {f.length}" }
          if x is Map<int, bool> f { return $"map {f.length}" }
          if let f = x as (fn(int) -> int) { return $"fn {f(4)}" }
          if x is Boss b { return $"Boss {b.n}" }
          if x is Orc o { return $"Orc {o.n}" }
          if x == null { return "null" }
          return "?"
        }
        public fn run() -> int {
          let three: int[3] = [1, 2, 3]
          let hit: Hit = .Of(3)
          let k = 5
          let xs: List<any?> = [1, 2.5f64, "hi", true, 'c', Vec(x: 1, y: 2.5), Barrel(n: 7), Color.Blue, hit, (1, "z"), three, [1, 2], List<int>(), (x: int) => x * k, Orc(), Boss(), null, 3u8]
          for x in xs { print(name(x)) }
          for x in xs { print($"{x}") }
          var m: Map<int, bool> = [1: true]
          print(name(m))
          return 0
        }
        """));

    [Fact]
    public void EqualityThroughAny() => Assert.Equal("true false false true false true false true true false false true true true false false false true true false true false true false true false true true true false true true true false true true true false true true true true false true", Run("""
        class Orc { public var n = 3 }
        struct Meters { public var v: f64
          public fn equals(other: any) -> bool {
            if other is Feet f { return v == f.v * 0.5f64 }
            return other is Meters m && m.v == v }
          public fn hash() -> int => 1 }
        struct Feet { public var v: f64 }
        fn same(a: any, b: any) -> bool => a == b
        fn sameN(a: any?, b: any?) -> bool => a == b
        public fn run() -> int {
          let o = Orc()
          print($"{same(1, 1)} {same(1, 2)} {same(1, 1i64)} {same("a", "a")} {same("a", "b")} {same(o, o)} {same(o, Orc())} {same((1, 2), (1, 2))}")
          print($"{sameN(null, null)} {sameN(null, 1)} {sameN(1, null)} {sameN(1.5, 1.5)}")
          let x: any = 5
          print($"{x == 5} {5 == x} {x == 6} {x != 5} {x == "a"} {x.equals(5)} {5.equals(x)} {x == 5i64}")
          let m = Meters(v: 1.0f64); let f = Feet(v: 2.0f64)
          print($"{m == f} {m != f} {m.equals(f)} {f == m} {same(m, f)} {same(f, m)} {m == m} {m.equals(m)}")
          let y: any = m
          print($"{y == f} {f == y} {m == y} {y == m}")
          let nn: int? = 5
          let n0: int? = null
          let z: any? = null
          print($"{x == nn} {x == n0} {z == n0} {nn == x} {n0 == z} {z == nn}")
          print($"{x.hash() == 5.hash()} {"a".hash() == same2("a")}")
          var set: Set<any> = [1, "a", 1.5, (1, 2)]
          print($"{set.contains(1)} {set.contains("a")} {set.contains(2)} {set.contains((1, 2))}")
          return 0
        }
        fn same2(x: any) -> int => x.hash()
        """));

    [Fact]
    public void CastsMatchesAndCollections() => Assert.Equal("5 null 5 hey hey 1 true 3 hey! null null 7 s List<int> 3 cast cast 1 two Orc 2 1 x b ref[]", Run("""
        class Orc { public var n = 3 }
        class Goblin { }
        struct P { public var a: int }
        public fn run() -> int {
          let x: any = 5
          print($"{x as int} {x as string} {x as! int}")
          let s: any = "hey"
          print($"{s as string} {s as! string}")
          let t: any = (1, "q")
          print($"{(t as! (a: int, b: string)).a} {(t as (a: int, b: string)) != null}")
          let r = match s {
            case is int n => n
            case is string v => v.byteLength
            case _ => -1
          }
          print($"{r}")
          if s is string { print(s + "!") }
          let q: any? = null
          print($"{q as int} {q as string}")
          let back = 7 as! any
          print($"{back}")
          let up = "s" as! any
          print($"{up} {[1, 2] as! any}")
          let o: any = Orc()
          if o is Orc { print($"{o.n}") }
          try { let bad = o as! int
            print($"{bad}") } catch e: InvalidCastException { print("cast") }
          try { let bad = o as! string
            print($"{bad}") } catch e: InvalidCastException { print("cast") }
          let map: Map<string, any> = ["a": 1, "b": "two", "c": Orc()]
          print($"{map["a"]} {map["b"]} {map["c"]}")
          if map["a"] is int i { print($"{i + 1}") }
          let arr: any[] = [1, "x"]
          print($"{arr[0]} {arr[1]}")
          let strs: string[] = ["a", "b"]
          let view: readonly any[] = strs
          print($"{view[1]}")
          let strings: any = strs
          print($"{strings}")
          return 0
        }
        """));

    [Fact]
    public void GenericCodeVarianceAndExtensions() => Assert.Equal("1 a Orc (z, 1) (2, 1) null 4 4 true false 4 true false 4 false true 1 orc i64 any any abab 8 truetrue true false Box<any> true true", Run("""
        class Box<T> { public let item: T
         constructor(item: T) { this.item = item }
         public fn asAny() -> any? => item
         public fn has(x: any) -> bool => x == item }
        interface Source<out T> { fn get() -> T }
        class Orc: Source<string> { public fn get() -> string => "orc" }
        fn wrap<T>(x: T) -> any? => x
        fn pair<T>(x: T) -> any => (x, 1)
        fn all<T: class>(xs: List<any>) -> int { var n = 0
         for x in xs { if x is T { n += 1 } }
         return n }
        fn show(s: Source<any>) -> string => $"{s.get()}"
        fn over(x: any) -> string => "any"
        fn over(x: i64) -> string => "i64"
        extend any { public fn twice() -> string => $"{this}{this}" }
        extend int { public readonly fn twice() -> int => this * 2 }
        public fn run() -> int {
          print($"{wrap(1)} {wrap("a")} {wrap(Orc())} {pair("z")} {pair(2)}")
          let n: int? = null
          print($"{wrap(n)}")
          let b = Box<any>(4)
          print($"{b.item} {b.asAny()} {b.has(4)} {b.has("4")}")
          let c = Box<int>(4)
          print($"{c.asAny()} {c.has(4)} {c.has("4")}")
          let d = Box<string>("4")
          print($"{d.asAny()} {d.has(4)} {d.has("4")}")
          print($"{all<Orc>([Orc(), 1, "a"])}")
          print(show(Orc()))
          print($"{over(1)} {over("a")} {over(2.5)}")
          print($"{"ab".twice()} {4.twice()} {true.twice()}")
          let bb: any = b
          print($"{bb is Box<any>} {bb is Box<int>} {bb}")
          print($"{(pair("z") as (string, int)) != null} {pair("z") == ("z", 1)}")
          return 0
        }
        """));

    [Fact]
    public void EqualityWithOtherTypesIsInherited() => Assert.Equal("true true true true false true false true false false true false false true false true true true true false true true false true true one kay animal null", Run("""
        class Animal { public var id = 0
          constructor(id: int) { this.id = id }
          public override fn equals(other: any) -> bool => other is Animal a && a.id == id
          public override fn hash() -> int => id }
        class Dog: Animal { public var tag = 0
          constructor(id: int, tag: int): super(id) { this.tag = tag }
          public override fn equals(other: any) -> bool => other is Dog d && d.tag == tag && super.equals(other)
          public override fn hash() -> int => id + tag }
        class Cat: Animal { constructor(id: int): super(id) { } }
        class Plain { }
        class Sub: Plain { public override fn equals(other: any) -> bool => other is int
          public override fn hash() -> int => 1 }
        struct Id { public var n: int
          public fn equals(other: any) -> bool => other is int i && i == n
          public fn hash() -> int => n }
        fn eq<T>(a: T, b: T) -> bool => a == b
        fn test(a: Plain, b: int) -> bool => a == b
        fn animals(a: Animal?, b: Animal?) -> bool => a == b
        public fn run() -> int {
          let a = Animal(1); let d = Dog(1, 2); let c = Cat(1)
          print($"{a == a} {a == c} {c == a} {a == d} {d == a} {d == Dog(1, 2)} {d == Dog(1, 3)}")
          print($"{animals(null, null)} {animals(a, null)} {animals(null, a)} {animals(a, c)}")
          print($"{a == 5} {a.equals(5)} {a.equals(c)}")
          print($"{test(Plain(), 5)} {test(Sub(), 5)}")
          print($"{eq(Id(n: 1), Id(n: 1))} {eq(a, c)} {eq<any>(Id(n: 1), 1)} {eq<any>(1, Id(n: 1))} {eq<any>(a, c)}")
          print($"{Id(n: 3) == 3} {3 == Id(n: 3)} {Id(n: 3).equals(3)} {Id(n: 3) != 4}")
          let m: Map<any, string> = [1: "one", "k": "kay", a: "animal"]
          print($"{m[1]} {m["k"]} {m[c]} {m.get(2)}")
          return 0
        }
        """));

    [Fact]
    public void FieldsParametersAndFunctionValues() => Assert.Equal("x 2.5 true true S(a: 1, b: 2) A(v: q) true 1 i4 S2 no changed 1 s 5 null -1 5 <3> <z> 5 3 4 4 3 2 (1, b) true", Run("""
        class Orc { public var n = 1 }
        class Holder { public var v: any = 1
          public var o: any? = null }
        struct S { public var a: any
          public var b: int }
        enum E { A(v: any), B }
        fn ro(x: readonly any) -> string { if x is Orc o { return $"{o.n}" }
          if x is int i { return $"i{i}" }
          if x is S s { return $"S{s.b}" }
          return "no" }
        fn first(params xs: Span<any>) -> int => xs.length
        fn change(ref x: any) { x = "changed" }
        fn mk(b: bool) -> any => if b { 1 as! any } else { "s" }
        public fn run() -> int {
          let h = Holder(); h.v = "x"; h.o = 2.5
          print($"{h.v} {h.o}")
          let o = Orc();
          let s = S(a: 1, b: 2); let t = S(a: 1, b: 2)
          print($"{s == t} {s.hash() == t.hash()} {s}")
          let e: E = .A("q")
          print($"{e} {e == E.A("q")}")
          print($"{ro(o)} {ro(4)} {ro(s)} {ro("a")}")
          var x: any = 1; change(ref x)
          print($"{x} {mk(true)} {mk(false)}")
          x = 'c'; x = 5u64
          print($"{x as u64} {x as int} {(x as int) ?? -1} {x as! u64}")
          let f = (y: any) => $"<{y}>"
          print(f(3))
          let g: fn(any) -> string = f
          print(g("z"))
          let nn: any? = 4
          if nn is int v { print($"{v + 1}") }
          print($"{first(1, "a", 2.5)}")
          print($"{nn!} {nn ?? "d"}")
          let ar: any = [1, 2, 3] as! any
          if let q = ar as List<int> { print($"{q.length} {q[1]}") }
          let tup: (any, any) = (1, "b")
          print($"{tup} {tup == tup}")
          return 0
        }
        """));

    [Fact]
    public void TypeParametersAndInterfaces() => Assert.Equal("true false Orc true false 3 Bee(z: 1) bzz bzz bzz true true true true false", Run("""
        class Ex<T: class> { public fn test(x: any) -> bool => x is T
          public fn cast(x: any) -> string => $"{x as! T}"
          public fn pairOf(x: T) -> any => (x, x)
          public fn isPair(x: any) -> bool => (x as (T, T)) != null }
        class Orc { }
        class Elf { }
        fn box<T: struct>(x: T) -> any => x
        interface Speak { fn hi() -> string }
        struct Bee: Speak { var z: int
         public readonly fn hi() -> string => "bzz" }
        public fn run() -> int {
          let o = Orc()
          print($"{Ex<Orc>().test(o)} {Ex<Elf>().test(o)}")
          print($"{Ex<Orc>().cast(o)}")
          print($"{Ex<Orc>().isPair(Ex<Orc>().pairOf(o))} {Ex<Elf>().isPair(Ex<Orc>().pairOf(o))}")
          print($"{box(3)} {box(Bee(z: 1))}")
          let b: any = Bee(z: 1)
          if b is Speak s { print(s.hi()) }
          if let s = b as Speak { print(s.hi()) }
          print($"{(b as! Bee).hi()} {b is Bee}")
          let s: Speak = Bee(z: 1)
          let sa: any = s
          print($"{sa == s} {s == sa} {sa == Bee(z: 1)} {s == Bee(z: 2)}")
          return 0
        }
        """));

    [Fact]
    public void AnyIsEveryValueButNull() => Assert.Equal("true false true true false true false any 1 null 1", Run("""
        class Orc { }
        interface I { }
        fn t(x: any?) -> string => match x {
         case is any a => $"any {a}"
         case _ => "null" }
        public fn run() -> int {
          let o = Orc(); let x: any = 1 as! any; let n: any? = null; let on: Orc? = null
          print($"{x is any} {n is any} {o is any}")
          print($"{(x as any) != null} {(n as any) != null} {(o as any) != null} {(on as any) != null}")
          print($"{t(x)} {t(null)}")
          print($"{x as! any}")
          return 0
        }
        """));

    [Fact]
    public void NamesOfTuplesOrderAndText() => Assert.Equal("false true true #4 List<any> 3 4 2 false true true 4 true true", Run("""
        var g: bool = (1 as! any) == 7
        fn before(a: any) -> bool => a == 7
        struct Id { public var n: int
         public fn equals(other: any) -> bool => other is int
         public fn hash() -> int => n
         public fn toString() -> string => $"#{n}" }
        fn two(ref n: int) -> any { n += 1
         return n as! any }
        public fn run() -> int {
          print($"{g} {before(Id(1) as! any)} {before(7 as! any)}")
          let t: any = Id(4) as! any
          print($"{t} {[t]}")
          let pair: (a: int, b: int)[2] = [(1, 2), (3, 4)]
          let x: any = pair as! any
          let p = x as! ((a: int, b: int)[2])
          print($"{p[1].a}")
          if let q = x as ((a: int, b: int)[2]) { print($"{q[1].b}") }
          let y: any? = (a: 1, b: 2) as! any
          print($"{(y as! (a: int, b: int)).b}")
          var c = 0
          print($"{two(ref c) == two(ref c)} {two(ref c) == 3} {4 == two(ref c)} {c}")
          let r: any = x
          print($"{r === x} {r == x}")
          return 0
        }
        """));

    [Fact]
    public void UnrelatedClassesAndInterfaces() => Assert.Equal("true false true false true true false true false false", Run("""
        class A { public override fn equals(other: any) -> bool => other is B
         public override fn hash() -> int => 1 }
        class B { }
        interface K { }
        class C: K { public override fn equals(other: any) -> bool => other is int
         public override fn hash() -> int => 1 }
        struct P<T> { public var v: T }
        fn k(a: K, b: int) -> bool => a == b
        fn ks(a: K, b: string) -> bool => a == b
        fn pp<T>(a: P<T>, b: any) -> bool => a == b
        public fn run() -> int {
          let a = A(); let b = B()
          print($"{a == b} {a != b} {k(C(), 1)} {ks(C(), "a")}")
          print($"{pp(P(1), P(1) as! any)} {pp(P("a"), P("a") as! any)} {pp(P("a"), P(1) as! any)}")
          let an: A? = null
          let bn: B? = null
          print($"{an == bn} {a == bn} {an == b}")
          return 0
        }
        """));

    [Fact]
    public void EqualityOfClassesThatOnlyReplaceTheOneWithAny() => Assert.Equal("true true false true true false true false false true true false true true false false true false false true true true true true false false true true false true false 56 true true false", Run("""
        class Node { public var next: any? = null
         public var name = ""
         constructor(name: string) { this.name = name }
         public override fn equals(other: any) -> bool => other is Node n && n.name == name || other is string s && s == name
         public override fn hash() -> int => name.hash() }
        class Box<T> { public var v: T
         constructor(v: T) { this.v = v }
         public override fn equals(other: any) -> bool => other is Box<T> b && b.v == v
         public override fn hash() -> int => v.hash() }
        abstract class Sh { }
        class Sq: Sh { public var s = 0
         constructor(s: int) { this.s = s }
         public override fn equals(other: any) -> bool => other is Sq q && q.s == s
         public override fn hash() -> int => s }
        enum K { A(n: int), B
          public fn equals(other: any) -> bool => other is int i && this is .A(n) && n == i
          public fn hash() -> int => 0 }
        fn sh(a: Sh, b: Sh?) -> bool => a == b
        fn gen<T>(a: T, b: any) -> bool => a == b
        fn side(ref n: int, v: int) -> int { n = n * 10 + v
         return v }
        public fn run() -> int {
          let a = Node("x"); let n: Node? = Node("x"); let z: Node? = null
          print($"{a == n} {n == a} {z == a} {z == null} {a == "x"} {a == "y"} {n == "x"} {z == "x"} {"x" == a}")
          print($"{Box<int>(1) == Box<int>(1)} {Box<string>("a") == Box<string>("a")} {Box<string>("a") == Box<string>("b")} {Box<Node>(a) == Box<Node>(Node("x"))}")
          print($"{sh(Sq(1), Sq(1))} {sh(Sq(1), Sq(2))} {sh(Sq(1), null)}")
          print($"{K.A(3) == 3} {K.A(3) == 4} {K.B == 1} {K.A(3) == K.A(3)}")
          print($"{gen(1, 1)} {gen("a", "a")} {gen(a, "x")} {gen(a, Node("x"))} {gen(1.5, 1)} {gen<int?>(null, 1)} {gen<int?>(4, 4)}")
          var set: Set<Node> = [Node("q")]
          print($"{set.contains(Node("q"))} {set.contains(Node("r"))}")
          var o = 0
          let x: any = 5
          print($"{side(ref o, 5) == x} {x == side(ref o, 6)} {o}")
          let u: any = Node("x")
          print($"{u == "x"} {u == a} {u != a}")
          return 0
        }
        """));

    [Theory]
    [InlineData("class A: any { }", "TH2084")]
    [InlineData("fn f<T: any>(x: T) { }", "TH2161")]
    [InlineData("fn g<T: class>(x: T) { }\nfn f(a: any) { g(a) }", "TH2152")]
    [InlineData("fn f() -> any => null", "TH2008")]
    [InlineData("fn f(a: any?) -> any => a", "TH2008")]
    [InlineData("fn f(a: any) -> int => a", "TH2008")]
    [InlineData("fn f(s: Span<int>) -> any => s", "TH2008")]
    [InlineData("stack struct S { var s: Span<int> }\nfn f(s: S) -> any => s", "TH2008")]
    [InlineData("fn f<T>(x: T) -> any => x", "TH2008")]
    [InlineData("fn f(a: any) -> bool => a is string[]", "TH2001")]
    [InlineData("fn f(a: any) -> bool => a is List<string>", "TH2001")]
    [InlineData("fn f(a: any) -> bool => a is Map<int, string>", "TH2001")]
    [InlineData("fn f(a: any) -> bool => a is List<(int, string)>", "TH2001")]
    [InlineData("fn f(a: any) -> bool => a is int?", "TH2101")]
    [InlineData("fn f(a: any) -> int => a + 1", "TH2010")]
    [InlineData("fn f(a: any) -> bool => a < 2", "TH2010")]
    [InlineData("fn f(a: any) -> int => match a { case is int => 5 }", "TH2060")]
    [InlineData("struct S { var n: int\n implicit operator any(s: S) => 1 as! any }", "TH2168")]
    [InlineData("struct S { var n: int\n operator S(s: any) => S(1) }", "TH2168")]
    [InlineData("struct S { var n: int\n fn equals(other: any) -> bool => false }", "TH2170")]
    [InlineData("struct S { var n: int\n fn equals(other: any?) -> bool => false\n fn hash() -> int => 1 }", "TH2169")]
    [InlineData("class A { fn equals(other: any) -> bool => false\n override fn hash() -> int => 1 }", "TH2169")]
    [InlineData("fn f(a: i64, b: u64) -> bool => a == b", "TH2011")]
    [InlineData("fn f(a: Span<int>, b: any) -> bool => a == b", "TH2010")]
    [InlineData("fn f(a: (int, int), b: (int, string)) -> bool => a == b", "TH2010")]
    [InlineData("class A { }\nfn f(a: A, b: int) -> bool => a == b", "TH9012")]
    [InlineData("fn f(a: string?, b: int?) -> bool => a == b", "TH9012")]
    [InlineData("fn f(a: string, b: int) -> bool => a.equals(b)", "TH9012")]
    [InlineData("fn g<T>(x: T) -> bool => \"a\" == 1\nfn f() -> bool => g(1) && g(\"a\")", "TH9012")]
    public void MistakesAreReportedOnce(string source, string code) => Assert.Equal([code], CompiledScript.Codes(source));

    /// <summary>A copy to a new object is said where it is made, and not with <c>as!</c> nor for what is already a reference.</summary>
    [Theory]
    [InlineData("fn f() -> any => 1", 1)]
    [InlineData("fn f() -> any => 1 as! any", 0)]
    [InlineData("fn f() -> any => \"a\"", 0)]
    [InlineData("fn f(a: int[]) -> any => a", 0)]
    [InlineData("class C { }\nfn f(c: C?) -> any? => c", 0)]
    [InlineData("fn f(a: any) -> bool => a == 1", 0)]
    [InlineData("fn f(a: any) -> bool => 1 == a", 0)]
    [InlineData("struct S { fn equals(other: any) -> bool => true\n fn hash() -> int => 1 }\nfn f(a: any) -> bool => a == 1", 1)]
    public void CopiesGiveAWarning(string source, int count) => Assert.Equal(Enumerable.Repeat("TH9007", count), CompiledScript.Codes(source));

    [Fact]
    public void ComparingWithAValueMakesNoObject()
    {
        using var script = new CompiledScript("""
            public fn run(n: int) -> int {
                let x: any = 7 as! any
                var found = 0
                for i in 0..n { if x == i { found += 1 } }
                return found
            }
            """);
        Assert.Equal(1UL, script.Call("run", 1000));
    }
}
