# Diagnostics

Every error and warning of the compiler, by code. This file is generated from `Codes.All` in `src/Thrud.Compiler/Diagnostics/Codes.cs`, and a test checks that it is up to date: change the list, then run the tests with `THRUD_WRITE_DOCS=1`. A code is never reused for another meaning.

`{0}` and `{1}` in a message are filled in with the details of each case.

## Lexer

| Code | Severity | Message |
|---|---|---|
| TH0001 | error | The character '{0}' cannot appear here. |
| TH0002 | error | This block comment is never closed with */. |
| TH0003 | error | This string is never closed: it needs a " before the end of the line. |
| TH0004 | error | This character literal is never closed with '. |
| TH0005 | error | '\\{0}' is not an escape. The escapes are \\n \\r \\t \\0 \\\\ \\" \\', \\x with two hexadecimal digits and \\u{…}. |
| TH0006 | error | \\x only reaches \\x7F here, so that it is always a whole character. Use \\u{{0}} for this character. |
| TH0007 | error | \\u{…} needs 1 to 6 hexadecimal digits that name a Unicode scalar value. |
| TH0008 | error | A character literal holds exactly one character. |
| TH0009 | error | Byte literals only accept ASCII characters and escapes. |
| TH0010 | error | A number cannot start with 0 followed by a digit. Write {0}, or {1} for octal. |
| TH0011 | error | '_' separates digits: it goes only between two digits, or once before a suffix. |
| TH0012 | error | '{0}' is not a digit of a {1} number. |
| TH0013 | error | This number has no digits after its prefix. |
| TH0014 | error | '{0}' is not a suffix of a number. The suffixes are i8, i16, i32, i64, u8, u16, u32, u64, f32 and f64. |
| TH0015 | error | '{0}' is not a suffix in Thrud. {1} |
| TH0016 | error | A number with a point or an exponent cannot have the integer suffix '{0}'. |
| TH0017 | error | This number does not fit in {0}. |
| TH0018 | error | Number prefixes are lowercase: write '{0}'. |
| TH0019 | error | The exponent of this number has no digits. |
| TH0020 | error | This text is never closed with """. |
| TH0021 | error | The text of a """ literal starts on the line after the opening quotes. |
| TH0022 | error | This line has less indentation than the closing """. |
| TH0023 | error | A name between backticks needs a closing ` on the same line, and at least one character. |
| TH0024 | error | This { of an interpolated string is never closed with }. |
| TH0025 | error | A } in an interpolated string is written }}. |
| TH0026 | error | This number is too large for {0}. |
| TH0027 | error | '{0}' cannot be a name, even between backticks. |

## Parser

| Code | Severity | Message |
|---|---|---|
| TH1001 | error | Expected {0}, found {1}. |
| TH1002 | error | Expected the end of the statement: a new line or ';' before {0}. |
| TH1003 | error | Expected an expression, found {0}. |
| TH1004 | error | Expected a type, found {0}. |
| TH1005 | error | Expected a declaration, found {0}. |
| TH1006 | error | Comparisons cannot be chained. Write 'a < b && b < c'. |
| TH1007 | error | An assignment used as a condition needs parentheses, so that it is not mistaken for ==. |
| TH1008 | error | The code is nested too deeply. |
| TH1009 | error | Expected a pattern, found {0}. |
| TH1010 | error | An if that gives a value needs an else. |
| TH1011 | error | The statement after => must start on the same line. |
| TH1012 | error | Expected a member, found {0}. |
| TH1013 | error | The module line goes before the imports and declarations. |
| TH1014 | error | Imports go before the declarations. |
| TH1015 | error | '_' alone is not a name. |

## Warnings

| Code | Severity | Message |
|---|---|---|
| TH9001 | warning | This /// comment is not followed by a declaration. |
