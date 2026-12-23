using System.Runtime.InteropServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>
/// The types with <c>in T</c> or <c>out T</c> of the modules of an instance, and which convert to which. The rules are
/// those of the compiler (VariantTypes and Binder.KeepsRepresentation there), for types that no compilation saw
/// together.
/// </summary>
internal sealed class VariantTypes
{
    /// <summary>The same limit as in the compiler, for types that ask about themselves without end.</summary>
    private const int MaxDepth = 16;

    /// <summary>How many arguments one comparison looks at, for types that lead to several others each time.</summary>
    private const int MaxSteps = 20_000;

    private int _steps;

    private sealed class Shape(VariantShape written)
    {
        public string Name { get; } = written.Name;

        public string Head { get; } = written.Head;

        public ShapeFlags Flags { get; } = written.Flags;

        public Argument[] Arguments { get; set; } = [];

        public Shape[] Bases { get; set; } = [];

        /// <summary>The names of the type and of all that it derives from, found once: every comparison asks for them.</summary>
        public HashSet<string> Names
        {
            get
            {
                Climb();
                return _names!;
            }
        }

        /// <summary>The generic ones of those, which can convert to others of their kind.</summary>
        public List<Shape> Generics
        {
            get
            {
                Climb();
                return _generics!;
            }
        }

        private HashSet<string>? _names;
        private List<Shape>? _generics;

        private void Climb()
        {
            if (_names is not null)
            {
                return;
            }

            _names = new HashSet<string>(StringComparer.Ordinal);
            _generics = [];
            var pending = new Stack<Shape>([this]);
            var reached = new HashSet<Shape> { this };
            while (pending.TryPop(out Shape? next))
            {
                _names.Add(next.Name);
                if (next.Arguments.Length > 0)
                {
                    _generics.Add(next);
                }

                foreach (Shape above in next.Bases)
                {
                    if (reached.Add(above))
                    {
                        pending.Push(above);
                    }
                }
            }
        }
    }

    private readonly record struct Argument(Shape Shape, ArgumentRule Rule, bool IsNullable, bool IsReadonly, bool IsConst);

    /// <summary>The instances of one generic type.</summary>
    private sealed class Family
    {
        public List<(string Type, Shape Shape)> Sources { get; } = [];

        public List<(string Type, nint Address, Shape Shape)> Targets { get; } = [];
    }

    private readonly Dictionary<string, Shape> _shapes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Family> _families = new(StringComparer.Ordinal);

    /// <summary>For the name of each type, the interfaces that its objects have by conversion.</summary>
    private readonly Dictionary<string, List<nint>> _conversions = new(StringComparer.Ordinal);

    // What came since the last Keep, to forget it if the load fails.
    private readonly List<string> _newShapes = [];
    private readonly List<(Family Family, bool IsTarget)> _newMembers = [];
    private readonly List<string> _newConversions = [];

    public bool HasConversions => _conversions.Count > 0;

    public IEnumerable<KeyValuePair<string, List<nint>>> Conversions => _conversions;

    public void Keep()
    {
        _newShapes.Clear();
        _newMembers.Clear();
        _newConversions.Clear();
    }

    public void Forget()
    {
        foreach (string name in _newShapes)
        {
            _shapes.Remove(name);
        }

        // The last of each list, once for each one added.
        foreach ((Family family, bool isTarget) in _newMembers)
        {
            if (isTarget)
            {
                family.Targets.RemoveAt(family.Targets.Count - 1);
            }
            else
            {
                family.Sources.RemoveAt(family.Sources.Count - 1);
            }
        }

        foreach (string from in _newConversions)
        {
            List<nint> known = _conversions[from];
            known.RemoveAt(known.Count - 1);
        }

        Keep();
    }

    /// <summary>Adds the types of a module, and compares them with those there were.</summary>
    /// <param name="addressOf">The descriptor of a type of the module.</param>
    public void Add(ThrudModule module, Func<int, nint> addressOf)
    {
        if (module.Shapes.Count == 0)
        {
            return;
        }

        Shape[] shapes = Link(module.Shapes);
        for (int i = 0; i < module.Types.Count; i++)
        {
            TypeDefinition definition = module.Types[i];
            foreach (int index in definition.Shapes)
            {
                Shape shape = shapes[index];
                Family family = CollectionsMarshal.GetValueRefOrAddDefault(_families, shape.Head, out _) ??= new Family();
                if (definition.Kind == TypeKind.Interface && !family.Targets.Exists(t => t.Type == definition.Name && t.Shape == shape))
                {
                    nint address = addressOf(i);
                    family.Targets.Add((definition.Name, address, shape));
                    _newMembers.Add((family, true));
                    foreach ((string type, Shape from) in family.Sources)
                    {
                        Compare(type, from, definition.Name, address, shape);
                    }
                }

                if (!family.Sources.Exists(s => s.Type == definition.Name && s.Shape == shape))
                {
                    family.Sources.Add((definition.Name, shape));
                    _newMembers.Add((family, false));
                    foreach ((string type, nint address, Shape to) in family.Targets)
                    {
                        Compare(definition.Name, shape, type, address, to);
                    }
                }
            }
        }
    }

    private Shape[] Link(IReadOnlyList<VariantShape> written)
    {
        var shapes = new Shape[written.Count];
        var isNew = new bool[written.Count];
        for (int i = 0; i < shapes.Length; i++)
        {
            ref Shape? known = ref CollectionsMarshal.GetValueRefOrAddDefault(_shapes, written[i].Name, out bool exists);
            if (!exists)
            {
                known = new Shape(written[i]);
                _newShapes.Add(written[i].Name);
                isNew[i] = true;
            }

            shapes[i] = known!;
        }

        for (int i = 0; i < shapes.Length; i++)
        {
            if (isNew[i])
            {
                shapes[i].Arguments = Array.ConvertAll(written[i].Arguments, a => new Argument(shapes[a.Shape], a.Rule, a.IsNullable, a.IsReadonly, a.IsConst));
                shapes[i].Bases = Array.ConvertAll(written[i].Bases, b => shapes[b]);
            }
        }

        return shapes;
    }

    private void Compare(string fromType, Shape from, string toType, nint to, Shape target)
    {
        _steps = 0;
        if (fromType != toType && (from == target || ArgumentsConvert(from, target, 0)))
        {
            List<nint> known = CollectionsMarshal.GetValueRefOrAddDefault(_conversions, fromType, out _) ??= [];
            if (!known.Contains(to))
            {
                known.Add(to);
                _newConversions.Add(fromType);
            }
        }
    }

    /// <summary>Whether an instance of a type converts to another of the same type.</summary>
    private bool ArgumentsConvert(Shape from, Shape to, int depth)
    {
        if (from.Head != to.Head || from.Arguments.Length == 0 || from.Arguments.Length != to.Arguments.Length || depth == MaxDepth || (_steps += from.Arguments.Length) > MaxSteps)
        {
            return false;
        }

        for (int i = 0; i < from.Arguments.Length; i++)
        {
            Argument given = from.Arguments[i], wanted = to.Arguments[i];
            bool fits = given.Rule switch
            {
                ArgumentRule.Out => Converts(given, wanted, depth + 1),
                ArgumentRule.In => Converts(wanted, given, depth + 1),
                _ => given.IsNullable == wanted.IsNullable && given.IsReadonly == wanted.IsReadonly && given.IsConst == wanted.IsConst && given.Shape.Name == wanted.Shape.Name,
            };
            if (!fits)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The same for a collection that is only read, whose items are seen as it is.</summary>
    private bool ItemsConvert(Shape from, Shape to, bool fromConst, bool toConst, int depth)
    {
        if (from.Head != to.Head || from.Arguments.Length != to.Arguments.Length || depth == MaxDepth || (_steps += from.Arguments.Length) > MaxSteps)
        {
            return false;
        }

        for (int i = 0; i < from.Arguments.Length; i++)
        {
            Argument given = from.Arguments[i], wanted = to.Arguments[i];
            given = given with { IsReadonly = true, IsConst = given.IsConst || fromConst };
            wanted = wanted with { IsReadonly = true, IsConst = wanted.IsConst || toConst };
            if (given.Rule == ArgumentRule.Same
                ? given.IsNullable != wanted.IsNullable || given.IsConst != wanted.IsConst || given.Shape.Name != wanted.Shape.Name
                : !Converts(given, wanted, depth + 1))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a value of the first type is one of the second with the same registers.</summary>
    private bool Converts(Argument from, Argument to, int depth)
    {
        Shape source = from.Shape, target = to.Shape;
        if ((from.IsReadonly && !to.IsReadonly) || (to.IsConst && !from.IsConst) || (from.IsNullable != to.IsNullable && (from.IsNullable || source.Flags.HasFlag(ShapeFlags.Value))))
        {
            return false;
        }

        if (source.Names.Contains(target.Name) || (target.Flags.HasFlag(ShapeFlags.Any) && source.Flags.HasFlag(ShapeFlags.Reference)))
        {
            return true;
        }

        if (target.Arguments.Length > 0 && (to.IsReadonly || target.Flags.HasFlag(ShapeFlags.Always)))
        {
            // What is read through a view of a collection has it too.
            bool isCollection = to.IsReadonly && target.Head is "[]" or "List" or "Set" or "Map";
            foreach (Shape above in source.Generics)
            {
                if (isCollection ? ItemsConvert(above, target, from.IsConst, to.IsConst, depth) : ArgumentsConvert(above, target, depth))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
