using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

namespace Thrud.Jit;

/// <summary>Where each register of a function lives in the compiled code.</summary>
/// <remarks>
/// <para>
/// Most registers are IL locals. One that the bytecode reads with several types gets a local of each, and every
/// write updates all of them: the JIT deletes the ones that nobody reads later, which is the same analysis that
/// finding the right type here would need.
/// </para>
/// <para>
/// The registers through which calls pass values stay in the frame, in memory, and so do those that an instruction
/// reads as a block. Owned registers are in both places: compiled code reads the local, and the unwinder the frame.
/// </para>
/// </remarks>
internal sealed unsafe class RegisterMap
{
    private readonly bool[] _isMemory;
    private readonly bool[] _isOwned;
    private readonly byte[] _kinds;

    // Whether something copies the register without a type, and whether its upper half can be other than zero.
    private readonly bool[] _isCopied;
    private readonly bool[] _isWide;
    private readonly List<(int To, int From)> _copies = [];

    /// <param name="count">How many registers there are, those of the inlined functions included.</param>
    /// <param name="bodies">The function of the method and the inlined ones.</param>
    /// <param name="virtualCalls">The virtual calls of the function of the method with inlined functions, by position.</param>
    public RegisterMap(int count, List<Body> bodies, Dictionary<int, List<(Body Body, Target Target)>> virtualCalls)
    {
        _isMemory = new bool[count];
        _isOwned = new bool[count];
        _kinds = new byte[count];
        _isCopied = new bool[count];
        _isWide = new bool[count];
        Body root = bodies[0];
        _isWide.AsSpan(0, root.Function->ParameterCount).Fill(true);
        for (int i = 0; i < root.Function->HandlerCount; i++)
        {
            AddKind(root.Function->Handlers[i].Register, Kind.I64);
        }

        foreach (Body body in bodies)
        {
            Add(body, body == root ? virtualCalls : []);
            for (int i = 0; body != root && i < body.Function->ParameterCount; i++)
            {
                _copies.Add((body.First + i, body.Window + i));
            }
        }

        Spread();
    }

    /// <summary>Whether the register is in the frame and not in locals.</summary>
    public bool IsMemory(int register) => _isMemory[register];

    /// <summary>Whether the register is kept in the frame as well as in its locals.</summary>
    public bool IsOwned(int register) => _isOwned[register];

    /// <summary>Whether a register that is not in memory has a local of a kind.</summary>
    public bool Has(int register, Kind kind) => (_kinds[register] & Bit(kind)) != 0;

    public bool IsUsed(int register) => _kinds[register] != 0;

    private static int Bit(Kind kind) => 1 << (int)kind;

    private void AddKind(int register, Kind kind)
    {
        switch (kind)
        {
            case Kind.None:
                return;
            case Kind.Bits32 or Kind.Bits64:
                _isCopied[register] = true;
                return;
            default:
                _kinds[register] |= (byte)Bit(kind);
                return;
        }
    }

    private void Add(Body body, Dictionary<int, List<(Body Body, Target Target)>> virtualCalls)
    {
        RuntimeFunction* f = body.Function;
        _isOwned.AsSpan(body.First + f->FirstOwned, f->FirstMemory - f->FirstOwned).Fill(true);
        for (int i = 0; i < body.Code.Length; i += OpCodeInfo.Get(body.Code[i].Op).Length)
        {
            Instruction ins = body.Code[i];
            if (body.Inlined.ContainsKey(i))
            {
                continue;
            }

            if (virtualCalls.TryGetValue(i, out List<(Body Body, Target Target)>? inlined))
            {
                AddVirtual(ins.A, inlined[0].Body.Function);
                continue;
            }

            if (body.Caller is not null && ins.Op is OpCode.Ret or OpCode.Ret1)
            {
                for (int r = 0; r < f->ResultCount; r++)
                {
                    _copies.Add((body.Window + r, ins.A + r));
                }

                continue;
            }

            Add(ins, body);
        }
    }

    /// <summary>
    /// The window of a virtual call with inlined functions. If the function is another one, it reads and writes all of it.
    /// </summary>
    private void AddVirtual(int window, RuntimeFunction* f)
    {
        AddKind(window, Kind.I64);
        for (int i = 0; i < f->ParameterCount; i++)
        {
            AddKind(window + i, Kind.Bits64);
        }

        _isWide.AsSpan(window, f->ResultCount).Fill(true);
    }

    private void Add(Instruction ins, Body body)
    {
        ModuleContext* context = body.Function->Module;
        Shape shape = Shape.Of(ins.Op);
        AddKind(ins.A, shape.A);
        AddKind(ins.B, shape.B);
        AddKind(ins.C, shape.C);
        if (shape.Result is Kind.I64 or Kind.F64 or Kind.Bits64)
        {
            _isWide[ins.A] = true;
        }

        switch (ins.Op)
        {
            case OpCode.Mov:
                _copies.Add((ins.A, ins.B));
                break;
            case OpCode.MovN:
                for (int i = 0; i < ins.C; i++)
                {
                    _copies.Add((ins.A + i, ins.B + i));
                }

                break;
            case OpCode.LoadConstN:
                _isWide.AsSpan(ins.A, ins.C).Fill(true);
                break;
            case OpCode.Ret or OpCode.Ret1:
                _isCopied.AsSpan(ins.A, ins.Op == OpCode.Ret1 ? 1 : ins.B).Fill(true);
                break;
            case OpCode.Throw or OpCode.Rethrow:
                AddKind(ins.A, Kind.I64);
                _isMemory[ins.A] |= !IsOwned(ins.A);
                break;
            case OpCode.Call:
                PassThrough(ins.A, context->Functions[ins.Bx]);
                break;
            case OpCode.CallHost:
                PassThrough(ins.A, context->HostFunctions[ins.Bx]);
                break;
            case OpCode.CallIntrinsic:
            {
                Signature signature = Intrinsics.SignatureOf(ins.Bx);
                _isMemory.AsSpan(ins.A, Math.Max(signature.Parameters.Length, signature.Results.Length)).Fill(true);
                break;
            }

            case OpCode.CallVirt or OpCode.CallIface or OpCode.CallFunc:
                // What they pass depends on the function. The window is the end of the frame, so nothing else is there.
                _isMemory.AsSpan(ins.A..(body.First + body.Function->FrameSize)).Fill(true);
                if (ins.Op == OpCode.CallFunc)
                {
                    AddKind(ins.B + 1, Kind.I64);
                }

                break;
            case OpCode.Box:
                _isMemory.AsSpan(ins.B, context->Types[ins.C]->FieldCount).Fill(true);
                break;
            case OpCode.CoCreate:
                _isMemory.AsSpan(ins.B, ins.C + 2).Fill(true);
                break;
            case OpCode.ViewPtr:
                AddKind(ins.B + 1, Kind.I32);
                break;
            case OpCode.ViewSlice:
                AddKind(ins.B + 1, Kind.I32);
                AddKind(ins.C + 1, Kind.I32);
                break;
            default:
                break;
        }
    }

    /// <summary>The registers through which a call passes values.</summary>
    private void PassThrough(int window, RuntimeFunction* f) =>
        _isMemory.AsSpan(window, Math.Max(f->ParameterCount, f->ResultCount)).Fill(true);

    /// <summary>
    /// A register that is copied to another one needs the kinds of that one, so that the copy does not convert, and
    /// the bits that the other one passes on.
    /// </summary>
    private void Spread()
    {
        bool hasChanged = true;
        while (hasChanged)
        {
            hasChanged = false;
            foreach ((int to, int from) in _copies)
            {
                if (_isMemory[from])
                {
                    hasChanged |= Set(_isWide, to);
                    continue;
                }

                if (_isWide[from])
                {
                    hasChanged |= Set(_isWide, to);
                }

                if (_isMemory[to] || _isCopied[to])
                {
                    hasChanged |= Set(_isCopied, from);
                }

                if (!_isMemory[to] && (_kinds[to] & ~_kinds[from]) != 0)
                {
                    _kinds[from] |= _kinds[to];
                    hasChanged = true;
                }
            }

            for (int i = 0; i < _kinds.Length; i++)
            {
                bool isEnough = _isWide[i] ? Has(i, Kind.I64) || Has(i, Kind.F64) : _kinds[i] != 0;
                if (_isCopied[i] && !_isMemory[i] && !isEnough)
                {
                    AddKind(i, _isWide[i] ? Kind.I64 : Kind.I32);
                    hasChanged = true;
                }
            }
        }
    }

    private static bool Set(bool[] flags, int index)
    {
        bool hasChanged = !flags[index];
        flags[index] = true;
        return hasChanged;
    }
}
