using Thrud.Compiler.Diagnostics;

namespace Thrud.Compiler.Syntax;

internal sealed partial class Parser
{
    private BlockSyntax ParseBlock()
    {
        SyntaxToken open = Expect(SyntaxKind.OpenBrace);
        SyntaxList<SyntaxElement> items = Group(false, () => ParseItems(ItemContext.Block));
        return new BlockSyntax(open, items, Expect(SyntaxKind.CloseBrace));
    }

    /// <summary>A statement that is not a declaration.</summary>
    private StatementSyntax ParseStatement()
    {
        if (!Enter())
        {
            Leave();
            return new ExpressionStatementSyntax(new MissingExpressionSyntax(Missing(SyntaxKind.Identifier)));
        }

        try
        {
            return ParseStatementCore();
        }
        finally
        {
            Leave();
        }
    }

    private StatementSyntax ParseStatementCore()
    {
        LabelSyntax? label = null;
        if (Kind == SyntaxKind.Identifier && PeekKind(1) == SyntaxKind.Colon
            && (PeekKind(2) is SyntaxKind.WhileKeyword or SyntaxKind.DoKeyword or SyntaxKind.ForKeyword
                || (PeekKind(2) == SyntaxKind.ConstKeyword && PeekKind(3) == SyntaxKind.ForKeyword)))
        {
            SyntaxToken name = Take();
            label = new LabelSyntax(name, Take());
        }

        switch (Kind)
        {
            case SyntaxKind.OpenBrace:
                return ParseBlock();
            case SyntaxKind.IfKeyword:
                return ParseIf(null);
            case SyntaxKind.ConstKeyword when PeekKind(1) == SyntaxKind.IfKeyword:
                return ParseIf(Take());
            case SyntaxKind.WhileKeyword:
                return ParseWhile(label);
            case SyntaxKind.DoKeyword:
                return ParseDoWhile(label);
            case SyntaxKind.ForKeyword:
                return ParseFor(label, null);
            case SyntaxKind.ConstKeyword when PeekKind(1) == SyntaxKind.ForKeyword:
                return ParseFor(label, Take());
            case SyntaxKind.MatchKeyword:
                return ParseMatchStatement(null);
            case SyntaxKind.ConstKeyword when PeekKind(1) == SyntaxKind.MatchKeyword:
                return ParseMatchStatement(Take());
            case SyntaxKind.TryKeyword when !(PeekKind(1) == SyntaxKind.Question && Adjacent(1)):
                return ParseTry();
            case SyntaxKind.DeferKeyword:
            {
                SyntaxToken keyword = Take();
                return new DeferStatementSyntax(keyword, ParseBody());
            }

            case SyntaxKind.UsingKeyword:
                return ParseUsing();
            case SyntaxKind.Identifier when IsWord("checked") && PeekKind(1) == SyntaxKind.OpenBrace:
            {
                SyntaxToken word = Take();
                return new CheckedStatementSyntax(word, ParseBlock());
            }
        }

        StatementSyntax? simple = ParseJump();
        if (simple != null)
        {
            return simple;
        }

        return new ExpressionStatementSyntax(ParseExpressionInStatement());
    }

    /// <summary>An expression used as a statement: an assignment in it is allowed.</summary>
    private ExpressionSyntax ParseExpressionInStatement() => ParseExpression();

    /// <summary><c>return</c>, <c>break</c>, <c>continue</c>, <c>throw</c> and <c>yield</c>, or null.</summary>
    private StatementSyntax? ParseJump()
    {
        switch (Kind)
        {
            case SyntaxKind.ReturnKeyword:
            {
                SyntaxToken keyword = Take();
                return new JumpStatementSyntax(SyntaxKind.ReturnStatement, keyword, ValueOnSameLine() ? ParseExpression() : null);
            }

            case SyntaxKind.ThrowKeyword:
            {
                SyntaxToken keyword = Take();
                return new JumpStatementSyntax(SyntaxKind.ThrowStatement, keyword, ValueOnSameLine() ? ParseExpression() : null);
            }

            case SyntaxKind.YieldKeyword:
            {
                SyntaxToken keyword = Take();
                return new JumpStatementSyntax(SyntaxKind.YieldStatement, keyword, ParseExpression());
            }

            case SyntaxKind.BreakKeyword or SyntaxKind.ContinueKeyword:
            {
                SyntaxKind kind = Kind == SyntaxKind.BreakKeyword ? SyntaxKind.BreakStatement : SyntaxKind.ContinueStatement;
                SyntaxToken keyword = Take();
                SyntaxToken? label = Kind == SyntaxKind.Identifier && !Current.HasNewlineBefore ? Take() : null;
                return new LoopJumpStatementSyntax(kind, keyword, label);
            }

            default:
                return null;
        }
    }

    /// <summary>Whether a value follows on the same line, as after <c>return</c>.</summary>
    private bool ValueOnSameLine() => !Current.HasNewlineBefore && Kind is not (SyntaxKind.CloseBrace or SyntaxKind.Semicolon
        or SyntaxKind.EndOfFile or SyntaxKind.CloseParen or SyntaxKind.CloseBracket or SyntaxKind.Comma or SyntaxKind.ElseKeyword
        or SyntaxKind.CaseKeyword);

    /// <summary>The body of <c>if</c>, loops, <c>catch</c> and <c>defer</c>: a block, or <c>=&gt;</c> and one statement on the same line.</summary>
    private StatementSyntax ParseBody()
    {
        if (Kind == SyntaxKind.FatArrow)
        {
            SyntaxToken arrow = Take();
            if (Current.HasNewlineBefore)
            {
                Error(Codes.ArrowBodyOnNextLine, Current.Span);
            }

            return new ArrowStatementSyntax(arrow, ParseSimpleStatement());
        }

        return ParseBlock();
    }

    /// <summary>What can follow <c>=&gt;</c>: an expression, a jump, or <c>checked { … }</c>.</summary>
    private StatementSyntax ParseSimpleStatement()
    {
        if (IsWord("checked") && PeekKind(1) == SyntaxKind.OpenBrace)
        {
            SyntaxToken word = Take();
            return new CheckedStatementSyntax(word, ParseBlock());
        }

        return ParseJump() ?? new ExpressionStatementSyntax(ParseExpression());
    }

    /// <summary>The parts of a condition, joined by &amp;&amp;: expressions and <c>let binding = value</c>.</summary>
    private SeparatedList<ExpressionSyntax> ParseCondition()
    {
        return Condition(() =>
        {
            var elements = new List<SyntaxElement>();
            while (true)
            {
                if (Kind == SyntaxKind.LetKeyword)
                {
                    SyntaxToken let = Take();
                    BindingSyntax binding = ParseBinding();
                    SyntaxToken equals = Expect(SyntaxKind.Equals);
                    ExpressionSyntax value = ParseBinary(SyntaxFacts.AndPrecedence + 1);
                    elements.Add(new LetConditionSyntax(let, binding, equals, value));
                }
                else
                {
                    ExpressionSyntax part = ParseExpression();
                    if (part is AssignmentExpressionSyntax)
                    {
                        Error(Codes.AssignmentAsCondition, part.Span);
                    }

                    elements.Add(part);
                }

                if (Kind == SyntaxKind.AmpAmp && PeekKind(1) == SyntaxKind.LetKeyword)
                {
                    elements.Add(Take());
                    continue;
                }

                if (Kind == SyntaxKind.AmpAmp && elements[^1] is LetConditionSyntax)
                {
                    elements.Add(Take());
                    continue;
                }

                break;
            }

            return new SeparatedList<ExpressionSyntax>([.. elements]);
        });
    }

    private IfStatementSyntax ParseIf(SyntaxToken? constKeyword)
    {
        SyntaxToken ifKeyword = Expect(SyntaxKind.IfKeyword);
        SeparatedList<ExpressionSyntax> condition = ParseCondition();
        StatementSyntax body = ParseBody();
        ElseClauseSyntax? elseClause = null;
        if (Kind == SyntaxKind.ElseKeyword)
        {
            SyntaxToken elseKeyword = Take();
            SyntaxNode elseBody;
            if (Kind == SyntaxKind.IfKeyword)
            {
                elseBody = ParseIf(null);
            }
            else if (Kind == SyntaxKind.ConstKeyword && PeekKind(1) == SyntaxKind.IfKeyword)
            {
                elseBody = ParseIf(Take());
            }
            else
            {
                elseBody = ParseBody();
            }

            elseClause = new ElseClauseSyntax(elseKeyword, elseBody);
        }

        return new IfStatementSyntax(constKeyword, ifKeyword, condition, body, elseClause);
    }

    private WhileStatementSyntax ParseWhile(LabelSyntax? label)
    {
        SyntaxToken keyword = Take();
        SeparatedList<ExpressionSyntax> condition = ParseCondition();
        return new WhileStatementSyntax(label, keyword, condition, ParseBody());
    }

    private DoWhileStatementSyntax ParseDoWhile(LabelSyntax? label)
    {
        SyntaxToken doKeyword = Take();
        BlockSyntax body = ParseBlock();
        SyntaxToken whileKeyword = Expect(SyntaxKind.WhileKeyword);
        ExpressionSyntax condition = Condition(ParseExpression);
        if (condition is AssignmentExpressionSyntax)
        {
            Error(Codes.AssignmentAsCondition, condition.Span);
        }

        return new DoWhileStatementSyntax(label, doKeyword, body, whileKeyword, condition);
    }

    private ForStatementSyntax ParseFor(LabelSyntax? label, SyntaxToken? constKeyword)
    {
        SyntaxToken forKeyword = Take();
        SyntaxToken? refKeyword = TakeIf(SyntaxKind.RefKeyword);
        BindingSyntax binding = ParseBinding();
        SyntaxToken inKeyword = Expect(SyntaxKind.InKeyword);
        ExpressionSyntax collection = Condition(ParseExpression);
        return new ForStatementSyntax(label, constKeyword, forKeyword, refKeyword, binding, inKeyword, collection, ParseBody());
    }

    private MatchStatementSyntax ParseMatchStatement(SyntaxToken? constKeyword)
    {
        SyntaxToken matchKeyword = Take();
        ExpressionSyntax subject = Condition(ParseExpression);
        SyntaxToken open = Expect(SyntaxKind.OpenBrace);
        SyntaxList<SyntaxElement> cases = Group(false, () => ParseMatchCases(isExpression: false));
        return new MatchStatementSyntax(constKeyword, matchKeyword, subject, open, cases, Expect(SyntaxKind.CloseBrace));
    }

    private SyntaxList<SyntaxElement> ParseMatchCases(bool isExpression)
    {
        var cases = new List<SyntaxElement>();
        while (Kind is not (SyntaxKind.CloseBrace or SyntaxKind.EndOfFile))
        {
            if (Kind is SyntaxKind.Semicolon or SyntaxKind.Comma)
            {
                cases.Add(Take());
                continue;
            }

            int before = _pos;
            if (Kind != SyntaxKind.CaseKeyword)
            {
                ErrorExpected("'case'");
                SkipToEndOfStatement();
                if (_pos == before)
                {
                    Skip();
                }

                continue;
            }

            SyntaxToken caseKeyword = Take();
            PatternSyntax pattern = ParsePattern();
            SyntaxToken? ifKeyword = null;
            ExpressionSyntax? guard = null;
            if (Kind == SyntaxKind.IfKeyword)
            {
                ifKeyword = Take();
                guard = Condition(ParseExpression);
                if (guard is AssignmentExpressionSyntax)
                {
                    Error(Codes.AssignmentAsCondition, guard.Span);
                }
            }

            SyntaxToken arrow = Expect(SyntaxKind.FatArrow);
            SyntaxNode body;
            if (Kind == SyntaxKind.OpenBrace)
            {
                body = ParseBlock();
            }
            else if (isExpression)
            {
                body = ParseExpression();
            }
            else
            {
                body = ParseStatement();
            }

            cases.Add(new MatchCaseSyntax(caseKeyword, pattern, ifKeyword, guard, arrow, body));
            if (isExpression && Kind == SyntaxKind.Comma)
            {
                continue;
            }

            EndOfItem(cases);
        }

        return List(cases);
    }

    private TryStatementSyntax ParseTry()
    {
        SyntaxToken tryKeyword = Take();
        StatementSyntax body = ParseBody();
        var catches = new List<CatchClauseSyntax>();
        while (Kind == SyntaxKind.CatchKeyword)
        {
            SyntaxToken catchKeyword = Take();
            SyntaxToken? name = null;
            TypeAnnotationSyntax? type = null;
            if (Kind == SyntaxKind.Identifier && !Current.HasNewlineBefore)
            {
                name = Take();
                type = ParseTypeAnnotation(required: false);
            }

            SyntaxToken? ifKeyword = null;
            ExpressionSyntax? filter = null;
            if (Kind == SyntaxKind.IfKeyword)
            {
                ifKeyword = Take();
                filter = Condition(ParseExpression);
            }

            catches.Add(new CatchClauseSyntax(catchKeyword, name, type, ifKeyword, filter, ParseBody()));
        }

        FinallyClauseSyntax? finallyClause = null;
        if (Kind == SyntaxKind.FinallyKeyword)
        {
            SyntaxToken finallyKeyword = Take();
            finallyClause = new FinallyClauseSyntax(finallyKeyword, ParseBody());
        }

        return new TryStatementSyntax(tryKeyword, body, List(catches), finallyClause);
    }

    private UsingStatementSyntax ParseUsing()
    {
        SyntaxToken usingKeyword = Take();
        BindingSyntax binding = ParseBinding();
        TypeAnnotationSyntax? type = ParseTypeAnnotation(required: false);
        EqualsValueSyntax value = ParseEqualsValue() ?? new EqualsValueSyntax(Expect(SyntaxKind.Equals), ParseExpression());
        return new UsingStatementSyntax(usingKeyword, binding, type, value);
    }

    // Bindings.

    private BindingSyntax ParseBinding()
    {
        switch (Kind)
        {
            case SyntaxKind.Underscore:
                return new DiscardBindingSyntax(Take());
            case SyntaxKind.OpenParen:
            {
                SyntaxToken open = Take();
                SeparatedList<BindingSyntax> elements = Group(true, () => ParseSeparated(ParseBinding, SyntaxKind.CloseParen, allowEmpty: false));
                return new TupleBindingSyntax(open, elements, Expect(SyntaxKind.CloseParen));
            }

            default:
                return new NameBindingSyntax(ExpectName());
        }
    }
}
