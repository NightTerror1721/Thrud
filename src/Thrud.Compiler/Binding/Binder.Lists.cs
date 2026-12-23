using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// <c>List&lt;T&gt;</c>, a class of the compiler with an array of items and a count
/// (<see cref="StructSymbol.ListElement"/>). Items, <c>length</c>, <c>add</c> and <c>for</c> are bound as
/// accesses to its fields and to the elements of its array, so they cost what those cost; what moves many
/// items, or makes the array larger, is an intrinsic of the runtime.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>Members of lists that the library will have and this compiler does not build yet.</summary>
    private static readonly HashSet<string> s_laterListMembers =
    [
        "addAll", "remove", "removeWhere", "contains", "indexOf", "find", "findIndex", "filter", "map", "any",
        "all", "count", "sum", "min", "max", "minBy", "maxBy", "reduce", "sort", "sortBy", "sorted", "reversed",
        "distinct", "indexed", "join", "equals", "clone", "toList",
    ];

    /// <summary>
    /// How many calls bound so far may run code that changes a list: calls of functions, methods, constructors
    /// and accessors, and the members of lists that change their length. A <c>for</c> over a list whose body
    /// adds none walks its array as it is.
    /// </summary>
    private int _codeCalls;

    private static BoundFieldAccess ItemsOf(SyntaxNode syntax, BoundExpression list)
    {
        FieldSymbol items = list.Type.Class!.ListItems;
        return new BoundFieldAccess(syntax, list, items.Member, items, items.Name);
    }

    private static BoundFieldAccess CountOf(SyntaxNode syntax, BoundExpression list)
    {
        FieldSymbol count = list.Type.Class!.ListCount;
        return new BoundFieldAccess(syntax, list, count.Member, count, count.Name);
    }

    private static BoundLiteral IntLiteral(SyntaxNode syntax, int value) => new(syntax, ConstantValue.Integer(TypeSymbol.I32, (ulong)(long)value));

    private static BoundExpression Plus(SyntaxNode syntax, BoundExpression value, int amount) =>
        new BoundBinary(syntax, amount < 0 ? BinaryOperator.Subtract : BinaryOperator.Add, value, IntLiteral(syntax, Math.Abs(amount)), TypeSymbol.I32, null);

    private static BoundExpression IsZero(SyntaxNode syntax, BoundExpression value) =>
        new BoundBinary(syntax, BinaryOperator.Equal, value, IntLiteral(syntax, 0), TypeSymbol.Bool, null);

    private static BoundExpression NotZero(SyntaxNode syntax, BoundExpression value) =>
        new BoundBinary(syntax, BinaryOperator.NotEqual, value, IntLiteral(syntax, 0), TypeSymbol.Bool, null);

    /// <summary>The value of a member that gives nothing: its block is only for its statements.</summary>
    private static BoundLiteral NoValue(SyntaxNode syntax) => new(syntax, new ConstantValue(TypeSymbol.Void, 0));

    private static BoundExpressionStatement Statement(BoundExpression expression) => new(expression.Syntax, expression);

    /// <summary>A list that can be read again in the same member, with nothing in between: a variable, or a field of one.</summary>
    private static bool Rereadable(BoundExpression list) => list switch
    {
        BoundConversion { IsSameReference: true } seen => Rereadable(seen.Operand),
        BoundVariableExpression { Variable.IsWeak: false } => true,
        BoundFieldAccess { Field.IsWeak: false } access => Rereadable(access.Receiver),
        _ => false,
    };

    /// <summary>Computes a value once, into a local of the block being built, and gives the read of it.</summary>
    private BoundExpression Held(List<BoundStatement> statements, BoundExpression value, string name)
    {
        var local = new LocalSymbol(name, Source, value.Syntax.Span, value.Type, isMutable: false);
        statements.Add(new BoundLocalDeclaration(value.Syntax, local, value));
        return new BoundVariableExpression(value.Syntax, local);
    }

    private BoundExpression Block(SyntaxNode syntax, List<BoundStatement> statements, BoundExpression value)
    {
        if (statements.Count == 0)
        {
            return value;
        }

        MarkValueBranches();
        return new BoundBlockExpression(syntax, statements, value);
    }

    private static bool PlainArguments(IReadOnlyList<ArgumentSyntax> arguments, int count) =>
        arguments.Count == count && arguments.All(a => a.Name is null && a.Modifier is null && a.Value is ExpressionSyntax);

    // Making lists.

    /// <summary><c>List&lt;T&gt;()</c>, or <c>List()</c> where a list is expected: empty, with an array of no items.</summary>
    private BoundExpression BindListCreation(InvocationSyntax syntax, TypeSyntax? elementSyntax, TypeSymbol? target)
    {
        TypeSymbol? element = elementSyntax is null ? null : BindValueType(elementSyntax);
        if (element is null && target?.NonNull is { IsList: true } expected)
        {
            element = expected.ListElement;
        }

        if (syntax.Arguments.Arguments.Items.Count > 0)
        {
            foreach (ArgumentSyntax argument in syntax.Arguments.Arguments.Items)
            {
                if (argument.Value is ExpressionSyntax value)
                {
                    BindValue(value, null);
                }
            }

            Error(Codes.NoMatchingOverload, syntax, "List", "()");
            return new BoundErrorExpression(syntax);
        }

        if (element is null)
        {
            Error(Codes.ListElementType, syntax.Target);
            return new BoundErrorExpression(syntax);
        }

        return element.IsError
            ? new BoundErrorExpression(syntax)
            : NewList(syntax, element.ListOf, new BoundNewArray(syntax, element.ArrayOf, IntLiteral(syntax, 0)), 0);
    }

    /// <summary>
    /// A new list of the array given, whose first <paramref name="count"/> elements are its items:
    /// <c>{ let &lt;list&gt; = List(); &lt;list&gt;.items = array; &lt;list&gt;.count = count; &lt;list&gt; }</c>.
    /// </summary>
    private BoundExpression NewList(SyntaxNode syntax, TypeSymbol type, BoundExpression items, int count)
    {
        var statements = new List<BoundStatement>();
        BoundExpression list = Held(statements, new BoundCall(syntax, type.Class!.ListConstructor!, [], []), "<list>");
        statements.Add(Statement(new BoundAssignment(syntax, ItemsOf(syntax, list), items)));
        if (count > 0)
        {
            statements.Add(Statement(new BoundAssignment(syntax, CountOf(syntax, list), IntLiteral(syntax, count))));
        }

        return Block(syntax, statements, list);
    }

    /// <summary><c>[a, b]</c> or <c>[0: a, 3: b]</c> where a list is expected: the array of the literal, used whole.</summary>
    private BoundExpression BindListLiteral(ExpressionSyntax syntax, TypeSymbol list)
    {
        BoundExpression items = BindCollectionLiteral(syntax, list.ListElement!.ArrayOf);
        return items is BoundArrayLiteral literal ? AsNew(NewList(syntax, list, literal, literal.Length), list) : items;
    }

    /// <summary>A collection just made, which no one else has: of constant items, it is a constant as it is.</summary>
    private static BoundExpression AsNew(BoundExpression made, TypeSymbol type) => type.View == ViewKind.Const ? Seen(made, type) : made;

    /// <summary><c>[a, b]</c> where nothing is expected: a list of the closest type that all the items share.</summary>
    private BoundExpression BindInferredList(CollectionExpressionSyntax syntax) =>
        BindInferredItems(syntax) is { } items ? NewList(syntax, items.Type.ElementType!.ListOf, items, items.Length) : new BoundErrorExpression(syntax);

    /// <summary>The items of <c>[a, b]</c> as an array of the closest type that they all share; null after an error.</summary>
    private BoundArrayLiteral? BindInferredItems(CollectionExpressionSyntax syntax)
    {
        var values = new List<BoundExpression>();
        bool failed = false;
        foreach (SyntaxNode item in syntax.Elements.Items)
        {
            if (item is SpreadElementSyntax spread)
            {
                Error(Codes.NotSupportedYet, spread, "spreads");
                BindValue(spread.Value, null);
                failed = true;
                continue;
            }

            BoundExpression value = BindValue((ExpressionSyntax)item, null);
            failed |= value.Type.IsError;
            values.Add(value);
        }

        if (failed)
        {
            return null;
        }

        if (values.Count == 0)
        {
            Error(Codes.ListElementType, syntax);
            return null;
        }

        BoundExpression probe = values[0];
        TypeSymbol common = probe.Type;
        for (int i = 1; i < values.Count; i++)
        {
            BoundExpression other = values[i];
            if (CommonType(ref probe, ref other) is not { } shared)
            {
                Error(Codes.ListElementTypes, values[i].Syntax, common.Name, values[i].Type.Name);
                return null;
            }

            common = shared;
        }

        if (!common.HasValue || common.Special == SpecialType.Null)
        {
            Error(Codes.ListElementType, syntax);
            return null;
        }

        if (RejectStackOnly(common, syntax))
        {
            return null;
        }

        var elements = new List<(int Position, BoundExpression Value)>(values.Count);
        for (int i = 0; i < values.Count; i++)
        {
            elements.Add((i, Convert(values[i], common, values[i].Syntax, isExplicit: false)));
        }

        return new BoundArrayLiteral(syntax, common.ArrayOf, values.Count, elements);
    }

    // Items.

    /// <summary>
    /// <c>list[i]</c>: an element of its array, at an index checked against the count first. A list that is not in
    /// a variable or a field is held, which it cannot be where it is assigned.
    /// </summary>
    private BoundExpression BindListElement(ElementAccessSyntax syntax, BoundExpression list)
    {
        IReadOnlyList<ExpressionSyntax> indexes = syntax.Indexes.Items;
        if (indexes.Count != 1)
        {
            Error(Codes.IndexCount, syntax, list.Type.Name, 1, indexes.Count);
            foreach (ExpressionSyntax extra in indexes)
            {
                BindValue(extra, null);
            }

            return new BoundErrorExpression(syntax);
        }

        if (indexes[0] is RangeExpressionSyntax range)
        {
            return BindSlice(syntax, list, range);
        }

        BoundExpression index = BindConverted(indexes[0], TypeSymbol.I32);
        if (index.Type.IsError)
        {
            return index;
        }

        var statements = new List<BoundStatement>();
        if (!Rereadable(list))
        {
            if (syntax == _placeSyntax)
            {
                Error(Codes.NotSupportedYet, syntax.Target, "assigning an item of a list that is not in a variable or a field");
                return new BoundErrorExpression(syntax);
            }

            list = Held(statements, list, "<list>");
        }

        var item = new BoundElementAccess(syntax, ItemsOf(syntax, list), CheckedIndex(syntax, index, list));
        return Block(syntax, statements, item);
    }

    /// <summary>An index of a list, which must be below its count. The element load checks the length of the array as well.</summary>
    private static BoundCheckedIndex CheckedIndex(SyntaxNode syntax, BoundExpression index, BoundExpression list) =>
        new(syntax, index, CountOf(syntax, list));

    // Members.

    private BoundExpression BindListProperty(MemberAccessSyntax syntax, BoundExpression list, string name, SyntaxToken nameToken)
    {
        if (syntax == _placeSyntax && name is "length" or "isEmpty" or "first" or "last")
        {
            Error(Codes.NotAssignable, syntax);
            return new BoundErrorExpression(syntax);
        }

        switch (name)
        {
            case "length":
                return CountOf(syntax, list);
            case "isEmpty":
                return IsZero(syntax, CountOf(syntax, list));
            case "first" or "last":
                return BindListEnd(syntax, list, name == "last");
            default:
                return ListMemberError(syntax, nameToken, list.Type, name);
        }
    }

    /// <summary><c>first</c> and <c>last</c>: the item, or null when the list is empty.</summary>
    private BoundExpression BindListEnd(SyntaxNode syntax, BoundExpression list, bool last)
    {
        var statements = new List<BoundStatement>();
        BoundExpression target = Rereadable(list) ? list : Held(statements, list, "<list>");
        BoundExpression count = last ? Held(statements, CountOf(syntax, target), "<count>") : CountOf(syntax, target);
        TypeSymbol result = list.Type.ListElement!.Nullable;
        var item = new BoundElementAccess(syntax, ItemsOf(syntax, target), last ? Plus(syntax, count, -1) : IntLiteral(syntax, 0));
        MarkValueBranches();
        // The null last, so that a ?? after it can take its place.
        var value = new BoundConditional(syntax, NotZero(syntax, count),
            Convert(item, result, syntax, isExplicit: false),
            Convert(new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Null, 0)), result, syntax, isExplicit: false), result);
        return Block(syntax, statements, value);
    }

    private BoundExpression ListMemberError(SyntaxNode syntax, SyntaxElement name, TypeSymbol type, string member)
    {
        if (s_laterListMembers.Contains(member))
        {
            Error(Codes.NotSupportedYet, syntax, $"List.{member}");
        }
        else
        {
            Error(Codes.NoMember, name, type.Name, member);
        }

        return new BoundErrorExpression(syntax);
    }

    /// <summary>The methods of a list.</summary>
    private BoundExpression BindListCall(InvocationSyntax syntax, BoundExpression list, MemberAccessSyntax member, IReadOnlyList<ArgumentSyntax> arguments)
    {
        string name = member.Name.ValueText;
        TypeSymbol element = list.Type.ListElement!;
        if (name is "add" or "insert" or "pop" or "clear" or "reserve" or "removeAt" or "removeSwap" && !CanChangeThrough(list, syntax, $"'{name}' changes it"))
        {
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        switch (name)
        {
            case "add" when PlainArguments(arguments, 1):
                _codeCalls++;
                return BindListAdd(syntax, list, BindConverted((ExpressionSyntax)arguments[0].Value, element));
            case "insert" when PlainArguments(arguments, 2):
                _codeCalls++;
                return BindListInsert(syntax, list, BindConverted((ExpressionSyntax)arguments[0].Value, TypeSymbol.I32), BindConverted((ExpressionSyntax)arguments[1].Value, element));
            case "pop" when arguments.Count == 0:
                _codeCalls++;
                return BindListPop(syntax, list);
            case "clear" when arguments.Count == 0:
                _codeCalls++;
                return CallOf(syntax, IntrinsicFunctions.ListTruncate, list, IntLiteral(syntax, 0));
            case "reserve" or "removeAt" or "removeSwap" when PlainArguments(arguments, 1):
            {
                _codeCalls++;
                BoundExpression number = BindConverted((ExpressionSyntax)arguments[0].Value, TypeSymbol.I32);
                if (number.Type.IsError)
                {
                    return number;
                }

                FunctionSymbol function = name switch
                {
                    "reserve" => IntrinsicFunctions.ListGrow,
                    "removeAt" => IntrinsicFunctions.ListRemoveAt,
                    _ => IntrinsicFunctions.ListRemoveSwap,
                };
                return CallOf(syntax, function, list, number);
            }

            case "toArray" when arguments.Count == 0:
                return new BoundCall(syntax, IntrinsicFunctions.ListToArray, [list], [], element.ArrayOf);
            default:
                foreach (ArgumentSyntax argument in arguments)
                {
                    if (argument.Value is ExpressionSyntax value)
                    {
                        BindValue(value, null);
                    }
                }

                string? signature = name switch
                {
                    "add" => $"({element.Name})",
                    "insert" => $"(int, {element.Name})",
                    "pop" or "clear" or "toArray" => "()",
                    "reserve" or "removeAt" or "removeSwap" => "(int)",
                    _ => null,
                };
                if (signature is not null)
                {
                    Error(Codes.NoMatchingOverload, syntax, $"List.{name}", signature);
                    return new BoundErrorExpression(syntax);
                }

                return ListMemberError(syntax, member.Name, list.Type, name);
        }
    }

    /// <summary>
    /// <c>list.add(x)</c>: <c>{ let &lt;n&gt; = list.count; if &lt;n&gt; == list.items.length { grow(list, &lt;n&gt; + 1) }
    /// list.items[&lt;n&gt;] = x; list.count = &lt;n&gt; + 1 }</c>. The list and the item are evaluated first, in that
    /// order, and held when reading them again could give something else.
    /// </summary>
    private BoundExpression BindListAdd(SyntaxNode syntax, BoundExpression list, BoundExpression value)
    {
        if (value.Type.IsError)
        {
            return value;
        }

        var statements = new List<BoundStatement>();
        BoundExpression target = HeldList(statements, list, value);
        BoundExpression item = Steady(value) ? value : Held(statements, value, "<item>");
        BoundExpression count = Held(statements, CountOf(syntax, target), "<count>");
        var full = new BoundBinary(syntax, BinaryOperator.Equal, count, new BoundArrayLength(syntax, ItemsOf(syntax, target)), TypeSymbol.Bool, null);
        statements.Add(new BoundIf(syntax, full, Statement(CallOf(syntax, IntrinsicFunctions.ListGrow, target, Plus(syntax, count, 1))), null));
        statements.Add(Statement(new BoundAssignment(syntax, new BoundElementAccess(syntax, ItemsOf(syntax, target), count), item)));
        statements.Add(Statement(new BoundAssignment(syntax, CountOf(syntax, target), Plus(syntax, count, 1))));
        return Block(syntax, statements, NoValue(syntax));
    }

    /// <summary><c>list.insert(i, x)</c>: the runtime makes room at <c>i</c>, then <c>x</c> is stored there.</summary>
    private BoundExpression BindListInsert(SyntaxNode syntax, BoundExpression list, BoundExpression index, BoundExpression value)
    {
        if (index.Type.IsError || value.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        var statements = new List<BoundStatement>();
        BoundExpression target = HeldList(statements, list, Steady(index) ? value : index);
        BoundExpression at = Steady(index) ? index : Held(statements, index, "<i>");
        BoundExpression item = Steady(value) ? value : Held(statements, value, "<item>");
        statements.Add(Statement(CallOf(syntax, IntrinsicFunctions.ListInsert, target, at)));
        statements.Add(Statement(new BoundAssignment(syntax, new BoundElementAccess(syntax, ItemsOf(syntax, target), at), item)));
        return Block(syntax, statements, NoValue(syntax));
    }

    /// <summary>
    /// <c>list.pop()</c>: <c>&lt;n&gt; == 0 ? null : { let &lt;item&gt; = list.items[&lt;n&gt; - 1]; truncate(list, &lt;n&gt; - 1); &lt;item&gt; }</c>.
    /// The item is copied out before its place is released.
    /// </summary>
    private BoundExpression BindListPop(SyntaxNode syntax, BoundExpression list)
    {
        var statements = new List<BoundStatement>();
        BoundExpression target = Rereadable(list) ? list : Held(statements, list, "<list>");
        BoundExpression count = Held(statements, CountOf(syntax, target), "<count>");
        TypeSymbol result = list.Type.ListElement!.Nullable;
        var taken = new List<BoundStatement>();
        BoundExpression item = Held(taken, new BoundElementAccess(syntax, ItemsOf(syntax, target), Plus(syntax, count, -1)), "<item>");
        taken.Add(Statement(CallOf(syntax, IntrinsicFunctions.ListTruncate, target, Plus(syntax, count, -1))));
        MarkValueBranches();
        // The null last, so that a ?? after it can take its place.
        var value = new BoundConditional(syntax, NotZero(syntax, count),
            new BoundBlockExpression(syntax, taken, Convert(item, result, syntax, isExplicit: false)),
            Convert(new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Null, 0)), result, syntax, isExplicit: false), result);
        return Block(syntax, statements, value);
    }

    /// <summary>
    /// The list of a member that reads it more than once: as it is when it is a variable or a field of one and
    /// <paramref name="next"/>, evaluated after it, cannot change it; held otherwise.
    /// </summary>
    private BoundExpression HeldList(List<BoundStatement> statements, BoundExpression list, BoundExpression next) =>
        Rereadable(list) && (Steady(list) || Steady(next) || !next.HasSideEffects) ? list : Held(statements, list, "<list>");

    // For.

    /// <summary>
    /// <c>for x in list</c>: a counter up to the count it had when the loop started. When the body calls nothing
    /// that could change the list, the array is read once and walked as an array is; otherwise each turn checks
    /// that the count is the same, and throws <c>InvalidOperationException</c> if it is not, before it reads the item.
    /// </summary>
    private BoundStatement BindForList(ForStatementSyntax syntax, BoundExpression list)
    {
        SyntaxNode at = syntax.Collection;
        var before = new List<BoundStatement>();
        BoundExpression held = Steady(list) ? list : Held(before, list, "<list>");
        var index = new LocalSymbol("<i>", Source, at.Span, TypeSymbol.I32, isMutable: false);
        TypeSymbol element = list.Type.ListElement!;

        bool byReference = syntax.RefKeyword is not null;
        Scope? saved = _scope;
        _scope = new Scope(_scope);
        LocalSymbol variable = ForVariable(syntax, element, byReference);

        ForgetAssignedIn(syntax);
        int calls = _codeCalls;
        LoopContext loop = EnterLoop(syntax.Label);
        BoundStatement body = BindEmbedded(syntax.Body);
        LeaveLoop();
        _scope = saved;
        bool mayChange = _codeCalls != calls;

        BoundExpression count = Held(before, CountOf(at, held), "<count>");
        var position = new BoundVariableExpression(syntax.Binding, index);
        var each = new List<BoundStatement>();
        BoundExpression item;
        LocalSymbol? turnItems = null;
        if (mayChange)
        {
            var changed = new BoundBinary(at, BinaryOperator.NotEqual, CountOf(at, held), count, TypeSymbol.Bool, null);
            each.Add(new BoundIf(at, changed, Statement(CallOf(at, IntrinsicFunctions.CollectionModified)), null));
            if (byReference)
            {
                // The address points into the array of this turn, which the body may replace: it is held to the
                // end of the turn.
                var items = (BoundVariableExpression)Held(each, ItemsOf(syntax.Binding, held), "<items>");
                turnItems = (LocalSymbol)items.Variable;
                item = new BoundElementAccess(syntax.Binding, items, position);
            }
            else
            {
                item = new BoundElementAccess(syntax.Binding, ItemsOf(syntax.Binding, held), position);
            }
        }
        else
        {
            item = new BoundElementAccess(syntax.Binding, Held(before, ItemsOf(at, held), "<items>"), position);
            variable.IsElementOfFor = !byReference;
        }

        each.Add(new BoundLocalDeclaration(syntax.Binding, variable, byReference ? new BoundReference(syntax.Binding, item, null, RefKind.Ref, element) : item));
        each.Add(body);
        if (turnItems is not null)
        {
            each.Add(new BoundKeepAlive(syntax.Body, turnItems));
        }
        before.Add(new BoundForRange(syntax, index, IntLiteral(at, 0), count, isInclusive: false, new BoundBlock(syntax.Body, each), loop.Break, loop.Continue));
        return new BoundBlock(syntax, before);
    }
}
