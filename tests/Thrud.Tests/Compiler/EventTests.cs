using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Callers, <c>fn this</c>, and events: their subscribers, raises, <c>+=</c> and <c>-=</c>. Each program runs
/// on the VM, and every object it makes, the arrays of subscribers included, must be gone when it ends.
/// </summary>
public sealed class EventTests
{
    private static long Run(string source, string function = "run")
    {
        using var script = new CompiledScript(Types + source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call(function);
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    private const string Types = """
        struct Curve {
            var k: int
            readonly fn this(t: int) -> int => t * k
            readonly fn this(t: int, wrap: bool) -> int => wrap ? t : -t
            readonly fn twice(t: int) -> int => this(t) * 2
        }

        class Box {
            var c: Curve = Curve(k: 3)
            var f: fn(int) -> int = x => x + 1
            fn this() -> int => c(1)
        }

        interface Scale { fn this(t: int) -> int }
        class Square: Scale { fn this(t: int) -> int => t * t }
        class Holder { var s: Scale = Square() }

        class Creature {
            var hp: int = 10
            var log: int = 0
            public event damaged(amount: int)
            public event died()
            public static event born(c: Creature)
            fn hit(amount: int) {
                hp -= amount
                damaged(amount)
                if hp <= 0 { died() }
            }
            fn hitTwice(a: int) { damaged(a); this.damaged(a) }
            fn note(x: int) { log = log * 10 + x }
            static fn make() -> Creature { let c = Creature(); born(c); return c }
        }

        class Orc: Creature {
            fn bite() { hit(3) }
        }

        interface Noisy { event noise(level: int) }
        class Bell: Noisy {
            public event noise(level: int)
            fn ring(n: int) { noise(n) }
        }

        struct Clock {
            static event ticked(n: int)
            static fn tick(n: int) { ticked(n) }
        }

        event step(n: int)
        var total = 0
        fn add(n: int) { total += n }
        fn double(n: int) { total += n * 2 }

        """;

    [Theory]
    // Callers.
    [InlineData("public fn run() -> int { let c = Curve(k: 2); return c(21) }", 42)]
    [InlineData("public fn run() -> int { let c = Curve(k: 2); return c(42, wrap: true) }", 42)]
    [InlineData("public fn run() -> int { let c = Curve(k: 3); return c.twice(7) }", 42)]
    [InlineData("public fn run() -> int { let b = Box(); return b() + 39 }", 42)]
    [InlineData("public fn run() -> int { let b = Box(); return b.c(14) }", 42)]
    [InlineData("public fn run() -> int { let s: Scale = Square(); return s(6) + 6 }", 42)]
    [InlineData("public fn run() -> int { let h = Holder(); return h.s(6) + 6 }", 42)]
    [InlineData("public fn run() -> int { let cs = [Curve(k: 1), Curve(k: 2)]; return cs[1](21) }", 42)]
    [InlineData("public fn run() -> int { let b = Box(); b.f = x => x * 2; return b.f(21) }", 42)]
    // Events.
    [InlineData("public fn run() -> int { let o = Creature(); o.hit(1); return o.hp + 33 }", 42)]
    [InlineData("public fn run() -> int { let o = Creature(); var s = 0; o.damaged += a => { s += a }; o.hit(2); o.hit(3); return s + 37 }", 42)]
    [InlineData("public fn run() -> int { let o = Creature(); var s = 0; let f = (a: int) => { s += a }; o.damaged += f; o.hit(1); o.damaged -= f; o.hit(2); return s + 41 }", 42)]
    [InlineData("public fn run() -> int { let o = Creature(); let n = (a: int) => o.note(a + 1); o.damaged += o.note; o.damaged += n; o.hit(4); o.damaged -= o.note; o.damaged -= n; return o.log - 3 }", 42)]
    [InlineData("public fn run() -> int { let o = Creature(); var s = 0; let f = (a: int) => { s += a }; o.damaged += f; o.damaged += f; o.hit(1); o.damaged -= f; o.hit(20); return s }", 22)]
    [InlineData("public fn run() -> int { let o = Creature(); var s = 0; let f = (a: int) => { s += a }; o.damaged -= f; o.damaged += f; o.damaged -= f; o.damaged -= f; o.hit(1); return s + 42 }", 42)]
    [InlineData("public fn run() -> int { let o = Creature(); var d = 0; o.died += () => { d += 1 }; o.hit(4); o.hit(6); return d * 42 }", 42)]
    [InlineData("public fn run() -> int { let o = Creature(); o.damaged += o.note; o.hitTwice(4); o.damaged -= o.note; return o.log - 2 }", 42)]
    [InlineData("public fn run() -> int { let o = Orc(); var s = 0; o.damaged += a => { s += a }; o.bite(); return s * 14 }", 42)]
    [InlineData("public fn run() -> int { let o = Creature(); o.damaged += o.note; o.damaged += o.note; o.damaged -= o.note; o.hit(7); o.damaged -= o.note; return o.log + 35 }", 42)]
    // Joining and leaving during a raise count from the next one.
    [InlineData("public fn run() -> int { let o = Creature(); var s = 0; let h = (b: int) => { s += 100 }; let g = (a: int) => { s += 1; o.damaged += h }; o.damaged += g; o.hit(1); o.damaged -= g; o.damaged -= h; return s }", 1)]
    [InlineData("public fn run() -> int { let o = Creature(); var s = 0; let g = (a: int) => { s += 10 }; let f = (a: int) => { s += 1; o.damaged -= g }; o.damaged += f; o.damaged += g; o.hit(1); o.hit(1); o.damaged -= f; return s }", 12)]
    [InlineData("public fn run() -> int { let o = Creature(); var s = 0; let r = (a: int) => { s += a; if a > 1 { o.hit(a - 1) } }; o.damaged += r; o.hit(3); o.damaged -= r; return s }", 6)]
    // Static events, those of the module and those of interfaces.
    [InlineData("public fn run() -> int { var n = 0; let f = (c: Creature) => { n += c.hp }; Creature.born += f; let c = Creature.make(); Creature.born -= f; Creature.make(); return n + 32 }", 42)]
    [InlineData("public fn run() -> int { step += add; step += double; step(4); step -= add; step(5); step -= double; step(100); let t = total; total = 0; return t + 20 }", 42)]
    [InlineData("public fn run() -> int { var s = 0; let f = (n: int) => { s += n }; Clock.ticked += f; Clock.tick(42); Clock.ticked -= f; Clock.tick(1); return s }", 42)]
    [InlineData("public fn run() -> int { let b = Bell(); let n: Noisy = b; var s = 0; let f = (l: int) => { s += l }; n.noise += f; b.ring(21); b.ring(21); n.noise -= f; b.ring(5); return s }", 42)]
    [InlineData("fn fn0() { step(1) }\npublic fn run() -> int { fn0(); return 42 }", 42)]
    [InlineData("class K {\n var v: int\n public event e(x: int)\n constructor(v: int) { this.v = v }\n fn fire() { e(v) } }\npublic fn run() -> int { let k = K(21); var s = 0; let f = (x: int) => { s += x }; k.e += f; k.fire(); k.fire(); k.e -= f; return s }", 42)]
    public void Runs(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int { let o = Creature(); o.damaged(1); return 0 }", "TH2147")]
    [InlineData("class Wolf: Creature { fn howl() { damaged(1) } }\npublic fn run() -> int { return 0 }", "TH2147")]
    [InlineData("public fn run() -> int { Creature.born(Creature()); return 0 }", "TH2147")]
    [InlineData("struct P { event moved(x: int) }\npublic fn run() -> int { return 0 }", "TH2145")]
    [InlineData("class P { event moved(ref x: int) }\npublic fn run() -> int { return 0 }", "TH2146")]
    [InlineData("class P { event moved(x: int = 1) }\npublic fn run() -> int { return 0 }", "TH2146")]
    [InlineData("fn r(a: int) -> int => a\npublic fn run() -> int { let o = Creature(); o.damaged += r; return 0 }", "TH2008")]
    [InlineData("public fn run() -> int { let o = Creature(); o.damaged += (a: f64) => {}; return 0 }", "TH2008")]
    [InlineData("public fn run() -> int { let o = Creature(); let e = o.damaged; return 0 }", "TH2001")]
    [InlineData("public fn run() -> int { let o = Creature(); o.damaged = null; return 0 }", "TH2001")]
    [InlineData("class P { private event moved(x: int) }\npublic fn run() -> int { let p = P(); p.moved += x => {}; return 0 }", "TH2043")]
    [InlineData("public fn run() -> int { let o: Creature? = null; o.damaged += a => {}; return 0 }", "TH2079")]
    [InlineData("class Mute: Noisy {}\npublic fn run() -> int { return 0 }", "TH2092")]
    [InlineData("class Q { fn bump() { damaged(1) } }\npublic fn run() -> int { return 0 }", "TH2003")]
    [InlineData("class Q { event e(x: int)\n fn f() { e(true) } }\npublic fn run() -> int { return 0 }", "TH2008")]
    [InlineData("class Q { event e(x: int)\n fn f() { e() } }\npublic fn run() -> int { return 0 }", "TH2021")]
    [InlineData("struct V { static fn this(t: int) -> int => t }\npublic fn run() -> int { return 0 }", "TH2035")]
    [InlineData("public fn run() -> int { let c = Curve(k: 1); let f: fn(int) -> int = c; return 0 }", "TH2008")]
    [InlineData("public fn run() -> int { let c: Curve? = Curve(k: 1); return c(1) }", "TH2079")]
    [InlineData("public fn run() -> int { let e: event(int) = step; return 0 }", "TH2001")]
    [InlineData("class Q { event e()\n var n: int = 0\n fn arm() { e += () => { n += 1 } } }\npublic fn run() -> int { return 0 }", "TH9006")]
    public void Checks(string source, string code) => Assert.Contains(code, CompiledScript.Codes(Types + source));

    [Fact]
    public void RaisingWithoutSubscribersDoesNotAllocate()
    {
        using var script = new CompiledScript(Types + """
            var o: Creature? = null
            public fn setup() { o = Creature() }
            public fn run() -> int { let c = o!; c.hit(1); c.hit(1); step(3); return c.hp }
            """);
        script.Call("setup");
        int blocks = script.Instance.LiveBlocks;
        Assert.Equal(8, (long)script.Call("run"));
        Assert.Equal(blocks, script.Instance.LiveBlocks);
    }
}
