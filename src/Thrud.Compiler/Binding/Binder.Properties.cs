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
        if (!CanSee(property, property.Owner, property.IsPrivate, property.IsProtected, at))
        {
            return new BoundErrorExpression(syntax);
        }

        if (syntax == _placeSyntax)
        {
            return new BoundPropertyAccess(syntax, receiver, property, arguments);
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

        return Get(syntax, receiver, getter, arguments);
    }

    /// <summary>
    /// A call of a getter, or the field or global it reads when it is an automatic one that nothing overrides:
    /// that costs what a field costs.
    /// </summary>
    internal static BoundExpression Get(SyntaxNode syntax, BoundExpression? receiver, FunctionSymbol getter, IReadOnlyList<BoundExpression> arguments)
    {
        if (!getter.IsVirtual && getter.AccessorField is { } field && receiver is not null)
        {
            return new BoundFieldAccess(syntax, receiver, field.Member, field, field.Name);
        }

        if (getter.AccessorGlobal is { } global)
        {
            return new BoundVariableExpression(syntax, global);
        }

        return BoundCall.Create(syntax, getter, arguments, [], receiver);
    }

    /// <summary>A call of a setter, or an assignment of the field or global of an automatic one.</summary>
    internal static BoundExpression Set(SyntaxNode syntax, BoundExpression? receiver, FunctionSymbol setter, IReadOnlyList<BoundExpression> arguments, BoundExpression value)
    {
        if (!setter.IsVirtual && setter.AccessorField is { } field && receiver is not null)
        {
            return new BoundAssignment(syntax, new BoundFieldAccess(syntax, receiver, field.Member, field, field.Name), value);
        }

        if (setter.AccessorGlobal is { } global)
        {
            return new BoundAssignment(syntax, global, value);
        }

        return BoundCall.Create(syntax, setter, [.. arguments, value], [], receiver);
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

        return BindProperty(syntax, new BoundVariableExpression(syntax, self), property, [], syntax);
    }

    /// <summary><c>value[i]</c>: the indexer of a class or a struct.</summary>
    private BoundExpression BindElementAccess(ElementAccessSyntax syntax)
    {
        if (syntax.OpenBracket.Kind != SyntaxKind.OpenBracket)
        {
            Error(Codes.NotSupportedYet, syntax.OpenBracket, $"'{syntax.OpenBracket.Text}'");
            return new BoundErrorExpression(syntax);
        }

        BoundExpression receiver = BindValue(syntax.Target, null);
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

        if ((type.Struct ?? type.Class) is not { } owner || owner.Lookup(ModuleBinder.IndexerName) is not [PropertySymbol indexer])
        {
            Error(Codes.NoIndexer, syntax.Target, type.Name);
            return new BoundErrorExpression(syntax);
        }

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

        return place.Receiver is not { } receiver || receiver.Type.IsClass || setter.IsReadonly || CanChange(receiver, wholeVariable: false, action);
    }

    /// <summary>A compound assignment or an increment also reads the property.</summary>
    private bool CanRead(BoundExpression place)
    {
        if (place is BoundPropertyAccess { Property: { Getter: null } property })
        {
            Error(Codes.PropertyWithoutGet, place.Syntax, Display(property));
            return false;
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
        BoundExpression storage = function.AccessorGlobal is { } global
            ? new BoundVariableExpression(syntax, global)
            : new BoundFieldAccess(syntax, receiver!, function.AccessorField!.Member, function.AccessorField, function.AccessorField.Name);
        if (!function.IsSetter)
        {
            return new BoundBlock(syntax, [new BoundReturn(syntax, storage)]);
        }

        var value = new BoundVariableExpression(syntax, function.Parameters[^1]);
        return new BoundBlock(syntax, [new BoundExpressionStatement(syntax, new BoundAssignment(syntax, storage, value))]);
    }
}
