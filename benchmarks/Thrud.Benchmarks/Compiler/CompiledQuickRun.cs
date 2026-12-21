using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Thrud.Benchmarks.Vm;
using Thrud.Compiler;
using Thrud.Compiler.Text;

namespace Thrud.Benchmarks.Compiler;

/// <summary>
/// "--compiled": the programs that the compiler can build, compiled from Thrud and compared with their
/// hand-written bytecode and with C#, Lua 5.4 and LuaJIT; then the speed of the compiler. "Ratio" is compiled ÷
/// bytecode, "/C#" compiled ÷ C#, and "Lua/" and "JIT/" how many times faster than each Lua the compiled program is.
/// </summary>
internal static class CompiledQuickRun
{
    public static void Run()
    {
        Console.WriteLine($"{(RuntimeFeature.IsDynamicCodeCompiled ? "CoreCLR" : "NativeAOT")} {Environment.Version}. Microseconds, median.");
        Console.WriteLine($"{"Program",-12}{"C#",10}{"Lua",10}{"LuaJIT",10}{"Bytecode",10}{"Compiled",10}{"Ratio",8}{"/C#",8}{"Lua/",8}{"JIT/",8}");
        foreach (Workload workload in Workloads.All)
        {
            if (workload.Source is null || (Environment.GetEnvironmentVariable("THRUD_ONLY") is { } only && only != workload.ToString()))
            {
                continue;
            }

            workload.Prepare();
            double csharp = Measure(workload.RunCSharp), lua = Measure(workload.RunLua);
            double luaJit = workload.HasLuaJit ? Measure(workload.RunLuaJit) : double.NaN;
            double bytecode = Measure(workload.RunThrud), thrud = Measure(workload.RunCompiled);
            workload.Close();
            Console.WriteLine(FormattableString.Invariant(
                $"{workload,-12}{csharp,10:F1}{lua,10:F1}{QuickRun.Cell(luaJit, 10, "F1")}{bytecode,10:F1}{thrud,10:F1}{thrud / bytecode,8:F2}{thrud / csharp,8:F1}{lua / thrud,8:F2}{QuickRun.Cell(luaJit / thrud, 8, "F2")}"));
        }

        Console.WriteLine();
        string text = CompileSource.Generate(10_000);
        var sourceText = SourceText.From(text, "generated.thrud");
        int lines = sourceText.LineStarts.Length;
        CompileResult check = Compilation.Create(sourceText).Emit();
        if (!check.Success)
        {
            throw new InvalidOperationException($"The generated file does not compile: {check.Diagnostics[0]}");
        }

        Console.WriteLine($"Compiling {lines} lines, {text.Length / 1024} KiB: parse, bind, lower, check the flow and write bytecode.");
        Report(lines, () => Compilation.Create(sourceText).Emit().Modules.Count);
    }

    private static double Measure(Func<long> action)
    {
        var times = new List<double>();
        var total = Stopwatch.StartNew();
        while (total.ElapsedMilliseconds < 800)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            times.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
        }

        times.RemoveRange(0, times.Count / 2);
        times.Sort();
        return times[times.Count / 2];
    }

    private static void Report(int lines, Func<int> action)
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
            $"Compile{ms,9:F2} ms {lines / ms * 1000,12:N0} lines/s {allocated / (double)lines,8:F0} bytes/line"));
    }
}
