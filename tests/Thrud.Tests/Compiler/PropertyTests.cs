using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Properties, indexers and static constructors, compiled and run on the VM.</summary>
public sealed class PropertyTests(ITestOutputHelper output)
{
    private static long Run(string source, string function = "run")
    {
        using var script = new CompiledScript(source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call(function);
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    private const string Player = """
        class Player {
            var gold = 0
            var maxHp = 100
            var changes = 0
            public prop level: int { get; private set } = 1
            public prop isRich: bool => gold > 1000
            public prop hp: int {
                get => field
                set {
                    field = value > maxHp ? maxHp : value < 0 ? 0 : value
                    changes += 1
                }
            } = 100
            public fn levelUp() { level += 1 }
        }

        """;

    [Fact]
    public void Listing() => output.WriteLine(CompiledScript.Disassemble(Player + """
        public fn run() -> int {
            let p = Player()
            p.hp -= 30
            p.levelUp()
            return p.hp + p.level
        }
        """));

    [Fact]
    public void AutomaticCostsAField()
    {
        // An automatic accessor, or get => field, that nothing overrides is no call: the field itself.
        string listing = CompiledScript.Disassemble("""
            class A { prop x: int { get; set } = 0; prop y: int { get => field set => field = value } = 0 }
            public fn run(a: A) -> int { a.x += 1; a.y = a.x; return a.y }
            """);
        output.WriteLine(listing);
        string run = listing[listing.IndexOf("fn run(", StringComparison.Ordinal)..];
        Assert.DoesNotContain("Call", run, StringComparison.Ordinal);
        Assert.DoesNotContain("fn A.x.get", listing, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public fn run() -> int { let p = Player(); return p.hp }", 100)]
    [InlineData("public fn run() -> int { let p = Player(); p.hp = 250; return p.hp * 10 + p.changes }", 1001)]
    [InlineData("public fn run() -> int { let p = Player(); p.hp -= 30; p.hp++; return p.hp * 10 + p.changes }", 712)]
    [InlineData("public fn run() -> int { let p = Player(); p.levelUp(); p.levelUp(); return p.level }", 3)]
    [InlineData("public fn run() -> int { let p = Player(); p.gold = 2000; return p.isRich ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { let p = Player(); let old = p.hp--; return old * 1000 + p.hp }", 100099)]
    [InlineData("public fn run() -> int { let p = Player(); let v = (p.hp = 5); return v * 10 + p.hp }", 55)]
    public void Properties(string source, long expected) => Assert.Equal(expected, Run(Player + source));

    [Theory]
    // Virtual and abstract properties, overridden.
    [InlineData("""
        abstract class Shape { abstract prop area: int { get }; public fn twice() -> int => area * 2 }
        class Square : Shape { var side = 3; override prop area: int => side * side }
        public fn run() -> int { let s: Shape = Square(); return s.twice() + s.area }
        """, 27)]
    [InlineData("""
        class Base { virtual prop name: int { get; set } = 1 }
        class Derived : Base { override prop name: int { get => 41 set { } } }
        public fn run() -> int { let b: Base = Derived(); b.name = 9; return b.name }
        """, 41)]
    // A property of an interface, given by a property, an automatic one, and a field.
    [InlineData("""
        interface Damageable { prop hp: int { get set }; fn isDead() -> bool => hp <= 0 }
        class Barrel : Damageable { public var hp: int = 10 }
        class Orc : Damageable { public prop hp: int { get; set } = 20 }
        class Ghost : Damageable { var raw = 7; public prop hp: int { get => raw set { raw = value } } }
        fn hit(d: Damageable, n: int) -> int { d.hp -= n; return d.isDead() ? 0 : d.hp }
        public fn run() -> int { return hit(Barrel(), 4) * 10000 + hit(Orc(), 5) * 100 + hit(Ghost(), 9) }
        """, 61500)]
    // Static properties and a static constructor.
    [InlineData("""
        class Counter {
            static var made = 0
            static prop count: int { get; set } = 0
            static prop doubled: int => count * 2
            static constructor { made = 5 }
        }
        public fn run() -> int { Counter.count += 3; Counter.count++; return Counter.doubled * 10 + Counter.made }
        """, 85)]
    // A property of a struct: the setter changes the value in place.
    [InlineData("""
        struct Cell { var raw: int = 0; prop value: int { get => raw set { raw = value * 2 } } }
        public fn run() -> int { var c = Cell(); c.value = 4; c.value += 1; return c.raw }
        """, 18)]
    // An indexer.
    [InlineData("""
        class Grid {
            var a = 0
            var b = 0
            prop this[i: int]: int {
                get => i == 0 ? a : b
                set { if i == 0 { a = value } else { b = value } }
            }
        }
        public fn run() -> int { let g = Grid(); g[0] = 3; g[1] = 4; g[1] += g[0]; g[0]++; return g[0] * 10 + g[1] }
        """, 47)]
    // Assigned in a constructor: an automatic one is its field, a written set is a call.
    [InlineData("""
        class Unit {
            prop id: int { get; set }
            prop hp: int { get => field set { field = value + 1 } } = 0
            constructor(id: int) { this.id = id; hp = id * 10 }
        }
        public fn run() -> int { let u = Unit(4); return u.id * 100 + u.hp }
        """, 441)]
    // References in properties: counted through the accessors as through fields.
    [InlineData("""
        class Node {
            var value: int
            prop next: Node? { get; set } = null
            virtual prop link: Node? { get => next set { next = value } }
            constructor(value: int) { this.value = value }
        }
        public fn run() -> int {
            let a = Node(1)
            a.next = Node(2)
            a.link = Node(3)
            a.link!.next = Node(4)
            let far = a.link?.next
            return a.next!.value * 10 + (far == null ? 0 : far!.value)
        }
        """, 34)]
    [InlineData("""
        struct Cell { prop v: int { get; set } = 0 }
        public fn run() -> int { var c = Cell(); c.v = 3; c.v *= 5; return c.v }
        """, 15)]
    [InlineData("""
        var log = 1
        class A { static constructor { log = log * 10 + 2 } }
        class B { static constructor { log = log * 10 + 3 } }
        public fn run() -> int => log
        """, 123)]
    // super.p: the parent's own accessors, for reading, assigning and compound assignment.
    [InlineData("""
        class Base {
            var raw = 1
            virtual prop power: int { get => raw * 10 set { raw = value } }
            virtual prop level: int { get; set } = 2
            virtual prop this[i: int]: int { get => raw + i set { raw = value - i } }
        }
        class Hero : Base {
            override prop power: int { get => super.power + 1 set { super.power = value * 2 } }
            override prop level: int { get => super.level * 100 set { super.level = value } }
            override prop this[i: int]: int { get => super[i] * 2 set { super[i] = value } }
            fn bump() { super.power += 3; super.level++ }
        }
        public fn run() -> int {
            let h = Hero()
            let a = h.power
            h.power = 2
            let b = h.power
            h.bump()
            let c = h.level
            h[1] = 6
            return a * 1000000 + b * 10000 + c * 10 + h[2] % 10
        }
        """, 11413004)]
    // Overloaded indexers: chosen by the types of the indexes.
    [InlineData("""
        enum Side { Left, Right }
        class Grid {
            var cells = 0
            prop this[i: int]: int { get => i * 10 set { cells += value } }
            prop this[s: Side]: int { get => s == .Left ? 1 : 2 set { cells += value * 100 } }
            prop this[x: int, y: int]: int => x * y
            prop this[f: f64]: int => 7
        }
        public fn run() -> int {
            let g = Grid()
            g[3] = 4
            g[Side.Right] = 5
            return g[2] + g[Side.Left] * 1000 + g[2, 3] * 100000 + g[0.5] * 10000000 + g.cells % 1000 * 0
        }
        """, 70000000 + 600000 + 1000 + 20)]
        // ??= on a property and an indexer: get once, set only if it gave null.
    [InlineData("""
        var gets = 0
        var sets = 0
        class Node { var value: int; constructor(value: int) { this.value = value } }
        class Holder {
            var raw: Node? = null
            var counts: int? = null
            virtual prop node: Node? { get { gets += 1; return raw } set { sets += 1; raw = value } }
            prop count: int? { get { gets += 1; return counts } set { sets += 1; counts = value } }
            prop this[i: int]: int? { get { gets += 1; return i == 0 ? counts : null } set { sets += 1; counts = value } }
        }
        public fn run() -> int {
            let h = Holder()
            h.node ??= Node(5)
            h.node ??= Node(9)
            h.count ??= 2
            let c = h.count ??= 7
            var i = 0
            h[i] ??= 8
            return h.node!.value * 1000 + c! * 100 + gets * 10 + sets
        }
        """, 5262)]
        public void Kinds(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("TH2105", "class A { prop x: int { set { } } }\nfn f(a: A) -> int => a.x")]
    [InlineData("TH2106", "class A { prop x: int => 1 }\nfn f(a: A) { a.x = 2 }")]
    [InlineData("TH2043", "class A { prop x: int { get; private set } = 0 }\nfn f(a: A) { a.x = 2 }")]
    [InlineData("TH2107", "class A { prop this[i: int]: int { get; set } }")]
    [InlineData("TH2108", "class A { prop x: int { get => 1 } = 3 }")]
    [InlineData("TH2109", "class A { }\nfn f(a: A) -> int => a[0]")]
    [InlineData("TH2110", "class A { prop this[i: int]: int => i }\nfn f(a: A) -> int => a[0, 1]")]
    [InlineData("TH2005", "class A { prop this[i: int]: int => i; prop this[j: int]: int => j }")]
    [InlineData("TH2021", "class A { prop this[i: int]: int => i; prop this[b: bool]: int => 1 }\nfn f(a: A) -> int => a[1.5]")]
    [InlineData("TH2099", "abstract class A { abstract prop p: int { get } }\nclass B : A { override prop p: int => super.p }")]
    [InlineData("TH2115", "class A { }\nclass B : A { fn f() { let s = super } }")]
    [InlineData("TH2094", "class A { prop p: int => super.p }")]
    // A setter is a method of this: before the fields have their values, it could read one that has none.
    [InlineData("TH3001", "class B { var v = 1 }\nclass A { var b: B; prop p: int { get => b.v set { b.v = value } }; constructor() { p = 1; b = B() } }")]
    [InlineData("TH2111", "class A { static constructor { }; static constructor { } }")]
    [InlineData("TH2112", "class A { static constructor(x: int) { } }")]
    public void Rejected(string code, string source) => Assert.Contains(code, CompiledScript.Codes(source));
}
