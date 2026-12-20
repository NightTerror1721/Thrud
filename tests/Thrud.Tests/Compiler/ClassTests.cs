using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Classes, references and null safety, compiled and run on the VM.</summary>
public sealed class ClassTests(ITestOutputHelper output)
{
    private static long Run(string source, string function = "run")
    {
        using var script = new CompiledScript(source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call(function);
        // Every object the call made is released by its end, unless a global keeps it.
        if (!source.Contains("var keep", StringComparison.Ordinal))
        {
            Assert.Equal(before, script.Instance.LiveBlocks);
        }

        return source.Contains("-> int", StringComparison.Ordinal) ? (int)(uint)value : (long)value;
    }

    private const string Trees = """
        class Node {
            var left: Node? = null
            var right: Node? = null
        }

        fn build(depth: int) -> Node {
            let node = Node()
            if depth > 0 {
                node.left = build(depth - 1)
                node.right = build(depth - 1)
            }
            return node
        }

        fn count(node: Node) -> int {
            if node.left == null => return 1
            return count(node.left!) + count(node.right!) + 1
        }

        """;

    private const string BorrowedCount = """
        fn count2(node: Node) -> int {
            let left = node.left else { return 1 }
            return count2(left) + count2(node.right!) + 1
        }

        """;

    [Fact]
    public void TreesListing() => output.WriteLine(CompiledScript.Disassemble(Trees + BorrowedCount + "public fn run() -> int => count2(build(4))"));

    [Fact]
    public void LetFromAFieldBorrows()
    {
        string listing = CompiledScript.Disassemble(Trees + BorrowedCount + "public fn run() -> int => count2(build(4))");
        string count2 = listing[listing.IndexOf("fn count2", StringComparison.Ordinal)..];
        count2 = count2[..count2.IndexOf("fn ", 3, StringComparison.Ordinal)];
        Assert.Contains("LdFldRefB", count2, StringComparison.Ordinal);
        Assert.DoesNotContain("LdFldRef ", count2, StringComparison.Ordinal);
        Assert.Contains("strong 0", count2, StringComparison.Ordinal);
        Assert.Equal(31, Run(Trees + BorrowedCount + "public fn run() -> int => count2(build(4))"));
    }

    [Theory]
    [InlineData("public fn run() -> int => count(build(4))", 31)]
    [InlineData("public fn run() -> int => count(build(0))", 1)]
    // The result of each call lives until the return: it once lost its register to the next one.
    [InlineData("fn pair(a: Node, b: Node) -> int => count(a) * 100 + count(b)\npublic fn run() -> int => pair(build(1), build(2))", 307)]
    public void TreesRun(string source, long expected) => Assert.Equal(expected, Run(Trees + source));

    private const string Shapes = """
        struct Point { var x: int; var y: int }

        class Counter {
            var count = 0
            let step: int
            var origin = Point(x: 0, y: 0)

            constructor(step: int) { this.step = step }
            constructor() : this(1);

            fn add() -> int { count += step; return count }
            fn moved(dx: int) -> int { origin.x += dx; return origin.x }
        }

        class Link {
            let value: int
            var next: Link?
            constructor(value: int, next: Link?) : value = value, next = next;
        }

        fn list(n: int) -> Link? {
            var head: Link? = null
            var i = 0
            while i < n {
                i += 1
                head = Link(i, head)
            }
            return head
        }

        fn sum(list: Link?) -> int {
            var total = 0
            var node = list
            while node != null {
                total += node.value
                node = node.next
            }
            return total
        }

        """;

    [Theory]
    [InlineData("public fn run() -> int { let c = Counter(5); c.add(); return c.add() }", 10)]
    [InlineData("public fn run() -> int { let c = Counter(); c.add(); c.add(); return c.count }", 2)]
    [InlineData("public fn run() -> int { let c = Counter(2); c.moved(3); return c.moved(4) + c.origin.y }", 7)]
    [InlineData("public fn run() -> int => sum(list(10))", 55)]
    [InlineData("public fn run() -> int => sum(list(0))", 0)]
    [InlineData("public fn run() -> int { let l = list(3)!; return l.value * 10 + l.next!.value }", 32)]
    [InlineData("public fn run() -> int { let l = list(3); let n = l?.next?.next; return n == null ? -1 : n.value }", 1)]
    [InlineData("public fn run() -> int { let l = list(1); let n = l?.next?.next; return n == null ? -1 : n.value }", -1)]
    [InlineData("public fn run() -> int { let l = list(1); return (l?.next ?? Link(7, null)).value }", 7)]
    [InlineData("var calls = 0\nfn next() -> Link? { calls += 1; return calls < 4 ? Link(calls, null) : null }\npublic fn run() -> int { var total = 0; while let l = next() { total += l.value }; return total }", 6)]
    [InlineData("public fn run() -> int { var l = list(2); l = l!.next; l = l!.next; return l == null ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { let a = Counter(); let b = a; let c = Counter(); return (a === b ? 1 : 0) + (a !== c ? 10 : 0) + (a == b ? 100 : 0) }", 111)]
    [InlineData("public fn run() -> int { var l: Link? = null; l ??= Link(4, null); l ??= Link(5, null); return l!.value }", 4)]
    [InlineData("public fn run() -> int { let l = list(2); if l != null && l.value == 2 { return l.next!.value }; return 0 }", 1)]
    [InlineData("public fn run() -> int { let l = list(2); let first = l else { return -1 }; return first.value }", 2)]
    [InlineData("public fn run() -> int { let l = list(0); let first = l else { return -1 }; return first.value }", -1)]
    [InlineData("public fn run() -> int { if let a = list(2) && let b = a.next { return a.value * 10 + b.value }; return 0 }", 21)]
    [InlineData("var keep: Link? = null\npublic fn run() -> int { keep = list(3); keep = keep!.next; return keep!.value }", 2)]
    [InlineData("var keep: Link? = null\nfn swap() { keep = null }\npublic fn run() -> int { keep = list(2); return sum(keep) }", 3)]
    [InlineData("public fn run() -> int { let c: Counter? = Counter(3); c?.add(); c?.add(); return c!.count }", 6)]
    [InlineData("public fn run() -> int { let c: Counter? = null; c?.add(); return c == null ? 1 : 0 }", 1)]
    [InlineData("fn drop() -> Link => Link(1, null)\npublic fn run() -> int { drop(); _ = drop(); return 1 }", 1)]
    public void Objects(string source, long expected) => Assert.Equal(expected, Run(Shapes + source));

    private const string Borrowing = """
        struct Pos {
            var x: int
            fn shift(d: int) { x += d }
        }

        class Box {
            var pos = Pos(x: 0)
            var link: Link? = null
            fn value() -> int => link!.value
        }

        var keep: Link? = null
        var box: Box? = null

        fn reset() -> int { keep = null; return 0 }
        fn take(l: Link, n: int) -> int => l.value + n
        fn clear(l: Link) -> int { keep = null; return l.value }
        fn same(l: Link) -> Link => l
        fn after(l: Link) -> Link? => l.next
        fn fill() -> int { box = Box(); box!.link = list(3); return 0 }

        """;

    [Theory]
    [InlineData("public fn run() -> int { keep = list(3); return take(keep!.next!, reset()) }", 2)]
    [InlineData("public fn run() -> int { keep = list(3); return clear(keep!.next!) }", 2)]
    [InlineData("public fn run() -> int { keep = list(3); return same(keep!).value * 10 + after(keep!)!.value }", 32)]
    [InlineData("public fn run() -> int { fill(); box!.pos.shift(4); box!.pos.shift(5); return box!.pos.x }", 9)]
    [InlineData("public fn run() -> int { fill(); return box!.value() + box!.link!.next!.value }", 5)]
    [InlineData("public fn run() -> int { fill(); let b = box!; box = null; return b.value() }", 3)]
    [InlineData("public fn run() -> int { fill(); var l = box!.link; box = null; var t = 0; while l != null { t += l.value; l = l.next }; return t }", 6)]
    [InlineData("public fn run() -> int { var t = 0; for i in 0..5 { let l = list(i); t += sum(l) }; return t }", 20)]
    public void BorrowedReferences(string source, long expected) => Assert.Equal(expected, Run(Shapes + Borrowing + source));

    [Theory]
    [InlineData("public fn run() -> int { let l: Link? = null; return l!.value }")]
    [InlineData("public fn run() -> int { let l = list(1)!; return l.next!.value }")]
    public void NullPanics(string source)
    {
        using var script = new CompiledScript(Shapes + source);
        Assert.Equal(Thrud.Runtime.Status.Exception, script.TryCall("run", out _));
        ulong exception = script.Instance.TakeException();
        Assert.Equal("NullReferenceException", script.Instance.TypeNameOf(exception));
        script.Instance.Release(exception);
    }
}
