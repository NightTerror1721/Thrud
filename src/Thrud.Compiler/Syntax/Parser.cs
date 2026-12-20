using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Syntax;

/// <summary>
/// Recursive descent parser for the grammar in language.md. It never throws on bad input: a missing token is
/// inserted with no text, unexpected tokens are skipped into the leading trivia of the next token, and the tree
/// always holds every token of the file in order.
/// </summary>
internal sealed partial class Parser
{
    /// <summary>Levels of nesting before the parser gives up, so that hostile input cannot overflow the stack.</summary>
    private const int MaxDepth = 200;

    private readonly SourceText _source;
    private readonly TokenList _tokens;
    private readonly DiagnosticBag _diagnostics;
    private readonly List<SyntaxToken> _skipped = [];
    private int _pos;
    private int _skipStart = -1;
    private int _lastEnd;
    private int _lastErrorAt = -1;
    private int _depth;

    // Context. Each one is saved and restored around the constructs that change it.
    private bool _ignoreNewlines;
    private bool _inCondition;
    private int _lambdas;

    private Parser(SourceText source, TokenList tokens, DiagnosticBag diagnostics)
    {
        _source = source;
        _tokens = tokens;
        _diagnostics = diagnostics;
    }

    public static CompilationUnitSyntax ParseFile(SourceText source, DiagnosticBag diagnostics)
    {
        TokenList tokens = Lexer.Lex(source, diagnostics);
        return new Parser(source, tokens, diagnostics).ParseCompilationUnit();
    }

    // Tokens.

    private SyntaxToken Current => _tokens[_pos];

    private SyntaxKind Kind => _tokens[_pos].Kind;

    private SyntaxToken Peek(int offset) => _tokens[Math.Min(_pos + offset, _tokens.Count - 1)];

    private SyntaxKind PeekKind(int offset) => Peek(offset).Kind;

    private bool IsWord(string word) => Kind == SyntaxKind.Identifier && (Current.Flags & TokenFlags.EscapedName) == 0
        && Current.TextChars.SequenceEqual(word);

    private bool IsWordAt(int offset, string word)
    {
        SyntaxToken token = Peek(offset);
        return token.Kind == SyntaxKind.Identifier && (token.Flags & TokenFlags.EscapedName) == 0 && token.TextChars.SequenceEqual(word);
    }

    /// <summary>The token is on a new line, and line ends matter here.</summary>
    private bool AtNewLine => Current.HasNewlineBefore && !_ignoreNewlines;

    private bool NewlineBeforeAt(int offset) => Peek(offset).HasNewlineBefore && !_ignoreNewlines;

    /// <summary>Tokens that continue the expression of the previous line.</summary>
    private static bool IsContinuation(SyntaxKind kind) => kind is SyntaxKind.Dot or SyntaxKind.QuestionDot
        or SyntaxKind.QuestionQuestion or SyntaxKind.Question or SyntaxKind.Colon or SyntaxKind.AmpAmp
        or SyntaxKind.BarBar or SyntaxKind.ElseKeyword or SyntaxKind.CatchKeyword or SyntaxKind.FinallyKeyword;

    /// <summary>A line end before the current token ends the expression.</summary>
    private bool NewlineStops => AtNewLine && !IsContinuation(Kind);

    private SyntaxToken Take()
    {
        SyntaxToken token = _tokens[_pos];
        if (_skipStart >= 0)
        {
            token = token.WithFullStart(_skipStart, [.. _skipped]);
            _skipStart = -1;
            _skipped.Clear();
        }

        if (token.Kind != SyntaxKind.EndOfFile)
        {
            _pos++;
        }

        _lastEnd = token.End;
        return token;
    }

    /// <summary>Two or three adjacent tokens read as one, such as '&gt;' '&gt;' as '&gt;&gt;'.</summary>
    private SyntaxToken TakeJoined(SyntaxKind kind, int count)
    {
        SyntaxToken first = Take();
        int end = first.End;
        for (int i = 1; i < count; i++)
        {
            end = Take().End;
        }

        var joined = new SyntaxToken(_source, kind, first.FullStart, first.Start, end, first.Flags);
        _lastEnd = end;
        return joined;
    }

    private bool Adjacent(int offset) => Peek(offset).FullStart == Peek(offset - 1).End && Peek(offset).Start == Peek(offset).FullStart;

    private SyntaxToken Missing(SyntaxKind kind) =>
        new(_source, kind, _lastEnd, _lastEnd, _lastEnd, TokenFlags.Missing);

    private SyntaxToken Expect(SyntaxKind kind)
    {
        if (Kind == kind)
        {
            return Take();
        }

        ErrorExpected(SyntaxFacts.Describe(kind));
        return Missing(kind);
    }

    private SyntaxToken? TakeIf(SyntaxKind kind) => Kind == kind ? Take() : null;

    private SyntaxToken ExpectName()
    {
        if (Kind == SyntaxKind.Identifier)
        {
            return Take();
        }

        if (Kind == SyntaxKind.Underscore)
        {
            Error(Codes.UnderscoreAsName, Current.Span);
            return Take();
        }

        ErrorExpected("a name");
        return Missing(SyntaxKind.Identifier);
    }

    /// <summary>Moves the current token into the trivia of the next one.</summary>
    private void Skip()
    {
        if (Kind == SyntaxKind.EndOfFile)
        {
            return;
        }

        SyntaxToken token = _tokens[_pos];
        if (_skipStart < 0)
        {
            _skipStart = token.FullStart;
        }

        _skipped.Add(token);
        _pos++;
    }

    // Diagnostics.

    private void Error(DiagnosticDescriptor descriptor, TextSpan span, params object[] arguments)
    {
        // One error per position: a missing token often makes the next ones fail at the same place.
        if (span.Start == _lastErrorAt)
        {
            return;
        }

        _lastErrorAt = span.Start;
        _diagnostics.Add(descriptor, _source, span, arguments);
    }

    private void ErrorExpected(string what)
    {
        TextSpan span = Kind == SyntaxKind.EndOfFile ? new TextSpan(_lastEnd, 0) : Current.Span;
        Error(Codes.ExpectedFound, span, what, SyntaxFacts.Describe(Kind));
    }

    private void Warning(DiagnosticDescriptor descriptor, TextSpan span) => _diagnostics.Add(descriptor, _source, span);

    // Nesting.

    private bool Enter()
    {
        if (++_depth <= MaxDepth)
        {
            return true;
        }

        if (_depth == MaxDepth + 1)
        {
            Error(Codes.NestingTooDeep, Current.Span);

            // Give up on the rest of the file: it all becomes trivia of the end of the file.
            while (Kind != SyntaxKind.EndOfFile)
            {
                Skip();
            }
        }

        return false;
    }

    private void Leave() => _depth--;

    // Speculation.

    private readonly record struct State(int Pos, int SkipStart, SyntaxToken[]? Skipped, int LastEnd, int LastErrorAt, int Diagnostics, int Depth);

    private State Save() => new(_pos, _skipStart, _skipped.Count == 0 ? null : [.. _skipped], _lastEnd, _lastErrorAt, _diagnostics.Count, _depth);

    private void Restore(State state)
    {
        _pos = state.Pos;
        _skipStart = state.SkipStart;
        _skipped.Clear();
        if (state.Skipped != null)
        {
            _skipped.AddRange(state.Skipped);
        }
        _lastEnd = state.LastEnd;
        _lastErrorAt = state.LastErrorAt;
        _diagnostics.Truncate(state.Diagnostics);
        _depth = state.Depth;
    }

    private bool HasErrorsSince(State state) => _diagnostics.Count > state.Diagnostics;

    // Lists.

    private static SyntaxList<T> List<T>(List<T> items)
        where T : SyntaxElement => new([.. items]);

    private static SyntaxList<T> EmptyList<T>()
        where T : SyntaxElement => new([]);

    /// <summary>
    /// Reads elements separated by commas up to <paramref name="close"/>. A comma before the closing token is
    /// allowed when <paramref name="trailingComma"/> is true.
    /// </summary>
    private SeparatedList<T> ParseSeparated<T>(Func<T> parseElement, SyntaxKind close, bool trailingComma = true, bool allowEmpty = true)
        where T : SyntaxElement
    {
        var elements = new List<SyntaxElement>();
        if (Kind == close && allowEmpty)
        {
            return new SeparatedList<T>([]);
        }

        while (true)
        {
            int before = _pos;
            elements.Add(parseElement());
            if (Kind == SyntaxKind.Comma)
            {
                elements.Add(Take());
                if (Kind == close && trailingComma)
                {
                    break;
                }

                continue;
            }

            if (Kind == close || Kind == SyntaxKind.EndOfFile || _pos == before)
            {
                break;
            }

            // Something that is neither a comma nor the end: report it and go on if a comma follows.
            ErrorExpected($"',' or {SyntaxFacts.Describe(close)}");
            if (!SkipUntilInList(close))
            {
                break;
            }

            elements.Add(Take());
            if (Kind == close && trailingComma)
            {
                break;
            }
        }

        return new SeparatedList<T>([.. elements]);
    }

    /// <summary>Skips to the next comma or <paramref name="close"/> of this list; returns true at a comma.</summary>
    private bool SkipUntilInList(SyntaxKind close)
    {
        int depth = 0;
        while (Kind != SyntaxKind.EndOfFile)
        {
            SyntaxKind kind = Kind;
            if (depth == 0 && (kind == close || kind == SyntaxKind.Comma))
            {
                return kind == SyntaxKind.Comma;
            }

            if (depth == 0 && kind is SyntaxKind.CloseBrace or SyntaxKind.CloseParen or SyntaxKind.CloseBracket)
            {
                return false;
            }

            if (kind is SyntaxKind.OpenParen or SyntaxKind.OpenBracket or SyntaxKind.OpenBrace or SyntaxKind.QuestionBracket)
            {
                depth++;
            }
            else if (kind is SyntaxKind.CloseParen or SyntaxKind.CloseBracket or SyntaxKind.CloseBrace)
            {
                depth--;
            }

            Skip();
        }

        return false;
    }

    /// <summary>Skips the rest of a statement: up to a new line, ';' or '}' outside any group.</summary>
    private void SkipToEndOfStatement()
    {
        int depth = 0;
        bool first = true;
        while (Kind != SyntaxKind.EndOfFile)
        {
            if (depth == 0 && !first && (Current.HasNewlineBefore || Kind == SyntaxKind.Semicolon))
            {
                return;
            }

            if (depth == 0 && Kind == SyntaxKind.CloseBrace)
            {
                return;
            }

            if (Kind is SyntaxKind.OpenParen or SyntaxKind.OpenBracket or SyntaxKind.OpenBrace or SyntaxKind.QuestionBracket
                or SyntaxKind.InterpolationOpen)
            {
                depth++;
            }
            else if (Kind is SyntaxKind.CloseParen or SyntaxKind.CloseBracket or SyntaxKind.CloseBrace or SyntaxKind.InterpolationClose)
            {
                depth = Math.Max(0, depth - 1);
            }

            Skip();
            first = false;
        }
    }

    /// <summary>After an item: it ends at a line end, ';', '}' or the end of the file.</summary>
    private void EndOfItem(List<SyntaxElement> items)
    {
        if (Kind == SyntaxKind.Semicolon)
        {
            items.Add(Take());
            return;
        }

        if (Current.HasNewlineBefore || Kind is SyntaxKind.CloseBrace or SyntaxKind.EndOfFile)
        {
            return;
        }

        Error(Codes.ExpectedEndOfStatement, Current.Span, SyntaxFacts.Describe(Kind));
        SkipToEndOfStatement();
        if (Kind == SyntaxKind.Semicolon)
        {
            items.Add(Take());
        }
    }

    /// <summary>Runs <paramref name="parse"/> with line ends ignored or not, and outside any condition.</summary>
    private T Group<T>(bool ignoreNewlines, Func<T> parse)
    {
        bool newlines = _ignoreNewlines;
        bool condition = _inCondition;
        _ignoreNewlines = ignoreNewlines;
        _inCondition = false;
        try
        {
            return parse();
        }
        finally
        {
            _ignoreNewlines = newlines;
            _inCondition = condition;
        }
    }

    /// <summary>Runs <paramref name="parse"/> in a condition, where '{' starts the body and not a literal.</summary>
    private T Condition<T>(Func<T> parse)
    {
        bool condition = _inCondition;
        _inCondition = true;
        try
        {
            return parse();
        }
        finally
        {
            _inCondition = condition;
        }
    }
}
