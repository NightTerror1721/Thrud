using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Lowering;

/// <summary>
/// A function, or the initializer of a module, after lowering: a flat list of statements where control flow is
/// only labels and jumps, and every expression is one of the core forms.
/// </summary>
public sealed class LoweredFunction(FunctionSymbol? function, IReadOnlyList<BoundStatement> statements)
{
    /// <summary>Null for the module initializer.</summary>
    public FunctionSymbol? Function { get; } = function;

    public IReadOnlyList<BoundStatement> Statements { get; } = statements;
}

/// <summary>
/// Rewrites bound trees into lowered ones: structured statements become labels and jumps, a <c>for</c> over a
/// range becomes a counter, and compound assignments, increments and reordered arguments become plain
/// assignments to temporaries, each part evaluated once.
/// </summary>
public sealed class Lowerer
{
    private readonly List<BoundStatement> _output = [];
    private int _labels;

    private Lowerer()
    {
    }

    public static LoweredFunction Lower(FunctionSymbol function, BoundBlock body)
    {
        var lowerer = new Lowerer();
        lowerer.LowerStatement(body);
        if (function.ReturnType.IsVoid)
        {
            lowerer._output.Add(new BoundReturn(body.Syntax, null));
        }

        return new LoweredFunction(function, lowerer._output);
    }

    /// <summary>The initializer of a module: assigns the globals whose values are not constants, in order.</summary>
    public static LoweredFunction LowerInitializer(IEnumerable<GlobalSymbol> globals)
    {
        var lowerer = new Lowerer();
        SyntaxNode? last = null;
        foreach (GlobalSymbol global in globals)
        {
            BoundExpression value = global.Initializer!;
            lowerer._output.Add(new BoundStatementStart(global.Declaration));
            lowerer._output.Add(new BoundExpressionStatement(global.Declaration, new BoundAssignment(global.Declaration, global, lowerer.LowerExpression(value, used: true), isInitialization: true)));
            last = global.Declaration;
        }

        lowerer._output.Add(new BoundReturn(last!, null));
        return new LoweredFunction(null, lowerer._output);
    }

    private LabelSymbol NewLabel(string name) => new($"{name}{_labels++}");

    /// <summary>
    /// Whether a compare against this constant has a form with the constant in the instruction, so a loop
    /// needs no register for it. Only the signed 32-bit compares have one, which also serve the small integers.
    /// </summary>
    public static bool HasCompareImmediate(TypeSymbol type, ConstantValue value) =>
        (type == TypeSymbol.I32 || type.IsSmallInteger) && value.AsInt64 is >= short.MinValue and <= short.MaxValue;

    // Statements.

    private void LowerStatement(BoundStatement statement)
    {
        if (statement is BoundBlock block)
        {
            foreach (BoundStatement inner in block.Statements)
            {
                LowerStatement(inner);
            }

            return;
        }

        _output.Add(new BoundStatementStart(statement.Syntax));
        switch (statement)
        {
            case BoundExpressionStatement expression:
                LowerExpressionStatement(expression);
                break;
            case BoundLocalDeclaration declaration:
                _output.Add(new BoundLocalDeclaration(declaration.Syntax, declaration.Local, declaration.Initializer is { } value ? LowerExpression(value, used: true) : null));
                break;
            case BoundIf ifStatement:
                LowerIf(ifStatement);
                break;
            case BoundWhile whileStatement:
                LowerWhile(whileStatement);
                break;
            case BoundDoWhile doWhile:
                LowerDoWhile(doWhile);
                break;
            case BoundForRange forRange:
                LowerForRange(forRange);
                break;
            case BoundReturn returnStatement:
                _output.Add(new BoundReturn(returnStatement.Syntax, returnStatement.Value is { } result ? LowerExpression(result, used: true) : null));
                break;
            case BoundGoto:
                _output.Add(statement);
                break;
            default:
                throw new InvalidOperationException($"Cannot lower {statement.GetType().Name}.");
        }
    }

    private void LowerExpressionStatement(BoundExpressionStatement statement)
    {
        BoundExpression expression = statement.Expression is BoundDiscard discard ? discard.Value : statement.Expression;
        _output.Add(new BoundExpressionStatement(statement.Syntax, LowerExpression(expression, used: false)));
    }

    private void LowerIf(BoundIf statement)
    {
        LabelSymbol end = NewLabel("endif");
        BoundExpression condition = LowerExpression(statement.Condition, used: true);
        if (statement.Else is null)
        {
            _output.Add(new BoundConditionalGoto(statement.Syntax, condition, end, jumpIfTrue: false));
            LowerStatement(statement.Then);
        }
        else
        {
            LabelSymbol otherwise = NewLabel("else");
            _output.Add(new BoundConditionalGoto(statement.Syntax, condition, otherwise, jumpIfTrue: false));
            LowerStatement(statement.Then);
            _output.Add(new BoundGoto(statement.Syntax, end));
            _output.Add(new BoundLabelStatement(statement.Syntax, otherwise));
            LowerStatement(statement.Else);
        }

        _output.Add(new BoundLabelStatement(statement.Syntax, end));
    }

    /// <summary><c>goto continue; top: body; continue: if condition goto top; break:</c> — one jump per iteration.</summary>
    private void LowerWhile(BoundWhile loop)
    {
        LabelSymbol top = NewLabel("top");
        _output.Add(new BoundGoto(loop.Syntax, loop.ContinueLabel));
        _output.Add(new BoundLabelStatement(loop.Syntax, top));
        LowerStatement(loop.Body);
        _output.Add(new BoundLabelStatement(loop.Syntax, loop.ContinueLabel));
        _output.Add(new BoundConditionalGoto(loop.Condition.Syntax, LowerExpression(loop.Condition, used: true), top, jumpIfTrue: true));
        _output.Add(new BoundLabelStatement(loop.Syntax, loop.BreakLabel));
    }

    private void LowerDoWhile(BoundDoWhile loop)
    {
        LabelSymbol top = NewLabel("top");
        _output.Add(new BoundLabelStatement(loop.Syntax, top));
        LowerStatement(loop.Body);
        _output.Add(new BoundLabelStatement(loop.Syntax, loop.ContinueLabel));
        _output.Add(new BoundConditionalGoto(loop.Condition.Syntax, LowerExpression(loop.Condition, used: true), top, jumpIfTrue: true));
        _output.Add(new BoundLabelStatement(loop.Syntax, loop.BreakLabel));
    }

    /// <summary>
    /// A counter. Exclusive: <c>i = start; if !(i &lt; end) goto break; top: body; continue: i += 1; if i &lt; end goto top; break:</c>.
    /// Inclusive, written so that the counter never passes the end, which may be the largest value of its type:
    /// <c>i = start; if !(i &lt;= end) goto break; goto top; next: i += 1; top: body; continue: if i &lt; end goto next; break:</c>.
    /// The end is computed once, before the loop.
    /// </summary>
    private void LowerForRange(BoundForRange loop)
    {
        SyntaxNode syntax = loop.Syntax;
        LocalSymbol counter = loop.Variable;
        TypeSymbol type = counter.Type;
        BoundExpression start = LowerExpression(loop.Start, used: true);
        BoundExpression end = LowerExpression(loop.End, used: true);
        _output.Add(new BoundLocalDeclaration(syntax, counter, null));
        Assign(syntax, counter, start);
        if (end.Constant is not { } constant || !HasCompareImmediate(type, constant))
        {
            var limit = new LocalSymbol("<end>", counter.Source!, counter.Location, type, isMutable: false);
            _output.Add(new BoundLocalDeclaration(syntax, limit, null));
            Assign(syntax, limit, end);
            end = new BoundVariableExpression(loop.End.Syntax, limit);
        }

        BoundExpression Read() => new BoundVariableExpression(syntax, counter);
        BoundExpression Increment() => new BoundAssignment(syntax, counter, Arithmetic(syntax, BinaryOperator.Add, Read(), One(syntax, type)), isInitialization: true);

        LabelSymbol top = NewLabel("top");
        BinaryOperator entry = loop.IsInclusive ? BinaryOperator.LessOrEqual : BinaryOperator.Less;
        _output.Add(new BoundConditionalGoto(syntax, Comparison(syntax, entry, Read(), end), loop.BreakLabel, jumpIfTrue: false));
        if (loop.IsInclusive)
        {
            LabelSymbol next = NewLabel("next");
            _output.Add(new BoundGoto(syntax, top));
            _output.Add(new BoundLabelStatement(syntax, next));
            _output.Add(new BoundExpressionStatement(syntax, Increment()));
            _output.Add(new BoundLabelStatement(syntax, top));
            LowerStatement(loop.Body);
            _output.Add(new BoundLabelStatement(syntax, loop.ContinueLabel));
            _output.Add(new BoundConditionalGoto(syntax, Comparison(syntax, BinaryOperator.Less, Read(), end), next, jumpIfTrue: true));
        }
        else
        {
            _output.Add(new BoundLabelStatement(syntax, top));
            LowerStatement(loop.Body);
            _output.Add(new BoundLabelStatement(syntax, loop.ContinueLabel));
            _output.Add(new BoundExpressionStatement(syntax, Increment()));
            _output.Add(new BoundConditionalGoto(syntax, Comparison(syntax, BinaryOperator.Less, Read(), end), top, jumpIfTrue: true));
        }

        _output.Add(new BoundLabelStatement(syntax, loop.BreakLabel));
    }

    private void Assign(SyntaxNode syntax, LocalSymbol local, BoundExpression value) =>
        _output.Add(new BoundExpressionStatement(syntax, new BoundAssignment(syntax, local, value, isInitialization: true)));

    private static BoundLiteral One(SyntaxNode syntax, TypeSymbol type) => new(syntax, type.Special switch
    {
        SpecialType.F32 => ConstantValue.Single(1),
        SpecialType.F64 => ConstantValue.Double(1),
        _ => ConstantValue.Integer(type, 1),
    });

    private static BoundBinary Arithmetic(SyntaxNode syntax, BinaryOperator op, BoundExpression left, BoundExpression right) =>
        new(syntax, op, left, right, left.Type, Fold(op, left.Type, left, right));

    private static BoundBinary Comparison(SyntaxNode syntax, BinaryOperator op, BoundExpression left, BoundExpression right) =>
        new(syntax, op, left, right, TypeSymbol.Bool, Fold(op, TypeSymbol.Bool, left, right));

    private static ConstantValue? Fold(BinaryOperator op, TypeSymbol type, BoundExpression left, BoundExpression right) =>
        left.Constant is { } a && right.Constant is { } b ? ConstantFolding.Binary(op, type, a, b, out _) : null;

    // Expressions.

    /// <param name="used">Whether the value is needed; a postfix increment whose value is dropped needs no copy.</param>
    private BoundExpression LowerExpression(BoundExpression expression, bool used)
    {
        if (expression.Constant is { } constant && expression is not BoundLiteral && !expression.HasSideEffects)
        {
            return new BoundLiteral(expression.Syntax, constant);
        }

        switch (expression)
        {
            case BoundLiteral or BoundVariableExpression or BoundErrorExpression:
                return expression;
            case BoundUnary unary:
                return new BoundUnary(unary.Syntax, unary.Operator, LowerExpression(unary.Operand, true), unary.Constant);
            case BoundBinary binary:
                return new BoundBinary(binary.Syntax, binary.Operator, LowerExpression(binary.Left, true), LowerExpression(binary.Right, true), binary.Type, binary.Constant);
            case BoundConversion conversion:
                return new BoundConversion(conversion.Syntax, LowerExpression(conversion.Operand, true), conversion.Type, conversion.IsExplicit, conversion.Constant);
            case BoundAssignment assignment:
                return new BoundAssignment(assignment.Syntax, assignment.Variable, LowerExpression(assignment.Value, true), assignment.IsInitialization);
            case BoundCompoundAssignment compound:
                return new BoundAssignment(compound.Syntax, compound.Variable, LowerExpression(compound.Operation, true));
            case BoundIncrement increment:
                return LowerIncrement(increment, used);
            case BoundCall call:
                return LowerCall(call);
            case BoundSequence sequence:
                return new BoundSequence(sequence.Syntax, [.. sequence.SideEffects.Select(e => LowerExpression(e, false))], LowerExpression(sequence.Value, used));
            default:
                throw new InvalidOperationException($"Cannot lower {expression.GetType().Name}.");
        }
    }

    private static BoundExpression LowerIncrement(BoundIncrement increment, bool used)
    {
        SyntaxNode syntax = increment.Syntax;
        VariableSymbol variable = increment.Variable;
        BoundExpression updated = Arithmetic(
            syntax, increment.IsIncrement ? BinaryOperator.Add : BinaryOperator.Subtract,
            new BoundVariableExpression(syntax, variable), One(syntax, variable.Type));
        var store = new BoundAssignment(syntax, variable, updated);
        if (increment.IsPrefix || !used)
        {
            return store;
        }

        // x++ as a value: the old value, kept in a temporary.
        var old = new LocalSymbol("<old>", syntax.FirstToken!.Source, syntax.Span, variable.Type, isMutable: false);
        return new BoundSequence(
            syntax,
            [new BoundAssignment(syntax, old, new BoundVariableExpression(syntax, variable), isInitialization: true), store],
            new BoundVariableExpression(syntax, old));
    }

    /// <summary>
    /// Named arguments in another order than the parameters: when evaluation order matters, each one goes to a
    /// temporary in the order written, and the call reads them in parameter order.
    /// </summary>
    private BoundExpression LowerCall(BoundCall call)
    {
        BoundExpression[] arguments = [.. call.Arguments.Select(a => LowerExpression(a, true))];
        IReadOnlyList<int> order = call.EvaluationOrder;
        if (order.Count == 0 || order.Count(i => arguments[i].HasSideEffects) == 0)
        {
            return new BoundCall(call.Syntax, call.Function, arguments, []);
        }

        var stores = new List<BoundExpression>();
        foreach (int index in order)
        {
            BoundExpression argument = arguments[index];
            var temporary = new LocalSymbol("<arg>", argument.Syntax.FirstToken!.Source, argument.Syntax.Span, argument.Type, isMutable: false);
            stores.Add(new BoundAssignment(argument.Syntax, temporary, argument, isInitialization: true));
            arguments[index] = new BoundVariableExpression(argument.Syntax, temporary);
        }

        return new BoundSequence(call.Syntax, stores, new BoundCall(call.Syntax, call.Function, arguments, []));
    }
}
