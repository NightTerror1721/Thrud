using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Cancelling a <c>Coroutine&lt;R&gt;</c>, and what a <c>co fn</c>, a <c>co</c> lambda and an event are as values.</summary>
public sealed class CoroutineValueTests
{
    /// <summary><c>note</c> and <c>say</c> write in a line that <c>got</c> gives and clears.</summary>
    private const string Prelude = """
        var log: string = ""
        fn say(s: string) { log = $"{log}{s} " }
        fn note(n: int) { say($"{n}") }
        public fn got() -> string { let l = log; log = ""; return l }

        """;

    [Fact]
    public void CancellingRunsWhatIsPending() => Runs(
        """
        co fn inner() { defer { note(3) }; wait(5.0); note(8) }
        co fn job() -> int {
            defer { note(2) }
            try { inner() } catch e: Exception { note(9) } finally { note(1) }
            return 5
        }
        co fn watcher(c: Coroutine<int>) {
            try { let r = waitFor(c); note(r) } catch e: CancelledException { note(7) }
        }
        public fn run() {
            let c = start job()
            start watcher(c)
            c.cancel()
            c.cancel()
            say($"{c.isCancelled} {c.isFinished} {c.isRunning} {c.result == null} {c.exception == null}")
        }
        """,
        "3 1 2 true true false true true 7||");

    [Fact]
    public void OneThatRunsEndsAtItsNextWait() => Runs(
        """
        class Shared { var c: Coroutine<void>? = null; fn cancel() { let task = c; if task != null { task.cancel() } } }
        co fn child(s: Shared) { s.cancel(); note(1); waitFrame(); note(5) }
        co fn parent(s: Shared) { defer { note(3) }; waitFrame(); start child(s); note(2); waitFrame(); note(9) }
        class Job { var c: Coroutine<int>? = null }
        co fn ends(j: Job) -> int { waitFrame(); let c = j.c; j.c = null; if c != null { c.cancel() }; return 4 }
        co fn result(c: Coroutine<int>) { note(waitFor(c)) }
        co fn fails(s: Shared) { try { waitFrame(); s.cancel(); waitFrame() } finally { let zero = 0; note(1 / zero) } }
        co fn watch(s: Shared) {
            let c = start fails(s)
            s.c = c
            try { waitFor(c) } catch e: DivideByZeroException { note(6) }
            s.c = null
        }
        public fn run() {
            let s = Shared()
            s.c = start parent(s)
            let j = Job()
            let c = start ends(j)
            j.c = c
            start result(c)
            start watch(Shared())
        }
        """,
        "|1 2 3 4 6|5");

    [Fact]
    public void AFailureOfTheCleanupReachesWhoCancels() => Runs(
        """
        co fn job() { defer { let zero = 0; note(1 / zero) }; waitFrame() }
        co fn watch(c: Coroutine<void>) { try { waitFor(c) } catch e: CancelledException { note(2) } }
        public fn run() {
            let c = start job()
            start watch(c)
            try { c.cancel() } catch e: DivideByZeroException { note(1) }
            say($"{c.isCancelled}")
        }
        """,
        "1 true 2|");

    [Fact]
    public void AWaitForAnEventIsLeftWhenCancelled() => Runs(
        """
        class Door { public event opened(n: int); fn open(n: int) { opened(n) } }
        co fn waits(d: Door) { let n = waitFor(d.opened); note(n) }
        public fn run() {
            let d = Door()
            let a = start waits(d)
            start waits(d)
            a.cancel()
            d.open(4)
        }
        """,
        "4|");

    [Fact]
    public void CoroutineFunctionsAsValues() => Runs(
        """
        co fn twice(x: int) -> int { waitFrame(); return x * 2 }
        co fn apply(f: co fn(int) -> int, x: int) -> int { return f(x) + 1 }
        fn launch(f: co fn()) { start f() }
        class Unit {
            var hp: int = 3
            co fn heal(n: int) -> int { waitFrame(); hp += n; return hp }
            fn later() { start co () => { waitFrame(); note(hp) } }
        }
        class Base { virtual co fn act() -> int { waitFrame(); return 1 } }
        class Derived : Base { override co fn act() -> int { waitFrame(); return 2 } }
        co fn all() {
            note(apply(twice, 1))
            let k = 3
            let g = co (x: int) => { waitFrame(); return x + k }
            note(g(1))
            note(apply(g, 2))
            let u = Unit()
            let h = u.heal
            note(h(1))
            let b: Base = Derived()
            let f = b.act
            note(f())
            let c = start f()
            note(waitFor(c))
        }
        public fn run() {
            start all()
            var shared = 1
            launch(co () => { for i in 0..2 { waitFrame(); shared += 1 }; note(shared) })
            shared = 5
            Unit().later()
            let fs: List<co fn()> = [co () => note(1), co () => { waitFrame(); note(2) }]
            for f in fs { start f() }
            let maybe: (co fn(int) -> int)? = twice
            if maybe != null { let c = start maybe(4) }
            say($"{twice == twice} {twice}")
        }
        """,
        "1 true co fn(int) -> int|3 3 2|4 7|6|4|2|2");

    [Fact]
    public void GenericCoroutineFunctionsAsValues() => Runs(
        """
        co fn later<T>(f: co fn(T) -> T, x: T) -> T { waitFrame(); return f(x) }
        co fn same<T>(x: T) -> T { waitFrame(); return x }
        co fn all() {
            note(later(co (x: int) => x + 1, 4))
            say(later(same<string>, "a"))
            let c = start later(co (s: string) => { let t = $"{s}!"; waitFrame(); return t }, "b")
            say(waitFor(c))
        }
        public fn run() { start all() }
        """,
        "|5||a||b!");

    [Fact]
    public void EventsAsValues() => Runs(
        """
        class Creature { let id: int; constructor(id: int) { this.id = id } }
        class Orc : Creature { constructor(id: int): super(id) { } }
        interface Living { event died(who: Orc) }
        class Den : Living {
            public event died(who: Orc)
            public static event opened(n: int)
            public event moved(x: int, y: int)
            public event emptied()
            fn kill(n: int) { died(Orc(n)) }
            fn move() { moved(3, 4) }
            fn empty() { emptied() }
            static fn open(n: int) { opened(n) }
        }

        event tick(n: int)
        fn onAny(c: Creature) { note(c.id) }
        fn hook(e: event(Creature)) { e += onAny }
        fn unhook(e: event(Creature)) { e -= onAny }
        class Holder { let source: event(int); var other: event(int); constructor(e: event(int)) { source = e; other = e } }
        class Owner { let d: Den; constructor(d: Den) { this.d = d }; prop gone: event(Orc) => d.died }
        public fn run() {
            let d = Den()
            hook(d.died)
            d.kill(1)
            unhook(d.died)
            d.kill(2)
            let l: Living = d
            hook(l.died)
            d.kill(3)
            let e = l.died
            e -= onAny
            d.kill(4)
            let h = Holder(Den.opened)
            h.source += note
            h.other += note
            Den.open(5)
            h.other -= note
            h.source -= note
            Den.open(5)
            let t = tick
            let k = 2
            let f = (n: int) => note(n + k)
            t += f
            tick(4)
            t -= f
            tick(4)
            let es: List<event(int)> = [tick, Den.opened]
            for x in es { x += note }
            tick(1)
            Den.open(2)
            for x in es { x -= note }
            es[0] += note
            tick(9)
            es[0] -= note
            let o = Owner(d)
            o.gone += onAny
            d.kill(8)
            o.gone -= onAny
            let maybe: event(Orc)? = d.died
            if maybe != null { maybe += onAny }
            d.kill(7)
            say($"{d.moved} {d.died == d.died} {d.died == Den().died}")
        }
        """,
        "1 3 5 5 6 1 2 9 8 7 event(x: int, y: int) true false");

    [Fact]
    public void WaitingForAnEventThatIsAValue() => Runs(
        """
        class Creature { let id: int; constructor(id: int) { this.id = id } }
        class Orc : Creature { constructor(id: int): super(id) { } }
        interface Living { event died(who: Orc) }
        class Den : Living {
            public event died(who: Orc)
            public static event opened(n: int)
            public event moved(x: int, y: int)
            public event emptied()
            fn kill(n: int) { died(Orc(n)) }
            fn move() { moved(3, 4) }
            fn empty() { emptied() }
            static fn open(n: int) { opened(n) }
        }

        co fn waits(e: event(Creature), m: event(int, y: int), z: event()) {
            let c = waitFor(e)
            note(c.id)
            let p = waitFor(m)
            note(p.0 + p.y)
            waitFor(z)
            note(6)
            let q = waitFor(m, timeout: 0.5)
            note(q == null ? 7 : 8)
            say($"{waitFor(z, timeout: 0.5)}")
        }
        co fn drives(d: Den) { waitFrame(); d.kill(1); waitFrame(); d.move(); waitFrame(); d.empty() }
        public fn run() {
            let d = Den()
            start waits(d.died, d.moved, d.emptied)
            start drives(d)
        }
        """,
        "|1|7|6|7|false");

    [Fact]
    public void EventsOfGenericTypesAsValues() => Runs(
        """
        class Bus<T> {
            public event sent(v: T)
            fn send(v: T) { sent(v) }
            fn both(other: event(T), h: fn(T)) { other += h; let mine = sent; mine += h }
        }
        fn join<T>(e: event(T), h: fn(T)) { e += h }
        public fn run() {
            let a = Bus<int>()
            let b = Bus<int>()
            a.both(b.sent, note)
            a.send(7)
            b.send(8)
            let c = Bus<string>()
            let d = Bus<string>()
            c.both(d.sent, say)
            c.send($"{1}x")
            d.send($"{1}y")
            join(c.sent, say)
            c.send($"{1}z")
        }
        """,
        "7 8 1x 1y 1z 1z");

    [Theory]
    [InlineData("fn f() { let v: co fn(int) = plain }", "TH2008")]
    [InlineData("fn f() { let v: fn(int) = work }", "TH2008")]
    [InlineData("fn f() { let v: co fn(int) = (x: int) => plain(x) }", "TH2008")]
    [InlineData("fn f() { let v: fn(int) = co (x: int) => plain(x) }", "TH2008")]
    [InlineData("fn f(v: co fn(ref int)) { }", "TH2173")]
    [InlineData("fn f(v: co fn(Span<int>)) { }", "TH2173")]
    [InlineData("fn f() { let v = co (s: Span<int>) => { } }", "TH2173")]
    [InlineData("fn f() { let v = work; v(2) }", "TH2176")]
    [InlineData("fn f() { let v = work; start v(2) }", "")]
    [InlineData("fn f() { start co (x: int) => { } }", "TH2180")]
    [InlineData("fn f() { start co () => { yield 1 } }", "TH2178")]
    [InlineData("fn f() { let start = 3; let co1 = start; plain(co1) }", "")]
    [InlineData("fn f() { let a = Array<int>(3, work) }", "TH2008")]
    [InlineData("fn f() { (start work(1)).cancel(3) }", "TH2021")]
    [InlineData("fn f(c: readonly Coroutine<void>) { c.cancel() }", "TH2045")]
    [InlineData("fn f() { let t = tick; t(4) }", "TH2147")]
    [InlineData("fn f() { let t = tick; t += \"a\" }", "TH2008")]
    [InlineData("fn f() { let t: event(string) = tick }", "TH2008")]
    [InlineData("fn f() { let t: event(count: int) = tick; t += plain }", "")]
    [InlineData("fn f() { let t: event(int) = plain }", "TH2008")]
    [InlineData("fn f() { let t: fn(int) = tick }", "TH2008")]
    [InlineData("fn f(e: event(any)) { e += (x: any) => { } }\nfn g() { f(named) }", "")]
    [InlineData("fn f(e: event(string)) { }\nfn g(e: event(any)) { f(e) }", "TH2008")]
    [InlineData("fn f(e: event(a: int, a: int)) { }", "TH2037")]
    [InlineData("fn f(e: event(int)?) { e += plain }", "TH2079")]
    [InlineData("co fn f(e: event(int)?) { waitFor(e) }", "TH2079")]
    [InlineData("fn f(c: C) { let v = c.hidden }", "TH2043")]
    [InlineData("fn f(c: C) { let v = c.shared }", "TH2053")]
    [InlineData("fn f() { let v = C.own }", "TH2054")]
    [InlineData("interface I<out T> { fn a() -> event(T) }", "")]
    [InlineData("interface I<in T> { fn a() -> event(T) }", "TH2165")]
    public void MistakesAreReportedOnce(string source, string code)
    {
        string[] codes = CompiledScript.Codes(
            """
            event tick(n: int)
            event named(name: string)
            fn plain(x: int) { }
            co fn work(x: int) { waitFrame() }
            class C { public event own(); public static event shared(); private event hidden() }

            """ + source);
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

        Assert.Empty(script.Failures);
        Assert.Equal(blocks, script.Instance.LiveBlocks);
    }
}
