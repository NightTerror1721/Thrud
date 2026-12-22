using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Generic functions: their type arguments, written or deduced, their constraints, a copy for each value type and
/// one that all classes share.
/// </summary>
public class GenericTests
{
    private const string Classes = """

        interface Named { fn name() -> string }
        class Entity { var id: int; constructor(id: int) { this.id = id }; virtual fn power() -> int => id }
        class Enemy: Entity, Named { constructor(id: int): super(id) { }; override fn power() -> int => id * 10
            fn name() -> string => "enemy" }
        class Item: Entity, Named { constructor(id: int): super(id) { }; fn name() -> string => "item" }
        class Counter { static var made = 0; var n = 7; constructor() { made += 1 } }
        class Marker { var n = 9 }
        struct P { var x: int; var y: int }
        struct Zero { var x = 3; var y = 4 }
        enum Color { Red, Green, Blue }

        """;

    private static int Run(string source, int argument = 0)
    {
        using var script = new CompiledScript(Classes + source);
        return (int)script.Call("run", (ulong)(uint)argument);
    }

    private static string List(string source) => CompiledScript.Disassemble(Classes + source);

    private static string[] Codes(string source) => CompiledScript.Codes(Classes + source);

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Theory]
    [InlineData("fn same<T>(x: T) -> T => x\npublic fn run(a: int) -> int => same(41) + same<int>(1)", 42)]
    [InlineData("fn same<T>(x: T) -> T => x\npublic fn run(a: int) -> int => same(P(x: 3, y: 4)).y + same(\"abc\").byteLength + same((1, 2)).1", 9)]
    [InlineData("fn first<A, B>(a: A, b: B) -> A => a\npublic fn run(a: int) -> int => first(5, \"x\") + first<int, bool>(6, true)", 11)]
    [InlineData("fn choose<T>(c: bool, a: T, b: T) -> T => c ? a : b\npublic fn run(a: int) -> int { let l: i64 = 5; return choose(true, l, 3) == 5 ? 1 : 0 }", 1)]
    [InlineData("fn swap<T>(ref a: T, ref b: T) { let t = a; a = b; b = t }\npublic fn run(a: int) -> int { var x = 1; var y = 2; swap(ref x, ref y); var s = \"a\"; var t = \"bcd\"; swap(ref s, ref t); return x * 10 + y + s.byteLength * 100 }", 321)]
    [InlineData("fn last<T>(xs: List<T>) -> T => xs[xs.length - 1]\npublic fn run(a: int) -> int => last([1, 2, 3]) + last([\"abcde\"]).byteLength", 8)]
    [InlineData("fn total<T>(xs: Span<T>, f: fn(T) -> int) -> int { var n = 0; for x in xs { n += f(x) }; return n }\npublic fn run(a: int) -> int => total([1, 2, 3], x => x * 2)", 12)]
    [InlineData("fn map<T, R>(xs: T[], f: fn(T) -> R) -> List<R> { let out1: List<R> = []; for x in xs { out1.add(f(x)) }; return out1 }\npublic fn run(a: int) -> int { let r = map([1, 2, 3], x => \"ab\"); return r.length + r[0].byteLength }", 5)]
    [InlineData("fn or<T>(x: T?, other: T) -> T => x ?? other\npublic fn run(a: int) -> int { let n: int? = null; let s: string? = \"abcd\"; return or(n, 5) + or(s, \"\").byteLength }", 9)]
    [InlineData("fn count<T>(x: T, n: int) -> int => n == 0 ? 0 : 1 + count(x, n - 1)\npublic fn run(a: int) -> int => count(\"a\", 4) + count(1.5, 3)", 7)]
    [InlineData("fn even<T>(x: T, n: int) -> bool => n == 0 ? true : odd(x, n - 1)\nfn odd<T>(x: T, n: int) -> bool => n == 0 ? false : even(x, n - 1)\npublic fn run(a: int) -> int => even(1, 10) ? 1 : 0", 1)]
    [InlineData("fn make<T>(a: T, b: T) -> T[] => [a, b]\npublic fn run(a: int) -> int => make(1, 2)[1] + make(\"a\", \"bcd\")[1].byteLength + make(P(x: 1, y: 2), P(x: 3, y: 4))[1].x", 8)]
    [InlineData("fn pair<A, B>(a: A, b: B) -> (A, B) => (a, b)\npublic fn run(a: int) -> int { let (x, s) = pair(3, \"four\"); return x + s.byteLength }", 7)]
    [InlineData("fn sum<T>(params xs: Span<T>) -> int => xs.length\npublic fn run(a: int) -> int => sum(1, 2, 3) + sum(\"a\")", 4)]
    [InlineData("fn same<T>(x: T) -> T { let f = () => x; return f() }\npublic fn run(a: int) -> int => same(4) + same(\"abc\").byteLength", 7)]
    [InlineData("fn named<T>(value: T, times: int = 2) -> int => times\npublic fn run(a: int) -> int => named(value: 1) + named(times: 5, value: \"a\")", 7)]
    [InlineData("fn first<T>(a: T, b: T) -> T => a\npublic fn run(a: int) -> int { let n = 3; return int(first(2.5, n) * 2) }", 5)]
    [InlineData("fn last<T>(a: T, b: T) -> T => b\npublic fn run(a: int) -> int { let n = 3; return int(last(n, 2.5) * 2) + int(last(1, 2.5) * 2) }", 10)]
    [InlineData("fn has<T>(m: Map<int, T>, x: T) -> bool => m[1] == x\nfn text(a: string, b: string) -> string => a + b\npublic fn run(a: int) -> int => has([1: \"ab\"], text(\"a\", \"b\")) ? 1 : 0", 1)]
    public void FunctionsTakeAnyType(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("class Box { var n = 0; fn put<T>(x: T, f: fn(T) -> int) -> int { n += f(x); return n }; static fn one<T>(x: T) -> T => x }\npublic fn run(a: int) -> int { let b = Box(); b.put(3, x => x + 1); b.put<string>(\"abc\", x => x.byteLength); return b.n + Box.one(10) + Box.one<int>(20) }", 37)]
    [InlineData("struct S { var n: int; fn add<T>(x: T, f: fn(T) -> int) { n += f(x) } }\npublic fn run(a: int) -> int { var s = S(n: 1); s.add(5, x => x); s.add(\"ab\", x => x.byteLength); return s.n }", 8)]
    [InlineData("class Box { var n = 4; fn twice<T>(x: T) -> int => own(x) + this.own<T>(x); fn own<T>(x: T) -> int => n }\npublic fn run(a: int) -> int => Box().twice(\"a\")", 8)]
    [InlineData("class Box { fn own<T>(x: T) -> T => x }\npublic fn run(a: int) -> int { let b: Box? = Box(); return (b?.own(5)) ?? 0 }", 5)]
    public void MethodsCanBeGeneric(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("fn power<T: Entity>(x: T) -> int => x.power() + x.id\npublic fn run(a: int) -> int => power(Enemy(2)) + power(Item(3))", 28)]
    [InlineData("fn label<T: Named>(x: T) -> int => x.name().byteLength\npublic fn run(a: int) -> int => label(Enemy(2)) + label(Item(3))", 9)]
    [InlineData("fn both<T>(x: T) -> int where T: Entity, Named => x.name().byteLength + x.id\npublic fn run(a: int) -> int => both(Item(3))", 7)]
    [InlineData("fn best<T: Entity>(a: T, b: T) -> T => a.id > b.id ? a : b\npublic fn run(a: int) -> int { let e = best(Enemy(1), Enemy(4)); return e.name().byteLength + e.id }", 9)]
    [InlineData("fn up<T: Entity>(x: T) -> Entity => x\npublic fn run(a: int) -> int => up(Enemy(4)).power()", 40)]
    [InlineData("fn maybe<T: Entity>(x: T?) -> int => x?.id ?? 5\npublic fn run(a: int) -> int { let e: Enemy? = null; return maybe(e) + maybe(Enemy(3)) }", 8)]
    [InlineData("fn change<T: Entity>(x: T) { x.id += 1; x.id = x.id * 2 }\npublic fn run(a: int) -> int { let e = Enemy(4); change(e); return e.id }", 10)]
    [InlineData("fn same<T: class>(a: T, b: T) -> bool => a === b\npublic fn run(a: int) -> int { let e = Enemy(4); return (same(e, e) ? 1 : 0) + (same(e, Enemy(4)) ? 10 : 0) }", 1)]
    [InlineData("fn make<T: constructor()>() -> T => T()\npublic fn run(a: int) -> int => make<Counter>().n + make<Marker>().n + make<Zero>().y + Counter.made", 21)]
    [InlineData("fn make<T: constructor()>() -> T => T()\nfn two<T: constructor()>() -> (T, T) => (make<T>(), make<T>())\npublic fn run(a: int) -> int { let (x, y) = two<Counter>(); return x.n + y.n + Counter.made }", 16)]
    [InlineData("fn is1<T: struct>(x: T, y: T) -> bool => x == y\npublic fn run(a: int) -> int => (is1(1, 1) ? 1 : 0) + (is1(1.5, 2.5) ? 10 : 0) + (is1(Color.Red, .Red) ? 100 : 0)", 101)]
    [InlineData("fn is1<T: enum>(x: T, y: T) -> bool => x == y\npublic fn run(a: int) -> int => is1(Color.Red, Color.Blue) ? 1 : 2", 2)]
    public void ConstraintsGiveMembers(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("eq(1, 1)", true)]
    [InlineData("eq(1, 2)", false)]
    [InlineData("eq(\"ab\", text(\"a\", \"b\"))", true)]
    [InlineData("eq(\"ab\", \"ac\")", false)]
    [InlineData("eq(\"á\", text(\"\", \"á\"))", true)]
    [InlineData("eq(Enemy(1), Enemy(1))", false)]
    [InlineData("eq<string?>(null, \"a\")", false)]
    [InlineData("eq<string?>(null, null)", true)]
    [InlineData("eq<int?>(1, null)", false)]
    [InlineData("eq<int?>(1, 1)", true)]
    [InlineData("!ne(\"ab\", text(\"a\", \"b\"))", true)]
    public void EqualityIsThatOfTheActualType(string test, bool expected) =>
        Assert.Equal(expected ? 1 : 0, Run($"fn eq<T>(a: T, b: T) -> bool => a == b\nfn ne<T>(a: T, b: T) -> bool => a != b\nfn text(a: string, b: string) -> string => a + b\npublic fn run(a: int) -> int => {test} ? 1 : 0"));

    [Theory]
    [InlineData("fn find<T: Entity>(xs: List<Entity>) -> T? { for x in xs { if x is T t { return t } }; return null }\npublic fn run(a: int) -> int { let xs: List<Entity> = [Item(1), Enemy(2)]; return (find<Enemy>(xs)?.id ?? 0) * 10 + (find<Item>(xs)?.id ?? 0) }", 21)]
    [InlineData("fn has<T: class>(x: Entity) -> bool => x is T\npublic fn run(a: int) -> int => (has<Enemy>(Enemy(1)) ? 1 : 0) + (has<Item>(Enemy(1)) ? 10 : 0) + (has<Named>(Enemy(1)) ? 100 : 0)", 101)]
    [InlineData("fn cast<T: Entity>(x: Entity) -> int => (x as T)?.id ?? 50\npublic fn run(a: int) -> int => cast<Enemy>(Enemy(1)) + cast<Item>(Enemy(1))", 51)]
    [InlineData("fn has<T: Entity>(x: Entity) -> bool => x is T\nfn pass<A, T: Entity>(a: A, x: Entity) -> bool => has<T>(x)\npublic fn run(a: int) -> int => (pass<int, Enemy>(1, Enemy(1)) ? 1 : 0) + (pass<string, Item>(\"\", Enemy(1)) ? 10 : 0)", 1)]
    [InlineData("fn has<T: Entity>(x: Entity) -> bool { let f = () => x is T; return f() }\npublic fn run(a: int) -> int => (has<Enemy>(Enemy(1)) ? 1 : 0) + (has<Item>(Enemy(1)) ? 10 : 0)", 1)]
    [InlineData("fn has<T: Entity>(x: Entity) -> bool => x is T\npublic fn run(a: int) -> int { let f = has<Enemy>; let g: fn(Entity) -> bool = has<Item>; return (f(Enemy(1)) ? 1 : 0) + (g(Enemy(1)) ? 10 : 0) + (has<Item>(Item(1)) ? 100 : 0) }", 101)]
    [InlineData("class W { fn has<T: Entity>(x: Entity, n: int) -> int => x is T ? n : 0 }\npublic fn run(a: int) -> int => W().has<Enemy>(Enemy(1), 3) + W().has<Item>(Enemy(1), 50)", 3)]
    [InlineData("fn kind<T: Entity>(x: T) -> int => match x { case is Enemy e => e.id; case _ => 9 }\npublic fn run(a: int) -> int => kind(Enemy(1)) + kind(Item(1))", 10)]
    public void TheActualClassIsKnown(string source, int expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void AFailedCastTraps()
    {
        using var script = new CompiledScript(Classes + "fn cast<T: Entity>(x: Entity) -> T => x as! T\npublic fn run(a: int) -> int => a == 0 ? cast<Enemy>(Enemy(4)).id : cast<Item>(Enemy(4)).id");
        Assert.Equal(4ul, script.Call("run", 0));
        Assert.NotEqual(Thrud.Runtime.Status.Ok, script.TryCall("run", out _, 1));
    }

    [Theory]
    [InlineData("fn f<T>(x: T) -> int => 1\nfn f(x: int) -> int => 2\npublic fn run(a: int) -> int => f(1) * 10 + f(\"a\")", 21)]
    [InlineData("fn f<T>(x: T) -> int => 1\nfn f<T>(x: T, y: T) -> int => 2\npublic fn run(a: int) -> int => f(1) * 10 + f(1, 2)", 12)]
    [InlineData("fn g(x: int) -> int => 1\nfn g<T>(x: T) -> int => 2\nfn f<T>(x: T) -> int => g(x)\npublic fn run(a: int) -> int => f(1) * 10 + g(1)", 21)]
    [InlineData("fn same<T>(x: T) -> T => x\npublic fn run(a: int) -> int { let f: fn(int) -> int = same; let g = same<string>; return f(4) + g(\"abc\").byteLength }", 7)]
    [InlineData("fn same<T>(x: T) -> T => x\nfn call<T>(f: fn(T) -> T, x: T) -> T => f(x)\nfn both<T>(x: T) -> T => call(same<T>, x)\npublic fn run(a: int) -> int => both(4) + both(\"abc\").byteLength", 7)]
    public void TheDefinitionChoosesOverloads(string source, int expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void ClassesShareCodeAndValuesDoNot()
    {
        string text = List("fn same<T>(x: T) -> T => x\npublic fn run() { same(Enemy(1)); same(Item(1)); same(\"a\"); same([1]); same(1); same(2.5); same(3) }");
        Assert.Equal(3, Count(text, "fn same<"));
    }

    [Fact]
    public void ACopyForAValueIsTheCodeWrittenForIt()
    {
        string text = "\n" + CompiledScript.Disassemble("""
            fn plain(xs: List<int>, other: int) -> int { var n = other; for x in xs { if x == other { n = x } }; return n }
            fn made<T>(xs: List<T>, other: T) -> T { var n = other; for x in xs { if x == other { n = x } }; return n }
            public fn run() -> int => plain([1, 2], 3) + made([1, 2], 3)
            """);
        Assert.Equal(Body("plain("), Body("made<int>("));

        string Body(string name)
        {
            int start = text.IndexOf("\nfn " + name, StringComparison.Ordinal);
            Assert.True(start >= 0, text);
            start = text.IndexOf('\n', start + 1);
            int end = text.IndexOf("\nfn ", start, StringComparison.Ordinal);
            return (end < 0 ? text[start..] : text[start..end]).Trim();
        }
    }

    [Fact]
    public void AnUnusedDefinitionLeavesNoCode() => Assert.DoesNotContain("unused", List("fn unused<T>(x: T) -> T => x\npublic fn run() { }"));

    [Theory]
    [InlineData("fn or<T>(x: T?, other: T) -> T { if x != null { return x }; return other }\npublic fn run(a: int) -> int { let e: int? = null; let r = or<int?>(e, 6); return (r ?? 1) + or(e, 7) }", 13)]
    [InlineData("fn sure<T>(x: T?) -> T { var y = x!; return y }\npublic fn run(a: int) -> int { let e: int? = 5; return sure(e) + sure<string>(\"abc\").byteLength }", 8)]
    [InlineData("fn fail<T: Exception>(x: T) -> int { try { throw x } catch e: Exception { return e.message.byteLength } }\npublic fn run(a: int) -> int => fail(Exception(\"abc\"))", 3)]
    [InlineData("class R: Closeable { static var closed = 0; fn close() { closed += 1 } }\nfn use<T: Closeable>(make: fn() -> T) { using x = make() }\npublic fn run(a: int) -> int { use(() => R()); return R.closed }", 1)]
    [InlineData("fn id<T>(x: T) -> T => x\nvar g: int = id(5)\nclass H { var n: int = id(6) }\npublic fn run(a: int) -> int => g + H().n", 11)]
    [InlineData("fn size<T>(xs: T[3]) -> T => xs[2]\npublic fn run(a: int) -> int { let xs: int[3] = [1, 2, 3]; return size(xs) + size([4, 5, 6]) }", 9)]
    [InlineData("fn read<K, V>(m: Map<int, V>, k: K, d: V) -> V => m.length == 1 ? m[1] : d\npublic fn run(a: int) -> int { let m: Map<int, string> = [1: \"abc\"]; return read(m, 1, \"\").byteLength }", 3)]
    [InlineData("fn apply<A, B, C>(x: A, f: fn(A) -> B, g: fn(B) -> C) -> C => g(f(x))\npublic fn run(a: int) -> int => apply(3, x => \"abcd\", s => s.byteLength + 1)", 5)]
    [InlineData("fn fold<T, R>(xs: List<T>, start: R, f: fn(R, T) -> R) -> R { var r = start; for x in xs { r = f(r, x) }; return r }\npublic fn run(a: int) -> int => fold([1, 2, 3], 10, (r, x) => r + x) + fold([Enemy(1), Enemy(2)], 0, (r, x) => r + x.power())", 46)]
    [InlineData("fn get<T>(ok: bool, x: T, out r: T) -> bool { r = x; return ok }\npublic fn run(a: int) -> int { var n = 0; get(true, 5, out n); get(true, 6, out let m); return n + m }", 11)]
    [InlineData("fn three<T>(x: T) -> T[] { let xs: T[] = [x, x, x]; return xs }\npublic fn run(a: int) -> int => three(P(x: 1, y: 2))[2].y + three(\"ab\")[2].byteLength + three<i64>(200).length", 7)]
    [InlineData("fn twice<T>(f: fn(T) -> T) -> fn(T) -> T => x => f(f(x))\npublic fn run(a: int) -> int { let g = twice((x: int) => x * 3); return g(2) }", 18)]
    [InlineData("class Tree { var left: Tree? = null; var n = 1; fn visit<S>(state: S, f: fn(S, int)) { left?.visit(state, f); f(state, n) } }\npublic fn run(a: int) -> int { let t = Tree(); t.left = Tree(); let c = Counter(); t.visit(c, (s, n) => { s.n += n }); return c.n }", 9)]
    [InlineData("fn pick<T: Entity>(a: T, b: T) -> bool => a == b\npublic fn run(a: int) -> int { let e = Enemy(1); return (pick(e, e) ? 1 : 0) + (pick(e, Enemy(1)) ? 10 : 0) }", 1)]
    [InlineData("fn pick<T: Entity>(xs: Entity[], n: int) -> int { var c = 0; for x in xs { if n > 0 && x is T { c += 1 + pick<T>(xs, n - 1) } }; return c }\npublic fn run(a: int) -> int => pick<Enemy>([Enemy(1), Item(1)], 3)", 3)]
    [InlineData("fn as1<T>(x: Entity) -> int where T: class, Named { let n = x as T; return n == null ? 0 : n.name().byteLength }\npublic fn run(a: int) -> int => as1<Enemy>(Enemy(1)) + as1<Named>(Item(2)) + as1<Item>(Enemy(3))", 9)]
    [InlineData("fn width<T>(x: T, y: i64) -> i64 => y\npublic fn run(a: int) -> int => width<i64>(1, 2) == 2 ? 2 : 0", 2)]
    public void GenericsWorkWithTheRestOfTheLanguage(string source, int expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("TH2152", "fn f<T: Entity>(x: T) { }\nfn g() { f(1) }")]
    [InlineData("TH2152", "fn f<T: Named>() { }\nfn g() { f<Entity>() }")]
    [InlineData("TH2152", "fn f<T: class>(x: T) { }\nfn g() { f(\"a\") }")]
    [InlineData("TH2152", "fn f<T: struct>(x: T) { }\nfn g(x: int?) { f(x) }")]
    [InlineData("TH2152", "fn f<T: enum>(x: T) { }\nfn g() { f(1) }")]
    [InlineData("TH2152", "fn f<T: constructor()>() { }\nfn g() { f<Entity>() }")]
    [InlineData("TH2152", "fn f<T: Entity>(x: T) { }\nfn g<T>(x: T) { f(x) }")]
    [InlineData("TH2152", "fn f<T>(x: T) { }\nfn g(x: Span<int>) { f(x) }")]
    [InlineData("TH2153", "fn f<T>() { }\nfn g() { f() }")]
    [InlineData("TH2153", "fn f<T>(x: T) { }\nfn g() { f(null) }")]
    [InlineData("TH2154", "fn f<T>(a: T, b: T) { }\nfn g() { f(1, \"a\") }")]
    [InlineData("TH2155", "fn f<T>(x: T) { }\nfn g() { f<int, int>(1) }")]
    [InlineData("TH2156", "fn f(x: int) { }\nfn g() { f<int>(1) }")]
    [InlineData("TH2157", "fn f<T>(x: T, n: int) { if n > 0 { f((x, x), n - 1) } }\nfn g() { f(1, 2) }")]
    [InlineData("TH2157", "fn f<T>(x: T) { h([x]) }\nfn h<T>(x: T) { f(x) }")]
    [InlineData("TH2158", "class C { virtual fn f<T>(x: T) { } }")]
    [InlineData("TH2158", "interface I { fn f<T>(x: T) }")]
    [InlineData("TH2159", "fn eq<T>(a: T, b: T) -> bool => a == b\nfn g() { eq(P(x: 1, y: 2), P(x: 1, y: 2)) }")]
    [InlineData("TH2160", "fn f<T>(x: T) where U: class { }")]
    [InlineData("TH2161", "fn f<T: int>(x: T) { }")]
    [InlineData("TH2161", "fn f<T>(x: T) where T: struct, class { }")]
    [InlineData("TH2162", "fn f<T>() -> T => T()")]
    [InlineData("TH2037", "fn f<T, T>(x: T) { }")]
    public void MistakesAreReported(string code, string source) => Assert.Equal([code], Codes(source));

    [Theory]
    [InlineData("fn f<T>(x: T) -> T => x + x")]
    [InlineData("fn f<T>(x: T) => x.nothing()")]
    [InlineData("fn f<T>(x: T) -> bool => x < x")]
    [InlineData("fn f<T>(x: T) -> int => x")]
    [InlineData("fn f<T>() -> T { }")]
    [InlineData("fn g<T>() -> T { var y: T; return y }")]
    [InlineData("fn f<T>(x: T) -> bool => x === x")]
    [InlineData("fn f<T>(x: T) -> bool => x is Entity")]
    [InlineData("fn f<T>(x: T) => null!")]
    public void ADefinitionIsCheckedWithoutBeingUsed(string source) => Assert.Single(Codes(source));

    [Theory]
    [InlineData("fn f<>(x: int) { }\nfn g() { f(1) }")]
    [InlineData("fn f<T>(x: T) where { }")]
    [InlineData("fn f<T: >(x: T) { f<>(x) }")]
    [InlineData("fn f<T>(x: T) { let y = T; T.x() }")]
    [InlineData("fn f<T>(x: U) { f(x) }")]
    [InlineData("fn f<T>(x: T) { f<f>(x) }")]
    [InlineData("fn f<T>(x: T) { let a = () => x.y; a() }\nfn g() { f(1) }")]
    [InlineData("fn f<T: Missing>(x: T) { }\nfn g() { f(1) }")]
    [InlineData("fn f<T>(xs: T[]) { }\nfn g() { f([]) }")]
    [InlineData("fn f<T>(xs: Span<T>) { }\nfn g() { f([1, true]) }")]
    [InlineData("fn f<T>(g: fn(T) -> T) { }\nfn g() { f(x => x) }")]
    [InlineData("fn f<T>(x: T, y: T) { }\nfn g() { f(1) }")]
    [InlineData("fn f<T>(x: T) { }\nfn g() { let h = f }")]
    [InlineData("fn f<T>(x: T) { }\nfn f<U>(y: U) { }")]
    [InlineData("fn f<T>(x: T) { let m: Map<T, int> = [:] }")]
    [InlineData("fn f<T>(x: T) -> string => $\"{x}\"")]
    [InlineData("fn f<T>(x: T) -> int => match x { case 1 => 1; case _ => 2 }")]
    [InlineData("fn f<const N: int>() { }\nfn g() { f<3>() }")]
    [InlineData("fn f<out T>(x: T) { }")]
    [InlineData("fn f<T>(x: T) { let y: Missing<T> }")]
    [InlineData("class C<T> { fn f<U>(x: U) { } }")]
    [InlineData("fn f<T: Entity>(x: T) { x.nothing = 1; x.power(1) }")]
    [InlineData("fn f<T>(x: T) { x += 1; x++ }")]
    [InlineData("fn f<T>(x: T?) { x.y }")]
    [InlineData("fn f<T: enum>(x: T) { let y: T = .Red }")]
    [InlineData("extern fn f<T>(x: T)")]
    [InlineData("fn f(x: int) where T: class { }")]
    [InlineData("fn f<T: constructor()>() -> T => T(1)")]
    public void BrokenGenericsAreReported(string source) => Assert.NotEmpty(Codes(source));

    [Fact]
    public void AnUnusedVariableIsReportedOnce() =>
        Assert.Single(Codes("fn f<T>(x: T) -> int { return 1; return 2 }\nfn g() { f(1); f(\"a\"); f(2.5) }"));

    [Fact]
    public void ReferencesAreCounted()
    {
        using var script = new CompiledScript(Classes + """
            fn rotate<T>(xs: List<T>, x: T) -> T { let first = xs[0]; xs.removeAt(0); xs.add(x); return first }
            fn fill<T: constructor()>(n: int) -> List<T> { let xs: List<T> = []; for i in 0..n { xs.add(T()) }; return xs }
            public fn run(n: int) -> int {
                let xs = fill<Counter>(3)
                var sum = 0
                for i in 0..n { let c = Counter(); c.n = i; sum += rotate(xs, c).n }
                let list: List<string> = ["a", "bb", "ccc"]
                for i in 0..n { sum += rotate(list, $"d{i}").byteLength }
                return sum
            }
            """);
        script.Call("run", 10);
        int blocks = script.Instance.LiveBlocks;
        script.Call("run", 50);
        Assert.Equal(blocks, script.Instance.LiveBlocks);
    }
}
