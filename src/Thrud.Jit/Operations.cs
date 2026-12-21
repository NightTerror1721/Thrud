using System.Runtime.CompilerServices;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

namespace Thrud.Jit;

/// <summary>
/// The parts of instructions that are easier to write in C# than in IL. Compiled code calls them, and the JIT puts
/// the small ones inside it. Each one does exactly what the interpreter does.
/// </summary>
internal static unsafe class Operations
{
    // ---- Numbers ----

    public static int RemS32(int left, int right) => right == -1 ? 0 : left % right;

    public static long RemS64(long left, long right) => right == -1 ? 0 : left % right;

    public static float U32ToF32(uint x) => x;

    public static double U32ToF64(uint x) => x;

    public static float S64ToF32(long x) => x;

    public static float U64ToF32(ulong x) => x;

    public static double U64ToF64(ulong x) => x;

    public static int F32ToS32(float x) => Conversions.ToS32(x);

    public static int F32ToU32(float x) => (int)Conversions.ToU32(x);

    public static long F32ToS64(float x) => Conversions.ToS64(x);

    public static long F32ToU64(float x) => (long)Conversions.ToU64(x);

    public static int F64ToS32(double x) => Conversions.ToS32(x);

    public static int F64ToU32(double x) => (int)Conversions.ToU32(x);

    public static long F64ToS64(double x) => Conversions.ToS64(x);

    public static long F64ToU64(double x) => (long)Conversions.ToU64(x);

    public static int Clamp(int x, int min, int max) => Math.Min(Math.Max(x, min), max);

    public static bool IsCharacter(int x) => (uint)x <= 0x10FFFF && (uint)x - 0xD800 >= 0x800;

    // ---- Checked arithmetic: whether the result does not fit ----

    public static bool AddOverflowsS64(long left, long right, long result) => ((left ^ result) & (right ^ result)) < 0;

    public static bool SubOverflowsS64(long left, long right, long result) => ((left ^ right) & (left ^ result)) < 0;

    public static bool MulOverflowsS64(long left, long right, long result) => Math.BigMul(left, right, out long _) != result >> 63;

    public static bool AddOverflowsU64(long left, long right, long result) => (ulong)result < (ulong)left;

    public static bool SubOverflowsU64(long left, long right, long result) => (ulong)left < (ulong)right;

    public static bool MulOverflowsU64(long left, long right, long result) => Math.BigMul((ulong)left, (ulong)right, out ulong _) != 0;

    public static bool AddKOverflowsU64(long left, long right, long result) =>
        right < 0 ? (ulong)result >= (ulong)left : (ulong)result < (ulong)left;

    public static bool FitsS32(double x) => x > -2147483649.0 && x < 2147483648.0;

    public static bool FitsU32(double x) => x > -1.0 && x < 4294967296.0;

    public static bool FitsS64(double x) => x >= -9223372036854775808.0 && x < 9223372036854775808.0;

    public static bool FitsU64(double x) => x > -1.0 && x < 18446744073709551616.0;

    // ---- Objects ----

    public static long New(ExecState* s, TypeDescriptor* type) => (long)Heap.New(s, type);

    public static long NewArray(ExecState* s, TypeDescriptor* type, int length) => (long)Heap.NewArray(s, type, length);

    /// <summary>What a new array takes from the budget.</summary>
    public static long CostOf(TypeDescriptor* type, int length) => ((long)length * type->Size) >> 4;

    public static bool CanCreate(TypeDescriptor* type) => type->Kind == TypeKind.Class && !type->IsAbstract;

    public static TypeDescriptor* ArrayTypeOf(ExecState* s, TypeDescriptor* element) => s->Host.Instance.ArrayTypeOf(element);

    public static long Box(ExecState* s, TypeDescriptor* type, ulong* registers) => (long)TypeSystem.Box(s, type, registers);

    /// <summary>What a weak reference gives when it is upgraded, still without its count.</summary>
    public static long Upgrade(long reference) =>
        reference != 0 && ((ObjectHeader*)reference)->Strong == 0 ? 0 : reference;

    public static long TypeArgument(ExecState* s, long reference, int index) =>
        (long)s->Types[((ObjectHeader*)reference)->Type]->TypeArguments[index];

    /// <summary>The character at a position of a string, and in the upper half the position of the next one.</summary>
    public static long NextCharacter(long text, int position)
    {
        var header = (ObjectHeader*)text;
        if ((uint)position >= (uint)header->Length)
        {
            return ((long)position << 32) | uint.MaxValue;
        }

        byte* p = (byte*)(header + 1) + (uint)position;
        return *p < 0x80 ? ((long)(position + 1) << 32) | *p : DecodeAt(p, position);
    }

    // ---- Calls ----

    public static RuntimeFunction* VirtualMethod(ExecState* s, long receiver, int slot) =>
        s->Types[((ObjectHeader*)receiver)->Type]->VTable[slot];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int TypeOf(long receiver) => ((ObjectHeader*)receiver)->Type;

    /// <summary>Null if the receiver does not implement the interface.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RuntimeFunction* InterfaceMethod(
        ExecState* s, long receiver, InterfaceCache* cache, TypeDescriptor* target, int slot)
    {
        int type = ((ObjectHeader*)receiver)->Type;
        RuntimeFunction** itable = cache->Itable;
        if (cache->Type != type && (itable = TypeSystem.FindItable(s, cache, type, target)) == null)
        {
            return null;
        }

        return itable[slot];
    }

    public static Status CreateCoroutine(ExecState* s, ulong* source, int count, long budget, long* result)
    {
        ObjectHeader* coroutine;
        s->Budget = budget;
        Status status = Coroutines.Create(s, (RuntimeFunction*)source[0], source[1], source + 2, count, &coroutine);
        *result = (long)coroutine;
        return status;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long DecodeAt(byte* p, int position)
    {
        int length;
        uint character = Strings.Decode(p, &length);
        return ((long)(position + length) << 32) | character;
    }
}
