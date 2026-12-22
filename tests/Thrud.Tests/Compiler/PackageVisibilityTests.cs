using Thrud.Compiler;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>What is <c>internal</c> is seen by every module of its package, and by none of another.</summary>
public sealed class PackageVisibilityTests
{
    private const string Game = """
        module game
        public interface Named { fn name() -> string; prop size: int { get }; prop tag: int { get }; event moved() }
        public interface Wide: Named { fn width() -> int => 3 }
        interface Secret { fn code() -> int }
        public fn open() -> int => hidden() + 1
        fn hidden() -> int => 41
        fn both(x: int) -> int => 1
        public fn both(x: i64) -> int => 2
        public let shown = 5
        let unseen = 6
        public const Max = 7
        const Min = 8
        class Inner { }
        public enum Color { Red, Green }
        enum Mood { Calm }
        event started()
        public event ended()
        public fn raise() { ended() }
        public struct Point {
            public var x: int = 1
            var y: int = 2
            public static let Zero = 0
            static let One = 1
            public readonly fn sum() -> int => x + y
            readonly fn twice() -> int => 2 * (x + y)
            fn equals(other: Point) -> bool => x == other.x
            fn hash() -> int => x
            operator +(a: Point, b: Point) -> Point => Point(a.x + b.x, a.y + b.y)
        }
        public class Base: Named {
            var life: int = 10
            public var name_: string = "base"
            protected var inside: int = 4
            prop size: int => 9
            let tag: int = 8
            prop half: int => life / 2
            public prop power: int { get; set } = 3
            fn name() -> string => name_
            event moved()
            event hurt()
            public virtual fn hit() -> int => armor()
            protected virtual fn armor() -> int => 1
            virtual fn shield() -> int => 2
            fn move() -> int => 1
            static fn make() -> Base => Base()
            public static fn build() -> Base => Base()
        }
        public class Closed {
            constructor(n: int) { }
            public constructor() { }
        }
        public class Shut { constructor() { } }
        public abstract class Half { abstract fn rest() -> int }
        public class Box<T> {
            public var value: T
            var count: int = 1
            public constructor(v: T) { value = v }
            public fn get() -> T => value
            fn peek() -> T => value
            public fn both<U>(u: U) -> (T, U) => (peek(), keep(u))
            fn mixed<U>(u: U) -> U => u
        }
        public class Tagged<T>: Named { fn name() -> string => "t"; prop size: int => 1; let tag: int = 2; event moved() }
        fn keep<T>(x: T) -> T => x
        public fn through<T>(x: T) -> T => keep(x)
        public fn fresh<T>() -> T where T: constructor() => T()
        extend int { public readonly fn doubled() -> int => this * 2; readonly fn tripled() -> int => this * 3 }
        """;

    /// <summary>The same code compiles in the package of the module, and in another one only when it names nothing internal.</summary>
    [Theory]
    [InlineData("open", "open()", true)]
    [InlineData("hidden", "hidden()", false)]
    [InlineData("shown", "shown", true)]
    [InlineData("unseen", "unseen", false)]
    [InlineData("Max", "Max", true)]
    [InlineData("Min", "Min", false)]
    [InlineData("Inner", "Inner() is any", false)]
    [InlineData("Color", "Color.Red", true)]
    [InlineData("Mood", "Mood.Calm", false)]
    [InlineData("Secret", "typeName<Secret>()", false, "fn typeName<T>() -> int => 1")]
    [InlineData("Point", "Point().x", true)]
    [InlineData("Point", "Point().y", false)]
    [InlineData("Point", "Point(1, 2).sum()", true)]
    [InlineData("Point", "Point().twice()", false)]
    [InlineData("Point", "Point.Zero", true)]
    [InlineData("Point", "Point.One", false)]
    [InlineData("Point", "Point() == Point() + Point()", true)]
    [InlineData("Point", "Point().equals(Point())", true)]
    [InlineData("Point", "Point().hash()", true)]
    [InlineData("Point", "Point() with { x: 3 }", true)]
    [InlineData("Point", "Point() with { y: 3 }", false)]
    [InlineData("Point", "Point() is { x: 3 }", true)]
    [InlineData("Point", "Point() is { y: 3 }", false)]
    [InlineData("Base", "Base().name()", true)]
    [InlineData("Base", "Base().size", true)]
    [InlineData("Base", "Base().tag", true)]
    [InlineData("Tagged", "Tagged<int>().tag", true)]
    [InlineData("Base", "D().name()", true, "class D: Base { fn more() -> int => size + tag }")]
    [InlineData("Base", "Base().half", false)]
    [InlineData("Base", "Base().power", true)]
    [InlineData("Base", "Base().life", false)]
    [InlineData("Base", "Base().move()", false)]
    [InlineData("Base", "Base().hit()", true)]
    [InlineData("Base", "Base().shield()", false)]
    [InlineData("Base", "Base.make()", false)]
    [InlineData("Base", "Base.build()", true)]
    [InlineData("Base", "Base().moved += () => { }", true)]
    [InlineData("Base", "Base().hurt += () => { }", false)]
    [InlineData("started", "started += () => { }", false)]
    [InlineData("ended", "ended += () => { }", true)]
    [InlineData("Closed", "Closed()", true)]
    [InlineData("Closed", "Closed(1)", false, "", "TH2020")]
    [InlineData("Shut", "Shut()", false)]
    [InlineData("Box", "Box(1).get()", true)]
    [InlineData("Box", "Box(1).peek()", false)]
    [InlineData("Box", "Box(1).count", false)]
    [InlineData("Box", "Box(1).both(true)", true)]
    [InlineData("Box", "Box(1).mixed(true)", false)]
    [InlineData("Tagged", "Tagged<int>().name()", true)]
    [InlineData("Tagged", "Tagged<int>().size", true)]
    [InlineData("Tagged", "Tagged<int>().moved += () => { }", true)]
    [InlineData("through", "through(3)", true)]
    [InlineData("keep", "keep(3)", false)]
    [InlineData("Base", "D()", true, "interface Sized { fn hit() -> int; prop power: int { get } }\nclass D: Base, Sized { }")]
    [InlineData("fresh, Base", "fresh<Base>()", true)]
    [InlineData("fresh, Shut", "fresh<Shut>()", false, "", "TH2152")]
    [InlineData("open", "4.doubled()", true)]
    [InlineData("open", "4.tripled()", false, "", "TH2001")]
    [InlineData("Base", "D().hit()", true, "class D: Base { protected override fn armor() -> int => inside }")]
    [InlineData("Base", "D().hit()", false, "class D: Base { override fn shield() -> int => 3 }")]
    [InlineData("Base", "D().f()", false, "class D: Base { fn f() -> int => life }")]
    [InlineData("Base", "D().name()", true, "class D: Base { fn f() -> string => name() }")]
    [InlineData("Half", "D().rest()", false, "class D: Half { override fn rest() -> int => 3 }")]
    [InlineData("Shut", "D()", false, "class D: Shut { constructor(): super() { } }")]
    [InlineData("Base", "D()", false, "interface Moves { fn move() -> int }\nclass D: Base, Moves { }", "TH2092")]
    [InlineData("Base", "D()", false, "interface Lives { prop life: int { get } }\nclass D: Base, Lives { }", "TH2092")]
    public void InternalIsSeenOnlyInItsPackage(string names, string code, bool isPublic, string more = "", string error = "TH2194")
    {
        string statement = code.Contains("+=", StringComparison.Ordinal) ? code : $"let _r = {code}";
        foreach (bool whole in new[] { false, true })
        {
            if (whole && names.Contains(',', StringComparison.Ordinal))
            {
                continue;
            }

            // Its names one by one, or after that of the module.
            string start = whole ? "import game as g\n" : $"import game.{{{names}}}\n";
            string text = whole ? $"{System.Text.RegularExpressions.Regex.Replace($"{more}\npublic fn test() {{ {statement} }}", $@"\b{names}\b", $"g.{names}")}" : $"{more}\npublic fn test() {{ {statement} }}";
            CompileResult same = Compile("game", $"{start}{text}", Reference("game", Game));
            Assert.True(same.Success, string.Join("\n", same.Diagnostics));
            CompileResult other = Compile("other", $"{start}{text}", Reference("game", Game));
            Assert.True(isPublic ? other.Success : other.Diagnostics.Any(d => d.Code == error), string.Join("\n", other.Diagnostics));
        }
    }

    [Theory]
    [InlineData("import game.{hidden as _h}", "TH2194: 'hidden' is internal to the package of 'game'.")]
    [InlineData("import game as g\nfn f() -> int => g.hidden()", "TH2194: 'hidden' is internal to the package of 'game'.")]
    [InlineData("import game as g\nfn f(x: g.Inner) { }", "TH2194: 'Inner' is internal to the package of 'game'.")]
    [InlineData("import game.{Point}\nfn f() -> int => Point().y", "TH2194: 'y' is internal to the package of 'Point'.")]
    [InlineData("import game.{Shut}\nfn f() -> Shut => Shut()", "TH2194: 'constructor' is internal to the package of 'Shut'.")]
    [InlineData("import game.{Base}\nclass D: Base { override fn shield() -> int => 3 }", "TH2194: 'shield' is internal to the package of 'Base'.")]
    public void TheErrorSaysIt(string code, string message)
    {
        CompileResult result = Compile("other", code, Reference("game", Game));
        Assert.Equal([message], result.Diagnostics.Where(d => d.Severity == Thrud.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => $"{d.Code}: {d.Message}"));
    }

    /// <summary>One that its package keeps does not win a call of another, nor makes it ambiguous.</summary>
    [Fact]
    public void AnInternalOverloadIsNotACandidateElsewhere()
    {
        const string Code = "module test\nimport game.{both}\npublic fn test() -> int => both(3)";
        Assert.Equal(1UL, Run("game", Code));
        Assert.Equal(2UL, Run("other", Code));
    }

    /// <summary>Nor is it taken as a value: the first one, or the last, may be the one that is hidden.</summary>
    [Theory]
    [InlineData("let f: fn(int) -> i64 = Over().first", true)]
    [InlineData("let f: fn(int) -> i64 = Over().last", true)]
    [InlineData("let f: fn(bool) -> i64 = Over().first", false)]
    [InlineData("let f: fn(bool) -> i64 = Over().last", false)]
    [InlineData("let f: fn(int) -> i64 = Over.start", true)]
    [InlineData("let f: fn(bool) -> i64 = Over.start", false)]
    [InlineData("let f = Over().first", true)]
    [InlineData("let f: fn(int) -> i64 = D().take()", true)]
    [InlineData("let f: fn(bool) -> i64 = D().take()", false)]
    [InlineData("let f = D().only()", false)]
    public void AnInternalOverloadIsNotAValueElsewhere(string code, bool isSeen)
    {
        const string Types = """
            module game
            public class Over {
                fn first(x: bool) -> i64 => 1
                public fn first(x: int) -> i64 => 2
                public fn last(x: int) -> i64 => 2
                fn last(x: bool) -> i64 => 1
                static fn start(x: bool) -> i64 => 1
                public static fn start(x: int) -> i64 => 2
                fn alone() -> i64 => 1
            }
            """;
        string result = code.Contains("fn(bool)", StringComparison.Ordinal) ? "bool" : "int";
        string more = code.Contains("D()", StringComparison.Ordinal) ? $"class D: Over {{ {(code.Contains("only", StringComparison.Ordinal) ? "fn only() -> fn() -> i64 => alone" : $"fn take() -> fn({result}) -> i64 => first")} }}" : "";
        CompileResult made = Compile("other", $"import game.{{Over}}\n{more}\npublic fn test() {{ {code} }}", Reference("game", Types));
        Assert.True(made.Success == isSeen, string.Join("\n", made.Diagnostics));
    }

    /// <summary>The same for indexers, and for the method that <c>&lt;</c> calls.</summary>
    [Theory]
    [InlineData("let _x: int = Table()[true]", false)]
    [InlineData("let _x: int = Table()[1]", true)]
    [InlineData("let _x: int = Table()[to_i64(1)]", true)]
    [InlineData("let _x = Hidden().compareTo(Hidden())", false)]
    [InlineData("let _x = Written() < Written()", true)]
    [InlineData("let _x = Shown() < Shown()", true)]
    public void WhatSymbolsCallIsOfTheirPackageToo(string code, bool isSeen)
    {
        const string Types = """
            module game
            public class Table {
                prop this[x: bool]: int => 1
                prop this[x: int]: int => 1
                public prop this[x: i64]: int => 2
            }
            public class Hidden { fn compareTo(other: Hidden) -> int => 1 }
            public class Written: Comparable<Written> { fn compareTo(other: Written) -> int => 1 }
            public class Shown: Comparable<Shown> { public fn compareTo(other: Shown) -> int => 1 }
            """;
        CompileResult made = Compile("other", $"import game.{{Table, Hidden, Written, Shown}}\nfn to_i64(x: int) -> i64 => x\npublic fn test() {{ {code} }}", Reference("game", Types));
        Assert.True(made.Success == isSeen, string.Join("\n", made.Diagnostics));
    }

    /// <summary>The code of a generic is compiled where it is used, and still sees all of the package it was written in.</summary>
    [Fact]
    public void GenericCodeSeesItsOwnPackage() =>
        Assert.Equal(12UL, Run("other", "module test\nimport game.{Box, through}\nstruct V { public let n: int }\npublic fn test() -> int { let (a, b) = Box(V(5)).both(V(6)); return through(a).n + b.n + 1 }"));

    /// <summary>What a module passes on is seen by those that could import it from where it is.</summary>
    [Fact]
    public void APublicImportDoesNotShowWhatIsInternal()
    {
        ModuleReference game = Reference("game", Game);
        CompileResult made = Compile("game", "public import game.{open, hidden}\npublic import game as whole", game);
        Assert.True(made.Success, string.Join("\n", made.Diagnostics));
        ModuleReference passes = ModuleReference.From(made.Modules[0].File);
        foreach ((string package, string code, bool isSeen) in new[]
        {
            ("other", "import test.{open}\nfn f() -> int => open()", true), ("other", "import test.{hidden}\nfn f() -> int => hidden()", false), ("game", "import test.{hidden}\nfn f() -> int => hidden()", true),
            ("other", "import test.{whole}\nfn f() -> int => whole.open()", true), ("other", "import test.{whole}\nfn f() -> int => whole.hidden()", false),
        })
        {
            CompileResult result = Compilation.Create([SourceText.From("module last\n" + code, "last.thrud")], [], [game, passes], new() { Package = package }).Emit();
            Assert.True(result.Success == isSeen, $"{package} {code}\n{string.Join("\n", result.Diagnostics)}");
        }
    }

    /// <summary>Without a package, all that has none is together; what a package has, even the same names, is apart from it.</summary>
    [Fact]
    public void NoPackageIsOneMorePackage()
    {
        const string Code = "import game.{hidden}\npublic fn test() -> int => hidden()";
        Assert.Null(Reference(null, Game).Package);
        Assert.Equal("a", Reference("a", Game).Package);
        Assert.True(Compile(null, Code, Reference(null, Game)).Success);
        Assert.False(Compile("a", Code, Reference(null, Game)).Success);
        Assert.False(Compile(null, Code, Reference("a", Game)).Success);
        Assert.False(Compile("A", Code, Reference("a", Game)).Success);
    }

    private static ModuleReference Reference(string? package, string source)
    {
        CompileResult result = Compilation.Create([SourceText.From(source, "game.thrud")], [], [], new() { Metadata = true, Package = package }).Emit();
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return ModuleReference.From(result.Modules[0].File);
    }

    private static CompileResult Compile(string? package, string code, ModuleReference reference) =>
        Compilation.Create([SourceText.From(code.StartsWith("module", StringComparison.Ordinal) ? code : "module test\n" + code, "test.thrud")], [], [reference], new() { Metadata = true, Package = package }).Emit();

    private static ulong Run(string package, string code)
    {
        CompileResult game = Compilation.Create([SourceText.From(Game, "game.thrud")], [], [], new() { Metadata = true, Package = "game" }).Emit();
        CompileResult test = Compile(package, code, ModuleReference.From(game.Modules[0].File));
        Assert.True(test.Success, string.Join("\n", test.Diagnostics));
        using Instance instance = Backends.CreateInstance();
        Assert.Equal(Status.Ok, instance.Load(ThrudModule.Load(game.Modules[0].File)));
        Assert.Equal(Status.Ok, instance.Load(ThrudModule.Load(test.Modules[0].File)));
        var results = new ulong[1];
        Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("test", "test"), [], results));
        return results[0];
    }
}
