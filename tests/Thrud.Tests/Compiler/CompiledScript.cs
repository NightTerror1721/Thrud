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
    private readonly Twin? _twin;

    /// <param name="hashesAddresses">See <see cref="Twin"/>.</param>
    public CompiledScript(string source, InstanceOptions? options = null, bool hashesAddresses = false)
        : this(Compile(source), options, hashesAddresses)
    {
    }

    /// <summary>All the modules of a compilation; those called are of <c>test</c>.</summary>
    public CompiledScript(CompileResult result, InstanceOptions? options = null, bool hashesAddresses = false)
    {
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var runtime = new ThrudRuntime();
        options = (options ?? new InstanceOptions()) with { Translator = Backends.First };
        ThrudModule[] modules = [.. result.Modules.Select(m => ThrudModule.Load(m.File))];
        Instance = runtime.CreateInstance(options);
        Status status = Instance.Load(modules);
        Assert.True(status == Status.Ok, $"{status}: {Instance.LastTrap}");
        Failures = Twin.FailuresOf(Instance);
        _twin = Twin.Create(Instance, options, runtime, modules.Single(m => m.Name == "test"), Failures, hashesAddresses, modules);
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
        _twin?.Start();
        Status status = Instance.Invoke(handle, arguments, results);
        _twin?.Repeat(function, arguments, results, status);
        result = results[0];
        return status;
    }

    /// <summary>Runs a frame of a second, or of the time given.</summary>
    public void Frame(double seconds = 1, double realSeconds = 1)
    {
        _twin?.Start();
        Instance.RunFrame(seconds, realSeconds);
        _twin?.RepeatFrame(seconds, realSeconds);
    }

    /// <summary>How the coroutines that nobody waited for failed.</summary>
    public List<string> Failures { get; }

    public void Dispose()
    {
        _twin?.Dispose();
        Instance.Dispose();
    }
}
