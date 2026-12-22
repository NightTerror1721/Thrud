using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>co fn</c>, <c>yields</c> and the generators that <c>start</c> makes.</summary>
public sealed class GeneratorTests
{
    /// <summary>What <c>run</c> prints; every object must be gone at the end.</summary>
    private static string Run(string source, bool hashesAddresses = false)
    {
        using var script = new CompiledScript(source, hashesAddresses: hashesAddresses);
        var lines = new List<string>();
        script.Instance.Output = (_, line) => lines.Add(line);
        int before = script.Instance.LiveBlocks;
        script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return string.Join('|', lines);
    }

    [Fact]
    public void NextGivesEachValueAndThenNull() => Assert.Equal("321 2 1 -1 -1", Run("""
        co fn countdown(from: int) yields int {
            var i = from
            while i > 0 { yield i; i -= 1 }
        }
        public fn run() -> int {
            var sum = 0
            for n in start countdown(3) { sum = sum * 10 + n }
            let g = start countdown(2)
            let a = g.next() ?? -1
            let b = g.next() ?? -1
            let c = g.next() ?? -1
            let d = g.next() ?? -1
            print($"{sum} {a} {b} {c} {d}")
            return sum
        }
        """));

    [Fact]
    public void CancellingRunsWhatIsDeferred() => Assert.Equal("a0 a1 [end a]b0 b1 [end b]|c0c1[end c]|d0[end d]null", Run("""
        var log = ""
        class Node { let name: string
          constructor(name: string) { this.name = name } }
        co fn nodes(prefix: string, n: int) yields Node {
            defer { log += "[end " + prefix + "]" }
            for i in 0..n { yield Node($"{prefix}{i}") }
        }
        co fn all() yields Node {
            nodes("a", 2)
            for x in start nodes("b", 5) { if x.name == "b2" { return }; yield x }
        }
        public fn run() -> int {
            for x in start all() { log += x.name + " " }
            log += "|"
            for x in start nodes("c", 5) { log += x.name; if x.name == "c1" { break } }
            log += "|"
            let g = start nodes("d", 5)
            log += (g.next()?.name ?? "null")
            g.cancel()
            log += (g.next()?.name ?? "null")
            let never = start nodes("e", 5)
            never.cancel()
            print(log); log = ""
            return 1
        }
        """));

    [Fact]
    public void MethodsThatAreDispatched() => Assert.Equal("9x 0p0 9x 0p0 0p0 1.5p1 |510 5 308 510 308", Run("""
        abstract class Shape { abstract co fn points() yields (float, string)
          co fn twice() yields (float, string) { this.points(); points() } }
        class Sq: Shape { let n: int
          constructor(n: int) { this.n = n }
          override co fn points() yields (float, string) { for i in 0..n { yield (1.5 * float(i), $"p{i}") } } }
        class Sq2: Sq { constructor(): super(1) { }
          override co fn points() yields (float, string) { yield (9.0, "x"); super.points() } }
        interface Source { co fn items(k: int) yields int { yield k } }
        class S1: Source { co fn items(k: int) yields int { yield k; yield k * 2 } }
        class S2: Source { }
        struct V: Source { var a: int
          readonly co fn items(k: int) yields int { yield a; yield a + k } }
        fn sum(s: Source) -> int { var t = 0
          for x in start s.items(5) { t = t * 100 + x }
          return t }
        fn gsum<T: Source>(s: T) -> int { var t = 0
          for x in start s.items(5) { t = t * 100 + x }
          return t }
        public fn run() -> int {
          var text = ""
          for p in start Sq2().twice() { text += $"{p.0}{p.1} " }
          let s: Shape = Sq(2)
          for p in start s.points() { text += $"{p.0}{p.1} " }
          print(text)
          print($"{sum(S1())} {sum(S2())} {sum(V(3) as! Source)} {gsum(S1())} {gsum(V(3))}")
          return 1 }
        """));

    [Fact]
    public void GenericGenerators() => Assert.Equal("<0><1><2><3>abab77abmz123", Run("""
        co fn mapped<T, U>(g: Generator<T>, f: fn(T) -> U) yields U { for x in g { yield f(x) } }
        co fn range(n: int) yields int { for i in 0..n { yield i } }
        co fn repeat<T>(x: T, n: int) yields T { for i in 0..n { yield x } }
        class Tree<T> { var left: Tree<T>?; var right: Tree<T>?; let value: T
          constructor(value: T, left: Tree<T>?, right: Tree<T>?) { this.value = value; this.left = left; this.right = right }
          co fn walk() yields T { if let l = left { l.walk() }
            yield value
            if let r = right { r.walk() } } }
        public fn run() -> int {
          var t = ""
          for s in start mapped(start range(4), (x: int) => $"<{x}>") { t += s }
          for s in start repeat("ab", 2) { t += s }
          for s in start repeat(7, 2) { t += $"{s}" }
          let tree = Tree<string>("m", Tree<string>("a", null, Tree<string>("b", null, null)), Tree<string>("z", null, null))
          for s in start tree.walk() { t += s }
          let tn = Tree<int>(2, Tree<int>(1, null, null), Tree<int>(3, null, null))
          for s in start tn.walk() { t += $"{s}" }
          print(t)
          return 1 }
        """));

    [Fact]
    public void ErrorsAndWaysOutOfALoop() => Assert.Equal("1FboomG20G11G2", Run("""
        var log = ""
        co fn risky() yields int { try { yield 1; throw Exception("boom") } catch e: ArgumentException { log += "no" } finally { log += "F" } }
        co fn catcher() yields int { try { yield 1; yield 2 } catch e { log += "caught" } finally { log += "G" } }
        fn pick(g: Generator<int>) -> int { for x in g { if x == 2 { return x * 10 } }; return 0 }
        public fn run() -> int {
          try { for x in start risky() { log += $"{x}" } } catch e { log += e.message }
          for x in start catcher() { break }
          log += $"{pick(start catcher())}"
          let g = start catcher()
          outer: for a in 0..3 { for x in g { if x == 1 { continue outer }; log += "never" } }
          let gs = [start catcher(), start catcher()]
          for g2 in gs { log += $"{g2.next() ?? 0}" }
          gs[0].cancel()
          log += $"{try? gs[1].next()}"
          print(log); log = ""
          return 1 }
        """));

    [Fact]
    public void ValuesOfEveryShape() => Assert.Equal("1,0,5,0,9,0,0s00.5z;1s10.5null;2s20.5z;q-w[none]255 7 121312141213121 3 x 5", Run("""
        class H { var fx: int[3] }
        var held: H? = null
        co fn f() yields int { var k: int[3]; k[0] = 1; k[2] = 5; for x in k { yield x }; for x in held!.fx { yield x } }
        co fn big() yields (int, string, float, string?) { for i in 0..3 { yield (i, $"s{i}", 0.5, i == 1 ? null : "z") } }
        co fn opt() yields string? { yield "q"; yield null; yield "w" }
        co fn i8s() yields u8 { yield 255; yield 7 }
        co fn nested(depth: int) yields int { if depth > 0 { nested(depth - 1); yield depth; nested(depth - 1) } }
        co fn empty() yields int { }
        co fn boxed() yields any { yield 3 as! any; yield "x" }
        public fn run() -> int {
          held = H(); held!.fx[1] = 9
          var t = ""
          for x in start f() { t += $"{x},"; if x == 9 { held = null } }
          for v in start big() { let (a, b, c, d) = v; t += $"{a}{b}{c}{d ?? "null"};" }
          for o in start opt() { t += o ?? "-" }
          let g = start opt(); g.next(); t += $"[{g.next() ?? "none"}]"
          for u in start i8s() { t += $"{u} " }
          for n in start nested(4) { t += $"{n}" }
          for n in start empty() { t += "never" }
          for n in start boxed() { t += $" {n}" }
          let e = start empty(); t += $" {e.next() ?? 5}"
          print(t); return 1 }
        """));

    [Fact]
    public void GeneratorsInFieldsListsAndArguments() => Assert.Equal("1 1 The coroutine cannot be resumed or suspended here. true 1 2|3", Run("""
        co fn loop() yields int { var g: Generator<int>? = null; yield 1 }
        class Cell { var g: Generator<int>? = null; var n = 0
          co fn evil() yields int { this.g = null; n += 1; yield n; n += 1; yield n }
          co fn selfy() yields int { let me = g!; yield 1; let x = me.next(); yield x ?? 0 } }
        fn use(g: readonly Generator<int>) { }
        co fn cat() yields string { yield "a" }
        fn wide(g: Generator<string?>) -> int { var n = 0; for x in g { n += 1 }; return n }
        class A { }
        class B: A { }
        co fn bs() yields B { yield B(); yield B() }
        fn count(g: Generator<A>) -> int { var n = 0; for x in g { n += 1 }; return n }
        public fn run() -> int {
          let c = Cell()
          c.g = start c.evil()
          let v = c.g!.next() ?? 0
          c.g = start c.selfy()
          let a = c.g!.next() ?? 0
          var said = "no"
          try { c.g!.next() } catch e { said = $"{e.message}" }
          print($"{v} {a} {said} {c.g!.next() == null} {wide(start cat())} {count(start bs())}")
          c.g = null
          let list = List<Generator<int>>()
          list.add(start loop()); list.add(start loop())
          var m = 0
          for g in list { m += g.next() ?? 0 }
          let f = () => start loop()
          for x in f() { m += x }
          print($"{m}")
          return 1 }
        """));

    [Fact]
    public void ExtensionsCapturesAndDefaults() => Assert.Equal("fin|321012 2 4 6 1 2,2,11,11a57z61<1><2><3> 123-1 w1", Run("""
        class Node { public var n = 4
          constructor(n: int) { this.n = n } }
        extend Node { co fn down() yields int { var i = n; while i > 0 { yield i; i -= 1 } } }
        extend int { readonly co fn times() yields int { for i in 0..this { yield i } } }
        fn inc(ref x: int) { x += 10 }
        co fn nums() yields int { yield 1; yield 2; yield 3 }
        co fn nodes() yields Node { yield Node(1); yield Node(2) }
        co fn keep() yields int { var x = 1; let f = () => { x += 1; return x }; yield f(); x = 10; yield f(); yield x }
        co fn vals(a: string, b: Node, c: int = 7) yields string { yield a; yield $"{b.n}"; yield $"{c}" }
        co fn tryAll() yields int { try { yield 1; throw Exception("in") } catch e { yield 2 } finally { print("fin") }; yield 3 }
        public fn run() -> int {
          let three = 3
          var t = ""
          for x in (start Node(3).down()) { t += $"{x}" }
          for x in start three.times() { t += $"{x}" }
          let fs = List<fn() -> int>()
          for x in start nums() { fs.add(() => x * 2) }
          for f in fs { t += $" {f()}" }
          let ns = List<fn() -> int>()
          for x in start nodes() { ns.add(() => x.n) }
          for f in ns { t += $" {f()}" }
          for x in start keep() { t += $",{x}" }
          for x in start vals("a", Node(5)) { t += x }
          for x in start vals(c: 1, b: Node(6), a: "z") { t += x }
          for x in start tryAll() { t += $"<{x}>" }
          let g = start nums()
          let h = () => g.next() ?? -1
          t += $" {h()}{h()}{h()}{h()}"
          while let v = (start nums()).next() { t += $" w{v}"; break }
          print(t)
          return 1 }
        """));

    [Fact]
    public void CleanupAcrossGenerators() => Assert.Equal("1|inner fin|1|bad|7|d1|d2|d3|closed|closed|-1|tf|fin|inner fin|inner fin|inner fin|outer end|9", Run("""
        co fn inner() yields int { try { yield 1; yield 2 } finally { print("inner fin") } }
        co fn outer() yields int { for x in start inner() { yield x }; print("outer end") }
        co fn bad() yields int { yield 1; throw Exception("bad") }
        co fn throwsInFin() yields int { try { yield 1 } finally { print("tf"); throw Exception("fin") } }
        co fn deep(n: int) yields int { if n == 0 { yield 7; return }; try { deep(n - 1) } finally { print($"d{n}") } }
        class Res: Closeable { constructor() { }
          fn close() { print("closed") } }
        co fn used() yields int { using r = Res(); yield 1; yield 2 }
        public fn run() -> int {
          for x in start outer() { print($"{x}"); break }
          try { for x in start bad() { print($"{x}") } } catch e { print(e.message) }
          for x in start deep(3) { print($"{x}"); break }
          for x in start used() { break }
          let g = start used(); g.next(); g.cancel(); g.cancel(); print($"{g.next() ?? -1}")
          try { for x in start throwsInFin() { break } } catch e { print(e.message) }
          var n = 0
          for a in start outer() { for b in start inner() { n += a * b; if b == 1 { continue } } }
          print($"{n}")
          return 1 }
        """));

    [Fact]
    public void GenericDispatchAndIdentity() => Assert.Equal("2 q 1 2 2|2|f8|f9|89-1 true true|89|2|true false", Run("""
        interface Src<T> { co fn all() yields T }
        class Base<T> { public var v: T
          constructor(v: T) { this.v = v }
          virtual co fn all() yields T { yield v } }
        class Two<T>: Base<T>, Src<T> { constructor(v: T): super(v) { }
          override co fn all() yields T { yield v; super.all() } }
        fn first<T>(b: Base<T>) -> List<T> { let r = List<T>()
          for x in start b.all() { r.add(x) }
          return r }
        fn viaI<T>(b: Src<T>) -> int { var n = 0
          for x in start b.all() { n += 1 }
          return n }
        class Bag<T> { var items: List<T> = List<T>()
          co fn each() yields T { for x in items { yield x } }
          fn add(x: T) { items.add(x) }
          fn count() -> int { var n = 0; for x in start each() { n += 1 }; return n } }
        co fn inf() yields int { var i = 0; try { while true { yield i; i += 1 } } finally { for x in start small() { print($"f{x}") } } }
        co fn small() yields int { yield 8; yield 9 }
        class A { }
        public fn run() -> int {
          print($"{first(Two<int>(3)).length} {first(Two<string>("q"))[1]} {first(Base<A>(A())).length} {viaI(Two<string>("z"))} {viaI(Two<int>(1))}")
          let b = Bag<string>(); b.add("a"); b.add("b"); print($"{b.count()}")
          for x in start inf() { if x > 2 { break } }
          let g = start small()
          let o: Generator<int>? = g
          print($"{g.next() ?? 0}{o?.next() ?? 0}{o?.next() ?? -1} {g == o} {g.next() == null}")
          o?.cancel()
          let h = start small()
          print($"{(h.next() ?? 0) * 10 + (h.next() ?? 0)}")
          var s = Set<Generator<int>>(); _ = s.add(g); _ = s.add(g); _ = s.add(h); print($"{s.length}")
          let k: any = g; print($"{k == g} {k is A}")
          return 1 }
        """, hashesAddresses: true));

    /// <summary>The game has nowhere to receive a value: a generator it calls ends with an error, and other co fns just run.</summary>
    [Fact]
    public void TheHostCannotCallAGenerator()
    {
        using var script = new CompiledScript("""
            public class Node { }
            public co fn count() yields Node { yield Node() }
            public co fn twice(n: int) -> int { return n * 2 }
            """);
        int before = script.Instance.LiveBlocks;
        Assert.Equal(6ul, script.Call("twice", 3));
        Assert.Equal(Status.Exception, script.TryCall("count", out _));
        script.Instance.Release(script.Instance.TakeException());
        Assert.Equal(before, script.Instance.LiveBlocks);
    }

    private const string Declarations = """
        co fn w(n: int) -> int { return n * 2 }
        co fn g() yields int { yield 1 }

        """;

    [Theory]
    [InlineData("co fn f() -> int { return w(3) + w(4) }", "")]
    [InlineData("fn f() { w(1) }", "TH2176")]
    [InlineData("fn f() { for x in g() { } }", "TH2176")]
    [InlineData("fn f() { yield 1 }", "TH2178")]
    [InlineData("co fn f() { g() }", "TH2177")]
    [InlineData("co fn f() yields int { w(1) }", "TH2177")]
    [InlineData("co fn f() yields string { g() }", "TH2177")]
    [InlineData("co fn f() yields int { defer { g() }; yield 1 }", "TH2179")]
    [InlineData("co fn f() yields int { try { yield 1 } finally { yield 2 } }", "TH2179")]
    [InlineData("co fn f(ref x: int) { }", "TH2173")]
    [InlineData("co fn f(x: Span<int>) { }", "TH2173")]
    [InlineData("co fn f() yields int -> int { return }", "TH2173")]
    [InlineData("fn f() yields int { }", "TH2174")]
    [InlineData("co fn f() yields int { return 3 }", "TH2027")]
    [InlineData("fn f() { start w(3) }", "")]
    [InlineData("fn f() { let v = g }", "TH2001")]
    [InlineData("stack struct R { var s: Span<int>\n readonly co fn m() yields int { yield s[0] } }", "TH2173")]
    [InlineData("extend Span<int> { co fn each() yields int { yield this[0] } }", "TH2173")]
    [InlineData("fn f(x: Generator<int>, s: Set<int>) { x.next(); s.add(1) }", "")]
    [InlineData("struct Q { var x: int\n co fn m() { x = 1 } }", "TH2173")]
    [InlineData("co fn f() yields int { let s: Span<int> = Array<int>(3); yield 3; yield s[0] }", "TH2181")]
    [InlineData("co fn f() yields int { let s: Span<int> = Array<int>(3); yield s[0] }", "")]
    [InlineData("co fn f() yields int { let s: Span<int> = Array<int>(3); for x in s { yield x } }", "TH2181")]
    [InlineData("co fn f(a: int[]) yields int { for ref x in a { yield x } }", "")]
    [InlineData("co fn f(a: int[]) yields int { for ref x in a { yield x; x += 1 } }", "TH2181")]
    [InlineData("co fn f(a: int[]) yields int { for ref x in a { x += 1 }; for x in a { yield x } }", "")]
    [InlineData("co fn f() -> int { let s: Span<int> = Array<int>(3); let r = w(s.length); return r }", "")]
    [InlineData("co fn f() -> int { let s: Span<int> = Array<int>(3); let r = w(s.length) + s[0]; return r }", "TH2181")]
    [InlineData("co fn f<T>(a: T[]) yields T { let s: Span<T> = a; while true { yield s[0] } }", "TH2181")]
    [InlineData("fn f(x: readonly Generator<int>) { x.next() }", "TH2045")]
    [InlineData("fn f(x: Generator<int>?) { for y in x { } }", "TH2079")]
    [InlineData("fn f(x: Generator<int>) { for ref y in x { } }", "TH2128")]
    [InlineData("fn f(x: Generator<int>) { x.map(1) }", "TH2001")]
    [InlineData("fn f(x: any) -> bool => x is Generator<int>", "TH2001")]
    [InlineData("interface I { co fn a() yields int }\nclass C: I { fn a() { } }", "TH2175")]
    [InlineData("interface I { co fn a() yields int }\nclass C: I { co fn a() yields string { } }", "TH2175")]
    [InlineData("class A { virtual co fn a() { } }\nclass B: A { override fn a() { } }", "TH2175")]
    [InlineData("interface I<in T> { co fn a() yields T }", "TH2165")]
    [InlineData("co fn f() yields (int, int, int, int, int, int, int, int, int, int, int, int, int, int, int, int, string) { yield (1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, \"a\") }", "TH2001")]
    public void MistakesAreReportedOnce(string source, string code) =>
        Assert.Equal(code.Length == 0 ? [] : [code], CompiledScript.Codes(Declarations + source));
}
