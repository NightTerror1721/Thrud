using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using OpCode = Thrud.Runtime.Bytecode.OpCode;

namespace Thrud.Jit;

/// <summary>Translates bytecode to IL, which the JIT compiles to machine code. docs/vm.md, "Translation to IL".</summary>
public sealed unsafe class IlTranslator : CodeTranslator
{
    /// <summary>
    /// Functions with more registers than this stay on the interpreter: their frames would take too much of the .NET
    /// stack, and the JIT stops keeping track of the locals of a method at about this number.
    /// </summary>
    private const int MaxRegisters = 1000;

    /// <summary>From 60,000 bytes of IL, the JIT compiles without optimizing.</summary>
    private const int MaxIlBytes = 60_000;

    /// <summary>Each instruction takes some IL, so there is no need to try with functions longer than this.</summary>
    private const int MaxInstructions = 15_000;

    /// <summary>
    /// How much code of other functions one can take, in the order to try. With all of it, it may not fit any more.
    /// </summary>
    private static readonly int[] s_addedCode = [600, 150, 0];

    private readonly BackgroundCompiler _background = new();

    /// <remarks>Without a JIT there is nothing to gain, and the convention of calls assumes addresses of 64 bits.</remarks>
    public override bool IsAvailable => RuntimeFeature.IsDynamicCodeCompiled && Environment.Is64BitProcess;

    /// <summary>
    /// How many threads compile at the same time when everything is compiled while a module is loaded
    /// (<see cref="CallsBeforeCompiling"/>), the caller's included. The JIT takes most of the
    /// time of the load, about a third of a millisecond per function.
    /// </summary>
    public int MaxThreads { get; init; } = Environment.ProcessorCount;

    /// <summary>
    /// How many calls a function needs before it is compiled, in another thread while the script goes on. A call that
    /// does a lot of work counts as several. With 0, everything is compiled when its module is loaded.
    /// </summary>
    public int CallsBeforeCompiling { get; init; } = 30;

    internal override void Translate(Instance instance, LinkedModule[] modules)
    {
        // Every function has an entry before any code that may call it exists.
        var functions = new List<nint>();
        foreach (LinkedModule module in modules)
        {
            for (int i = 0; i < module.Module.Functions.Count; i++)
            {
                RuntimeFunction* function = module.Context->Functions[i];
                function->Entry = &CompiledCode.Interpret;
                if (function->IsCoroutine)
                {
                    continue;
                }

                if (CallsBeforeCompiling > 0)
                {
                    function->CallsLeft = CallsBeforeCompiling;
                    function->Entry = &CompiledCode.InterpretAndCount;
                    function->Reach = CompiledCode.Reach;
                }
                else
                {
                    functions.Add((nint)function);
                }
            }
        }

        var subtypes = new Subtypes(instance);
        instance.TranslatorState = subtypes;

        // Each one only reads what the linker has made, and writes in its own function.
        var methods = new DynamicMethod?[functions.Count];
        Parallel.For(0, methods.Length, new ParallelOptions { MaxDegreeOfParallelism = MaxThreads }, i =>
        {
            var function = (RuntimeFunction*)functions[i];
            foreach (int maxAddedCode in s_addedCode)
            {
                if (Translate(instance, subtypes, function, maxAddedCode, out bool canRetry) is { } method)
                {
                    Compile(method);
                    methods[i] = method;
                    SetCode(function, method);
                    break;
                }

                if (!canRetry)
                {
                    break;
                }
            }
        });
        instance.KeepAlive(methods);
    }

    internal override void Request(Instance instance, RuntimeFunction* function) => _background.Add(instance, function);

    /// <summary>For the background thread. The instance can be running, loading modules or closed.</summary>
    internal static void CompileNow(Instance instance, RuntimeFunction* function)
    {
        foreach (int maxAddedCode in s_addedCode)
        {
            DynamicMethod? method;
            bool canRetry;
            lock (instance.CodeLock)
            {
                if (instance.IsDisposed)
                {
                    return;
                }

                method = Translate(instance, (Subtypes)instance.TranslatorState!, function, maxAddedCode, out canRetry);
            }

            if (method is not null)
            {
                // This is nearly all the time, and reads nothing from the instance.
                Compile(method);
                lock (instance.CodeLock)
                {
                    if (!instance.IsDisposed)
                    {
                        instance.KeepAlive(method);
                        SetCode(function, method);
                    }
                }

                return;
            }

            if (!canRetry)
            {
                return;
            }
        }
    }

    /// <summary>Compiles it now, so that nothing waits for the JIT while the game runs. The delegate alone does not.</summary>
    private static void Compile(DynamicMethod method)
    {
        method.CreateDelegate(typeof(EntryPoint));
        RuntimeHelpers.PrepareMethod(DescriptorOf(method));
    }

    /// <summary>The calls that begin from now on use the compiled code. The script can be running in another thread.</summary>
    private static void SetCode(RuntimeFunction* function, DynamicMethod method)
    {
        // In this order: whoever sees the new reach finds the new entry.
        Volatile.Write(ref *(nint*)&function->Entry, DescriptorOf(method).GetFunctionPointer());
        Volatile.Write(ref function->Reach, CompiledCode.Reach);
    }

    /// <param name="canRetry">If it is too long, whether it would be shorter with less code of other functions.</param>
    /// <returns>Null if it stays on the interpreter.</returns>
    private static DynamicMethod? Translate(
        Instance instance, Subtypes subtypes, RuntimeFunction* function, int maxAddedCode, out bool canRetry)
    {
        canRetry = false;
        ReadOnlySpan<Instruction> code = instance.OriginalCode(function->Id);
        if (function->FrameSize > MaxRegisters || code.Length > MaxInstructions || !CanTranslate(code))
        {
            return null;
        }

        var method = new DynamicMethod(
            instance.NameOf(function->Id), typeof(Status), [typeof(ExecState*), typeof(ulong*)],
            typeof(CompiledCode).Module, skipVisibility: true)
        {
            InitLocals = false,
        };
        ILGenerator il = method.GetILGenerator(Math.Min(code.Length * 32, MaxIlBytes));
        var translator = new FunctionTranslator(il, instance, subtypes, function, code, maxAddedCode);
        translator.Translate();
        canRetry = translator.HasInlined;
        return il.ILOffset > MaxIlBytes ? null : method;
    }

    /// <summary>
    /// The instructions that change of coroutine cannot run in the .NET stack: <see cref="OpCode.Yield"/> is only in
    /// coroutines, and what resumes one stays on the interpreter too.
    /// </summary>
    private static bool CanTranslate(ReadOnlySpan<Instruction> code)
    {
        for (int i = 0; i < code.Length; i += OpCodeInfo.Get(code[i].Op).Length)
        {
            if (code[i].Op is OpCode.CoResume or OpCode.Yield or OpCode.Break)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The public API only gives a delegate, and calling one costs more than the call itself.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetMethodDescriptor")]
    private static extern RuntimeMethodHandle DescriptorOf(DynamicMethod method);

    private delegate Status EntryPoint(ExecState* s, ulong* frame);
}
