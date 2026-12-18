using System.Buffers;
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
    private readonly List<LocalSymbol> _locals = [];
    private HashSet<LocalSymbol>? _reported;
    private int _words;
    private bool _report;

    private FlowAnalysis(ControlFlowGraph graph, DiagnosticBag diagnostics, SourceText source)
    {
        _graph = graph;
        _diagnostics = diagnostics;
        _source = source;
    }

    /// <summary>
    /// The state at one point, as two bit sets over the locals: which surely have a value, and which may have
    /// one. Both live in one span, assigned first.
    /// </summary>
    private readonly ref struct State(Span<ulong> bits, int words)
    {
        public readonly Span<ulong> Assigned = bits[..words];
        public readonly Span<ulong> Maybe = bits.Slice(words, words);

        public bool IsAssigned(int index) => (Assigned[index >> 6] & (1UL << index)) != 0;

        public bool IsMaybe(int index) => (Maybe[index >> 6] & (1UL << index)) != 0;

        public void Set(int index, bool value)
        {
            ulong bit = 1UL << index;
            if (value)
            {
                Assigned[index >> 6] |= bit;
                Maybe[index >> 6] |= bit;
            }
            else
            {
                Assigned[index >> 6] &= ~bit;
                Maybe[index >> 6] &= ~bit;
            }
        }
    }

    public static void Analyze(LoweredFunction function, DiagnosticBag diagnostics, SourceText source)
    {
        ControlFlowGraph graph = ControlFlowGraph.Build(function.Statements);
        var analysis = new FlowAnalysis(graph, diagnostics, source);
        analysis.CollectLocals();
        analysis.Run();
        analysis.ReportUnreachable();
        if (function.Function is { ReturnType.IsVoid: false, ReturnType.IsError: false } symbol && FallsOffEnd(graph))
        {
            diagnostics.Add(Codes.MissingReturn, source, symbol.Location, symbol.Name);
        }
    }

    private static bool FallsOffEnd(ControlFlowGraph graph)
    {
        foreach (BasicBlock block in graph.Blocks)
        {
            if (block.IsReachable && block.FallsOffEnd)
            {
                return true;
            }
        }

        return false;
    }

    private void CollectLocals()
    {
        foreach (BoundStatement statement in _graph.Statements)
        {
            if (statement is BoundLocalDeclaration declaration && declaration.Local.Index < 0)
            {
                declaration.Local.Index = _locals.Count;
                _locals.Add(declaration.Local);
            }
        }

        _words = Math.Max(1, (_locals.Count + 63) >> 6);
    }

    /// <summary>
    /// Forward dataflow to the fixed point, then a reporting pass over the final states. The states of every
    /// block live in one array, rented for the function; a function with only a few locals needs one word per set.
    /// </summary>
    private void Run()
    {
        IReadOnlyList<BasicBlock> blocks = _graph.Blocks;
        int stride = 2 * _words;
        ulong[] output = ArrayPool<ulong>.Shared.Rent(blocks.Count * stride);
        try
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                Span<ulong> row = output.AsSpan(i * stride, stride);
                row[.._words].Fill(ulong.MaxValue);
                row[_words..].Clear();
            }

            Span<ulong> current = stride <= 64 ? stackalloc ulong[stride] : new ulong[stride];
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

                    var state = new State(current, _words);
                    Input(block, output, state);
                    Transfer(block, state);
                    Span<ulong> previous = output.AsSpan(block.Index * stride, stride);
                    if (!current.SequenceEqual(previous))
                    {
                        current.CopyTo(previous);
                        changed = true;
                    }
                }
            }

            _report = true;
            foreach (BasicBlock block in blocks)
            {
                if (block.IsReachable)
                {
                    var state = new State(current, _words);
                    Input(block, output, state);
                    Transfer(block, state);
                }
            }
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(output);
            foreach (LocalSymbol local in _locals)
            {
                local.Index = -1;
            }
        }
    }

    private void Input(BasicBlock block, ulong[] output, State state)
    {
        state.Maybe.Clear();
        if (block.Index == 0)
        {
            state.Assigned.Clear();
            return;
        }

        state.Assigned.Fill(ulong.MaxValue);
        int stride = 2 * _words;
        foreach (BasicBlock predecessor in block.Predecessors)
        {
            if (predecessor.IsReachable)
            {
                ReadOnlySpan<ulong> row = output.AsSpan(predecessor.Index * stride, stride);
                for (int w = 0; w < _words; w++)
                {
                    state.Assigned[w] &= row[w];
                    state.Maybe[w] |= row[_words + w];
                }
            }
        }
    }

    private void Transfer(BasicBlock block, State state)
    {
        for (int i = block.Start; i < block.End; i++)
        {
            switch (_graph.Statements[i])
            {
                case BoundLocalDeclaration declaration:
                    if (declaration.Local.Index >= 0)
                    {
                        state.Set(declaration.Local.Index, false);
                    }

                    if (declaration.Initializer is { } value)
                    {
                        Visit(value, state);
                        Assign(declaration.Local, isInitialization: true, declaration.Syntax.Span, state);
                    }

                    break;
                case BoundExpressionStatement expression:
                    Visit(expression.Expression, state);
                    break;
                case BoundConditionalGoto conditional:
                    Visit(conditional.Condition, state);
                    break;
                case BoundReturn { Value: { } result }:
                    Visit(result, state);
                    break;
            }
        }
    }

    private void Visit(BoundExpression expression, State state)
    {
        switch (expression)
        {
            case BoundVariableExpression { Variable: LocalSymbol local } read:
                if (local.Index >= 0 && _report && !state.IsAssigned(local.Index) && (_reported ??= []).Add(local))
                {
                    _diagnostics.Add(Codes.ReadBeforeAssigned, _source, read.Syntax.Span, local.Name);
                }

                break;
            case BoundUnary unary:
                Visit(unary.Operand, state);
                break;
            case BoundBinary { Operator: BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr } logical:
                Visit(logical.Left, state);
                Span<ulong> skipped = _words <= 32 ? stackalloc ulong[2 * _words] : new ulong[2 * _words];
                state.Assigned.CopyTo(skipped);
                state.Maybe.CopyTo(skipped[_words..]);
                Visit(logical.Right, state);

                // The right side may not run: what it assigns is only maybe assigned.
                for (int w = 0; w < _words; w++)
                {
                    state.Assigned[w] &= skipped[w];
                    state.Maybe[w] |= skipped[_words + w];
                }

                break;
            case BoundBinary binary:
                Visit(binary.Left, state);
                Visit(binary.Right, state);
                break;
            case BoundConversion conversion:
                Visit(conversion.Operand, state);
                break;
            case BoundAssignment assignment:
                Visit(assignment.Value, state);
                if (assignment.Variable is LocalSymbol target)
                {
                    Assign(target, assignment.IsInitialization, assignment.Syntax.Span, state);
                }

                break;
            case BoundCall call:
                foreach (BoundExpression argument in call.Arguments)
                {
                    Visit(argument, state);
                }

                break;
            case BoundSequence sequence:
                foreach (BoundExpression effect in sequence.SideEffects)
                {
                    Visit(effect, state);
                }

                Visit(sequence.Value, state);
                break;
        }
    }

    private void Assign(LocalSymbol local, bool isInitialization, TextSpan span, State state)
    {
        int index = local.Index;
        if (index < 0)
        {
            // A temporary of lowering: always assigned before it is read.
            return;
        }

        if (_report && !local.IsMutable && !isInitialization && state.IsMaybe(index))
        {
            _diagnostics.Add(Codes.LetAssignedTwice, _source, span, local.Name);
        }

        state.Set(index, true);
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
