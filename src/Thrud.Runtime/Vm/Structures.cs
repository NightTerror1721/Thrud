using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

// Unmanaged structures of a running instance. docs/vm.md explains the design.

/// <summary>Precedes the data of every heap object. Objects are aligned to 16 bytes.</summary>
[StructLayout(LayoutKind.Sequential, Size = 16)]
internal struct ObjectHeader
{
    public uint Strong;

    /// <summary>Weak references, plus one held by all the strong ones together.</summary>
    public uint Weak;

    /// <summary>Index in the instance's type table.</summary>
    public int Type;

    /// <summary>Elements of an array or bytes of a string.</summary>
    public int Length;
}

internal struct FieldSlot
{
    public int Offset;
    public FieldKind Kind;
}

/// <summary>
/// The itable last found by <see cref="Bytecode.OpCode.CallIface"/> for one interface in one module, and the
/// type it belongs to. <see cref="Type"/> is -1 until the first call.
/// </summary>
internal unsafe struct InterfaceCache
{
    public int Type;
    public RuntimeFunction** Itable;
}

internal unsafe struct InterfaceEntry
{
    public TypeDescriptor* Interface;
    public RuntimeFunction** Itable;
}

/// <summary>
/// What a type is for the functions of maps, which check it in every call. The keys are in the order of the size of
/// what they compare.
/// </summary>
internal enum MapShape : byte
{
    None,

    /// <summary>A class with the fields of a map.</summary>
    Map,

    /// <summary>An array of entries whose key has one byte. The rest are arrays of entries too.</summary>
    Key1,
    Key2,
    Key4,
    Key8,
    KeyF32,
    KeyF64,
    KeyRef,

    /// <summary>A key that only the script can read, such as one that starts with a function value, or no key at all.</summary>
    KeyOther,
}

internal unsafe struct TypeDescriptor
{
    public int Id;
    public TypeKind Kind;

    /// <summary>The first reference is at offset 0, the place that the pending list uses for its link.</summary>
    public bool RefAtZero;
    public bool WeakAtZero;
    public bool IsAbstract;
    public MapShape MapShape;

    /// <summary>It holds function values, whose environments are references that are not of the object.</summary>
    public bool HasFunctions;

    /// <summary>See <see cref="TypeFlags.KeepsHashes"/> and <see cref="TypeFlags.HashesObjects"/>.</summary>
    public bool KeepsHashes;
    public bool HashesObjects;

    /// <summary>
    /// Class of the blocks of its objects in <see cref="HeapState.Free"/>, or 0 if they do not always have the same
    /// size, or are too large for one.
    /// </summary>
    public byte SizeClass;

    /// <summary>Position in the hierarchy; also the index of this type in its own <see cref="Ancestors"/>.</summary>
    public int Depth;

    /// <summary>Bytes of data, or bytes per element in arrays.</summary>
    public int Size;
    public int Alignment;
    public int RefCount;
    public int WeakCount;
    public int FieldCount;
    public int VTableLength;
    public int InterfaceCount;

    public TypeDescriptor** Ancestors;
    public RuntimeFunction** VTable;

    /// <summary>Offsets of the strong references in the data, or in each element, in ascending order.</summary>
    public int* Refs;
    public int* WeakRefs;

    /// <summary>Scalar fields with structs flattened, parents first.</summary>
    public FieldSlot* Fields;
    public InterfaceEntry* Interfaces;
    public TypeDescriptor** TypeArguments;

    /// <summary>The type of the arrays of this type, created when first needed.</summary>
    public TypeDescriptor* ArrayOf;
    public TypeDescriptor* Element;
}

internal unsafe struct HandlerEntry
{
    public int Start;
    public int End;
    public int Target;
    public int Register;

    /// <summary>Class caught, or null for any.</summary>
    public TypeDescriptor* Type;
}

internal unsafe struct RuntimeFunction
{
    public Instruction* Code;
    public ModuleContext* Module;

    /// <summary>Set only for game functions.</summary>
    public delegate*<HostContext*, ulong*, Status> Host;

    /// <summary>
    /// How to call it from compiled code, with its record already pushed: its own compiled code,
    /// <see cref="CompiledCode.Interpret"/> or <see cref="CompiledCode.InterpretAndCount"/>. Null in an
    /// instance without a <see cref="CodeTranslator"/>.
    /// </summary>
    public delegate*<ExecState*, ulong*, Status> Entry;

    /// <summary>
    /// What the interpreter compares with the space left in the stack: <see cref="FrameSize"/>, or
    /// <see cref="CompiledCode.Reach"/> if it is compiled. Then the call never seems to fit, so finding
    /// compiled functions costs nothing to the calls between interpreted ones.
    /// </summary>
    public long Reach;

    /// <summary>
    /// How many more calls it needs to be worth compiling. While it is not 0, <see cref="Entry"/> counts them, and
    /// <see cref="Reach"/> makes the interpreter call it as if it were compiled.
    /// </summary>
    public int CallsLeft;

    /// <summary>In registers.</summary>
    public int FrameSize;

    /// <summary>Registers to zero on entry, from <see cref="FirstOwned"/>: the owned ones and the memory area.</summary>
    public int Cleanup;

    public int FirstOwned;
    public int StrongCount;
    public int WeakCount;

    /// <summary>First register of the memory area.</summary>
    public int FirstMemory;
    public int MemoryRefCount;
    public int MemoryWeakCount;
    public int ParameterCount;
    public int ResultCount;
    public int HandlerCount;

    /// <summary>Index in the instance's list of functions, for traces.</summary>
    public int Id;

    /// <summary>Whether it is a <c>co fn</c>.</summary>
    public bool IsCoroutine;

    public int* MemoryRefs;
    public int* MemoryWeakRefs;
    public RegisterKind* Parameters;
    public RegisterKind* Results;
    public HandlerEntry* Handlers;
}

/// <summary>A module linked into an instance: what instructions index with their 16 and 32-bit operands.</summary>
internal unsafe struct ModuleContext
{
    public RuntimeFunction** Functions;
    public RuntimeFunction** HostFunctions;
    public byte* Globals;
    public TypeDescriptor** Types;

    /// <summary>One for each entry of <see cref="Types"/>; only those of interfaces are used.</summary>
    public InterfaceCache* InterfaceCaches;
    public ObjectHeader** Literals;
    public byte** Constants;
    public byte** ImportedGlobals;
}

/// <summary>An active call.</summary>
internal unsafe struct CallRecord
{
    /// <summary>
    /// Where the caller continues. Instructions are aligned to 8 bytes, so the low 3 bits are free for
    /// <see cref="ReturnTag"/>: one test on return covers every unusual case.
    /// </summary>
    public nuint ReturnIp;
    public RuntimeFunction* Function;
    public ulong* CallerBase;

    /// <summary>Environment of the function value being run, or null.</summary>
    public ulong Environment;
}

internal static class ReturnTag
{
    public const nuint Mask = 7;

    /// <summary>The caller is the host.</summary>
    public const nuint Host = 1;

    /// <summary>The frame is the first of a new stack chunk, so it does not overlap the caller's window.</summary>
    public const nuint Chunk = 2;

    /// <summary>The frame is the first of a coroutine.</summary>
    public const nuint Coroutine = 4;

    /// <summary>
    /// The caller is compiled code, or the callee is. The interpreter and the unwinder stop here as if the caller
    /// were the host, but a stack trace goes on: the pointer says where the call is.
    /// </summary>
    public const nuint Compiled = Host | Coroutine;
}

/// <summary>Header of a piece of value stack. The registers follow it.</summary>
[StructLayout(LayoutKind.Sequential, Size = 32)]
internal unsafe struct StackChunk
{
    public StackChunk* Previous;

    /// <summary>One emptied chunk is kept, so that calling across the boundary in a loop does not allocate.</summary>
    public StackChunk* Next;
    public int Capacity;

    public static ulong* Registers(StackChunk* chunk) => (ulong*)(chunk + 1);
}

internal enum CoroutineState
{
    Suspended,

    /// <summary>Running, or waiting for a coroutine that it resumed.</summary>
    Active,
    Finished,
}

/// <summary>A value stack and a call stack: the main ones or those of a coroutine.</summary>
internal unsafe struct StackContext
{
    public StackChunk* Chunk;
    public ulong* StackEnd;
    public CallRecord* CallStart;
    public CallRecord* CallEnd;

    // Execution point, valid while another context runs.
    public Instruction* Ip;
    public ulong* Base;
    public CallRecord* CallTop;

    // Only for coroutines.
    public StackContext* Resumer;
    public ulong* Retained;
    public int RetainedCount;

    /// <summary>How many calls of the host there were when it was resumed, or a mark while it is being cancelled.</summary>
    public int HostDepth;

    public CoroutineState State;
    public bool Started;
}

/// <summary>Data of a coroutine object. The list of objects to destroy puts its link in the first 8 bytes.</summary>
internal struct CoroutineData
{
    public ulong Link;
    public StackContext Context;
    public WaitState Wait;
}

/// <summary>All the state that the interpreter works on.</summary>
internal unsafe struct ExecState
{
    // Execution point. The interpreter keeps it in locals and writes it back when it leaves its loop.
    public Instruction* Ip;
    public ulong* Base;
    public CallRecord* CallTop;
    public long Budget;

    // Limits of the current context.
    public ulong* StackEnd;
    public CallRecord* CallEnd;

    public TypeDescriptor** Types;
    public delegate*<ExecState*, ulong*, Status>* Intrinsics;
    public StackContext* Context;

    /// <summary>Compiled code does not start with the .NET stack below this address. See <see cref="CompiledCode"/>.</summary>
    public nuint NativeLimit;

    /// <summary>Exception on its way to the host, with one count.</summary>
    public ObjectHeader* Exception;

    /// <summary>Used when there is no memory to create an exception.</summary>
    public ObjectHeader* SpareException;

    /// <summary>Number of host calls into the VM in progress.</summary>
    public int HostDepth;
    public int MaxCallDepth;
    public int PanicMessage;
    public HostContext Host;
    public StackContext Main;
    public HeapState Heap;
    public SchedulerState Scheduler;
}

/// <summary>What a host function receives: its way back to the instance that called it.</summary>
public unsafe struct HostContext
{
    internal ExecState* State;
    internal GCHandle Handle;
    internal ulong CurrentEnvironment;

    /// <summary>The instance that is calling.</summary>
    public readonly Instance Instance => Unsafe.As<Instance>(Handle.Target!);

    /// <summary>The object given in <see cref="InstanceOptions.UserData"/>.</summary>
    public readonly object? UserData => Instance.UserData;

    /// <summary>Environment of the function value through which the function was called, or 0.</summary>
    public readonly ulong Environment => CurrentEnvironment;

    /// <summary>
    /// Describes an error for the script, which can catch it as a <c>HostException</c>. Return the result
    /// from the host function.
    /// </summary>
    public readonly Status Fail(string message) => Instance.SetHostError("", message);

    /// <summary>Throws an exception object in the script, taking over its count. Return the result.</summary>
    public readonly Status Throw(ulong exception)
    {
        Unwinder.SetException(State, (ObjectHeader*)exception);
        return Status.Exception;
    }
}
