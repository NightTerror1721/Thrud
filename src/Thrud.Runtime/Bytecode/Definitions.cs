namespace Thrud.Runtime.Bytecode;

/// <summary>How a field, element or global is stored in memory.</summary>
public enum FieldKind : byte
{
    Bool,
    I8,
    U8,
    I16,
    U16,
    I32,
    U32,
    I64,
    U64,
    Char,
    F32,
    F64,

    /// <summary>Engine object: 32-bit index and 32-bit generation.</summary>
    Handle,

    /// <summary>Pointer to a function descriptor, the first half of a function value.</summary>
    Function,

    Ref,
    Weak,

    /// <summary>A struct stored inline. The type index says which one.</summary>
    Struct,
}

public static class FieldKinds
{
    /// <summary>Size in bytes, which is also the alignment. Not defined for <see cref="FieldKind.Struct"/>.</summary>
    public static int SizeOf(FieldKind kind) => kind switch
    {
        FieldKind.Bool or FieldKind.I8 or FieldKind.U8 => 1,
        FieldKind.I16 or FieldKind.U16 => 2,
        FieldKind.I32 or FieldKind.U32 or FieldKind.Char or FieldKind.F32 => 4,
        FieldKind.Struct => throw new ArgumentException("A struct has no fixed size.", nameof(kind)),
        _ => 8,
    };
}

public enum TypeKind : byte
{
    Class,
    Struct,
    Interface,
    Array,

    /// <summary>The heap form of a value type. Behaves as a sealed class.</summary>
    Boxed,

    // Only in the runtime's own module.
    Primitive,
    String,
    Coroutine,
}

[Flags]
public enum TypeFlags : byte
{
    None = 0,
    Public = 1,
    Abstract = 2,
}

public sealed record FieldDefinition(string Name, FieldKind Kind, int TypeIndex, int Offset);

public sealed record InterfaceMethodDefinition(string Name, Signature Signature);

/// <summary>An entry of a vtable: the function that <paramref name="Slot"/> calls in this class.</summary>
public readonly record struct VirtualMethod(int Slot, int Function);

/// <summary>
/// The methods of an interface in a class, in the interface's order. A value ≥ 0 is a function; a negative
/// one is the vtable slot <c>~value</c>, so that subclasses that override the method change it too.
/// </summary>
public sealed record InterfaceImplementation(int InterfaceType, int[] Methods);

/// <summary>
/// A type of a module. Type indexes refer to the module's own types first and then to its imported types,
/// in order. -1 means none.
/// </summary>
public sealed class TypeDefinition
{
    public required string Name { get; init; }

    public required TypeKind Kind { get; init; }

    public TypeFlags Flags { get; init; }

    public int Parent { get; init; } = -1;

    /// <summary>Bytes of data, without the object header. For arrays, unused.</summary>
    public int Size { get; init; }

    public int Alignment { get; init; } = 1;

    /// <summary>Fields declared by this type, without the parent's.</summary>
    public FieldDefinition[] Fields { get; init; } = [];

    public int VTableLength { get; init; }

    public VirtualMethod[] VirtualMethods { get; init; } = [];

    public InterfaceImplementation[] Interfaces { get => _interfaces; init => _interfaces = value; }

    private InterfaceImplementation[] _interfaces = [];

    /// <summary>For <see cref="ModuleBuilder.AddImplementation"/>.</summary>
    internal void Add(InterfaceImplementation implementation) => _interfaces = [.. _interfaces, implementation];

    /// <summary>Only for interfaces.</summary>
    public InterfaceMethodDefinition[] Methods { get; init; } = [];

    /// <summary>Only for arrays.</summary>
    public FieldKind ElementKind { get; init; }

    /// <summary>Only for arrays of structs, or of references to a known type.</summary>
    public int ElementType { get; init; } = -1;

    public int[] TypeArguments { get; init; } = [];

    /// <summary>
    /// Hash of everything that other modules compile into their code: field offsets, slots and size.
    /// Never 0.
    /// </summary>
    public ulong LayoutHash { get; internal set; }
}

[Flags]
public enum FunctionFlags : ushort
{
    None = 0,
    Public = 1,

    /// <summary>A <c>co fn</c>: it may contain <see cref="OpCode.Yield"/>.</summary>
    Coroutine = 2,

    /// <summary>For the other modules of its mod: they can import it, and the host does not see it.</summary>
    Internal = 4,
}

/// <summary>An exception handler. Instruction positions are relative to the function.</summary>
/// <param name="Type">Class caught, or -1 for any.</param>
/// <param name="Register">Owned register that receives the exception.</param>
public readonly record struct HandlerDefinition(int Start, int End, int Target, int Type, int Register);

public readonly record struct LineEntry(int Instruction, int Line);

public sealed class FunctionDefinition
{
    public required string Name { get; init; }

    public required Signature Signature { get; init; }

    public FunctionFlags Flags { get; init; }

    /// <summary>First instruction, counted from the start of the module's code.</summary>
    public int CodeOffset { get; init; }

    public int CodeLength { get; init; }

    public required FrameLayout Frame { get; init; }

    /// <summary>Byte offsets of the strong references inside the frame's memory area.</summary>
    public int[] MemoryRefs { get; init; } = [];

    /// <summary>Byte offsets of the weak references inside the frame's memory area.</summary>
    public int[] MemoryWeakRefs { get; init; } = [];

    public HandlerDefinition[] Handlers { get; init; } = [];

    /// <summary>Source lines, which are read after everything else.</summary>
    public LineEntry[] Lines { get; internal set; } = [];
}

/// <summary>
/// The areas of a frame, in order: parameters and results, owned strong, owned weak, memory, locals and
/// call window. The window is last because the frames of the functions called start there.
/// </summary>
public readonly record struct FrameLayout(int Shared, int Strong, int Weak, int MemoryBytes, int Locals, int Window)
{
    public int FirstOwned => Shared;

    public int FirstWeak => Shared + Strong;

    public int FirstMemory => FirstWeak + Weak;

    public int MemoryWords => (MemoryBytes + 7) / 8;

    public int FirstLocal => FirstMemory + MemoryWords;

    public int FirstWindow => FirstLocal + Locals;

    /// <summary>Total size in registers.</summary>
    public int Size => FirstWindow + Window;
}

/// <param name="IsInternal">Not public, but the other modules of its mod can import it.</param>
public sealed record GlobalDefinition(string Name, FieldKind Kind, int TypeIndex, int Offset, bool IsPublic, bool IsInternal = false);

public enum ImportKind : byte
{
    HostFunction,
    Function,
    Type,
    Global,
}

/// <summary>A symbol of another module.</summary>
/// <param name="Signature">For functions; null otherwise.</param>
/// <param name="Hash">For types, the expected <see cref="TypeDefinition.LayoutHash"/>, or 0 to accept any layout.</param>
/// <param name="FieldKind">For globals.</param>
public sealed record ImportDefinition(
    ImportKind Kind, string Module, string Name, Signature? Signature, ulong Hash, FieldKind FieldKind);
