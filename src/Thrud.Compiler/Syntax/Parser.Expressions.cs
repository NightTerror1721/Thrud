using Thrud.Compiler.Diagnostics;

namespace Thrud.Compiler.Syntax;

internal sealed partial class Parser
{
    /// <summary>A whole expression, assignment included.</summary>
    private ExpressionSyntax ParseExpression()
    {
        if (!Enter())
        {
            Leave();
            return new MissingExpressionSyntax(Missing(SyntaxKind.Identifier));
        }

        try
        {
            ExpressionSyntax target = ParseNonAssignment();
            if (!NewlineStops)
            {
                SyntaxToken? op = TakeAssignmentOperator();
                if (op != null)
                {
                    return new AssignmentExpressionSyntax(target, op, ParseExpression());
                }
            }

            return target;
        }
        finally
        {
            Leave();
        }
    }

    private SyntaxToken? TakeAssignmentOperator()
    {
        if (Kind == SyntaxKind.Greater && PeekKind(1) == SyntaxKind.Greater && PeekKind(2) == SyntaxKind.Equals && Adjacent(1) && Adjacent(2))
        {
            return TakeJoined(SyntaxKind.GreaterGreaterEquals, 3);
        }

        return SyntaxFacts.IsAssignmentOperator(Kind) ? Take() : null;
    }

    /// <summary>Level 16 and below: lambdas, <c>throw</c>, <c>if</c> and <c>match</c> expressions, and the conditional operator.</summary>
    private ExpressionSyntax ParseNonAssignment()
    {
        switch (Kind)
        {
            case SyntaxKind.ThrowKeyword:
            {
                SyntaxToken keyword = Take();
                return new ThrowExpressionSyntax(keyword, ParseNonAssignment());
            }

            case SyntaxKind.IfKeyword:
                return ParseIfExpression();
            case SyntaxKind.MatchKeyword:
                return ParseMatchExpression();
        }

        if (IsLambdaStart())
        {
            return ParseLambda();
        }

        return ParseConditional();
    }

    private ExpressionSyntax ParseConditional()
    {
        ExpressionSyntax condition = ParseBinary(1);
        if (Kind != SyntaxKind.Question)
        {
            return condition;
        }

        SyntaxToken question = Take();
        ExpressionSyntax whenTrue = Group(true, ParseNonAssignment);
        SyntaxToken colon = Expect(SyntaxKind.Colon);
        return new ConditionalExpressionSyntax(condition, question, whenTrue, colon, ParseNonAssignment());
    }

    /// <summary>The binary operator at the current token, joining adjacent '&gt;' tokens; or None.</summary>
    private (SyntaxKind Kind, int Tokens) PeekBinaryOperator()
    {
        SyntaxKind kind = Kind;
        if (kind == SyntaxKind.Greater)
        {
            if (PeekKind(1) == SyntaxKind.Greater && Adjacent(1))
            {
                // '>>=' is an assignment, not a shift.
                if (PeekKind(2) == SyntaxKind.Equals && Adjacent(2))
                {
                    return (SyntaxKind.None, 0);
                }

                return (SyntaxKind.GreaterGreater, 2);
            }

            if (PeekKind(1) == SyntaxKind.Equals && Adjacent(1))
            {
                return (SyntaxKind.GreaterEquals, 2);
            }
        }

        return (kind, 1);
    }

    private ExpressionSyntax ParseBinary(int minPrecedence)
    {
        ExpressionSyntax left = ParseUnaryAndCasts();
        while (true)
        {
            if (NewlineStops)
            {
                break;
            }

            (SyntaxKind kind, int count) = PeekBinaryOperator();
            int precedence = SyntaxFacts.BinaryPrecedence(kind);
            if (precedence == 0 || precedence < minPrecedence)
            {
                break;
            }

            if (kind == SyntaxKind.AmpAmp && _inCondition && PeekKind(1) == SyntaxKind.LetKeyword)
            {
                break;
            }

            bool comparison = precedence == SyntaxFacts.ComparisonPrecedence;
            if (comparison && left is BinaryExpressionSyntax { Operator.Kind: var leftKind } && SyntaxFacts.BinaryPrecedence(leftKind) == SyntaxFacts.ComparisonPrecedence
                || comparison && left is IsExpressionSyntax)
            {
                Error(Codes.ChainedComparison, Current.Span);
            }

            if (kind == SyntaxKind.IsKeyword)
            {
                SyntaxToken isKeyword = Take();
                left = new IsExpressionSyntax(left, isKeyword, ParseIsPattern());
                continue;
            }

            SyntaxToken op = count > 1 ? TakeJoined(kind, count) : Take();
            if (kind is SyntaxKind.DotDot or SyntaxKind.DotDotEquals)
            {
                ExpressionSyntax? end = CanStartExpression() ? ParseBinary(precedence + 1) : null;
                left = new RangeExpressionSyntax(left, op, end);
                continue;
            }

            // '??' groups to the right; the others to the left.
            ExpressionSyntax right = ParseBinary(kind == SyntaxKind.QuestionQuestion ? precedence : precedence + 1);
            left = new BinaryExpressionSyntax(left, op, right);
        }

        return left;
    }

    /// <summary>Whether the current token can start an expression, on the same line.</summary>
    private bool CanStartExpression()
    {
        if (AtNewLine)
        {
            return false;
        }

        return Kind switch
        {
            SyntaxKind.Identifier or SyntaxKind.Underscore or SyntaxKind.IntegerLiteral or SyntaxKind.FloatLiteral
                or SyntaxKind.CharLiteral or SyntaxKind.ByteLiteral or SyntaxKind.StringLiteral or SyntaxKind.ByteStringLiteral
                or SyntaxKind.InterpolatedStringStart or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or SyntaxKind.NullKeyword
                or SyntaxKind.ThisKeyword or SyntaxKind.SuperKeyword or SyntaxKind.OpenParen or SyntaxKind.OpenBracket
                or SyntaxKind.Minus or SyntaxKind.Bang or SyntaxKind.Tilde or SyntaxKind.PlusPlus or SyntaxKind.MinusMinus
                or SyntaxKind.Dot or SyntaxKind.TypeofKeyword or SyntaxKind.NameofKeyword or SyntaxKind.SizeofKeyword
                or SyntaxKind.AlignofKeyword or SyntaxKind.IfKeyword or SyntaxKind.MatchKeyword or SyntaxKind.ThrowKeyword
                or SyntaxKind.TryKeyword or SyntaxKind.CoKeyword => true,
            SyntaxKind.ConstKeyword => PeekKind(1) == SyntaxKind.OpenParen,
            SyntaxKind.OpenBrace => !_inCondition,
            _ => false,
        };
    }

    /// <summary>Levels 2 and 3: prefix operators, then <c>as</c>, <c>as!</c> and <c>with</c>.</summary>
    private ExpressionSyntax ParseUnaryAndCasts()
    {
        ExpressionSyntax value = ParsePrefix();
        while (!NewlineStops)
        {
            if (Kind == SyntaxKind.AsKeyword)
            {
                SyntaxToken op = PeekKind(1) == SyntaxKind.Bang && Adjacent(1) ? TakeJoined(SyntaxKind.AsBang, 2) : Take();
                value = new CastExpressionSyntax(value, op, ParseType(inExpression: true));
                continue;
            }

            if (IsWord("with") && PeekKind(1) == SyntaxKind.OpenBrace)
            {
                SyntaxToken with = Take();
                value = new WithExpressionSyntax(value, with, ParseStructLiteral());
                continue;
            }

            break;
        }

        return value;
    }

    private ExpressionSyntax ParsePrefix()
    {
        if (!Enter())
        {
            Leave();
            return new MissingExpressionSyntax(Missing(SyntaxKind.Identifier));
        }

        try
        {
            switch (Kind)
            {
                case SyntaxKind.Minus or SyntaxKind.Bang or SyntaxKind.Tilde or SyntaxKind.PlusPlus or SyntaxKind.MinusMinus:
                {
                    SyntaxToken op = Take();
                    return new PrefixUnarySyntax(op, ParsePrefix());
                }

                case SyntaxKind.ThrowKeyword:
                {
                    SyntaxToken keyword = Take();
                    return new ThrowExpressionSyntax(keyword, ParseNonAssignment());
                }

                case SyntaxKind.TryKeyword when PeekKind(1) == SyntaxKind.Question && Adjacent(1):
                {
                    SyntaxToken op = TakeJoined(SyntaxKind.TryQuestion, 2);
                    return new PrefixUnarySyntax(op, ParsePrefix());
                }

                case SyntaxKind.Identifier when IsWord("start") && !NewlineBeforeAt(1)
                    && PeekKind(1) is SyntaxKind.Identifier or SyntaxKind.ThisKeyword or SyntaxKind.SuperKeyword or SyntaxKind.CoKeyword:
                {
                    SyntaxToken op = Take();
                    return new PrefixUnarySyntax(op, Kind == SyntaxKind.CoKeyword ? ParseLambda() : ParsePrefix());
                }
            }

            return ParsePostfix(ParsePrimary());
        }
        finally
        {
            Leave();
        }
    }

    private ExpressionSyntax ParsePostfix(ExpressionSyntax value)
    {
        while (true)
        {
            SyntaxKind kind = Kind;
            if (kind is SyntaxKind.Dot or SyntaxKind.QuestionDot)
            {
                // '.' continues the previous line; a lone '.' starting a statement is not a member access.
                SyntaxToken dot = Take();
                if (kind == SyntaxKind.Dot && Kind == SyntaxKind.OpenParen)
                {
                    SyntaxToken open = Take();
                    ExpressionSyntax member = Group(true, ParseExpression);
                    value = new ReflectionMemberAccessSyntax(value, dot, open, member, Expect(SyntaxKind.CloseParen));
                    continue;
                }

                SyntaxToken name = Kind is SyntaxKind.Identifier or SyntaxKind.IntegerLiteral || SyntaxFacts.IsKeyword(Kind)
                    ? Take()
                    : ExpectName();
                TypeArgumentListSyntax? typeArguments = Kind == SyntaxKind.Less ? TryParseTypeArgumentsInExpression() : null;
                value = new MemberAccessSyntax(value, dot, name, typeArguments);
                continue;
            }

            if (AtNewLine)
            {
                break;
            }

            switch (kind)
            {
                case SyntaxKind.OpenParen:
                    value = new InvocationSyntax(value, ParseArgumentList());
                    continue;
                case SyntaxKind.OpenBracket or SyntaxKind.QuestionBracket:
                {
                    SyntaxToken open = Take();
                    SeparatedList<ExpressionSyntax> indexes = Group(true, () => ParseSeparated(ParseIndex, SyntaxKind.CloseBracket, allowEmpty: false));
                    value = new ElementAccessSyntax(value, open, indexes, Expect(SyntaxKind.CloseBracket));
                    continue;
                }

                case SyntaxKind.Bang or SyntaxKind.PlusPlus or SyntaxKind.MinusMinus:
                    value = new PostfixUnarySyntax(value, Take());
                    continue;
            }

            break;
        }

        return value;
    }

    /// <summary>An index: an expression, or a range whose ends can be left out.</summary>
    private ExpressionSyntax ParseIndex()
    {
        if (Kind is SyntaxKind.DotDot or SyntaxKind.DotDotEquals)
        {
            SyntaxToken op = Take();
            ExpressionSyntax? end = Kind is SyntaxKind.CloseBracket or SyntaxKind.Comma ? null : ParseBinary(SyntaxFacts.RangePrecedence + 1);
            return new RangeExpressionSyntax(null, op, end);
        }

        return ParseExpression();
    }

    private ArgumentListSyntax ParseArgumentList()
    {
        SyntaxToken open = Expect(SyntaxKind.OpenParen);
        SeparatedList<ArgumentSyntax> arguments = Group(true, () => ParseSeparated(ParseArgument, SyntaxKind.CloseParen));
        return new ArgumentListSyntax(open, arguments, Expect(SyntaxKind.CloseParen));
    }

    private ArgumentSyntax ParseArgument()
    {
        SyntaxToken? name = null;
        SyntaxToken? colon = null;
        if (Kind == SyntaxKind.Identifier && PeekKind(1) == SyntaxKind.Colon)
        {
            name = Take();
            colon = Take();
        }

        SyntaxToken? modifier = null;
        if (Kind is SyntaxKind.RefKeyword or SyntaxKind.InKeyword)
        {
            modifier = Take();
        }
        else if (Kind == SyntaxKind.OutKeyword)
        {
            modifier = Take();
            if (Kind == SyntaxKind.LetKeyword)
            {
                SyntaxToken let = Take();
                return new ArgumentSyntax(name, colon, modifier, new OutDeclarationSyntax(let, ExpectName()));
            }

            if (Kind == SyntaxKind.Underscore)
            {
                return new ArgumentSyntax(name, colon, modifier, new DiscardBindingSyntax(Take()));
            }
        }

        return new ArgumentSyntax(name, colon, modifier, ParseExpression());
    }

    // Primary expressions.

    private ExpressionSyntax ParsePrimary()
    {
        switch (Kind)
        {
            case SyntaxKind.IntegerLiteral or SyntaxKind.FloatLiteral or SyntaxKind.CharLiteral or SyntaxKind.ByteLiteral
                or SyntaxKind.StringLiteral or SyntaxKind.ByteStringLiteral or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword
                or SyntaxKind.NullKeyword:
                return new LiteralExpressionSyntax(Take());
            case SyntaxKind.InterpolatedStringStart:
                return ParseInterpolatedString();
            case SyntaxKind.ThisKeyword:
                return new KeywordExpressionSyntax(SyntaxKind.ThisExpression, Take());
            case SyntaxKind.SuperKeyword:
                return new KeywordExpressionSyntax(SyntaxKind.SuperExpression, Take());
            case SyntaxKind.Dot when PeekKind(1) == SyntaxKind.Identifier:
            {
                SyntaxToken dot = Take();
                return new ImplicitMemberExpressionSyntax(dot, Take());
            }

            case SyntaxKind.ConstKeyword when PeekKind(1) == SyntaxKind.OpenParen:
                return ParseOperatorCall(SyntaxKind.ConstExpression, OperandKind.Expression);
            case SyntaxKind.TypeofKeyword:
                return ParseOperatorCall(SyntaxKind.TypeofExpression, OperandKind.TypeOrExpression);
            case SyntaxKind.NameofKeyword:
                return ParseOperatorCall(SyntaxKind.NameofExpression, OperandKind.Path);
            case SyntaxKind.SizeofKeyword or SyntaxKind.AlignofKeyword:
                return ParseOperatorCall(SyntaxKind.SizeofExpression, OperandKind.Type);
            case SyntaxKind.OpenParen:
                return ParseParenthesized();
            case SyntaxKind.OpenBracket:
                return ParseCollection();
            case SyntaxKind.OpenBrace when !_inCondition:
                return ParseStructLiteral();
            case SyntaxKind.IfKeyword:
                return ParseIfExpression();
            case SyntaxKind.MatchKeyword:
                return ParseMatchExpression();
            case SyntaxKind.Identifier:
            {
                if (IsWord("checked") && PeekKind(1) == SyntaxKind.OpenParen)
                {
                    return ParseOperatorCall(SyntaxKind.CheckedExpression, OperandKind.Expression);
                }

                SyntaxToken name = Take();
                if (Kind == SyntaxKind.Less && !Current.HasNewlineBefore)
                {
                    TypeArgumentListSyntax? typeArguments = TryParseTypeArgumentsInExpression();
                    if (typeArguments != null)
                    {
                        return new GenericNameExpressionSyntax(name, typeArguments);
                    }
                }

                return new NameExpressionSyntax(name);
            }

            case SyntaxKind.Underscore:
                // '_ = value' discards a value, as does '_' in a tuple that is assigned; anywhere else '_' is not a
                // name. In a tuple, the binder tells which.
                if (PeekKind(1) is not (SyntaxKind.Equals or SyntaxKind.Comma or SyntaxKind.CloseParen))
                {
                    Error(Codes.UnderscoreAsName, Current.Span);
                }

                return new NameExpressionSyntax(Take());
        }

        ReportExpectedExpression();
        return new MissingExpressionSyntax(Missing(SyntaxKind.Identifier));
    }

    private void ReportExpectedExpression()
    {
        Text.TextSpan span = Kind == SyntaxKind.EndOfFile ? new Text.TextSpan(_lastEnd, 0) : Current.Span;
        Error(Codes.ExpectedExpression, span, SyntaxFacts.Describe(Kind));
    }

    private enum OperandKind
    {
        Expression,
        Type,
        TypeOrExpression,
        Path,
    }

    private OperatorCallSyntax ParseOperatorCall(SyntaxKind kind, OperandKind operandKind)
    {
        SyntaxToken keyword = Take();
        SyntaxToken open = Expect(SyntaxKind.OpenParen);
        SyntaxToken? typeWord = null;
        SyntaxNode operand = Group<SyntaxNode>(true, () =>
        {
            switch (operandKind)
            {
                case OperandKind.Type:
                    return ParseType();
                case OperandKind.Path:
                    return ParsePath();
                case OperandKind.TypeOrExpression:
                {
                    if (IsWord("type") && PeekKind(1) != SyntaxKind.CloseParen)
                    {
                        typeWord = Take();
                        return ParseType();
                    }

                    // A type if it reads as one up to ')'; otherwise an expression. A plain name stays an
                    // expression and the binder decides what it names.
                    State state = Save();
                    if (Kind != SyntaxKind.Identifier || PeekKind(1) != SyntaxKind.CloseParen)
                    {
                        TypeSyntax type = ParseType();
                        if (!HasErrorsSince(state) && Kind == SyntaxKind.CloseParen && type is not NamedTypeSyntax { TypeArguments: null })
                        {
                            return type;
                        }

                        Restore(state);
                    }

                    return ParseExpression();
                }

                default:
                    return ParseExpression();
            }
        });
        return new OperatorCallSyntax(kind, keyword, open, typeWord, operand, Expect(SyntaxKind.CloseParen));
    }

    /// <summary>A parenthesized expression or a tuple.</summary>
    private ExpressionSyntax ParseParenthesized()
    {
        SyntaxToken open = Take();
        return Group<ExpressionSyntax>(true, () =>
        {
            if (Kind == SyntaxKind.CloseParen)
            {
                // '()' is only valid as the parameters of a lambda, which is detected earlier.
                ReportExpectedExpression();
                return new TupleExpressionSyntax(open, new SeparatedList<TupleElementSyntax>([]), Take());
            }

            var elements = new List<SyntaxElement> { ParseTupleElement() };
            if (Kind == SyntaxKind.CloseParen && elements[0] is TupleElementSyntax { Name: null } single)
            {
                return new ParenthesizedExpressionSyntax(open, single.Value, Take());
            }

            while (Kind == SyntaxKind.Comma)
            {
                elements.Add(Take());
                if (Kind == SyntaxKind.CloseParen)
                {
                    break;
                }

                elements.Add(ParseTupleElement());
            }

            return (ExpressionSyntax)new TupleExpressionSyntax(open, new SeparatedList<TupleElementSyntax>([.. elements]), Expect(SyntaxKind.CloseParen));
        });
    }

    private TupleElementSyntax ParseTupleElement()
    {
        if (Kind == SyntaxKind.Identifier && PeekKind(1) == SyntaxKind.Colon)
        {
            SyntaxToken name = Take();
            SyntaxToken colon = Take();
            return new TupleElementSyntax(name, colon, ParseExpression());
        }

        return new TupleElementSyntax(null, null, ParseExpression());
    }

    /// <summary><c>[a, b]</c>, <c>[k: v]</c>, <c>[]</c> or <c>[:]</c>.</summary>
    private ExpressionSyntax ParseCollection()
    {
        SyntaxToken open = Take();
        return Group<ExpressionSyntax>(true, () =>
        {
            if (Kind == SyntaxKind.Colon && PeekKind(1) == SyntaxKind.CloseBracket)
            {
                SyntaxToken colon = Take();
                return (ExpressionSyntax)new MapExpressionSyntax(open, colon, new SeparatedList<SyntaxNode>([]), Take());
            }

            if (Kind == SyntaxKind.CloseBracket)
            {
                return new CollectionExpressionSyntax(open, new SeparatedList<SyntaxNode>([]), Take());
            }

            // The first entry decides: a ':' after it makes a map.
            bool isMap = false;
            var elements = new List<SyntaxElement>();
            while (true)
            {
                int before = _pos;
                SyntaxNode element;
                if (Kind == SyntaxKind.DotDot)
                {
                    SyntaxToken dots = Take();
                    element = new SpreadElementSyntax(dots, ParseExpression());
                }
                else
                {
                    ExpressionSyntax value = ParseExpression();
                    if (elements.Count == 0 && Kind == SyntaxKind.Colon)
                    {
                        isMap = true;
                    }

                    if (isMap)
                    {
                        SyntaxToken colon = Expect(SyntaxKind.Colon);
                        element = new MapEntrySyntax(value, colon, ParseExpression());
                    }
                    else
                    {
                        element = value;
                    }
                }

                elements.Add(element);
                if (Kind == SyntaxKind.Comma)
                {
                    elements.Add(Take());
                    if (Kind == SyntaxKind.CloseBracket)
                    {
                        break;
                    }

                    continue;
                }

                if (Kind == SyntaxKind.CloseBracket || Kind == SyntaxKind.EndOfFile || _pos == before)
                {
                    break;
                }

                ErrorExpected("',' or ']'");
                if (!SkipUntilInList(SyntaxKind.CloseBracket))
                {
                    break;
                }

                elements.Add(Take());
            }

            var list = new SeparatedList<SyntaxNode>([.. elements]);
            SyntaxToken close = Expect(SyntaxKind.CloseBracket);
            return isMap ? new MapExpressionSyntax(open, null, list, close) : new CollectionExpressionSyntax(open, list, close);
        });
    }

    private StructLiteralSyntax ParseStructLiteral()
    {
        SyntaxToken open = Expect(SyntaxKind.OpenBrace);
        SeparatedList<FieldInitializerSyntax> fields = Group(true, () => ParseSeparated(() =>
        {
            SyntaxToken name = ExpectName();
            SyntaxToken colon = Expect(SyntaxKind.Colon);
            return new FieldInitializerSyntax(name, colon, ParseExpression());
        }, SyntaxKind.CloseBrace));
        return new StructLiteralSyntax(open, fields, Expect(SyntaxKind.CloseBrace));
    }

    private InterpolatedStringSyntax ParseInterpolatedString()
    {
        SyntaxToken start = Take();
        var contents = new List<SyntaxElement>();
        while (true)
        {
            if (Kind == SyntaxKind.InterpolatedStringText)
            {
                contents.Add(Take());
                continue;
            }

            if (Kind == SyntaxKind.InterpolationOpen)
            {
                SyntaxToken open = Take();
                ExpressionSyntax expression = Group(true, ParseExpression);
                SyntaxToken? format = TakeIf(SyntaxKind.InterpolationFormat);
                if (Kind != SyntaxKind.InterpolationClose)
                {
                    ErrorExpected("'}'");
                    while (Kind is not (SyntaxKind.InterpolationClose or SyntaxKind.InterpolatedStringEnd or SyntaxKind.EndOfFile))
                    {
                        Skip();
                    }
                }

                contents.Add(new InterpolationSyntax(open, expression, format, Expect(SyntaxKind.InterpolationClose)));
                continue;
            }

            break;
        }

        return new InterpolatedStringSyntax(start, List(contents), Expect(SyntaxKind.InterpolatedStringEnd));
    }

    // Lambdas.

    private bool IsLambdaStart()
    {
        if (_inCondition)
        {
            return false;
        }

        int offset = 0;
        if (Kind == SyntaxKind.OpenBracket)
        {
            if (PeekKind(1) != SyntaxKind.WeakKeyword)
            {
                return false;
            }

            return true;
        }

        if (Kind == SyntaxKind.CoKeyword)
        {
            offset = 1;
        }

        SyntaxKind kind = PeekKind(offset);
        if (kind is SyntaxKind.Identifier or SyntaxKind.Underscore)
        {
            return PeekKind(offset + 1) == SyntaxKind.FatArrow;
        }

        if (kind != SyntaxKind.OpenParen)
        {
            return false;
        }

        // Find the matching ')' and look for '=>' after it.
        int depth = 0;
        for (int i = offset; _pos + i < _tokens.Count; i++)
        {
            SyntaxKind k = PeekKind(i);
            if (k is SyntaxKind.OpenParen or SyntaxKind.OpenBracket or SyntaxKind.OpenBrace)
            {
                depth++;
            }
            else if (k is SyntaxKind.CloseParen or SyntaxKind.CloseBracket or SyntaxKind.CloseBrace)
            {
                depth--;
                if (depth == 0)
                {
                    return PeekKind(i + 1) == SyntaxKind.FatArrow;
                }
            }
            else if (k == SyntaxKind.EndOfFile)
            {
                return false;
            }
        }

        return false;
    }

    private LambdaExpressionSyntax ParseLambda()
    {
        _lambdas++;
        LambdaCaptureListSyntax? captures = null;
        if (Kind == SyntaxKind.OpenBracket)
        {
            SyntaxToken open = Take();
            SeparatedList<LambdaCaptureSyntax> list = Group(true, () => ParseSeparated(() =>
            {
                SyntaxToken weak = Expect(SyntaxKind.WeakKeyword);
                SyntaxToken name = Kind == SyntaxKind.ThisKeyword ? Take() : ExpectName();
                return new LambdaCaptureSyntax(weak, name);
            }, SyntaxKind.CloseBracket, allowEmpty: false));
            captures = new LambdaCaptureListSyntax(open, list, Expect(SyntaxKind.CloseBracket));
        }

        SyntaxToken? co = TakeIf(SyntaxKind.CoKeyword);
        SyntaxNode parameters;
        if (Kind == SyntaxKind.OpenParen)
        {
            SyntaxToken open = Take();
            SeparatedList<LambdaParameterSyntax> list = Group(true, () => ParseSeparated(ParseLambdaParameter, SyntaxKind.CloseParen));
            parameters = new LambdaParameterListSyntax(open, list, Expect(SyntaxKind.CloseParen));
        }
        else
        {
            parameters = new LambdaParameterSyntax(null, Kind == SyntaxKind.Underscore ? Take() : ExpectName(), null);
        }

        SyntaxToken arrow = Expect(SyntaxKind.FatArrow);
        SyntaxNode body = Kind == SyntaxKind.OpenBrace
            ? ParseBlock()
            : Group(_ignoreNewlines, ParseSimpleStatement);
        return new LambdaExpressionSyntax(captures, co, parameters, arrow, body);
    }

    private LambdaParameterSyntax ParseLambdaParameter()
    {
        SyntaxToken? modifier = Kind is SyntaxKind.RefKeyword or SyntaxKind.InKeyword or SyntaxKind.OutKeyword ? Take() : null;
        SyntaxToken name = Kind == SyntaxKind.Underscore ? Take() : ExpectName();
        return new LambdaParameterSyntax(modifier, name, ParseTypeAnnotation(required: false));
    }

    // if and match as expressions.

    private IfExpressionSyntax ParseIfExpression()
    {
        SyntaxToken ifKeyword = Take();
        SeparatedList<ExpressionSyntax> condition = ParseCondition();
        SyntaxNode body = ParseValueBody();
        SyntaxToken elseKeyword;
        SyntaxNode elseBody;
        if (Kind == SyntaxKind.ElseKeyword)
        {
            elseKeyword = Take();
            elseBody = Kind == SyntaxKind.IfKeyword ? ParseIfExpression() : ParseValueBody();
        }
        else
        {
            Error(Codes.IfExpressionNeedsElse, ifKeyword.Span);
            elseKeyword = Missing(SyntaxKind.ElseKeyword);
            elseBody = new ArrowExpressionSyntax(Missing(SyntaxKind.FatArrow), new MissingExpressionSyntax(Missing(SyntaxKind.Identifier)));
        }

        return new IfExpressionSyntax(ifKeyword, condition, body, elseKeyword, elseBody);
    }

    /// <summary>A branch that gives a value: a block whose last expression is the value, or <c>=&gt; value</c>.</summary>
    private SyntaxNode ParseValueBody()
    {
        if (Kind == SyntaxKind.FatArrow)
        {
            SyntaxToken arrow = Take();
            return new ArrowExpressionSyntax(arrow, ParseNonAssignment());
        }

        return ParseBlock();
    }

    private MatchExpressionSyntax ParseMatchExpression()
    {
        SyntaxToken matchKeyword = Take();
        ExpressionSyntax subject = Condition(ParseExpression);
        SyntaxToken open = Expect(SyntaxKind.OpenBrace);
        SyntaxList<SyntaxElement> cases = Group(false, () => ParseMatchCases(isExpression: true));
        return new MatchExpressionSyntax(matchKeyword, subject, open, cases, Expect(SyntaxKind.CloseBrace));
    }
}
