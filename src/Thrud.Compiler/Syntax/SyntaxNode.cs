using System.Text;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Syntax;

/// <summary>A token or a node of a syntax tree.</summary>
public abstract class SyntaxElement
{
    private protected SyntaxElement(SyntaxKind kind) => Kind = kind;

    public SyntaxKind Kind { get; }

    /// <summary>The span without the leading trivia.</summary>
    public abstract TextSpan Span { get; }

    /// <summary>The span with the leading trivia (spaces, line ends, comments and skipped tokens).</summary>
    public abstract TextSpan FullSpan { get; }

    public abstract SyntaxToken? FirstToken { get; }

    public abstract SyntaxToken? LastToken { get; }
}

[Flags]
public enum TokenFlags : byte
{
    None = 0,

    /// <summary>The leading trivia has a line end.</summary>
    NewlineBefore = 1,

    /// <summary>Inserted by the parser where a token was expected; it has no text.</summary>
    Missing = 2,

    /// <summary>The leading trivia has a /// comment.</summary>
    DocComment = 4,

    /// <summary>The leading trivia has tokens the parser skipped.</summary>
    Skipped = 8,

    /// <summary>A name written between backticks.</summary>
    EscapedName = 16,
}

/// <summary>The type of a number written with a suffix, or none.</summary>
public enum NumberSuffix : byte
{
    None,
    I8,
    I16,
    I32,
    I64,
    U8,
    U16,
    U32,
    U64,
    F32,
    F64,
}

/// <summary>
/// A token. Its leading trivia is the text between the end of the previous token and its start, so the tokens
/// of a tree, in order, cover the whole file.
/// </summary>
public sealed class SyntaxToken : SyntaxElement
{
    internal SyntaxToken(SourceText source, SyntaxKind kind, int fullStart, int start, int end, TokenFlags flags)
        : base(kind)
    {
        Source = source;
        FullStart = fullStart;
        Start = start;
        End = end;
        Flags = flags;
    }

    public SourceText Source { get; }

    public int FullStart { get; }

    public int Start { get; }

    public int End { get; }

    public TokenFlags Flags { get; }

    public override TextSpan Span => TextSpan.FromBounds(Start, End);

    public override TextSpan FullSpan => TextSpan.FromBounds(FullStart, End);

    public override SyntaxToken FirstToken => this;

    public override SyntaxToken LastToken => this;

    public bool IsMissing => (Flags & TokenFlags.Missing) != 0;

    public bool HasNewlineBefore => (Flags & TokenFlags.NewlineBefore) != 0;

    /// <summary>The text of the token as written.</summary>
    public string Text => Source.Text.Substring(Start, End - Start);

    public ReadOnlySpan<char> TextChars => Source.Text.AsSpan(Start, End - Start);

    /// <summary>The leading trivia as written.</summary>
    public ReadOnlySpan<char> LeadingTrivia => Source.Text.AsSpan(FullStart, Start - FullStart);

    /// <summary>
    /// The name of an identifier, without backticks. The lexer gives every identifier of a file with the same
    /// name the same string, so reading it allocates nothing.
    /// </summary>
    public string ValueText => Kind == SyntaxKind.Identifier && _string is not null ? _string
        : (Flags & TokenFlags.EscapedName) != 0 && End - Start >= 2 ? Source.Text.Substring(Start + 1, End - Start - 2)
        : Text;

    /// <summary>The value of an integer, character or byte literal, as an unsigned 64-bit number.</summary>
    public ulong IntegerValue { get; internal set; }

    /// <summary>The value of a floating-point literal.</summary>
    public double FloatValue { get; internal set; }

    /// <summary>The decoded text of a string literal or of a part of an interpolated string.</summary>
    public string? StringValue
    {
        get => Kind == SyntaxKind.Identifier ? null : _string;
        internal set => _string = value;
    }

    /// <summary>The interned name of an identifier.</summary>
    internal string Name
    {
        set => _string = value;
    }

    // The decoded text of a string, or the interned name of an identifier: a token is never both.
    private string? _string;

    public NumberSuffix Suffix { get; internal set; }

    /// <summary>The literal was written in hexadecimal, binary or octal.</summary>
    public bool IsPrefixedNumber { get; internal set; }

    /// <summary>Tokens the parser skipped just before this one, part of its leading trivia.</summary>
    public IReadOnlyList<SyntaxToken> SkippedTokens { get; internal set; } = [];

    internal SyntaxToken WithFullStart(int fullStart, IReadOnlyList<SyntaxToken> skipped)
    {
        TokenFlags flags = Flags | TokenFlags.Skipped;
        foreach (SyntaxToken s in skipped)
        {
            flags |= s.Flags & (TokenFlags.NewlineBefore | TokenFlags.DocComment);
        }

        return new SyntaxToken(Source, Kind, fullStart, Start, End, flags)
        {
            IntegerValue = IntegerValue,
            FloatValue = FloatValue,
            _string = _string,
            Suffix = Suffix,
            IsPrefixedNumber = IsPrefixedNumber,
            SkippedTokens = skipped,
        };
    }

    public override string ToString() => Text;
}

/// <summary>A node of a syntax tree. Its children, tokens and nodes, are in the order of the text.</summary>
public abstract class SyntaxNode : SyntaxElement
{
    private readonly SyntaxElement?[] _slots;

    private protected SyntaxNode(SyntaxKind kind, params SyntaxElement?[] slots)
        : base(kind) => _slots = slots;

    /// <summary>The children, with null for the optional ones that are absent: a walk that allocates nothing.</summary>
    internal ReadOnlySpan<SyntaxElement?> Slots => _slots;

    /// <summary>The children, without the optional ones that are absent.</summary>
    public IEnumerable<SyntaxElement> Children
    {
        get
        {
            foreach (SyntaxElement? slot in _slots)
            {
                if (slot != null)
                {
                    yield return slot;
                }
            }
        }
    }

    public override SyntaxToken? FirstToken
    {
        get
        {
            foreach (SyntaxElement? slot in _slots)
            {
                SyntaxToken? token = slot?.FirstToken;
                if (token != null)
                {
                    return token;
                }
            }

            return null;
        }
    }

    public override SyntaxToken? LastToken
    {
        get
        {
            for (int i = _slots.Length - 1; i >= 0; i--)
            {
                SyntaxToken? token = _slots[i]?.LastToken;
                if (token != null)
                {
                    return token;
                }
            }

            return null;
        }
    }

    public override TextSpan Span
    {
        get
        {
            SyntaxToken? first = FirstToken;
            return first == null ? default : TextSpan.FromBounds(first.Start, LastToken!.End);
        }
    }

    public override TextSpan FullSpan
    {
        get
        {
            SyntaxToken? first = FirstToken;
            return first == null ? default : TextSpan.FromBounds(first.FullStart, LastToken!.End);
        }
    }

    /// <summary>Every token below this node, in order, without recursion.</summary>
    public IEnumerable<SyntaxToken> DescendantTokens()
    {
        var stack = new Stack<(SyntaxNode Node, int Index)>();
        stack.Push((this, 0));
        while (stack.Count > 0)
        {
            (SyntaxNode node, int index) = stack.Pop();
            if (index >= node._slots.Length)
            {
                continue;
            }

            stack.Push((node, index + 1));
            switch (node._slots[index])
            {
                case SyntaxToken token:
                    yield return token;
                    break;
                case SyntaxNode child:
                    stack.Push((child, 0));
                    break;
            }
        }
    }

    /// <summary>The text of the node with its leading trivia, rebuilt from its tokens.</summary>
    public string ToFullString()
    {
        var builder = new StringBuilder();
        foreach (SyntaxToken token in DescendantTokens())
        {
            builder.Append(token.Source.Text, token.FullStart, token.End - token.FullStart);
        }

        return builder.ToString();
    }

    public override string ToString()
    {
        var builder = new StringBuilder();
        bool first = true;
        foreach (SyntaxToken token in DescendantTokens())
        {
            int start = first ? token.Start : token.FullStart;
            builder.Append(token.Source.Text, start, token.End - start);
            first = false;
        }

        return builder.ToString();
    }
}

/// <summary>A list of nodes, and in item lists also of stray ';' tokens.</summary>
public sealed class SyntaxList<T> : SyntaxNode
    where T : SyntaxElement
{
    internal SyntaxList(T[] items)
        : base(SyntaxKind.List, items) => Items = items;

    public IReadOnlyList<T> Items { get; }

    public int Count => Items.Count;

    public T this[int index] => Items[index];
}

/// <summary>A list of elements with separators between them, such as arguments and commas.</summary>
public sealed class SeparatedList<T> : SyntaxNode
    where T : SyntaxElement
{
    internal SeparatedList(SyntaxElement[] elementsAndSeparators)
        : base(SyntaxKind.SeparatedList, elementsAndSeparators)
    {
        var items = new T[(elementsAndSeparators.Length + 1) / 2];
        var separators = new SyntaxToken[elementsAndSeparators.Length / 2];
        for (int i = 0; i < elementsAndSeparators.Length; i++)
        {
            if ((i & 1) == 0)
            {
                items[i / 2] = (T)elementsAndSeparators[i];
            }
            else
            {
                separators[i / 2] = (SyntaxToken)elementsAndSeparators[i];
            }
        }

        Items = items;
        Separators = separators;
    }

    public IReadOnlyList<T> Items { get; }

    public IReadOnlyList<SyntaxToken> Separators { get; }

    public int Count => Items.Count;

    public T this[int index] => Items[index];
}
