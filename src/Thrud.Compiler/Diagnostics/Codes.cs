namespace Thrud.Compiler.Diagnostics;

/// <summary>
/// Every diagnostic the compiler can give. Codes are grouped by phase: 0xxx lexer, 1xxx parser, 2xxx names and
/// types, 3xxx flow, 4xxx constants, 5xxx host interoperability, 9xxx warnings. docs/diagnostics.md is generated
/// from this list, and a test checks that it is up to date. A code is never reused for another meaning.
/// </summary>
public static class Codes
{
    private static DiagnosticDescriptor E(int number, string message) => new(number, DiagnosticSeverity.Error, message);

    private static DiagnosticDescriptor W(int number, string message) => new(number, DiagnosticSeverity.Warning, message);

    // Lexer.
    public static readonly DiagnosticDescriptor InvalidCharacter = E(1, "The character '{0}' cannot appear here.");
    public static readonly DiagnosticDescriptor UnterminatedComment = E(2, "This block comment is never closed with */.");
    public static readonly DiagnosticDescriptor UnterminatedString = E(3, "This string is never closed: it needs a \" before the end of the line.");
    public static readonly DiagnosticDescriptor UnterminatedCharacter = E(4, "This character literal is never closed with '.");
    public static readonly DiagnosticDescriptor InvalidEscape = E(5, "'\\{0}' is not an escape. The escapes are \\n \\r \\t \\0 \\\\ \\\" \\', \\x with two hexadecimal digits and \\u{{…}}.");
    public static readonly DiagnosticDescriptor HexEscapeTooLarge = E(6, "\\x only reaches \\x7F here, so that it is always a whole character. Use \\u{{{0}}} for this character.");
    public static readonly DiagnosticDescriptor InvalidUnicodeEscape = E(7, "\\u{{…}} needs 1 to 6 hexadecimal digits that name a Unicode scalar value.");
    public static readonly DiagnosticDescriptor CharacterLiteralLength = E(8, "A character literal holds exactly one character.");
    public static readonly DiagnosticDescriptor NonAsciiInByteLiteral = E(9, "Byte literals only accept ASCII characters and escapes.");
    public static readonly DiagnosticDescriptor LeadingZero = E(10, "A number cannot start with 0 followed by a digit. Write {0}, or {1} for octal.");
    public static readonly DiagnosticDescriptor MisplacedSeparator = E(11, "'_' separates digits: it goes only between two digits, or once before a suffix.");
    public static readonly DiagnosticDescriptor InvalidDigit = E(12, "'{0}' is not a digit of a {1} number.");
    public static readonly DiagnosticDescriptor MissingDigits = E(13, "This number has no digits after its prefix.");
    public static readonly DiagnosticDescriptor UnknownSuffix = E(14, "'{0}' is not a suffix of a number. The suffixes are i8, i16, i32, i64, u8, u16, u32, u64, f32 and f64.");
    public static readonly DiagnosticDescriptor CStyleSuffix = E(15, "'{0}' is not a suffix in Thrud. {1}");
    public static readonly DiagnosticDescriptor IntegerSuffixOnFloat = E(16, "A number with a point or an exponent cannot have the integer suffix '{0}'.");
    public static readonly DiagnosticDescriptor NumberTooLarge = E(17, "This number does not fit in {0}.");
    public static readonly DiagnosticDescriptor UppercasePrefix = E(18, "Number prefixes are lowercase: write '{0}'.");
    public static readonly DiagnosticDescriptor MissingExponent = E(19, "The exponent of this number has no digits.");
    public static readonly DiagnosticDescriptor UnterminatedRawString = E(20, "This text is never closed with \"\"\".");
    public static readonly DiagnosticDescriptor RawStringStart = E(21, "The text of a \"\"\" literal starts on the line after the opening quotes.");
    public static readonly DiagnosticDescriptor RawStringIndentation = E(22, "This line has less indentation than the closing \"\"\".");
    public static readonly DiagnosticDescriptor UnterminatedEscapedName = E(23, "A name between backticks needs a closing ` on the same line, and at least one character.");
    public static readonly DiagnosticDescriptor UnterminatedInterpolation = E(24, "This {{ of an interpolated string is never closed with }}.");
    public static readonly DiagnosticDescriptor LoneClosingBrace = E(25, "A }} in an interpolated string is written }}}}.");
    public static readonly DiagnosticDescriptor FloatTooLarge = E(26, "This number is too large for {0}.");
    public static readonly DiagnosticDescriptor InvalidEscapedName = E(27, "'{0}' cannot be a name, even between backticks.");

    // Parser.
    public static readonly DiagnosticDescriptor ExpectedFound = E(1001, "Expected {0}, found {1}.");
    public static readonly DiagnosticDescriptor ExpectedEndOfStatement = E(1002, "Expected the end of the statement: a new line or ';' before {0}.");
    public static readonly DiagnosticDescriptor ExpectedExpression = E(1003, "Expected an expression, found {0}.");
    public static readonly DiagnosticDescriptor ExpectedType = E(1004, "Expected a type, found {0}.");
    public static readonly DiagnosticDescriptor ExpectedDeclaration = E(1005, "Expected a declaration, found {0}.");
    public static readonly DiagnosticDescriptor ChainedComparison = E(1006, "Comparisons cannot be chained. Write 'a < b && b < c'.");
    public static readonly DiagnosticDescriptor AssignmentAsCondition = E(1007, "An assignment used as a condition needs parentheses, so that it is not mistaken for ==.");
    public static readonly DiagnosticDescriptor NestingTooDeep = E(1008, "The code is nested too deeply.");
    public static readonly DiagnosticDescriptor ExpectedPattern = E(1009, "Expected a pattern, found {0}.");
    public static readonly DiagnosticDescriptor IfExpressionNeedsElse = E(1010, "An if that gives a value needs an else.");
    public static readonly DiagnosticDescriptor ArrowBodyOnNextLine = E(1011, "The statement after => must start on the same line.");
    public static readonly DiagnosticDescriptor ExpectedMember = E(1012, "Expected a member, found {0}.");
    public static readonly DiagnosticDescriptor ModuleNotFirst = E(1013, "The module line goes before the imports and declarations.");
    public static readonly DiagnosticDescriptor ImportAfterDeclaration = E(1014, "Imports go before the declarations.");
    public static readonly DiagnosticDescriptor UnderscoreAsName = E(1015, "'_' alone is not a name.");

    // Warnings.
    public static readonly DiagnosticDescriptor DocCommentWithoutDeclaration = W(9001, "This /// comment is not followed by a declaration.");

    /// <summary>Every descriptor, ordered by code.</summary>
    public static IReadOnlyList<DiagnosticDescriptor> All { get; } =
    [
        InvalidCharacter, UnterminatedComment, UnterminatedString, UnterminatedCharacter, InvalidEscape,
        HexEscapeTooLarge, InvalidUnicodeEscape, CharacterLiteralLength, NonAsciiInByteLiteral, LeadingZero,
        MisplacedSeparator, InvalidDigit, MissingDigits, UnknownSuffix, CStyleSuffix, IntegerSuffixOnFloat,
        NumberTooLarge, UppercasePrefix, MissingExponent, UnterminatedRawString, RawStringStart,
        RawStringIndentation, UnterminatedEscapedName, UnterminatedInterpolation, LoneClosingBrace, FloatTooLarge,
        InvalidEscapedName,
        ExpectedFound, ExpectedEndOfStatement, ExpectedExpression, ExpectedType, ExpectedDeclaration,
        ChainedComparison, AssignmentAsCondition, NestingTooDeep, ExpectedPattern, IfExpressionNeedsElse,
        ArrowBodyOnNextLine, ExpectedMember, ModuleNotFirst, ImportAfterDeclaration, UnderscoreAsName,
        DocCommentWithoutDeclaration,
    ];
}
