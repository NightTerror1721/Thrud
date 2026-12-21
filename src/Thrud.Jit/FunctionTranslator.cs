using System.Reflection;
using System.Reflection.Emit;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using OpCode = Thrud.Runtime.Bytecode.OpCode;
using Label = System.Reflection.Emit.Label;

namespace Thrud.Jit;

/// <summary>
/// Translates one function, an instruction at a time. This part has the structure of the method; the instructions
/// are in FunctionTranslator.Instructions.cs, and the access to registers in FunctionTranslator.Registers.cs.
/// </summary>
/// <remarks>
/// The method takes the state of the instance and the frame, whose arguments the caller has already written, and
/// returns a status. It leaves the results at the start of the frame and takes its own record off the call stack.
/// </remarks>
internal sealed unsafe partial class FunctionTranslator
{
    private const int CallRecordBytes = 32;

    /// <summary>From this number of owned registers, the runtime's loop releases them.</summary>
    private const int MaxInlineReleases = 6;

    private readonly ILGenerator _il;
    private readonly ExecState* _state;
    private readonly LinkedModule _module;
    private readonly RuntimeFunction* _function;
    private readonly Instruction[] _code;

    /// <summary>For the instructions that call a known function, the registers through which it passes values.</summary>
    private readonly int[] _windows;
    private readonly RegisterMap _registers;
    private readonly Dictionary<int, Label> _labels = [];

    /// <summary>The code of the failures, which goes after everything else.</summary>
    private readonly List<(Label Label, Status Status, int Position)> _failures = [];
    private readonly List<(Label Label, int Position, bool HasBegun)> _failedCalls = [];
    private readonly LocalBuilder _budget;
    private readonly LocalBuilder _status;
    private readonly Label _leave;
    private int _position;

    public FunctionTranslator(
        ILGenerator il, ExecState* state, LinkedModule module, RuntimeFunction* function, ReadOnlySpan<Instruction> code)
    {
        _il = il;
        _state = state;
        _module = module;
        _function = function;
        _code = code.ToArray();
        _windows = new int[code.Length];
        FindWindows();
        _registers = new RegisterMap(function, code, _windows);
        _locals = new LocalBuilder?[function->FrameSize * KindCount];
        _budget = il.DeclareLocal(typeof(long));
        _status = il.DeclareLocal(typeof(Status));
        _leave = il.DefineLabel();
    }

    private ModuleContext* Context => _function->Module;

    public void Translate()
    {
        FindLabels();
        EmitPrologue();
        for (_position = 0; _position < _code.Length; _position += OpCodeInfo.Get(_code[_position].Op).Length)
        {
            if (_labels.TryGetValue(_position, out Label label))
            {
                _il.MarkLabel(label);
            }

            EmitInstruction(_code[_position]);
        }

        EmitEpilogue();
        EmitFailures();
    }

    private void FindWindows()
    {
        for (int i = 0; i < _code.Length; i += OpCodeInfo.Get(_code[i].Op).Length)
        {
            Instruction ins = _code[i];
            _windows[i] = ins.Op switch
            {
                OpCode.Call => WindowOf(Context->Functions[ins.Bx]),
                OpCode.CallHost => WindowOf(Context->HostFunctions[ins.Bx]),
                OpCode.CallIntrinsic => WindowOf(Intrinsics.SignatureOf(ins.Bx)),
                _ => 0,
            };
        }
    }

    private static int WindowOf(RuntimeFunction* f) => Math.Max(f->ParameterCount, f->ResultCount);

    private static int WindowOf(Signature signature) => Math.Max(signature.Parameters.Length, signature.Results.Length);

    private void FindLabels()
    {
        for (int i = 0; i < _code.Length; i += OpCodeInfo.Get(_code[i].Op).Length)
        {
            Instruction ins = _code[i];
            OpCodeInfo info = OpCodeInfo.Get(ins.Op);
            if (ins.Op == OpCode.Switch)
            {
                foreach (int offset in TableOf(ins))
                {
                    AddLabel(i + offset);
                }
            }
            else if (info.A == Operand.Jump || info.B == Operand.Jump)
            {
                AddLabel(i + ins.Bx);
            }
            else if (info.C == Operand.Jump)
            {
                AddLabel(i + (short)ins.C);
            }
        }

        for (int i = 0; i < _function->HandlerCount; i++)
        {
            AddLabel(_function->Handlers[i].Target);
        }
    }

    private void AddLabel(int position)
    {
        if (!_labels.ContainsKey(position))
        {
            _labels.Add(position, _il.DefineLabel());
        }
    }

    /// <summary>The offsets of a <see cref="OpCode.Switch"/>: the default one and those of each value.</summary>
    private ReadOnlySpan<int> TableOf(Instruction ins)
    {
        int* table = (int*)Context->Constants[ins.Bx];
        return new ReadOnlySpan<int>(table + 1, table[0] + 1);
    }

    // ---- Start and end ----

    private void EmitPrologue()
    {
        // Without space in the .NET stack, it runs on the interpreter.
        LocalBuilder here = _il.DeclareLocal(typeof(byte));
        Label hasStack = _il.DefineLabel();
        _il.Emit(OpCodes.Ldloca, here);
        _il.Emit(OpCodes.Conv_U);
        LoadState(nameof(ExecState.NativeLimit));
        _il.Emit(OpCodes.Bge_Un, hasStack);
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldarg_1);
        Call(typeof(CompiledCode), nameof(CompiledCode.EnterPastLimit));
        _il.Emit(OpCodes.Ret);
        _il.MarkLabel(hasStack);

        ReloadBudget();
        int cost = _function->Cleanup >> Interpreter.FrameCostShift;
        if (cost > 0)
        {
            _il.Emit(OpCodes.Ldloc, _budget);
            _il.Emit(OpCodes.Ldc_I8, (long)cost);
            _il.Emit(OpCodes.Sub);
            _il.Emit(OpCodes.Stloc, _budget);
        }

        for (int i = _function->FirstOwned; i < _function->FirstMemory; i++)
        {
            _il.Emit(OpCodes.Ldc_I8, 0L);
            Store(i, Kind.I64);
        }

        int words = _function->Cleanup - (_function->FirstMemory - _function->FirstOwned);
        if (words > 0)
        {
            LoadRegisterAddress(_function->FirstMemory);
            _il.Emit(OpCodes.Ldc_I4_0);
            _il.Emit(OpCodes.Ldc_I4, words * sizeof(ulong));
            _il.Emit(OpCodes.Initblk);
        }

        for (int i = 0; i < _function->ParameterCount; i++)
        {
            ReloadLocals(i);
        }
    }

    /// <summary>Where every return arrives, with the results already at the start of the frame.</summary>
    private void EmitEpilogue()
    {
        _il.MarkLabel(_leave);
        if (_function->StrongCount + _function->WeakCount + _function->MemoryRefCount + _function->MemoryWeakCount > MaxInlineReleases)
        {
            _il.Emit(OpCodes.Ldarg_0);
            _il.Emit(OpCodes.Ldarg_1);
            LoadPointer(_function);
            Call(typeof(Frames), nameof(Frames.Release));
        }
        else
        {
            for (int i = _function->FirstOwned; i < _function->FirstMemory; i++)
            {
                _il.Emit(OpCodes.Ldarg_0);
                Load(i, Kind.I64);
                bool isStrong = i < _function->FirstOwned + _function->StrongCount;
                Call(typeof(Heap), isStrong ? nameof(Heap.Release) : nameof(Heap.WeakRelease));
            }

            ReleaseMemory(_function->MemoryRefs, _function->MemoryRefCount, nameof(Heap.Release));
            ReleaseMemory(_function->MemoryWeakRefs, _function->MemoryWeakCount, nameof(Heap.WeakRelease));
        }

        _il.Emit(OpCodes.Ldarg_0);
        LoadState(nameof(ExecState.CallTop));
        _il.Emit(OpCodes.Ldc_I4, CallRecordBytes);
        _il.Emit(OpCodes.Sub);
        _il.Emit(OpCodes.Stfld, StateField(nameof(ExecState.CallTop)));
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldloc, _budget);
        _il.Emit(OpCodes.Stfld, StateField(nameof(ExecState.Budget)));
        _il.Emit(OpCodes.Ldc_I4, (int)Status.Ok);
        _il.Emit(OpCodes.Ret);
    }

    private void ReleaseMemory(int* offsets, int count, string release)
    {
        for (int i = 0; i < count; i++)
        {
            _il.Emit(OpCodes.Ldarg_0);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldc_I4, (_function->FirstMemory * sizeof(ulong)) + offsets[i]);
            _il.Emit(OpCodes.Add);
            _il.Emit(OpCodes.Ldind_I8);
            Call(typeof(Heap), release);
        }
    }

    // ---- Failures ----

    /// <summary>Where to jump, with an empty stack, if the current instruction fails.</summary>
    private Label Failure(Status status)
    {
        if (_failures.Count > 0 && _failures[^1] is var last && last.Position == _position && last.Status == status)
        {
            return last.Label;
        }

        Label label = _il.DefineLabel();
        _failures.Add((label, status, _position));
        return label;
    }

    /// <summary>After a call: takes the status from the stack and goes on only if it is Ok.</summary>
    /// <param name="hasBegun">Whether the failure is of a script function, whose exception already exists.</param>
    private void CheckStatus(bool hasBegun)
    {
        Label label = _il.DefineLabel();
        _failedCalls.Add((label, _position, hasBegun));
        _il.Emit(OpCodes.Stloc, _status);
        ReloadBudget();
        _il.Emit(OpCodes.Ldloc, _status);
        _il.Emit(OpCodes.Brtrue, label);
    }

    private void EmitFailures()
    {
        if (_failures.Count + _failedCalls.Count == 0 && _unwound is null)
        {
            return;
        }

        foreach ((Label label, Status status, int position) in _failures)
        {
            _il.MarkLabel(label);
            _il.Emit(OpCodes.Ldarg_0);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldc_I4, (int)status);
            _il.Emit(OpCodes.Ldloc, _budget);
            LoadPointer(_function->Code + position);
            Call(typeof(CompiledCode), nameof(CompiledCode.Fail));
            _il.Emit(OpCodes.Br, Unwound);
        }

        foreach ((Label label, int position, bool hasBegun) in _failedCalls)
        {
            _il.MarkLabel(label);
            _il.Emit(OpCodes.Ldarg_0);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldloc, _status);
            if (!hasBegun)
            {
                _il.Emit(OpCodes.Ldloc, _budget);
            }

            LoadPointer(_function->Code + position);
            Call(typeof(CompiledCode), hasBegun ? nameof(CompiledCode.Propagate) : nameof(CompiledCode.Fail));
            _il.Emit(OpCodes.Br, Unwound);
        }

        // Here the stack has the index of a handler, or ~status.
        _il.MarkLabel(Unwound);
        LocalBuilder outcome = _il.DeclareLocal(typeof(int));
        _il.Emit(OpCodes.Stloc, outcome);
        if (_function->HandlerCount > 0)
        {
            var handlers = new Label[_function->HandlerCount];
            for (int i = 0; i < handlers.Length; i++)
            {
                handlers[i] = _il.DefineLabel();
            }

            _il.Emit(OpCodes.Ldloc, outcome);
            _il.Emit(OpCodes.Switch, handlers);
            ReturnOutcome(outcome);
            for (int i = 0; i < handlers.Length; i++)
            {
                _il.MarkLabel(handlers[i]);
                ReloadBudget();
                ReloadLocals(_function->Handlers[i].Register);
                _il.Emit(OpCodes.Br, _labels[_function->Handlers[i].Target]);
            }
        }
        else
        {
            ReturnOutcome(outcome);
        }
    }

    private void ReturnOutcome(LocalBuilder outcome)
    {
        _il.Emit(OpCodes.Ldloc, outcome);
        _il.Emit(OpCodes.Not);
        _il.Emit(OpCodes.Ret);
    }

    private Label Unwound
    {
        get
        {
            _unwound ??= _il.DefineLabel();
            return _unwound.Value;
        }
    }

    private Label? _unwound;

    // ---- IL ----

    private void Call(Type type, string method) => _il.Emit(OpCodes.Call, MethodOf(type, method));

    private static MethodInfo MethodOf(Type type, string method) =>
        type.GetMethod(method, BindingFlags.Static | BindingFlags.Public)
        ?? throw new MissingMethodException(type.Name, method);

    private static FieldInfo StateField(string name) => typeof(ExecState).GetField(name)!;

    private void LoadState(string field)
    {
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldfld, StateField(field));
    }

    private void ReloadBudget()
    {
        LoadState(nameof(ExecState.Budget));
        _il.Emit(OpCodes.Stloc, _budget);
    }

    /// <summary>An address that does not change while the instance exists, so it can be in the code.</summary>
    private void LoadPointer(void* pointer)
    {
        _il.Emit(OpCodes.Ldc_I8, (long)pointer);
        _il.Emit(OpCodes.Conv_U);
    }
}
