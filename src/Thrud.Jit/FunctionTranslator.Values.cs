using System.Reflection.Emit;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using IlOp = System.Reflection.Emit.OpCode;
using OpCode = Thrud.Runtime.Bytecode.OpCode;
using Label = System.Reflection.Emit.Label;

namespace Thrud.Jit;

internal sealed unsafe partial class FunctionTranslator
{
    /// <summary>Replaces the operands in the stack by the result. If it fails, no register has changed.</summary>
    private void Compute(Instruction ins, Shape shape)
    {
        int immediate = (short)ins.C;
        switch (ins.Op)
        {
            // Integers, and floats where IL uses the same instruction
            case OpCode.Add32 or OpCode.Add64 or OpCode.AddF32 or OpCode.AddF64: _il.Emit(OpCodes.Add); return;
            case OpCode.Sub32 or OpCode.Sub64 or OpCode.SubF32 or OpCode.SubF64: _il.Emit(OpCodes.Sub); return;
            case OpCode.Mul32 or OpCode.Mul64 or OpCode.MulF32 or OpCode.MulF64: _il.Emit(OpCodes.Mul); return;
            case OpCode.DivF32 or OpCode.DivF64: _il.Emit(OpCodes.Div); return;
            case OpCode.RemF32 or OpCode.RemF64: _il.Emit(OpCodes.Rem); return;
            case OpCode.Neg32 or OpCode.Neg64 or OpCode.NegF32 or OpCode.NegF64: _il.Emit(OpCodes.Neg); return;
            case OpCode.And32 or OpCode.And64: _il.Emit(OpCodes.And); return;
            case OpCode.Or32 or OpCode.Or64: _il.Emit(OpCodes.Or); return;
            case OpCode.Xor32 or OpCode.Xor64: _il.Emit(OpCodes.Xor); return;
            case OpCode.Not32 or OpCode.Not64: _il.Emit(OpCodes.Not); return;
            case OpCode.DivS32: DivideSigned(Kind.I32, int.MinValue); return;
            case OpCode.DivS8: DivideSigned(Kind.I32, sbyte.MinValue); return;
            case OpCode.DivS16: DivideSigned(Kind.I32, short.MinValue); return;
            case OpCode.DivS64: DivideSigned(Kind.I64, long.MinValue); return;
            case OpCode.DivU32: CheckDivisor(Kind.I32); _il.Emit(OpCodes.Div_Un); return;
            case OpCode.DivU64: CheckDivisor(Kind.I64); _il.Emit(OpCodes.Div_Un); return;
            case OpCode.RemU32: CheckDivisor(Kind.I32); _il.Emit(OpCodes.Rem_Un); return;
            case OpCode.RemU64: CheckDivisor(Kind.I64); _il.Emit(OpCodes.Rem_Un); return;
            case OpCode.RemS32: CheckDivisor(Kind.I32); Use(nameof(Operations.RemS32)); return;
            case OpCode.RemS64: CheckDivisor(Kind.I64); Use(nameof(Operations.RemS64)); return;
            case OpCode.Shl32: Shift(OpCodes.Shl, 31); return;
            case OpCode.ShrS32: Shift(OpCodes.Shr, 31); return;
            case OpCode.ShrU32: Shift(OpCodes.Shr_Un, 31); return;
            case OpCode.Shl64: Shift(OpCodes.Shl, 63); return;
            case OpCode.ShrS64: Shift(OpCodes.Shr, 63); return;
            case OpCode.ShrU64: Shift(OpCodes.Shr_Un, 63); return;
            case OpCode.ShlK32 or OpCode.ShlK64: WithConstant(OpCodes.Shl, Kind.I32, ins.C); return;
            case OpCode.ShrSK32 or OpCode.ShrSK64: WithConstant(OpCodes.Shr, Kind.I32, ins.C); return;
            case OpCode.ShrUK32 or OpCode.ShrUK64: WithConstant(OpCodes.Shr_Un, Kind.I32, ins.C); return;
            case OpCode.AddK32 or OpCode.AddK64: WithConstant(OpCodes.Add, shape.B, immediate); return;
            case OpCode.MulK32 or OpCode.MulK64: WithConstant(OpCodes.Mul, shape.B, immediate); return;
            case OpCode.AndK32 or OpCode.AndK64: WithConstant(OpCodes.And, shape.B, immediate); return;
            case OpCode.OrK32 or OpCode.OrK64: WithConstant(OpCodes.Or, shape.B, immediate); return;
            case OpCode.XorK32 or OpCode.XorK64: WithConstant(OpCodes.Xor, shape.B, immediate); return;
            case OpCode.NotB: WithConstant(OpCodes.Xor, Kind.I32, 1); return;
            case OpCode.Wrap8S: _il.Emit(OpCodes.Conv_I1); return;
            case OpCode.Wrap8U: _il.Emit(OpCodes.Conv_U1); return;
            case OpCode.Wrap16S: _il.Emit(OpCodes.Conv_I2); return;
            case OpCode.Wrap16U: _il.Emit(OpCodes.Conv_U2); return;

            // Floating point
            case OpCode.AbsF32 or OpCode.AbsF64: UseMath(nameof(Math.Abs), shape, 1); return;
            case OpCode.SqrtF32 or OpCode.SqrtF64: UseMath(nameof(Math.Sqrt), shape, 1); return;
            case OpCode.MinF32 or OpCode.MinF64: UseMath(nameof(Math.Min), shape, 2); return;
            case OpCode.MaxF32 or OpCode.MaxF64: UseMath(nameof(Math.Max), shape, 2); return;
            case OpCode.FloorF32 or OpCode.FloorF64: UseMath(nameof(Math.Floor), shape, 1); return;
            case OpCode.CeilF32 or OpCode.CeilF64: UseMath(nameof(Math.Ceiling), shape, 1); return;
            case OpCode.RoundF32 or OpCode.RoundF64: UseMath(nameof(Math.Round), shape, 1); return;
            case OpCode.TruncF32 or OpCode.TruncF64: UseMath(nameof(Math.Truncate), shape, 1); return;
            case OpCode.FmaF32 or OpCode.FmaF64:
                Load(ins.A, shape.A);
                UseMath(nameof(Math.FusedMultiplyAdd), shape, 3);
                return;

            // Comparisons
            case OpCode.Eq32 or OpCode.Eq64 or OpCode.EqF32 or OpCode.EqF64 or OpCode.RefEq: _il.Emit(OpCodes.Ceq); return;
            case OpCode.Ne32 or OpCode.Ne64 or OpCode.NeF32 or OpCode.NeF64: _il.Emit(OpCodes.Ceq); Negate(); return;
            case OpCode.LtS32 or OpCode.LtS64 or OpCode.LtF32 or OpCode.LtF64: _il.Emit(OpCodes.Clt); return;
            case OpCode.LtU32 or OpCode.LtU64: _il.Emit(OpCodes.Clt_Un); return;
            case OpCode.LeS32 or OpCode.LeS64: _il.Emit(OpCodes.Cgt); Negate(); return;

            // With floats, Cgt_Un is also true if one is a NaN.
            case OpCode.LeU32 or OpCode.LeU64 or OpCode.LeF32 or OpCode.LeF64: _il.Emit(OpCodes.Cgt_Un); Negate(); return;

            // Conversions
            case OpCode.ExtS32To64: _il.Emit(OpCodes.Conv_I8); return;
            case OpCode.ExtU32To64: _il.Emit(OpCodes.Conv_U8); return;
            case OpCode.Wrap64To32: _il.Emit(OpCodes.Conv_I4); return;
            case OpCode.ConvS32ToF32 or OpCode.ConvF64ToF32: _il.Emit(OpCodes.Conv_R4); return;
            case OpCode.ConvS32ToF64 or OpCode.ConvS64ToF64 or OpCode.ConvF32ToF64: _il.Emit(OpCodes.Conv_R8); return;
            case OpCode.ConvU32ToF32: Use(nameof(Operations.U32ToF32)); return;
            case OpCode.ConvU32ToF64: Use(nameof(Operations.U32ToF64)); return;
            case OpCode.ConvS64ToF32: Use(nameof(Operations.S64ToF32)); return;
            case OpCode.ConvU64ToF32: Use(nameof(Operations.U64ToF32)); return;
            case OpCode.ConvU64ToF64: Use(nameof(Operations.U64ToF64)); return;
            case OpCode.ConvF32ToS32: Use(nameof(Operations.F32ToS32)); return;
            case OpCode.ConvF32ToU32: Use(nameof(Operations.F32ToU32)); return;
            case OpCode.ConvF32ToS64: Use(nameof(Operations.F32ToS64)); return;
            case OpCode.ConvF32ToU64: Use(nameof(Operations.F32ToU64)); return;
            case OpCode.ConvF64ToS32: Use(nameof(Operations.F64ToS32)); return;
            case OpCode.ConvF64ToU32: Use(nameof(Operations.F64ToU32)); return;
            case OpCode.ConvF64ToS64: Use(nameof(Operations.F64ToS64)); return;
            case OpCode.ConvF64ToU64: Use(nameof(Operations.F64ToU64)); return;
            case OpCode.Sat8S: Clamp(sbyte.MinValue, sbyte.MaxValue); return;
            case OpCode.Sat8U: Clamp(0, byte.MaxValue); return;
            case OpCode.Sat16S: Clamp(short.MinValue, short.MaxValue); return;
            case OpCode.Sat16U: Clamp(0, ushort.MaxValue); return;
            case OpCode.CheckChar: Check(nameof(Operations.IsCharacter), Kind.I32, Status.InvalidChar); return;

            // Checked arithmetic of 32 bits: in 64 bits, and then whether it fits
            case OpCode.AddChkS32: ComputeWide(OpCodes.Add, OpCodes.Conv_I8, OpCodes.Conv_I4); return;
            case OpCode.SubChkS32: ComputeWide(OpCodes.Sub, OpCodes.Conv_I8, OpCodes.Conv_I4); return;
            case OpCode.MulChkS32: ComputeWide(OpCodes.Mul, OpCodes.Conv_I8, OpCodes.Conv_I4); return;
            case OpCode.AddChkU32: ComputeWide(OpCodes.Add, OpCodes.Conv_U8, OpCodes.Conv_U4); return;
            case OpCode.SubChkU32: ComputeWide(OpCodes.Sub, OpCodes.Conv_U8, OpCodes.Conv_U4); return;
            case OpCode.MulChkU32: ComputeWide(OpCodes.Mul, OpCodes.Conv_U8, OpCodes.Conv_U4); return;
            case OpCode.AddKChkS32:
                _il.Emit(OpCodes.Conv_I8);
                WithConstant(OpCodes.Add, Kind.I64, immediate);
                Narrow(OpCodes.Conv_I4);
                return;
            case OpCode.AddKChkU32:
                _il.Emit(OpCodes.Conv_U8);
                WithConstant(OpCodes.Add, Kind.I64, immediate);
                Narrow(OpCodes.Conv_U4);
                return;

            // Of 64 bits
            case OpCode.AddChkS64: ComputeChecked(OpCodes.Add, nameof(Operations.AddOverflowsS64)); return;
            case OpCode.SubChkS64: ComputeChecked(OpCodes.Sub, nameof(Operations.SubOverflowsS64)); return;
            case OpCode.MulChkS64: ComputeChecked(OpCodes.Mul, nameof(Operations.MulOverflowsS64)); return;
            case OpCode.AddChkU64: ComputeChecked(OpCodes.Add, nameof(Operations.AddOverflowsU64)); return;
            case OpCode.SubChkU64: ComputeChecked(OpCodes.Sub, nameof(Operations.SubOverflowsU64)); return;
            case OpCode.MulChkU64: ComputeChecked(OpCodes.Mul, nameof(Operations.MulOverflowsU64)); return;
            case OpCode.AddKChkS64:
                _il.Emit(OpCodes.Ldc_I8, (long)immediate);
                ComputeChecked(OpCodes.Add, nameof(Operations.AddOverflowsS64));
                return;
            case OpCode.AddKChkU64:
                _il.Emit(OpCodes.Ldc_I8, (long)immediate);
                ComputeChecked(OpCodes.Add, nameof(Operations.AddKOverflowsU64));
                return;

            // Checked conversions
            case OpCode.Chk64ToS32: Narrow(OpCodes.Conv_I4); return;
            case OpCode.Chk64ToU32: Narrow(OpCodes.Conv_U4); return;
            case OpCode.Chk8S: CheckSame(OpCodes.Conv_I1); return;
            case OpCode.Chk8U: CheckSame(OpCodes.Conv_U1); return;
            case OpCode.Chk16S: CheckSame(OpCodes.Conv_I2); return;
            case OpCode.Chk16U: CheckSame(OpCodes.Conv_U2); return;
            case OpCode.ChkSign32 or OpCode.ChkSign64:
            {
                LocalBuilder value = Keep(TypeOf(shape.B));
                _il.Emit(OpCodes.Ldloc, value);
                LoadConstant(shape.B, 0);
                _il.Emit(OpCodes.Blt, Failure(Status.Overflow));
                _il.Emit(OpCodes.Ldloc, value);
                return;
            }

            case OpCode.ConvChkF64ToS32:
                Check(nameof(Operations.FitsS32), Kind.F64, Status.Overflow);
                Use(nameof(Operations.F64ToS32));
                return;
            case OpCode.ConvChkF64ToU32:
                Check(nameof(Operations.FitsU32), Kind.F64, Status.Overflow);
                Use(nameof(Operations.F64ToU32));
                return;
            case OpCode.ConvChkF64ToS64:
                Check(nameof(Operations.FitsS64), Kind.F64, Status.Overflow);
                Use(nameof(Operations.F64ToS64));
                return;
            case OpCode.ConvChkF64ToU64:
                Check(nameof(Operations.FitsU64), Kind.F64, Status.Overflow);
                Use(nameof(Operations.F64ToU64));
                return;
            default:
                throw Unexpected(ins.Op);
        }
    }

    private void Use(string operation) => Call(typeof(Operations), operation);

    /// <summary>The methods of Math and MathF have the same names.</summary>
    private void UseMath(string method, Shape shape, int count)
    {
        bool isSingle = shape.B == Kind.F32;
        Type[] parameters = [.. Enumerable.Repeat(isSingle ? typeof(float) : typeof(double), count)];
        _il.Emit(OpCodes.Call, (isSingle ? typeof(MathF) : typeof(Math)).GetMethod(method, parameters)!);
    }

    private void LoadConstant(Kind kind, long value)
    {
        if (kind == Kind.I32)
        {
            _il.Emit(OpCodes.Ldc_I4, (int)value);
        }
        else
        {
            _il.Emit(OpCodes.Ldc_I8, value);
        }
    }

    private void WithConstant(IlOp operation, Kind kind, int constant)
    {
        LoadConstant(kind, constant);
        _il.Emit(operation);
    }

    private void Negate()
    {
        _il.Emit(OpCodes.Ldc_I4_0);
        _il.Emit(OpCodes.Ceq);
    }

    /// <summary>IL leaves undefined a shift by more than the size; bytecode takes the lowest bits.</summary>
    private void Shift(IlOp shift, int mask)
    {
        WithConstant(OpCodes.And, Kind.I32, mask);
        _il.Emit(shift);
    }

    private void Clamp(int min, int max)
    {
        _il.Emit(OpCodes.Ldc_I4, min);
        _il.Emit(OpCodes.Ldc_I4, max);
        Use(nameof(Operations.Clamp));
    }

    /// <summary>Checks that the divisor is not 0 and leaves both operands in the stack.</summary>
    private void CheckDivisor(Kind kind)
    {
        LocalBuilder right = Keep(TypeOf(kind), 1), left = Keep(TypeOf(kind));
        _il.Emit(OpCodes.Ldloc, right);
        _il.Emit(OpCodes.Brfalse, Failure(Status.DivideByZero));
        _il.Emit(OpCodes.Ldloc, left);
        _il.Emit(OpCodes.Ldloc, right);
    }

    /// <param name="minimum">Of the type of the numbers. Divided by -1 it does not fit.</param>
    private void DivideSigned(Kind kind, long minimum)
    {
        CheckDivisor(kind);
        LocalBuilder right = Keep(TypeOf(kind), 1), left = Keep(TypeOf(kind));
        Label isRight = _il.DefineLabel();
        _il.Emit(OpCodes.Ldloc, right);
        LoadConstant(kind, -1);
        _il.Emit(OpCodes.Bne_Un, isRight);
        _il.Emit(OpCodes.Ldloc, left);
        LoadConstant(kind, minimum);
        _il.Emit(OpCodes.Beq, Failure(Status.Overflow));
        _il.MarkLabel(isRight);
        _il.Emit(OpCodes.Ldloc, left);
        _il.Emit(OpCodes.Ldloc, right);
        _il.Emit(OpCodes.Div);
    }

    private void ComputeWide(IlOp operation, IlOp widen, IlOp narrow)
    {
        LocalBuilder right = Keep(typeof(int));
        _il.Emit(widen);
        _il.Emit(OpCodes.Ldloc, right);
        _il.Emit(widen);
        _il.Emit(operation);
        Narrow(narrow);
    }

    /// <summary>From 64 to 32 bits, if they represent the same number.</summary>
    private void Narrow(IlOp narrow)
    {
        LocalBuilder value = Keep(typeof(long));
        _il.Emit(OpCodes.Ldloc, value);
        _il.Emit(OpCodes.Ldloc, value);
        _il.Emit(narrow);
        _il.Emit(narrow == OpCodes.Conv_U4 ? OpCodes.Conv_U8 : OpCodes.Conv_I8);
        _il.Emit(OpCodes.Bne_Un, Failure(Status.Overflow));
        _il.Emit(OpCodes.Ldloc, value);
        _il.Emit(OpCodes.Conv_I4);
    }

    /// <summary>Checks that a 32-bit value is the same in a smaller type.</summary>
    private void CheckSame(IlOp narrow)
    {
        LocalBuilder value = Keep(typeof(int));
        _il.Emit(OpCodes.Ldloc, value);
        _il.Emit(OpCodes.Ldloc, value);
        _il.Emit(narrow);
        _il.Emit(OpCodes.Bne_Un, Failure(Status.Overflow));
        _il.Emit(OpCodes.Ldloc, value);
    }

    /// <param name="overflows">Takes the operands and the result.</param>
    private void ComputeChecked(IlOp operation, string overflows)
    {
        LocalBuilder right = Keep(typeof(long), 1), left = Keep(typeof(long));
        _il.Emit(OpCodes.Ldloc, left);
        _il.Emit(OpCodes.Ldloc, right);
        _il.Emit(operation);
        LocalBuilder result = Keep(typeof(long), 2);
        _il.Emit(OpCodes.Ldloc, left);
        _il.Emit(OpCodes.Ldloc, right);
        _il.Emit(OpCodes.Ldloc, result);
        Use(overflows);
        _il.Emit(OpCodes.Brtrue, Failure(Status.Overflow));
        _il.Emit(OpCodes.Ldloc, result);
    }

    /// <summary>Fails if a condition of <see cref="Operations"/> is false for the value in the stack, which stays there.</summary>
    private void Check(string condition, Kind kind, Status status)
    {
        LocalBuilder value = Keep(TypeOf(kind));
        _il.Emit(OpCodes.Ldloc, value);
        Use(condition);
        _il.Emit(OpCodes.Brfalse, Failure(status));
        _il.Emit(OpCodes.Ldloc, value);
    }
}
