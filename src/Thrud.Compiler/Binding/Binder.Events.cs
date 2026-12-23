using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Events. The subscribers are an array of function values, null without any. <c>+=</c> and <c>-=</c> call a
/// function of the event that makes a new array, so a raise, which walks the array it read with a loop of
/// <c>CallFunc</c>, sees the subscribers it started with: changes during it count from the next one.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>The storage of an event: the field of its object, or its global.</summary>
    private static BoundExpression EventStorage(SyntaxNode syntax, EventSymbol symbol, BoundExpression? receiver) =>
        symbol.Field is { } field
            ? new BoundFieldAccess(syntax, receiver!, field.Member, field, field.Name)
            : new BoundVariableExpression(syntax, symbol.Global!);

    /// <summary>
    /// The body of <c>&lt;add e&gt;</c>, which copies the subscribers to an array one longer with the new one at
    /// the end, or of <c>&lt;remove e&gt;</c>, which finds the last one equal to the one given and copies the
    /// rest to an array one shorter, or leaves null when none is left.
    /// </summary>
    private BoundBlock BindEventFunction(FunctionSymbol function)
    {
        EventSymbol symbol = function.Event!;
        SyntaxNode syntax = symbol.Declaration;
        BoundExpression? receiver = function.This is { } self ? new BoundVariableExpression(syntax, self) : null;
        TypeSymbol array = symbol.Handler.ArrayOf;
        TypeSymbol stored = array.Nullable;
        var handler = new BoundVariableExpression(syntax, function.Parameters[0]);
        var statements = new List<BoundStatement>();
        if (symbol.Global is { } storage)
        {
            NeedsActualStorage(storage);
        }

        BoundExpression old = Held(statements, EventStorage(syntax, symbol, receiver), "<old>");
        if (!function.Removes)
        {
            var countLocal = new LocalSymbol("<n>", Source, syntax.Span, TypeSymbol.I32, isMutable: true);
            statements.Add(new BoundLocalDeclaration(syntax, countLocal, IntLiteral(syntax, 0)));
            var count = new BoundVariableExpression(syntax, countLocal);
            statements.Add(new BoundIf(syntax, NotNull(syntax, old), Statement(new BoundAssignment(syntax, count, new BoundArrayLength(syntax, Narrow(old)))), null));
            BoundExpression made = Held(statements, new BoundNewArray(syntax, array, Plus(syntax, count, 1)), "<new>");
            statements.Add(new BoundIf(syntax, NotNull(syntax, old), Statement(CallOf(syntax, IntrinsicFunctions.ArrayCopy, Narrow(old), IntLiteral(syntax, 0), made, IntLiteral(syntax, 0), count)), null));
            statements.Add(Statement(new BoundAssignment(syntax, new BoundElementAccess(syntax, made, count), handler)));
            statements.Add(Statement(new BoundAssignment(syntax, EventStorage(syntax, symbol, receiver), Convert(made, stored, syntax, isExplicit: false))));
            return new BoundBlock(syntax, statements);
        }

        // From the last: the one that joined last leaves first.
        var inside = new List<BoundStatement>();
        BoundExpression items = Narrow(old);
        BoundExpression left = Held(inside, Plus(syntax, new BoundArrayLength(syntax, items), -1), "<left>");
        var indexLocal = new LocalSymbol("<i>", Source, syntax.Span, TypeSymbol.I32, isMutable: true);
        inside.Add(new BoundLocalDeclaration(syntax, indexLocal, left));
        var index = new BoundVariableExpression(syntax, indexLocal);

        var copy = new List<BoundStatement>();
        BoundExpression made2 = Held(copy, new BoundNewArray(syntax, array, left), "<new>");
        copy.Add(Statement(CallOf(syntax, IntrinsicFunctions.ArrayCopy, items, IntLiteral(syntax, 0), made2, IntLiteral(syntax, 0), index)));
        var after = new BoundBinary(syntax, BinaryOperator.Subtract, left, index, TypeSymbol.I32, null);
        copy.Add(Statement(CallOf(syntax, IntrinsicFunctions.ArrayCopy, items, Plus(syntax, index, 1), made2, index, after)));
        copy.Add(Statement(new BoundAssignment(syntax, EventStorage(syntax, symbol, receiver), Convert(made2, stored, syntax, isExplicit: false))));
        BoundStatement empty = Statement(new BoundAssignment(syntax, EventStorage(syntax, symbol, receiver), ZeroOf(stored, syntax)));
        var found = new BoundBlock(syntax,
        [
            new BoundIf(syntax, IsZero(syntax, left), empty, new BoundBlock(syntax, copy)),
            new BoundReturn(syntax, null),
        ]);
        var equal = new BoundBinary(syntax, BinaryOperator.Equal, new BoundElementAccess(syntax, items, index), handler, TypeSymbol.Bool, null);
        var step = Statement(new BoundAssignment(syntax, index, Plus(syntax, index, -1)));
        var positive = new BoundBinary(syntax, BinaryOperator.GreaterOrEqual, index, IntLiteral(syntax, 0), TypeSymbol.Bool, null);
        inside.Add(new BoundWhile(syntax, positive, new BoundBlock(syntax, [new BoundIf(syntax, equal, found, null), step]), new LabelSymbol("break", 0), new LabelSymbol("continue", 0)));
        statements.Add(new BoundIf(syntax, NotNull(syntax, old), new BoundBlock(syntax, inside), null));
        return new BoundBlock(syntax, statements);
    }

    /// <summary>
    /// <c>damaged(a, b)</c> inside the declaring type: the arguments, evaluated even without subscribers, then
    /// <c>let s = storage; if s != null { for i in 0..s.length { s[i](a, b) } }</c>.
    /// </summary>
    private BoundExpression BindRaise(InvocationSyntax syntax, EventSymbol symbol, BoundExpression? receiver)
    {
        IReadOnlyList<ArgumentSyntax> arguments = syntax.Arguments.Arguments.Items;
        if (receiver is { Type.IsError: true })
        {
            BindArgumentsForErrors(syntax.Arguments);
            return receiver;
        }

        bool inside = symbol.Owner is { } owner ? IsAround(owner) : symbol.Source == Source;
        if (!inside)
        {
            Error(Codes.RaiseOutside, syntax.Target, symbol.Owner?.Name ?? "its module", symbol.Name);
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        NoteUse(symbol, syntax.Target);
        if (symbol.Handler.IsError)
        {
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        IReadOnlyList<TypeSymbol> parameters = symbol.Handler.Signature!.Parameters;
        if (arguments.Count != parameters.Count || !PlainArguments(arguments, arguments.Count))
        {
            BindArgumentsForErrors(syntax.Arguments);
            Error(Codes.NoMatchingOverload, syntax, symbol.Name, "(" + string.Join(", ", parameters.Select(p => p.Name)) + ")");
            return new BoundErrorExpression(syntax);
        }

        var statements = new List<BoundStatement>();
        var values = new BoundExpression[parameters.Count];
        bool failed = false;
        for (int i = 0; i < values.Length; i++)
        {
            BoundExpression value = BindConverted((ExpressionSyntax)arguments[i].Value, parameters[i]);
            failed |= value.Type.IsError;
            values[i] = Steady(value) ? value : Held(statements, value, $"<a{i}>");
        }

        if (failed)
        {
            return new BoundErrorExpression(syntax);
        }

        if (symbol.Global is { } storage)
        {
            NeedsActualStorage(storage);
        }

        BoundExpression subscribers = Held(statements, EventStorage(syntax, symbol, receiver), "<subscribers>");
        BoundExpression items = Narrow(subscribers);
        var index = new LocalSymbol("<i>", Source, syntax.Span, TypeSymbol.I32, isMutable: false);
        var call = new BoundValueCall(syntax, symbol.Handler.Invoker, values, [], new BoundElementAccess(syntax, items, new BoundVariableExpression(syntax, index))) { KeepsCallee = true };
        var loop = new BoundForRange(syntax, index, IntLiteral(syntax, 0), new BoundArrayLength(syntax, items), isInclusive: false, Statement(call), new LabelSymbol("break", 0), new LabelSymbol("continue", 0));
        statements.Add(new BoundIf(syntax, NotNull(syntax, subscribers), loop, null));
        return Block(syntax, statements, NoValue(syntax));
    }

    /// <summary>
    /// The event that <c>target</c> names, with the object it belongs to, or null if it names none. Reports
    /// a private event seen from outside, and a static one reached through a value.
    /// </summary>
    private (EventSymbol Symbol, BoundExpression? Receiver)? EventTarget(ExpressionSyntax target)
    {
        target = Unparenthesize(target);
        switch (target)
        {
            case NameExpressionSyntax { Name: { IsMissing: false } name } when Lookup(name.ValueText) is EventSymbol symbol:
                return (symbol, symbol.IsStatic ? null : ImplicitEventReceiver(target, symbol));
            case MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: null, Name.IsMissing: false } member:
            {
                string name = member.Name.ValueText;
                if (ModuleNamed(member.Target) is { } module)
                {
                    return FindIn(module, member.Name) is EventSymbol of ? (of, null) : null;
                }

                if (StaticTarget(member.Target) is { } structure)
                {
                    return LacksArguments(member.Target, structure) ? null : structure.Lookup(name) is [EventSymbol { IsStatic: true } found, ..] ? (found, null) : null;
                }

                if (member.Target is KeywordExpressionSyntax { Kind: SyntaxKind.SuperExpression })
                {
                    return null;
                }

                if (_owner.EventNames?.Contains(name) != true)
                {
                    // Decided from the declarations, so that a receiver that is no event's is bound once.
                    return null;
                }

                BoundExpression receiver = Constrained(BindValue(member.Target, null), name);
                return (receiver.Type.Struct ?? receiver.Type.Class)?.Lookup(name) is [EventSymbol found2, ..] ? (found2, receiver) : null;
            }

            default:
                return null;
        }
    }

    /// <summary>The object of an instance event named alone: <c>this</c>, which a static member does not have.</summary>
    private BoundExpression ImplicitEventReceiver(SyntaxNode syntax, EventSymbol symbol)
    {
        if (This is not { } self)
        {
            Error(Codes.InstanceThroughType, syntax, symbol.Name, symbol.Owner!.Name);
            return new BoundErrorExpression(syntax);
        }

        return ThisRead(syntax, self, implicitUse: true);
    }

    /// <summary>
    /// <c>e += f</c> and <c>e -= f</c>: the subscriber, of exactly the type of the event, given to its function.
    /// </summary>
    /// <param name="symbol">The event, or null for a value of an event type.</param>
    /// <param name="receiver">The object of the event, null for a static one; or the value.</param>
    private BoundExpression BindSubscription(AssignmentExpressionSyntax syntax, EventSymbol? symbol, BoundExpression? receiver)
    {
        TypeSymbol type = symbol?.Handler ?? receiver!.Type.NonNull.Signature!.Handler!;
        BoundExpression handler = BindConverted(syntax.Value, type);
        if (handler.Type.IsError || type.IsError || !CanReachEvent(syntax.Target, symbol, receiver))
        {
            return new BoundErrorExpression(syntax);
        }

        bool joins = syntax.Operator.Kind == SyntaxKind.PlusEquals;
        if (joins && receiver is not null && symbol?.Field is not null)
        {
            // The object would keep alive a subscriber that keeps it alive.
            WarnIfCycle(EventStorage(syntax, symbol, receiver), handler);
        }

        return Subscription(syntax, symbol, receiver, handler, joins);
    }

    /// <summary>Whether an event, or a value of an event type, can be used here; if not, reports why.</summary>
    private bool CanReachEvent(SyntaxNode syntax, EventSymbol? symbol, BoundExpression? receiver)
    {
        if (symbol is { Owner: null })
        {
            NoteUse(symbol, syntax);
        }

        if (symbol is { Owner: { } owner } && !CanSee(symbol, owner, symbol.IsPrivate, isProtected: false, syntax))
        {
            return false;
        }

        if (receiver is { Type: { IsError: false, IsNullable: true } type })
        {
            Error(Codes.MaybeNull, syntax, type.Name);
            return false;
        }

        return receiver is not { Type.IsError: true };
    }

    /// <summary>The call that adds or removes a subscriber.</summary>
    private BoundExpression Subscription(SyntaxNode syntax, EventSymbol? symbol, BoundExpression? receiver, BoundExpression handler, bool joins)
    {
        if (symbol is null)
        {
            return new BoundValueCall(syntax, receiver!.Type.Invoker, [handler, new BoundLiteral(syntax, ConstantValue.Boolean(!joins))], [], receiver);
        }

        FunctionSymbol function = joins ? symbol.Subscribe : symbol.Unsubscribe;
        UseAccessor(syntax, function, direct: false);
        return BoundCall.Create(syntax, function, [handler], [], receiver);
    }

    /// <summary>
    /// <c>orc.died</c> as a value, of type <c>event(…)</c>: a function that subscribes and unsubscribes, with the object
    /// as its environment, so it allocates nothing.
    /// </summary>
    private BoundExpression BindEventValue(SyntaxNode syntax, EventSymbol symbol, BoundExpression? receiver)
    {
        if (symbol.Handler.IsError || !CanReachEvent(syntax, symbol, receiver))
        {
            return new BoundErrorExpression(syntax);
        }

        if (symbol.Global is { } storage)
        {
            NeedsActualStorage(storage);
        }

        NeedsActualContract(symbol.Subscribe);
        FunctionSymbol function = _owner.ValueFunctionOf(symbol, syntax);
        TypeSymbol type = _owner.Module.EventType(symbol.Handler, NamesOf(symbol));
        if (receiver is null)
        {
            return MakeClosure(syntax, function, type, null);
        }

        if (receiver.Type.IsView)
        {
            // Who subscribes is not part of what a read-only object protects.
            receiver = new BoundConversion(syntax, receiver, receiver.Type.Writable, isExplicit: false, null);
        }

        return MakeClosure(syntax, function, type, [Convert(receiver, function.Closure!.Slots[0].Type, syntax, isExplicit: false)]);
    }

    private static string?[] NamesOf(EventSymbol symbol) =>
        [.. symbol.Declaration.Parameters.Parameters.Items.Select(p => (string?)p.Name.ValueText)];
}
