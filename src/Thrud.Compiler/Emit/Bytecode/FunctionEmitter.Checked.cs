using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>
/// Arithmetic and conversions inside <c>checked</c>. The small integers are computed in 32 bits, where no
/// operation on them loses anything, and their range is checked after. A destination is written only by the last
/// instruction, so a variable keeps its value when the operation throws.
/// </summary>
internal sealed partial class FunctionEmitter
{
    private int EmitCheckedArithmetic(BinaryOperator op, TypeSymbol type, BoundExpression left, BoundExpression right, int? destination)
    {
        // An addition or subtraction of a constant; the small integers also multiply by one.
        if (right.Constant is { } constant && (op != BinaryOperator.Multiply || type.IsSmallInteger)
            && FitsImmediate(type, constant, out int k) && (op != BinaryOperator.Subtract || k != short.MinValue)
            && (type.IsSigned || k >= 0))
        {
            int operand = EmitExpression(left, null);
            OpCode immediate = op == BinaryOperator.Multiply ? OpCode.MulK32 : type.Special switch
            {
                SpecialType.I32 => OpCode.AddKChkS32,
                SpecialType.U32 => OpCode.AddKChkU32,
                SpecialType.I64 => OpCode.AddKChkS64,
                SpecialType.U64 => OpCode.AddKChkU64,
                _ => OpCode.AddK32,
            };
            return EmitInRange(immediate, type, operand, (ushort)(short)(op == BinaryOperator.Subtract ? -k : k), destination);
        }

        int a = EmitLeft(left, right);
        int b = EmitExpression(right, null);
        return EmitInRange(type.IsSmallInteger ? ArithmeticOp(op, type) : CheckedOp(op, type), type, a, b, destination);
    }

    /// <summary>0 - x. For the small integers, whose negation always fits 32 bits, a plain one.</summary>
    private int EmitCheckedNegation(TypeSymbol type, int operand, int? destination)
    {
        if (type.IsSmallInteger)
        {
            return EmitInRange(OpCode.Neg32, type, operand, 0, destination);
        }

        int zero = NewVirtual();
        Instruction(OpCode.LoadK32, zero, wide: 0);
        return EmitInRange(CheckedOp(BinaryOperator.Subtract, type), type, zero, operand, destination);
    }

    private int EmitInRange(OpCode op, TypeSymbol type, int a, int b, int? destination)
    {
        if (RangeCheckOf(type) is not { } check)
        {
            int target = destination ?? NewVirtual();
            Instruction(op, target, a, b);
            return target;
        }

        int whole = NewVirtual();
        Instruction(op, whole, a, b);
        int result = destination ?? whole;
        Instruction(check, result, whole);
        return result;
    }

    private int EmitCheckedConversion(TypeSymbol from, TypeSymbol to, int source, int? destination)
    {
        // At most three: f32 to f64, to 32 bits, and to a smaller integer; or to 32 bits, the sign, and a smaller one.
        Span<OpCode> steps = stackalloc OpCode[3];
        int count = 0;
        if (from.IsFloat)
        {
            if (from == TypeSymbol.F32)
            {
                steps[count++] = OpCode.ConvF32ToF64;
            }

            steps[count++] = to.Special switch
            {
                SpecialType.I64 => OpCode.ConvChkF64ToS64,
                SpecialType.U64 => OpCode.ConvChkF64ToU64,
                SpecialType.U32 => OpCode.ConvChkF64ToU32,
                _ => OpCode.ConvChkF64ToS32,
            };
        }
        else if (to.Is64)
        {
            // Only the sign can be wrong; the 32-bit check leaves the value extended with zeros.
            steps[count++] = from.Is64 ? OpCode.ChkSign64 : OpCode.ChkSign32;
        }
        else
        {
            bool signed = from.IsSigned;
            if (from.Is64)
            {
                signed &= to.IsSigned;
                steps[count++] = signed ? OpCode.Chk64ToS32 : OpCode.Chk64ToU32;
            }

            // A negative value is out of u32, and an unsigned one with its top bit set out of i32 and what is smaller.
            // The checks of u8 and u16 read it as unsigned, so they see both.
            if (signed ? to == TypeSymbol.U32 : to.IsSigned && from.Bits >= 32)
            {
                steps[count++] = OpCode.ChkSign32;
            }
        }

        if (RangeCheckOf(to) is { } check)
        {
            steps[count++] = check;
        }

        int target = destination ?? NewVirtual();
        for (int i = 0; i < count; i++)
        {
            int next = i == count - 1 ? target : NewVirtual();
            Instruction(steps[i], next, source);
            source = next;
        }

        return target;
    }

    private static OpCode? RangeCheckOf(TypeSymbol type) => type.Special switch
    {
        SpecialType.I8 => OpCode.Chk8S,
        SpecialType.U8 => OpCode.Chk8U,
        SpecialType.I16 => OpCode.Chk16S,
        SpecialType.U16 => OpCode.Chk16U,
        _ => null,
    };

    private static OpCode CheckedOp(BinaryOperator op, TypeSymbol type) => (op, type.Special) switch
    {
        (BinaryOperator.Add, SpecialType.I32) => OpCode.AddChkS32,
        (BinaryOperator.Add, SpecialType.U32) => OpCode.AddChkU32,
        (BinaryOperator.Add, SpecialType.I64) => OpCode.AddChkS64,
        (BinaryOperator.Add, _) => OpCode.AddChkU64,
        (BinaryOperator.Subtract, SpecialType.I32) => OpCode.SubChkS32,
        (BinaryOperator.Subtract, SpecialType.U32) => OpCode.SubChkU32,
        (BinaryOperator.Subtract, SpecialType.I64) => OpCode.SubChkS64,
        (BinaryOperator.Subtract, _) => OpCode.SubChkU64,
        (_, SpecialType.I32) => OpCode.MulChkS32,
        (_, SpecialType.U32) => OpCode.MulChkU32,
        (_, SpecialType.I64) => OpCode.MulChkS64,
        _ => OpCode.MulChkU64,
    };
}
