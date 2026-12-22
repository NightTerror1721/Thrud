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
public sealed partial class Lowerer
{
    private readonly List<BoundStatement> _output = [];
    private readonly FunctionSymbol? _function;

    /// <summary>Whether the code may have expressions that become statements; the initializer of a module may.</summary>
    private readonly bool _mayBranch;
    private int _labels;

    /// <summary>The names of patterns that read a part of a value that cannot change, in place of a copy.</summary>
    private Dictionary<LocalSymbol, BoundExpression>? _aliases;

    /// <summary>In a lambda that captures: the local that holds its environment.</summary>
    private LocalSymbol? _environment;

    /// <summary>A captured value, read from the environment: the environment itself, or one of its fields.</summary>
    private BoundExpression Captured(BoundCapture capture)
    {
        Closure closure = capture.Lambda.Closure!;
        var environment = new BoundVariableExpression(capture.Syntax, _environment!);
        if (closure.IsDirect)
        {
            return environment;
        }

        FieldSymbol field = closure.Slots[capture.Slot].Field!;
        return new BoundFieldAccess(capture.Syntax, environment, field.Member, field, field.Name);
    }

    /// <summary>Whether a place is a field reached from a captured value, in a lambda.</summary>
    private bool HasCapture(BoundExpression place) => _environment is not null && place switch
    {
        BoundCapture => true,
        BoundFieldAccess access => HasCapture(access.Receiver),
        _ => false,
    };

    /// <summary>A place whose fields are reached from a captured value: that value read from the environment.</summary>
    private BoundExpression CapturedPlace(BoundExpression place) => !HasCapture(place) ? place : place switch
    {
        BoundCapture capture => Captured(capture),
        BoundFieldAccess access => new BoundFieldAccess(access.Syntax, CapturedPlace(access.Receiver), access.Member, access.Field, access.Name),
        _ => place,
    };

    private Lowerer(FunctionSymbol? function)
    {
        _function = function;
        _mayBranch = function?.HasValueBranches ?? true;
    }

    private bool Branches(BoundExpression expression) => _mayBranch && expression.HasBranches;

    public static LoweredFunction Lower(FunctionSymbol function, BoundBlock body)
    {
        var lowerer = new Lowerer(function);
        if (function.Closure is { } closure)
        {
            // The environment, borrowed from the call for the whole body: the captured values are read from it.
            lowerer._environment = new LocalSymbol("<environment>", function.Source!, function.Location, closure.EnvironmentType, isMutable: false);
            lowerer.NoteDeclaration(lowerer._environment);
            lowerer._output.Add(new BoundLocalDeclaration(body.Syntax, lowerer._environment, new BoundEnvironment(body.Syntax, closure.EnvironmentType)));
        }

        lowerer.LowerStatement(body);
        if (function.ConstructorThis is { } self)
        {
            lowerer._output.Add(new BoundReturn(body.Syntax, new BoundVariableExpression(body.Syntax, self)));
        }
        else if (function.ReturnType.IsVoid)
        {
            lowerer._output.Add(new BoundReturn(body.Syntax, null));
        }

        return new LoweredFunction(function, lowerer._output);
    }

    /// <summary>
    /// The initializer of a module: assigns the globals whose values are not constants, in order, then calls the
    /// static constructors of its types, in order. Null when it has nothing to do.
    /// </summary>
    public static LoweredFunction? LowerInitializer(ModuleSymbol module)
    {
        GlobalSymbol[] initialized = [.. module.Globals.Where(g => g.Initializer is { Constant: null })];
        if (initialized.Length == 0 && module.StaticConstructors.Count == 0 && module.TypeInitializers.Count == 0)
        {
            return null;
        }

        return LowerInitializer(module, initialized, module.StaticConstructors);
    }

    private static LoweredFunction LowerInitializer(ModuleSymbol module, IEnumerable<GlobalSymbol> globals, IReadOnlyList<FunctionSymbol> statics)
    {
        var lowerer = new Lowerer(null);
        SyntaxNode? last = null;
        foreach (FunctionSymbol type in module.TypeInitializers)
        {
            // Of generic types of other modules, before anything of this one can use them.
            last = module.Tree.Root;
            lowerer._output.Add(new BoundExpressionStatement(last, BoundCall.Create(last, type, [], [], null)));
        }

        foreach (GlobalSymbol global in globals)
        {
            BoundExpression value = global.Initializer!;
            lowerer._output.Add(new BoundStatementStart(global.Syntax));
            lowerer._output.Add(new BoundExpressionStatement(global.Syntax, new BoundAssignment(global.Syntax, global, lowerer.LowerExpression(value, used: true), isInitialization: true)));
            last = global.Syntax;
        }

        foreach (FunctionSymbol constructor in statics)
        {
            SyntaxNode syntax = constructor.Declaration!;
            lowerer._output.Add(new BoundStatementStart(syntax));
            lowerer._output.Add(new BoundExpressionStatement(syntax, BoundCall.Create(syntax, constructor, [], [], null)));
            last = syntax;
        }

        foreach (GlobalSymbol ready in module.Ready)
        {
            var done = new BoundLiteral(last!, new ConstantValue(TypeSymbol.Bool, 1));
            lowerer._output.Add(new BoundExpressionStatement(last!, new BoundAssignment(last!, ready, done, isInitialization: true)));
        }

        lowerer._output.Add(new BoundReturn(last!, null));
        return new LoweredFunction(null, lowerer._output);
    }

    private LabelSymbol NewLabel(string name) => new(name, _labels++);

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

        if (statement is BoundKeepAlive)
        {
            // No statement of the program: it takes no line.
            _output.Add(statement);
            return;
        }

        _output.Add(_copies == 0 ? new BoundStatementStart(statement.Syntax) : new BoundStatementStart(statement.Syntax) { IsCopy = true });
        switch (statement)
        {
            case BoundReturn returnThrough when CrossesCleanup(0):
                LowerReturnThroughCleanup(returnThrough);
                break;
            case BoundGoto jump:
                LowerJump(jump);
                break;
            case BoundTry attempt:
                LowerTry(attempt);
                break;
            case BoundThrow throwStatement:
                _output.Add(new BoundThrow(throwStatement.Syntax, LowerExpression(throwStatement.Exception, used: true), throwStatement.IsRethrow));
                break;
            case BoundExpressionStatement expression:
                LowerExpressionStatement(expression);
                break;
            case BoundLocalDeclaration { Initializer: { } branching } declaration when IsValueBranch(branching):
                // Each branch writes the local itself.
                NoteDeclaration(declaration.Local);
                _output.Add(new BoundLocalDeclaration(declaration.Syntax, declaration.Local, null));
                LowerValueBranch(branching, new BoundVariableExpression(declaration.Syntax, declaration.Local), isInitialization: true);
                break;
            case BoundLocalDeclaration declaration:
            {
                BoundExpression? value = declaration.Initializer is { } initializer ? LowerExpression(initializer, used: true) : null;
                NoteDeclaration(declaration.Local);
                _output.Add(new BoundLocalDeclaration(declaration.Syntax, declaration.Local, value));
                break;
            }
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
            case BoundReturn { Value: null } when _function?.ConstructorThis is { } self:
                _output.Add(new BoundReturn(statement.Syntax, new BoundVariableExpression(statement.Syntax, self)));
                break;
            case BoundReturn { Value: { } branching } when IsValueBranch(branching):
                // Each branch returns its own value: no temporary.
                LowerValueBranch(branching, target: null, isInitialization: false);
                break;
            case BoundMatchStatement match:
                LowerMatchStatement(match);
                break;
            case BoundReturn returnStatement:
            {
                BoundExpression? value = returnStatement.Value is { } result ? LowerExpression(result, used: true) : null;
                _output.Add(new BoundReturn(returnStatement.Syntax, value));
                break;
            }
            case BoundUnreachable:
                _output.Add(statement);
                break;
            case BoundYield yield:
                _output.Add(new BoundYield(yield.Syntax, yield.Value is { } yielded ? LowerExpression(yielded, used: true) : null));
                break;
            default:
                throw new InvalidOperationException($"Cannot lower {statement.GetType().Name}.");
        }
    }

    private void LowerExpressionStatement(BoundExpressionStatement statement)
    {
        BoundExpression expression = statement.Expression is BoundDiscard discard ? discard.Value : statement.Expression;
        if (expression is BoundThrowExpression thrown)
        {
            _output.Add(new BoundThrow(thrown.Syntax, LowerExpression(thrown.Exception, used: true), isRethrow: false));
            return;
        }

        if (expression is BoundAssignment { Value: var branching, Target: var target } && IsValueBranch(branching) && IsSimpleTarget(target))
        {
            // Each branch writes the target itself.
            LowerValueBranch(branching, target, isInitialization: false);
            return;
        }

        if (IsValueBranch(expression))
        {
            LowerValueBranch(expression, target: null, isInitialization: false, discard: true);
            return;
        }

        BoundExpression lowered = LowerExpression(expression, used: false);
        if (lowered is not (BoundVariableExpression or BoundLiteral))
        {
            _output.Add(new BoundExpressionStatement(statement.Syntax, lowered));
        }
    }

    /// <summary>A target a branch can write directly: a variable, or a field of one, which nothing in the branches can move.</summary>
    private static bool IsSimpleTarget(BoundExpression target) =>
        target is BoundVariableExpression || (target is BoundFieldAccess && !HasElement(target) && !IsOfObjectFromCode(target));

    private void LowerIf(BoundIf statement)
    {
        LabelSymbol end = NewLabel("endif");
        if (statement.Else is null)
        {
            LowerBranch(statement.Syntax, statement.Condition, end, jumpIfTrue: false);
            LowerStatement(statement.Then);
        }
        else
        {
            LabelSymbol otherwise = NewLabel("else");
            LowerBranch(statement.Syntax, statement.Condition, otherwise, jumpIfTrue: false);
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
        LabelSymbol continueLabel = LoopLabel(loop.ContinueLabel), breakLabel = LoopLabel(loop.BreakLabel);
        EnterLoop();
        _output.Add(new BoundGoto(loop.Syntax, continueLabel));
        _output.Add(new BoundLabelStatement(loop.Syntax, top));
        LowerStatement(loop.Body);
        _output.Add(new BoundLabelStatement(loop.Syntax, continueLabel));
        LowerBranch(loop.Condition.Syntax, loop.Condition, top, jumpIfTrue: true);
        _output.Add(new BoundLabelStatement(loop.Syntax, breakLabel));
        ExitLoop();
    }

    private void LowerDoWhile(BoundDoWhile loop)
    {
        LabelSymbol top = NewLabel("top");
        LabelSymbol continueLabel = LoopLabel(loop.ContinueLabel), breakLabel = LoopLabel(loop.BreakLabel);
        EnterLoop();
        _output.Add(new BoundLabelStatement(loop.Syntax, top));
        LowerStatement(loop.Body);
        _output.Add(new BoundLabelStatement(loop.Syntax, continueLabel));
        LowerBranch(loop.Condition.Syntax, loop.Condition, top, jumpIfTrue: true);
        _output.Add(new BoundLabelStatement(loop.Syntax, breakLabel));
        ExitLoop();
    }

    /// <summary>
    /// A counter. Exclusive: <c>i = start; if !(i &lt; end) goto break; top: body; continue: i += 1; if i &lt; end goto top; break:</c>.
    /// Inclusive, written so that the counter never passes the end, which may be the largest value of its type:
    /// <c>i = start; if !(i &lt;= end) goto break; goto top; next: i += 1; top: body; continue: if i &lt; end goto next; break:</c>.
    /// The end is computed once, before the loop, unless it is a <c>let</c> or a parameter, which cannot change.
    /// </summary>
    private void LowerForRange(BoundForRange loop)
    {
        SyntaxNode syntax = loop.Syntax;
        LocalSymbol counter = loop.Variable;
        TypeSymbol type = counter.Type;
        BoundExpression start = LowerExpression(loop.Start, used: true);
        BoundExpression end = LowerExpression(loop.End, used: true);
        LabelSymbol continueLabel = LoopLabel(loop.ContinueLabel), breakLabel = LoopLabel(loop.BreakLabel);
        EnterLoop();
        NoteDeclaration(counter);
        _output.Add(new BoundLocalDeclaration(syntax, counter, null));
        Assign(syntax, counter, start);
        bool steady = end is BoundVariableExpression { Variable: LocalSymbol { IsMutable: false } or ParameterSymbol { IsMutable: false, IsByReference: false } };
        if (!steady && (end.Constant is not { } constant || !HasCompareImmediate(type, constant)))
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
        _output.Add(new BoundConditionalGoto(syntax, Comparison(syntax, entry, Read(), end), breakLabel, jumpIfTrue: false));
        if (loop.IsInclusive)
        {
            LabelSymbol next = NewLabel("next");
            _output.Add(new BoundGoto(syntax, top));
            _output.Add(new BoundLabelStatement(syntax, next));
            _output.Add(new BoundExpressionStatement(syntax, Increment()));
            _output.Add(new BoundLabelStatement(syntax, top));
            LowerStatement(loop.Body);
            _output.Add(new BoundLabelStatement(syntax, continueLabel));
            _output.Add(new BoundConditionalGoto(syntax, Comparison(syntax, BinaryOperator.Less, Read(), end), next, jumpIfTrue: true));
        }
        else
        {
            _output.Add(new BoundLabelStatement(syntax, top));
            LowerStatement(loop.Body);
            _output.Add(new BoundLabelStatement(syntax, continueLabel));
            _output.Add(new BoundExpressionStatement(syntax, Increment()));
            _output.Add(new BoundConditionalGoto(syntax, Comparison(syntax, BinaryOperator.Less, Read(), end), top, jumpIfTrue: true));
        }

        _output.Add(new BoundLabelStatement(syntax, breakLabel));
        ExitLoop();
    }

    private void Assign(SyntaxNode syntax, LocalSymbol local, BoundExpression value) =>
        _output.Add(new BoundExpressionStatement(syntax, new BoundAssignment(syntax, local, value, isInitialization: true)));

    private static BoundLiteral One(SyntaxNode syntax, TypeSymbol type) => new(syntax, type.Special switch
    {
        SpecialType.F32 => ConstantValue.Single(1),
        SpecialType.F64 => ConstantValue.Double(1),
        _ => ConstantValue.Integer(type, 1),
    });

    private static BoundBinary Arithmetic(SyntaxNode syntax, BinaryOperator op, BoundExpression left, BoundExpression right, bool isChecked = false) =>
        new(syntax, op, left, right, left.Type, isChecked ? null : Fold(op, left.Type, left, right), isChecked);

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

        if (_prepared is not null && _prepared.TryGetValue(expression, out BoundExpression? prepared))
        {
            // The place of the compound assignment being lowered, its parts evaluated once.
            return prepared;
        }

        switch (expression)
        {
            case BoundVariableExpression { Variable: LocalSymbol local } when _aliases is not null && _aliases.TryGetValue(local, out BoundExpression? part):
                return part;
            case BoundLiteral none when none.Type.IsValueNullable || none.Type.IsNullableFunction:
                // null for a nullable value: zeros, the flag among them.
                return Zero(none.Syntax, none.Type);
            case BoundStringLiteral text when _loops is { Count: > 0 }:
                return HoistedString(text);
            case BoundLiteral or BoundStringLiteral or BoundVariableExpression or BoundErrorExpression or BoundNextChar or BoundFunctionPointer or BoundEnvironment or BoundYielded { Address: null }:
                return expression;
            case BoundCapture capture:
                return Captured(capture);
            case BoundElementAccess element:
            {
                // The array of a list or a map is read after the index, which may make it grow: the emitter does so,
                // without a temporary, and here an index that becomes statements.
                BoundExpression[] parts = LowerOperands([element.Array, element.Index], IsCollectionItems(element.Array) && Branches(element.Index) ? s_indexFirst : []);
                return new BoundElementAccess(element.Syntax, parts[0], parts[1]);
            }

            case BoundCheckedIndex check:
            {
                BoundExpression[] parts = LowerOperands([check.Index, check.Count], []);
                return new BoundCheckedIndex(check.Syntax, parts[0], parts[1]);
            }

            case BoundArrayLength length:
                return HoistedLength(length) ?? new BoundArrayLength(length.Syntax, LowerExpression(length.Array, true));
            case BoundNewArray array:
                return LowerNewArray(array);
            case BoundArrayLiteral literal:
                return LowerArrayLiteral(literal);
            case BoundCompoundAssignment compound when HasElement(compound.Target):
                return LowerElementCompound(compound);
            case BoundIncrement { Step: { } step } increment:
                return LowerTypeIncrement(increment, step, used);
            case BoundIncrement increment when HasElement(increment.Target):
                return LowerElementIncrement(increment, used);
            case BoundUnary unary:
                return new BoundUnary(unary.Syntax, unary.Operator, LowerExpression(unary.Operand, true), unary.Constant, unary.IsChecked);
            case BoundBinary { Operator: BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr } logical when Branches(logical.Left):
                // The left side has statements, such as the names of a pattern: jumps, and the result written on each path.
                return LowerBoolean(logical);
            case BoundBinary { Operator: BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr } logical when Branches(logical.Right):
            {
                // The right side runs only when needed, so its statements go in a branch: a && b is a ? b : false.
                bool isAnd = logical.Operator == BinaryOperator.LogicalAnd;
                var known = new BoundLiteral(logical.Syntax, ConstantValue.Boolean(!isAnd));
                return LowerExpression(isAnd
                    ? new BoundConditional(logical.Syntax, logical.Left, logical.Right, known, TypeSymbol.Bool)
                    : new BoundConditional(logical.Syntax, logical.Left, known, logical.Right, TypeSymbol.Bool), used);
            }

            case BoundBinary { Operator: BinaryOperator.Equal or BinaryOperator.NotEqual } test when NullableValueTested(test) is { } tested:
            {
                // x == null on a nullable value: its flag.
                var flag = new BoundFieldAccess(test.Syntax, LowerExpression(tested, true), tested.Type.Members[0], null, "hasValue");
                return test.Operator == BinaryOperator.NotEqual ? flag : new BoundUnary(test.Syntax, UnaryOperator.LogicalNot, flag, null);
            }

            case BoundBinary { Operator: BinaryOperator.Equal or BinaryOperator.NotEqual, Left.Type.IsFunctionValue: true } test:
                return LowerFunctionEquality(test);
            case BoundBinary binary when !Branches(binary.Right):
                return new BoundBinary(binary.Syntax, binary.Operator, LowerExpression(binary.Left, true), LowerExpression(binary.Right, true), binary.Type, binary.Constant, binary.IsChecked);
            case BoundBinary binary:
            {
                BoundExpression[] operands = LowerOperands([binary.Left, binary.Right], []);
                return new BoundBinary(binary.Syntax, binary.Operator, operands[0], operands[1], binary.Type, binary.Constant, binary.IsChecked);
            }

            case BoundConversion { IsExplicit: false, Operand.Type.IsValueNullable: true } narrowed when !narrowed.Type.IsNullable:
                // Known not to be null: the value, without its flag.
                return new BoundFieldAccess(narrowed.Syntax, LowerExpression(narrowed.Operand, true), narrowed.Operand.Type.Members[1], null, "value");
            case BoundConversion { IsSameReference: true } seen:
                // The same reference, seen through another view.
                return LowerExpression(seen.Operand, used);
            case BoundConversion { Type: { IsAggregate: true, IsFunctionValue: false }, Constant: null } variant when VariantTypes.ValueConverts(variant.Operand.Type.Released, variant.Type):
                // A readonly struct as another instance of it, or a value seen through another view: the same registers.
                return LowerExpression(variant.Operand, used);
            case BoundConversion conversion:
                return new BoundConversion(conversion.Syntax, LowerExpression(conversion.Operand, true), conversion.Type, conversion.IsExplicit, conversion.Constant, conversion.Check, conversion.IsChecked);
            case BoundTypeTest test:
                return new BoundTypeTest(test.Syntax, LowerExpression(test.Operand, true), test.Tested);
            case BoundTryValue attempt:
                return LowerTryValue(attempt);
            case BoundThrowExpression thrown:
                // No value: the code after the throw never runs, but its place still needs one of its type.
                _output.Add(new BoundThrow(thrown.Syntax, LowerExpression(thrown.Exception, used: true), isRethrow: false));
                return Zero(thrown.Syntax, thrown.Type.Special == SpecialType.Never ? TypeSymbol.I32 : thrown.Type);
            case BoundAssignment { Property: { } property } assignment:
                return LowerPropertyAssignment(assignment, property, used);
            case BoundAssignment assignment when assignment.Variable is null && IsMapStore(assignment.Target, out BoundFieldAccess mapValue, out BoundElementAccess entry, out BoundCall at):
                return LowerMapStore(assignment, mapValue, entry, at);
            case BoundAssignment assignment when assignment.Variable is null && HasElement(assignment.Target):
            {
                // The array and the index, then the value; a variable that the value may change is read first.
                var effects = new List<BoundExpression>();
                bool mayWrite = MayWrite(assignment.Value);
                BoundExpression target = mayWrite ? PrepareElement(assignment.Target, effects, mayWrite: true) : LowerPlace(assignment.Target);
                Settle(effects, assignment.Value);
                BoundExpression stored = HoistedConstant(target, LowerExpression(assignment.Value, true));
                if (mayWrite)
                {
                    stored = HeldForListItem(target, stored, effects);
                    (target, stored) = HeldForMapValue(target, stored, effects);
                }

                var store = new BoundAssignment(assignment.Syntax, target, stored, assignment.IsInitialization);
                return effects.Count == 0 ? store : new BoundSequence(assignment.Syntax, effects, store);
            }

            case BoundAssignment { Variable: null, Target: var place } assignment when HasCapture(place):
                return new BoundAssignment(assignment.Syntax, CapturedPlace(place), LowerExpression(assignment.Value, true), assignment.IsInitialization);
            case BoundAssignment { Variable: null, Target: var field } assignment when IsOfObjectFromCode(field):
            {
                // f().x = v: the object, then the value.
                var effects = new List<BoundExpression>();
                BoundExpression target = Branches(assignment.Value) ? WithObjectOnce(field, effects)! : LowerReferenced(field);
                Settle(effects, assignment.Value);
                return new BoundAssignment(assignment.Syntax, target, HoistedConstant(target, LowerExpression(assignment.Value, true)), assignment.IsInitialization);
            }

            case BoundAssignment assignment:
            {
                BoundExpression stored = LowerExpression(assignment.Value, true);
                return assignment.WithValue(assignment.Variable is null ? HoistedConstant(assignment.Target, stored)
                    : assignment.Variable is GlobalSymbol ? HoistedConstant(new BoundVariableExpression(assignment.Syntax, assignment.Variable), stored)
                    : stored);
            }
            case BoundCompoundAssignment { Target: BoundPropertyAccess property } compound:
                return LowerPropertyCompound(compound, property, used);
            case BoundCompoundAssignment compound:
            {
                var effects = new List<BoundExpression>();
                if (WithObjectOnce(compound.Target, effects, changes: Branches(compound.Operation) && MayWrite(compound.Operation)) is not { } place)
                {
                    return new BoundAssignment(compound.Syntax, CapturedPlace(compound.Target), LowerExpression(compound.Operation, true));
                }

                Settle(effects, compound.Operation);
                BoundExpression result = WithPrepared(compound.Target, place, () => LowerExpression(compound.Operation, true));
                return Sequence(compound.Syntax, effects, new BoundAssignment(compound.Syntax, place, result));
            }

            case BoundIncrement { Target: BoundPropertyAccess property } increment:
                return LowerPropertyIncrement(increment, property, used);
            case BoundIncrement increment:
                return LowerIncrement(increment, used);
            case BoundPropertyAccess property:
                return LowerPropertyRead(property);
            case BoundCall call:
                return LowerCall(call);
            case BoundYielded { Address: { } address } kept:
                return new BoundYielded(kept.Syntax, kept.Type, LowerExpression(address, true));
            case BoundStart start:
                return new BoundStart(start.Syntax, (BoundCall)LowerCall(start.Call), start.Type);
            case BoundResume resume:
                return new BoundResume(resume.Syntax, LowerExpression(resume.Generator, true));
            case BoundSequence sequence:
                return LowerSequence(sequence, used);
            case BoundFieldAccess access:
                return new BoundFieldAccess(access.Syntax, LowerExpression(access.Receiver, true), access.Member, access.Field, access.Name);
            case BoundAggregate aggregate:
                return new BoundAggregate(aggregate.Syntax, aggregate.Type, LowerOperands(aggregate.Parts, aggregate.EvaluationOrder), []);
            case BoundWith with:
                return LowerWith(with);
            case BoundConditional conditional when !used:
                // Its value is dropped: each branch only for its effects.
                LowerConditional(conditional, target: null, isInitialization: false, discard: true);
                return new BoundLiteral(conditional.Syntax, ConstantValue.False);
            case BoundConditional conditional:
                return LowerConditional(conditional, target: null, isInitialization: false, used: true)!;
            case BoundMatchExpression match:
                return LowerMatchExpression(match, target: null, isInitialization: false, used: true, discard: false)!;
            case BoundIsPattern isPattern:
                return LowerIs(isPattern);
            case BoundBlockExpression block:
                foreach (BoundStatement statement in block.Statements)
                {
                    LowerStatement(statement);
                }

                return LowerExpression(block.Value, used);
            case BoundReference reference:
                if (reference.Declared is { } declared)
                {
                    // out let x: the local is declared where the call is.
                    _output.Add(new BoundLocalDeclaration(reference.Syntax, declared, null));
                }

                return reference.Value is { } value ? new BoundReference(reference.Syntax, null, LowerExpression(value, true), reference.Kind, reference.Type)
                    : reference.Place is null or BoundVariableExpression ? reference
                    : new BoundReference(reference.Syntax, LowerReferenced(reference.Place), null, reference.Kind, reference.Type, reference.Declared);
            case BoundDeconstruction deconstruction:
                return new BoundDeconstruction(deconstruction.Syntax, deconstruction.Target, LowerExpression(deconstruction.Value, true), deconstruction.IsInitialization);
            default:
                throw new InvalidOperationException($"Cannot lower {expression.GetType().Name}.");
        }
    }

    private BoundExpression LowerSequence(BoundSequence sequence, bool used)
    {
        if (Branches(sequence))
        {
            // Statements of a part come after the side effects before it, so those become statements first.
            foreach (BoundExpression effect in sequence.SideEffects)
            {
                _output.Add(new BoundExpressionStatement(effect.Syntax, LowerExpression(effect, false)));
            }

            return LowerExpression(sequence.Value, used);
        }

        return new BoundSequence(sequence.Syntax, [.. sequence.SideEffects.Select(e => LowerExpression(e, false))], LowerExpression(sequence.Value, used));
    }

    /// <summary>
    /// Lowers operands that the source evaluates in <paramref name="order"/> (empty: in their order). An operand
    /// evaluated before one that becomes statements, or before another when the order is not theirs, is kept in
    /// a temporary when its value could change in between.
    /// </summary>
    private BoundExpression[] LowerOperands(IReadOnlyList<BoundExpression> operands, IReadOnlyList<int> order)
    {
        var lowered = new BoundExpression[operands.Count];
        int count = operands.Count;
        bool reordered = order.Count > 0;
        int lastBranch = -1;
        for (int q = 0; q < count; q++)
        {
            if (Branches(operands[reordered ? order[q] : q]))
            {
                lastBranch = q;
            }
        }

        // Without reordering and without branches, nothing moves.
        if (!reordered && lastBranch < 0)
        {
            for (int i = 0; i < count; i++)
            {
                lowered[i] = LowerExpression(operands[i], true);
            }

            return lowered;
        }

        bool reorderMatters = BoundExpression.Reorders(operands, order);
        for (int q = 0; q < count; q++)
        {
            int index = reordered ? order[q] : q;
            BoundExpression value = LowerExpression(operands[index], true);
            bool keep = (reorderMatters && (value.HasSideEffects || (LaterMayWrite(operands, order, q) && value is not BoundLiteral))) || (q < lastBranch && !IsStable(value, operands, order, q));
            lowered[index] = !keep ? value : value is BoundReference reference ? HeldReference(reference) : Spill(value);
        }

        for (int i = 0; i < count; i++)
        {
            // Operands left out of the order (defaults) are lowered in place.
            lowered[i] ??= LowerExpression(operands[i], true);
        }

        return lowered;
    }

    /// <summary>A literal, or a variable that nothing evaluated after it can change.</summary>
    private static bool IsStable(BoundExpression value, IReadOnlyList<BoundExpression> operands, IReadOnlyList<int> order, int position)
    {
        if (value is BoundLiteral)
        {
            return true;
        }

        if (value is not BoundVariableExpression)
        {
            return false;
        }

        return !LaterMayWrite(operands, order, position);
    }

    private static bool LaterMayWrite(IReadOnlyList<BoundExpression> operands, IReadOnlyList<int> order, int position)
    {
        for (int q = position + 1; q < operands.Count; q++)
        {
            if (MayWrite(operands[order.Count > 0 ? order[q] : q]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether evaluating it may assign a variable: an assignment, an increment or a call.</summary>
    private static bool MayWrite(BoundExpression expression) => expression switch
    {
        // An intrinsic that stores no references, such as finding a key, changes no variable and no collection.
        BoundCall { Function: { FunctionKind: FunctionKind.Intrinsic or FunctionKind.Inline, WritesReferences: false }, Receiver: null } call => call.Arguments.Any(MayWrite),
        BoundAssignment or BoundCompoundAssignment or BoundIncrement or BoundCall or BoundDeconstruction or BoundReference => true,
        BoundLiteral or BoundStringLiteral or BoundVariableExpression or BoundErrorExpression or BoundFunctionPointer or BoundCapture or BoundEnvironment => false,
        BoundUnary unary => MayWrite(unary.Operand),
        BoundTypeTest test => MayWrite(test.Operand),
        BoundBinary binary => MayWrite(binary.Left) || MayWrite(binary.Right),
        BoundConversion conversion => MayWrite(conversion.Operand),
        BoundFieldAccess access => MayWrite(access.Receiver),
        BoundElementAccess element => MayWrite(element.Array) || MayWrite(element.Index),
        BoundArrayLength length => MayWrite(length.Array),
        BoundCheckedIndex check => MayWrite(check.Index) || MayWrite(check.Count),
        BoundAggregate aggregate => aggregate.Parts.Any(MayWrite),
        BoundIsPattern isPattern => isPattern.Pattern.HasBindings || MayWrite(isPattern.Value) || PatternMayWrite(isPattern.Pattern),
        _ => true,
    };

    /// <summary>
    /// <c>f == g</c> on function values: the same function and the same environment. Against null, only the
    /// function is tested: a null value has none.
    /// </summary>
    private BoundExpression LowerFunctionEquality(BoundBinary test)
    {
        bool equal = test.Operator == BinaryOperator.Equal;
        SyntaxNode syntax = test.Syntax;
        BoundExpression? tested = test.Right is BoundLiteral { Constant.Bits: 0 } ? test.Left : test.Left is BoundLiteral { Constant.Bits: 0 } ? test.Right : null;
        if (tested is not null)
        {
            BoundExpression function = Part(LowerExpression(tested, true), 0);
            return new BoundBinary(syntax, test.Operator, function, new BoundLiteral(syntax, new ConstantValue(TypeSymbol.FunctionPointer, 0)), TypeSymbol.Bool, null);
        }

        BoundExpression[] operands = LowerOperands([test.Left, test.Right], []);
        BoundExpression left = operands[0] is BoundVariableExpression ? operands[0] : Spill(operands[0]);
        BoundExpression right = operands[1] is BoundVariableExpression ? operands[1] : Spill(operands[1]);
        var functions = new BoundBinary(syntax, test.Operator, Part(left, 0), Part(right, 0), TypeSymbol.Bool, null);
        var environments = new BoundBinary(syntax, test.Operator, Part(left, 1), Part(right, 1), TypeSymbol.Bool, null);
        return new BoundBinary(syntax, equal ? BinaryOperator.LogicalAnd : BinaryOperator.LogicalOr, functions, environments, TypeSymbol.Bool, null);

        static BoundExpression Part(BoundExpression value, int index) =>
            new BoundFieldAccess(value.Syntax, value, value.Type.Members[index], null, index == 0 ? "function" : "environment");
    }

    /// <summary>The nullable value that a comparison with null tests, or null for any other comparison.</summary>
    private static BoundExpression? NullableValueTested(BoundBinary test) =>
        test.Left.Type.IsValueNullable && test.Right is BoundLiteral { Type.IsValueNullable: true } ? test.Left
        : test.Right.Type.IsValueNullable && test.Left is BoundLiteral { Type.IsValueNullable: true } ? test.Right
        : null;

    /// <summary>A value of zeros: null for a nullable value, and each part of it.</summary>
    private static BoundExpression Zero(SyntaxNode syntax, TypeSymbol type) =>
        type.IsAggregate
            ? new BoundAggregate(syntax, type, [.. type.Members.Select(m => Zero(syntax, m.Type))], [])
            : new BoundLiteral(syntax, new ConstantValue(type, 0));

    /// <summary>Computes a value now, into a temporary, and gives the read of it.</summary>
    private BoundExpression Spill(BoundExpression value)
    {
        var temporary = new LocalSymbol("<tmp>", value.Syntax.FirstToken!.Source, value.Syntax.Span, value.Type, isMutable: false);
        _output.Add(new BoundExpressionStatement(value.Syntax, new BoundAssignment(value.Syntax, temporary, value, isInitialization: true)));
        return new BoundVariableExpression(value.Syntax, temporary);
    }

    /// <summary>A place that is pointed to, with its parts lowered: a variable stays one, even if its value is known.</summary>
    private BoundExpression LowerReferenced(BoundExpression place) => place switch
    {
        BoundVariableExpression => place,
        BoundFieldAccess { Receiver.Type.IsReference: false } access => new BoundFieldAccess(access.Syntax, LowerReferenced(access.Receiver), access.Member, access.Field, access.Name),
        _ => LowerPlace(place),
    };

    /// <summary>
    /// A lowered reference whose place stays the same while what follows runs: the object, or the array and the
    /// index, in temporaries. A variable is always in the same place. A value is copied.
    /// </summary>
    private BoundReference HeldReference(BoundReference reference)
    {
        return new BoundReference(
            reference.Syntax, reference.Place is { } place ? HeldPlace(place) : null, reference.Value is { } value ? Kept(value) : null, reference.Kind, reference.Type, reference.Declared);
    }

    private BoundExpression HeldPlace(BoundExpression place)
    {
        switch (place)
        {
            case BoundFieldAccess { Receiver.Type.IsReference: false } access:
                return new BoundFieldAccess(access.Syntax, HeldPlace(access.Receiver), access.Member, access.Field, access.Name);
            case BoundFieldAccess access:
                return new BoundFieldAccess(access.Syntax, Kept(access.Receiver), access.Member, access.Field, access.Name);
            case BoundElementAccess { IndexFirst: true } item:
            {
                BoundExpression index = Kept(item.Index);
                return new BoundElementAccess(item.Syntax, Kept(item.Array), index);
            }

            case BoundElementAccess element:
                return new BoundElementAccess(element.Syntax, Kept(element.Array), Kept(element.Index));
            default:
                return place;
        }
    }

    private BoundExpression Kept(BoundExpression value) => value is BoundLiteral ? value : Spill(value);

    private BoundExpression LowerIncrement(BoundIncrement increment, bool used)
    {
        SyntaxNode syntax = increment.Syntax;
        var effects = new List<BoundExpression>();
        BoundExpression target = WithObjectOnce(increment.Target, effects) ?? CapturedPlace(increment.Target);
        BoundExpression updated = Arithmetic(
            syntax, increment.IsIncrement ? BinaryOperator.Add : BinaryOperator.Subtract,
            target, One(syntax, target.Type), increment.IsChecked);
        var store = new BoundAssignment(syntax, target, updated);
        if (increment.IsPrefix || !used)
        {
            return effects.Count == 0 ? store : new BoundSequence(syntax, effects, store);
        }

        // x++ as a value: the old value, kept in a temporary.
        var old = new LocalSymbol("<old>", syntax.FirstToken!.Source, syntax.Span, target.Type, isMutable: false);
        return new BoundSequence(
            syntax,
            [.. effects, new BoundAssignment(syntax, old, target, isInitialization: true), store],
            new BoundVariableExpression(syntax, old));
    }

    /// <summary>
    /// Before lowering a value that becomes statements, what comes before it becomes statements too, so that it
    /// still runs first.
    /// </summary>
    private void Settle(List<BoundExpression> effects, BoundExpression value)
    {
        if (effects.Count > 0 && Branches(value))
        {
            Flush(effects);
        }
    }

    private void Flush(List<BoundExpression> effects)
    {
        foreach (BoundExpression effect in effects)
        {
            _output.Add(new BoundExpressionStatement(effect.Syntax, effect));
        }

        effects.Clear();
    }

    /// <summary>Whether a place is a field of an object that code gives, such as a call.</summary>
    private static bool IsOfObjectFromCode(BoundExpression place) =>
        place is BoundFieldAccess access && (access.Receiver.Type.IsReference ? access.Receiver.HasSideEffects : IsOfObjectFromCode(access.Receiver));

    /// <summary>
    /// For a place that is read and then written, a field of an object that code gives, <c>f().x += 1</c>: the same
    /// field of a temporary that <paramref name="effects"/> assigns, so that the code runs once. Null for any other.
    /// </summary>
    /// <param name="changes">Whether statements that run between the two may put another object where this one is.</param>
    private BoundExpression? WithObjectOnce(BoundExpression place, List<BoundExpression> effects, bool changes = false)
    {
        if (place is not BoundFieldAccess access)
        {
            return null;
        }

        BoundExpression? receiver;
        if (!access.Receiver.Type.IsReference)
        {
            receiver = WithObjectOnce(access.Receiver, effects, changes);
        }
        else if (!access.Receiver.HasSideEffects && (!changes || IsRereadable(access.Receiver, mayWrite: true)))
        {
            receiver = null;
        }
        else
        {
            var held = new LocalSymbol("<object>", place.Syntax.FirstToken!.Source, access.Receiver.Syntax.Span, access.Receiver.Type, isMutable: false);
            effects.Add(new BoundAssignment(place.Syntax, held, LowerExpression(access.Receiver, true), isInitialization: true));
            receiver = new BoundVariableExpression(place.Syntax, held);
        }

        return receiver is null ? null : new BoundFieldAccess(access.Syntax, receiver, access.Member, access.Field, access.Name);
    }

    /// <summary>
    /// An increment that a type defines, when it is not a plain call or <c>x = step(x)</c>: <c>x++</c> with the step,
    /// whose value is the old one, or a form that changes a copy of a place that has no address, which goes back.
    /// </summary>
    private BoundExpression LowerTypeIncrement(BoundIncrement increment, FunctionSymbol step, bool used)
    {
        SyntaxNode syntax = increment.Syntax;
        var effects = new List<BoundExpression>();
        BoundPropertyAccess? property = increment.Target is BoundPropertyAccess access ? Prepare(access, effects) : null;
        bool hasElement = property is null && HasElement(increment.Target);
        BoundExpression place = property ?? (hasElement ? PrepareElement(increment.Target, effects, mayWrite: true) : WithObjectOnce(increment.Target, effects) ?? CapturedPlace(increment.Target));
        ParameterSymbol parameter = step.Parameters[0];
        bool changes = parameter.RefKind == RefKind.Ref;
        LocalSymbol old = Temporary("<old>", increment.Target.Type, property is null ? place : Get(property));
        old.IsAddressTaken = changes;
        var oldValue = new BoundVariableExpression(syntax, old);
        BoundExpression argument = parameter.RefKind == RefKind.None ? oldValue
            : new BoundReference(syntax, changes ? oldValue : null, changes ? null : oldValue, parameter.RefKind, parameter.Type);
        BoundExpression value = new BoundCall(syntax, step, [argument], []);
        BoundExpression? result = used ? oldValue : null;
        if (changes)
        {
            result = null;
            if (used && !value.Type.IsVoid)
            {
                result = new BoundVariableExpression(syntax, Temporary("<result>", value.Type, value));
            }
            else
            {
                effects.Add(value);
            }

            value = oldValue;
        }

        if (hasElement)
        {
            value = HeldForListItem(place, value, effects);
            (place, value) = HeldForMapValue(place, value, effects);
        }

        BoundExpression store = property is null ? new BoundAssignment(syntax, place, value) : Set(property, value);
        if (result is null)
        {
            return new BoundSequence(syntax, effects, store);
        }

        effects.Add(store);
        return new BoundSequence(syntax, effects, result);

        LocalSymbol Temporary(string name, TypeSymbol type, BoundExpression initial)
        {
            var made = new LocalSymbol(name, syntax.FirstToken!.Source, syntax.Span, type, isMutable: false);
            effects.Add(new BoundAssignment(syntax, made, initial, isInitialization: true));
            return made;
        }
    }

    /// <summary>
    /// Named arguments in another order than the parameters: when evaluation order matters, each one goes to a
    /// temporary in the order written, and the call reads them in parameter order.
    /// </summary>
    private BoundExpression LowerCall(BoundCall call)
    {
        if (call.Function.Replacement is { } intrinsic)
        {
            // Without strings, the identity of the two objects: one instruction.
            return LowerExpression(
                intrinsic == IntrinsicFunctions.ObjectEquals && Conversions.IsObject(call.Arguments[0].Type) && Conversions.IsObject(call.Arguments[1].Type)
                    ? new BoundBinary(call.Syntax, BinaryOperator.Equal, call.Arguments[0], call.Arguments[1], TypeSymbol.Bool, null)
                    : new BoundCall(call.Syntax, intrinsic, call.Arguments, []),
                used: true);
        }

        BoundExpression? receiver = call.Receiver;
        bool moves = receiver is not null && (call.Arguments.Any(Branches) || BoundExpression.Reorders(call.Arguments, call.EvaluationOrder));
        List<BoundExpression>? effects = null;
        if (receiver is not null && call.Function.ChangesThis)
        {
            // The receiver is the place the call stores back: it stays a place, whose parts run before the arguments.
            bool holds = moves ? receiver.HasSideEffects : HasElement(receiver) && call.Arguments.Any(MayWrite);
            receiver = LowerPlace(receiver);
            if (holds)
            {
                receiver = HoldPlace(receiver, effects = []);
                if (moves)
                {
                    Flush(effects);
                }
            }
        }
        else if (receiver is not null)
        {
            receiver = moves && !(receiver is BoundVariableExpression or BoundLiteral) && !Branches(receiver)
                ? Spill(LowerExpression(receiver, true))
                : LowerExpression(receiver, true);
        }

        BoundExpression[] arguments = LowerOperands(call.Arguments, call.EvaluationOrder);
        if (effects is not null)
        {
            HoldForItem(receiver!, arguments, effects);
            return Sequence(call.Syntax, effects, call is BoundDirectCall
                ? new BoundDirectCall(call.Syntax, call.Function, arguments, [], receiver!)
                : BoundCall.Create(call.Syntax, call.Function, arguments, [], receiver));
        }

        if (call is BoundValueCall { KeepsCallee: true } && receiver is BoundElementAccess)
        {
            return new BoundValueCall(call.Syntax, call.Function, arguments, [], receiver) { KeepsCallee = true };
        }

        return call is BoundDirectCall
            ? new BoundDirectCall(call.Syntax, call.Function, arguments, [], receiver!)
            : receiver is null
                ? new BoundCall(call.Syntax, call.Function, arguments, [], call.Type) // Keeps the type that the call was given, as for spans.
                : BoundCall.Create(call.Syntax, call.Function, arguments, [], receiver);
    }

    private BoundExpression LowerPlace(BoundExpression place) => place switch
    {
        BoundElementAccess element => LowerExpression(element, true),
        BoundFieldAccess access => new BoundFieldAccess(access.Syntax, LowerPlace(access.Receiver), access.Member, access.Field, access.Name),
        _ => LowerExpression(place, true),
    };

    /// <summary><c>v with { x: e }</c>: a copy in a temporary, then a store of each change, in the order written.</summary>
    private BoundExpression LowerWith(BoundWith with)
    {
        SyntaxNode syntax = with.Syntax;
        var copy = new LocalSymbol("<with>", syntax.FirstToken!.Source, syntax.Span, with.Type, isMutable: true);
        var effects = new List<BoundExpression> { new BoundAssignment(syntax, copy, with.Value, isInitialization: true) };
        foreach ((int part, BoundExpression value) in with.Changes)
        {
            Member member = with.Type.Members[part];
            var field = new BoundFieldAccess(value.Syntax, new BoundVariableExpression(syntax, copy), member, with.Type.Struct?.Fields[part], "");
            effects.Add(new BoundAssignment(value.Syntax, field, value, isInitialization: true));
        }

        return LowerSequence(new BoundSequence(syntax, effects, new BoundVariableExpression(syntax, copy)), used: true);
    }

    /// <summary>A branch with nothing to run when its value is dropped: a constant.</summary>
    private static bool IsNothing(BoundExpression value) => value is BoundLiteral or BoundSequence { SideEffects.Count: 0, Value: BoundLiteral };

    /// <summary>
    /// <c>if c { a } else { b }</c> as jumps. Each branch writes <paramref name="target"/>; with none, a
    /// temporary whose read is the result, or, at a return, each branch returns its value.
    /// </summary>
    private BoundExpression? LowerConditional(BoundConditional conditional, BoundExpression? target, bool isInitialization, bool used = false, bool discard = false)
    {
        SyntaxNode syntax = conditional.Syntax;
        bool returns = target is null && !used && !discard;
        if (target is null && used)
        {
            var temporary = new LocalSymbol("<if>", syntax.FirstToken!.Source, syntax.Span, conditional.Type, isMutable: false);
            target = new BoundVariableExpression(syntax, temporary);
            isInitialization = true;
        }

        LabelSymbol end;
        if (discard && IsNothing(conditional.WhenFalse))
        {
            // if c { a }: no else to jump over.
            end = NewLabel("endif");
            LowerBranch(syntax, conditional.Condition, end, jumpIfTrue: false);
            Branch(conditional.WhenTrue);
            _output.Add(new BoundLabelStatement(syntax, end));
            return null;
        }

        LabelSymbol otherwise = NewLabel("else");
        end = NewLabel("endif");
        LowerBranch(syntax, conditional.Condition, otherwise, jumpIfTrue: false);
        Branch(conditional.WhenTrue);
        if (!returns)
        {
            _output.Add(new BoundGoto(syntax, end));
        }

        _output.Add(new BoundLabelStatement(syntax, otherwise));
        Branch(conditional.WhenFalse);
        _output.Add(new BoundLabelStatement(syntax, end));
        return target;

        void Branch(BoundExpression value)
        {
            if (returns)
            {
                LowerStatement(new BoundReturn(value.Syntax, value));
            }
            else if (discard)
            {
                if (!IsNothing(value))
                {
                    LowerExpressionStatement(new BoundExpressionStatement(value.Syntax, value));
                }
            }
            else if (IsValueBranch(value))
            {
                LowerValueBranch(value, target, isInitialization);
            }
            else
            {
                _output.Add(new BoundExpressionStatement(value.Syntax, new BoundAssignment(value.Syntax, target!, LowerExpression(value, true), isInitialization)));
            }
        }
    }
}
