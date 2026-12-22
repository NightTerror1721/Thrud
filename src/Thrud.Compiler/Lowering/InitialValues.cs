using System.Runtime.InteropServices;
using Thrud.Compiler.Binding;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Metadata;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Lowering;

/// <summary>
/// Puts in order what runs when modules are loaded: the initial values of their globals that are not constants, and
/// their static constructors. Each one goes after what it uses, itself or through the functions it calls, and
/// otherwise in the order of the file; an error says which depend on each other. Those of modules that import each
/// other are ordered together.
/// </summary>
/// <remarks>
/// The order is made as it will run: what a value uses is looked at when all that goes before it is known. So a call
/// of a function value counts only the functions of values made by then, and a virtual call only the overrides of
/// classes that have an object. Nothing is looked at in a module where every value is a constant.
/// </remarks>
/// <param name="hasReferences">Whether the modules use others compiled before, whose code is not known.</param>
internal sealed class InitialValues(List<Diagnostic> diagnostics, bool hasReferences = false)
{
    /// <summary>Something that runs once, when its module is loaded.</summary>
    private sealed class Item(ModuleSymbol module, SyntaxNode syntax, int position)
    {
        public ModuleSymbol Module { get; } = module;

        public SyntaxNode Syntax { get; } = syntax;

        /// <summary>Its place when nothing asks for another.</summary>
        public int Position { get; } = position;

        /// <summary>For an initial value: of which global.</summary>
        public GlobalSymbol? Global { get; init; }

        /// <summary>For a static constructor.</summary>
        public FunctionSymbol? Constructor { get; init; }

        /// <summary>For the static fields of a generic type of another module, together.</summary>
        public TypeInitializer? Shared { get; init; }

        /// <summary>The type of the static field or of the static constructor.</summary>
        public StructSymbol? Owner => Global?.Owner ?? Constructor?.Owner ?? Shared?.Type;

        public List<BoundStatement> Statements { get; init; } = [];

        public required Code Code { get; init; }

        public bool IsPlaced { get; set; }

        public bool IsActive { get; set; }

        /// <summary>While active: what was found to go before it, and how many of those were seen to.</summary>
        public Item[] Before { get; set; } = [];

        public int Seen { get; set; }

        /// <summary>The last pass that needed it.</summary>
        public int NeededIn { get; set; }

        /// <summary>It depends on itself, which was reported: nothing more waits for it.</summary>
        public bool IsBroken { get; set; }

        public string Name => Global is { } global ? NameOf(global)
            : Constructor is not null ? $"static constructor of {Owner!.Name}"
            : $"static fields of {Owner!.Name}";
    }

    /// <summary>What the code of a function, or of an item, uses; read from it when it is first reached.</summary>
    private sealed class Code(IReadOnlyList<BoundStatement> statements, FunctionSymbol? function, SourceText source)
    {
        /// <summary>Null once read.</summary>
        public IReadOnlyList<BoundStatement>? Statements { get; set; } = statements;

        public FunctionSymbol? Function { get; } = function;

        public SourceText Source { get; } = source;

        public List<(GlobalSymbol Global, SyntaxNode Syntax, bool IsRead)>? Globals { get; set; }

        /// <summary>The functions it calls, whose code is known.</summary>
        public List<Code>? Calls { get; set; }

        /// <summary>Its calls that can run one function or another.</summary>
        public List<OpenCall>? Open { get; set; }

        /// <summary>The functions it makes values of, each with the type of the value.</summary>
        public List<(Code Function, TypeSymbol Type)>? Taken { get; set; }

        /// <summary>The classes it makes objects of.</summary>
        public List<StructSymbol>? Made { get; set; }

        /// <summary>The functions it starts, which run on when something resumes them.</summary>
        public List<Code>? Started { get; set; }

        /// <summary>The last pass that reached it.</summary>
        public int Pass { get; set; }

        /// <summary>From where that pass did.</summary>
        public Code? From { get; set; }

        /// <summary>The last code read that calls it.</summary>
        public Code? Caller { get; set; }

        /// <summary>Whether it can reach a call that can run one function or another.</summary>
        public bool ReachesOpen { get; set; }

        /// <summary>Whether it has a call that can run code of a module not known.</summary>
        public bool RunsOthers { get; set; }

        /// <summary>All it can ever reach has its values: it is not gone through again.</summary>
        public bool IsDone { get; set; }

        /// <summary>The version of what is known in which all it can reach had its values; -1 for none.</summary>
        public int Clean { get; set; } = -1;
    }

    /// <summary>
    /// A call that can run one function or another: of a function value, by its type; of a method that others override or
    /// implement; or what resumes a coroutine, without either.
    /// </summary>
    private sealed class OpenCall
    {
        public TypeSymbol? Signature { get; init; }

        /// <summary>For a method: those it can run, each with the class that must have an object, or null.</summary>
        public List<(StructSymbol? Owner, Code Code)>? Methods { get; init; }

        /// <summary>A call of a function of a module compiled before that runs what it is given: any value, method or coroutine.</summary>
        public bool IsOfReference { get; init; }

        /// <summary>For a method: whether one of those it can run is such a function.</summary>
        public bool RunsReference { get; init; }

        /// <summary>For others: the functions of the values made so far, without those that are done.</summary>
        public List<Code> Known { get; } = [];

        /// <summary>How many of the values made so far were compared.</summary>
        public int Compared { get; set; }

        public int Pass { get; set; }

        public Code? From { get; set; }
    }

    private readonly Dictionary<FunctionSymbol, LoweredFunction> _bodies = [];
    private readonly List<List<LoweredFunction>> _unread = [];
    private readonly Dictionary<FunctionSymbol, Code?> _codes = [];

    private readonly Dictionary<TypeSymbol, OpenCall> _signatures = [];
    private readonly Dictionary<FunctionSymbol, OpenCall> _methods = [];
    private OpenCall? _resumed;

    /// <summary>The calls of functions of modules compiled before that run what they are given; null without such modules.</summary>
    private readonly OpenCall? _ofReference = hasReferences ? new OpenCall { IsOfReference = true, Methods = [] } : null;

    /// <summary>What was made by the items placed so far, in the order they run.</summary>
    private readonly List<(Code Function, TypeSymbol Type)> _taken = [];
    private readonly HashSet<(Code, TypeSymbol)> _takenOnce = [];
    private readonly HashSet<StructSymbol> _made = [];
    private readonly HashSet<Code> _started = [];

    /// <summary>The classes without objects whose methods some call would run.</summary>
    private readonly HashSet<StructSymbol> _awaited = [];

    /// <summary>What the item being looked at makes, which counts for the others once it is placed.</summary>
    private readonly List<(Code Function, TypeSymbol Type)> _newTaken = [];
    private readonly HashSet<(Code, TypeSymbol)> _newTakenOnce = [];
    private readonly HashSet<StructSymbol> _newMade = [];
    private readonly HashSet<Code> _newStarted = [];

    private readonly Dictionary<GlobalSymbol, Item> _providers = [];
    private readonly Dictionary<StructSymbol, Item> _constructors = [];

    private readonly Stack<Code> _pending = [];
    private readonly List<Code> _reached = [];
    private readonly List<OpenCall> _reachedCalls = [];
    private readonly List<(Item Item, Code Code, GlobalSymbol Global, SyntaxNode Syntax)> _needed = [];
    private readonly List<Item> _active = [];

    /// <summary>The errors given, since two modules can order the same static fields.</summary>
    private readonly HashSet<string> _reported = [];
    private int _pass;
    private int _version;

    /// <summary>While the static fields of one type are ordered: what the module gives to others is not known yet.</summary>
    private bool _isPartial;

    /// <summary>While an error is made: what was reported before is found too.</summary>
    private bool _isReporting;

    /// <summary>
    /// The initializers of modules that import each other, or of one alone; null for a module with nothing to run. When
    /// several have something, the first of them runs it all, with calls to parts in the others.
    /// </summary>
    public LoweredFunction?[] Order(IReadOnlyList<(ModuleSymbol Module, List<LoweredFunction> Functions)> group)
    {
        var initializers = new LoweredFunction?[group.Count];
        List<Item>? items = null;

        // All first: what is of a module can call what is of any other.
        foreach ((_, List<LoweredFunction> functions) in group)
        {
            _unread.Add(functions);
        }

        foreach ((ModuleSymbol module, List<LoweredFunction> functions) in group)
        {
            foreach (TypeInitializer shared in module.TypeInitializers)
            {
                OrderShared(shared, functions);
            }
        }

        foreach ((ModuleSymbol module, _) in group)
        {
            Collect(module, ref items);
        }

        if (items is null)
        {
            return initializers;
        }

        List<Item> ordered = Place(items);
        ModuleSymbol first = ordered[0].Module;
        var output = new List<BoundStatement>();
        var lasts = new Dictionary<ModuleSymbol, Item>(group.Count);
        foreach (Item item in ordered)
        {
            lasts[item.Module] = item;
        }

        int parts = 0;
        for (int i = 0; i < ordered.Count;)
        {
            ModuleSymbol module = ordered[i].Module;
            int end = i + 1;
            while (end < ordered.Count && ordered[end].Module == module)
            {
                end++;
            }

            if (module == first)
            {
                Write(output, i, end);
            }
            else
            {
                var statements = new List<BoundStatement>();
                Write(statements, i, end);
                SyntaxNode at = module.Tree.Root;
                statements.Add(new BoundReturn(at, null));
                var part = new FunctionSymbol("<init>", module.Tree.Source, default, null, isPublic: false) { ExportName = $"<init {++parts}>", ReturnType = TypeSymbol.Void };
                module.AddMember(part);
                group.First(g => g.Module == module).Functions.Add(new LoweredFunction(part, statements));
                output.Add(new BoundExpressionStatement(first.Tree.Root, BoundCall.Create(first.Tree.Root, part, [], [], null)));
            }

            i = end;
        }

        output.Add(new BoundReturn(lasts[first].Syntax, null));
        for (int i = 0; i < initializers.Length; i++)
        {
            if (group[i].Module == first)
            {
                initializers[i] = new LoweredFunction(null, output);
            }
        }

        return initializers;

        void Write(List<BoundStatement> statements, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                statements.AddRange(ordered[i].Statements);
            }

            Item last = ordered[end - 1];
            if (lasts[last.Module] == last)
            {
                SyntaxNode at = last.Syntax;
                foreach (GlobalSymbol ready in last.Module.Ready)
                {
                    statements.Add(new BoundExpressionStatement(at, new BoundAssignment(at, ready, new BoundLiteral(at, new ConstantValue(TypeSymbol.Bool, 1)), isInitialization: true)));
                }
            }
        }
    }

    /// <summary>What a module has to run, in the order of its file: the globals, then the static constructors.</summary>
    private void Collect(ModuleSymbol module, ref List<Item>? items)
    {
        Lowerer? lowerer = null;
        foreach (TypeInitializer shared in module.TypeInitializers)
        {
            // Of generic types of other modules, before anything of this one can use them.
            items ??= [];
            lowerer ??= Lowerer.ForInitialValues();
            SyntaxNode syntax = module.Tree.Root;
            List<BoundStatement> statements = [new BoundExpressionStatement(syntax, BoundCall.Create(syntax, shared.Function, [], [], null))];
            var item = new Item(module, syntax, items.Count) { Shared = shared, Statements = statements, Code = new Code(statements, null, module.Tree.Source) };
            items.Add(item);
            foreach (GlobalSymbol global in shared.Globals)
            {
                _providers.TryAdd(KeyOf(global), item);
            }

            if (shared.Constructor is not null)
            {
                _constructors.TryAdd(shared.Type, item);
            }
        }

        foreach (GlobalSymbol global in module.Globals)
        {
            if (global.Initializer is not { Constant: null } value)
            {
                continue;
            }

            items ??= [];
            lowerer ??= Lowerer.ForInitialValues();
            List<BoundStatement> statements = lowerer.InitialValue(global, value);
            var item = new Item(module, global.Syntax, items.Count) { Global = global, Statements = statements, Code = new Code(statements, null, global.Source!) };
            items.Add(item);
            _providers.Add(KeyOf(global), item);
        }

        foreach (FunctionSymbol constructor in module.StaticConstructors)
        {
            items ??= [];
            List<BoundStatement> statements = Lowerer.StaticConstructor(constructor);
            var item = new Item(module, constructor.Declaration!, items.Count) { Constructor = constructor, Statements = statements, Code = new Code(statements, null, constructor.Source!) };
            items.Add(item);
            _constructors.Add(constructor.Owner!, item);
        }
    }

    /// <summary>Orders the static fields of one generic type of another module among themselves: they get their values together.</summary>
    private void OrderShared(TypeInitializer shared, List<LoweredFunction> functions)
    {
        IReadOnlyList<BoundStatement> written = shared.Body.Statements;
        int count = shared.Globals.Count + (shared.Constructor is null ? 0 : 1);
        if (written.Count != count + 2)
        {
            throw new InvalidOperationException("The initializer of a type has a test, its values and a mark.");
        }

        var lowerer = Lowerer.ForInitialValues();
        var items = new List<Item>(count);
        foreach (GlobalSymbol global in shared.Globals)
        {
            var assignment = (BoundAssignment)((BoundExpressionStatement)written[items.Count + 1]).Expression;
            List<BoundStatement> statements = lowerer.InitialValue(global, assignment.Value);
            var item = new Item(global.Module!, assignment.Syntax, items.Count) { Global = global, Statements = statements, Code = new Code(statements, null, global.Source!) };
            items.Add(item);
            _providers[KeyOf(global)] = item;
        }

        Item? last = null;
        if (shared.Constructor is { } constructor)
        {
            List<BoundStatement> statements = Lowerer.StaticConstructor(constructor);
            last = new Item(items.Count > 0 ? items[0].Module : constructor.Code.Module!, constructor.Declaration!, items.Count) { Constructor = constructor, Statements = statements, Code = new Code(statements, null, constructor.Source!) };
            items.Add(last);
            _constructors[shared.Type] = last;
        }

        _isPartial = true;
        List<Item> ordered = Place(items);
        _isPartial = false;
        foreach (GlobalSymbol global in shared.Globals)
        {
            _providers.Remove(KeyOf(global));
        }

        _constructors.Remove(shared.Type);
        if (ordered.Select((item, i) => item.Position == i).All(same => same))
        {
            return;
        }

        var body = new BoundBlock(shared.Body.Syntax, [written[0], .. ordered.Select(o => written[o.Position + 1]), written[^1]]);
        int index = functions.FindIndex(f => f.Function == shared.Function);
        functions[index] = Flow.FlowAnalysis.Analyze(Lowerer.Lower(shared.Function, body), new DiagnosticBag(), shared.Function.Source!);
        _codes.Remove(shared.Function);
        _unread.Add([functions[index]]);
    }

    private static GlobalSymbol KeyOf(GlobalSymbol global) => global.Original ?? global;

    // The order.

    private List<Item> Place(List<Item> items)
    {
        var ordered = new List<Item>(items.Count);
        foreach (Item item in items)
        {
            Place(item, ordered);
        }

        return ordered;
    }

    /// <summary>Places an item after all that must go before it. Without recursion: each can need the next, as many as there are.</summary>
    private void Place(Item first, List<Item> ordered)
    {
        Begin(first);
        while (_active.Count > 0)
        {
            Item item = _active[^1];
            if (item.Seen < item.Before.Length)
            {
                Begin(item.Before[item.Seen++]);
            }
            else if (Look(item))
            {
                Keep();
                _active.RemoveAt(_active.Count - 1);
                item.IsActive = false;
                item.IsPlaced = true;
                ordered.Add(item);
            }
            else
            {
                // Placing one changes what is known, so the item is looked at again after them.
                item.Before = [.. _needed.Select(n => n.Item).OrderBy(i => i.Position)];
                item.Seen = 0;
            }
        }

        void Begin(Item item)
        {
            if (item.IsActive)
            {
                Report(item);
                item.IsBroken = true;
            }
            else if (!item.IsPlaced)
            {
                item.IsActive = true;
                _active.Add(item);
            }
        }
    }

    /// <summary>
    /// Finds what the item uses that has no value yet; false if there is something, in <see cref="_needed"/>. Code from
    /// which nothing more was needed is not gone through again, unless the item makes values or objects that change
    /// what its calls can run.
    /// </summary>
    private bool Look(Item item)
    {
        bool isExempt = Reach(item, skipsClean: true);
        if (ChangesOthers())
        {
            isExempt = Reach(item, skipsClean: false);
        }

        if (_needed.Count > 0)
        {
            return false;
        }

        bool isComplete = !isExempt && !_isPartial;
        if (isComplete)
        {
            FindDone();
        }

        // What it makes is known from here on: code that can run some of it has to be gone through again.
        if (ChangesKnown())
        {
            _version++;
        }

        if (isComplete)
        {
            foreach (Code code in _reached)
            {
                code.Clean = _version;
            }
        }

        return true;
    }

    /// <summary>In the code of a pass that needed nothing: what reaches no open call will never need anything.</summary>
    private void FindDone()
    {
        for (bool changed = true; changed;)
        {
            changed = false;
            for (int i = _reached.Count - 1; i >= 0; i--)
            {
                Code code = _reached[i];
                if (!code.ReachesOpen && (code.Open is not null || code.Calls?.Exists(c => c.ReachesOpen) == true))
                {
                    code.ReachesOpen = changed = true;
                }
            }
        }

        foreach (Code code in _reached)
        {
            code.IsDone = !code.ReachesOpen;
        }
    }

    /// <returns>Whether some use counted for less because the item is of the same type.</returns>
    private bool Reach(Item item, bool skipsClean)
    {
        _pass++;
        _reached.Clear();
        _reachedCalls.Clear();
        _needed.Clear();
        _newTaken.Clear();
        _newTakenOnce.Clear();
        _newMade.Clear();
        _newStarted.Clear();
        bool isExempt = false;
        Add(item.Code, null);
        while (_pending.TryPop(out Code? code))
        {
            Visit(code);
            if (_pending.Count == 0)
            {
                // What was made on the way may be what an earlier call runs.
                foreach (OpenCall call in _reachedCalls)
                {
                    AddKnown(call);
                }
            }
        }

        return isExempt;

        void Add(Code code, Code? from)
        {
            if (code.Pass != _pass && !code.IsDone && !(skipsClean && code.Clean == _version))
            {
                code.Pass = _pass;
                code.From = from;
                _reached.Add(code);
                _pending.Push(code);
            }
        }

        void Visit(Code code)
        {
            Read(code);
            foreach ((GlobalSymbol global, SyntaxNode syntax, bool isRead) in CollectionsMarshal.AsSpan(code.Globals))
            {
                if (_providers.TryGetValue(global, out Item? provider) && (provider != item || (isRead && item.Shared is null)))
                {
                    Need(provider, code, global, syntax);
                }

                if (global.Owner is { } owner && _constructors.TryGetValue(owner, out Item? constructor) && constructor != item && !constructor.IsPlaced)
                {
                    if (item.Owner == owner)
                    {
                        // The values of a type go before its static constructor, whatever they use. Others that reach the
                        // same function do need it; the code of the item itself is only of the item.
                        isExempt |= code.Function is not null;
                    }
                    else
                    {
                        Need(constructor, code, global, syntax);
                    }
                }
            }

            foreach ((Code function, TypeSymbol type) in CollectionsMarshal.AsSpan(code.Taken))
            {
                if (!function.IsDone && !_takenOnce.Contains((function, type)) && _newTakenOnce.Add((function, type)))
                {
                    _newTaken.Add((function, type));
                }
            }

            foreach (StructSymbol type in CollectionsMarshal.AsSpan(code.Made))
            {
                for (StructSymbol? made = type; made is not null && !_made.Contains(made) && _newMade.Add(made); made = made.Parent)
                {
                }
            }

            foreach (Code started in CollectionsMarshal.AsSpan(code.Started))
            {
                if (!started.IsDone && !_started.Contains(started))
                {
                    _newStarted.Add(started);
                }
            }

            foreach (Code called in CollectionsMarshal.AsSpan(code.Calls))
            {
                Add(called, code);
            }

            foreach (OpenCall call in CollectionsMarshal.AsSpan(code.Open))
            {
                if (call.Pass != _pass)
                {
                    call.Pass = _pass;
                    call.From = code;
                    _reachedCalls.Add(call);
                    AddKnown(call);
                }
            }
        }

        void AddKnown(OpenCall call)
        {
            if (call.Methods is { } methods)
            {
                foreach ((StructSymbol? owner, Code code) in methods)
                {
                    if (owner is null || _made.Contains(owner) || _newMade.Contains(owner))
                    {
                        Add(code, call.From);
                    }
                    else
                    {
                        _awaited.Add(owner);
                    }
                }

                if (!call.IsOfReference)
                {
                    return;
                }
            }

            Compare(call);
            call.Known.RemoveAll(k => k.IsDone);
            foreach (Code known in call.Known)
            {
                Add(known, call.From);
            }

            if (call.Signature is null)
            {
                foreach (Code started in _newStarted)
                {
                    Add(started, call.From);
                }

                if (!call.IsOfReference)
                {
                    return;
                }
            }

            foreach ((Code function, TypeSymbol type) in _newTaken)
            {
                if (call.Signature is null || Fits(type, call.Signature))
                {
                    Add(function, call.From);
                }
            }
        }

        void Need(Item other, Code code, GlobalSymbol global, SyntaxNode syntax)
        {
            if (!other.IsPlaced && (_isReporting || !other.IsBroken) && other.NeededIn != _pass)
            {
                other.NeededIn = _pass;
                _needed.Add((other, code, global, syntax));
            }
        }
    }

    /// <summary>Compares a call of a function value with the values made since it last was.</summary>
    private void Compare(OpenCall call)
    {
        for (; (call.Signature is not null || call.IsOfReference) && call.Compared < _taken.Count; call.Compared++)
        {
            (Code function, TypeSymbol type) = _taken[call.Compared];
            if (call.Signature is null || Fits(type, call.Signature))
            {
                call.Known.Add(function);
            }
        }
    }

    private static bool Fits(TypeSymbol value, TypeSymbol called) => value.IsSameAs(called) || Binder.ConvertsAsFunction(value, called);

    /// <summary>Whether what the item makes can change what runs in code that this pass did not go through.</summary>
    private bool ChangesOthers() => Changes(call => call.Pass != _pass);

    /// <summary>Whether what the item makes can change what runs in any code.</summary>
    private bool ChangesKnown() => Changes(_ => true);

    private bool Changes(Predicate<OpenCall> counts)
    {
        if (_ofReference is { } outside && counts(outside)
            && (_newStarted.Any(s => !s.IsDone) || _newTaken.Exists(t => !t.Function.IsDone) || outside.Methods!.Exists(m => m.Owner is { } owner && !m.Code.IsDone && _newMade.Contains(owner))))
        {
            return true;
        }

        if (_resumed is { } resumed && counts(resumed) && _newStarted.Any(s => !s.IsDone))
        {
            return true;
        }

        if (_newMade.Count > 0 && _awaited.Overlaps(_newMade))
        {
            foreach (OpenCall call in _methods.Values)
            {
                if (counts(call) && call.Methods!.Exists(m => m.Owner is { } owner && !m.Code.IsDone && _newMade.Contains(owner)))
                {
                    return true;
                }
            }
        }

        if (_newTaken.Count > 0)
        {
            foreach (OpenCall call in _signatures.Values)
            {
                if (counts(call) && _newTaken.Exists(t => !t.Function.IsDone && Fits(t.Type, call.Signature!)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>What the item just looked at makes exists for those that go after it.</summary>
    private void Keep()
    {
        foreach ((Code Function, TypeSymbol Type) taken in _newTaken)
        {
            if (!taken.Function.IsDone)
            {
                _takenOnce.Add(taken);
                _taken.Add(taken);
            }
        }

        _made.UnionWith(_newMade);
        foreach (Code started in _newStarted)
        {
            if (!started.IsDone && _started.Add(started))
            {
                Resumed.Known.Add(started);
                _ofReference?.Known.Add(started);
            }
        }
    }

    private OpenCall Resumed => _resumed ??= new OpenCall();

    // The error.

    /// <summary>How much of a chain an error says; the middle of a longer one is left out.</summary>
    private const int LongestChain = 24;

    /// <summary>Says how an item that is being placed needs itself: through those placed for it, and the functions in between.</summary>
    private void Report(Item item)
    {
        int start = _active.IndexOf(item);
        var chain = new List<string> { item.Name };
        var related = new List<RelatedLocation>();
        _isReporting = true;
        for (int i = start; i < _active.Count; i++)
        {
            Item next = i + 1 < _active.Count ? _active[i + 1] : item;
            Reach(_active[i], skipsClean: false);
            (_, Code code, GlobalSymbol global, SyntaxNode syntax) = _needed.Find(n => n.Item == next);
            int at = chain.Count;
            for (Code? step = code; step is not null; step = step.From)
            {
                if (step.Function is { } function && function != _active[i].Constructor && function != _active[i].Shared?.Function)
                {
                    chain.Insert(at, NameOf(function));
                }
            }

            string name = NameOf(global);
            chain.Add(name);
            if (next.Name != name)
            {
                chain.Add(next.Name);
            }

            related.Add(new RelatedLocation(code.Source, syntax.Span, $"'{name}' is used here"));
        }

        _isReporting = false;
        if (chain.Count > LongestChain)
        {
            int left = LongestChain / 2;
            chain.RemoveRange(left, chain.Count - LongestChain);
            chain.Insert(left, "…");
            related.RemoveRange(Math.Min(related.Count, LongestChain), Math.Max(0, related.Count - LongestChain));
        }

        string text = string.Join(" → ", chain);
        if (!_reported.Add(text))
        {
            return;
        }

        (SourceText source, TextSpan span) = item.Global is { } own ? (own.Source!, own.Location)
            : item.Constructor is { } constructor ? (constructor.Source!, constructor.Location)
            : (item.Shared!.Type.Source!, item.Shared.Type.Location);
        diagnostics.Add(new Diagnostic(Codes.InitialValueCycle, source, span, [text], [.. related]));
    }

    private static string NameOf(GlobalSymbol global) => global.Owner is { } owner ? $"{owner.Name}.{global.Name}" : global.Name;

    private static string NameOf(FunctionSymbol function)
    {
        if (function.Name.StartsWith('<'))
        {
            // Made by the compiler: a lambda, or the function of a value of a named one.
            int of = function.Name.IndexOf(" of ", StringComparison.Ordinal);
            return of < 0 ? "a lambda" : function.Name[(of + 4)..^1] + "()";
        }

        string owner = function.Owner is { } type ? type.Name + "." : "";
        return function.Property is { } property ? owner + (property.IsIndexer ? "this[…]" : property.Name)
            : function.FunctionKind == FunctionKind.Constructor ? $"{function.Owner!.Name}()"
            : $"{owner}{function.Name}()";
    }

    // The code.

    /// <summary>The code of a function; null when it has none here: of the runtime or of the host, or without a body.</summary>
    private Code? CodeOf(FunctionSymbol function)
    {
        if (_codes.TryGetValue(function, out Code? code))
        {
            return code;
        }

        if (_unread.Count > 0)
        {
            // It can ask for this one.
            ReadBodies();
            return CodeOf(function);
        }

        code = _bodies.TryGetValue(function, out LoweredFunction? body) ? new Code(body.Statements, function, function.Source!) : null;
        _codes.Add(function, code);
        return code;
    }

    private void ReadBodies()
    {
        List<LoweredFunction>[] unread = [.. _unread];
        _unread.Clear();
        foreach (List<LoweredFunction> functions in unread)
        {
            _bodies.EnsureCapacity(_bodies.Count + functions.Count);
            foreach (LoweredFunction lowered in functions)
            {
                _bodies[lowered.Function!] = lowered;
            }
        }

        if (_ofReference is not null)
        {
            AddMethods(unread);
        }
    }

    /// <summary>The methods that code of a module compiled before can call without knowing them.</summary>
    private void AddMethods(List<LoweredFunction>[] functions)
    {
        foreach (LoweredFunction lowered in functions.SelectMany(f => f))
        {
            if (lowered.Function is { FunctionKind: FunctionKind.Method, Owner: { } owner } method && (method.IsVirtual || method.IsEquality || owner.Boxed is not null || owner.AllInterfaces.Count > 0))
            {
                _ofReference!.Methods!.Add((owner is { IsClass: true, IsInterface: false } ? owner : null, CodeOf(method)!));
            }
        }
    }

    /// <summary>
    /// The functions of all the modules that can run code of others not known yet: they call a function value, a method
    /// that a class of another module can override, or something that does. After <see cref="Order"/>.
    /// </summary>
    public HashSet<FunctionSymbol> FindRunOthers()
    {
        ReadBodies();
        var callers = new Dictionary<Code, List<Code>>();
        var pending = new Stack<Code>();
        var found = new HashSet<FunctionSymbol>();
        foreach (FunctionSymbol function in _bodies.Keys)
        {
            Code code = CodeOf(function)!;
            Read(code);
            foreach (Code called in code.Calls ?? [])
            {
                if (!callers.TryGetValue(called, out List<Code>? known))
                {
                    callers.Add(called, known = []);
                }

                known.Add(code);
            }

            if (code.RunsOthers && found.Add(function))
            {
                pending.Push(code);
            }
        }

        while (pending.TryPop(out Code? code))
        {
            foreach (Code caller in callers.GetValueOrDefault(code) ?? [])
            {
                if (found.Add(caller.Function!))
                {
                    pending.Push(caller);
                }
            }
        }

        return found;
    }

    private void Read(Code code)
    {
        if (code.Statements is not { } statements)
        {
            return;
        }

        code.Statements = null;
        var reader = new Reader(this, code);
        foreach (BoundStatement statement in statements)
        {
            reader.Read(statement);
        }
    }

    /// <summary>Finds what a piece of lowered code uses.</summary>
    private struct Reader(InitialValues owner, Code code)
    {
        /// <summary>The coroutines that this code starts and keeps in a local: resuming them runs no others.</summary>
        private List<VariableSymbol>? _own;

        public void Read(BoundStatement statement)
        {
            switch (statement)
            {
                case BoundExpressionStatement s:
                    Visit(s.Expression);
                    break;
                case BoundLocalDeclaration { Initializer: { } initializer } declaration:
                    if (initializer is BoundStart && !declaration.Local.IsMutable)
                    {
                        (_own ??= []).Add(declaration.Local);
                    }

                    Visit(initializer);
                    break;
                case BoundReturn { Value: { } value }:
                    Visit(value);
                    break;
                case BoundConditionalGoto jump:
                    Visit(jump.Condition);
                    break;
                case BoundSwitch table:
                    Visit(table.Index);
                    break;
                case BoundYield { Value: { } value }:
                    Visit(value);
                    break;
                case BoundThrow thrown:
                    Visit(thrown.Exception);
                    break;
            }
        }

        private void Visit(IReadOnlyList<BoundExpression> expressions)
        {
            for (int i = 0; i < expressions.Count; i++)
            {
                Visit(expressions[i]);
            }
        }

        private void Visit(BoundExpression? expression)
        {
            switch (expression)
            {
                case BoundVariableExpression { Variable: GlobalSymbol global }:
                    Use(global, expression.Syntax, isRead: true);
                    break;
                case BoundAssignment assignment:
                    Visit(assignment.Value);
                    if (assignment.Variable is GlobalSymbol assigned)
                    {
                        Use(assigned, assignment.Syntax, isRead: false);
                    }
                    else if (assignment.Variable is null)
                    {
                        Visit(assignment.Target);
                    }

                    break;
                case BoundCall call:
                    Visit(call.Receiver);
                    Visit(call.Arguments);
                    Call(call);
                    break;
                case BoundStart start:
                    Visit(start.Call);
                    if (owner.CodeOf(start.Call.Function) is { } started)
                    {
                        (code.Started ??= []).Add(started);
                    }

                    break;
                case BoundResume resume:
                    Visit(resume.Generator);
                    if (resume.Generator is not BoundVariableExpression { Variable: var kept } || _own?.Contains(kept) != true)
                    {
                        AddOpen(owner.Resumed);
                    }

                    break;
                case BoundAggregate aggregate:
                    if (aggregate.Parts is [BoundFunctionPointer pointer, var environment] && aggregate.Type.IsFunctionValue)
                    {
                        if (owner.CodeOf(pointer.Function) is { } taken)
                        {
                            (code.Taken ??= []).Add((taken, aggregate.Type.NonNull));
                            if (pointer.Function.IsCoroutine)
                            {
                                // Whoever starts it does it through the value.
                                (code.Started ??= []).Add(taken);
                            }
                        }

                        Visit(environment);
                        break;
                    }

                    Visit(aggregate.Parts);
                    break;
                case BoundFunctionPointer alone:
                    // Not as a value of a known type: as if it were called.
                    AddCall(alone.Function);
                    break;
                case BoundUnary unary:
                    Visit(unary.Operand);
                    break;
                case BoundBinary binary:
                    Visit(binary.Left);
                    Visit(binary.Right);
                    break;
                case BoundConversion conversion:
                    Visit(conversion.Operand);
                    break;
                case BoundTypeTest test:
                    Visit(test.Operand);
                    break;
                case BoundFieldAccess access:
                    Visit(access.Receiver);
                    break;
                case BoundElementAccess element:
                    Visit(element.Array);
                    Visit(element.Index);
                    break;
                case BoundArrayLength length:
                    Visit(length.Array);
                    break;
                case BoundCheckedIndex check:
                    Visit(check.Index);
                    Visit(check.Count);
                    break;
                case BoundNextChar next:
                    Visit(next.Text);
                    break;
                case BoundNewArray array:
                    Visit(array.Length);
                    Visit(array.Fill);
                    Visit(array.Generator);
                    break;
                case BoundSequence sequence:
                    Visit(sequence.SideEffects);
                    Visit(sequence.Value);
                    break;
                case BoundReference reference:
                    Visit(reference.Place);
                    Visit(reference.Value);
                    break;
                case BoundYielded yielded:
                    Visit(yielded.Address);
                    break;
                case BoundDeconstruction deconstruction:
                    Visit(deconstruction.Value);
                    Assign(deconstruction.Target);
                    break;
            }
        }

        private void Assign(BoundTupleTarget targets)
        {
            foreach (BoundExpression? target in targets.Elements)
            {
                switch (target)
                {
                    case BoundTupleTarget nested:
                        Assign(nested);
                        break;
                    case BoundVariableExpression { Variable: GlobalSymbol global }:
                        Use(global, target.Syntax, isRead: false);
                        break;
                    default:
                        Visit(target);
                        break;
                }
            }
        }

        private void Use(GlobalSymbol global, SyntaxNode syntax, bool isRead)
        {
            code.Globals ??= [];
            global = KeyOf(global);

            // Only the last ones: one that is there twice is only looked at twice.
            for (int i = code.Globals.Count - 1; i >= Math.Max(0, code.Globals.Count - 16); i--)
            {
                if (code.Globals[i].Global == global && (code.Globals[i].IsRead || !isRead))
                {
                    return;
                }
            }

            code.Globals.Add((global, syntax, isRead));
        }

        private void Call(BoundCall call)
        {
            FunctionSymbol function = call.Function;
            if (call.IsConstruction)
            {
                (code.Made ??= []).Add(function.Owner!);
            }

            switch (function.FunctionKind)
            {
                case FunctionKind.Value:
                    AddOpen(owner.CallOf(call.Receiver!.Type.NonNull));
                    return;
                case FunctionKind.Intrinsic or FunctionKind.Extern:
                    foreach (BoundExpression argument in call.Arguments)
                    {
                        if (argument.Type.IsFunctionValue)
                        {
                            // It may call what it gets.
                            AddOpen(owner.CallOf(argument.Type.NonNull));
                        }
                    }

                    return;
            }

            if (call is not BoundDirectCall)
            {
                if (function.Dispatched is not null)
                {
                    OpenCall open = owner.CallOf(function);
                    AddOpen(open);
                    if (open.RunsReference)
                    {
                        AddOpen(owner._ofReference!);
                    }

                    return;
                }

                code.RunsOthers |= function.NeedsDispatch;
            }

            AddCall(function);
        }

        private void AddCall(FunctionSymbol function)
        {
            if (owner.CodeOf(function) is { } called)
            {
                if (called.Caller != code)
                {
                    called.Caller = code;
                    (code.Calls ??= []).Add(called);
                }
            }
            else if (RunsOthers(function))
            {
                AddOpen(owner._ofReference!);
            }
        }

        private void AddOpen(OpenCall call)
        {
            code.RunsOthers = true;
            if (code.Open?.Contains(call) != true)
            {
                (code.Open ??= []).Add(call);
            }
        }
    }

    /// <summary>Whether a function is of a module compiled before, and runs what it is given.</summary>
    private static bool RunsOthers(FunctionSymbol function) =>
        function.Code.Module?.Reference is { } reference && reference.RunsOthers(Declarations.NameOf(function.Code));

    private OpenCall CallOf(TypeSymbol signature)
    {
        if (!_signatures.TryGetValue(signature, out OpenCall? call))
        {
            call = new OpenCall { Signature = signature };
            _signatures.Add(signature, call);
        }

        return call;
    }

    /// <summary>A call of a method: itself, and through their own overrides and implementations, all that it may run.</summary>
    private OpenCall CallOf(FunctionSymbol method)
    {
        if (_methods.TryGetValue(method, out OpenCall? call))
        {
            return call;
        }

        var methods = new List<(StructSymbol?, Code)>();
        var seen = new HashSet<FunctionSymbol>();
        bool runsReference = false;
        Add(method);
        call = new OpenCall { Methods = methods, RunsReference = runsReference };
        _methods.Add(method, call);
        return call;

        void Add(FunctionSymbol target)
        {
            if (!seen.Add(target))
            {
                return;
            }

            if (CodeOf(target) is { } code)
            {
                // A struct or an enum can be anywhere, and a default method of an interface is of any class.
                methods.Add((target.Owner is { IsClass: true, IsInterface: false, StandardName: null } owner ? owner : null, code));
            }
            else
            {
                runsReference |= RunsOthers(target);
            }

            foreach (FunctionSymbol other in target.Dispatched ?? [])
            {
                Add(other);
            }
        }
    }
}
