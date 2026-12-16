using System.Runtime.CompilerServices;
using BenchmarkDotNet.Running;
using Thrud.Benchmarks.Vm;

// "--quick [name]" runs the VM programs in seconds. BenchmarkDotNet does not work inside a NativeAOT program.
if (args is ["--quick", ..] || !RuntimeFeature.IsDynamicCodeSupported)
{
    QuickRun.Run(args.Length > 1 ? args[1] : null);
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
