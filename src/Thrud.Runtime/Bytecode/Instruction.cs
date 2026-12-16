using System.Runtime.InteropServices;

namespace Thrud.Runtime.Bytecode;

/// <summary>One 8-byte instruction, or the extension word that follows some of them.</summary>
[StructLayout(LayoutKind.Explicit, Size = 8)]
public readonly struct Instruction : IEquatable<Instruction>
{
    [FieldOffset(0)] public readonly OpCode Op;
    [FieldOffset(2)] public readonly ushort A;
    [FieldOffset(4)] public readonly ushort B;
    [FieldOffset(6)] public readonly ushort C;

    /// <summary>The 32-bit operand: the same bits as <see cref="B"/> and <see cref="C"/>.</summary>
    [FieldOffset(4)] public readonly int Bx;

    /// <summary>All 64 bits. This is the value when the word is an extension word.</summary>
    [FieldOffset(0)] public readonly ulong Bits;

    public Instruction(OpCode op, ushort a = 0, ushort b = 0, ushort c = 0)
    {
        Op = op;
        A = a;
        B = b;
        C = c;
    }

    public Instruction(OpCode op, ushort a, int bx)
    {
        Op = op;
        A = a;
        Bx = bx;
    }

    public Instruction(ulong bits) => Bits = bits;

    public bool Equals(Instruction other) => Bits == other.Bits;

    public override bool Equals(object? obj) => obj is Instruction other && Equals(other);

    public override int GetHashCode() => Bits.GetHashCode();

    public static bool operator ==(Instruction left, Instruction right) => left.Bits == right.Bits;

    public static bool operator !=(Instruction left, Instruction right) => left.Bits != right.Bits;
}
