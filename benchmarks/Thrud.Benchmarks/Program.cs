using System.Runtime.CompilerServices;
using BenchmarkDotNet.Running;
using Thrud.Benchmarks.Compiler;
using Thrud.Benchmarks.Vm;

// "--parse" measures the lexer and the parser in seconds.
if (args is ["--parse", ..])
{
    ParseQuickRun.Run();
    return;
}

// "--stages" measures each stage of the compiler.
if (args is ["--stages", ..])
{
    StageQuickRun.Run();
    return;
}

// "--compiled" compares the programs compiled from Thrud with their hand-written bytecode, and measures the compiler.
if (args is ["--compiled", ..])
{
    CompiledQuickRun.Run();
    return;
}

// "--quick [name]" runs the VM programs in seconds. BenchmarkDotNet does not work inside a NativeAOT program.
if (args is ["--quick", ..] || !RuntimeFeature.IsDynamicCodeSupported)
{
    QuickRun.Run(args.Length > 1 ? args[1] : null);
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
