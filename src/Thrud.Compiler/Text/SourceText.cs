namespace Thrud.Compiler.Text;

/// <summary>A range of characters in a source text: start and length, in UTF-16 code units.</summary>
public readonly record struct TextSpan(int Start, int Length)
{
    public int End => Start + Length;

    public static TextSpan FromBounds(int start, int end) => new(start, end - start);

    public bool Contains(int position) => position >= Start && position < End;

    public override string ToString() => $"[{Start}..{End})";
}

/// <summary>A line and a column, both counted from 1. The column counts UTF-16 code units.</summary>
public readonly record struct LinePosition(int Line, int Column)
{
    public override string ToString() => $"{Line}:{Column}";
}

/// <summary>
/// The text of one source file and its line map. Positions are UTF-16 code units, which is also what
/// editors use, so an editor service needs no conversion.
/// </summary>
public sealed class SourceText
{
    private int[]? _lineStarts;

    private SourceText(string path, string text)
    {
        Path = path;
        Text = text;
    }

    /// <summary>The path the file is known by, used in diagnostics. It is never opened.</summary>
    public string Path { get; }

    /// <summary>The whole text. A byte order mark, if the file had one, is its first character.</summary>
    public string Text { get; }

    public int Length => Text.Length;

    public char this[int index] => Text[index];

    public static SourceText From(string text, string path = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(path);
        return new SourceText(path, text);
    }

    /// <summary>Decodes UTF-8 bytes. Invalid sequences become U+FFFD, which the lexer reports.</summary>
    public static SourceText FromUtf8(ReadOnlySpan<byte> bytes, string path = "") =>
        From(System.Text.Encoding.UTF8.GetString(bytes), path);

    public string ToString(TextSpan span) => Text.Substring(span.Start, span.Length);

    public ReadOnlySpan<char> Slice(TextSpan span) => Text.AsSpan(span.Start, span.Length);

    public override string ToString() => Text;

    /// <summary>The line and column of a position. Line ends are LF, CRLF or a lone CR.</summary>
    public LinePosition GetLinePosition(int position)
    {
        int[] starts = LineStarts;
        int line = Array.BinarySearch(starts, position);
        if (line < 0)
        {
            line = ~line - 1;
        }

        return new LinePosition(line + 1, position - starts[line] + 1);
    }

    /// <summary>Position of the first character of each line.</summary>
    public int[] LineStarts => _lineStarts ??= ComputeLineStarts(Text);

    private static int[] ComputeLineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                starts.Add(i + 1);
            }
            else if (c == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return [.. starts];
    }
}
