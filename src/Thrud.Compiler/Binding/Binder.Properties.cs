using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>Properties and indexers: a read is a call of the getter, or the storage itself; an assignment, a place.</summary>
internal sealed partial class Binder
{
    /// <summary>The target of the assignment being bound: a property there is a place, not a read.</summary>
    private ExpressionSyntax? _placeSyntax;

    /// <summary>The name of a property in messages: <c>Player.hp</c>, or <c>Player[…]</c> for an indexer.</summary>
    private static string Display(PropertySymbol property) =>
        property.IsIndexer ? $"{property.Owner.Name}[…]" : $"{property.Owner.Name}.{property.Name}";

    /// <summary>
    /// A use of a property on a receiver, or on the type for a static one: the place when it is the target
    /// being assigned, otherwise a read.
    /// </summary>
    private BoundExpression BindProperty(ExpressionSyntax syntax, BoundExpression? receiver, PropertySymbol property, IReadOnlyList<BoundExpression> arguments, SyntaxElement at)
    {
        // Its accessors may run code, also an automatic one that a subclass overrides.
        _codeCalls++;
        if (!CanSee(property, property.Owner, property.IsPrivate, property.IsProtected, at))
        {
            return new BoundErrorExpression(syntax);
        }

        // super.p: the parent's own accessors.
        bool direct = receiver is BoundConversion { Syntax: KeywordExpressionSyntax { Kind: SyntaxKind.SuperExpression } };
        if (direct && (property.Getter ?? property.Setter) is { IsAbstract: true } missing)
        {
            Error(Codes.SuperAbstract, at, property.Name, property.Owner.Name);
            return new BoundErrorExpression(syntax);
        }

        if (receiver is not null && property.Owner.IsExtension)
        {
            receiver = AsExtended(receiver, property.Owner, syntax);
            if (receiver.Type.IsError)
            {
                return receiver;
            }
        }
        else if (ValueBehind(receiver) is { } value)
        {
            // A struct in generic code: its own property or field, reached without boxing it.
            if (_owner.ImplementationOf(value.Type.Struct!, property) is not { } own)
            {
                return new BoundErrorExpression(syntax);
            }

            (property, receiver) = (own, value);
        }

        if (syntax == _placeSyntax)
        {
            return new BoundPropertyAccess(syntax, receiver, property, arguments, direct);
        }

        if (property.Getter is not { } getter)
        {
            Error(Codes.PropertyWithoutGet, at, Display(property));
            return new BoundErrorExpression(syntax);
        }

        if (!CanSee(getter, property.Owner, getter.IsPrivate, getter.IsProtected, at))
        {
            return new BoundErrorExpression(syntax);
        }

        UseAccessor(syntax, getter, direct);
        return Get(syntax, receiver, getter, arguments, direct);
    }

    /// <summary>Notes the call of an accessor, or of a function of an event, of a generic type.</summary>
    private void UseAccessor(SyntaxNode syntax, FunctionSymbol accessor, bool direct)
    {
        if (accessor.Generic is null && accessor.Default is null)
        {
            return;
        }

        if (accessor.AccessorGlobal is { } global)
        {
            NeedsActualStorage(global);
        }
        else if (accessor.AccessorField is null || (accessor.IsVirtual && !direct))
        {
            NeedsActualContract(accessor);
            _owner.Use(accessor, syntax, noHandles: _enclosing is not null, isDispatched: !direct && accessor.NeedsDispatch);
        }
    }

    /// <summary>
    /// A call of a getter, or the field or global it reads when it is an automatic one that nothing overrides:
    /// that costs what a field costs.
    /// </summary>
    internal static BoundExpression Get(SyntaxNode syntax, BoundExpression? receiver, FunctionSymbol getter, IReadOnlyList<BoundExpression> arguments, bool direct = false)
    {
        if ((!getter.IsVirtual || direct) && getter.AccessorField is { } field && receiver is not null)
        {
            return new BoundFieldAccess(syntax, receiver, field.Member, field, field.Name);
        }

        if (getter.AccessorGlobal is { } global)
        {
            return new BoundVariableExpression(syntax, global);
        }

        return direct && getter.IsVirtual
            ? new BoundDirectCall(syntax, getter, arguments, [], receiver!)
            : BoundCall.Create(syntax, getter, arguments, [], receiver);
    }

    /// <summary>A call of a setter, or an assignment of the field or global of an automatic one.</summary>
    internal static BoundExpression Set(SyntaxNode syntax, BoundExpression? receiver, FunctionSymbol setter, IReadOnlyList<BoundExpression> arguments, BoundExpression value, bool direct = false)
    {
        if ((!setter.IsVirtual || direct) && setter.AccessorField is { } field && receiver is not null)
        {
            return new BoundAssignment(syntax, new BoundFieldAccess(syntax, receiver, field.Member, field, field.Name), value);
        }

        if (setter.AccessorGlobal is { } global)
        {
            return new BoundAssignment(syntax, global, value);
        }

        return direct && setter.IsVirtual
            ? new BoundDirectCall(syntax, setter, [.. arguments, value], [], receiver!)
            : BoundCall.Create(syntax, setter, [.. arguments, value], [], receiver);
    }

    /// <summary>A property named alone inside its type: of <c>this</c>, or of the type when it is static.</summary>
    private BoundExpression BindImplicitProperty(NameExpressionSyntax syntax, PropertySymbol property)
    {
        if (property.IsStatic)
        {
            return BindProperty(syntax, null, property, [], syntax);
        }

        if (This is not { } self)
        {
            Error(Codes.InstanceThroughType, syntax, property.Name, property.Owner.Name);
            return new BoundErrorExpression(syntax);
        }

        BoundExpression receiver = ThisRead(syntax, self, implicitUse: true);
        return receiver.Type.IsError ? receiver : BindProperty(syntax, receiver, property, [], syntax);
    }

    /// <summary><c>value[i]</c>: the indexer of a class or a struct.</summary>
    private BoundExpression BindElementAccess(ElementAccessSyntax syntax)
    {
        if (syntax.OpenBracket.Kind != SyntaxKind.OpenBracket)
        {
            Error(Codes.NotSupportedYet, syntax.OpenBracket, $"'{syntax.OpenBracket.Text}'");
            return new BoundErrorExpression(syntax);
        }

        BoundExpression receiver = Constrained(BindReceiver(syntax.Target), ModuleBinder.IndexerName);
        TypeSymbol type = receiver.Type;
        if (type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (type.IsNullable)
        {
            Error(Codes.MaybeNull, syntax.Target, type.Name);
            return new BoundErrorExpression(syntax);
        }

        if (type.IsArray)
        {
            return BindArrayElement(syntax, receiver);
        }

        if (type.IsSpan)
        {
            return BindSpanElement(syntax, receiver);
        }

        if (type.IsFixedArray)
        {
            return BindFixedElement(syntax, receiver);
        }

        if (type.IsList)
        {
            return BindListElement(syntax, receiver);
        }

        if (type.IsMap)
        {
            return BindMapElement(syntax, receiver);
        }

        List<PropertySymbol> indexers = (type.Struct ?? type.Class) is { } owner ? [.. SeenOf(owner.Lookup(ModuleBinder.IndexerName)).OfType<PropertySymbol>()] : [];
        if (_owner.HasExtensions && ExtensionMembers(syntax, type, ModuleBinder.IndexerName) is { } added)
        {
            indexers = Recorded(syntax, ModuleBinder.IndexerName)?.Property is { } recorded ? [recorded] : [.. added.OfType<PropertySymbol>()];
            if (indexers.Count == 1)
            {
                Record(syntax, ModuleBinder.IndexerName, (indexers[0].Getter ?? indexers[0].Setter)!);
            }
        }

        if (indexers.Count == 0)
        {
            Error(Codes.NoIndexer, syntax.Target, type.Name);
            return new BoundErrorExpression(syntax);
        }

        if (indexers.Count > 1)
        {
            return BindOverloadedIndexer(syntax, receiver, indexers);
        }

        PropertySymbol indexer = indexers[0];
        IReadOnlyList<ParameterSymbol> parameters = (indexer.Getter ?? indexer.Setter)!.Parameters;
        int count = indexer.Getter is null ? parameters.Count - 1 : parameters.Count;
        IReadOnlyList<ExpressionSyntax> indexes = syntax.Indexes.Items;
        if (indexes.Count != count)
        {
            Error(Codes.IndexCount, syntax, type.Name, count, indexes.Count);
            return new BoundErrorExpression(syntax);
        }

        var arguments = new BoundExpression[count];
        for (int i = 0; i < count; i++)
        {
            arguments[i] = BindConverted(indexes[i], parameters[i].Type);
        }

        return BindProperty(syntax, receiver, indexer, arguments, syntax.OpenBracket);
    }

    /// <summary><c>array[i]</c>: one index, an <c>int</c>.</summary>
    private BoundExpression BindArrayElement(ElementAccessSyntax syntax, BoundExpression array)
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
            return BindSlice(syntax, array, range);
        }

        BoundExpression index = BindConverted(indexes[0], TypeSymbol.I32);
        return index.Type.IsError ? index : new BoundElementAccess(syntax, array, index);
    }

    /// <summary>The indexes of an accessor, without the value of a setter.</summary>
    private static IReadOnlyList<ParameterSymbol> IndexesOf(PropertySymbol indexer)
    {
        IReadOnlyList<ParameterSymbol> parameters = (indexer.Getter ?? indexer.Setter)!.Parameters;
        return indexer.Getter is null ? [.. parameters.Take(parameters.Count - 1)] : parameters;
    }

    /// <summary>
    /// <c>value[i]</c> with several indexers: the one whose index types the indexes convert to, the one they
    /// already have when several do.
    /// </summary>
    private BoundExpression BindOverloadedIndexer(ElementAccessSyntax syntax, BoundExpression receiver, List<PropertySymbol> indexers)
    {
        IReadOnlyList<ExpressionSyntax> indexes = syntax.Indexes.Items;
        var values = new BoundExpression[indexes.Count];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = BindValue(indexes[i], null);
            if (values[i].Type.IsError)
            {
                return new BoundErrorExpression(syntax);
            }
        }

        if (Recorded(syntax, ModuleBinder.IndexerName)?.Property is { } recorded)
        {
            indexers = [recorded];
        }

        List<PropertySymbol> fitting = [.. indexers.Where(x => IndexesOf(x) is var p && p.Count == values.Length && values.Select((v, i) => ConvertsImplicitly(v, p[i].Type)).All(ok => ok))];
        if (fitting.Count > 1)
        {
            List<PropertySymbol> exact = [.. fitting.Where(x => IndexesOf(x) is var p && values.Select((v, i) => v.Type.IsSameAs(p[i].Type)).All(ok => ok))];
            if (exact.Count == 1)
            {
                fitting = exact;
            }
        }

        if (fitting.Count == 0)
        {
            Error(Codes.NoMatchingOverload, syntax, Display(indexers[0]), string.Join(", ", values.Select(v => v.Type.Name)));
            return new BoundErrorExpression(syntax);
        }

        if (fitting.Count > 1)
        {
            Error(Codes.AmbiguousCall, syntax, Signature(fitting[0]), Signature(fitting[1]));
            return new BoundErrorExpression(syntax);
        }

        PropertySymbol indexer = fitting[0];
        Record(syntax, ModuleBinder.IndexerName, (indexer.Getter ?? indexer.Setter)!);
        IReadOnlyList<ParameterSymbol> parameters = IndexesOf(indexer);
        var arguments = new BoundExpression[values.Length];
        for (int i = 0; i < arguments.Length; i++)
        {
            arguments[i] = Convert(values[i], parameters[i].Type, indexes[i], isExplicit: false);
        }

        return BindProperty(syntax, receiver, indexer, arguments, syntax.OpenBracket);

        static string Signature(PropertySymbol indexer) => $"{indexer.Owner.Name}[{string.Join(", ", IndexesOf(indexer).Select(p => p.Type.Name))}]";
    }

    /// <summary>
    /// Whether a property can be assigned there: it has a <c>set</c> that the code sees, and a struct that it
    /// changes is a place that can change.
    /// </summary>
    private bool CanAssign(BoundPropertyAccess place, string action)
    {
        PropertySymbol property = place.Property;
        if (property.Setter is not { } setter)
        {
            Error(Codes.PropertyWithoutSet, place.Syntax, Display(property));
            return false;
        }

        if (!CanSee(setter, property.Owner, setter.IsPrivate, setter.IsProtected, place.Syntax))
        {
            return false;
        }

        UseAccessor(place.Syntax, setter, place.Direct);
        if (place.Receiver is not { } receiver || setter.IsReadonly)
        {
            return true;
        }

        return CanChangeThrough(receiver, place.Syntax, action) && (receiver.Type.IsClass || CanChange(receiver, wholeVariable: false, action));
    }

    /// <summary>The value of a place that was bound to be assigned; null if it cannot be read.</summary>
    private BoundExpression? ReadPlace(BoundExpression place) =>
        !CanRead(place) ? null
        : place is BoundPropertyAccess property ? Get(property.Syntax, property.Receiver, property.Property.Getter!, property.Arguments, property.Direct)
        : place;

    /// <summary>A compound assignment or an increment also reads the property.</summary>
    private bool CanRead(BoundExpression place)
    {
        if (place is BoundPropertyAccess { Property: { Getter: null } property })
        {
            Error(Codes.PropertyWithoutGet, place.Syntax, Display(property));
            return false;
        }

        if (place is BoundPropertyAccess { Property.Getter: { } getter } read)
        {
            UseAccessor(read.Syntax, getter, read.Direct);
        }

        return true;
    }

    /// <summary>
    /// The body of an accessor that only reads or writes its storage: an automatic one, or one that a field
    /// gives a property of an interface.
    /// </summary>
    private BoundBlock BindStorageAccessor(FunctionSymbol function)
    {
        SyntaxNode syntax = (SyntaxNode?)function.Declaration ?? ModuleBinder.Where(function.AccessorField!);
        BoundExpression? receiver = function.This is { } self ? new BoundVariableExpression(syntax, self) : null;
        if (function.AccessorGlobal is { } stored)
        {
            NeedsActualStorage(stored);
        }

        BoundExpression storage = function.AccessorGlobal is { } global
            ? new BoundVariableExpression(syntax, global)
            : new BoundFieldAccess(syntax, receiver!, function.AccessorField!.Member, function.AccessorField, function.AccessorField.Name);
        if (!function.IsSetter)
        {
            return new BoundBlock(syntax, [new BoundReturn(syntax, Released(storage))]);
        }

        var value = new BoundVariableExpression(syntax, function.Parameters[^1]);
        return new BoundBlock(syntax, [new BoundExpressionStatement(syntax, new BoundAssignment(syntax, storage, value))]);
    }
}
