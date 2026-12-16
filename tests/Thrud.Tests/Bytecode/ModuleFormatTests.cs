using System.Text.RegularExpressions;
using Thrud.Compiler.Assembly;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Bytecode;

public sealed class ModuleFormatTests
{
    /// <summary>A module with something in every section.</summary>
    private const string Sample = """
        module sample
        import host game.log(ref)
        import type std.Exception
        import global other.score: i32
        import fn other.add(i32, i32) -> (i32)
        const table = i64 1, 2, 3
        global count: i32 = 7
        public global name: ref
        interface Named {
          name() -> (ref)
        }
        public struct Point {
          x: f32
          y: f32
        }
        class Item : Exception {
          place: Point
          owner: weak
          virtual use = use
          impl Named = label
        }
        array Points = Point
        init setup
        fn setup() {
          LoadK32 w0, 3
          StGlob32 w0, count
          Ret0
        }
        fn use(self: ref) {
          Ret0
        }
        fn label(self: ref) -> (ref) {
          strong s
          LoadStr s, "ítem"
          RefTake w0, s
          Ret1 w0
        }
        public fn f(a: i32) -> (i32) {
          strong e
          var b, c, d
          memory m: Point
        start:
          LoadConstN b, table
          LoadK64 c, 123456789012
          Switch a, zero, one
        one:
          DivS32 a, a, a
        zero:
          Ret1 a
        end:
        handler:
          Rethrow e
          try start..end catch Exception -> handler, e
        }
        """;

    [Fact]
    public void DisassemblesEverything()
    {
        using ThrudModule module = Assembler.Assemble(Sample);
        string text = Disassembler.Disassemble(module);
        foreach (string expected in (string[])["module sample", "fn f(i32) -> (i32)", "memory 8 bytes", "LoadK64", "Switch", "DivS32 r0, r0, r0", "LoadStr", "Rethrow"])
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void BuildingIsDeterministic() => Assert.Equal(Assembler.AssembleToFile(Sample), Assembler.AssembleToFile(Sample));

    [Fact]
    public void EveryTruncatedFileIsRejected()
    {
        byte[] file = Assembler.AssembleToFile(Sample);
        for (int length = 0; length < file.Length; length++)
        {
            Assert.Throws<InvalidModuleException>(() => ThrudModule.Load(file.AsSpan(0, length)).Dispose());
        }
    }

    [Fact]
    public void CorruptFilesNeverCrashTheLoader()
    {
        byte[] file = Assembler.AssembleToFile(Sample);
        var random = new Random(7);
        int loaded = 0, linked = 0;
        for (int i = 0; i < 40_000; i++)
        {
            byte[] corrupt = [.. file];
            for (int n = random.Next(1, 4); n > 0; n--)
            {
                int position = random.Next(corrupt.Length);
                corrupt[position] = random.Next(3) switch
                {
                    0 => (byte)random.Next(256),
                    1 => (byte)(corrupt[position] ^ (1 << random.Next(8))),
                    _ => random.Next(2) == 0 ? (byte)0 : (byte)0xFF,
                };
            }

            // Only what it declares to throw; anything else fails the test.
            try
            {
                using ThrudModule module = ThrudModule.Load(corrupt);
                loaded++;
                Verifier.Verify(module);
                _ = Disassembler.Disassemble(module);
                new ThrudRuntime().CreateInstance(new InstanceOptions { HeapBytes = 64 * 1024, CallDepth = 10, StackBytes = 1024 }).Load(module);
                linked++;
            }
            catch (Exception e) when (e is InvalidModuleException or ModuleLoadException)
            {
            }
        }

        // The module imports another that is not there, so it never gets to run.
        Assert.Equal(0, linked);
        Assert.InRange(loaded, 1000, 39_000);
    }

    [Theory]
    [InlineData("fn f() {\n  Foo a\n}", 3, "Unknown instruction")]
    [InlineData("fn f() {\n  Ret1 a\n}", 3, "a")]
    [InlineData("fn f() {\n  Jmp nowhere\n  Ret0\n}", 2, "nowhere")]
    [InlineData("fn f() {\n  var a, a\n  Ret0\n}", 2, "twice")]
    [InlineData("fn f() {\n  Mov w0\n}", 3, "")]
    [InlineData("fn f() {\n  AddK32 w0, w0, 100000\n}", 3, "")]
    [InlineData("class A : B {\n}", 2, "Unknown type 'B'")]
    [InlineData("%", 2, "Unexpected text")]
    [InlineData("fn f() {\n  Call w0, g\n}", 3, "g")]
    public void AssemblyErrorsSayTheLine(string text, int line, string message)
    {
        var error = Assert.ThrowsAny<Exception>(() => Assembler.Assemble("module m\n" + text).Dispose());
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        if (line > 0)
        {
            Assert.Equal(line, Assert.IsType<AssemblyException>(error).Line);
        }
    }

    /// <summary>docs/opcodes.md is the reference: the code must have the same opcodes and formats.</summary>
    [Fact]
    public void OpcodesMatchTheDocument()
    {
        string path = Path.Combine(FindRepository(), "docs", "opcodes.md");
        var rows = Regex.Matches(File.ReadAllText(path), @"^\| (\d+) `0x([0-9A-F]+)` \| `(\w+)` \| ([^|]+?) \| ([^|]+?) \|", RegexOptions.Multiline);
        Assert.Equal(OpCodeInfo.Count, rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            GroupCollection row = rows[i].Groups;
            var op = (OpCode)i;
            OpCodeInfo info = OpCodeInfo.Get(op);
            Assert.Equal(i.ToString(System.Globalization.CultureInfo.InvariantCulture), row[1].Value);
            Assert.Equal(i.ToString("X4", System.Globalization.CultureInfo.InvariantCulture), row[2].Value);
            Assert.Equal(op.ToString(), row[3].Value);
            Assert.Equal(op, info.Op);
            string format = info.Format switch
            {
                InstructionFormat.None => "—",
                InstructionFormat.AW => "A+W",
                InstructionFormat.ABCW => "ABC+W",
                _ => info.Format.ToString(),
            };
            Assert.Equal(format, row[4].Value);
        }
    }

    private static string FindRepository()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder is not null && !File.Exists(Path.Combine(folder, "Thrud.slnx")))
        {
            folder = Path.GetDirectoryName(folder);
        }

        return folder ?? throw new InvalidOperationException("Run the tests from the repository.");
    }
}
