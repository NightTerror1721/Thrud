using Thrud.Compiler.Symbols;

namespace Thrud.Compiler.Binding;

/// <summary>
/// The checks of a <c>match</c>: whether a case can be reached, and which value no case covers. It is the
/// usefulness test over constructors: a pattern is useful after some rows if a value matches it and none of
/// the rows. Bool, the cases of an enum and the single form of a tuple or a struct are finite sets of
/// constructors; numbers and chars are not, so they need <c>_</c>. Ranges and comparisons cover values the
/// check does not track: each counts as a constructor of its own, which covers nothing else.
/// </summary>
internal sealed class Exhaustiveness
{
    private readonly List<Space[]> _rows = [];
    private ulong _opaque;

    /// <summary>Adds the pattern of a case; false when no value can reach it. A case with a condition covers nothing.</summary>
    public bool AddRow(BoundPattern pattern, bool guarded)
    {
        Space space = From(pattern);
        bool useful = Useful(_rows, [space]);
        if (!guarded)
        {
            _rows.Add([space]);
        }

        return useful;
    }

    /// <summary>A value no case covers, written as a pattern, or null when every value is covered.</summary>
    public string? Missing(TypeSymbol type) => Witness(_rows, [type]) is { } witness ? witness[0] : null;

    private enum SpaceKind : byte
    {
        Wild,
        Constructor,
        Or,
    }

    /// <summary>A constructor: its number, or a number of its own for a range or a comparison.</summary>
    private readonly record struct Key(bool Opaque, ulong Value);

    private sealed class Space(SpaceKind kind, TypeSymbol type)
    {
        public SpaceKind Kind { get; } = kind;

        public TypeSymbol Type { get; } = type;

        public Key Key { get; init; }

        public Space[] Arguments { get; init; } = [];

        public Space[] Alternatives { get; init; } = [];
    }

    private Space From(BoundPattern pattern) => pattern switch
    {
        BoundConstantPattern constant => new Space(SpaceKind.Constructor, pattern.Type) { Key = new Key(false, constant.Value.Bits) },
        BoundCasePattern casePattern => new Space(SpaceKind.Constructor, pattern.Type)
        {
            Key = new Key(false, (ulong)casePattern.Case.Ordinal),
            Arguments = Parts(casePattern.Fields, casePattern.Case.Fields.Select(f => f.Type).ToArray()),
        },
        BoundPartsPattern parts => new Space(SpaceKind.Constructor, pattern.Type)
        {
            Key = new Key(false, 0),
            Arguments = Parts(parts.Parts, [.. pattern.Type.Members.Select(m => m.Type)]),
        },
        BoundOrPattern or => new Space(SpaceKind.Or, pattern.Type) { Alternatives = [.. or.Alternatives.Select(From)] },
        BoundRangePattern or BoundRelationalPattern or BoundTypePattern => new Space(SpaceKind.Constructor, pattern.Type) { Key = new Key(true, _opaque++) },
        _ => new Space(SpaceKind.Wild, pattern.Type),
    };

    private Space[] Parts(IReadOnlyList<BoundPattern?> patterns, TypeSymbol[] types)
    {
        var spaces = new Space[types.Length];
        for (int i = 0; i < spaces.Length; i++)
        {
            spaces[i] = i < patterns.Count && patterns[i] is { } part ? From(part) : new Space(SpaceKind.Wild, types[i]);
        }

        return spaces;
    }

    /// <summary>Every constructor of a type, with the types of its parts; null when there are too many to list.</summary>
    private static List<(Key Key, TypeSymbol[] Parts)>? Constructors(TypeSymbol type)
    {
        if (type == TypeSymbol.Bool)
        {
            return [(new Key(false, 0), []), (new Key(false, 1), [])];
        }

        if (type.IsTuple || type.Struct is { IsEnum: false })
        {
            return [(new Key(false, 0), [.. type.Members.Select(m => m.Type)])];
        }

        if (type.Struct is { IsEnum: true, IsFlags: false } enumeration)
        {
            var all = new List<(Key, TypeSymbol[])>(enumeration.Cases.Count);
            foreach (EnumCaseSymbol enumCase in enumeration.Cases)
            {
                all.Add(enumeration.HasData
                    ? (new Key(false, (ulong)enumCase.Ordinal), [.. enumCase.Fields.Select(f => f.Type)])
                    : (new Key(false, enumCase.Value.Bits), []));
            }

            return all;
        }

        return null;
    }

    private static Space[] Tail(Space[] row, int from) => row[from..];

    private static Space[] Wilds(TypeSymbol[] types, Space[] rest)
    {
        var row = new Space[types.Length + rest.Length];
        for (int i = 0; i < types.Length; i++)
        {
            row[i] = new Space(SpaceKind.Wild, types[i]);
        }

        rest.CopyTo(row, types.Length);
        return row;
    }

    /// <summary>The rows for values made by one constructor: its parts in place of the first column.</summary>
    private static List<Space[]> Specialize(List<Space[]> rows, Key key, TypeSymbol[] parts)
    {
        var result = new List<Space[]>();
        foreach (Space[] row in rows)
        {
            Add(row[0], Tail(row, 1));
        }

        return result;

        void Add(Space head, Space[] rest)
        {
            switch (head.Kind)
            {
                case SpaceKind.Wild:
                    result.Add(Wilds(parts, rest));
                    break;
                case SpaceKind.Constructor when head.Key == key:
                    result.Add([.. head.Arguments, .. rest]);
                    break;
                case SpaceKind.Or:
                    foreach (Space alternative in head.Alternatives)
                    {
                        Add(alternative, rest);
                    }

                    break;
            }
        }
    }

    /// <summary>The rows for values whose constructor no row names: those whose first column matches anything.</summary>
    private static List<Space[]> Default(List<Space[]> rows)
    {
        var result = new List<Space[]>();
        foreach (Space[] row in rows)
        {
            Add(row[0], Tail(row, 1));
        }

        return result;

        void Add(Space head, Space[] rest)
        {
            if (head.Kind == SpaceKind.Wild)
            {
                result.Add(rest);
            }
            else if (head.Kind == SpaceKind.Or)
            {
                foreach (Space alternative in head.Alternatives)
                {
                    Add(alternative, rest);
                }
            }
        }
    }

    private static HashSet<Key> Heads(List<Space[]> rows)
    {
        var keys = new HashSet<Key>();
        foreach (Space[] row in rows)
        {
            Add(row[0]);
        }

        return keys;

        void Add(Space head)
        {
            if (head.Kind == SpaceKind.Constructor)
            {
                keys.Add(head.Key);
            }
            else if (head.Kind == SpaceKind.Or)
            {
                foreach (Space alternative in head.Alternatives)
                {
                    Add(alternative);
                }
            }
        }
    }

    private static bool Complete(List<(Key Key, TypeSymbol[] Parts)>? constructors, HashSet<Key> heads) =>
        constructors is not null && constructors.All(c => heads.Contains(c.Key));

    private static bool Useful(List<Space[]> rows, Space[] vector)
    {
        if (vector.Length == 0)
        {
            return rows.Count == 0;
        }

        Space head = vector[0];
        Space[] rest = Tail(vector, 1);
        switch (head.Kind)
        {
            case SpaceKind.Or:
                return head.Alternatives.Any(a => Useful(rows, [a, .. rest]));
            case SpaceKind.Constructor:
            {
                TypeSymbol[] parts = [.. head.Arguments.Select(a => a.Type)];
                return Useful(Specialize(rows, head.Key, parts), [.. head.Arguments, .. rest]);
            }

            default:
            {
                List<(Key Key, TypeSymbol[] Parts)>? constructors = Constructors(head.Type);
                if (Complete(constructors, Heads(rows)))
                {
                    return constructors!.Any(c => Useful(Specialize(rows, c.Key, c.Parts), Wilds(c.Parts, rest)));
                }

                return Useful(Default(rows), rest);
            }
        }
    }

    /// <summary>Patterns for a value of these types that no row matches, one per type; null when there is none.</summary>
    private static string[]? Witness(List<Space[]> rows, TypeSymbol[] types)
    {
        if (types.Length == 0)
        {
            return rows.Count == 0 ? [] : null;
        }

        TypeSymbol type = types[0];
        TypeSymbol[] rest = types[1..];
        List<(Key Key, TypeSymbol[] Parts)>? constructors = Constructors(type);
        HashSet<Key> heads = Heads(rows);
        if (Complete(constructors, heads))
        {
            foreach ((Key key, TypeSymbol[] parts) in constructors!)
            {
                if (Witness(Specialize(rows, key, parts), [.. parts, .. rest]) is { } found)
                {
                    return [Show(type, key, found[..parts.Length]), .. found[parts.Length..]];
                }
            }

            return null;
        }

        if (Witness(Default(rows), rest) is not { } others)
        {
            return null;
        }

        string first = "_";
        if (constructors?.FirstOrDefault(c => !heads.Contains(c.Key)) is { Parts: not null } missing)
        {
            first = Show(type, missing.Key, [.. missing.Parts.Select(_ => "_")]);
        }

        return [first, .. others];
    }

    private static string Show(TypeSymbol type, Key key, string[] parts)
    {
        if (type == TypeSymbol.Bool)
        {
            return key.Value != 0 ? "true" : "false";
        }

        if (type.IsTuple)
        {
            return $"({string.Join(", ", parts)})";
        }

        StructSymbol structure = type.Struct!;
        if (!structure.IsEnum)
        {
            return $"{structure.Name} {{ {string.Join(", ", structure.Fields.Select((f, i) => $"{f.Name}: {parts[i]}"))} }}";
        }

        if (!structure.HasData)
        {
            EnumCaseSymbol named = structure.Cases.First(c => c.Value.Bits == key.Value);
            return $".{named.Name}";
        }

        EnumCaseSymbol enumCase = structure.Cases[(int)key.Value];
        return enumCase.HasData ? $".{enumCase.Name}({string.Join(", ", parts)})" : $".{enumCase.Name}";
    }
}
