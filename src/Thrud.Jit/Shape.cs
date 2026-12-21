using Thrud.Runtime.Bytecode;

namespace Thrud.Jit;

/// <summary>How an instruction reads or writes a register, and so the type of the IL local that suits it.</summary>
internal enum Kind : byte
{
    None,
    I32,
    I64,
    F32,
    F64,

    /// <summary>32 bits of any type: only a copy, for which the kind that the register already has is the best.</summary>
    Bits32,

    /// <summary>All the bits of the register, whatever they are.</summary>
    Bits64,
}

/// <summary>What an instruction does with the registers of its operands A, B and C, and what it writes in A.</summary>
/// <remarks>The instructions that work on more registers than those are treated apart.</remarks>
internal readonly record struct Shape(Kind A = Kind.None, Kind B = Kind.None, Kind C = Kind.None, Kind Result = Kind.None)
{
    private static readonly Shape[] s_shapes = [.. Enumerable.Range(0, OpCodeInfo.Count).Select(i => Create((OpCode)i))];

    public static Shape Of(OpCode op) => s_shapes[(int)op];

    private static Shape Create(OpCode op)
    {
        switch (op)
        {
            case OpCode.JmpIf or OpCode.JmpIfNot or OpCode.Switch:
                return new Shape(A: Kind.I32);
            case OpCode.JmpIfNull or OpCode.JmpIfNotNull or OpCode.CheckNotNull or OpCode.CheckType:
                return new Shape(A: Kind.I64);
            case OpCode.CheckTypeDyn:
                return new Shape(A: Kind.I64, B: Kind.I64);

            // Integers
            case >= OpCode.Add32 and <= OpCode.ShrU32 or >= OpCode.Eq32 and <= OpCode.LeU32
                or >= OpCode.AddChkS32 and <= OpCode.MulChkU32:
                return new Shape(B: Kind.I32, C: Kind.I32, Result: Kind.I32);
            case >= OpCode.Neg32 and <= OpCode.Wrap16U or OpCode.NotB or >= OpCode.Sat8S and <= OpCode.CheckChar
                or OpCode.AddKChkS32 or OpCode.AddKChkU32 or >= OpCode.Chk8S and <= OpCode.ChkSign32:
                return new Shape(B: Kind.I32, Result: Kind.I32);
            case OpCode.Shl64 or OpCode.ShrS64 or OpCode.ShrU64:
                return new Shape(B: Kind.I64, C: Kind.I32, Result: Kind.I64);
            case >= OpCode.Add64 and <= OpCode.Xor64 or >= OpCode.AddChkS64 and <= OpCode.MulChkU64:
                return new Shape(B: Kind.I64, C: Kind.I64, Result: Kind.I64);
            case >= OpCode.Neg64 and <= OpCode.ShrUK64 or OpCode.AddKChkS64 or OpCode.AddKChkU64 or OpCode.ChkSign64:
                return new Shape(B: Kind.I64, Result: Kind.I64);
            case >= OpCode.Eq64 and <= OpCode.LeU64:
                return new Shape(B: Kind.I64, C: Kind.I64, Result: Kind.I32);

            // Floating point
            case OpCode.FmaF32:
                return new Shape(Kind.F32, Kind.F32, Kind.F32, Kind.F32);
            case OpCode.FmaF64:
                return new Shape(Kind.F64, Kind.F64, Kind.F64, Kind.F64);
            case >= OpCode.AddF32 and <= OpCode.RemF32 or OpCode.MinF32 or OpCode.MaxF32:
                return new Shape(B: Kind.F32, C: Kind.F32, Result: Kind.F32);
            case >= OpCode.NegF32 and <= OpCode.TruncF32:
                return new Shape(B: Kind.F32, Result: Kind.F32);
            case >= OpCode.AddF64 and <= OpCode.RemF64 or OpCode.MinF64 or OpCode.MaxF64:
                return new Shape(B: Kind.F64, C: Kind.F64, Result: Kind.F64);
            case >= OpCode.NegF64 and <= OpCode.TruncF64:
                return new Shape(B: Kind.F64, Result: Kind.F64);
            case >= OpCode.EqF32 and <= OpCode.LeF32:
                return new Shape(B: Kind.F32, C: Kind.F32, Result: Kind.I32);
            case >= OpCode.EqF64 and <= OpCode.LeF64:
                return new Shape(B: Kind.F64, C: Kind.F64, Result: Kind.I32);

            // Compare and jump
            case >= OpCode.JmpEq32 and <= OpCode.JmpLeU32:
                return new Shape(A: Kind.I32, B: Kind.I32);
            case >= OpCode.JmpEqK32 and <= OpCode.JmpGeSK32:
                return new Shape(A: Kind.I32);
            case >= OpCode.JmpEq64 and <= OpCode.JmpLeU64:
                return new Shape(A: Kind.I64, B: Kind.I64);
            case >= OpCode.JmpEqF32 and <= OpCode.JmpNotLeF32:
                return new Shape(A: Kind.F32, B: Kind.F32);
            case >= OpCode.JmpEqF64 and <= OpCode.JmpNotLeF64:
                return new Shape(A: Kind.F64, B: Kind.F64);

            // Conversions
            case OpCode.ExtS32To64 or OpCode.ExtU32To64:
                return new Shape(B: Kind.I32, Result: Kind.I64);
            case OpCode.Wrap64To32 or OpCode.Chk64ToS32 or OpCode.Chk64ToU32:
                return new Shape(B: Kind.I64, Result: Kind.I32);
            case OpCode.ConvS32ToF32 or OpCode.ConvU32ToF32:
                return new Shape(B: Kind.I32, Result: Kind.F32);
            case OpCode.ConvS32ToF64 or OpCode.ConvU32ToF64:
                return new Shape(B: Kind.I32, Result: Kind.F64);
            case OpCode.ConvS64ToF32 or OpCode.ConvU64ToF32:
                return new Shape(B: Kind.I64, Result: Kind.F32);
            case OpCode.ConvS64ToF64 or OpCode.ConvU64ToF64:
                return new Shape(B: Kind.I64, Result: Kind.F64);
            case OpCode.ConvF32ToS32 or OpCode.ConvF32ToU32:
                return new Shape(B: Kind.F32, Result: Kind.I32);
            case OpCode.ConvF32ToS64 or OpCode.ConvF32ToU64:
                return new Shape(B: Kind.F32, Result: Kind.I64);
            case OpCode.ConvF64ToS32 or OpCode.ConvF64ToU32 or OpCode.ConvChkF64ToS32 or OpCode.ConvChkF64ToU32:
                return new Shape(B: Kind.F64, Result: Kind.I32);
            case OpCode.ConvF64ToS64 or OpCode.ConvF64ToU64 or OpCode.ConvChkF64ToS64 or OpCode.ConvChkF64ToU64:
                return new Shape(B: Kind.F64, Result: Kind.I64);
            case OpCode.ConvF32ToF64:
                return new Shape(B: Kind.F32, Result: Kind.F64);
            case OpCode.ConvF64ToF32:
                return new Shape(B: Kind.F64, Result: Kind.F32);

            // Memory
            case >= OpCode.LdGlob8S and <= OpCode.LdGlob16U:
                return new Shape(Result: Kind.I32);
            case OpCode.LdGlob32 or OpCode.LoadK32:
                return new Shape(Result: Kind.Bits32);
            case OpCode.LdGlob64 or OpCode.LoadKS64 or OpCode.LoadK64:
                return new Shape(Result: Kind.Bits64);
            case OpCode.StGlob8 or OpCode.StGlob16:
                return new Shape(A: Kind.I32);
            case OpCode.StGlob32:
                return new Shape(A: Kind.Bits32);
            case OpCode.StGlob64:
                return new Shape(A: Kind.Bits64);
            case OpCode.StGlobRef:
                return new Shape(A: Kind.I64);
            case OpCode.GlobPtr or OpCode.FramePtr or OpCode.LdGlobRefB or OpCode.LdEnv or OpCode.LoadFunc or OpCode.LoadHostFunc
                or OpCode.ExtGlobPtr or OpCode.LoadType:
                return new Shape(Result: Kind.I64);
            case >= OpCode.LdFld8S and <= OpCode.LdFld16U or >= OpCode.LdInd8S and <= OpCode.LdInd16U or OpCode.ArrayLen
                or OpCode.IsNull or OpCode.IsType or OpCode.IsIface:
                return new Shape(B: Kind.I64, Result: Kind.I32);
            case OpCode.LdFld32 or OpCode.LdInd32:
                return new Shape(B: Kind.I64, Result: Kind.Bits32);
            case OpCode.LdFld64 or OpCode.LdInd64:
                return new Shape(B: Kind.I64, Result: Kind.Bits64);
            case OpCode.LdFldRefB or OpCode.LdIndRefB or OpCode.FldPtr or OpCode.LdTypeArg:
                return new Shape(B: Kind.I64, Result: Kind.I64);
            case OpCode.StFld8 or OpCode.StFld16 or OpCode.StInd8 or OpCode.StInd16:
                return new Shape(A: Kind.I32, B: Kind.I64);
            case OpCode.StFld32 or OpCode.StInd32:
                return new Shape(A: Kind.Bits32, B: Kind.I64);
            case OpCode.StFld64 or OpCode.StInd64:
                return new Shape(A: Kind.Bits64, B: Kind.I64);
            case OpCode.StFldRef or OpCode.StFldWeak or OpCode.StIndRef or OpCode.StIndWeak:
                return new Shape(A: Kind.I64, B: Kind.I64);
            case >= OpCode.LdElem8S and <= OpCode.LdElem16U:
                return new Shape(B: Kind.I64, C: Kind.I32, Result: Kind.I32);
            case OpCode.LdElem32:
                return new Shape(B: Kind.I64, C: Kind.I32, Result: Kind.Bits32);
            case OpCode.LdElem64:
                return new Shape(B: Kind.I64, C: Kind.I32, Result: Kind.Bits64);
            case OpCode.LdElemRefB or OpCode.ElemPtr:
                return new Shape(B: Kind.I64, C: Kind.I32, Result: Kind.I64);
            case OpCode.StElem8 or OpCode.StElem16:
                return new Shape(A: Kind.I32, B: Kind.I64, C: Kind.I32);
            case OpCode.StElem32:
                return new Shape(A: Kind.Bits32, B: Kind.I64, C: Kind.I32);
            case OpCode.StElem64:
                return new Shape(A: Kind.Bits64, B: Kind.I64, C: Kind.I32);
            case OpCode.StElemRef:
                return new Shape(A: Kind.I64, B: Kind.I64, C: Kind.I32);

            // References. Those that write an owned register also read what it held, to release it.
            case OpCode.LdGlobRef or OpCode.New or OpCode.LoadStr or OpCode.RefRelease or OpCode.WeakRelease or OpCode.Box
                or OpCode.CoCreate:
                return new Shape(A: Kind.I64, Result: Kind.I64);
            case OpCode.LdFldRef or OpCode.LdFldWeak or OpCode.LdIndRef or OpCode.LdIndWeak or OpCode.RefCopy or OpCode.RefMove
                or OpCode.WeakFromRef or OpCode.WeakUpgrade or OpCode.WeakCopy or OpCode.WeakMove or OpCode.NewDyn:
                return new Shape(A: Kind.I64, B: Kind.I64, Result: Kind.I64);
            case OpCode.LdElemRef:
                return new Shape(A: Kind.I64, B: Kind.I64, C: Kind.I32, Result: Kind.I64);
            case OpCode.RefTake:
                return new Shape(B: Kind.I64, Result: Kind.I64);
            case OpCode.RefEq or OpCode.IsTypeDyn:
                return new Shape(B: Kind.I64, C: Kind.I64, Result: Kind.I32);
            case OpCode.NewArray:
                return new Shape(A: Kind.I64, B: Kind.I32, Result: Kind.I64);
            case OpCode.NewArrayDyn:
                return new Shape(A: Kind.I64, B: Kind.I32, C: Kind.I64, Result: Kind.I64);
            case OpCode.Utf8Next:
                return new Shape(B: Kind.I64, C: Kind.I32, Result: Kind.I32);

            // Two registers: the second one of each pair is added by RegisterMap.
            case OpCode.ArrayView:
                return new Shape(B: Kind.I64, Result: Kind.I64);
            case OpCode.ViewPtr or OpCode.ViewSlice:
                return new Shape(B: Kind.I64, C: Kind.I32, Result: Kind.I64);
            case OpCode.CallFunc:
                return new Shape(B: Kind.I64);
            default:
                return default;
        }
    }
}
