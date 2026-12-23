using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

internal sealed partial class Binder
{
    /// <summary>
    /// <c>freeze(x)</c>: a value that no one can change, with the same contents. What is a constant already, or holds
    /// nothing that changes, is itself; an object goes to the runtime, which copies it unless no one else has it.
    /// </summary>
    private BoundExpression BindFreeze(InvocationSyntax syntax, IReadOnlyList<ArgumentSyntax> arguments, TypeSymbol? target)
    {
        if (!PlainArguments(arguments, 1))
        {
            BindArgumentsForErrors(syntax.Arguments);
            Error(Codes.ArgumentCount, syntax, "freeze", 1, arguments.Count);
            return new BoundErrorExpression(syntax);
        }

        BoundExpression value = BindValue((ExpressionSyntax)arguments[0].Value, target?.As(ViewKind.Const));
        TypeSymbol type = value.Type, plain = type.NonNull;
        if (type.IsError)
        {
            return value;
        }

        if (HoldsSpan(type) || plain.IsGenerator || plain.IsCoroutine)
        {
            Error(Codes.CannotFreeze, syntax, plain.IsGenerator ? "generator" : plain.IsCoroutine ? "coroutine" : $"value of type {type.Name}");
            return new BoundErrorExpression(syntax);
        }

        TypeSymbol frozen = type.As(ViewKind.Const);
        if (frozen == type)
        {
            return value;
        }

        if (type.IsReference || type.HasParameter() && !type.IsAggregate)
        {
            return Frozen(value, frozen);
        }

        if (!type.HasReferences && !type.HasParameter())
        {
            return Seen(value, frozen);
        }

        // The references of a value are frozen together, in an array of one item, so that what they share is still shared.
        BoundExpression whole = Frozen(new BoundArrayLiteral(syntax, type.ArrayOf, 1, [(0, value)]), type.ArrayOf.As(ViewKind.Const));
        return Seen(new BoundElementAccess(syntax, whole, IntLiteral(syntax, 0)), frozen);

        BoundExpression Frozen(BoundExpression from, TypeSymbol to) =>
            new BoundCall(syntax, IntrinsicFunctions.Freeze, [from, False(syntax)], [], to);
    }
}
