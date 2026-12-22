using System.Globalization;
using System.Text;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Strings: literals, interpolation, <c>+</c>, <c>==</c> and comparisons, the members that the VM has as
/// intrinsics, <c>for</c> over the characters, and <c>print</c>, <c>assert</c>, <c>panic</c> and
/// <c>unreachable()</c>. Each operation is a call of an intrinsic, bound as any other call.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>Members of strings that the library will have and this compiler does not build yet.</summary>
    private static readonly HashSet<string> s_laterStringMembers =
    [
        "lastIndexOf", "take", "drop", "split", "replace", "trim", "trimStart", "trimEnd", "toUpper", "toLower",
        "padStart", "padEnd", "repeat", "equalsIgnoreCase", "compareTo", "hash", "bytes", "lines", "format", "toString",
    ];

    private static bool IsConcat(FunctionSymbol function) =>
        function == IntrinsicFunctions.Concat || function == IntrinsicFunctions.Concat3 || function == IntrinsicFunctions.Concat4;

    private static BoundCall CallOf(SyntaxNode syntax, FunctionSymbol function, params BoundExpression[] arguments) =>
        new(syntax, function, arguments, []);

    private static BoundExpression Zero(SyntaxNode syntax) => new BoundLiteral(syntax, ConstantValue.Integer(TypeSymbol.I32, 0));

    // Joining.

    /// <summary>
    /// Strings joined in order, as few calls as can be: adjacent literals become one, empty literals go, and
    /// each call joins up to four parts with one allocation sized ahead. Parts that are joins themselves are
    /// opened, so <c>a + b + c</c> is one call.
    /// </summary>
    private static BoundExpression JoinStrings(SyntaxNode syntax, IEnumerable<BoundExpression> parts)
    {
        var flat = new List<BoundExpression>();
        foreach (BoundExpression part in parts)
        {
            if (part is BoundCall call && IsConcat(call.Function))
            {
                foreach (BoundExpression inner in call.Arguments)
                {
                    Add(flat, inner, syntax);
                }
            }
            else
            {
                Add(flat, part, syntax);
            }
        }

        if (flat.Count == 0)
        {
            return new BoundStringLiteral(syntax, "");
        }

        while (flat.Count > 4)
        {
            BoundExpression head = CallOf(syntax, IntrinsicFunctions.Concat4, flat[0], flat[1], flat[2], flat[3]);
            flat.RemoveRange(0, 3);
            flat[0] = head;
        }

        return flat.Count switch
        {
            1 => flat[0],
            2 => CallOf(syntax, IntrinsicFunctions.Concat, flat[0], flat[1]),
            3 => CallOf(syntax, IntrinsicFunctions.Concat3, flat[0], flat[1], flat[2]),
            _ => CallOf(syntax, IntrinsicFunctions.Concat4, flat[0], flat[1], flat[2], flat[3]),
        };

        static void Add(List<BoundExpression> flat, BoundExpression part, SyntaxNode syntax)
        {
            if (part is BoundStringLiteral { Value: var text })
            {
                if (text.Length == 0)
                {
                    return;
                }

                if (flat.Count > 0 && flat[^1] is BoundStringLiteral previous)
                {
                    flat[^1] = new BoundStringLiteral(syntax, previous.Value + text);
                    return;
                }
            }

            flat.Add(part);
        }
    }

    /// <summary><c>$"…{x}…"</c>: a join of its texts and of each value written as text.</summary>
    private BoundExpression BindInterpolatedString(InterpolatedStringSyntax syntax)
    {
        var parts = new List<BoundExpression>();
        bool failed = false;
        foreach (SyntaxElement element in syntax.Contents.Items)
        {
            switch (element)
            {
                case SyntaxToken { Kind: SyntaxKind.InterpolatedStringText } text:
                    parts.Add(new BoundStringLiteral(syntax, text.StringValue ?? ""));
                    break;
                case InterpolationSyntax hole:
                {
                    BoundExpression value = BindValue(hole.Expression, null);
                    if (hole.Format is { } format)
                    {
                        Error(Codes.NotSupportedYet, format, "formats in interpolation");
                        failed = true;
                    }
                    else if (TextOfValue(hole.Expression, value) is { } part)
                    {
                        parts.Add(part);
                    }
                    else
                    {
                        failed = true;
                    }

                    break;
                }
            }
        }

        return failed ? new BoundErrorExpression(syntax) : JoinStrings(syntax, parts);
    }

    /// <summary>A value as text: a string as it is, a constant written while compiling, a number, a bool or a char through its intrinsic.</summary>
    private BoundExpression? TextOfValue(SyntaxNode syntax, BoundExpression value)
    {
        TypeSymbol type = value.Type;
        if (type.IsError)
        {
            return null;
        }

        if (type.IsString)
        {
            return value;
        }

        if (value.Constant is { } constant && !value.HasSideEffects && ConstantText(constant) is { } text)
        {
            return new BoundStringLiteral(syntax, text);
        }

        if (IntrinsicFunctions.TextOf(type, out TypeSymbol argument) is { } function)
        {
            return CallOf(syntax, function, Convert(value, argument, syntax, isExplicit: false));
        }

        Error(Codes.NotSupportedYet, syntax, type.IsNullable ? $"interpolating {type.Name}" : $"interpolating {type.Name}, which needs toString()");
        return null;
    }

    /// <summary>What the intrinsic of the type would write, for a constant; null for other types.</summary>
    private static string? ConstantText(ConstantValue constant) => constant.Type.Special switch
    {
        SpecialType.Bool => constant.Bits != 0 ? "true" : "false",
        SpecialType.Char => Rune.TryCreate((uint)constant.Bits, out Rune rune) ? rune.ToString() : null,
        SpecialType.I8 or SpecialType.I16 or SpecialType.I32 or SpecialType.I64 => constant.AsInt64.ToString(CultureInfo.InvariantCulture),
        SpecialType.U8 or SpecialType.U16 or SpecialType.U32 or SpecialType.U64 => constant.Bits.ToString(CultureInfo.InvariantCulture),
        SpecialType.F32 => constant.AsSingle.ToString(CultureInfo.InvariantCulture),
        SpecialType.F64 => constant.AsDouble.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    // Operators.

    private static bool IsString(TypeSymbol type) => type.IsString || type is { IsNullable: true, Underlying.IsString: true };

    /// <summary>
    /// <c>+</c>, <c>==</c>, <c>!=</c> and comparisons of strings; null to leave the operation to the rules of
    /// other types, as <c>===</c> and a comparison with <c>null</c>, which are identity, or a mistake that
    /// they report.
    /// </summary>
    private BoundExpression? BindStringOperation(SyntaxNode syntax, BinaryOperator op, SyntaxToken operatorToken, BoundExpression left, BoundExpression right)
    {
        switch (op)
        {
            case BinaryOperator.Equal or BinaryOperator.NotEqual
                when operatorToken.Kind is not (SyntaxKind.EqualsEqualsEquals or SyntaxKind.BangEqualsEquals) && IsString(left.Type) && IsString(right.Type):
            {
                // The intrinsic takes null on either side, so string? needs nothing more.
                if (left is BoundStringLiteral a && right is BoundStringLiteral b)
                {
                    return new BoundLiteral(syntax, ConstantValue.Boolean((a.Value == b.Value) == (op == BinaryOperator.Equal)));
                }

                BoundExpression equal = CallOf(syntax, IntrinsicFunctions.StringEquals, left, right);
                return op == BinaryOperator.Equal ? equal : new BoundUnary(syntax, UnaryOperator.LogicalNot, equal, null);
            }

            case BinaryOperator.Less or BinaryOperator.LessOrEqual or BinaryOperator.Greater or BinaryOperator.GreaterOrEqual
                when left.Type.IsString && right.Type.IsString:
                // Byte by byte, which in UTF-8 is code by code.
                return new BoundBinary(syntax, op, CallOf(syntax, IntrinsicFunctions.Compare, left, right), Zero(syntax), TypeSymbol.Bool, null);
            case BinaryOperator.Add when left.Type.IsString && right.Type.IsString:
                return JoinStrings(syntax, [left, right]);
            default:
                return null;
        }
    }

    // Members.

    /// <summary><c>s.byteLength</c> and <c>s.isEmpty</c>; null when the name is no such member.</summary>
    private BoundExpression BindStringProperty(MemberAccessSyntax syntax, BoundExpression receiver, string name, SyntaxToken nameToken)
    {
        switch (name)
        {
            case "byteLength":
                // A string has its length in bytes where an array has its number of elements.
                return new BoundArrayLength(syntax, receiver);
            case "isEmpty":
                return new BoundBinary(syntax, BinaryOperator.Equal, new BoundArrayLength(syntax, receiver), Zero(syntax), TypeSymbol.Bool, null);
            case "length":
                Error(Codes.NoMember, nameToken, "string", name);
                return new BoundErrorExpression(syntax);
            default:
                return StringMemberError(syntax, nameToken, name);
        }
    }

    private BoundErrorExpression StringMemberError(SyntaxNode syntax, SyntaxElement where, string name)
    {
        if (s_laterStringMembers.Contains(name) || name is "charCount" or "contains" or "startsWith" or "endsWith" or "indexOf" or "slice" or "chars")
        {
            Error(Codes.NotSupportedYet, where, $"string.{name} used this way");
        }
        else
        {
            Error(Codes.NoMember, where, "string", name);
        }

        return new BoundErrorExpression(syntax);
    }

    /// <summary>A call of a method of a string.</summary>
    private BoundExpression BindStringCall(InvocationSyntax syntax, BoundExpression receiver, MemberAccessSyntax member, IReadOnlyList<ArgumentSyntax> arguments)
    {
        string name = member.Name.ValueText;
        switch (name)
        {
            case "charCount" when arguments.Count == 0:
                return CallOf(syntax, IntrinsicFunctions.CharCount, receiver);
            case "contains" when Plain(arguments, 1):
                return new BoundBinary(syntax, BinaryOperator.GreaterOrEqual,
                    CallOf(syntax, IntrinsicFunctions.IndexOf, receiver, StringArgument(arguments[0]), Zero(syntax)), Zero(syntax), TypeSymbol.Bool, null);
            case "startsWith" when Plain(arguments, 1):
                return CallOf(syntax, IntrinsicFunctions.StartsWith, receiver, StringArgument(arguments[0]));
            case "endsWith" when Plain(arguments, 1):
                return CallOf(syntax, IntrinsicFunctions.EndsWith, receiver, StringArgument(arguments[0]));
            case "indexOf" when arguments.Count is 1 or 2 && arguments[0].Name is null && arguments[0].Modifier is null
                && (arguments.Count == 1 || arguments[1] is { Name.ValueText: "from", Modifier: null }):
                return BindIndexOf(syntax, receiver, arguments);
            case "slice" when Plain(arguments, 1) && Unparenthesize((ExpressionSyntax)arguments[0].Value) is RangeExpressionSyntax range:
                return BindSlice(syntax, receiver, range);
            case "chars" when arguments.Count == 0:
                Error(Codes.NotSupportedYet, syntax, "chars() outside a for");
                return new BoundErrorExpression(syntax);
            default:
                foreach (ArgumentSyntax argument in arguments)
                {
                    if (argument.Value is ExpressionSyntax value)
                    {
                        BindValue(value, null);
                    }
                }

                if (name is "charCount" or "contains" or "startsWith" or "endsWith" or "indexOf" or "slice" or "chars")
                {
                    Error(Codes.NotSupportedYet, syntax, $"string.{name} with these arguments");
                    return new BoundErrorExpression(syntax);
                }

                return StringMemberError(syntax, member.Name, name);
        }

        static bool Plain(IReadOnlyList<ArgumentSyntax> arguments, int count) =>
            arguments.Count == count && arguments.All(a => a.Name is null && a.Modifier is null && a.Value is ExpressionSyntax);
    }

    private BoundExpression StringArgument(ArgumentSyntax argument) => BindConverted((ExpressionSyntax)argument.Value, TypeSymbol.String);

    /// <summary>
    /// <c>s.indexOf(t, from: n)</c>: the byte position of the first <c>t</c> from <c>n</c>, or null.
    /// <c>{ let &lt;at&gt; = index_of(s, t, n) } &lt;at&gt; &gt;= 0 ? &lt;at&gt; : null</c>.
    /// </summary>
    private BoundExpression BindIndexOf(InvocationSyntax syntax, BoundExpression receiver, IReadOnlyList<ArgumentSyntax> arguments)
    {
        BoundExpression pattern = StringArgument(arguments[0]);
        BoundExpression from = arguments.Count == 2 ? BindConverted((ExpressionSyntax)arguments[1].Value, TypeSymbol.I32) : Zero(syntax);
        var at = new LocalSymbol("<at>", Source, syntax.Span, TypeSymbol.I32, isMutable: false);
        var read = new BoundVariableExpression(syntax, at);
        TypeSymbol result = TypeSymbol.I32.Nullable;
        MarkValueBranches();
        var found = new BoundBinary(syntax, BinaryOperator.GreaterOrEqual, read, Zero(syntax), TypeSymbol.Bool, null);
        var value = new BoundConditional(syntax, found, Convert(read, result, syntax, isExplicit: false),
            Convert(new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Null, 0)), result, syntax, isExplicit: false), result);
        return new BoundBlockExpression(syntax, [new BoundLocalDeclaration(syntax, at, CallOf(syntax, IntrinsicFunctions.IndexOf, receiver, pattern, from))], value);
    }

    /// <summary>
    /// <c>s.slice(a..b)</c>, positions in bytes: <c>slice(s, a, b - a)</c>, with the text and the start held
    /// first when they are read twice and could change. A missing end is the length.
    /// </summary>
    private BoundExpression BindSlice(InvocationSyntax syntax, BoundExpression receiver, RangeExpressionSyntax range)
    {
        var held = new List<BoundStatement>();
        BoundExpression from = range.Start is { } startSyntax ? BindConverted(startSyntax, TypeSymbol.I32) : Zero(syntax);
        BoundExpression? end = range.End is { } endSyntax ? BindConverted(endSyntax, TypeSymbol.I32) : null;
        bool startsAtZero = from.Constant is { Bits: 0 } && !from.HasSideEffects;
        bool holdFrom = !startsAtZero && !Steady(from);

        // Held in the order they run: the text, then the start, then the end.
        BoundExpression text = !Steady(receiver) && (end is null || holdFrom) ? Hold(receiver, "<text>") : receiver;
        if (holdFrom)
        {
            from = Hold(from, "<from>");
        }

        BoundExpression to = end ?? new BoundArrayLength(syntax, text);
        if (range.Operator.Kind == SyntaxKind.DotDotEquals)
        {
            to = new BoundBinary(syntax, BinaryOperator.Add, to, new BoundLiteral(syntax, ConstantValue.Integer(TypeSymbol.I32, 1)), TypeSymbol.I32, null);
        }

        BoundExpression length = startsAtZero ? to : new BoundBinary(syntax, BinaryOperator.Subtract, to, from, TypeSymbol.I32, null);
        BoundExpression call = CallOf(syntax, IntrinsicFunctions.Slice, text, from, length);
        if (held.Count == 0)
        {
            return call;
        }

        MarkValueBranches();
        return new BoundBlockExpression(syntax, held, call);

        BoundExpression Hold(BoundExpression value, string name)
        {
            var local = new LocalSymbol(name, Source, syntax.Span, value.Type, isMutable: false);
            held.Add(new BoundLocalDeclaration(syntax, local, value));
            return new BoundVariableExpression(syntax, local);
        }
    }

    /// <summary>A value that reading again gives the same: a constant, or a let or a parameter that nothing can change.</summary>
    private static bool Steady(BoundExpression expression) => expression switch
    {
        BoundLiteral or BoundStringLiteral => true,
        BoundConversion { IsSameReference: true } seen => Steady(seen.Operand),
        BoundVariableExpression { Variable: ParameterSymbol { IsByReference: false, IsMutable: false } or LocalSymbol { IsMutable: false }, Variable.IsWeak: false } => true,
        _ => false,
    };

    // For.

    /// <summary>
    /// <c>for c in s.chars()</c>: <c>let &lt;text&gt; = s; var &lt;p&gt; = 0; while (c = next(&lt;text&gt;, &lt;p&gt;)) != End { … }</c>.
    /// The loop is rotated, so each character costs one <c>Utf8Next</c> and one jump.
    /// </summary>
    private BoundStatement BindForChars(ForStatementSyntax syntax, BoundExpression text)
    {
        LocalSymbol? held = Steady(text) ? null : new LocalSymbol("<text>", Source, syntax.Collection.Span, TypeSymbol.String, isMutable: false);
        BoundExpression heldRead = held is null ? text : new BoundVariableExpression(syntax.Collection, held);
        var position = new LocalSymbol("<p>", Source, syntax.Collection.Span, TypeSymbol.I32, isMutable: true);

        Scope? saved = _scope;
        _scope = new Scope(_scope);
        LocalSymbol variable;
        switch (syntax.Binding)
        {
            case NameBindingSyntax name:
                variable = new LocalSymbol(name.Name.ValueText, Source, name.Name.Span, TypeSymbol.Char, isMutable: false);
                if (!name.Name.IsMissing)
                {
                    Declare(variable, name.Name);
                }

                break;
            default:
                if (syntax.Binding is not DiscardBindingSyntax)
                {
                    Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
                }

                variable = new LocalSymbol("_", Source, syntax.Binding.Span, TypeSymbol.Char, isMutable: false);
                break;
        }

        ForgetAssignedIn(syntax);
        LoopContext loop = EnterLoop(syntax.Label);
        BoundStatement body = BindEmbedded(syntax.Body);
        LeaveLoop();
        _scope = saved;

        var next = new BoundAssignment(syntax.Binding, variable, new BoundNextChar(syntax.Collection, heldRead, position), isInitialization: true);
        var end = new BoundLiteral(syntax.Collection, new ConstantValue(TypeSymbol.Char, BoundNextChar.End));
        var condition = new BoundBinary(syntax.Collection, BinaryOperator.NotEqual, next, end, TypeSymbol.Bool, null);
        var statements = new List<BoundStatement>(4);
        if (held is not null)
        {
            statements.Add(new BoundLocalDeclaration(syntax.Collection, held, text));
        }

        statements.Add(new BoundLocalDeclaration(syntax.Collection, position, Zero(syntax.Collection)));
        statements.Add(new BoundLocalDeclaration(syntax.Binding, variable, null));
        statements.Add(new BoundWhile(syntax, condition, body, loop.Break, loop.Continue));
        return new BoundBlock(syntax, statements);
    }

    // The basics of std.

    /// <summary><c>print(x)</c>: a line to the output that the host gives, if any.</summary>
    private BoundExpression BindPrint(InvocationSyntax syntax, IReadOnlyList<ArgumentSyntax> arguments)
    {
        if (arguments is not [{ Name: null, Modifier: null, Value: ExpressionSyntax value }])
        {
            Error(Codes.NotSupportedYet, syntax, "print with these arguments");
            return new BoundErrorExpression(syntax);
        }

        // A value that is not a string is written as interpolation writes it: print(hp) is print($"{hp}").
        BoundExpression bound = BindValue(value, TypeSymbol.String);
        return TextOfValue(value, bound) is { } text ? CallOf(syntax, IntrinsicFunctions.Print, text) : new BoundErrorExpression(syntax);
    }

    /// <summary>Whether a statement is a call of <c>assert</c>, <c>panic</c> or <c>unreachable</c> that names no declaration of the module.</summary>
    private bool IsStop(ExpressionSyntax expression, out InvocationSyntax call, out string name)
    {
        call = null!;
        name = "";
        if (expression is InvocationSyntax { Target: NameExpressionSyntax { Name: { IsMissing: false } token } } invocation
            && token.ValueText is "assert" or "panic" or "unreachable" && Lookup(token.ValueText) is null)
        {
            call = invocation;
            name = token.ValueText;
            return true;
        }

        return false;
    }

    /// <summary>
    /// <c>assert(c)</c>, <c>assert(c, "message")</c>, <c>panic("message")</c> and <c>unreachable()</c>: a
    /// <c>Panic</c> that the script cannot catch. A message is a literal, which the module keeps once.
    /// </summary>
    private BoundStatement BindStop(InvocationSyntax syntax, string name)
    {
        IReadOnlyList<ArgumentSyntax> arguments = syntax.Arguments.Arguments.Items;
        foreach (ArgumentSyntax argument in arguments)
        {
            if (argument.Name is not null || argument.Modifier is not null || argument.Value is not ExpressionSyntax)
            {
                Error(Codes.NotSupportedYet, argument, $"{name} with these arguments");
                return new BoundExpressionStatement(syntax, new BoundErrorExpression(syntax));
            }
        }

        switch (name)
        {
            case "assert" when arguments.Count is 1 or 2:
            {
                BoundExpression condition = BindCondition((ExpressionSyntax)arguments[0].Value);
                string? message = arguments.Count == 2 ? MessageOf(arguments[1]) : "Assertion failed: " + TextOf(arguments[0].Value);
                if (message is null || condition.Type.IsError)
                {
                    return new BoundExpressionStatement(syntax, new BoundErrorExpression(syntax));
                }

                return new BoundIf(syntax, new BoundUnary(syntax, UnaryOperator.LogicalNot, condition, condition.Constant is { } known ? ConstantValue.Boolean(known.Bits == 0) : null),
                    new BoundUnreachable(syntax, message), null);
            }

            case "panic" when arguments.Count is 0 or 1:
            {
                string? message = arguments.Count == 1 ? MessageOf(arguments[0]) : "panic() was called.";
                return message is null ? new BoundExpressionStatement(syntax, new BoundErrorExpression(syntax)) : new BoundUnreachable(syntax, message);
            }

            case "unreachable" when arguments.Count == 0:
                return new BoundUnreachable(syntax, "unreachable() was reached.");
            default:
                Error(Codes.NotSupportedYet, syntax, $"{name} with these arguments");
                return new BoundExpressionStatement(syntax, new BoundErrorExpression(syntax));
        }

        string? MessageOf(ArgumentSyntax argument)
        {
            BoundExpression message = BindConverted((ExpressionSyntax)argument.Value, TypeSymbol.String);
            if (message is BoundStringLiteral literal)
            {
                return literal.Value;
            }

            if (!message.Type.IsError)
            {
                Error(Codes.NotSupportedYet, argument, "messages that are not literals");
            }

            return null;
        }
    }
}
