using System.Diagnostics;
using Thrud.Benchmarks.Vm;
using Thrud.Compiler;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

namespace Thrud.Benchmarks.Compiler;

/// <summary>
/// "--freeze": what freeze costs for a list of 1,000 objects and an array of 100,000 numbers: making them, making
/// and freezing them where they are, and copying them, beside the copy that a script writes by hand.
/// </summary>
internal static class FreezeQuickRun
{
    private const string Source = """
        module generated
        class Item { public var a = 1; public var b = 2.0 }
        fn items() -> List<Item> { let all: List<Item> = []
          for i in 0..1000 { all.add(Item()) }
          return all }
        let some: List<Item> = items()
        let numbers: int[] = Array(100000, i => i)
        public fn makeObjects() -> int { let x = items(); return x.length }
        public fn makeAndFreezeObjects() -> int { let x = items(); let c = freeze(x); return c.length }
        public fn copyObjects() -> int { let c = freeze(some); return c.length }
        public fn copyObjectsByHand() -> int { let all: List<Item> = []
          for i in some { let n = Item(); n.a = i.a; n.b = i.b; all.add(n) }
          return all.length }
        public fn copyNumbers() -> int { let c = freeze(numbers); return c.length }
        public fn copyNumbersByHand() -> int { let c = Array(numbers.length, i => numbers[i]); return c.length }
        public fn freezeSmall() -> int { var t = 0
          for i in 0..1000 { let x = Item(); let c = freeze(x); t += c.a }
          return t }
        public fn makeSmall() -> int { var t = 0
          for i in 0..1000 { let x = Item(); t += x.a }
          return t }
        """;

    public static void Run()
    {
        CompileResult result = Compilation.Create(SourceText.From(Source, "generated.thrud")).Emit();
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Diagnostics[0].ToString());
        }

        using ThrudModule module = ThrudModule.Load(result.Modules[0].File);
        using Instance vm = Load(module, null), il = Load(module, IlBackend.Create());
        Console.WriteLine($"{"Microseconds, median",-24}{"VM",10}{"IL",10}");
        foreach (string name in (string[])["makeObjects", "makeAndFreezeObjects", "copyObjects", "copyObjectsByHand", "copyNumbers", "copyNumbersByHand", "makeSmall", "freezeSmall"])
        {
            Console.WriteLine(FormattableString.Invariant($"{name,-24}{Measure(vm, name),10:F1}{Measure(il, name),10:F1}"));
        }
    }

    private static Instance Load(ThrudModule module, CodeTranslator? translator)
    {
        Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions { Translator = translator });
        return instance.Load([module]) == Status.Ok ? instance : throw new InvalidOperationException(instance.LastTrap.ToString());
    }

    private static double Measure(Instance instance, string name)
    {
        FunctionHandle handle = instance.GetFunction("generated", name);
        ulong[] results = new ulong[1];
        var times = new List<double>();
        var total = Stopwatch.StartNew();
        while (total.ElapsedMilliseconds < 700)
        {
            long start = Stopwatch.GetTimestamp();
            if (instance.Invoke(handle, [], results) != Status.Ok)
            {
                throw new InvalidOperationException(instance.LastTrap.ToString());
            }

            times.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
        }

        times.RemoveRange(0, times.Count / 2);
        times.Sort();
        return times[times.Count / 2];
    }
}
