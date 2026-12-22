using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>start</c>, the functions that wait and <c>Coroutine&lt;R&gt;</c>, run frame by frame.</summary>
public sealed class WaitTests
{
    /// <summary><c>note</c> and <c>say</c> write in a line that <c>got</c> gives and clears.</summary>
    private const string Prelude = """
        var log: string = ""
        fn say(s: string) { log = $"{log}{s} " }
        fn note(n: int) { say($"{n}") }
        public fn got() -> string { let l = log; log = ""; return l }

        """;

    [Fact]
    public void FramesAndTime() => Runs(
        """
        co fn walk(n: int) {
            for i in 0..n { note(i + 1); waitFrame() }
            note(9)
        }
        co fn timed() { wait(2); note(5); wait(0.5); note(6); waitReal(2.0); note(7); waitFrames(2); note(8) }
        public fn run() {
            start walk(3)
            start timed()
        }
        """,
        "1|2|3 5|9 6||7||8|");

    [Fact]
    public void CoroutinesToWaitFor() => Runs(
        """
        co fn work(n: int) -> int { waitFrames(n); return n * 11 }
        co fn boom(n: int) -> int { waitFrames(n); return 1 / (n - n) }
        co fn boss() {
            let a = start work(2)
            note(waitFor(a))
            note(waitFor(a))
            let r = waitFor(start work(5), timeout: 1)
            note(r ?? 7)
            try { note(waitFor(start boom(1))) } catch e: DivideByZeroException { note(3) }
            note(waitAny(start work(4), start work(1), start work(1)))
            waitAll(start work(1), start work(2))
            note(4)
        }
        public fn run() {
            start boss()
        }
        """,
        "||22 22|7|3|1||4|");

    [Fact]
    public void EventsToWaitFor() => Runs(
        """
        class Orc {
            public event hit(amount: int, who: string)
            public event died()
            public event named(name: string)
            public fn hurt(n: int) { hit(n, $"x{n}") }
            public fn die() { died() }
            public fn call(s: string) { named(s) }
        }
        co fn watch(orc: Orc) {
            let h = waitFor(orc.hit)
            note(h.amount)
            note(h.who.byteLength)
            let n = waitFor(orc.named)
            note(n.byteLength)
            waitFor(orc.died)
            note(1)
            let t = waitFor(orc.named, timeout: 2)
            note(if t == null { 6 } else { 5 })
            let u = waitFor(orc.died, timeout: 2)
            note(if u { 8 } else { 9 })
        }
        co fn act(orc: Orc) {
            orc.hurt(3)
            waitFrame()
            orc.hurt(4)
            orc.call("hello")
            orc.die()
            waitFrame()
            orc.call("abc")
            orc.call("abcd")
            waitFrame()
            orc.die()
            wait(3)
            orc.die()
        }
        public fn run() {
            let orc = Orc()
            orc.died += () => note(2)
            start watch(orc)
            start act(orc)
        }
        """,
        "3 2|2 5||2 1||6|2 8||");

    [Fact]
    public void ConditionsAndStates() => Runs(
        """
        var ready: bool = false
        struct P { var x: int; var name: string }
        co fn make(n: int) -> P { waitFrame(); return P(n, $"p{n}") }
        co fn nothing() { waitFrame() }
        co fn text() -> string { return "abc" }
        co fn boss() {
            var i = 0
            waitUntil(() => ready)
            note(1)
            waitWhile(() => { i += 1; return i < 3 })
            note(i)
            let c = start make(4)
            note(if c.isRunning { 1 } else { 2 })
            note(if c.result == null { 1 } else { 2 })
            let p = waitFor(c)
            note(p.x + p.name.byteLength)
            note(c.result?.x ?? 0)
            note(if c.isFinished && !c.isCancelled { 1 } else { 2 })
            note(if c.exception == null { 1 } else { 2 })
            let v: Coroutine<void> = start nothing()
            note(if waitFor(v, timeout: 5) { 1 } else { 2 })
            note((start text()).result?.byteLength ?? 0)
        }
        co fn setter() { wait(1); ready = true }
        public fn run() {
            start boss()
            start setter()
        }
        """,
        "||1||3 1 1|6 4 1 1|1 3|||");

    [Fact]
    public void MethodsAndDispatch() => Runs(
        """
        abstract class Unit { abstract co fn act(n: int) -> int; co fn rest() { waitFrame(); note(50) } }
        class Orc: Unit { var hp: int = 3; override co fn act(n: int) -> int { waitFrame(); hp += n; return hp } }
        class Elf: Unit { override co fn act(n: int) -> int { let x = waitFor(start Orc().act(n)); return x * 2 } }
        interface Doer { co fn go(s: string) -> string }
        class A: Doer { co fn go(s: string) -> string { waitFrame(); return $"{s}!" } }
        struct V { var x: int; readonly co fn twice() -> V { waitFrame(); return V(x * 2) } }
        class T { static co fn two() -> (a: int, b: string) { waitFrame(); return (2, "two") } }
        co fn boss(us: List<Unit>, d: Doer) {
            for u in us { note(waitFor(start u.act(4))); u.rest() }
            say(waitFor(start d.go("hey")))
            note(waitFor(start V(21).twice()).x)
            let t = waitFor(start T.two())
            say($"{t.a}{t.b}")
            let all: List<Coroutine<int>> = [start us[0].act(1), start us[1].act(1)]
            for c in all { note(waitFor(c)) }
        }
        public fn run() { start boss([Orc(), Elf()], A()); }
        """,
        "|7|50|14|50|hey!|42|2two|8 8");

    [Fact]
    public void ResultsOfEveryKind() => Runs(
        """
        class Creature { var hp: int = 5 }
        class Wolf: Creature { }
        co fn find<T>(x: T, n: int) -> T? { waitFrames(n); return if n > 1 { x } else { null } }
        co fn fun() -> fn(int) -> int { let k = 3; waitFrame(); return (x) => x * k }
        co fn wolf() -> Wolf { waitFrame(); return Wolf() }
        co fn maybe() -> int? { return null }
        co fn boss() {
            note((waitFor(start find("abc", 2)) ?? "").byteLength)
            note((waitFor(start find("abc", 1)) ?? "").byteLength)
            note(waitFor(start find(7, 2)) ?? 0)
            note(waitFor(start fun())(5))
            let c: Coroutine<Creature> = start wolf()
            note(waitFor(c).hp)
            let r: Creature? = c.result
            note(r?.hp ?? 0)
            note(waitFor(start maybe()) ?? 8)
            note((start maybe()).result ?? 9)
            note(waitFor(start maybe(), timeout: 1) ?? 7)
        }
        public fn run() { start boss(); }
        """,
        "||3|0||7|15|5 5 8 9 7|");

    [Fact]
    public void EventsOfEveryKind() => Runs(
        """
        event started(n: int)
        interface Bell { event rang(name: string, times: int) }
        class Big: Bell { public event rang(name: string, times: int); public fn ring(n: int) { rang("big", n) } }
        class Box<T> { public event changed(value: T); public static event any(n: int); var v: T; constructor(v: T) { this.v = v }; public fn set(v: T) { this.v = v; changed(v); any(1) } }
        struct P { var x: int; var y: string }
        co fn a() { note(waitFor(started)); note(waitFor(started)) }
        co fn b(x: Bell) { let r = waitFor(x.rang); say(r.name); note(r.times) }
        co fn c(x: Box<string>) { say(waitFor(x.changed)); let v = waitFor(Box<string>.any, timeout: 9); note(v ?? 0) }
        co fn d(x: Box<P>) { let p = waitFor(x.changed); say($"{p.x}{p.y}") }
        co fn boss() {
            let big = Big(); let s = Box("a"); let p = Box(P(1, "one"))
            start a(); start b(big); start c(s); start d(p)
            started(4)
            waitFrame()
            started(5)
            big.ring(3)
            s.set("str")
            p.set(P(2, "two"))
            waitFrame()
            s.set("other")
        }
        public fn run() { start boss(); }
        """,
        "4|5 big 3 str 2two|1||||||");

    [Fact]
    public void Exceptions() => Runs(
        """
        co fn fail(n: int) -> int { waitFrames(n); return 1 / (n - n) }
        co fn deep(n: int) -> int { try { if n == 0 { wait(1); return waitFor(start fail(1)) }; return deep(n - 1) + 1 } finally { note(n) } }
        co fn all() { try { waitAll(start fail(3), start fail(1), start fail(2)) } catch e: DivideByZeroException { note(77) } }
        co fn any() { note(waitAny(start fail(3), start fail(1))) }
        co fn done() -> int { return 3 }
        co fn now() { note(waitAny(start fail(2), start done(), start done())); waitAll(start done(), start done()); note(waitFor(start done())); note(waitFor(start done(), timeout: 0) ?? 9) }
        co fn boss() { try { note(deep(3)) } catch e: Exception { say(e.message) }; let d = start deep(1); try { waitFor(d) } catch e: DivideByZeroException { note(5) }; if d.exception is Exception { note(6) } }
        public fn run() { start boss(); start all(); start any(); start now(); }
        """,
        "1 3 3|1|0 1 2 3 Division by zero.|77|0 1 5 6||||");

    [Fact]
    public void WeakAndTwoThatWakeEachOther() => Runs(
        """
        class Node { weak var next: Node? = null; var held: Coroutine<int>? = null }
        co fn own(n: Node) -> int { waitFrame(); note(if n.next == null { 0 } else { 1 }); return 4 }
        co fn first() { let a = Node(); let b = Node(); a.next = b; a.held = start own(a); note(waitFor(a.held!)); a.held = null }
        event ping(n: int)
        event pong(n: int)
        co fn p1() { for i in 0..5 { let n = waitFor(ping); note(n); pong(n + 1) } }
        co fn p2() { for i in 0..5 { let n = waitFor(pong); note(n); ping(n + 1) } }
        co fn selfish() { let c = me; try { waitFor(c!) } catch e: InvalidCoroutineException { note(99) } }
        var me: Coroutine<void>? = null
        co fn setMe() { waitFrame(); note(if me == null { 0 } else { 1 }); try { waitFor(me!) } catch e: InvalidCoroutineException { note(98) }; me = null }
        public fn run() { start first(); start p1(); start p2(); ping(1); me = start setMe(); }
        """,
        "1 2 3 4 5 6 7 8 9 10|0 1 98 4|||||||");

    [Fact]
    public void ValuesOfEveryShape() => Runs(
        """
        struct S { var a: int; var b: f64; var c: string; var d: bool; var e: i64 }
        co fn big() -> S { waitFrame(); return S(1, 2.5, "c", true, 5000000000) }
        event data(s: S, t: i64, u: bool, v: u8, w: char, x: f32, f: fn() -> int)
        co fn w() { let d = waitFor(data); let f = d.f; say($"{d.s.a}{d.s.b}{d.s.c}{d.s.d}{d.s.e} {d.t} {d.u} {d.v} {d.w} {d.x} {f()}") }
        co fn boss() { let s = waitFor(start big()); say($"{s.a} {s.b} {s.c} {s.d} {s.e}"); start w(); let k = 8; data(s, -7, true, 200, 'ñ', 0.5, () => k); data(s, 0, false, 0, 'a', 0, () => 0) }
        public fn run() { start boss(); }
        """,
        "|1 2.5 c true 5000000000 12.5ctrue5000000000 -7 true 200 ñ 0.5 8|||||||");

    [Fact]
    public void NestedStarts() => Runs(
        """
        co fn gen() yields int { start side(); yield 1; defer { start side() }; yield 2 }
        co fn side() { waitFrame(); note(7) }
        co fn boss() { for x in start gen() { note(x); waitFrame() } }
        co fn inner() -> int { let c = start side(); return waitFor(start deep(c)) }
        co fn deep(c: Coroutine<void>) -> int { waitFor(c); return 12 }
        class Door { public event open(n: int); public fn go(n: int) { open(n) } }
        co fn many(d: Door, id: int) { let n = waitFor(d.open); note(id * 10 + n); d.go(n + 1) }
        co fn half(d: Door) { let x = waitFor(d.open, timeout: 1); note(x ?? -1); let y = waitFor(d.open, timeout: 0); note(y ?? -2) }
        co fn main2(d: Door) { note(waitFor(start inner())); for i in 1..4 { start many(d, i) }; d.go(1); waitFrame(); start half(d) }
        public fn run() { start boss(); start main2(Door()); }
        """,
        "1|7 2 7 12 11 21 31||7 -1|-2||||");

    [Fact]
    public void InsideOtherExpressions() => Runs(
        """
        fn pick(a: Coroutine<int>, b: Coroutine<int>) -> int { return (a.result ?? 0) + (b.result ?? 0) }
        co fn v(n: int) -> int { if n > 0 { waitFrames(n) }; return n }
        co fn both() { let a = start v(1); let b = start v(2); let s = waitFor(a) + waitFor(b) * (if waitAny(a, b) == 0 { 10 } else { 100 }); note(s); note(pick(a, b))
         let m: Map<int, Coroutine<int>> = [1: a, 2: b]; note(waitFor(m[2])); let x: any = a; say($"{a}"); note(if a == b { 1 } else { 0 })
         var t = 0; for i in 0..3 { if i == 1 { continue }; t += waitFor(start v(i)) }; note(t)
         let q = [waitFor(start v(1)), waitFor(start v(0))]; note(q[0] * 10 + q[1])
         match waitFor(start v(1)) { case 1 => note(5)
         case _ => note(6) }
         while waitFor(start v(1)) < 1 { }
         note(8) }
        public fn run() { start both(); }
        """,
        "||21 3 2 coroutine 0||2|10|5|8|");

    [Fact]
    public void TheLimitIsForEachStretch()
    {
        using var script = new CompiledScript(Prelude + """
            co fn spin(n: int) { waitFrame(); var i = 0; while i < n { i += 1 }; note(i) }
            co fn watch() { try { waitFor(start spin(100_000)) } catch e: CancelledException { note(-1) } }
            event ping(n: int)
            event pong(n: int)
            co fn p1() { while true { let n = waitFor(ping); pong(n + 1) } }
            co fn p2() { while true { let n = waitFor(pong); say(if n % 1000 == 0 { "k" } else { "" }); ping(n + 1) } }
            public fn run() { start spin(100); start watch(); start spin(200) }
            public fn endless() { start p1(); start p2(); ping(1) }
            """, new InstanceOptions { InstructionBudget = 20_000 });
        script.Call("run");
        script.Frame();
        Assert.Equal("100 200 -1", Got(script));
        Assert.Contains("BudgetExhausted", Assert.Single(script.Failures));

        // Two that wake each other do not hold the frame: they go on in the next one.
        script.Call("endless");
        script.Frame();
        script.Frame();
        Assert.Single(script.Failures);
    }

    [Fact]
    public void FailuresThatNobodyWaitsFor()
    {
        using var script = new CompiledScript(Prelude + """
            co fn fail(n: int) -> int { waitFrames(n); return 1 / (n - n) }
            co fn any() { note(waitAny(start fail(1), start fail(2))) }
            co fn late() { let c = start now(); note(if c.exception == null { 0 } else { 1 }) }
            co fn now() { throw Exception("now") }
            public fn run() { start any(); start late(); start now() }
            """);
        script.Call("run");
        Assert.StartsWith("Exception: now", Assert.Single(script.Failures));
        script.Frame();
        Assert.Single(script.Failures);
        script.Frame();
        Assert.StartsWith("DivideByZeroException", script.Failures[1]);
        Assert.Equal("1 0", Got(script));
    }

    /// <summary>Each start runs inside the one before, on the stack of the machine: as deep as calls of the host.</summary>
    [Fact]
    public void StartsInsideStartsHaveALimit()
    {
        using var script = new CompiledScript(Prelude + """
            var n: int = 0
            co fn down() { n += 1; start down() }
            co fn top() { waitFrame(); start down() }
            public fn run() { start top() }
            public fn count() -> int => n
            """);
        script.Call("run");
        script.Frame();
        Assert.Contains("StackOverflow", Assert.Single(script.Failures));
        Assert.InRange((int)script.Call("count"), 90, 100);
    }

    /// <summary>One that has ended, and then a wait that fails: the next wait is a whole one.</summary>
    [Fact]
    public void AWaitThatFailsLeavesNothingForTheNext()
    {
        using var script = new CompiledScript(Prelude + """
            var me: Coroutine<void>? = null
            co fn done() { }
            co fn boss() {
                waitFrame()
                try { waitAny(start done(), me!) } catch e: InvalidCoroutineException { note(1) }
                me = null
                waitFrame()
                note(2)
            }
            public fn run() { me = start boss() }
            """);
        script.Call("run");
        script.Frame();
        Assert.Equal("1", Got(script));
        script.Frame();
        Assert.Equal("2", Got(script));
    }

    [Fact]
    public void AWaitTakesFewInstructions()
    {
        string code = CompiledScript.Disassemble("""
            public co fn f() { waitFrame() }
            public co fn g() { wait(1.5) }
            """);
        Assert.Equal(1, code.Split("coroutine.").Length - 1);
        Assert.Equal(2, code.Split("Yield").Length - 1);
    }

    [Theory]
    [InlineData("fn f() { wait(1) }", "TH2182")]
    [InlineData("fn f() { let g = () => waitFrame() }", "TH2182")]
    [InlineData("co fn f() yields int { waitFrame(); yield 1 }", "TH2177")]
    [InlineData("co fn f() { defer { wait(1) } }", "TH2179")]
    [InlineData("co fn f() { try { waitFrame() } finally { waitFrame() } }", "TH2179")]
    [InlineData("co fn f() { waitFor(3) }", "TH2183")]
    [InlineData("co fn f() { waitAll(c(), start c()) }", "TH2183")]
    [InlineData("co fn f(x: Coroutine<int>?) { waitFor(x) }", "TH2079")]
    [InlineData("co fn f(x: B?) { waitFor(x.e) }", "TH2079")]
    [InlineData("co fn f() { waitAny() }", "TH2184")]
    [InlineData("co fn f() { waitFrame(1) }", "TH2184")]
    [InlineData("co fn f() { waitFor(start c(), limit: 1) }", "TH2184")]
    [InlineData("co fn f() { wait(\"a\") }", "TH2008")]
    [InlineData("co fn f() { waitUntil(() => 3) }", "TH2008")]
    [InlineData("fn f() { start wait(1) }", "TH2180")]
    [InlineData("fn f() { start c() }", "")]
    [InlineData("fn f() { let x: Coroutine<string> = start c() }", "TH2008")]
    [InlineData("fn f() { let x: Coroutine<void> = start c() }", "TH2008")]
    [InlineData("fn f() { (start c()).bindTo(1) }", "TH2001")]
    [InlineData("fn f() { (start c()).stop() }", "TH2042")]
    [InlineData("fn f() { let x = (start v()).result }", "TH2042")]
    [InlineData("fn f() { let x = start c(); x.isRunning = true }", "TH2045")]
    [InlineData("co fn f() { waitAny(start c()) }", "")]
    [InlineData("co fn f() { waitFor(start c()) }", "")]
    [InlineData("fn f(x: any) -> bool => x is Coroutine<int>", "TH2001")]
    [InlineData("fn waitFrame() { }\nfn f() { waitFrame() }", "")]
    [InlineData("class Coroutine<T> { var x: T? = null }\nfn f(c: Coroutine<int>) -> int? => c.x", "")]
    [InlineData("co fn f() { let s: Span<int> = Array<int>(3); waitFrame(); let x = s[0] }", "TH2181")]
    [InlineData("interface I<in T> { fn a() -> Coroutine<T> }", "TH2165")]
    [InlineData("co fn f() { waitFor(P.e) }", "TH2043")]
    public void MistakesAreReportedOnce(string source, string code)
    {
        string[] codes = CompiledScript.Codes("co fn c() -> int { return 1 }\nco fn v() { }\nclass B { public event e() }\nclass P { private static event e() }\n" + source);
        Assert.Equal(code.Length == 0 ? [] : [code], codes);
    }

    private static string Got(CompiledScript script)
    {
        ulong text = script.Call("got");
        string result = script.Instance.GetString(text);
        script.Instance.Release(text);
        return result.Trim();
    }

    /// <summary>Runs <c>run</c> and then frames of a second, and compares what each wrote, separated by bars.</summary>
    private static void Runs(string source, string expected)
    {
        using var script = new CompiledScript(Prelude + source);
        int blocks = script.Instance.LiveBlocks;
        script.Call("run");
        string[] lines = expected.Split('|');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                script.Frame();
            }

            Assert.Equal((i, lines[i]), (i, Got(script)));
        }

        Assert.Equal(blocks, script.Instance.LiveBlocks);
    }
}
