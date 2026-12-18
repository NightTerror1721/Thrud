using System.Globalization;
using System.Text;

namespace Thrud.Benchmarks.Compiler;

/// <summary>A generated file of ordinary game code, the same every time, to measure the front end.</summary>
internal static class ParseSource
{
    public static string Generate(int lines)
    {
        var text = new StringBuilder();
        text.Append("module game.generated\n\nimport core.math.{ Vector2, clamp }\nimport game.creatures as creatures\n\n");
        int unit = 0;
        while (CountLines(text) < lines)
        {
            string n = unit.ToString(CultureInfo.InvariantCulture);
            text.Append(CultureInfo.InvariantCulture, $$"""
                /// A creature of kind {{n}}.
                public class Creature{{n}} : Creature, Damageable {
                    public var hp: int = 100
                    public let speed: float = 2.5
                    private var target: Creature? = null
                    public prop isAlive: bool => hp > 0

                    constructor(hp: int, speed: float) : super(), hp = hp, speed = speed { }

                    public fn damage(amount: int, from: Creature?) -> bool {
                        if amount <= 0 { return false }
                        hp = clamp(hp - amount, 0, 1000)
                        if let attacker = from && attacker.isAlive {
                            target = attacker
                        }
                        return hp == 0
                    }

                    public override fn update(dt: float) {
                        let distance = (target?.position ?? position) - position
                        match state {
                            case .Idle => wander(dt)
                            case .Chasing(t) if t.isAlive => moveTowards(t.position, speed * dt)
                            case .Fleeing(from: f) => moveAway(f, speed * 1.5 * dt)
                            case _ => { }
                        }
                        for i in 0..<buffs.length {
                            buffs[i].tick(dt)
                        }
                        let label = $"hp {hp} of {maxHp:0.0} at {distance.length()}"
                        let near = world.creatures.filter(c => c != this && c.position.distance(position) < 10.0)
                    }
                }

                public enum State{{n}} {
                    Idle
                    Chasing(target: Creature)
                    Fleeing(from: Vector2)
                }

                fn score{{n}}(xs: List<int>, weights: Map<string, float>) -> float {
                    var total = 0.0
                    var i = 0
                    while i < xs.length && total < 1e6 {
                        total += xs[i] as float * (weights["base"] ?? 1.0)
                        i += 1
                    }
                    return total >= 0 ? total : -total
                }


                """);
            unit++;
        }

        return text.ToString();
    }

    private static int CountLines(StringBuilder text)
    {
        int count = 0;
        foreach (ReadOnlyMemory<char> chunk in text.GetChunks())
        {
            count += chunk.Span.Count('\n');
        }

        return count;
    }
}
