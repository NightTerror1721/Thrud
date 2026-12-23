using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>
/// Gives each virtual register a slot of the locals area: liveness over the basic blocks of the IR, one
/// interval per register from its first to its last live point, then a linear scan that reuses the slots of
/// registers whose values are dead.
/// </summary>
/// <remarks>
/// Compilation time is load time for what is compiled when it is loaded, so this allocates almost nothing: the sets of every block live in
/// one rented array of words, the operands of each opcode come from a table, and the scan sorts in place.
/// Only the result array is new.
/// </remarks>
internal static class RegisterAllocator
{
    [Flags]
    private enum Access : byte
    {
        None = 0,
        Read = 1,
        Write = 2,

        /// <summary>The next register too: the operand is a pair.</summary>
        Pair = 4,
    }

    /// <summary>For each opcode, how it uses A, B and C when they hold registers.</summary>
    private static readonly Access[] s_access = BuildAccessTable();

    private static Access[] BuildAccessTable()
    {
        int max = 0;
        foreach (OpCode op in Enum.GetValues<OpCode>())
        {
            max = Math.Max(max, (int)op);
        }

        var table = new Access[(max + 1) * 3];
        foreach (OpCode op in Enum.GetValues<OpCode>())
        {
            (Operand a, Operand b, Operand c) = Registers.Operands(op);
            table[(int)op * 3] = AccessOf(a);
            table[((int)op * 3) + 1] = AccessOf(b);
            table[((int)op * 3) + 2] = AccessOf(c);
        }

        // A release only ends the value that its register held: the register has no value to read before it.
        table[(int)OpCode.RefRelease * 3] = Access.Write;
        table[(int)OpCode.WeakRelease * 3] = Access.Write;
        return table;
    }

    private static Access AccessOf(Operand operand) =>
        !Registers.IsRegister(operand) ? Access.None
        : (Registers.IsRead(operand) ? Access.Read : Access.None) | (Registers.IsWrite(operand) ? Access.Write : Access.None)
            | (Registers.IsPair(operand) ? Access.Pair : Access.None);

    /// <returns>
    /// The slot of each virtual register, and how many slots there are: in the locals area, in the strong area
    /// for the owned registers, and in the weak area for the owned weak ones, each with slots of its own.
    /// </returns>
    /// <param name="tables">The labels of each switch, the default first.</param>
    /// <param name="owned">The virtual registers, counted from 0, that hold a counted reference.</param>
    /// <param name="weak">The virtual registers, counted from 0, that hold a counted weak reference.</param>
    /// <param name="pairs">
    /// The virtual registers, counted from 0, that start a pair: they and the next one get adjacent slots, for
    /// the instructions that read or write a view or a range as two registers.
    /// </param>
    /// <param name="regions">
    /// The regions of code that handlers protect: a block in one can go to each of its handlers, so what a handler
    /// reads lives through the whole region.
    /// </param>
    public static (int[] Slots, int Count, int Strong, int Weak) Allocate(List<Ir> code, int virtuals, int labels, List<int[]> tables, HashSet<int> owned, HashSet<int> weak, HashSet<int> pairs, List<RegionCode> regions)
    {
        if (virtuals == 0)
        {
            return ([], 0, 0, 0);
        }

        int words = (virtuals + 63) >> 6;
        ReadOnlySpan<Ir> ir = CollectionsMarshal.AsSpan(code);

        // Blocks: start at a label or after a jump or a return.
        int blockCount = 0;
        for (int i = 0; i < ir.Length; i++)
        {
            if (i == 0 || ir[i].Kind == IrKind.Label || EndsBlock(ir[i - 1]))
            {
                blockCount++;
            }
        }

        labels = Math.Max(labels, 1);
        int[] ints = ArrayPool<int>.Shared.Rent((blockCount * 4) + labels + (virtuals * 7));
        ulong[] bits = ArrayPool<ulong>.Shared.Rent(blockCount * words * 4);
        try
        {
            Span<int> rest = ints;
            Span<int> starts = Take(ref rest, blockCount);
            Span<int> ends = Take(ref rest, blockCount);
            Span<int> jumps = Take(ref rest, blockCount);
            Span<int> falls = Take(ref rest, blockCount);
            Span<int> labelBlock = Take(ref rest, labels);
            Span<int> start = Take(ref rest, virtuals);
            Span<int> end = Take(ref rest, virtuals);
            Span<int> order = Take(ref rest, virtuals);
            Span<int> keys = Take(ref rest, virtuals);
            Span<int> slotEnd = Take(ref rest, virtuals);
            Span<int> ownedEnd = Take(ref rest, virtuals);
            Span<int> weakEnd = Take(ref rest, virtuals);

            int b = -1;
            for (int i = 0; i < ir.Length; i++)
            {
                if (i == 0 || ir[i].Kind == IrKind.Label || EndsBlock(ir[i - 1]))
                {
                    if (b >= 0)
                    {
                        ends[b] = i;
                    }

                    starts[++b] = i;
                }

                if (ir[i].Kind == IrKind.Label)
                {
                    labelBlock[ir[i].Label] = b;
                }
            }

            ends[b] = ir.Length;

            // The handlers a block can reach: those of the regions open in it. Most functions have none.
            List<int>?[]? raises = regions.Count > 0 ? RaisesOf(ir, starts, ends, blockCount, regions, labelBlock) : null;
            for (b = 0; b < blockCount; b++)
            {
                jumps[b] = -1;
                falls[b] = b + 1 < blockCount ? b + 1 : -1;
                Ir last = ir[ends[b] - 1];
                if (last.Kind == IrKind.Jump)
                {
                    jumps[b] = labelBlock[last.Label];
                }

                if (last.Kind == IrKind.Switch)
                {
                    // Several targets: -2 - the table, whose labels are read while solving.
                    jumps[b] = -2 - (int)last.Wide;
                    falls[b] = -1;
                }

                if ((last.Kind == IrKind.Jump && last.Op == OpCode.Jmp) || (last.Kind == IrKind.Instruction && Registers.EndsBlock(last.Op)))
                {
                    falls[b] = -1;
                }
            }

            // Use and def of each block, then liveness to the fixed point, blocks in reverse order.
            Span<ulong> all = bits.AsSpan(0, blockCount * words * 4);
            all.Clear();
            for (b = 0; b < blockCount; b++)
            {
                Span<ulong> use = Set(all, words, b, 0);
                Span<ulong> def = Set(all, words, b, 1);
                for (int i = starts[b]; i < ends[b]; i++)
                {
                    Ir instruction = ir[i];
                    if (instruction.Kind is IrKind.Instruction or IrKind.Jump or IrKind.Switch)
                    {
                        int index = (int)instruction.Op * 3;
                        UseDef(instruction.B, s_access[index + 1], use, def);
                        UseDef(instruction.C, s_access[index + 2], use, def);
                        UseDef(instruction.A, s_access[index], use, def);
                        if (((s_access[index] | s_access[index + 1] | s_access[index + 2]) & Access.Pair) != 0)
                        {
                            UseDefPairs(instruction, index, use, def);
                        }
                    }
                    else if (instruction.Kind == IrKind.Keep)
                    {
                        UseDef(instruction.A, Access.Read, use, def);
                    }
                    else if (instruction.Kind == IrKind.Catch)
                    {
                        UseDef(instruction.A, Access.Write, use, def);
                    }
                }
            }

            bool changed = true;
            while (changed)
            {
                changed = false;
                for (b = blockCount - 1; b >= 0; b--)
                {
                    Span<ulong> use = Set(all, words, b, 0);
                    Span<ulong> def = Set(all, words, b, 1);
                    Span<ulong> input = Set(all, words, b, 2);
                    Span<ulong> output = Set(all, words, b, 3);
                    for (int w = 0; w < words; w++)
                    {
                        ulong o = (jumps[b] >= 0 ? Set(all, words, jumps[b], 2)[w] : 0) | (falls[b] >= 0 ? Set(all, words, falls[b], 2)[w] : 0);
                        if (jumps[b] <= -2)
                        {
                            foreach (int label in tables[-2 - jumps[b]])
                            {
                                o |= Set(all, words, labelBlock[label], 2)[w];
                            }
                        }

                        if (raises?[b] is { } handlers)
                        {
                            foreach (int handler in handlers)
                            {
                                o |= Set(all, words, handler, 2)[w];
                            }
                        }

                        ulong n = use[w] | (o & ~def[w]);
                        if (o != output[w] || n != input[w])
                        {
                            output[w] = o;
                            input[w] = n;
                            changed = true;
                        }
                    }
                }
            }

            // Intervals: every position where the register appears, widened to the blocks where it is live.
            start.Fill(int.MaxValue);
            end.Fill(-1);
            bool releases = false;
            for (int i = 0; i < ir.Length; i++)
            {
                Ir instruction = ir[i];
                if (instruction.Kind is IrKind.Instruction or IrKind.Jump or IrKind.Switch)
                {
                    int index = (int)instruction.Op * 3;
                    Touch(instruction.A, s_access[index], i, start, end);
                    Touch(instruction.B, s_access[index + 1], i, start, end);
                    Touch(instruction.C, s_access[index + 2], i, start, end);
                    if (((s_access[index] | s_access[index + 1] | s_access[index + 2]) & Access.Pair) != 0)
                    {
                        Touch(instruction.A + 1, s_access[index], i, start, end, pairOnly: true);
                        Touch(instruction.B + 1, s_access[index + 1], i, start, end, pairOnly: true);
                        Touch(instruction.C + 1, s_access[index + 2], i, start, end, pairOnly: true);
                    }
                }
                else if (instruction.Kind == IrKind.Keep)
                {
                    Touch(instruction.A, Access.Read, i, start, end);
                }
                else if (instruction.Kind == IrKind.Catch)
                {
                    Touch(instruction.A, Access.Write, i, start, end);
                }
                else if (instruction.Kind == IrKind.ReleaseDead)
                {
                    releases = true;
                }
            }

            for (b = 0; b < blockCount; b++)
            {
                Widen(Set(all, words, b, 2), starts[b], starts[b], start, end);
                Widen(Set(all, words, b, 3), starts[b], ends[b], start, end);
            }

            // Linear scan in order of start. An interval ending where another starts does not share its slot, so
            // an instruction never writes a register that another of its operands still needs.
            int live = 0;
            bool anyPair = pairs.Count > 0;
            if (anyPair)
            {
                // A pair lives as one interval, from the first point of either register to the last.
                foreach (int v in pairs)
                {
                    int from = Math.Min(start[v], start[v + 1]), to = Math.Max(end[v], end[v + 1]);
                    start[v] = from;
                    end[v] = to;
                    end[v + 1] = -1;
                }
            }

            for (int v = 0; v < virtuals; v++)
            {
                if (end[v] >= 0)
                {
                    keys[live] = start[v];
                    order[live++] = v;
                }
            }

            Span<int> sorted = order[..live];
            keys[..live].Sort(sorted);
            var slots = new int[virtuals];
            int count = 0, strong = 0, weakCount = 0;
            bool anyOwned = owned.Count > 0, anyWeak = weak.Count > 0;
            foreach (int v in sorted)
            {
                // The first slot of its area whose value ended before this one starts, or a new one. Writing an
                // owned slot releases what it held, so its last value needs nothing more.
                if (anyPair && pairs.Contains(v))
                {
                    // Two adjacent slots of the locals area whose values both ended before this one starts.
                    int at = count;
                    for (int s = 0; s < count; s++)
                    {
                        if (slotEnd[s] < start[v] && (s + 1 == count || slotEnd[s + 1] < start[v]))
                        {
                            at = s;
                            break;
                        }
                    }

                    count = Math.Max(count, at + 2);
                    slots[v] = at;
                    slots[v + 1] = at + 1;
                    slotEnd[at] = end[v];
                    slotEnd[at + 1] = end[v];
                    continue;
                }

                bool isOwned = anyOwned && owned.Contains(v);
                bool isWeak = !isOwned && anyWeak && weak.Contains(v);
                Span<int> pool = isOwned ? ownedEnd : isWeak ? weakEnd : slotEnd;
                ref int used = ref isOwned ? ref strong : ref isWeak ? ref weakCount : ref count;
                int chosen = used;
                for (int s = 0; s < used; s++)
                {
                    if (pool[s] < start[v])
                    {
                        chosen = s;
                        break;
                    }
                }

                if (chosen == used)
                {
                    used++;
                }

                slots[v] = chosen;
                pool[chosen] = end[v];
            }

            if (releases)
            {
                ReleaseDead(code, slots, strong, owned, start, end);
            }

            return (slots, count, strong, weakCount);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(ints);
            ArrayPool<ulong>.Shared.Return(bits);
        }
    }

    /// <summary>Writes the releases that each <see cref="IrKind.ReleaseDead"/> stands for.</summary>
    private static void ReleaseDead(List<Ir> code, int[] slots, int strong, HashSet<int> owned, Span<int> start, Span<int> end)
    {
        // For each slot, a register that had it before, or -1 when one has it there.
        var last = new int[strong];
        for (int i = code.Count - 1; i >= 0; i--)
        {
            if (code[i].Kind != IrKind.ReleaseDead)
            {
                continue;
            }

            last.AsSpan().Fill(int.MaxValue);
            foreach (int v in owned)
            {
                if (end[v] >= i && start[v] <= i)
                {
                    last[slots[v]] = -1;
                }
                else if (end[v] >= 0 && start[v] < i && last[slots[v]] >= 0)
                {
                    last[slots[v]] = v;
                }
            }

            code.RemoveAt(i);
            for (int slot = strong - 1; slot >= 0; slot--)
            {
                if (last[slot] is >= 0 and < int.MaxValue)
                {
                    code.Insert(i, new Ir { Kind = IrKind.Instruction, Op = OpCode.RefRelease, A = Registers.VirtualBase + last[slot] });
                }
            }
        }
    }

    /// <summary>
    /// For each block, the blocks of the handlers of the regions open anywhere in it; null for a block in none.
    /// Blocks in the same regions share one list.
    /// </summary>
    private static List<int>?[] RaisesOf(ReadOnlySpan<Ir> ir, Span<int> starts, Span<int> ends, int blockCount, List<RegionCode> regions, Span<int> labelBlock)
    {
        var raises = new List<int>?[blockCount];
        var open = new List<int>();
        List<int>? shared = null;
        for (int b = 0; b < blockCount; b++)
        {
            bool changed = false;
            for (int i = starts[b]; i < ends[b]; i++)
            {
                if (ir[i].Kind == IrKind.Region)
                {
                    changed = true;
                    if (ir[i].B == 1)
                    {
                        open.Add(ir[i].A);
                    }
                }
            }

            if (!changed)
            {
                raises[b] = open.Count > 0 ? shared ??= TargetsOf(open, regions, labelBlock) : null;
                continue;
            }

            // The regions open at its start or opened in it, then those still open after it.
            raises[b] = TargetsOf(open, regions, labelBlock);
            for (int i = starts[b]; i < ends[b]; i++)
            {
                if (ir[i].Kind == IrKind.Region && ir[i].B == 0)
                {
                    open.Remove(ir[i].A);
                }
            }

            shared = null;
        }

        return raises;
    }

    private static List<int> TargetsOf(List<int> open, List<RegionCode> regions, Span<int> labelBlock)
    {
        var targets = new List<int>();
        foreach (int region in open)
        {
            foreach ((int label, _, _) in regions[region].Handlers)
            {
                if (!targets.Contains(labelBlock[label]))
                {
                    targets.Add(labelBlock[label]);
                }
            }
        }

        return targets;
    }

    private static Span<int> Take(ref Span<int> rest, int length)
    {
        Span<int> part = rest[..length];
        rest = rest[length..];
        return part;
    }

    private static bool EndsBlock(Ir ir) =>
        ir.Kind is IrKind.Jump or IrKind.Switch || (ir.Kind == IrKind.Instruction && Registers.EndsBlock(ir.Op));

    /// <summary>Set <paramref name="which"/> of a block: 0 use, 1 def, 2 live in, 3 live out.</summary>
    private static Span<ulong> Set(Span<ulong> all, int words, int block, int which) =>
        all.Slice(((block * 4) + which) * words, words);

    private static void UseDef(int register, Access access, Span<ulong> use, Span<ulong> def)
    {
        if (access == Access.None || !Registers.IsVirtual(register))
        {
            return;
        }

        int v = register - Registers.VirtualBase;
        ulong bit = 1UL << v;
        if ((access & Access.Read) != 0 && (def[v >> 6] & bit) == 0)
        {
            use[v >> 6] |= bit;
        }

        if ((access & Access.Write) != 0)
        {
            def[v >> 6] |= bit;
        }
    }

    /// <summary>The second registers of the pairs of an instruction: the sources first, as for the first ones.</summary>
    private static void UseDefPairs(Ir instruction, int index, Span<ulong> use, Span<ulong> def)
    {
        if ((s_access[index + 1] & Access.Pair) != 0)
        {
            UseDef(instruction.B + 1, s_access[index + 1], use, def);
        }

        if ((s_access[index + 2] & Access.Pair) != 0)
        {
            UseDef(instruction.C + 1, s_access[index + 2], use, def);
        }

        if ((s_access[index] & Access.Pair) != 0)
        {
            UseDef(instruction.A + 1, s_access[index], use, def);
        }
    }

    private static void Touch(int register, Access access, int position, Span<int> start, Span<int> end, bool pairOnly = false)
    {
        if (pairOnly && (access & Access.Pair) == 0)
        {
            return;
        }

        if (access != Access.None && Registers.IsVirtual(register))
        {
            int v = register - Registers.VirtualBase;
            start[v] = Math.Min(start[v], position);
            end[v] = Math.Max(end[v], position);
        }
    }

    private static void Widen(ReadOnlySpan<ulong> set, int from, int to, Span<int> start, Span<int> end)
    {
        for (int w = 0; w < set.Length; w++)
        {
            ulong word = set[w];
            while (word != 0)
            {
                int v = (w << 6) + BitOperations.TrailingZeroCount(word);
                word &= word - 1;
                start[v] = Math.Min(start[v], from);
                end[v] = Math.Max(end[v], to);
            }
        }
    }
}
