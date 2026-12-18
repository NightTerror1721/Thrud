using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>
/// References inside structs, tuples and enums with data, and references passed by <c>ref</c>, <c>in</c> and
/// <c>out</c>: each program runs on the VM, and every object it makes must be gone when it ends.
/// </summary>
public sealed class ValueReferenceTests(ITestOutputHelper output)
{
    private static long Run(string source, string function = "run")
    {
        using var script = new CompiledScript(source);
        int before = script.Instance.LiveBlocks;
        ulong value = script.Call(function);
        Assert.Equal(before, script.Instance.LiveBlocks);
        return (int)(uint)value;
    }

    private const string Types = """
        class Item {
            var power: int
            constructor(power: int) { this.power = power }
        }

        struct Slot {
            var item: Item
            var count: int

            readonly fn total() -> int => item.power * count
            fn swap(other: Item) -> Item {
                let old = item
                item = other
                return old
            }
        }

        struct Pair {
            var left: Slot
            var right: Item?
        }

        enum Loot {
            Nothing
            One(item: Item)
            Many(item: Item, count: int)
        }

        class Bag {
            var slot: Slot
            var loot: Loot = .Nothing
            constructor(slot: Slot) { this.slot = slot }
        }

        var held = Slot(Item(0), 0)

        fn power(loot: Loot) -> int => match loot {
            case .Nothing => 0
            case .One(item) => item.power
            case .Many(item, count) => item.power * count
        }

        fn make(power: int) -> Slot => Slot(Item(power), 2)

        fn pick(slots: (Slot, Slot), first: bool) -> Slot => first ? slots.0 : slots.1

        fn replace(ref item: Item, power: int) { item = Item(power) }

        fn found(out item: Item?) { item = Item(9) }

        fn peek(in item: Item) -> int => item.power

        fn grow(ref slot: Slot) { slot.count += 1; slot.item = Item(slot.item.power + 1) }

        """;

    [Fact]
    public void Listing() => output.WriteLine(CompiledScript.Disassemble(Types + """
        public fn run() -> int {
            var s = make(3)
            let t = s
            s.item = Item(4)
            return s.total() + t.total()
        }
        """));

    [Theory]
    // Structs: copies count, assignments release, a returned struct comes counted.
    [InlineData("public fn run() -> int { let s = Slot(Item(3), 2); return s.total() }", 6)]
    [InlineData("public fn run() -> int { var s = make(3); let t = s; s.item = Item(4); return s.total() + t.total() }", 14)]
    [InlineData("public fn run() -> int { var s = make(3); s = make(5); return s.total() }", 10)]
    [InlineData("public fn run() -> int { var s = make(3); let old = s.swap(Item(7)); return s.item.power * 10 + old.power }", 73)]
    [InlineData("public fn run() -> int { let p = Pair(make(2), null); return p.left.total() + (p.right == null ? 1 : 0) }", 5)]
    [InlineData("public fn run() -> int { var p = Pair(make(2), Item(5)); p.left.item = p.right!; return p.left.total() }", 10)]
    [InlineData("public fn run() -> int => make(4).item.power", 4)]
    // Tuples.
    [InlineData("public fn run() -> int { let t = (Item(2), 3); return t.0.power * t.1 }", 6)]
    [InlineData("public fn run() -> int { let (a, b) = (make(1), make(2)); return a.total() + b.total() }", 6)]
    [InlineData("public fn run() -> int => pick((make(1), make(5)), false).total()", 10)]
    [InlineData("public fn run() -> int { var a = Item(1); var b = Item(2); (a, b) = (b, a); return a.power * 10 + b.power }", 21)]
    // Enums with data.
    [InlineData("public fn run() -> int => power(.One(Item(4))) + power(.Many(Item(2), 3)) + power(.Nothing)", 10)]
    [InlineData("public fn run() -> int { var l: Loot = .One(Item(1)); l = .Many(Item(5), 2); return power(l) }", 10)]
    // In objects and globals.
    [InlineData("public fn run() -> int { let b = Bag(make(3)); b.slot.item = Item(6); b.loot = .One(Item(1)); return b.slot.total() + power(b.loot) }", 13)]
    [InlineData("public fn run() -> int { let b = Bag(make(3)); b.slot.count = 5; return b.slot.total() }", 15)]
    [InlineData("public fn run() -> int { held = make(4); held.item = Item(5); let r = held.total(); held = Slot(Item(0), 0); return r }", 10)]
    [InlineData("public fn run() -> int { let b = Bag(make(3)); let s = b.slot; b.slot = make(1); return s.total() + b.slot.total() }", 8)]
    // ref, in and out.
    [InlineData("public fn run() -> int { var item = Item(1); replace(ref item, 6); return item.power }", 6)]
    [InlineData("public fn run() -> int { found(out let item); return item!.power }", 9)]
    [InlineData("public fn run() -> int { let item = Item(4); return peek(item) + peek(Item(3)) }", 7)]
    [InlineData("public fn run() -> int { var s = make(2); grow(ref s); return s.total() }", 9)]
    [InlineData("public fn run() -> int { let b = Bag(make(2)); grow(ref b.slot); replace(ref b.slot.item, 8); return b.slot.total() }", 24)]
    [InlineData("public fn run() -> int { held = make(1); grow(ref held); let r = held.total(); held = Slot(Item(0), 0); return r }", 6)]
    // A method that changes this, on a place in an object and in a global: this comes back counted.
    [InlineData("public fn run() -> int { let b = Bag(make(3)); let old = b.slot.swap(Item(7)); return b.slot.item.power * 10 + old.power }", 73)]
    [InlineData("public fn run() -> int { held = make(2); let old = held.swap(Item(6)); let r = held.total() * 10 + old.power; held = Slot(Item(0), 0); return r }", 122)]
    // In loops: each assignment releases what it replaces.
    [InlineData("public fn run() -> int { var s = make(1); var i = 0; while i < 10 { s = Slot(Item(s.item.power + 1), s.count); i += 1 }; return s.total() }", 22)]
    [InlineData("public fn run() -> int { var l: Loot = .Nothing; var total = 0; for i in 0..5 { l = .Many(Item(i), 2); total += power(l) }; return total }", 20)]
    // A property of a reference type in a struct.
    [InlineData("struct Tagged { prop item: Item { get; set }; constructor(item: Item) { this.item = item } }\npublic fn run() -> int { var t = Tagged(Item(3)); t.item = Item(5); return t.item.power }", 5)]
    // A ref to a field of an object reached through a parameter or another object.
    [InlineData("fn bump(ref x: int) { x += 1 }\nfn f(i: Item) { bump(ref i.power) }\npublic fn run() -> int { let i = Item(4); f(i); return i.power }", 5)]
    [InlineData("fn bump(ref x: int) { x += 1 }\nfn f(ref s: Slot) { bump(ref s.item.power) }\npublic fn run() -> int { var s = make(2); f(ref s); return s.item.power }", 3)]
    [InlineData("fn bump(ref x: int) { x += 1 }\nfn f(ref s: Slot) { s.item = Item(9); bump(ref s.item.power) }\npublic fn run() -> int { var s = make(2); f(ref s); return s.item.power }", 10)]
    [InlineData("fn bump(ref x: int) { x += 1 }\npublic fn run() -> int { let b = Bag(make(3)); bump(ref b.slot.count); bump(ref b.slot.item.power); return b.slot.total() }", 12)]
    // A method that changes this and returns a part of it: the result and this are counted apart.
    [InlineData("struct Cell { var item: Item; var n: int; fn bump() -> Item { n += 1; return item }; fn me() -> Cell { n += 1; return this } }\npublic fn run() -> int { var c = Cell(Item(4), 0); let i = c.bump(); let d = c.me(); return i.power * 100 + c.item.power * 10 + d.n }", 442)]
    public void Values(string source, long expected) => Assert.Equal(expected, Run(Types + source));

    [Fact]
    public void ACopyKeepsItsObject()
    {
        // The copy holds a count of its own: the object outlives the assignment that drops the first one.
        const string source = """
            public fn run() -> int {
                var s = make(3)
                let copy = s
                s = make(1)
                return copy.item.power * 10 + s.item.power
            }
            """;
        Assert.Equal(31, Run(Types + source));
    }

    [Fact]
    public void AStructWithoutReferencesIsUnchanged()
    {
        // No counting instruction where a value has no references.
        string listing = CompiledScript.Disassemble("""
            struct V { var x: int; var y: int }
            fn swap(v: V) -> V => V(v.y, v.x)
            public fn run() -> int { let v = swap(V(1, 2)); return v.x }
            """);
        Assert.DoesNotContain("Ref", listing, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TH2114", "class N { }\nfn f(ref n: N?) { }\nfn g() { weak var w: N? = null; f(ref w) }")]
    [InlineData("TH2113", "fn f() { let t = (null, 1) }")]
    [InlineData("TH2035", "class N { }\nstruct S { weak var n: N? }")]
    public void Rejected(string code, string source) => Assert.Contains(code, CompiledScript.Codes(source));
}
