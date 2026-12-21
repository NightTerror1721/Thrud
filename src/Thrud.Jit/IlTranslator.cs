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

    /// <remarks>Without a JIT there is nothing to gain, and the convention of calls assumes addresses of 64 bits.</remarks>
    public override bool IsAvailable => RuntimeFeature.IsDynamicCodeCompiled && Environment.Is64BitProcess;

    /// <summary>
    /// How many threads compile at the same time while a module is loaded, the caller's included. The JIT takes
    /// most of the time of the load, about a third of a millisecond per function.
    /// </summary>
    public int MaxThreads { get; init; } = Environment.ProcessorCount;

    internal override object Translate(Instance instance, LinkedModule[] modules)
    {
        // Every function has an entry before any code that may call it exists.
        var functions = new List<(LinkedModule Module, int Index)>();
        foreach (LinkedModule module in modules)
        {
            for (int i = 0; i < module.Module.Functions.Count; i++)
            {
                module.Context->Functions[i]->Entry = &CompiledCode.Interpret;
                functions.Add((module, i));
            }
        }

        var subtypes = new Subtypes(instance);

        // Each one only reads what the linker has made, and writes in its own function.
        var methods = new DynamicMethod?[functions.Count];
        Parallel.For(0, methods.Length, new ParallelOptions { MaxDegreeOfParallelism = MaxThreads }, i =>
        {
            (LinkedModule module, int index) = functions[i];
            RuntimeFunction* function = module.Context->Functions[index];
            if (Translate(instance, subtypes, module, module.Module.Functions[index], function) is { } method)
            {
                methods[i] = method;
                function->Entry = (delegate*<ExecState*, ulong*, Status>)DescriptorOf(method).GetFunctionPointer();
                function->Reach = CompiledCode.Reach;
            }
        });
        return methods;
    }

    private static DynamicMethod? Translate(
        Instance instance, Subtypes subtypes, LinkedModule module, FunctionDefinition definition, RuntimeFunction* function)
    {
        ReadOnlySpan<Instruction> code = module.Module.CodeOf(definition);
        if (function->IsCoroutine || function->FrameSize > MaxRegisters || code.Length > MaxInstructions || !CanTranslate(code))
        {
            return null;
        }

        // With the code of other functions inside, it may not fit any more. Then it takes less of it, or none.
        foreach (int maxAddedCode in (ReadOnlySpan<int>)[600, 150, 0])
        {
            DynamicMethod? method = Translate(
                instance, subtypes, $"{module.Module.Name}.{definition.Name}", function, code, maxAddedCode, out bool hasInlined);
            if (method is not null)
            {
                // Compiles it now, so that nothing waits for the JIT while the game runs. The delegate alone does not.
                method.CreateDelegate(typeof(EntryPoint));
                RuntimeHelpers.PrepareMethod(DescriptorOf(method));
                return method;
            }

            if (!hasInlined)
            {
                break;
            }
        }

        return null;
    }

    /// <returns>Null if it is too long.</returns>
    private static DynamicMethod? Translate(
        Instance instance, Subtypes subtypes, string name, RuntimeFunction* function, ReadOnlySpan<Instruction> code,
        int maxAddedCode, out bool hasInlined)
    {
        var method = new DynamicMethod(
            name, typeof(Status), [typeof(ExecState*), typeof(ulong*)],
            typeof(CompiledCode).Module, skipVisibility: true)
        {
            InitLocals = false,
        };
        ILGenerator il = method.GetILGenerator(Math.Min(code.Length * 32, MaxIlBytes));
        var translator = new FunctionTranslator(il, instance, subtypes, function, code, maxAddedCode);
        translator.Translate();
        hasInlined = translator.HasInlined;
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
