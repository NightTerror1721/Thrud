using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Inheritance, virtual methods, interfaces, and is, as and as!, compiled and run on the VM.</summary>
public sealed class InheritanceTests(ITestOutputHelper output)
{
    private static long Run(string source, string function = "run")
    {
        using var script = new CompiledScript(source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call(function);
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    private const string Creatures = """
        abstract class Creature {
            var health: int
            constructor(health: int) { this.health = health }
            abstract fn speed() -> int
            virtual fn attack() -> int => 1
            fn describe() -> int => speed() * 100 + attack()
        }

        class Orc : Creature {
            var rage = 2
            constructor() : super(30) {}
            override fn speed() -> int => 3
            override fn attack() -> int => super.attack() + rage
        }

        sealed class Goblin : Creature {
            constructor(health: int) : super(health) {}
            override fn speed() -> int => 5
        }

        """;

    [Fact]
    public void Listing() => output.WriteLine(CompiledScript.Disassemble(Creatures + """
        public fn run() -> int {
            let c: Creature = Orc()
            let g = Goblin(4)
            return c.describe() + g.speed() + g.health
        }
        """));

    [Fact]
    public void InterfaceLoopListing() => output.WriteLine(CompiledScript.Disassemble("""
        public interface Shape { fn area() -> int }
        public abstract class Base : Shape {
            var next: Base? = null
            abstract fn area() -> int
        }

        public fn run(first: Base?) -> i64 {
            var sum: i64 = 0
            var node = first
            while node != null {
                sum += (node as! Shape).area() + node.area()
                node = node.next
            }

            return sum
        }
        """));

    [Theory]
    [InlineData("public fn run() -> int => Orc().describe()", 303)]
    [InlineData("public fn run() -> int { let c: Creature = Goblin(7); return c.describe() }", 501)]
    [InlineData("public fn run() -> int { let c: Creature = Orc(); return c.health + c.attack() }", 33)]
    [InlineData("public fn run() -> int => Goblin(9).health", 9)]
    public void VirtualCalls(string source, long expected) => Assert.Equal(expected, Run(Creatures + source));

    [Fact]
    public void SealedReceiverCallsDirectly()
    {
        string listing = CompiledScript.Disassemble(Creatures + "public fn run() -> int => Goblin(1).speed()");
        string run = listing[listing.IndexOf("fn run", StringComparison.Ordinal)..];
        Assert.DoesNotContain("CallVirt", run, StringComparison.Ordinal);
    }

    [Fact]
    public void BaseReceiverUsesTheVTable()
    {
        string listing = CompiledScript.Disassemble(Creatures + "fn run(c: Creature) -> int => c.speed()");
        Assert.Contains("CallVirt", listing, StringComparison.Ordinal);
    }

    private const string Shapes = """
        interface Shape {
            fn area() -> int
            fn twice() -> int => area() * 2
        }

        interface Named { fn id() -> int }

        class Square : Shape, Named {
            let side: int
            constructor(side: int) { this.side = side }
            fn area() -> int => side * side
            fn id() -> int => 1
        }

        class Rect : Shape {
            let w: int
            let h: int
            constructor(w: int, h: int) { this.w = w; this.h = h }
            fn area() -> int => w * h
            fn twice() -> int => 0
        }

        fn total(a: Shape, b: Shape) -> int => a.area() + b.area()

        """;

    [Theory]
    [InlineData("public fn run() -> int => total(Square(3), Rect(2, 5))", 19)]
    [InlineData("public fn run() -> int { let s: Shape = Square(4); return s.twice() }", 32)]
    [InlineData("public fn run() -> int { let s: Shape = Rect(4, 1); return s.twice() }", 0)]
    [InlineData("public fn run() -> int { let n: Named = Square(4); return n.id() }", 1)]
    public void InterfaceCalls(string source, long expected) => Assert.Equal(expected, Run(Shapes + source));

    /// <summary>A subclass that implements a method the parent took from the interface's default changes it for its objects.</summary>
    [Fact]
    public void SubclassReplacesADefault()
    {
        const string source = """
            class Tile : Shape {
                fn area() -> int => 1
            }

            class Wide : Tile {
                fn twice() -> int => 50
            }

            fn of(s: Shape) -> int => s.twice()

            public fn run() -> int => of(Tile()) + of(Wide()) * 10
            """;
        Assert.Equal(502, Run(Shapes + source));
        Assert.Contains("TH2042", CompiledScript.Codes(Shapes + source + "\nfn other(t: Tile) -> int => t.twice()"));
    }

    [Theory]
    [InlineData("public fn run() -> int { let s: Shape = Square(3); if s is Square { return s.side }; return 0 }", 3)]
    [InlineData("public fn run() -> int { let s: Shape = Rect(1, 2); if s is Square q { return q.side }; return 7 }", 7)]
    [InlineData("public fn run() -> int { let s: Shape = Square(5); let q = s as Square; if q != null { return q.side }; return 9 }", 5)]
    [InlineData("public fn run() -> int { let s: Shape = Rect(5, 1); let q = s as Square; if q != null { return q.side }; return 9 }", 9)]
    [InlineData("public fn run() -> int { let s: Shape = Square(6); return (s as! Square).side }", 6)]
    [InlineData("public fn run() -> int { let s: Shape = Square(6); if s is Named { return 1 }; return 0 }", 1)]
    [InlineData("public fn run() -> int { let s: Shape? = null; if s is Named { return 1 }; return 0 }", 0)]
    [InlineData("public fn run() -> int { let n: Named = Square(2); let s = n as Shape; if s != null { return s.area() }; return 0 }", 4)]
    public void TypeTests(string source, long expected) => Assert.Equal(expected, Run(Shapes + source));

    [Fact]
    public void FailedTrapCastThrows()
    {
        using var script = new CompiledScript(Shapes + "public fn run() -> int { let s: Shape = Rect(1, 1); return (s as! Square).side }");
        Assert.ThrowsAny<Exception>(() => script.Call("run"));
    }

    private const string Construction = """
        class Base {
            var log = 0
            constructor() { log = log * 10 + 1; log = log * 10 + describe() }
            virtual fn describe() -> int => 2
        }

        class Child : Base {
            let tag: int
            constructor(tag: int) : tag = tag {}
            override fn describe() -> int => tag
        }

        class Plain {
            var value: int
            constructor(value: int) { this.value = value }
        }

        class Derived : Plain {
            var extra: int
            constructor(extra: int) : super(extra * 2) { this.extra = value + extra }
        }

        """;

    [Theory]
    [InlineData("public fn run() -> int => Child(7).log", 17)]
    [InlineData("public fn run() -> int => Base().log", 12)]
    [InlineData("public fn run() -> int => Derived(3).extra", 9)]
    public void ConstructionOrder(string source, long expected) => Assert.Equal(expected, Run(Construction + source));

    /// <summary>Only the constructor that is called decides the order: a closed one keeps the parent first.</summary>
    [Fact]
    public void OrderFollowsTheCalledConstructor()
    {
        const string parent = """
            class Mixed {
                var log = 0
                constructor() { log = describe() }
                constructor(start: int) { log = start }
                virtual fn describe() -> int => 1
            }

            """;
        Assert.Equal(25, Run(parent + """
            class Closed : Mixed {
                var extra: int
                constructor(extra: int) : super(20) { this.extra = extra }
            }

            public fn run() -> int { let c = Closed(5); return c.log + c.extra }
            """));
        Assert.Contains("TH2095", CompiledScript.Codes(parent + "class Late : Mixed { var y: int; constructor() : y = 1, super(2) { } }"));
        Assert.Contains("TH2096", CompiledScript.Codes(parent + "class Early : Mixed { var y: int; constructor() : super() { y = 1 } }"));
    }

    private const string Hierarchy = """
        interface Scored { fn score() -> int }
        interface Ranked : Scored { fn rank() -> int }

        class Item {
            var next: Item? = null
            protected var weight = 1
            virtual fn value() -> int => weight
        }

        class Gem : Item, Ranked {
            var shine = 4
            override fn value() -> int => weight + shine
            fn score() -> int => value() * 10
            fn rank() -> int => 2
        }

        fn sum(first: Item?) -> int {
            var total = 0
            var item = first
            while let current = item {
                total += current.value()
                item = current.next
            }
            return total
        }

        fn kind(item: Item) -> int => match item {
            case is Gem g => g.shine
            case _ => 0
        }

        """;

    [Theory]
    [InlineData("public fn run() -> int { let a = Gem(); a.next = Item(); a.next!.next = Gem(); return sum(a) }", 11)]
    [InlineData("public fn run() -> int { let r: Ranked = Gem(); return r.score() + r.rank() }", 52)]
    [InlineData("public fn run() -> int { let s: Scored = Gem(); return s.score() }", 50)]
    [InlineData("public fn run() -> int => kind(Gem()) + kind(Item())", 4)]
    [InlineData("public fn run() -> int { var i: Item = Gem(); if i is Gem { i = Item() }; return i.value() }", 1)]
    [InlineData("public fn run() -> int { let i: Item = Gem(); if !(i is Gem) { return 0 }; return i.shine }", 4)]
    [InlineData("public fn run() -> int { let i: Item = Gem(); if let g = i as Gem { return g.rank() }; return 0 }", 2)]
    public void Hierarchies(string source, long expected) => Assert.Equal(expected, Run(Hierarchy + source));

    [Theory]
    [InlineData("fn f(i: Item) -> int => i.weight")]
    [InlineData("fn f(i: Item) -> int { if i is Gem { i = Item() }; return 0 }")]
    [InlineData("fn f(i: Item) -> int { var j = i; if j is Gem { j = Item(); return j.shine }; return 0 }")]
    public void Rejected(string source) => Assert.NotEmpty(CompiledScript.Codes(Hierarchy + source));
}
