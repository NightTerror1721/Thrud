using System.Globalization;
using System.Text;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Syntax;

/// <summary>
/// Turns a source text into tokens, in one pass. Spaces, line ends and comments become the leading trivia of
/// the next token. Interpolated strings are split into their parts, so the parser sees the expressions inside
/// them as ordinary tokens.
/// </summary>
internal sealed class Lexer
{
    private readonly SourceText _source;
    private readonly string _text;
    private readonly DiagnosticBag _diagnostics;
    private readonly TokenList _tokens = new();
    private readonly Stack<Mode> _modes = new();
    private readonly StringBuilder _value = new();

    // One string per distinct name of the file, so that identifiers share it.
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _nameLookup;
    private int _pos;

    private Lexer(SourceText source, DiagnosticBag diagnostics)
    {
        _source = source;
        _text = source.Text;
        _diagnostics = diagnostics;
        _nameLookup = _names.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    private string Intern(ReadOnlySpan<char> name)
    {
        if (!_nameLookup.TryGetValue(name, out string? interned))
        {
            interned = name.ToString();
            _names.Add(interned, interned);
        }

        return interned;
    }

    public static TokenList Lex(SourceText source, DiagnosticBag diagnostics)
    {
        var lexer = new Lexer(source, diagnostics);
        lexer.Run();
        return lexer._tokens;
    }

    /// <summary>An interpolated string, or a hole inside one, still being read.</summary>
    private sealed class Mode
    {
        public bool IsHole;
        public bool IsRaw;
        public int Depth;
        public int Start;

        /// <summary>For a raw string: the indentation removed from each line, and where the closing quotes start.</summary>
        public string Indent = "";
        public int CloseLineStart = -1;
    }

    private char Current => _pos < _text.Length ? _text[_pos] : '\0';

    private char Peek(int offset) => _pos + offset < _text.Length ? _text[_pos + offset] : '\0';

    private void Run()
    {
        while (true)
        {
            if (_modes.Count > 0 && !_modes.Peek().IsHole)
            {
                LexStringPart();
                continue;
            }

            int fullStart = _pos;
            TokenFlags flags = LexTrivia();
            int start = _pos;
            if (_pos >= _text.Length)
            {
                foreach (Mode mode in _modes)
                {
                    if (mode.IsHole)
                    {
                        Error(Codes.UnterminatedInterpolation, mode.Start, 1);
                    }
                }

                _modes.Clear();
                Add(SyntaxKind.EndOfFile, fullStart, start, flags);
                return;
            }

            LexToken(fullStart, start, flags);
        }
    }

    private SyntaxToken Add(SyntaxKind kind, int fullStart, int start, TokenFlags flags)
    {
        var token = new SyntaxToken(_source, kind, fullStart, start, _pos, flags);
        _tokens.Add(token);
        return token;
    }

    private void Error(DiagnosticDescriptor descriptor, int start, int length, params object[] arguments) =>
        _diagnostics.Add(descriptor, _source, new TextSpan(start, length), arguments);

    // Trivia.

    private TokenFlags LexTrivia()
    {
        TokenFlags flags = TokenFlags.None;
        if (_pos == 0 && Current == '\uFEFF')
        {
            _pos++;
        }

        while (_pos < _text.Length)
        {
            char c = _text[_pos];
            switch (c)
            {
                case ' ' or '\t' or '\f' or '\v':
                    _pos++;
                    break;
                case '\r' or '\n':
                    _pos++;
                    flags |= TokenFlags.NewlineBefore;
                    break;
                case '/' when Peek(1) == '/':
                    if (Peek(2) == '/' && Peek(3) != '/')
                    {
                        flags |= TokenFlags.DocComment;
                    }

                    while (_pos < _text.Length && _text[_pos] is not ('\r' or '\n'))
                    {
                        _pos++;
                    }

                    break;
                case '/' when Peek(1) == '*':
                    if (SkipBlockComment())
                    {
                        flags |= TokenFlags.NewlineBefore;
                    }

                    break;
                default:
                    return flags;
            }
        }

        return flags;
    }

    /// <summary>Skips a nested block comment. Returns whether it holds a line end.</summary>
    private bool SkipBlockComment()
    {
        int start = _pos;
        int depth = 0;
        bool newline = false;
        while (_pos < _text.Length)
        {
            if (Current == '/' && Peek(1) == '*')
            {
                depth++;
                _pos += 2;
            }
            else if (Current == '*' && Peek(1) == '/')
            {
                depth--;
                _pos += 2;
                if (depth == 0)
                {
                    return newline;
                }
            }
            else
            {
                newline |= Current is '\r' or '\n';
                _pos++;
            }
        }

        Error(Codes.UnterminatedComment, start, 2);
        return newline;
    }

    // Tokens.

    private void LexToken(int fullStart, int start, TokenFlags flags)
    {
        char c = Current;
        Mode? hole = _modes.Count > 0 ? _modes.Peek() : null;
        if (hole != null)
        {
            if (c == '}' && hole.Depth == 0)
            {
                _pos++;
                Add(SyntaxKind.InterpolationClose, fullStart, start, flags);
                _modes.Pop();
                return;
            }

            if (c == ':' && hole.Depth == 0)
            {
                LexFormat(fullStart, start, flags);
                return;
            }

            if (c is '(' or '[' or '{')
            {
                hole.Depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                hole.Depth--;
            }
        }

        if (char.IsAsciiDigit(c))
        {
            LexNumber(fullStart, start, flags);
            return;
        }

        switch (c)
        {
            case '"':
                LexString(fullStart, start, flags, isBytes: false);
                return;
            case '\'':
                LexCharacter(fullStart, start, flags, isByte: false);
                return;
            case 'b' when Peek(1) == '"':
                _pos++;
                LexString(fullStart, start, flags, isBytes: true);
                return;
            case 'b' when Peek(1) == '\'':
                _pos++;
                LexCharacter(fullStart, start, flags, isByte: true);
                return;
            case '$' when Peek(1) == '"':
                LexInterpolatedStart(fullStart, start, flags);
                return;
            case '`':
                LexEscapedName(fullStart, start, flags);
                return;
        }

        if (IsIdentifierStart(c) || char.IsHighSurrogate(c))
        {
            if (TryLexIdentifier(fullStart, start, flags))
            {
                return;
            }
        }

        SyntaxKind kind = LexPunctuation();
        if (kind == SyntaxKind.BadToken)
        {
            int length = char.IsHighSurrogate(c) && char.IsLowSurrogate(Peek(1)) ? 2 : 1;
            _pos += length;
            Error(Codes.InvalidCharacter, start, length, _text.Substring(start, length));
        }

        Add(kind, fullStart, start, flags);
    }

    private SyntaxKind LexPunctuation()
    {
        char c = Current;
        char n = Peek(1);
        char n2 = Peek(2);
        (SyntaxKind kind, int length) = c switch
        {
            '(' => (SyntaxKind.OpenParen, 1),
            ')' => (SyntaxKind.CloseParen, 1),
            '[' => (SyntaxKind.OpenBracket, 1),
            ']' => (SyntaxKind.CloseBracket, 1),
            '{' => (SyntaxKind.OpenBrace, 1),
            '}' => (SyntaxKind.CloseBrace, 1),
            ',' => (SyntaxKind.Comma, 1),
            ';' => (SyntaxKind.Semicolon, 1),
            ':' => (SyntaxKind.Colon, 1),
            '~' => (SyntaxKind.Tilde, 1),
            '>' => (SyntaxKind.Greater, 1),
            '.' => n == '.' ? (n2 == '=' ? (SyntaxKind.DotDotEquals, 3) : (SyntaxKind.DotDot, 2)) : (SyntaxKind.Dot, 1),
            '?' => n switch
            {
                '.' => (SyntaxKind.QuestionDot, 2),
                '[' => (SyntaxKind.QuestionBracket, 2),
                '?' => n2 == '=' ? (SyntaxKind.QuestionQuestionEquals, 3) : (SyntaxKind.QuestionQuestion, 2),
                _ => (SyntaxKind.Question, 1),
            },
            '!' => n == '=' ? (n2 == '=' ? (SyntaxKind.BangEqualsEquals, 3) : (SyntaxKind.BangEquals, 2)) : (SyntaxKind.Bang, 1),
            '=' => n switch
            {
                '=' => n2 == '=' ? (SyntaxKind.EqualsEqualsEquals, 3) : (SyntaxKind.EqualsEquals, 2),
                '>' => (SyntaxKind.FatArrow, 2),
                _ => (SyntaxKind.Equals, 1),
            },
            '+' => n switch
            {
                '=' => (SyntaxKind.PlusEquals, 2),
                '+' => (SyntaxKind.PlusPlus, 2),
                _ => (SyntaxKind.Plus, 1),
            },
            '-' => n switch
            {
                '=' => (SyntaxKind.MinusEquals, 2),
                '-' => (SyntaxKind.MinusMinus, 2),
                '>' => (SyntaxKind.ThinArrow, 2),
                _ => (SyntaxKind.Minus, 1),
            },
            '*' => n == '=' ? (SyntaxKind.StarEquals, 2) : (SyntaxKind.Star, 1),
            '/' => n == '=' ? (SyntaxKind.SlashEquals, 2) : (SyntaxKind.Slash, 1),
            '%' => n == '=' ? (SyntaxKind.PercentEquals, 2) : (SyntaxKind.Percent, 1),
            '^' => n == '=' ? (SyntaxKind.CaretEquals, 2) : (SyntaxKind.Caret, 1),
            '&' => n switch
            {
                '&' => (SyntaxKind.AmpAmp, 2),
                '=' => (SyntaxKind.AmpEquals, 2),
                _ => (SyntaxKind.Amp, 1),
            },
            '|' => n switch
            {
                '|' => (SyntaxKind.BarBar, 2),
                '=' => (SyntaxKind.BarEquals, 2),
                _ => (SyntaxKind.Bar, 1),
            },
            '<' => n switch
            {
                '<' => n2 == '=' ? (SyntaxKind.LessLessEquals, 3) : (SyntaxKind.LessLess, 2),
                '=' => (SyntaxKind.LessEquals, 2),
                _ => (SyntaxKind.Less, 1),
            },
            _ => (SyntaxKind.BadToken, 0),
        };
        _pos += length;
        return kind;
    }

    // Names.

    private static bool IsIdentifierStart(char c) => c == '_' || char.IsLetter(c);

    private static bool IsIdentifierStart(Rune r) => r.Value == '_' || Rune.IsLetter(r);

    private static bool IsIdentifierPart(Rune r) =>
        r.Value == '_' || Rune.IsLetter(r) || Rune.GetUnicodeCategory(r) is UnicodeCategory.DecimalDigitNumber
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation;

    private bool TryReadRune(int position, out Rune rune, out int length)
    {
        if (Rune.DecodeFromUtf16(_text.AsSpan(position), out rune, out length) == System.Buffers.OperationStatus.Done)
        {
            return true;
        }

        length = 1;
        return false;
    }

    /// <summary>Whether a text is a name that can be written without backticks.</summary>
    internal static bool IsName(string text)
    {
        bool isFirst = true;
        foreach (Rune r in text.EnumerateRunes())
        {
            if (isFirst ? !IsIdentifierStart(r) : !IsIdentifierPart(r))
            {
                return false;
            }

            isFirst = false;
        }

        return !isFirst && text != "_" && SyntaxFacts.KeywordKind(text) == SyntaxKind.Identifier;
    }

    /// <summary>Reads the end of a name; returns its end.</summary>
    private int ScanIdentifier(int position)
    {
        while (position < _text.Length && TryReadRune(position, out Rune r, out int length) && IsIdentifierPart(r))
        {
            position += length;
        }

        return position;
    }

    private bool TryLexIdentifier(int fullStart, int start, TokenFlags flags)
    {
        if (!TryReadRune(_pos, out Rune first, out _) || !IsIdentifierStart(first))
        {
            return false;
        }

        _pos = ScanIdentifier(_pos);
        ReadOnlySpan<char> text = _text.AsSpan(start, _pos - start);
        SyntaxKind kind = text is "_" ? SyntaxKind.Underscore : SyntaxFacts.KeywordKind(text);
        SyntaxToken token = Add(kind, fullStart, start, flags);
        if (kind == SyntaxKind.Identifier)
        {
            token.Name = Intern(text);
        }

        return true;
    }

    private void LexEscapedName(int fullStart, int start, TokenFlags flags)
    {
        _pos++;
        int nameStart = _pos;
        while (_pos < _text.Length && _text[_pos] is not ('`' or '\r' or '\n'))
        {
            _pos++;
        }

        if (Current != '`' || _pos == nameStart)
        {
            Error(Codes.UnterminatedEscapedName, start, Math.Max(1, _pos - start));
        }
        else
        {
            int end = _pos;
            _pos++;
            bool valid = TryReadRune(nameStart, out Rune r, out _) && IsIdentifierStart(r)
                && ScanIdentifier(nameStart) == end && !(end - nameStart == 1 && _text[nameStart] == '_');
            if (!valid)
            {
                Error(Codes.InvalidEscapedName, start, _pos - start, _text[nameStart..end]);
            }
        }

        SyntaxToken escaped = Add(SyntaxKind.Identifier, fullStart, start, flags | TokenFlags.EscapedName);
        if (_pos - start >= 2 && _text[_pos - 1] == '`')
        {
            escaped.Name = Intern(_text.AsSpan(start + 1, _pos - start - 2));
        }
    }

    // Numbers.

    private void LexNumber(int fullStart, int start, TokenFlags flags)
    {
        // After '.' a number is a tuple index: t.0.1 is two members, not 0.1.
        bool tupleIndex = _tokens.Count > 0 && _tokens.Last.Kind is SyntaxKind.Dot or SyntaxKind.QuestionDot
            && _tokens.Last.End == start;
        int radix = 10;
        if (Current == '0' && Peek(1) is 'x' or 'b' or 'o' or 'X' or 'B' or 'O')
        {
            char p = Peek(1);
            if (char.IsAsciiLetterUpper(p))
            {
                Error(Codes.UppercasePrefix, start, 2, "0" + char.ToLowerInvariant(p));
            }

            radix = char.ToLowerInvariant(p) switch { 'x' => 16, 'b' => 2, _ => 8 };
            _pos += 2;
        }

        int digitsStart = _pos;
        ReadDigits(radix, out bool hasDigits);
        if (!hasDigits)
        {
            Error(Codes.MissingDigits, start, _pos - start);
        }

        bool isFloat = false;
        if (radix == 10 && !tupleIndex)
        {
            if (Current == '.' && char.IsAsciiDigit(Peek(1)))
            {
                isFloat = true;
                _pos++;
                ReadDigits(10, out _);
            }

            if (Current is 'e' or 'E' && (char.IsAsciiDigit(Peek(1)) || (Peek(1) is '+' or '-' && char.IsAsciiDigit(Peek(2)))
                || Peek(1) is '+' or '-' or '_' || !(char.IsAsciiLetterOrDigit(Peek(1)) || Peek(1) == '_')))
            {
                isFloat = true;
                _pos++;
                if (Current is '+' or '-')
                {
                    _pos++;
                }

                ReadDigits(10, out bool exponentDigits);
                if (!exponentDigits)
                {
                    Error(Codes.MissingExponent, start, _pos - start);
                }
            }
        }

        int digitsEnd = _pos;
        if (radix == 10 && digitsEnd - digitsStart > 1 && _text[digitsStart] == '0' && char.IsAsciiDigit(_text[digitsStart + 1]) && !isFloat)
        {
            string digits = _text[digitsStart..digitsEnd].Replace("_", "", StringComparison.Ordinal);
            string trimmed = digits.TrimStart('0');
            Error(Codes.LeadingZero, start, digitsEnd - start, trimmed.Length == 0 ? "0" : trimmed, "0o" + trimmed);
        }

        NumberSuffix suffix = NumberSuffix.None;
        if (!tupleIndex)
        {
            suffix = ReadSuffix(start, isFloat);
        }

        bool floatSuffix = suffix is NumberSuffix.F32 or NumberSuffix.F64;
        if (isFloat && suffix != NumberSuffix.None && !floatSuffix)
        {
            Error(Codes.IntegerSuffixOnFloat, start, _pos - start, suffix.ToString().ToLowerInvariant());
        }

        string clean = _text[digitsStart..digitsEnd].Replace("_", "", StringComparison.Ordinal);
        SyntaxToken token;
        if (isFloat || floatSuffix)
        {
            token = Add(SyntaxKind.FloatLiteral, fullStart, start, flags);
            if (radix != 10)
            {
                // A hexadecimal number with a floating-point suffix: convert its integer value.
                token.FloatValue = ParseInteger(clean, radix, out _);
            }
            else
            {
                // Malformed digits were already reported: the value is then 0.
                _ = double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out double value);
                bool tooLarge = suffix == NumberSuffix.F64 ? double.IsInfinity(value) : float.IsInfinity((float)value);
                if (tooLarge)
                {
                    Error(Codes.FloatTooLarge, start, _pos - start, suffix == NumberSuffix.F64 ? "f64" : "float");
                }

                token.FloatValue = value;
            }
        }
        else
        {
            token = Add(SyntaxKind.IntegerLiteral, fullStart, start, flags);
            bool overflow = false;
            token.IntegerValue = clean.Length == 0 ? 0 : ParseInteger(clean, radix, out overflow);
            if (overflow)
            {
                Error(Codes.NumberTooLarge, start, _pos - start, "u64");
            }
        }

        token.Suffix = suffix;
        token.IsPrefixedNumber = radix != 10;
    }

    private static ulong ParseInteger(string digits, int radix, out bool overflow)
    {
        overflow = false;
        ulong value = 0;
        foreach (char c in digits)
        {
            uint digit = (uint)HexValue(c);
            if (value > (ulong.MaxValue - digit) / (ulong)radix)
            {
                overflow = true;
                return 0;
            }

            value = (value * (ulong)radix) + digit;
        }

        return value;
    }

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => 99,
    };

    /// <summary>Reads digits and '_' separators, checking that each '_' is between two digits.</summary>
    private void ReadDigits(int radix, out bool hasDigits)
    {
        hasDigits = false;
        bool lastWasDigit = false;
        while (true)
        {
            char c = Current;
            if (c == '_')
            {
                char next = Peek(1);
                if (lastWasDigit && IsDigit(next, radix))
                {
                    _pos++;
                    lastWasDigit = false;
                    continue;
                }

                // One '_' may go before a suffix, 255_u8: the suffix reads it.
                if (lastWasDigit && next is 'i' or 'u' or 'f')
                {
                    return;
                }

                Error(Codes.MisplacedSeparator, _pos, 1);
                _pos++;
                lastWasDigit = false;
                continue;
            }

            if (IsDigit(c, radix))
            {
                hasDigits = true;
                lastWasDigit = true;
                _pos++;
                continue;
            }

            // A decimal digit in a binary or octal number is a mistake in the number, not the start of a suffix.
            if (radix < 10 && char.IsAsciiDigit(c))
            {
                Error(Codes.InvalidDigit, _pos, 1, c.ToString(), radix == 2 ? "binary" : "octal");
                _pos++;
                continue;
            }

            return;
        }
    }

    private static bool IsDigit(char c, int radix) => radix switch
    {
        16 => char.IsAsciiHexDigit(c),
        _ => c >= '0' && c < '0' + radix,
    };

    private NumberSuffix ReadSuffix(int start, bool isFloat)
    {
        if (Current == '_' && Peek(1) is 'i' or 'u' or 'f')
        {
            _pos++;
        }

        if (!TryReadRune(_pos, out Rune r, out _) || !IsIdentifierPart(r))
        {
            return NumberSuffix.None;
        }

        int suffixStart = _pos;
        _pos = ScanIdentifier(_pos);
        string text = _text[suffixStart.._pos];
        NumberSuffix suffix = text switch
        {
            "i8" => NumberSuffix.I8,
            "i16" => NumberSuffix.I16,
            "i32" => NumberSuffix.I32,
            "i64" => NumberSuffix.I64,
            "u8" => NumberSuffix.U8,
            "u16" => NumberSuffix.U16,
            "u32" => NumberSuffix.U32,
            "u64" => NumberSuffix.U64,
            "f32" => NumberSuffix.F32,
            "f64" => NumberSuffix.F64,
            _ => NumberSuffix.None,
        };
        if (suffix != NumberSuffix.None)
        {
            return suffix;
        }

        string? hint = text.ToLowerInvariant() switch
        {
            "f" => isFloat ? $"'{_text[start..suffixStart]}' is already a float." : "Write f32, or a number with a point.",
            "d" => "Write f64.",
            "u" => "Write u32, or another unsigned suffix.",
            "l" => "Write i64.",
            "ul" or "lu" => "Write u64.",
            "m" => "Thrud has no decimal type.",
            _ => null,
        };
        if (hint != null)
        {
            Error(Codes.CStyleSuffix, suffixStart, _pos - suffixStart, text, hint);
        }
        else
        {
            Error(Codes.UnknownSuffix, suffixStart, _pos - suffixStart, text);
        }

        return NumberSuffix.None;
    }

    // Characters.

    private void LexCharacter(int fullStart, int start, TokenFlags flags, bool isByte)
    {
        _pos++;
        int count = 0;
        ulong value = 0;
        while (_pos < _text.Length && Current is not ('\'' or '\r' or '\n'))
        {
            int before = _pos;
            int scalar = Current == '\\' ? ReadEscape(isByte) : ReadRuneValue();
            if (isByte && _text[before] != '\\' && scalar > 0x7F)
            {
                Error(Codes.NonAsciiInByteLiteral, before, _pos - before);
            }

            if (scalar >= 0)
            {
                value = (ulong)scalar;
            }

            count++;
        }

        if (Current == '\'')
        {
            _pos++;
            if (count != 1)
            {
                Error(Codes.CharacterLiteralLength, start, _pos - start);
            }
        }
        else
        {
            Error(Codes.UnterminatedCharacter, start, _pos - start);
        }

        SyntaxToken token = Add(isByte ? SyntaxKind.ByteLiteral : SyntaxKind.CharLiteral, fullStart, start, flags);
        token.IntegerValue = value;
    }

    private int ReadRuneValue()
    {
        if (TryReadRune(_pos, out Rune r, out int length))
        {
            _pos += length;
            return r.Value;
        }

        _pos += length;
        return 0xFFFD;
    }

    /// <summary>Reads an escape after '\'. Returns the scalar value, or -1 if it is not valid.</summary>
    private int ReadEscape(bool isBytes)
    {
        int start = _pos;
        _pos++;
        char c = Current;
        if (_pos >= _text.Length)
        {
            Error(Codes.InvalidEscape, start, 1, "");
            return -1;
        }

        _pos++;
        switch (c)
        {
            case 'n': return '\n';
            case 'r': return '\r';
            case 't': return '\t';
            case '0': return 0;
            case '\\': return '\\';
            case '"': return '"';
            case '\'': return '\'';
            case 'x':
            {
                if (!char.IsAsciiHexDigit(Current) || !char.IsAsciiHexDigit(Peek(1)))
                {
                    Error(Codes.InvalidEscape, start, _pos - start, "x");
                    return -1;
                }

                int value = (HexValue(Current) * 16) + HexValue(Peek(1));
                _pos += 2;
                if (!isBytes && value > 0x7F)
                {
                    Error(Codes.HexEscapeTooLarge, start, _pos - start, value.ToString("X", CultureInfo.InvariantCulture));
                }

                return value;
            }

            case 'u' when !isBytes:
            {
                if (Current != '{')
                {
                    Error(Codes.InvalidUnicodeEscape, start, _pos - start);
                    return -1;
                }

                _pos++;
                int digits = 0;
                int value = 0;
                while (char.IsAsciiHexDigit(Current))
                {
                    if (digits < 7)
                    {
                        value = (value * 16) + HexValue(Current);
                    }

                    digits++;
                    _pos++;
                }

                bool closed = Current == '}';
                if (closed)
                {
                    _pos++;
                }

                if (!closed || digits is 0 or > 6 || !Rune.IsValid(value))
                {
                    Error(Codes.InvalidUnicodeEscape, start, _pos - start);
                    return -1;
                }

                return value;
            }

            default:
                Error(Codes.InvalidEscape, start, _pos - start, c.ToString());
                return -1;
        }
    }

    // Strings.

    private void AppendScalar(int scalar)
    {
        if (scalar >= 0)
        {
            _value.Append(new Rune(scalar).ToString());
        }
    }

    private void LexString(int fullStart, int start, TokenFlags flags, bool isBytes)
    {
        if (!isBytes && Current == '"' && Peek(1) == '"' && Peek(2) == '"')
        {
            LexRawString(fullStart, start, flags);
            return;
        }

        _pos++;
        _value.Clear();
        while (true)
        {
            if (_pos >= _text.Length || Current is '\r' or '\n')
            {
                Error(Codes.UnterminatedString, start, _pos - start);
                break;
            }

            char c = Current;
            if (c == '"')
            {
                _pos++;
                break;
            }

            if (c == '\\')
            {
                AppendScalar(ReadEscape(isBytes));
                continue;
            }

            int before = _pos;
            int scalar = ReadRuneValue();
            if (isBytes && scalar > 0x7F)
            {
                Error(Codes.NonAsciiInByteLiteral, before, _pos - before);
            }

            AppendScalar(scalar);
        }

        SyntaxToken token = Add(isBytes ? SyntaxKind.ByteStringLiteral : SyntaxKind.StringLiteral, fullStart, start, flags);
        token.StringValue = _value.ToString();
    }

    /// <summary>
    /// Finds the closing quotes of a raw string that opens at <paramref name="openEnd"/>: the first line made only
    /// of spaces and """. Returns the start of that line, and the indentation before the quotes.
    /// </summary>
    private bool FindRawClose(int openEnd, out int closeLineStart, out string indent)
    {
        int line = openEnd;
        while (line < _text.Length)
        {
            int i = line;
            while (i < _text.Length && _text[i] is ' ' or '\t')
            {
                i++;
            }

            if (string.CompareOrdinal(_text, i, "\"\"\"", 0, 3) == 0)
            {
                closeLineStart = line;
                indent = _text[line..i];
                return true;
            }

            while (i < _text.Length && _text[i] is not ('\r' or '\n'))
            {
                i++;
            }

            if (i < _text.Length && _text[i] == '\r' && i + 1 < _text.Length && _text[i + 1] == '\n')
            {
                i++;
            }

            line = i + 1;
        }

        closeLineStart = -1;
        indent = "";
        return false;
    }

    /// <summary>Checks the rest of the opening line of a raw string and moves to the next line.</summary>
    private bool StartRawContent(int start)
    {
        while (Current is ' ' or '\t')
        {
            _pos++;
        }

        if (Current is '\r' or '\n')
        {
            _pos += Current == '\r' && Peek(1) == '\n' ? 2 : 1;
            return true;
        }

        Error(Codes.RawStringStart, start, _pos - start);
        return false;
    }

    private void LexRawString(int fullStart, int start, TokenFlags flags)
    {
        _pos += 3;
        _value.Clear();
        if (!FindRawClose(_pos, out int closeLine, out string indent))
        {
            Error(Codes.UnterminatedRawString, start, 3);
            _pos = _text.Length;
            Add(SyntaxKind.StringLiteral, fullStart, start, flags).StringValue = "";
            return;
        }

        StartRawContent(start);
        if (_pos < closeLine)
        {
            AppendRawText(_pos, closeLine, indent, atLineStart: true);
        }

        _pos = closeLine + indent.Length + 3;
        SyntaxToken token = Add(SyntaxKind.StringLiteral, fullStart, start, flags);
        token.StringValue = TrimFinalNewline(_value.ToString());
    }

    private static string TrimFinalNewline(string value) =>
        value.EndsWith("\r\n", StringComparison.Ordinal) ? value[..^2]
        : value.EndsWith('\n') || value.EndsWith('\r') ? value[..^1] : value;

    /// <summary>Appends text of a raw string, removing the indentation at the start of each line.</summary>
    private void AppendRawText(int from, int to, string indent, bool atLineStart)
    {
        int i = from;
        while (i < to)
        {
            if (atLineStart)
            {
                int lineEnd = i;
                while (lineEnd < to && _text[lineEnd] is not ('\r' or '\n'))
                {
                    lineEnd++;
                }

                bool blank = _text.AsSpan(i, lineEnd - i).Trim(" \t").IsEmpty;
                if (string.CompareOrdinal(_text, i, indent, 0, indent.Length) == 0 && i + indent.Length <= lineEnd)
                {
                    i += indent.Length;
                }
                else if (blank)
                {
                    i = lineEnd;
                }
                else
                {
                    Error(Codes.RawStringIndentation, i, Math.Max(1, lineEnd - i));
                }

                atLineStart = false;
                continue;
            }

            char c = _text[i];
            _value.Append(c);
            i++;
            if (c == '\n' || (c == '\r' && (i >= to || _text[i] != '\n')))
            {
                atLineStart = true;
            }
        }
    }

    // Interpolated strings.

    private void LexInterpolatedStart(int fullStart, int start, TokenFlags flags)
    {
        var mode = new Mode { Start = start };
        if (Peek(1) == '"' && Peek(2) == '"' && Peek(3) == '"')
        {
            _pos += 4;
            mode.IsRaw = true;
            if (!FindRawClose(_pos, out mode.CloseLineStart, out mode.Indent))
            {
                Error(Codes.UnterminatedRawString, start, 4);
                _pos = _text.Length;
                Add(SyntaxKind.InterpolatedStringStart, fullStart, start, flags);
                return;
            }

            Add(SyntaxKind.InterpolatedStringStart, fullStart, start, flags);
            StartRawContent(start);
        }
        else
        {
            _pos += 2;
            Add(SyntaxKind.InterpolatedStringStart, fullStart, start, flags);
        }

        _modes.Push(mode);
    }

    /// <summary>Reads text of an interpolated string up to a hole or its end.</summary>
    private void LexStringPart()
    {
        Mode mode = _modes.Peek();
        int start = _pos;
        _value.Clear();
        if (mode.IsRaw)
        {
            LexRawPart(mode, start);
            return;
        }

        while (true)
        {
            if (_pos >= _text.Length || Current is '\r' or '\n')
            {
                Error(Codes.UnterminatedString, mode.Start, _pos - mode.Start);
                EmitText(start);
                _modes.Pop();
                int at = _pos;
                _tokens.Add(new SyntaxToken(_source, SyntaxKind.InterpolatedStringEnd, PreviousEnd, at, at, TokenFlags.Missing));
                return;
            }

            char c = Current;
            if (c == '"')
            {
                EmitText(start);
                int quote = _pos;
                _pos++;
                Add(SyntaxKind.InterpolatedStringEnd, PreviousEnd, quote, TokenFlags.None);
                _modes.Pop();
                return;
            }

            if (c == '{' && Peek(1) == '{')
            {
                _value.Append('{');
                _pos += 2;
                continue;
            }

            if (c == '}' && Peek(1) == '}')
            {
                _value.Append('}');
                _pos += 2;
                continue;
            }

            if (c == '{')
            {
                OpenHole(start);
                return;
            }

            if (c == '}')
            {
                Error(Codes.LoneClosingBrace, _pos, 1);
                _pos++;
                continue;
            }

            if (c == '\\')
            {
                AppendScalar(ReadEscape(isBytes: false));
                continue;
            }

            AppendScalar(ReadRuneValue());
        }
    }

    private void LexRawPart(Mode mode, int start)
    {
        int end = mode.CloseLineStart;
        bool atLineStart = start == 0 || _text[start - 1] is '\n' or '\r';
        int i = _pos;
        while (i < end)
        {
            char c = _text[i];
            if (c == '{' && i + 1 < end && _text[i + 1] == '{')
            {
                i += 2;
                continue;
            }

            if (c == '}' && i + 1 < end && _text[i + 1] == '}')
            {
                i += 2;
                continue;
            }

            if (c is '{' or '}')
            {
                break;
            }

            i++;
        }

        AppendRawText(_pos, i, mode.Indent, atLineStart);
        _value.Replace("{{", "{").Replace("}}", "}");
        _pos = i;
        if (i < end && _text[i] == '{')
        {
            OpenHole(start);
            return;
        }

        if (i < end && _text[i] == '}')
        {
            Error(Codes.LoneClosingBrace, i, 1);
            _pos++;
            return;
        }

        string value = TrimFinalNewline(_value.ToString());
        _value.Clear().Append(value);
        _pos = end;
        EmitText(start);
        int quotes = end + mode.Indent.Length;
        _pos = quotes + 3;
        Add(SyntaxKind.InterpolatedStringEnd, PreviousEnd, quotes, TokenFlags.None);
        _modes.Pop();
    }

    private int PreviousEnd => _tokens.Count > 0 ? _tokens.Last.End : 0;

    /// <summary>Adds the text part read since <paramref name="start"/>. Its token also covers what lies between
    /// the previous token and it, such as the rest of the opening line of a raw string.</summary>
    private void EmitText(int start)
    {
        if (_pos > start || _value.Length > 0)
        {
            int from = PreviousEnd;
            SyntaxToken token = Add(SyntaxKind.InterpolatedStringText, from, from, TokenFlags.None);
            token.StringValue = _value.ToString();
        }
    }

    private void OpenHole(int textStart)
    {
        EmitText(textStart);
        int brace = _pos;
        _pos++;
        Add(SyntaxKind.InterpolationOpen, PreviousEnd, brace, TokenFlags.None);
        _modes.Push(new Mode { IsHole = true, Start = brace });
    }

    private void LexFormat(int fullStart, int start, TokenFlags flags)
    {
        _pos++;
        while (_pos < _text.Length && Current is not ('}' or '"' or '\r' or '\n'))
        {
            _pos++;
        }

        SyntaxToken token = Add(SyntaxKind.InterpolationFormat, fullStart, start, flags);
        token.StringValue = _text[(start + 1).._pos];
    }
}
