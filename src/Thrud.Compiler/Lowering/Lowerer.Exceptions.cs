using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Lowering;

/// <summary>
/// <c>try</c> as regions of code that handlers protect. Nothing runs on entering or leaving a region: the VM finds
/// the handler from the table when an exception is thrown. A <c>finally</c> is a copy of its code at each way out
/// of the <c>try</c>, and a handler that catches anything, runs it and throws the exception again.
/// </summary>
/// <remarks>
/// <code>
/// region start (finally)
///   region start (catches)
///     body
///   region end (catches)
///   goto end of catches
///   catch: exception arrives; its block; goto end of catches
///   dispatch: exception arrives; is test and condition of each filtered clause; rethrow
/// end of catches:
/// region end (finally)
/// copy of finally; goto end
/// finally: exception arrives; finally; rethrow
/// end:
/// </code>
/// A <c>return</c>, <c>break</c> or <c>continue</c> that leaves a <c>try</c> with a <c>finally</c> closes the regions
/// open inside it, runs a copy of the finally, jumps, and opens them again after the jump.
/// </remarks>
public sealed partial class Lowerer
{
    /// <summary>The <c>try</c> statements around the code being lowered, outermost first.</summary>
    private List<TryFrame>? _tries;

    /// <summary>The regions open at the point being lowered, outermost first.</summary>
    private List<HandlerRegion>? _open;

    /// <summary>For each loop lowered inside a <c>try</c>, its labels and how many tries were around it.</summary>
    private Dictionary<LabelSymbol, int>? _labelDepths;

    /// <summary>While a copy of a finally is lowered: a label of its own for each label of its loops.</summary>
    private Dictionary<LabelSymbol, LabelSymbol>? _copyLabels;

    /// <summary>How many copies of a finally are being lowered: their statements are not reported unreachable.</summary>
    private int _copies;

    /// <param name="RegionBase">How many regions were open before the try opened its own.</param>
    private sealed record TryFrame(BoundBlock? Finally, int RegionBase);

    private int TryDepth => _tries?.Count ?? 0;

    /// <summary>A label of a loop: its own in a copy of a finally, and recorded with the tries around it.</summary>
    private LabelSymbol LoopLabel(LabelSymbol label)
    {
        LabelSymbol mapped = Mapped(label);
        if (TryDepth > 0)
        {
            (_labelDepths ??= [])[mapped] = TryDepth;
        }

        return mapped;
    }

    private LabelSymbol Mapped(LabelSymbol label)
    {
        if (_copyLabels is null)
        {
            return label;
        }

        if (!_copyLabels.TryGetValue(label, out LabelSymbol? fresh))
        {
            fresh = NewLabel(label.Name);
            _copyLabels.Add(label, fresh);
        }

        return fresh;
    }

    private void Open(SyntaxNode syntax, HandlerRegion region)
    {
        (_open ??= []).Add(region);
        _output.Add(new BoundRegionStart(syntax, region));
    }

    private void Close(SyntaxNode syntax, HandlerRegion region)
    {
        _open!.RemoveAt(_open.Count - 1);
        _output.Add(new BoundRegionEnd(syntax, region));
    }

    private LocalSymbol Hidden(SyntaxNode syntax, string name, TypeSymbol type) =>
        new(name, syntax.FirstToken!.Source, syntax.Span, type, isMutable: false);

    private void Mark(SyntaxNode syntax, LabelSymbol label) => _output.Add(new BoundLabelStatement(syntax, label));

    private void LowerTry(BoundTry statement)
    {
        SyntaxNode syntax = statement.Syntax;
        HandlerRegion? cleanup = null;
        LabelSymbol? cleanupLabel = null;
        LocalSymbol? pending = null;
        if (statement.Finally is not null)
        {
            cleanupLabel = NewLabel("finally");
            pending = Hidden(syntax, "<pending>", statement.Root.Type);
            cleanup = new HandlerRegion([new ExceptionHandler(cleanupLabel, null, pending)], _open?.Count ?? 0);
        }

        (_tries ??= []).Add(new TryFrame(statement.Finally, _open?.Count ?? 0));
        int from = _output.Count;
        if (cleanup is not null)
        {
            Open(syntax, cleanup);
        }

        if (statement.Catches.Count > 0)
        {
            LowerCatches(statement);
        }
        else
        {
            LowerStatement(statement.Body);
        }

        _tries.RemoveAt(_tries.Count - 1);
        if (cleanup is not null && statement.Catches.Count == 0 && !RegionRaises(from, cleanup))
        {
            // Nothing in it can throw: the finally is only the copies on each way out, with no region or handler.
            RemoveRegion(from, cleanup);
            _open!.RemoveAt(_open.Count - 1);
            LowerCleanupCopy(statement.Finally!);
        }
        else if (cleanup is not null)
        {
            LabelSymbol end = NewLabel("endtry");
            Close(syntax, cleanup);
            LowerCleanupCopy(statement.Finally!);
            _output.Add(new BoundGoto(syntax, end));

            // The original code of the finally, which a thrown exception runs: it is the one checked for unreachable code.
            Mark(syntax, cleanupLabel!);
            _output.Add(new BoundCatchEntry(syntax, pending!));
            LowerStatement(statement.Finally!);
            _output.Add(new BoundThrow(syntax, new BoundVariableExpression(syntax, pending!), isRethrow: true));
            Mark(syntax, end);
        }
    }

    /// <summary>Whether the code lowered from <paramref name="from"/> inside <paramref name="region"/> can throw an exception that can be caught.</summary>
    private bool RegionRaises(int from, HandlerRegion region)
    {
        bool inside = false;
        for (int i = from; i < _output.Count; i++)
        {
            switch (_output[i])
            {
                case BoundRegionStart start when start.Region == region:
                    inside = true;
                    break;
                case BoundRegionEnd end when end.Region == region:
                    inside = false;
                    break;
                case var statement when inside && CanRaise(statement):
                    return true;
            }
        }

        return false;
    }

    /// <summary>Removes the marks of <paramref name="region"/> from the code lowered from <paramref name="from"/>.</summary>
    private void RemoveRegion(int from, HandlerRegion region)
    {
        int kept = from;
        for (int i = from; i < _output.Count; i++)
        {
            bool mark = _output[i] is BoundRegionStart start && start.Region == region
                || _output[i] is BoundRegionEnd end && end.Region == region;
            if (!mark)
            {
                _output[kept++] = _output[i];
            }
        }

        _output.RemoveRange(kept, _output.Count - kept);
    }

    /// <summary>
    /// Whether a lowered statement may throw. Conservative: only jumps, labels, and reads, writes and arithmetic of
    /// primitive locals are known not to, since the limits that stop a script cannot be caught.
    /// </summary>
    private static bool CanRaise(BoundStatement statement) => statement switch
    {
        BoundStatementStart or BoundLabelStatement or BoundGoto or BoundRegionStart or BoundRegionEnd or BoundCatchEntry => false,
        BoundConditionalGoto jump => CanRaise(jump.Condition),
        BoundExpressionStatement { Expression: var expression } => CanRaise(expression),
        BoundLocalDeclaration declaration => !IsPlain(declaration.Local.Type) || (declaration.Initializer is { } value && CanRaise(value)),
        BoundReturn { Value: var value } => value is not null && CanRaise(value),
        _ => true,
    };

    internal static bool CanRaise(BoundExpression expression) => expression switch
    {
        BoundLiteral => false,
        BoundVariableExpression { Variable: LocalSymbol or ParameterSymbol } read => !IsPlain(read.Type),
        BoundUnary unary => !IsPlain(unary.Type) || unary.IsChecked || CanRaise(unary.Operand),
        BoundBinary binary => !IsPlain(binary.Left.Type) || !IsPlain(binary.Type) || binary.IsChecked
            || (binary.Operator is BinaryOperator.Divide or BinaryOperator.Remainder && binary.Left.Type.IsInteger)
            || CanRaise(binary.Left) || CanRaise(binary.Right),
        BoundConversion conversion => !IsPlain(conversion.Type) || !IsPlain(conversion.Operand.Type) || conversion.IsChecked
            || (conversion.Type == TypeSymbol.Char && conversion.Operand.Type != TypeSymbol.Char) || CanRaise(conversion.Operand),
        BoundAssignment { Variable: LocalSymbol or ParameterSymbol } assignment => !IsPlain(assignment.Type) || CanRaise(assignment.Value),
        BoundAggregate aggregate => aggregate.Parts.Any(CanRaise),
        _ => true,
    };

    /// <summary>A number, a bool or a char: no count of references, no object.</summary>
    private static bool IsPlain(TypeSymbol type) => type.IsNumeric || type == TypeSymbol.Bool || type == TypeSymbol.Char;

    /// <summary>
    /// The type of a handler that catches any exception: none, except in a <c>co fn</c>. There, a handler without a type
    /// is that of a <c>finally</c>, the only ones that run when the coroutine is cancelled.
    /// </summary>
    private StructSymbol? AnyException(StructSymbol root) => _function?.IsCoroutine == true ? root : null;

    private void LowerCatches(BoundTry statement)
    {
        SyntaxNode syntax = statement.Syntax;
        IReadOnlyList<BoundCatch> catches = statement.Catches;
        StructSymbol root = statement.Root;
        int filtered = 0;
        while (filtered < catches.Count && catches[filtered].Filter is null)
        {
            filtered++;
        }

        // Clauses without a condition, up to the first with one, are entries of the table; the rest share one.
        var handlers = new List<ExceptionHandler>(filtered + 1);
        var labels = new LabelSymbol[filtered];
        for (int i = 0; i < filtered; i++)
        {
            labels[i] = NewLabel("catch");
            handlers.Add(new ExceptionHandler(labels[i], catches[i].Type == root ? AnyException(root) : catches[i].Type, catches[i].Exception));
        }

        LabelSymbol? dispatch = null;
        LocalSymbol? caught = null;
        StructSymbol? shared = null;
        if (filtered < catches.Count)
        {
            dispatch = NewLabel("dispatch");
            shared = filtered == catches.Count - 1 && catches[filtered].Type != root ? catches[filtered].Type : null;
            caught = Hidden(syntax, "<caught>", (shared ?? root).Type);
            handlers.Add(new ExceptionHandler(dispatch, shared ?? AnyException(root), caught));
        }

        var region = new HandlerRegion(handlers, _open?.Count ?? 0);
        LabelSymbol end = NewLabel("endcatch");
        Open(syntax, region);
        LowerStatement(statement.Body);
        Close(syntax, region);
        _output.Add(new BoundGoto(syntax, end));
        for (int i = 0; i < filtered; i++)
        {
            BoundCatch clause = catches[i];
            Mark(clause.Syntax, labels[i]);
            NoteDeclaration(clause.Exception);
            _output.Add(new BoundCatchEntry(clause.Syntax, clause.Exception));
            LowerStatement(clause.Body);
            if (i < filtered - 1 || dispatch is not null)
            {
                // The last one falls into the end.
                _output.Add(new BoundGoto(clause.Syntax, end));
            }
        }

        if (dispatch is not null)
        {
            Mark(syntax, dispatch);
            NoteDeclaration(caught!);
            _output.Add(new BoundCatchEntry(syntax, caught!));
            for (int i = filtered; i < catches.Count; i++)
            {
                BoundCatch clause = catches[i];
                LabelSymbol next = NewLabel("next");
                BoundExpression value = new BoundVariableExpression(clause.Syntax, caught!);
                if (clause.Type != (shared ?? root))
                {
                    _output.Add(new BoundConditionalGoto(clause.Syntax, new BoundTypeTest(clause.Syntax, value, clause.Type.Type), next, jumpIfTrue: false));
                    value = new BoundConversion(clause.Syntax, value, clause.Type.Type, isExplicit: false, null);
                }

                NoteDeclaration(clause.Exception);
                _output.Add(new BoundLocalDeclaration(clause.Syntax, clause.Exception, value));
                if (clause.Filter is { } filter)
                {
                    LowerBranch(filter.Syntax, filter, next, jumpIfTrue: false);
                }

                LowerStatement(clause.Body);
                _output.Add(new BoundGoto(clause.Syntax, end));
                Mark(clause.Syntax, next);
            }

            _output.Add(new BoundThrow(syntax, new BoundVariableExpression(syntax, caught!), isRethrow: true));
        }

        Mark(syntax, end);
    }

    /// <summary>A copy of a finally on a way out that is not an exception: its labels are its own.</summary>
    private void LowerCleanupCopy(BoundBlock cleanup)
    {
        Dictionary<LabelSymbol, LabelSymbol>? labels = _copyLabels;
        _copyLabels = [];
        _copies++;
        LowerStatement(cleanup);
        _copies--;
        _copyLabels = labels;
    }

    /// <summary>Whether a jump out to the tries at <paramref name="depth"/> leaves one with a finally.</summary>
    private bool CrossesCleanup(int depth)
    {
        for (int f = TryDepth - 1; f >= depth; f--)
        {
            if (_tries![f].Finally is not null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Runs the finally blocks of the tries left, innermost first, each outside the regions of its own try. Gives
    /// the regions closed, which open again after the jump.
    /// </summary>
    private List<HandlerRegion>? LeaveTries(SyntaxNode syntax, int depth)
    {
        List<HandlerRegion>? closed = null;
        List<TryFrame> tries = _tries!;
        for (int f = tries.Count - 1; f >= depth; f--)
        {
            TryFrame frame = tries[f];
            if (frame.Finally is null)
            {
                continue;
            }

            while (_open!.Count > frame.RegionBase)
            {
                HandlerRegion region = _open[^1];
                Close(syntax, region);
                (closed ??= []).Add(region);
            }

            // The copy is code of the tries around this one.
            List<TryFrame> inner = tries.GetRange(f, tries.Count - f);
            tries.RemoveRange(f, inner.Count);
            LowerCleanupCopy(frame.Finally);
            tries.AddRange(inner);
        }

        return closed;
    }

    private void Reopen(SyntaxNode syntax, List<HandlerRegion>? closed)
    {
        if (closed is null)
        {
            return;
        }

        for (int i = closed.Count - 1; i >= 0; i--)
        {
            Open(syntax, closed[i]);
        }
    }

    /// <summary><c>break</c> or <c>continue</c>, through the finally blocks of the tries it leaves.</summary>
    private void LowerJump(BoundGoto jump)
    {
        LabelSymbol target = Mapped(jump.Label);
        int depth = _labelDepths is not null && _labelDepths.TryGetValue(target, out int found) ? found : 0;
        if (!CrossesCleanup(depth))
        {
            _output.Add(target == jump.Label ? jump : new BoundGoto(jump.Syntax, target));
            return;
        }

        List<HandlerRegion>? closed = LeaveTries(jump.Syntax, depth);
        _output.Add(new BoundGoto(jump.Syntax, target));
        Reopen(jump.Syntax, closed);
    }

    /// <summary>A <c>return</c> that leaves a finally: the value first, then the finally blocks, then the return.</summary>
    private void LowerReturnThroughCleanup(BoundReturn statement)
    {
        SyntaxNode syntax = statement.Syntax;
        BoundExpression? value = null;
        if (statement.Value is { } result)
        {
            if (IsValueBranch(result))
            {
                LocalSymbol temporary = Hidden(result.Syntax, "<result>", result.Type);
                LowerValueBranch(result, new BoundVariableExpression(syntax, temporary), isInitialization: true);
                value = new BoundVariableExpression(syntax, temporary);
            }
            else
            {
                BoundExpression lowered = LowerExpression(result, used: true);
                value = lowered is BoundLiteral ? lowered : Spill(lowered);
            }
        }
        else if (_function?.ConstructorThis is { } self)
        {
            value = new BoundVariableExpression(syntax, self);
        }

        List<HandlerRegion>? closed = LeaveTries(syntax, 0);
        _output.Add(new BoundReturn(syntax, value));
        Reopen(syntax, closed);
    }

    /// <summary>
    /// <c>try? e</c>: <c>t = e</c> inside a region whose handler catches anything and sets <c>t = null</c>.
    /// </summary>
    private BoundExpression LowerTryValue(BoundTryValue attempt)
    {
        SyntaxNode syntax = attempt.Syntax;
        LocalSymbol result = Hidden(syntax, "<try>", attempt.Type);
        LocalSymbol exception = Hidden(syntax, "<caught>", attempt.Root.Type);
        LabelSymbol handler = NewLabel("tryvalue"), end = NewLabel("endtry");
        var region = new HandlerRegion([new ExceptionHandler(handler, AnyException(attempt.Root), exception)], _open?.Count ?? 0);
        Open(syntax, region);
        Assign(syntax, result, LowerExpression(attempt.Operand, used: true));
        Close(syntax, region);
        _output.Add(new BoundGoto(syntax, end));
        Mark(syntax, handler);
        NoteDeclaration(exception);
        _output.Add(new BoundCatchEntry(syntax, exception));
        Assign(syntax, result, Zero(syntax, attempt.Type));
        Mark(syntax, end);
        return new BoundVariableExpression(syntax, result);
    }
}
