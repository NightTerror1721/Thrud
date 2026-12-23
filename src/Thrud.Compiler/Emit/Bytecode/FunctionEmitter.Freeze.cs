using Thrud.Compiler.Binding;
using Thrud.Compiler.Flow;
using Thrud.Compiler.Symbols;

namespace Thrud.Compiler.Emit.Bytecode;

// Whether what freeze takes is given up by the function that calls it: a value just made, or a local that nothing
// reads after it. The runtime does the rest: it freezes in place only the objects whose counts it can explain, so
// what counts here is that no register holds a reference without a count, and that the function reads it no more.
internal sealed partial class FunctionEmitter
{
    private IReadOnlyList<BoundStatement> _statements = [];

    /// <summary>The statement whose code is being written.</summary>
    private int _statement;
    private ControlFlowGraph? _graph;

    private bool IsGivenUp(BoundExpression value)
    {
        switch (value)
        {
            case BoundConversion conversion:
                return IsGivenUp(conversion.Operand);
            case BoundNewArray:
                return true;
            case BoundCall call:
                // A call gives its result with a count of its own.
                return call.Function.FunctionKind != FunctionKind.Inline;
            case BoundSequence sequence:
                return sequence.Value is BoundVariableExpression { Variable: LocalSymbol made } ? IsDead(made, sequence) : IsGivenUp(sequence.Value);
            case BoundVariableExpression { Variable: LocalSymbol local }:
                return IsDead(local, null);
            default:
                return false;
        }
    }

    /// <summary>Whether nothing can read a local after the statement being written, which reads it once.</summary>
    /// <param name="inside">The sequence that ends in the local and is what the statement freezes: it may read it more times before.</param>
    private bool IsDead(LocalSymbol local, BoundSequence? inside)
    {
        if (local.IsAddressTaken || local.IsWeak || local.IsByReference || _borrowedLocals.Contains(local))
        {
            return false;
        }

        BoundStatement current = _statements[_statement];
        int allowed = inside is null ? 1 : Reads(inside, local);
        if (ReadsOf(current, local) != allowed)
        {
            return false;
        }

        // A reference or a view to a part of the object has no count.
        foreach (BoundStatement statement in _statements)
        {
            if (statement is BoundLocalDeclaration { Local: var other } && (other.IsByReference || other.Type.IsStackOnly))
            {
                return false;
            }
        }

        if (Replaces(current, local))
        {
            return !MayRaiseInto(local);
        }

        _graph ??= ControlFlowGraph.Build(_statements);
        BasicBlock start = BlockOf(_statement);
        var pending = new Stack<BasicBlock>();
        var seen = new HashSet<BasicBlock>();
        if (Follow(start, _statement + 1))
        {
            return false;
        }

        while (pending.TryPop(out BasicBlock? block))
        {
            if (Follow(block, block.Start))
            {
                return false;
            }
        }

        return true;

        // Whether the block reads the local from a statement on; adds what comes after it if it still has its value.
        bool Follow(BasicBlock block, int from)
        {
            foreach (BasicBlock handler in block.Raises ?? [])
            {
                Push(handler);
            }

            for (int i = from; i < block.End; i++)
            {
                if (ReadsOf(_statements[i], local) > 0)
                {
                    return true;
                }

                if (Replaces(_statements[i], local))
                {
                    return false;
                }
            }

            foreach (BasicBlock next in block.Successors)
            {
                Push(next);
            }

            return false;
        }

        void Push(BasicBlock block)
        {
            if (seen.Add(block))
            {
                pending.Push(block);
            }
        }
    }

    /// <summary>Whether a handler around the statement being written may read the local.</summary>
    private bool MayRaiseInto(LocalSymbol local)
    {
        _graph ??= ControlFlowGraph.Build(_statements);
        return BlockOf(_statement).Raises is { Count: > 0 } && _statements.Any(s => ReadsOf(s, local) > 0 && s != _statements[_statement]);
    }

    private BasicBlock BlockOf(int statement)
    {
        IReadOnlyList<BasicBlock> blocks = _graph!.Blocks;
        int low = 0, high = blocks.Count - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (blocks[middle].Start <= statement)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return blocks[low];
    }

    /// <summary>Whether a statement gives the local a new value, after reading what it reads.</summary>
    private static bool Replaces(BoundStatement statement, LocalSymbol local) => statement switch
    {
        BoundLocalDeclaration declaration => declaration.Local == local,
        BoundExpressionStatement { Expression: BoundAssignment assignment } => assignment.Variable == local,
        _ => false,
    };

    /// <summary>How many times a lowered statement reads a local; many when it is not known.</summary>
    private static int ReadsOf(BoundStatement statement, LocalSymbol local) => statement switch
    {
        BoundExpressionStatement s => Reads(s.Expression, local),
        BoundLocalDeclaration d => Reads(d.Initializer, local),
        BoundReturn r => Reads(r.Value, local),
        BoundConditionalGoto g => Reads(g.Condition, local),
        BoundSwitch t => Reads(t.Index, local),
        BoundYield y => Reads(y.Value, local),
        BoundThrow t => Reads(t.Exception, local),
        BoundGoto or BoundLabelStatement or BoundStatementStart or BoundRegionStart or BoundRegionEnd or BoundUnreachable or BoundCatchEntry => 0,
        _ => Many,
    };

    private const int Many = 1 << 16;

    private static int Reads(BoundExpression? expression, LocalSymbol local) => expression switch
    {
        null or BoundLiteral or BoundStringLiteral or BoundFunctionPointer or BoundEnvironment => 0,
        BoundVariableExpression read => read.Variable == local ? 1 : 0,
        BoundAssignment assignment => (assignment.Variable is null ? Reads(assignment.Target, local) : 0) + Reads(assignment.Value, local),
        BoundUnary unary => Reads(unary.Operand, local),
        BoundTypeTest test => Reads(test.Operand, local),
        BoundBinary binary => Reads(binary.Left, local) + Reads(binary.Right, local),
        BoundConversion conversion => Reads(conversion.Operand, local),
        BoundFieldAccess access => Reads(access.Receiver, local),
        BoundElementAccess element => Reads(element.Array, local) + Reads(element.Index, local),
        BoundArrayLength length => Reads(length.Array, local),
        BoundCheckedIndex check => Reads(check.Index, local) + Reads(check.Count, local),
        BoundNextChar next => Reads(next.Text, local),
        BoundNewArray array => Reads(array.Length, local) + Reads(array.Fill, local) + Reads(array.Generator, local),
        BoundAggregate aggregate => aggregate.Parts.Sum(p => Reads(p, local)),
        BoundCall call => Reads(call.Receiver, local) + call.Arguments.Sum(a => Reads(a, local)),
        BoundSequence sequence => sequence.SideEffects.Sum(e => Reads(e, local)) + Reads(sequence.Value, local),
        _ => Many,
    };
}
