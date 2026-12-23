using Thrud.Compiler.Diagnostics;

namespace Thrud.Compiler.Syntax;

internal sealed partial class Parser
{
    // Types.

    /// <summary>
    /// A type. In an expression (after <c>as</c> or <c>is</c>) a '?' is a nullable type only if no expression follows
    /// it on the same line, so that <c>x is Boss ? a : b</c> is the conditional operator, and '[' only makes an
    /// array type when ']' follows at once.
    /// </summary>
    private TypeSyntax ParseType(bool inExpression = false)
    {
        if (!Enter())
        {
            Leave();
            return new NamedTypeSyntax(new PathSyntax(new SeparatedList<SyntaxToken>([Missing(SyntaxKind.Identifier)])), null);
        }

        try
        {
            if (Kind is SyntaxKind.ReadonlyKeyword or SyntaxKind.ConstKeyword or SyntaxKind.RefKeyword)
            {
                SyntaxToken modifier = Take();
                return new ModifiedTypeSyntax(modifier, ParseType(inExpression));
            }

            TypeSyntax type = ParseCoreType();
            while (true)
            {
                if (Kind == SyntaxKind.Question && !(inExpression && IsConditionalAfterType()))
                {
                    type = new NullableTypeSyntax(type, Take());
                    continue;
                }

                if (Kind == SyntaxKind.OpenBracket && !AtNewLine && (!inExpression || PeekKind(1) == SyntaxKind.CloseBracket))
                {
                    SyntaxToken open = Take();
                    ExpressionSyntax? length = Kind == SyntaxKind.CloseBracket ? null : Group(true, ParseExpression);
                    type = new ArrayTypeSyntax(type, open, length, Expect(SyntaxKind.CloseBracket));
                    continue;
                }

                return type;
            }
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>After a type in an expression, whether the '?' is the conditional operator.</summary>
    private bool IsConditionalAfterType()
    {
        SyntaxToken next = Peek(1);
        if (next.HasNewlineBefore && !_ignoreNewlines)
        {
            return false;
        }

        return next.Kind switch
        {
            SyntaxKind.Identifier or SyntaxKind.IntegerLiteral or SyntaxKind.FloatLiteral or SyntaxKind.CharLiteral
                or SyntaxKind.ByteLiteral or SyntaxKind.StringLiteral or SyntaxKind.ByteStringLiteral
                or SyntaxKind.InterpolatedStringStart or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword
                or SyntaxKind.NullKeyword or SyntaxKind.ThisKeyword or SyntaxKind.SuperKeyword or SyntaxKind.OpenParen
                or SyntaxKind.Minus or SyntaxKind.Bang or SyntaxKind.Tilde or SyntaxKind.Dot or SyntaxKind.OpenBracket
                or SyntaxKind.TypeofKeyword or SyntaxKind.NameofKeyword or SyntaxKind.SizeofKeyword or SyntaxKind.IfKeyword
                or SyntaxKind.MatchKeyword or SyntaxKind.ThrowKeyword => true,
            _ => false,
        };
    }

    private TypeSyntax ParseCoreType()
    {
        switch (Kind)
        {
            case SyntaxKind.Identifier:
            {
                PathSyntax path = ParsePath();
                TypeArgumentListSyntax? typeArguments = Kind == SyntaxKind.Less ? ParseTypeArgumentList() : null;
                return new NamedTypeSyntax(path, typeArguments);
            }

            case SyntaxKind.OpenParen:
            {
                SyntaxToken open = Take();
                return Group(true, () =>
                {
                    var elements = new List<SyntaxElement> { ParseTupleTypeElement() };
                    if (Kind == SyntaxKind.CloseParen && elements[0] is TupleTypeElementSyntax { Name: null } single)
                    {
                        return (TypeSyntax)new ParenthesizedTypeSyntax(open, single.Type, Take());
                    }

                    while (Kind == SyntaxKind.Comma)
                    {
                        elements.Add(Take());
                        if (Kind == SyntaxKind.CloseParen)
                        {
                            break;
                        }

                        elements.Add(ParseTupleTypeElement());
                    }

                    return new TupleTypeSyntax(open, new SeparatedList<TupleTypeElementSyntax>([.. elements]), Expect(SyntaxKind.CloseParen));
                });
            }

            case SyntaxKind.CoKeyword or SyntaxKind.FnKeyword:
            {
                SyntaxToken? co = TakeIf(SyntaxKind.CoKeyword);
                SyntaxToken fn = Expect(SyntaxKind.FnKeyword);
                SyntaxToken open = Expect(SyntaxKind.OpenParen);
                SeparatedList<TupleTypeElementSyntax> parameters = Group(true, () => ParseSeparated(ParseFunctionTypeParameter, SyntaxKind.CloseParen));
                SyntaxToken close = Expect(SyntaxKind.CloseParen);
                return new FunctionTypeSyntax(co, fn, open, parameters, close, ParseReturnClause());
            }

            case SyntaxKind.EventKeyword:
            {
                SyntaxToken keyword = Take();
                SyntaxToken open = Expect(SyntaxKind.OpenParen);
                SeparatedList<TupleTypeElementSyntax> parameters = Group(true, () => ParseSeparated(ParseTupleTypeElement, SyntaxKind.CloseParen));
                return new EventTypeSyntax(keyword, open, parameters, Expect(SyntaxKind.CloseParen));
            }

            default:
                Error(Codes.ExpectedType, Kind == SyntaxKind.EndOfFile ? new Text.TextSpan(_lastEnd, 0) : Current.Span, SyntaxFacts.Describe(Kind));
                return new NamedTypeSyntax(new PathSyntax(new SeparatedList<SyntaxToken>([Missing(SyntaxKind.Identifier)])), null);
        }
    }

    private TupleTypeElementSyntax ParseTupleTypeElement()
    {
        if (Kind == SyntaxKind.Identifier && PeekKind(1) == SyntaxKind.Colon)
        {
            SyntaxToken name = Take();
            SyntaxToken colon = Take();
            return new TupleTypeElementSyntax(name, colon, ParseType());
        }

        return new TupleTypeElementSyntax(null, null, ParseType());
    }

    /// <summary>A parameter of a function type: an optional name, then <c>in</c> or <c>out</c> if any, as <c>ref</c> is, then its type.</summary>
    private TupleTypeElementSyntax ParseFunctionTypeParameter()
    {
        SyntaxToken? name = null, colon = null;
        if (Kind == SyntaxKind.Identifier && PeekKind(1) == SyntaxKind.Colon)
        {
            name = Take();
            colon = Take();
        }

        TypeSyntax type = Kind is SyntaxKind.InKeyword or SyntaxKind.OutKeyword
            ? new ModifiedTypeSyntax(Take(), ParseType())
            : ParseType();
        return new TupleTypeElementSyntax(name, colon, type);
    }

    private TypeArgumentListSyntax ParseTypeArgumentList()
    {
        SyntaxToken open = Take();
        SeparatedList<SyntaxNode> arguments = Group(true, () => ParseSeparated(ParseTypeArgument, SyntaxKind.Greater, trailingComma: false, allowEmpty: false));
        return new TypeArgumentListSyntax(open, arguments, Expect(SyntaxKind.Greater));
    }

    /// <summary>A type, or a constant: a literal, a negative literal or a parenthesized expression.</summary>
    private SyntaxNode ParseTypeArgument()
    {
        if (Kind is SyntaxKind.IntegerLiteral or SyntaxKind.FloatLiteral or SyntaxKind.CharLiteral or SyntaxKind.StringLiteral
            or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or SyntaxKind.Minus
            || (Kind == SyntaxKind.OpenParen && !IsTupleTypeAhead()))
        {
            return ParsePrefix();
        }

        return ParseType();
    }

    /// <summary>Whether '(' starts a tuple type rather than a parenthesized constant.</summary>
    private bool IsTupleTypeAhead() => PeekKind(1) is SyntaxKind.Identifier or SyntaxKind.FnKeyword or SyntaxKind.CoKeyword
        or SyntaxKind.OpenParen or SyntaxKind.ReadonlyKeyword or SyntaxKind.ConstKeyword or SyntaxKind.EventKeyword;

    /// <summary>
    /// In an expression, '&lt;' after a name is read as type arguments only if they parse as such and are followed
    /// by a token that could not continue a comparison, as in C#. Otherwise it stays the operator.
    /// </summary>
    private TypeArgumentListSyntax? TryParseTypeArgumentsInExpression()
    {
        State state = Save();
        TypeArgumentListSyntax list = ParseTypeArgumentList();
        if (!HasErrorsSince(state) && IsTypeArgumentFollower())
        {
            return list;
        }

        Restore(state);
        return null;
    }

    private bool IsTypeArgumentFollower()
    {
        if (Current.HasNewlineBefore)
        {
            return true;
        }

        return Kind is SyntaxKind.OpenParen or SyntaxKind.CloseParen or SyntaxKind.CloseBracket or SyntaxKind.CloseBrace
            or SyntaxKind.Comma or SyntaxKind.Dot or SyntaxKind.QuestionDot or SyntaxKind.Semicolon or SyntaxKind.Colon
            or SyntaxKind.EqualsEquals or SyntaxKind.BangEquals or SyntaxKind.EndOfFile or SyntaxKind.InterpolationClose
            or SyntaxKind.InterpolationFormat or SyntaxKind.FatArrow;
    }

    // Patterns.

    /// <summary>One or more patterns joined by '|'.</summary>
    private PatternSyntax ParsePattern()
    {
        PatternSyntax first = ParseSinglePattern();
        if (Kind != SyntaxKind.Bar)
        {
            return first;
        }

        var elements = new List<SyntaxElement> { first };
        while (Kind == SyntaxKind.Bar)
        {
            elements.Add(Take());
            elements.Add(ParseSinglePattern());
        }

        return new OrPatternSyntax(new SeparatedList<PatternSyntax>([.. elements]));
    }

    private PatternSyntax ParseSinglePattern()
    {
        if (!Enter())
        {
            Leave();
            return new DiscardPatternSyntax(Missing(SyntaxKind.Underscore));
        }

        try
        {
            return ParseSinglePatternCore();
        }
        finally
        {
            Leave();
        }
    }

    private PatternSyntax ParseSinglePatternCore()
    {
        switch (Kind)
        {
            case SyntaxKind.Underscore:
                return new DiscardPatternSyntax(Take());
            case SyntaxKind.Less or SyntaxKind.LessEquals or SyntaxKind.EqualsEquals or SyntaxKind.BangEquals:
            {
                SyntaxToken op = Take();
                return new RelationalPatternSyntax(op, ParseBinary(SyntaxFacts.RangePrecedence + 1));
            }

            case SyntaxKind.Greater:
            {
                SyntaxToken op = TakeOperatorToken();
                return new RelationalPatternSyntax(op, ParseBinary(SyntaxFacts.RangePrecedence + 1));
            }

            case SyntaxKind.IsKeyword:
            {
                SyntaxToken isKeyword = Take();
                TypeSyntax type = ParseType(inExpression: true);
                SyntaxToken? name = Kind == SyntaxKind.Identifier && !Current.HasNewlineBefore ? Take() : null;
                return new TypePatternSyntax(isKeyword, type, name);
            }

            case SyntaxKind.DotDot or SyntaxKind.DotDotEquals:
            {
                SyntaxToken op = Take();
                return new RangePatternSyntax(null, op, ParseLiteralValue());
            }

            case SyntaxKind.Dot when PeekKind(1) == SyntaxKind.Identifier:
                return ParseCasePattern(null);
            case SyntaxKind.OpenParen:
            {
                SyntaxToken open = Take();
                SeparatedList<SubPatternSyntax> elements = Group(true, () => ParseSeparated(ParseSubPattern, SyntaxKind.CloseParen, allowEmpty: false));
                return new TuplePatternSyntax(open, elements, Expect(SyntaxKind.CloseParen));
            }

            case SyntaxKind.OpenBrace:
            {
                SyntaxToken open = Take();
                SeparatedList<SubPatternSyntax> fields = Group(true, () => ParseSeparated(ParseSubPattern, SyntaxKind.CloseBrace));
                return new StructPatternSyntax(open, fields, Expect(SyntaxKind.CloseBrace));
            }

            case SyntaxKind.Identifier:
            {
                if (PeekKind(1) == SyntaxKind.Dot && PeekKind(2) == SyntaxKind.Identifier)
                {
                    // Type.Case: every name but the last is the type.
                    var elements = new List<SyntaxElement> { Take() };
                    while (Kind == SyntaxKind.Dot && PeekKind(1) == SyntaxKind.Identifier && PeekKind(2) == SyntaxKind.Dot && PeekKind(3) == SyntaxKind.Identifier)
                    {
                        elements.Add(Take());
                        elements.Add(Take());
                    }

                    var type = new NamedTypeSyntax(new PathSyntax(new SeparatedList<SyntaxToken>([.. elements])), null);
                    return ParseCasePattern(type);
                }

                return new BindingPatternSyntax(Take());
            }
        }

        if (IsLiteralPatternStart())
        {
            ExpressionSyntax low = ParseLiteralValue();
            if (Kind is SyntaxKind.DotDot or SyntaxKind.DotDotEquals)
            {
                SyntaxToken op = Take();
                return new RangePatternSyntax(low, op, ParseLiteralValue());
            }

            return new LiteralPatternSyntax(low);
        }

        Error(Codes.ExpectedPattern, Kind == SyntaxKind.EndOfFile ? new Text.TextSpan(_lastEnd, 0) : Current.Span, SyntaxFacts.Describe(Kind));
        return new DiscardPatternSyntax(Missing(SyntaxKind.Underscore));
    }

    private bool IsLiteralPatternStart() => Kind is SyntaxKind.IntegerLiteral or SyntaxKind.FloatLiteral or SyntaxKind.CharLiteral
        or SyntaxKind.ByteLiteral or SyntaxKind.StringLiteral or SyntaxKind.ByteStringLiteral or SyntaxKind.TrueKeyword
        or SyntaxKind.FalseKeyword or SyntaxKind.NullKeyword
        || (Kind == SyntaxKind.Minus && PeekKind(1) is SyntaxKind.IntegerLiteral or SyntaxKind.FloatLiteral);

    private ExpressionSyntax ParseLiteralValue()
    {
        if (Kind == SyntaxKind.Minus)
        {
            SyntaxToken minus = Take();
            return new PrefixUnarySyntax(minus, new LiteralExpressionSyntax(Take()));
        }

        if (IsLiteralPatternStart())
        {
            return new LiteralExpressionSyntax(Take());
        }

        Error(Codes.ExpectedPattern, Current.Span, SyntaxFacts.Describe(Kind));
        return new MissingExpressionSyntax(Missing(SyntaxKind.IntegerLiteral));
    }

    /// <summary>From the '.' of <c>[Type].Case[(fields)]</c>.</summary>
    private CasePatternSyntax ParseCasePattern(TypeSyntax? type)
    {
        SyntaxToken dot = Expect(SyntaxKind.Dot);
        SyntaxToken name = ExpectName();
        if (Kind != SyntaxKind.OpenParen || AtNewLine)
        {
            return new CasePatternSyntax(type, dot, name, null, null, null);
        }

        SyntaxToken open = Take();
        SeparatedList<SubPatternSyntax> fields = Group(true, () => ParseSeparated(ParseSubPattern, SyntaxKind.CloseParen));
        return new CasePatternSyntax(type, dot, name, open, fields, Expect(SyntaxKind.CloseParen));
    }

    private SubPatternSyntax ParseSubPattern()
    {
        if (Kind == SyntaxKind.Identifier && PeekKind(1) == SyntaxKind.Colon)
        {
            SyntaxToken name = Take();
            SyntaxToken colon = Take();
            return new SubPatternSyntax(name, colon, ParsePattern());
        }

        return new SubPatternSyntax(null, null, ParsePattern());
    }

    /// <summary>
    /// After <c>is</c> in an expression: a type with an optional name, or a single pattern. <c>is Shape.Circle(r)</c>
    /// reads first as a type, then becomes a case pattern when '(' follows.
    /// </summary>
    private PatternSyntax ParseIsPattern()
    {
        if (Kind is SyntaxKind.Underscore or SyntaxKind.Dot or SyntaxKind.DotDot or SyntaxKind.DotDotEquals or SyntaxKind.OpenParen or SyntaxKind.OpenBrace or SyntaxKind.Less
            or SyntaxKind.LessEquals or SyntaxKind.Greater or SyntaxKind.EqualsEquals or SyntaxKind.BangEquals || IsLiteralPatternStart())
        {
            return ParseSinglePattern();
        }

        if (Kind == SyntaxKind.Identifier && PeekKind(1) == SyntaxKind.Dot && PeekKind(2) == SyntaxKind.Identifier)
        {
            // Type.Case(…) or a qualified type: decide after the path.
            State state = Save();
            _ = ParsePath();
            bool isCase = Kind == SyntaxKind.OpenParen && !AtNewLine;
            Restore(state);
            if (isCase)
            {
                return ParseSinglePattern();
            }
        }

        TypeSyntax type = ParseType(inExpression: true);
        SyntaxToken? name = Kind == SyntaxKind.Identifier && !NewlineStops && !IsWord("with") ? Take() : null;
        return new TypePatternSyntax(null, type, name);
    }
}
