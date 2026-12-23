using System.Globalization;
using System.Text;
using System.Text.Unicode;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>
/// Functions that the runtime itself offers to every script through <see cref="OpCode.CallIntrinsic"/>.
/// Arguments are borrowed and results counted, as in any call. Those whose cost depends on their input
/// take it from the instruction budget.
/// </summary>
public static unsafe partial class Intrinsics
{
    private static readonly Entry[] s_table =
    [
        new("math.sin_f32", "(f32) -> (f32)", &SinF32),
        new("math.cos_f32", "(f32) -> (f32)", &CosF32),
        new("math.tan_f32", "(f32) -> (f32)", &TanF32),
        new("math.asin_f32", "(f32) -> (f32)", &AsinF32),
        new("math.acos_f32", "(f32) -> (f32)", &AcosF32),
        new("math.atan_f32", "(f32) -> (f32)", &AtanF32),
        new("math.atan2_f32", "(f32, f32) -> (f32)", &Atan2F32),
        new("math.exp_f32", "(f32) -> (f32)", &ExpF32),
        new("math.log_f32", "(f32) -> (f32)", &LogF32),
        new("math.pow_f32", "(f32, f32) -> (f32)", &PowF32),
        new("math.sin_f64", "(f64) -> (f64)", &SinF64),
        new("math.cos_f64", "(f64) -> (f64)", &CosF64),
        new("math.tan_f64", "(f64) -> (f64)", &TanF64),
        new("math.asin_f64", "(f64) -> (f64)", &AsinF64),
        new("math.acos_f64", "(f64) -> (f64)", &AcosF64),
        new("math.atan_f64", "(f64) -> (f64)", &AtanF64),
        new("math.atan2_f64", "(f64, f64) -> (f64)", &Atan2F64),
        new("math.exp_f64", "(f64) -> (f64)", &ExpF64),
        new("math.log_f64", "(f64) -> (f64)", &LogF64),
        new("math.pow_f64", "(f64, f64) -> (f64)", &PowF64),
        new("string.concat", "(ref, ref) -> (ref)", &StringConcat),
        new("string.equals", "(ref, ref) -> (bool)", &StringEquals),
        new("string.compare", "(ref, ref) -> (i32)", &StringCompare),
        new("string.hash", "(ref) -> (u32)", &StringHash),
        new("string.slice", "(ref, i32, i32) -> (ref)", &StringSlice),
        new("string.index_of", "(ref, ref, i32) -> (i32)", &StringIndexOf),
        new("string.is_ascii", "(ref) -> (bool)", &StringIsAscii),
        new("string.from_bool", "(bool) -> (ref)", &StringFromBool),
        new("string.from_char", "(char) -> (ref)", &StringFromChar),
        new("string.from_i32", "(i32) -> (ref)", &StringFromI32),
        new("string.from_u32", "(u32) -> (ref)", &StringFromU32),
        new("string.from_i64", "(i64) -> (ref)", &StringFromI64),
        new("string.from_u64", "(u64) -> (ref)", &StringFromU64),
        new("string.from_f32", "(f32) -> (ref)", &StringFromF32),
        new("string.from_f64", "(f64) -> (ref)", &StringFromF64),
        new("string.to_i64", "(ref) -> (bool, i64)", &StringToI64),
        new("string.to_f64", "(ref) -> (bool, f64)", &StringToF64),
        new("string.from_utf8", "(ref, i32) -> (ref)", &StringFromUtf8),
        new("string.copy_to", "(ref, ref, i32) -> ()", &StringCopyTo),
        new("array.copy", "(ref, i32, ref, i32, i32) -> ()", &ArrayCopy),
        new("coroutine.state", "(ref) -> (i32)", &CoroutineStateOf),
        new("string.concat3", "(ref, ref, ref) -> (ref)", &StringConcat3),
        new("string.concat4", "(ref, ref, ref, ref) -> (ref)", &StringConcat4),
        new("string.starts_with", "(ref, ref) -> (bool)", &StringStartsWith),
        new("string.ends_with", "(ref, ref) -> (bool)", &StringEndsWith),
        new("string.char_count", "(ref) -> (i32)", &StringCharCount),
        new("std.print", "(ref) -> ()", &Print),
        new("list.grow", "(ref, i32) -> ()", &ListGrow),
        new("list.truncate", "(ref, i32) -> ()", &ListTruncate),
        new("list.insert", "(ref, i32) -> ()", &ListInsert),
        new("list.remove_at", "(ref, i32) -> ()", &ListRemoveAt),
        new("list.remove_swap", "(ref, i32) -> ()", &ListRemoveSwap),
        new("list.to_array", "(ref) -> (ref)", &ListToArray),
        new("std.index_out_of_range", "() -> ()", &IndexOutOfRange),
        new("std.collection_modified", "() -> ()", &CollectionModified),
        new("map.find", "(ref, u64) -> (i32)", &MapFind),
        new("map.find_ref", "(ref, ref) -> (i32)", &MapFind),
        new("map.at", "(ref, u64) -> (i32)", &MapAt),
        new("map.at_ref", "(ref, ref) -> (i32)", &MapAt),
        new("map.insert", "(ref, u64) -> (i32)", &MapInsert),
        new("map.insert_ref", "(ref, ref) -> (i32)", &MapInsert),
        new("map.add", "(ref, u64) -> (i32)", &MapAdd),
        new("map.add_ref", "(ref, ref) -> (i32)", &MapAdd),
        new("map.remove", "(ref, u64) -> (bool)", &MapRemove),
        new("map.remove_ref", "(ref, ref) -> (bool)", &MapRemove),
        new("map.remove_at", "(ref, i32) -> ()", &MapRemoveAt),
        new("map.clear", "(ref) -> ()", &MapClear),
        new("map.reserve", "(ref, i32) -> ()", &MapReserve),
        new("object.equals", "(ref, ref) -> (bool)", &ObjectEquals),
        new("object.hash", "(ref) -> (i32)", &ObjectHash),
        new("math.hash_f32", "(f32) -> (i32)", &HashF32),
        new("math.hash_f64", "(f64) -> (i32)", &HashF64),
        new("fn.hash", "(fn) -> (i32)", &HashFunction),
        new("map.first", "(ref, i32) -> (i32)", &MapFirst),
        new("map.next", "(ref, i32) -> (i32)", &MapNext),
        new("map.append", "(ref, i32) -> (i32)", &MapAppend),
        new("std.key_not_found", "() -> ()", &KeyNotFound),
        new("object.to_string", "(ref) -> (ref)", &ObjectToString),
        new("array.equals", "(ref, ref, i32) -> (bool)", &ArrayEquals),
        new("coroutine.cancel", "(ref) -> ()", &CoroutineCancel),
        new("coroutine.start", "(ref) -> ()", &CoroutineStart),
        new("coroutine.current", "() -> (ref)", &CoroutineCurrent),
        new("coroutine.wait_frames", "(i32) -> ()", &WaitFrames),
        new("coroutine.wait_time", "(f64) -> ()", &WaitTime),
        new("coroutine.wait_real_time", "(f64) -> ()", &WaitRealTime),
        new("coroutine.wait_event", "() -> ()", &WaitEvent),
        new("coroutine.await", "(ref) -> ()", &CoroutineAwait),
        new("coroutine.wait_ends", "(bool) -> (bool)", &WaitEnds),
        new("coroutine.wake", "() -> ()", &CoroutineWake),
        new("coroutine.woken", "() -> (i32)", &CoroutineWoken),
        new("coroutine.outcome", "(ref) -> (i32)", &CoroutineOutcome),
        new("coroutine.check", "(ref) -> ()", &CoroutineCheck),
        new("coroutine.values", "(ref) -> (ptr)", &CoroutineValues),
        new("coroutine.exception", "(ref) -> (ref)", &CoroutineException),
        new("type.named", "(ref) -> (ref)", &TypeNamed),
        new("type.of_object", "(ref) -> (ref)", &TypeOfObject),
        new("type.members", "(ref, i32, ref) -> (ref)", &TypeMembers),
        new("type.is_subtype_of", "(ref, ref) -> (bool)", &TypeIsSubtypeOf),
        new("field.read", "(ref, ref) -> (ref)", &FieldRead),
        new("attribute.find", "(ref, ref) -> (fn)", &AttributeFind),
        new("attribute.count", "(ref) -> (i32)", &AttributeCount),
        new("attribute.at", "(ref, i32) -> (fn)", &AttributeAt),
        new("object.freeze", "(ref, bool) -> (ref)", &Freeze),
    ];

    private static readonly Dictionary<string, int> s_ids =
        Enumerable.Range(0, s_table.Length).ToDictionary(i => s_table[i].Name);

    public static int Count => s_table.Length;

    /// <returns>The name, or null if there is no such intrinsic.</returns>
    public static string? NameOf(int id) => (uint)id < (uint)s_table.Length ? s_table[id].Name : null;

    public static Signature SignatureOf(int id) => s_table[id].Signature;

    /// <returns>The ID, or -1 if there is no such intrinsic.</returns>
    public static int Find(string name) => s_ids.GetValueOrDefault(name, -1);

    internal static void CopyTable(delegate*<ExecState*, ulong*, Status>* target)
    {
        for (int i = 0; i < s_table.Length; i++)
        {
            target[i] = s_table[i].Function;
        }
    }

    private static float F32(ulong value) => BitConverter.UInt32BitsToSingle((uint)value);

    private static double F64(ulong value) => BitConverter.UInt64BitsToDouble(value);

    private static Status Return(ulong* w, float value)
    {
        *w = BitConverter.SingleToUInt32Bits(value);
        return Status.Ok;
    }

    private static Status Return(ulong* w, double value)
    {
        *w = BitConverter.DoubleToUInt64Bits(value);
        return Status.Ok;
    }

    private static Status Return(ulong* w, int value)
    {
        *w = (uint)value;
        return Status.Ok;
    }

    private static Status Return(ulong* w, bool value) => Return(w, value ? 1 : 0);

    private static Status Return(ulong* w, ObjectHeader* value)
    {
        *w = (ulong)value;
        return value == null ? Status.OutOfMemory : Status.Ok;
    }

    private static Status SinF32(ExecState* s, ulong* w) => Return(w, MathF.Sin(F32(w[0])));

    private static Status CosF32(ExecState* s, ulong* w) => Return(w, MathF.Cos(F32(w[0])));

    private static Status TanF32(ExecState* s, ulong* w) => Return(w, MathF.Tan(F32(w[0])));

    private static Status AsinF32(ExecState* s, ulong* w) => Return(w, MathF.Asin(F32(w[0])));

    private static Status AcosF32(ExecState* s, ulong* w) => Return(w, MathF.Acos(F32(w[0])));

    private static Status AtanF32(ExecState* s, ulong* w) => Return(w, MathF.Atan(F32(w[0])));

    private static Status Atan2F32(ExecState* s, ulong* w) => Return(w, MathF.Atan2(F32(w[0]), F32(w[1])));

    private static Status ExpF32(ExecState* s, ulong* w) => Return(w, MathF.Exp(F32(w[0])));

    private static Status LogF32(ExecState* s, ulong* w) => Return(w, MathF.Log(F32(w[0])));

    private static Status PowF32(ExecState* s, ulong* w) => Return(w, MathF.Pow(F32(w[0]), F32(w[1])));

    private static Status SinF64(ExecState* s, ulong* w) => Return(w, Math.Sin(F64(w[0])));

    private static Status CosF64(ExecState* s, ulong* w) => Return(w, Math.Cos(F64(w[0])));

    private static Status TanF64(ExecState* s, ulong* w) => Return(w, Math.Tan(F64(w[0])));

    private static Status AsinF64(ExecState* s, ulong* w) => Return(w, Math.Asin(F64(w[0])));

    private static Status AcosF64(ExecState* s, ulong* w) => Return(w, Math.Acos(F64(w[0])));

    private static Status AtanF64(ExecState* s, ulong* w) => Return(w, Math.Atan(F64(w[0])));

    private static Status Atan2F64(ExecState* s, ulong* w) => Return(w, Math.Atan2(F64(w[0]), F64(w[1])));

    private static Status ExpF64(ExecState* s, ulong* w) => Return(w, Math.Exp(F64(w[0])));

    private static Status LogF64(ExecState* s, ulong* w) => Return(w, Math.Log(F64(w[0])));

    private static Status PowF64(ExecState* s, ulong* w) => Return(w, Math.Pow(F64(w[0]), F64(w[1])));

    /// <summary>Charges work that is proportional to a number of bytes.</summary>
    private static void Charge(ExecState* s, long bytes) => s->Budget -= bytes >> 4;

    private static Status StringConcat(ExecState* s, ulong* w)
    {
        ReadOnlySpan<byte> left = Strings.Bytes(w[0]), right = Strings.Bytes(w[1]);
        long length = (long)left.Length + right.Length;
        if (length > int.MaxValue)
        {
            return Status.OutOfMemory;
        }

        Charge(s, length);
        ObjectHeader* result = Strings.CreateUninitialized(s, (int)length, Strings.IsAscii(w[0]) && Strings.IsAscii(w[1]));
        if (result != null)
        {
            var target = new Span<byte>(result + 1, (int)length);
            left.CopyTo(target);
            right.CopyTo(target[left.Length..]);
        }

        return Return(w, result);
    }

    private static Status StringConcat3(ExecState* s, ulong* w) => Concat(s, w, 3);

    private static Status StringConcat4(ExecState* s, ulong* w) => Concat(s, w, 4);

    /// <summary>Joins the strings of the first <paramref name="count"/> arguments into one, sized ahead.</summary>
    private static Status Concat(ExecState* s, ulong* w, int count)
    {
        long length = 0;
        bool isAscii = true;
        for (int i = 0; i < count; i++)
        {
            length += ((ObjectHeader*)w[i])->Length;
            isAscii &= Strings.IsAscii(w[i]);
        }

        if (length > int.MaxValue)
        {
            return Status.OutOfMemory;
        }

        Charge(s, length);
        ObjectHeader* result = Strings.CreateUninitialized(s, (int)length, isAscii);
        if (result != null)
        {
            var target = new Span<byte>(result + 1, (int)length);
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> part = Strings.Bytes(w[i]);
                part.CopyTo(target);
                target = target[part.Length..];
            }
        }

        return Return(w, result);
    }

    private static Status StringStartsWith(ExecState* s, ulong* w)
    {
        ReadOnlySpan<byte> prefix = Strings.Bytes(w[1]);
        Charge(s, prefix.Length);
        return Return(w, Strings.Bytes(w[0]).StartsWith(prefix));
    }

    private static Status StringEndsWith(ExecState* s, ulong* w)
    {
        ReadOnlySpan<byte> suffix = Strings.Bytes(w[1]);
        Charge(s, suffix.Length);
        return Return(w, Strings.Bytes(w[0]).EndsWith(suffix));
    }

    /// <summary>The characters, which in valid UTF-8 are the bytes that do not continue one.</summary>
    private static Status StringCharCount(ExecState* s, ulong* w)
    {
        ReadOnlySpan<byte> bytes = Strings.Bytes(w[0]);
        if (Strings.IsAscii(w[0]))
        {
            return Return(w, bytes.Length);
        }

        Charge(s, bytes.Length);
        int count = 0;
        foreach (byte b in bytes)
        {
            count += (b & 0xC0) != 0x80 ? 1 : 0;
        }

        return Return(w, count);
    }

    /// <summary>A line to <see cref="Instance.Output"/>, which drops it when the host gives none.</summary>
    private static Status Print(ExecState* s, ulong* w)
    {
        ReadOnlySpan<byte> bytes = Strings.Bytes(w[0]);
        Charge(s, bytes.Length);
        try
        {
            s->Host.Instance.Print(bytes);
            return Status.Ok;
        }
        catch (Exception e)
        {
            return s->Host.Instance.SetHostError(e.GetType().FullName ?? "", e.Message);
        }
    }

    /// <summary>Either side may be null, which equals only null: <c>string?</c> compares with no test before.</summary>
    private static Status StringEquals(ExecState* s, ulong* w)
    {
        if (w[0] == w[1])
        {
            return Return(w, true);
        }

        if (w[0] == 0 || w[1] == 0)
        {
            return Return(w, false);
        }

        ReadOnlySpan<byte> left = Strings.Bytes(w[0]);
        Charge(s, left.Length);
        return Return(w, left.SequenceEqual(Strings.Bytes(w[1])));
    }

    /// <summary>For generic code that does not know what it compares: strings by their text, other objects by identity.</summary>
    private static Status ObjectEquals(ExecState* s, ulong* w) =>
        w[0] != 0 && w[1] != 0 && IsString(w[0]) && IsString(w[1]) ? StringEquals(s, w) : Return(w, w[0] == w[1]);

    /// <summary>The hash that agrees with <see cref="ObjectEquals"/>, and with the keys of maps: a string's from its text, another object's from its identity.</summary>
    private static Status ObjectHash(ExecState* s, ulong* w) => Return(w, ReferenceKeyOf(s, w[0]).Hash);

    /// <summary>A string itself, <c>null</c> for null, a <c>Type</c> its name, and for another object the name of its class.</summary>
    private static Status ObjectToString(ExecState* s, ulong* w)
    {
        if (w[0] == 0)
        {
            return Return(w, Strings.Create(s, "null"u8));
        }

        if (IsString(w[0]))
        {
            Heap.Retain(w[0]);
            return Return(w, (ObjectHeader*)w[0]);
        }

        if (((ObjectHeader*)w[0])->Type == (int)StandardType.Type)
        {
            ulong typeName = ((TypeObjectData*)((ObjectHeader*)w[0] + 1))->Name;
            Heap.Retain(typeName);
            return Return(w, (ObjectHeader*)typeName);
        }

        byte[] name = s->Host.Instance.Utf8NameOf(((ObjectHeader*)w[0])->Type);
        Charge(s, name.Length);
        return Return(w, Strings.Create(s, name));
    }

    /// <summary>From the bits of the number, with 0.0 and -0.0 as one and every NaN as another.</summary>
    private static Status HashF32(ExecState* s, ulong* w) => Return(w, Mix(SmallOrFloatKey(MapShape.KeyF32, w[0])));

    private static Status HashFunction(ExecState* s, ulong* w) => Return(w, Mix(w[0]));

    private static Status HashF64(ExecState* s, ulong* w) => Return(w, Mix(SmallOrFloatKey(MapShape.KeyF64, w[0])));

    private static bool IsString(ulong reference) =>
        (StandardType)((ObjectHeader*)reference)->Type is StandardType.String or StandardType.AsciiString;

    private static Status StringCompare(ExecState* s, ulong* w)
    {
        ReadOnlySpan<byte> left = Strings.Bytes(w[0]), right = Strings.Bytes(w[1]);
        Charge(s, Math.Min(left.Length, right.Length));
        return Return(w, Math.Sign(left.SequenceCompareTo(right)));
    }

    /// <summary>FNV-1a over 4-byte blocks. The same on every platform, because saved data may depend on it.</summary>
    private static Status StringHash(ExecState* s, ulong* w)
    {
        ReadOnlySpan<byte> bytes = Strings.Bytes(w[0]);
        Charge(s, bytes.Length);
        return Return(w, (int)Strings.Hash(bytes));
    }

    /// <summary>Positions are in bytes and must not split a character.</summary>
    private static Status StringSlice(ExecState* s, ulong* w)
    {
        ReadOnlySpan<byte> bytes = Strings.Bytes(w[0]);
        int start = (int)w[1], length = (int)w[2];
        if (start < 0 || length < 0 || (long)start + length > bytes.Length
            || IsContinuation(bytes, start) || IsContinuation(bytes, start + length))
        {
            return Status.IndexOutOfRange;
        }

        Charge(s, length);
        return Return(w, Strings.Create(s, bytes.Slice(start, length)));

        static bool IsContinuation(ReadOnlySpan<byte> bytes, int index) =>
            index < bytes.Length && (bytes[index] & 0xC0) == 0x80;
    }

    private static Status StringIndexOf(ExecState* s, ulong* w)
    {
        ReadOnlySpan<byte> bytes = Strings.Bytes(w[0]);
        int start = (int)w[2];
        if ((uint)start > (uint)bytes.Length)
        {
            return Status.IndexOutOfRange;
        }

        // Repetitive strings can match most of a long pattern at every position. So only the start of the
        // pattern is searched directly, and what is compared after it is charged each time.
        const int MaxDirect = 16;
        ReadOnlySpan<byte> pattern = Strings.Bytes(w[1]);
        if (pattern.Length <= MaxDirect)
        {
            Charge(s, bytes.Length - start);
            int index = bytes[start..].IndexOf(pattern);
            return Return(w, index < 0 ? -1 : index + start);
        }

        ReadOnlySpan<byte> head = pattern[..MaxDirect], tail = pattern[MaxDirect..];
        while (s->Budget >= 0)
        {
            int skipped = bytes[start..].IndexOf(head);
            if (skipped < 0 || bytes.Length - start - skipped < pattern.Length)
            {
                Charge(s, bytes.Length - start);
                return Return(w, -1);
            }

            start += skipped;
            int equal = bytes[(start + MaxDirect)..].CommonPrefixLength(tail);
            Charge(s, (long)skipped + MaxDirect + equal);
            if (equal == tail.Length)
            {
                return Return(w, start);
            }

            start++;
        }

        return Status.BudgetExhausted;
    }

    private static Status StringIsAscii(ExecState* s, ulong* w) => Return(w, Strings.IsAscii(w[0]));

    private static Status StringFromBool(ExecState* s, ulong* w) =>
        Return(w, Strings.Create(s, (uint)w[0] != 0 ? "true"u8 : "false"u8));

    private static Status StringFromChar(ExecState* s, ulong* w)
    {
        if (!Rune.TryCreate((uint)w[0], out Rune rune))
        {
            return Status.InvalidChar;
        }

        Span<byte> buffer = stackalloc byte[4];
        return Return(w, Strings.Create(s, buffer[..rune.EncodeToUtf8(buffer)]));
    }

    private static Status StringFromI32(ExecState* s, ulong* w) => FormatInteger(s, w, (int)w[0]);

    private static Status StringFromU32(ExecState* s, ulong* w) => FormatDigits(s, w, (uint)w[0], isNegative: false);

    private static Status StringFromI64(ExecState* s, ulong* w) => FormatInteger(s, w, (long)w[0]);

    private static Status StringFromU64(ExecState* s, ulong* w) => FormatDigits(s, w, w[0], isNegative: false);

    private static Status StringFromF32(ExecState* s, ulong* w) => Format(s, w, F32(w[0]));

    private static Status StringFromF64(ExecState* s, ulong* w) => Format(s, w, F64(w[0]));

    private static Status FormatInteger(ExecState* s, ulong* w, long value) =>
        FormatDigits(s, w, value < 0 ? 0 - (ulong)value : (ulong)value, value < 0);

    /// <summary>Writes the digits in the string itself, which is what makes it faster than a general format.</summary>
    private static Status FormatDigits(ExecState* s, ulong* w, ulong value, bool isNegative)
    {
        const int MaxDigits = 20;
        int length = 1;
        for (ulong limit = 10; length < MaxDigits && value >= limit; limit *= 10)
        {
            length++;
        }

        length += isNegative ? 1 : 0;
        ObjectHeader* result = Strings.CreateUninitialized(s, length, isAscii: true);
        if (result != null)
        {
            byte* start = (byte*)(result + 1);
            byte* p = start + length;
            do
            {
                (value, ulong digit) = Math.DivRem(value, 10);
                *--p = (byte)('0' + digit);
            }
            while (value != 0);
            if (isNegative)
            {
                *start = (byte)'-';
            }
        }

        return Return(w, result);
    }

    private static Status Format<T>(ExecState* s, ulong* w, T value) where T : unmanaged, IUtf8SpanFormattable
    {
        Span<byte> buffer = stackalloc byte[64];
        value.TryFormat(buffer, out int length, default, CultureInfo.InvariantCulture);
        return Return(w, Strings.Create(s, buffer[..length]));
    }

    private static Status StringToI64(ExecState* s, ulong* w)
    {
        bool isValid = long.TryParse(Strings.Bytes(w[0]), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value);
        w[1] = isValid ? (ulong)value : 0;
        return Return(w, isValid);
    }

    private static Status StringToF64(ExecState* s, ulong* w)
    {
        bool isValid = double.TryParse(Strings.Bytes(w[0]), NumberStyles.Float, CultureInfo.InvariantCulture, out double value);
        w[1] = isValid ? BitConverter.DoubleToUInt64Bits(value) : 0;
        return Return(w, isValid);
    }

    /// <summary>Makes a string from the first bytes of a u8 array.</summary>
    private static Status StringFromUtf8(ExecState* s, ulong* w)
    {
        var array = (ObjectHeader*)w[0];
        int length = (int)w[1];
        if (s->Types[array->Type]->Size != 1)
        {
            return Status.InvalidCast;
        }

        if ((uint)length > (uint)array->Length)
        {
            return Status.IndexOutOfRange;
        }

        var bytes = new ReadOnlySpan<byte>(array + 1, length);
        Charge(s, length);
        return Utf8.IsValid(bytes) ? Return(w, Strings.Create(s, bytes)) : Status.InvalidChar;
    }

    /// <summary>Copies a string's bytes into a u8 array, from a position. Base of the string builder.</summary>
    private static Status StringCopyTo(ExecState* s, ulong* w)
    {
        ReadOnlySpan<byte> bytes = Strings.Bytes(w[0]);
        var array = (ObjectHeader*)w[1];
        int start = (int)w[2];
        TypeDescriptor* type = s->Types[array->Type];
        if (type->Kind != TypeKind.Array || type->Size != 1)
        {
            return Status.InvalidCast;
        }

        if (start < 0 || (long)start + bytes.Length > array->Length)
        {
            return Status.IndexOutOfRange;
        }

        Charge(s, bytes.Length);
        bytes.CopyTo(new Span<byte>((byte*)(array + 1) + start, bytes.Length));
        return Status.Ok;
    }

    /// <summary>Source, start, target, start, count. Both arrays must have the same type; they can be the same.</summary>
    /// <summary>Whether the first elements of two arrays have the same bytes: for numbers that are not floating-point, and the like.</summary>
    private static Status ArrayEquals(ExecState* s, ulong* w)
    {
        var left = (ObjectHeader*)w[0];
        var right = (ObjectHeader*)w[1];
        int count = (int)w[2];
        TypeDescriptor* type = s->Types[left->Type];
        if (type->Kind != TypeKind.Array || left->Type != right->Type)
        {
            return Status.InvalidCast;
        }

        if (count < 0 || count > left->Length || count > right->Length)
        {
            return Status.IndexOutOfRange;
        }

        long bytes = (long)count * type->Size;
        Charge(s, bytes);
        byte* a = (byte*)(left + 1), b = (byte*)(right + 1);
        while (bytes > int.MaxValue)
        {
            if (!new ReadOnlySpan<byte>(a, int.MaxValue).SequenceEqual(new ReadOnlySpan<byte>(b, int.MaxValue)))
            {
                return Return(w, false);
            }

            a += int.MaxValue;
            b += int.MaxValue;
            bytes -= int.MaxValue;
        }

        return Return(w, new ReadOnlySpan<byte>(a, (int)bytes).SequenceEqual(new ReadOnlySpan<byte>(b, (int)bytes)));
    }

    private static Status ArrayCopy(ExecState* s, ulong* w)
    {
        var source = (ObjectHeader*)w[0];
        var target = (ObjectHeader*)w[2];
        int from = (int)w[1], to = (int)w[3], count = (int)w[4];
        TypeDescriptor* type = s->Types[source->Type];
        if (type->Kind != TypeKind.Array || source->Type != target->Type)
        {
            return Status.InvalidCast;
        }

        if (from < 0 || to < 0 || count < 0 || (long)from + count > source->Length || (long)to + count > target->Length)
        {
            return Status.IndexOutOfRange;
        }

        long bytes = (long)count * type->Size;
        byte* input = (byte*)(source + 1) + ((long)from * type->Size);
        byte* output = (byte*)(target + 1) + ((long)to * type->Size);
        Charge(s, bytes);
        if (type->RefCount + type->WeakCount == 0)
        {
            Buffer.MemoryCopy(input, output, bytes, bytes);
            return Status.Ok;
        }

        // Count the new references before releasing the old ones: they may be the same objects. An object
        // destroyed here cannot be one of the two arrays, which the caller keeps alive.
        for (int e = 0; e < count; e++)
        {
            CountElement(s, type, input + ((long)e * type->Size), retain: true);
        }

        for (int e = 0; e < count; e++)
        {
            CountElement(s, type, output + ((long)e * type->Size), retain: false);
        }

        Buffer.MemoryCopy(input, output, bytes, bytes);
        return Status.Ok;
    }

    /// <summary>Counts, or releases, the strong and weak references of one element of an array.</summary>
    private static void CountElement(ExecState* s, TypeDescriptor* type, byte* element, bool retain)
    {
        for (int i = 0; i < type->RefCount; i++)
        {
            ulong reference = *(ulong*)(element + type->Refs[i]);
            if (retain)
            {
                Heap.Retain(reference);
            }
            else
            {
                Heap.Release(s, reference);
            }
        }

        for (int i = 0; i < type->WeakCount; i++)
        {
            ulong reference = *(ulong*)(element + type->WeakRefs[i]);
            if (retain)
            {
                Heap.WeakRetain(reference);
            }
            else
            {
                Heap.WeakRelease(s, reference);
            }
        }
    }

    // Lists. The compiler makes List<T> a class with two fields: the array of its items, at offset 0, and how
    // many are used, an i32 at offset 8. Every function checks that shape and that the count fits the array, so
    // a module that writes the fields itself can make a list wrong but never reach memory outside the array.

    /// <summary>The parts of a list, once checked.</summary>
    private struct ListParts
    {
        public byte* Data;
        public ObjectHeader* Items;
        public TypeDescriptor* Array;
        public int Count;

        public readonly byte* At(int index) => (byte*)(Items + 1) + ((long)index * Array->Size);

        public readonly bool HasReferences => Array->RefCount + Array->WeakCount > 0;
    }

    private static Status OpenList(ExecState* s, ulong reference, out ListParts list)
    {
        list = default;
        if (reference == 0)
        {
            return Status.NullReference;
        }

        var o = (ObjectHeader*)reference;
        TypeDescriptor* type = s->Types[o->Type];
        if (type->Kind != TypeKind.Class || type->FieldCount != 2 || type->Fields[0].Offset != 0 || type->Fields[0].Kind != FieldKind.Ref
            || type->Fields[1].Offset != 8 || type->Fields[1].Kind != FieldKind.I32)
        {
            return Status.InvalidCast;
        }

        list.Data = (byte*)(o + 1);
        list.Items = *(ObjectHeader**)list.Data;
        if (list.Items == null)
        {
            return Status.NullReference;
        }

        list.Array = s->Types[list.Items->Type];
        list.Count = *(int*)(list.Data + 8);
        if (list.Array->Kind != TypeKind.Array)
        {
            return Status.InvalidCast;
        }

        return (uint)list.Count > (uint)list.Items->Length ? Status.IndexOutOfRange : Status.Ok;
    }

    private static void SetCount(ref ListParts list, int count)
    {
        list.Count = count;
        *(int*)(list.Data + 8) = count;
    }

    /// <summary><c>reserve</c>, and <c>add</c> when the array is full: a larger array, to which the items move.</summary>
    private static Status ListGrow(ExecState* s, ulong* w)
    {
        Status status = OpenList(s, w[0], out ListParts list);
        return status != Status.Ok ? status : Grow(s, ref list, (int)w[1]);
    }

    /// <summary>
    /// Room for at least <paramref name="wanted"/> items: twice as many as before, and at least 4. The items
    /// move, so the old array, released at once, no longer counts them.
    /// </summary>
    private static Status Grow(ExecState* s, ref ListParts list, int wanted)
    {
        int capacity = list.Items->Length;
        if (wanted <= capacity)
        {
            return Status.Ok;
        }

        long length = Math.Max(wanted, Math.Max(4L, 2L * capacity));
        if (length > int.MaxValue)
        {
            return Status.OutOfMemory;
        }

        ObjectHeader* fresh = Heap.NewArray(s, list.Array, (int)length);
        if (fresh == null)
        {
            return Status.OutOfMemory;
        }

        long bytes = (long)list.Count * list.Array->Size;
        Charge(s, bytes);
        Buffer.MemoryCopy(list.Items + 1, fresh + 1, bytes, bytes);
        if (list.HasReferences)
        {
            new Span<byte>(list.Items + 1, (int)bytes).Clear();
        }

        ObjectHeader* old = list.Items;
        *(ObjectHeader**)list.Data = fresh;
        list.Items = fresh;
        Heap.Release(s, (ulong)old);
        return Status.Ok;
    }

    /// <summary><c>clear</c> and <c>pop</c>: keeps the first items, releases the rest and gives their places zeros.</summary>
    private static Status ListTruncate(ExecState* s, ulong* w)
    {
        Status status = OpenList(s, w[0], out ListParts list);
        int keep = (int)w[1];
        if (status != Status.Ok || (uint)keep > (uint)list.Count)
        {
            return status != Status.Ok ? status : Status.IndexOutOfRange;
        }

        int count = list.Count;
        SetCount(ref list, keep);
        Clear(s, list, keep, count);
        return Status.Ok;
    }

    /// <summary>Releases the items from <paramref name="from"/> to before <paramref name="to"/>, and zeroes their places.</summary>
    private static void Clear(ExecState* s, ListParts list, int from, int to)
    {
        long bytes = (long)(to - from) * list.Array->Size;
        Charge(s, bytes);
        if (list.HasReferences)
        {
            for (int e = from; e < to; e++)
            {
                CountElement(s, list.Array, list.At(e), retain: false);
            }
        }

        new Span<byte>(list.At(from), (int)bytes).Clear();
    }

    /// <summary><c>insert(i, x)</c> before the store of x: the items from <c>i</c> move one place up, leaving zeros at <c>i</c>.</summary>
    private static Status ListInsert(ExecState* s, ulong* w)
    {
        Status status = OpenList(s, w[0], out ListParts list);
        int at = (int)w[1];
        if (status != Status.Ok || (uint)at > (uint)list.Count)
        {
            return status != Status.Ok ? status : Status.IndexOutOfRange;
        }

        if (list.Count == list.Items->Length && (status = Grow(s, ref list, list.Count + 1)) != Status.Ok)
        {
            return status;
        }

        long size = list.Array->Size;
        long bytes = (list.Count - at) * size;
        Charge(s, bytes);
        Buffer.MemoryCopy(list.At(at), list.At(at + 1), bytes, bytes);
        new Span<byte>(list.At(at), (int)size).Clear();
        SetCount(ref list, list.Count + 1);
        return Status.Ok;
    }

    /// <summary><c>removeAt(i)</c>: releases the item, and those after it move one place down.</summary>
    private static Status ListRemoveAt(ExecState* s, ulong* w)
    {
        Status status = OpenList(s, w[0], out ListParts list);
        int at = (int)w[1];
        if (status != Status.Ok || (uint)at >= (uint)list.Count)
        {
            return status != Status.Ok ? status : Status.IndexOutOfRange;
        }

        int last = list.Count - 1;
        SetCount(ref list, last);
        if (list.HasReferences)
        {
            CountElement(s, list.Array, list.At(at), retain: false);
        }

        long size = list.Array->Size;
        long bytes = (last - at) * size;
        Charge(s, bytes);
        Buffer.MemoryCopy(list.At(at + 1), list.At(at), bytes, bytes);
        new Span<byte>(list.At(last), (int)size).Clear();
        return Status.Ok;
    }

    /// <summary><c>removeSwap(i)</c>: releases the item, and the last one takes its place.</summary>
    private static Status ListRemoveSwap(ExecState* s, ulong* w)
    {
        Status status = OpenList(s, w[0], out ListParts list);
        int at = (int)w[1];
        if (status != Status.Ok || (uint)at >= (uint)list.Count)
        {
            return status != Status.Ok ? status : Status.IndexOutOfRange;
        }

        int last = list.Count - 1;
        SetCount(ref list, last);
        if (list.HasReferences)
        {
            CountElement(s, list.Array, list.At(at), retain: false);
        }

        long size = list.Array->Size;
        if (at != last)
        {
            Buffer.MemoryCopy(list.At(last), list.At(at), size, size);
        }

        new Span<byte>(list.At(last), (int)size).Clear();
        return Status.Ok;
    }

    /// <summary><c>toArray()</c>: a new array with a copy of each item, counted.</summary>
    private static Status ListToArray(ExecState* s, ulong* w)
    {
        Status status = OpenList(s, w[0], out ListParts list);
        if (status != Status.Ok)
        {
            return status;
        }

        ObjectHeader* result = Heap.NewArray(s, list.Array, list.Count);
        if (result != null)
        {
            long bytes = (long)list.Count * list.Array->Size;
            Charge(s, bytes);
            Buffer.MemoryCopy(list.At(0), result + 1, bytes, bytes);
            if (list.HasReferences)
            {
                for (int e = 0; e < list.Count; e++)
                {
                    CountElement(s, list.Array, list.At(e), retain: true);
                }
            }
        }

        return Return(w, result);
    }

    /// <summary>The bounds check of <c>list[i]</c>, which the compiler calls when the index is not below the count.</summary>
    private static Status IndexOutOfRange(ExecState* s, ulong* w) => Status.IndexOutOfRange;

    /// <summary>Called by a <c>for</c> over a list that finds its count changed.</summary>
    private static Status CollectionModified(ExecState* s, ulong* w) => Status.InvalidOperation;

    /// <summary>Called when the script looks for a key itself, and the map does not have it.</summary>
    private static Status KeyNotFound(ExecState* s, ulong* w) => Status.KeyNotFound;

    /// <summary>0 suspended, 1 active, 2 finished.</summary>
    private static Status CoroutineStateOf(ExecState* s, ulong* w)
    {
        var o = (ObjectHeader*)w[0];
        return s->Types[o->Type]->Kind == TypeKind.Coroutine
            ? Return(w, (int)Coroutines.ContextOf(o)->State)
            : Status.InvalidCast;
    }

    /// <summary>Ends a coroutine that is not running, with its pending <c>finally</c> blocks.</summary>
    private static Status CoroutineCancel(ExecState* s, ulong* w) => Coroutines.Cancel(s, (ObjectHeader*)w[0]);

    /// <summary>Gives a new coroutine to the scheduler and runs it until its first wait. Its exceptions stay in it.</summary>
    private static Status CoroutineStart(ExecState* s, ulong* w) => s->Host.Instance.Schedule(s, (ObjectHeader*)w[0]);

    /// <summary>The coroutine that is running, which the scheduler must have.</summary>
    private static Status CoroutineCurrent(ExecState* s, ulong* w)
    {
        ObjectHeader* current = Scheduler.Current(s);
        if (current == null)
        {
            return Status.InvalidCoroutine;
        }

        current->Strong++;
        *w = (ulong)current;
        return Status.Ok;
    }

    // What the next Yield waits for. Without any of these, the next frame.

    private static Status WaitFrames(ExecState* s, ulong* w) =>
        Scheduler.Request(s, (int)w[0] > 1 ? WaitKind.Frames : WaitKind.Frame, (int)w[0]);

    private static Status WaitTime(ExecState* s, ulong* w) => Scheduler.Request(s, WaitKind.Time, F64(w[0]));

    private static Status WaitRealTime(ExecState* s, ulong* w) => Scheduler.Request(s, WaitKind.RealTime, F64(w[0]));

    /// <summary>A function that calls <c>coroutine.wake</c>, subscribed to an event.</summary>
    private static Status WaitEvent(ExecState* s, ulong* w) => Scheduler.Request(s, WaitKind.Signal, 0);

    /// <summary>
    /// Whether the current coroutine has to wait for those given to <c>coroutine.await</c>: for all of them, or for any,
    /// and then <c>coroutine.woken</c> says which has ended.
    /// </summary>
    private static Status WaitEnds(ExecState* s, ulong* w)
    {
        Status status = Scheduler.TryWaitForEnds(s, (w[0] & 1) != 0, out bool waits);
        return status == Status.Ok ? Return(w, waits) : status;
    }

    /// <summary>The end of a coroutine, together with those given before.</summary>
    private static Status CoroutineAwait(ExecState* s, ulong* w) => Scheduler.Await(s, (ObjectHeader*)w[0]);

    /// <summary>Wakes the coroutine that is the environment of the function, and gives it the function's parameters.</summary>
    private static Status CoroutineWake(ExecState* s, ulong* w) => Scheduler.WakeByEvent(s);

    /// <summary>
    /// What ended the last wait of the current coroutine: the position of the coroutine that ended, 0 for an event, or
    /// -1 if the time passed.
    /// </summary>
    private static Status CoroutineWoken(ExecState* s, ulong* w) =>
        Scheduler.Current(s) == null ? Status.InvalidCoroutine : Return(w, Scheduler.StateOf(s->Context)->Woken);

    /// <summary>0 it has not ended, 1 with its results, 2 with an exception, 3 cancelled.</summary>
    private static Status CoroutineOutcome(ExecState* s, ulong* w)
    {
        var o = (ObjectHeader*)w[0];
        Status status = Scheduler.Check(s, o);
        return status == Status.Ok ? Return(w, Scheduler.OutcomeOf(o)) : status;
    }

    /// <summary>Throws what ended a coroutine, if it was not its return.</summary>
    private static Status CoroutineCheck(ExecState* s, ulong* w)
    {
        var o = (ObjectHeader*)w[0];
        Status status = Scheduler.Check(s, o);
        if (status != Status.Ok)
        {
            return status;
        }

        switch (Scheduler.OutcomeOf(o))
        {
            case Scheduler.HasResult:
                return Status.Ok;
            case Scheduler.HasException:
                WaitState* wait = Scheduler.StateOf(o);
                wait->IsObserved = true;
                wait->Exception->Strong++;
                Unwinder.SetException(s, wait->Exception);
                return Status.Exception;
            case Scheduler.WasCancelled:
                return Status.Cancelled;
            default:
                return Status.InvalidCoroutine;
        }
    }

    /// <summary>
    /// Where the results of a coroutine are, or what the event it waited for gave: a register each. They stay there
    /// until it waits again or is freed.
    /// </summary>
    private static Status CoroutineValues(ExecState* s, ulong* w)
    {
        var o = (ObjectHeader*)w[0];
        Status status = Scheduler.Check(s, o);
        if (status == Status.Ok && Scheduler.StateOf(o)->Values == null)
        {
            status = Status.InvalidCoroutine;
        }

        *w = status == Status.Ok ? (ulong)Scheduler.StateOf(o)->Values : 0;
        return status;
    }

    /// <summary>The exception that ended a coroutine, or null. Whoever reads it takes care of it.</summary>
    private static Status CoroutineException(ExecState* s, ulong* w)
    {
        var o = (ObjectHeader*)w[0];
        Status status = Scheduler.Check(s, o);
        if (status != Status.Ok)
        {
            return status;
        }

        WaitState* wait = Scheduler.StateOf(o);
        wait->IsObserved |= wait->Exception != null;
        Heap.Retain((ulong)wait->Exception);
        *w = (ulong)wait->Exception;
        return Status.Ok;
    }

    private readonly struct Entry(string name, string signature, delegate*<ExecState*, ulong*, Status> function)
    {
        public readonly string Name = name;
        public readonly Signature Signature = Signature.Parse(signature);
        public readonly delegate*<ExecState*, ulong*, Status> Function = function;
    }
}
