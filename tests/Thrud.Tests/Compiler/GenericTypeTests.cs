using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Generic classes, structs, interfaces and enums: a copy for each value type, and code that all classes share,
/// which finds the actual types in the object.
/// </summary>
public class GenericTypeTests
{
    private const string Types = """

        interface Named { fn name() -> string }
        class Entity { var id: int = 1; constructor() { }; constructor(id: int) { this.id = id }; virtual fn power() -> int => id }
        class Enemy: Entity, Named { constructor() { }; constructor(id: int): super(id) { }; override fn power() -> int => id * 10
            fn name() -> string => "enemy" }
        class Item: Entity, Named { constructor() { }; constructor(id: int): super(id) { }; fn name() -> string => "item" }
        struct P { var x: int; var y: int }

        struct Pair<A, B> { var first: A; var second: B }
        class Box<T> { var item: T; constructor(item: T) { this.item = item }; fn get() -> T => item; fn put(x: T) { item = x } }
        class Node<T> { var value: T; var next: Node<T>? = null; constructor(value: T) { this.value = value } }
        class Stack<T> {
            var head: Node<T>? = null
            var length = 0
            fn push(x: T) { let n = Node(x); n.next = head; head = n; length += 1 }
            fn pop() -> T? { let n = head; if n == null { return null }; head = n.next; length -= 1; return n.value }
        }
        enum Option<T> { None, Some(value: T)
            readonly fn or(other: T) -> T => match this { case .Some(v) => v; case .None => other } }
        interface Source<T> { fn next() -> T }

        """;

    private static int Run(string source, int argument = 0)
    {
        using var script = new CompiledScript(Types + source);
        return (int)script.Call("run", (ulong)(uint)argument);
    }

    private static string List(string source) => CompiledScript.Disassemble(Types + source);

    private static string[] Codes(string source) => CompiledScript.Codes(Types + source);

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Theory]
    [InlineData("public fn run(a: int) -> int { let p = Pair<int, string>(3, \"four\"); return p.first + p.second.byteLength }", 7)]
    [InlineData("public fn run(a: int) -> int { let p = Pair(3, \"four\"); let q = Pair(second: 1, first: P(x: 5, y: 6)); return p.first + p.second.byteLength + q.first.y }", 13)]
    [InlineData("public fn run(a: int) -> int { let p: Pair<int, int> = { first: 3, second: 4 }; let q = p with { second: 10 }; return q.first * q.second }", 30)]
    [InlineData("fn swap<A, B>(p: Pair<A, B>) -> Pair<B, A> => Pair(p.second, p.first)\npublic fn run(a: int) -> int { let p = swap(Pair(3, \"four\")); return p.first.byteLength * 10 + p.second }", 43)]
    [InlineData("public fn run(a: int) -> int { let p = Pair(Pair(1, 2), Pair(3, \"x\")); return p.first.second + p.second.first }", 5)]
    [InlineData("public fn run(a: int) -> int { let xs: List<Pair<int, string>> = []; xs.add(Pair(1, \"a\")); xs.add(Pair(2, \"bcd\")); return xs[1].first + xs[1].second.byteLength }", 5)]
    [InlineData("struct Range<T> { var low: T; var high: T; constructor(low: T, high: T) { this.low = low; this.high = high }; fn flip() { let t = low; low = high; high = t } }\npublic fn run(a: int) -> int { var r = Range(1, 5); r.flip(); var s = Range(\"a\", \"bcd\"); s.flip(); return r.low * 10 + s.low.byteLength }", 53)]
    [InlineData("struct Opt<T> { var value: T? = null; var n = 4; readonly fn has() -> bool => value != null }\npublic fn run(a: int) -> int { let o = Opt<int>(value: 3); let e = Opt<string>(); return (o.has() ? 1 : 0) + (e.has() ? 10 : 0) + e.n }", 5)]
    public void StructsAreCopiedForEachType(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run(a: int) -> int { let b = Box(4); b.put(b.get() + 1); let s = Box<string>(\"ab\"); s.put(\"abc\"); return b.item * 10 + s.get().byteLength }", 53)]
    [InlineData("public fn run(a: int) -> int { let s = Stack<int>(); s.push(1); s.push(2); s.push(3); return (s.pop() ?? 0) * 100 + (s.pop() ?? 0) * 10 + s.length }", 321)]
    [InlineData("public fn run(a: int) -> int { let s = Stack<Enemy>(); s.push(Enemy(1)); s.push(Enemy(2)); let e = s.pop(); return (e?.power() ?? 0) + s.length + (s.pop()?.id ?? 0) + (s.pop() == null ? 100 : 0) }", 122)]
    [InlineData("public fn run(a: int) -> int { let s = Stack<string>(); s.push(\"abc\"); let t = Stack<P>(); t.push(P(x: 1, y: 2)); return (s.pop() ?? \"\").byteLength + (t.pop() ?? P(x: 0, y: 0)).y }", 5)]
    [InlineData("class Pool<T> where T: class, constructor() { let free: List<T> = []; var made = 0\n    fn take() -> T { if free.length > 0 { return free.pop()! }; made += 1; return T() }\n    fn give(x: T) { free.add(x) } }\npublic fn run(a: int) -> int { let p = Pool<Enemy>(); let e = p.take(); e.id = 7; p.give(e); let f = p.take(); let q = Pool<Item>(); return f.power() + p.made + q.take().name().byteLength }", 75)]
    [InlineData("class Box2<T> { var item: T; constructor(item: T) { this.item = item }; fn map<U>(f: fn(T) -> U) -> Box2<U> => Box2(f(item)) }\npublic fn run(a: int) -> int => Box2(4).map(x => \"abc\").map(s => s.byteLength + 1).item + Box2(\"a\").map<int>(s => 5).item", 9)]
    [InlineData("class Table<K, V> { let keys: List<K> = []; let values: List<V> = []\n    fn set(k: K, v: V) { keys.add(k); values.add(v) }\n    fn at(i: int) -> (K, V) => (keys[i], values[i]) }\npublic fn run(a: int) -> int { let t = Table<string, int>(); t.set(\"ab\", 5); let (k, v) = t.at(0); return k.byteLength * 10 + v }", 25)]
    [InlineData("class Holder<T: Entity> { var item: T; constructor(x: T) { item = x }; fn total() -> int => item.power() + item.id }\npublic fn run(a: int) -> int => Holder(Enemy(2)).total() + Holder(Item(3)).total()", 28)]
    [InlineData("class Lazy<T> { let make: fn() -> T; var made: T? = null; constructor(make: fn() -> T) { this.make = make }\n    fn get() -> T { if let v = made { return v }; let v = make(); made = v; return v } }\npublic fn run(a: int) -> int { var n = 0; let l = Lazy(() => { n += 1; return \"abc\" }); return l.get().byteLength + l.get().byteLength + n }", 7)]
    public void ClassesTakeAnyType(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run(a: int) -> int { let o: Option<int> = .Some(5); let n: Option<int> = .None; return o.or(1) * 10 + n.or(2) }", 52)]
    [InlineData("public fn run(a: int) -> int { let o = Option.Some(\"abc\"); let p = Option<string>.None; return o.or(\"\").byteLength + p.or(\"ab\").byteLength }", 5)]
    [InlineData("fn find(xs: List<int>, x: int) -> Option<int> { for i in 0..xs.length { if xs[i] == x { return .Some(i) } }; return .None }\npublic fn run(a: int) -> int { return match find([4, 5, 6], 6) { case Option.Some(i) => i; case Option.None => -1 } }", 2)]
    [InlineData("public fn run(a: int) -> int { let o: Option<P> = .Some(P(x: 1, y: 2)); if o is Option.Some(p) { return p.y }; return 0 }", 2)]
    [InlineData("enum Result<T, E> { Ok(value: T), Fail(error: E)\n    static fn ok(x: T) -> Result<T, E> => .Ok(x) }\nfn half(n: int) -> Result<int, string> => n % 2 == 0 ? .Ok(n / 2) : .Fail(\"odd\")\nfn read(r: Result<int, string>) -> int => match r { case .Ok(v) => v; case .Fail(e) => e.byteLength }\npublic fn run(a: int) -> int => read(half(8)) * 10 + read(half(3)) + read(Result<int, string>.ok(100))", 143)]
    [InlineData("enum Tree<T> { Leaf, Branch(node: Node2<T>) }\nclass Node2<T> { let left: Tree<T>; let value: T; let right: Tree<T>; constructor(l: Tree<T>, v: T, r: Tree<T>) { left = l; value = v; right = r } }\nfn count<T>(t: Tree<T>) -> int => match t { case .Leaf => 0; case .Branch(n) => count(n.left) + 1 + count(n.right) }\npublic fn run(a: int) -> int { let l: Tree<int> = .Leaf; let t: Tree<int> = .Branch(Node2(l, 1, l)); return count(Tree.Branch(Node2(t, 2, t))) }", 3)]
    [InlineData("enum Side<T> { Left, Right }\npublic fn run(a: int) -> int { let s = Side<int>.Right; return s == .Right ? 3 : 0 }", 3)]
    public void EnumsCarryAnyType(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("class Ones: Source<int> { fn next() -> int => 1 }\nclass Texts: Source<string> { fn next() -> string => \"ab\" }\nfn two<T>(s: Source<T>) -> (T, T) => (s.next(), s.next())\npublic fn run(a: int) -> int { let (x, y) = two(Ones()); let (s, t) = two(Texts()); return x + y + s.byteLength + t.byteLength }", 6)]
    [InlineData("class Repeat<T>: Source<T> { let x: T; constructor(x: T) { this.x = x }; fn next() -> T => x }\npublic fn run(a: int) -> int { let s: Source<string> = Repeat(\"abc\"); let i: Source<int> = Repeat<int>(4); return s.next().byteLength + i.next() }", 7)]
    [InlineData("interface Ordered<T> { fn compareTo(other: T) -> int }\nclass Score: Ordered<Score> { let n: int; constructor(n: int) { this.n = n }; fn compareTo(other: Score) -> int => n - other.n }\nfn best<T: Ordered<T>>(a: T, b: T) -> T => a.compareTo(b) > 0 ? a : b\npublic fn run(a: int) -> int => best(Score(3), Score(8)).n", 8)]
    [InlineData("interface Ordered<T> { fn compareTo(other: T) -> int }\nclass Score: Ordered<Score> { let n: int; constructor(n: int) { this.n = n }; fn compareTo(other: Score) -> int => n - other.n }\nclass Top<T> where T: Ordered<T> { var best: T; constructor(x: T) { best = x }; fn add(x: T) { if x.compareTo(best) > 0 { best = x } } }\npublic fn run(a: int) -> int { let t = Top(Score(3)); t.add(Score(9)); t.add(Score(5)); return t.best.n }", 9)]
    [InlineData("interface Seq<T> { fn at(i: int) -> T; fn first() -> T => at(0) }\nclass Words: Seq<string> { fn at(i: int) -> string => \"abc\" }\nclass Nums: Seq<int> { fn at(i: int) -> int => i + 5 }\npublic fn run(a: int) -> int { let w: Seq<string> = Words(); let n: Seq<int> = Nums(); return w.first().byteLength + n.first() }", 8)]
    [InlineData("class Both: Source<int>, Named { fn next() -> int => 4; fn name() -> string => \"both\" }\npublic fn run(a: int) -> int { let n: Named = Both(); let s = n as Source<int>; return (s?.next() ?? 0) + ((n is Source<string>) ? 10 : 0) + ((n is Source<int>) ? 100 : 0) }", 104)]
    [InlineData("class Two: Source<int>, Named { fn next() -> int => 3; fn name() -> string => \"ab\" }\ninterface Takes<T> { fn take(x: T) -> int }\nclass Both: Takes<int>, Takes<string> { fn take(x: int) -> int => x; fn take(x: string) -> int => x.byteLength }\nfn give<T>(t: Takes<T>, x: T) -> int => t.take(x)\npublic fn run(a: int) -> int { let b = Both(); return give<int>(b, 30) + give<string>(b, \"abcd\") + Two().next() }", 37)]
    public void InterfacesTakeAnyType(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("class Enemies: Box<Enemy> { constructor(): super(Enemy(3)) { }; fn total() -> int => item.power() + get().id }\npublic fn run(a: int) -> int { let e = Enemies(); let b: Box<Enemy> = e; b.put(Enemy(4)); return e.total() }", 44)]
    [InlineData("class Base<T> { var x: T; constructor(x: T) { this.x = x }; virtual fn show() -> int => 1; fn twice() -> int => show() * 2 }\nclass Sub<T>: Base<T> { constructor(x: T): super(x) { }; override fn show() -> int => super.show() + 4 }\npublic fn run(a: int) -> int { let b: Base<string> = Sub(\"a\"); let c = Base(\"b\"); let d: Base<int> = Sub(1); return b.twice() + c.twice() + d.show() }", 17)]
    [InlineData("abstract class Shape<T> { abstract fn area() -> T; fn again() -> T => area() }\nclass Square: Shape<int> { let n: int; constructor(n: int) { this.n = n }; override fn area() -> int => n * n }\nclass Named2: Shape<string> { override fn area() -> string => \"big\" }\npublic fn run(a: int) -> int { let s: Shape<int> = Square(3); return s.again() + Named2().again().byteLength }", 12)]
    [InlineData("class Base<T> { protected var x: T; constructor(x: T) { this.x = x } }\nclass Two<A, B>: Base<B> { let y: A; constructor(a: A, b: B): super(b) { y = a }; fn both() -> (A, B) => (y, x) }\npublic fn run(a: int) -> int { let (x, y) = Two(\"abc\", 5).both(); return x.byteLength * 10 + y }", 35)]
    [InlineData("class Self<T> { fn me() -> int => 5 }\nclass Knot: Self<Knot> { }\npublic fn run(a: int) -> int => Knot().me()", 5)]
    [InlineData("class MyError<T>: Exception { let data: T; constructor(x: T): super(\"bad\") { data = x } }\nfn f(n: int) { if n == 1 { throw MyError(7) }; throw MyError(\"abcd\") }\nfn g(n: int) -> int { try { f(n) } catch e: MyError<int> { return e.data } catch e: MyError<string> { return e.data.byteLength }; return 0 }\npublic fn run(a: int) -> int => g(1) * 10 + g(2)", 74)]
    public void ClassesDerive(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("class Finder<T: class> { fn count(xs: List<Entity>) -> int { var n = 0; for x in xs { if x is T { n += 1 } }; return n } }\npublic fn run(a: int) -> int { let xs: List<Entity> = [Enemy(1), Item(2), Enemy(3)]; return Finder<Enemy>().count(xs) * 10 + Finder<Item>().count(xs) + Finder<Named>().count(xs) * 100 }", 321)]
    [InlineData("class Finder<K, T: class> { var k: K? = null; fn find(x: Entity) -> T? => x as T }\nclass Sub<U: class, V: class>: Finder<int, V> { fn other(x: Entity) -> bool => x is U }\npublic fn run(a: int) -> int { let s = Sub<Enemy, Item>(); let e = Enemy(4); return (s.other(e) ? 1 : 0) + (s.find(e) == null ? 10 : 0) + (s.other(Item(1)) ? 100 : 0) + (s.find(Item(1)) != null ? 1000 : 0) }", 1011)]
    [InlineData("class Finder<T: class> { fn any(x: Entity) -> bool { let f = () => x is T; return f() } }\npublic fn run(a: int) -> int => (Finder<Enemy>().any(Enemy(1)) ? 1 : 0) + (Finder<Item>().any(Enemy(1)) ? 10 : 0)", 1)]
    [InlineData("fn isA<T: class>(x: Entity) -> bool => x is T\nclass Finder<T: class> { fn any(x: Entity) -> bool => isA<T>(x); static fn all(x: Entity) -> bool => isA<T>(x) }\npublic fn run(a: int) -> int => (Finder<Enemy>().any(Enemy(1)) ? 1 : 0) + (Finder<Item>().any(Enemy(1)) ? 10 : 0) + (Finder<Enemy>.all(Enemy(1)) ? 100 : 0) + (Finder<Item>.all(Enemy(1)) ? 1000 : 0)", 101)]
    [InlineData("struct Test<T: class> { var n: int; readonly fn holds(x: Entity) -> bool => x is T }\npublic fn run(a: int) -> int => (Test<Enemy>(1).holds(Enemy(1)) ? 1 : 0) + (Test<Item>(1).holds(Enemy(1)) ? 10 : 0)", 1)]
    [InlineData("fn isBox<T>(x: Entity2) -> bool => x is Cell<T>\nabstract class Entity2 { }\nclass Cell<T>: Entity2 { }\npublic fn run(a: int) -> int => (isBox<Enemy>(Cell<Enemy>()) ? 1 : 0) + (isBox<Item>(Cell<Enemy>()) ? 10 : 0) + (isBox<int>(Cell<int>()) ? 100 : 0)", 101)]
    [InlineData("class Maker<T: class> { fn make() -> Tester<T> => Tester<T>() }\nclass Tester<T: class> { fn test(x: Entity) -> bool => x is T }\npublic fn run(a: int) -> int => (Maker<Enemy>().make().test(Enemy(1)) ? 1 : 0) + (Maker<Item>().make().test(Enemy(1)) ? 10 : 0)", 1)]
    [InlineData("class Finder<T: class> { let found: bool = Known.last is T; }\nclass Known { static var last: Entity = Enemy(1) }\npublic fn run(a: int) -> int => (Finder<Enemy>().found ? 1 : 0) + (Finder<Item>().found ? 10 : 0)", 1)]
    public void SharedCodeKnowsTheActualType(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("class Counted<T> { static var made = 0; constructor() { made += 1 } }\npublic fn run(a: int) -> int { Counted<int>(); Counted<int>(); Counted<Enemy>(); Counted<Item>(); Counted<Item>(); Counted<Item>(); return Counted<int>.made * 100 + Counted<Enemy>.made * 10 + Counted<Item>.made }", 213)]
    [InlineData("class Reg<T> { static let all: List<T> = []; static fn add(x: T) -> int { all.add(x); return all.length } }\npublic fn run(a: int) -> int { Reg.add(1); Reg.add(2); Reg.add(\"a\"); return Reg<int>.all.length * 10 + Reg<string>.add(\"b\") }", 22)]
    [InlineData("class Conf<T> { static var n = 1; static var m: int = n + 1; static constructor { n = 5 } }\npublic fn run(a: int) -> int { Conf<int>.n += 1; return Conf<int>.n * 100 + Conf<string>.n * 10 + Conf<string>.m }", 652)]
    [InlineData("struct Unit<T> { var x: T; static fn of(x: T) -> Unit<T> => Unit(x) }\npublic fn run(a: int) -> int => Unit.of(4).x + Unit<string>.of(\"abc\").x.byteLength", 7)]
    [InlineData("class Conf<T> { static prop level: int { get; set } = 3 }\npublic fn run(a: int) -> int { Conf<int>.level = 8; Conf<int>.level += 1; return Conf<int>.level * 10 + Conf<Enemy>.level }", 93)]
    public void EachTypeHasItsStaticFields(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("class Cell<T> { prop value: T { get; set }; prop twice: (T, T) => (value, value); constructor(x: T) { value = x } }\npublic fn run(a: int) -> int { let c = Cell(3); c.value += 1; c.value = c.value + 1; let s = Cell(\"ab\"); return c.twice.1 * 10 + s.twice.0.byteLength }", 52)]
    [InlineData("class Grid<T> { let cells: List<T> = []; prop this[i: int]: T { get => cells[i]; set { cells[i] = value } } }\npublic fn run(a: int) -> int { let g = Grid<int>(); g.cells.add(1); g[0] = 5; g[0] += 2; let s = Grid<string>(); s.cells.add(\"abc\"); return g[0] * 10 + s[0].byteLength }", 73)]
    [InlineData("class Grid<K, T> { let keys: List<K> = []; let cells: List<T> = []; prop this[i: int]: T => cells[i]; prop this[k: K]: T => cells[keys.length - 1]\n    fn both(k: K) -> (T, T) => (this[0], this[k]) }\npublic fn run(a: int) -> int { let g = Grid<int, int>(); g.keys.add(9); g.keys.add(8); g.cells.add(4); g.cells.add(6); let (x, y) = g.both(8); return x * 10 + y }", 46)]
    [InlineData("class Bus<T> { event sent(x: T); fn send(x: T) { sent(x) } }\npublic fn run(a: int) -> int { var n = 0; let b = Bus<int>(); b.sent += x => { n += x }; b.send(4); b.send(5); let s = Bus<string>(); s.sent += x => { n += x.byteLength * 100 }; s.send(\"ab\"); return n }", 209)]
    [InlineData("abstract class View<T> { abstract prop item: T { get }; fn read() -> T => item }\nclass Fixed: View<int> { override prop item: int => 6 }\npublic fn run(a: int) -> int => Fixed().read()", 6)]
    [InlineData("interface Has<T> { prop item: T { get } }\nclass Holder<T>: Has<T> { var item: T; constructor(x: T) { item = x } }\nfn read<T>(h: Has<T>) -> T => h.item\npublic fn run(a: int) -> int => read(Holder(4)) + read<string>(Holder(\"ab\")).byteLength", 6)]
    [InlineData("class Call<T> { let x: T; constructor(x: T) { this.x = x }; fn this(n: int) -> T => x }\npublic fn run(a: int) -> int { let c = Call(5); return c(1) + Call(\"ab\")(2).byteLength }", 7)]
    [InlineData("public fn run(a: int) -> int { let b = Box(\"abc\"); let f = b.get; b.put(\"abcd\"); let g = Box(3).get; return f().byteLength * 10 + g() }", 43)]
    [InlineData("class Util<T> { static fn same(x: T) -> T => x }\npublic fn run(a: int) -> int { let f = Util<int>.same; let g: fn(string) -> string = Util<string>.same; return f(3) + g(\"ab\").byteLength }", 5)]
    public void MembersOfEveryKind(string source, int expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void ClassesShareTheCode()
    {
        string list = List("public fn run(a: int) -> int { let x = Box(Enemy(1)); let y = Box(Item(1)); let z = Box(1); x.put(Enemy(2)); y.put(Item(2)); z.put(2); return z.get() }");
        Assert.Equal(1, Count(list, "\nfn Box<T>.put"));
        Assert.Equal(1, Count(list, "\nfn Box<int>.put"));
        Assert.Equal(2, Count(list, "\nfn Box<") - Count(list, "\nfn Box<T>.constructor") - Count(list, "\nfn Box<int>.constructor") - Count(list, "\nfn Box<int>.get"));
    }

    [Theory]
    [InlineData("TH2155", "fn f(x: Box) { }")]
    [InlineData("TH2155", "fn f(x: Box<int, int>) { }")]
    [InlineData("TH2155", "fn f() -> int => Box.item")]
    [InlineData("TH2155", "fn f(x: List<int, int>) { }")]
    [InlineData("TH2156", "fn f(x: P<int>) { }")]
    [InlineData("TH2156", "fn f(x: int<int>) { }")]
    [InlineData("TH2153", "fn f() { let s = Stack() }")]
    [InlineData("TH2154", "class Two<T> { constructor(a: T, b: T) { } }\nfn f() { Two(1, \"a\") }")]
    [InlineData("TH2152", "class Only<T: Entity> { }\nfn f(x: Only<int>) { }")]
    [InlineData("TH2152", "class Only<T: Entity> { }\nfn f() { Only<string>() }")]
    [InlineData("TH2152", "class Only<T: Entity> { constructor(x: T) { } }\nfn f() { Only(\"a\") }")]
    [InlineData("TH2152", "class Only<T: Entity> { }\nclass Any<T> { let x: Only<T>? = null }")]
    [InlineData("TH2152", "class Only<T: Source<T>> { }\nclass Bad: Source<int> { fn next() -> int => 1 }\nfn f(x: Only<Bad>) { }")]
    [InlineData("TH2037", "class Two<T, T> { }")]
    [InlineData("TH2001", "class Two<const N: int> { }")]
    [InlineData("TH2160", "class Two<T> where U: class { }")]
    public void MistakesAreReported(string code, string source) => Assert.Equal([code], Codes(source));

    [Theory]
    [InlineData("TH2157", "class Grow<T> { fn f() { Grow<(T, T)>().f() } }")]
    [InlineData("TH2157", "class Grow<T> { var next: Grow<(T, T)>? = null }")]
    [InlineData("TH2157", "class Grow<T>: Box<Grow<Box<T>>> { constructor(x: Grow<Box<T>>): super(x) { } }")]
    [InlineData("TH2157", "struct Grow<T> { var a: Grow<(T, int)>; var b: Grow<(int, T)>; var c: Grow<(T, bool)>; var d: Grow<(bool, T)> }\nfn f(x: Grow<int>) { }")]
    [InlineData("TH2157", "struct Grow<T> { var x: Grow<(T, T)>[2] }\nfn f(x: Grow<int>) { }")]
    [InlineData("TH2157", "struct Grow<T> { var x: Other<T> }\nstruct Other<T> { var x: Grow<(T, int)>; var y: int }\nfn f(x: Grow<int>) { }")]
    [InlineData("TH2157", "enum Grow<T> { None, One(x: Grow<(T, T)>) }\nfn f(x: Grow<int>) { }")]
    public void EndlessTypesAreReported(string code, string source) => Assert.Contains(code, Codes(source));

    [Theory]
    [InlineData("struct Loop<T> { var x: Loop<T> }")]
    [InlineData("struct Loop<T> { var x: Pair<T, Loop<T>> }")]
    [InlineData("struct Loop<T> { var x: Loop<T>? }")]
    [InlineData("struct Loop { var x: Pair<int, Loop> }")]
    [InlineData("struct Loop { var x: Loop? }")]
    [InlineData("struct Loop { var x: Loop[3] }")]
    [InlineData("enum Loop<T> { None, One(x: Loop<T>) }")]
    [InlineData("class Loop<T>: Loop<T> { }")]
    [InlineData("class Loop<T>: Loop<int> { }")]
    [InlineData("interface A<T>: B<T> { }\ninterface B<T>: A<T> { }")]
    [InlineData("class C<T> { fn f() -> int => \"a\" }\nfn g() { C<int>().f(); C<string>().f() }")]
    [InlineData("class C<T> { var x: T }")]
    [InlineData("class C<T> { var x: T = 1 }")]
    [InlineData("class C<T> { fn f(x: T) -> int => x.power() }")]
    [InlineData("class C<T> { var x: Missing<T> }\nfn g(c: C<int>) { c.x = 1 }")]
    [InlineData("class C<T>: Missing<T> { }\nfn g(c: C<int>) { c.x = 1 }")]
    [InlineData("class C<T>: Source<T> { }")]
    [InlineData("class C<T> { fn f<T>(x: T) { } }")]
    [InlineData("class C<T> { virtual fn f<U>(x: U) { } }")]
    [InlineData("class C<T> { let x: int = Box.item }")]
    [InlineData("fn f() { let x = Box<int>; Box<int>.nothing(); Box<int>.get(); Box<int>.item }")]
    [InlineData("fn f() { Option.None; Option<int>.Some; Option<int>.Nothing; Option.Some() }")]
    [InlineData("fn f(o: Option<int>) -> int => match o { case Pair.Some(x) => 1; case _ => 2 }")]
    [InlineData("fn f(o: Option<int>) -> int => match o { case .Some(x) => 1 }")]
    [InlineData("class C<const N: int> { }")]
    [InlineData("class C<> { }\nfn f(c: C) { }")]
    [InlineData("class C<T: > { }\nfn f(c: C<>) { }")]
    [InlineData("class Hidden<T> { private var x: T; constructor(x: T) { this.x = x } }\nfn f() { Hidden(1).x }")]
    public void BrokenTypesAreReported(string source) => Assert.NotEmpty(Codes(source));

    [Theory]
    [InlineData("class C<T> { fn f() -> int => \"a\" }\nfn g() { C<int>().f(); C<string>().f() }")]
    [InlineData("class C<T> { var x: T = 1 }\nfn g(a: C<int>, b: C<string>) { }")]
    [InlineData("struct S<T> { var x: T; readonly fn f(y: T) -> T => x + y }\nfn g() { S(1).f(2); S(\"a\").f(\"b\") }")]
    public void AnErrorOfTheDefinitionIsGivenOnce(string source) => Assert.Single(Codes(source));

    [Theory]
    [InlineData("class C<T> { private let secret: T; constructor(x: T) { secret = x }; fn same(other: C<int>) -> int => other.secret }\npublic fn run(a: int) -> int => C(\"a\").same(C(6))", 6)]
    [InlineData("class C<T> { fn f(x: T) -> int => 1; fn f(x: int) -> int => 2; fn g(x: T) -> int => f(x) }\npublic fn run(a: int) -> int => C<int>().g(5) * 10 + C<string>().f(4)", 12)]
    [InlineData("struct S { var n: int }\nclass C<T> { var xs: Map<string, T> = [:]; var a: T[] = []; var f: (fn(T) -> T)? = null }\npublic fn run(a: int) -> int { let c = C<S>(); c.xs[\"a\"] = S(4); c.a = [S(1), S(2)]; c.f = x => S(x.n * 2); return c.xs[\"a\"].n + c.a[1].n + c.f!(S(5)).n }", 16)]
    public void TheDefinitionDecides(string source, int expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void ReferencesAreCounted()
    {
        using var script = new CompiledScript(Types + """
            class Cached<T: class> {
                static var last: T? = null
                virtual fn keep(x: T) { last = x }
                fn swap(b: Box<T>, x: T) -> T { let old = b.item; keep(x); b.put(x); return old }
            }
            class Loud<T: class>: Cached<T> { let seen: List<T> = []; override fn keep(x: T) { seen.add(x); super.keep(x) } }
            public fn run(n: int) -> int {
                var sum = 0
                let c: Cached<Enemy> = Loud<Enemy>()
                let b = Box(Enemy(0))
                for i in 0..n {
                    sum += c.swap(b, Enemy(i)).id
                    let s = Stack<Option<string>>()
                    s.push(.Some($"x{i}")); s.push(.None)
                    s.pop()
                    if (s.pop() ?? .None) is Option.Some(t) { sum += t.byteLength }
                    let p = Pair(Box($"y{i}"), Pair(Item(i), $"z{i}"))
                    sum += p.first.get().byteLength + p.second.first.id
                }
                return sum
            }
            """);
        int expected = 0;
        for (int i = 0; i < 20; i++)
        {
            expected += Math.Max(0, i - 1) + (2 * $"x{i}".Length) + i;
        }

        Assert.Equal(expected, (int)script.Call("run", 20));
    }
}
