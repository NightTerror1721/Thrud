using Thrud.Compiler.Text;

namespace Thrud.Compiler.Symbols;

/// <summary>
/// The intrinsics of the runtime that compiled code calls, as functions: calls to them are bound, lowered and
/// counted like any other, and the emitter writes <c>CallIntrinsic</c>. Those of strings store no references;
/// those of lists change what a list holds, so they count as functions that store references.
/// </summary>
internal static class IntrinsicFunctions
{
    private static readonly SourceText s_source = SourceText.From("", "<intrinsics>");

    public static FunctionSymbol Concat { get; } = Make("string.concat", TypeSymbol.String, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol Concat3 { get; } = Make("string.concat3", TypeSymbol.String, TypeSymbol.String, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol Concat4 { get; } = Make("string.concat4", TypeSymbol.String, TypeSymbol.String, TypeSymbol.String, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol StringEquals { get; } = Make("string.equals", TypeSymbol.Bool, TypeSymbol.String, TypeSymbol.String);

    /// <summary><c>==</c> of two references whose class shared code does not know: strings by their text, others by identity.</summary>
    public static FunctionSymbol ObjectEquals { get; } = Make("object.equals", TypeSymbol.Bool, TypeSymbol.Environment, TypeSymbol.Environment);

    /// <summary>The hash of a reference that agrees with it: a string's from its text, another object's from its identity; 0 for null.</summary>
    public static FunctionSymbol ObjectHash { get; } = Make("object.hash", TypeSymbol.I32, TypeSymbol.Environment);

    /// <summary>The text of a reference: a string itself, <c>null</c>, or the name of the class of another object.</summary>
    public static FunctionSymbol ObjectText { get; } = Make("object.to_string", TypeSymbol.String, TypeSymbol.Environment);

    /// <summary>
    /// <c>freeze(x)</c>: the object, with all that is reached from it, in place or copied. The second argument says
    /// whether the caller gives it up; the emitter decides it. It counts as one that stores references, so that
    /// no reference without its count is around.
    /// </summary>
    public static FunctionSymbol Freeze { get; } = Writing(Make("object.freeze", TypeSymbol.Environment, TypeSymbol.Environment, TypeSymbol.Bool));

    public static FunctionSymbol HashF32 { get; } = Make("math.hash_f32", TypeSymbol.I32, TypeSymbol.F32);

    /// <summary>The hash of the function of a function value, without its environment.</summary>
    public static FunctionSymbol HashFunction { get; } = Make("fn.hash", TypeSymbol.I32, TypeSymbol.FunctionPointer);

    public static FunctionSymbol HashF64 { get; } = Make("math.hash_f64", TypeSymbol.I32, TypeSymbol.F64);

    public static FunctionSymbol Compare { get; } = Make("string.compare", TypeSymbol.I32, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol Hash { get; } = Make("string.hash", TypeSymbol.I32, TypeSymbol.String);

    public static FunctionSymbol Slice { get; } = Make("string.slice", TypeSymbol.String, TypeSymbol.String, TypeSymbol.I32, TypeSymbol.I32);

    public static FunctionSymbol IndexOf { get; } = Make("string.index_of", TypeSymbol.I32, TypeSymbol.String, TypeSymbol.String, TypeSymbol.I32);

    public static FunctionSymbol StartsWith { get; } = Make("string.starts_with", TypeSymbol.Bool, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol EndsWith { get; } = Make("string.ends_with", TypeSymbol.Bool, TypeSymbol.String, TypeSymbol.String);

    public static FunctionSymbol CharCount { get; } = Make("string.char_count", TypeSymbol.I32, TypeSymbol.String);

    public static FunctionSymbol Print { get; } = Make("std.print", TypeSymbol.Void, TypeSymbol.String);

    public static FunctionSymbol IndexOutOfRange { get; } = Make("std.index_out_of_range", TypeSymbol.Void);

    public static FunctionSymbol CollectionModified { get; } = Make("std.collection_modified", TypeSymbol.Void);

    /// <summary>The functions of lists take the list as a reference of any class: the runtime checks its shape.</summary>
    private static readonly TypeSymbol s_list = TypeSymbol.I32.ListOf;

    public static FunctionSymbol ListGrow { get; } = Writing(Make("list.grow", TypeSymbol.Void, s_list, TypeSymbol.I32));

    public static FunctionSymbol ListTruncate { get; } = Writing(Make("list.truncate", TypeSymbol.Void, s_list, TypeSymbol.I32));

    public static FunctionSymbol ListInsert { get; } = Writing(Make("list.insert", TypeSymbol.Void, s_list, TypeSymbol.I32));

    public static FunctionSymbol ListRemoveAt { get; } = Writing(Make("list.remove_at", TypeSymbol.Void, s_list, TypeSymbol.I32));

    public static FunctionSymbol ListRemoveSwap { get; } = Writing(Make("list.remove_swap", TypeSymbol.Void, s_list, TypeSymbol.I32));

    /// <summary><c>array.copy(source, from, target, to, count)</c>: the two arrays are of the same type, which the runtime checks.</summary>
    public static FunctionSymbol ArrayCopy { get; } = Writing(Make("array.copy", TypeSymbol.Void, TypeSymbol.I32.ArrayOf, TypeSymbol.I32, TypeSymbol.I32.ArrayOf, TypeSymbol.I32, TypeSymbol.I32));

    /// <summary><c>array.equals(a, b, count)</c>: whether their first elements have the same bytes.</summary>
    public static FunctionSymbol ArrayEquals { get; } = Make("array.equals", TypeSymbol.Bool, TypeSymbol.I32.ArrayOf, TypeSymbol.I32.ArrayOf, TypeSymbol.I32);

    /// <summary>Gives an array of the list's element type: the call is bound with that type as its own.</summary>
    public static FunctionSymbol ListToArray { get; } = Make("list.to_array", TypeSymbol.I32.ArrayOf, s_list);

    /// <summary>
    /// The functions of maps and sets take the map as a reference of any class, as those of lists do. A key is
    /// passed as a value or as a reference, so each function that takes one has two versions.
    /// </summary>
    private static readonly TypeSymbol s_map = TypeSymbol.I32.SetOf;

    private static readonly FunctionSymbol s_find = Make("map.find", TypeSymbol.I32, s_map, TypeSymbol.U64);
    private static readonly FunctionSymbol s_findRef = Make("map.find_ref", TypeSymbol.I32, s_map, TypeSymbol.String);
    private static readonly FunctionSymbol s_insert = Writing(Make("map.insert", TypeSymbol.I32, s_map, TypeSymbol.U64));
    private static readonly FunctionSymbol s_insertRef = Writing(Make("map.insert_ref", TypeSymbol.I32, s_map, TypeSymbol.String));
    private static readonly FunctionSymbol s_at = At(Make("map.at", TypeSymbol.I32, s_map, TypeSymbol.U64), s_insert);
    private static readonly FunctionSymbol s_atRef = At(Make("map.at_ref", TypeSymbol.I32, s_map, TypeSymbol.String), s_insertRef);
    private static readonly FunctionSymbol s_add = Writing(Make("map.add", TypeSymbol.I32, s_map, TypeSymbol.U64));
    private static readonly FunctionSymbol s_addRef = Writing(Make("map.add_ref", TypeSymbol.I32, s_map, TypeSymbol.String));
    private static readonly FunctionSymbol s_remove = Writing(Make("map.remove", TypeSymbol.Bool, s_map, TypeSymbol.U64));
    private static readonly FunctionSymbol s_removeRef = Writing(Make("map.remove_ref", TypeSymbol.Bool, s_map, TypeSymbol.String));

    /// <summary>The index of the entry of a key, or -1.</summary>
    public static FunctionSymbol MapFind(TypeSymbol key) => key.IsReference ? s_findRef : s_find;

    /// <summary>The index of the entry of a key, or <c>KeyNotFoundException</c>.</summary>
    public static FunctionSymbol MapAt(TypeSymbol key) => key.IsReference ? s_atRef : s_at;

    /// <summary>The index of the entry of a key, added with a zero value when it is new.</summary>
    public static FunctionSymbol MapInsert(TypeSymbol key) => key.IsReference ? s_insertRef : s_insert;

    /// <summary>The index of a new entry for a key, or -1 when the map has it.</summary>
    public static FunctionSymbol MapAdd(TypeSymbol key) => key.IsReference ? s_addRef : s_add;

    /// <summary>Removes the entry of a key: whether there was one.</summary>
    public static FunctionSymbol MapRemove(TypeSymbol key) => key.IsReference ? s_removeRef : s_remove;

    // For keys that the script compares: it walks the entries with a hash, from the first to -1, and adds new ones.

    public static FunctionSymbol MapFirst { get; } = Make("map.first", TypeSymbol.I32, s_map, TypeSymbol.I32);

    public static FunctionSymbol MapNext { get; } = Make("map.next", TypeSymbol.I32, s_map, TypeSymbol.I32);

    public static FunctionSymbol MapAppend { get; } = Writing(Make("map.append", TypeSymbol.I32, s_map, TypeSymbol.I32));

    public static FunctionSymbol KeyNotFound { get; } = Make("std.key_not_found", TypeSymbol.Void);

    public static FunctionSymbol MapRemoveAt { get; } = Writing(Make("map.remove_at", TypeSymbol.Void, s_map, TypeSymbol.I32));

    public static FunctionSymbol MapClear { get; } = Writing(Make("map.clear", TypeSymbol.Void, s_map));

    public static FunctionSymbol MapReserve { get; } = Writing(Make("map.reserve", TypeSymbol.Void, s_map, TypeSymbol.I32));

    /// <summary>0 for a coroutine that waits to be resumed, 1 for one that is running, 2 for one that has ended.</summary>
    public static FunctionSymbol CoroutineState { get; } = Make("coroutine.state", TypeSymbol.I32, TypeSymbol.I32.GeneratorOf);

    /// <summary>Ends a coroutine that is not running, with its pending <c>finally</c> blocks.</summary>
    public static FunctionSymbol CoroutineCancel { get; } = Writing(Make("coroutine.cancel", TypeSymbol.Void, TypeSymbol.I32.GeneratorOf));

    // Those of the scheduler. The waits only say until when: the Yield that follows waits.

    private static readonly TypeSymbol s_coroutine = TypeSymbol.I32.CoroutineOf;

    /// <summary>Gives a new coroutine to the scheduler and runs it until its first wait.</summary>
    public static FunctionSymbol CoroutineStart { get; } = Writing(Make("coroutine.start", TypeSymbol.Void, s_coroutine));

    public static FunctionSymbol CoroutineCurrent { get; } = Make("coroutine.current", s_coroutine);

    public static FunctionSymbol WaitFrames { get; } = Make("coroutine.wait_frames", TypeSymbol.Void, TypeSymbol.I32);

    public static FunctionSymbol WaitTime { get; } = Make("coroutine.wait_time", TypeSymbol.Void, TypeSymbol.F64);

    public static FunctionSymbol WaitRealTime { get; } = Make("coroutine.wait_real_time", TypeSymbol.Void, TypeSymbol.F64);

    public static FunctionSymbol WaitEvent { get; } = Make("coroutine.wait_event", TypeSymbol.Void);

    /// <summary>Adds a coroutine to those whose end the next wait is for.</summary>
    public static FunctionSymbol CoroutineAwait { get; } = Make("coroutine.await", TypeSymbol.Void, s_coroutine);

    /// <summary>Whether there is something to wait for: the end of all those given, or of any.</summary>
    public static FunctionSymbol WaitEnds { get; } = Make("coroutine.wait_ends", TypeSymbol.Bool, TypeSymbol.Bool);

    public static FunctionSymbol CoroutineWake { get; } = Writing(Make("coroutine.wake", TypeSymbol.Void));

    /// <summary>What ended the last wait: the position of a coroutine, 0 for an event, -1 if the time passed.</summary>
    public static FunctionSymbol CoroutineWoken { get; } = Make("coroutine.woken", TypeSymbol.I32);

    /// <summary>0 it has not ended, 1 with its result, 2 with an exception, 3 cancelled.</summary>
    public static FunctionSymbol CoroutineOutcome { get; } = Make("coroutine.outcome", TypeSymbol.I32, s_coroutine);

    /// <summary>Throws what ended a coroutine, if it was not its return.</summary>
    public static FunctionSymbol CoroutineCheck { get; } = Make("coroutine.check", TypeSymbol.Void, s_coroutine);

    /// <summary>Where a coroutine keeps its result, or what its event gave.</summary>
    public static FunctionSymbol CoroutineValues { get; } = Make("coroutine.values", TypeSymbol.Pointer, s_coroutine);

    public static FunctionSymbol CoroutineException { get; } = Make("coroutine.exception", TypeSymbol.Environment, s_coroutine);

    // Reflection.

    public static FunctionSymbol TypeNamed { get; } = Make("type.named", TypeSymbol.Environment, TypeSymbol.String);

    public static FunctionSymbol TypeOfObject { get; } = Make("type.of_object", TypeSymbol.Environment, TypeSymbol.Environment);

    /// <summary>A list of a type, by its number, that the code named by the text could use.</summary>
    public static FunctionSymbol TypeMembers { get; } = Make("type.members", TypeSymbol.Environment, TypeSymbol.Environment, TypeSymbol.I32, TypeSymbol.String);

    public static FunctionSymbol TypeIsSubtypeOf { get; } = Make("type.is_subtype_of", TypeSymbol.Bool, TypeSymbol.Environment, TypeSymbol.Environment);

    public static FunctionSymbol FieldRead { get; } = Make("field.read", TypeSymbol.Environment, TypeSymbol.Environment, TypeSymbol.Environment);

    /// <summary>The function that makes the attribute of a class, or null; the next two, how many there are and that of each.</summary>
    public static FunctionSymbol AttributeFind { get; } = Make("attribute.find", TypeSymbol.FunctionPointer, TypeSymbol.Environment, TypeSymbol.Environment);

    public static FunctionSymbol AttributeCount { get; } = Make("attribute.count", TypeSymbol.I32, TypeSymbol.Environment);

    public static FunctionSymbol AttributeAt { get; } = Make("attribute.at", TypeSymbol.FunctionPointer, TypeSymbol.Environment, TypeSymbol.I32);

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

    // Spans: written in place by the emitter. Each call gives the span type of its elements as its own.

    private static readonly TypeSymbol s_span = TypeSymbol.I32.SpanOf;

    /// <summary>A span of all the elements of an array: <c>ArrayView</c>.</summary>
    public static FunctionSymbol SpanOfArray { get; } = Inline(Make("span.of_array", s_span, TypeSymbol.I32.ArrayOf));

    /// <summary>A span of the first elements of an array, those of a list: <c>ArrayView</c>, then the count as the length.</summary>
    public static FunctionSymbol SpanOfList { get; } = Inline(Make("span.of_list", s_span, TypeSymbol.I32.ArrayOf, TypeSymbol.I32));

    /// <summary>The part of a span from a start to an end that is not in it: <c>ViewSlice</c>, which checks both.</summary>
    public static FunctionSymbol SpanSlice { get; } = Inline(Make("span.slice", s_span, s_span, TypeSymbol.I32, TypeSymbol.I32));

    /// <summary>
    /// A span of a fixed array: the address of a place, from its reference, and the number of its elements. A
    /// value that is no place is copied to the memory of the frame first.
    /// </summary>
    public static FunctionSymbol SpanOfFixed { get; } = Inline(Make("span.of_fixed", s_span, TypeSymbol.Pointer, TypeSymbol.I32));

    /// <summary>A span of no elements, whose pointer is a place of the frame that no one reads.</summary>
    public static FunctionSymbol SpanEmpty { get; } = Inline(Make("span.empty", s_span));

    private static FunctionSymbol Inline(FunctionSymbol function)
    {
        function.FunctionKind = FunctionKind.Inline;
        return function;
    }

    private static FunctionSymbol At(FunctionSymbol function, FunctionSymbol insertion)
    {
        function.MapInsertion = insertion;
        return function;
    }

    private static FunctionSymbol Writing(FunctionSymbol function)
    {
        function.WritesReferences = true;
        return function;
    }

    private static FunctionSymbol Make(string name, TypeSymbol result, params TypeSymbol[] parameters)
    {
        var function = new FunctionSymbol(name, s_source, default, null, isPublic: false) { FunctionKind = FunctionKind.Intrinsic };
        function.ReturnType = result;
        function.Parameters = [.. parameters.Select((p, i) => new ParameterSymbol($"p{i}", s_source, default, p, i))];
        return function;
    }
}
