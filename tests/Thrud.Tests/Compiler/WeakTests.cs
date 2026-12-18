using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Weak fields, globals and locals, compiled and run on the VM.</summary>
public sealed class WeakTests(ITestOutputHelper output)
{
    private static long Run(string source, string function = "run")
    {
        using var script = new CompiledScript(source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call(function);
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    private const string Tree = """
        class Node {
            var value: int
            var child: Node? = null
            weak var parent: Node? = null
            constructor(value: int) { this.value = value }
        }

        weak var last: Node? = null

        fn link(parent: Node, child: Node) {
            parent.child = child
            child.parent = parent
        }

        """;

    [Fact]
    public void Listing() => output.WriteLine(CompiledScript.Disassemble(Tree + """
        public fn run() -> int {
            let root = Node(1)
            link(root, Node(2))
            return root.child!.parent!.value
        }
        """));

    [Theory]
    // A cycle through a weak field: both objects are freed when the function ends.
    [InlineData("public fn run() -> int { let root = Node(1); link(root, Node(2)); return root.child!.parent!.value }", 1)]
    [InlineData("public fn run() -> int { let root = Node(1); let kid = Node(2); link(root, kid); if let p = kid.parent { return p.value * 10 }; return 0 }", 10)]
    // The parent is gone: the weak field reads as null.
    [InlineData("fn orphan() -> Node { let kid = Node(2); link(Node(1), kid); return kid }\npublic fn run() -> int { let kid = orphan(); return kid.parent == null ? 5 : 6 }", 5)]
    [InlineData("public fn run() -> int { let root = Node(3); weak let w = root; if let r = w { return r.value }; return 0 }", 3)]
    [InlineData("public fn run() -> int { var total = 0; let root = Node(4); last = root; if let l = last { total = l.value }; last = null; return total }", 4)]
    [InlineData("public fn run() -> int { let a = Node(1); let b = Node(2); b.parent = a; b.parent = null; return b.parent == null ? 1 : 0 }", 1)]
    public void Weak(string source, long expected) => Assert.Equal(expected, Run(Tree + source));

    [Fact]
    public void GoneWhenTheLastStrongReferenceIs()
    {
        // The local keeps the object until it is assigned, and then the weak global reads null.
        const string source = """
            public fn run() -> int {
                var holder: Node? = Node(7)
                last = holder
                let before = last == null ? 0 : 1
                holder = null
                return before * 10 + (last == null ? 2 : 3)
            }
            """;
        output.WriteLine(CompiledScript.Disassemble(Tree + source));
        using var script = new CompiledScript(Tree + source);
        Assert.Equal(12UL, script.Call("run"));
    }

    [Theory]
    [InlineData("TH2104", "class A { weak var x: A }")]
    [InlineData("TH2104", "weak var n = 0")]
    [InlineData("TH9005", "class A { weak var x: A? = null }\nfn f(a: A) { a.x = A() }")]
    public void Rejected(string code, string source) => Assert.Contains(code, CompiledScript.Codes(source));
}
