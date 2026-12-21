using System.Reflection;
using System.Reflection.Emit;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using IlOp = System.Reflection.Emit.OpCode;
using OpCode = Thrud.Runtime.Bytecode.OpCode;
using Label = System.Reflection.Emit.Label;

namespace Thrud.Jit;

internal sealed unsafe partial class FunctionTranslator
{
    private const int HeaderBytes = 16;

    /// <summary>Of the length, in the header of an array or string.</summary>
    private const int LengthOffset = 12;

    private void EmitInstruction(Instruction ins)
    {
        OpCode op = ins.Op;
        Shape shape = Shape.Of(op);
        switch (op)
        {
            // Control flow and calls
            case OpCode.Nop:
                return;
            case OpCode.Jmp:
                Jump(OpCodes.Br, ins.Bx);
                return;
            case OpCode.JmpIf or OpCode.JmpIfNotNull:
                Load(ins.A, shape.A);
                Jump(OpCodes.Brtrue, ins.Bx);
                return;
            case OpCode.JmpIfNot or OpCode.JmpIfNull:
                Load(ins.A, shape.A);
                Jump(OpCodes.Brfalse, ins.Bx);
                return;
            case OpCode.Switch:
                Switch(ins);
                return;
            case OpCode.Call:
            {
                if (_body.Inlined.TryGetValue(_position, out Body? body))
                {
                    Inline(body);
                    return;
                }

                CallKnown(ins.A, Context->Functions[ins.Bx]);
                return;
            }

            case OpCode.CallVirt or OpCode.CallIface:
                if (_virtualCalls.TryGetValue(_position, out List<(Body Body, Target Target)>? inlined) && _body == _root)
                {
                    InlineVirtual(ins, inlined);
                    return;
                }

                CallVirtual(ins);
                return;
            case OpCode.CallFunc:
                CallValue(ins);
                return;
            case OpCode.CallHost:
                Charge(Interpreter.CallCost);
                LoadCallStart(ins.A);
                LoadPointer(Context->HostFunctions[ins.Bx]);
                _il.Emit(OpCodes.Ldc_I8, 0L);
                FinishHostCall();
                return;
            case OpCode.CallIntrinsic:
                // The output of print belongs to the game, which can call back.
                _il.Emit(OpCodes.Ldarg_0);
                LoadPointer(Function->Code + _position);
                _il.Emit(OpCodes.Stfld, StateField(nameof(ExecState.Ip)));
                _il.Emit(OpCodes.Ldarg_0);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Stfld, StateField(nameof(ExecState.Base)));
                _il.Emit(OpCodes.Ldarg_0);
                _il.Emit(OpCodes.Ldloc, _budget);
                _il.Emit(OpCodes.Stfld, StateField(nameof(ExecState.Budget)));
                _il.Emit(OpCodes.Ldarg_0);
                LoadRegisterAddress(ins.A);
                LoadPointer(_state->Intrinsics[ins.Bx]);
                _il.EmitCalli(OpCodes.Calli, CallingConventions.Standard, typeof(Status), [typeof(ExecState*), typeof(ulong*)], null);
                CheckStatus(hasBegun: false);
                return;
            case OpCode.Ret:
                for (int i = 0; i < ins.B; i++)
                {
                    Return(i, ins.A + i);
                }

                _il.Emit(OpCodes.Br, _body.Leave);
                return;
            case OpCode.Ret1:
                Return(0, ins.A);
                _il.Emit(OpCodes.Br, _body.Leave);
                return;
            case OpCode.Ret0:
                _il.Emit(OpCodes.Br, _body.Leave);
                return;
            case OpCode.Throw or OpCode.Rethrow:
                _il.Emit(OpCodes.Ldarg_0);
                _il.Emit(OpCodes.Ldarg_1);
                LoadRegisterAddress(ins.A);
                _il.Emit(op == OpCode.Rethrow ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                _il.Emit(OpCodes.Ldloc, _budget);
                LoadPointer(Function->Code + _position);
                Call(typeof(CompiledCode), nameof(CompiledCode.Throw));
                if (!_registers.IsMemory(ins.A))
                {
                    // The exception is no longer in the register, whether there was one or not.
                    _il.Emit(OpCodes.Ldc_I8, 0L);
                    _il.Emit(OpCodes.Stloc, LocalOf(ins.A, Kind.I64));
                }

                _il.Emit(OpCodes.Br, Unwound);
                return;
            case OpCode.Panic:
                _il.Emit(OpCodes.Ldarg_0);
                _il.Emit(OpCodes.Ldc_I4, ins.Bx);
                _il.Emit(OpCodes.Stfld, StateField(nameof(ExecState.PanicMessage)));
                _il.Emit(OpCodes.Br, Failure(Status.Panic));
                return;

            // Moves and constants
            case OpCode.Mov:
                Copy(ins.A, ins.B);
                return;
            case OpCode.MovN:
                CopyRange(ins.A, ins.B, ins.C);
                return;
            case OpCode.ZeroN:
                for (int i = 0; i < ins.B; i++)
                {
                    StoreConstant(ins.A + i, 0);
                }

                return;
            case OpCode.LoadK32:
                StoreConstant(ins.A, (uint)ins.Bx);
                return;
            case OpCode.LoadKS64:
                StoreConstant(ins.A, (ulong)(long)ins.Bx);
                return;
            case OpCode.LoadK64:
                StoreConstant(ins.A, _body.Code[_position + 1].Bits);
                return;
            case OpCode.LoadConstN:
                for (int i = 0; i < ins.C; i++)
                {
                    StoreConstant(ins.A + i, ((ulong*)Context->Constants[ins.B])[i]);
                }

                return;

            // Globals, fields and pointers
            case >= OpCode.LdGlob8S and <= OpCode.LdGlob64 or OpCode.LdGlobRefB:
                LoadPointer(Context->Globals + ins.Bx);
                LoadMemory(ins.A, op);
                return;
            case >= OpCode.StGlob8 and <= OpCode.StGlob64:
                LoadPointer(Context->Globals + ins.Bx);
                StoreMemory(ins.A, op);
                return;
            case OpCode.LdGlobRef:
                LoadPointer(Context->Globals + ins.Bx);
                _il.Emit(OpCodes.Ldind_I8);
                Own(ins.A, retain: true, isWeak: false);
                return;
            case OpCode.StGlobRef:
                LoadPointer(Context->Globals + ins.Bx);
                StoreReference(ins.A, isWeak: false);
                return;
            case OpCode.GlobPtr:
                StoreConstant(ins.A, (ulong)(Context->Globals + ins.Bx));
                return;
            case OpCode.ExtGlobPtr:
                StoreConstant(ins.A, (ulong)Context->ImportedGlobals[ins.Bx]);
                return;
            case >= OpCode.LdFld8S and <= OpCode.LdFld64 or OpCode.LdFldRefB:
                LoadAddress(ins.B, HeaderBytes + ins.C);
                LoadMemory(ins.A, op);
                return;
            case >= OpCode.StFld8 and <= OpCode.StFld64:
                LoadAddress(ins.B, HeaderBytes + ins.C);
                StoreMemory(ins.A, op);
                return;
            case OpCode.LdFldRef or OpCode.LdFldWeak:
                LoadAddress(ins.B, HeaderBytes + ins.C);
                _il.Emit(OpCodes.Ldind_I8);
                Own(ins.A, retain: true, isWeak: op == OpCode.LdFldWeak);
                return;
            case OpCode.StFldRef or OpCode.StFldWeak:
                LoadAddress(ins.B, HeaderBytes + ins.C);
                StoreReference(ins.A, isWeak: op == OpCode.StFldWeak);
                return;
            case OpCode.FldPtr:
                LoadAddress(ins.B, HeaderBytes + ins.C);
                StoreAddress(ins.A);
                return;
            case >= OpCode.LdInd8S and <= OpCode.LdInd64 or OpCode.LdIndRefB:
                LoadAddress(ins.B, ins.C);
                LoadMemory(ins.A, op);
                return;
            case >= OpCode.StInd8 and <= OpCode.StInd64:
                LoadAddress(ins.B, ins.C);
                StoreMemory(ins.A, op);
                return;
            case OpCode.LdIndRef or OpCode.LdIndWeak:
                LoadAddress(ins.B, ins.C);
                _il.Emit(OpCodes.Ldind_I8);
                Own(ins.A, retain: true, isWeak: op == OpCode.LdIndWeak);
                return;
            case OpCode.StIndRef or OpCode.StIndWeak:
                LoadAddress(ins.B, ins.C);
                StoreReference(ins.A, isWeak: op == OpCode.StIndWeak);
                return;
            case OpCode.FramePtr:
                LoadRegisterAddress(_body.First + Function->FirstMemory);
                AddOffset(ins.Bx);
                StoreAddress(ins.A);
                return;

            // Arrays, strings and views
            case >= OpCode.LdElem8S and <= OpCode.LdElem64 or OpCode.LdElemRefB:
                LoadElementAddress(ins, SizeOf(op), HeaderBytes);
                LoadMemory(ins.A, op);
                return;
            case OpCode.LdElemRef:
                LoadElementAddress(ins, sizeof(ulong), HeaderBytes);
                _il.Emit(OpCodes.Ldind_I8);
                Own(ins.A, retain: true, isWeak: false);
                return;
            case >= OpCode.StElem8 and <= OpCode.StElem64:
                LoadElementAddress(ins, SizeOf(op), HeaderBytes);
                StoreMemory(ins.A, op);
                return;
            case OpCode.StElemRef:
                LoadElementAddress(ins, sizeof(ulong), HeaderBytes);
                StoreReference(ins.A, isWeak: false);
                return;
            case OpCode.ElemPtr:
            {
                ulong extension = _body.Code[_position + 1].Bits;
                LoadElementAddress(ins, (uint)extension, HeaderBytes + (long)(extension >> 32));
                StoreAddress(ins.A);
                return;
            }

            case OpCode.ViewPtr:
            {
                ulong extension = _body.Code[_position + 1].Bits;
                Load(ins.C, Kind.I32);
                LocalBuilder index = Keep(typeof(int));
                _il.Emit(OpCodes.Ldloc, index);
                Load(ins.B + 1, Kind.I32);
                _il.Emit(OpCodes.Bge_Un, Failure(Status.IndexOutOfRange));
                LoadAddress(ins.B, 0);
                AddElement(index, (uint)extension, (long)(extension >> 32));
                StoreAddress(ins.A);
                return;
            }

            case OpCode.ViewSlice:
                Slice(ins);
                return;
            case OpCode.ArrayView:
            {
                LoadAddress(ins.B, 0);
                LocalBuilder array = Keep(typeof(byte*));
                _il.Emit(OpCodes.Ldloc, array);
                AddOffset(LengthOffset);
                _il.Emit(OpCodes.Ldind_I4);
                Store(ins.A + 1, Kind.I32);
                _il.Emit(OpCodes.Ldloc, array);
                AddOffset(HeaderBytes);
                StoreAddress(ins.A);
                return;
            }

            case OpCode.ArrayLen:
                LoadAddress(ins.B, LengthOffset);
                _il.Emit(OpCodes.Ldind_I4);
                Store(ins.A, Kind.I32);
                return;
            case OpCode.Utf8Next:
            {
                Load(ins.B, Kind.I64);
                Load(ins.C, Kind.I32);
                Call(typeof(Operations), nameof(Operations.NextCharacter));
                LocalBuilder next = Keep(typeof(long));
                _il.Emit(OpCodes.Ldloc, next);
                _il.Emit(OpCodes.Conv_I4);
                Store(ins.A, Kind.I32);
                _il.Emit(OpCodes.Ldloc, next);
                _il.Emit(OpCodes.Ldc_I4, 32);
                _il.Emit(OpCodes.Shr_Un);
                _il.Emit(OpCodes.Conv_I4);
                Store(ins.C, Kind.I32);
                return;
            }

            // References and objects
            case OpCode.RefCopy or OpCode.WeakFromRef or OpCode.WeakCopy:
                Load(ins.B, Kind.I64);
                Own(ins.A, retain: true, isWeak: op != OpCode.RefCopy);
                return;
            case OpCode.RefMove or OpCode.WeakMove:
                Load(ins.B, Kind.I64);
                StoreConstant(ins.B, 0);
                Own(ins.A, retain: false, isWeak: op == OpCode.WeakMove);
                return;
            case OpCode.RefTake:
                Load(ins.B, Kind.I64);
                StoreConstant(ins.B, 0);
                Store(ins.A, Kind.I64);
                return;
            case OpCode.RefRelease or OpCode.WeakRelease:
            {
                Load(ins.A, Kind.I64);
                LocalBuilder reference = Keep(typeof(long));
                StoreConstant(ins.A, 0);
                _il.Emit(OpCodes.Ldarg_0);
                _il.Emit(OpCodes.Ldloc, reference);
                Call(typeof(Heap), op == OpCode.RefRelease ? nameof(Heap.Release) : nameof(Heap.WeakRelease));
                return;
            }

            case OpCode.CheckNotNull:
                Load(ins.A, Kind.I64);
                _il.Emit(OpCodes.Brfalse, Failure(Status.NullReference));
                return;
            case OpCode.IsNull:
                Load(ins.B, Kind.I64);
                _il.Emit(OpCodes.Ldc_I8, 0L);
                _il.Emit(OpCodes.Ceq);
                Store(ins.A, Kind.I32);
                return;
            case OpCode.WeakUpgrade:
                Load(ins.B, Kind.I64);
                Call(typeof(Operations), nameof(Operations.Upgrade));
                Own(ins.A, retain: true, isWeak: false);
                return;
            case OpCode.LoadStr:
                _il.Emit(OpCodes.Ldc_I8, (long)Context->Literals[ins.Bx]);
                Own(ins.A, retain: true, isWeak: false);
                return;
            case OpCode.New:
                _il.Emit(OpCodes.Ldarg_0);
                LoadPointer(Context->Types[ins.Bx]);
                Call(typeof(Operations), nameof(Operations.New));
                OwnNew(ins.A);
                return;
            case OpCode.NewDyn:
            {
                LoadAddress(ins.B, 0);
                LocalBuilder type = Keep(typeof(TypeDescriptor*));
                _il.Emit(OpCodes.Ldloc, type);
                Call(typeof(Operations), nameof(Operations.CanCreate));
                _il.Emit(OpCodes.Brfalse, Failure(Status.InvalidCast));
                _il.Emit(OpCodes.Ldarg_0);
                _il.Emit(OpCodes.Ldloc, type);
                Call(typeof(Operations), nameof(Operations.New));
                OwnNew(ins.A);
                return;
            }

            case OpCode.NewArray:
                LoadPointer(Context->Types[ins.C]);
                NewArray(ins, Keep(typeof(TypeDescriptor*)));
                return;
            case OpCode.NewArrayDyn:
                _il.Emit(OpCodes.Ldarg_0);
                LoadAddress(ins.C, 0);
                Call(typeof(Operations), nameof(Operations.ArrayTypeOf));
                NewArray(ins, Keep(typeof(TypeDescriptor*)));
                return;
            case OpCode.Box:
                _il.Emit(OpCodes.Ldarg_0);
                LoadPointer(Context->Types[ins.C]);
                LoadRegisterAddress(ins.B);
                Call(typeof(Operations), nameof(Operations.Box));
                OwnNew(ins.A);
                return;
            case OpCode.IsType or OpCode.IsIface:
                IsInstance(ins.B, () => LoadPointer(Context->Types[ins.C]));
                Store(ins.A, Kind.I32);
                return;
            case OpCode.IsTypeDyn:
                IsInstance(ins.B, () => LoadAddress(ins.C, 0));
                Store(ins.A, Kind.I32);
                return;
            case OpCode.CheckType:
                CheckType(ins.A, () => LoadPointer(Context->Types[ins.Bx]));
                return;
            case OpCode.CheckTypeDyn:
                CheckType(ins.A, () => LoadAddress(ins.B, 0));
                return;
            case OpCode.LoadType:
                StoreConstant(ins.A, (ulong)Context->Types[ins.Bx]);
                return;
            case OpCode.LdTypeArg:
                _il.Emit(OpCodes.Ldarg_0);
                Load(ins.B, Kind.I64);
                _il.Emit(OpCodes.Ldc_I4, (int)ins.C);
                Call(typeof(Operations), nameof(Operations.TypeArgument));
                Store(ins.A, Kind.I64);
                return;

            // Function values and coroutines
            case OpCode.LoadFunc:
                StoreConstant(ins.A, (ulong)Context->Functions[ins.Bx]);
                return;
            case OpCode.LoadHostFunc:
                StoreConstant(ins.A, (ulong)Context->HostFunctions[ins.Bx]);
                return;
            case OpCode.LdEnv:
                LoadState(nameof(ExecState.CallTop));
                _il.Emit(OpCodes.Ldfld, typeof(CallRecord).GetField(nameof(CallRecord.Environment))!);
                Store(ins.A, Kind.I64);
                return;
            case OpCode.CoCreate:
            {
                LocalBuilder coroutine = _il.DeclareLocal(typeof(long));
                _il.Emit(OpCodes.Ldarg_0);
                LoadRegisterAddress(ins.B);
                _il.Emit(OpCodes.Ldc_I4, (int)ins.C);
                _il.Emit(OpCodes.Ldloc, _budget);
                _il.Emit(OpCodes.Ldloca, coroutine);
                _il.Emit(OpCodes.Conv_U);
                Call(typeof(Operations), nameof(Operations.CreateCoroutine));
                CheckStatus(hasBegun: false);
                _il.Emit(OpCodes.Ldloc, coroutine);
                Own(ins.A, retain: false, isWeak: false);
                return;
            }

            default:
                break;
        }

        // The rest take one or two values and jump or give another one.
        if (shape.Result == Kind.None)
        {
            Load(ins.A, shape.A);
            if (shape.B != Kind.None)
            {
                Load(ins.B, shape.B);
            }
            else
            {
                _il.Emit(OpCodes.Ldc_I4, (int)(short)ins.B);
            }

            Jump(ComparisonOf(op), (short)ins.C);
            return;
        }

        Load(ins.B, shape.B);
        if (shape.C != Kind.None)
        {
            Load(ins.C, shape.C);
        }

        Compute(ins, shape);
        Store(ins.A, shape.Result);
    }

    // ---- Jumps ----

    /// <summary>A jump that takes its condition, if any, from the stack.</summary>
    private void Jump(IlOp jump, int offset)
    {
        Label target = _body.Labels[_position + offset];
        if (offset > 0)
        {
            _il.Emit(jump, target);
            return;
        }

        // Only going back is charged, with the instructions of the loop.
        Label isTaken = _il.DefineLabel(), next = _il.DefineLabel();
        if (jump != OpCodes.Br)
        {
            _il.Emit(jump, isTaken);
            _il.Emit(OpCodes.Br, next);
            _il.MarkLabel(isTaken);
        }

        Charge(1 - offset);
        _il.Emit(OpCodes.Br, target);
        _il.MarkLabel(next);
    }

    private void Switch(Instruction ins)
    {
        ReadOnlySpan<int> table = TableOf(ins);
        var targets = new Label[table.Length - 1];
        for (int i = 0; i < targets.Length; i++)
        {
            targets[i] = _body.Labels[_position + table[i + 1]];
        }

        Load(ins.A, Kind.I32);
        _il.Emit(OpCodes.Switch, targets);
        _il.Emit(OpCodes.Br, _body.Labels[_position + table[0]]);
    }

    private void Charge(int cost)
    {
        _il.Emit(OpCodes.Ldloc, _budget);
        _il.Emit(OpCodes.Ldc_I8, (long)cost);
        _il.Emit(OpCodes.Sub);
        CheckBudget();
    }

    /// <summary>Takes the new budget from the stack.</summary>
    private void CheckBudget()
    {
        _il.Emit(OpCodes.Stloc, _budget);
        _il.Emit(OpCodes.Ldloc, _budget);
        _il.Emit(OpCodes.Ldc_I8, 0L);
        _il.Emit(OpCodes.Blt, Failure(Status.BudgetExhausted));
    }

    private static IlOp ComparisonOf(OpCode op) => op switch
    {
        OpCode.JmpEq32 or OpCode.JmpEqK32 or OpCode.JmpEq64 or OpCode.JmpEqF32 or OpCode.JmpEqF64 => OpCodes.Beq,
        OpCode.JmpNe32 or OpCode.JmpNeK32 or OpCode.JmpNe64 or OpCode.JmpNeF32 or OpCode.JmpNeF64 => OpCodes.Bne_Un,
        OpCode.JmpLtS32 or OpCode.JmpLtSK32 or OpCode.JmpLtS64 or OpCode.JmpLtF32 or OpCode.JmpLtF64 => OpCodes.Blt,
        OpCode.JmpLeS32 or OpCode.JmpLeSK32 or OpCode.JmpLeS64 or OpCode.JmpLeF32 or OpCode.JmpLeF64 => OpCodes.Ble,
        OpCode.JmpLtU32 or OpCode.JmpLtU64 => OpCodes.Blt_Un,
        OpCode.JmpLeU32 or OpCode.JmpLeU64 => OpCodes.Ble_Un,
        OpCode.JmpGtSK32 => OpCodes.Bgt,
        OpCode.JmpGeSK32 => OpCodes.Bge,

        // With floats, "Un" is for when they cannot be compared: these jump with a NaN.
        OpCode.JmpNotLtF32 or OpCode.JmpNotLtF64 => OpCodes.Bge_Un,
        OpCode.JmpNotLeF32 or OpCode.JmpNotLeF64 => OpCodes.Bgt_Un,
        _ => throw Unexpected(op),
    };

    // ---- Calls ----

    /// <summary>The first arguments of <see cref="CompiledCode.Call"/> and <see cref="CompiledCode.CallHost"/>.</summary>
    private void LoadCallStart(int window)
    {
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldarg_1);
        LoadRegisterAddress(window);
    }

    private void CallKnown(int window, RuntimeFunction* f)
    {
        LoadCallStart(window);
        LoadPointer(f);
        _il.Emit(OpCodes.Ldc_I4, f->FrameSize);
        _il.Emit(OpCodes.Ldc_I8, 0L);
        FinishCall();
    }

    private void CallVirtual(Instruction ins)
    {
        LoadVirtual(ins);
        LocalBuilder function = Keep(typeof(RuntimeFunction*));
        if (ins.Op == OpCode.CallIface)
        {
            _il.Emit(OpCodes.Ldloc, function);
            _il.Emit(OpCodes.Brfalse, Failure(Status.InvalidCast));
        }

        CallUnknown(ins.A, function, null);
    }

    /// <summary>The function that a virtual call runs. Null if the object does not implement the interface.</summary>
    private void LoadVirtual(Instruction ins)
    {
        _il.Emit(OpCodes.Ldarg_0);
        Load(ins.A, Kind.I64);
        if (ins.Op == OpCode.CallVirt)
        {
            _il.Emit(OpCodes.Ldc_I4, (int)ins.B);
            Call(typeof(Operations), nameof(Operations.VirtualMethod));
            return;
        }

        LoadPointer(Context->InterfaceCaches + ins.B);
        LoadPointer(Context->Types[ins.B]);
        _il.Emit(OpCodes.Ldc_I4, (int)ins.C);
        Call(typeof(Operations), nameof(Operations.InterfaceMethod));
    }

    private void CallUnknown(int window, LocalBuilder function, LocalBuilder? environment)
    {
        LoadCallStart(window);
        _il.Emit(OpCodes.Ldloc, function);
        LoadFunctionField(function, nameof(RuntimeFunction.FrameSize));
        if (environment is null)
        {
            _il.Emit(OpCodes.Ldc_I8, 0L);
        }
        else
        {
            _il.Emit(OpCodes.Ldloc, environment);
        }

        FinishCall();
    }

    /// <summary><see cref="OpCode.CallFunc"/>, whose function can be of the game.</summary>
    private void CallValue(Instruction ins)
    {
        LoadAddress(ins.B, 0);
        LocalBuilder f = Keep(typeof(RuntimeFunction*));
        Load(ins.B + 1, Kind.I64);
        LocalBuilder environment = Keep(typeof(long));
        Label isScript = _il.DefineLabel(), end = _il.DefineLabel();
        LoadFunctionField(f, nameof(RuntimeFunction.Host));
        _il.Emit(OpCodes.Brfalse, isScript);
        Charge(Interpreter.CallCost);
        LoadCallStart(ins.A);
        _il.Emit(OpCodes.Ldloc, f);
        _il.Emit(OpCodes.Ldloc, environment);
        FinishHostCall();
        _il.Emit(OpCodes.Br, end);
        _il.MarkLabel(isScript);
        CallUnknown(ins.A, f, environment);
        _il.MarkLabel(end);
    }

    private void LoadFunctionField(LocalBuilder function, string field)
    {
        _il.Emit(OpCodes.Ldloc, function);
        _il.Emit(OpCodes.Ldfld, typeof(RuntimeFunction).GetField(field)!);
    }

    private void FinishCall()
    {
        _il.Emit(OpCodes.Ldloc, _budget);
        LoadPointer(Function->Code + _position);
        Call(typeof(CompiledCode), nameof(CompiledCode.Call));
        CheckStatus(hasBegun: true);
    }

    private void FinishHostCall()
    {
        _il.Emit(OpCodes.Ldloc, _budget);
        LoadPointer(Function->Code + _position);
        Call(typeof(CompiledCode), nameof(CompiledCode.CallHost));
        CheckStatus(hasBegun: false);
    }

    /// <summary>
    /// Results go to the start of the frame, over the parameters, whose locals nobody reads any more; and those of an
    /// inlined function, to the caller's registers.
    /// </summary>
    private void Return(int index, int register)
    {
        if (_body == _root)
        {
            StoreResult(index, register);
        }
        else
        {
            Copy(_body.Window + index, register);
        }
    }

    private void StoreResult(int index, int register)
    {
        if (index == register && _registers.IsMemory(register))
        {
            return;
        }

        Kind kind = Resolve(Kind.Bits64, register);
        Load(register, kind);
        StoreInFrame(index, Keep(TypeOf(kind)), kind);
    }

    /// <summary>As if everything were read before writing anything.</summary>
    private void CopyRange(int to, int from, int count)
    {
        bool isUpwards = to < from;
        for (int i = 0; i < count; i++)
        {
            int offset = isUpwards ? i : count - 1 - i;
            Copy(to + offset, from + offset);
        }
    }

    // ---- Memory ----

    /// <summary>The address in a register plus an offset.</summary>
    private void LoadAddress(int register, int offset)
    {
        Load(register, Kind.I64);
        _il.Emit(OpCodes.Conv_U);
        AddOffset(offset);
    }

    private void AddOffset(int offset)
    {
        if (offset != 0)
        {
            _il.Emit(OpCodes.Ldc_I4, offset);
            _il.Emit(OpCodes.Add);
        }
    }

    private void StoreAddress(int register)
    {
        _il.Emit(OpCodes.Conv_U8);
        Store(register, Kind.I64);
    }

    /// <summary>Checks the index of an array element and puts its address on the stack.</summary>
    private void LoadElementAddress(Instruction ins, uint size, long offset)
    {
        LoadAddress(ins.B, 0);
        LocalBuilder array = Keep(typeof(byte*));
        Load(ins.C, Kind.I32);
        LocalBuilder index = Keep(typeof(int));
        _il.Emit(OpCodes.Ldloc, index);
        _il.Emit(OpCodes.Ldloc, array);
        AddOffset(LengthOffset);
        _il.Emit(OpCodes.Ldind_I4);
        _il.Emit(OpCodes.Bge_Un, Failure(Status.IndexOutOfRange));
        _il.Emit(OpCodes.Ldloc, array);
        AddElement(index, size, offset);
    }

    /// <summary>Adds the position of an element to the address in the stack.</summary>
    private void AddElement(LocalBuilder index, uint size, long offset)
    {
        _il.Emit(OpCodes.Ldloc, index);
        _il.Emit(OpCodes.Conv_U8);
        if (size != 1)
        {
            _il.Emit(OpCodes.Ldc_I8, (long)size);
            _il.Emit(OpCodes.Mul);
        }

        _il.Emit(OpCodes.Conv_U);
        _il.Emit(OpCodes.Add);
        if (offset != 0)
        {
            _il.Emit(OpCodes.Ldc_I8, offset);
            _il.Emit(OpCodes.Conv_U);
            _il.Emit(OpCodes.Add);
        }
    }

    private void Slice(Instruction ins)
    {
        Load(ins.C, Kind.I32);
        LocalBuilder start = Keep(typeof(int));
        Load(ins.C + 1, Kind.I32);
        LocalBuilder end = Keep(typeof(int), 1);
        _il.Emit(OpCodes.Ldloc, start);
        _il.Emit(OpCodes.Ldloc, end);
        _il.Emit(OpCodes.Bgt_Un, Failure(Status.IndexOutOfRange));
        _il.Emit(OpCodes.Ldloc, end);
        Load(ins.B + 1, Kind.I32);
        _il.Emit(OpCodes.Bgt_Un, Failure(Status.IndexOutOfRange));
        LoadAddress(ins.B, 0);
        AddElement(start, (uint)_body.Code[_position + 1].Bits, 0);
        StoreAddress(ins.A);
        _il.Emit(OpCodes.Ldloc, end);
        _il.Emit(OpCodes.Ldloc, start);
        _il.Emit(OpCodes.Sub);
        Store(ins.A + 1, Kind.I32);
    }

    private static uint SizeOf(OpCode op) => op switch
    {
        OpCode.LdElem8S or OpCode.LdElem8U or OpCode.StElem8 => 1,
        OpCode.LdElem16S or OpCode.LdElem16U or OpCode.StElem16 => 2,
        OpCode.LdElem32 or OpCode.StElem32 => 4,
        _ => 8,
    };

    /// <summary>Loads from the address in the stack to a register, as the instruction says.</summary>
    private void LoadMemory(int register, OpCode op)
    {
        Kind kind = Resolve(Shape.Of(op).Result, register);
        switch (op)
        {
            case OpCode.LdGlob8S or OpCode.LdFld8S or OpCode.LdElem8S or OpCode.LdInd8S: _il.Emit(OpCodes.Ldind_I1); break;
            case OpCode.LdGlob8U or OpCode.LdFld8U or OpCode.LdElem8U or OpCode.LdInd8U: _il.Emit(OpCodes.Ldind_U1); break;
            case OpCode.LdGlob16S or OpCode.LdFld16S or OpCode.LdElem16S or OpCode.LdInd16S: _il.Emit(OpCodes.Ldind_I2); break;
            case OpCode.LdGlob16U or OpCode.LdFld16U or OpCode.LdElem16U or OpCode.LdInd16U: _il.Emit(OpCodes.Ldind_U2); break;
            default: LoadIndirect(kind); break;
        }

        Store(register, kind);
    }

    /// <summary>Stores a register in the address in the stack, as the instruction says.</summary>
    private void StoreMemory(int register, OpCode op)
    {
        Kind kind = Resolve(Shape.Of(op).A, register);
        Load(register, kind);
        _il.Emit(op switch
        {
            OpCode.StGlob8 or OpCode.StFld8 or OpCode.StElem8 or OpCode.StInd8 => OpCodes.Stind_I1,
            OpCode.StGlob16 or OpCode.StFld16 or OpCode.StElem16 or OpCode.StInd16 => OpCodes.Stind_I2,
            _ => kind switch
            {
                Kind.I32 => OpCodes.Stind_I4,
                Kind.F32 => OpCodes.Stind_R4,
                Kind.F64 => OpCodes.Stind_R8,
                _ => OpCodes.Stind_I8,
            },
        });
    }

    // ---- References ----

    /// <summary>Puts the reference in the stack in an owned register and releases what it held.</summary>
    private void Own(int register, bool retain, bool isWeak)
    {
        LocalBuilder value = Keep(typeof(long));
        if (retain)
        {
            _il.Emit(OpCodes.Ldloc, value);
            Call(typeof(Heap), isWeak ? nameof(Heap.WeakRetain) : nameof(Heap.Retain));
        }

        Load(register, Kind.I64);
        LocalBuilder previous = Keep(typeof(long), 1);
        _il.Emit(OpCodes.Ldloc, value);
        Store(register, Kind.I64);
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldloc, previous);
        Call(typeof(Heap), isWeak ? nameof(Heap.WeakRelease) : nameof(Heap.Release));
    }

    /// <summary><see cref="Own"/> for a new object, or null if there was no memory for it.</summary>
    private void OwnNew(int register)
    {
        LocalBuilder value = Keep(typeof(long));
        _il.Emit(OpCodes.Ldloc, value);
        _il.Emit(OpCodes.Brfalse, Failure(Status.OutOfMemory));
        _il.Emit(OpCodes.Ldloc, value);
        Own(register, retain: false, isWeak: false);
    }

    /// <summary>Stores a register in the address in the stack, counting it, and releases what was there.</summary>
    private void StoreReference(int register, bool isWeak)
    {
        LocalBuilder slot = Keep(typeof(byte*));
        Load(register, Kind.I64);
        LocalBuilder value = Keep(typeof(long));
        _il.Emit(OpCodes.Ldloc, value);
        Call(typeof(Heap), isWeak ? nameof(Heap.WeakRetain) : nameof(Heap.Retain));
        _il.Emit(OpCodes.Ldloc, slot);
        _il.Emit(OpCodes.Ldind_I8);
        LocalBuilder previous = Keep(typeof(long), 1);
        _il.Emit(OpCodes.Ldloc, slot);
        _il.Emit(OpCodes.Ldloc, value);
        _il.Emit(OpCodes.Stind_I8);
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldloc, previous);
        Call(typeof(Heap), isWeak ? nameof(Heap.WeakRelease) : nameof(Heap.Release));
    }

    private void NewArray(Instruction ins, LocalBuilder type)
    {
        Load(ins.B, Kind.I32);
        LocalBuilder length = Keep(typeof(int));
        _il.Emit(OpCodes.Ldloc, length);
        _il.Emit(OpCodes.Ldc_I4_0);
        _il.Emit(OpCodes.Blt, Failure(Status.IndexOutOfRange));
        _il.Emit(OpCodes.Ldloc, _budget);
        _il.Emit(OpCodes.Ldloc, type);
        _il.Emit(OpCodes.Ldloc, length);
        Call(typeof(Operations), nameof(Operations.CostOf));
        _il.Emit(OpCodes.Sub);
        CheckBudget();
        _il.Emit(OpCodes.Ldarg_0);
        _il.Emit(OpCodes.Ldloc, type);
        _il.Emit(OpCodes.Ldloc, length);
        Call(typeof(Operations), nameof(Operations.NewArray));
        OwnNew(ins.A);
    }

    private void IsInstance(int register, Action loadType)
    {
        _il.Emit(OpCodes.Ldarg_0);
        Load(register, Kind.I64);
        loadType();
        Call(typeof(TypeSystem), nameof(TypeSystem.IsInstance));
    }

    private void CheckType(int register, Action loadType)
    {
        Label isRight = _il.DefineLabel();
        Load(register, Kind.I64);
        _il.Emit(OpCodes.Brfalse, isRight);
        IsInstance(register, loadType);
        _il.Emit(OpCodes.Brfalse, Failure(Status.InvalidCast));
        _il.MarkLabel(isRight);
    }

    private static InvalidOperationException Unexpected(OpCode op) => new($"{op} has no translation.");
}
