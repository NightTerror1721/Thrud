using Thrud.Compiler.Assembly;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Bytecode;

public sealed class VerifierTests
{
    private const string Types = """
        module m
        import host game.make() -> (ref)
        class Node {
          next: ref
          back: weak
          value: i64
        }
        abstract class Shape {
          x: i32
        }
        interface Named {
          name() -> (ref)
        }
        array Nodes = ref Node
        global count: i32
        global first: ref
        fn make() -> (ref) {
          strong n
          New n, Node
          RefTake w0, n
          Ret1 w0
        }
        fn use(n: ref) {
          Ret0
        }
        co fn wait() {
          Ret0
        }

        """;

    [Theory]
    [InlineData("AddK32 a, p, 1", "holds Ref, not Scalar")]
    [InlineData("ArrayLen a, a", "read before")]
    [InlineData("LoadK32 a, 5\nArrayLen a, a", "holds Scalar, not Ref")]
    [InlineData("Mov a, b", "read before")]
    [InlineData("Mov s, p", "is owned")]
    [InlineData("ZeroN s, 1", "is owned")]
    [InlineData("MovN w0, a, 3\nwindow 3", "read before")]
    [InlineData("RefCopy a, p", "not an owned reference")]
    [InlineData("RefMove w0, s", "not an owned reference")]
    [InlineData("RefMove s, p", "does not hold a counted reference")]
    [InlineData("RefRelease p", "does not hold a counted reference")]
    [InlineData("RefCopy k, p", "not an owned reference")]
    [InlineData("WeakFromRef s, p", "not an owned weak reference")]
    [InlineData("Call w0, make", "must be moved or released")]
    [InlineData("CallHost w0, make_host", "must be moved or released")]
    [InlineData("Call w0, make\nCall w0, make", "must be moved or released")]
    [InlineData("Call w0, make\nLoadK32 w0, 1", "is overwritten")]
    [InlineData("Call w0, make\nNew s, Node", "must be moved or released")]
    [InlineData("JmpIfNull p, skip\nCall w0, make\nskip:\nNop", "released on one path only")]
    [InlineData("RefTake w0, p", "is not owned")]
    [InlineData("Call w0, use", "read before")]
    [InlineData("LoadK32 w0, 1\nCall w0, use", "holds Scalar, not Ref")]
    [InlineData("window 1\nMov w0, p\nCall p, use", "after the owned registers")]
    [InlineData("Call w0, wait", "only a co fn")]
    [InlineData("Yield w0, 0, 0", "outside a co fn")]
    [InlineData("New s, Shape", "type of kind Class")]
    [InlineData("New s, Nodes", "type of kind Array")]
    [InlineData("NewArray s, a, Node", "type of kind Class")]
    [InlineData("window 1\nMov w0, p\nCallIface w0, Node, 0", "type of kind Class")]
    [InlineData("LdGlob64 a, count", "global")]
    [InlineData("LdGlob32 a, first", "no such global")]
    [InlineData("LdGlobRef s, count", "global")]
    [InlineData("LoadK32 a, 0\nloop:\nArrayLen b, a\nMov a, p\nLoadK32 b, 1\nMov a, b\nJmp loop", "holds Scalar, not Ref")]
    [InlineData("JmpIfNull p, skip\nLoadK32 a, 1\nskip:\nMov b, a", "read before")]
    [InlineData("LoadK32 a, 1\nJmpIfNull p, skip\nMov a, p\nskip:\nArrayLen b, a", "read before")]
    [InlineData("CallFunc w0, a", "read before")]
    [InlineData("LoadFunc a, use\nLoadK32 b, 3\nCallFunc w0, a", "holds Scalar, not Ref")]
    [InlineData("LdInd32 a, p, 0", "holds Ref, not Pointer")]
    [InlineData("window 1\nLoadFunc w0, use\nCallIface w0, Named, 0", "holds Function")]
    [InlineData("StFld64 p, p, 0", "stored as bits")]
    public void RejectsWrongCode(string body, string problem)
    {
        var error = Assert.Throws<InvalidModuleException>(() => Verify(Types.Replace("game.make() -> (ref)", "game.make() -> (ref) as make_host", StringComparison.Ordinal) + $$"""
            fn f(p: ref) {
              strong s
              weak k
              var a, b
              {{body}}
              Ret0
            }
            """));
        Assert.Contains(problem, error.Message, StringComparison.Ordinal);
        Assert.Contains("'m.f', line ", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Ret1 p", "does not carry a count")]
    [InlineData("strong s\nRefCopy s, p\nRet1 s", "does not carry a count")]
    [InlineData("Ret0", "returns 1 registers, not 0")]
    [InlineData("LoadK32 w0, 5\nRet1 w0", "does not carry a count")]
    [InlineData("Nop", "past the end")]
    public void RejectsWrongReturns(string body, string problem)
    {
        var error = Assert.Throws<InvalidModuleException>(() => Verify($$"""
            module m
            fn f(p: ref) -> (ref) {
              {{body}}
            }
            """));
        Assert.Contains(problem, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Call w0, make\nRefMove s, w0")]
    [InlineData("Call w0, make\nRefRelease w0")]
    [InlineData("Call w0, make\nJmpIfNull w0, skip\nRefMove s, w0\nJmp end\nskip:\nRefRelease w0\nend:")]
    [InlineData("LoadK32 a, 0\nArrayLen b, a")]
    [InlineData("LoadK32 a, 1\nJmpIfNull p, skip\nMov a, p\nskip:\nLoadK32 a, 2\nMov b, a")]
    [InlineData("WeakFromRef k, p\nStFldWeak k, p, Node.back\nFldPtr a, p, Node.back\nLdIndWeak k, a, 0\nStIndWeak k, a, 0")]
    [InlineData("LdFld64 a, p, Node.value\nZeroN b, 1\nCallFunc w0, a")]
    public void AcceptsCorrectCode(string body) => Verify(Types + $$"""
        fn f(p: ref) {
          strong s
          weak k
          var a, b
          {{body}}
          Ret0
        }
        """);

    [Fact]
    public void AReferenceOnItsWayOutIsNotLostInAHandler()
    {
        var error = Assert.Throws<InvalidModuleException>(() => Verify(Types + """
            fn f(p: ref) -> (ref) {
              strong e
            start:
              RefCopy e, p
              RefTake w0, e
              LoadK32 w1, 0
              DivS32 w1, w1, w1
              Ret1 w0
            end:
              Nop
            handler:
              RefRelease e
              ZeroN w0, 1
              Ret1 w0
              try start..end catch any -> handler, e
            }
            """));
        Assert.Contains("must be moved or released", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AHandlerCannotCountOnWhatTheCallOverwrote()
    {
        var error = Assert.Throws<InvalidModuleException>(() => Verify(Types + """
            fn f(p: ref) -> (i32) {
              strong e
              window 2
            start:
              LoadK32 w1, 1
              Mov w0, p
              Call w0, use
            end:
              Ret1 w1
            handler:
              Ret1 w1
              try start..end catch any -> handler, e
            }
            """));
        Assert.Contains("read before", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ChecksWhatTheAssemblerCannotWrite()
    {
        Reject("register out of range", b => b.Emit(OpCode.Mov, 9, 0));
        Reject("unknown instruction", b => b.Emit(OpCode.Break));
        Reject("not an instruction", b => b.EmitWide(OpCode.JmpIf, 0, 100));
        Reject("not an instruction", b =>
        {
            b.EmitWide(OpCode.JmpIf, 0, 2);
            b.EmitExtended(OpCode.LoadK64, 7, 1);
        });
        Reject("memory area", b => b.Emit(OpCode.Mov, 2, 0));
        Reject("offset out of range", b => b.EmitWide(OpCode.FramePtr, 1, 8));
        Reject("intrinsic out of range", b => b.EmitWide(OpCode.CallIntrinsic, 3, 100_000));
        Reject("function out of range", b => b.EmitWide(OpCode.Call, 3, 1));
        Reject("string out of range", b => b.EmitWide(OpCode.Panic, 0, 0));
        Reject("constant out of range", b => b.Emit(OpCode.LoadConstN, 3, 0, 1));
        Reject("shift out of range", b => b.Emit(OpCode.ShlK32, 3, 0, 32));

        static void Reject(string problem, Action<FunctionBuilder> emit)
        {
            var builder = new ModuleBuilder("m");
            // r0 parameter, r1 result, r2 memory, r3 local.
            FunctionBuilder f = builder.DefineFunction("f", Signature.Parse("(i32)"), new FrameLayout(2, 0, 0, 8, 1, 0));
            emit(f);
            f.Emit(OpCode.Ret0);
            using ThrudModule module = ThrudModule.Load(builder.Build());
            var error = Assert.Throws<InvalidModuleException>(() => Verifier.Verify(module));
            Assert.Contains(problem, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void MemoryDoesNotGrowWithTheFunctions()
    {
        // Loading a module verifies all of it, so the verifier reuses its buffers.
        using ThrudModule few = Repeat(10);
        using ThrudModule many = Repeat(1_000);
        Verifier.Verify(few);
        long growth = Allocated(many) - Allocated(few);

        // Only the table of signatures has an entry for each function, and it is copied as it grows.
        Assert.InRange(growth, 0, 990 * 40);

        static long Allocated(ThrudModule module)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Verifier.Verify(module);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        static ThrudModule Repeat(int count)
        {
            var builder = new ModuleBuilder("m");
            for (int i = 0; i < count; i++)
            {
                FunctionBuilder f = builder.DefineFunction($"f{i}", Signature.Parse("(i32)"), new FrameLayout(1, 0, 0, 0, 1, 0));
                f.EmitWide(OpCode.LoadK32, 1, 1);
                Label end = f.DefineLabel();
                f.EmitJump(OpCode.JmpIf, end, 0);
                f.Mark(end);
                f.Emit(OpCode.Ret0);
            }

            return ThrudModule.Load(builder.Build());
        }
    }

    private static void Verify(string text)
    {
        using ThrudModule module = Assembler.Assemble(text);
        Verifier.Verify(module);
    }
}
