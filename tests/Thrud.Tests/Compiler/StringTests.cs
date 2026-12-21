using Thrud.Jit;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// Strings and characters: literals, joins, interpolation, comparisons, members, for over characters, and
/// print, assert, panic and unreachable(). Each program runs on the VM, and every string it makes must be gone
/// when it ends.
/// </summary>
public sealed class StringTests(ITestOutputHelper output)
{
    private const string Helpers = """
        class Named {
            var name: string
            constructor(name: string) { this.name = name }
        }

        var greeting = "hello"

        fn twice(s: string) -> string => s + s

        fn vowels(s: string) -> int {
            var count = 0
            for c in s.chars() {
                if c == 'a' || c == 'e' || c == 'i' || c == 'o' || c == 'u' { count += 1 }
            }
            return count
        }


        """;

    /// <summary>The string that <c>run</c> returns.</summary>
    private static string Text(string source)
    {
        using var script = new CompiledScript(Helpers + source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call("run");
        string text = script.Instance.GetString(value);
        script.Instance.Release(value);
        Assert.Equal(before, script.Instance.LiveBlocks);
        return text;
    }

    private static long Number(string source)
    {
        using var script = new CompiledScript(Helpers + source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    [Theory]
    // Literals, joins and globals.
    [InlineData("""public fn run() -> string => "abc" """, "abc")]
    [InlineData("""public fn run() -> string => "" """, "")]
    [InlineData("""public fn run() -> string => "a" + "b" + "c" """, "abc")]
    [InlineData("""public fn run() -> string { let a = "x"; let b = "y"; return a + b }""", "xy")]
    [InlineData("""public fn run() -> string { let a = "1"; let b = "2"; let c = "3"; let d = "4"; let e = "5"; return a + b + c + d + e + a + b + c + d }""", "123451234")]
    [InlineData("""public fn run() -> string { var s = ""; for i in 0..3 { s += "ab" }; return s }""", "ababab")]
    [InlineData("""public fn run() -> string => twice(greeting)""", "hellohello")]
    [InlineData("""public fn run() -> string { greeting = greeting + "!"; let s = greeting; greeting = "hello"; return s }""", "hello!")]
    [InlineData("""public fn run() -> string => Named("Grom").name + "!" """, "Grom!")]
    [InlineData("public fn run() -> string => \"\"\"\n    two\n      lines\n    \"\"\"", "two\n  lines")]
    [InlineData("public fn run() -> string => \"ñandú \" + \"€\"", "ñandú €")]
    // Interpolation.
    [InlineData("""public fn run() -> string { let i = 42; return $"item {i}:{i % 10}" }""", "item 42:2")]
    [InlineData("""public fn run() -> string => $"{1}+{true}={'c'}" """, "1+true=c")]
    [InlineData("""public fn run() -> string { let f = 1.5; let d: f64 = 0.25; let u: u8 = 200; let l: i64 = -5_000_000_000; return $"{f} {d} {u} {l}" }""", "1.5 0.25 200 -5000000000")]
    [InlineData("""public fn run() -> string { let c = 'é'; let b = false; return $"[{c}{b}]" }""", "[éfalse]")]
    [InlineData("""public fn run() -> string { let s = "mid"; return $"<{s}>" + $"{s}" }""", "<mid>mid")]
    [InlineData("""public fn run() -> string { let a = 1; return $"{a}{a}{a}{a}{a}{a}{a}{a}{a}{a}" }""", "1111111111")]
    // Members that give strings.
    [InlineData("""public fn run() -> string => "hello world".slice(6..11)""", "world")]
    [InlineData("""public fn run() -> string => "hello".slice(3..)""", "lo")]
    [InlineData("""public fn run() -> string => "hello".slice(1..=2)""", "el")]
    [InlineData("""public fn run() -> string { var i = 0; let s = "abcdef".slice(i++..i + 3); return $"{s}{i}" }""", "abcd1")]
    [InlineData("""public fn run() -> string => twice("ab").slice(1..)""", "bab")]
    public void Texts(string source, string expected) => Assert.Equal(expected, Text(source));

    [Theory]
    // Equality and order.
    [InlineData("""public fn run() -> int { let a = "ab"; let b = "a" + "b"; return a == b ? 1 : 0 }""", 1)]
    [InlineData("""public fn run() -> int { let a = "ab"; return a != "ab" ? 1 : 0 }""", 0)]
    [InlineData("""public fn run() -> int => "ab" == "ab" ? 1 : 0""", 1)]
    [InlineData("""public fn run() -> int { let a: string? = null; return a == "x" ? 1 : a == null ? 2 : 3 }""", 2)]
    [InlineData("""public fn run() -> int { let a: string? = "x"; let b: string? = "x"; return a == b ? 1 : 0 }""", 1)]
    [InlineData("""public fn run() -> int { let a: string? = "x"; return a != null && a == "x" ? 1 : 0 }""", 1)]
    [InlineData("""public fn run() -> int => ("apple" < "banana" ? 1 : 0) + ("b" <= "a" ? 10 : 0) + ("é" > "z" ? 100 : 0) + ("x" >= "x" ? 1000 : 0)""", 1101)]
    // Members that give numbers and bools.
    [InlineData("""public fn run() -> int => "héllo".byteLength""", 6)]
    [InlineData("""public fn run() -> int => "héllo".charCount()""", 5)]
    [InlineData("""public fn run() -> int => ("".isEmpty ? 1 : 0) + ("a".isEmpty ? 10 : 0)""", 1)]
    [InlineData("""public fn run() -> int { let s = "Grom Hellscream"; return (s.startsWith("Gr") ? 1 : 0) + (s.contains("om") ? 10 : 0) + (s.endsWith("cream") ? 100 : 0) + (s.contains("x") ? 1000 : 0) }""", 111)]
    [InlineData("""public fn run() -> int => "abcabc".indexOf("c") ?? -1""", 2)]
    [InlineData("""public fn run() -> int => "abcabc".indexOf("c", from: 3) ?? -1""", 5)]
    [InlineData("""public fn run() -> int => "abc".indexOf("z") ?? -1""", -1)]
    // for over characters.
    [InlineData("""public fn run() -> int => vowels("the quick brown fox")""", 5)]
    [InlineData("""public fn run() -> int { var n = 0; for c in "añb€".chars() { n = n * 10 + (c == 'ñ' ? 1 : c == '€' ? 2 : 0) }; return n }""", 102)]
    [InlineData("""public fn run() -> int { var n = 0; for c in twice("ab").chars() { if c == 'a' { continue }; n += 1 }; return n }""", 2)]
    [InlineData("""public fn run() -> int { var n = 0; for c in "abcdef".chars() { if c == 'd' { break }; n += 1 }; return n }""", 3)]
    [InlineData("""public fn run() -> int { var n = 0; for _ in "".chars() { n += 1 }; return n }""", 0)]
    // assert that holds.
    [InlineData("""public fn run() -> int { let s = "a"; assert(s.byteLength == 1); assert(s == "a", "it is a"); return 7 }""", 7)]
    public void Values(string source, long expected) => Assert.Equal(expected, Number(source));

    [Theory]
    [InlineData("""public fn run() -> int { assert(1 > 2); return 0 }""", "Assertion failed: 1 > 2")]
    [InlineData("""public fn run() -> int { let s = "a"; assert(s == "b", "s is not b"); return 0 }""", "s is not b")]
    [InlineData("""public fn run() -> int { panic("broken") }""", "broken")]
    [InlineData("""public fn run() -> int { unreachable() }""", "unreachable() was reached.")]
    [InlineData("""public fn run() -> int => "abc".slice(2..1).byteLength""", "")]
    public void Stops(string source, string message)
    {
        using var script = new CompiledScript(Helpers + source);
        Thrud.Runtime.Status status = script.TryCall("run", out _);
        if (message.Length == 0)
        {
            // A slice outside the text throws.
            Assert.Equal(Thrud.Runtime.Status.Exception, status);
            script.Instance.Release(script.Instance.TakeException());
            return;
        }

        Assert.Equal(Thrud.Runtime.Status.Panic, status);
        Assert.Contains(message, script.Instance.LastTrap.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void PrintGoesToTheOutputOfTheHost()
    {
        using var script = new CompiledScript("""
            public fn run() -> int {
                let name = "Grom"
                print("hello")
                print($"{name} has {3} axes")
                print(2.5)
                return 0
            }
            """);
        var lines = new List<string>();
        script.Instance.Output = (_, line) => lines.Add(line);
        script.Call("run");
        Assert.Equal(["hello", "Grom has 3 axes", "2.5"], lines);

        // Without an output, the lines go nowhere.
        script.Instance.Output = null;
        script.Call("run");
        Assert.Equal(3, lines.Count);
    }

    [Fact]
    public void TheOutputCanCallTheScriptAndFail()
    {
        // Without a Twin, because the output belongs to one instance.
        foreach (CodeTranslator? translator in (CodeTranslator?[])[null, new IlTranslator()])
        {
            using ThrudModule module = ThrudModule.Load(CompiledScript.Compile("""
                public fn other(n: int) -> int {
                    let a = n * 2
                    let list = [a, a + 1, a + 2]
                    return list[0] + list[1] + list[2]
                }
                fn inner(n: int) -> int {
                    let list = [n, n + 1]
                    let b = n * 10
                    print("inner")
                    return list[0] + list[1] + b
                }
                public fn run(n: int) -> int {
                    let c = n + 100
                    let x = inner(n)
                    return x + c
                }
                """).Modules[0].File);
            using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions { Translator = translator });
            Assert.Equal(Status.Ok, instance.Load(module));
            FunctionHandle run = instance.GetFunction("test", "run"), other = instance.GetFunction("test", "other");
            var results = new ulong[1];
            var nested = new ulong[1];
            instance.Output = (i, _) => Assert.Equal(Status.Ok, i.Invoke(other, [50], nested));
            Assert.Equal(Status.Ok, instance.Invoke(run, [3], results));
            Assert.Equal((140ul, 303ul), (results[0], nested[0]));

            instance.Output = (_, _) => throw new InvalidOperationException("the log is closed");
            Assert.Equal(Status.Exception, instance.Invoke(run, [3], results));
            ulong exception = instance.TakeException();
            Assert.Contains("the log is closed", instance.DescribeException(exception), StringComparison.Ordinal);
            instance.Release(exception);

            instance.Output = null;
            Assert.Equal(Status.Ok, instance.Invoke(run, [3], results));
            Assert.Equal(140ul, results[0]);
        }
    }

    [Theory]
    [InlineData("""public fn run() -> string { let x = 1.5; return $"{x:.1}" }""", "formats in interpolation")]
    [InlineData("struct P { var x: int }\npublic fn run() -> string { let p = P(1); return $\"{p}\" }", "interpolating P")]
    [InlineData("""public fn run() -> string => "a b".split(" ")""", "string.split")]
    [InlineData("""public fn run() -> int { let x = 1; let y = x > 0 ? 1 : panic("no"); return y }""", "panic inside an expression")]
    [InlineData("""public fn run() -> int { let s = "a"; assert(s == "a", s); return 0 }""", "messages that are not literals")]
    [InlineData("""public fn run() -> int { let c = "abc".chars(); return 0 }""", "chars() outside a for")]
    [InlineData("""public fn run() -> int => b"ab".length""", "byte strings")]
    public void NotYet(string source, string what)
    {
        var diagnostics = CompiledScript.Compile(source).Diagnostics;
        Assert.Contains(diagnostics, d => d.Code == "TH2001" && d.ToString().Contains(what, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""public fn run() -> string => "a" + 1""", "TH2010")]
    [InlineData("""public fn run() -> int => "a".length""", "TH2042")]
    [InlineData("""public fn run() -> int => "a".nothing""", "TH2042")]
    [InlineData("""public fn run() -> bool { let a: string? = "x"; return a < "y" }""", "TH2010")]
    [InlineData("""public fn run() -> int { let a: string? = "x"; return a.byteLength }""", "TH2079")]
    public void Errors(string source, string code) => Assert.Contains(code, CompiledScript.Codes(source));

    [Fact]
    public void Listing()
    {
        string listing = CompiledScript.Disassemble(Helpers + """
            public fn run() -> int {
                var total = 0
                for i in 0..10000 {
                    let s = "item " + $"{i}:{i % 10}"
                    total += s.byteLength
                    if s == "item 500:0" { total += 1000 }
                }
                return total
            }
            """);
        output.WriteLine(listing);
    }
}
