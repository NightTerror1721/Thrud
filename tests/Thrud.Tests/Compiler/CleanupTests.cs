using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// <c>defer</c> and <c>using</c>: cleanup at the end of the block, for any way out, in reverse order. Each
/// program runs on the VM, and every object it makes must be gone when it ends.
/// </summary>
public sealed class CleanupTests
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
        class Log { var v: int = 0; fn add(x: int) { v = v * 10 + x } }

        class Menu: Closeable {
            let log: Log
            let id: int
            constructor(log: Log, id: int) { this.log = log; this.id = id }
            fn close() { log.add(id) }
        }

        interface Shop: Closeable { fn price() -> int }
        class Stall: Shop {
            let log: Log
            constructor(log: Log) { this.log = log }
            fn price() -> int => 7
            fn close() { log.add(9) }
        }

        class Oops: Exception { constructor(): super("oops") { } }

        """;

    [Theory]
    // defer runs when leaving its block, after what follows it, in reverse order.
    [InlineData("public fn run() -> int { let l = Log(); defer { l.add(1) }; l.add(2); return l.v }", 2)]
    [InlineData("public fn run() -> int { let l = Log(); f(l); return l.v }\nfn f(l: Log) { defer { l.add(1) }; defer { l.add(2) }; l.add(3) }", 321)]
    [InlineData("public fn run() -> int { let l = Log(); f(l); return l.v }\nfn f(l: Log) { l.add(1); { defer { l.add(2) }; l.add(3) }; l.add(4) }", 1324)]
    [InlineData("public fn run() -> int { let l = Log(); return f(l) * 100 + l.v }\nfn f(l: Log) -> int { var x = 5; defer { x = 9; l.add(1) }; if x > 0 { return x }; return 0 }", 501)]
    [InlineData("public fn run() -> int { let l = Log(); for i in 1..4 { defer { l.add(0) }; if i == 2 { continue }; l.add(i) }; return l.v }", 10030)]
    [InlineData("public fn run() -> int { let l = Log(); try { f(l) } catch e: Oops { l.add(5) }; return l.v }\nfn f(l: Log) { defer { l.add(1) }; l.add(2); throw Oops(); }", 215)]
    [InlineData("public fn run() -> int { let l = Log(); var i = 0; while i < 3 { i += 1; if i == 2 { defer { l.add(i) }; l.add(8) }; l.add(7) }; return l.v }", 78277)]
    // using closes its value when leaving, also through an interface, and skips null.
    [InlineData("public fn run() -> int { let l = Log(); f(l); return l.v }\nfn f(l: Log) { using m = Menu(l, 1); using n = Menu(l, 2); l.add(3) }", 321)]
    [InlineData("public fn run() -> int { let l = Log(); f(l); return l.v }\nfn f(l: Log) { using _ = Menu(l, 4); l.add(5) }", 54)]
    [InlineData("public fn run() -> int { let l = Log(); return f(l) * 10 + l.v }\nfn f(l: Log) -> int { using s: Shop = Stall(l); return s.price() }", 79)]
    [InlineData("public fn run() -> int { let l = Log(); f(l, null); f(l, Menu(l, 6)); return l.v }\nfn f(l: Log, m: Menu?) { using x = m; l.add(1) }", 116)]
    [InlineData("public fn run() -> int { let l = Log(); try { f(l) } catch { l.add(8) }; return l.v }\nfn f(l: Log) { using m = Menu(l, 3); defer { l.add(4) }; throw Oops() }", 438)]
    // A close of a parent class, and code after a return, which is not emitted.
    [InlineData("class Base: Closeable { let log: Log; constructor(log: Log) { this.log = log }; fn close() { log.add(5) } }\nclass Child: Base { constructor(log: Log): super(log) { } }\npublic fn run() -> int { let l = Log(); f(l); return l.v }\nfn f(l: Log) { using c = Child(l); l.add(1) }", 15)]
    [InlineData("fn g() -> int => 3\npublic fn run() -> int { return 4; try { return g() } catch { return 5 } }", 4)]
    [InlineData("public fn run() -> int { let l = Log(); f(l); return l.v }\nfn f(l: Log) { return; using m = Menu(l, 1); defer { l.add(2) } }", 0)]
    // The cleanup does not see a narrowing of what follows it.
    [InlineData("public fn run() -> int { let l = Log(); f(l, null); f(l, 3); return l.v }\nfn f(l: Log, x: int?) { defer { l.add(x ?? 7) }; if x == null { return }; l.add(x) }", 733)]
    public void Runs(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int { var n = 0; f(n); return n }\nfn f(n: int) -> int { var c = n; defer { c = c * 2 + 1 }; c += 3; if c > 2 { return c }; return 0 }", 0)]
    [InlineData("public fn run() -> int => f(4)\nfn f(n: int) -> int { var c = 0; for i in 0..n { defer { c += 1 }; if i == 2 { break } }; return c }", 3)]
    public void RunsWithoutHandlers(string source, long expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void CleanupThatCannotThrowNeedsNoHandler()
    {
        // Only arithmetic of locals: the deferred code is copied on each way out, with no region or handler.
        string plain = CompiledScript.Disassemble("public fn f(x: int) -> int { var c = x; defer { c = c + 1 }; if c > 2 { return c * 3 }; return c }");
        Assert.DoesNotContain("catch", plain, StringComparison.Ordinal);

        // What the cleanup itself does does not matter; a call after it can throw, so it also runs for an exception.
        Assert.DoesNotContain("catch", CompiledScript.Disassemble("fn g() { }\npublic fn f(x: int) -> int { defer { g() }; return x }"), StringComparison.Ordinal);
        string guarded = CompiledScript.Disassemble("fn g() { }\npublic fn f(x: int) -> int { var c = x; defer { c = 0 }; g(); return c }");
        Assert.Contains("catch any in", guarded, StringComparison.Ordinal);
    }
}
