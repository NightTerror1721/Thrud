using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using Held = Thrud.Runtime.Bytecode.Verifier.Held;

namespace Thrud.Runtime.Bytecode;

/// <summary>
/// Verifies functions in two passes. The first one checks each instruction on its own. The second one
/// follows the paths of the code with what each register holds, until nothing changes.
/// </summary>
/// <remarks>
/// This runs every time a module is loaded, so one object verifies all the functions of a module with the same
/// buffers, and the text of an error is written only when there is one.
/// </remarks>
internal sealed unsafe class FunctionVerifier(Verifier.ModuleFacts module)
{
    /// <summary>Limits the memory that a hostile function can make the verifier use.</summary>
    private const long MaxStates = 64 * 1024 * 1024;

    // What _marks says of a word of the code. A jump target has its number instead, from 0 in the order of the code.
    private const int NotAnInstruction = -1;
    private const int Start = -2;
    private const int Target = -3;

    private FunctionDefinition _function = null!;
    private Instruction* _code;
    private int _length;
    private int _position;

    // The limits of the areas of the frame.
    private int _firstOwned;
    private int _firstWeak;
    private int _firstMemory;
    private int _firstLocal;
    private int _size;

    private int[] _marks = [];

    /// <summary>Where each jump target is.</summary>
    private int[] _positions = [];
    private int _targetCount;

    /// <summary>What registers hold when reaching each jump target, one frame after another.</summary>
    private Held[] _states = [];
    private bool[] _isReached = [];

    /// <summary>One bit for each target that must be followed, and the first word that can have any.</summary>
    private ulong[] _pending = [];
    private int _firstPending;

    /// <summary>What registers hold now, and a copy for the instructions that need one.</summary>
    private Held[] _held = [];
    private Held[] _copy = [];

    private Instruction Current => _code[_position];

    /// <summary>What the registers of the function hold.</summary>
    private Span<Held> Frame => _held.AsSpan(0, _size);

    public void Verify(FunctionDefinition function)
    {
        _function = function;
        _code = module.Module.CodePointer + function.CodeOffset;
        _length = function.CodeLength;
        FrameLayout frame = function.Frame;
        _firstOwned = frame.FirstOwned;
        _firstWeak = frame.FirstWeak;
        _firstMemory = frame.FirstMemory;
        _firstLocal = frame.FirstLocal;
        _size = frame.Size;
        CheckInstructions();
        FindTargets();
        FollowPaths();
    }

    // ---- First pass ----

    private void CheckInstructions()
    {
        Reserve(ref _marks, _length);
        _marks.AsSpan(0, _length).Fill(NotAnInstruction);
        OpCodeInfo info = default;
        for (_position = 0; _position < _length; _position += info.Length)
        {
            Instruction ins = Current;
            Require(OpCodeInfo.IsDefined(ins.Op) && ins.Op != OpCode.Break, "unknown instruction");
            info = OpCodeInfo.Get(ins.Op);
            Require(_position + info.Length <= _length, "the instruction is cut");
            _marks[_position] = Start;
            CheckOperand(info.A, info.Format == InstructionFormat.Ax ? ins.Bx : ins.A, ins);
            CheckOperand(info.B, info.IsWide ? ins.Bx : ins.B, ins);
            CheckOperand(info.C, ins.C, ins);
        }

        Require(info.EndsBlock, "execution can go past the end of the function");
    }

    /// <summary>Checks where jumps and handlers go, and gives each place a number.</summary>
    private void FindTargets()
    {
        OpCodeInfo info;
        int offset = 0;
        for (_position = 0; _position < _length; _position += info.Length)
        {
            info = OpCodeInfo.Get(Current.Op);
            foreach (int jump in OffsetsOf(Current, info, ref offset))
            {
                // Wraps around instead of failing: the result is then out of range too.
                int target = unchecked(_position + jump);
                Require((uint)target < (uint)_length && _marks[target] != NotAnInstruction, "jump to a place that is not an instruction");
                _marks[target] = Target;
            }
        }

        foreach (HandlerDefinition handler in _function.Handlers)
        {
            _position = handler.Start;
            Require(_marks[handler.Target] != NotAnInstruction, "exception handler at a place that is not an instruction");
            _marks[handler.Target] = Target;
        }

        _targetCount = _marks.AsSpan(0, _length).Count(Target);
        Reserve(ref _positions, _targetCount);
        for (int i = 0, target = 0; target < _targetCount; i++)
        {
            if (_marks[i] == Target)
            {
                _positions[target] = i;
                _marks[i] = target++;
            }
        }

        Require((long)_targetCount * _size <= MaxStates, "the function is too complex");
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
                    ins.Op != OpCode.Call || _function.Flags.HasFlag(FunctionFlags.Coroutine)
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
                Require((uint)value < (uint)_function.Frame.MemoryBytes, "memory area offset out of range");
                return;
            default:
                CheckRegister(operand, value);
                return;
        }
    }

    private void CheckRegister(Operand operand, int register)
    {
        Require(register < _size, "register out of range");
        Require(register < _firstMemory || register >= _firstLocal, "the memory area is not made of registers");
        switch (operand)
        {
            case Operand.DstOwned:
                if (!IsStrong(register))
                {
                    throw Problem($"r{register} is not an owned reference");
                }

                break;
            case Operand.DstWeak:
                if (!IsWeak(register))
                {
                    throw Problem($"r{register} is not an owned weak reference");
                }

                break;
            case Operand.Dst or Operand.DstAny or Operand.DstRef or Operand.DstPtr
                or Operand.DstType or Operand.DstFunction or Operand.SrcDst:
                CheckNotOwned(register);
                break;
            case Operand.DstView:
                Require(register + 1 < _size, "register out of range");
                Require(register + 1 < _firstMemory || register + 1 >= _firstLocal, "the memory area is not made of registers");
                if (IsOwned(register) || IsOwned(register + 1))
                {
                    throw Problem($"r{register} or r{register + 1} is owned: only reference instructions can write it");
                }

                break;
            case Operand.View or Operand.Range:
                Require(register + 1 < _size, "register out of range");
                Require(register + 1 < _firstMemory || register + 1 >= _firstLocal, "the memory area is not made of registers");
                break;
            case Operand.Window:
                Require(register >= _firstLocal, "the call window must be after the owned registers");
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
        if (module.Shapes[index] is not { } shape)
        {
            return;
        }

        bool isRight = op switch
        {
            OpCode.New => shape.Kind == TypeKind.Class && !shape.IsAbstract,
            OpCode.NewArray => shape.Kind == TypeKind.Array,
            OpCode.Box => shape.Kind == TypeKind.Boxed,
            OpCode.CallIface or OpCode.IsIface => shape.Kind == TypeKind.Interface,
            _ => true,
        };
        if (!isRight)
        {
            throw Problem($"a type of kind {shape.Kind} is not valid here");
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
        bool isRight = kind is { } known && FieldKinds.SizeOf(known) == size && known != FieldKind.Weak
            && known == FieldKind.Ref == isReference;
        if (!isRight)
        {
            throw Problem($"there is no such global at offset {offset}");
        }
    }

    private static int SizeOfGlobal(OpCode op) => op switch
    {
        OpCode.GlobPtr or OpCode.LdGlob8S or OpCode.LdGlob8U or OpCode.StGlob8 => 1,
        OpCode.LdGlob16S or OpCode.LdGlob16U or OpCode.StGlob16 => 2,
        OpCode.LdGlob32 or OpCode.StGlob32 => 4,
        _ => 8,
    };

    /// <summary>How far the jumps of an instruction go.</summary>
    /// <param name="single">Where to put the only one, if there is one.</param>
    private ReadOnlySpan<int> OffsetsOf(Instruction ins, OpCodeInfo info, ref int single)
    {
        if (info.A == Operand.Jump || info.B == Operand.Jump)
        {
            single = ins.Bx;
        }
        else if (info.C == Operand.Jump)
        {
            single = (short)ins.C;
        }
        else
        {
            return ins.Op == OpCode.Switch ? MemoryMarshal.Cast<byte, int>(module.Module.Constant(ins.Bx))[1..] : [];
        }

        return new ReadOnlySpan<int>(ref single);
    }

    // ---- Second pass ----

    private void FollowPaths()
    {
        Reserve(ref _held, _size);
        Reserve(ref _copy, _size);
        Reserve(ref _states, _targetCount * _size);
        Reserve(ref _isReached, _targetCount);
        Reserve(ref _pending, (_targetCount + 63) / 64);
        _isReached.AsSpan(0, _targetCount).Clear();
        _pending.AsSpan(0, (_targetCount + 63) / 64).Clear();
        _firstPending = 0;

        Frame.Fill(Held.Nothing);
        ReadOnlySpan<RegisterKind> parameters = _function.Signature.Parameters;
        for (int i = 0; i < parameters.Length; i++)
        {
            _held[i] = ToHeld(parameters[i], isCounted: false);
        }

        _held.AsSpan(_firstOwned.._firstWeak).Fill(Held.Ref);
        _held.AsSpan(_firstWeak.._firstMemory).Fill(Held.Weak);
        _position = 0;
        if (_marks[0] >= 0)
        {
            Reach(0, Frame);
        }
        else
        {
            FollowBlock();
        }

        // In the order of the code, which is the one that repeats less.
        int words = (_targetCount + 63) / 64;
        while (_firstPending < words)
        {
            ref ulong pending = ref _pending[_firstPending];
            if (pending == 0)
            {
                _firstPending++;
                continue;
            }

            int target = (_firstPending * 64) + BitOperations.TrailingZeroCount(pending);
            pending &= pending - 1;
            _position = _positions[target];
            StateOf(target).CopyTo(_held);
            FollowBlock();
        }
    }

    /// <summary>Follows the code from the current position to the next jump target or the end of the block.</summary>
    private void FollowBlock()
    {
        int offset = 0;
        while (true)
        {
            Instruction ins = Current;
            OpCodeInfo info = OpCodeInfo.Get(ins.Op);
            Step(ins, info);
            foreach (int jump in OffsetsOf(ins, info, ref offset))
            {
                Reach(_position + jump, Frame);
            }

            if (info.EndsBlock)
            {
                return;
            }

            _position += info.Length;
            if (_marks[_position] >= 0)
            {
                Reach(_position, Frame);
                return;
            }
        }
    }

    private Span<Held> StateOf(int target) => _states.AsSpan(target * _size, _size);

    /// <summary>Joins what registers hold with what they held before at a target, and follows it again if it changed.</summary>
    private void Reach(int position, ReadOnlySpan<Held> held)
    {
        int target = _marks[position];
        Span<Held> known = StateOf(target);
        if (!_isReached[target])
        {
            _isReached[target] = true;
            held.CopyTo(known);
        }
        else if (MemoryMarshal.AsBytes(held).SequenceEqual(MemoryMarshal.AsBytes(known)))
        {
            return;
        }
        else
        {
            bool hasChanged = false;
            for (int i = 0; i < known.Length; i++)
            {
                Held joined = Join(known[i], held[i], i);
                hasChanged |= joined != known[i];
                known[i] = joined;
            }

            if (!hasChanged)
            {
                return;
            }
        }

        _pending[target / 64] |= 1ul << (target % 64);
        _firstPending = Math.Min(_firstPending, target / 64);
    }

    private Held Join(Held a, Held b, int register)
    {
        if (a == b)
        {
            return a;
        }

        (Held low, Held high) = a < b ? (a, b) : (b, a);
        if ((high is Held.CountedRef or Held.CountedWeak && low is not (Held.Zero or Held.Anything))
            || low is Held.CountedRef or Held.CountedWeak)
        {
            throw Problem($"the reference in r{register} is released on one path only");
        }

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
                CheckRange(ins.B, ins.C);
                for (int i = 0; i < ins.C; i++)
                {
                    _copy[i] = Borrowed(Use(ins.B + i));
                }

                CheckRange(ins.A, ins.C);
                for (int i = 0; i < ins.C; i++)
                {
                    Write(ins.A + i, _copy[i]);
                }

                return;
            }
            case OpCode.ZeroN:
                WriteRange(ins.A, ins.B, Held.Zero);
                return;
            case OpCode.LoadConstN:
                WriteRange(ins.A, ins.C, Held.Scalar);
                return;
            case OpCode.LoadK32 or OpCode.LoadKS64 when ins.Bx == 0:
                Write(ins.A, Held.Zero);
                return;
            case OpCode.RefMove or OpCode.WeakMove:
                WriteIfNotOwned(ins.B, Held.Zero);
                return;
            case OpCode.RefTake:
                if (!IsOwned(ins.B))
                {
                    throw Problem($"r{ins.B} is not owned");
                }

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
                UseRange(ins.B + 2, ins.C);
                return;
            case OpCode.CoResume:
                UseRange(ins.A, ins.C);
                Clobber(ins.A, Held.Anything);
                Write(ins.A, Held.Scalar);
                return;
            case OpCode.Yield:
                Require(_function.Flags.HasFlag(FunctionFlags.Coroutine), "Yield outside a co fn");
                Require(ins.A >= _firstLocal, "the values of Yield must be after the owned registers");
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
                if (_held[register] >= Held.Pointer)
                {
                    throw Problem($"r{register} does not hold a value that can be stored as bits");
                }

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
                if (!IsStrong(register) && _held[register] is not (Held.CountedRef or Held.Anything))
                {
                    throw Problem($"r{register} does not hold a counted reference");
                }

                break;
            case Operand.OwnedWeak or Operand.MovableWeak:
                if (!IsWeak(register) && _held[register] is not (Held.CountedWeak or Held.Anything))
                {
                    throw Problem($"r{register} does not hold a counted weak reference");
                }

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
            WriteRange(window, signature.Parameters.Length, Held.Nothing);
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
        ReadOnlySpan<RegisterKind> results = _function.Signature.Results;
        if (count != results.Length)
        {
            throw Problem($"the function returns {results.Length} registers, not {count}");
        }

        for (int i = 0; i < count; i++)
        {
            int register = InFrame(first + i);
            Held expected = ToHeld(results[i], isCounted: true);
            if (expected is Held.CountedRef or Held.CountedWeak)
            {
                if (_held[register] != expected && (IsOwned(register) || _held[register] > Held.Zero))
                {
                    throw Problem($"the reference returned in r{register} does not carry a count");
                }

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
        ReadOnlySpan<byte> held = MemoryMarshal.AsBytes(Frame);
        int register = held.IndexOfAnyInRange((byte)Held.CountedRef, (byte)Held.CountedWeak);
        if (Current.Op == OpCode.Yield)
        {
            CheckYielded(held);
            return;
        }

        if (register >= 0 && Current.Op is OpCode.Throw or OpCode.Rethrow && register == Current.A)
        {
            // Throw takes its exception from such a register only if a call has just returned it.
            int next = held[(register + 1)..].IndexOfAnyInRange((byte)Held.CountedRef, (byte)Held.CountedWeak);
            register = next < 0 ? -1 : register + 1 + next;
        }

        if (register >= 0)
        {
            throw Problem($"the reference in r{register} must be moved or released first");
        }
    }

    /// <summary>
    /// The references that a Yield gives away are counted, and its C says which they are, one bit for each of the first
    /// 16 values: if it cannot suspend, it releases them.
    /// </summary>
    private void CheckYielded(ReadOnlySpan<byte> held)
    {
        Instruction ins = Current;
        for (int i = 0; i < 16; i++)
        {
            if ((ins.C >> i & 1) != 0 && (i >= ins.B || (Held)held[InFrame(ins.A + i)] != Held.CountedRef))
            {
                throw Problem($"value {i} of Yield is not a counted reference");
            }
        }

        for (int register = 0; register < held.Length; register++)
        {
            int value = register - ins.A;
            if ((Held)held[register] is Held.CountedRef or Held.CountedWeak && (value is < 0 or >= 16 || (ins.C >> value & 1) == 0))
            {
                throw Problem($"the reference in r{register} must be moved or released first");
            }
        }
    }

    private void ReachHandlers(Instruction ins, OpCodeInfo info)
    {
        Span<Held> state = default;
        foreach (HandlerDefinition handler in _function.Handlers)
        {
            if (_position < handler.Start || _position >= handler.End)
            {
                continue;
            }

            if (state.IsEmpty)
            {
                state = _copy.AsSpan(0, _size);
                Frame.CopyTo(state);
                if (info.A == Operand.Window || ins.Op == OpCode.Yield)
                {
                    state[ins.A..].Fill(Held.Nothing);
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

    private bool IsStrong(int register) => register >= _firstOwned && register < _firstWeak;

    private bool IsWeak(int register) => register >= _firstWeak && register < _firstMemory;

    private bool IsOwned(int register) => register >= _firstOwned && register < _firstLocal;

    private int InFrame(int register)
    {
        Require(register < _size, "register out of range");
        return register;
    }

    private int Next(int register) => InFrame(register + 1);

    private void CheckRange(int first, int count) => Require(first + count <= _size, "registers out of range");

    private void CheckNotOwned(int register)
    {
        if (IsOwned(register))
        {
            throw Problem($"r{register} is owned: only reference instructions can write it");
        }
    }

    private void UseRange(int first, int count)
    {
        CheckRange(first, count);
        for (int i = 0; i < count; i++)
        {
            Use(first + i);
        }
    }

    private Held Use(int register)
    {
        Held held = _held[register];
        return held != Held.Nothing ? held : throw Problem($"r{register} is read before it has a value");
    }

    private void RequireHeld(int register, Held expected)
    {
        Held held = _held[register];
        if (held == expected)
        {
            return;
        }

        bool isValid = held switch
        {
            Held.Anything or Held.Zero => true,
            Held.Raw64 => expected is Held.Scalar or Held.Function or Held.TypeHandle,
            Held.CountedRef => expected == Held.Ref,
            Held.CountedWeak => expected == Held.Weak,
            _ => false,
        };
        if (!isValid)
        {
            throw Problem(held == Held.Nothing
                ? $"r{register} is read before it has a value"
                : $"r{register} holds {held}, not {expected}");
        }
    }

    private void Write(int register, Held held)
    {
        CheckNotOwned(register);
        if (_held[register] is Held.CountedRef or Held.CountedWeak && !CanOverwrite(held))
        {
            throw Problem($"the reference in r{register} is overwritten");
        }

        _held[register] = held;
    }

    /// <summary>Whether the current instruction takes the count of the register that it writes.</summary>
    private bool CanOverwrite(Held held) => Current.Op is OpCode.Ret or OpCode.Ret1
        || (held == Held.Zero && Current.Op is OpCode.RefMove or OpCode.WeakMove or OpCode.RefRelease or OpCode.WeakRelease
            or OpCode.Throw or OpCode.Rethrow);

    private void WriteIfNotOwned(int register, Held held)
    {
        if (!IsOwned(register))
        {
            Write(register, held);
        }
    }

    private void WriteRange(int first, int count, Held held)
    {
        CheckRange(first, count);
        for (int i = 0; i < count; i++)
        {
            Write(first + i, held);
        }
    }

    /// <summary>The frame of the function called starts at a register, so it overwrites all the following ones.</summary>
    private void Clobber(int first, Held held) => Frame[first..].Fill(held);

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

    /// <summary>Makes room in a buffer, whose contents do not matter.</summary>
    private static void Reserve<T>(ref T[] buffer, int length)
    {
        if (buffer.Length < length)
        {
            buffer = GC.AllocateUninitializedArray<T>((int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(length, 64)));
        }
    }

    private void Require([DoesNotReturnIf(false)] bool condition, string problem)
    {
        if (!condition)
        {
            throw Problem(problem);
        }
    }

    private InvalidModuleException Problem(string problem)
    {
        int line = 0;
        foreach (LineEntry entry in _function.Lines)
        {
            line = entry.Instruction <= _position ? entry.Line : line;
        }

        string place = line > 0 ? $"line {line}" : $"instruction {_position}";
        return new InvalidModuleException($"'{module.Module.Name}.{_function.Name}', {place}: {problem}.");
    }
}
