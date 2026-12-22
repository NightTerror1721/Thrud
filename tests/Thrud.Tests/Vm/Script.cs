using Thrud.Compiler.Assembly;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Vm;

/// <summary>A module written in assembly, loaded in its own instance.</summary>
internal sealed class Script : IDisposable
{
    private readonly int _initialBlocks;
    private readonly Twin? _twin;

    public Script(string text, InstanceOptions? options = null, ThrudRuntime? runtime = null)
    {
        options = (options ?? new InstanceOptions()) with { Translator = Backends.First };
        runtime ??= new ThrudRuntime();
        ThrudModule module = Assembler.Assemble("module test\n" + text);
        Instance = runtime.CreateInstance(options);
        Assert.Equal(Status.Ok, Instance.Load(module));
        Failures = Twin.FailuresOf(Instance);
        _twin = Twin.Create(Instance, options, runtime, module, Failures);
        _initialBlocks = Instance.LiveBlocks;
    }

    public Instance Instance { get; }

    public static ulong F32(float value) => BitConverter.SingleToUInt32Bits(value);

    public static ulong F64(double value) => BitConverter.DoubleToUInt64Bits(value);

    /// <summary>Calls a function that must succeed and returns its first result, or 0.</summary>
    public ulong Call(string function, params ulong[] arguments)
    {
        Status status = TryCall(function, out ulong result, arguments);
        Assert.True(status == Status.Ok, $"{status}: {Instance.DescribeException(Instance.TakeException())} {Instance.LastTrap}");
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

    /// <summary>Checks that the call ends with an exception of a class, and releases it.</summary>
    public string Fails(string type, string function, params ulong[] arguments)
    {
        Assert.Equal(Status.Exception, TryCall(function, out _, arguments));
        ulong exception = Instance.TakeException();
        Assert.Equal(type, Instance.TypeNameOf(exception));
        string description = Instance.DescribeException(exception);
        Instance.Release(exception);
        return description;
    }

    /// <summary>Calls a function that returns a string.</summary>
    public string CallString(string function, params ulong[] arguments)
    {
        ulong reference = Call(function, arguments);
        string result = Instance.GetString(reference);
        Instance.Release(reference);
        return result;
    }

    /// <summary>Checks that nothing created since loading is still alive.</summary>
    public void AssertNoLeaks() => Assert.Equal(_initialBlocks, Instance.LiveBlocks);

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
