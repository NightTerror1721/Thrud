using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Thrud.Compiler.Binding;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Emit.Bytecode;
using Thrud.Compiler.Flow;
using Thrud.Compiler.Lowering;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Benchmarks.Compiler;

/// <summary>"--stages": time and bytes allocated by each stage of the compiler, on the generated file of <see cref="CompileSource"/>.</summary>
internal static class StageQuickRun
{
    /// <param name="kind">"values" for the file of structs, tuples and references, "match" for the one of enums and patterns, "classes" for the one of classes, "inheritance" for the one of inheritance and interfaces, "properties" for the one of properties, indexers and weak fields, "valuerefs" for the one of values that hold references, "nullables" for the one of nullable value types, "arrays" for the one of arrays, "strings" for the one of strings, "lists" for the one of lists, "maps" for the one of maps and sets, "spans" for the one of spans and for ref, "fixed" for the one of fixed arrays, span literals and params; "stackstructs" for the one of stack structs; "host" for the one of calls to a host module; "functions" for the one of functions as values; "lambdas" for the one of lambdas and closures; "events" for the one of callers and events; "exceptions" for the one of exceptions; "cleanup" for the one of defer and using; "generators" for the one of co fn and yield; "waits" for the one of start and the functions that wait; "coroutinevalues" for the one of co lambdas and of co fn and events as values; "modules" for the many files that import each other; "modulegenerics" for those that use the generic code and the extensions of others; "modulevariance" for those that convert by variance objects of others; "initial" for those with values given when loading; "moduletypes" for those that use the types of others; "checked" for the one of checked arithmetic; "generics" for the one of generic functions; "generictypes" for the one of generic types; "contracts" for the one of structs and enums that implement interfaces; "variance" for the one of interfaces with variance; else the one of phase 2.</param>
    public static void Run(string? kind = null)
    {
        string[] files = kind switch { "modules" => CompileSource.GenerateModules(10_000), "moduletypes" => CompileSource.GenerateModuleTypes(10_000), "modulegenerics" => CompileSource.GenerateModuleGenerics(10_000), "modulevariance" => CompileSource.GenerateModuleVariance(10_000), "initial" => CompileSource.GenerateInitialValues(10_000), _ => [] };
        string text = files.Length > 0 ? string.Concat(files) : kind switch
        {
            "values" => CompileSource.GenerateValues(10_000),
            "match" => CompileSource.GenerateMatch(10_000),
            "classes" => CompileSource.GenerateClasses(10_000),
            "inheritance" => CompileSource.GenerateInheritance(10_000),
            "properties" => CompileSource.GenerateProperties(10_000),
            "valuerefs" => CompileSource.GenerateValueReferences(10_000),
            "nullables" => CompileSource.GenerateNullables(10_000),
            "arrays" => CompileSource.GenerateArrays(10_000),
            "strings" => CompileSource.GenerateStrings(10_000),
            "lists" => CompileSource.GenerateLists(10_000),
            "maps" => CompileSource.GenerateMaps(10_000),
            "spans" => CompileSource.GenerateSpans(10_000),
            "fixed" => CompileSource.GenerateFixed(10_000),
            "stackstructs" => CompileSource.GenerateStackStructs(10_000),
            "host" => CompileSource.GenerateHostCalls(10_000),
            "functions" => CompileSource.GenerateFunctionValues(10_000),
            "lambdas" => CompileSource.GenerateLambdas(10_000),
            "events" => CompileSource.GenerateEvents(10_000),
            "exceptions" => CompileSource.GenerateExceptions(10_000),
            "cleanup" => CompileSource.GenerateCleanup(10_000),
            "generators" => CompileSource.GenerateGenerators(10_000),
            "waits" => CompileSource.GenerateWaits(10_000),
            "coroutinevalues" => CompileSource.GenerateCoroutineValues(10_000),
            "checked" => CompileSource.GenerateChecked(10_000),
            "generics" => CompileSource.GenerateGenerics(10_000),
            "generictypes" => CompileSource.GenerateGenericTypes(10_000),
            "contracts" => CompileSource.GenerateContracts(10_000),
            "variance" => CompileSource.GenerateVariance(10_000),
            "readonlytypes" => CompileSource.GenerateReadonlyTypes(10_000),
            "operators" => CompileSource.GenerateOperators(10_000),
            "operators-off" => CompileSource.GenerateOperators(10_000, asFunctions: true),
            "equality" => CompileSource.GenerateEquality(10_000),
            "text" => CompileSource.GenerateText(10_000),
            "any" => CompileSource.GenerateAny(10_000),
            "extensions" => CompileSource.GenerateExtensions(10_000),
            "extensions-off" => CompileSource.GenerateExtensions(10_000, asMembers: true),
            "attributes" => CompileSource.GenerateAttributes(10_000),
            "attributes-off" => CompileSource.GenerateAttributes(10_000, without: true),
            "reflection" => CompileSource.GenerateAttributes(10_000, reflects: true),
            "readonly" => CompileSource.GenerateReadonly(10_000),
            "readonly-off" => CompileSource.GenerateReadonly(10_000).Replace("readonly ", "         ", StringComparison.Ordinal),
            "const" => CompileSource.GenerateConst(10_000),
            "freeze" => CompileSource.GenerateFreeze(10_000),
            "freeze-off" => CompileSource.GenerateFreeze(10_000).Replace("const ", "      ", StringComparison.Ordinal).Replace("freeze(", "same(", StringComparison.Ordinal),
            "const-off" => CompileSource.GenerateConst(10_000).Replace("const ", "      ", StringComparison.Ordinal),
            _ => CompileSource.Generate(10_000),
        };
        SourceText[] sources = files.Length > 0 ? [.. files.Select((f, i) => SourceText.From(f, $"part{i}.thrud"))] : [SourceText.From(text, "generated.thrud")];

        // The host module is the host's, bound once: what is measured is the script that imports it.
        var api = SourceText.From(CompileSource.HostApi, "game/api.d.thrud");
        s_host = kind == "host" ? ModuleBinder.Bind(SyntaxTree.Parse(api), "game.api", new DiagnosticBag(), new ModuleContext(), isDeclarations: true).Module : null;
        s_reflects = kind == "reflection";
        int lines = sources.Sum(s => s.LineStarts.Length);
        Console.WriteLine($"{(RuntimeFeature.IsDynamicCodeCompiled ? "CoreCLR" : "NativeAOT")} {Environment.Version}. {lines} lines, {text.Length / 1024} KiB. Median of the runs.");
        Console.WriteLine($"{"Stage",-10}{"ms",9}{"lines/s",14}{"bytes/line",12}{"total MB",10}");

        if (Environment.GetEnvironmentVariable("THRUD_HASH") is not null)
        {
            Thrud.Compiler.CompileResult result = Thrud.Compiler.Compilation.Create(sources, s_host is null ? [] : [api]).Emit();
            if (!result.Success)
            {
                Console.WriteLine(string.Join("\n", result.Diagnostics.Take(5)));
                return;
            }

            byte[] file = [.. result.Modules.SelectMany(m => m.File)];
            Console.WriteLine($"Module {file.Length} bytes, SHA-256 {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file))}");
            if (s_host is not null)
            {
                // Its imports need the functions of a host.
                return;
            }

            // Loading verifies every function, as a host would. The best of some, since the first one also compiles the loader.
            double best = double.MaxValue;
            Thrud.Runtime.Status status = default;
            for (int i = 0; i < 40; i++)
            {
                using Thrud.Runtime.Instance instance = new Thrud.Runtime.ThrudRuntime().CreateInstance();
                var clock = Stopwatch.StartNew();
                status = instance.Load([.. result.Modules.Select(m => Thrud.Runtime.Bytecode.ThrudModule.Load(m.File))]);
                best = Math.Min(best, clock.Elapsed.TotalMilliseconds);
            }

            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Loaded: {status}, in {best:F2} ms at best"));
            return;
        }

        // THRUD_APART: what metadata costs, and what compiling the last module against the files of the others saves.
        bool isApart = Environment.GetEnvironmentVariable("THRUD_APART") is not null;
        if (isApart)
        {
            Thrud.Compiler.CompileResult plain = Thrud.Compiler.Compilation.Create(sources).Emit(), full = Thrud.Compiler.Compilation.Create(sources, [], [], s_metadata).Emit();
            Console.WriteLine($"Files: {plain.Modules.Sum(m => m.File.Length)} bytes, with metadata {full.Modules.Sum(m => m.File.Length)}.");
        }

        using var reasons = new GcReasons();
        var samples = new Dictionary<string, List<(double Ms, long Bytes)>>();
        var total = Stopwatch.StartNew();
        int runs = 0;
        while (total.ElapsedMilliseconds < 5000 || runs < 10)
        {
            if (isApart)
            {
                Apart(sources, samples);
            }
            else
            {
                Once(sources, samples);
            }

            runs++;
        }

        foreach ((string stage, List<(double Ms, long Bytes)> list) in samples)
        {
            list.RemoveRange(0, list.Count / 2);
            double ms = list.Select(s => s.Ms).Order().ElementAt(list.Count / 2);
            long bytes = list.Select(s => s.Bytes).Order().ElementAt(list.Count / 2);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{stage,-10}{ms,9:F2}{lines / ms * 1000,14:N0}{bytes / (double)lines,12:F0}{bytes / 1048576.0,10:F1}"));
        }

        Console.WriteLine($"GC collections over {runs} runs: gen0 {GC.CollectionCount(0)}, gen1 {GC.CollectionCount(1)}, gen2 {GC.CollectionCount(2)}.");
        Thread.Sleep(200);
        Console.WriteLine("Collections by reason: " + string.Join(", ", reasons.Counts.OrderBy(p => p.Key).Select(p => $"{p.Key} {p.Value}")) + ".");
        if (GcReasons.Sample)
        {

            foreach ((string key, int count) in reasons.Allocations.OrderByDescending(p => p.Value).Take(40))
            {
                Console.WriteLine($"{count,6}  {key}");
            }
        }

        Console.WriteLine("Gen2 collections during each stage: " + string.Join(", ", s_gen2.Select(p => $"{p.Key.Trim()} {p.Value}")) + ".");
    }

    private static readonly Dictionary<string, int> s_gen2 = [];

    private static Thrud.Compiler.Symbols.ModuleSymbol? s_host;

    private static bool s_reflects;

    private static void Once(SourceText[] sources, Dictionary<string, List<(double, long)>> samples)
    {
        SyntaxTree[] trees = Measure(samples, "Parse", () => Array.ConvertAll(sources, SyntaxTree.Parse));
        var bag = new DiagnosticBag();
        BoundModule[] modules = Measure(samples, "Bind", () =>
        {
            var context = new ModuleContext(ProgramFacts.Of(trees)) { Reflects = s_reflects };
            if (s_host is not null)
            {
                context.TryAdd(s_host);
            }

            string[] names = [.. trees.Select(t => ModuleBinder.ModuleName(t, "generated"))];
            return ModuleGraph.Order(trees, names).SelectMany(group => ModuleBinder.Bind([.. group.Select(i => (trees[i], names[i], bag))], context)).ToArray();
        });
        List<LoweredFunction>[] lowered = Measure(samples, "Lower", () =>
            Array.ConvertAll(modules, module => module.Module.Functions.Select(f => Lowerer.Lower(f, module.Bodies[f])).ToList()));
        Measure(samples, "Flow", () =>
        {
            for (int m = 0; m < modules.Length; m++)
            {
                for (int i = 0; i < lowered[m].Count; i++)
                {
                    lowered[m][i] = FlowAnalysis.Analyze(lowered[m][i], bag, modules[m].Module.Tree.Source);
                }
            }

            return 0;
        });
        List<int[]> groups = ModuleGraph.Order([.. modules.Select(m => m.Module.Tree)], [.. modules.Select(m => m.Module.Name)]);
        LoweredFunction?[] initializers = Measure(samples, "Order", () =>
        {
            var values = new InitialValues([]);
            var made = new LoweredFunction?[modules.Length];
            foreach (int[] group in groups)
            {
                LoweredFunction?[] ordered = values.Order([.. group.Select(i => (modules[i].Module, lowered[i]))]);
                for (int i = 0; i < group.Length; i++)
                {
                    made[group[i]] = ordered[i];
                }
            }

            return made;
        });
        (BoundModule, List<LoweredFunction>, LoweredFunction?)[] written = [.. modules.Select((module, m) => (module, lowered[m], initializers[m]))];
        Measure(samples, "Emit", () => ModuleEmitter.Emit(written, [], null, null));

        // The parts of the emitter, apart: instruction choice into IR with one emitter for each file, as the
        // module emitter does, then register allocation on copies of the IR made outside the measure.
        Measure(samples, " IR", () =>
        {
            for (int m = 0; m < modules.Length; m++)
            {
                FunctionEmitter emitter = Emitter(modules[m]);
                foreach (LoweredFunction function in lowered[m])
                {
                    emitter.Emit(function);
                }
            }

            return 0;
        });
        FunctionCode[] code = [.. modules.SelectMany((module, m) => lowered[m].Select(f => Emitter(module).Emit(f)))];
        Measure(samples, " Registers", () =>
        {
            foreach (FunctionCode function in code)
            {
                RegisterAllocator.Allocate(function.Code, function.Virtuals, function.Labels, function.Tables, function.Owned, function.Weak, function.Pairs, function.Regions);
            }

            return 0;
        });

        static FunctionEmitter Emitter(BoundModule module) => new(module.Module.Tree.Source)
        {
            Module = module.Module, TypeIndexOf = _ => 0, TestOf = type => (0, type.Class?.IsInterface == true), LiteralIndexOf = _ => 0, HostIndexOf = _ => 0,
            ImportedIndexOf = _ => 0, ImportedGlobalIndexOf = _ => 0,
        };

        if (bag.Items.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            throw new InvalidOperationException(bag.Items[0].ToString());
        }
    }

    private static readonly Thrud.Compiler.CompilationOptions s_metadata = new() { Metadata = true };

    private static void Apart(SourceText[] sources, Dictionary<string, List<(double Ms, long Bytes)>> samples)
    {
        Measure(samples, "Plain", () => Thrud.Compiler.Compilation.Create(sources).Emit());
        Thrud.Compiler.CompileResult all = Measure(samples, "Metadata", () => Thrud.Compiler.Compilation.Create(sources, [], [], s_metadata).Emit());
        if (all.Modules.Count < 2)
        {
            return;
        }

        // With those that it imports and import it, if any.
        SyntaxTree[] trees = [.. sources.Select(SyntaxTree.Parse)];
        SourceText[] last = [.. ModuleGraph.Order(trees, [.. trees.Select(t => ModuleBinder.ModuleName(t, t.Source.Path))])[^1].Select(i => sources[i])];
        Thrud.Compiler.ModuleReference[] references = Measure(samples, "Last", () =>
        {
            Thrud.Compiler.ModuleReference[] read = [.. all.Modules.SkipLast(last.Length).Select(m => Thrud.Compiler.ModuleReference.From(m.File))];
            Check(read);
            return read;
        });
        Measure(samples, " again", () => Check(references));

        int Check(Thrud.Compiler.ModuleReference[] read)
        {
            Thrud.Compiler.CompileResult result = Thrud.Compiler.Compilation.Create(last, [], read, s_metadata).Emit();
            return result.Success ? 0 : throw new InvalidOperationException(result.Diagnostics[0].ToString());
        }
    }

    private static T Measure<T>(Dictionary<string, List<(double, long)>> samples, string stage, Func<T> action)
    {
        GcReasons.Stage = stage;
        int gen2 = GC.CollectionCount(2);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        T result = action();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        if (!samples.TryGetValue(stage, out List<(double, long)>? list))
        {
            samples[stage] = list = [];
        }

        list.Add((ms, bytes));
        s_gen2[stage] = s_gen2.GetValueOrDefault(stage) + GC.CollectionCount(2) - gen2;
        return result;
    }
}
