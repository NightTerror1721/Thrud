using Thrud.Compiler;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Generic functions and types of other modules, the methods that interfaces of others give, and extensions of others.
/// Each program runs with the other module compiled before, and again in a cycle with the one that uses it.
/// </summary>
public sealed class ModuleGenericTests
{
    [Theory]
    // Functions.
    [InlineData("fn first<T>(x: T) -> T => x", "other.first(3) + other.first(\"ab\" + \"c\").byteLength + int(other.first(2.0))", 8)]
    [InlineData("private var calls = 0\nprivate fn hit(n: int) -> int { calls += n; return n }\nfn twice<T>(x: T, n: int) -> int { let from = calls; hit(n); hit(n); return calls - from }", "other.twice(\"a\", 3) + other.twice(1, 2)", 10)]
    [InlineData("private struct Pair<A, B> { let a: A; let b: B }\nfn keep<T>(x: T) -> T { let p = Pair<T, int>(x, 1); return p.a }", "other.keep(\"a\" + \"b\").byteLength + other.keep(4)", 6)]
    [InlineData("private struct Hidden { let n: int = 7 }\nfn f<T>(x: T) -> int { let h = Hidden(); return h.n + g(h) }\nprivate fn g(h: Hidden) -> int => h.n", "other.f(1)", 14)]
    [InlineData("fn down<T>(x: T, n: int) -> int => n == 0 ? 0 : 1 + up(x, n - 1)\nfn up<T>(x: T, n: int) -> int => n == 0 ? 0 : 10 + down(x, n - 1)", "other.down(\"x\" + \"y\", 4) + other.up(1, 1)", 32)]
    [InlineData("fn map<T, R>(xs: List<T>, f: fn(T) -> R) -> List<R> { let to = List<R>(); for x in xs { to.add(f(x)) }; return to }", "{ let k = 3; let xs = other.map([1, 2], x => x * k); let ys = other.map(xs, x => $\"{x}\" + \"!\"); return xs[1] * 10 + ys[0].byteLength }", 62)]
    [InlineData("fn adder<T>(x: T, n: int) -> fn(int) -> int { var held = x; return k => { held = x; return n + k } }", "{ let f = other.adder(\"a\" + \"b\", 4); let g = other.adder(1.0, 5); return f(1) * 10 + g(2) }", 57)]
    [InlineData("fn max<T: Comparable<T>>(a: T, b: T) -> T => a > b ? a : b", "other.max(3, 9) * 10 + (other.max(V(2), V(5)).n)\nstruct V: Comparable<V> { let n: int; fn compareTo(o: V) -> int => n - o.n }", 95)]
    [InlineData("interface Named { fn name() -> string }\nfn length<T: Named>(x: T) -> int => x.name().byteLength", "other.length(A()) * 10 + other.length(B(\"abc\"))\nclass A: other.Named { fn name() -> string => \"a\" + \"b\" }\nstruct B: other.Named { let s: string; readonly fn name() -> string => s }", 23)]
    [InlineData("fn make<T: constructor()>() -> T => T()", "other.make<S>().n + other.make<P>().x\nclass S { let n: int = 4 }\nstruct P { let x: int = 5 }", 9)]
    [InlineData("co fn repeat<T>(x: T, n: int) yields T { for i in 0..n { yield x } }", "{ var t = 0; for x in start other.repeat(\"a\" + \"b\", 3) { t += x.byteLength }; for x in start other.repeat(2, 2) { t += x * 10 }; return t }", 46)]
    [InlineData("fn swap<T>(ref a: T, ref b: T) { let c = a; a = b; b = c }", "{ var a = 1; var b = 2; other.swap(ref a, ref b); var s = \"x\" + \"y\"; var t = \"z\"; other.swap(ref s, ref t); return a * 100 + b * 10 + s.byteLength }", 211)]
    [InlineData("fn same<T>(a: T, b: T) -> bool => a == b\nfn text<T>(a: T) -> string => $\"{a}\"", "(other.same(P(1), P(1)) ? 1 : 0) + (other.same(\"a\" + \"b\", \"ab\") ? 10 : 0) + (other.same(1, 2) ? 100 : 0) + other.text(P(3)).byteLength * 1000 + other.text(44).byteLength\nstruct P { let x: int; fn toString() -> string => \"P\" }", 1013)]
    [InlineData("fn is2<T>(x: any) -> bool => x is T", "(other.is2<string>(\"a\") ? 1 : 0) + (other.is2<S>(S()) ? 10 : 0) + (other.is2<S>(1) ? 100 : 0) + (other.is2<List<int>>([1]) ? 1000 : 0)\nclass S { }", 1011)]
    [InlineData("fn fail<T>(x: T) { throw Bad<T>(x) }\nclass Bad<T>: Exception { let v: T; constructor(x: T): super(\"bad\") { v = x } }", "{ var t = 0; try { other.fail(3) } catch e: other.Bad<string> { t = 1 } catch e: other.Bad<int> { t = e.v * 10 }; try { other.fail(\"a\" + \"b\") } catch e: other.Bad<string> { t += e.v.byteLength }; return t }", 32)]
    [InlineData("fn f<T>(x: T) -> int => 1\nfn f(x: int) -> int => 2\nfn g() -> int => f(\"a\") + f(1)", "other.f(1) * 100 + other.f(\"a\") * 10 + other.g()", 213)]
    [InlineData("struct U { static fn of<T>(x: T) -> int => tag(x); private static fn tag<T>(x: T) -> int => 6; readonly fn with<T>(x: T, n: int) -> int => n + 1 }\nclass C { let n: int = 3; fn add<T>(x: T) -> int => n + count(x); private fn count<T>(x: T) -> int => 1 }", "other.U.of(1) * 100 + other.U().with(\"a\", 4) * 10 + other.C().add(1.5)", 654)]
    // Types.
    [InlineData("class Stack<T> { private let items: List<T> = []; fn push(x: T) { items.add(x) }; fn pop() -> T { let x = items[items.length - 1]; items.removeAt(items.length - 1); return x }; prop count: int => items.length }", "{ let s = other.Stack<int>(); s.push(3); s.push(4); let t = other.Stack<string>(); t.push(\"a\" + \"b\"); return s.pop() * 100 + s.count * 10 + t.pop().byteLength }", 412)]
    [InlineData("struct Pair<A, B> { var a: A; var b: B; fn flip() -> Pair<B, A> => Pair<B, A>(b, a) }", "{ var p = other.Pair<int, string>(3, \"a\" + \"b\"); p.a += 1; let q = p.flip(); return q.b * 10 + q.a.byteLength }", 42)]
    [InlineData("enum Result<T> { Ok(value: T), Bad(code: int); readonly fn or(d: T) -> T => match this { case .Ok(v) => v; case .Bad => d } }\nfn parse(n: int) -> Result<string> => n > 0 ? Result<string>.Ok(\"a\" + \"b\") : Result<string>.Bad(4)", "{ let r = other.parse(1); let e = other.parse(0); return r.or(\"\").byteLength * 100 + e.or(\"xyz\").byteLength * 10 + match e { case .Ok => 0; case .Bad(c) => c } }", 234)]
    [InlineData("class Box<T> { var v: T; constructor(x: T) { v = x } }\nfn make(n: int) -> Box<int> => Box<int>(n)\nfn read(b: Box<int>) -> int => b.v\nfn open(x: any) -> int => x is Box<int> b ? b.v : -1", "{ let a = other.make(3); a.v += 1; let b = other.Box<int>(5); let c: any = other.Box<string>(\"a\" + \"b\"); return a.v * 100 + other.read(b) * 10 + other.open(b) + other.open(c) + (other.make(1) as any is other.Box<int> ? 1000 : 0) }", 1454)]
    [InlineData("class Box<T> { let f: fn(T) -> int = x => secret(); let n: int = count() }\nprivate fn secret() -> int => 40\nprivate fn count() -> int => 2\nfn make() -> Box<int> => Box<int>()", "{ let b = other.Box<int>(); let c = other.make(); let d = other.Box<string>(); return b.n + c.n + d.n }", 6, false)]
    [InlineData("class Box<T> { let f: fn(T) -> int = x => secret(x) }\nprivate fn secret<T>(x: T) -> int => 40\nfn make() -> Box<int> => Box<int>()", "{ let b = other.Box<int>(); let c = other.make(); let d = other.Box<string>(); return b.f(1) + c.f(1) + d.f(\"\") }", 120)]
    [InlineData("abstract class Base<T> { abstract fn get() -> T; virtual fn twice() -> List<T> => [get(), get()] }\nfn use(b: Base<int>) -> int => b.get() + b.twice().length", "other.use(D()) * 10 + E().twice()[1].byteLength\nclass D: other.Base<int> { override fn get() -> int => 3 }\nclass E: other.Base<string> { override fn get() -> string => \"a\" + \"b\" }", 52)]
    [InlineData("class Base<T> { virtual fn name() -> int => 1 }\nclass Mid<T>: Base<T> { override fn name() -> int => 2 }\nfn use(b: Base<int>) -> int => b.name()\nfn mid() -> Base<int> => Mid<int>()", "other.use(other.Base<int>()) * 1000 + other.use(other.Mid<int>()) * 100 + other.use(D()) * 10 + other.mid().name()\nclass D: other.Mid<int> { override fn name() -> int => super.name() + 3 }", 1252)]
    [InlineData("interface Source<T> { fn next() -> T; fn two() -> (T, T) => (next(), next()) }\nfn sum(s: Source<int>) -> int { let (a, b) = s.two(); return a + b }", "{ let c = Count(); let k = Const(4); return other.sum(c) * 10 + other.sum(k) + both(k) * 100 }\nclass Count: other.Source<int> { var n: int = 0; fn next() -> int { n += 1; return n } }\nstruct Const: other.Source<int> { let n: int; readonly fn next() -> int => n }\nfn both<T: other.Source<int>>(x: T) -> int { var y = x; return y.two().1 }", 438)]
    [InlineData("class Node<T> { let v: T; var next: Node<T>? = null; constructor(x: T) { v = x } }\nclass Chain<T> { var head: Node<T>? = null; var length: int = 0; fn add(x: T) { let n = Node<T>(x); n.next = head; head = n; length += 1 } }", "{ let c = other.Chain<string>(); c.add(\"a\" + \"b\"); c.add(\"c\"); return c.length * 10 + (c.head?.next?.v ?? \"\").byteLength }", 22)]
    [InlineData("class Pool<T> { private let p: List<T> = []; event taken(x: T); fn put(x: T) { p.add(x) }; fn take() { taken(p[0]) } }", "{ var got = 0; let p = other.Pool<int>(); p.taken += n => { got += n }; p.put(6); p.take(); return got }", 6)]
    [InlineData("class Grid<T> { private let cells: T[]; let w: int; constructor(w: int, x: T) { this.w = w; cells = Array(w * w, fill: x) }; prop this[x: int, y: int]: T { get => cells[y * w + x]; set { cells[y * w + x] = value } } }", "{ let g = other.Grid<int>(3, 1); g[1, 2] = 7; g[1, 2] += 1; return g[1, 2] * 10 + g[0, 0] }", 81)]
    [InlineData("struct V<T> { let x: T; fn equals(o: V<T>) -> bool => true; fn hash() -> int => 1 }", "(other.V<int>(1) == other.V<int>(2) ? 1 : 0)", 1)]
    [InlineData("class S { let boxes: List<Box<int>> = [Box<int>(3)] }\nclass Box<T> { let v: T; constructor(x: T) { v = x } }", "other.S().boxes[0].v", 3)]
    [InlineData("class Box<T> { let v: T; constructor(x: T) { v = x }; override fn equals(o: Box<T>) -> bool => v == o.v; override fn hash() -> int => 3; override fn toString() -> string => $\"[{v}]\" }\nfn eq(a: any, b: any) -> bool => a == b", "{ let a = other.Box<int>(1); let b = other.Box<int>(1); let s: Set<other.Box<int>> = [a, b]; return (a == b ? 1 : 0) + (other.eq(a, b) ? 10 : 0) + s.length * 100 + $\"{a}\".byteLength * 1000 }", 3111)]
    [InlineData("class Box<T> { let v: T; constructor(x: T) { v = x } }", "{ let b = other.Box<P>(P(3)); let c = other.Box<S>(S()); let d: any = b; return b.v.x * 10 + c.v.n + (d is other.Box<P> ? 100 : 0) }\nstruct P { let x: int }\nclass S { let n: int = 4 }", 134)]
    [InlineData("class Box<out T> { let v: T; constructor(x: T) { v = x } }\nclass A { let n: int = 1 }", "{ let b: readonly other.Box<other.A> = other.Box<B>(B()); return b.v.n }\nclass B: other.A { }", 1)]
    [InlineData("class K<T> { constructor(x: T, n: int = 4) { v = x; m = n }; let v: T; let m: int; static fn of(x: T) -> K<T> => K<T>(x) }", "other.K<int>(1).m * 10 + other.K<string>.of(\"a\" + \"b\").v.byteLength", 42)]
    // Static fields: one for every module.
    [InlineData("class Pool<T> { static var made: int = 0; static fn add() -> int { made += 1; return made } }\nfn more() -> int => Pool<int>.add()", "{ other.Pool<int>.made = 0; other.Pool<string>.made = 0; other.more(); other.Pool<int>.add(); other.more(); other.Pool<string>.made += 5; return other.Pool<int>.made * 10 + other.Pool<string>.made }", 35)]
    // What interfaces give to structs and enums.
    [InlineData("interface I { readonly fn n() -> int; readonly fn twice() -> int => n() + own() }\nprivate fn own() -> int => 40", "use(P(3)) * 10 + use(E.B)\nstruct P: other.I { let x: int; readonly fn n() -> int => x }\nenum E: other.I { A, B; readonly fn n() -> int => int(this) }\nfn use<T: other.I>(x: T) -> int => x.twice()", 471)]
    [InlineData("interface I { readonly fn n() -> int => 1 }", "use(P(1)) + use(P(2))\nstruct P: other.I { let x: int }\nfn use<T: other.I>(x: T) -> int => x.n()", 2)]
    [InlineData("interface I { readonly fn n() -> int; readonly fn all(k: int) -> List<int> { let xs = List<int>(); let f = (i: int) => i * secret; for i in 0..k { xs.add(f(i) + n()) }; return xs } }\nprivate const secret = 3", "use(P(2))\nstruct P: other.I { let x: int; readonly fn n() -> int => x }\nfn use<T: other.I>(x: T) -> int => x.all(3)[2]", 8)]
    // Extensions.
    [InlineData("class S { let n: int = 4 }\nextend S { public fn twice() -> int => n * k(); private fn k() -> int => 2; public prop half: int => n / 2 }\nextend int { public readonly fn plus(k: int) -> int => this + k; public static fn seven() -> int => 7 }", "{ let s = other.S(); return s.twice() * 100 + s.half * 10 + 3.plus(2) + int.seven() * 1000 }", 7825)]
    [InlineData("extend List<T> { public fn final2() -> T => this[this.length - 1] }\nextend string { public readonly fn shout() -> string => this + mark }\nprivate let mark = \"!\"", "{ let xs = [1, 5]; return xs.final2() * 10 + [\"a\", \"b\" + \"c\"].final2().shout().byteLength }", 53)]
    [InlineData("class Box<T> { let v: T; constructor(x: T) { v = x } }\nextend Box<T> { public fn get() -> T => v }\nextend Box<int> { public fn plus(n: int) -> int => v + n }", "other.Box<int>(3).plus(1) * 10 + other.Box<string>(\"a\" + \"b\").get().byteLength", 42)]
    [InlineData("extend P2 { public fn sum() -> int => x + y }\nstruct P2 { let x: int; let y: int }", "{ var p = P(); return p.q.sum() }\nstruct P { var q: other.P2 = other.P2(1, 2) }", 3)]
    [InlineData("struct Vec { let x: int }\nstruct Color { let c: int }\nextend Vec { operator Color(v: Vec) => Color(v.x + own()) }\nprivate fn own() -> int => 1", "{ let c = other.Color(other.Vec(4)); return c.c }", 5)]
    [InlineData("extend (int, string) { public readonly fn sum() -> int => this.0 + this.1.byteLength }\nextend int[] { public fn total() -> int { var t = 0; for x in this { t += x }; return t } }", "{ let p = (3, \"a\" + \"b\"); let xs: int[] = [1, 2]; return p.sum() * 10 + xs.total() }", 53)]
    public void Uses(string other, string body, long expected, bool balanced = true)
    {
        string test = "import other\npublic fn run() -> int " + (body.StartsWith('{') ? body : "=> " + body);
        Check(test, other, expected, balanced);
        Check(test, "import test as _test\n" + other, expected, balanced);
    }

    [Theory]
    [InlineData("class Pool<T> { static var n: int = 1; static constructor { n = 5; count += 1 } }\nvar count: int = 0\nfn n() -> int => Pool<int>.n", "other.n() * 100 + other.Pool<int>.n * 10 + other.Pool<string>.n + other.count * 1000", 2555)]
    [InlineData("struct S<T> { static let Size: int = 4; static var last: (int, string) = (1, \"q\"); let x: T }\nfn last() -> int => S<int>.last.0", "{ other.S<int>.last = (8, \"a\" + \"b\"); return other.last() * 10 + other.S<int>.Size }", 84)]
    [InlineData("class Pool<T> { static let all: List<int> = [start(), 2]; static var tag: string = \"a\" + \"b\" }\nprivate fn start() -> int => 6\nfn length() -> int => Pool<int>.all.length", "{ let n = other.length(); other.Pool<int>.all.add(4); let m = other.length() - n; return m * 100 + other.Pool<int>.all[0] * 10 + other.Pool<string>.tag.byteLength + other.Pool<string>.all.length }", 164)]
    public void InitialValuesOfStaticFieldsAreGivenOnce(string other, string body, long expected) =>
        Check("import other\npublic fn run() -> int " + (body.StartsWith('{') ? body : "=> " + body), other, expected, balanced: false);

    private static void Check(string test, string other, long expected, bool balanced)
    {
        CompileResult result = Compile(test, ("other", other));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(expected, (int)script.Call("run"));
        int before = script.Instance.LiveBlocks;
        long again = (int)script.Call("run");
        if (balanced)
        {
            Assert.Equal(expected, again);
            Assert.Equal(before, script.Instance.LiveBlocks);
        }
    }

    private const string Counter = """
        class Counter<T> {
            static let list: List<int> = [first()]
            static var made: int = 1
            static constructor { made = 10; runs += 1 }
            var held: T
            constructor(x: T) { held = x; made += 1 }
            virtual fn name() -> int => 1
        }
        var runs: int = 0
        fn first() -> int { runs += 100; return 7 }
        """;

    [Theory]
    [InlineData("a b", 2)]
    [InlineData("b a", 2)]
    [InlineData("a", 1)]
    public void ModulesThatDoNotKnowEachOtherShareAType(string order, int loaded)
    {
        CompileResult result = Compile("import a as _a\nimport b as _b", ("other", Counter),
            ("a", "import other.{Counter}\npublic fn go() -> int { let c = Counter<int>(1); Counter<int>.list.add(1); return Counter<int>.made * 10 + Counter<int>.list.length }\npublic fn give() -> any => Counter<int>(5)\npublic fn take(x: any) -> int => x is Counter<int> c ? c.held + c.name() : -1"),
            ("b", "import other.{Counter, runs}\npublic fn go() -> int { let c = Counter<int>(1); Counter<int>.list.add(1); return Counter<int>.made * 10 + Counter<int>.list.length }\npublic fn count() -> int => runs"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using Instance instance = Backends.CreateInstance();
        ThrudModule Named(string name) => ThrudModule.Load(result.Modules.Single(m => m.Name == name).File);
        Assert.Equal(Status.Ok, instance.Load(Named("other")));
        foreach (string name in order.Split(' '))
        {
            Assert.Equal(Status.Ok, instance.Load(Named(name)));
        }

        string[] names = order.Split(' ');
        Assert.Equal(112, Call(instance, names[0], "go"));
        Assert.Equal(123, Call(instance, names[^1], "go"));
        if (loaded == 2)
        {
            // Once for all: the first one loaded.
            Assert.Equal(101, Call(instance, "b", "count"));
        }
    }

    private static int Call(Instance instance, string module, string function)
    {
        var results = new ulong[1];
        Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction(module, function), [], results));
        return (int)results[0];
    }

    [Fact]
    public void AClassGetsItsMethodsFromTheFirstModuleThatMakesObjects()
    {
        // first only names it, middle derives from it, last makes objects of the class and of one below.
        CompileResult result = Compile("import first as _f\nimport middle as _m\nimport last as _l",
            ("other", "class Base<T> { virtual fn name() -> int => 1; virtual fn more(x: T) -> int => 10 }\nclass Mid<T>: Base<T> { override fn name() -> int => 2 }\ninterface Named { fn name() -> int }\nclass Low<T>: Mid<T>, Named { override fn more(x: T) -> int => 30 }"),
            ("first", "import other.{Base, Low, Named}\npublic fn name(b: any) -> int => b is Base<int> x ? x.name() + x.more(1) : -1\npublic fn low(b: any) -> int => (b is Low<int> ? 1 : 0) + (b is Named n ? n.name() * 10 : 0)\npublic fn go() -> int => 0"),
            ("middle", "import other.{Mid}\nimport first\nclass Own: Mid<int> { override fn more(x: int) -> int => 20 }\npublic fn go() -> int => first.name(Own())"),
            ("last", "import other.{Base, Mid, Low}\nimport first\npublic fn go() -> int => first.name(Base<int>()) * 10000 + first.name(Mid<int>()) * 100 + first.name(Low<int>()) + first.low(Low<int>()) * 1000000"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using Instance instance = Backends.CreateInstance();
        foreach (string name in new[] { "other", "first", "middle", "last" })
        {
            Assert.Equal(Status.Ok, instance.Load(ThrudModule.Load(result.Modules.Single(m => m.Name == name).File)));
        }

        Assert.Equal(22, Call(instance, "middle", "go"));
        Assert.Equal((21 * 1000000) + (11 * 10000) + (12 * 100) + 32, Call(instance, "last", "go"));
        Assert.Equal(22, Call(instance, "middle", "go"));
    }

    [Fact]
    public void AFailedLoadLeavesNothingBehind()
    {
        const string Users = "\npublic fn go() -> int { let c = Counter<int>(1); return Counter<int>.made * 10 + c.name() }";
        CompileResult good = Compile("import other.{Counter}\nimport bad\npublic fn go() -> int => Counter<int>(1).name() + bad.n(bad.P(1))", ("other", Counter), ("bad", "struct P { let x: int }\nfn n(p: P) -> int => p.x"), ("user", "import other.{Counter}" + Users));
        CompileResult changed = Compile("import bad\npublic fn go() -> int => bad.n(bad.P(1, 2))", ("bad", "struct P { let x: int; let y: int }\nfn n(p: P) -> int => p.x"));
        Assert.True(good.Success && changed.Success, string.Join("\n", good.Diagnostics.Concat(changed.Diagnostics)));
        ThrudModule Named(CompileResult from, string name) => ThrudModule.Load(from.Modules.Single(m => m.Name == name).File);
        using Instance instance = Backends.CreateInstance();
        Assert.Equal(Status.Ok, instance.Load(Named(good, "other")));
        for (int i = 0; i < 2; i++)
        {
            Assert.Throws<ModuleLoadException>(() => instance.Load(Named(changed, "bad"), Named(good, "test")));
        }

        Assert.Equal(Status.Ok, instance.Load(Named(good, "user")));
        Assert.Equal(111, Call(instance, "user", "go"));
        Assert.Equal(121, Call(instance, "user", "go"));
    }

    [Theory]
    [InlineData("class Box<T> { let v: T; constructor(x: T) { v = x } }", "class Box<T> { let n: int = 1; let v: T; constructor(x: T) { v = x } }")]
    [InlineData("class Box<T> { let v: T; constructor(x: T) { v = x } }", "class Box<T> { let v: T; constructor(x: T) { v = x }; virtual fn f() { } }")]
    [InlineData("class Box<T> { let v: T; static var n: int = 1; constructor(x: T) { v = x; n += 1 } }", "class Box<T> { let v: T; static var n: i64 = 1; constructor(x: T) { v = x; n += 1 } }")]
    public void ATypeThatChangedDoesNotLoad(string before, string after)
    {
        const string Test = "import other.{Box}\npublic fn go() -> int { let b = Box<int>(3); return b.v }";
        CompileResult first = Compile(Test, ("other", before)), second = Compile(Test, ("other", after + "\nfn make() -> any => Box<int>(1)"));
        Assert.True(first.Success && second.Success, string.Join("\n", first.Diagnostics.Concat(second.Diagnostics)));
        using Instance instance = Backends.CreateInstance();
        Assert.Throws<ModuleLoadException>(() => instance.Load(ThrudModule.Load(second.Modules[0].File), ThrudModule.Load(first.Modules[1].File)));
    }

    // Extensions.

    [Theory]
    [InlineData("import more as _more", "1.next()", 2)]
    [InlineData("import more", "1.next() + more.zero()", 2)]
    [InlineData("import more.{zero}", "1.next() + zero()", 2)]
    [InlineData("import front as _front", "1.next()", 2)]
    [InlineData("import front as _front\nimport more as _more", "1.next()", 2)]
    public void ExtensionsComeWithAnImport(string import, string body, int expected)
    {
        CompileResult result = Compile($"{import}\npublic fn run() -> int => {body}", ("more", "extend int { public readonly fn next() -> int => this + 1 }\nfn zero() -> int => 0"), ("front", "public import more"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal((uint)expected, script.Call("run"));
    }

    [Theory]
    [InlineData("import more", "")]
    [InlineData("import more.{zero}", "")]
    [InlineData("import front", "")]
    [InlineData("import more\nimport more.{zero}", "TH9013")]
    public void UsingAnExtensionUsesItsImport(string import, string codes)
    {
        CompileResult result = Compile($"{import}\nfn run() -> int => 1.next()", ("more", "extend int { public readonly fn next() -> int => this + 1 }\nfn zero() -> int => 0"), ("front", "public import more"));
        Assert.Equal(codes, string.Join(" ", result.Diagnostics.Select(d => d.Code)));
    }

    [Theory]
    [InlineData("import a as _a\nimport b as _b\nfn run() -> int => S().next()", "TH2022")]
    [InlineData("import a as _a\nfn run() -> int => S().hidden()", "TH2042")]
    [InlineData("import inner as _inner\nfn run() -> int => S().next()", "TH2042")]
    [InlineData("import a as _a\nimport b as _b\nfn run() -> int => S().n", "")]
    public void ExtensionsThatCannotBeUsed(string test, string code)
    {
        const string Next = "import base.{S}\nextend S { public fn next() -> int => n + 1; private fn hidden() -> int => 1 }";
        CompileResult result = Compile("import base.{S}\n" + test, ("base", "class S { let n: int = 1 }"), ("a", Next), ("b", Next), ("inner", "import a as _a"));
        Assert.Equal(code, string.Join(" ", result.Diagnostics.Select(d => d.Code)));
    }

    [Theory]
    [InlineData("interface Source<out T> { fn next() -> T }\nclass A { let n: int = 1 }\nclass B: A { }\nclass Bs: Source<B> { fn next() -> B => B() }\nfn make() -> Source<B> => Bs()\nfn any1() -> any => Bs()", "{ let s: other.Source<other.A> = other.make(); return s.next().n + (other.any1() is other.Source<other.A> t ? t.next().n * 10 : 0) }", 11)]
    [InlineData("interface Source<out T> { fn next() -> T }\nclass A { let n: int = 1 }\nfn read(s: Source<A>) -> int => s.next().n\nfn test(s: any) -> bool => s is Source<A>", "other.read(Bs()) + (other.test(Bs()) ? 10 : 0)\nclass B: other.A { }\nclass Bs: other.Source<B> { fn next() -> B => B() }", 11)]
    [InlineData("readonly struct Box<out T> { let v: T }\nclass A { let n: int = 1 }\nclass B: A { }\nfn make() -> any => Box<B>(B())", "(other.make() is other.Box<other.A> b ? b.v.n : 0)", 1)]
    [InlineData("interface Source<out T> { fn next() -> T }\nclass Of<T>: Source<T> { let v: T; constructor(x: T) { v = x }; fn next() -> T => v }\nclass A { let n: int = 1 }\nclass B: A { }\nfn make() -> Source<B> => Of<B>(B())", "{ let s: other.Source<other.A> = other.make(); return s.next().n }", 1)]
    public void ConversionsOfVariantTypes(string other, string body, long expected)
    {
        Assert.SkipWhen(Modules.AreApart, NotApart);
        Uses(other, body, expected);
    }

    private const string NotApart = "Conversions by variance to a type that the module of the object does not know are not made between modules compiled apart yet.";

    [Theory]
    [InlineData("maker", "tester")]
    [InlineData("tester", "maker")]
    public void AnObjectConvertsInAModuleThatDoesNotKnowTheOneThatMadeIt(string first, string second)
    {
        Assert.SkipWhen(Modules.AreApart, NotApart);
        const string Base = """
            class A { let n: int = 1 }
            class B: A { }
            interface Source<out T> { fn next() -> T }
            interface Sink<in T> { fn put(x: T) -> int }
            readonly class Box<out T> { let v: T; constructor(x: T) { v = x } }
            readonly struct Cell<out T> { let v: T }
            var made: List<any> = []
            """;
        CompileResult result = Compile("import maker as _m\nimport tester as _t", ("base", Base),
            ("maker", """
                import base.{A, B, Source, Sink, Box, Cell, made}
                interface Own { fn own() -> int }
                class Bs: Source<B>, Own { virtual fn next() -> B => B(); fn own() -> int => 1 }
                class Low: Bs { override fn next() -> B { calls += 1; return B() } }
                class As: Sink<A> { fn put(x: A) -> int => x.n + 5 }
                readonly class Named: Box<B> { constructor(): super(B()) { } }
                public var calls: int = 0
                public fn go() -> int { made.clear(); made.add(Bs()); made.add(Low()); made.add(As()); made.add(Named()); made.add(Box<B>(B())); made.add(Cell<B>(B())); made.add(Box<A>(A())); return made.length }
                """),
            ("tester", """
                import base.{A, B, Source, Sink, Box, Cell, made}
                public fn same(x: any) -> bool => x is Source<B>
                public fn go() -> int {
                    var t = 0
                    for x in made {
                        t *= 10
                        if x is Source<A> s { t += s.next().n }
                        if x is Sink<B> s { t += s.put(B()) }
                        if x is Box<A> b { t += b.v.n + 1 }
                        if x is Cell<A> c { t += c.v.n + 2 }
                        if x is Box<B> { t += 3 }
                    }
                    return t
                }
                """));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using Instance instance = Backends.CreateInstance();
        foreach (string name in new[] { "base", first, second })
        {
            byte[] file = result.Modules.Single(m => m.Name == name).File;
            if (name != "base")
            {
                // With its first instruction broken, the verifier rejects it when everything is linked: nothing of it can stay.
                const int CodeSection = 3;
                byte[] broken = [.. file];
                broken.AsSpan(BitConverter.ToInt32(file, 8 + (CodeSection * 8)), 4).Fill(0xFF);
                ThrudModule bad = ThrudModule.Load(broken);
                Assert.Throws<InvalidModuleException>(() => instance.Load(bad));
            }

            Assert.Equal(Status.Ok, instance.Load(ThrudModule.Load(file)));
        }

        Assert.Equal(7, Call(instance, "maker", "go"));
        Assert.Equal(1165532, Call(instance, "tester", "go"));
    }

    /// <summary>Generic code of a module that uses that of a third one, which the one that calls it does not know.</summary>
    [Theory]
    [InlineData("private var n: int = 5\nprivate fn own() -> int => n\nfn low<T>(x: T, k: int = 3) -> int => own() + k", "private fn own() -> int => 100\nfn mid<T>(x: T) -> int => base.low(x) + own() + base.low([x], 1)", "mid.mid(\"a\" + \"b\") + own()\nfn own() -> int => 1000", 1114)]
    [InlineData("class Box<T> { let v: T; let f: fn() -> int = () => own(); constructor(x: T) { v = x } }\nprivate fn own() -> int => 4", "private fn own() -> int => 100\nclass Two<T> { let a: base.Box<T>; let f: fn() -> int = () => own(); constructor(x: T) { a = base.Box<T>(x) } }", "{ let t = mid.Two<int>(7); return t.a.v * 1000 + t.f() + t.a.f() }", 7104)]
    [InlineData("abstract class Base<T> { protected let v: T; constructor(x: T) { v = x }; abstract fn get() -> T; virtual fn all() -> List<T> => [v, get()]; private fn own() -> int => 2; fn count() -> int => all().length * own() }", "class Mid<T>: base.Base<T> { constructor(x: T): super(x) { }; override fn get() -> T => v; private fn own2() -> int => 50; fn mine() -> int => own2() + count() }", "{ let a = mid.Mid<string>(\"a\" + \"b\"); let b = Low(3); return a.mine() * 1000 + b.mine() * 10 + a.get().byteLength + b.get() }\nclass Low: mid.Mid<int> { constructor(n: int): super(n) { }; override fn get() -> int => v + 2; override fn all() -> List<int> => [1] }", 54527)]
    [InlineData("interface Shape<T> { readonly fn area() -> T; readonly fn both() -> (T, T) => (area(), other()); readonly fn other() -> T => area() }\nfn sum(s: Shape<int>) -> int { let (a, b) = s.both(); return a + b }", "struct Sq<T>: base.Shape<T> { let v: T; readonly fn area() -> T => v }\nfn first<T, S: base.Shape<T>>(s: S) -> T => s.both().0", "{ let s = mid.Sq<int>(4); let t = mid.Sq<string>(\"a\" + \"b\"); let b: any = s; return mid.first<int, mid.Sq<int>>(s) * 100 + mid.first<string, mid.Sq<string>>(t).byteLength * 10 + (b is mid.Sq<int> ? 1000 : 0) }", 1420)]
    [InlineData("class S { let n: int = 4 }\nextend S { public fn next() -> int => n + 1 }\nfn use<T>(s: S, x: T) -> int => s.next()", "import base.{S}\nextend S { public fn next() -> int => n + 2 }\nfn use<T>(x: T) -> int => S().n", "mid.use(1)", 4)]
    [InlineData("class S { let n: int = 4 }\nclass P<T> { let s: S = S(); fn go() -> int => s.next() }\nextend S { public fn next() -> int => n + 1 }", "fn use<T>(x: T) -> int => base.P<T>().go()", "mid.use(1) * 10 + mid.use(\"\")", 55)]
    [InlineData("class Pool<T> { static var free: List<T> = List<T>(); static event used(n: int); static fn give(x: T) { free.add(x); used(free.length) } }", "fn give<T>(x: T) -> int { base.Pool<T>.give(x); return base.Pool<T>.free.length }", "{ var got = 0; let f = (n: int) => { got += n }; mid.give(3); let n = mid.give(4); let m = mid.give(\"a\"); return (n - m) * 10 + got }", 10)]
    [InlineData("struct Id<T> { let n: int }\nenum Opt<T> { Some(v: T), None }\nfn eq(a: any, b: any) -> bool => a == b\nfn text(a: any) -> string => $\"{a}\"", "fn box<T>(n: int, x: T) -> any => (base.Id<T>(n), base.Opt<T>.Some(x))", "{ let a = mid.box(1, \"a\" + \"b\"); let b = mid.box(1, \"ab\"); return (base.eq(a, b) ? 1 : 0) + (a == b ? 10 : 0) + (base.eq(a, mid.box(2, \"ab\")) ? 100 : 0) + (base.text(a) == $\"{b}\" ? 1000 : 0) + (a == mid.box(1, 1) ? 10000 : 0) }", 1011)]
    [InlineData("class K<T> { let v: T; constructor(x: T) { v = x }; override fn equals(o: K<T>) -> bool => v == o.v; override fn hash() -> int => 1 }\nfn has<T>(s: Set<K<T>>, x: T) -> bool => s.contains(K<T>(x))", "fn make<T>(x: T) -> Set<base.K<T>> => [base.K<T>(x)]", "(base.has(mid.make(3), 3) ? 1 : 0) + (base.has(mid.make(\"a\" + \"b\"), \"ab\") ? 10 : 0) + (base.has(mid.make(3), 4) ? 100 : 0)", 11)]
    [InlineData("class C<T> { var x: T; constructor(a: T) { x = a }; co fn go(n: int) yields T { for i in 0..n { yield x } }; prop twice: int { get => 2; set { count = value } }; var count: int = 0; fn with<R>(f: fn(T) -> R) -> C<R> => C<R>(f(x)) }", "fn sum<T>(c: base.C<T>) -> int { var n = 0; for _ in start c.go(3) { n += c.twice }; return n }", "{ let c = base.C<int>(2); c.twice = 5; let d = c.with(x => $\"{x}!\"); return mid.sum(c) * 100 + mid.sum(d) * 10 + d.x.byteLength + c.count }", 667)]
    [InlineData("class Item { var n: int = 3 }\nclass Box<T> { var item: T; constructor(x: T) { item = x } }\nabstract class Act<T> { abstract fn run(b: Box<T>) }\nfn read<T>(a: Act<T>, b: Box<T>) -> T { let i = b.item; a.run(b); return i }", "fn go<T>(a: base.Act<T>, x: T) -> T => base.read(a, base.Box<T>(x))", "mid.go(Drop(), base.Item()).n\nclass Drop: base.Act<base.Item> { override fn run(b: base.Box<base.Item>) { let x = base.Item(); x.n = 9; b.item = x } }", 3)]
    public void ThreeModules(string low, string mid, string body, long expected)
    {
        string test = "import mid\nimport base\npublic fn run() -> int " + (body.StartsWith('{') ? body : "=> " + body);
        foreach (string cycle in new[] { "", "import test as _test\n" })
        {
            CompileResult result = Compile(test, ("mid", "import base\n" + mid), ("base", cycle + low));
            Assert.True(!result.Diagnostics.Any(d => d.Severity == Thrud.Compiler.Diagnostics.DiagnosticSeverity.Error), string.Join("\n", result.Diagnostics));
            using var script = new CompiledScript(result);
            Assert.Equal(expected, (int)script.Call("run"));
        }
    }

    // Errors.

    [Theory]
    [InlineData("fn f<T>(x: T) -> int => x.nothing()", "fn g() -> int => other.f(1)", "other TH2042")]
    [InlineData("fn f<T>(x: T) -> int => g(x)\nfn g<T: Comparable<T>>(x: T) -> int => 1", "class C { }\nfn g() -> int => other.f(C())", "other TH2152")]
    [InlineData("fn f<T: Comparable<T>>(x: T) -> int => 1", "class C { }\nfn g() -> int => other.f(C())", "test TH2152")]
    [InlineData("class P<T: class> { }", "fn g(p: other.P<int>) { }", "test TH2152")]
    [InlineData("class P<T> { private let x: int = 1 }", "fn g(p: other.P<int>) -> int => p.x", "test TH2043")]
    [InlineData("private class P<T> { }", "fn g(p: other.P<int>) { }", "test TH2185")]
    [InlineData("class P<T> { }", "fn g(p: other.P) { }", "test TH2155")]
    [InlineData("class P { }", "fn g(p: other.P<int>) { }", "test TH2156")]
    public void Mistakes(string other, string test, string expected)
    {
        foreach (string cycle in new[] { "", "import test as _test\n" })
        {
            CompileResult result = Compile("import other\n" + test, ("other", cycle + other));
            Assert.Equal(expected, string.Join(", ", result.Diagnostics.Select(d => $"{Path.GetFileNameWithoutExtension(d.Source!.Path)} {d.Code}")));
        }
    }

    [Fact]
    public void GenericsOfACycleGrowTogether()
    {
        CompileResult result = Compile("import other\nfn a<T>(x: T, n: int) { if n > 0 { other.b([x], n - 1) } }\nfn go() { a(1, 3) }", ("other", "import test\nfn b<T>(x: T, n: int) { test.a(x, n) }"));
        Assert.Contains("TH2157", result.Diagnostics.Select(d => d.Code));
        result = Compile("import other\nclass A<T> { var b: other.B<List<T>>? = null }", ("other", "import test\nclass B<T> { var a: test.A<T>? = null }"));
        Assert.Contains("TH2157", result.Diagnostics.Select(d => d.Code));
    }

    [Fact]
    public void CodeOfAnotherModuleSaysWhichInATrace()
    {
        CompileResult result = Compile("import other\npublic fn run() -> int => other.at([1], 4)", ("other", "\n\nfn at<T>(xs: List<T>, i: int) -> T {\n    return xs[i]\n}"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(Status.Exception, script.TryCall("run", out _));
        ulong exception = script.Instance.TakeException();
        string text = script.Instance.DescribeException(exception);
        script.Instance.Release(exception);
        Assert.Contains("at other.at<int>, line 5", text, StringComparison.Ordinal);
        Assert.Contains("at test.run, line 3", text, StringComparison.Ordinal);
    }

    private static CompileResult Compile(string test, params (string Name, string Text)[] others) =>
        Modules.Compile(test, others);
}
