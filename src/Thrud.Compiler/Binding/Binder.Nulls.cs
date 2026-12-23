using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Null safety: <c>!</c>, <c>??</c>, <c>??=</c>, <c>let</c> in conditions, <c>let … else</c>, and narrowing, which
/// lets a local or a parameter of a nullable type be used as its non-nullable type after a check, while
/// nothing can have changed it.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>The locals and parameters known not to be null at the point being bound; null for none.</summary>
    private HashSet<VariableSymbol>? _narrowed;

    /// <summary>
    /// The locals and parameters that <c>is</c> found to be of a class, with that class's type; null for none.
    /// Apart from <see cref="_narrowed"/>, so that code without type tests copies nothing more.
    /// </summary>
    private Dictionary<VariableSymbol, TypeSymbol>? _typed;

    /// <summary>
    /// Every variable assigned so far, in order: restoring the narrowing of an outer point removes the ones
    /// assigned since, because the branch that assigned them may have run.
    /// </summary>
    private List<VariableSymbol>? _killed;

    private readonly record struct NarrowingState(HashSet<VariableSymbol>? Narrowed, Dictionary<VariableSymbol, TypeSymbol>? Typed, int Killed);

    /// <summary>The expression of the statement being bound, whose value is dropped.</summary>
    private ExpressionSyntax? _statement;

    /// <summary>
    /// A narrowed read as the variable's own nullable type: a check of it is redundant, not a mistake, since
    /// the narrowing was not written.
    /// </summary>
    private static BoundExpression Unnarrowed(BoundExpression value) =>
        value is BoundConversion { IsExplicit: false, Operand: BoundVariableExpression { Variable.Type.IsNullable: true } read } && !value.Type.IsNullable
            && value.Syntax == read.Syntax
            ? read
            : value;

    private static bool HasLet(SeparatedList<ExpressionSyntax> conditions)
    {
        for (int i = 0; i < conditions.Count; i++)
        {
            if (conditions[i] is LetConditionSyntax)
            {
                return true;
            }
        }

        return false;
    }

    private NarrowingState SaveNarrowing() => new(
        _narrowed is { Count: > 0 } set ? [.. set] : null,
        _typed is { Count: > 0 } typed ? new(typed) : null,
        _killed?.Count ?? 0);

    /// <summary>Back to a saved point, without the variables assigned since.</summary>
    private void RestoreNarrowing(NarrowingState saved)
    {
        _narrowed = saved.Narrowed is null ? null : [.. saved.Narrowed];
        _typed = saved.Typed is null ? null : new(saved.Typed);
        if (_killed is not null && (_narrowed is not null || _typed is not null))
        {
            for (int i = saved.Killed; i < _killed.Count; i++)
            {
                _narrowed?.Remove(_killed[i]);
                _typed?.Remove(_killed[i]);
            }
        }
    }

    /// <summary>Facts: a variable is not null, with its non-nullable type, or is of a class, with that class's type.</summary>
    private void AddNarrowed(List<(VariableSymbol Variable, TypeSymbol Type)>? facts)
    {
        if (facts is null)
        {
            return;
        }

        foreach ((VariableSymbol variable, TypeSymbol type) in facts)
        {
            if (type == variable.Type.NonNull)
            {
                (_narrowed ??= []).Add(variable);
            }
            else
            {
                (_typed ??= [])[variable] = type;
            }
        }
    }

    /// <summary>Forgets what is known of a variable; whether it was known.</summary>
    private bool Unnarrow(VariableSymbol variable) => (_narrowed?.Remove(variable) == true) | (_typed?.Remove(variable) == true);

    /// <summary>A variable that may now be null, or not: an assignment.</summary>
    private void Assigned(VariableSymbol variable, BoundExpression value)
    {
        if (!CanNarrowType(variable) || (!variable.Type.IsNullable && _typed?.ContainsKey(variable) != true))
        {
            // Of a non-nullable class type, only a variable that is of a known class now has that to lose.
            return;
        }

        (_killed ??= []).Add(variable);
        _typed?.Remove(variable);
        if (variable.Type.IsNullable && (value.Type.IsReference || value.Type.IsFunction) && !value.Type.IsNullable && value.Type.Special != SpecialType.Null)
        {
            (_narrowed ??= []).Add(variable);
        }
        else
        {
            _narrowed?.Remove(variable);
        }
    }

    /// <summary>
    /// A weak one never: its object can go at any call. A read gives a strong reference, which a let keeps.
    /// </summary>
    private static bool CanNarrow(VariableSymbol variable) =>
        variable is LocalSymbol { IsAddressTaken: false, IsWeak: false } or ParameterSymbol { IsByReference: false } && variable.Type.IsNullable;

    /// <summary>A new object stored only in a weak place is freed at once: a warning.</summary>
    private void WarnIfOnlyWeak(BoundExpression value, string name)
    {
        while (value is BoundConversion { Check: TypeCheck.None } conversion)
        {
            value = conversion.Operand;
        }

        if (value is BoundCall { IsConstruction: true })
        {
            Error(Codes.WeakOfNew, value.Syntax, name);
        }
    }

    /// <summary>A variable whose class <c>is</c> can narrow: of a class or interface type, nullable or not.</summary>
    private static bool CanNarrowType(VariableSymbol variable) =>
        variable is LocalSymbol { IsAddressTaken: false, IsWeak: false } or ParameterSymbol { IsByReference: false } && Conversions.ClassOf(variable.Type) is not null;

    /// <summary>The read of a variable, as the type it is known to have where it is narrowed.</summary>
    private BoundExpression ReadVariable(SyntaxNode syntax, VariableSymbol variable)
    {
        if (_enclosing is not null && IsOuter(variable))
        {
            return CaptureRead(syntax, variable);
        }

        if (variable is LocalSymbol { Box: { } box })
        {
            return BoxValue(syntax, new BoundVariableExpression(syntax, box));
        }

        if (variable is GlobalSymbol global)
        {
            NeedsActualStorage(global);
        }

        var read = new BoundVariableExpression(syntax, variable);
        if (_typed is not null && _typed.TryGetValue(variable, out TypeSymbol? type))
        {
            return new BoundConversion(syntax, read, type, isExplicit: false, null);
        }

        return _narrowed is not null && _narrowed.Contains(variable) ? Narrow(read) : read;
    }

    /// <summary>
    /// The variables that are not null when <paramref name="condition"/> is <paramref name="whenTrue"/>: those
    /// compared with null, through <c>&amp;&amp;</c>, <c>||</c> and <c>!</c>.
    /// </summary>
    private static List<(VariableSymbol Variable, TypeSymbol Type)>? Facts(BoundExpression condition, bool whenTrue, List<(VariableSymbol, TypeSymbol)>? facts = null)
    {
        switch (condition)
        {
            case BoundBinary { Operator: BinaryOperator.NotEqual or BinaryOperator.Equal } binary:
                if ((binary.Operator == BinaryOperator.NotEqual) == whenTrue && ComparedWithNull(binary) is { } variable)
                {
                    (facts ??= new(1)).Add((variable, variable.Type.NonNull));
                }

                break;
            case BoundIsPattern { Pattern: BoundTypePattern typePattern } test when whenTrue:
                // x is Enemy: x is one, while nothing assigns it. A name for it is the same object.
                if (Unnarrowed(test.Value) is BoundVariableExpression { Variable: var tested } && CanNarrowType(tested)
                    && Conversions.ClassOf(tested.Type) is { } declared && typePattern.Tested.Writable != declared.Type)
                {
                    // One that holds a struct is still of its interface: the struct is a copy, which needs a name.
                    (facts ??= new(1)).Add((tested, typePattern.Tested.Class is { Boxed: not null } ? declared.Type.As(tested.Type.View) : typePattern.Tested));
                }

                break;
            case BoundBinary { Operator: BinaryOperator.LogicalAnd } both when whenTrue:
                facts = Facts(both.Right, true, Facts(both.Left, true, facts));
                break;
            case BoundBinary { Operator: BinaryOperator.LogicalOr } either when !whenTrue:
                facts = Facts(either.Right, false, Facts(either.Left, false, facts));
                break;
            case BoundUnary { Operator: UnaryOperator.LogicalNot } negation:
                facts = Facts(negation.Operand, !whenTrue, facts);
                break;
        }

        return facts;
    }

    private static VariableSymbol? ComparedWithNull(BoundBinary binary)
    {
        static bool IsNull(BoundExpression value) => (value.Type.IsReference || value.Type.IsValueNullable || value.Type.IsNullableFunction) && value.Constant is { Bits: 0 };

        BoundExpression? other = IsNull(binary.Right) ? binary.Left : IsNull(binary.Left) ? binary.Right : null;
        return other is BoundVariableExpression { Variable: var variable } && CanNarrow(variable) ? variable : null;
    }

    /// <summary>
    /// Before a loop: the variables that it assigns are no longer narrowed, because a later iteration would see
    /// the assignment of an earlier one.
    /// </summary>
    private void ForgetAssignedIn(SyntaxNode loop)
    {
        if (_narrowed is not { Count: > 0 } && _typed is not { Count: > 0 })
        {
            return;
        }

        var stack = new Stack<SyntaxNode>();
        stack.Push(loop);
        while (stack.Count > 0)
        {
            SyntaxNode node = stack.Pop();
            if (node is AssignmentExpressionSyntax assignment && Unparenthesize(assignment.Target) is NameExpressionSyntax { Name: var name }
                && Lookup(name.ValueText) is VariableSymbol variable && Unnarrow(variable))
            {
                (_killed ??= []).Add(variable);
            }

            foreach (SyntaxElement child in node.Children)
            {
                if (child is SyntaxNode inner)
                {
                    stack.Push(inner);
                }
            }
        }
    }

    /// <summary>Whether a statement never continues to the one after it: it returns, jumps, throws or panics.</summary>
    private static bool Leaves(BoundStatement statement) => statement switch
    {
        BoundReturn or BoundGoto or BoundUnreachable or BoundThrow => true,
        BoundTry attempt => (attempt.Finally is { } cleanup && Leaves(cleanup)) || (Leaves(attempt.Body) && attempt.Catches.All(c => Leaves(c.Body))),
        BoundBlock block => block.Statements.Count > 0 && Leaves(block.Statements[^1]),
        BoundIf { Else: { } otherwise } choice => Leaves(choice.Then) && Leaves(otherwise),
        BoundExpressionStatement expression => expression.Expression.Type.Special == SpecialType.Never,
        _ => false,
    };

    // Operators.

    /// <summary><c>x!</c>: the value of a nullable as its non-nullable type, or NullReferenceException.</summary>
    private BoundExpression BindUnwrap(PostfixUnarySyntax syntax)
    {
        BoundExpression operand = Unnarrowed(BindValue(syntax.Operand, null));
        if (operand.Type.IsError)
        {
            return operand;
        }

        if (!operand.Type.IsNullable)
        {
            Error(Codes.NeverNull, syntax.Operand, operand.Type.Name, "!");
            return new BoundErrorExpression(syntax);
        }

        // An explicit conversion to the non-nullable type is the checked one.
        return new BoundConversion(syntax, operand, operand.Type.NonNull, isExplicit: true, null);
    }

    /// <summary>
    /// <c>a ?? b</c>: <c>a</c> unless it is null, then <c>b</c>, which only runs then. Of the type of <c>b</c> when
    /// that is not nullable, otherwise nullable.
    /// </summary>
    private BoundExpression BindCoalesce(BinaryExpressionSyntax syntax, TypeSymbol? target)
    {
        BoundExpression left = Unnarrowed(BindValue(syntax.Left, target?.Nullable));
        if (left.Type.IsError)
        {
            BindValue(syntax.Right, null);
            return left;
        }

        if (!left.Type.IsNullable)
        {
            Error(Codes.NeverNull, syntax.Left, left.Type.Name, "??");
            BindValue(syntax.Right, null);
            return new BoundErrorExpression(syntax);
        }

        BoundExpression right = BindValue(syntax.Right, left.Type.NonNull);
        if (right.Type.IsError)
        {
            return right;
        }

        // A read-only right side makes the result read-only.
        TypeSymbol nullable = left.Type.SeenWith(right.Type);
        TypeSymbol type = right.Type.Widens(nullable.NonNull) ? nullable.NonNull : nullable;
        right = Convert(right, type, syntax.Right, isExplicit: false);
        if (right.Type.IsError)
        {
            return right;
        }

        if (FuseNullConditional(syntax, left, right, type) is { } fused)
        {
            return fused;
        }

        (BoundExpression read, BoundExpression? store) = Once(left);
        BoundExpression value = Convert(type.IsNullable ? read : Narrow(read), type, syntax.Left, isExplicit: false);
        MarkValueBranches();
        var conditional = new BoundConditional(syntax, NotNull(syntax, read), value, right, type);
        return store is null ? conditional : new BoundSequence(syntax, [store], conditional);
    }

    /// <summary>
    /// <c>a?.b ?? c</c>, and <c>list.pop() ?? c</c>: one test instead of two. The left side gives <c>b</c> or
    /// null, so when <c>c</c> is not nullable the result is <c>b</c> where <c>a</c> is not null and <c>c</c>
    /// where it is. Statements before the test, and before <c>b</c>, stay where they are.
    /// </summary>
    private static BoundExpression? FuseNullConditional(SyntaxNode syntax, BoundExpression left, BoundExpression right, TypeSymbol type)
    {
        if (type.IsNullable)
        {
            return null;
        }

        BoundExpression inner = left switch
        {
            BoundSequence sequence => sequence.Value,
            BoundBlockExpression block => block.Value,
            _ => left,
        };
        if (inner is not BoundConditional { WhenFalse: BoundLiteral { Constant.Bits: 0 } } access)
        {
            return null;
        }

        BoundBlockExpression? taken = access.WhenTrue as BoundBlockExpression;
        if (Unwrapped(taken?.Value ?? access.WhenTrue, type) is not { } value)
        {
            return null;
        }

        BoundExpression whenTrue = taken is null ? value : new BoundBlockExpression(taken.Syntax, taken.Statements, value);
        var conditional = new BoundConditional(syntax, access.Condition, whenTrue, right, type);
        return left switch
        {
            BoundSequence sequence => new BoundSequence(syntax, sequence.SideEffects, conditional),
            BoundBlockExpression block => new BoundBlockExpression(block.Syntax, block.Statements, conditional),
            _ => conditional,
        };

        // The value, without the conversion that made it nullable.
        static BoundExpression? Unwrapped(BoundExpression some, TypeSymbol type)
        {
            BoundExpression? value = some switch
            {
                BoundAggregate { Type.IsValueNullable: true, Parts: [BoundLiteral { Constant.Bits: 1 }, var part] } => part,
                BoundConversion { IsExplicit: false, Type.IsNullable: true, Operand: var operand } when !operand.Type.IsNullable => operand,
                _ => null,
            };
            return value is not null && value.Type.Widens(type) ? value : null;
        }
    }

    /// <summary>
    /// <c>a ??= b</c>: assigns <c>b</c> only if <c>a</c> is null. The place is read twice, so its receivers
    /// must be variables or fields of them.
    /// </summary>
    private BoundExpression BindCoalesceAssignment(AssignmentExpressionSyntax syntax)
    {
        BoundExpression? place = BindAssignablePlace(syntax.Target, isIncrement: false);
        if (place is null)
        {
            BindValue(syntax.Value, null);
            return new BoundErrorExpression(syntax);
        }

        if (!place.Type.IsNullable)
        {
            Error(Codes.NeverNull, syntax.Target, place.Type.Name, "??=");
            BindValue(syntax.Value, null);
            return new BoundErrorExpression(syntax);
        }

        if (place is BoundPropertyAccess property)
        {
            return BindCoalesceProperty(syntax, property);
        }

        if (!IsStable(place))
        {
            Error(Codes.NotSupportedYet, syntax.Target, "'??=' on a place reached through a call");
            BindValue(syntax.Value, null);
            return new BoundErrorExpression(syntax);
        }

        BoundExpression value = BindConverted(syntax.Value, place.Type);
        if (value.Type.IsError)
        {
            return value;
        }

        if (place is BoundVariableExpression { Variable: var variable })
        {
            Assigned(variable, value);
        }

        MarkValueBranches();
        var test = new BoundBinary(syntax, BinaryOperator.Equal, place, new BoundLiteral(syntax, new ConstantValue(place.Type, 0)), TypeSymbol.Bool, null);
        if (syntax == _statement)
        {
            // As a statement: only the assignment, when the place is null.
            return new BoundConditional(syntax, test, new BoundAssignment(syntax, place, value), Nothing(syntax), TypeSymbol.Void);
        }

        return new BoundConditional(syntax, test, new BoundAssignment(syntax, place, value), place, place.Type);
    }

    /// <summary>
    /// <c>p ??= b</c> on a property or an indexer: its get runs once, and its set only if that gave null. The
    /// receiver and the indexes are read again for the set, so they must have no effects.
    /// </summary>
    private BoundExpression BindCoalesceProperty(AssignmentExpressionSyntax syntax, BoundPropertyAccess property)
    {
        if ((property.Receiver is { } receiver && !IsStable(receiver)) || property.Arguments.Any(a => a.Constant is null && !IsStable(a)))
        {
            Error(Codes.NotSupportedYet, syntax.Target, "'??=' on a place reached through a call");
            BindValue(syntax.Value, null);
            return new BoundErrorExpression(syntax);
        }

        BoundExpression value = BindConverted(syntax.Value, property.Type);
        if (value.Type.IsError)
        {
            return value;
        }

        (BoundExpression read, BoundExpression? store) = Once(property);
        MarkValueBranches();
        var test = new BoundBinary(syntax, BinaryOperator.Equal, read, new BoundLiteral(syntax, new ConstantValue(property.Type, 0)), TypeSymbol.Bool, null);
        if (syntax == _statement)
        {
            // As a statement: the get, then the set when it gave null.
            return new BoundConditional(syntax, new BoundSequence(syntax, [store!], test), new BoundAssignment(syntax, property, value), Nothing(syntax), TypeSymbol.Void);
        }

        var conditional = new BoundConditional(syntax, test, new BoundAssignment(syntax, property, value), read, property.Type);
        return new BoundSequence(syntax, [store!], conditional);
    }

    /// <summary>The branch of a statement that does nothing.</summary>
    private static BoundExpression Nothing(SyntaxNode syntax) => new BoundSequence(syntax, [], new BoundLiteral(syntax, ConstantValue.False));

    /// <summary>A place whose evaluation has no effects and gives the same place each time.</summary>
    private static bool IsStable(BoundExpression place) => place switch
    {
        BoundVariableExpression => true,
        BoundFieldAccess access => IsStable(access.Receiver),
        BoundConversion { Operand: var operand } => IsStable(operand),
        _ => false,
    };

    /// <summary>
    /// <c>==</c> and <c>!=</c> with a nullable value: with null, a test of the flag; otherwise null equals only
    /// null, and two values compare as their type does. Each side runs once, left first.
    /// </summary>
    private BoundExpression BindNullableEquality(SyntaxNode syntax, BinaryOperator op, SyntaxToken operatorToken, BoundExpression left, BoundExpression right)
    {
        if (left.Type.Special == SpecialType.Null || right.Type.Special == SpecialType.Null)
        {
            BoundExpression tested = left.Type.Special == SpecialType.Null ? right : left;
            return new BoundBinary(syntax, op, tested, new BoundLiteral(syntax, new ConstantValue(tested.Type, 0)), TypeSymbol.Bool, null);
        }

        TypeSymbol nullable = left.Type.IsValueNullable ? left.Type : right.Type;
        TypeSymbol underlying = nullable.Underlying!;
        bool leftNullable = left.Type.IsValueNullable, rightNullable = right.Type.IsValueNullable;
        if (leftNullable && rightNullable && !left.Type.IsSameAs(right.Type))
        {
            ReportOperandTypes(syntax, operatorToken.Text, left.Type, right.Type);
            return new BoundErrorExpression(syntax);
        }

        if (!leftNullable)
        {
            left = Convert(left, underlying, left.Syntax, isExplicit: false);
        }
        else if (!rightNullable)
        {
            right = Convert(right, underlying, right.Syntax, isExplicit: false);
        }

        if (left.Type.IsError || right.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        // A nullable side is read twice. The other is read once, after the flag decides, so it is kept first
        // when it has effects, or, on the left, when the right one has effects that could change it.
        bool keepLeft = leftNullable || left.HasSideEffects || (right.HasSideEffects && left.Constant is null);
        (BoundExpression l, BoundExpression? leftStore) = keepLeft ? Once(left) : (left, null);
        (BoundExpression r, BoundExpression? rightStore) = rightNullable || right.HasSideEffects ? Once(right) : (right, null);
        BoundExpression values = BindBinaryOperation(syntax, op, operatorToken, compound: false, leftNullable ? Narrow(l) : l, rightNullable ? Narrow(r) : r);
        if (values.Type.IsError)
        {
            return values;
        }

        bool equal = op == BinaryOperator.Equal;
        BoundExpression Has(BoundExpression side) => NotNull(syntax, side);
        BoundExpression Lacks(BoundExpression side) =>
            new BoundBinary(syntax, BinaryOperator.Equal, side, new BoundLiteral(syntax, new ConstantValue(side.Type, 0)), TypeSymbol.Bool, null);
        BoundExpression And(BoundExpression a, BoundExpression b) => new BoundBinary(syntax, BinaryOperator.LogicalAnd, a, b, TypeSymbol.Bool, null);
        BoundExpression Or(BoundExpression a, BoundExpression b) => new BoundBinary(syntax, BinaryOperator.LogicalOr, a, b, TypeSymbol.Bool, null);
        BoundExpression result;
        if (leftNullable && rightNullable)
        {
            // Equal: the flags agree, and either both are null or the values are equal.
            var flags = new BoundBinary(syntax, equal ? BinaryOperator.Equal : BinaryOperator.NotEqual, Has(l), Has(r), TypeSymbol.Bool, null);
            result = equal ? And(flags, Or(Lacks(l), values)) : Or(flags, And(Has(l), values));
        }
        else
        {
            BoundExpression side = leftNullable ? l : r;
            result = equal ? And(Has(side), values) : Or(Lacks(side), values);
        }

        BoundExpression[] stores = [.. new[] { leftStore, rightStore }.OfType<BoundExpression>()];
        return stores.Length == 0 ? result : new BoundSequence(syntax, stores, result);
    }

    // let in conditions.

    /// <summary>
    /// <c>let x = value</c> as part of a condition: true when the value is not null, and then <c>x</c> has it,
    /// as the non-nullable type, in the code that the condition guards.
    /// </summary>
    private BoundExpression BindLetCondition(LetConditionSyntax syntax)
    {
        BoundExpression value = Unnarrowed(BindValue(syntax.Value, null));
        if (syntax.Binding is not NameBindingSyntax name)
        {
            Error(Codes.NotSupportedYet, syntax.Binding, "patterns in let conditions");
            return new BoundErrorExpression(syntax);
        }

        if (value.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (!value.Type.IsNullable)
        {
            Error(Codes.NeverNull, syntax.Value, value.Type.Name, "let");
            return new BoundErrorExpression(syntax);
        }

        if (value is BoundVariableExpression { Variable: var variable } && CanNarrow(variable))
        {
            Error(Codes.LetOfNarrowable, syntax, variable.Name);
        }

        var local = new LocalSymbol(name.Name.ValueText, Source, name.Name.Span, value.Type.NonNull.ForLocal, isMutable: false);
        if (!name.Name.IsMissing)
        {
            Declare(local, name.Name);
        }

        if (value.Type.IsValueNullable || value.Type.IsNullableFunction)
        {
            // The flag is apart from the value: the local takes the value, then the flag is tested.
            (BoundExpression read, BoundExpression? kept) = Once(value);
            var assignment = new BoundAssignment(syntax, local, Narrow(read), isInitialization: true);
            return new BoundSequence(syntax, kept is null ? [assignment] : [kept, assignment], NotNull(syntax, read));
        }

        // The local takes the value whether it is null or not, then the test: one store, one jump.
        var store = new BoundAssignment(syntax, local, Narrow(value), isInitialization: true);
        return NotNull(syntax, new BoundConversion(syntax, store, value.Type, isExplicit: false, null));
    }

    /// <summary>
    /// <c>let x = value else { … }</c>: the block runs when the value is null, and must leave; after it, <c>x</c>
    /// has the value.
    /// </summary>
    private BoundStatement BindLetElse(VariableDeclarationSyntax syntax, NameBindingSyntax name, StatementSyntax elseBody)
    {
        TypeSymbol? declared = syntax.Type is { } annotation ? BindValueType(annotation.Type) : null;
        BoundExpression value = syntax.Initializer is { } initializer ? Unnarrowed(BindValue(initializer.Value, declared?.Nullable)) : new BoundErrorExpression(syntax);
        if (syntax.Initializer is null)
        {
            Error(Codes.VariableNeedsTypeOrValue, name, name.Name.ValueText);
        }
        else if (!value.Type.IsError && !value.Type.IsNullable)
        {
            Error(Codes.NeverNull, syntax.Initializer.Value, value.Type.Name, "let … else");
            value = new BoundErrorExpression(syntax);
        }

        if (declared is not null && !value.Type.IsError)
        {
            value = Convert(value, declared.Nullable, syntax.Initializer!.Value, isExplicit: false);
        }

        // The block runs where the local does not exist yet.
        BoundStatement otherwise = BindEmbedded(elseBody);
        if (!Leaves(otherwise))
        {
            Error(Codes.LetElseMustLeave, syntax.ElseKeyword!);
        }

        if (value is BoundVariableExpression { Variable: var variable } && CanNarrow(variable))
        {
            Error(Codes.LetOfNarrowable, syntax, variable.Name);
        }

        var local = new LocalSymbol(name.Name.ValueText, Source, name.Name.Span, value.Type.IsError ? TypeSymbol.Error : value.Type.NonNull.ForLocal, syntax.Keyword.Kind == SyntaxKind.VarKeyword);
        if (!name.Name.IsMissing)
        {
            Declare(local, name.Name);
        }

        if (value.Type.IsError)
        {
            return new BoundLocalDeclaration(syntax, local, null);
        }

        if (value.Type.IsValueNullable || value.Type.IsNullableFunction)
        {
            // let <value> = value; if <value> == null { … }; let x = <value>.value
            var whole = new LocalSymbol("<value>", Source, name.Name.Span, value.Type, isMutable: false);
            var held = new BoundVariableExpression(syntax, whole);
            var isNull = new BoundBinary(syntax, BinaryOperator.Equal, held, new BoundLiteral(syntax, new ConstantValue(value.Type, 0)), TypeSymbol.Bool, null);
            return new BoundBlock(syntax, [new BoundLocalDeclaration(syntax, whole, value), new BoundIf(syntax, isNull, otherwise, null), new BoundLocalDeclaration(syntax, local, Narrow(held))]);
        }

        // let x = value; if x == null { … }: the block leaves, so x is never read null.
        var declaration = new BoundLocalDeclaration(syntax, local, Narrow(value));
        var read = new BoundConversion(syntax, new BoundVariableExpression(syntax, local), value.Type, isExplicit: false, null);
        var test = new BoundBinary(syntax, BinaryOperator.Equal, read, new BoundLiteral(syntax, new ConstantValue(value.Type, 0)), TypeSymbol.Bool, null);
        return new BoundBlock(syntax, [declaration, new BoundIf(syntax, test, otherwise, null)]);
    }
}
