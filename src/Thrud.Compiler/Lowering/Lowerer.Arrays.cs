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

    /// <summary>Whether a place is an item of a list, or a part of one.</summary>
    private static bool HasListItem(BoundExpression place) => place switch
    {
        BoundElementAccess element => IsListItems(element.Array) || HasListItem(element.Array),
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
        BoundExpression value = WithPrepared(compound.Target, place, () => LowerExpression(compound.Operation, true));
        if (mayWrite)
        {
            value = HeldForListItem(place, value, effects);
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
            var store = new BoundAssignment(syntax, place, Arithmetic(syntax, op, place, One(syntax, place.Type)));
            return effects.Count == 0 ? store : new BoundSequence(syntax, effects, store);
        }

        var old = new LocalSymbol("<old>", syntax.FirstToken!.Source, syntax.Span, place.Type, isMutable: false);
        var oldValue = new BoundVariableExpression(syntax, old);
        effects.Add(new BoundAssignment(syntax, old, place, isInitialization: true));
        effects.Add(new BoundAssignment(syntax, place, Arithmetic(syntax, op, oldValue, One(syntax, place.Type))));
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
                BoundExpression list = Steady(PrepareElement(items.Receiver, effects, mayWrite), effects, mayWrite);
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

            case BoundElementAccess element:
            {
                BoundExpression array = Steady(PrepareElement(element.Array, effects, mayWrite), effects, mayWrite);
                BoundExpression index = Steady(LowerExpression(element.Index, true), effects, mayWrite);
                return new BoundElementAccess(element.Syntax, array, index);
            }

            default:
                return LowerExpression(place, true);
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
