using Thrud.Compiler.Binding;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Emit.Bytecode;
using Thrud.Compiler.Lowering;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Flow;

/// <summary>
/// Finds the spans, stack structs and references of a <c>co fn</c> that are still used after a point where it waits:
/// what they point to belongs to whoever runs meanwhile.
/// </summary>
internal static class StackOnlyWaits
{
    public static void Check(LoweredFunction function, DiagnosticBag diagnostics, SourceText source)
    {
        if (function.Function is not { IsCoroutine: true })
        {
            return;
        }

        List<LocalSymbol>? locals = null;
        foreach (BoundStatement statement in function.Statements)
        {
            if (statement is BoundLocalDeclaration { Local: { WalksFixedArray: false } local } && (local.IsByReference || local.Type.IsStackOnly))
            {
                (locals ??= []).Add(local);
            }
        }

        if (locals is null)
        {
            return;
        }

        ControlFlowGraph graph = ControlFlowGraph.Build(function.Statements);
        foreach (LocalSymbol local in locals.Distinct())
        {
            if (FindWait(graph, local) is { } wait)
            {
                string name = local.Name.StartsWith('<') ? "the span of this for" : local.Name;
                diagnostics.Add(Codes.StackOnlyAcrossWait, source, wait.Syntax.Span, name, local.IsByReference ? "reference" : local.Type.IsSpan ? "span" : "stack struct");
            }
        }
    }

    /// <summary>A statement that waits while the local still has a use after it: liveness, from the ends of the blocks back.</summary>
    private static BoundStatement? FindWait(ControlFlowGraph graph, LocalSymbol local)
    {
        var live = new bool[graph.Blocks.Count];
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int b = graph.Blocks.Count - 1; b >= 0; b--)
            {
                bool before = Walk(graph.Blocks[b], out _);
                changed |= before != live[b];
                live[b] = before;
            }
        }

        foreach (BasicBlock block in graph.Blocks)
        {
            if (block.IsReachable)
            {
                Walk(block, out BoundStatement? wait);
                if (wait is not null)
                {
                    return wait;
                }
            }
        }

        return null;

        bool Walk(BasicBlock block, out BoundStatement? wait)
        {
            wait = null;
            bool isLive = block.Successors.Any(s => live[s.Index]) || block.Raises?.Any(h => live[h.Index]) == true;
            for (int i = block.End - 1; i >= block.Start; i--)
            {
                BoundStatement statement = graph.Statements[i];
                BoundExpression? expression = statement switch
                {
                    BoundExpressionStatement s => s.Expression,
                    BoundLocalDeclaration d => d.Initializer,
                    BoundReturn r => r.Value,
                    BoundConditionalGoto g => g.Condition,
                    BoundSwitch t => t.Index,
                    BoundThrow t => t.Exception,
                    BoundYield y => y.Value,
                    _ => null,
                };
                bool reads = expression is not null && FunctionEmitter.Mentions(expression, local);
                bool waits = statement is BoundYield || (expression is not null && Waits(expression));

                // The arguments of the call that waits are read before it; anything around it may be read after.
                if (waits && (isLive || (reads && statement is not BoundYield && !IsWaitItself(expression!))))
                {
                    wait = statement;
                }

                isLive = reads || (isLive && !(statement is BoundLocalDeclaration declaration && declaration.Local == local));
            }

            return isLive;
        }
    }

    private static bool IsWaitItself(BoundExpression expression) => expression switch
    {
        BoundCall { Function.IsCoroutine: true } call => (call.Receiver is not { } receiver || !Waits(receiver)) && !call.Arguments.Any(Waits),
        BoundAssignment { Variable: not null } assignment => IsWaitItself(assignment.Value),
        BoundConversion conversion => IsWaitItself(conversion.Operand),
        _ => false,
    };

    /// <summary>Whether evaluating the expression calls a <c>co fn</c>.</summary>
    private static bool Waits(BoundExpression expression) => expression switch
    {
        BoundCall call => call.Function.IsCoroutine || (call.Receiver is { } receiver && Waits(receiver)) || call.Arguments.Any(Waits),
        BoundStart start => (start.Call.Receiver is { } receiver && Waits(receiver)) || start.Call.Arguments.Any(Waits),
        BoundResume resume => Waits(resume.Generator),
        BoundUnary unary => Waits(unary.Operand),
        BoundTypeTest test => Waits(test.Operand),
        BoundBinary binary => Waits(binary.Left) || Waits(binary.Right),
        BoundConversion conversion => Waits(conversion.Operand),
        BoundFieldAccess access => Waits(access.Receiver),
        BoundElementAccess element => Waits(element.Array) || Waits(element.Index),
        BoundArrayLength length => Waits(length.Array),
        BoundCheckedIndex check => Waits(check.Index) || Waits(check.Count),
        BoundNewArray array => Waits(array.Length),
        BoundAggregate aggregate => aggregate.Parts.Any(Waits),
        BoundAssignment assignment => Waits(assignment.Value) || (assignment.Variable is null && Waits(assignment.Target)),
        BoundReference reference => (reference.Place is { } place && Waits(place)) || (reference.Value is { } value && Waits(value)),
        BoundSequence sequence => sequence.SideEffects.Any(Waits) || Waits(sequence.Value),
        BoundDeconstruction deconstruction => Waits(deconstruction.Value),
        _ => false,
    };
}
