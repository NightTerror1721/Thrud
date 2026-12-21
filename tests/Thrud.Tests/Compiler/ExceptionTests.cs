using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// <c>throw</c>, <c>try</c> with typed and filtered <c>catch</c> clauses, <c>finally</c> on every way out, and
/// <c>try?</c>. Exceptions of the script, of the VM and of the host are caught the same way. Each program runs
/// on the VM, and every object it makes, the exceptions included, must be gone when it ends.
/// </summary>
public sealed class ExceptionTests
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
        class GameError: Exception {
            var code: int
            constructor(code: int): super("game") { this.code = code }
        }

        class Log { var v: int = 0; fn add(x: int) { v = v * 10 + x } }

        fn fail(code: int) -> int { throw GameError(code) }

        """;

    [Theory]
    // Script exceptions, by class, with the first clause that matches.
    [InlineData("public fn run() -> int { try { return fail(7) } catch e: GameError { return e.code } }", 7)]
    [InlineData("public fn run() -> int { try { return fail(7) } catch e { return e.message == \"game\" ? 4 : 0 } }", 4)]
    [InlineData("public fn run() -> int { try { return fail(7) } catch e: ArgumentException { return 1 } catch e: GameError { return 2 } }", 2)]
    [InlineData("public fn run() -> int { try { throw Exception(\"x\") } catch e: GameError { return 1 } catch { return 2 } }", 2)]
    [InlineData("public fn run() -> int { var r = 0; try { r = 1; fail(3); r = 5 } catch { r += 10 }; return r }", 11)]
    [InlineData("public fn run() -> int { try { return 1 } catch { return 2 } }", 1)]
    // The exception escapes the inner try when no clause takes it.
    [InlineData("public fn run() -> int { try { try { fail(4) } catch e: ArgumentException { return 1 } } catch e: GameError { return e.code * 10 }; return 0 }", 40)]
    // Filters: a false one passes to the next clause, and the exception goes on when none takes it.
    [InlineData("public fn run() -> int { try { fail(5) } catch e: GameError if e.code == 4 { return 1 } catch e: GameError if e.code == 5 { return 2 } catch { return 3 }; return 0 }", 2)]
    [InlineData("public fn run() -> int { try { fail(6) } catch e: GameError if e.code == 4 { return 1 } catch e: GameError { return e.code }; return 0 }", 6)]
    [InlineData("public fn run() -> int { try { try { fail(6) } catch e: GameError if e.code == 4 { return 1 } } catch e: GameError { return e.code + 100 }; return 0 }", 106)]
    [InlineData("public fn run() -> int { try { try { fail(6) } catch e if e.message == \"nope\" { return 1 } } catch e: GameError { return e.code + 100 }; return 0 }", 106)]
    // Rethrow, and an exception thrown from a catch, which the same try does not take.
    [InlineData("public fn run() -> int { try { try { fail(8) } catch e: GameError { throw } } catch e: GameError { return e.code }; return 0 }", 8)]
    [InlineData("public fn run() -> int { try { try { fail(8) } catch e: GameError { throw GameError(e.code + 1) } catch { return 1 } } catch e: GameError { return e.code }; return 0 }", 9)]
    [InlineData("public fn run() -> int { try { try { fail(8) } catch e: GameError { throw Exception(\"wrap\", e) } } catch e { return (e.inner as GameError)!.code }; return 0 }", 8)]
    // Thrown from a variable and from a field, which keep their own references.
    [InlineData("public fn run() -> int { let g = GameError(3); var n = 0; for i in 0..3 { try { throw g } catch e: GameError { n += e.code } }; return n + g.code }", 12)]
    [InlineData("fn mk(c: int) -> GameError => GameError(c)\npublic fn run() -> int { try { throw mk(5) } catch e: GameError { return e.code } }", 5)]
    [InlineData("class Holder { var err: GameError = GameError(4) }\npublic fn run() -> int { let h = Holder(); var n = 0; for i in 0..2 { try { throw h.err } catch e: GameError { n += e.code } }; return n + h.err.code }", 12)]
    // A try with nothing in it protects no instruction: its handlers have no entry in the table.
    [InlineData("public fn run() -> int { try { } catch { return 1 }; let l = Log(); try { } finally { l.add(2) }; return l.v }", 2)]
    // Exceptions of the VM.
    [InlineData("public fn run() -> int { var z = 0; try { return 10 / z } catch e: DivideByZeroException { return -1 } }", -1)]
    [InlineData("public fn run() -> int { let a = [1, 2, 3]; var i = 5; try { return a[i] } catch e: IndexOutOfRangeException { return -2 } }", -2)]
    [InlineData("public fn run() -> int { var g: GameError? = null; try { return g!.code } catch e: NullReferenceException { return -3 } }", -3)]
    [InlineData("public fn run() -> int { let e: Exception = Exception(\"x\"); try { return (e as! GameError).code } catch c: InvalidCastException { return -4 } }", -4)]
    [InlineData("public fn run() -> int { var z = 0; try { return 10 / z } catch { return -5 } }", -5)]
    // finally, on every way out.
    [InlineData("public fn run() -> int { let l = Log(); try { l.add(1) } finally { l.add(2) }; return l.v }", 12)]
    [InlineData("public fn run() -> int { let l = Log(); try { try { l.add(1); fail(0) } finally { l.add(2) } } catch { l.add(3) }; return l.v }", 123)]
    [InlineData("public fn run() -> int { let l = Log(); try { l.add(1); fail(0) } catch { l.add(2) } finally { l.add(3) }; return l.v }", 123)]
    [InlineData("public fn run() -> int { let l = Log(); try { try { fail(0) } catch { l.add(1); fail(1) } finally { l.add(2) } } catch { l.add(3) }; return l.v }", 123)]
    [InlineData("public fn run() -> int { let l = Log(); return ret(l) * 1000 + l.v }\nfn ret(l: Log) -> int { var x = 5; try { l.add(1); return x } finally { x = 9; l.add(2) } }", 5012)]
    [InlineData("public fn run() -> int { let l = Log(); for i in 1..4 { try { if i == 2 { continue }; l.add(i) } finally { l.add(0) } }; return l.v }", 10030)]
    [InlineData("public fn run() -> int { let l = Log(); for i in 1..4 { try { if i == 2 { break }; l.add(i) } finally { l.add(0) } }; return l.v }", 100)]
    [InlineData("public fn run() -> int { let l = Log(); var i = 0; while i < 5 { i += 1; try { try { if i == 2 { break } } finally { l.add(1) } } finally { l.add(2) } }; return l.v }", 1212)]
    [InlineData("public fn run() -> int { let l = Log(); return nested(l) * 1000 + l.v }\nfn nested(l: Log) -> int { try { try { return 7 } finally { l.add(1) } } finally { l.add(2) } }", 7012)]
    [InlineData("public fn run() -> int { let l = Log(); try { l.add(1) } finally { for i in 2..4 { l.add(i) } }; try { l.add(4) } finally { var j = 5; while j < 7 { l.add(j); j += 1 } }; return l.v }", 123456)]
    [InlineData("public fn run() -> int { let l = Log(); try { try { fail(0) } finally { try { fail(1) } catch { l.add(1) } } } catch { l.add(2) }; return l.v }", 12)]
    // try? and ?? throw.
    [InlineData("public fn run() -> int { let a = try? fail(3); let b = try? 4; return (a ?? -1) * 10 + (b ?? -1) }", -6)]
    [InlineData("public fn run() -> int { let g: GameError? = null; try { let x = g ?? throw GameError(9); return x.code } catch e: GameError { return e.code } }", 9)]
    [InlineData("public fn run() -> int { let g: GameError? = GameError(2); let x = g ?? throw GameError(9); return x.code }", 2)]
    [InlineData("public fn run() -> int { var n = 0; for i in 0..3 { try { n += i < 2 ? i + 1 : throw GameError(10) } catch e: GameError { n += e.code } }; return n }", 13)]
    [InlineData("fn pick(i: int) -> int => i > 0 ? i : throw GameError(i)\npublic fn run() -> int { try { return pick(4) + pick(0) } catch e: GameError { return e.code - 1 } }", -1)]
    // A lambda in a finally returns from itself, and one in a catch captures the exception.
    [InlineData("public fn run() -> int { var n = 0; try { n = 1 } finally { let f: fn(int) -> int = x => { return x * 2 }; n = f(n) }; return n }", 2)]
    [InlineData("public fn run() -> int { var f: fn() -> int = () => 0; try { fail(6) } catch e: GameError { f = () => e.code }; return f() }", 6)]
    // A catch in a loop takes a new exception each time, and the last one is released when the function ends.
    [InlineData("public fn run() -> int { var n = 0; for i in 0..5 { try { fail(i) } catch e: GameError { n += e.code } }; return n }", 10)]
    // A return from a catch runs the finally; values in registers live through the region into the handler.
    [InlineData("public fn run() -> int { let l = Log(); return r(l) * 100 + l.v }\nfn r(l: Log) -> int { try { fail(1) } catch { return 5 } finally { l.add(1) }; return 0 }", 501)]
    [InlineData("struct V { var x: int; var y: int }\npublic fn run() -> int { var v = V(x: 1, y: 2); var s = \"a\"; try { v.x = 3; s = \"b\"; v.y = fail(1) } catch { v.y = v.y * 10 + v.x; s = s + \"c\" }; return s == \"bc\" ? v.y : -1 }", 23)]
    [InlineData("let g: int? = try? fail(1)\nlet h: int? = try? 2\npublic fn run() -> int => (g ?? 10) + (h ?? 100)", 12)]
    [InlineData("public fn run() -> int { let l = Log(); try { try { fail(1) } catch { try { l.add(1) } finally { l.add(2) }; fail(2) } finally { l.add(3) } } catch e: GameError { l.add(e.code) }; return l.v }", 1232)]
    public void Runs(string source, long expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void UncaughtExceptionReachesTheHostWithItsTrace()
    {
        using var script = new CompiledScript(Types + "public fn run() -> int { let l = Log(); try { return fail(3) } finally { l.add(1) } }");
        int before = script.Instance.LiveBlocks;
        Assert.Equal(Status.Exception, script.TryCall("run", out _));
        ulong exception = script.Instance.TakeException();
        Assert.Equal("test.GameError", script.Instance.TypeNameOf(exception));
        string description = script.Instance.DescribeException(exception);
        script.Instance.Release(exception);
        Assert.StartsWith("test.GameError: game", description, StringComparison.Ordinal);
        Assert.Contains("test.fail", description, StringComparison.Ordinal);
        Assert.Contains("test.run", description, StringComparison.Ordinal);
        Assert.Equal(before, script.Instance.LiveBlocks);
    }

    [Fact]
    public void TryCostsNothingWhenNothingIsThrown()
    {
        // The protected code is the same as without the try: only the table of handlers and the handler's code are added.
        string plain = CompiledScript.Disassemble("fn g(x: int) -> int => x + 1\npublic fn f(x: int) -> int { var r = g(x); return r }");
        string guarded = CompiledScript.Disassemble("fn g(x: int) -> int => x + 1\npublic fn f(x: int) -> int { var r = 0; try { r = g(x) } catch { r = -1 }; return r }");
        Assert.Contains("catch any in", guarded, StringComparison.Ordinal);
        Assert.DoesNotContain("catch", plain, StringComparison.Ordinal);

        // A module emits the constructors of std only for the classes it builds.
        Assert.DoesNotContain("<std Exception>.constructor", guarded, StringComparison.Ordinal);
        Assert.Contains("<std Exception>.constructor", CompiledScript.Disassemble("public fn f() { throw Exception(\"x\") }"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("var t = (1, 2); try { t = (5, boom(1)) } catch { }; return t.0 * 10 + t.1", 12)]
    [InlineData("var t = (1, 2); let m = 2147483647; try { t = (5, checked(m + 1)) } catch { }; return t.0 * 10 + t.1", 12)]
    [InlineData("var t = (1, 2); let z = 0; try { t = (5, 1 / z) } catch { }; return t.0 * 10 + t.1", 12)]
    [InlineData("var t = (0, (1, 2)); try { t.1 = (5, boom(1)) } catch { }; return t.1.0 * 10 + t.1.1", 12)]
    [InlineData("var t: int? = null; try { t = boom(1) } catch { }; return t ?? -1", -1)]
    [InlineData("var t: int? = 7; try { t = boom(1) } catch { }; return t ?? -1", 7)]
    [InlineData("var t: int? = 7; try { t = boom(0) } catch { }; return t ?? -1", 1)]
    [InlineData("var t: int? = 7; t = try? boom(1); return t ?? -1", -1)]
    [InlineData("var t: int? = 7; t = try? boom(0); return t ?? -1", 1)]
    [InlineData("var t = (1, 2); try { t = (boom(1), 5) } catch { }; return t.0 * 10 + t.1", 12)]
    [InlineData("var t = (1, 2); try { t = (boom(0), 5) } catch { }; return t.0 * 10 + t.1", 15)]
    [InlineData("var t = (1, 2); let b = boom(0); try { t = b == 1 ? (5, boom(1)) : (6, 7) } catch { }; return t.0 * 10 + t.1", 12)]
    [InlineData("var t = (\"a\", 12); try { t = (\"b\" + \"c\", boom(1)) } catch { }; return t.0 == \"a\" ? t.1 : 0", 12)]
    [InlineData("var t = (1, 2); var r = 0; try { try { t = (5, boom(1)) } finally { r = t.0 * 10 + t.1 } } catch { }; return r", 12)]
    [InlineData("var t = (1, 2); try { try { boom(1) } catch { t = (5, boom(1)) } } catch { }; return t.0 * 10 + t.1", 12)]
    [InlineData("var t = (1, 2); for i in 0..2 { try { if i == 0 { continue }; t = (5, boom(1)) } catch { } }; return t.0 * 10 + t.1", 12)]
    [InlineData("var t = (1, 2); try { t = (5, boom(0)) } catch { }; return t.0 * 10 + t.1", 51)]
    public void AnAssignmentThatThrowsLeavesTheVariableAsItWas(string body, int expected)
    {
        using var script = new CompiledScript($$"""
            fn boom(n: int) -> int { if n > 0 { throw Exception("b") }; return 1 }
            public fn run() -> int { {{body}} }
            """);
        int before = script.Instance.LiveBlocks;
        Assert.Equal(expected, (int)(uint)script.Call("run"));
        Assert.Equal(before, script.Instance.LiveBlocks);
    }
}
