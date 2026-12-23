using Thrud.Compiler.Diagnostics;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>T: readonly I</c> and <c>T: const I</c>: which types fit, and what can be done with a <c>T</c>.</summary>
public class ViewConstraintTests
{
    private const string Types = """
        class Part { public var n: int = 1 }
        interface Named { readonly fn name() -> int; fn rename(n: int); prop part: Part { get } }
        class Item: Named { public var hp: int = 5; public prop part: Part { get; set } = Part()
         public readonly virtual fn name() -> int => hp
         public fn rename(n: int) { hp = n } }
        class Orc: Item { public override readonly fn name() -> int => hp * 2 }
        struct Tag: Named { public var hp: int; public prop part: Part => Part()
         public readonly fn name() -> int => hp + 100
         public fn rename(n: int) { hp = n } }
        struct Held: Named { public var inner: Part; public prop part: Part => inner
         public readonly fn name() -> int => inner.n
         public fn rename(n: int) { inner.n = n } }
        readonly class Fixed: Named { let n: int = 7; public prop part: Part => Part()
         public readonly fn name() -> int => n
         public fn rename(n: int) { } }

        """;

    private static int Run(string source)
    {
        using var script = new CompiledScript(Types + source);
        int before = script.Instance.LiveBlocks;
        int result = (int)script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return result;
    }

    private static string Errors(string source) =>
        string.Join(' ', Thrud.Compiler.Compilation.Create(Thrud.Compiler.Text.SourceText.From(Types + source, "test.thrud")).Emit().Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));

    [Theory]
    [InlineData("readonly", "Item()", 5)]
    [InlineData("readonly", "Orc()", 10)]
    [InlineData("readonly", "Tag(3)", 103)]
    [InlineData("readonly", "Held(Part())", 1)]
    [InlineData("readonly", "seen", 5)]
    [InlineData("readonly", "seen as readonly Named", 5)]
    [InlineData("readonly", "fixed", 5)]
    [InlineData("const", "fixed", 5)]
    [InlineData("const", "Tag(3)", 103)]
    public void WhatFits(string view, string value, int expected)
    {
        string source = $$"""
            fn nameOf<T: {{view}} Named>(x: T) -> int => x.name()
            fn through<T: {{view}} Named>(x: T) -> int => nameOf(x)
            class Keeps<T: {{view}} Named> { let item: T
             public constructor(item: T) { this.item = item }
             public fn get() -> T => item
             public fn name() -> int => item.name() + nameOf(get()) - through(item) }
            fn check(seen: readonly Item, fixed: const Item) -> int {
             let x = {{value}}
             let a = nameOf(x); let b = through(x); let c = Keeps(x).name()
             return a == b && b == c ? a : -1 }
            public fn run() -> int { let i = Item(); return check(i, freeze(i)) }
            """;
        Assert.Equal(expected, Run(source));
    }

    [Theory]
    [InlineData("fn f<T: const Named>(x: T) { }\nfn g(i: Item) { f(i) }", "TH2152")]
    [InlineData("fn f<T: const Named>(x: T) { }\nfn g(i: readonly Item) { f(i) }", "TH2152")]
    [InlineData("fn f<T: const Named>(x: T) { }\nfn g(i: Held) { f(i) }", "TH2152")]
    [InlineData("fn f<T: const Item>(x: T) { }\nfn g(i: Orc) { f(i) }", "TH2152")]
    [InlineData("fn f<T: const Named>(x: T) { }\nfn g<U: readonly Named>(i: U) { f(i) }", "TH2152")]
    [InlineData("fn f<T: const Named>(x: T) { }\nfn g<U: Named>(i: U) { f(i) }", "TH2152")]
    [InlineData("fn f<T: Named>(x: T) { }\nfn g<U: readonly Named>(i: U) { f(i) }", "TH2152")]
    [InlineData("fn f<T: Named>(x: T) { }\nfn g<U: const Named>(i: U) { f(i) }", "TH2152")]
    [InlineData("fn f<T: readonly Named>(x: T) { }\nfn g(i: Part) { f(i) }", "TH2152")]
    [InlineData("class K<T: const Named> { }\nfn g(k: K<Item>) { }", "TH2152")]
    [InlineData("fn f<T>(x: T) where T: const Named, constructor() { }\nfn g(i: const Item) { f(i) }", "TH2152")]
    [InlineData("fn f<T: constructor()>(x: T) { }\nfn g(i: const Item) { f(i) }", "TH2152")]
    [InlineData("fn f<T>(x: T) where T: readonly Named, Item { }", "TH2161")]
    [InlineData("fn f<T>(x: T) where T: const Named, readonly Item { }", "TH2161")]
    [InlineData("fn f<T: const fn Named>(x: T) { }", "TH2001")]
    [InlineData("fn f<T: const Named>(x: T) { }\nfn g(i: const Item, j: const Named) { f(i); f(j); f<const Item>(i) }", "")]
    [InlineData("fn f<T: readonly Named>(x: T) { }\nfn g<U: const Named, V: Named>(i: U, j: V, k: const V) { f(i); f(j); f(k) }", "")]
    [InlineData("fn f<T>(x: T) where T: const Named, const Item { }\nfn g(i: const Orc) { f(i) }", "")]
    public void WhatDoesNotFit(string source, string codes) => Assert.Equal(codes, Errors(source));

    [Theory]
    [InlineData("fn f<T: readonly Named>(x: T) { x.part.n = 1 }", "TH2045")]
    [InlineData("fn f<T: readonly Named>(x: T) { let r = x.rename }", "TH2045")]
    [InlineData("fn f<T: readonly Item>(x: T) { x.hp = 1 }", "TH2045")]
    [InlineData("fn f<T: readonly Item>(x: T) { x.hp += 1; x.part = Part() }", "TH2045 TH2045")]
    [InlineData("fn f<T: const Item>(x: T) { x.hp = 1 }", "TH2045")]
    [InlineData("fn f<T: readonly Named>(x: T) { let n: Named = x }", "TH2008")]
    [InlineData("fn f<T: readonly Named>(x: T) { let n: const Named = x }", "TH2008")]
    [InlineData("fn f<T: readonly Named>(x: T) { let n: any = x }", "TH2008")]
    [InlineData("fn f<T: const Named>(x: T) { let n: Named = x }", "TH2008")]
    [InlineData("fn f<T: readonly Named>(x: T?) { if let y = x { y.rename(1) } }", "TH2045")]
    [InlineData("fn f<T: readonly Named>(x: List<T>) { x[0].rename(1) }", "TH2045")]
    [InlineData("fn f<T: readonly Named>(x: T) { let p: Part = x.part }", "TH2008")]
    [InlineData("fn f<T: readonly Named>(x: T) { let m: readonly Named = x; if m is readonly Item i { i.hp = 1 } }", "TH2045")]
    [InlineData("fn f<T: const Item>(x: T) { let p: const Part = x.part }", "")]
    [InlineData("fn f<T: const Named>(x: T) { let n: const Named = x; let m: readonly Named = x; let a: const any = x; let t: const T = x; let u: T = t }", "")]
    [InlineData("fn f<T: readonly Named>(x: T) { let m: readonly Named = x; let r: readonly T = x; let u: T = r; let p: readonly Part = x.part }", "")]
    [InlineData("fn f<T: readonly Named>(x: List<T>, y: T) { x.add(y); x[0] = y; let z = x[0].name() }", "")]
    [InlineData("fn f<T: readonly Named>(x: T) { let n: T? = x; let m = n?.name() ?? 1; let a: readonly any = x }", "")]
    public void WhatATCanDo(string source, string codes) => Assert.Equal(codes, Errors(source + "\nfn g(i: Item, t: Tag, c: const Item) { }"));

    /// <summary>In code made for a struct, where the value itself could be changed, what it gives is still only read.</summary>
    [Fact]
    public void AStructGivesWhatTheDefinitionSays() => Assert.Equal(12, Run("""
        fn f<T: readonly Named>(x: T, other: readonly Part) -> int {
         var p = x.part
         let n = p.n
         p = other
         let get = () => x.part
         let both = [x.part, other]
         return n + p.n * 2 + get().n + both.length + both[1].n * 4 - 1 }
        public fn run() -> int => f(Held(Part()), Part()) + f(Item(), Part()) - f(Tag(1), Part()) + 3
        """));

    [Fact]
    public void ExtensionsOfTheConstraint() => Assert.Equal(1506, Run("""
        extend Named { readonly fn twice() -> int => name() * 2 }
        extend Item { readonly fn plus() -> int => hp + 1 }
        class Keeps<T: readonly Item> { let item: T
         public constructor(item: T) { this.item = item } }
        extend Keeps<T> { readonly fn plus() -> int => item.plus() }
        fn f<T: readonly Item>(x: T) -> int => x.twice() * 100 + x.plus()
        public fn run() -> int { let i = Item(); let s: readonly Item = i; return f(s) + Keeps(s).plus() * 0 + 500 }
        """));

    [Fact]
    public void Comparable() => Assert.Equal(3, Run("""
        fn most<T: const Comparable<T>>(a: T, b: T) -> T => a < b ? b : a
        fn more<T: readonly Comparable<T>>(a: T, b: T) -> T => a < b ? b : a
        public fn run() -> int => most(1, 2) + more(1, 0) + most("a", "").byteLength - more("", "a").byteLength
        """));
}
