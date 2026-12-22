using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Thrud.Benchmarks.Vm;
using Thrud.Compiler;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

namespace Thrud.Benchmarks.Compiler;

/// <summary>
/// "--compiled": the programs that the compiler can build, compiled from Thrud and compared with their
/// hand-written bytecode and with C#, Lua 5.4 and LuaJIT; then the speed of the compiler. "IL" is the compiled
/// program translated to IL, and the others run on the interpreter. "Ratio" is compiled ÷ bytecode, and the rest
/// divide two columns.
/// </summary>
internal static class CompiledQuickRun
{
    public static void Run()
    {
        Console.WriteLine($"{(RuntimeFeature.IsDynamicCodeCompiled ? "CoreCLR" : "NativeAOT")} {Environment.Version}. Microseconds, median.");
        Console.WriteLine($"{"Program",-12}{"C#",10}{"Lua",10}{"LuaJIT",10}{"Bytecode",10}{"Compiled",10}{"IL",10}{"Ratio",8}{"/C#",8}{"IL/C#",8}{"VM/IL",8}{"Lua/IL",8}{"JIT/IL",8}");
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
            double il = workload.HasIl ? Measure(workload.RunIl) : double.NaN;
            workload.Close();
            Console.WriteLine(FormattableString.Invariant(
                $"{workload,-12}{csharp,10:F1}{lua,10:F1}{QuickRun.Cell(luaJit, 10, "F1")}{bytecode,10:F1}{thrud,10:F1}{QuickRun.Cell(il, 10, "F1")}{thrud / bytecode,8:F2}{thrud / csharp,8:F1}{QuickRun.Cell(il / csharp, 8, "F1")}{QuickRun.Cell(thrud / il, 8, "F1")}{QuickRun.Cell(lua / il, 8, "F1")}{QuickRun.Cell(luaJit / il, 8, "F2")}"));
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

        using ThrudModule module = ThrudModule.Load(check.Modules[0].File);
        Console.WriteLine();
        Console.WriteLine($"Loading its module, {module.Functions.Count} functions and {module.Code.Length} instructions.");
        ReportLoad("Interpreter", module, null);
        if (IlBackend.Create() is { } translator)
        {
            ReportLoad("IL", module, translator);
            ReportLoad("IL, 1 thread", module, IlBackend.CreateSequential());
            ReportLoad("IL when hot", module, IlBackend.CreateBackground());
        }
    }

    /// <summary>
    /// What compiling to IL costs at the beginning and when it pays: milliseconds until each program has been loaded
    /// and has run once, 10 times and 100 times.
    /// </summary>
    public static void WarmUp()
    {
        Console.WriteLine($"{"Program",-12}{"Interpreter",30}{"IL at load",30}{"IL when hot",30}");
        foreach (Workload workload in Workloads.All)
        {
            if (workload.Source is null || (Environment.GetEnvironmentVariable("THRUD_ONLY") is { } only && only != workload.ToString()))
            {
                continue;
            }

            string line = $"{workload,-12}";
            foreach (Func<CodeTranslator?> translator in (Func<CodeTranslator?>[])[() => null, IlBackend.Create, IlBackend.CreateBackground])
            {
                double[][] runs = [.. Enumerable.Range(0, 5).Select(_ => workload.WarmUp(translator()))];
                for (int i = 0; i < 3; i++)
                {
                    line += string.Create(CultureInfo.InvariantCulture, $"{runs.Select(r => r[i]).Order().ElementAt(2),10:F2}");
                }
            }

            Console.WriteLine(line);
        }
    }

    /// <summary>Verifying and linking a module and, with a translator, compiling all its functions to machine code.</summary>
    private static void ReportLoad(string name, ThrudModule module, CodeTranslator? translator)
    {
        var times = new List<double>();
        long allocated = 0;
        for (int i = 0; i < 6; i++)
        {
            long before = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();
            using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions { Translator = translator });
            instance.Load(module);
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        }

        // The first time also compiles the translator itself.
        double first = times[0], ms = times.Skip(1).Order().ElementAt(2);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name,-13}{ms,9:F2} ms, the first time {first:F2} ms; {allocated / 1024,8:N0} KiB allocated"));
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
            long before = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();
            action();
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        }

        times.RemoveRange(0, times.Count / 2);
        times.Sort();
        double ms = times[times.Count / 2];
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Compile{ms,9:F2} ms {lines / ms * 1000,12:N0} lines/s {allocated / (double)lines,8:F0} bytes/line"));
    }
}
