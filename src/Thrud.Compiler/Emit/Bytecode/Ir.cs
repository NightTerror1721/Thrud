using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

internal enum IrKind : byte
{
    Instruction,

    /// <summary>An instruction whose jump operand is <see cref="Ir.Label"/>.</summary>
    Jump,

    /// <summary>Places a label.</summary>
    Label,

    /// <summary>The next instruction comes from the source line in <see cref="Ir.A"/>.</summary>
    Line,

    /// <summary>
    /// A <c>Switch</c> on the register in <see cref="Ir.A"/>, with the labels of table <see cref="Ir.Wide"/> of
    /// the function: the default first, then one per index.
    /// </summary>
    Switch,

    /// <summary>
    /// No instruction: a read of the register in <see cref="Ir.A"/> for the allocator. It keeps an owned register
    /// to the end of a statement, so that its slot is not reused while a borrowed copy of its reference is in use.
    /// </summary>
    Keep,

    /// <summary>
    /// No instruction: the handlers of region <see cref="Ir.A"/> of the function protect the code from here when
    /// <see cref="Ir.B"/> is 1, and up to here when it is 0.
    /// </summary>
    Region,

    /// <summary>
    /// No instruction: a handler starts here, and the VM has written the exception in the owned register in
    /// <see cref="Ir.A"/>. A write for the allocator.
    /// </summary>
    Catch,

    /// <summary>
    /// The allocator puts here a release of each owned slot whose value nothing reads any more: a freeze that
    /// follows sees who still has its object. Nothing after it knows this kind.
    /// </summary>
    ReleaseDead,
}

/// <summary>The handlers of a region of a function: for each, the IR label it starts at, the type it catches or -1, and its register.</summary>
internal readonly record struct RegionCode(int Depth, (int Label, int Type, int Register)[] Handlers);

/// <summary>
/// One instruction of a function before registers are allocated. Register operands use the encoding of
/// <see cref="Registers"/>; which operands are registers comes from <see cref="OpCodeInfo"/>.
/// </summary>
internal struct Ir
{
    public IrKind Kind;
    public OpCode Op;
    public int A;
    public int B;
    public int C;

    /// <summary>Bx for the wide formats, the extension word, or the label of a jump or a mark.</summary>
    public long Wide;

    /// <summary>The label of a jump or of a mark, kept in <see cref="Wide"/> so that an instruction takes 24 bytes.</summary>
    public int Label
    {
        readonly get => (int)Wide;
        set => Wide = value;
    }
}

/// <summary>
/// The register numbers of the IR: parameters and results are their own numbers; the window and the virtual
/// registers, which the allocator places in the locals area, are marked by a high bit.
/// </summary>
internal static class Registers
{
    public const int WindowBase = 0x0080_0000;
    public const int VirtualBase = 0x0100_0000;

    public static int Window(int index) => WindowBase + index;

    public static bool IsWindow(int register) => register is >= WindowBase and < VirtualBase;

    public static bool IsVirtual(int register) => register >= VirtualBase;

    public static bool IsRegister(Operand operand) =>
        operand is Operand.Dst or Operand.Src or Operand.SrcDst or Operand.Any or Operand.DstAny or Operand.Window or Operand.Ptr or Operand.DstPtr
            or Operand.Ref or Operand.DstRef or Operand.Owned or Operand.DstOwned or Operand.Movable
            or Operand.Weak or Operand.OwnedWeak or Operand.MovableWeak or Operand.DstWeak
            or Operand.View or Operand.DstView or Operand.Range or Operand.DstFunction or Operand.FunctionValue
            or Operand.DstType or Operand.TypeHandle;

    /// <summary>A move empties its source, and a release its register: both count as written.</summary>
    public static bool IsWrite(Operand operand) =>
        operand is Operand.Dst or Operand.DstAny or Operand.SrcDst or Operand.DstPtr or Operand.DstRef or Operand.DstOwned or Operand.DstWeak or Operand.DstFunction
            or Operand.Movable or Operand.Owned or Operand.MovableWeak or Operand.OwnedWeak or Operand.DstView or Operand.DstType;

    public static bool IsRead(Operand operand) =>
        operand is Operand.Src or Operand.Any or Operand.SrcDst or Operand.Window or Operand.Ptr
            or Operand.Ref or Operand.Owned or Operand.Movable or Operand.Weak or Operand.OwnedWeak or Operand.MovableWeak
            or Operand.View or Operand.Range or Operand.FunctionValue or Operand.TypeHandle;

    /// <summary>
    /// An operand of two registers, the one named and the next: a view, the start and end of a range, or a
    /// function value, its descriptor and its environment.
    /// </summary>
    public static bool IsPair(Operand operand) => operand is Operand.View or Operand.DstView or Operand.Range or Operand.FunctionValue;

    /// <summary>The register operands of an instruction: in A, B and C, the ones that hold registers.</summary>
    public static (Operand A, Operand B, Operand C) Operands(OpCode op)
    {
        OpCodeInfo info = OpCodeInfo.Get(op);
        return info.Format switch
        {
            InstructionFormat.ABC or InstructionFormat.ABsC or InstructionFormat.ABCW => (info.A, info.B, info.C),
            InstructionFormat.A or InstructionFormat.ABx or InstructionFormat.AsBx or InstructionFormat.AW => (info.A, Operand.None, Operand.None),
            _ => (Operand.None, Operand.None, Operand.None),
        };
    }

    /// <summary>Whether control never continues to the next instruction.</summary>
    public static bool EndsBlock(OpCode op) => op is OpCode.Jmp or OpCode.Ret or OpCode.Ret1 or OpCode.Ret0 or OpCode.Panic or OpCode.Throw or OpCode.Rethrow;
}
