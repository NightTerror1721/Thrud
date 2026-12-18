using Thrud.Compiler.Binding;

namespace Thrud.Compiler.Flow;

/// <summary>A straight run of lowered statements: control enters only at the first and leaves only after the last.</summary>
public sealed class BasicBlock(int index, int start)
{
    public int Index { get; } = index;

    /// <summary>The first statement, as an index in the function's list.</summary>
    public int Start { get; } = start;

    /// <summary>One past the last statement.</summary>
    public int End { get; internal set; }

    // Most blocks have at most two successors, the target of their jump and the next block; a switch has more.
    internal BasicBlock? First;
    internal BasicBlock? Second;
    internal List<BasicBlock>? More;
    private List<BasicBlock>? _predecessors;

    public IReadOnlyList<BasicBlock> Successors => First is null ? [] : Second is null ? [First] : More is null ? [First, Second] : [First, Second, .. More];

    public IReadOnlyList<BasicBlock> Predecessors => _predecessors ?? (IReadOnlyList<BasicBlock>)[];

    internal void AddPredecessor(BasicBlock block) => (_predecessors ??= new List<BasicBlock>(2)).Add(block);

    /// <summary>Whether control can leave the end of the function from here, without a return.</summary>
    public bool FallsOffEnd { get; internal set; }

    public bool IsReachable { get; internal set; }
}

/// <summary>
/// The control-flow graph of a lowered function. A conditional jump whose condition is a constant has only the
/// edge it takes, so <c>while true</c> has no exit unless something breaks it.
/// </summary>
public sealed class ControlFlowGraph
{
    private ControlFlowGraph(IReadOnlyList<BoundStatement> statements, List<BasicBlock> blocks)
    {
        Statements = statements;
        Blocks = blocks;
    }

    public IReadOnlyList<BoundStatement> Statements { get; }

    /// <summary>In statement order; the first is the entry.</summary>
    public IReadOnlyList<BasicBlock> Blocks { get; }

    public static ControlFlowGraph Build(IReadOnlyList<BoundStatement> statements)
    {
        var blocks = new List<BasicBlock>();
        BasicBlock? current = null;
        for (int i = 0; i < statements.Count; i++)
        {
            if (statements[i] is BoundLabelStatement || current is null)
            {
                if (current is not null)
                {
                    current.End = i;
                }

                current = new BasicBlock(blocks.Count, i);
                blocks.Add(current);
            }

            if (statements[i] is BoundLabelStatement label)
            {
                label.Label.Block = current.Index;
            }

            if (statements[i] is BoundGoto or BoundConditionalGoto or BoundReturn or BoundSwitch or BoundUnreachable)
            {
                current.End = i + 1;
                current = null;
            }
        }

        if (current is not null)
        {
            current.End = statements.Count;
        }

        if (blocks.Count == 0)
        {
            var empty = new BasicBlock(0, 0) { End = 0 };
            blocks.Add(empty);
        }

        foreach (BasicBlock block in blocks)
        {
            BasicBlock? next = block.Index + 1 < blocks.Count ? blocks[block.Index + 1] : null;
            BoundStatement? last = block.End > block.Start ? statements[block.End - 1] : null;
            switch (last)
            {
                case BoundReturn or BoundUnreachable:
                    break;
                case BoundSwitch table:
                {
                    var targets = new HashSet<int>();
                    foreach (LabelSymbol target in table.Targets)
                    {
                        if (targets.Add(target.Block))
                        {
                            Link(block, blocks[target.Block]);
                        }
                    }

                    if (targets.Add(table.Otherwise.Block))
                    {
                        Link(block, blocks[table.Otherwise.Block]);
                    }

                    break;
                }

                case BoundGoto jump:
                    Link(block, blocks[jump.Label.Block]);
                    break;
                case BoundConditionalGoto conditional:
                    bool? known = conditional.Condition.Constant?.AsBool;
                    if (known is null || known == conditional.JumpIfTrue)
                    {
                        Link(block, blocks[conditional.Label.Block]);
                    }

                    if (known is null || known != conditional.JumpIfTrue)
                    {
                        FallThrough(block, next);
                    }

                    break;
                default:
                    FallThrough(block, next);
                    break;
            }
        }

        var stack = new Stack<BasicBlock>();
        blocks[0].IsReachable = true;
        stack.Push(blocks[0]);
        while (stack.Count > 0)
        {
            BasicBlock block = stack.Pop();
            Visit(block.First, stack);
            Visit(block.Second, stack);
            if (block.More is { } more)
            {
                foreach (BasicBlock successor in more)
                {
                    Visit(successor, stack);
                }
            }
        }

        return new ControlFlowGraph(statements, blocks);
    }

    private static void FallThrough(BasicBlock block, BasicBlock? next)
    {
        if (next is null)
        {
            block.FallsOffEnd = true;
        }
        else
        {
            Link(block, next);
        }
    }

    private static void Visit(BasicBlock? block, Stack<BasicBlock> stack)
    {
        if (block is { IsReachable: false })
        {
            block.IsReachable = true;
            stack.Push(block);
        }
    }

    private static void Link(BasicBlock from, BasicBlock to)
    {
        if (from.First is null)
        {
            from.First = to;
        }
        else if (from.Second is null)
        {
            from.Second = to;
        }
        else
        {
            (from.More ??= []).Add(to);
        }

        to.AddPredecessor(from);
    }
}
