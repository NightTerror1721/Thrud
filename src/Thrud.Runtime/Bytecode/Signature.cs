using System.Text;

namespace Thrud.Runtime.Bytecode;

/// <summary>What a register holds, as far as memory safety is concerned.</summary>
public enum RegisterKind : byte
{
    /// <summary>Not written yet, or written with different kinds on different paths.</summary>
    Unknown,
    Scalar,

    /// <summary>64 bits loaded from memory that may be a scalar, a handle, a function pointer or an itable.</summary>
    Raw64,
    Ref,
    Weak,
    Pointer,
    Function,
    Itable,
    TypeHandle,
}

/// <summary>
/// Parameters and results of a function, one entry per register, written as
/// <c>(i32, ref:game.Enemy) -> (f32)</c>. The text after a colon names the exact type; it takes part in
/// the comparison between an import and its export, but does not change how the register is handled.
/// </summary>
public sealed class Signature : IEquatable<Signature>
{
    private readonly RegisterKind[] _parameters;
    private readonly RegisterKind[] _results;

    private Signature(string text, RegisterKind[] parameters, RegisterKind[] results)
    {
        Text = text;
        _parameters = parameters;
        _results = results;
    }

    /// <summary>Canonical text: single spaces after commas and around the arrow.</summary>
    public string Text { get; }

    public ReadOnlySpan<RegisterKind> Parameters => _parameters;

    public ReadOnlySpan<RegisterKind> Results => _results;

    /// <exception cref="FormatException">The text is not a valid signature.</exception>
    public static Signature Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int arrow = text.IndexOf("->", StringComparison.Ordinal);
        string left = arrow < 0 ? text : text[..arrow];
        string right = arrow < 0 ? "()" : text[(arrow + 2)..];
        var canonical = new StringBuilder();
        RegisterKind[] parameters = ParseList(left, text, canonical);
        canonical.Append(" -> ");
        RegisterKind[] results = ParseList(right, text, canonical);
        return new Signature(canonical.ToString(), parameters, results);
    }

    public bool Equals(Signature? other) => other is not null && Text == other.Text;

    public override bool Equals(object? obj) => Equals(obj as Signature);

    public override int GetHashCode() => Text.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => Text;

    private static RegisterKind[] ParseList(string list, string whole, StringBuilder canonical)
    {
        list = list.Trim();
        if (list.Length < 2 || list[0] != '(' || list[^1] != ')')
        {
            throw new FormatException($"Invalid signature '{whole}'.");
        }

        string inner = list[1..^1].Trim();
        string[] names = inner.Length == 0 ? [] : inner.Split(',', StringSplitOptions.TrimEntries);
        canonical.Append('(').AppendJoin(", ", names).Append(')');
        return Array.ConvertAll(names, name => KindOf(name)
            ?? throw new FormatException($"Unknown type '{name}' in signature '{whole}'."));
    }

    private static RegisterKind? KindOf(string name)
    {
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        return (colon < 0 ? name : name[..colon]) switch
        {
            "bool" or "i8" or "u8" or "i16" or "u16" or "i32" or "u32" or "i64" or "u64" or "char" or "f32" or "f64"
                or "handle" => RegisterKind.Scalar,
            "ref" => RegisterKind.Ref,
            "weak" => RegisterKind.Weak,
            "ptr" => RegisterKind.Pointer,
            "fn" => RegisterKind.Function,
            "itable" => RegisterKind.Itable,
            "type" => RegisterKind.TypeHandle,
            _ => null,
        };
    }
}
