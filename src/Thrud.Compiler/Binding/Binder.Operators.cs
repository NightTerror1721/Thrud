using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>The operators, the increments and the conversions that types define: calls of their functions.</summary>
internal sealed partial class Binder
{
    /// <summary>The name of an implicit conversion among the choices of a generic definition, apart from a written one.</summary>
    private const string ImplicitConversion = "implicit operator T";

    /// <summary>The name of the function of a type for an operator; null for one that no type defines.</summary>
    private static string? OperatorName(BinaryOperator op) => op switch
    {
        BinaryOperator.Add => "operator +",
        BinaryOperator.Subtract => "operator -",
        BinaryOperator.Multiply => "operator *",
        BinaryOperator.Divide => "operator /",
        BinaryOperator.Remainder => "operator %",
        BinaryOperator.And => "operator &",
        BinaryOperator.Or => "operator |",
        BinaryOperator.Xor => "operator ^",
        BinaryOperator.ShiftLeft => "operator <<",
        BinaryOperator.ShiftRight => "operator >>",
        _ => null,
    };

    /// <summary>The type that may define an operator for values of this one.</summary>
    private static StructSymbol? DefinerOf(TypeSymbol type) => type.Struct ?? type.Class ?? type.Parameter?.Base;

    /// <summary>The functions of the types of the operands for an operator, by how many it takes; null for none.</summary>
    private static List<Symbol>? OperatorsOf(string name, int count, TypeSymbol left, TypeSymbol? right)
    {
        List<Symbol>? found = null;
        Add(DefinerOf(left));
        if (right is not null)
        {
            Add(DefinerOf(right));
        }

        return found;

        void Add(StructSymbol? type)
        {
            // Those of a class do not hide those of its parents, which take other types.
            for (; type is not null; type = type.Parent)
            {
                foreach (Symbol member in type.LookupOwn(name))
                {
                    if (((FunctionSymbol)member).Parameters.Count == count && found?.Contains(member) != true)
                    {
                        (found ??= []).Add(member);
                    }
                }
            }
        }
    }

    /// <summary>
    /// The call of the operator that a type defines for these operands, or null when none takes them. An instance of
    /// generic code uses those that its definition chose, and no other.
    /// </summary>
    private BoundExpression? BindOperator(SyntaxNode syntax, string name, BoundExpression left, BoundExpression? right)
    {
        if (!_owner.HasOperators)
        {
            return null;
        }

        BoundExpression[] operands = right is null ? [left] : [left, right];
        List<Symbol>? candidates;
        if (IsInstance)
        {
            candidates = Recorded(syntax, name) is { } recorded ? [recorded] : null;
        }
        else
        {
            candidates = OperatorsOf(name, operands.Length, left.Type, right?.Type);
            for (int i = (candidates?.Count ?? 0) - 1; i >= 0; i--)
            {
                // No lambda: it would allocate for every operation of the program.
                if (!Takes((FunctionSymbol)candidates![i], operands))
                {
                    candidates.RemoveAt(i);
                }
            }
        }

        return candidates is { Count: > 0 } ? BindCall(syntax, name, candidates, new ArgumentInputs(operands), receiver: null) : null;
    }

    private static bool Takes(FunctionSymbol function, BoundExpression[] operands)
    {
        for (int i = 0; i < operands.Length; i++)
        {
            if (!ConvertsImplicitly(operands[i], function.Parameters[i].Type))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The type expected of the right operand when that of the left one defines the operator for it: that of the
    /// parameter, for what needs one, such as <c>.Case</c> or a lambda, if there is only one. Otherwise, what it is
    /// expected without operators.
    /// </summary>
    private TypeSymbol? RightTarget(BinaryOperator op, BoundExpression left, ExpressionSyntax right, TypeSymbol? otherwise)
    {
        if (!_owner.HasOperators || OperatorName(op) is not { } name || OperatorsOf(name, 2, left.Type, null) is not { } defined)
        {
            return otherwise;
        }

        if (!NeedsTarget(right))
        {
            return null;
        }

        FunctionSymbol? single = null;
        foreach (Symbol member in defined)
        {
            var function = (FunctionSymbol)member;
            if (ConvertsImplicitly(left, function.Parameters[0].Type))
            {
                if (single is not null)
                {
                    return left.Type;
                }

                single = function;
            }
        }

        return single is null ? left.Type : single.Parameters[1].Type;
    }

    private static bool NeedsTarget(ExpressionSyntax syntax) =>
        IsTargetTyped(syntax) || Unparenthesize(syntax) is LambdaExpressionSyntax or CollectionExpressionSyntax or MapExpressionSyntax;

    /// <summary><c>x += y</c> with the operator of a type, already bound. Apart, so that its lambda allocates only here.</summary>
    private BoundExpression BindTypeCompound(AssignmentExpressionSyntax syntax, BinaryOperator op, BoundExpression place, BoundExpression right, BoundExpression operation)
    {
        BoundExpression updated = Convert(operation, place.Type, syntax, isExplicit: false);
        OperatorAssigns(place, updated);
        return StoreThroughView(syntax, place, (statements, element) =>
        {
            BoundExpression held = right is BoundLiteral ? right : Held(statements, right, "<right>");
            return (Convert(BindBinaryOperation(syntax, op, syntax.Operator, compound: true, element, held), place.Type, syntax, isExplicit: false), null);
        }) ?? new BoundCompoundAssignment(syntax, place, updated);
    }

    /// <summary>What an assignment with an operator that a type defines changes: what is known of the variable, and a span it may hold.</summary>
    private void OperatorAssigns(BoundExpression place, BoundExpression value)
    {
        if (place is BoundVariableExpression { Variable: var variable })
        {
            Assigned(variable, value);
        }

        CheckSpanAssignment(place, value);
    }

    /// <summary>
    /// A store into an element of a fixed array inside an item of a list or a value of a map, with a call that may
    /// make the collection grow: the call first, then the view again. Null for any other place.
    /// </summary>
    /// <param name="compute">From the element, what to store and the value of the whole.</param>
    private BoundExpression? StoreThroughView(SyntaxNode syntax, BoundExpression place, Func<List<BoundStatement>, BoundExpression, (BoundExpression Stored, BoundExpression? Result)> compute)
    {
        if (place is not BoundElementAccess { Array: BoundBlockExpression view } element || _collectionViews?.Contains(view) != true)
        {
            return null;
        }

        var statements = new List<BoundStatement>(view.Statements);
        BoundExpression index = Steady(element.Index) ? element.Index : Held(statements, element.Index, "<index>");
        var target = new BoundElementAccess(element.Syntax, view.Value, index);
        _fixedViews![view.Value] = _fixedViews[view];
        (BoundExpression stored, BoundExpression? result) = compute(statements, target);
        BoundExpression held = Held(statements, stored, "<value>");
        var store = new BoundAssignment(syntax, target, held);
        if (result is null)
        {
            return Block(syntax, statements, store);
        }

        statements.Add(new BoundExpressionStatement(syntax, store));
        return Block(syntax, statements, result);
    }

    // Increments.

    /// <summary>
    /// <c>++x</c>, <c>x++</c> and the same with <c>--</c> on a type that defines them: the form it has for that one,
    /// which changes the place, or its step. Null when it has neither.
    /// </summary>
    private BoundExpression? BindTypeIncrement(ExpressionSyntax syntax, BoundExpression place, bool isIncrement, bool isPrefix)
    {
        if (!_owner.HasOperators)
        {
            return null;
        }

        string form = isPrefix ? isIncrement ? "operator prefix ++" : "operator prefix --" : isIncrement ? "operator postfix ++" : "operator postfix --";
        FunctionSymbol? changing = IsInstance ? Recorded(syntax, form)
            : OperatorsOf(form, 1, place.Type, null)?.Find(f => ((FunctionSymbol)f).Parameters[0].Type.IsSameAs(place.Type)) as FunctionSymbol;
        if (changing is not null)
        {
            BoundExpression bound = BindCall(syntax, form, [changing], new ArgumentInputs([place], RefKind.Ref), receiver: null);
            if (bound is not BoundCall changed)
            {
                return bound;
            }

            if (place is BoundVariableExpression { Variable: var variable })
            {
                Unnarrow(variable);
            }

            bool inView = place is BoundElementAccess { Array: BoundBlockExpression };
            if (!inView && AddressablePlace(place, out _) is null)
            {
                MarkAddressTaken(place);
                return changed;
            }

            return StoreThroughView(syntax, place, (statements, element) =>
            {
                var copy = new LocalSymbol("<old>", Source, syntax.Span, element.Type, isMutable: true) { IsAddressTaken = true };
                var value = new BoundVariableExpression(syntax, copy);
                statements.Add(new BoundLocalDeclaration(syntax, copy, element));
                var call = new BoundCall(syntax, changed.Function, [new BoundReference(syntax, value, null, RefKind.Ref, copy.Type)], []);
                if (call.Type.IsVoid)
                {
                    statements.Add(new BoundExpressionStatement(syntax, call));
                    return (value, null);
                }

                return (value, Held(statements, call, "<result>"));
            }) ?? new BoundIncrement(syntax, place, isIncrement, isPrefix, step: changed.Function);
        }

        string name = isIncrement ? "operator ++" : "operator --";
        if (BindOperator(syntax, name, place, null) is not { } next)
        {
            return null;
        }

        if (next is not BoundCall step || Convert(step, place.Type, syntax, isExplicit: false) is not { Type.IsError: false } updated)
        {
            return new BoundErrorExpression(syntax);
        }

        OperatorAssigns(place, step);
        if (isPrefix || _statement == syntax)
        {
            // As x = step(x): what x++ gives is not used.
            return StoreThroughView(syntax, place, (_, element) => (BindOperator(syntax, name, element, null)!, null))
                ?? new BoundCompoundAssignment(syntax, place, updated);
        }

        return StoreThroughView(syntax, place, (statements, element) =>
        {
            BoundExpression old = Held(statements, element, "<old>");
            return (BindOperator(syntax, name, old, null)!, old);
        }) ?? new BoundIncrement(syntax, place, isIncrement, isPrefix, step: step.Function);
    }

    // Conversions.

    /// <summary>In an implicit conversion, whether what is bound is an exception to throw, which has its own warning.</summary>
    private bool _isThrown;

    /// <summary>The exception of a throw. In an implicit conversion, a warning: nothing shows it where it is used.</summary>
    private BoundExpression BindThrown(ExpressionSyntax syntax)
    {
        if (_function is not { IsImplicit: true } conversion)
        {
            return BindConverted(syntax, ExceptionClass.Type);
        }

        if (!IsInstance)
        {
            _owner.Diagnostics.Add(Codes.ImplicitThrows, Source, syntax.Span, conversion.ReturnType.Name);
        }

        _isThrown = true;
        BoundExpression exception = BindConverted(syntax, ExceptionClass.Type);
        _isThrown = false;
        return exception;
    }

    private static bool HasConversions(TypeSymbol type)
    {
        for (StructSymbol? around = DefinerOf(type); around is not null; around = around.Parent)
        {
            if (around.Definition.HasConversions)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The conversions that a type and its parents declare, whatever they take.</summary>
    private static IEnumerable<Symbol> ConversionsFrom(TypeSymbol type)
    {
        for (StructSymbol? around = DefinerOf(type); around is not null; around = around.Parent)
        {
            foreach (Symbol member in around.LookupOwn(ModuleBinder.ConversionName))
            {
                yield return member;
            }
        }
    }

    /// <summary>How a value fits the parameter of a conversion, which takes no other conversion that runs code: 2 for its own type, 0 when it does not.</summary>
    private static int FitOf(BoundExpression value, TypeSymbol parameter) =>
        value.Type.IsError || value.Type.Special == SpecialType.Null ? 0
        : value.Type.IsSameAs(parameter) ? 2
        : Conversions.IsUpcast(value.Type, parameter) || VariantTypes.ValueConverts(value.Type, parameter)
            || (value is BoundLiteral literal && Adapt(literal, parameter) is not null) ? 1 : 0;

    /// <summary>
    /// The conversion that a type declares from a value to a type: for one that is not written, only the implicit
    /// ones, whose result may then go to its nullable type, to a parent or to an interface.
    /// </summary>
    /// <param name="other">Another that is as good, which makes it ambiguous.</param>
    private static FunctionSymbol? DeclaredConversion(BoundExpression value, TypeSymbol to, bool isExplicit, out FunctionSymbol? other)
    {
        other = null;
        return !HasConversions(value.Type) && !HasConversions(to.NonNull) ? null
            : BestConversion(ConversionsFrom(value.Type).Concat(DefinerOf(to.NonNull)?.LookupOwn(ModuleBinder.ConversionName) ?? []), value, to, isExplicit, out other);
    }

    private static FunctionSymbol? BestConversion(IEnumerable<Symbol> candidates, BoundExpression value, TypeSymbol to, bool isExplicit, out FunctionSymbol? other)
    {
        other = null;
        FunctionSymbol? best = null;
        int bestFit = 0;
        foreach (Symbol member in candidates)
        {
            var function = (FunctionSymbol)member;
            if (function == best || (!isExplicit && !function.IsImplicit) || function.Parameters is not [var parameter])
            {
                continue;
            }

            TypeSymbol result = function.ReturnType;
            int given = result.IsSameAs(to) ? 1 : !isExplicit && !result.IsAggregate && !to.IsAggregate && Conversions.IsUpcast(result, to) || (to.IsNullable && result.IsSameAs(to.NonNull)) ? 0 : -1;
            int fit = FitOf(value, parameter.Type);
            if (given < 0 || fit == 0)
            {
                continue;
            }

            fit = (fit * 2) + given;
            if (fit > bestFit)
            {
                (best, bestFit, other) = (function, fit, null);
            }
            else if (fit == bestFit)
            {
                other = function;
            }
        }

        return best;
    }

    /// <summary>The value converted by what a type declares, once no conversion of the language applies; null when none does.</summary>
    private BoundExpression? ConvertDeclared(BoundExpression value, TypeSymbol type, SyntaxNode syntax, bool isExplicit)
    {
        if (!_owner.HasOperators || (!(isExplicit && _owner.HasExtensionConversions) && !HasConversions(value.Type) && !HasConversions(type.NonNull)) || Conversions.Classify(value.Type, type) != ConversionKind.None)
        {
            return null;
        }

        string name = isExplicit ? ModuleBinder.ConversionName : ImplicitConversion;
        FunctionSymbol? chosen = Recorded(syntax, name);
        if (chosen is null || FitOf(value, chosen.Parameters[0].Type) == 0)
        {
            chosen = DeclaredConversion(value, type, isExplicit, out FunctionSymbol? other);
            if (chosen is null && isExplicit && _owner.HasExtensionConversions)
            {
                // Those of extensions, once the types have none.
                chosen = BestConversion(ExtensionConversions(value.Type, type.NonNull), value, type, isExplicit, out other);
            }

            if (chosen is null)
            {
                return null;
            }

            if (other is not null)
            {
                Error(Codes.AmbiguousCall, syntax, chosen.Display, other.Display);
                return new BoundErrorExpression(syntax);
            }
        }

        return Convert(BindCall(syntax, name, [chosen], new ArgumentInputs([value]), receiver: null), type, syntax, isExplicit: false);
    }

    /// <summary>
    /// For <c>T(x)</c>, with <c>x</c> bound, the conversions to <c>T</c> that the type of <c>x</c> or <c>T</c> declare
    /// and that take it as it is. The constructors of <c>T</c> are candidates with them.
    /// </summary>
    private List<Symbol> ConversionsTo(StructSymbol type, BoundExpression value, bool deduces)
    {
        var found = new List<Symbol>();
        foreach (Symbol member in type.LookupOwn(ModuleBinder.ConversionName))
        {
            var function = (FunctionSymbol)member;
            if ((function.ReturnType.Struct ?? function.ReturnType.Class) == type && (deduces || FitOf(value, function.Parameters[0].Type) > 0))
            {
                found.Add(function);
            }
        }

        foreach (Symbol member in ConversionsFrom(value.Type))
        {
            var function = (FunctionSymbol)member;
            StructSymbol? made = function.ReturnType.Struct ?? function.ReturnType.Class;
            if ((deduces ? made?.Definition == type : made == type) && FitOf(value, function.Parameters[0].Type) > 0 && !found.Contains(function))
            {
                found.Add(function);
            }
        }

        if (found.Count == 0 && _owner.HasExtensionConversions)
        {
            // Those of extensions, once the types have none.
            foreach (Symbol member in ExtensionConversions(value.Type, type.Type))
            {
                var function = (FunctionSymbol)member;
                StructSymbol? made = function.ReturnType.Struct ?? function.ReturnType.Class;
                if ((deduces ? made?.Definition == type : made == type) && FitOf(value, function.Parameters[0].Type) > 0)
                {
                    found.Add(function);
                }
            }
        }

        return found;
    }
}
