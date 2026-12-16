using BenchmarkDotNet.Attributes;

namespace Thrud.Benchmarks.Vm;

/// <summary>The VM against C# compiled by the JIT and the official Lua interpreter.</summary>
[MemoryDiagnoser]
public class VmBenchmark
{
    [ParamsSource(nameof(Programs))]
    public Workload Program { get; set; } = null!;

    public static IEnumerable<Workload> Programs => Workloads.All;

    [GlobalSetup]
    public void Prepare() => Program.Prepare();

    [GlobalCleanup]
    public void Close() => Program.Close();

    [Benchmark(Baseline = true)]
    public long InCSharp() => Program.RunCSharp();

    [Benchmark]
    public long InLua() => Program.RunLua();

    [Benchmark]
    public long InThrud() => Program.RunThrud();
}
