using System.Collections;
using Thrud.Compiler.Binding;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Lowering;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Flow;

/// <summary>
/// Checks a lowered function on its control-flow graph: locals are read only after they have a value on every
/// path, a <c>let</c> gets its value once, every path of a function with a result returns, and code that can
/// never run is reported.
/// </summary>
public sealed class FlowAnalysis
{
    private readonly ControlFlowGraph _graph;
    private readonly DiagnosticBag _diagnostics;
    private readonly SourceText _source;
    private readonly Dictionary<LocalSymbol, int> _locals = [];
    private readonly HashSet<LocalSymbol> _reported = [];
    private bool _report;

    private FlowAnalysis(ControlFlowGraph graph, DiagnosticBag diagnostics, SourceText source)
    {
        _graph = graph;
        _diagnostics = diagnostics;
        _source = source;
    }

    /// <summary>The state at one point: which locals surely have a value, and which may have one.</summary>
    private struct State(BitArray assigned, BitArray maybe)
    {
        public BitArray Assigned = assigned;
        public BitArray Maybe = maybe;

        public readonly State Copy() => new(new BitArray(Assigned), new BitArray(Maybe));
    }

    public static void Analyze(LoweredFunction function, DiagnosticBag diagnostics, SourceText source)
    {
        ControlFlowGraph graph = ControlFlowGraph.Build(function.Statements);
        var analysis = new FlowAnalysis(graph, diagnostics, source);
        analysis.CollectLocals();
        analysis.Run();
        analysis.ReportUnreachable();
        if (function.Function is { ReturnType.IsVoid: false, ReturnType.IsError: false } symbol
            && graph.Blocks.Any(b => b.IsReachable && b.FallsOffEnd))
        {
            diagnostics.Add(Codes.MissingReturn, source, symbol.Location, symbol.Name);
        }
    }

    private void CollectLocals()
    {
        foreach (BoundStatement statement in _graph.Statements)
        {
            if (statement is BoundLocalDeclaration declaration)
            {
                _locals.TryAdd(declaration.Local, _locals.Count);
            }
        }
    }

    private void Run()
    {
        int count = _locals.Count;
        IReadOnlyList<BasicBlock> blocks = _graph.Blocks;
        var output = new State[blocks.Count];
        for (int i = 0; i < blocks.Count; i++)
        {
            output[i] = new State(new BitArray(count, true), new BitArray(count, false));
        }

        // Forward dataflow to the fixed point; the reporting pass then runs once over the final states.
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (BasicBlock block in blocks)
            {
                if (!block.IsReachable)
                {
                    continue;
                }

                State state = Input(block, output, count);
                Transfer(block, ref state);
                if (!SameBits(state.Assigned, output[block.Index].Assigned) || !SameBits(state.Maybe, output[block.Index].Maybe))
                {
                    output[block.Index] = state;
                    changed = true;
                }
            }
        }

        _report = true;
        foreach (BasicBlock block in blocks)
        {
            if (block.IsReachable)
            {
                State state = Input(block, output, count);
                Transfer(block, ref state);
            }
        }
    }

    private static State Input(BasicBlock block, State[] output, int count)
    {
        if (block.Index == 0)
        {
            return new State(new BitArray(count, false), new BitArray(count, false));
        }

        State state = new(new BitArray(count, true), new BitArray(count, false));
        foreach (BasicBlock predecessor in block.Predecessors)
        {
            if (predecessor.IsReachable)
            {
                state.Assigned.And(output[predecessor.Index].Assigned);
                state.Maybe.Or(output[predecessor.Index].Maybe);
            }
        }

        return state;
    }

    private static bool SameBits(BitArray a, BitArray b)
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

    private void Transfer(BasicBlock block, ref State state)
    {
        for (int i = block.Start; i < block.End; i++)
        {
            switch (_graph.Statements[i])
            {
                case BoundLocalDeclaration declaration:
                    int index = _locals[declaration.Local];
                    state.Assigned[index] = false;
                    state.Maybe[index] = false;
                    if (declaration.Initializer is { } value)
                    {
                        Visit(value, ref state);
                        Assign(declaration.Local, isInitialization: true, declaration.Syntax.Span, ref state);
                    }

                    break;
                case BoundExpressionStatement expression:
                    Visit(expression.Expression, ref state);
                    break;
                case BoundConditionalGoto conditional:
                    Visit(conditional.Condition, ref state);
                    break;
                case BoundReturn { Value: { } result }:
                    Visit(result, ref state);
                    break;
            }
        }
    }

    private void Visit(BoundExpression expression, ref State state)
    {
        switch (expression)
        {
            case BoundVariableExpression { Variable: LocalSymbol local } read:
                if (_locals.TryGetValue(local, out int index) && !state.Assigned[index] && _report && _reported.Add(local))
                {
                    _diagnostics.Add(Codes.ReadBeforeAssigned, _source, read.Syntax.Span, local.Name);
                }

                break;
            case BoundUnary unary:
                Visit(unary.Operand, ref state);
                break;
            case BoundBinary { Operator: BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr } logical:
                Visit(logical.Left, ref state);
                State skipped = state.Copy();
                Visit(logical.Right, ref state);

                // The right side may not run: what it assigns is only maybe assigned.
                state.Assigned.And(skipped.Assigned);
                state.Maybe.Or(skipped.Maybe);
                break;
            case BoundBinary binary:
                Visit(binary.Left, ref state);
                Visit(binary.Right, ref state);
                break;
            case BoundConversion conversion:
                Visit(conversion.Operand, ref state);
                break;
            case BoundAssignment assignment:
                Visit(assignment.Value, ref state);
                if (assignment.Variable is LocalSymbol target)
                {
                    Assign(target, assignment.IsInitialization, assignment.Syntax.Span, ref state);
                }

                break;
            case BoundCall call:
                foreach (BoundExpression argument in call.Arguments)
                {
                    Visit(argument, ref state);
                }

                break;
            case BoundSequence sequence:
                foreach (BoundExpression effect in sequence.SideEffects)
                {
                    Visit(effect, ref state);
                }

                Visit(sequence.Value, ref state);
                break;
        }
    }

    private void Assign(LocalSymbol local, bool isInitialization, TextSpan span, ref State state)
    {
        if (!_locals.TryGetValue(local, out int index))
        {
            // A temporary of lowering: always assigned before it is read.
            return;
        }

        if (!local.IsMutable && !isInitialization && state.Maybe[index] && _report)
        {
            _diagnostics.Add(Codes.LetAssignedTwice, _source, span, local.Name);
        }

        state.Assigned[index] = true;
        state.Maybe[index] = true;
    }

    /// <summary>The first statement of each unreachable run, in source order; the statements after it are not repeated.</summary>
    private void ReportUnreachable()
    {
        bool previousReachable = true;
        foreach (BasicBlock block in _graph.Blocks)
        {
            for (int i = block.Start; i < block.End; i++)
            {
                if (_graph.Statements[i] is BoundStatementStart start)
                {
                    if (!block.IsReachable && previousReachable)
                    {
                        _diagnostics.Add(Codes.UnreachableCode, _source, start.Syntax.Span);
                    }

                    previousReachable = block.IsReachable;
                }
            }
        }
    }
}
