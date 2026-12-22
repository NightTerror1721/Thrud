using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>A script function, ready to be called from the host.</summary>
public readonly unsafe struct FunctionHandle
{
    internal readonly Instance? Owner;
    internal readonly RuntimeFunction* Function;
    internal readonly ulong Environment;

    internal FunctionHandle(Instance owner, RuntimeFunction* function, ulong environment = 0)
    {
        Owner = owner;
        Function = function;
        Environment = environment;
    }

    public bool IsNull => Function is null;

    public int ParameterCount => Function->ParameterCount;

    public int ResultCount => Function->ResultCount;
}

/// <summary>What a debugger can see when a script stops at a breakpoint.</summary>
public readonly record struct BreakpointHit(string Module, string Function, int Instruction, int Line);

/// <summary>
/// A sandbox: the memory, the limits and the globals of one or more modules. It belongs to one thread; only
/// <see cref="ReleaseDeferred"/> can be called from another.
/// </summary>
/// <remarks>
/// References travel as <see cref="ulong"/>. Those that the host receives as results, or creates, carry a
/// count that it must give back with <see cref="Release"/>. Arguments stay the caller's.
/// </remarks>
public sealed unsafe partial class Instance : IDisposable
{
    /// <summary>Most calls host → script → host → script… Each one uses the .NET stack.</summary>
    private const int MaxHostDepth = 100;

    private readonly Dictionary<string, LinkedModule> _modules = [];
    private readonly List<(LinkedModule? Module, FunctionDefinition Function)> _functions = [];
    private readonly ConcurrentQueue<ulong> _releases = new();

    /// <summary>Whether <see cref="_releases"/> may have something. Each call looks at it, and the queue costs more.</summary>
    private volatile bool _hasReleases;

    /// <summary>Keeps alive the code that functions point to.</summary>
    private readonly List<object> _compiledCode = [];

    /// <summary>
    /// For the thread that compiles functions while the script runs: it takes it to read what the modules have, and
    /// the instance to change that or to free it.
    /// </summary>
    internal Lock CodeLock { get; } = new();

    /// <summary>What the translator needs to remember from one function to another.</summary>
    internal object? TranslatorState { get; set; }

    internal bool IsDisposed => _state is null;
    private ExecState* _state;
    private string _hostErrorType = "";
    private string _hostErrorMessage = "";

    internal Instance(ThrudRuntime runtime, InstanceOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.HeapBytes, 64 * 1024);

        // Keeps reference counts from ever overflowing 32 bits: each count needs 8 bytes of memory.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.HeapBytes, 16L * 1024 * 1024 * 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.StackBytes, 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.CallDepth, 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.InstructionBudget);
        Runtime = runtime;
        Options = options;

        _state = (ExecState*)NativeMemory.AlignedAlloc((nuint)sizeof(ExecState), 64);
        NativeMemory.Clear(_state, (nuint)sizeof(ExecState));
        ExecState* s = _state;
        s->Heap.Limit = options.HeapBytes;
        s->MaxCallDepth = options.CallDepth;
        s->Budget = options.InstructionBudget;
        s->Host.State = s;

        // Weak, so that an instance that nobody disposes can still be collected.
        s->Host.Handle = GCHandle.Alloc(this, GCHandleType.Weak);
        CreateMainStacks();
        s->Intrinsics = (delegate*<ExecState*, ulong*, Status>*)Blocks.AllocatePointers<byte>(Intrinsics.Count);
        Intrinsics.CopyTable(s->Intrinsics);
        CreateStandardTypes();
        _resumeStubs = CreateResumeStubs();
        _continueStub = CreateContinueStub();
        _state->Scheduler.NextFrame = WaitQueue.EvenFrame;
    }

    ~Instance() => Free();

    public ThrudRuntime Runtime { get; }

    public InstanceOptions Options { get; }

    /// <summary>The object given in <see cref="InstanceOptions.UserData"/>.</summary>
    public object? UserData => Options.UserData;

    /// <summary>Details of the last error that scripts cannot catch.</summary>
    public TrapInfo LastTrap { get; private set; }

    /// <summary>Bytes taken from <see cref="InstanceOptions.HeapBytes"/>.</summary>
    public long HeapUsed => State->Heap.Used;

    /// <summary>Heap blocks in use. It walks the whole heap: only for tests and diagnostics.</summary>
    public int LiveBlocks => Heap.CountBlocks(&State->Heap);

    /// <summary>What is left of the instruction budget of the call in progress, or of the last one.</summary>
    public long RemainingBudget => State->Budget;

    /// <summary>Called when a script reaches a breakpoint, with the script stopped until it returns.</summary>
    public Action<Instance, BreakpointHit>? BreakpointReached { get; set; }

    /// <summary>
    /// Receives the lines that scripts write with <c>print</c>. Null, the default, drops them: scripts reach no
    /// console or file unless the host gives them one.
    /// </summary>
    public Action<Instance, string>? Output { get; set; }

    internal void Print(ReadOnlySpan<byte> utf8) => Output?.Invoke(this, Encoding.UTF8.GetString(utf8));

    internal NativeBlocks Blocks { get; } = new();

    internal ExecState* State
    {
        get
        {
            ObjectDisposedException.ThrowIf(_state is null, this);
            return _state;
        }
    }

    /// <summary>
    /// Links modules and runs their initializers, in the order given. Modules that import each other must be
    /// loaded together; the others, after the ones they import.
    /// </summary>
    /// <returns>Ok, or the status with which an initializer failed.</returns>
    /// <exception cref="ModuleLoadException">Something the modules import is missing or does not match.</exception>
    public Status Load(params ReadOnlySpan<ThrudModule> modules)
    {
        LinkedModule[] linked;
        lock (CodeLock)
        {
            linked = new Linker(this).Link(modules);
            if (Options.Translator is { } translator && !Options.IsDebuggable && translator.IsAvailable)
            {
                translator.Translate(this, linked);
            }
        }

        foreach (LinkedModule module in linked)
        {
            if (module.Module.Initializer >= 0)
            {
                Status status = Invoke(new FunctionHandle(this, module.Context->Functions[module.Module.Initializer]), [], []);
                if (status != Status.Ok)
                {
                    return status;
                }
            }
        }

        return Status.Ok;
    }

    /// <summary>Finds a public function.</summary>
    /// <param name="signature">If given, the signature it must have.</param>
    /// <returns>The function, or a null handle if it does not exist.</returns>
    public FunctionHandle GetFunction(string module, string name, string? signature = null)
    {
        if (_modules.GetValueOrDefault(module) is not { } linked
            || linked.FindFunction(name) is not (>= 0 and int index)
            || (signature is not null && !linked.Module.Functions[index].Signature.Equals(Signature.Parse(signature))))
        {
            return default;
        }

        return new FunctionHandle(this, linked.Context->Functions[index]);
    }

    /// <summary>Makes a function value that came from a script callable. The host must keep its environment alive.</summary>
    /// <returns>The function, or a null handle for a null value or one of the game's own functions.</returns>
    public FunctionHandle GetFunctionValue(ulong function, ulong environment)
    {
        var pointer = (RuntimeFunction*)function;
        return pointer is null || pointer->Host is not null ? default : new FunctionHandle(this, pointer, environment);
    }

    /// <summary>The bytes of a public global, which stay in place while the instance exists.</summary>
    public Span<byte> GetGlobal(string module, string name)
    {
        if (_modules.GetValueOrDefault(module) is { } linked && linked.FindGlobal(name) is { } global)
        {
            return new Span<byte>(linked.Context->Globals + global.Offset, linked.SizeOf(global));
        }

        throw new ArgumentException($"'{module}.{name}' is not a public global.", nameof(name));
    }

    /// <summary>
    /// Calls a script function. Does not allocate managed memory. It can be called from a host function that
    /// a script is calling, and then it shares what is left of the budget.
    /// </summary>
    /// <returns>
    /// Ok with the results; <see cref="Status.Exception"/>, with the exception in <see cref="TakeException"/>;
    /// or an error that scripts cannot catch, with its details in <see cref="LastTrap"/>.
    /// </returns>
    public Status Invoke(FunctionHandle function, ReadOnlySpan<ulong> arguments, Span<ulong> results)
    {
        ExecState* s = State;
        RuntimeFunction* f = function.Function;
        if (function.Owner != this || f is null || arguments.Length != f->ParameterCount || results.Length < f->ResultCount)
        {
            ThrowInvalidCall(function);
        }

        return Run(s, f, function.Environment, arguments, results[..f->ResultCount]);
    }

    /// <summary>Resumes a suspended coroutine, as a script does.</summary>
    /// <param name="values">Values for the <c>yield</c> that suspended it; at most 16.</param>
    /// <param name="results">Receives what it yields or returns, up to its length; at most 32.</param>
    /// <param name="isFinished">Whether the coroutine has ended, with or without an error.</param>
    public Status Resume(ulong coroutine, ReadOnlySpan<ulong> values, Span<ulong> results, out bool isFinished)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(values.Length, MaxResumeValues);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(results.Length, MaxResumeResults);
        Span<ulong> arguments = stackalloc ulong[MaxResumeValues + 1];
        arguments.Clear();
        arguments[0] = coroutine;
        values.CopyTo(arguments[1..]);
        Span<ulong> window = stackalloc ulong[MaxResumeResults + 1];
        Status status = Run(State, &_resumeStubs[values.Length], 0, arguments, window);
        isFinished = status != Status.Ok || window[0] != 0;
        if (status == Status.Ok)
        {
            window.Slice(1, results.Length).CopyTo(results);
        }

        return status;
    }

    /// <summary>Takes the exception that ended the last call. The caller gets its count.</summary>
    /// <returns>The exception object, or 0.</returns>
    public ulong TakeException() => (ulong)Unwinder.TakeException(State);

    /// <summary>Describes an exception object for a log: type, message, host type and stack trace.</summary>
    public string DescribeException(ulong exception)
    {
        ExecState* s = State;
        if (!TypeSystem.IsInstance(s, exception, s->Types[(int)StandardType.Exception]))
        {
            return exception == 0 ? "none" : TypeNameOf(exception);
        }

        var text = new StringBuilder(TypeNameOf(exception));
        var data = (ExceptionData*)((ObjectHeader*)exception + 1);
        if (TypeSystem.IsInstance(s, exception, s->Types[(int)StandardType.HostException])
            && data->HostType != 0 && ((ObjectHeader*)data->HostType)->Length > 0)
        {
            text.Append(" (").Append(GetString(data->HostType)).Append(')');
        }

        if (data->Message != 0)
        {
            text.Append(": ").Append(GetString(data->Message));
        }

        // A script can put any object in the field.
        if (data->Trace != 0 && ((ObjectHeader*)data->Trace)->Type == (int)StandardType.TraceArray)
        {
            AppendTrace(text, (ObjectHeader*)data->Trace);
        }

        return text.ToString();
    }

    /// <summary>
    /// A function with its module. The copy of a generic of another one says which in its name, <c>other::first&lt;int&gt;</c>,
    /// and is of that one: its lines are those of that file.
    /// </summary>
    private static string NameOf(string module, string function)
    {
        // Those in the type arguments come after it.
        int home = function.IndexOf("::", StringComparison.Ordinal), arguments = function.IndexOf('<', StringComparison.Ordinal);
        return home < 0 || (arguments >= 0 && arguments < home) ? $"{module}.{function}" : $"{function[..home]}.{function[(home + 2)..]}";
    }

    /// <summary>Name of an object's class.</summary>
    public string TypeNameOf(ulong reference) => _typeNames[State->Types[((ObjectHeader*)reference)->Type]->Id];

    /// <summary>The name of a type without its module, in UTF-8, made once: <c>toString()</c> of an object gives it.</summary>
    internal byte[] Utf8NameOf(int type)
    {
        int id = State->Types[type]->Id;
        if (id >= _utf8Names.Length)
        {
            Array.Resize(ref _utf8Names, _typeNames.Count);
        }

        return _utf8Names[id] ??= System.Text.Encoding.UTF8.GetBytes(_simpleNames[id]);
    }

    private byte[][] _utf8Names = [];

    /// <summary>Creates a script string, with one count for the caller.</summary>
    /// <returns>The string, or 0 if the instance has no memory left.</returns>
    public ulong CreateString(ReadOnlySpan<char> text)
    {
        // Lone surrogates become U+FFFD, so the result is always valid.
        int length = Encoding.UTF8.GetByteCount(text);
        ObjectHeader* o = Strings.CreateUninitialized(State, length, length == text.Length);
        if (o != null)
        {
            Encoding.UTF8.GetBytes(text, new Span<byte>(o + 1, length));
        }

        return (ulong)o;
    }

    /// <summary>Copies a script string.</summary>
    public string GetString(ulong reference) => Encoding.UTF8.GetString(GetUtf8(reference));

    /// <summary>The bytes of a script string, valid while the string is.</summary>
    public ReadOnlySpan<byte> GetUtf8(ulong reference) => Strings.Bytes(reference);

    public void Retain(ulong reference) => Heap.Retain(reference);

    public void Release(ulong reference) => Heap.Release(State, reference);

    /// <summary>
    /// Queues a release from any thread, such as that of the .NET finalizers. It happens the next time that
    /// the host calls the instance.
    /// </summary>
    public void ReleaseDeferred(ulong reference)
    {
        _releases.Enqueue(reference);
        _hasReleases = true;
    }

    /// <summary>Puts a breakpoint at an instruction of a function, or removes it.</summary>
    /// <exception cref="InvalidOperationException">The instance is not debuggable.</exception>
    public void SetBreakpoint(FunctionHandle function, int instruction, bool isEnabled = true)
    {
        if (!Options.IsDebuggable)
        {
            throw new InvalidOperationException($"Create the instance with {nameof(InstanceOptions.IsDebuggable)}.");
        }

        if (function.Owner != this)
        {
            throw new ArgumentException("The function is null or belongs to another instance.", nameof(function));
        }

        ReadOnlySpan<Instruction> original = OriginalCode(function.Function->Id);
        int position = 0;
        while (position < instruction && position < original.Length)
        {
            position += OpCodeInfo.Get(original[position].Op).Length;
        }

        if (position != instruction || position >= original.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(instruction), instruction, "No instruction starts there.");
        }

        Instruction ins = original[instruction];
        function.Function->Code[instruction] = isEnabled ? new Instruction(OpCode.Break, ins.A, ins.Bx) : ins;
    }

    public void Dispose()
    {
        if (_state is not null && _state->HostDepth > 0)
        {
            throw new InvalidOperationException("The instance is running.");
        }

        lock (CodeLock)
        {
            Free();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>Records an error for <see cref="DescribeHostError"/> to put in the script's exception.</summary>
    internal Status SetHostError(string type, string message)
    {
        _hostErrorType = type;
        _hostErrorMessage = message;
        return Status.HostError;
    }

    internal void DescribeHostError(ExceptionData* exception)
    {
        exception->Message = CreateString(_hostErrorMessage.Length > 0 ? _hostErrorMessage : "The game reported an error.");
        exception->HostType = CreateString(_hostErrorType);
        _hostErrorMessage = _hostErrorType = "";
    }

    internal void RecordTrap(Status status)
    {
        ExecState* s = _state;
        RuntimeFunction* f = s->CallTop->Function;
        BreakpointHit place = Locate(f->Id, (int)(s->Ip - f->Code));
        string message = status == Status.Panic && s->PanicMessage >= 0
            ? GetString((ulong)f->Module->Literals[s->PanicMessage])
            : "";
        LastTrap = new TrapInfo(status, NameOf(place.Module, place.Function), place.Instruction, place.Line, message);
    }

    /// <summary>Tells the debugger and returns the opcode that the breakpoint replaced.</summary>
    internal OpCode HandleBreakpoint()
    {
        RuntimeFunction* f = _state->CallTop->Function;
        int position = (int)(_state->Ip - f->Code);
        BreakpointReached?.Invoke(this, Locate(f->Id, position));
        return OriginalCode(f->Id)[position].Op;
    }

    internal LinkedModule? FindModule(string name) => _modules.GetValueOrDefault(name);

    internal void AddModule(LinkedModule module)
    {
        module.Module.AddUser();
        _modules.Add(module.Module.Name, module);
    }

    /// <summary>Gives a function its number for traces.</summary>
    internal int AddFunction(LinkedModule? module, FunctionDefinition function)
    {
        _functions.Add((module, function));
        return _functions.Count - 1;
    }

    private Status Run(
        ExecState* s, RuntimeFunction* f, ulong environment, ReadOnlySpan<ulong> arguments, Span<ulong> results)
    {
        // The script that is calling the host, if any, continues from here afterwards.
        Instruction* ip = s->Ip;
        ulong* callerBase = s->Base;
        ulong hostEnvironment = s->Host.CurrentEnvironment;
        if (s->HostDepth == 0)
        {
            s->Budget = Options.InstructionBudget;
            if (_hasReleases)
            {
                ReleaseQueued(s);
            }
        }

        if (s->Exception != null)
        {
            Unwinder.SetException(s, null);
        }

        Status status = Push(s, f, environment, arguments);
        if (status == Status.Ok)
        {
            ulong* frame = s->Base;
            nuint nativeLimit = s->NativeLimit;
            bool isOwnChunk = false;
            if (Options.Translator is not null)
            {
                s->NativeLimit = CompiledCode.KnownLimit();
                isOwnChunk = CompiledCode.TakeChunk(s->CallTop);
            }

            s->HostDepth++;
            try
            {
                status = f->Entry != null ? f->Entry(s, frame) : CompiledCode.Interpret(s, frame);
            }
            finally
            {
                // Scripts do not throw, except for a bug in the VM or in a debugger. Then this lets Dispose work.
                s->HostDepth--;
                s->NativeLimit = nativeLimit;
            }

            if (status == Status.Ok)
            {
                for (int i = 0; i < results.Length; i++)
                {
                    results[i] = frame[i];
                }
            }

            if (isOwnChunk)
            {
                Frames.PopChunk(s);
            }

            if (s->Scheduler.HasWork && s->HostDepth == 0)
            {
                RunCoroutines(s, WaitQueue.None);
            }
        }
        else
        {
            LastTrap = new TrapInfo(status, "", 0, 0, "");
        }

        s->Host.CurrentEnvironment = hostEnvironment;
        s->Ip = ip;
        s->Base = callerBase;
        GC.KeepAlive(this);
        return status;
    }

    /// <summary>
    /// Runs what a coroutine that is being cancelled has pending, from the instruction at <c>s-&gt;Ip</c>, as a call of
    /// the host from there: the caller can be compiled code.
    /// </summary>
    internal Status RunCleanup(ObjectHeader* coroutine)
    {
        ExecState* s = State;
        Instruction* ip = s->Ip;
        ulong* callerBase = s->Base;
        Span<ulong> arguments = stackalloc ulong[MaxResumeValues + 1];
        arguments.Clear();
        Status status = Push(s, _resumeStubs, 0, arguments);
        if (status == Status.Ok)
        {
            s->HostDepth++;
            try
            {
                s->Ip = _resumeStubs->Code;
                status = Coroutines.Interrupt(s, coroutine);
                if (status == Status.Ok)
                {
                    status = Interpreter.Run(s);
                }
            }
            finally
            {
                s->HostDepth--;
            }
        }

        s->Ip = ip;
        s->Base = callerBase;
        return status;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Status Push(ExecState* s, RuntimeFunction* f, ulong environment, ReadOnlySpan<ulong> arguments)
    {
        CallRecord* record = s->CallTop;
        RuntimeFunction* caller = record->Function;
        ulong* window = caller == null ? StackChunk.Registers(s->Context->Chunk) : s->Base + caller->FrameSize;
        record++;
        if (s->HostDepth >= MaxHostDepth || window + f->FrameSize > s->StackEnd || record >= s->CallEnd)
        {
            return PushSlow(s, f, window, environment, arguments);
        }

        for (int i = 0; i < arguments.Length; i++)
        {
            window[i] = arguments[i];
        }

        record->ReturnIp = ReturnTag.Host;
        record->Function = f;
        record->CallerBase = null;
        record->Environment = environment;
        s->CallTop = record;
        s->Base = window;
        return Status.Ok;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Status PushSlow(
        ExecState* s, RuntimeFunction* f, ulong* window, ulong environment, ReadOnlySpan<ulong> arguments)
    {
        if (s->HostDepth >= MaxHostDepth)
        {
            return Status.StackOverflow;
        }

        fixed (ulong* source = arguments)
        {
            return Frames.PushSlow(s, f, window, source, ReturnTag.Host, null, environment);
        }
    }

    private void ReleaseQueued(ExecState* s)
    {
        // Before looking, and with a barrier, so that what another thread adds meanwhile is not forgotten.
        Interlocked.Exchange(ref _hasReleases, false);
        while (_releases.TryDequeue(out ulong reference))
        {
            Heap.Release(s, reference);
        }
    }

    [DoesNotReturn]
    private void ThrowInvalidCall(FunctionHandle function)
    {
        if (function.IsNull)
        {
            throw new ArgumentException("The function is null.", nameof(function));
        }

        throw new ArgumentException(function.Owner != this
            ? "The function belongs to another instance."
            : $"The function takes {function.ParameterCount} registers and returns {function.ResultCount}.", nameof(function));
    }

    private void AppendTrace(StringBuilder text, ObjectHeader* trace)
    {
        int* frames = (int*)(trace + 1);
        for (int i = 0; i + 1 < trace->Length; i += 2)
        {
            // A script can write in the array, so its contents are not trusted.
            if ((uint)frames[i] < (uint)_functions.Count)
            {
                BreakpointHit place = Locate(frames[i], frames[i + 1]);
                text.Append("\n  at ").Append(NameOf(place.Module, place.Function));
                _ = place.Line > 0
                    ? text.Append(", line ").Append(place.Line)
                    : text.Append(", instruction ").Append(place.Instruction);
            }
        }
    }

    private BreakpointHit Locate(int function, int instruction)
    {
        (LinkedModule? module, FunctionDefinition definition) = _functions[function];
        int line = 0;
        foreach (LineEntry entry in definition.Lines)
        {
            if (entry.Instruction > instruction)
            {
                break;
            }

            line = entry.Line;
        }

        return new BreakpointHit(module?.Module.Name ?? "host", definition.Name, instruction, line);
    }

    /// <summary>Keeps something alive while the instance is.</summary>
    internal void KeepAlive(object compiledCode) => _compiledCode.Add(compiledCode);

    /// <summary>The full name of a script function.</summary>
    internal string NameOf(int function)
    {
        // What the compiler adds after # to a name only tells it from others.
        string name = _functions[function].Function.Name;
        int mark = name.IndexOf('#', StringComparison.Ordinal);
        return $"{_functions[function].Module!.Module.Name}.{(mark < 0 ? name : name[..mark])}";
    }

    /// <summary>The code of a script function, without breakpoints.</summary>
    internal ReadOnlySpan<Instruction> OriginalCode(int function)
    {
        (LinkedModule? module, FunctionDefinition definition) = _functions[function];
        return module!.Module.CodeOf(definition);
    }

    private void Free()
    {
        if (_state is null)
        {
            return;
        }

        foreach (LinkedModule module in _modules.Values)
        {
            module.Module.RemoveUser();
        }

        Heap.FreeAll(&_state->Heap);
        Blocks.Free();
        _state->Host.Handle.Free();
        NativeMemory.AlignedFree(_state);
        _state = null;
    }
}
