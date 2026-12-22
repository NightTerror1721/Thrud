using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests;

/// <summary>
/// The same module as a test's, in another instance that uses the other backend. Every call of the test is repeated
/// here, and must end with the same results, error, trace, budget and memory.
/// </summary>
internal sealed unsafe class Twin : IDisposable
{
    private readonly Instance _first;
    private readonly Instance _second;
    private readonly ThrudModule _module;
    private int _firstBlocks;
    private int _secondBlocks;

    /// <summary>Whether the first instance still has an exception that the test did not take, which this call will release.</summary>
    private bool _hasException;

    /// <summary>What a test does without the script cannot be repeated, and from then on there is nothing to compare.</summary>
    private bool _isOver;

    /// <summary>
    /// Maps whose keys are objects place them by their address, which is different in each instance, and so is the
    /// number of steps of a search.
    /// </summary>
    private readonly bool _hashesAddresses;

    private readonly List<string> _firstFailures;
    private readonly List<string> _secondFailures;

    private Twin(Instance first, Instance second, ThrudModule module, bool hashesAddresses, List<string> failures)
    {
        _firstFailures = failures;
        _secondFailures = FailuresOf(second);
        _hashesAddresses = hashesAddresses;
        _first = first;
        _second = second;
        _module = module;
    }

    /// <returns>Null if the test needs something that only one instance can have.</returns>
    public static Twin? Create(Instance first, InstanceOptions options, ThrudRuntime runtime, ThrudModule module, List<string> failures, bool hashesAddresses = false, ThrudModule[]? all = null)
    {
        if (options.UserData is not null || options.IsDebuggable)
        {
            return null;
        }

        Instance second = runtime.CreateInstance(options with { Translator = Backends.Second });
        Assert.Equal(Status.Ok, second.Load(all ?? [module]));
        Assert.Equal(first.RemainingBudget, second.RemainingBudget);
        Assert.Equal(first.LiveBlocks, second.LiveBlocks);
        return new Twin(first, second, module, hashesAddresses, failures);
    }

    /// <summary>To call before a call to the first instance.</summary>
    public void Start()
    {
        _hasException = _first.State->Exception != null;
        _firstBlocks = _first.LiveBlocks;
        _secondBlocks = _second.LiveBlocks;
    }

    /// <summary>Repeats a call that the first instance has just made.</summary>
    public void Repeat(string function, ulong[] arguments, ulong[] results, Status status)
    {
        Signature signature = _module.Functions.Single(f => f.Name == function).Signature;
        for (int i = 0; i < arguments.Length; i++)
        {
            _isOver |= arguments[i] != 0 && !IsNumber(signature.Parameters[i]);
        }

        if (_isOver)
        {
            return;
        }

        var repeated = new ulong[results.Length];
        Status repeatedStatus = _second.Invoke(_second.GetFunction(_module.Name, function), arguments, repeated);
        Assert.True(status == repeatedStatus, $"{function}: {status} {_first.LastTrap}, but {repeatedStatus} {_second.LastTrap}");
        Assert.True(
            _hashesAddresses || _first.RemainingBudget == _second.RemainingBudget,
            $"{function}: a budget of {_first.RemainingBudget}, but {_second.RemainingBudget}");
        CompareFailures();
        if (!_hasException)
        {
            Assert.Equal(_first.LiveBlocks - _firstBlocks, _second.LiveBlocks - _secondBlocks);
        }

        if (status == Status.Ok)
        {
            for (int i = 0; i < signature.Results.Length; i++)
            {
                Compare(function, signature.Results[i], results[i], repeated[i]);
            }
        }
        else if (status == Status.Exception)
        {
            // The test has not taken its exception yet.
            ulong exception = _second.TakeException();
            Assert.Equal(_first.DescribeException((ulong)_first.State->Exception), _second.DescribeException(exception));
            _second.Release(exception);
        }
        else
        {
            Assert.Equal(_first.LastTrap, _second.LastTrap);
        }
    }

    /// <summary>Repeats a frame that the first instance has just run.</summary>
    public void RepeatFrame(double seconds, double realSeconds)
    {
        if (_isOver)
        {
            return;
        }

        _second.RunFrame(seconds, realSeconds);
        Assert.Equal(_first.LiveBlocks - _firstBlocks, _second.LiveBlocks - _secondBlocks);
        CompareFailures();
    }

    /// <summary>Notes how the coroutines that nobody waits for fail.</summary>
    public static List<string> FailuresOf(Instance instance)
    {
        var failures = new List<string>();
        instance.CoroutineFailed = (from, status, exception) =>
            failures.Add(status == Status.Exception ? from.DescribeException(exception) : from.LastTrap.ToString());
        return failures;
    }

    private void CompareFailures()
    {
        Assert.Equal(_firstFailures, _secondFailures);
    }

    public void Dispose() => _second.Dispose();

    private void Compare(string function, RegisterKind kind, ulong first, ulong second)
    {
        switch (kind)
        {
            case RegisterKind.Scalar:
                Assert.True(first == second, $"{function}: {first:X}, but {second:X}");
                break;
            case RegisterKind.Ref:
                Assert.Equal(first == 0, second == 0);
                if (first != 0)
                {
                    string type = _first.TypeNameOf(first);
                    Assert.Equal(type, _second.TypeNameOf(second));
                    if (type == "string")
                    {
                        Assert.Equal(_first.GetString(first), _second.GetString(second));
                    }

                    _second.Release(second);
                }

                break;
            default:
                // Addresses, which are different in each instance.
                break;
        }
    }

    private static bool IsNumber(RegisterKind kind) => kind is not (RegisterKind.Ref or RegisterKind.Weak);
}
