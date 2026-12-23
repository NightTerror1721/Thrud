using Thrud.Compiler;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>const T</c>: what no one can change.</summary>
public class ConstTypeTests
{
    private const string Types = """
        class Part { public var n: int = 1; constructor(n: int) { this.n = n } }
        interface Named { readonly fn name() -> int }
        class Item: Named { public var hp: int = 5; public var part: Part = Part(2); public var parts: List<Part> = []; public var next: Item? = null; public var grid: int[4]
         constructor(hp: int) { this.hp = hp }
         public prop auto: Part { get; set } = Part(8)
         public virtual prop maybe: Part { get; set } = Part(8)
         public prop code: Part => part
         public readonly fn get() -> Part => part
         public readonly fn fixedPart() -> const int[] => [1, 2]
         public readonly fn name() -> int => hp
         public fn hit(n: int) { hp -= n } }
        class Orc: Item { constructor(): super(9) { } }
        struct Bag { var a: Part; var k: int }
        struct V { var x: int; var s: string }
        readonly class Slot { let part: readonly Part
         constructor(part: readonly Part) { this.part = part } }
        class Box<out T> { let item: T
         constructor(item: T) { this.item = item }
         readonly fn get() -> T => item }
        interface Source<out T> { readonly fn give() -> T }
        class Gives<T>: Source<T> { let item: T
         constructor(item: T) { this.item = item }
         readonly fn give() -> T => item }
        enum Shape { Dot(p: Part), None }
        fn part(p: const Part) -> int => p.n
        fn cast<T>(a: any) -> T? => a as T
        fn test<T: class>(a: any) -> bool => a is T
        fn through<T: class>(a: any) -> bool => test<T>(a)
        fn same<T>(x: T) -> T => x
        fn sum(xs: const int[]) -> int { var t = 0
         for x in xs { t += x }
         return t }


        """;

    private static int Run(string source)
    {
        using var script = new CompiledScript(Types + source);
        int before = script.Instance.LiveBlocks;
        int result = (int)script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return result;
    }

    private static string[] Errors(string source) =>
        [.. Compilation.Create(Thrud.Compiler.Text.SourceText.From(Types + source, "test.thrud")).Emit().Diagnostics
            .Where(d => d.Severity == Thrud.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code)];

    [Theory]
    [InlineData("public fn run() -> int => sum([1, 2, 3])", 6)]
    [InlineData("public fn run() -> int { let xs: const List<string> = [\"a\", \"bcd\"]\n return xs.length * 10 + xs[1].byteLength }", 23)]
    [InlineData("public fn run() -> int { let m: const Map<string, const int[]> = [\"a\": [1, 2], \"b\": [5]]\n return sum(m[\"a\"]) * 10 + sum(m[\"b\"]) }", 35)]
    [InlineData("public fn run() -> int { let m: const Map<string, List<int>> = [\"a\": [1, 2]]\n return m[\"a\"].length }", 2)]
    [InlineData("public fn run() -> int { let s: const Set<int> = [1, 2, 2]\n return s.length }", 2)]
    [InlineData("public fn run() -> int { let xs: const int[][] = [[1], [2, 3]]\n return sum(xs[1]) }", 5)]
    [InlineData("public fn run() -> int { let xs: const int[]? = null\n return sum(xs ?? [4]) }", 4)]
    [InlineData("fn both(c: bool) -> const int[] => c ? [1] : [2, 3]\npublic fn run() -> int => sum(both(true)) * 10 + sum(both(false))", 15)]
    public void NewLiteralsAreConstant(string source, int expected) => Assert.Equal(expected, Run(source));

    /// <summary>What is always constant is the same type.</summary>
    [Theory]
    [InlineData("fn f(n: const int, s: const string, v: const V, t: const (int, string)) -> int => n + s.byteLength + v.x + t.0\npublic fn run() -> int { var v = V(2, \"\"); return f(1, \"ab\", v, (3, \"\")) }", 8)]
    [InlineData("fn f(a: const any) -> int => a is int n ? n : 0\npublic fn run() -> int { let s: const any = \"x\"; return f(7) + (s is string ? 10 : 0) }", 17)]
    public void WhatHoldsNothingThatChangesIsConstant(string source, int expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void WhatIsReadIsConstant() => Assert.Equal(0, Run("""
        fn read(e: const Item, b: const Bag, s: const Slot, o: const Shape) -> int {
         var t = part(e.part) + part(e.auto) + part(b.a) + part(s.part) + e.name() + e.grid[0] + e.code.n + e.get().n + sum(e.fixedPart())
         for p in e.parts { t += part(p) }
         if let n = e.next { t += part(n.part) }
         if e is Orc boss { t += part(boss.part) }
         if o is .Dot(p) { t += part(p) }
         let all: readonly Item = e
         let named: const Named = e
         return t + all.hp + named.name() }
        fn wide(b: const Box<Orc>, l: const List<Orc>) -> int { let c: const Box<Item> = b
         let m: const List<Item> = l
         return part(c.item.part) + part(m[0].part) }
        public fn run() -> int => 0
        """));

    /// <summary>Nothing that others can change becomes constant, nor a constant something that can change.</summary>
    [Theory]
    [InlineData("fn f(p: Part) -> const Part => p")]
    [InlineData("fn f(p: readonly Part) -> const Part => p")]
    [InlineData("fn f(p: const Part) -> Part => p")]
    [InlineData("fn f(p: const Part) { p.n = 2 }")]
    [InlineData("fn f(e: const Item) { e.hit(1) }")]
    [InlineData("fn f(e: const Item) { e.part = Part(1) }")]
    [InlineData("fn f(l: const List<Part>) { l.add(Part(1)) }")]
    [InlineData("fn f(l: const List<Part>) -> Part => l[0]")]
    [InlineData("fn f(xs: int[]) -> const int[] => xs")]
    [InlineData("fn f(p: Part) -> const Part[] => [p]")]
    [InlineData("fn f(p: Part) -> const Map<int, Part> => [1: p]")]
    [InlineData("fn f(p: Part) -> const Set<Part> => [p]")]
    [InlineData("fn f(p: Part) -> const Bag => Bag(p, 1)")]
    [InlineData("fn f(b: const Bag, p: Part) -> const Bag => b with { a: p }")]
    [InlineData("fn f(s: Slot) -> const Slot => s")]
    [InlineData("fn f(p: Part) -> const any => p")]
    [InlineData("fn f(p: Part, c: const Part) -> const Part => true ? p : c")]
    [InlineData("fn f(p: Part, c: const Part) -> const Part => false ? c : p")]
    [InlineData("fn f(p: Part, c: const Part?) -> const Part => c ?? p")]
    [InlineData("fn f(e: const Item) -> const Part => e.get()")]
    [InlineData("fn f(e: const Item) -> const Part => e.code")]
    [InlineData("fn f(e: const Item) -> const Part => e.maybe")]
    [InlineData("fn f(a: any) -> const Part? => a as const Part")]
    [InlineData("fn f(a: any) -> bool => a is const Part")]
    [InlineData("fn f(e: Item) -> const Orc? => e as const Orc")]
    [InlineData("fn f(e: Item) -> const Orc => e as! const Orc")]
    [InlineData("fn f(a: Part) -> const Part? => cast<const Part>(a)")]
    [InlineData("fn f(a: Part) -> bool => test<const Part>(a)")]
    [InlineData("fn f(a: Part) -> bool => through<const Part>(a)")]
    [InlineData("fn f(p: Part) -> const Part => same<const Part>(p)")]
    [InlineData("fn f<T>(x: T) -> const T => x")]
    [InlineData("fn f(l: List<Part>) -> List<const Part> => l")]
    [InlineData("fn f(l: List<const Part>) -> List<Part> => l")]
    [InlineData("fn f(l: readonly List<Part>) -> readonly List<const Part> => l")]
    [InlineData("fn f(b: Box<Part>) -> readonly Box<const Part> => b")]
    [InlineData("fn f(s: Source<Part>) -> Source<const Part> => s")]
    [InlineData("interface Has { prop p: Part { get } }\nfn f(h: const Has) -> const Part => h.p")]
    [InlineData("class K { var p: Part = Part(1)\n readonly fn me() -> const K => this }")]
    [InlineData("class K { var p: Part = Part(1)\n readonly fn me() -> const Part => p }")]
    [InlineData("class K { var p: Part = Part(1)\n prop me: const Part => p }")]
    [InlineData("fn f(e: const Item) -> fn() -> const Part => e.get")]
    [InlineData("fn f(e: const Item) -> fn(int) => e.hit")]
    [InlineData("fn f(p: Part) -> const Part[2] => [p, p]")]
    [InlineData("fn f(p: Part) -> const (Part, int) => (p, 1)")]
    [InlineData("fn f(p: Part, c: const Part) -> const Part { var x = c\n x = p\n return x }")]
    [InlineData("fn f(p: Part, c: bool, q: const Part) -> const Part => match c { case true => p\n case false => q }")]
    [InlineData("fn f(p: Part, q: const Part) -> const Part { let xs = [q, p]\n return xs[0] }")]
    [InlineData("fn f(p: Part, q: const Part) -> const Part { let g = (c: bool) => c ? q : p\n return g(true) }")]
    [InlineData("fn f(e: const Item) { for p in e.parts { p.n = 1 } }")]
    [InlineData("fn f(o: const Shape) { if o is .Dot(p) { p.n = 1 } }")]
    [InlineData("fn f(o: Shape) -> const Part? { if o is .Dot(p) { return p }\n return null }")]
    [InlineData("co fn g(e: const Item) -> const Part { return e.get() }")]
    [InlineData("extend Part { readonly fn it() -> Part => Part(3) }\nfn f(p: const Part) -> const Part => p.it()")]
    [InlineData("fn g(xs: const Span<int>) -> int => xs[0]\nfn f() -> int { var a: int[4]\n return g(a) }")]
    [InlineData("fn g(xs: const Span<int>) -> int => xs[0]\nfn f(a: int[]) -> int => g(a)")]
    [InlineData("fn g(xs: const Span<int>) -> int => xs[0]\nfn f(a: Span<int>) -> int => g(a)")]
    [InlineData("fn g(h: fn(const Part) -> int) -> int => 0\nfn f() -> int => g((p: const Part) => { p.n = 1\n return 1 })")]
    [InlineData("fn g(h: fn(Part) -> int) -> int => h(Part(1))\nfn f() -> int => g((p: const Part) => p.n)")]
    [InlineData("fn g(ref p: const Part) { }\nfn f() { var p = Part(1)\n g(ref p) }")]
    [InlineData("fn g(out p: const Part, c: const Part) { p = c }\nfn f(c: const Part) { var p = Part(1)\n g(out p, c) }")]
    public void ConstantIsForAll(string source)
    {
        string[] errors = Errors(source);
        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.Contains(e, (string[])["TH2008", "TH2012", "TH2045", "TH2159", "TH2203"]));
    }

    [Theory]
    [InlineData("fn f(p: const Part) -> readonly Part => p")]
    [InlineData("fn f(l: List<const Part>) -> readonly List<Part> => l")]
    [InlineData("fn f(l: readonly List<const Part>) -> const Part => l[0]")]
    [InlineData("fn f(l: const List<readonly Part>) -> const Part => l[0]")]
    [InlineData("fn f(p: Part, c: const Part) -> readonly Part => true ? p : c")]
    [InlineData("fn f(p: Part, c: const Part?) -> readonly Part => c ?? p")]
    [InlineData("fn f(c: const Part?) -> const Part? => c ?? null")]
    [InlineData("fn f(b: const Bag) -> const Bag => b with { k: 3 }")]
    [InlineData("fn f(b: const Bag, p: const Part) -> const Bag => b with { a: p }")]
    [InlineData("fn f(e: const Item) -> const Orc? => e as Orc")]
    [InlineData("fn f(a: const any) -> const Part? => a as const Part")]
    [InlineData("fn f(p: const Part) -> const Part => same(p)")]
    [InlineData("fn g<T>(x: const T) -> const T => x\nfn f(p: const Part) -> const Part => g(p)")]
    [InlineData("fn g(xs: const Span<int>) -> int => xs[0]\nfn f(a: const int[]) -> int => g(a)")]
    [InlineData("fn g(xs: readonly Span<int>) -> int => xs[0]\nfn f(a: const int[]) -> int => g(a)")]
    [InlineData("fn f(b: Box<const Part>) -> readonly Box<readonly Part> => b")]
    [InlineData("fn f(s: Source<const Part>) -> Source<readonly Part> => s")]
    [InlineData("fn g(h: fn(const Part) -> int) -> int => 0\nfn f() -> int => g((p: readonly Part) => p.n)")]
    [InlineData("fn f(p: const Part) -> bool => p == p && p === p")]
    [InlineData("fn g(t: const Type) -> int => t.fields.length\nfn f() -> int => g(typeof(Bag))")]
    [InlineData("fn f(e: const Item) -> fn() -> readonly Part => e.get")]
    [InlineData("fn f(p: const Part) -> const Part[2] => [p, p]")]
    [InlineData("fn f(p: Part, c: const Part, r: readonly Part) -> bool => p == c && c == p && p === c && c === p && r == c && c == r && p != c")]
    [InlineData("fn f(p: Part?, c: const Part?) -> bool => p == c && c == p && p === c && c != null")]
    [InlineData("fn f(b: Bag, c: const Bag) -> bool => b == c && c == b")]
    [InlineData("fn f(l: const List<Part>) -> List<const Part> { let made: List<const Part> = []\n for p in l { made.add(p) }\n return made }")]
    [InlineData("fn f(p: Part, c: const Part) -> readonly Part => match p.n { case 1 => p\n case _ => c }")]
    [InlineData("fn f(m: Map<const Slot, int>, k: const Slot) -> bool => m.containsKey(k)")]
    [InlineData("fn f() -> const (int[], int) => ([1], 2)")]
    [InlineData("class K { var all: List<const Part> = []\n fn add(p: const Part) { all.add(p) } }")]
    public void WhatConverts(string source) => Assert.Empty(Errors(source));

    /// <summary>What comes from the object is constant, and what the code of a type gives is not, also when its module is a file.</summary>
    [Theory]
    [InlineData("e.field", true)]
    [InlineData("e.stored", true)]
    [InlineData("e.fixedPart()", true)]
    [InlineData("e.computed", false)]
    [InlineData("e.method()", false)]
    [InlineData("e.replaced", false)]
    [InlineData("h.stored", false)]
    [InlineData("g.get()", false)]
    [InlineData("g.item", true)]
    public void WhatACompiledFileGivesIsAsConstant(string value, bool isConst)
    {
        const string Library = """
            module lib
            public class Part { public var n = 1 }
            public interface Has { prop stored: Part { get } }
            public let shared: Part = Part()
            public class G<T> { public let item: T
             public constructor(item: T) { this.item = item }
             public readonly fn get() -> T => item }
            public class E: Has { public var field: Part = Part()
             public prop stored: Part { get; set } = Part()
             public virtual prop replaced: Part { get; set } = Part()
             public prop computed: Part => shared
             public readonly fn method() -> Part => shared
             public readonly fn fixedPart() -> const int[] => [1] }
            """;
        string source = $"module t\nimport lib.{{Part, Has, E, G}}\nfn f(e: const E, h: const Has, g: const G<Part>) -> {(value.EndsWith("Part()", StringComparison.Ordinal) ? "const int[]" : "const Part")} => {value}";
        CompileResult library = Compilation.Create([Thrud.Compiler.Text.SourceText.From(Library, "lib.thrud")], [], [], new() { Metadata = true }).Emit();
        Assert.True(library.Success, string.Join("\n", library.Diagnostics));
        CompileResult apart = Compilation.Create([Thrud.Compiler.Text.SourceText.From(source, "t.thrud")], [], [ModuleReference.From(library.Modules[0].File)], new() { Metadata = true }).Emit();
        CompileResult together = Compilation.Create([Thrud.Compiler.Text.SourceText.From(Library, "lib.thrud"), Thrud.Compiler.Text.SourceText.From(source, "t.thrud")], [], [], new() { Metadata = true }).Emit();
        foreach (CompileResult result in new[] { apart, together })
        {
            Assert.True(result.Success == isConst, $"{result.Success}: {string.Join("\n", result.Diagnostics)}");
            Assert.All(result.Diagnostics.Where(d => d.Severity == Thrud.Compiler.Diagnostics.DiagnosticSeverity.Error), d => Assert.Equal("TH2008", d.Code));
        }
    }

    /// <summary>Who was compiled when a parameter took anything does not run with a module that asks for what no one changes.</summary>
    [Theory]
    [InlineData("int[]", "const int[]", false)]
    [InlineData("readonly int[]", "const int[]", false)]
    [InlineData("const int[]", "const int[]", true)]
    public void AModuleThatAsksForMoreIsNoticed(string before, string after, bool loads)
    {
        byte[] first = Library(before), second = Library(after);
        CompileResult user = Compilation.Create(
            [Thrud.Compiler.Text.SourceText.From("module t\nimport lib.{sum}\npublic fn run() -> int => sum([1, 2])", "t.thrud")],
            [], [ModuleReference.From(first)], new() { Metadata = true }).Emit();
        Assert.True(user.Success, string.Join("\n", user.Diagnostics));
        using Thrud.Runtime.Instance instance = Backends.CreateInstance();
        Exception? failure = Record.Exception(() => instance.Load(Thrud.Runtime.Bytecode.ThrudModule.Load(second), Thrud.Runtime.Bytecode.ThrudModule.Load(user.Modules[0].File)));
        Assert.Equal(loads, failure is null);

        static byte[] Library(string type) => Compilation.Create(
            [Thrud.Compiler.Text.SourceText.From($"module lib\npublic fn sum(xs: {type}) -> int => xs[0] + xs[1]", "lib.thrud")], [], [], new() { Metadata = true }).Emit().Modules[0].File;
    }

    [Fact]
    public void AConstantInAnyKeepsItsType() => Assert.Equal(1021, Run("""
        fn f(a: const any) -> int => a is int[] xs ? sum(xs) * 10 : a is string ? 1 : 0
        fn g(a: any) -> int => a is Row r ? sum(r.xs) * 1000 : 0
        struct Row { let xs: const int[] }
        public fn run() -> int { let xs: const int[] = [2]
         return f(xs) + f("a") + g(Row([1])) }
        """));

    /// <summary>The arguments of a type say it, so a test can ask; those of another do not become it.</summary>
    [Fact]
    public void InstancesOfConstantsAreTypesApart() => Assert.Equal(101, Run("""
        fn is1(a: any) -> bool => a is Source<const int[]>
        fn is2(a: any) -> bool => a is Source<readonly int[]>
        public fn run() -> int { let c: const int[] = [1]
         let k = Gives<const int[]>(c)
         let w = Gives<int[]>([1])
         return (is1(k) ? 1 : 0) + (is1(w) ? 10 : 0) + (is2(k) && is2(w) ? 100 : 0) }
        """));
}
