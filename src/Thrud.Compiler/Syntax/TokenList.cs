using System.Collections;

namespace Thrud.Compiler.Syntax;

/// <summary>
/// The tokens of a file, in chunks of 8,192. A single array for a large file would go to the large object heap,
/// which only a full collection frees; chunks stay in the small heap and are never copied as the list grows.
/// </summary>
internal sealed class TokenList : IReadOnlyList<SyntaxToken>
{
    private const int Shift = 13;
    private const int ChunkSize = 1 << Shift;
    private readonly List<SyntaxToken[]> _chunks = [];

    public int Count { get; private set; }

    public SyntaxToken this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return _chunks[index >> Shift][index & (ChunkSize - 1)];
        }
    }

    /// <summary>The last token; the list must not be empty.</summary>
    public SyntaxToken Last => this[Count - 1];

    public void Add(SyntaxToken token)
    {
        int slot = Count & (ChunkSize - 1);
        if (slot == 0)
        {
            _chunks.Add(new SyntaxToken[ChunkSize]);
        }

        _chunks[^1][slot] = token;
        Count++;
    }

    public IEnumerator<SyntaxToken> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
        {
            yield return this[i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
