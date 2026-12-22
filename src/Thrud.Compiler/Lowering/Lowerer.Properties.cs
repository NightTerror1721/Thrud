using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Lowering;

/// <summary>
/// Assignments of properties and indexers: calls of their accessors, or their storage when they are automatic.
/// A compound assignment or an increment evaluates the receiver and the indexes once.
/// </summary>
public sealed partial class Lowerer
{
    /// <summary>The place of a compound assignment being lowered, and its parts already evaluated: its reads in the operation use them.</summary>
    private Compound? _compound;

    /// <summary>A class, so that a lowerer carries one reference for it, null in functions without compound assignments of properties.</summary>
    private sealed record Compound(BoundPropertyAccess Place, BoundPropertyAccess Prepared);

    private BoundExpression LowerPropertyAssignment(BoundAssignment assignment, BoundPropertyAccess place, bool used)
    {
        bool holds = HoldsReceiver(place, assignment.Value);
        if (!used && !holds && !Branches(assignment.Value))
        {
            // The parts in their order, then the value: the order of the arguments of the setter.
            BoundPropertyAccess parts = Prepare(place, effects: null);
            return Set(parts, LowerExpression(assignment.Value, true));
        }

        var effects = new List<BoundExpression>();
        BoundPropertyAccess prepared = Prepare(place, effects, holds, valueFirst: holds || used);
        Settle(effects, assignment.Value);
        BoundExpression value = LowerExpression(assignment.Value, true);
        value = holds ? Keep(value, effects) : value;
        return used ? Store(assignment.Syntax, prepared, value, effects) : Sequence(assignment.Syntax, effects, Set(prepared, value));
    }

    private BoundExpression LowerPropertyCompound(BoundCompoundAssignment compound, BoundPropertyAccess place, bool used)
    {
        var effects = new List<BoundExpression>();
        bool holds = HoldsReceiver(place, compound.Operation);
        BoundPropertyAccess prepared = Prepare(place, effects, holds, valueFirst: holds || used);
        Settle(effects, compound.Operation);
        Compound? saved = _compound;
        _compound = new Compound(place, prepared);
        BoundExpression value = LowerExpression(compound.Operation, true);
        _compound = saved;
        value = holds ? Keep(value, effects) : value;
        return used ? Store(compound.Syntax, prepared, value, effects) : Sequence(compound.Syntax, effects, Set(prepared, value));
    }

    private BoundExpression LowerPropertyIncrement(BoundIncrement increment, BoundPropertyAccess place, bool used)
    {
        SyntaxNode syntax = increment.Syntax;
        var effects = new List<BoundExpression>();

        // The place is used twice: what gives it runs once.
        BoundPropertyAccess prepared = Prepare(place, effects, holds: HoldsReceiver(place, place.Receiver!));
        BinaryOperator op = increment.IsIncrement ? BinaryOperator.Add : BinaryOperator.Subtract;
        BoundExpression read = Get(prepared);
        if (!used || increment.IsPrefix)
        {
            BoundExpression updated = Arithmetic(syntax, op, read, One(syntax, place.Type), increment.IsChecked);
            return used ? Store(syntax, prepared, updated, effects) : Sequence(syntax, effects, Set(prepared, updated));
        }

        // p.x++ as a value: the old value, kept in a temporary.
        var old = new LocalSymbol("<old>", syntax.FirstToken!.Source, syntax.Span, place.Type, isMutable: false);
        var oldValue = new BoundVariableExpression(syntax, old);
        effects.Add(new BoundAssignment(syntax, old, read, isInitialization: true));
        effects.Add(Set(prepared, Arithmetic(syntax, op, oldValue, One(syntax, place.Type), increment.IsChecked)));
        return new BoundSequence(syntax, effects, oldValue);
    }

    /// <summary>A read of the place of the compound assignment being lowered: the getter, on the parts evaluated once.</summary>
    private BoundExpression LowerPropertyRead(BoundPropertyAccess place)
    {
        if (_compound is { } compound && compound.Place == place)
        {
            return Get(compound.Prepared);
        }

        BoundPropertyAccess parts = Prepare(place, effects: null);
        return Get(parts);
    }

    /// <summary>
    /// The place with its receiver and indexes lowered. With <paramref name="effects"/>, each part that more than
    /// one use would evaluate again goes to a temporary that they assign; a struct stays the place itself, which
    /// its setter changes.
    /// </summary>
    /// <param name="holds">Whether code that may write runs before the setter: see <see cref="HoldPlace"/>.</param>
    /// <param name="valueFirst">Whether the value is computed before the call of the setter: a variable that it may assign is read now.</param>
    private BoundPropertyAccess Prepare(BoundPropertyAccess place, List<BoundExpression>? effects, bool holds = false, bool valueFirst = false)
    {
        BoundExpression? receiver = place.Receiver;
        if (receiver is not null)
        {
            receiver = receiver.Type.IsClass ? Part(receiver) : LowerPlace(receiver);
            receiver = holds ? HoldPlace(receiver, effects!) : receiver;
        }

        var arguments = new BoundExpression[place.Arguments.Count];
        for (int i = 0; i < arguments.Length; i++)
        {
            if (effects is not null)
            {
                Settle(effects, place.Arguments[i]);
            }

            arguments[i] = Part(place.Arguments[i]);
        }

        return new BoundPropertyAccess(place.Syntax, receiver, place.Property, arguments, place.Direct);

        BoundExpression Part(BoundExpression part)
        {
            BoundExpression value = LowerExpression(part, true);
            return valueFirst ? Steady(value, effects!, mayWrite: true) : Keep(value, effects);
        }
    }

    /// <summary>Whether the setter is of a struct in an array, a list or a map, and its value or its indexes may write.</summary>
    private static bool HoldsReceiver(BoundPropertyAccess place, BoundExpression value) =>
        place.Receiver is { Type.IsClass: false } receiver && HasElement(receiver) && (MayWrite(value) || place.Arguments.Any(MayWrite));

    private static BoundExpression Keep(BoundExpression value, List<BoundExpression>? effects)
    {
        if (effects is null || value is BoundLiteral or BoundVariableExpression { Variable: LocalSymbol or ParameterSymbol })
        {
            return value;
        }

        var temporary = new LocalSymbol("<part>", value.Syntax.FirstToken!.Source, value.Syntax.Span, value.Type, isMutable: false);
        effects.Add(new BoundAssignment(value.Syntax, temporary, value, isInitialization: true));
        return new BoundVariableExpression(value.Syntax, temporary);
    }

    /// <summary>An assignment whose value is used: the value goes to a temporary, the setter receives it, and the temporary is the result.</summary>
    private BoundExpression Store(SyntaxNode syntax, BoundPropertyAccess prepared, BoundExpression value, List<BoundExpression> effects)
    {
        var temporary = new LocalSymbol("<value>", syntax.FirstToken!.Source, syntax.Span, prepared.Type, isMutable: false);
        var read = new BoundVariableExpression(syntax, temporary);
        effects.Add(new BoundAssignment(syntax, temporary, value, isInitialization: true));
        effects.Add(Set(prepared, read));
        return new BoundSequence(syntax, effects, read);
    }

    private static BoundExpression Sequence(SyntaxNode syntax, List<BoundExpression> effects, BoundExpression value) =>
        effects.Count == 0 ? value : new BoundSequence(syntax, effects, value);

    private static BoundExpression Get(BoundPropertyAccess place) =>
        Binder.Get(place.Syntax, place.Receiver, place.Property.Getter!, place.Arguments, place.Direct);

    private static BoundExpression Set(BoundPropertyAccess place, BoundExpression value) =>
        Binder.Set(place.Syntax, place.Receiver, place.Property.Setter!, place.Arguments, value, place.Direct);
}
