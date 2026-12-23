using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// <c>Span&lt;T&gt;</c>: a pointer to the first element and a length, two registers that own nothing. A span made
/// from an array or a list points into an array that a variable of the frame holds; the binder keeps that variable
/// alive to the end of the block where the span is made (<see cref="BoundKeepAlive"/>), and a span can only go
/// where it lives no longer: a variable of that block or an inner one, an argument, or the result of a function
/// when it comes from its span parameters.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>The keep-alives of the block being bound: one per variable that holds the array of a span.</summary>
    private List<BoundStatement>? _keepAlive;

    /// <summary>How many blocks are open in the function: the scope of a span made now.</summary>
    private int _blockDepth;

    /// <summary>The scope of the spans that the binder made, where it is not that of a variable.</summary>
    private Dictionary<BoundExpression, int>? _spanScopes;

    /// <summary>Members of spans that the library will have and this compiler does not build yet.</summary>
    private static readonly HashSet<string> s_laterSpanMembers = ["contains", "indexOf", "fill", "copyTo", "sort", "reverse", "equals"];

    /// <summary>Whether a value of <paramref name="from"/> converts to the span <paramref name="to"/>: an array or a list of the same elements.</summary>
    internal static bool IsSpanSource(TypeSymbol from, TypeSymbol to) =>
        to.IsSpan && ((from.IsArray || from.IsFixedArray ? from.ElementType : from.ListElement) is { } element)
        && (element.IsSameAs(to.ElementType!) ? TypeSymbol.Lends(from.View, to.View) : to.View >= ViewKind.Readonly && TypeSymbol.Lends(from.View, to.View) && KeepsRepresentation(element.As(ViewKind.Readonly), to.ElementType!));

    /// <summary>Reports a span where only locals, parameters and results can have one.</summary>
    private bool RejectStackOnly(TypeSymbol type, SyntaxNode syntax)
    {
        if (!type.IsStackOnly)
        {
            return false;
        }

        Error(Codes.StackOnlyPlace, syntax, type.Name);
        return true;
    }

    /// <summary>Binds the statements of a block with its own keep-alives, which go at its end.</summary>
    private List<BoundStatement> WithKeepAlives(Func<List<BoundStatement>> bind)
    {
        List<BoundStatement>? saved = _keepAlive;
        _keepAlive = null;
        _blockDepth++;
        List<BoundStatement> statements = bind();
        _blockDepth--;
        if (_keepAlive is { } keeps)
        {
            statements.AddRange(keeps);
        }

        _keepAlive = saved;
        return statements;
    }

    /// <summary>
    /// The value of a field or a global, which no block holds: when it makes spans, it is computed into a hidden
    /// variable, and the arrays of the spans are kept until then.
    /// </summary>
    internal BoundExpression BindInitializer(ExpressionSyntax syntax, TypeSymbol type)
    {
        List<BoundStatement>? saved = _keepAlive;
        _keepAlive = null;
        _blockDepth++;
        BoundExpression value = BindConverted(syntax, type);
        _blockDepth--;
        List<BoundStatement>? keeps = _keepAlive;
        _keepAlive = saved;
        if (keeps is null || value.Type.IsError)
        {
            return value;
        }

        var statements = new List<BoundStatement>();
        BoundExpression held = Held(statements, value, "<value>");
        statements.AddRange(keeps);
        return Block(syntax, statements, held);
    }

    /// <summary>The variable that holds the array of a span lives to the end of the block.</summary>
    private void KeepAlive(SyntaxNode syntax, LocalSymbol local)
    {
        _keepAlive ??= [];
        foreach (BoundStatement keep in _keepAlive)
        {
            if (((BoundKeepAlive)keep).Local == local)
            {
                return;
            }
        }

        _keepAlive.Add(new BoundKeepAlive(syntax, local));
    }

    private BoundExpression WithScope(BoundExpression span, int scope)
    {
        (_spanScopes ??= [])[span] = scope;
        return span;
    }

    /// <summary>
    /// The block depth that a span may not outlive: -1 for one that a caller lends, 0 for memory that lives
    /// for the whole call, and the depth of the block where the binder keeps its array for the others.
    /// </summary>
    private int SpanScope(BoundExpression span) => span switch
    {
        _ when _spanScopes is { } scopes && scopes.TryGetValue(span, out int scope) => scope,
        BoundVariableExpression { Variable: ParameterSymbol } => -1,
        BoundVariableExpression { Variable: LocalSymbol local } => local.SpanScope,
        BoundConditional conditional => Math.Max(SpanScope(conditional.WhenTrue), SpanScope(conditional.WhenFalse)),
        BoundBlockExpression block => SpanScope(block.Value),
        BoundAssignment assignment => SpanScope(assignment.Value),
        BoundCall call => ResultScope(call),
        BoundFieldAccess { Receiver.Type.IsStackOnly: true } access => SpanScope(access.Receiver),
        BoundAggregate aggregate => AggregateScope(aggregate),
        BoundConversion conversion when conversion.Operand.Type.IsStackOnly => SpanScope(conversion.Operand),
        _ => _blockDepth,
    };

    /// <summary>A stack struct made of parts lives as long as the shortest of its stack-only parts; with none, for any time.</summary>
    private int AggregateScope(BoundAggregate aggregate)
    {
        int scope = -1;
        foreach (BoundExpression part in aggregate.Parts)
        {
            if (part.Type.IsStackOnly)
            {
                scope = Math.Max(scope, SpanScope(part));
            }
        }

        return scope;
    }

    /// <summary>
    /// A span or a stack struct that a call returns comes from its stack-only arguments and receiver, so it lives
    /// as long as the shortest of them.
    /// </summary>
    private int ResultScope(BoundCall call)
    {
        int scope = call.Receiver is { Type.IsStackOnly: true } receiver ? SpanScope(receiver) : -1;
        foreach (BoundExpression argument in call.Arguments)
        {
            if (argument is BoundReference)
            {
                scope = Math.Max(scope, _blockDepth);
            }
            else if (argument.Type.IsStackOnly)
            {
                scope = Math.Max(scope, SpanScope(argument));
            }
        }

        return scope;
    }

    /// <summary>
    /// A method that changes a stack struct may store its stack-only arguments in it, so they must live as long
    /// as the variable that holds the receiver.
    /// </summary>
    private void CheckReceiverEscape(BoundExpression receiver, IReadOnlyList<BoundExpression> arguments)
    {
        if (!receiver.Type.IsStackOnly || RootOfPlace(receiver) is not { } root)
        {
            return;
        }

        int limit = VariableScope(root);
        foreach (BoundExpression argument in arguments)
        {
            if (argument.Type.IsStackOnly && !argument.Type.IsError && SpanScope(argument) > limit)
            {
                Error(Codes.SpanEscapes, argument.Syntax, root.Name);
            }
        }
    }

    /// <summary>The variable a place is part of, through the fields of values.</summary>
    private static VariableSymbol? RootOfPlace(BoundExpression place)
    {
        while (place is BoundFieldAccess { Receiver.Type.IsReference: false } access)
        {
            place = access.Receiver;
        }

        return place is BoundVariableExpression { Variable: var variable } ? variable : null;
    }

    /// <summary>How long a variable lives, as a scope: a parameter longer than the call, a local as long as its value may.</summary>
    private static int VariableScope(VariableSymbol variable) => variable is LocalSymbol local ? local.SpanScope : -1;

    /// <summary>A span or a stack struct returned must come from the stack-only parameters of the function.</summary>
    private BoundExpression CheckSpanReturn(BoundExpression value)
    {
        if (value.Type.IsStackOnly && SpanScope(value) > -1)
        {
            Error(Codes.SpanReturn, value.Syntax);
        }

        return value;
    }

    /// <summary>
    /// A span or a stack struct assigned to a variable, or to a field of one, must live as long as the variable.
    /// A parameter, <c>this</c> of a method included, only takes values that live longer than the call.
    /// </summary>
    private void CheckSpanAssignment(BoundExpression place, BoundExpression value)
    {
        if (value.Type.IsStackOnly && !value.Type.IsError && RootOfPlace(place) is { } root && SpanScope(value) > VariableScope(root))
        {
            Error(Codes.SpanEscapes, value.Syntax, root.Name);
        }
    }

    /// <summary>The scope of a new span local: that of its value; without one, its block.</summary>
    private void SetSpanScope(LocalSymbol local, BoundExpression? initializer)
    {
        if (local.Type.IsStackOnly)
        {
            local.SpanScope = initializer is null || initializer.Type.IsError ? _blockDepth : SpanScope(initializer);
        }
    }

    /// <summary>
    /// An array or a list as a span. An array that a parameter or a <c>let</c> holds is used as it is; any other
    /// is held in a hidden <c>let</c> first, and so is the array of a list, which the list replaces when it
    /// grows. That variable lives to the end of the block.
    /// </summary>
    /// <param name="toRead">Nothing changes through the span, so one of a fixed array that cannot change points to it, not to a copy.</param>
    private BoundExpression MakeSpan(BoundExpression source, SyntaxNode syntax, bool toRead = false)
    {
        if (source.Type.IsFixedArray)
        {
            return toRead ? FixedView(source, syntax) : MakeFixedSpan(source, syntax);
        }

        TypeSymbol held = source.Type.Writable;
        TypeSymbol span = (held.IsArray ? held.ElementType! : held.ListElement!).SpanOf.As(source.Type.View);
        var statements = new List<BoundStatement>();
        BoundCall view;
        int scope = _blockDepth;
        if (source.Type.IsArray)
        {
            BoundExpression array;
            switch (source)
            {
                case BoundVariableExpression { Variable: ParameterSymbol { IsByReference: false, IsMutable: false } }:
                    // The caller holds it for the whole call.
                    array = source;
                    scope = 0;
                    break;
                case BoundVariableExpression { Variable: LocalSymbol { IsMutable: false, IsWeak: false, IsByReference: false } local }:
                    array = source;
                    KeepAlive(syntax, local);
                    break;
                default:
                    array = HeldArray(statements, source, syntax);
                    break;
            }

            view = new BoundCall(syntax, IntrinsicFunctions.SpanOfArray, [array], [], span);
        }
        else
        {
            BoundExpression list = Rereadable(source) ? source : Held(statements, source, "<list>");
            BoundExpression items = HeldArray(statements, ItemsOf(syntax, list), syntax);
            view = new BoundCall(syntax, IntrinsicFunctions.SpanOfList, [items, CountOf(syntax, list)], [], span);
        }

        return WithScope(Block(syntax, statements, view), scope);
    }

    private BoundExpression HeldArray(List<BoundStatement> statements, BoundExpression array, SyntaxNode syntax)
    {
        BoundExpression held = Held(statements, array, "<span array>");
        KeepAlive(syntax, (LocalSymbol)((BoundVariableExpression)held).Variable);
        return held;
    }

    /// <summary>A span read more than once: as it is when a variable that cannot change holds it, otherwise in a hidden <c>let</c>.</summary>
    private BoundExpression HeldSpan(List<BoundStatement> statements, BoundExpression span)
    {
        if (span is BoundVariableExpression { Variable: ParameterSymbol or LocalSymbol { IsMutable: false, IsByReference: false } })
        {
            return span;
        }

        int scope = SpanScope(span);
        var local = new LocalSymbol("<span>", Source, span.Syntax.Span, span.Type, isMutable: false) { SpanScope = scope };
        statements.Add(new BoundLocalDeclaration(span.Syntax, local, span));
        return new BoundVariableExpression(span.Syntax, local);
    }

    private static BoundFieldAccess SpanLength(SyntaxNode syntax, BoundExpression span) =>
        new(syntax, span, span.Type.Members[1], null, "length");

    /// <summary>
    /// <c>x[a..b]</c> of an array, a list or a span: the span from <c>a</c>, or 0, to <c>b</c>, or the end, which
    /// it does not include; <c>a..=b</c> includes it. ViewSlice checks both ends.
    /// </summary>
    private BoundExpression BindSlice(ElementAccessSyntax syntax, BoundExpression source, RangeExpressionSyntax range)
    {
        if (syntax == _placeSyntax)
        {
            Error(Codes.NotAssignable, syntax);
            return new BoundErrorExpression(syntax);
        }

        BoundExpression span = source.Type.IsSpan ? source : MakeSpan(source, syntax.Target);
        int scope = SpanScope(span);
        BoundExpression start = range.Start is { } startSyntax ? BindConverted(startSyntax, TypeSymbol.I32) : IntLiteral(syntax, 0);
        BoundExpression? end = range.End is { } endSyntax ? BindConverted(endSyntax, TypeSymbol.I32) : null;
        if (start.Type.IsError || end is { Type.IsError: true })
        {
            return new BoundErrorExpression(syntax);
        }

        var statements = new List<BoundStatement>();
        if (end is null || start.HasSideEffects || end.HasSideEffects)
        {
            // The span is read again for its length, or the ends run code between the span and its use.
            span = HeldSpan(statements, span);
        }

        if (end is null)
        {
            end = SpanLength(range, span);
        }
        else if (range.Operator.Kind == SyntaxKind.DotDotEquals)
        {
            end = Plus(range, end, 1);
        }

        var slice = new BoundCall(syntax, IntrinsicFunctions.SpanSlice, [span, start, end], [], span.Type);
        return WithScope(Block(syntax, statements, slice), scope);
    }

    /// <summary><c>span[i]</c>, an element, a place, which ViewPtr checks against the length; or a slice.</summary>
    private BoundExpression BindSpanElement(ElementAccessSyntax syntax, BoundExpression span)
    {
        IReadOnlyList<ExpressionSyntax> indexes = syntax.Indexes.Items;
        if (indexes.Count != 1)
        {
            Error(Codes.IndexCount, syntax, span.Type.Name, 1, indexes.Count);
            foreach (ExpressionSyntax extra in indexes)
            {
                BindValue(extra, null);
            }

            return new BoundErrorExpression(syntax);
        }

        if (indexes[0] is RangeExpressionSyntax range)
        {
            return BindSlice(syntax, span, range);
        }

        BoundExpression index = BindConverted(indexes[0], TypeSymbol.I32);
        return index.Type.IsError ? index : new BoundElementAccess(syntax, span, index);
    }

    /// <summary><c>span.length</c> and <c>span.isEmpty</c>.</summary>
    private BoundExpression BindSpanProperty(MemberAccessSyntax syntax, BoundExpression span, string name, SyntaxToken nameToken)
    {
        switch (name)
        {
            case "length":
                return SpanLength(syntax, span);
            case "isEmpty":
                return IsZero(syntax, SpanLength(syntax, span));
            default:
                Error(Codes.NoMember, nameToken, span.Type.Name, name);
                return new BoundErrorExpression(syntax);
        }
    }

    /// <summary>
    /// <c>span.toArray()</c> and <c>span.toList()</c>: a new array of the length, then each element copied,
    /// <c>{ let &lt;s&gt; = span; let &lt;a&gt; = Array(&lt;s&gt;.length); for &lt;i&gt; in 0..&lt;s&gt;.length { &lt;a&gt;[&lt;i&gt;] = &lt;s&gt;[&lt;i&gt;] }; &lt;a&gt; }</c>.
    /// </summary>
    private BoundExpression BindSpanCall(InvocationSyntax syntax, BoundExpression span, MemberAccessSyntax member, IReadOnlyList<ArgumentSyntax> arguments)
    {
        string name = member.Name.ValueText;
        if (name is not ("toArray" or "toList"))
        {
            foreach (ArgumentSyntax argument in arguments)
            {
                if (argument.Value is ExpressionSyntax value)
                {
                    BindValue(value, null);
                }
            }

            bool later = s_laterSpanMembers.Contains(name);
            if (later)
            {
                Error(Codes.NotSupportedYet, member.Name, $"'{name}' of spans");
            }
            else
            {
                Error(Codes.NoMember, member.Name, span.Type.Name, name);
            }

            return new BoundErrorExpression(syntax);
        }

        if (arguments.Count > 0)
        {
            Error(Codes.ArgumentCount, syntax, name, 0, arguments.Count);
            return new BoundErrorExpression(syntax);
        }

        TypeSymbol element = span.Type.ElementType!;
        var statements = new List<BoundStatement>();
        BoundExpression held = HeldSpan(statements, span);
        BoundExpression length = Held(statements, SpanLength(syntax, held), "<length>");
        BoundExpression array = Held(statements, new BoundNewArray(syntax, element.ArrayOf, length), "<array>");
        var index = new LocalSymbol("<i>", Source, syntax.Span, TypeSymbol.I32, isMutable: false);
        var position = new BoundVariableExpression(syntax, index);
        var copy = Statement(new BoundAssignment(syntax, new BoundElementAccess(syntax, array, position), new BoundElementAccess(syntax, held, position)));
        var loop = new BoundForRange(syntax, index, IntLiteral(syntax, 0), length, isInclusive: false, copy, new LabelSymbol("break", 0), new LabelSymbol("continue", 0));
        statements.Add(loop);
        if (name == "toArray")
        {
            return Block(syntax, statements, array);
        }

        // A list of the array, whose items are all its elements.
        BoundExpression list = Held(statements, new BoundCall(syntax, element.ListOf.Class!.ListConstructor!, [], []), "<list>");
        statements.Add(Statement(new BoundAssignment(syntax, ItemsOf(syntax, list), array)));
        statements.Add(Statement(new BoundAssignment(syntax, CountOf(syntax, list), length)));
        return Block(syntax, statements, list);
    }
}
