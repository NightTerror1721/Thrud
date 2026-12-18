using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Benchmarks.Compiler;

/// <summary>"--parse": lines per second and bytes allocated per line for the lexer and the parser, in seconds.</summary>
internal static class ParseQuickRun
{
    public static void Run()
    {
        string text = ParseSource.Generate(10_000);
        SourceText source = SourceText.From(text, "generated.th");
        int lines = source.LineStarts.Length;
        SyntaxTree check = SyntaxTree.Parse(source);
        if (check.Diagnostics.Count > 0)
        {
            Console.WriteLine($"The generated file has diagnostics, the first: {check.Diagnostics[0]}");
        }

        Console.WriteLine($"{(RuntimeFeature.IsDynamicCodeCompiled ? "CoreCLR" : "NativeAOT")} {Environment.Version}. {lines} lines, {text.Length / 1024} KiB. Median.");
        Report("Lex", lines, () => SyntaxTree.Lex(source, out _).Count);
        Report("Parse", lines, () => SyntaxTree.Parse(source).Root.Items.Count);
    }

    private static void Report(string name, int lines, Func<int> action)
    {
        var times = new List<double>();
        long allocated = 0;
        var total = Stopwatch.StartNew();
        while (total.ElapsedMilliseconds < 3000 || times.Count < 10)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            action();
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        times.RemoveRange(0, times.Count / 2);
        times.Sort();
        double ms = times[times.Count / 2];
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name,-6}{ms,9:F2} ms {lines / ms * 1000,12:N0} lines/s {allocated / (double)lines,8:F0} bytes/line"));
    }
}
