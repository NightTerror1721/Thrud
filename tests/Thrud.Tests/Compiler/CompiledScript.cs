using Thrud.Compiler;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>A module compiled from Thrud, loaded in its own instance.</summary>
internal sealed class CompiledScript : IDisposable
{
    public CompiledScript(string source)
    {
        CompileResult result = Compile(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Instance = new ThrudRuntime().CreateInstance();
        Status status = Instance.Load(ThrudModule.Load(result.Modules[0].File));
        Assert.True(status == Status.Ok, $"{status}: {Instance.LastTrap}");
    }

    public Instance Instance { get; }

    public static CompileResult Compile(string source) =>
        Compilation.Create(SourceText.From("module test\n" + source, "test.thrud")).Emit();

    /// <summary>The listing of the module a source compiles to.</summary>
    public static string Disassemble(string source)
    {
        CompileResult result = Compile(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return Disassembler.Disassemble(ThrudModule.Load(result.Modules[0].File));
    }

    /// <summary>The codes of the diagnostics of a source, in order.</summary>
    public static string[] Codes(string source) => [.. Compile(source).Diagnostics.Select(d => d.Code)];

    public ulong Call(string function, params ulong[] arguments)
    {
        Status status = TryCall(function, out ulong result, arguments);
        Assert.True(status == Status.Ok, $"{status}: {Instance.LastTrap}");
        return result;
    }

    public Status TryCall(string function, out ulong result, params ulong[] arguments)
    {
        FunctionHandle handle = Instance.GetFunction("test", function);
        Assert.False(handle.IsNull, $"'{function}' does not exist.");
        var results = new ulong[Math.Max(handle.ResultCount, 1)];
        Status status = Instance.Invoke(handle, arguments, results);
        result = results[0];
        return status;
    }

    public void Dispose() => Instance.Dispose();
}
