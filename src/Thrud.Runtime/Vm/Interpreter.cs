using System.Runtime.CompilerServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>
/// Runs bytecode: one method with one switch. docs/opcodes.md has the semantics of each instruction.
/// </summary>
/// <remarks>
/// The speed of the whole VM depends on how the JIT compiles <see cref="Run"/>. So it has no try blocks, it
/// keeps its state in locals, handlers do one simple thing, and anything heavy is a call to a method that is
/// not inlined. Operands are read through <c>ip</c> when needed instead of being decoded beforehand.
/// </remarks>
internal static unsafe class Interpreter
{
    /// <summary>What a call takes from the instruction budget.</summary>
    public const int CallCost = 4;

    /// <summary>Preparing a frame takes one more for every 8 registers to zero, so that huge frames are not free.</summary>
    public const int FrameCostShift = 3;

    /// <summary>
    /// Runs from <c>s-&gt;Ip</c> until the frame that the host pushed returns or is unwound. Results are left
    /// at <c>s-&gt;Base</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static Status Run(ExecState* s)
    {
        Instruction* ip = s->Ip;
        ulong* r = s->Base;
        CallRecord* record = s->CallTop;
        ModuleContext* module = record->Function->Module;
        long budget = s->Budget;

        // Shared by several handlers through the labels after the switch.
        RuntimeFunction* function;
        TypeDescriptor* type;
        ulong environment;
        ulong value;
        ulong* slot;
        int offset;
        Status status;

        while (true)
        {
            OpCode op = ip->Op;

        dispatch:
            switch (op)
            {
                // Control flow and calls
                case OpCode.Nop: ip++; continue;
                case OpCode.Jmp:
                    offset = ip->Bx;
                    goto jump;
                case OpCode.JmpIf: if ((uint)r[ip->A] != 0) { goto jumpWide; } ip++; continue;
                case OpCode.JmpIfNot: if ((uint)r[ip->A] == 0) { goto jumpWide; } ip++; continue;
                case OpCode.JmpIfNull: if (r[ip->A] == 0) { goto jumpWide; } ip++; continue;
                case OpCode.JmpIfNotNull: if (r[ip->A] != 0) { goto jumpWide; } ip++; continue;
                case OpCode.Switch:
                {
                    // Layout: count, default offset, offsets.
                    int* table = (int*)module->Constants[ip->Bx];
                    uint index = (uint)r[ip->A];
                    ip += index < (uint)table[0] ? table[2 + index] : table[1];
                    continue;
                }
                case OpCode.Call:
                    function = module->Functions[ip->Bx];
                    environment = 0;
                    goto call;
                case OpCode.CallHost:
                    function = module->HostFunctions[ip->Bx];
                    environment = 0;
                    goto callHost;
                case OpCode.CallIntrinsic:
                    // The output of print belongs to the game, which can call back.
                    s->Ip = ip;
                    s->Base = r;
                    s->CallTop = record;
                    s->Budget = budget;
                    status = s->Intrinsics[ip->Bx](s, r + ip->A);
                    record = s->CallTop;
                    budget = s->Budget;
                    if (status != Status.Ok)
                    {
                        goto fail;
                    }

                    ip++;
                    continue;
                case OpCode.Ret:
                {
                    // Going up is right even if the ranges overlap, because results only move down.
                    ulong* source = r + ip->A;
                    int count = ip->B;
                    for (int i = 0; i < count; i++)
                    {
                        r[i] = source[i];
                    }

                    goto leave;
                }
                case OpCode.Ret1:
                    r[0] = r[ip->A];
                    goto leave;
                case OpCode.Ret0: goto leave;
                case OpCode.Throw:
                    s->Ip = ip;
                    s->Base = r;
                    s->CallTop = record;
                    status = Unwinder.Throw(s, r + ip->A, keepTrace: false);
                    goto fail;
                case OpCode.Rethrow:
                    s->Ip = ip;
                    s->Base = r;
                    s->CallTop = record;
                    status = Unwinder.Throw(s, r + ip->A, keepTrace: true);
                    goto fail;
                case OpCode.Panic:
                    s->PanicMessage = ip->Bx;
                    status = Status.Panic;
                    goto fail;
                case OpCode.Break:
                    s->Ip = ip;
                    s->Base = r;
                    s->CallTop = record;
                    s->Budget = budget;
                    op = s->Host.Instance.HandleBreakpoint();

                    // As in a host call, the debugger may have called a script.
                    record = s->CallTop;
                    budget = s->Budget;
                    goto dispatch;

                // Moves and constants
                case OpCode.Mov: r[ip->A] = r[ip->B]; ip++; continue;
                case OpCode.MovN:
                    Buffer.MemoryCopy(r + ip->B, r + ip->A, ip->C * 8u, ip->C * 8u);
                    ip++;
                    continue;
                case OpCode.ZeroN:
                    new Span<ulong>(r + ip->A, ip->B).Clear();
                    ip++;
                    continue;
                case OpCode.LoadK32: r[ip->A] = (uint)ip->Bx; ip++; continue;
                case OpCode.LoadKS64: r[ip->A] = (ulong)(long)ip->Bx; ip++; continue;
                case OpCode.LoadK64: r[ip->A] = ip[1].Bits; ip += 2; continue;
                case OpCode.LoadConstN:
                    Buffer.MemoryCopy(module->Constants[ip->B], r + ip->A, ip->C * 8u, ip->C * 8u);
                    ip++;
                    continue;

                // 32-bit integers
                case OpCode.Add32: r[ip->A] = (uint)r[ip->B] + (uint)r[ip->C]; ip++; continue;
                case OpCode.Sub32: r[ip->A] = (uint)r[ip->B] - (uint)r[ip->C]; ip++; continue;
                case OpCode.Mul32: r[ip->A] = (uint)r[ip->B] * (uint)r[ip->C]; ip++; continue;
                case OpCode.DivS32:
                {
                    int left = (int)r[ip->B], right = (int)r[ip->C];
                    if (right == 0)
                    {
                        goto divideByZero;
                    }

                    if (right == -1 && left == int.MinValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)(left / right);
                    ip++;
                    continue;
                }
                case OpCode.DivU32:
                {
                    uint right = (uint)r[ip->C];
                    if (right == 0)
                    {
                        goto divideByZero;
                    }

                    r[ip->A] = (uint)r[ip->B] / right;
                    ip++;
                    continue;
                }
                case OpCode.DivS8:
                {
                    int left = (int)r[ip->B], right = (int)r[ip->C];
                    if (right == 0)
                    {
                        goto divideByZero;
                    }

                    if (right == -1 && left == sbyte.MinValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)(left / right);
                    ip++;
                    continue;
                }
                case OpCode.DivS16:
                {
                    int left = (int)r[ip->B], right = (int)r[ip->C];
                    if (right == 0)
                    {
                        goto divideByZero;
                    }

                    if (right == -1 && left == short.MinValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)(left / right);
                    ip++;
                    continue;
                }
                case OpCode.RemS32:
                {
                    int right = (int)r[ip->C];
                    if (right == 0)
                    {
                        goto divideByZero;
                    }

                    r[ip->A] = right == -1 ? 0 : (uint)((int)r[ip->B] % right);
                    ip++;
                    continue;
                }
                case OpCode.RemU32:
                {
                    uint right = (uint)r[ip->C];
                    if (right == 0)
                    {
                        goto divideByZero;
                    }

                    r[ip->A] = (uint)r[ip->B] % right;
                    ip++;
                    continue;
                }
                case OpCode.And32: r[ip->A] = (uint)r[ip->B] & (uint)r[ip->C]; ip++; continue;
                case OpCode.Or32: r[ip->A] = (uint)r[ip->B] | (uint)r[ip->C]; ip++; continue;
                case OpCode.Xor32: r[ip->A] = (uint)r[ip->B] ^ (uint)r[ip->C]; ip++; continue;
                case OpCode.Shl32: r[ip->A] = (uint)r[ip->B] << (int)r[ip->C]; ip++; continue;
                case OpCode.ShrS32: r[ip->A] = (uint)((int)r[ip->B] >> (int)r[ip->C]); ip++; continue;
                case OpCode.ShrU32: r[ip->A] = (uint)r[ip->B] >> (int)r[ip->C]; ip++; continue;
                case OpCode.Neg32: r[ip->A] = 0u - (uint)r[ip->B]; ip++; continue;
                case OpCode.Not32: r[ip->A] = ~(uint)r[ip->B]; ip++; continue;
                case OpCode.AddK32: r[ip->A] = (uint)r[ip->B] + (uint)(short)ip->C; ip++; continue;
                case OpCode.MulK32: r[ip->A] = (uint)r[ip->B] * (uint)(short)ip->C; ip++; continue;
                case OpCode.AndK32: r[ip->A] = (uint)r[ip->B] & (uint)(short)ip->C; ip++; continue;
                case OpCode.OrK32: r[ip->A] = (uint)r[ip->B] | (uint)(int)(short)ip->C; ip++; continue;
                case OpCode.XorK32: r[ip->A] = (uint)r[ip->B] ^ (uint)(short)ip->C; ip++; continue;
                case OpCode.ShlK32: r[ip->A] = (uint)r[ip->B] << ip->C; ip++; continue;
                case OpCode.ShrSK32: r[ip->A] = (uint)((int)r[ip->B] >> ip->C); ip++; continue;
                case OpCode.ShrUK32: r[ip->A] = (uint)r[ip->B] >> ip->C; ip++; continue;
                case OpCode.Wrap8S: r[ip->A] = (uint)(sbyte)r[ip->B]; ip++; continue;
                case OpCode.Wrap8U: r[ip->A] = (uint)(byte)r[ip->B]; ip++; continue;
                case OpCode.Wrap16S: r[ip->A] = (uint)(short)r[ip->B]; ip++; continue;
                case OpCode.Wrap16U: r[ip->A] = (uint)(ushort)r[ip->B]; ip++; continue;

                // 64-bit integers
                case OpCode.Add64: r[ip->A] = r[ip->B] + r[ip->C]; ip++; continue;
                case OpCode.Sub64: r[ip->A] = r[ip->B] - r[ip->C]; ip++; continue;
                case OpCode.Mul64: r[ip->A] = r[ip->B] * r[ip->C]; ip++; continue;
                case OpCode.DivS64:
                {
                    long left = (long)r[ip->B], right = (long)r[ip->C];
                    if (right == 0)
                    {
                        goto divideByZero;
                    }

                    if (right == -1 && left == long.MinValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (ulong)(left / right);
                    ip++;
                    continue;
                }
                case OpCode.DivU64:
                {
                    ulong right = r[ip->C];
                    if (right == 0)
                    {
                        goto divideByZero;
                    }

                    r[ip->A] = r[ip->B] / right;
                    ip++;
                    continue;
                }
                case OpCode.RemS64:
                {
                    long right = (long)r[ip->C];
                    if (right == 0)
                    {
                        goto divideByZero;
                    }

                    r[ip->A] = right == -1 ? 0 : (ulong)((long)r[ip->B] % right);
                    ip++;
                    continue;
                }
                case OpCode.RemU64:
                {
                    ulong right = r[ip->C];
                    if (right == 0)
                    {
                        goto divideByZero;
                    }

                    r[ip->A] = r[ip->B] % right;
                    ip++;
                    continue;
                }
                case OpCode.And64: r[ip->A] = r[ip->B] & r[ip->C]; ip++; continue;
                case OpCode.Or64: r[ip->A] = r[ip->B] | r[ip->C]; ip++; continue;
                case OpCode.Xor64: r[ip->A] = r[ip->B] ^ r[ip->C]; ip++; continue;
                case OpCode.Shl64: r[ip->A] = r[ip->B] << (int)r[ip->C]; ip++; continue;
                case OpCode.ShrS64: r[ip->A] = (ulong)((long)r[ip->B] >> (int)r[ip->C]); ip++; continue;
                case OpCode.ShrU64: r[ip->A] = r[ip->B] >> (int)r[ip->C]; ip++; continue;
                case OpCode.Neg64: r[ip->A] = 0ul - r[ip->B]; ip++; continue;
                case OpCode.Not64: r[ip->A] = ~r[ip->B]; ip++; continue;
                case OpCode.AddK64: r[ip->A] = r[ip->B] + (ulong)(short)ip->C; ip++; continue;
                case OpCode.MulK64: r[ip->A] = r[ip->B] * (ulong)(short)ip->C; ip++; continue;
                case OpCode.AndK64: r[ip->A] = r[ip->B] & (ulong)(short)ip->C; ip++; continue;
                case OpCode.OrK64: r[ip->A] = r[ip->B] | (ulong)(long)(short)ip->C; ip++; continue;
                case OpCode.XorK64: r[ip->A] = r[ip->B] ^ (ulong)(short)ip->C; ip++; continue;
                case OpCode.ShlK64: r[ip->A] = r[ip->B] << ip->C; ip++; continue;
                case OpCode.ShrSK64: r[ip->A] = (ulong)((long)r[ip->B] >> ip->C); ip++; continue;
                case OpCode.ShrUK64: r[ip->A] = r[ip->B] >> ip->C; ip++; continue;

                // 32-bit floating point
                case OpCode.AddF32: r[ip->A] = BitConverter.SingleToUInt32Bits(*(float*)&r[ip->B] + *(float*)&r[ip->C]); ip++; continue;
                case OpCode.SubF32: r[ip->A] = BitConverter.SingleToUInt32Bits(*(float*)&r[ip->B] - *(float*)&r[ip->C]); ip++; continue;
                case OpCode.MulF32: r[ip->A] = BitConverter.SingleToUInt32Bits(*(float*)&r[ip->B] * *(float*)&r[ip->C]); ip++; continue;
                case OpCode.DivF32: r[ip->A] = BitConverter.SingleToUInt32Bits(*(float*)&r[ip->B] / *(float*)&r[ip->C]); ip++; continue;
                case OpCode.RemF32: r[ip->A] = BitConverter.SingleToUInt32Bits(*(float*)&r[ip->B] % *(float*)&r[ip->C]); ip++; continue;
                case OpCode.NegF32: r[ip->A] = (uint)r[ip->B] ^ 0x8000_0000u; ip++; continue;
                case OpCode.AbsF32: r[ip->A] = (uint)r[ip->B] & 0x7FFF_FFFFu; ip++; continue;
                case OpCode.SqrtF32: r[ip->A] = BitConverter.SingleToUInt32Bits(MathF.Sqrt(*(float*)&r[ip->B])); ip++; continue;
                case OpCode.MinF32: r[ip->A] = BitConverter.SingleToUInt32Bits(MathF.Min(*(float*)&r[ip->B], *(float*)&r[ip->C])); ip++; continue;
                case OpCode.MaxF32: r[ip->A] = BitConverter.SingleToUInt32Bits(MathF.Max(*(float*)&r[ip->B], *(float*)&r[ip->C])); ip++; continue;
                case OpCode.FloorF32: r[ip->A] = BitConverter.SingleToUInt32Bits(MathF.Floor(*(float*)&r[ip->B])); ip++; continue;
                case OpCode.CeilF32: r[ip->A] = BitConverter.SingleToUInt32Bits(MathF.Ceiling(*(float*)&r[ip->B])); ip++; continue;
                case OpCode.RoundF32: r[ip->A] = BitConverter.SingleToUInt32Bits(MathF.Round(*(float*)&r[ip->B])); ip++; continue;
                case OpCode.TruncF32: r[ip->A] = BitConverter.SingleToUInt32Bits(MathF.Truncate(*(float*)&r[ip->B])); ip++; continue;
                case OpCode.FmaF32: r[ip->A] = BitConverter.SingleToUInt32Bits(MathF.FusedMultiplyAdd(*(float*)&r[ip->B], *(float*)&r[ip->C], *(float*)&r[ip->A])); ip++; continue;

                // 64-bit floating point
                case OpCode.AddF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(*(double*)&r[ip->B] + *(double*)&r[ip->C]); ip++; continue;
                case OpCode.SubF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(*(double*)&r[ip->B] - *(double*)&r[ip->C]); ip++; continue;
                case OpCode.MulF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(*(double*)&r[ip->B] * *(double*)&r[ip->C]); ip++; continue;
                case OpCode.DivF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(*(double*)&r[ip->B] / *(double*)&r[ip->C]); ip++; continue;
                case OpCode.RemF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(*(double*)&r[ip->B] % *(double*)&r[ip->C]); ip++; continue;
                case OpCode.NegF64: r[ip->A] = r[ip->B] ^ 0x8000_0000_0000_0000ul; ip++; continue;
                case OpCode.AbsF64: r[ip->A] = r[ip->B] & 0x7FFF_FFFF_FFFF_FFFFul; ip++; continue;
                case OpCode.SqrtF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(Math.Sqrt(*(double*)&r[ip->B])); ip++; continue;
                case OpCode.MinF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(Math.Min(*(double*)&r[ip->B], *(double*)&r[ip->C])); ip++; continue;
                case OpCode.MaxF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(Math.Max(*(double*)&r[ip->B], *(double*)&r[ip->C])); ip++; continue;
                case OpCode.FloorF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(Math.Floor(*(double*)&r[ip->B])); ip++; continue;
                case OpCode.CeilF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(Math.Ceiling(*(double*)&r[ip->B])); ip++; continue;
                case OpCode.RoundF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(Math.Round(*(double*)&r[ip->B])); ip++; continue;
                case OpCode.TruncF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(Math.Truncate(*(double*)&r[ip->B])); ip++; continue;
                case OpCode.FmaF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(Math.FusedMultiplyAdd(*(double*)&r[ip->B], *(double*)&r[ip->C], *(double*)&r[ip->A])); ip++; continue;

                // Comparisons
                case OpCode.Eq32: r[ip->A] = (uint)r[ip->B] == (uint)r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.Ne32: r[ip->A] = (uint)r[ip->B] != (uint)r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LtS32: r[ip->A] = (int)r[ip->B] < (int)r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LeS32: r[ip->A] = (int)r[ip->B] <= (int)r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LtU32: r[ip->A] = (uint)r[ip->B] < (uint)r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LeU32: r[ip->A] = (uint)r[ip->B] <= (uint)r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.Eq64: r[ip->A] = r[ip->B] == r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.Ne64: r[ip->A] = r[ip->B] != r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LtS64: r[ip->A] = (long)r[ip->B] < (long)r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LeS64: r[ip->A] = (long)r[ip->B] <= (long)r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LtU64: r[ip->A] = r[ip->B] < r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LeU64: r[ip->A] = r[ip->B] <= r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.EqF32: r[ip->A] = *(float*)&r[ip->B] == *(float*)&r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.NeF32: r[ip->A] = *(float*)&r[ip->B] != *(float*)&r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LtF32: r[ip->A] = *(float*)&r[ip->B] < *(float*)&r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LeF32: r[ip->A] = *(float*)&r[ip->B] <= *(float*)&r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.EqF64: r[ip->A] = *(double*)&r[ip->B] == *(double*)&r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.NeF64: r[ip->A] = *(double*)&r[ip->B] != *(double*)&r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LtF64: r[ip->A] = *(double*)&r[ip->B] < *(double*)&r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.LeF64: r[ip->A] = *(double*)&r[ip->B] <= *(double*)&r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.NotB: r[ip->A] = (uint)r[ip->B] ^ 1u; ip++; continue;

                // Compare and jump
                case OpCode.JmpEq32: if ((uint)r[ip->A] == (uint)r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpNe32: if ((uint)r[ip->A] != (uint)r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLtS32: if ((int)r[ip->A] < (int)r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLeS32: if ((int)r[ip->A] <= (int)r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLtU32: if ((uint)r[ip->A] < (uint)r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLeU32: if ((uint)r[ip->A] <= (uint)r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpEqK32: if ((int)r[ip->A] == (short)ip->B) { goto jumpShort; } ip++; continue;
                case OpCode.JmpNeK32: if ((int)r[ip->A] != (short)ip->B) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLtSK32: if ((int)r[ip->A] < (short)ip->B) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLeSK32: if ((int)r[ip->A] <= (short)ip->B) { goto jumpShort; } ip++; continue;
                case OpCode.JmpGtSK32: if ((int)r[ip->A] > (short)ip->B) { goto jumpShort; } ip++; continue;
                case OpCode.JmpGeSK32: if ((int)r[ip->A] >= (short)ip->B) { goto jumpShort; } ip++; continue;
                case OpCode.JmpEq64: if (r[ip->A] == r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpNe64: if (r[ip->A] != r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLtS64: if ((long)r[ip->A] < (long)r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLeS64: if ((long)r[ip->A] <= (long)r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLtU64: if (r[ip->A] < r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLeU64: if (r[ip->A] <= r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpEqF32: if (*(float*)&r[ip->A] == *(float*)&r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpNeF32: if (*(float*)&r[ip->A] != *(float*)&r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLtF32: if (*(float*)&r[ip->A] < *(float*)&r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLeF32: if (*(float*)&r[ip->A] <= *(float*)&r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpNotLtF32: if (!(*(float*)&r[ip->A] < *(float*)&r[ip->B])) { goto jumpShort; } ip++; continue;
                case OpCode.JmpNotLeF32: if (!(*(float*)&r[ip->A] <= *(float*)&r[ip->B])) { goto jumpShort; } ip++; continue;
                case OpCode.JmpEqF64: if (*(double*)&r[ip->A] == *(double*)&r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpNeF64: if (*(double*)&r[ip->A] != *(double*)&r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLtF64: if (*(double*)&r[ip->A] < *(double*)&r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpLeF64: if (*(double*)&r[ip->A] <= *(double*)&r[ip->B]) { goto jumpShort; } ip++; continue;
                case OpCode.JmpNotLtF64: if (!(*(double*)&r[ip->A] < *(double*)&r[ip->B])) { goto jumpShort; } ip++; continue;
                case OpCode.JmpNotLeF64: if (!(*(double*)&r[ip->A] <= *(double*)&r[ip->B])) { goto jumpShort; } ip++; continue;

                // Conversions
                case OpCode.ExtS32To64: r[ip->A] = (ulong)(long)(int)r[ip->B]; ip++; continue;
                case OpCode.ExtU32To64: r[ip->A] = (uint)r[ip->B]; ip++; continue;
                case OpCode.Wrap64To32: r[ip->A] = (uint)r[ip->B]; ip++; continue;
                case OpCode.ConvS32ToF32: r[ip->A] = BitConverter.SingleToUInt32Bits((float)(int)r[ip->B]); ip++; continue;
                case OpCode.ConvS32ToF64: r[ip->A] = BitConverter.DoubleToUInt64Bits((double)(int)r[ip->B]); ip++; continue;
                case OpCode.ConvU32ToF32: r[ip->A] = BitConverter.SingleToUInt32Bits((float)(uint)r[ip->B]); ip++; continue;
                case OpCode.ConvU32ToF64: r[ip->A] = BitConverter.DoubleToUInt64Bits((double)(uint)r[ip->B]); ip++; continue;
                case OpCode.ConvS64ToF32: r[ip->A] = BitConverter.SingleToUInt32Bits((float)(long)r[ip->B]); ip++; continue;
                case OpCode.ConvS64ToF64: r[ip->A] = BitConverter.DoubleToUInt64Bits((double)(long)r[ip->B]); ip++; continue;
                case OpCode.ConvU64ToF32: r[ip->A] = BitConverter.SingleToUInt32Bits((float)r[ip->B]); ip++; continue;
                case OpCode.ConvU64ToF64: r[ip->A] = BitConverter.DoubleToUInt64Bits((double)r[ip->B]); ip++; continue;
                case OpCode.ConvF32ToS32: r[ip->A] = (uint)Conversions.ToS32(*(float*)&r[ip->B]); ip++; continue;
                case OpCode.ConvF32ToU32: r[ip->A] = Conversions.ToU32(*(float*)&r[ip->B]); ip++; continue;
                case OpCode.ConvF32ToS64: r[ip->A] = (ulong)Conversions.ToS64(*(float*)&r[ip->B]); ip++; continue;
                case OpCode.ConvF32ToU64: r[ip->A] = Conversions.ToU64(*(float*)&r[ip->B]); ip++; continue;
                case OpCode.ConvF64ToS32: r[ip->A] = (uint)Conversions.ToS32(*(double*)&r[ip->B]); ip++; continue;
                case OpCode.ConvF64ToU32: r[ip->A] = Conversions.ToU32(*(double*)&r[ip->B]); ip++; continue;
                case OpCode.ConvF64ToS64: r[ip->A] = (ulong)Conversions.ToS64(*(double*)&r[ip->B]); ip++; continue;
                case OpCode.ConvF64ToU64: r[ip->A] = Conversions.ToU64(*(double*)&r[ip->B]); ip++; continue;
                case OpCode.ConvF32ToF64: r[ip->A] = BitConverter.DoubleToUInt64Bits(*(float*)&r[ip->B]); ip++; continue;
                case OpCode.ConvF64ToF32: r[ip->A] = BitConverter.SingleToUInt32Bits((float)*(double*)&r[ip->B]); ip++; continue;
                case OpCode.Sat8S: r[ip->A] = (uint)Math.Min(Math.Max((int)r[ip->B], sbyte.MinValue), sbyte.MaxValue); ip++; continue;
                case OpCode.Sat8U: r[ip->A] = (uint)Math.Min(Math.Max((int)r[ip->B], 0), byte.MaxValue); ip++; continue;
                case OpCode.Sat16S: r[ip->A] = (uint)Math.Min(Math.Max((int)r[ip->B], short.MinValue), short.MaxValue); ip++; continue;
                case OpCode.Sat16U: r[ip->A] = (uint)Math.Min(Math.Max((int)r[ip->B], 0), ushort.MaxValue); ip++; continue;
                case OpCode.CheckChar:
                {
                    uint character = (uint)r[ip->B];
                    if (character > 0x10FFFF || character - 0xD800 < 0x800)
                    {
                        status = Status.InvalidChar;
                        goto fail;
                    }

                    r[ip->A] = character;
                    ip++;
                    continue;
                }

                // Globals
                case OpCode.LdGlob8S: r[ip->A] = (uint)*(sbyte*)(module->Globals + (uint)ip->Bx); ip++; continue;
                case OpCode.LdGlob8U: r[ip->A] = *(module->Globals + (uint)ip->Bx); ip++; continue;
                case OpCode.LdGlob16S: r[ip->A] = (uint)*(short*)(module->Globals + (uint)ip->Bx); ip++; continue;
                case OpCode.LdGlob16U: r[ip->A] = *(ushort*)(module->Globals + (uint)ip->Bx); ip++; continue;
                case OpCode.LdGlob32: r[ip->A] = *(uint*)(module->Globals + (uint)ip->Bx); ip++; continue;
                case OpCode.LdGlob64: r[ip->A] = *(ulong*)(module->Globals + (uint)ip->Bx); ip++; continue;
                case OpCode.LdGlobRef:
                    value = *(ulong*)(module->Globals + (uint)ip->Bx);
                    goto retainAndOwn;
                case OpCode.LdGlobRefB: r[ip->A] = *(ulong*)(module->Globals + (uint)ip->Bx); ip++; continue;
                case OpCode.StGlob8: *(module->Globals + (uint)ip->Bx) = (byte)r[ip->A]; ip++; continue;
                case OpCode.StGlob16: *(ushort*)(module->Globals + (uint)ip->Bx) = (ushort)r[ip->A]; ip++; continue;
                case OpCode.StGlob32: *(uint*)(module->Globals + (uint)ip->Bx) = (uint)r[ip->A]; ip++; continue;
                case OpCode.StGlob64: *(ulong*)(module->Globals + (uint)ip->Bx) = r[ip->A]; ip++; continue;
                case OpCode.StGlobRef:
                    slot = (ulong*)(module->Globals + (uint)ip->Bx);
                    goto storeReference;
                case OpCode.GlobPtr: r[ip->A] = (ulong)(module->Globals + (uint)ip->Bx); ip++; continue;

                // Object fields
                case OpCode.LdFld8S: r[ip->A] = (uint)*(sbyte*)((byte*)r[ip->B] + 16 + ip->C); ip++; continue;
                case OpCode.LdFld8U: r[ip->A] = *((byte*)r[ip->B] + 16 + ip->C); ip++; continue;
                case OpCode.LdFld16S: r[ip->A] = (uint)*(short*)((byte*)r[ip->B] + 16 + ip->C); ip++; continue;
                case OpCode.LdFld16U: r[ip->A] = *(ushort*)((byte*)r[ip->B] + 16 + ip->C); ip++; continue;
                case OpCode.LdFld32: r[ip->A] = *(uint*)((byte*)r[ip->B] + 16 + ip->C); ip++; continue;
                case OpCode.LdFld64: r[ip->A] = *(ulong*)((byte*)r[ip->B] + 16 + ip->C); ip++; continue;
                case OpCode.LdFldRef:
                    value = *(ulong*)((byte*)r[ip->B] + 16 + ip->C);
                    goto retainAndOwn;
                case OpCode.LdFldRefB: r[ip->A] = *(ulong*)((byte*)r[ip->B] + 16 + ip->C); ip++; continue;
                case OpCode.StFld8: *((byte*)r[ip->B] + 16 + ip->C) = (byte)r[ip->A]; ip++; continue;
                case OpCode.StFld16: *(ushort*)((byte*)r[ip->B] + 16 + ip->C) = (ushort)r[ip->A]; ip++; continue;
                case OpCode.StFld32: *(uint*)((byte*)r[ip->B] + 16 + ip->C) = (uint)r[ip->A]; ip++; continue;
                case OpCode.StFld64: *(ulong*)((byte*)r[ip->B] + 16 + ip->C) = r[ip->A]; ip++; continue;
                case OpCode.StFldRef:
                    slot = (ulong*)((byte*)r[ip->B] + 16 + ip->C);
                    goto storeReference;
                case OpCode.FldPtr: r[ip->A] = r[ip->B] + 16 + ip->C; ip++; continue;
                case OpCode.LdFldWeak:
                    value = *(ulong*)((byte*)r[ip->B] + 16 + ip->C);
                    goto retainAndOwnWeak;
                case OpCode.StFldWeak:
                    slot = (ulong*)((byte*)r[ip->B] + 16 + ip->C);
                    goto storeWeak;

                // Array elements
                case OpCode.LdElem8S:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    r[ip->A] = (uint)*(sbyte*)(array + 16 + index);
                    ip++;
                    continue;
                }
                case OpCode.LdElem8U:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    r[ip->A] = *(array + 16 + index);
                    ip++;
                    continue;
                }
                case OpCode.LdElem16S:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    r[ip->A] = (uint)*(short*)(array + 16 + ((nuint)index * 2));
                    ip++;
                    continue;
                }
                case OpCode.LdElem16U:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    r[ip->A] = *(ushort*)(array + 16 + ((nuint)index * 2));
                    ip++;
                    continue;
                }
                case OpCode.LdElem32:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    r[ip->A] = *(uint*)(array + 16 + ((nuint)index * 4));
                    ip++;
                    continue;
                }
                case OpCode.LdElem64:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    r[ip->A] = *(ulong*)(array + 16 + ((nuint)index * 8));
                    ip++;
                    continue;
                }
                case OpCode.LdElemRef:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    value = *(ulong*)(array + 16 + ((nuint)index * 8));
                    goto retainAndOwn;
                }
                case OpCode.LdElemRefB:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    r[ip->A] = *(ulong*)(array + 16 + ((nuint)index * 8));
                    ip++;
                    continue;
                }
                case OpCode.StElem8:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    *(array + 16 + index) = (byte)r[ip->A];
                    ip++;
                    continue;
                }
                case OpCode.StElem16:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    *(ushort*)(array + 16 + ((nuint)index * 2)) = (ushort)r[ip->A];
                    ip++;
                    continue;
                }
                case OpCode.StElem32:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    *(uint*)(array + 16 + ((nuint)index * 4)) = (uint)r[ip->A];
                    ip++;
                    continue;
                }
                case OpCode.StElem64:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    *(ulong*)(array + 16 + ((nuint)index * 8)) = r[ip->A];
                    ip++;
                    continue;
                }
                case OpCode.StElemRef:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    slot = (ulong*)(array + 16 + ((nuint)index * 8));
                    goto storeReference;
                }
                case OpCode.ElemPtr:
                {
                    byte* array = (byte*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)((ObjectHeader*)array)->Length)
                    {
                        goto indexOutOfRange;
                    }

                    r[ip->A] = (ulong)(array + 16) + ((ulong)index * (uint)ip[1].Bits) + (ip[1].Bits >> 32);
                    ip += 2;
                    continue;
                }

                // Through a pointer
                case OpCode.LdInd8S: r[ip->A] = (uint)*(sbyte*)((byte*)r[ip->B] + ip->C); ip++; continue;
                case OpCode.LdInd8U: r[ip->A] = *((byte*)r[ip->B] + ip->C); ip++; continue;
                case OpCode.LdInd16S: r[ip->A] = (uint)*(short*)((byte*)r[ip->B] + ip->C); ip++; continue;
                case OpCode.LdInd16U: r[ip->A] = *(ushort*)((byte*)r[ip->B] + ip->C); ip++; continue;
                case OpCode.LdInd32: r[ip->A] = *(uint*)((byte*)r[ip->B] + ip->C); ip++; continue;
                case OpCode.LdInd64: r[ip->A] = *(ulong*)((byte*)r[ip->B] + ip->C); ip++; continue;
                case OpCode.LdIndRef:
                    value = *(ulong*)((byte*)r[ip->B] + ip->C);
                    goto retainAndOwn;
                case OpCode.LdIndRefB: r[ip->A] = *(ulong*)((byte*)r[ip->B] + ip->C); ip++; continue;
                case OpCode.StInd8: *((byte*)r[ip->B] + ip->C) = (byte)r[ip->A]; ip++; continue;
                case OpCode.StInd16: *(ushort*)((byte*)r[ip->B] + ip->C) = (ushort)r[ip->A]; ip++; continue;
                case OpCode.StInd32: *(uint*)((byte*)r[ip->B] + ip->C) = (uint)r[ip->A]; ip++; continue;
                case OpCode.StInd64: *(ulong*)((byte*)r[ip->B] + ip->C) = r[ip->A]; ip++; continue;
                case OpCode.StIndRef:
                    slot = (ulong*)((byte*)r[ip->B] + ip->C);
                    goto storeReference;
                case OpCode.FramePtr: r[ip->A] = (ulong)((byte*)(r + record->Function->FirstMemory) + (uint)ip->Bx); ip++; continue;
                case OpCode.ViewPtr:
                {
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)r[ip->B + 1])
                    {
                        goto indexOutOfRange;
                    }

                    r[ip->A] = r[ip->B] + ((ulong)index * (uint)ip[1].Bits) + (ip[1].Bits >> 32);
                    ip += 2;
                    continue;
                }
                case OpCode.LdIndWeak:
                    value = *(ulong*)((byte*)r[ip->B] + ip->C);
                    goto retainAndOwnWeak;
                case OpCode.StIndWeak:
                    slot = (ulong*)((byte*)r[ip->B] + ip->C);
                    goto storeWeak;

                // References and objects
                case OpCode.RefCopy:
                    value = r[ip->B];
                    goto retainAndOwn;
                case OpCode.RefMove:
                    value = r[ip->B];
                    r[ip->B] = 0;
                    goto own;
                case OpCode.RefTake:
                    value = r[ip->B];
                    r[ip->B] = 0;
                    r[ip->A] = value;
                    ip++;
                    continue;
                case OpCode.RefRelease:
                    value = r[ip->A];
                    r[ip->A] = 0;
                    Heap.Release(s, value);
                    ip++;
                    continue;
                case OpCode.CheckNotNull:
                    if (r[ip->A] == 0)
                    {
                        status = Status.NullReference;
                        goto fail;
                    }

                    ip++;
                    continue;
                case OpCode.RefEq: r[ip->A] = r[ip->B] == r[ip->C] ? 1u : 0u; ip++; continue;
                case OpCode.IsNull: r[ip->A] = r[ip->B] == 0 ? 1u : 0u; ip++; continue;
                case OpCode.WeakFromRef:
                    value = r[ip->B];
                    goto retainAndOwnWeak;
                case OpCode.WeakUpgrade:
                    value = r[ip->B];
                    if (value != 0 && ((ObjectHeader*)value)->Strong == 0)
                    {
                        value = 0;
                    }

                    goto retainAndOwn;
                case OpCode.WeakCopy:
                    value = r[ip->B];
                    goto retainAndOwnWeak;
                case OpCode.WeakMove:
                    value = r[ip->B];
                    r[ip->B] = 0;
                    goto ownWeak;
                case OpCode.WeakRelease:
                    value = r[ip->A];
                    r[ip->A] = 0;
                    Heap.WeakRelease(s, value);
                    ip++;
                    continue;
                case OpCode.New:
                    value = (ulong)Heap.New(s, module->Types[ip->Bx]);
                    if (value == 0)
                    {
                        goto outOfMemory;
                    }

                    goto own;
                case OpCode.NewArray:
                    type = module->Types[ip->C];
                    goto newArray;
                case OpCode.ArrayLen: r[ip->A] = (uint)((ObjectHeader*)r[ip->B])->Length; ip++; continue;
                case OpCode.Utf8Next:
                {
                    var text = (ObjectHeader*)r[ip->B];
                    uint index = (uint)r[ip->C];
                    if (index >= (uint)text->Length)
                    {
                        r[ip->A] = uint.MaxValue;
                    }
                    else
                    {
                        uint character = ((byte*)(text + 1))[index];
                        int length = 1;
                        if (character >= 0x80)
                        {
                            character = Strings.Decode((byte*)(text + 1) + index, &length);
                        }

                        r[ip->A] = character;
                        r[ip->C] = index + (uint)length;
                    }

                    ip++;
                    continue;
                }
                case OpCode.LoadStr:
                    value = (ulong)module->Literals[ip->Bx];
                    goto retainAndOwn;

                // Inheritance and interfaces
                case OpCode.CallVirt:
                    function = s->Types[((ObjectHeader*)r[ip->A])->Type]->VTable[ip->B];
                    environment = 0;
                    goto call;
                case OpCode.CallIface:
                {
                    int typeId = ((ObjectHeader*)r[ip->A])->Type;
                    InterfaceCache* cache = module->InterfaceCaches + ip->B;
                    RuntimeFunction** itable = cache->Itable;
                    if (cache->Type != typeId && (itable = TypeSystem.FindItable(s, cache, typeId, module->Types[ip->B])) == null)
                    {
                        status = Status.InvalidCast;
                        goto fail;
                    }

                    function = itable[ip->C];
                    environment = 0;
                    goto call;
                }
                case OpCode.IsType:
                    r[ip->A] = TypeSystem.IsInstance(s, r[ip->B], module->Types[ip->C]) ? 1u : 0u;
                    ip++;
                    continue;
                case OpCode.IsIface:
                    r[ip->A] = TypeSystem.IsInstance(s, r[ip->B], module->Types[ip->C]) ? 1u : 0u;
                    ip++;
                    continue;
                case OpCode.Box:
                    value = (ulong)TypeSystem.Box(s, module->Types[ip->C], r + ip->B);
                    if (value == 0)
                    {
                        goto outOfMemory;
                    }

                    goto own;
                case OpCode.CheckType:
                    type = module->Types[ip->Bx];
                    goto checkType;

                // Function values
                case OpCode.LoadFunc: r[ip->A] = (ulong)module->Functions[ip->Bx]; ip++; continue;
                case OpCode.LoadHostFunc: r[ip->A] = (ulong)module->HostFunctions[ip->Bx]; ip++; continue;
                case OpCode.CallFunc:
                    function = (RuntimeFunction*)r[ip->B];
                    environment = r[ip->B + 1];
                    if (function->Host != null)
                    {
                        goto callHost;
                    }

                    goto call;
                case OpCode.LdEnv: r[ip->A] = record->Environment; ip++; continue;

                // Coroutines
                case OpCode.CoCreate:
                {
                    ObjectHeader* coroutine;
                    ulong* source = r + ip->B;
                    s->Budget = budget;
                    status = Coroutines.Create(s, (RuntimeFunction*)source[0], source[1], source + 2, ip->C, &coroutine);
                    budget = s->Budget;
                    if (status != Status.Ok)
                    {
                        goto fail;
                    }

                    value = (ulong)coroutine;
                    goto own;
                }
                case OpCode.CoResume:
                    if ((budget -= CallCost) < 0)
                    {
                        goto budgetExhausted;
                    }

                    s->Ip = ip;
                    s->Base = r;
                    s->CallTop = record;
                    status = Coroutines.Resume(s);
                    if (status != Status.Ok)
                    {
                        goto fail;
                    }

                    goto reload;
                case OpCode.Yield:
                    s->Ip = ip;
                    s->Base = r;
                    s->CallTop = record;
                    s->Budget = budget;
                    status = Coroutines.Yield(s);
                    budget = s->Budget;
                    if (status != Status.Ok)
                    {
                        goto fail;
                    }

                    goto reload;

                // Modules and generics
                case OpCode.ExtGlobPtr: r[ip->A] = (ulong)module->ImportedGlobals[ip->Bx]; ip++; continue;
                case OpCode.LoadType: r[ip->A] = (ulong)module->Types[ip->Bx]; ip++; continue;
                case OpCode.LdTypeArg:
                    r[ip->A] = (ulong)s->Types[((ObjectHeader*)r[ip->B])->Type]->TypeArguments[ip->C];
                    ip++;
                    continue;
                case OpCode.NewDyn:
                    type = (TypeDescriptor*)r[ip->B];
                    if (type->Kind != TypeKind.Class || type->IsAbstract)
                    {
                        status = Status.InvalidCast;
                        goto fail;
                    }

                    value = (ulong)Heap.New(s, type);
                    if (value == 0)
                    {
                        goto outOfMemory;
                    }

                    goto own;
                case OpCode.NewArrayDyn:
                    type = s->Host.Instance.ArrayTypeOf((TypeDescriptor*)r[ip->C]);
                    goto newArray;
                case OpCode.IsTypeDyn:
                    r[ip->A] = TypeSystem.IsInstance(s, r[ip->B], (TypeDescriptor*)r[ip->C]) ? 1u : 0u;
                    ip++;
                    continue;
                case OpCode.CheckTypeDyn:
                    type = (TypeDescriptor*)r[ip->B];
                    goto checkType;

                // Views
                case OpCode.ArrayView:
                {
                    var array = (ObjectHeader*)r[ip->B];
                    r[ip->A + 1] = (uint)array->Length;
                    r[ip->A] = (ulong)(array + 1);
                    ip++;
                    continue;
                }
                case OpCode.ViewSlice:
                {
                    uint start = (uint)r[ip->C], end = (uint)r[ip->C + 1];
                    if (start > end || end > (uint)r[ip->B + 1])
                    {
                        goto indexOutOfRange;
                    }

                    r[ip->A] = r[ip->B] + ((ulong)start * (uint)ip[1].Bits);
                    r[ip->A + 1] = end - start;
                    ip += 2;
                    continue;
                }

                // Checked arithmetic and conversions: the register is written only when the value fits
                case OpCode.AddChkS32:
                {
                    long result = (long)(int)r[ip->B] + (int)r[ip->C];
                    if (result != (int)result)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)result;
                    ip++;
                    continue;
                }

                case OpCode.AddChkU32:
                {
                    ulong result = (ulong)(uint)r[ip->B] + (uint)r[ip->C];
                    if (result > uint.MaxValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.SubChkS32:
                {
                    long result = (long)(int)r[ip->B] - (int)r[ip->C];
                    if (result != (int)result)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)result;
                    ip++;
                    continue;
                }

                case OpCode.SubChkU32:
                {
                    ulong result = (ulong)(uint)r[ip->B] - (uint)r[ip->C];
                    if (result > uint.MaxValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.MulChkS32:
                {
                    long result = (long)(int)r[ip->B] * (int)r[ip->C];
                    if (result != (int)result)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)result;
                    ip++;
                    continue;
                }

                case OpCode.MulChkU32:
                {
                    ulong result = (ulong)(uint)r[ip->B] * (uint)r[ip->C];
                    if (result > uint.MaxValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.AddChkS64:
                {
                    long left = (long)r[ip->B], right = (long)r[ip->C];
                    long result = left + right;
                    if (((left ^ result) & (right ^ result)) < 0)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (ulong)result;
                    ip++;
                    continue;
                }

                case OpCode.AddChkU64:
                {
                    ulong left = r[ip->B], right = r[ip->C];
                    ulong result = left + right;
                    if (result < left)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.SubChkS64:
                {
                    long left = (long)r[ip->B], right = (long)r[ip->C];
                    long result = left - right;
                    if (((left ^ right) & (left ^ result)) < 0)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (ulong)result;
                    ip++;
                    continue;
                }

                case OpCode.SubChkU64:
                {
                    ulong left = r[ip->B], right = r[ip->C];
                    if (left < right)
                    {
                        goto overflow;
                    }

                    r[ip->A] = left - right;
                    ip++;
                    continue;
                }

                case OpCode.MulChkS64:
                {
                    long high = Math.BigMul((long)r[ip->B], (long)r[ip->C], out long result);
                    if (high != result >> 63)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (ulong)result;
                    ip++;
                    continue;
                }

                case OpCode.MulChkU64:
                {
                    ulong high = Math.BigMul(r[ip->B], r[ip->C], out ulong result);
                    if (high != 0)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.AddKChkS32:
                {
                    long result = (long)(int)r[ip->B] + (short)ip->C;
                    if (result != (int)result)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)result;
                    ip++;
                    continue;
                }

                case OpCode.AddKChkU32:
                {
                    long result = (long)(uint)r[ip->B] + (short)ip->C;
                    if ((ulong)result > uint.MaxValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (ulong)result;
                    ip++;
                    continue;
                }

                case OpCode.AddKChkS64:
                {
                    long left = (long)r[ip->B], right = (short)ip->C;
                    long result = left + right;
                    if (((left ^ result) & (right ^ result)) < 0)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (ulong)result;
                    ip++;
                    continue;
                }

                case OpCode.AddKChkU64:
                {
                    ulong left = r[ip->B];
                    int right = (short)ip->C;
                    ulong result = left + (ulong)right;
                    if (right < 0 ? result >= left : result < left)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.Chk8S:
                {
                    int result = (int)r[ip->B];
                    if (result != (sbyte)result)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)result;
                    ip++;
                    continue;
                }

                case OpCode.Chk8U:
                {
                    uint result = (uint)r[ip->B];
                    if (result > byte.MaxValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.Chk16S:
                {
                    int result = (int)r[ip->B];
                    if (result != (short)result)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)result;
                    ip++;
                    continue;
                }

                case OpCode.Chk16U:
                {
                    uint result = (uint)r[ip->B];
                    if (result > ushort.MaxValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.ChkSign32:
                {
                    uint result = (uint)r[ip->B];
                    if ((int)result < 0)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.ChkSign64:
                {
                    ulong result = r[ip->B];
                    if ((long)result < 0)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.Chk64ToS32:
                {
                    long result = (long)r[ip->B];
                    if (result != (int)result)
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)result;
                    ip++;
                    continue;
                }

                case OpCode.Chk64ToU32:
                {
                    ulong result = r[ip->B];
                    if (result > uint.MaxValue)
                    {
                        goto overflow;
                    }

                    r[ip->A] = result;
                    ip++;
                    continue;
                }

                case OpCode.ConvChkF64ToS32:
                {
                    double result = *(double*)&r[ip->B];
                    if (!(result > -2147483649.0 && result < 2147483648.0))
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)(int)result;
                    ip++;
                    continue;
                }

                case OpCode.ConvChkF64ToU32:
                {
                    double result = *(double*)&r[ip->B];
                    if (!(result > -1.0 && result < 4294967296.0))
                    {
                        goto overflow;
                    }

                    r[ip->A] = (uint)result;
                    ip++;
                    continue;
                }

                case OpCode.ConvChkF64ToS64:
                {
                    double result = *(double*)&r[ip->B];
                    if (!(result >= -9223372036854775808.0 && result < 9223372036854775808.0))
                    {
                        goto overflow;
                    }

                    r[ip->A] = (ulong)(long)result;
                    ip++;
                    continue;
                }

                case OpCode.ConvChkF64ToU64:
                {
                    double result = *(double*)&r[ip->B];
                    if (!(result > -1.0 && result < 18446744073709551616.0))
                    {
                        goto overflow;
                    }

                    r[ip->A] = (ulong)result;
                    ip++;
                    continue;
                }

                default:
                    Unreachable();
                    break;
            }

        jumpWide:
            offset = ip->Bx;
            goto jump;

        jumpShort:
            offset = (short)ip->C;

        jump:
            if (offset <= 0 && (budget -= 1 - offset) < 0)
            {
                goto budgetExhausted;
            }

            ip += offset;
            continue;

        call:
            slot = r + ip->A;
            if (slot + function->Reach > s->StackEnd || record + 1 >= s->CallEnd)
            {
                goto callSlow;
            }

        callFits:
            if ((budget -= CallCost) < 0)
            {
                goto budgetExhausted;
            }

            record++;
            record->ReturnIp = (nuint)(ip + 1);
            record->Function = function;
            record->CallerBase = r;
            record->Environment = environment;
            r = slot;
            ip = function->Code;
            module = function->Module;
            if (function->Cleanup != 0)
            {
                budget -= function->Cleanup >> FrameCostShift;
                Frames.Prepare(r, function);
            }

            continue;

        leave:
            if (record->Function->Cleanup != 0)
            {
                Frames.Release(s, r, record->Function);
            }

            if ((record->ReturnIp & ReturnTag.Mask) != 0)
            {
                goto leaveSlow;
            }

            ip = (Instruction*)record->ReturnIp;
            r = record->CallerBase;
            record--;
            module = record->Function->Module;
            continue;

        callHost:
            if ((budget -= CallCost) < 0)
            {
                goto budgetExhausted;
            }

            s->Ip = ip;
            s->Base = r;
            s->CallTop = record;
            s->Budget = budget;
            status = CallHost(s, function, r + ip->A, environment);

            // The host may have called back, which spends budget and can move a coroutine's call stack.
            record = s->CallTop;
            budget = s->Budget;
            if (status != Status.Ok)
            {
                goto fail;
            }

            ip++;
            continue;

        retainAndOwn:
            Heap.Retain(value);

        own:
            environment = r[ip->A];
            r[ip->A] = value;
            Heap.Release(s, environment);
            ip++;
            continue;

        retainAndOwnWeak:
            Heap.WeakRetain(value);

        ownWeak:
            environment = r[ip->A];
            r[ip->A] = value;
            Heap.WeakRelease(s, environment);
            ip++;
            continue;

        storeReference:
            value = r[ip->A];
            Heap.Retain(value);
            environment = *slot;
            *slot = value;
            Heap.Release(s, environment);
            ip++;
            continue;

        storeWeak:
            value = r[ip->A];
            Heap.WeakRetain(value);
            environment = *slot;
            *slot = value;
            Heap.WeakRelease(s, environment);
            ip++;
            continue;

        newArray:
            offset = (int)r[ip->B];
            if (offset < 0)
            {
                goto indexOutOfRange;
            }

            // Zeroing takes time in proportion to the size, so it is charged like other long operations.
            budget -= ((long)offset * type->Size) >> 4;
            if (budget < 0)
            {
                goto budgetExhausted;
            }

            value = (ulong)Heap.NewArray(s, type, offset);
            if (value == 0)
            {
                goto outOfMemory;
            }

            goto own;

        checkType:
            if (r[ip->A] != 0 && !TypeSystem.IsInstance(s, r[ip->A], type))
            {
                status = Status.InvalidCast;
                goto fail;
            }

            ip++;
            continue;

        callSlow:
            if (function->Reach != function->FrameSize)
            {
                if (CompiledCode.HasStack(s))
                {
                    goto callCompiled;
                }

                if (slot + function->FrameSize <= s->StackEnd && record + 1 < s->CallEnd)
                {
                    goto callFits;
                }
            }

            if ((budget -= CallCost) < 0)
            {
                goto budgetExhausted;
            }

            s->Ip = ip;
            s->CallTop = record;
            status = Frames.PushSlow(s, function, slot, slot, (nuint)(ip + 1), r, environment);
            record = s->CallTop;
            if (status != Status.Ok)
            {
                goto fail;
            }

            r = s->Base;
            ip = function->Code;
            module = function->Module;
            if (function->Cleanup != 0)
            {
                budget -= function->Cleanup >> FrameCostShift;
                Frames.Prepare(r, function);
            }

            continue;

        callCompiled:
            s->Ip = ip;
            s->Base = r;
            s->CallTop = record;
            s->Budget = budget;
            status = CompiledCode.CallSlow(s, function, slot, environment);

            // As after a host call. The results are already in the window.
            record = s->CallTop;
            budget = s->Budget;
            if (status == Status.Ok)
            {
                ip++;
                continue;
            }

            s->Ip = ip;
            s->Base = r;
            status = Unwinder.Propagate(s, status);
            goto unwound;

        leaveSlow:
            s->Base = r;
            s->CallTop = record;
            s->Budget = budget;
            if (ReturnSlow(s, out Status problem))
            {
                return Status.Ok;
            }

            if (problem != Status.Ok)
            {
                status = problem;
                ip = s->Ip;
                r = s->Base;
                record = s->CallTop;
                goto fail;
            }

            goto reload;

        divideByZero:
            status = Status.DivideByZero;
            goto fail;

        overflow:
            status = Status.Overflow;
            goto fail;

        indexOutOfRange:
            status = Status.IndexOutOfRange;
            goto fail;

        outOfMemory:
            status = Status.OutOfMemory;
            goto fail;

        budgetExhausted:
            status = Status.BudgetExhausted;

        fail:
            s->Ip = ip;
            s->Base = r;
            s->CallTop = record;
            s->Budget = budget;
            status = Unwinder.Unwind(s, status);

        unwound:
            if (status != Status.Ok)
            {
                return status;
            }

            budget = s->Budget;

        reload:
            ip = s->Ip;
            r = s->Base;
            record = s->CallTop;
            module = record->Function->Module;
        }
    }

    /// <summary>Calls a game function. Apart, so that the try block does not affect the interpreter's loop.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Status CallHost(ExecState* s, RuntimeFunction* function, ulong* window, ulong environment)
    {
        try
        {
            s->Host.CurrentEnvironment = environment;
            return function->Host(&s->Host, window);
        }
        catch (Exception e)
        {
            return s->Host.Instance.SetHostError(e.GetType().FullName ?? "", e.Message);
        }
    }

    /// <summary>
    /// Returns from a frame whose caller is not simply the previous one: the host, a resume, or a frame in
    /// another chunk of the stack. What the frame owned is already released.
    /// </summary>
    /// <returns>Whether the interpreter must return to the host.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ReturnSlow(ExecState* s, out Status status)
    {
        status = Status.Ok;
        CallRecord* record = s->CallTop--;
        RuntimeFunction* function = record->Function;
        ulong* results = s->Base;
        if ((record->ReturnIp & ReturnTag.Chunk) != 0)
        {
            // The chunk is kept, or at least its contents, until after the results are copied.
            Frames.PopChunk(s);
        }

        if ((record->ReturnIp & ReturnTag.Host) != 0)
        {
            return true;
        }

        if ((record->ReturnIp & ReturnTag.Coroutine) != 0)
        {
            status = Coroutines.Finish(s, results, function->ResultCount);
            return false;
        }

        s->Ip = (Instruction*)(record->ReturnIp & ~ReturnTag.Mask);
        s->Base = record->CallerBase;
        ulong* window = s->Base + s->Ip[-1].A;
        for (int i = 0; i < function->ResultCount; i++)
        {
            window[i] = results[i];
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Unreachable() => throw new InvalidOperationException("Invalid instruction.");
}

/// <summary>Float to integer, truncating: out of range saturates and NaN gives 0.</summary>
/// <remarks>
/// Plain casts do this in .NET, but not in IL2CPP, which compiles them to C++ ones with undefined behavior.
/// </remarks>
internal static class Conversions
{
    public static int ToS32(double x) => x >= 2147483648.0 ? int.MaxValue : x > -2147483649.0 ? (int)x : double.IsNaN(x) ? 0 : int.MinValue;

    public static uint ToU32(double x) => x >= 4294967296.0 ? uint.MaxValue : x > 0.0 ? (uint)x : 0;

    public static long ToS64(double x) => x >= 9223372036854775808.0 ? long.MaxValue : x >= -9223372036854775808.0 ? (long)x : double.IsNaN(x) ? 0 : long.MinValue;

    public static ulong ToU64(double x) => x >= 18446744073709551616.0 ? ulong.MaxValue : x > 0.0 ? (ulong)x : 0;
}
