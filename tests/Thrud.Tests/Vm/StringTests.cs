using System.Globalization;
using System.Text;
using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Vm;

public sealed class StringTests
{
    private static readonly Script s_script = new("""
        public fn concat(a: ref, b: ref) -> (ref) {
          Mov w0, a
          Mov w1, b
          CallIntrinsic w0, string.concat
          Ret1 w0
        }
        public fn equals(a: ref, b: ref) -> (bool) {
          Mov w0, a
          Mov w1, b
          CallIntrinsic w0, string.equals
          Ret1 w0
        }
        public fn compare(a: ref, b: ref) -> (i32) {
          Mov w0, a
          Mov w1, b
          CallIntrinsic w0, string.compare
          Ret1 w0
        }
        public fn hash(a: ref) -> (u32) {
          Mov w0, a
          CallIntrinsic w0, string.hash
          Ret1 w0
        }
        public fn slice(a: ref, start: i32, length: i32) -> (ref) {
          MovN w0, a, 3
          window 3
          CallIntrinsic w0, string.slice
          Ret1 w0
        }
        public fn index_of(a: ref, b: ref, start: i32) -> (i32) {
          window 3
          MovN w0, a, 3
          CallIntrinsic w0, string.index_of
          Ret1 w0
        }
        public fn from_i32(x: i32) -> (ref) {
          Mov w0, x
          CallIntrinsic w0, string.from_i32
          Ret1 w0
        }
        public fn from_u32(x: u32) -> (ref) {
          Mov w0, x
          CallIntrinsic w0, string.from_u32
          Ret1 w0
        }
        public fn from_i64(x: i64) -> (ref) {
          Mov w0, x
          CallIntrinsic w0, string.from_i64
          Ret1 w0
        }
        public fn from_u64(x: u64) -> (ref) {
          Mov w0, x
          CallIntrinsic w0, string.from_u64
          Ret1 w0
        }
        public fn from_f64(x: f64) -> (ref) {
          Mov w0, x
          CallIntrinsic w0, string.from_f64
          Ret1 w0
        }
        public fn to_i64(a: ref) -> (bool, i64) {
          window 2
          Mov w0, a
          CallIntrinsic w0, string.to_i64
          Ret w0, 2
        }
        public fn sum(a: ref) -> (i32) {      ; sum of its characters
          var i, c, total
          ZeroN i, 3
        loop:
          Utf8Next c, a, i
          JmpEqK32 c, -1, end
          Add32 total, total, c
          Jmp loop
        end:
          Ret1 total
        }
        """);

    private static ulong S(string text) => s_script.Instance.CreateString(text);

    private static T With<T>(Func<ulong, ulong, T> action, string a, string b)
    {
        ulong x = S(a), y = S(b);
        try
        {
            return action(x, y);
        }
        finally
        {
            s_script.Instance.Release(x);
            s_script.Instance.Release(y);
        }
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("espada", " +1")]
    [InlineData("ñandú", "🐉")]
    public void Concat(string a, string b)
    {
        lock (s_script)
        {
            Assert.Equal(a + b, With((x, y) => s_script.CallString("concat", x, y), a, b));
            s_script.AssertNoLeaks();
        }
    }

    [Theory]
    [InlineData("a", "a", 0)]
    [InlineData("a", "b", -1)]
    [InlineData("ab", "a", 1)]
    [InlineData("z", "é", -1)]
    [InlineData("�", "🐉", -1)]
    public void ComparesByCodePoint(string a, string b, int expected)
    {
        lock (s_script)
        {
            Assert.Equal((uint)expected, (uint)With((x, y) => s_script.Call("compare", x, y), a, b));
            Assert.Equal(expected == 0 ? 1ul : 0, With((x, y) => s_script.Call("equals", x, y), a, b));
            Assert.Equal(expected == 0, With((x, y) => s_script.Call("hash", x) == s_script.Call("hash", y), a, b));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("añ€🐉z")]
    public void IteratesCharacters(string text)
    {
        lock (s_script)
        {
            Assert.Equal((ulong)text.EnumerateRunes().Sum(r => r.Value), With((x, _) => s_script.Call("sum", x), text, ""));
        }
    }

    [Fact]
    public void SlicesNeverBreakCharacters()
    {
        lock (s_script)
        {
            ulong text = S("añ€🐉z");
            Assert.Equal("ñ€", s_script.CallString("slice", text, 1, 5));
            Assert.Equal("", s_script.CallString("slice", text, 11, 0));
            foreach ((uint start, uint length) in ((uint, uint)[])[(2, 1), (1, 1), (0, 12), (12, 0), (uint.MaxValue, 1), (1, uint.MaxValue)])
            {
                Assert.Equal(Status.Exception, s_script.TryCall("slice", out _, text, start, length));
                s_script.Instance.Release(s_script.Instance.TakeException());
            }

            ulong part = S("🐉");
            Assert.Equal(6ul, s_script.Call("index_of", text, part, 0));
            Assert.Equal(uint.MaxValue, s_script.Call("index_of", part, text, 0));
            s_script.Instance.Release(part);
            s_script.Instance.Release(text);
            s_script.AssertNoLeaks();
        }
    }

    [Fact]
    public void Numbers()
    {
        lock (s_script)
        {
            Assert.Equal("-2147483648", s_script.CallString("from_i32", 0x80000000));
            foreach (int value in (int[])[0, 9, 10, -1, -10, 99, 100, int.MaxValue])
            {
                Assert.Equal(value.ToString(CultureInfo.InvariantCulture), s_script.CallString("from_i32", (uint)value));
            }

            Assert.Equal("4294967295", s_script.CallString("from_u32", uint.MaxValue));
            Assert.Equal("-9223372036854775808", s_script.CallString("from_i64", 1ul << 63));
            Assert.Equal("9223372036854775807", s_script.CallString("from_i64", long.MaxValue));
            Assert.Equal("9999999999999999999", s_script.CallString("from_u64", 9_999_999_999_999_999_999));
            Assert.Equal("10000000000000000000", s_script.CallString("from_u64", 10_000_000_000_000_000_000));
            Assert.Equal("18446744073709551615", s_script.CallString("from_u64", ulong.MaxValue));
            Assert.Equal("0.1", s_script.CallString("from_f64", Script.F64(0.1)));
            foreach ((string text, bool isValid, long value) in ((string, bool, long)[])
                [("42", true, 42), ("-9223372036854775808", true, long.MinValue), ("9223372036854775808", false, 0), ("", false, 0), ("1x", false, 0), ("1.5", false, 0)])
            {
                ulong reference = S(text);
                var results = new ulong[2];
                Assert.Equal(Status.Ok, s_script.Instance.Invoke(s_script.Instance.GetFunction("test", "to_i64"), [reference], results));
                Assert.Equal((isValid, value), (results[0] == 1, (long)results[1]));
                s_script.Instance.Release(reference);
            }
        }
    }

    [Fact]
    public void AgreesWithDotNet()
    {
        lock (s_script)
        {
            var random = new Random(1);
            for (int i = 0; i < 300; i++)
            {
                string a = RandomText(random), b = RandomText(random);
                Assert.Equal(a + b, With((x, y) => s_script.CallString("concat", x, y), a, b));
                int expected = Math.Sign(Encoding.UTF8.GetBytes(a).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(b)));
                Assert.Equal((uint)expected, (uint)With((x, y) => s_script.Call("compare", x, y), a, b));
            }

            s_script.AssertNoLeaks();
        }
    }

    private static string RandomText(Random random)
    {
        var text = new StringBuilder();
        for (int i = random.Next(200); i > 0; i--)
        {
            int value = random.Next(4) switch { 0 => random.Next(0x10000, 0x110000), 1 => random.Next(0x80, 0xD800), _ => random.Next(0x80) };
            text.Append(new Rune(value).ToString());
        }

        return text.ToString();
    }

    private const string IndexOf = """
        public fn index_of(text: ref, pattern: ref, start: i32) -> (i32) {
          window 3
          Mov w0, text
          Mov w1, pattern
          Mov w2, start
          CallIntrinsic w0, string.index_of
          Ret1 w0
        }
        """;

    [Theory]
    [InlineData("abc", "", 3)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaab", "aaaaaaaaaaaaaaaaaab", 0)]
    [InlineData("0123456789abcdeX0123456789abcdefghi", "0123456789abcdefgh", 0)]
    [InlineData("0123456789abcdefgX0123456789abcdefgh", "0123456789abcdefgh", 1)]
    [InlineData("0123456789abcdefgh", "0123456789abcdefgh", 0)]
    [InlineData("0123456789abcdefg", "0123456789abcdefgh", 0)]
    public void IndexOfMatchesDotNet(string text, string pattern, int start)
    {
        using var script = new Script(IndexOf);
        ulong a = script.Instance.CreateString(text), b = script.Instance.CreateString(pattern);
        Assert.Equal(text.IndexOf(pattern, start, StringComparison.Ordinal), (int)script.Call("index_of", a, b, (uint)start));
        script.Instance.Release(a);
        script.Instance.Release(b);
        script.AssertNoLeaks();
    }

    [Fact]
    public void SearchingRepetitiveTextIsCharged()
    {
        using var script = new Script(IndexOf, new InstanceOptions { InstructionBudget = 10_000_000 });
        ulong text = script.Instance.CreateString(new string('a', 2_000_000));
        ulong pattern = script.Instance.CreateString(new string('a', 500_000) + "b" + new string('a', 500_000));
        Assert.Equal(Status.BudgetExhausted, script.TryCall("index_of", out _, text, pattern, 0));
        script.Instance.Release(text);
        script.Instance.Release(pattern);
        script.AssertNoLeaks();
    }
}
