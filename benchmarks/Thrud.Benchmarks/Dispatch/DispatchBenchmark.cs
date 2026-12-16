using BenchmarkDotNet.Attributes;

namespace Thrud.Benchmarks.Dispatch;

[MemoryDiagnoser]
public unsafe class DispatchBenchmark
{
    private const int Iterations = 100_000;

    private readonly Func<long, long> _il = DispatchPrograms.CompileToIl();

    [GlobalSetup]
    public void CheckResultsMatch()
    {
        long expected = CSharp();
        long[] results = [Il(), SwitchSimple(), SwitchFused(), PointersSimple(), PointersFused()];
        if (results.Any(r => r != expected))
        {
            throw new InvalidOperationException("The variants do not give the same result.");
        }
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = Iterations)]
    public long CSharp() => DispatchPrograms.RunNative(Iterations);

    [Benchmark(OperationsPerInvoke = Iterations)]
    public long Il() => _il(Iterations);

    [Benchmark(OperationsPerInvoke = Iterations)]
    public long SwitchSimple() => Run(DispatchPrograms.Simple, &DispatchPrograms.RunSwitch);

    [Benchmark(OperationsPerInvoke = Iterations)]
    public long SwitchFused() => Run(DispatchPrograms.Fused, &DispatchPrograms.RunSwitch);

    [Benchmark(OperationsPerInvoke = Iterations)]
    public long PointersSimple() => Run(DispatchPrograms.Simple, &DispatchPrograms.RunPointers);

    [Benchmark(OperationsPerInvoke = Iterations)]
    public long PointersFused() => Run(DispatchPrograms.Fused, &DispatchPrograms.RunPointers);

    private static long Run(Instr[] program, delegate*<Instr*, long*, long> interpreter)
    {
        long* registers = stackalloc long[5];
        new Span<long>(registers, 5).Clear();
        registers[0] = Iterations;
        fixed (Instr* code = program)
        {
            return interpreter(code, registers);
        }
    }
}
