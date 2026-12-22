using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// The order of the scripts of a compilation, from their imports: the modules that import each other form a group,
/// and each group comes after those it imports. Among those that could be next, the first by name is.
/// </summary>
internal static class ModuleGraph
{
    /// <returns>The groups, each with the positions of its modules, by name.</returns>
    public static List<int[]> Order(IReadOnlyList<SyntaxTree> trees, IReadOnlyList<string> names)
    {
        if (trees.Count == 1)
        {
            return [[0]];
        }

        var positions = new Dictionary<string, int>(trees.Count, StringComparer.Ordinal);
        for (int i = 0; i < trees.Count; i++)
        {
            positions.TryAdd(names[i], i);
        }

        var imports = new int[trees.Count][];
        for (int i = 0; i < imports.Length; i++)
        {
            imports[i] = [.. trees[i].Root.Items.Items.OfType<ImportDeclarationSyntax>()
                .Select(s => positions.GetValueOrDefault(ModuleBinder.PathOf(s), -1)).Where(p => p >= 0 && p != i).Distinct()];
        }

        (int[] groupOf, int count) = Groups(imports);
        var members = new List<int>[count];
        for (int i = 0; i < imports.Length; i++)
        {
            (members[groupOf[i]] ??= []).Add(i);
        }

        // How many groups each one waits for, and which wait for it.
        var waits = new int[count];
        var waiting = new List<int>[count];
        for (int group = 0; group < count; group++)
        {
            members[group].Sort((a, b) => string.CompareOrdinal(names[a], names[b]));
            foreach (int other in members[group].SelectMany(m => imports[m]).Select(m => groupOf[m]).Where(g => g != group).Distinct())
            {
                waits[group]++;
                (waiting[other] ??= []).Add(group);
            }
        }

        var ready = new PriorityQueue<int, string>(StringComparer.Ordinal);
        for (int group = 0; group < count; group++)
        {
            if (waits[group] == 0)
            {
                ready.Enqueue(group, names[members[group][0]]);
            }
        }

        var order = new List<int[]>(count);
        while (ready.TryDequeue(out int next, out _))
        {
            order.Add([.. members[next]]);
            foreach (int group in waiting[next] ?? [])
            {
                if (--waits[group] == 0)
                {
                    ready.Enqueue(group, names[members[group][0]]);
                }
            }
        }

        return order;
    }

    /// <summary>
    /// The strongly connected components, with Tarjan's algorithm. With its own stack: a chain of imports can be as
    /// long as the program has modules.
    /// </summary>
    private static (int[] GroupOf, int Count) Groups(int[][] imports)
    {
        int count = imports.Length, groups = 0, visited = 0;
        var groupOf = new int[count];
        var number = new int[count];
        var low = new int[count];
        var next = new int[count];
        Array.Fill(groupOf, -1);
        var open = new Stack<int>();
        var path = new Stack<int>();
        for (int root = 0; root < count; root++)
        {
            if (number[root] == 0)
            {
                Enter(root);
            }

            while (path.TryPeek(out int module))
            {
                if (next[module] < imports[module].Length)
                {
                    int other = imports[module][next[module]++];
                    if (number[other] == 0)
                    {
                        Enter(other);
                    }
                    else if (groupOf[other] < 0)
                    {
                        low[module] = Math.Min(low[module], number[other]);
                    }

                    continue;
                }

                path.Pop();
                if (path.TryPeek(out int from))
                {
                    low[from] = Math.Min(low[from], low[module]);
                }

                if (low[module] == number[module])
                {
                    int member;
                    do
                    {
                        member = open.Pop();
                        groupOf[member] = groups;
                    }
                    while (member != module);
                    groups++;
                }
            }
        }

        return (groupOf, groups);

        void Enter(int module)
        {
            number[module] = low[module] = ++visited;
            open.Push(module);
            path.Push(module);
        }
    }
}
