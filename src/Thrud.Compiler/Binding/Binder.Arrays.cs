using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>Arrays: their creation, their literals and <c>for</c> over them.</summary>
internal sealed partial class Binder
{
    /// <summary>
    /// <c>Array&lt;T&gt;(n)</c>, <c>Array(n, fill: v)</c>: an array of <c>n</c> zeros, or of <c>v</c>. Without
    /// <c>&lt;T&gt;</c>, the type comes from <c>fill</c> or from the type expected.
    /// </summary>
    private BoundExpression BindArrayCreation(InvocationSyntax syntax, TypeSyntax? elementSyntax, TypeSymbol? target)
    {
        TypeSymbol? element = elementSyntax is null ? null : BindValueType(elementSyntax);
        if (element is null && target?.NonNull is { IsArray: true } expected)
        {
            element = expected.ElementType;
        }

        IReadOnlyList<ArgumentSyntax> arguments = syntax.Arguments.Arguments.Items;
        ArgumentSyntax? length = null, fill = null, generator = null;
        bool failed = false;
        foreach (ArgumentSyntax argument in arguments)
        {
            if (argument.Modifier is not null || argument.Value is not ExpressionSyntax)
            {
                Error(Codes.NotSupportedYet, argument, "this argument of Array");
                failed = true;
            }
            else if (argument.Name is null && length is null && fill is null)
            {
                length = argument;
            }
            else if (argument.Name is { ValueText: "fill" } && fill is null)
            {
                fill = argument;
            }
            else if (argument.Name is null && length is not null && fill is null && generator is null)
            {
                generator = argument;
            }
            else
            {
                Error(Codes.NoMatchingOverload, argument, "Array", "(int, fill: T) or (int, fn(int) -> T)");
                failed = true;
            }
        }

        BoundExpression count = length is null ? new BoundErrorExpression(syntax) : BindConverted((ExpressionSyntax)length.Value, TypeSymbol.I32);
        if (length is null && !failed)
        {
            Error(Codes.NoMatchingOverload, syntax, "Array", "()");
            failed = true;
        }

        BoundExpression? value = null;
        if (fill is not null)
        {
            var fillSyntax = (ExpressionSyntax)fill.Value;
            value = element is null ? BindValue(fillSyntax, null) : BindConverted(fillSyntax, element);
            element ??= value.Type;
            if (value.Type is { HasValue: false, IsError: false })
            {
                Error(Codes.TypeNotValid, fillSyntax, value.Type.Name);
                failed = true;
            }
        }

        BoundExpression? function = null;
        if (generator is not null)
        {
            function = BindGenerator((ExpressionSyntax)generator.Value, element);
            if (function.Type.IsError)
            {
                failed = true;
            }
            else if (function.Type.Signature is { } signature)
            {
                element ??= signature.Result;
            }
        }

        if (element is null)
        {
            Error(Codes.ArrayElementType, syntax.Target);
            return new BoundErrorExpression(syntax);
        }

        if (function is not null)
        {
            if (failed || element.IsError || count.Type.IsError)
            {
                return new BoundErrorExpression(syntax);
            }

            MarkValueBranches();
            return new BoundNewArray(syntax, element.ArrayOf, count, generator: function);
        }

        if (failed || element.IsError || count.Type.IsError || value is { Type.IsError: true })
        {
            return new BoundErrorExpression(syntax);
        }

        if (value is null && !HasZeroValue(element))
        {
            Error(Codes.ArrayNeedsZero, syntax, element.Name);
            return new BoundErrorExpression(syntax);
        }

        // A fill of zeros is what the VM does already.
        if (value is not null && IsZeroConstant(value))
        {
            value = null;
        }

        if (value is not null)
        {
            MarkValueBranches();
        }

        return new BoundNewArray(syntax, element.ArrayOf, count, value);
    }

    /// <summary>
    /// The function of <c>Array(n, f)</c>: <c>fn(int) -&gt; T</c>. A lambda without the type of the elements
    /// takes an <c>int</c>, and its result gives the type.
    /// </summary>
    private BoundExpression BindGenerator(ExpressionSyntax syntax, TypeSymbol? element)
    {
        if (element is not null && !element.IsError)
        {
            TypeSymbol expected = _owner.Module.FunctionType([TypeSymbol.I32], [RefKind.None], element);
            return BindConverted(syntax, expected);
        }

        BoundExpression function = syntax is LambdaExpressionSyntax lambda ? BindLambda(lambda, null, [TypeSymbol.I32]) : BindValue(syntax, null);
        if (function.Type.IsError)
        {
            return function;
        }

        if (function.Type.NonNull is not { IsFunction: true, Signature: { Sort: FunctionSort.Function, Parameters.Count: 1, Result.IsVoid: false } signature }
            || function.Type.IsNullable || signature.Kinds[0] != RefKind.None || !signature.Parameters[0].IsSameAs(TypeSymbol.I32))
        {
            Error(Codes.NoMatchingOverload, syntax, "Array", $"(int, {function.Type.Name})");
            return new BoundErrorExpression(syntax);
        }

        return function;
    }

    private static bool IsZeroConstant(BoundExpression value) =>
        value is BoundLiteral { Constant.Bits: 0 } && !value.Type.IsAggregate || value is BoundLiteral { Type.IsValueNullable: true, Constant.Bits: 0 };

    /// <summary>
    /// Whether zero bytes are a valid value of the type, as for a new array: numbers, <c>bool</c>, <c>char</c>,
    /// any <c>T?</c>, enums with a case 0 without data, and structs and tuples of those whose fields are not private.
    /// </summary>
    internal static bool HasZeroValue(TypeSymbol type) => type.Special switch
    {
        SpecialType.Nullable => true,
        SpecialType.Enum => type.Struct!.Cases.Exists(c => c.Value.Bits == 0),
        SpecialType.DataEnum => type.Struct!.Cases.Exists(c => c.Value.Bits == 0 && !c.HasData),
        SpecialType.Struct => type.Struct!.Fields.TrueForAll(f => !f.IsPrivate && HasZeroValue(f.Type)),
        SpecialType.Tuple => type.Elements.All(HasZeroValue),
        SpecialType.FixedArray => HasZeroValue(type.ElementType!),
        SpecialType.Class or SpecialType.Array or SpecialType.String or SpecialType.TypeParameter => false,
        _ => type.HasValue || type.IsError,
    };

    /// <summary>
    /// <c>[a, b]</c> or <c>[0: a, 3: b]</c> where an array is expected. Without one, it is a <c>List</c> or a
    /// <c>Map</c>, which come later.
    /// </summary>
    private BoundExpression BindCollectionLiteral(ExpressionSyntax syntax, TypeSymbol? target)
    {
        if (target?.NonNull is { IsList: true } list)
        {
            return BindListLiteral(syntax, list);
        }

        if (target?.NonNull is { IsMap: true } or { IsSet: true })
        {
            return BindMapLiteral(syntax, target.NonNull);
        }

        if (target is { IsFixedArray: true })
        {
            return BindFixedLiteral(syntax, target);
        }

        if (target is { IsSpan: true } && SpanLiteral(syntax, target) is { } span)
        {
            return span;
        }

        if (target?.NonNull is not { IsArray: true } && syntax is MapExpressionSyntax sequenceOfMap)
        {
            return BindInferredMap(sequenceOfMap);
        }

        if (target?.NonNull is not { IsArray: true } && syntax is CollectionExpressionSyntax sequenceOfList)
        {
            return BindInferredList(sequenceOfList);
        }

        if (target?.NonNull is not { IsArray: true } array)
        {
            Error(Codes.NotSupportedYet, syntax, syntax is MapExpressionSyntax ? "maps" : "lists");
            BindElementsForErrors(syntax);
            return new BoundErrorExpression(syntax);
        }

        TypeSymbol element = array.ElementType!;
        var elements = new List<(int Position, BoundExpression Value)>();
        bool failed = false;
        int length = 0;
        if (syntax is CollectionExpressionSyntax sequence)
        {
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
                elements.Add((length++, value));
            }
        }
        else
        {
            var map = (MapExpressionSyntax)syntax;
            var used = new HashSet<int>();
            foreach (SyntaxNode item in map.Entries.Items)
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

                if (key.Constant is not { } position || (int)position.Bits < 0 || !used.Add((int)position.Bits))
                {
                    Error(Codes.BadArrayPosition, entry.Key, TextOf(entry.Key));
                    failed = true;
                    continue;
                }

                elements.Add(((int)position.Bits, value));
                length = Math.Max(length, (int)position.Bits + 1);
            }

            if (!failed && elements.Count < length && !HasZeroValue(element))
            {
                Error(Codes.ArrayNeedsZero, syntax, element.Name);
                failed = true;
            }
        }

        return failed ? new BoundErrorExpression(syntax) : new BoundArrayLiteral(syntax, array, length, elements);
    }

    /// <summary>
    /// <c>for x in array</c>: <c>let &lt;array&gt; = array; for &lt;i&gt; in 0..&lt;array&gt;.length { let x = &lt;array&gt;[&lt;i&gt;]; … }</c>.
    /// The array is read once; each element is copied into <c>x</c> when its turn comes. A span is walked the
    /// same way, up to its length. With <c>for ref</c>, <c>x</c> is the address of the element instead.
    /// </summary>
    private BoundStatement BindForArray(ForStatementSyntax syntax, BoundExpression array)
    {
        // An array that a let or a parameter holds is walked as it is; any other one is held first, so the body
        // cannot replace it.
        bool isSpan = array.Type.IsSpan;
        LocalSymbol? held = array is BoundVariableExpression { Variable: ParameterSymbol { IsByReference: false, IsMutable: false } or LocalSymbol { IsMutable: false, IsByReference: false }, Variable.IsWeak: false }
            ? null
            : new LocalSymbol(isSpan ? "<span>" : "<array>", Source, syntax.Collection.Span, array.Type, isMutable: false) { SpanScope = isSpan ? SpanScope(array) : 0, WalksFixedArray = _fixedViews?.ContainsKey(array) == true };
        BoundExpression heldRead = held is null ? array : new BoundVariableExpression(syntax.Collection, held);
        var index = new LocalSymbol("<i>", Source, syntax.Collection.Span, TypeSymbol.I32, isMutable: false);
        TypeSymbol element = array.Type.ElementType!;
        bool byReference = syntax.RefKeyword is not null;

        Scope? saved = _scope;
        _scope = new Scope(_scope);
        LocalSymbol variable = ForVariable(syntax, element, byReference);
        ForgetAssignedIn(syntax);
        LoopContext loop = EnterLoop(syntax.Label);
        BoundStatement body = BindEmbedded(syntax.Body);
        LeaveLoop();
        _scope = saved;

        var item = new BoundElementAccess(syntax.Binding, heldRead, new BoundVariableExpression(syntax.Binding, index));
        if (!byReference)
        {
            variable.IsElementOfFor = true;
        }

        var take = new BoundLocalDeclaration(syntax.Binding, variable, byReference ? new BoundReference(syntax.Binding, item, null, RefKind.Ref, element) : item);
        var each = new BoundBlock(syntax.Body, [take, body]);
        var zero = new BoundLiteral(syntax.Collection, ConstantValue.Integer(TypeSymbol.I32, 0));
        BoundExpression length = isSpan ? SpanLength(syntax.Collection, heldRead) : new BoundArrayLength(syntax.Collection, heldRead);
        var loopStatement = new BoundForRange(syntax, index, zero, length, isInclusive: false, each, loop.Break, loop.Continue);
        return held is null ? loopStatement : new BoundBlock(syntax, [new BoundLocalDeclaration(syntax.Collection, held, array), loopStatement]);
    }

    /// <summary>
    /// The variable of a <c>for</c> over elements: a <c>let</c>, or with <c>for ref</c> the address of the element,
    /// through which it can be assigned.
    /// </summary>
    private LocalSymbol ForVariable(ForStatementSyntax syntax, TypeSymbol element, bool byReference)
    {
        switch (syntax.Binding)
        {
            case NameBindingSyntax name:
                var variable = new LocalSymbol(name.Name.ValueText, Source, name.Name.Span, element, isMutable: byReference) { IsByReference = byReference };
                if (!name.Name.IsMissing)
                {
                    Declare(variable, name.Name);
                }

                return variable;
            default:
                if (syntax.Binding is not DiscardBindingSyntax)
                {
                    Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
                }

                return new LocalSymbol("_", Source, syntax.Binding.Span, element, isMutable: byReference) { IsByReference = byReference };
        }
    }

    private void BindElementsForErrors(ExpressionSyntax syntax)
    {
        IEnumerable<SyntaxNode> items = syntax is CollectionExpressionSyntax sequence ? sequence.Elements.Items : ((MapExpressionSyntax)syntax).Entries.Items;
        foreach (SyntaxNode item in items)
        {
            switch (item)
            {
                case SpreadElementSyntax spread:
                    BindValue(spread.Value, null);
                    break;
                case MapEntrySyntax entry:
                    BindValue(entry.Key, null);
                    BindValue(entry.Value, null);
                    break;
                case ExpressionSyntax value:
                    BindValue(value, null);
                    break;
            }
        }
    }
}
