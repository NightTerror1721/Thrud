using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Thrud.Benchmarks.Vm;
using Thrud.Compiler;
using Thrud.Compiler.Assembly;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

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
            if (workload.Source is not { } source)
            {
                continue;
            }

            using var handWritten = new LoadedProgram(Assembler.Assemble("module bench\n" + workload.Bytecode));
            using var compiled = new LoadedProgram(Compile("module bench\n" + source, $"{workload}.thrud"));
            if (handWritten.Run() != compiled.Run())
            {
                throw new InvalidOperationException($"{workload}: the bytecode gives {handWritten.Run()} and the compiled program {compiled.Run()}.");
            }

            workload.Prepare();
            double csharp = Measure(workload.RunCSharp), lua = Measure(workload.RunLua);
            double luaJit = workload.HasLuaJit ? Measure(workload.RunLuaJit) : double.NaN;
            workload.Close();
            double bytecode = Measure(handWritten.Run), thrud = Measure(compiled.Run);
            Console.WriteLine(FormattableString.Invariant(
                $"{workload,-12}{csharp,10:F1}{lua,10:F1}{QuickRun.Cell(luaJit, 10, "F1")}{bytecode,10:F1}{thrud,10:F1}{thrud / bytecode,8:F2}{thrud / csharp,8:F1}{lua / thrud,8:F2}{QuickRun.Cell(luaJit / thrud, 8, "F2")}"));
        }

        // Dispatch: the hand-written programs walk an array, which the compiler cannot build yet; the compiled
        // ones walk a list of the same objects, which adds a counted load of the next one to each call.
        foreach (Workload workload in Vm.Dispatch.All)
        {
            using var handWritten = new LoadedProgram(Assembler.Assemble("module bench\n" + workload.Bytecode));
            using var compiled = new LoadedProgram(Compile("module bench\n" + DispatchSource(workload.ToString()), $"{workload}.thrud"));
            if (handWritten.Run() != compiled.Run())
            {
                throw new InvalidOperationException($"{workload}: the bytecode gives {handWritten.Run()} and the compiled program {compiled.Run()}.");
            }

            double bytecode = Measure(handWritten.Run), thrud = Measure(compiled.Run);
            Console.WriteLine(FormattableString.Invariant($"{workload + "*",-12}{bytecode,10:F1}{thrud,10:F1}{thrud / bytecode,8:F2}"));
        }

        Console.WriteLine("* The compiled program walks a list instead of an array.");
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

    /// <summary>The dispatch workloads of <see cref="Vm.Dispatch"/> in Thrud, over a list of 300 shapes.</summary>
    private static string DispatchSource(string name)
    {
        bool isInterface = name.StartsWith("iface", StringComparison.Ordinal);
        string[] kinds = name.EndsWith('1') ? ["Sq", "Sq", "Sq"] : ["Sq", "Rect", "Tri"];
        string fill = string.Concat(kinds.Select((kind, j) => $"""
                    let shape{j} = {kind}()
                    shape{j}.next = first
                    first = shape{j}

            """));
        string call = isInterface ? "sum += (node as! Shape).area()" : "sum += node.area()";
        return $$"""
            interface Shape { fn area() -> int }

            abstract class Base : Shape {
                var next: Base? = null
                abstract fn area() -> int
            }

            class Sq : Base {
                let s = 5
                override fn area() -> int => s * s
            }

            class Rect : Base {
                let w = 3
                let h = 4
                override fn area() -> int => w * h
            }

            class Tri : Base {
                let b = 4
                let h = 6
                override fn area() -> int => b * h >> 1
            }

            public fn run() -> i64 {
                var first: Base? = null
                var i = 0
                while i < 100 {
            {{fill}}        i += 1
                }

                var sum: i64 = 0
                var round = 0
                while round < 3334 {
                    var node = first
                    while node != null {
                        {{call}}
                        node = node.next
                    }

                    round += 1
                }

                return sum
            }
            """;
    }

    private static ThrudModule Compile(string source, string path)
    {
        CompileResult result = Compilation.Create(SourceText.From(source, path)).Emit();
        if (!result.Success)
        {
            throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
        }

        return ThrudModule.Load(result.Modules[0].File);
    }

    private sealed class LoadedProgram : IDisposable
    {
        private readonly ThrudModule _module;
        private readonly Instance _instance;
        private readonly FunctionHandle _run;
        private readonly ulong[] _results = new ulong[1];

        public LoadedProgram(ThrudModule module)
        {
            _module = module;
            _instance = new ThrudRuntime().CreateInstance();
            if (_instance.Load(module) != Status.Ok)
            {
                throw new InvalidOperationException(_instance.LastTrap.ToString());
            }

            _run = _instance.GetFunction("bench", "run");
        }

        public long Run()
        {
            if (_instance.Invoke(_run, [], _results) != Status.Ok)
            {
                throw new InvalidOperationException(_instance.LastTrap.ToString());
            }

            return (long)_results[0];
        }

        public void Dispose()
        {
            _instance.Dispose();
            _module.Dispose();
        }
    }

    private static double Measure(Func<long> action)
    {
        var times = new List<double>();
        var total = Stopwatch.StartNew();
        while (total.ElapsedMilliseconds < 1500)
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
