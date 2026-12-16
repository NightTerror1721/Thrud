using BenchmarkDotNet.Attributes;

namespace Thrud.Benchmarks.Dispatch;

/// <summary>
/// Does a switch with the VM's real number of opcodes cost more than one with 8?
/// Experiment only: the filler opcodes are synthetic, see <see cref="LargeSwitch"/>.
/// </summary>
[MemoryDiagnoser]
public unsafe class LargeSwitchBenchmark
{
    private const int Iterations = 100_000;
    private const int Body = 120;

    // Same body length; "Wide" uses 120 different opcodes, "Narrow" repeats 8 of them.
    private static readonly Instr[] Wide = Loop(i => LargeSwitch.FirstFiller + i);
    private static readonly Instr[] Narrow = Loop(i => LargeSwitch.FirstFiller + (i % 8));

    [GlobalSetup]
    public void Check()
    {
        if (LargeLoop() != SmallLoop())
        {
            throw new InvalidOperationException("The variants do not give the same result.");
        }
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = Iterations)]
    public long SmallLoop() => Run(DispatchPrograms.Fused, &DispatchPrograms.RunSwitch);

    [Benchmark(OperationsPerInvoke = Iterations)]
    public long LargeLoop() => Run(DispatchPrograms.Fused, &LargeSwitch.Run);

    [Benchmark(OperationsPerInvoke = Iterations * (Body + 2))]
    public long LargeNarrowBody() => Run(Narrow, &LargeSwitch.Run);

    [Benchmark(OperationsPerInvoke = Iterations * (Body + 2))]
    public long LargeWideBody() => Run(Wide, &LargeSwitch.Run);

    private static Instr[] Loop(Func<int, int> opcode)
    {
        var code = new Instr[Body + 3];
        ReadOnlySpan<short> targets = [1, 3, 4];
        for (int i = 0; i < Body; i++)
        {
            code[i] = new((Op)opcode(i), targets[i % 3], (short)(i % 5), (short)((i + 2) % 5));
        }

        code[Body] = new(Op.AddImm, 2, 2, 1);
        code[Body + 1] = new(Op.JumpIfLess, 2, 0, (short)-(Body + 1));
        code[Body + 2] = new(Op.Return, 1);
        return code;
    }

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
