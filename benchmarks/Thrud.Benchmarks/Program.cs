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

// "--stages" measures each stage of the compiler; "--stages values" does it on a file of structs and tuples, and
// "--stages match" on one of enums and patterns, "--stages classes" on one of classes and null safety, and
// "--stages inheritance" on one of inheritance and interfaces, "--stages properties" on one of properties, indexers
// and weak fields, "--stages valuerefs" on one of values that hold references, and "--stages nullables" on one of
// nullable value types, "--stages arrays" on one of arrays, "--stages strings" on one of strings, "--stages lists"
// on one of lists, "--stages maps" on one of maps and sets, "--stages spans" on one of spans and "--stages fixed"
// on one of fixed arrays, span literals and params, "--stages stackstructs" on one of stack structs, "--stages host"
// on one of calls to a host module, "--stages functions" on one of functions as values, "--stages lambdas" on
// one of lambdas and closures, "--stages events" on one of callers and events and "--stages exceptions" on one of
// exceptions and "--stages cleanup" on one of defer and using, and
// "--stages checked" on one of checked arithmetic and conversions, "--stages generics"
// on one of generic functions, "--stages generictypes" on one of generic types, "--stages contracts" on one of
// structs and enums that implement interfaces, "--stages variance" on one of interfaces with variance, and
// "--stages readonly" on one of read-only types, or "--stages readonly-off" on the same without the word, and
// "--stages readonlytypes" on one of types that are only read, and "--stages operators" on one of types with operators
// and conversions, or "--stages operators-off" on the same with functions instead, and
// "--stages equality" on one of comparisons, hashes and keys of any type, and
// "--stages text" on one of texts of any type and comparisons with an order, and
// "--stages extensions" on one of extensions, or "--stages extensions-off" on the same with the members in the types,
// "--stages any" on one of values of any type held in any and compared with others, "--stages generators" on one of
// co fn and yield, "--stages waits" on one of start and the functions that wait, and "--stages attributes" on one of
// attributes, or "--stages attributes-off" on the same without them, and "--stages reflection" on the same with functions that look
// for them, and "--stages freeze" on one of freeze, or "--stages freeze-off" on the same without it.
if (args is ["--stages", ..])
{
    StageQuickRun.Run(args.Length > 1 ? args[1] : null);
    return;
}

// "--freeze" measures freeze, in place and with a copy.
if (args is ["--freeze"])
{
    FreezeQuickRun.Run();
    return;
}

// "--warmup" measures the first runs of each compiled program, with and without IL.
if (args is ["--warmup", ..])
{
    CompiledQuickRun.WarmUp();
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
