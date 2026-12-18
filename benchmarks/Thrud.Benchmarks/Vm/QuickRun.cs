using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Thrud.Benchmarks.Vm;

/// <summary>
/// Measures every program in C#, Lua 5.4, LuaJIT and Thrud in a few seconds, without BenchmarkDotNet, so it also works compiled with NativeAOT.
/// The result is the median of the runs. For numbers to publish on CoreCLR, use <see cref="VmBenchmark"/>.
/// </summary>
internal static class QuickRun
{
    public static void Run(string? filter)
    {
        Console.WriteLine($"{(RuntimeFeature.IsDynamicCodeCompiled ? "CoreCLR" : "NativeAOT")} {Environment.Version}. Microseconds, median.");
        if (!LuaJit.IsAvailable)
        {
            Console.WriteLine("LuaJIT is not built, so its columns are empty: run benchmarks/luajit/build.ps1.");
        }

        Console.WriteLine($"{"Program",-12}{"C#",10}{"Lua",10}{"LuaJIT",10}{"Thrud",10}{"Thrud/C#",10}{"Lua/Thrud",11}{"JIT/Thrud",11}");
        foreach (Workload workload in Workloads.All)
        {
            if (filter is not null && !workload.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            workload.Prepare();
            double csharp = Measure(workload.RunCSharp), lua = Measure(workload.RunLua), thrud = Measure(workload.RunThrud);
            double luaJit = workload.HasLuaJit ? Measure(workload.RunLuaJit) : double.NaN;
            Console.WriteLine(FormattableString.Invariant(
                $"{workload,-12}{csharp,10:F1}{lua,10:F1}{Cell(luaJit, 10, "F1")}{thrud,10:F1}{thrud / csharp,10:F1}{lua / thrud,11:F2}{Cell(luaJit / thrud, 11, "F2")}"));
            workload.Close();
        }
    }

    /// <summary>A number right-aligned in a column, or a dash for a missing one.</summary>
    internal static string Cell(double value, int width, string format) =>
        (double.IsNaN(value) ? "-" : value.ToString(format, CultureInfo.InvariantCulture)).PadLeft(width);

    private static double Measure(Func<long> action)
    {
        // The first half warms up, with time for the JIT to replace the code.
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
}
