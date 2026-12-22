using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>
/// The functions that a game offers to its scripts, grouped in modules. One per game: register everything,
/// then create instances. Creating the first one closes the registry.
/// </summary>
public sealed unsafe class ThrudRuntime
{
    private readonly Dictionary<(string Module, string Name), HostFunction> _functions = [];
    private bool _isFrozen;

    /// <summary>Offers a function.</summary>
    /// <param name="signature">Registers that it receives and returns, such as <c>(handle, i32) -> (bool)</c>.</param>
    /// <param name="function">
    /// Gets the arguments in the window and leaves the results there. Reference arguments are borrowed;
    /// reference results must carry a count. An exception that escapes it reaches the script as a
    /// <c>HostException</c>.
    /// </param>
    public void Register(string module, string name, string signature, delegate*<HostContext*, ulong*, Status> function)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(function);
        if (_isFrozen)
        {
            throw new InvalidOperationException("Functions must be registered before creating the first instance.");
        }

        if (!_functions.TryAdd((module, name), new HostFunction(Signature.Parse(signature), function)))
        {
            throw new ArgumentException($"'{module}.{name}' is already registered.", nameof(name));
        }
    }

    public Instance CreateInstance(InstanceOptions? options = null)
    {
        _isFrozen = true;
        InterpreterPlacement.Prepare();
        return new Instance(this, options ?? new InstanceOptions());
    }

    internal HostFunction? Find(string module, string name) => _functions.GetValueOrDefault((module, name));
}

internal sealed unsafe class HostFunction(Signature signature, delegate*<HostContext*, ulong*, Status> pointer)
{
    public Signature Signature { get; } = signature;

    public delegate*<HostContext*, ulong*, Status> Pointer { get; } = pointer;
}

/// <summary>Limits and permissions of an instance.</summary>
public sealed record InstanceOptions
{
    /// <summary>Most memory for the script's objects, globals and coroutines.</summary>
    public long HeapBytes { get; init; } = 64 * 1024 * 1024;

    /// <summary>Size of the main value stack.</summary>
    public int StackBytes { get; init; } = 1024 * 1024;

    /// <summary>Most nested calls, in the main stack and in each coroutine.</summary>
    public int CallDepth { get; init; } = 10_000;

    /// <summary>Instructions for each call from the host, approximately. See docs/vm.md, "Limits".</summary>
    public long InstructionBudget { get; init; } = long.MaxValue;

    /// <summary>Game modules that scripts can import, or null for all of them.</summary>
    public IReadOnlySet<string>? AllowedHostModules { get; init; }

    /// <summary>Whether to check the code of each module with <see cref="Verifier"/> when loading it.</summary>
    public bool Verify { get; init; } = true;

    /// <summary>Gives the instance its own copy of the code, so that breakpoints can be set.</summary>
    public bool IsDebuggable { get; init; }

    /// <summary>
    /// Compiles the functions of the modules, where the platform can. Null, the default, leaves everything to the
    /// interpreter. The results are the same. A debuggable instance ignores it.
    /// </summary>
    public CodeTranslator? Translator { get; init; }

    /// <summary>Anything that host functions need to find, through <see cref="HostContext.UserData"/>.</summary>
    public object? UserData { get; init; }
}

/// <summary>A module cannot be linked into an instance.</summary>
public sealed class ModuleLoadException(string message) : Exception(message);
