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

    /// <summary>
    /// The blocks that an exception thrown here can reach, and those it can come from: a block inside a region
    /// reaches each of its handlers. A source that only opens the region gives the state where it starts.
    /// </summary>
    internal List<BasicBlock>? Raises;
    internal List<(BasicBlock Block, bool OpensRegion)>? Catches;

    public IReadOnlyList<(BasicBlock Block, bool OpensRegion)> ExceptionSources => Catches ?? (IReadOnlyList<(BasicBlock, bool)>)[];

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

        // The regions open where each block starts, and the blocks that open one, when the code has handlers.
        List<HandlerRegion>? open = null;
        List<(BasicBlock Block, HandlerRegion[] Regions)>? inRegions = null;
        List<(BasicBlock Block, HandlerRegion Region)>? opening = null;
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
                if (open is { Count: > 0 })
                {
                    (inRegions ??= []).Add((current, [.. open]));
                }
            }

            switch (statements[i])
            {
                case BoundLabelStatement label:
                    label.Label.Block = current.Index;
                    break;
                case BoundGoto or BoundConditionalGoto or BoundReturn or BoundSwitch or BoundUnreachable or BoundThrow:
                    current.End = i + 1;
                    current = null;
                    break;
                case BoundRegionStart start:
                    // A block of its own ends here, with the state the handlers see at least.
                    (open ??= []).Add(start.Region);
                    (opening ??= []).Add((current, start.Region));
                    current.End = i + 1;
                    current = null;
                    break;
                case BoundRegionEnd end:
                    open!.Remove(end.Region);
                    current.End = i + 1;
                    current = null;
                    break;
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
                case BoundReturn or BoundUnreachable or BoundThrow:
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

        if (inRegions is not null)
        {
            foreach ((BasicBlock block, HandlerRegion[] regions) in inRegions)
            {
                foreach (HandlerRegion region in regions)
                {
                    foreach (ExceptionHandler handler in region.Handlers)
                    {
                        Raise(block, blocks[handler.Target.Block], opensRegion: false);
                    }
                }
            }
        }

        if (opening is not null)
        {
            foreach ((BasicBlock block, HandlerRegion region) in opening)
            {
                foreach (ExceptionHandler handler in region.Handlers)
                {
                    Raise(block, blocks[handler.Target.Block], opensRegion: true);
                }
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
            if (block.Raises is { } raises)
            {
                foreach (BasicBlock handler in raises)
                {
                    Visit(handler, stack);
                }
            }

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

    private static void Raise(BasicBlock from, BasicBlock handler, bool opensRegion)
    {
        (from.Raises ??= []).Add(handler);
        (handler.Catches ??= []).Add((from, opensRegion));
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
