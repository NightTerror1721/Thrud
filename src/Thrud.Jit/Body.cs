using System.Reflection.Emit;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Label = System.Reflection.Emit.Label;
using OpCode = Thrud.Runtime.Bytecode.OpCode;

namespace Thrud.Jit;

/// <summary>
/// The code of a function inside a compiled method: the method's own function, or one whose code replaces a call.
/// </summary>
/// <remarks>
/// The registers of all the bodies of a method are numbered together, and the instructions already have those
/// numbers. An inlined function keeps its place in the value stack, the window of the call, for what must be there.
/// </remarks>
internal sealed unsafe class Body
{
    /// <summary>Longer functions are called: the call is a small part of what they cost.</summary>
    private const int MaxLength = 24;

    /// <summary>With the functions that it calls.</summary>
    private const int MaxTotalLength = 48;
    private const int MaxDepth = 3;

    /// <param name="first">The number of its first register.</param>
    /// <param name="caller">For an inlined function, the one that calls it, and <paramref name="position"/> is where.</param>
    public Body(
        RuntimeFunction* function, ReadOnlySpan<Instruction> code, int first, Label leave, Body? caller = null, int position = 0)
    {
        Function = function;
        First = first;
        Leave = leave;
        Caller = caller;
        CallPosition = position;
        if (caller is not null)
        {
            Window = caller.Code[position].A;
            Slot = caller.Slot + Window - caller.First;
            Depth = caller.Depth + 1;
            IsInLoop = caller.IsInLoop || caller.IsRepeated(position);
        }

        Code = code.ToArray();
        if (first == 0)
        {
            return;
        }

        for (int i = 0; i < Code.Length; i += OpCodeInfo.Get(Code[i].Op).Length)
        {
            Instruction ins = Code[i];
            OpCodeInfo info = OpCodeInfo.Get(ins.Op);
            var a = (ushort)(IsRegister(info.A) ? ins.A + first : ins.A);
            Code[i] = info.IsWide
                ? new Instruction(ins.Op, a, ins.Bx)
                : new Instruction(
                    ins.Op, a, (ushort)(IsRegister(info.B) ? ins.B + first : ins.B), (ushort)(IsRegister(info.C) ? ins.C + first : ins.C));
        }
    }

    public RuntimeFunction* Function { get; }

    public Instruction[] Code { get; }

    public int First { get; }

    /// <summary>Where its frame starts, from the start of the method's.</summary>
    public int Slot { get; }

    /// <summary>How many calls it is inside of.</summary>
    public int Depth { get; }

    /// <summary>Where the frames end, those of the functions inside of it included.</summary>
    public int End => Inlined.Values.Aggregate(Slot + Function->FrameSize, (end, body) => Math.Max(end, body.End));

    /// <summary>How many call records it stands for, at most, at a time.</summary>
    public int Calls => Inlined.Values.Aggregate(Depth, (calls, body) => Math.Max(calls, body.Calls));

    public bool IsInLoop { get; }

    public Body? Caller { get; }

    /// <summary>The functions whose code replaces a call of this one, by the position of the call.</summary>
    public Dictionary<int, Body> Inlined { get; } = [];

    /// <summary>For an inlined function, the caller's register where the window of the call starts.</summary>
    public int Window { get; }

    /// <summary>For an inlined function, the position of the call.</summary>
    public int CallPosition { get; }

    public Dictionary<int, Label> Labels { get; } = [];

    /// <summary>Where its returns go.</summary>
    public Label Leave { get; }

    /// <summary>
    /// Whether the code of a function can replace the calls to it: a short one that only calls others like it, so that
    /// nobody sees that its call record is missing. If it fails, the record is made first.
    /// </summary>
    /// <param name="length">How much code that is, with that of the functions it calls.</param>
    public static bool CanInline(Instance instance, RuntimeFunction* function, int depth, out int length)
    {
        ReadOnlySpan<Instruction> code = instance.OriginalCode(function->Id);
        length = code.Length;
        if (depth > MaxDepth || code.Length > MaxLength || function->IsCoroutine || function->HandlerCount > 0)
        {
            return false;
        }

        for (int i = 0; i < code.Length; i += OpCodeInfo.Get(code[i].Op).Length)
        {
            switch (code[i].Op)
            {
                case OpCode.Call:
                    RuntimeFunction* called = function->Module->Functions[code[i].Bx];
                    if (called->Module != function->Module || !CanInline(instance, called, depth + 1, out int added))
                    {
                        return false;
                    }

                    length += added;
                    if (length > MaxTotalLength)
                    {
                        // Now, so that functions that call many others do not take long to discard.
                        return false;
                    }

                    break;
                case OpCode.CallVirt or OpCode.CallIface or OpCode.CallFunc or OpCode.CallHost or OpCode.CallIntrinsic
                    or OpCode.CoCreate or OpCode.CoResume or OpCode.Yield or OpCode.Break or OpCode.Throw or OpCode.Rethrow
                    or OpCode.LdEnv:
                    return false;
                default:
                    break;
            }
        }

        return true;
    }

    /// <summary>Whether a jump goes back over a position.</summary>
    private bool IsRepeated(int position)
    {
        for (int i = position; i < Code.Length; i += OpCodeInfo.Get(Code[i].Op).Length)
        {
            OpCodeInfo info = OpCodeInfo.Get(Code[i].Op);
            int offset = info.A == Operand.Jump || info.B == Operand.Jump
                ? Code[i].Bx
                : info.C == Operand.Jump ? (short)Code[i].C : 0;
            if (offset < 0 && i + offset <= position)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsRegister(Operand operand) => operand is >= Operand.Dst and <= Operand.Window;
}
