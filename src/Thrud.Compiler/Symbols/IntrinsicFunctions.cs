using Thrud.Compiler.Text;

namespace Thrud.Compiler.Symbols;

/// <summary>
/// The intrinsics of the runtime that compiled code calls, as functions: calls to them are bound, lowered and
/// counted like any other, and the emitter writes <c>CallIntrinsic</c>. They store no references.
/// </summary>
internal static class IntrinsicFunctions
{
    private static readonly SourceText s_source = SourceText.From("", "<intrinsics>");

    public static FunctionSymbol Concat { get; } = Make("string.concat", TypeSymbol.String, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol Concat3 { get; } = Make("string.concat3", TypeSymbol.String, TypeSymbol.String, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol Concat4 { get; } = Make("string.concat4", TypeSymbol.String, TypeSymbol.String, TypeSymbol.String, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol StringEquals { get; } = Make("string.equals", TypeSymbol.Bool, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol Compare { get; } = Make("string.compare", TypeSymbol.I32, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol Hash { get; } = Make("string.hash", TypeSymbol.I32, TypeSymbol.String);

    public static FunctionSymbol Slice { get; } = Make("string.slice", TypeSymbol.String, TypeSymbol.String, TypeSymbol.I32, TypeSymbol.I32);

    public static FunctionSymbol IndexOf { get; } = Make("string.index_of", TypeSymbol.I32, TypeSymbol.String, TypeSymbol.String, TypeSymbol.I32);

    public static FunctionSymbol StartsWith { get; } = Make("string.starts_with", TypeSymbol.Bool, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol EndsWith { get; } = Make("string.ends_with", TypeSymbol.Bool, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol CharCount { get; } = Make("string.char_count", TypeSymbol.I32, TypeSymbol.String);

    public static FunctionSymbol Print { get; } = Make("std.print", TypeSymbol.Void, TypeSymbol.String);

    private static readonly FunctionSymbol s_fromBool = Make("string.from_bool", TypeSymbol.String, TypeSymbol.Bool);
    private static readonly FunctionSymbol s_fromChar = Make("string.from_char", TypeSymbol.String, TypeSymbol.Char);
    private static readonly FunctionSymbol s_fromI32 = Make("string.from_i32", TypeSymbol.String, TypeSymbol.I32);
    private static readonly FunctionSymbol s_fromU32 = Make("string.from_u32", TypeSymbol.String, TypeSymbol.U32);
    private static readonly FunctionSymbol s_fromI64 = Make("string.from_i64", TypeSymbol.String, TypeSymbol.I64);
    private static readonly FunctionSymbol s_fromU64 = Make("string.from_u64", TypeSymbol.String, TypeSymbol.U64);
    private static readonly FunctionSymbol s_fromF32 = Make("string.from_f32", TypeSymbol.String, TypeSymbol.F32);
    private static readonly FunctionSymbol s_fromF64 = Make("string.from_f64", TypeSymbol.String, TypeSymbol.F64);

    /// <summary>
    /// The intrinsic that writes a value of the type as text, and the type its argument converts to first (small
    /// integers widen); null when the type has none yet.
    /// </summary>
    public static FunctionSymbol? TextOf(TypeSymbol type, out TypeSymbol argument)
    {
        argument = type;
        switch (type.Special)
        {
            case SpecialType.Bool:
                return s_fromBool;
            case SpecialType.Char:
                return s_fromChar;
            case SpecialType.I8 or SpecialType.I16 or SpecialType.I32:
                argument = TypeSymbol.I32;
                return s_fromI32;
            case SpecialType.U8 or SpecialType.U16 or SpecialType.U32:
                argument = TypeSymbol.U32;
                return s_fromU32;
            case SpecialType.I64:
                return s_fromI64;
            case SpecialType.U64:
                return s_fromU64;
            case SpecialType.F32:
                return s_fromF32;
            case SpecialType.F64:
                return s_fromF64;
            default:
                return null;
        }
    }

    private static FunctionSymbol Make(string name, TypeSymbol result, params TypeSymbol[] parameters)
    {
        var function = new FunctionSymbol(name, s_source, default, null, isPublic: false) { FunctionKind = FunctionKind.Intrinsic };
        function.ReturnType = result;
        function.Parameters = [.. parameters.Select((p, i) => new ParameterSymbol($"p{i}", s_source, default, p, i))];
        return function;
    }
}
