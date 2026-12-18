using System.Collections.Frozen;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Symbols;

/// <summary>The types the compiler knows. Later phases add structs, classes and the type constructors.</summary>
public enum SpecialType : byte
{
    /// <summary>The type of an expression that already has an error: it converts to anything, silently.</summary>
    Error,
    Void,
    Never,
    Bool,
    Char,
    I8,
    I16,
    I32,
    I64,
    U8,
    U16,
    U32,
    U64,
    F32,
    F64,
}

/// <summary>
/// A type. Types are interned, so two types are the same exactly when they are the same object.
/// </summary>
public sealed class TypeSymbol
{
    private static readonly TypeSymbol[] s_special = [.. Enum.GetValues<SpecialType>().Select(t => new TypeSymbol(t))];

    private static readonly FrozenDictionary<string, TypeSymbol> s_byName = new Dictionary<string, TypeSymbol>
    {
        ["bool"] = Bool,
        ["char"] = Char,
        ["int"] = I32,
        ["i8"] = I8,
        ["i16"] = I16,
        ["i32"] = I32,
        ["i64"] = I64,
        ["u8"] = U8,
        ["u16"] = U16,
        ["u32"] = U32,
        ["u64"] = U64,
        ["float"] = F32,
        ["f32"] = F32,
        ["f64"] = F64,
        ["void"] = Void,
        ["never"] = Never,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private TypeSymbol(SpecialType special) => Special = special;

    public static TypeSymbol Error => s_special[(int)SpecialType.Error];

    public static TypeSymbol Void => s_special[(int)SpecialType.Void];

    public static TypeSymbol Never => s_special[(int)SpecialType.Never];

    public static TypeSymbol Bool => s_special[(int)SpecialType.Bool];

    public static TypeSymbol Char => s_special[(int)SpecialType.Char];

    public static TypeSymbol I8 => s_special[(int)SpecialType.I8];

    public static TypeSymbol I16 => s_special[(int)SpecialType.I16];

    public static TypeSymbol I32 => s_special[(int)SpecialType.I32];

    public static TypeSymbol I64 => s_special[(int)SpecialType.I64];

    public static TypeSymbol U8 => s_special[(int)SpecialType.U8];

    public static TypeSymbol U16 => s_special[(int)SpecialType.U16];

    public static TypeSymbol U32 => s_special[(int)SpecialType.U32];

    public static TypeSymbol U64 => s_special[(int)SpecialType.U64];

    public static TypeSymbol F32 => s_special[(int)SpecialType.F32];

    public static TypeSymbol F64 => s_special[(int)SpecialType.F64];

    public SpecialType Special { get; }

    /// <summary>The name used in messages: <c>int</c> and <c>float</c>, never <c>i32</c> and <c>f32</c>.</summary>
    public string Name => Special switch
    {
        SpecialType.Error => "?",
        SpecialType.I32 => "int",
        SpecialType.F32 => "float",
        _ => Special.ToString().ToLowerInvariant(),
    };

    public bool IsError => Special == SpecialType.Error;

    public bool IsVoid => Special == SpecialType.Void;

    public bool IsInteger => Special is >= SpecialType.I8 and <= SpecialType.U64;

    public bool IsSigned => Special is >= SpecialType.I8 and <= SpecialType.I64;

    public bool IsUnsigned => Special is >= SpecialType.U8 and <= SpecialType.U64;

    public bool IsFloat => Special is SpecialType.F32 or SpecialType.F64;

    public bool IsNumeric => IsInteger || IsFloat;

    /// <summary>Whether the type has a value that a register can hold: not void, never or an error.</summary>
    public bool HasValue => Special >= SpecialType.Bool;

    /// <summary>Bits of an integer or floating-point type; 32 for bool and char, which use the 32-bit opcodes.</summary>
    public int Bits => Special switch
    {
        SpecialType.I8 or SpecialType.U8 => 8,
        SpecialType.I16 or SpecialType.U16 => 16,
        SpecialType.I64 or SpecialType.U64 or SpecialType.F64 => 64,
        _ => 32,
    };

    /// <summary>Whether the VM works on it with the 64-bit opcodes.</summary>
    public bool Is64 => Bits == 64;

    /// <summary>An integer of 8 or 16 bits, kept as a valid 32-bit value and wrapped after operations.</summary>
    public bool IsSmallInteger => IsInteger && Bits < 32;

    public long MinValue => Special switch
    {
        SpecialType.I8 => sbyte.MinValue,
        SpecialType.I16 => short.MinValue,
        SpecialType.I32 => int.MinValue,
        SpecialType.I64 => long.MinValue,
        _ => 0,
    };

    public ulong MaxValue => Special switch
    {
        SpecialType.I8 => (ulong)sbyte.MaxValue,
        SpecialType.I16 => (ulong)short.MaxValue,
        SpecialType.I32 => int.MaxValue,
        SpecialType.I64 => long.MaxValue,
        SpecialType.U8 => byte.MaxValue,
        SpecialType.U16 => ushort.MaxValue,
        SpecialType.U32 => uint.MaxValue,
        SpecialType.U64 => ulong.MaxValue,
        _ => 0,
    };

    /// <summary>The name of the type in a signature of the module file.</summary>
    public string SignatureName => Special switch
    {
        SpecialType.Bool => "bool",
        SpecialType.Char => "char",
        _ => Special.ToString().ToLowerInvariant(),
    };

    /// <summary>How a global or field of this type is stored.</summary>
    public FieldKind FieldKind => Special switch
    {
        SpecialType.Bool => FieldKind.Bool,
        SpecialType.Char => FieldKind.Char,
        SpecialType.I8 => FieldKind.I8,
        SpecialType.I16 => FieldKind.I16,
        SpecialType.I32 => FieldKind.I32,
        SpecialType.I64 => FieldKind.I64,
        SpecialType.U8 => FieldKind.U8,
        SpecialType.U16 => FieldKind.U16,
        SpecialType.U32 => FieldKind.U32,
        SpecialType.U64 => FieldKind.U64,
        SpecialType.F32 => FieldKind.F32,
        SpecialType.F64 => FieldKind.F64,
        _ => throw new InvalidOperationException($"{Name} has no storage."),
    };

    /// <summary>Bytes in memory.</summary>
    public int Size => Special switch
    {
        SpecialType.Bool or SpecialType.I8 or SpecialType.U8 => 1,
        SpecialType.I16 or SpecialType.U16 => 2,
        _ => Bits / 8,
    };

    /// <summary>A predefined type by its name, such as <c>int</c> or <c>u8</c>, or null.</summary>
    public static TypeSymbol? FromName(ReadOnlySpan<char> name) =>
        s_byName.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out TypeSymbol? type) ? type : null;

    /// <summary>Whether every value of this integer type is also a value of <paramref name="other"/>.</summary>
    public bool FitsIn(TypeSymbol other) => IsInteger && other.IsInteger
        && (IsSigned == other.IsSigned ? Bits <= other.Bits : IsUnsigned && Bits < other.Bits);

    public override string ToString() => Name;
}
