using System.Text;

namespace Thrud.Benchmarks.Compiler;

/// <summary>A long file that uses only what the compiler builds today: functions, locals, loops, globals and constants.</summary>
internal static class CompileSource
{
    public static string Generate(int lines)
    {
        var text = new StringBuilder("module generated\n\nconst SCALE = 3\nvar total: i64 = 0\n\n");
        for (int f = 0; CountLines(text) < lines; f++)
        {
            string previous = f > 0 ? $"step{f - 1}(a, b)" : "a";
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn step{f}(a: int, b: int) -> int {{\n")
                .Append("  var sum = 0\n")
                .Append("  for i in 0..b {\n")
                .Append("    if i % 2 == 0 && a > i {\n")
                .Append($"      sum += i * SCALE + {f % 100}\n")
                .Append("    } else {\n")
                .Append("      sum -= a >> 1\n")
                .Append("    }\n")
                .Append("  }\n")
                .Append("  var n = a\n")
                .Append("  while n > 0 {\n")
                .Append("    n = n / 2\n")
                .Append("    if n == 7 { break }\n")
                .Append("  }\n")
                .Append("  total += i64(sum)\n")
                .Append($"  return sum + n + {(f % 5 == 0 ? previous : "1")}\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>A long file of the values of phase 3: structs with methods, tuples, destructuring, ref and out, and if as an expression.</summary>
    public static string GenerateValues(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec {
              var x: f64
              var y: f64 = 0

              readonly fn dot(o: Vec) -> f64 => x * o.x + y * o.y
              fn add(o: Vec) { x += o.x; y += o.y }
            }

            struct Body {
              var position: Vec
              var velocity: Vec
              let mass: f64
            }

            var origin = Vec(0, 0)


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn step{f}(ref b: Body, dt: f64, out energy: f64) -> (f64, int) {{\n")
                .Append("  var v = b.velocity\n")
                .Append($"  v.add(Vec(dt * {f % 7}.0, -dt))\n")
                .Append("  let speed = v.dot(v)\n")
                .Append("  b.velocity = if speed > 100.0 { Vec(v.x / 2.0, v.y / 2.0) } else { v }\n")
                .Append("  b.position.add(Vec(b.velocity.x * dt, b.velocity.y * dt))\n")
                .Append("  let (near, far) = (b.position.x < 10.0, b.position.y > 50.0)\n")
                .Append("  energy = b.mass * speed / 2.0\n")
                .Append("  let moved = b with { mass: b.mass }\n")
                .Append("  var count = near ? 1 : 0\n")
                .Append("  if far { count += 2 }\n")
                .Append(f > 0 && f % 5 == 0 ? $"  let (inner, _) = step{f - 1}(ref b, dt, out let e)\n  count += int(inner + e)\n" : "")
                .Append("  return (moved.position.dot(origin) + speed, count)\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>A long file of the enums and patterns of phase 3: enums with and without data, match, guards, ranges and is.</summary>
    public static string GenerateMatch(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec { var x: int; var y: int }

            enum Rarity { Common, Rare, Epic, Legendary }

            [Flags]
            enum Layer: u8 { Ground, Water, Air }

            enum Effect {
              None
              Damage(amount: int, kind: Rarity = .Common)
              Heal(amount: int)
              Push(by: Vec)

              readonly fn isHarmful() -> bool => this is .Damage
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn apply{f}(e: Effect, hp: int, layers: Layer) -> (int, Rarity) {{\n")
                .Append("  var rarity: Rarity = .Common\n")
                .Append("  let next = match e {\n")
                .Append($"    case .Damage(a, .Legendary) if a > {f % 11} => hp - a * 2\n")
                .Append("    case .Damage(a, k) => { rarity = k; hp - a }\n")
                .Append("    case .Heal(a) | .Push({ x: a, y: _ }) => hp + a\n")
                .Append("    case .None => hp\n")
                .Append("  }\n")
                .Append("  match next {\n")
                .Append("    case < 0 => rarity = .Epic\n")
                .Append($"    case 0..={f % 50 + 10} => rarity = .Rare\n")
                .Append("    case 100 | 200 => rarity = .Legendary\n")
                .Append("    case _ => { }\n")
                .Append("  }\n")
                .Append("  if layers.has(.Water) && e is .Push(v) { return (next + v.y, rarity) }\n")
                .Append(f > 0 && f % 5 == 0 ? $"  let (inner, _) = apply{f - 1}(.Heal(1), next, .Ground | .Air)\n" : "  let inner = 0\n")
                .Append("  return (inner + (e.isHarmful() ? 1 : 0), rarity)\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    private static int CountLines(StringBuilder text)
    {
        int lines = 0;
        foreach (ReadOnlyMemory<char> chunk in text.GetChunks())
        {
            lines += chunk.Span.Count('\n');
        }

        return lines;
    }
}
