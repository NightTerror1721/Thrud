using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Vm;

public sealed class ExceptionTests
{
    private const string Errors = """
        import type std.Exception
        import type std.ArithmeticException
        import type std.DivideByZeroException
        import type std.NullReferenceException
        public class GameError : Exception {
          code: i32
        }
        class Guard {
          x: i32
        }
        fn divide(a: i32, b: i32) -> (i32) {
          strong guard
          New guard, Guard
          DivS32 a, a, b
          Ret1 a
        }

        """;

    [Fact]
    public void HandlersAreChosenByType()
    {
        using var script = new Script(Errors + """
            public fn f(a: i32, b: i32) -> (i32) {
              strong e, guard
              New guard, Guard
            start:
              Mov w0, a
              Mov w1, b
              Call w0, divide
            end:
              Ret1 w0
            null:
              LoadK32 a, -1
              Ret1 a
            arithmetic:
              IsType a, e, DivideByZeroException
              AddK32 a, a, 100
              Ret1 a
              try start..end catch NullReferenceException -> null, e
              try start..end catch ArithmeticException -> arithmetic, e
            }
            """);
        Assert.Equal(5ul, script.Call("f", 10, 2));
        Assert.Equal(101ul, script.Call("f", 10, 0));
        Assert.Equal(100ul, script.Call("f", 0x80000000, 0xFFFFFFFF));
        script.AssertNoLeaks();
    }

    [Fact]
    public void CodeOutsideTheRangeIsNotProtected()
    {
        using var script = new Script(Errors + """
            public fn f(a: i32) -> (i32) {
              strong e
            start:
              DivS32 a, a, a
            end:
              LoadK32 a, 0
              DivS32 a, a, a
            handler:
              LoadK32 a, 7
              Ret1 a
              try start..end catch any -> handler, e
            }
            """);
        Assert.Equal(7ul, script.Call("f", 0));
        script.Fails("DivideByZeroException", "f", 1);
        script.AssertNoLeaks();
    }

    [Fact]
    public void NestedHandlersAndRethrowKeepTheTrace()
    {
        using var script = new Script(Errors + """
            global cleanups: i32
            public fn f(a: i32) -> (i32) {
              strong e
              var t
            start:
              Mov w0, a
              Mov w1, a
              Call w0, divide
            end:
              Ret1 w0
            finally:
              LdGlob32 t, cleanups
              AddK32 t, t, 1
              StGlob32 t, cleanups
              Rethrow e
              try start..end catch any -> finally, e
            }
            public fn count() -> (i32) {
              var t
              LdGlob32 t, cleanups
              Ret1 t
            }
            """);
        string description = script.Fails("DivideByZeroException", "f", 0);
        Assert.Contains("at test.divide, line ", description, StringComparison.Ordinal);
        Assert.Contains("at test.f, line ", description, StringComparison.Ordinal);
        Assert.Equal(1ul, script.Call("count"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void ScriptsThrowTheirOwnClasses()
    {
        using var script = new Script(Errors + """
            fn fail(code: i32) {
              strong e, text
              New e, GameError
              StFld32 code, e, GameError.code
              LoadStr text, "sin maná"
              StFldRef text, e, Exception.message
              Throw e
            }
            public fn catch_it(code: i32) -> (i32) {
              strong e
            start:
              Mov w0, code
              Call w0, fail
            end:
              Ret1 code
            handler:
              LdFld32 code, e, GameError.code
              Ret1 code
              try start..end catch GameError -> handler, e
            }
            public fn f(code: i32) {
              Mov w0, code
              Call w0, fail
              Ret0
            }
            public fn null() {
              strong e
              Throw e
            }
            """);
        Assert.Equal(33ul, script.Call("catch_it", 33));
        Assert.StartsWith("test.GameError: sin maná\n  at test.fail", script.Fails("test.GameError", "f", 1), StringComparison.Ordinal);
        script.Fails("NullReferenceException", "null");
        script.AssertNoLeaks();
    }

    [Fact]
    public void AHandlerCanThrowAndLoopWithoutLeaking()
    {
        using var script = new Script(Errors + """
            public fn f(n: i32) -> (i32) {
              strong e
              var zero, caught
              ZeroN zero, 2
            loop:
            start:
              Mov w0, n
              Mov w1, zero
              Call w0, divide
            end:
              Jmp next
            handler:
              AddK32 caught, caught, 1
            next:
              AddK32 n, n, -1
              JmpGtSK32 n, 0, loop
              Ret1 caught
              try start..end catch any -> handler, e
            }
            """);
        Assert.Equal(1000ul, script.Call("f", 1000));
        script.AssertNoLeaks();
    }

    [Fact]
    public void LimitsCannotBeCaught()
    {
        using var script = new Script("""
            global touched: i32
            public fn budget() {
              strong e
            start:
              Jmp start
            end:
              Ret0
            handler:
              LoadK32 w0, 1
              StGlob32 w0, touched
              Ret0
              try start..end catch any -> handler, e
            }
            public fn deep() {
              strong e
            start:
              Call w0, deep
            end:
              Ret0
            handler:
              LoadK32 w0, 1
              StGlob32 w0, touched
              Ret0
              try start..end catch any -> handler, e
            }
            public fn panic() {
              strong e
            start:
              Panic "imposible"
            end:
              Ret0
            handler:
              LoadK32 w0, 1
              StGlob32 w0, touched
              Ret0
              try start..end catch any -> handler, e
            }
            public fn read() -> (i32) {
              LdGlob32 w0, touched
              Ret1 w0
            }
            """, new InstanceOptions { InstructionBudget = 100_000 });
        Assert.Equal(Status.BudgetExhausted, script.TryCall("budget", out _));
        Assert.Equal(Status.StackOverflow, script.TryCall("deep", out _));
        Assert.Equal(Status.Panic, script.TryCall("panic", out _));
        Assert.Equal("imposible", script.Instance.LastTrap.Message);
        Assert.Equal(0ul, script.Call("read"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void AHandlerBeforeTheFailingCodeCannotLoopForever()
    {
        // No instruction here is a backward jump or a call, so only the exceptions can spend the budget.
        using var script = new Script("""
            public fn f() {
              strong nothing, e
            start:
              CheckNotNull nothing
            end:
              Ret0
              try start..end catch any -> start, e
            }
            """, new InstanceOptions { InstructionBudget = 100_000 });
        Assert.Equal(Status.BudgetExhausted, script.TryCall("f", out _));
        script.AssertNoLeaks();
    }
}
