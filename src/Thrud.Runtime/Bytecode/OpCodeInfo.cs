namespace Thrud.Runtime.Bytecode;

/// <summary>Layout of an instruction's operands. See docs/opcodes.md, "Conventions".</summary>
public enum InstructionFormat : byte
{
    None,
    A,
    ABC,
    ABsC,
    ABx,
    AsBx,
    Ax,

    /// <summary>A, followed by an extension word.</summary>
    AW,

    /// <summary>A, B and C, followed by an extension word.</summary>
    ABCW,
}

/// <summary>What an operand means. The assembler, the disassembler and the verifier share this table.</summary>
public enum Operand : byte
{
    None,

    // Registers. Dst* are written, the others read.
    Dst,
    Src,
    SrcDst,
    Any,
    DstAny,
    Ref,
    DstRef,
    Owned,
    DstOwned,
    Movable,
    Weak,
    OwnedWeak,
    MovableWeak,
    DstWeak,
    Ptr,
    DstPtr,
    TypeHandle,
    DstType,
    DstFunction,

    /// <summary>Two registers: function and environment.</summary>
    FunctionValue,

    /// <summary>Two registers: pointer and length.</summary>
    View,

    /// <summary>Two registers written: pointer and length.</summary>
    DstView,

    /// <summary>Two numbers: the start and the end of a range.</summary>
    Range,

    /// <summary>First register of a call window.</summary>
    Window,

    // Immediates and indexes.
    Imm,
    Shift,
    Bits32,
    Int32,
    Count,
    Jump,
    JumpTable,
    Constant,
    Literal,
    Message,
    Type,
    Function,
    HostImport,
    Intrinsic,
    GlobalImport,
    GlobalOffset,
    FieldOffset,
    PointerOffset,
    FrameOffset,
    Slot,
}

/// <summary>Static description of an opcode.</summary>
public readonly struct OpCodeInfo
{
    private static readonly OpCodeInfo[] s_table =
    [
        // Control flow and calls
        new(OpCode.Nop, InstructionFormat.None),
        new(OpCode.Jmp, InstructionFormat.Ax, Operand.Jump),
        new(OpCode.JmpIf, InstructionFormat.AsBx, Operand.Src, Operand.Jump),
        new(OpCode.JmpIfNot, InstructionFormat.AsBx, Operand.Src, Operand.Jump),
        new(OpCode.JmpIfNull, InstructionFormat.AsBx, Operand.Any, Operand.Jump),
        new(OpCode.JmpIfNotNull, InstructionFormat.AsBx, Operand.Any, Operand.Jump),
        new(OpCode.Switch, InstructionFormat.ABx, Operand.Src, Operand.JumpTable),
        new(OpCode.Call, InstructionFormat.ABx, Operand.Window, Operand.Function),
        new(OpCode.CallHost, InstructionFormat.ABx, Operand.Window, Operand.HostImport),
        new(OpCode.CallIntrinsic, InstructionFormat.ABx, Operand.Window, Operand.Intrinsic),
        new(OpCode.Ret, InstructionFormat.ABC, Operand.Any, Operand.Count),
        new(OpCode.Ret1, InstructionFormat.A, Operand.Any),
        new(OpCode.Ret0, InstructionFormat.None),
        new(OpCode.Throw, InstructionFormat.ABC, Operand.Owned),
        new(OpCode.Rethrow, InstructionFormat.ABC, Operand.Owned),
        new(OpCode.Panic, InstructionFormat.ABx, Operand.None, Operand.Message),
        new(OpCode.Break, InstructionFormat.None),
        // Moves and constants
        new(OpCode.Mov, InstructionFormat.ABC, Operand.DstAny, Operand.Any),
        new(OpCode.MovN, InstructionFormat.ABC, Operand.DstAny, Operand.Any, Operand.Count),
        new(OpCode.ZeroN, InstructionFormat.ABC, Operand.DstAny, Operand.Count),
        new(OpCode.LoadK32, InstructionFormat.ABx, Operand.Dst, Operand.Bits32),
        new(OpCode.LoadKS64, InstructionFormat.AsBx, Operand.Dst, Operand.Int32),
        new(OpCode.LoadK64, InstructionFormat.AW, Operand.Dst),
        new(OpCode.LoadConstN, InstructionFormat.ABC, Operand.Dst, Operand.Constant, Operand.Count),
        // 32-bit integers
        new(OpCode.Add32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Sub32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Mul32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.DivS32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.DivU32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.DivS8, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.DivS16, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.RemS32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.RemU32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.And32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Or32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Xor32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Shl32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.ShrS32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.ShrU32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Neg32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Not32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.AddK32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.MulK32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.AndK32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.OrK32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.XorK32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.ShlK32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Shift),
        new(OpCode.ShrSK32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Shift),
        new(OpCode.ShrUK32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Shift),
        new(OpCode.Wrap8S, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Wrap8U, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Wrap16S, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Wrap16U, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        // 64-bit integers
        new(OpCode.Add64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Sub64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Mul64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.DivS64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.DivU64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.RemS64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.RemU64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.And64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Or64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Xor64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Shl64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.ShrS64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.ShrU64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Neg64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Not64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.AddK64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.MulK64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.AndK64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.OrK64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.XorK64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.ShlK64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Shift),
        new(OpCode.ShrSK64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Shift),
        new(OpCode.ShrUK64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Shift),
        // 32-bit floating point
        new(OpCode.AddF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.SubF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.MulF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.DivF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.RemF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.NegF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.AbsF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.SqrtF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.MinF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.MaxF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.FloorF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.CeilF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.RoundF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.TruncF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.FmaF32, InstructionFormat.ABC, Operand.SrcDst, Operand.Src, Operand.Src),
        // 64-bit floating point
        new(OpCode.AddF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.SubF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.MulF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.DivF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.RemF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.NegF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.AbsF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.SqrtF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.MinF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.MaxF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.FloorF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.CeilF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.RoundF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.TruncF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.FmaF64, InstructionFormat.ABC, Operand.SrcDst, Operand.Src, Operand.Src),
        // Comparisons
        new(OpCode.Eq32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Ne32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LtS32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LeS32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LtU32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LeU32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Eq64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.Ne64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LtS64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LeS64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LtU64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LeU64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.EqF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.NeF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LtF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LeF32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.EqF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.NeF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LtF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.LeF64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.NotB, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        // Compare and jump
        new(OpCode.JmpEq32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpNe32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLtS32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLeS32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLtU32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLeU32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpEqK32, InstructionFormat.ABsC, Operand.Src, Operand.Imm, Operand.Jump),
        new(OpCode.JmpNeK32, InstructionFormat.ABsC, Operand.Src, Operand.Imm, Operand.Jump),
        new(OpCode.JmpLtSK32, InstructionFormat.ABsC, Operand.Src, Operand.Imm, Operand.Jump),
        new(OpCode.JmpLeSK32, InstructionFormat.ABsC, Operand.Src, Operand.Imm, Operand.Jump),
        new(OpCode.JmpGtSK32, InstructionFormat.ABsC, Operand.Src, Operand.Imm, Operand.Jump),
        new(OpCode.JmpGeSK32, InstructionFormat.ABsC, Operand.Src, Operand.Imm, Operand.Jump),
        new(OpCode.JmpEq64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpNe64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLtS64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLeS64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLtU64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLeU64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpEqF32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpNeF32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLtF32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLeF32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpNotLtF32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpNotLeF32, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpEqF64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpNeF64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLtF64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpLeF64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpNotLtF64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        new(OpCode.JmpNotLeF64, InstructionFormat.ABsC, Operand.Src, Operand.Src, Operand.Jump),
        // Conversions
        new(OpCode.ExtS32To64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ExtU32To64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Wrap64To32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvS32ToF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvS32ToF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvU32ToF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvU32ToF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvS64ToF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvS64ToF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvU64ToF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvU64ToF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvF32ToS32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvF32ToU32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvF32ToS64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvF32ToU64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvF64ToS32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvF64ToU32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvF64ToS64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvF64ToU64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvF32ToF64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvF64ToF32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Sat8S, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Sat8U, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Sat16S, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Sat16U, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.CheckChar, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        // Globals
        new(OpCode.LdGlob8S, InstructionFormat.ABx, Operand.Dst, Operand.GlobalOffset),
        new(OpCode.LdGlob8U, InstructionFormat.ABx, Operand.Dst, Operand.GlobalOffset),
        new(OpCode.LdGlob16S, InstructionFormat.ABx, Operand.Dst, Operand.GlobalOffset),
        new(OpCode.LdGlob16U, InstructionFormat.ABx, Operand.Dst, Operand.GlobalOffset),
        new(OpCode.LdGlob32, InstructionFormat.ABx, Operand.Dst, Operand.GlobalOffset),
        new(OpCode.LdGlob64, InstructionFormat.ABx, Operand.Dst, Operand.GlobalOffset),
        new(OpCode.LdGlobRef, InstructionFormat.ABx, Operand.DstOwned, Operand.GlobalOffset),
        new(OpCode.LdGlobRefB, InstructionFormat.ABx, Operand.DstRef, Operand.GlobalOffset),
        new(OpCode.StGlob8, InstructionFormat.ABx, Operand.Src, Operand.GlobalOffset),
        new(OpCode.StGlob16, InstructionFormat.ABx, Operand.Src, Operand.GlobalOffset),
        new(OpCode.StGlob32, InstructionFormat.ABx, Operand.Src, Operand.GlobalOffset),
        new(OpCode.StGlob64, InstructionFormat.ABx, Operand.Src, Operand.GlobalOffset),
        new(OpCode.StGlobRef, InstructionFormat.ABx, Operand.Ref, Operand.GlobalOffset),
        new(OpCode.GlobPtr, InstructionFormat.ABx, Operand.DstPtr, Operand.GlobalOffset),
        // Object fields
        new(OpCode.LdFld8S, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.FieldOffset),
        new(OpCode.LdFld8U, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.FieldOffset),
        new(OpCode.LdFld16S, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.FieldOffset),
        new(OpCode.LdFld16U, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.FieldOffset),
        new(OpCode.LdFld32, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.FieldOffset),
        new(OpCode.LdFld64, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.FieldOffset),
        new(OpCode.LdFldRef, InstructionFormat.ABC, Operand.DstOwned, Operand.Ref, Operand.FieldOffset),
        new(OpCode.LdFldRefB, InstructionFormat.ABC, Operand.DstRef, Operand.Ref, Operand.FieldOffset),
        new(OpCode.StFld8, InstructionFormat.ABC, Operand.Src, Operand.Ref, Operand.FieldOffset),
        new(OpCode.StFld16, InstructionFormat.ABC, Operand.Src, Operand.Ref, Operand.FieldOffset),
        new(OpCode.StFld32, InstructionFormat.ABC, Operand.Src, Operand.Ref, Operand.FieldOffset),
        new(OpCode.StFld64, InstructionFormat.ABC, Operand.Src, Operand.Ref, Operand.FieldOffset),
        new(OpCode.StFldRef, InstructionFormat.ABC, Operand.Ref, Operand.Ref, Operand.FieldOffset),
        new(OpCode.FldPtr, InstructionFormat.ABC, Operand.DstPtr, Operand.Ref, Operand.FieldOffset),
        new(OpCode.LdFldWeak, InstructionFormat.ABC, Operand.DstWeak, Operand.Ref, Operand.FieldOffset),
        new(OpCode.StFldWeak, InstructionFormat.ABC, Operand.Weak, Operand.Ref, Operand.FieldOffset),
        // Array elements
        new(OpCode.LdElem8S, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.Src),
        new(OpCode.LdElem8U, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.Src),
        new(OpCode.LdElem16S, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.Src),
        new(OpCode.LdElem16U, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.Src),
        new(OpCode.LdElem32, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.Src),
        new(OpCode.LdElem64, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.Src),
        new(OpCode.LdElemRef, InstructionFormat.ABC, Operand.DstOwned, Operand.Ref, Operand.Src),
        new(OpCode.LdElemRefB, InstructionFormat.ABC, Operand.DstRef, Operand.Ref, Operand.Src),
        new(OpCode.StElem8, InstructionFormat.ABC, Operand.Src, Operand.Ref, Operand.Src),
        new(OpCode.StElem16, InstructionFormat.ABC, Operand.Src, Operand.Ref, Operand.Src),
        new(OpCode.StElem32, InstructionFormat.ABC, Operand.Src, Operand.Ref, Operand.Src),
        new(OpCode.StElem64, InstructionFormat.ABC, Operand.Src, Operand.Ref, Operand.Src),
        new(OpCode.StElemRef, InstructionFormat.ABC, Operand.Ref, Operand.Ref, Operand.Src),
        new(OpCode.ElemPtr, InstructionFormat.ABCW, Operand.DstPtr, Operand.Ref, Operand.Src),
        // Through a pointer
        new(OpCode.LdInd8S, InstructionFormat.ABC, Operand.Dst, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.LdInd8U, InstructionFormat.ABC, Operand.Dst, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.LdInd16S, InstructionFormat.ABC, Operand.Dst, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.LdInd16U, InstructionFormat.ABC, Operand.Dst, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.LdInd32, InstructionFormat.ABC, Operand.Dst, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.LdInd64, InstructionFormat.ABC, Operand.Dst, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.LdIndRef, InstructionFormat.ABC, Operand.DstOwned, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.LdIndRefB, InstructionFormat.ABC, Operand.DstRef, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.StInd8, InstructionFormat.ABC, Operand.Src, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.StInd16, InstructionFormat.ABC, Operand.Src, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.StInd32, InstructionFormat.ABC, Operand.Src, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.StInd64, InstructionFormat.ABC, Operand.Src, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.StIndRef, InstructionFormat.ABC, Operand.Ref, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.FramePtr, InstructionFormat.ABx, Operand.DstPtr, Operand.FrameOffset),
        new(OpCode.ViewPtr, InstructionFormat.ABCW, Operand.DstPtr, Operand.View, Operand.Src),
        new(OpCode.LdIndWeak, InstructionFormat.ABC, Operand.DstWeak, Operand.Ptr, Operand.PointerOffset),
        new(OpCode.StIndWeak, InstructionFormat.ABC, Operand.Weak, Operand.Ptr, Operand.PointerOffset),
        // References and objects
        new(OpCode.RefCopy, InstructionFormat.ABC, Operand.DstOwned, Operand.Ref),
        new(OpCode.RefMove, InstructionFormat.ABC, Operand.DstOwned, Operand.Movable),
        new(OpCode.RefTake, InstructionFormat.ABC, Operand.DstAny, Operand.Owned),
        new(OpCode.RefRelease, InstructionFormat.ABC, Operand.Owned),
        new(OpCode.CheckNotNull, InstructionFormat.ABC, Operand.Any),
        new(OpCode.RefEq, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.Ref),
        new(OpCode.IsNull, InstructionFormat.ABC, Operand.Dst, Operand.Any),
        new(OpCode.WeakFromRef, InstructionFormat.ABC, Operand.DstWeak, Operand.Ref),
        new(OpCode.WeakUpgrade, InstructionFormat.ABC, Operand.DstOwned, Operand.Weak),
        new(OpCode.WeakCopy, InstructionFormat.ABC, Operand.DstWeak, Operand.Weak),
        new(OpCode.WeakMove, InstructionFormat.ABC, Operand.DstWeak, Operand.MovableWeak),
        new(OpCode.WeakRelease, InstructionFormat.ABC, Operand.OwnedWeak),
        new(OpCode.New, InstructionFormat.ABx, Operand.DstOwned, Operand.Type),
        new(OpCode.NewArray, InstructionFormat.ABC, Operand.DstOwned, Operand.Src, Operand.Type),
        new(OpCode.ArrayLen, InstructionFormat.ABC, Operand.Dst, Operand.Ref),
        new(OpCode.Utf8Next, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.SrcDst),
        new(OpCode.LoadStr, InstructionFormat.ABx, Operand.DstOwned, Operand.Literal),
        // Inheritance and interfaces
        new(OpCode.CallVirt, InstructionFormat.ABC, Operand.Window, Operand.Slot, Operand.Type),
        new(OpCode.CallIface, InstructionFormat.ABC, Operand.Window, Operand.Type, Operand.Slot),
        new(OpCode.IsType, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.Type),
        new(OpCode.IsIface, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.Type),
        new(OpCode.Box, InstructionFormat.ABC, Operand.DstOwned, Operand.Any, Operand.Type),
        new(OpCode.CheckType, InstructionFormat.ABx, Operand.Ref, Operand.Type),
        // Function values
        new(OpCode.LoadFunc, InstructionFormat.ABx, Operand.DstFunction, Operand.Function),
        new(OpCode.LoadHostFunc, InstructionFormat.ABx, Operand.DstFunction, Operand.HostImport),
        new(OpCode.CallFunc, InstructionFormat.ABC, Operand.Window, Operand.FunctionValue),
        new(OpCode.LdEnv, InstructionFormat.ABC, Operand.DstRef),
        // Coroutines
        new(OpCode.CoCreate, InstructionFormat.ABC, Operand.DstOwned, Operand.FunctionValue, Operand.Count),
        new(OpCode.CoResume, InstructionFormat.ABC, Operand.Window, Operand.Ref, Operand.Count),
        new(OpCode.Yield, InstructionFormat.ABC, Operand.Any, Operand.Count, Operand.Count),
        // Modules and generics
        new(OpCode.ExtGlobPtr, InstructionFormat.ABx, Operand.DstPtr, Operand.GlobalImport),
        new(OpCode.LoadType, InstructionFormat.ABx, Operand.DstType, Operand.Type),
        new(OpCode.LdTypeArg, InstructionFormat.ABC, Operand.DstType, Operand.Ref, Operand.Slot),
        new(OpCode.NewDyn, InstructionFormat.ABC, Operand.DstOwned, Operand.TypeHandle),
        new(OpCode.NewArrayDyn, InstructionFormat.ABC, Operand.DstOwned, Operand.Src, Operand.TypeHandle),
        new(OpCode.IsTypeDyn, InstructionFormat.ABC, Operand.Dst, Operand.Ref, Operand.TypeHandle),
        new(OpCode.CheckTypeDyn, InstructionFormat.ABC, Operand.Ref, Operand.TypeHandle),
        // Views
        new(OpCode.ArrayView, InstructionFormat.ABC, Operand.DstView, Operand.Ref),
        new(OpCode.ViewSlice, InstructionFormat.ABCW, Operand.DstView, Operand.View, Operand.Range),
        // Checked arithmetic and conversions
        new(OpCode.AddChkS32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.AddChkU32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.SubChkS32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.SubChkU32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.MulChkS32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.MulChkU32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.AddChkS64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.AddChkU64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.SubChkS64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.SubChkU64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.MulChkS64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.MulChkU64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Src),
        new(OpCode.AddKChkS32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.AddKChkU32, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.AddKChkS64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.AddKChkU64, InstructionFormat.ABC, Operand.Dst, Operand.Src, Operand.Imm),
        new(OpCode.Chk8S, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Chk8U, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Chk16S, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Chk16U, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ChkSign32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ChkSign64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Chk64ToS32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.Chk64ToU32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvChkF64ToS32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvChkF64ToU32, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvChkF64ToS64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
        new(OpCode.ConvChkF64ToU64, InstructionFormat.ABC, Operand.Dst, Operand.Src),
    ];

    private OpCodeInfo(OpCode op, InstructionFormat format, Operand a = Operand.None, Operand b = Operand.None, Operand c = Operand.None)
    {
        Op = op;
        Format = format;
        A = a;
        B = b;
        C = c;
    }

    /// <summary>Number of opcodes. Valid IDs go from 0 to this, exclusive.</summary>
    public static int Count => s_table.Length;

    public OpCode Op { get; }

    public InstructionFormat Format { get; }

    public Operand A { get; }

    /// <summary>Second operand. In the Bx formats it takes 32 bits; in <see cref="InstructionFormat.Ax"/> it is <see cref="A"/> that does.</summary>
    public Operand B { get; }

    public Operand C { get; }

    /// <summary>Length in 8-byte words, counting the extension word.</summary>
    public int Length => HasExtension ? 2 : 1;

    public bool HasExtension => Format is InstructionFormat.AW or InstructionFormat.ABCW;

    /// <summary>Whether the operand after A is the 32-bit one.</summary>
    public bool IsWide => Format is InstructionFormat.ABx or InstructionFormat.AsBx;

    /// <summary>Whether execution never continues at the next instruction.</summary>
    public bool EndsBlock => Op is OpCode.Jmp or OpCode.Switch or OpCode.Ret or OpCode.Ret1 or OpCode.Ret0
        or OpCode.Throw or OpCode.Rethrow or OpCode.Panic;

    public static bool IsDefined(OpCode op) => (int)op < s_table.Length;

    public static OpCodeInfo Get(OpCode op) => s_table[(int)op];
}
