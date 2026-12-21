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
    /// <summary>From this number of owned registers, the runtime's loop releases them.</summary>
    private const int MaxInlineReleases = 6;

    // Longer functions, or with more registers, do not take the code of others.
    private const int MaxCode = 3000;
    private const int MaxRegisters = 300;

    /// <summary>With more types, it is faster to look for the function and compare that.</summary>
    private const int MaxTypeChecks = 4;

    private readonly ILGenerator _il;
    private readonly int _maxAddedCode;
    private readonly ExecState* _state;

    /// <summary>The code of the method's own function.</summary>
    private readonly Body _root;

    /// <summary>The root and the functions whose code replaces a call.</summary>
    private readonly List<Body> _bodies = [];

    /// <summary>For the virtual calls with inlined functions, by position: each one, and the types that run it.</summary>
    private readonly Dictionary<int, List<(Body Body, Target Target)>> _virtualCalls = [];
    private readonly RegisterMap _registers;

    /// <summary>
    /// Whether there is room in the stacks for the inlined calls that are in loops: it cannot change while the function
    /// runs, so it is checked on entry. The others check it by themselves, as they may never run.
    /// </summary>
    private readonly LocalBuilder? _hasRoom;

    /// <summary>What is being translated: the root, or an inlined function.</summary>
    private Body _body;

    /// <summary>The code of the failures, which goes after everything else.</summary>
    private readonly List<(Label Label, Status Status, Body Body, int Position)> _failures = [];
    private readonly List<(Label Label, int Position, bool HasBegun)> _failedCalls = [];
    private readonly List<(Label Label, Label Next, Body Body)> _calls = [];
    private readonly LocalBuilder _budget;
    private readonly LocalBuilder _status;
    private int _position;

    /// <param name="maxAddedCode">How much code of other functions it can take, in place of the calls to them.</param>
    public FunctionTranslator(
        ILGenerator il, Instance instance, Subtypes subtypes, RuntimeFunction* function, ReadOnlySpan<Instruction> code,
        int maxAddedCode)
    {
        _il = il;
        _maxAddedCode = maxAddedCode;
        _state = instance.State;
        _body = _root = new Body(function, code, first: 0, il.DefineLabel());
        _bodies.Add(_root);
        int registers = function->FrameSize, added = 0;
        FindInlined(instance, subtypes, _root, ref registers, ref added);
        _registers = new RegisterMap(registers, _bodies, _virtualCalls);
        _locals = new LocalBuilder?[registers * KindCount];
        _slots = new int[registers];
        foreach (Body body in _bodies)
        {
            for (int i = 0; i < body.Function->FrameSize; i++)
            {
                _slots[body.First + i] = body.Slot + i;
            }
        }

        _budget = il.DeclareLocal(typeof(long));
        _status = il.DeclareLocal(typeof(Status));
        _hasRoom = _bodies.Exists(b => b.Depth == 1 && b.IsInLoop) ? il.DeclareLocal(typeof(bool)) : null;
    }

    public bool HasInlined => _bodies.Count > 1;

    private RuntimeFunction* Function => _body.Function;

    private ModuleContext* Context => Function->Module;

    public void Translate()
    {
        EmitPrologue();
        EmitBody();
        EmitEpilogue();
        EmitCalls();
        EmitFailures();
    }

    private void EmitBody()
    {
        FindLabels();
        Instruction[] code = _body.Code;
        for (_position = 0; _position < code.Length; _position += OpCodeInfo.Get(code[_position].Op).Length)
        {
            if (_body.Labels.TryGetValue(_position, out Label label))
            {
                _il.MarkLabel(label);
            }

            EmitInstruction(code[_position]);
        }

        _il.MarkLabel(_body.Leave);
    }

    /// <summary>Chooses the calls to replace by the code of the function.</summary>
    /// <param name="registers">How many registers there are until now.</param>
    /// <param name="added">How much code the inlined functions of the root add.</param>
    private void FindInlined(Instance instance, Subtypes subtypes, Body caller, ref int registers, ref int added)
    {
        for (int i = 0; i < caller.Code.Length; i += OpCodeInfo.Get(caller.Code[i].Op).Length)
        {
            if (caller.Code[i].Op is OpCode.CallVirt or OpCode.CallIface)
            {
                // Only in the root, as the functions that go in the place of a call do not have any.
                FindVirtual(instance, subtypes, i, ref registers, ref added);
                continue;
            }

            if (caller.Code[i].Op != OpCode.Call)
            {
                continue;
            }

            RuntimeFunction* f = caller.Function->Module->Functions[caller.Code[i].Bx];
            if (caller == _root)
            {
                // The functions that this one calls go with it. What is thrown is made once, so it is not worth it.
                if (caller.Code[i + 1].Op == OpCode.Throw || !TryAdd(instance, f, registers, ref added))
                {
                    continue;
                }
            }

            caller.Inlined.Add(i, AddBody(instance, subtypes, f, caller, i, ref registers, ref added));
        }
    }

    private void FindVirtual(Instance instance, Subtypes subtypes, int position, ref int registers, ref int added)
    {
        var inlined = new List<(Body Body, Target Target)>();
        foreach (Target target in subtypes.TargetsOf(_root.Code[position], Context))
        {
            if (TryAdd(instance, target.Function, registers, ref added))
            {
                inlined.Add((AddBody(instance, subtypes, target.Function, _root, position, ref registers, ref added), target));
            }
        }

        if (inlined.Count > 0)
        {
            _virtualCalls.Add(position, inlined);
        }
    }

    /// <summary>Whether the root can take the code of a function and of those that it calls.</summary>
    private bool TryAdd(Instance instance, RuntimeFunction* f, int registers, ref int added)
    {
        if (f->Module != Context || registers > MaxRegisters || !Body.CanInline(instance, f, depth: 1, out int length)
            || added + length > _maxAddedCode || _root.Code.Length + added + length > MaxCode)
        {
            return false;
        }

        added += length;
        return true;
    }

    private Body AddBody(
        Instance instance, Subtypes subtypes, RuntimeFunction* f, Body caller, int position, ref int registers, ref int added)
    {
        var body = new Body(f, instance.OriginalCode(f->Id), registers, _il.DefineLabel(), caller, position);
        registers += f->FrameSize;
        _bodies.Add(body);
        FindInlined(instance, subtypes, body, ref registers, ref added);
        return body;
    }

    private void FindLabels()
    {
        for (int i = 0; i < _body.Code.Length; i += OpCodeInfo.Get(_body.Code[i].Op).Length)
        {
            Instruction ins = _body.Code[i];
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

        for (int i = 0; i < Function->HandlerCount; i++)
        {
            AddLabel(Function->Handlers[i].Target);
        }
    }

    private void AddLabel(int position)
    {
        if (!_body.Labels.ContainsKey(position))
        {
            _body.Labels.Add(position, _il.DefineLabel());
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
        if (_hasRoom is not null)
        {
            Label isKnown = _il.DefineLabel();
            _il.Emit(OpCodes.Ldc_I4_0);
            _il.Emit(OpCodes.Stloc, _hasRoom);
            CheckFits(_bodies.Where(b => b.Depth == 1 && b.IsInLoop), isKnown);
            _il.Emit(OpCodes.Ldc_I4_1);
            _il.Emit(OpCodes.Stloc, _hasRoom);
            _il.MarkLabel(isKnown);
        }

        PrepareFrame();
        for (int i = 0; i < Function->ParameterCount; i++)
        {
            ReloadLocals(i);
        }
    }

    /// <summary>Charges for what the function owns, and zeroes it.</summary>
    private void PrepareFrame()
    {
        int cost = Function->Cleanup >> Interpreter.FrameCostShift;
        if (cost > 0)
        {
            _il.Emit(OpCodes.Ldloc, _budget);
            _il.Emit(OpCodes.Ldc_I8, (long)cost);
            _il.Emit(OpCodes.Sub);
            _il.Emit(OpCodes.Stloc, _budget);
        }

        for (int i = Function->FirstOwned; i < Function->FirstMemory; i++)
        {
            _il.Emit(OpCodes.Ldc_I8, 0L);
            Store(_body.First + i, Kind.I64);
        }

        int words = Function->Cleanup - (Function->FirstMemory - Function->FirstOwned);
        if (words > 0)
        {
            LoadRegisterAddress(_body.First + Function->FirstMemory);
            _il.Emit(OpCodes.Ldc_I4_0);
            _il.Emit(OpCodes.Ldc_I4, words * sizeof(ulong));
            _il.Emit(OpCodes.Initblk);
        }
    }

    /// <summary>Where every return arrives, with the results already at the start of the frame.</summary>
    private void EmitEpilogue()
    {
        ReleaseFrame();
        _il.Emit(OpCodes.Ldarg_0);
        LoadState(nameof(ExecState.CallTop));
        _il.Emit(OpCodes.Ldc_I4, sizeof(CallRecord));
        _il.Emit(OpCodes.Sub);
        _il.Emit(OpCodes.Stfld, StateField(nameof(ExecState.CallTop)));
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldloc, _budget);
        _il.Emit(OpCodes.Stfld, StateField(nameof(ExecState.Budget)));
        _il.Emit(OpCodes.Ldc_I4, (int)Status.Ok);
        _il.Emit(OpCodes.Ret);
    }

    private void ReleaseFrame()
    {
        if (Function->StrongCount + Function->WeakCount + Function->MemoryRefCount + Function->MemoryWeakCount > MaxInlineReleases)
        {
            _il.Emit(OpCodes.Ldarg_0);
            LoadFrame(_body);
            LoadPointer(Function);
            Call(typeof(Frames), nameof(Frames.Release));
        }
        else
        {
            for (int i = Function->FirstOwned; i < Function->FirstMemory; i++)
            {
                _il.Emit(OpCodes.Ldarg_0);
                Load(_body.First + i, Kind.I64);
                bool isStrong = i < Function->FirstOwned + Function->StrongCount;
                Call(typeof(Heap), isStrong ? nameof(Heap.Release) : nameof(Heap.WeakRelease));
            }

            ReleaseMemory(Function->MemoryRefs, Function->MemoryRefCount, nameof(Heap.Release));
            ReleaseMemory(Function->MemoryWeakRefs, Function->MemoryWeakCount, nameof(Heap.WeakRelease));
        }
    }

    private void ReleaseMemory(int* offsets, int count, string release)
    {
        for (int i = 0; i < count; i++)
        {
            _il.Emit(OpCodes.Ldarg_0);
            LoadRegisterAddress(_body.First + Function->FirstMemory);
            AddOffset(offsets[i]);
            _il.Emit(OpCodes.Ldind_I8);
            Call(typeof(Heap), release);
        }
    }

    // ---- Inlined functions ----

    /// <summary>The code of a function instead of a call to it, with the same effects, also on the budget.</summary>
    private void Inline(Body body)
    {
        Label next = _il.DefineLabel();
        if (_body == _root)
        {
            CheckRoom([body], next);
        }

        EmitInlined(body);
        _il.MarkLabel(next);
    }

    /// <summary>The code of the functions that a virtual call can run, as far as is known, after looking at which one it is.</summary>
    private void InlineVirtual(Instruction ins, List<(Body Body, Target Target)> inlined)
    {
        Label next = _il.DefineLabel();
        Label call = CheckRoom(inlined.ConvertAll(i => i.Body), next);
        Label[] labels = [.. inlined.Select(_ => _il.DefineLabel())];
        if (inlined.Sum(i => i.Target.Types.Count) <= MaxTypeChecks)
        {
            // The type is in the object, and the function is three reads further.
            Load(ins.A, Kind.I64);
            Call(typeof(Operations), nameof(Operations.TypeOf));
            LocalBuilder type = Keep(typeof(int));
            for (int i = 0; i < labels.Length; i++)
            {
                foreach (int id in inlined[i].Target.Types)
                {
                    _il.Emit(OpCodes.Ldloc, type);
                    _il.Emit(OpCodes.Ldc_I4, id);
                    _il.Emit(OpCodes.Beq, labels[i]);
                }
            }
        }
        else
        {
            LoadVirtual(ins);
            LocalBuilder function = Keep(typeof(RuntimeFunction*));
            for (int i = 0; i < labels.Length; i++)
            {
                _il.Emit(OpCodes.Ldloc, function);
                LoadPointer(inlined[i].Target.Function);
                _il.Emit(OpCodes.Beq, labels[i]);
            }
        }

        _il.Emit(OpCodes.Br, call);
        for (int i = 0; i < labels.Length; i++)
        {
            _il.MarkLabel(labels[i]);
            EmitInlined(inlined[i].Body);
            _il.Emit(OpCodes.Br, next);
        }

        _il.MarkLabel(next);
    }

    private void EmitInlined(Body body)
    {
        Body caller = _body;
        int position = _position;
        Charge(Interpreter.CallCost);
        for (int i = 0; i < body.Function->ParameterCount; i++)
        {
            Copy(body.First + i, body.Window + i);
        }

        _body = body;
        PrepareFrame();
        EmitBody();
        ReleaseFrame();
        _body = caller;
        _position = position;
    }

    /// <summary>Checks that there is room for the functions that can go in the place of a call of the root.</summary>
    /// <param name="next">What goes after the call.</param>
    /// <returns>Where the real call is.</returns>
    private Label CheckRoom(List<Body> bodies, Label next)
    {
        Label call = _il.DefineLabel();
        _calls.Add((call, next, bodies[0]));
        if (bodies[0].IsInLoop)
        {
            _il.Emit(OpCodes.Ldloc, _hasRoom!);
            _il.Emit(OpCodes.Brfalse, call);
        }
        else
        {
            CheckFits(bodies, call);
        }

        return call;
    }

    /// <summary>Whether the frames and the call records of these functions, and of those inside of them, fit.</summary>
    private void CheckFits(IEnumerable<Body> bodies, Label noRoom)
    {
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldc_I4, bodies.Max(b => b.End) * sizeof(ulong));
        _il.Emit(OpCodes.Add);
        LoadState(nameof(ExecState.StackEnd));
        _il.Emit(OpCodes.Bgt_Un, noRoom);
        LoadState(nameof(ExecState.CallTop));
        _il.Emit(OpCodes.Ldc_I4, bodies.Max(b => b.Calls) * sizeof(CallRecord));
        _il.Emit(OpCodes.Add);
        LoadState(nameof(ExecState.CallEnd));
        _il.Emit(OpCodes.Bge_Un, noRoom);
    }

    /// <summary>The real calls, for when there is no room for the inlined ones or the function is another one.</summary>
    private void EmitCalls()
    {
        foreach ((Label label, Label next, Body body) in _calls)
        {
            _il.MarkLabel(label);
            _position = body.CallPosition;

            // The functions that a virtual call can run take and return the same.
            for (int i = 0; i < body.Function->ParameterCount; i++)
            {
                StoreResult(body.Window + i, body.Window + i);
            }

            if (_virtualCalls.ContainsKey(_position))
            {
                CallVirtual(_root.Code[_position]);
            }
            else
            {
                CallKnown(body.Window, body.Function);
            }

            for (int i = 0; i < body.Function->ResultCount; i++)
            {
                ReloadLocals(body.Window + i);
            }

            _il.Emit(OpCodes.Br, next);
        }
    }

    /// <summary>Makes the records of an inlined function and of those that it is inside of.</summary>
    private void PushInlined(Body body)
    {
        Body caller = body.Caller!;
        if (caller != _root)
        {
            PushInlined(caller);
        }

        _il.Emit(OpCodes.Ldarg_0);
        LoadFrame(caller);
        LoadPointer(body.Function);
        LoadPointer(caller.Function->Code + body.CallPosition);
        Call(typeof(CompiledCode), nameof(CompiledCode.PushInlined));
    }

    // ---- Failures ----

    /// <summary>Where to jump, with an empty stack, if the current instruction fails.</summary>
    private Label Failure(Status status)
    {
        if (_failures.Count > 0 && _failures[^1] is var last && last.Position == _position && last.Status == status
            && last.Body == _body)
        {
            return last.Label;
        }

        Label label = _il.DefineLabel();
        _failures.Add((label, status, _body, _position));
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

        foreach ((Label label, Status status, Body body, int position) in _failures)
        {
            _il.MarkLabel(label);
            if (body != _root)
            {
                PushInlined(body);
            }

            _il.Emit(OpCodes.Ldarg_0);
            LoadFrame(body);
            _il.Emit(OpCodes.Ldc_I4, (int)status);
            _il.Emit(OpCodes.Ldloc, _budget);
            LoadPointer(body.Function->Code + position);
            Call(typeof(CompiledCode), nameof(CompiledCode.Fail));
            for (Body inlined = body; inlined.Caller is { } caller; inlined = caller)
            {
                // Without handlers, it always gives ~status.
                _il.Emit(OpCodes.Not);
                _il.Emit(OpCodes.Stloc, _status);
                _il.Emit(OpCodes.Ldarg_0);
                LoadFrame(caller);
                _il.Emit(OpCodes.Ldloc, _status);
                LoadPointer(caller.Function->Code + inlined.CallPosition);
                Call(typeof(CompiledCode), nameof(CompiledCode.Propagate));
            }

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

            LoadPointer(Function->Code + position);
            Call(typeof(CompiledCode), hasBegun ? nameof(CompiledCode.Propagate) : nameof(CompiledCode.Fail));
            _il.Emit(OpCodes.Br, Unwound);
        }

        // Here the stack has the index of a handler, or ~status.
        _il.MarkLabel(Unwound);
        LocalBuilder outcome = _il.DeclareLocal(typeof(int));
        _il.Emit(OpCodes.Stloc, outcome);
        if (Function->HandlerCount > 0)
        {
            var handlers = new Label[Function->HandlerCount];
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
                ReloadLocals(Function->Handlers[i].Register);
                _il.Emit(OpCodes.Br, _body.Labels[Function->Handlers[i].Target]);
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
