using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Metadata;

/// <summary>
/// What a module depends on of others, besides what its instructions import: constants, enums and generic code, which
/// are copied, and the layout of the types. By names: from those in its source to the declarations with them in the
/// modules it imports, from the names in these to others that their modules see, and so on. It can find one that only
/// shares its name with something used, which costs compiling again when that one changes and nothing else.
/// </summary>
internal sealed class Dependencies
{
    /// <summary>A module, with what it declares by name.</summary>
    private sealed class Home(string name, Outline outline)
    {
        public string Name { get; } = name;

        public Outline Outline { get; } = outline;

        public Dictionary<string, List<OutlineEntry>> ByName { get; } = new(StringComparer.Ordinal);

        /// <summary>What has no name of its own and no owner: operators of extensions.</summary>
        public List<OutlineEntry> Always { get; } = [];

        /// <summary>The modules whose declarations its code can name: itself, those it imports, and those that they pass on.</summary>
        public List<Home>? Seen { get; set; }
    }

    private readonly Dictionary<string, Home> _homes = new(StringComparer.Ordinal);
    private readonly Dictionary<OutlineEntry, List<OutlineEntry>> _members = [];

    /// <summary>What the names in each declaration lead to, found once for all the modules that depend on it.</summary>
    private readonly Dictionary<OutlineEntry, List<(Home Home, OutlineEntry Entry)>> _next = [];

    public void Add(string module, Outline outline)
    {
        var home = new Home(module, outline);
        _homes.Add(module, home);
        foreach (OutlineEntry entry in outline.Entries)
        {
            if (entry.Owner is { } owner)
            {
                Add(_members, owner, entry);
            }
            else if (entry.Names.Length == 0)
            {
                home.Always.Add(entry);
            }
            else
            {
                foreach (string name in entry.Names)
                {
                    Add(home.ByName, name, entry);
                }
            }
        }

        static void Add<T>(Dictionary<T, List<OutlineEntry>> entries, T key, OutlineEntry entry)
            where T : notnull
        {
            if (!entries.TryGetValue(key, out List<OutlineEntry>? known))
            {
                entries.Add(key, known = []);
            }

            known.Add(entry);
        }
    }

    private List<Home> SeenBy(Home home)
    {
        if (home.Seen is { } known)
        {
            return known;
        }

        List<Home> seen = [home];
        for (int i = 0; i < seen.Count; i++)
        {
            foreach ((string module, bool isPublic) in seen[i].Outline.Imports)
            {
                if ((i == 0 || isPublic) && _homes.TryGetValue(module, out Home? other) && !seen.Contains(other))
                {
                    seen.Add(other);
                }
            }
        }

        return home.Seen = seen;
    }

    private List<(Home Home, OutlineEntry Entry)> NextOf(Home home, OutlineEntry entry)
    {
        if (!_next.TryGetValue(entry, out List<(Home Home, OutlineEntry Entry)>? next))
        {
            next = [];
            foreach (string name in entry.Mentions)
            {
                Lead(home, name, (to, found) => next.Add((to, found)));
            }

            _next.Add(entry, next);
        }

        return next;
    }

    /// <summary>The declarations that a name can be of in the code of a module.</summary>
    private void Lead(Home home, string name, Action<Home, OutlineEntry> found)
    {
        foreach (Home seen in SeenBy(home))
        {
            foreach (OutlineEntry entry in seen.ByName.GetValueOrDefault(name) ?? [])
            {
                found(seen, entry);
            }
        }
    }

    /// <summary>The declarations of other modules that one of those added depends on, in order.</summary>
    /// <param name="tree">Its source.</param>
    public List<(string Module, string Key)> Of(string module, SyntaxTree tree)
    {
        Home own = _homes[module];
        List<(string Module, string Key)> found = [];
        if (SeenBy(own).Count == 1)
        {
            return found;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<(Home Home, OutlineEntry Entry)>();
        var reached = new HashSet<OutlineEntry>();
        var visited = new HashSet<Home>();

        // Members of the types reached, waiting for their names.
        var waiting = new Dictionary<string, List<(Home Home, OutlineEntry Entry)>>(StringComparer.Ordinal);
        Read(tree.Root);
        Visit(own);
        foreach (string name in names.ToArray())
        {
            Lead(own, name, Reach);
        }

        while (pending.TryPop(out (Home Home, OutlineEntry Entry) next))
        {
            foreach ((Home home, OutlineEntry entry) in NextOf(next.Home, next.Entry))
            {
                Reach(home, entry);
            }
        }

        found.Sort((a, b) => string.CompareOrdinal(a.Module, b.Module) is not 0 and var order ? order : string.CompareOrdinal(a.Key, b.Key));
        int kept = 0;
        for (int i = 0; i < found.Count; i++)
        {
            if (kept == 0 || found[kept - 1] != found[i])
            {
                found[kept++] = found[i];
            }
        }

        found.RemoveRange(kept, found.Count - kept);
        return found;

        void Name(string name)
        {
            if (names.Add(name) && waiting.Remove(name, out List<(Home Home, OutlineEntry Entry)>? members))
            {
                foreach ((Home of, OutlineEntry member) in members)
                {
                    Reach(of, member);
                }
            }
        }

        void Read(SyntaxNode node)
        {
            foreach (SyntaxElement? slot in node.Slots)
            {
                if (slot is SyntaxToken token)
                {
                    if (token.Kind == SyntaxKind.Identifier)
                    {
                        Name(token.ValueText);
                    }
                }
                else if (slot is not null)
                {
                    Read((SyntaxNode)slot);
                }
            }
        }

        void Visit(Home home)
        {
            if (visited.Add(home))
            {
                foreach (Home seen in SeenBy(home))
                {
                    foreach (OutlineEntry entry in seen.Always)
                    {
                        Reach(seen, entry);
                    }
                }
            }
        }

        void Reach(Home home, OutlineEntry entry)
        {
            if (home == own || !reached.Add(entry))
            {
                return;
            }

            if (entry.Key is { } key)
            {
                found.Add((home.Name, key));
            }

            Visit(home);
            pending.Push((home, entry));
            if (entry.Key is not null)
            {
                // Its code can use members of others; a signature alone cannot.
                foreach (string mentioned in entry.Mentions)
                {
                    Name(mentioned);
                }
            }

            foreach (OutlineEntry member in _members.GetValueOrDefault(entry) ?? [])
            {
                if (member.Names.Length == 0 || Array.Exists(member.Names, names.Contains))
                {
                    Reach(home, member);
                    continue;
                }

                foreach (string name in member.Names)
                {
                    if (!waiting.TryGetValue(name, out List<(Home, OutlineEntry)>? others))
                    {
                        waiting.Add(name, others = []);
                    }

                    others.Add((home, member));
                }
            }
        }
    }
}
