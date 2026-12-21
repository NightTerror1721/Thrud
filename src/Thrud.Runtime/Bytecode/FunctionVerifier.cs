using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Held = Thrud.Runtime.Bytecode.Verifier.Held;

namespace Thrud.Runtime.Bytecode;

/// <summary>
/// Verifies one function in two passes. The first one checks each instruction on its own. The second one
/// follows the paths of the code with what each register holds, until nothing changes.
/// </summary>
internal sealed class FunctionVerifier(Verifier.ModuleFacts module, FunctionDefinition function)
{
    /// <summary>Limits the memory that a hostile function can make the verifier use.</summary>
    private const long MaxStates = 64 * 1024 * 1024;

    private readonly Instruction[] _code = module.Module.CodeOf(function).ToArray();
    private readonly FrameLayout _frame = function.Frame;
    private readonly bool[] _isStart = new bool[function.CodeLength];

    /// <summary>What registers hold when reaching each jump target. The owned and memory areas are not used.</summary>
    private readonly Dictionary<int, Held[]> _targets = [];
    private readonly SortedSet<int> _pending = [];
    private Held[] _held = [];
    private int _position;

    private Instruction Current => _code[_position];

    public void Verify()
    {
        CheckInstructions();
        FollowPaths();
    }

    // ---- First pass ----

    private void CheckInstructions()
    {
        var jumps = new List<(int From, int To)>();
        OpCodeInfo info = default;
        for (_position = 0; _position < _code.Length; _position += info.Length)
        {
            Instruction ins = Current;
            Require(OpCodeInfo.IsDefined(ins.Op) && ins.Op != OpCode.Break, "unknown instruction");
            info = OpCodeInfo.Get(ins.Op);
            Require(_position + info.Length <= _code.Length, "the instruction is cut");
            _isStart[_position] = true;
            CheckOperand(info.A, info.Format == InstructionFormat.Ax ? ins.Bx : ins.A, ins);
            CheckOperand(info.B, info.IsWide ? ins.Bx : ins.B, ins);
            CheckOperand(info.C, ins.C, ins);
            foreach (int target in TargetsOf(ins, info))
            {
                jumps.Add((_position, target));
            }
        }

        Require(info.EndsBlock, "execution can go past the end of the function");
        foreach ((int from, int to) in jumps)
        {
            _position = from;
            Require((uint)to < (uint)_code.Length && _isStart[to], "jump to a place that is not an instruction");
            _targets[to] = [];
        }

        foreach (HandlerDefinition handler in function.Handlers)
        {
            Require(_isStart[handler.Target], "exception handler at a place that is not an instruction");
            _targets[handler.Target] = [];
        }

        Require((long)_targets.Count * _frame.Size <= MaxStates, "the function is too complex");
    }

    private void CheckOperand(Operand operand, int value, Instruction ins)
    {
        switch (operand)
        {
            case Operand.None or Operand.Imm or Operand.Bits32 or Operand.Int32 or Operand.Count or Operand.Jump
                or Operand.Slot or Operand.FieldOffset or Operand.PointerOffset:
                return;
            case Operand.Shift:
                Require(value < (ins.Op is OpCode.ShlK32 or OpCode.ShrSK32 or OpCode.ShrUK32 ? 32 : 64), "shift out of range");
                return;
            case Operand.JumpTable:
                CheckTable(value);
                return;
            case Operand.Constant:
                Require(value < module.Module.ConstantCount && ins.C * sizeof(ulong) <= module.Module.Constant(value).Length, "constant out of range");
                return;
            case Operand.Literal or Operand.Message:
                Require((uint)value < (uint)module.Module.Literals.Count, "string out of range");
                return;
            case Operand.Type:
                CheckType(value, ins.Op);
                return;
            case Operand.Function:
                Require((uint)value < (uint)module.Functions.Length, "function out of range");
                Require(
                    ins.Op != OpCode.Call || function.Flags.HasFlag(FunctionFlags.Coroutine)
                        || value >= module.Module.Functions.Count
                        || !module.Module.Functions[value].Flags.HasFlag(FunctionFlags.Coroutine),
                    "only a co fn can call another one");
                return;
            case Operand.HostImport:
                Require((uint)value < (uint)module.HostFunctions.Length, "host function out of range");
                return;
            case Operand.Intrinsic:
                Require((uint)value < (uint)Intrinsics.Count, "intrinsic out of range");
                return;
            case Operand.GlobalImport:
                Require((uint)value < (uint)module.GlobalImports, "imported global out of range");
                return;
            case Operand.GlobalOffset:
                CheckGlobal(value, ins.Op);
                return;
            case Operand.FrameOffset:
                Require((uint)value < (uint)_frame.MemoryBytes, "memory area offset out of range");
                return;
            default:
                CheckRegister(operand, value);
                return;
        }
    }

    private void CheckRegister(Operand operand, int register)
    {
        Require(register < _frame.Size, "register out of range");
        Require(register < _frame.FirstMemory || register >= _frame.FirstLocal, "the memory area is not made of registers");
        switch (operand)
        {
            case Operand.DstOwned:
                Require(IsStrong(register), $"r{register} is not an owned reference");
                break;
            case Operand.DstWeak:
                Require(IsWeak(register), $"r{register} is not an owned weak reference");
                break;
            case Operand.Dst or Operand.DstAny or Operand.DstRef or Operand.DstPtr
                or Operand.DstType or Operand.DstFunction or Operand.SrcDst:
                Require(!IsOwned(register), $"r{register} is owned: only reference instructions can write it");
                break;
            case Operand.DstView:
                Require(register + 1 < _frame.Size, "register out of range");
                Require(register + 1 < _frame.FirstMemory || register + 1 >= _frame.FirstLocal, "the memory area is not made of registers");
                Require(!IsOwned(register) && !IsOwned(register + 1), $"r{register} or r{register + 1} is owned: only reference instructions can write it");
                break;
            case Operand.View or Operand.Range:
                Require(register + 1 < _frame.Size, "register out of range");
                Require(register + 1 < _frame.FirstMemory || register + 1 >= _frame.FirstLocal, "the memory area is not made of registers");
                break;
            case Operand.Window:
                Require(register >= _frame.FirstLocal, "the call window must be after the owned registers");
                break;
            default:
                break;
        }
    }

    private void CheckTable(int constant)
    {
        Require((uint)constant < (uint)module.Module.ConstantCount, "jump table out of range");
        ReadOnlySpan<int> table = MemoryMarshal.Cast<byte, int>(module.Module.Constant(constant));
        Require(table.Length >= 2 && table[0] >= 0 && table[0] == table.Length - 2, "invalid jump table");
        foreach (int offset in table[1..])
        {
            Require(offset > 0, "a Switch cannot jump backwards");
        }
    }

    private void CheckType(int index, OpCode op)
    {
        Require((uint)index < (uint)module.Shapes.Length, "type out of range");
        if (module.Shapes[index] is { } shape)
        {
            Require(
                op switch
                {
                    OpCode.New => shape.Kind == TypeKind.Class && !shape.IsAbstract,
                    OpCode.NewArray => shape.Kind == TypeKind.Array,
                    OpCode.Box => shape.Kind == TypeKind.Boxed,
                    OpCode.CallIface or OpCode.IsIface => shape.Kind == TypeKind.Interface,
                    _ => true,
                },
                $"a type of kind {shape.Kind} is not valid here");
        }
    }

    private void CheckGlobal(int offset, OpCode op)
    {
        int size = SizeOfGlobal(op);
        Require(offset >= 0 && (long)offset + size <= module.Globals.Length && offset % size == 0, "global out of range");
        if (module.HasUnknownGlobals || op == OpCode.GlobPtr)
        {
            return;
        }

        bool isReference = op is OpCode.LdGlobRef or OpCode.LdGlobRefB or OpCode.StGlobRef;
        FieldKind? kind = module.Globals[offset];
        Require(
            kind is { } known && FieldKinds.SizeOf(known) == size && known != FieldKind.Weak && known == FieldKind.Ref == isReference,
            $"there is no such global at offset {offset}");
    }

    private static int SizeOfGlobal(OpCode op) => op switch
    {
        OpCode.GlobPtr or OpCode.LdGlob8S or OpCode.LdGlob8U or OpCode.StGlob8 => 1,
        OpCode.LdGlob16S or OpCode.LdGlob16U or OpCode.StGlob16 => 2,
        OpCode.LdGlob32 or OpCode.StGlob32 => 4,
        _ => 8,
    };

    private IEnumerable<int> TargetsOf(Instruction ins, OpCodeInfo info)
    {
        if (ins.Op == OpCode.Switch)
        {
            int[] table = MemoryMarshal.Cast<byte, int>(module.Module.Constant(ins.Bx)).ToArray();
            return table.Skip(1).Distinct().Select(offset => _position + offset);
        }

        int? jump = info.A == Operand.Jump || info.B == Operand.Jump ? ins.Bx
            : info.C == Operand.Jump ? (short)ins.C
            : null;

        // Wraps around instead of failing: the result is then out of range too.
        return jump is { } relative ? [unchecked(_position + relative)] : [];
    }

    // ---- Second pass ----

    private void FollowPaths()
    {
        _held = new Held[_frame.Size];
        Array.Fill(_held, Held.Nothing);
        ReadOnlySpan<RegisterKind> parameters = function.Signature.Parameters;
        for (int i = 0; i < parameters.Length; i++)
        {
            _held[i] = ToHeld(parameters[i], isCounted: false);
        }

        for (int i = _frame.FirstOwned; i < _frame.FirstLocal; i++)
        {
            _held[i] = IsStrong(i) ? Held.Ref : IsWeak(i) ? Held.Weak : Held.Nothing;
        }

        if (_targets.ContainsKey(0))
        {
            Reach(0, _held);
        }
        else
        {
            FollowBlock(0);
        }

        while (_pending.Count > 0)
        {
            int start = _pending.Min;
            _pending.Remove(start);
            _held = [.. _targets[start]];
            FollowBlock(start);
        }
    }

    private void FollowBlock(int start)
    {
        _position = start;
        while (true)
        {
            OpCodeInfo info = OpCodeInfo.Get(Current.Op);
            Step(Current, info);
            foreach (int target in TargetsOf(Current, info))
            {
                Reach(target, _held);
            }

            if (info.EndsBlock)
            {
                return;
            }

            _position += info.Length;
            if (_targets.ContainsKey(_position))
            {
                int next = _position;
                Reach(next, _held);
                return;
            }
        }
    }

    /// <summary>Joins what registers hold with what they held before at a target, and follows it again if it changed.</summary>
    private void Reach(int target, Held[] held)
    {
        Held[] known = _targets[target];
        if (known.Length == 0)
        {
            _targets[target] = [.. held];
            _pending.Add(target);
            return;
        }

        bool hasChanged = false;
        for (int i = 0; i < held.Length; i++)
        {
            Held joined = Join(known[i], held[i], i);
            hasChanged |= joined != known[i];
            known[i] = joined;
        }

        if (hasChanged)
        {
            _pending.Add(target);
        }
    }

    private Held Join(Held a, Held b, int register)
    {
        if (a == b)
        {
            return a;
        }

        (Held low, Held high) = a < b ? (a, b) : (b, a);
        Require(
            high is not (Held.CountedRef or Held.CountedWeak) || low is Held.Zero or Held.Anything,
            $"the reference in r{register} is released on one path only");
        bool isCounted = low is Held.CountedRef or Held.CountedWeak;
        Require(!isCounted, $"the reference in r{register} is released on one path only");
        return low switch
        {
            Held.Anything => high == Held.Nothing ? Held.Nothing : high == Held.Zero ? Held.Anything : high,
            Held.Zero => high,
            Held.Raw64 when high is Held.Scalar or Held.Function or Held.TypeHandle => high,
            _ => Held.Nothing,
        };
    }

    private void Step(Instruction ins, OpCodeInfo info)
    {
        if (CanFail(ins, info))
        {
            CheckNothingCounted();
            ReachHandlers(ins, info);
        }

        // Everything is read before anything is written.
        Read(info.A, ins.A, ins);
        if (!info.IsWide)
        {
            Read(info.B, ins.B, ins);
            Read(info.C, ins.C, ins);
        }

        switch (ins.Op)
        {
            case OpCode.Mov:
                Write(ins.A, Borrowed(_held[ins.B]));
                return;
            case OpCode.MovN:
            {
                Held[] values = [.. Range(ins.B, ins.C).Select(i => Borrowed(Use(i)))];
                WriteRange(ins.A, values);
                return;
            }
            case OpCode.ZeroN:
                WriteRange(ins.A, [.. Enumerable.Repeat(Held.Zero, ins.B)]);
                return;
            case OpCode.LoadConstN:
                WriteRange(ins.A, [.. Enumerable.Repeat(Held.Scalar, ins.C)]);
                return;
            case OpCode.LoadK32 or OpCode.LoadKS64 when ins.Bx == 0:
                Write(ins.A, Held.Zero);
                return;
            case OpCode.RefMove or OpCode.WeakMove:
                WriteIfNotOwned(ins.B, Held.Zero);
                return;
            case OpCode.RefTake:
                Require(IsOwned(ins.B), $"r{ins.B} is not owned");
                Write(ins.A, IsStrong(ins.B) ? Held.CountedRef : Held.CountedWeak);
                return;
            case OpCode.RefRelease or OpCode.WeakRelease or OpCode.Throw or OpCode.Rethrow:
                WriteIfNotOwned(ins.A, Held.Zero);
                return;
            case OpCode.Ret or OpCode.Ret1 or OpCode.Ret0:
                Return(ins);
                return;
            case OpCode.Call:
                CallKnown(ins.A, module.Functions[ins.Bx], clobbersAll: true);
                return;
            case OpCode.CallHost:
                CallKnown(ins.A, module.HostFunctions[ins.Bx], clobbersAll: false);
                return;
            case OpCode.CallIntrinsic:
                CallKnown(ins.A, Intrinsics.SignatureOf(ins.Bx), clobbersAll: false);
                return;
            case OpCode.CallVirt or OpCode.CallIface:
                RequireHeld(ins.A, Held.Ref);
                Clobber(ins.A, Held.Anything);
                return;
            case OpCode.CallFunc:
                Clobber(ins.A, Held.Anything);
                return;
            case OpCode.CoCreate:
                foreach (int i in Range(ins.B + 2, ins.C))
                {
                    Use(i);
                }

                return;
            case OpCode.CoResume:
                foreach (int i in Range(ins.A, ins.C))
                {
                    Use(i);
                }

                Clobber(ins.A, Held.Anything);
                Write(ins.A, Held.Scalar);
                return;
            case OpCode.Yield:
                Require(function.Flags.HasFlag(FunctionFlags.Coroutine), "Yield outside a co fn");
                Require(ins.A >= _frame.FirstLocal, "the values of Yield must be after the owned registers");
                Clobber(ins.A, Held.Anything);
                return;
            case OpCode.Box:
                CheckBoxed(ins);
                return;
            default:
                Write(info.A, ins.A, ins);
                return;
        }
    }

    /// <summary>Checks that a register holds what an operand reads.</summary>
    private void Read(Operand operand, int register, Instruction ins)
    {
        switch (operand)
        {
            case Operand.Src when StoresBits(ins.Op) && register == ins.A:
                // Function values are stored with the same instructions as 64-bit numbers.
                Require(_held[register] is < Held.Pointer, $"r{register} does not hold a value that can be stored as bits");
                break;
            case Operand.Src when ins.Op is OpCode.Eq64 or OpCode.Ne64 or OpCode.JmpEq64 or OpCode.JmpNe64 && _held[register] == Held.Function:
                // Two function values are the same when their descriptors are: comparing pointers reads nothing.
                break;
            case Operand.Src or Operand.SrcDst:
                RequireHeld(register, Held.Scalar);
                break;
            case Operand.Any when ins.Op is OpCode.Ret or OpCode.Ret1 or OpCode.Yield or OpCode.MovN or OpCode.Box:
                // They read several registers, or nothing at all.
                break;
            case Operand.Any:
                Use(register);
                break;
            case Operand.Ref:
                RequireHeld(register, Held.Ref);
                break;
            case Operand.Weak:
                RequireHeld(register, Held.Weak);
                break;
            case Operand.Owned when ins.Op != OpCode.RefTake:
            case Operand.Movable:
                Require(
                    IsStrong(register) || _held[register] is Held.CountedRef or Held.Anything,
                    $"r{register} does not hold a counted reference");
                break;
            case Operand.OwnedWeak or Operand.MovableWeak:
                Require(
                    IsWeak(register) || _held[register] is Held.CountedWeak or Held.Anything,
                    $"r{register} does not hold a counted weak reference");
                break;
            case Operand.Ptr:
                RequireHeld(register, Held.Pointer);
                break;
            case Operand.TypeHandle:
                RequireHeld(register, Held.TypeHandle);
                break;
            case Operand.FunctionValue:
                RequireHeld(register, Held.Function);
                RequireHeld(Next(register), Held.Ref);
                break;
            case Operand.View:
                RequireHeld(register, Held.Pointer);
                RequireHeld(Next(register), Held.Scalar);
                break;
            case Operand.Range:
                RequireHeld(register, Held.Scalar);
                RequireHeld(Next(register), Held.Scalar);
                break;
            default:
                break;
        }
    }

    private void Write(Operand operand, int register, Instruction ins)
    {
        Held? held = operand switch
        {
            Operand.Dst => ins.Op switch
            {
                OpCode.LdFld64 or OpCode.LdElem64 or OpCode.LdInd64 => Held.Raw64,
                OpCode.LdGlob64 when !module.HasUnknownGlobals => module.Globals[ins.Bx] switch
                {
                    FieldKind.Function => Held.Function,
                    _ => Held.Scalar,
                },
                OpCode.LdGlob64 => Held.Raw64,
                _ => Held.Scalar,
            },
            Operand.SrcDst => Held.Scalar,
            Operand.DstRef => Held.Ref,
            Operand.DstPtr => Held.Pointer,
            Operand.DstType => Held.TypeHandle,
            Operand.DstFunction => Held.Function,
            _ => null,
        };
        if (operand == Operand.DstView)
        {
            Write(register, Held.Pointer);
            Write(register + 1, Held.Scalar);
            return;
        }

        if (held is { } value)
        {
            Write(register, value);
        }
    }

    private void CallKnown(int window, Signature signature, bool clobbersAll)
    {
        for (int i = 0; i < signature.Parameters.Length; i++)
        {
            RequireHeld(InFrame(window + i), ToHeld(signature.Parameters[i], isCounted: false));
        }

        if (clobbersAll)
        {
            Clobber(window, Held.Nothing);
        }
        else
        {
            WriteRange(window, [.. Enumerable.Repeat(Held.Nothing, signature.Parameters.Length)]);
        }

        for (int i = 0; i < signature.Results.Length; i++)
        {
            Write(InFrame(window + i), ToHeld(signature.Results[i], isCounted: true));
        }
    }

    private void Return(Instruction ins)
    {
        int first = ins.Op == OpCode.Ret0 ? 0 : ins.A;
        int count = ins.Op switch { OpCode.Ret0 => 0, OpCode.Ret1 => 1, _ => ins.B };
        ReadOnlySpan<RegisterKind> results = function.Signature.Results;
        Require(count == results.Length, $"the function returns {results.Length} registers, not {count}");
        for (int i = 0; i < count; i++)
        {
            int register = InFrame(first + i);
            Held expected = ToHeld(results[i], isCounted: true);
            if (expected is Held.CountedRef or Held.CountedWeak)
            {
                Require(
                    !IsOwned(register) && _held[register] <= Held.Zero || _held[register] == expected,
                    $"the reference returned in r{register} does not carry a count");
                Write(register, Held.Zero);
            }
            else
            {
                RequireHeld(register, expected);
            }
        }

        CheckNothingCounted();
    }

    private void CheckBoxed(Instruction ins)
    {
        if (module.Shapes[ins.C]?.Fields is not { } fields)
        {
            return;
        }

        for (int i = 0; i < fields.Length; i++)
        {
            int register = InFrame(ins.B + i);
            Held expected = fields[i].Kind switch
            {
                FieldKind.Ref => Held.Ref,
                FieldKind.Weak => Held.Weak,
                FieldKind.Function => Held.Function,
                _ => Held.Scalar,
            };
            RequireHeld(register, expected);
        }
    }

    /// <summary>Whether an instruction can end in an error, and so leave the function or reach a handler.</summary>
    private static bool CanFail(Instruction ins, OpCodeInfo info) => ins.Op switch
    {
        OpCode.Throw or OpCode.Rethrow or OpCode.Panic or OpCode.Yield or OpCode.CoCreate or OpCode.CheckNotNull
            or OpCode.CheckChar or OpCode.CheckType or OpCode.CheckTypeDyn or OpCode.New or OpCode.NewArray or OpCode.NewDyn
            or OpCode.NewArrayDyn or OpCode.Box or OpCode.ViewPtr or OpCode.ViewSlice or OpCode.ElemPtr
            or (>= OpCode.LdElem8S and <= OpCode.StElemRef)
            or OpCode.DivS8 or OpCode.DivS16 or OpCode.DivS32 or OpCode.DivU32 or OpCode.RemS32 or OpCode.RemU32
            or OpCode.DivS64 or OpCode.DivU64 or OpCode.RemS64 or OpCode.RemU64
            or (>= OpCode.AddChkS32 and <= OpCode.ConvChkF64ToU64) => true,
        _ => info.A == Operand.Window
            || ((info.A == Operand.Jump || info.B == Operand.Jump) && ins.Bx <= 0)
            || (info.C == Operand.Jump && (short)ins.C <= 0),
    };

    /// <summary>An error now would lose a count that only a register outside the owned area knows about.</summary>
    private void CheckNothingCounted()
    {
        // Throw takes its exception from such a register only if a call has just returned it.
        bool isThrow = Current.Op is OpCode.Throw or OpCode.Rethrow;
        for (int i = 0; i < _held.Length; i++)
        {
            Require(
                _held[i] is not (Held.CountedRef or Held.CountedWeak) || (isThrow && i == Current.A),
                $"the reference in r{i} must be moved or released first");
        }
    }

    private void ReachHandlers(Instruction ins, OpCodeInfo info)
    {
        Held[]? state = null;
        foreach (HandlerDefinition handler in function.Handlers)
        {
            if (_position < handler.Start || _position >= handler.End)
            {
                continue;
            }

            if (state is null)
            {
                state = [.. _held];
                if (info.A == Operand.Window || ins.Op == OpCode.Yield)
                {
                    state.AsSpan(ins.A).Fill(Held.Nothing);
                }
                else if (ins.Op is OpCode.Throw or OpCode.Rethrow && !IsOwned(ins.A))
                {
                    state[ins.A] = Held.Zero;
                }
            }

            Reach(handler.Target, state);
        }
    }

    // ---- Registers ----

    private bool IsStrong(int register) => register >= _frame.FirstOwned && register < _frame.FirstWeak;

    private bool IsWeak(int register) => register >= _frame.FirstWeak && register < _frame.FirstMemory;

    private bool IsOwned(int register) => register >= _frame.FirstOwned && register < _frame.FirstLocal;

    private int InFrame(int register)
    {
        Require(register < _frame.Size, "register out of range");
        return register;
    }

    private int Next(int register) => InFrame(register + 1);

    private IEnumerable<int> Range(int first, int count)
    {
        Require(first + count <= _frame.Size, "registers out of range");
        return Enumerable.Range(first, count);
    }

    private Held Use(int register)
    {
        Require(_held[register] != Held.Nothing, $"r{register} is read before it has a value");
        return _held[register];
    }

    private void RequireHeld(int register, Held expected)
    {
        Held held = _held[register];
        bool isValid = held == expected || held switch
        {
            Held.Anything or Held.Zero => true,
            Held.Raw64 => expected is Held.Scalar or Held.Function or Held.TypeHandle,
            Held.CountedRef => expected == Held.Ref,
            Held.CountedWeak => expected == Held.Weak,
            _ => false,
        };
        Require(isValid, held == Held.Nothing
            ? $"r{register} is read before it has a value"
            : $"r{register} holds {held}, not {expected}");
    }

    private void Write(int register, Held held)
    {
        Require(!IsOwned(register), $"r{register} is owned: only reference instructions can write it");
        Require(
            _held[register] is not (Held.CountedRef or Held.CountedWeak) || Current.Op is OpCode.Ret or OpCode.Ret1
                || held == Held.Zero && Current.Op is OpCode.RefMove or OpCode.WeakMove or OpCode.RefRelease or OpCode.WeakRelease or OpCode.Throw or OpCode.Rethrow,
            $"the reference in r{register} is overwritten");
        _held[register] = held;
    }

    private void WriteIfNotOwned(int register, Held held)
    {
        if (!IsOwned(register))
        {
            Write(register, held);
        }
    }

    private void WriteRange(int first, Held[] held)
    {
        foreach (int register in Range(first, held.Length))
        {
            Write(register, held[register - first]);
        }
    }

    /// <summary>The frame of the function called starts at a register, so it overwrites all the following ones.</summary>
    private void Clobber(int first, Held held) => _held.AsSpan(first).Fill(held);

    private static bool StoresBits(OpCode op) => op is OpCode.StFld64 or OpCode.StElem64 or OpCode.StInd64 or OpCode.StGlob64;

    private static Held Borrowed(Held held) => held switch
    {
        Held.CountedRef => Held.Ref,
        Held.CountedWeak => Held.Weak,
        _ => held,
    };

    private static Held ToHeld(RegisterKind kind, bool isCounted) => kind switch
    {
        RegisterKind.Ref => isCounted ? Held.CountedRef : Held.Ref,
        RegisterKind.Weak => isCounted ? Held.CountedWeak : Held.Weak,
        RegisterKind.Pointer => Held.Pointer,
        RegisterKind.Function => Held.Function,
        RegisterKind.TypeHandle => Held.TypeHandle,
        _ => Held.Scalar,
    };

    private void Require([DoesNotReturnIf(false)] bool condition, string problem)
    {
        if (!condition)
        {
            int line = 0;
            foreach (LineEntry entry in function.Lines)
            {
                line = entry.Instruction <= _position ? entry.Line : line;
            }

            string place = line > 0 ? $"line {line}" : $"instruction {_position}";
            throw new InvalidModuleException($"'{module.Module.Name}.{function.Name}', {place}: {problem}.");
        }
    }
}
