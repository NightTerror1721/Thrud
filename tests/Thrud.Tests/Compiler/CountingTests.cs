using System.Text.RegularExpressions;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// The counting instructions that each function emits: borrowed references cost none, and each kept one costs
/// what the ownership rules say. A change that adds one shows here.
/// </summary>
public sealed partial class CountingTests(ITestOutputHelper output)
{
    private const string Types = """
        class Node {
            var value: int
            var child: Node? = null
            weak var parent: Node? = null
            prop next: Node? { get; set } = null
            virtual prop link: Node? { get => child set { child = value } }
            constructor(value: int) { this.value = value }
            fn read() -> int => value
        }

        var keep: Node? = null

        """;

    [GeneratedRegex(@"^fn (?<name>[^(]+)\(", RegexOptions.Multiline)]
    private static partial Regex FunctionHeader();

    [GeneratedRegex(@"^\s+\d+\s+(?<op>Ref(Copy|Move|Take|Release)|Weak(FromRef|Upgrade|Copy|Move|Release))\b", RegexOptions.Multiline)]
    private static partial Regex CountingInstruction();

    /// <summary>The counting instructions of one function in the listing, as "RefCopy RefRelease".</summary>
    private string Counting(string source, string function)
    {
        string listing = CompiledScript.Disassemble(Types + source);
        MatchCollection headers = FunctionHeader().Matches(listing);
        for (int i = 0; i < headers.Count; i++)
        {
            if (headers[i].Groups["name"].Value != function)
            {
                continue;
            }

            int end = i + 1 < headers.Count ? headers[i + 1].Index : listing.Length;
            string body = listing[headers[i].Index..end];
            output.WriteLine(body);
            return string.Join(' ', CountingInstruction().Matches(body).Select(m => m.Groups["op"].Value));
        }

        throw new InvalidOperationException($"No function {function} in:\n{listing}");
    }

    [Theory]
    // Borrowed: a parameter passed on, read, or called.
    [InlineData("fn f(n: Node) -> int => n.read()", "f", "")]
    [InlineData("fn g(n: Node) -> int => n.value\nfn f(n: Node) -> int => g(n)", "f", "")]
    [InlineData("fn f(n: Node) -> int => n.child!.value", "f", "")]
    // Kept: stored in a field or a global, which counts the new reference.
    [InlineData("fn f(a: Node, b: Node) { a.child = b }", "f", "")]
    [InlineData("fn f(n: Node) { keep = n }", "f", "")]
    // An automatic property is its field.
    [InlineData("fn f(a: Node, b: Node) { a.next = b }", "f", "")]
    [InlineData("fn f(n: Node) -> int => n.next!.value", "f", "")]
    // A virtual property is a call: its result, owned, moves to a counted register that Ret releases.
    [InlineData("fn f(n: Node) -> int => n.link!.value", "f", "RefMove")]
    [InlineData("fn f(a: Node, b: Node) { a.link = b }", "f", "")]
    // A weak field: upgraded to a counted reference while it is used, which Ret releases.
    [InlineData("fn f(n: Node) -> int => n.parent!.value", "f", "WeakUpgrade")]
    [InlineData("fn f(a: Node, b: Node) { a.parent = b }", "f", "WeakFromRef")]
    // A new object is owned by its local, and Ret releases it.
    [InlineData("fn f() -> int { let n = Node(1); return n.value }", "f", "")]
    // Released before the end only when the register is reused for another object.
    [InlineData("fn f() -> int { var n = Node(1); n = Node(2); return n.value }", "f", "RefMove")]
    public void PerCall(string source, string function, string expected) => Assert.Equal(expected, Counting(source, function));
}
