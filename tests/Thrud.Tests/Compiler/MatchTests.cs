using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>Enums, <c>match</c>, patterns and <c>is</c>, compiled and run on the VM.</summary>
public sealed class MatchTests
{
    private static long Run(string source, string function = "run")
    {
        using var script = new CompiledScript(source);
        ulong value = script.Call(function);
        return source.Contains("-> int", StringComparison.Ordinal) ? (int)(uint)value : (long)value;
    }

    private const string Rarity = """
        enum Rarity { Common, Rare, Epic, Legendary }

        """;

    private const string Effect = """
        enum Effect {
            None
            Damage(amount: int, kind: int = 1)
            Heal(amount: int)
            Teleport(x: int, y: int)

            readonly fn isHarmful() -> bool => this is .Damage
        }

        """;

    [Theory]
    [InlineData("public fn run() -> int { let r: Rarity = .Epic; return int(r) }", 2)]
    [InlineData("public fn run() -> int { let r = Rarity.Legendary; return int(r) }", 3)]
    [InlineData("public fn run() -> int { let r = Rarity.Rare; return r == .Rare ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { let r = Rarity.Rare; return .Epic == r ? 1 : 0 }", 0)]
    [InlineData("public fn run() -> int { let r = Rarity.Rare; return r != Rarity.Common ? 1 : 0 }", 1)]
    [InlineData("var best: Rarity = .Common\npublic fn run() -> int { best = .Epic; return int(best) }", 2)]
    [InlineData("let fixed = Rarity.Epic\npublic fn run() -> int => int(fixed)", 2)]
    [InlineData("fn next(r: Rarity) -> Rarity => match r { case .Common => .Rare\n case .Rare => .Epic\n case _ => .Legendary }\npublic fn run() -> int => int(next(next(.Common)))", 2)]
    public void SimpleEnums(string source, long expected) => Assert.Equal(expected, Run(Rarity + source));

    [Theory]
    [InlineData("enum Layer: u8 { Ground = 1, Water = 2, Air = 4 }\npublic fn run() -> int => int(Layer.Air) + int(Layer.Water)", 6)]
    [InlineData("enum Code { A = 10, B, C = 20, D }\npublic fn run() -> int => int(Code.B) * 100 + int(Code.D)", 1121)]
    [InlineData("enum Neg: i8 { Low = -2, Mid, High }\npublic fn run() -> int => int(Neg.Low) * 10 + int(Neg.High)", -20)]
    [InlineData("[Flags]\nenum Keys: u32 { Up, Down, Jump }\npublic fn run() -> int => int(Keys.Up) * 100 + int(Keys.Down) * 10 + int(Keys.Jump)", 124)]
    [InlineData("[Flags]\nenum Keys { Up, Down, Jump }\npublic fn run() -> int { let k = Keys.Up | .Jump; return int(k) }", 5)]
    [InlineData("[Flags]\nenum Keys { Up, Down, Jump }\npublic fn run() -> int { var k = Keys.None; k |= .Down; k |= .Jump; return int(k & ~Keys.Jump) }", 2)]
    [InlineData("[Flags]\nenum Keys { Up, Down, Jump }\npublic fn run() -> int { let k = Keys.Up | .Jump; return (k.has(.Jump) ? 10 : 0) + (k.has(.Down) ? 1 : 0) + (k.has(Keys.Up | .Jump) ? 100 : 0) }", 110)]
    [InlineData("[Flags]\nenum Keys { Up, Down, Jump }\npublic fn run() -> int { let k = Keys.None; return int(k) + (k == .None ? 7 : 0) }", 7)]
    public void NumberedAndFlags(string source, long expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("public fn run() -> int { let e = Effect.Damage(10, 3); return match e { case .Damage(a, k) => a * 10 + k\n case _ => 0 } }", 103)]
    [InlineData("public fn run() -> int { let e = Effect.Damage(amount: 7); return match e { case .Damage(a, k) => a * 10 + k\n case _ => 0 } }", 71)]
    [InlineData("public fn run() -> int { let e = Effect.Damage(kind: 2, amount: 4); return match e { case .Damage(kind: k, amount: a) => a * 10 + k\n case _ => 0 } }", 42)]
    [InlineData("public fn run() -> int { let e: Effect = .Heal(5); return match e { case .Heal(a) => a\n case .Damage(a, _) => -a\n case .None => 0\n case .Teleport(x, y) => x + y } }", 5)]
    [InlineData("public fn run() -> int { let e = Effect.None; return match e { case .Heal(a) => a\n case .None => 99\n case _ => 0 } }", 99)]
    [InlineData("public fn run() -> int { let e = Effect.Teleport(3, 4); return match e { case .Teleport(x, y) if x > y => 1\n case .Teleport(_, y) => y\n case _ => 0 } }", 4)]
    [InlineData("public fn run() -> int { let e = Effect.Damage(1); return (e.isHarmful() ? 10 : 0) + (Effect.Heal(1).isHarmful() ? 1 : 0) }", 10)]
    [InlineData("public fn run() -> int { var e = Effect.Heal(2); e = .Damage(8); return match e { case .Damage(> 5, _) => 1\n case _ => 2 } }", 1)]
    [InlineData("fn make(n: int) -> Effect => n > 0 ? Effect.Heal(n) : Effect.Damage(-n)\npublic fn run() -> int => match make(-6) { case .Heal(a) => a\n case .Damage(a, _) => a * 100\n case _ => 0 }", 600)]
    [InlineData("public fn run() -> int { let e = Effect.Damage(3); if e is .Damage(amount, _) { return amount }; return 0 }", 3)]
    [InlineData("public fn run() -> int { let e = Effect.Heal(3); if e is .Damage(amount, _) { return amount }; return -1 }", -1)]
    [InlineData("public fn run() -> int { let e = Effect.Teleport(1, 2); return e is .Teleport(_, 2) ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { let e = Effect.Heal(9); if e is .Heal(a) && a > 5 { return a }; return 0 }", 9)]
    [InlineData("public fn run() -> int { let e = Effect.Heal(2); let ok = e is .Heal(a) && a > 5; return ok ? 1 : 0 }", 0)]
    [InlineData("public fn run() -> int { let e = Effect.Heal(2); let isHeal = e is .Heal; return isHeal ? 1 : 0 }", 1)]
    [InlineData("public fn run() -> int { var n = 0; var e = Effect.Heal(3); while e is .Heal(a) { n += a; e = a > 1 ? .Heal(a - 1) : .None }; return n }", 6)]
    [InlineData("public fn run() -> int { let e = Effect.Heal(4); match e { case .Heal(a) | .Damage(a, _) => return a\n case _ => return 0 } }", 4)]
    [InlineData("public fn run() -> int { let e = Effect.Damage(5); match e { case .Heal(a) | .Damage(a, _) => return a\n case _ => return 0 } }", 5)]
    public void DataEnums(string source, long expected) => Assert.Equal(expected, Run(Effect + source));

    [Theory]
    [InlineData(0, 100)]
    [InlineData(1, 101)]
    [InlineData(2, 102)]
    [InlineData(3, 103)]
    public void SwitchOnEnum(int which, long expected)
    {
        string source = Rarity + $$"""
            fn score(r: Rarity) -> int {
                match r {
                    case .Common => return 100
                    case .Rare => return 101
                    case .Epic => return 102
                    case .Legendary => return 103
                }
            }
            public fn run() -> int {
                let r: Rarity = match {{which}} { case 0 => .Common
                    case 1 => .Rare
                    case 2 => .Epic
                    case _ => .Legendary }
                return score(r)
            }
            """;
        Assert.Equal(expected, Run(source));
    }

    [Theory]
    [InlineData(-3, 1)]
    [InlineData(0, 2)]
    [InlineData(5, 3)]
    [InlineData(80, 4)]
    [InlineData(99, 4)]
    [InlineData(100, 5)]
    [InlineData(1000, 6)]
    [InlineData(50, 7)]
    [InlineData(60, 7)]
    [InlineData(70, 7)]
    public void Integers(int value, long expected)
    {
        string source = $$"""
            fn grade(score: int) -> int => match score {
                case < 0 => 1
                case 0 => 2
                case 1..=9 => 3
                case 80..100 => 4
                case 100 => 5
                case 50 | 60 | 70 => 7
                case _ => 6
            }
            public fn run() -> int => grade({{value}})
            """;
        Assert.Equal(expected, Run(source));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 11)]
    [InlineData(2, 12)]
    [InlineData(4, 14)]
    [InlineData(3, 99)]
    [InlineData(-1, 99)]
    [InlineData(5, 99)]
    [InlineData(int.MinValue, 99)]
    public void DenseIntegersSwitch(int value, long expected)
    {
        string source = $$"""
            fn pick(n: int) -> int {
                var r = 0
                match n {
                    case 0 => r = 10
                    case 1 => r = 11
                    case 2 => r = 12
                    case 4 => r = 14
                    case _ => r = 99
                }
                return r
            }
            public fn run() -> int => pick({{value}})
            """;
        Assert.Equal(expected, Run(source));
    }

    [Theory]
    [InlineData("public fn run() -> int { let b = true; return match b { case true => 1\n case false => 2 } }", 1)]
    [InlineData("public fn run() -> int { let t = (1, false); return match t { case (0, _) => 1\n case (_, true) => 2\n case (x, false) => x * 10 } }", 10)]
    [InlineData("struct P { var hp: int; var lv: int }\npublic fn run() -> int { let p = P(0, 3); return match p { case { hp: 0, lv } => lv\n case _ => -1 } }", 3)]
    [InlineData("public fn run() -> int { let c = 'q'; return match c { case 'a'..='z' => 1\n case _ => 0 } }", 1)]
    [InlineData("public fn run() -> int { let x: u8 = 200; return match x { case ..100 => 1\n case _ => 2 } }", 2)]
    [InlineData("public fn run() -> int { let limit = 5; let x = 5; return match x { case == limit => 1\n case _ => 0 } }", 1)]
    [InlineData("public fn run() -> int { let f = 2.5; return match f { case < 0.0 => -1\n case 2.5 => 25\n case _ => 0 } }", 25)]
    [InlineData("public fn run() -> int { var calls = 0; let n = 3; match n { case 1 => calls = 1\n case 3 if calls == 0 => calls = 30\n case _ => calls = 2 }; return calls }", 30)]
    public void OtherPatterns(string source, long expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void SubjectIsReadOnce()
    {
        const string source = """
            var count = 0
            fn next() -> int { count += 1; return count }
            public fn run() -> int {
                let r = match next() { case 5 => 0
                    case 6 => 0
                    case 1 => 100
                    case _ => 7 }
                return r + count
            }
            """;
        Assert.Equal(101, Run(source));
    }

    [Fact]
    public void EnumMatchCompilesToSwitch()
    {
        string source = Rarity + """
            public fn score(r: Rarity) -> int => match r {
                case .Common => 1
                case .Rare => 2
                case .Epic => 3
                case .Legendary => 4
            }
            """;
        string listing = CompiledScript.Disassemble(source);
        Assert.Contains("Switch", listing, StringComparison.Ordinal);
    }
    private const string Shape = """
        struct Vec { var x: int; var y: int }
        enum Kind { Solid, Hollow }
        enum Shape {
            Dot
            Circle(center: Vec, r: int)
            Rect(a: Vec, b: Vec, kind: Kind = .Solid)
        }

        """;

    [Theory]
    [InlineData("public fn run() -> int { let s = Shape.Circle(Vec(1, 2), 5); return match s { case .Circle({ x: 1, y }, r) => y * 10 + r\n case _ => 0 } }", 25)]
    [InlineData("public fn run() -> int { let s = Shape.Rect(Vec(0, 0), Vec(3, 4), .Hollow); return match s { case .Rect(_, b, .Hollow) => b.x * b.y\n case .Rect(_, _, .Solid) => -1\n case _ => 0 } }", 12)]
    [InlineData("fn area(s: Shape) -> int => match s { case .Dot => 0\n case .Circle(_, r) => 3 * r * r\n case .Rect(a, b, _) => (b.x - a.x) * (b.y - a.y) }\npublic fn run() -> int => area(.Rect(Vec(1, 1), Vec(3, 4))) + area(.Circle(Vec(0, 0), 2)) + area(.Dot)", 18)]
    [InlineData("struct Holder { var s: Shape; var n: int }\npublic fn run() -> int { var h = Holder(.Dot, 1); h.s = .Circle(Vec(0, 0), 7); return match h.s { case .Circle(_, r) => r + h.n\n case _ => 0 } }", 8)]
    [InlineData("fn pair() -> (Shape, Kind) => (.Circle(Vec(2, 2), 1), .Hollow)\npublic fn run() -> int { let (s, k) = pair(); return match (k, s) { case (.Hollow, .Circle(c, _)) => c.x\n case _ => 0 } }", 2)]
    [InlineData("var g: Shape = .Dot\nfn bump() -> bool { g = .Dot; return true }\npublic fn run() -> int { g = .Circle(Vec(0, 0), 3); return match g { case .Circle(_, r) if bump() => r\n case _ => 0 } }", 3)]
    [InlineData("fn make(n: int) -> Shape => n > 0 ? Shape.Circle(Vec(n, n), n) : Shape.Dot\npublic fn run() -> int { if make(4) is .Circle(c, r) && r > 2 { return c.x + r }; return 0 }", 8)]
    public void NestedData(string source, long expected) => Assert.Equal(expected, Run(Shape + source));

    [Theory]
    [InlineData("public fn run() -> int { var total = 0; for i in 0..10 { match i { case 3 => continue\n case 7 => break\n case _ => total += i } }; return total }", 18)]
    [InlineData("public fn run() -> int { let a = 2; let b = 3; return match a { case 2 => match b { case 3 => 23\n case _ => 20 }\n case _ => 0 } }", 23)]
    [InlineData("enum Big: i64 { A = 5000000000, B, C }\npublic fn run() -> int { let x = Big.B; return match x { case .A => 1\n case .B => 2\n case .C => 3 } }", 2)]
    [InlineData("public fn run() -> int { let x: i8 = -2; return match x { case -2 => 1\n case -1 => 2\n case 0 => 3\n case 1 => 4\n case _ => 5 } }", 1)]
    [InlineData("public fn run() -> int { let x: u8 = 254; return match x { case 253 => 1\n case 254 => 2\n case 255 => 3\n case _ => 4 } }", 2)]
    [InlineData("public fn run() -> int { let c = 'c'; return match c { case 'a' => 1\n case 'b' => 2\n case 'c' => 3\n case 'd' => 4\n case _ => 0 } }", 3)]
    [InlineData("public fn run() -> int { let c = 'z'; return match c { case 'a' => 1\n case 'b' => 2\n case 'c' => 3\n case _ => 9 } }", 9)]
    [InlineData("public fn run() -> int { let n = 6; return match n { case 1 | 2 => 1\n case 3 | 4 => 2\n case 5..=6 => 3\n case _ => 0 } }", 3)]
    [InlineData("public fn run() -> int { let n = 2; return match n { case 1 => 10\n case 2 if n > 5 => 20\n case 3 => 30\n case x => x } }", 2)]
    [InlineData("public fn run() -> int { let x: u32 = 4000000001; return match x { case 4000000000 => 1\n case 4000000001 => 2\n case 4000000002 => 3\n case _ => 0 } }", 2)]
    [InlineData("var g: (int, int) = (1, 2)\nfn bump() { g = (9, 9) }\nfn read(in t: (int, int)) -> int { match t { case (a, _) => { bump(); return a } } }\npublic fn run() -> int => read(in g)", 1)]
    public void Control(string source, long expected) => Assert.Equal(expected, Run(source));
}
