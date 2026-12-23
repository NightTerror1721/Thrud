using Thrud.Compiler.Diagnostics;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>freeze(x)</c>: what is copied, what is not, and that the copy is the same as the original.</summary>
public class FreezeTests
{
    private const string Types = """
        class Part { public var n: int = 1; public constructor(n: int = 1) { this.n = n } }
        class Node { public var id: int; public var next: Node? = null; public var part: Part = Part(3)
         public weak var back: Node? = null; public var call: (fn() -> int)? = null
         public constructor(id: int) { this.id = id } }
        struct Call { public var n: int; public var f: fn() -> int }
        class Calls { public var one: Call; public var many: List<Call>; public constructor(c: Call) { one = c; many = [c] } }
        class Sub: Node { public var more: List<Part> = [Part(4), Part(5)]; public constructor(): super(9) { } }
        struct Pair { public var a: Part; public var b: Part }
        enum Shape { none, one(p: Part) }
        class Named { public var name: string; public constructor(name: string) { this.name = name }
         public override readonly fn equals(o: Named) -> bool => name == o.name
         public override readonly fn hash() -> int => name.hash() }

        """;

    private static int Run(string source, bool hashesAddresses = false)
    {
        using var script = new CompiledScript(Types + source, hashesAddresses: hashesAddresses);
        int before = script.Instance.LiveBlocks;
        int result = (int)script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return result;
    }

    private static string Errors(string source) =>
        string.Join(' ', Thrud.Compiler.Compilation.Create(Thrud.Compiler.Text.SourceText.From(Types + source, "test.thrud")).Emit().Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));

    [Theory]
    [InlineData("let a = [1, 2]; let c = freeze(a); a[0] = 9; return c[0] * 10 + c.length", 12)]
    [InlineData("let a: int[] = [1, 2]; let c = freeze(a); a[0] = 9; return c[0] * 10 + c.length", 12)]
    [InlineData("let a = [Part(1), Part(2)]; let c = freeze(a); a[0].n = 9; return c[0].n * 10 + c[1].n", 12)]
    [InlineData("let n = Node(1); n.next = Node(2); let c = freeze(n); n.next!.id = 9; n.part.n = 9; return c.next!.id * 10 + c.part.n", 23)]
    [InlineData("let n: Node = Sub(); let c = freeze(n); if n is Sub s { s.more[1].n = 0 }\n return c is Sub d ? d.more[1].n : 1", 5)]
    [InlineData("let m = [\"a\": Part(1), \"b\": Part(2)]; let c = freeze(m); m[\"a\"].n = 9; m[\"c\"] = Part(3); return c[\"a\"].n * 100 + c[\"b\"].n * 10 + c.length", 122)]
    [InlineData("let s: Set<int> = [1, 2, 3]; s.remove(2); let c = freeze(s); s.add(7); return c.length * 10 + (c.contains(7) ? 1 : 0) + (c.contains(3) ? 2 : 0)", 22)]
    [InlineData("let a: int[4] = [1, 2, 3, 4]; let c = freeze(a); return c[3]", 4)]
    public void TheCopyIsApart(string body, int expected) =>
        Assert.Equal(expected, Run("public fn run() -> int { " + body + " }"));

    [Theory]
    [InlineData("let p = Part(1); let c = freeze([p, p]); return c[0] === c[1] && c[0] !== p ? 1 : 0")]
    [InlineData("let n = Node(1); let m = Node(2); n.next = m; m.back = n; let c = freeze(n); return c.next!.back === c ? 1 : 0")]
    [InlineData("let n = Node(1); let m = Node(2); m.back = n; let c = freeze(m); return c.back === null && m.back === n ? 1 : 0")]
    [InlineData("let p = Part(1); let v = Pair(p, p); let c = freeze(v); p.n = 7; return c.a === c.b && c.a.n == 1 ? 1 : 0")]
    [InlineData("let p = Part(1); let c = freeze((p, 2, p)); p.n = 7; return c.0 === c.2 && c.0.n + c.1 == 3 ? 1 : 0")]
    [InlineData("let p = Part(1); let c = freeze(Shape.one(p)); p.n = 7; return if c is .one(q) { q.n } else { 0 }")]
    [InlineData("var x = 5; let n = Node(1); n.call = () => x; let c = freeze(n); return c.call!() - 4")]
    [InlineData("let p = Part(6); let fs: List<fn() -> int> = [() => p.n, () => 2]; let c = freeze(fs); fs.clear(); p.n = 7; let f = c[0]; let g = c[1]; return f() - g() - 4")]
    [InlineData("var x = 5; let n = Sub(); n.call = () => x; let c = freeze(n); x = 7; return c.call!() - 6")]
    [InlineData("var x = 5; let n = Calls(Call(1, () => x)); let c = freeze(n); x = 7; return c.one.f() + c.many[0].f() - 13")]
    [InlineData("let a: any = [1, 2]; let c = freeze(a); return c is List<int> l && c !== a ? l[0] : 0")]
    [InlineData("let a: Part? = null; return freeze(a) === null ? 1 : 0")]
    [InlineData("let s = \"ab\"; return freeze(s) === s && freeze(3) == 3 ? 1 : 0")]
    [InlineData("let p: const Part = freeze(Part(1)); return freeze(p) === p ? 1 : 0")]
    public void WhatIsKept(string body) => Assert.Equal(1, Run("public fn run() -> int { " + body + " }"));

    /// <summary>A cycle of strong references keeps itself, as any other: the copy cannot be opened to free it.</summary>
    [Fact]
    public void ACycleIsCopiedOnce()
    {
        using var script = new CompiledScript(Types + """
            public fn run() -> int { let n = Node(1); let m = Node(2); n.next = m; m.next = n; let c = freeze(n)
             m.next = null
             return c.next!.next === c && c !== n && c.next!.id == 2 ? 1 : 0 }
            """);
        Assert.Equal(1, (int)script.Call("run"));
    }

    /// <summary>The identity of the object says if there was a copy: the hash of an object is that of its place.</summary>
    [Theory]
    [InlineData("let a = Part(1); let h = a.hash(); let c = freeze(a); return c.hash() == h ? 1 : 0", 1)]
    [InlineData("let a = Part(1); let h = a.hash(); let c = freeze(a); a.n = 2; return c.hash() == h ? 1 : 0", 0)]
    [InlineData("let a = Part(1); let h = a.hash(); let b = a; let c = freeze(a); return c.hash() == h ? 1 : b.n - 1", 0)]
    [InlineData("var a = Part(1); let h = a.hash(); let c = freeze(a); a = Part(2); return c.hash() == h ? a.n - 1 : 0", 1)]
    [InlineData("var a = Part(1); let h = a.hash(); var same = 0\n for i in 0..3 { let c = freeze(a); if c.hash() == h { same += 1 } }\n return same", 0)]
    [InlineData("var same = 0\n for i in 0..3 { let a = Part(i); let h = a.hash(); let c = freeze(a); if c.hash() == h { same += 1 } }\n return same", 3)]
    [InlineData("let a = Part(1); let h = a.hash(); let f = () => a.n; let c = freeze(a); return c.hash() == h ? 1 : f() - 1", 0)]
    [InlineData("let a = Part(1); let h = a.hash(); let b = a; let c = freeze(a); return c.hash() == h ? 1 : 0", 1)]
    [InlineData("let n = Node(1); let m = Node(2); let h = n.hash(); n.next = m; let c = freeze(n); return c.hash() == h ? 1 : m.id - 2", 0)]
    [InlineData("let n = Node(1); let h = n.hash(); n.next = Node(2); let c = freeze(n); return c.hash() == h ? 1 : 0", 1)]
    [InlineData("let a = Part(1); let h = a.hash(); weak let w: Part? = a; let c = freeze(a); return c.hash() == h ? 1 : w === null ? 0 : 2", 2)]
    [InlineData("let a = Part(1); let h = a.hash(); var r = 0\n try { let c = freeze(a); r = c.hash() == h ? 1 : 0; fail() } catch e { r += a.n * 10 }\n return r", 10)]
    [InlineData("let a = Part(1); let h = a.hash(); return pass(a, freeze(a)).hash() == h ? 1 : 0", 0)]
    [InlineData("let a = Part(1); return param(a)", 0)]
    [InlineData("return freeze(shared).hash() == shared.hash() ? 1 : 0", 0)]
    [InlineData("return freeze(same(shared)).hash() == shared.hash() ? 1 : 0", 0)]
    [InlineData("return freeze(holder.part).hash() == holder.part.hash() ? 1 : 0", 0)]
    [InlineData("let c = freeze(shared); shared.n = 9; let r = c.n; shared.n = 1; return r", 1)]
    [InlineData("let n = Node(1); let p = n.part; let c = freeze(n); p.n = 9; return c.part.n", 3)]
    [InlineData("let n = Node(1); n.next = Node(2); let p = n.next!.part; let c = freeze(n); p.n = 9; return c.next!.part.n", 3)]
    [InlineData("let s = Sub(); var c: (const Sub)? = null; for i in s.more { if c === null { c = freeze(s) }\n i.n = 9 }\n return c!.more[0].n", 4)]
    [InlineData("var n: Node? = Node(1); let q = n!; let c = freeze(n!); n = null; q.id = 9; return c.id", 1)]
    [InlineData("let a = [Part(1)]; let p = a[0]; let c = freeze(a); p.n = 9; return c[0].n", 1)]
    [InlineData("let v = Pair(Part(1), Part(2)); let p = v.a; let c = freeze(v); p.n = 9; return c.a.n", 1)]
    [InlineData("return second(shared.n, Node(1))", 3)]
    [InlineData("let a = [shared]; let c = freeze(a); shared.n = 9; let r = c[0].n; shared.n = 1; return r", 1)]
    public void ItIsCopiedOnlyIfOthersHaveIt(string body, int expected) => Assert.Equal(expected, Run($$"""
        let shared = Part(1)
        let holder = Node(1)
        fn fail() { throw Exception("") }
        fn same(p: Part) -> Part => p
        fn pass(p: Part, c: const Part) -> const Part => c
        fn second(k: int, n: Node) -> int { let p = n.part; let m = n; let c = freeze(m); p.n = 9; n.part.n += k; return c.part.n }
        fn param(p: Part) -> int { let h = p.hash(); let c = freeze(p); return c.hash() == h ? 1 : 0 }
        public fn run() -> int { {{body}} }
        """));

    [Theory]
    [InlineData("let p = Part(1); let q = Part(2); let m: Map<Part, int> = [p: 1, q: 2]; m.remove(p); let c = freeze(m); for (k, v) in c { return c[k] * 10 + c.length }\n return 0", 21)]
    [InlineData("let p = Part(1); let m: Map<any, int> = [p: 1, \"a\": 2, 5: 3]; let c = freeze(m); var t = 0\n for (k, v) in c { t += c[k] }\n return t * 10 + c[\"a\"] + c[5]", 65)]
    [InlineData("let p = Named(\"a\"); let m: Map<Named, int> = [p: 1, Named(\"b\"): 2]; let c = freeze(m); return c[Named(\"b\")] * 10 + c[p]", 21)]
    [InlineData("let p = Named(\"a\"); let m: Map<any, int> = [p: 1, Named(\"b\"): 2]; let c = freeze(m); return c[Named(\"b\")] * 10 + c[p]", 21)]
    [InlineData("let k = (\"a\", 1); let m: Map<(string, int), int> = [k: 1, (\"b\", 2): 2]; let c = freeze(m); m[k] = 5; return c[(\"b\", 2)] * 10 + c[k]", 21)]
    [InlineData("let k = (Named(\"a\"), 1); let m: Map<(Named, int), int> = [k: 1]; let c = freeze(m); m[k] = 5; return c[k]", 1)]
    [InlineData("var m: Map<int, List<int>> = [:]\n for i in 0..100 { m[i] = [i] }\n let c = freeze(m); let old = m[50]; old[0] = 0; var t = 0\n for i in 0..100 { t += c[i][0] }\n return t", 4950)]
    public void Maps(string body, int expected) => Assert.Equal(expected, Run("public fn run() -> int { " + body + " }", hashesAddresses: true));

    [Theory]
    [InlineData("let k = (Part(1), 1); let m: Map<(Part, int), int> = [k: 1]; let c = freeze(m); m[k] = 5; return 0", 1)]
    [InlineData("let p = Part(1); let k = (p, 1); let m: Map<(Part, int), int> = [k: 1]; let c = freeze([m]); m.clear(); return 0", 1)]
    [InlineData("let a: List<any> = [start run2()]; let c = freeze(a); return a.length", 1)]
    [InlineData("let k = (Part(1), 1); let m: Map<(Part, int), int> = [:]; let c = freeze(m); m[k] = 5; return c.length", 0)]
    public void WhatCannotBe(string body, int expected) => Assert.Equal(expected, Run($$"""
        co fn run2() yields int { yield 1 }
        fn body() -> int { {{body}} }
        public fn run() -> int { try { return body() } catch e: InvalidOperationException { return 1 } }
        """));

    /// <summary>With no memory for the copy, everything stays as it was.</summary>
    [Fact]
    public void WithoutMemory()
    {
        using var script = new CompiledScript(Types + """
            let all: List<Node> = []
            public fn fill() -> int { for i in 0..5000 { let n = Node(i); if i > 0 { n.back = all[i - 1] }
              all.add(n) }
             return all.length }
            public fn cold() -> int { let c = freeze(all); return c.length }
            public fn sum() -> int { var t = 0
             for n in all { t += n.id + n.part.n }
             return t }
            """, new Thrud.Runtime.InstanceOptions { HeapBytes = 1_600_000 });
        Assert.Equal(5000, (int)script.Call("fill"));
        int blocks = script.Instance.LiveBlocks;
        Assert.Equal(Thrud.Runtime.Status.OutOfMemory, script.TryCall("cold", out _));
        Assert.Equal(blocks, script.Instance.LiveBlocks);
        Assert.Equal(12512500, (int)script.Call("sum"));
    }

    [Fact]
    public void InGenericCode() => Assert.Equal(1111, Run("""
        fn cold<T>(x: T) -> const T => freeze(x)
        class Store<T> { var items: List<T> = []; public fn add(x: T) { items.add(x) }
         public fn all() -> const List<T> => freeze(items) }
        public fn run() -> int { let p = Part(1); let c = cold(p); p.n = 5
         let v = cold(Pair(p, p)); p.n = 6
         let s = Store<Part>(); s.add(p); let all = s.all(); p.n = 7
         let t = Store<int>(); t.add(1); let ints = t.all(); t.add(2)
         return c.n + (v.a.n == 5 && v.a === v.b ? 10 : 0) + (all[0].n == 6 ? 100 : 0) + (ints.length == 1 && cold(3) == 3 && cold("a") == "a" && cold<Part?>(null) === null ? 1000 : 0) }
        """));

    [Theory]
    [InlineData("fn f(xs: int[]) { let c: const int[] = freeze(xs); let d: int[] = freeze(xs) }", "TH2008")]
    [InlineData("fn f(p: Part) { freeze(p).n = 2 }", "TH2045")]
    [InlineData("fn f(p: Part) { let c = freeze(p, p) }", "TH2020")]
    [InlineData("fn f(p: readonly Part) -> const Part => freeze(p)", "")]
    [InlineData("fn f() -> const Map<string, int[]> => freeze([\"a\": [1]])", "")]
    [InlineData("fn f(p: Pair) { let q: const Pair = freeze(p); let a: Part = q.a }", "TH2008")]
    [InlineData("fn freeze(p: Part) -> int => 1\nfn f(p: Part) -> int => freeze(p)", "")]
    [InlineData("let table: const int[] = freeze([1, 2])", "")]
    public void Types_(string source, string codes) => Assert.Equal(codes, Errors(source));

    /// <summary>A long list needs no stack, and many objects need the list of the instance's memory.</summary>
    [Fact]
    public void ManyObjects() => Assert.Equal(49995000, Run("""
        public fn run() -> int { var first = Node(0); var all = [first]
         for i in 1..10000 { let n = Node(i); n.back = all[i - 1]; all.add(n) }
         let c = freeze(all); for n in all { n.id = 0 }
         var t = 0
         for i in 0..10000 { t += c[i].id; if i > 0 && c[i].back !== c[i - 1] { return -1 } }
         return t }
        """));
}
