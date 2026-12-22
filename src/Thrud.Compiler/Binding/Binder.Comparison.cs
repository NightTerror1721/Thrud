using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary><c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c> and <c>&gt;=</c> of the types that implement <c>Comparable</c>, and <c>compareTo</c> of numbers, <c>char</c> and strings.</summary>
internal sealed partial class Binder
{
    /// <summary>The types of the language that have an order, and so are arguments of <c>T: Comparable&lt;T&gt;</c>.</summary>
    internal static bool IsOrdered(TypeSymbol type) => type.IsNumeric || type == TypeSymbol.Char || type.IsString;

    /// <summary><c>a &lt; b</c> as <c>a.compareTo(b) &lt; 0</c>; null when the type of <c>a</c> has no order with that of <c>b</c>.</summary>
    private BoundExpression? BindComparison(SyntaxNode syntax, BinaryOperator op, BoundExpression left, BoundExpression right, StructSymbol comparable)
    {
        if (left.Type.IsNullable || right.Type.IsNullable || !IsComparableWith(left.Type, right, comparable))
        {
            return null;
        }

        BoundExpression receiver = Constrained(left, "compareTo");
        List<FunctionSymbol> methods = [.. (receiver.Type.Struct ?? receiver.Type.Class)!.Lookup("compareTo").OfType<FunctionSymbol>()];
        BoundExpression order = BindCall(syntax, "compareTo", methods, new ArgumentInputs([right]), receiver);
        return order.Type.IsError ? order : new BoundBinary(syntax, op, order, IntLiteral(syntax, 0), TypeSymbol.Bool, null);
    }

    private bool IsComparableWith(TypeSymbol type, BoundExpression other, StructSymbol comparable)
    {
        if (type.Parameter is { } parameter)
        {
            return (parameter.Base is { } parent && In(parent.Type)) || parameter.Interfaces.Exists(Is) || parameter.Interfaces.Exists(i => i.AllInterfaces.Any(Is));
        }

        return In(type);

        bool In(TypeSymbol known) => (known.Struct ?? known.Class) is { } structure && (Is(structure) || structure.AllInterfaces.Any(Is));
        bool Is(StructSymbol contract) => contract.Definition == comparable && ConvertsImplicitly(other, contract.Generic!.Arguments[0].As(ViewKind.Readonly));
    }

    /// <summary>
    /// <c>a.compareTo(b)</c> of two values of the language: -1, 0 or 1. A NaN is equal to another and less than any
    /// number, so that every value has a place.
    /// </summary>
    private BoundExpression BindOrder(SyntaxNode syntax, BoundExpression left, ExpressionSyntax argument)
    {
        BoundExpression right = BindConverted(argument, left.Type);
        if (right.Type.IsError)
        {
            return right;
        }

        if (left.Type.IsString)
        {
            return CallOf(syntax, IntrinsicFunctions.Compare, left, right);
        }

        MarkValueBranches();
        (BoundExpression a, BoundExpression? first) = IsStable(left) && !right.HasSideEffects ? (left, null) : Once(left);
        (BoundExpression b, BoundExpression? second) = IsStable(right) ? (right, null) : Once(right);
        BoundExpression equal = IntLiteral(syntax, 0);
        if (left.Type.IsFloat)
        {
            equal = If(Same(syntax, a, b), equal, If(Same(syntax, a, a), IntLiteral(syntax, 1), If(Same(syntax, b, b), IntLiteral(syntax, -1), equal)));
        }

        BoundExpression order = If(Is(BinaryOperator.Less), IntLiteral(syntax, -1), If(Is(BinaryOperator.Greater), IntLiteral(syntax, 1), equal));
        BoundExpression[] stores = [.. new[] { first, second }.OfType<BoundExpression>()];
        return stores.Length == 0 ? order : new BoundSequence(syntax, stores, order);

        BoundBinary Is(BinaryOperator op) => new(syntax, op, a, b, TypeSymbol.Bool, null);
        BoundConditional If(BoundExpression condition, BoundExpression then, BoundExpression otherwise) => new(syntax, condition, then, otherwise, TypeSymbol.I32);
    }
}
