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
