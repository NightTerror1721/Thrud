using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Lowering;

/// <summary>Arrays: their literals and fills, and compound assignments and increments of their elements.</summary>
public sealed partial class Lowerer
{
    /// <summary>
    /// The places of compound assignments of elements being lowered, by the bound node that reads them, with their
    /// parts already evaluated. Null in functions without such assignments.
    /// </summary>
    private Dictionary<BoundExpression, BoundExpression>? _prepared;

    /// <summary>
    /// <c>Array(n, fill: v)</c>: the length and the value once, the array, then a store per element. Without a
    /// fill, the zeros of the VM.
    /// </summary>
    private BoundExpression LowerNewArray(BoundNewArray array)
    {
        if (array.Generator is { } generator)
        {
            return LowerGeneratedArray(array, generator);
        }

        if (array.Fill is not { } fill)
        {
            return new BoundNewArray(array.Syntax, array.Type, LowerExpression(array.Length, true));
        }

        SyntaxNode syntax = array.Syntax;
        BoundExpression length = Hold(LowerExpression(array.Length, true), TypeSymbol.I32, "<length>");
        BoundExpression value = Hold(LowerExpression(fill, true), fill.Type, "<fill>");
        var made = new LocalSymbol("<array>", syntax.FirstToken!.Source, syntax.Span, array.Type, isMutable: false);
        Assign(syntax, made, new BoundNewArray(syntax, array.Type, length));
        var made_ = new BoundVariableExpression(syntax, made);
        var index = new LocalSymbol("<i>", syntax.FirstToken!.Source, syntax.Span, TypeSymbol.I32, isMutable: false);
        var store = new BoundExpressionStatement(syntax, new BoundAssignment(syntax, new BoundElementAccess(syntax, made_, new BoundVariableExpression(syntax, index)), value));
        var zero = new BoundLiteral(syntax, ConstantValue.Integer(TypeSymbol.I32, 0));
        LowerForRange(new BoundForRange(syntax, index, zero, length, isInclusive: false, store, NewLabel("break"), NewLabel("continue")));
        return made_;
    }

    /// <summary>
    /// <c>Array(n, f)</c>: the length and the function once, the array, then <c>a[i] = f(i)</c> for each index.
    /// A function that needs no environment, such as a lambda that captures nothing, is called directly.
    /// </summary>
    private BoundExpression LowerGeneratedArray(BoundNewArray array, BoundExpression generator)
    {
        SyntaxNode syntax = array.Syntax;
        BoundExpression length = Hold(LowerExpression(array.Length, true), TypeSymbol.I32, "<length>");
        FunctionSymbol? direct = generator is BoundAggregate { Parts: [BoundFunctionPointer pointer, BoundLiteral { Constant.Bits: 0 }] }
            && pointer.Function.FunctionKind == FunctionKind.Function ? pointer.Function : null;
        BoundExpression? function = direct is null ? Hold(LowerExpression(generator, true), generator.Type, "<generator>") : null;
        var made = new LocalSymbol("<array>", syntax.FirstToken!.Source, syntax.Span, array.Type, isMutable: false);
        Assign(syntax, made, new BoundNewArray(syntax, array.Type, length));
        var made_ = new BoundVariableExpression(syntax, made);
        var index = new LocalSymbol("<i>", syntax.FirstToken!.Source, syntax.Span, TypeSymbol.I32, isMutable: false);
        BoundExpression[] arguments = [new BoundVariableExpression(syntax, index)];
        BoundExpression call = direct is not null
            ? new BoundCall(syntax, direct, arguments, [])
            : BoundCall.Create(syntax, generator.Type.Invoker, arguments, [], function);
        var store = new BoundExpressionStatement(syntax, new BoundAssignment(syntax, new BoundElementAccess(syntax, made_, arguments[0]), call));
        var zero = new BoundLiteral(syntax, ConstantValue.Integer(TypeSymbol.I32, 0));
        LowerForRange(new BoundForRange(syntax, index, zero, length, isInclusive: false, store, NewLabel("break"), NewLabel("continue")));
        return made_;
    }

    /// <summary>A value that is read more than once: a constant or a local as it is, anything else in a temporary.</summary>
    private BoundExpression Hold(BoundExpression value, TypeSymbol type, string name)
    {
        if (value is BoundLiteral or BoundVariableExpression { Variable: LocalSymbol or ParameterSymbol { IsByReference: false } })
        {
            return value;
        }

        var held = new LocalSymbol(name, value.Syntax.FirstToken!.Source, value.Syntax.Span, type, isMutable: false);
        Assign(value.Syntax, held, value);
        return new BoundVariableExpression(value.Syntax, held);
    }

    /// <summary>
    /// <c>[a, b]</c>: <c>&lt;array&gt; = NewArray(2); &lt;array&gt;[0] = a; &lt;array&gt;[1] = b</c>, each element
    /// evaluated in its turn. A sequence of expressions, or statements when an element has some.
    /// </summary>
    private BoundExpression LowerArrayLiteral(BoundArrayLiteral literal)
    {
        SyntaxNode syntax = literal.Syntax;
        var made = new LocalSymbol("<array>", syntax.FirstToken!.Source, syntax.Span, literal.Type, isMutable: false);
        var read = new BoundVariableExpression(syntax, made);
        var length = new BoundLiteral(syntax, ConstantValue.Integer(TypeSymbol.I32, (ulong)literal.Length));
        var create = new BoundAssignment(syntax, made, new BoundNewArray(syntax, literal.Type, length), isInitialization: true);
        bool statements = Branches(literal);
        var effects = new List<BoundExpression>(literal.Elements.Count + 1);
        if (statements)
        {
            _output.Add(new BoundExpressionStatement(syntax, create));
        }
        else
        {
            effects.Add(create);
        }

        foreach ((int position, BoundExpression value) in literal.Elements)
        {
            if (IsZeroValue(value))
            {
                // Already a zero.
                continue;
            }

            var element = new BoundElementAccess(value.Syntax, read, new BoundLiteral(value.Syntax, ConstantValue.Integer(TypeSymbol.I32, (ulong)position)));
            var store = new BoundAssignment(value.Syntax, element, value);
            if (statements)
            {
                LowerExpressionStatement(new BoundExpressionStatement(value.Syntax, store));
            }
            else
            {
                effects.Add(store.WithValue(LowerExpression(value, true)));
            }
        }

        return statements ? read : new BoundSequence(syntax, effects, read);
    }

    private static bool IsZeroValue(BoundExpression value) =>
        value is BoundLiteral { Constant.Bits: 0 } && (!value.Type.IsAggregate || value.Type.IsValueNullable);

    private static readonly int[] s_indexFirst = [1, 0];

    /// <summary>The array of a list: a field of a class that the compiler made for it.</summary>
    private static bool IsListItems(BoundExpression array) => array is BoundFieldAccess { Field.Owner.ListElement: not null };

    /// <summary>What a call to a function of the compiler runs: the intrinsic that does the same when it can.</summary>
    private static FunctionSymbol Called(FunctionSymbol function) => function.Replacement ?? function;

    /// <summary>The array of entries of a map or a set: a field of a class that the compiler made for it.</summary>
    private static bool IsMapEntries(BoundExpression array) => array is BoundFieldAccess { Field.Owner.MapKey: not null };

    /// <summary>An array that a list or a map replaces when it grows: read after the index, which may make it grow.</summary>
    private static bool IsCollectionItems(BoundExpression array) => IsListItems(array) || IsMapEntries(array);

    /// <summary>Whether a place is an item of a list or a value of a map, or a part of one.</summary>
    private static bool HasListItem(BoundExpression place) => place switch
    {
        BoundElementAccess element => IsCollectionItems(element.Array) || HasListItem(element.Array),
        BoundFieldAccess access => HasListItem(access.Receiver),
        _ => false,
    };

    /// <summary>
    /// The value of a store into an item of a list, when it may run code: computed first, in a temporary that
    /// <paramref name="effects"/> assigns, then the index checked again, since that code may have removed items.
    /// The store then reads the array of the list, which the code may have replaced. Other places keep the value.
    /// </summary>
    private static BoundExpression HeldForListItem(BoundExpression place, BoundExpression value, List<BoundExpression> effects)
    {
        BoundExpression item = place;
        while (item is BoundFieldAccess { Receiver.Type.IsReference: false } access)
        {
            item = access.Receiver;
        }

        if (item is not BoundElementAccess { Array: BoundFieldAccess items } element || !IsListItems(items))
        {
            return value;
        }

        if (value is not (BoundLiteral or BoundVariableExpression))
        {
            var held = new LocalSymbol("<value>", value.Syntax.FirstToken!.Source, value.Syntax.Span, value.Type, isMutable: false);
            effects.Add(new BoundAssignment(value.Syntax, held, value, isInitialization: true));
            value = new BoundVariableExpression(value.Syntax, held);
        }

        FieldSymbol countField = items.Field!.Owner.ListCount;
        var count = new BoundFieldAccess(element.Syntax, items.Receiver, countField.Member, countField, countField.Name);
        effects.Add(new BoundCheckedIndex(element.Syntax, element.Index, count));
        return value;
    }

    /// <summary>
    /// The place and value of a store into a value of a map, when the value may run code: the value first, in a
    /// temporary, then the entry found again, since that code may have moved or removed it. A store into the value
    /// itself adds the key again if it is gone; into a part of it, it throws <c>KeyNotFoundException</c>.
    /// </summary>
    private static (BoundExpression Place, BoundExpression Value) HeldForMapValue(BoundExpression place, BoundExpression value, List<BoundExpression> effects)
    {
        if (MapEntryOf(place) is not { } element || element.Index is not BoundVariableExpression { Variable: LocalSymbol found }
            || FindAssigned(effects, found) is not BoundCall { Arguments: [var map, var key] } call)
        {
            return (place, value);
        }

        if (value is not (BoundLiteral or BoundVariableExpression))
        {
            var held = new LocalSymbol("<value>", value.Syntax.FirstToken!.Source, value.Syntax.Span, value.Type, isMutable: false);
            effects.Add(new BoundAssignment(value.Syntax, held, value, isInitialization: true));
            value = new BoundVariableExpression(value.Syntax, held);
        }

        bool whole = place is BoundFieldAccess { Receiver: BoundElementAccess };
        FunctionSymbol again = Called(whole ? call.Function.MapInsertion! : call.Function);
        var index = new LocalSymbol("<entry>", call.Syntax.FirstToken!.Source, call.Syntax.Span, TypeSymbol.I32, isMutable: false);
        effects.Add(new BoundAssignment(call.Syntax, index, new BoundCall(call.Syntax, again, [map, key], []), isInitialization: true));
        return (WithIndex(place, new BoundVariableExpression(call.Syntax, index)), value);
    }

    /// <summary>The entry of a map that a place is in, through the parts of a value.</summary>
    private static BoundElementAccess? MapEntryOf(BoundExpression place)
    {
        BoundExpression item = place;
        while (item is BoundFieldAccess { Receiver.Type.IsReference: false } access)
        {
            item = access.Receiver;
        }

        return item is BoundElementAccess { Array: BoundFieldAccess entries } element && IsMapEntries(entries) ? element : null;
    }

    private static BoundExpression? FindAssigned(List<BoundExpression> effects, LocalSymbol local)
    {
        for (int i = effects.Count - 1; i >= 0; i--)
        {
            if (effects[i] is BoundAssignment { Variable: { } variable } assignment && variable == local)
            {
                return assignment.Value;
            }
        }

        return null;
    }

    /// <summary>The same place, at another index of its array.</summary>
    private static BoundExpression WithIndex(BoundExpression place, BoundExpression index) => place switch
    {
        BoundFieldAccess { Receiver.Type.IsReference: false } access =>
            new BoundFieldAccess(access.Syntax, WithIndex(access.Receiver, index), access.Member, access.Field, access.Name),
        BoundElementAccess element => new BoundElementAccess(element.Syntax, element.Array, index),
        _ => place,
    };

    /// <summary>
    /// <c>map[k] = v</c>: the map and the key, then the value, then the key added if it is new and the value stored
    /// in its entry. The value comes before the insertion, so a value that throws leaves the map as it was.
    /// </summary>
    private BoundExpression LowerMapStore(BoundAssignment assignment, BoundFieldAccess target, BoundElementAccess element, BoundCall call)
    {
        var effects = new List<BoundExpression>();
        bool mayWrite = MayWrite(assignment.Value);
        var entries = (BoundFieldAccess)element.Array;
        BoundExpression map = Steady(LowerExpression(call.Arguments[0], true), effects, mayWrite);
        BoundExpression key = Steady(LowerExpression(call.Arguments[1], true), effects, mayWrite);
        Settle(effects, assignment.Value);
        BoundExpression value = LowerExpression(assignment.Value, true);
        if (value is not (BoundLiteral or BoundVariableExpression { Variable: LocalSymbol or ParameterSymbol { IsByReference: false } }))
        {
            var held = new LocalSymbol("<value>", value.Syntax.FirstToken!.Source, value.Syntax.Span, value.Type, isMutable: false);
            effects.Add(new BoundAssignment(value.Syntax, held, value, isInitialization: true));
            value = new BoundVariableExpression(value.Syntax, held);
        }

        var index = new LocalSymbol("<entry>", call.Syntax.FirstToken!.Source, call.Syntax.Span, TypeSymbol.I32, isMutable: false);
        effects.Add(new BoundAssignment(call.Syntax, index, new BoundCall(call.Syntax, Called(call.Function.MapInsertion!), [map, key], []), isInitialization: true));
        var place = new BoundFieldAccess(target.Syntax,
            new BoundElementAccess(element.Syntax, new BoundFieldAccess(entries.Syntax, map, entries.Member, entries.Field, entries.Name), new BoundVariableExpression(call.Syntax, index)),
            target.Member, target.Field, target.Name);
        return new BoundSequence(assignment.Syntax, effects, new BoundAssignment(assignment.Syntax, place, value, assignment.IsInitialization));
    }

    /// <summary>Whether an assignment stores a whole value of a map, <c>map[k] = v</c>, as the binder gives it.</summary>
    private static bool IsMapStore(BoundExpression target, out BoundFieldAccess value, out BoundElementAccess element, out BoundCall call)
    {
        if (target is BoundFieldAccess { Receiver: BoundElementAccess { Array: BoundFieldAccess entries, Index: BoundCall { Arguments.Count: 2 } at } entry } access
            && IsMapEntries(entries) && at.Function.MapInsertion is not null)
        {
            value = access;
            element = entry;
            call = at;
            return true;
        }

        value = null!;
        element = null!;
        call = null!;
        return false;
    }

    /// <summary>Whether a place is an element, or a part of one.</summary>
    private static bool HasElement(BoundExpression place) => place switch
    {
        BoundElementAccess => true,
        BoundFieldAccess access => HasElement(access.Receiver),
        _ => false,
    };

    /// <summary>
    /// <c>a[i] op= v</c>: the array and the index once, the element read in the operation and written with the
    /// result. Parts that the operation may change, or that compute something, go to temporaries first.
    /// </summary>
    private BoundExpression LowerElementCompound(BoundCompoundAssignment compound)
    {
        var effects = new List<BoundExpression>();
        bool mayWrite = MayWrite(compound.Operation);
        BoundExpression place = PrepareElement(compound.Target, effects, mayWrite);
        Settle(effects, compound.Operation);
        BoundExpression value = WithPrepared(compound.Target, place, () => LowerExpression(compound.Operation, true));
        if (mayWrite)
        {
            value = HeldForListItem(place, value, effects);
            (place, value) = HeldForMapValue(place, value, effects);
        }

        var store = new BoundAssignment(compound.Syntax, place, value);
        return effects.Count == 0 ? store : new BoundSequence(compound.Syntax, effects, store);
    }

    /// <summary><c>a[i]++</c>: as <c>a[i] += 1</c>, and as a value the old one, kept in a temporary.</summary>
    private BoundExpression LowerElementIncrement(BoundIncrement increment, bool used)
    {
        SyntaxNode syntax = increment.Syntax;
        var effects = new List<BoundExpression>();
        BoundExpression place = PrepareElement(increment.Target, effects, mayWrite: false);
        BinaryOperator op = increment.IsIncrement ? BinaryOperator.Add : BinaryOperator.Subtract;
        if (increment.IsPrefix || !used)
        {
            var store = new BoundAssignment(syntax, place, Arithmetic(syntax, op, place, One(syntax, place.Type), increment.IsChecked));
            return effects.Count == 0 ? store : new BoundSequence(syntax, effects, store);
        }

        var old = new LocalSymbol("<old>", syntax.FirstToken!.Source, syntax.Span, place.Type, isMutable: false);
        var oldValue = new BoundVariableExpression(syntax, old);
        effects.Add(new BoundAssignment(syntax, old, place, isInitialization: true));
        effects.Add(new BoundAssignment(syntax, place, Arithmetic(syntax, op, oldValue, One(syntax, place.Type), increment.IsChecked)));
        return new BoundSequence(syntax, effects, oldValue);
    }

    private BoundExpression WithPrepared(BoundExpression original, BoundExpression prepared, Func<BoundExpression> lower)
    {
        _prepared ??= new Dictionary<BoundExpression, BoundExpression>(ReferenceEqualityComparer.Instance);
        _prepared[original] = prepared;
        BoundExpression result = lower();
        _prepared.Remove(original);
        return result;
    }

    /// <summary>
    /// The place with its parts lowered, and those that cannot be read twice in temporaries that
    /// <paramref name="effects"/> assign: calls, and with <paramref name="mayWrite"/> also variables that may change.
    /// </summary>
    private BoundExpression PrepareElement(BoundExpression place, List<BoundExpression> effects, bool mayWrite)
    {
        switch (place)
        {
            case BoundFieldAccess { Receiver.Type.IsReference: true } access when HasListItem(access.Receiver):
                // A field of an object in a list: the object once, read now, while its index is checked. Code
                // after it may remove it from the list.
                return new BoundFieldAccess(access.Syntax, Steady(LowerExpression(access.Receiver, true), effects, mayWrite), access.Member, access.Field, access.Name);
            case BoundFieldAccess access:
                return new BoundFieldAccess(access.Syntax, PrepareElement(access.Receiver, effects, mayWrite), access.Member, access.Field, access.Name);
            case BoundElementAccess { Array: BoundFieldAccess items } element when IsListItems(items):
            {
                // An item of a list: the list and the index once; its array is read where it is used, since it
                // changes when the list grows.
                BoundExpression list = Steady(PrepareElement(items.Receiver, effects, mayWrite), effects, mayWrite || MayWrite(element.Index));
                Settle(effects, element.Index);
                BoundExpression index = LowerExpression(element.Index, true);
                if (index is BoundCheckedIndex check && IsRereadable(check.Index, mayWrite))
                {
                    // The check once, then the index as it is.
                    effects.Add(check);
                    index = check.Index;
                }
                else
                {
                    index = Steady(index, effects, mayWrite);
                }

                return new BoundElementAccess(element.Syntax, new BoundFieldAccess(items.Syntax, list, items.Member, items.Field, items.Name), index);
            }

            case BoundElementAccess { Array: BoundFieldAccess entries, Index: BoundCall { Arguments: [var map, var key] } call } element when IsMapEntries(entries):
            {
                // A value of a map: the map and the key once, then the index of the entry, which may move when the
                // map grows, so its array is read where it is used.
                BoundExpression held = Steady(LowerExpression(map, true), effects, mayWrite || MayWrite(key));
                Settle(effects, key);
                BoundExpression probe = Steady(LowerExpression(key, true), effects, mayWrite);
                BoundExpression index = Steady(new BoundCall(call.Syntax, Called(call.Function), [held, probe], []), effects, mayWrite);
                return new BoundElementAccess(element.Syntax, new BoundFieldAccess(entries.Syntax, held, entries.Member, entries.Field, entries.Name), index);
            }

            case BoundElementAccess element:
            {
                BoundExpression array = Steady(PrepareElement(element.Array, effects, mayWrite), effects, mayWrite || MayWrite(element.Index));
                Settle(effects, element.Index);
                BoundExpression index = Steady(LowerExpression(element.Index, true), effects, mayWrite);
                return new BoundElementAccess(element.Syntax, array, index);
            }

            default:
                return LowerExpression(place, true);
        }
    }

    /// <summary>
    /// A lowered place whose method or setter runs after code that may write: its parts once, now, in temporaries
    /// that <paramref name="effects"/> assign. An item of a list or a value of a map is found now, so that a wrong
    /// index throws before that code, and again when the place is used, since that code may move or remove it.
    /// </summary>
    private static BoundExpression HoldPlace(BoundExpression place, List<BoundExpression> effects)
    {
        switch (place)
        {
            case BoundFieldAccess { Receiver.Type.IsReference: true } access:
                return new BoundFieldAccess(access.Syntax, Steady(access.Receiver, effects, mayWrite: true), access.Member, access.Field, access.Name);
            case BoundFieldAccess access:
                return new BoundFieldAccess(access.Syntax, HoldPlace(access.Receiver, effects), access.Member, access.Field, access.Name);
            case BoundElementAccess { Array: BoundFieldAccess items } element when IsCollectionItems(items):
            {
                BoundExpression collection = Steady(items.Receiver, effects, mayWrite: true);
                BoundExpression index;
                if (element.Index is BoundCheckedIndex { Count: BoundFieldAccess count } check)
                {
                    index = new BoundCheckedIndex(check.Syntax, Steady(check.Index, effects, mayWrite: true),
                        new BoundFieldAccess(count.Syntax, collection, count.Member, count.Field, count.Name));
                    effects.Add(index);
                }
                else if (element.Index is BoundCall { Arguments: [_, var key] } find)
                {
                    index = new BoundCall(find.Syntax, find.Function, [collection, Steady(key, effects, mayWrite: true)], []);
                    effects.Add(index);
                }
                else
                {
                    index = Steady(element.Index, effects, mayWrite: true);
                }

                return new BoundElementAccess(element.Syntax, new BoundFieldAccess(items.Syntax, collection, items.Member, items.Field, items.Name), index);
            }

            case BoundElementAccess element:
            {
                BoundExpression array = Steady(element.Array, effects, mayWrite: true);
                return new BoundElementAccess(element.Syntax, array, Steady(element.Index, effects, mayWrite: true));
            }

            default:
                return place;
        }
    }

    /// <summary>What a method of an item of a list or a map takes, in temporaries: the item is found again after it.</summary>
    private static void HoldForItem(BoundExpression place, BoundExpression[] values, List<BoundExpression> effects)
    {
        if (HasListItem(place))
        {
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = values[i] is BoundReference ? values[i] : Steady(values[i], effects, mayWrite: true);
            }
        }
    }

    /// <summary>A part read twice: as it is when that gives the same value, otherwise in a temporary.</summary>
    private static BoundExpression Steady(BoundExpression value, List<BoundExpression> effects, bool mayWrite)
    {
        if (IsRereadable(value, mayWrite))
        {
            return value;
        }

        var held = new LocalSymbol("<part>", value.Syntax.FirstToken!.Source, value.Syntax.Span, value.Type, isMutable: false);
        effects.Add(new BoundAssignment(value.Syntax, held, value, isInitialization: true));
        return new BoundVariableExpression(value.Syntax, held);
    }

    private static bool IsRereadable(BoundExpression value, bool mayWrite) => value switch
    {
        BoundLiteral => true,
        BoundVariableExpression { Variable: var variable } => !mayWrite || !variable.IsMutable && variable is not GlobalSymbol,
        BoundFieldAccess access => IsRereadable(access.Receiver, mayWrite) && (!mayWrite || access.Field is { IsMutable: false }),
        BoundElementAccess element => !mayWrite && IsRereadable(element.Array, mayWrite) && IsRereadable(element.Index, mayWrite),
        BoundConversion { IsExplicit: false } conversion => IsRereadable(conversion.Operand, mayWrite),
        _ => false,
    };
}
