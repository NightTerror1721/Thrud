using System.Globalization;

namespace Thrud.Compiler.Symbols;

/// <summary>
/// A value known while compiling, in the form a register of the VM holds it: 32-bit types in the low 4 bytes
/// with the high ones zero, small integers sign- or zero-extended to 32 bits, floating point as its bits.
/// Folding works on this form, so a constant and the code that would compute it give the same bits.
/// </summary>
public readonly record struct ConstantValue(TypeSymbol Type, ulong Bits)
{
    public static ConstantValue True => new(TypeSymbol.Bool, 1);

    public static ConstantValue False => new(TypeSymbol.Bool, 0);

    public bool AsBool => Bits != 0;

    /// <summary>The same bits with the type the VM sees: the integer of an enum without data.</summary>
    public ConstantValue Scalar => Type.IsSimpleEnum ? this with { Type = Type.Scalar } : this;

    /// <summary>The value of an integer, signed or not, as a signed 64-bit number (u64 above long.MaxValue wraps).</summary>
    public long AsInt64 => Type.Special switch
    {
        SpecialType.Enum => Scalar.AsInt64,
        SpecialType.I8 => (sbyte)Bits,
        SpecialType.I16 => (short)Bits,
        SpecialType.I32 => (int)Bits,
        SpecialType.I64 => (long)Bits,
        SpecialType.U8 => (byte)Bits,
        SpecialType.U16 => (ushort)Bits,
        SpecialType.U32 or SpecialType.Char => (uint)Bits,
        _ => (long)Bits,
    };

    /// <summary>The 64-bit pattern an integer extends to: sign-extended when signed, zero-extended when not.</summary>
    public ulong AsExtended => Type.IsSimpleEnum ? Scalar.AsExtended : Type.IsSigned ? (ulong)AsInt64 : Type.Is64 ? Bits : (uint)Bits;

    public float AsSingle => BitConverter.UInt32BitsToSingle((uint)Bits);

    public double AsDouble => BitConverter.UInt64BitsToDouble(Bits);

    /// <summary>The 32 bits an instruction with a 32-bit immediate needs.</summary>
    public uint Low32 => (uint)Bits;

    /// <summary>An integer from 64 bits, wrapped to the type the way the VM wraps it.</summary>
    public static ConstantValue Integer(TypeSymbol type, ulong value) => new(type, Normalize(type, value));

    public static ConstantValue Single(float value) => new(TypeSymbol.F32, BitConverter.SingleToUInt32Bits(value));

    public static ConstantValue Double(double value) => new(TypeSymbol.F64, BitConverter.DoubleToUInt64Bits(value));

    public static ConstantValue Boolean(bool value) => value ? True : False;

    /// <summary>Keeps the bits a register of <paramref name="type"/> holds for the integer <paramref name="value"/>.</summary>
    public static ulong Normalize(TypeSymbol type, ulong value) => type.Special switch
    {
        SpecialType.Enum => Normalize(type.Scalar, value),
        SpecialType.I8 => (uint)(sbyte)value,
        SpecialType.I16 => (uint)(short)value,
        SpecialType.U8 => (byte)value,
        SpecialType.U16 => (ushort)value,
        SpecialType.I64 or SpecialType.U64 => value,
        _ => (uint)value,
    };

    /// <summary>Whether the integer <paramref name="value"/> (read as signed when <paramref name="signed"/>) fits in the type.</summary>
    public static bool Fits(TypeSymbol type, ulong value, bool signed)
    {
        if (!type.IsInteger)
        {
            return false;
        }

        if (signed && (long)value < 0)
        {
            return type.IsSigned && (long)value >= type.MinValue;
        }

        return value <= type.MaxValue;
    }

    /// <summary>The case of an enum without data that has this number, as <c>Enum.Case</c>.</summary>
    private string? CaseName
    {
        get
        {
            foreach (EnumCaseSymbol enumCase in Type.Struct!.Cases)
            {
                if (enumCase.Value.Bits == Bits)
                {
                    return $"{Type.Name}.{enumCase.Name}";
                }
            }

            return null;
        }
    }

    public override string ToString() => Type.Special switch
    {
        SpecialType.Bool => AsBool ? "true" : "false",
        SpecialType.F32 => AsSingle.ToString("R", CultureInfo.InvariantCulture),
        SpecialType.F64 => AsDouble.ToString("R", CultureInfo.InvariantCulture),
        SpecialType.Char => $"'{char.ConvertFromUtf32((int)Bits)}'",
        SpecialType.Enum => CaseName ?? $"{Type.Name}({Scalar})",
        _ when Type.IsSigned => AsInt64.ToString(CultureInfo.InvariantCulture),
        _ => AsExtended.ToString(CultureInfo.InvariantCulture),
    };
}
