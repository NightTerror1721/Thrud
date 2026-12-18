using System.Collections;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>
/// Gives each virtual register a slot of the locals area: liveness over the basic blocks of the IR, one
/// interval per register from its first to its last live point, then a linear scan that reuses the slots of
/// registers whose values are dead.
/// </summary>
internal static class RegisterAllocator
{
    private sealed class Block(int start)
    {
        public int Start = start;
        public int End;
        public readonly List<int> Successors = [];
        public BitArray Use = null!;
        public BitArray Def = null!;
        public BitArray LiveIn = null!;
        public BitArray LiveOut = null!;
    }

    /// <returns>The slot of each virtual register, and how many slots there are.</returns>
    public static (int[] Slots, int Count) Allocate(List<Ir> code, int virtuals)
    {
        if (virtuals == 0)
        {
            return ([], 0);
        }

        List<Block> blocks = BuildBlocks(code);
        foreach (Block block in blocks)
        {
            block.Use = new BitArray(virtuals);
            block.Def = new BitArray(virtuals);
            for (int i = block.Start; i < block.End; i++)
            {
                ForEachRegister(code[i], (register, isRead, isWrite) =>
                {
                    int v = register - Registers.VirtualBase;
                    if (isRead && !block.Def[v])
                    {
                        block.Use[v] = true;
                    }

                    if (isWrite)
                    {
                        block.Def[v] = true;
                    }
                });
            }

            block.LiveIn = new BitArray(virtuals);
            block.LiveOut = new BitArray(virtuals);
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int b = blocks.Count - 1; b >= 0; b--)
            {
                Block block = blocks[b];
                var output = new BitArray(virtuals);
                foreach (int successor in block.Successors)
                {
                    output.Or(blocks[successor].LiveIn);
                }

                var input = new BitArray(output);
                input.And(new BitArray(block.Def).Not());
                input.Or(block.Use);
                if (!Same(input, block.LiveIn) || !Same(output, block.LiveOut))
                {
                    block.LiveIn = input;
                    block.LiveOut = output;
                    changed = true;
                }
            }
        }

        var start = new int[virtuals];
        var end = new int[virtuals];
        Array.Fill(start, int.MaxValue);
        Array.Fill(end, -1);
        for (int i = 0; i < code.Count; i++)
        {
            int position = i;
            ForEachRegister(code[i], (register, _, _) =>
            {
                int v = register - Registers.VirtualBase;
                start[v] = Math.Min(start[v], position);
                end[v] = Math.Max(end[v], position);
            });
        }

        foreach (Block block in blocks)
        {
            for (int v = 0; v < virtuals; v++)
            {
                if (block.LiveIn[v])
                {
                    start[v] = Math.Min(start[v], block.Start);
                    end[v] = Math.Max(end[v], block.Start);
                }

                if (block.LiveOut[v])
                {
                    start[v] = Math.Min(start[v], block.Start);
                    end[v] = Math.Max(end[v], block.End);
                }
            }
        }

        // Linear scan. An interval ending where another starts does not share its slot, so an instruction never
        // writes a register that another of its operands still needs.
        int[] order = [.. Enumerable.Range(0, virtuals).Where(v => end[v] >= 0).OrderBy(v => start[v])];
        var slots = new int[virtuals];
        var free = new SortedSet<int>();
        var active = new List<int>();
        int count = 0;
        foreach (int v in order)
        {
            for (int i = active.Count - 1; i >= 0; i--)
            {
                if (end[active[i]] < start[v])
                {
                    free.Add(slots[active[i]]);
                    active.RemoveAt(i);
                }
            }

            if (free.Count > 0)
            {
                slots[v] = free.Min;
                free.Remove(slots[v]);
            }
            else
            {
                slots[v] = count++;
            }

            active.Add(v);
        }

        return (slots, count);
    }

    private static bool Same(BitArray a, BitArray b)
    {
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Calls <paramref name="action"/> for each virtual register of the instruction: reads before writes.</summary>
    public static void ForEachRegister(Ir ir, Action<int, bool, bool> action)
    {
        if (ir.Kind is not (IrKind.Instruction or IrKind.Jump))
        {
            return;
        }

        (Operand a, Operand b, Operand c) = Registers.Operands(ir.Op);
        Visit(ir.B, b, action);
        Visit(ir.C, c, action);
        Visit(ir.A, a, action);
    }

    private static void Visit(int register, Operand operand, Action<int, bool, bool> action)
    {
        if (Registers.IsRegister(operand) && Registers.IsVirtual(register))
        {
            action(register, Registers.IsRead(operand), Registers.IsWrite(operand));
        }
    }

    private static List<Block> BuildBlocks(List<Ir> code)
    {
        var blocks = new List<Block>();
        var byLabel = new Dictionary<int, int>();
        Block? current = null;
        for (int i = 0; i < code.Count; i++)
        {
            Ir ir = code[i];
            if (ir.Kind == IrKind.Label || current is null)
            {
                if (current is not null)
                {
                    current.End = i;
                }

                current = new Block(i);
                blocks.Add(current);
            }

            if (ir.Kind == IrKind.Label)
            {
                byLabel[ir.Label] = blocks.Count - 1;
            }

            if (ir.Kind == IrKind.Jump || (ir.Kind == IrKind.Instruction && Registers.EndsBlock(ir.Op)))
            {
                current.End = i + 1;
                current = null;
            }
        }

        if (current is not null)
        {
            current.End = code.Count;
        }

        for (int b = 0; b < blocks.Count; b++)
        {
            Block block = blocks[b];
            Ir? last = block.End > block.Start ? code[block.End - 1] : null;
            if (last is { Kind: IrKind.Jump } jump)
            {
                block.Successors.Add(byLabel[jump.Label]);
            }

            bool continues = last is not { } l || l.Kind is IrKind.Label or IrKind.Line
                || (l.Kind == IrKind.Jump && l.Op != OpCode.Jmp)
                || (l.Kind == IrKind.Instruction && !Registers.EndsBlock(l.Op));
            if (continues && b + 1 < blocks.Count)
            {
                block.Successors.Add(b + 1);
            }
        }

        return blocks;
    }
}
