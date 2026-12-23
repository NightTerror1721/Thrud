using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>Types that every instance has, at fixed positions of its type table.</summary>
internal enum StandardType
{
    None,
    String,

    /// <summary>A subclass of string for those that are pure ASCII, where byte and character indexes match.</summary>
    AsciiString,
    Coroutine,

    /// <summary>One for each <see cref="FieldKind"/> up to <see cref="FieldKind.Weak"/>, in the same order.</summary>
    FirstPrimitive,
    LastPrimitive = FirstPrimitive + (int)FieldKind.Weak,
    TraceArray,
    Exception,
    ArithmeticException,
    DivideByZeroException,
    OverflowException,
    IndexOutOfRangeException,
    NullReferenceException,
    InvalidCastException,
    InvalidCharException,
    InvalidHandleException,
    InvalidCoroutineException,
    InvalidOperationException,
    KeyNotFoundException,
    HostException,
    ArgumentException,
    FormatException,
    CancelledException,

    // What reflection gives. Only the instance makes them.
    Type,
    FieldInfo,
    PropertyInfo,
    MethodInfo,
    ParamInfo,
    CaseInfo,
    Count,
}

/// <summary>
/// Data of an exception object. Offset 8 is the inner exception, which the VM never touches; only
/// <c>HostException</c> has the last field.
/// </summary>
[StructLayout(LayoutKind.Explicit)]
internal struct ExceptionData
{
    [FieldOffset(0)] public ulong Message;
    [FieldOffset(16)] public ulong Trace;
    [FieldOffset(24)] public ulong HostType;
}

/// <summary>The runtime's own module, <c>std</c>, which scripts import like any other.</summary>
public static class StandardTypes
{
    public const string ModuleName = "std";

    private static readonly FieldDefinition[] s_exceptionFields =
    [
        new("message", FieldKind.Ref, -1, 0),
        new("inner", FieldKind.Ref, -1, 8),
        new("trace", FieldKind.Ref, -1, 16),
    ];

    /// <summary>The definitions, for tools that need the layouts. Parents are indexes in this same list.</summary>
    public static IReadOnlyList<TypeDefinition> Definitions { get; } = CreateDefinitions();

    internal static StandardType ExceptionFor(Status status) => status switch
    {
        Status.DivideByZero => StandardType.DivideByZeroException,
        Status.Overflow => StandardType.OverflowException,
        Status.IndexOutOfRange => StandardType.IndexOutOfRangeException,
        Status.NullReference => StandardType.NullReferenceException,
        Status.InvalidCast => StandardType.InvalidCastException,
        Status.InvalidChar => StandardType.InvalidCharException,
        Status.InvalidHandle => StandardType.InvalidHandleException,
        Status.InvalidCoroutine => StandardType.InvalidCoroutineException,
        Status.InvalidOperation => StandardType.InvalidOperationException,
        Status.KeyNotFound => StandardType.KeyNotFoundException,
        Status.Cancelled => StandardType.CancelledException,
        _ => StandardType.HostException,
    };

    private static TypeDefinition[] CreateDefinitions()
    {
        var result = new TypeDefinition[(int)StandardType.Count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = Create((StandardType)i);
        }

        return result;
    }

    private static TypeDefinition Create(StandardType type)
    {
        switch (type)
        {
            case StandardType.None:
                return new TypeDefinition { Name = "", Kind = TypeKind.Primitive };
            case StandardType.String:
                return new TypeDefinition { Name = "string", Kind = TypeKind.String, Size = 1 };
            case StandardType.AsciiString:
                return new TypeDefinition { Name = "ascii_string", Kind = TypeKind.String, Size = 1, Parent = (int)StandardType.String };
            case StandardType.Coroutine:
                return new TypeDefinition { Name = "coroutine", Kind = TypeKind.Coroutine };
            case StandardType.TraceArray:
                return new TypeDefinition { Name = "i32[]", Kind = TypeKind.Array, ElementKind = FieldKind.I32 };
            case >= StandardType.FirstPrimitive and <= StandardType.LastPrimitive:
                FieldKind kind = (FieldKind)(type - StandardType.FirstPrimitive);
                int size = FieldKinds.SizeOf(kind);
                string name = kind == FieldKind.Function ? "fn" : kind.ToString().ToLowerInvariant();
                return new TypeDefinition { Name = name, Kind = TypeKind.Primitive, Size = size, Alignment = size };
            case StandardType.Type:
                return Data(type, 40, ("name", FieldKind.Ref, 0), ("full_name", FieldKind.Ref, 8), ("module", FieldKind.Ref, 16), ("parent", FieldKind.Ref, 24), ("id", FieldKind.I32, 32));
            case StandardType.FieldInfo or StandardType.PropertyInfo:
                return Data(type, 32, ("name", FieldKind.Ref, 0), ("type", FieldKind.Ref, 8), ("owner", FieldKind.Ref, 16), ("id", FieldKind.I32, 24),
                    ("is_readonly", FieldKind.Bool, 28), ("is_static", FieldKind.Bool, 29));
            case StandardType.MethodInfo:
                return Data(type, 40, ("name", FieldKind.Ref, 0), ("return_type", FieldKind.Ref, 8), ("owner", FieldKind.Ref, 16), ("parameters", FieldKind.Ref, 24),
                    ("id", FieldKind.I32, 32), ("is_static", FieldKind.Bool, 36));
            case StandardType.ParamInfo:
                return Data(type, 24, ("name", FieldKind.Ref, 0), ("type", FieldKind.Ref, 8), ("id", FieldKind.I32, 16));
            case StandardType.CaseInfo:
                return Data(type, 40, ("name", FieldKind.Ref, 0), ("owner", FieldKind.Ref, 8), ("fields", FieldKind.Ref, 16), ("value", FieldKind.I64, 24), ("id", FieldKind.I32, 32));
            default:
                StandardType parent = type switch
                {
                    StandardType.Exception => (StandardType)(-1),
                    StandardType.DivideByZeroException or StandardType.OverflowException => StandardType.ArithmeticException,
                    _ => StandardType.Exception,
                };
                bool isHost = type == StandardType.HostException;
                return new TypeDefinition
                {
                    Name = type.ToString(),
                    Kind = TypeKind.Class,
                    Size = isHost ? 32 : 24,
                    Alignment = 8,
                    Parent = (int)parent,
                    Fields = type == StandardType.Exception ? s_exceptionFields
                        : isHost ? [new FieldDefinition("host_type", FieldKind.Ref, -1, 24)] : [],
                };
        }

        static TypeDefinition Data(StandardType type, int size, params ReadOnlySpan<(string Name, FieldKind Kind, int Offset)> fields)
        {
            var definitions = new FieldDefinition[fields.Length];
            for (int i = 0; i < fields.Length; i++)
            {
                definitions[i] = new FieldDefinition(fields[i].Name, fields[i].Kind, -1, fields[i].Offset);
            }

            return new TypeDefinition { Name = type.ToString(), Kind = TypeKind.Class, Size = size, Alignment = 8, Fields = definitions };
        }
    }
}

internal static unsafe class TypeSystem
{
    /// <summary>Whether an object is of a class or a subclass of it, or implements an interface. Null is not.</summary>
    public static bool IsInstance(ExecState* s, ulong reference, TypeDescriptor* target)
    {
        if (reference == 0)
        {
            return false;
        }

        TypeDescriptor* type = s->Types[((ObjectHeader*)reference)->Type];
        return target->Kind == TypeKind.Interface
            ? FindItable(type, target) != null
            : type->Depth >= target->Depth && type->Ancestors[target->Depth] == target;
    }

    /// <summary>
    /// The slow path of <see cref="OpCode.CallIface"/>: finds the itable and keeps it in the cache. Null if the
    /// type does not implement the interface, which only wrong bytecode can cause.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static RuntimeFunction** FindItable(ExecState* s, InterfaceCache* cache, int type, TypeDescriptor* target)
    {
        RuntimeFunction** itable = FindItable(s->Types[type], target);
        if (itable != null)
        {
            cache->Type = type;
            cache->Itable = itable;
        }

        return itable;
    }

    public static RuntimeFunction** FindItable(TypeDescriptor* type, TypeDescriptor* target)
    {
        InterfaceEntry* entry = type->Interfaces;
        for (int i = type->InterfaceCount; i > 0; i--, entry++)
        {
            if (entry->Interface == target)
            {
                return entry->Itable;
            }
        }

        return null;
    }

    /// <summary>Boxes a value whose flattened fields start at <paramref name="registers"/>.</summary>
    public static ObjectHeader* Box(ExecState* s, TypeDescriptor* type, ulong* registers)
    {
        ObjectHeader* o = Heap.New(s, type);
        if (o == null)
        {
            return null;
        }

        byte* data = (byte*)(o + 1);
        for (int i = 0; i < type->FieldCount; i++)
        {
            FieldSlot field = type->Fields[i];
            ulong value = registers[i];
            byte* p = data + field.Offset;
            switch (FieldKinds.SizeOf(field.Kind))
            {
                case 1: *p = (byte)value; break;
                case 2: *(ushort*)p = (ushort)value; break;
                case 4: *(uint*)p = (uint)value; break;
                default: *(ulong*)p = value; break;
            }

            if (field.Kind == FieldKind.Ref)
            {
                Heap.Retain(value);
            }
            else if (field.Kind == FieldKind.Weak)
            {
                Heap.WeakRetain(value);
            }
        }

        return o;
    }
}
