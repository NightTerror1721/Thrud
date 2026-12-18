using System.Collections.Frozen;

namespace Thrud.Compiler.Syntax;

/// <summary>Facts about tokens: keywords, their text and the precedence of operators.</summary>
public static class SyntaxFacts
{
    private static readonly FrozenDictionary<string, SyntaxKind> Keywords = new Dictionary<string, SyntaxKind>
    {
        ["abstract"] = SyntaxKind.AbstractKeyword,
        ["alignof"] = SyntaxKind.AlignofKeyword,
        ["as"] = SyntaxKind.AsKeyword,
        ["break"] = SyntaxKind.BreakKeyword,
        ["case"] = SyntaxKind.CaseKeyword,
        ["catch"] = SyntaxKind.CatchKeyword,
        ["class"] = SyntaxKind.ClassKeyword,
        ["co"] = SyntaxKind.CoKeyword,
        ["const"] = SyntaxKind.ConstKeyword,
        ["continue"] = SyntaxKind.ContinueKeyword,
        ["defer"] = SyntaxKind.DeferKeyword,
        ["do"] = SyntaxKind.DoKeyword,
        ["else"] = SyntaxKind.ElseKeyword,
        ["enum"] = SyntaxKind.EnumKeyword,
        ["event"] = SyntaxKind.EventKeyword,
        ["extend"] = SyntaxKind.ExtendKeyword,
        ["false"] = SyntaxKind.FalseKeyword,
        ["finally"] = SyntaxKind.FinallyKeyword,
        ["fn"] = SyntaxKind.FnKeyword,
        ["for"] = SyntaxKind.ForKeyword,
        ["if"] = SyntaxKind.IfKeyword,
        ["import"] = SyntaxKind.ImportKeyword,
        ["in"] = SyntaxKind.InKeyword,
        ["interface"] = SyntaxKind.InterfaceKeyword,
        ["internal"] = SyntaxKind.InternalKeyword,
        ["is"] = SyntaxKind.IsKeyword,
        ["let"] = SyntaxKind.LetKeyword,
        ["match"] = SyntaxKind.MatchKeyword,
        ["nameof"] = SyntaxKind.NameofKeyword,
        ["null"] = SyntaxKind.NullKeyword,
        ["operator"] = SyntaxKind.OperatorKeyword,
        ["out"] = SyntaxKind.OutKeyword,
        ["override"] = SyntaxKind.OverrideKeyword,
        ["private"] = SyntaxKind.PrivateKeyword,
        ["prop"] = SyntaxKind.PropKeyword,
        ["protected"] = SyntaxKind.ProtectedKeyword,
        ["public"] = SyntaxKind.PublicKeyword,
        ["readonly"] = SyntaxKind.ReadonlyKeyword,
        ["ref"] = SyntaxKind.RefKeyword,
        ["return"] = SyntaxKind.ReturnKeyword,
        ["sealed"] = SyntaxKind.SealedKeyword,
        ["sizeof"] = SyntaxKind.SizeofKeyword,
        ["static"] = SyntaxKind.StaticKeyword,
        ["struct"] = SyntaxKind.StructKeyword,
        ["super"] = SyntaxKind.SuperKeyword,
        ["this"] = SyntaxKind.ThisKeyword,
        ["throw"] = SyntaxKind.ThrowKeyword,
        ["true"] = SyntaxKind.TrueKeyword,
        ["try"] = SyntaxKind.TryKeyword,
        ["typeof"] = SyntaxKind.TypeofKeyword,
        ["using"] = SyntaxKind.UsingKeyword,
        ["var"] = SyntaxKind.VarKeyword,
        ["virtual"] = SyntaxKind.VirtualKeyword,
        ["weak"] = SyntaxKind.WeakKeyword,
        ["while"] = SyntaxKind.WhileKeyword,
        ["yield"] = SyntaxKind.YieldKeyword,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, SyntaxKind>.AlternateLookup<ReadOnlySpan<char>> KeywordLookup =
        Keywords.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Words that are special only in some positions and can be used as names elsewhere.</summary>
    public static IReadOnlySet<string> ContextualKeywords { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "checked", "constonly", "constructor", "extern", "field", "get", "implicit", "module", "on", "params",
        "postfix", "prefix", "set", "stack", "start", "type", "value", "where", "with", "yields",
    }.ToFrozenSet(StringComparer.Ordinal);

    public static IEnumerable<string> ReservedKeywords => Keywords.Keys.Order(StringComparer.Ordinal);

    public static SyntaxKind KeywordKind(ReadOnlySpan<char> text) =>
        KeywordLookup.TryGetValue(text, out SyntaxKind kind) ? kind : SyntaxKind.Identifier;

    public static bool IsKeyword(SyntaxKind kind) => kind is >= SyntaxKind.AbstractKeyword and <= SyntaxKind.YieldKeyword;

    /// <summary>The fixed text of a token kind, or null for names, literals and the end of the file.</summary>
    public static string? Text(SyntaxKind kind) => kind switch
    {
        SyntaxKind.Underscore => "_",
        SyntaxKind.OpenParen => "(",
        SyntaxKind.CloseParen => ")",
        SyntaxKind.OpenBracket => "[",
        SyntaxKind.CloseBracket => "]",
        SyntaxKind.OpenBrace or SyntaxKind.InterpolationOpen => "{",
        SyntaxKind.CloseBrace or SyntaxKind.InterpolationClose => "}",
        SyntaxKind.Comma => ",",
        SyntaxKind.Semicolon => ";",
        SyntaxKind.Colon => ":",
        SyntaxKind.Dot => ".",
        SyntaxKind.DotDot => "..",
        SyntaxKind.DotDotEquals => "..=",
        SyntaxKind.QuestionDot => "?.",
        SyntaxKind.QuestionBracket => "?[",
        SyntaxKind.QuestionQuestion => "??",
        SyntaxKind.QuestionQuestionEquals => "??=",
        SyntaxKind.Question => "?",
        SyntaxKind.Bang => "!",
        SyntaxKind.BangEquals => "!=",
        SyntaxKind.BangEqualsEquals => "!==",
        SyntaxKind.Equals => "=",
        SyntaxKind.EqualsEquals => "==",
        SyntaxKind.EqualsEqualsEquals => "===",
        SyntaxKind.FatArrow => "=>",
        SyntaxKind.ThinArrow => "->",
        SyntaxKind.Plus => "+",
        SyntaxKind.PlusEquals => "+=",
        SyntaxKind.PlusPlus => "++",
        SyntaxKind.Minus => "-",
        SyntaxKind.MinusEquals => "-=",
        SyntaxKind.MinusMinus => "--",
        SyntaxKind.Star => "*",
        SyntaxKind.StarEquals => "*=",
        SyntaxKind.Slash => "/",
        SyntaxKind.SlashEquals => "/=",
        SyntaxKind.Percent => "%",
        SyntaxKind.PercentEquals => "%=",
        SyntaxKind.Amp => "&",
        SyntaxKind.AmpEquals => "&=",
        SyntaxKind.AmpAmp => "&&",
        SyntaxKind.Bar => "|",
        SyntaxKind.BarEquals => "|=",
        SyntaxKind.BarBar => "||",
        SyntaxKind.Caret => "^",
        SyntaxKind.CaretEquals => "^=",
        SyntaxKind.Tilde => "~",
        SyntaxKind.Less => "<",
        SyntaxKind.LessEquals => "<=",
        SyntaxKind.LessLess => "<<",
        SyntaxKind.LessLessEquals => "<<=",
        SyntaxKind.Greater => ">",
        SyntaxKind.GreaterEquals => ">=",
        SyntaxKind.GreaterGreater => ">>",
        SyntaxKind.GreaterGreaterEquals => ">>=",
        SyntaxKind.AsBang => "as!",
        SyntaxKind.TryQuestion => "try?",
        _ when IsKeyword(kind) => KeywordText(kind),
        _ => null,
    };

    private static string KeywordText(SyntaxKind kind)
    {
        foreach (KeyValuePair<string, SyntaxKind> pair in Keywords)
        {
            if (pair.Value == kind)
            {
                return pair.Key;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(kind));
    }

    /// <summary>How a token is named in a diagnostic.</summary>
    public static string Describe(SyntaxKind kind) => kind switch
    {
        SyntaxKind.EndOfFile => "the end of the file",
        SyntaxKind.Identifier => "a name",
        SyntaxKind.IntegerLiteral or SyntaxKind.FloatLiteral => "a number",
        SyntaxKind.StringLiteral or SyntaxKind.ByteStringLiteral or SyntaxKind.InterpolatedStringStart => "a string",
        SyntaxKind.CharLiteral or SyntaxKind.ByteLiteral => "a character",
        SyntaxKind.BadToken => "an invalid character",
        _ => Text(kind) is { } text ? $"'{text}'" : kind.ToString(),
    };

    /// <summary>Binding power of binary operators, from the table in language.md: higher binds tighter.</summary>
    public static int BinaryPrecedence(SyntaxKind kind) => kind switch
    {
        SyntaxKind.Star or SyntaxKind.Slash or SyntaxKind.Percent => 13,
        SyntaxKind.Plus or SyntaxKind.Minus => 12,
        SyntaxKind.LessLess or SyntaxKind.GreaterGreater => 11,
        SyntaxKind.Amp => 10,
        SyntaxKind.Caret => 9,
        SyntaxKind.Bar => 8,
        SyntaxKind.QuestionQuestion => 7,
        SyntaxKind.DotDot or SyntaxKind.DotDotEquals => 6,
        SyntaxKind.Less or SyntaxKind.LessEquals or SyntaxKind.Greater or SyntaxKind.GreaterEquals
            or SyntaxKind.EqualsEquals or SyntaxKind.BangEquals or SyntaxKind.EqualsEqualsEquals
            or SyntaxKind.BangEqualsEquals or SyntaxKind.IsKeyword => 5,
        SyntaxKind.AmpAmp => 4,
        SyntaxKind.BarBar => 3,
        _ => 0,
    };

    public const int ComparisonPrecedence = 5;
    public const int RangePrecedence = 6;
    public const int AndPrecedence = 4;

    public static bool IsAssignmentOperator(SyntaxKind kind) => kind is SyntaxKind.Equals or SyntaxKind.PlusEquals
        or SyntaxKind.MinusEquals or SyntaxKind.StarEquals or SyntaxKind.SlashEquals or SyntaxKind.PercentEquals
        or SyntaxKind.AmpEquals or SyntaxKind.BarEquals or SyntaxKind.CaretEquals or SyntaxKind.LessLessEquals
        or SyntaxKind.GreaterGreaterEquals or SyntaxKind.QuestionQuestionEquals;
}
