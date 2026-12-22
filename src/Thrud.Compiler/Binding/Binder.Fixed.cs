using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// <c>T[N]</c>: a value of N elements, flattened like a tuple of them. A constant index is one of its parts. A
/// variable index, a <c>for</c> and a span reach it through a view of its memory: a local that is indexed this
/// way lives in the memory area of the frame, and a parameter is copied there once, when the function starts.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>The registers a fixed array can take, so that its value fits in a frame.</summary>
    internal const int MaxFixedSlots = 4096;

    /// <summary>The copy in memory of each parameter whose elements a view reaches, made when the function starts.</summary>
    private Dictionary<ParameterSymbol, LocalSymbol>? _parameterCopies;

    /// <summary>The views the binder made to reach elements, with the fixed array each one is of.</summary>
    private Dictionary<BoundExpression, BoundExpression>? _fixedViews;

    /// <summary>
    /// The views into an item of a list or a value of a map, whose array the collection replaces when it grows:
    /// a store of a value that runs code takes its view after that code.
    /// </summary>
    private HashSet<BoundExpression>? _collectionViews;

    /// <summary>Set by <see cref="ViewedPlace"/> when the place is in the array of a list or a map.</summary>
    private bool _throughCollection;

    private TypeSymbol BindFixedArrayType(ArrayTypeSyntax syntax, ExpressionSyntax lengthSyntax)
    {
        TypeSymbol element = BindValueType(syntax.ElementType);
        ConstantValue? length = BindConstantValue(lengthSyntax, TypeSymbol.I32);
        if (element.IsError || length is not { } known)
        {
            return TypeSymbol.Error;
        }

        int count = (int)known.Bits;
        if (count < 1)
        {
            Error(Codes.FixedArrayLength, lengthSyntax);
            return TypeSymbol.Error;
        }

        TypeSymbol made = element.FixedArrayOf(count);
        return _owner.CheckFixedArray(made, syntax) ? made : TypeSymbol.Error;
    }

    /// <summary>The value whose bytes are all zero, which <see cref="HasZeroValue"/> says the type has.</summary>
    internal BoundExpression ZeroOf(TypeSymbol type, SyntaxNode syntax)
    {
        if (type.IsNullable)
        {
            return Convert(new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Null, 0)), type, syntax, isExplicit: false);
        }

        if (!type.IsAggregate)
        {
            return new BoundLiteral(syntax, new ConstantValue(type, 0));
        }

        var parts = new BoundExpression[type.Members.Count];
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i] = ZeroOf(type.Members[i].Type, syntax);
        }

        return new BoundAggregate(syntax, type, parts, []);
    }

    /// <summary>
    /// <c>[a, b, c]</c> where a <c>T[N]</c> is expected, with exactly N elements; or <c>[0: a, 3: b]</c>, whose
    /// missing positions take the zero value.
    /// </summary>
    private BoundExpression BindFixedLiteral(ExpressionSyntax syntax, TypeSymbol type)
    {
        if (type.IsTooLarge)
        {
            return new BoundErrorExpression(syntax);
        }

        TypeSymbol element = type.ElementType!;
        int length = type.FixedLength;
        var parts = new BoundExpression?[length];
        var order = new List<int>();
        bool failed = false;
        if (syntax is CollectionExpressionSyntax sequence)
        {
            int count = 0;
            foreach (SyntaxNode item in sequence.Elements.Items)
            {
                if (item is SpreadElementSyntax spread)
                {
                    Error(Codes.NotSupportedYet, spread, "spreads");
                    BindValue(spread.Value, null);
                    failed = true;
                    continue;
                }

                BoundExpression value = BindConverted((ExpressionSyntax)item, element);
                failed |= value.Type.IsError;
                if (count < length)
                {
                    parts[count] = value;
                }

                count++;
            }

            if (!failed && count != length)
            {
                Error(Codes.FixedLiteralCount, syntax, type.Name, length, count);
                failed = true;
            }
        }
        else
        {
            foreach (SyntaxNode item in ((MapExpressionSyntax)syntax).Entries.Items)
            {
                if (item is SpreadElementSyntax spread)
                {
                    Error(Codes.NotSupportedYet, spread, "spreads");
                    BindValue(spread.Value, null);
                    failed = true;
                    continue;
                }

                var entry = (MapEntrySyntax)item;
                BoundExpression key = BindConverted(entry.Key, TypeSymbol.I32);
                BoundExpression value = BindConverted(entry.Value, element);
                if (key.Type.IsError || value.Type.IsError)
                {
                    failed = true;
                    continue;
                }

                int position = key.Constant is { } constant ? (int)constant.Bits : -1;
                if (position < 0 || position >= length || parts[position] is not null)
                {
                    Error(Codes.BadArrayPosition, entry.Key, TextOf(entry.Key));
                    failed = true;
                    continue;
                }

                parts[position] = value;
                order.Add(position);
            }

            if (!failed && order.Count < length)
            {
                if (!HasZeroValue(element))
                {
                    Error(Codes.ArrayNeedsZero, syntax, element.Name);
                    failed = true;
                }
                else
                {
                    // The positions written run in the order written, then the zeros.
                    for (int i = 0; i < length; i++)
                    {
                        if (parts[i] is null)
                        {
                            parts[i] = ZeroOf(element, syntax);
                            order.Add(i);
                        }
                    }
                }
            }
        }

        if (failed)
        {
            return new BoundErrorExpression(syntax);
        }

        bool inOrder = order.Count == 0 || order.Select((p, i) => p == i).All(same => same);
        order = inOrder ? [] : order;
        MarkReordered(parts!, order);
        return new BoundAggregate(syntax, type, parts!, order);
    }

    /// <summary>
    /// <c>[a, b, c]</c> where a span is expected: a fixed array in the memory of the frame, for the block, with
    /// nothing allocated; <c>[]</c> is a span of no elements. Null for a literal with spreads or positions, or
    /// one too large for a frame, which a list holds.
    /// </summary>
    private BoundExpression? SpanLiteral(ExpressionSyntax syntax, TypeSymbol span)
    {
        if (syntax is not CollectionExpressionSyntax sequence || sequence.Elements.Items.Any(item => item is SpreadElementSyntax))
        {
            return null;
        }

        TypeSymbol element = span.ElementType!;
        int count = sequence.Elements.Items.Count;
        if (count == 0)
        {
            return new BoundCall(syntax, IntrinsicFunctions.SpanEmpty, [], [], span);
        }

        if ((long)count * Math.Max(1, element.Slots) > MaxFixedSlots)
        {
            return null;
        }

        BoundExpression array = BindFixedLiteral(syntax, element.FixedArrayOf(count));
        return array.Type.IsError ? array : CopyView(array, syntax);
    }

    /// <summary>
    /// The span that the values of params make: a fixed array in the memory of the frame, as a literal; no
    /// values make a span of no elements.
    /// </summary>
    private BoundExpression ParamsSpan(SyntaxNode syntax, TypeSymbol span, List<BoundExpression>? values)
    {
        if (values is null)
        {
            return new BoundCall(syntax, IntrinsicFunctions.SpanEmpty, [], [], span);
        }

        TypeSymbol element = span.ElementType!;
        if ((long)values.Count * Math.Max(1, element.Slots) > MaxFixedSlots)
        {
            Error(Codes.FixedArrayTooLarge, syntax, $"{element.Name}[{values.Count}]", MaxFixedSlots, (long)values.Count * Math.Max(1, element.Slots));
            return new BoundErrorExpression(syntax);
        }

        var array = new BoundAggregate(syntax, element.FixedArrayOf(values.Count), values, []);
        return CopyView(array, syntax);
    }

    /// <summary><c>a[i]</c> of a fixed array: a part for a constant index, an element of its view otherwise; or a slice.</summary>
    private BoundExpression BindFixedElement(ElementAccessSyntax syntax, BoundExpression array)
    {
        IReadOnlyList<ExpressionSyntax> indexes = syntax.Indexes.Items;
        if (indexes.Count != 1)
        {
            Error(Codes.IndexCount, syntax, array.Type.Name, 1, indexes.Count);
            foreach (ExpressionSyntax extra in indexes)
            {
                BindValue(extra, null);
            }

            return new BoundErrorExpression(syntax);
        }

        if (indexes[0] is RangeExpressionSyntax range)
        {
            return BindSlice(syntax, MakeSpan(array, syntax.Target), range);
        }

        BoundExpression index = BindConverted(indexes[0], TypeSymbol.I32);
        if (index.Type.IsError)
        {
            return index;
        }

        if (array.Type.IsTooLarge)
        {
            return new BoundErrorExpression(syntax);
        }

        int length = array.Type.FixedLength;
        if (index.Constant is { } constant)
        {
            int position = (int)constant.Bits;
            if (position < 0 || position >= length)
            {
                Error(Codes.FixedIndexOutOfRange, indexes[0], position, array.Type.Name, length - 1);
                return new BoundErrorExpression(syntax);
            }

            return new BoundFieldAccess(syntax, array, array.Type.Members[position], null, TextOf(indexes[0]));
        }

        BoundExpression view = FixedView(array, syntax.Target);
        (_fixedViews ??= [])[view] = array;
        return new BoundElementAccess(syntax, view, index);
    }

    /// <summary><c>a.length</c> of a fixed array: its N, after the value when that runs code.</summary>
    private BoundExpression FixedLength(SyntaxNode syntax, BoundExpression array)
    {
        BoundLiteral length = IntLiteral(syntax, array.Type.FixedLength);
        return array.HasSideEffects ? Block(syntax, [Statement(array)], length) : length;
    }

    /// <summary>
    /// A span of a fixed array that a program asks for. A place that can change is reached where it is; a
    /// <c>let</c> or a parameter cannot change, and a span could change it, so the span points to a copy, until
    /// read-only spans exist.
    /// </summary>
    private BoundExpression MakeFixedSpan(BoundExpression array, SyntaxNode syntax) =>
        IsChangeable(array) ? FixedView(array, syntax) : CopyView(array, syntax);

    /// <summary>A span of a copy of the value in the memory of the frame, for the block.</summary>
    private BoundExpression CopyView(BoundExpression array, SyntaxNode syntax)
    {
        var reference = new BoundReference(syntax, null, array, RefKind.In, array.Type);
        return WithScope(SpanOfFixed(syntax, reference, array.Type), _blockDepth);
    }

    /// <summary>
    /// A view of the elements of a fixed array where they are: a local in the memory area, a copy of a
    /// parameter, a global, a field of an object or an element, whose object or array a variable of the block
    /// holds. A value that is no place is copied to the memory of the frame.
    /// </summary>
    private BoundExpression FixedView(BoundExpression array, SyntaxNode syntax)
    {
        var statements = new List<BoundStatement>();
        int scope = _blockDepth;
        _throughCollection = false;
        BoundExpression? place = ViewedPlace(array, statements, ref scope);
        BoundReference reference = place is null
            ? new BoundReference(syntax, null, array, RefKind.In, array.Type)
            : new BoundReference(syntax, place, null, RefKind.In, array.Type); // Taking the address reads the variable; writes go through the span.
        BoundExpression view = WithScope(Block(syntax, statements, SpanOfFixed(syntax, reference, array.Type)), place is null ? _blockDepth : scope);
        if (place is not null && _throughCollection)
        {
            (_collectionViews ??= []).Add(view);
        }

        return view;
    }

    /// <summary>
    /// <c>l[i].a[j] = v</c> and <c>l[i].a[j] op= v</c>, where <c>a</c> is a fixed array in an item of a list or a
    /// value of a map: the collection and the indexes, then the value, then the view, since the value may make
    /// the collection grow and replace its array. Null for any other store.
    /// </summary>
    private BoundExpression? StoreThroughCollection(SyntaxNode syntax, BoundExpression place, BoundExpression value, Func<BoundExpression, BoundExpression, BoundExpression> store)
    {
        if (place is not BoundElementAccess { Array: BoundBlockExpression view } element || _collectionViews?.Contains(view) != true
            || value is BoundLiteral or BoundVariableExpression || value.Constant is not null)
        {
            return null;
        }

        var statements = new List<BoundStatement>(view.Statements);
        BoundExpression index = Steady(element.Index) ? element.Index : Held(statements, element.Index, "<index>");
        BoundExpression held = Held(statements, value, "<value>");
        var target = new BoundElementAccess(element.Syntax, view.Value, index);
        _fixedViews![view.Value] = _fixedViews[view];
        return Block(syntax, statements, store(target, held));
    }

    private BoundCall SpanOfFixed(SyntaxNode syntax, BoundReference reference, TypeSymbol type) =>
        new(syntax, IntrinsicFunctions.SpanOfFixed, [reference, IntLiteral(syntax, type.FixedLength)], [], type.ElementType!.SpanOf);

    /// <summary>
    /// The place a view points into, its object or array held by a variable of the block; null for a value
    /// that is no place. <paramref name="scope"/> becomes how long the memory lives.
    /// </summary>
    private BoundExpression? ViewedPlace(BoundExpression place, List<BoundStatement> statements, ref int scope)
    {
        switch (place)
        {
            case BoundElementAccess { Array: BoundFieldAccess { Field.Owner.ListElement: not null } or BoundFieldAccess { Field.Owner.MapKey: not null } } item:
            {
                // An item of a list or a value of a map: the collection is held, and its array read when the view is made.
                var items = (BoundFieldAccess)item.Array;
                scope = HeldOwner(items.Receiver, statements, out BoundExpression collection);
                BoundExpression index = Steady(item.Index) ? item.Index : Held(statements, item.Index, "<index>");
                _throughCollection = true;
                return new BoundElementAccess(item.Syntax, new BoundFieldAccess(items.Syntax, collection, items.Member, items.Field, items.Name), index);
            }

            case BoundFieldAccess { Receiver.Type.IsClass: true } access:
                scope = HeldOwner(access.Receiver, statements, out BoundExpression owner);
                return new BoundFieldAccess(access.Syntax, owner, access.Member, access.Field, access.Name);
            case BoundFieldAccess { Receiver.Type.IsReference: false, Receiver.Type.IsSpan: false } access:
                return ViewedPlace(access.Receiver, statements, ref scope) is { } receiver
                    ? new BoundFieldAccess(access.Syntax, receiver, access.Member, access.Field, access.Name)
                    : null;
            case BoundElementAccess element when element.Array.Type.IsSpan:
            {
                scope = SpanScope(element.Array);
                BoundExpression span = HeldSpan(statements, element.Array);
                return new BoundElementAccess(element.Syntax, span, Steady(element.Index) ? element.Index : Held(statements, element.Index, "<index>"));
            }

            case BoundElementAccess { Array.Type.IsArray: true } element:
            {
                scope = HeldOwner(element.Array, statements, out BoundExpression heldArray);
                return new BoundElementAccess(element.Syntax, heldArray, Steady(element.Index) ? element.Index : Held(statements, element.Index, "<index>"));
            }

            case BoundVariableExpression { Variable: LocalSymbol { IsByReference: true } }:
                // The variable of a for ref: an element that the loop keeps alive.
                return place;
            case BoundVariableExpression { Variable: LocalSymbol { IsWeak: false } local }:
                local.IsAddressTaken = true;
                scope = 0;
                return place;
            case BoundVariableExpression { Variable: ParameterSymbol { IsByReference: true } }:
            case BoundVariableExpression { Variable: GlobalSymbol }:
                scope = -1;
                return place;
            case BoundVariableExpression { Variable: ParameterSymbol { Ordinal: < 0, IsMutable: true } self }:
                // this of a method that changes it: in memory, while the method runs.
                if (self.Type.HasReferences)
                {
                    Error(Codes.NotSupportedYet, place.Syntax, "views of the fixed arrays of this in a method that changes a struct with references");
                }

                self.IsInMemory = true;
                scope = 0;
                return place;
            case BoundVariableExpression { Variable: ParameterSymbol parameter }:
                scope = 0;
                return new BoundVariableExpression(place.Syntax, ParameterCopy(parameter, place.Syntax));
            default:
                return null;
        }
    }

    /// <summary>
    /// The object or array of a place, in a variable that the block keeps alive: as it is when a parameter or a
    /// <c>let</c> holds it. Gives the scope of the memory.
    /// </summary>
    private int HeldOwner(BoundExpression owner, List<BoundStatement> statements, out BoundExpression held)
    {
        switch (owner)
        {
            case BoundVariableExpression { Variable: ParameterSymbol { IsByReference: false, IsMutable: false } }:
                held = owner;
                return 0;
            case BoundVariableExpression { Variable: LocalSymbol { IsMutable: false, IsWeak: false, IsByReference: false } local }:
                held = owner;
                KeepAlive(owner.Syntax, local);
                return _blockDepth;
            default:
                held = Held(statements, owner, "<owner>");
                KeepAlive(owner.Syntax, (LocalSymbol)((BoundVariableExpression)held).Variable);
                return _blockDepth;
        }
    }

    /// <summary>The copy in the memory area of a parameter whose elements a view reaches, made once.</summary>
    private LocalSymbol ParameterCopy(ParameterSymbol parameter, SyntaxNode syntax)
    {
        _parameterCopies ??= [];
        if (!_parameterCopies.TryGetValue(parameter, out LocalSymbol? copy))
        {
            copy = new LocalSymbol("<" + parameter.Name + ">", Source, syntax.Span, parameter.Type, isMutable: false) { IsAddressTaken = true };
            _parameterCopies.Add(parameter, copy);
        }

        return copy;
    }

    /// <summary>The body with the copies of the parameters that views reach first.</summary>
    private BoundBlock WithParameterCopies(BoundBlock body)
    {
        if (_parameterCopies is not { Count: > 0 } copies)
        {
            return body;
        }

        var statements = new List<BoundStatement>(copies.Count + body.Statements.Count);
        foreach ((ParameterSymbol parameter, LocalSymbol copy) in copies)
        {
            statements.Add(new BoundLocalDeclaration(body.Syntax, copy, new BoundVariableExpression(body.Syntax, parameter)));
        }

        statements.AddRange(body.Statements);
        return new BoundBlock(body.Syntax, statements);
    }

    /// <summary>Whether a place can be changed, as <see cref="CanChange"/> says, without reporting anything.</summary>
    private bool IsChangeable(BoundExpression place) => place switch
    {
        BoundVariableExpression { Variable: var variable } => variable.IsMutable,
        BoundFieldAccess { Receiver.Type: { IsSpan: true } or { IsView: true } } or BoundElementAccess { Array.Type.IsView: true } => false,
        BoundFieldAccess access => (access.Field is not { IsMutable: false } || IsConstructorThis(access.Receiver))
            && (access.Receiver.Type.IsClass || IsChangeable(access.Receiver)),
        BoundElementAccess element when _fixedViews is { } views && views.TryGetValue(element.Array, out BoundExpression? array) => IsChangeable(array),
        BoundElementAccess => true,
        _ => false,
    };

    /// <summary>The fixed array whose view an element is of, when the binder made the view to reach it.</summary>
    private BoundExpression? FixedArrayOf(BoundElementAccess element) =>
        _fixedViews is { } views && views.TryGetValue(element.Array, out BoundExpression? array) ? array : null;
}
