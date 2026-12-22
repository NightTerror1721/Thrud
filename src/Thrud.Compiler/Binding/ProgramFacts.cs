using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// What a module needs to know of the scripts bound after it, read from their declarations: which types say themselves
/// when two values are equal, or their text, and from which classes those derive. By names, so it can say of a class
/// what is true only of another with its name, which costs speed and nothing else.
/// </summary>
internal static class ProgramFacts
{
    /// <param name="isOpen">See <see cref="TypePool.IsOpen"/>.</param>
    public static TypePool Of(IReadOnlyList<SyntaxTree> trees, bool isOpen = false)
    {
        if (isOpen)
        {
            return new TypePool { HasOthers = true, IsOpen = true, HasEquality = true, HasAnyEquality = true, HasText = true };
        }

        if (trees.Count < 2)
        {
            // One alone sees all there is.
            return new TypePool();
        }

        var parents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        HashSet<string> equality = new(StringComparer.Ordinal), text = new(StringComparer.Ordinal);
        bool hasEquality = false, hasAny = false, hasText = false;
        foreach (SyntaxTree tree in trees)
        {
            foreach (SyntaxElement item in tree.Root.Items.Items)
            {
                switch (item)
                {
                    case ImportDeclarationSyntax { Names: { } names }:
                        foreach (ImportNameSyntax name in names.Names.Items)
                        {
                            if (name.Alias is { } alias)
                            {
                                // Another module can take it by this name, with a public import: as if one derived from the other.
                                Derives(alias.ValueText, name.Name.ValueText);
                            }
                        }

                        break;
                    case TypeDeclarationSyntax type:
                        Read(type.Name.ValueText, type.Bases, type.Members);
                        break;
                    case EnumDeclarationSyntax enumeration:
                        Read(enumeration.Name.ValueText, null, enumeration.Members);
                        break;
                }
            }
        }

        return new TypePool
        {
            HasOthers = true,
            HasEquality = hasEquality,
            HasAnyEquality = hasAny,
            HasText = hasText,
            EqualityBelow = Above(equality),
            TextBelow = Above(text),
        };

        void Derives(string name, string parent)
        {
            if (!parents.TryGetValue(name, out List<string>? known))
            {
                parents.Add(name, known = new List<string>(1));
            }

            known.Add(parent);
        }

        void Read(string name, BaseListSyntax? bases, SyntaxList<SyntaxElement> members)
        {
            foreach (TypeSyntax written in bases?.Types.Items ?? [])
            {
                if (written is NamedTypeSyntax { Path.Names: { Count: > 0 } path })
                {
                    Derives(name, path[^1].ValueText);
                }
            }

            foreach (SyntaxElement member in members.Items)
            {
                if (member is not FunctionDeclarationSyntax { Name.ValueText: var function and ("equals" or "hash" or "toString") } declared)
                {
                    continue;
                }

                if (function == "toString")
                {
                    hasText = true;
                    text.Add(name);
                    continue;
                }

                hasEquality = true;
                equality.Add(name);
                hasAny |= function == "equals" && declared.Parameters.Parameters.Items.Any(p => TakesAny(p.Type?.Type));
            }
        }

        static bool TakesAny(TypeSyntax? type) => type switch
        {
            NamedTypeSyntax { Path.Names: [{ ValueText: "any" }] } => true,
            ModifiedTypeSyntax modified => TakesAny(modified.Type),
            ParenthesizedTypeSyntax parenthesized => TakesAny(parenthesized.Type),
            NullableTypeSyntax nullable => TakesAny(nullable.Type),
            _ => false,
        };

        HashSet<string> Above(HashSet<string> declaring)
        {
            var above = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>(declaring);
            while (pending.TryPop(out string? name))
            {
                foreach (string parent in parents.GetValueOrDefault(name) ?? [])
                {
                    if (above.Add(parent))
                    {
                        pending.Push(parent);
                    }
                }
            }

            return above;
        }
    }
}
