using Thrud.Compiler.Binding;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Symbols;

/// <summary>A module: one file, with the symbols it declares.</summary>
public sealed class ModuleSymbol(string name, SyntaxTree tree, TypePool? types = null)
{
    private readonly Dictionary<string, List<Symbol>> _members = new(StringComparer.Ordinal);

    public string Name { get; } = name;

    public SyntaxTree Tree { get; } = tree;

    public List<FunctionSymbol> Functions { get; } = [];

    /// <summary>The <c>extern</c> functions, which the host has: they are no functions of the module file.</summary>
    public List<FunctionSymbol> Externs { get; } = [];

    /// <summary>The generic functions as declared, which are no functions of the module file: their instances are.</summary>
    public List<FunctionSymbol> Generics { get; } = [];

    public List<GlobalSymbol> Globals { get; } = [];

    /// <summary>The static constructors of its types, in order: the initializer calls them after giving the globals their values.</summary>
    public List<FunctionSymbol> StaticConstructors { get; } = [];

    public List<ConstantSymbol> Constants { get; } = [];

    public List<StructSymbol> Structs { get; } = [];

    /// <summary>The tuple, function and event types of the compilation, shared by its modules.</summary>
    public TypePool Types { get; } = types ?? new TypePool();

    /// <inheritdoc cref="TypePool.TupleType"/>
    public TypeSymbol TupleType(TypeSymbol[] elements, string?[] names) => Types.TupleType(elements, names);

    /// <inheritdoc cref="TypePool.FunctionType"/>
    public TypeSymbol FunctionType(TypeSymbol[] parameters, RefKind[] kinds, TypeSymbol result, FunctionSort sort = FunctionSort.Function) =>
        Types.FunctionType(parameters, kinds, result, sort);

    /// <inheritdoc cref="TypePool.EventType"/>
    public TypeSymbol EventType(TypeSymbol handler, IReadOnlyList<string?> names) => Types.EventType(handler, names);

    private List<StructSymbol>? _closures;

    /// <summary>
    /// The class of the environments of closures that keep these values: one field for each, in order. Closures
    /// that keep the same types share it, so a module has few such classes however many lambdas it has.
    /// </summary>
    internal StructSymbol ClosureClass(IReadOnlyList<CaptureSlot> slots)
    {
        _closures ??= [];
        foreach (StructSymbol known in _closures)
        {
            if (Fits(known))
            {
                return known;
            }
        }

        var name = new System.Text.StringBuilder("<closure");
        var fields = new (string, TypeSymbol, bool)[slots.Count];
        for (int i = 0; i < fields.Length; i++)
        {
            fields[i] = ($"v{i}", slots[i].Type, slots[i].IsWeak);
            name.Append(i == 0 ? " " : ", ").Append(slots[i].IsWeak ? "weak " : "").Append(slots[i].Type.Name);
        }

        // The name is for listings only: two types of different modules may share theirs.
        StructSymbol made = StructSymbol.MakeHidden(name.Append(' ').Append(_closures.Count).Append('>').ToString(), fields, isOfModule: true);
        _closures.Add(made);
        return made;

        bool Fits(StructSymbol known)
        {
            if (known.Fields.Count != slots.Count)
            {
                return false;
            }

            for (int i = 0; i < slots.Count; i++)
            {
                if (known.Fields[i].IsWeak != slots[i].IsWeak || !known.Fields[i].Type.IsSameAs(slots[i].Type))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private Dictionary<TypeSymbol, StructSymbol>? _boxes;

    /// <summary>The class of the objects that shared <c>var</c>s of this type live in: one field, <c>value</c>.</summary>
    internal StructSymbol BoxOf(TypeSymbol type)
    {
        _boxes ??= [];
        if (!_boxes.TryGetValue(type, out StructSymbol? box))
        {
            box = StructSymbol.MakeHidden($"<var {type.Name}>", [("value", type, false)], isOfModule: true);
            _boxes.Add(type, box);
        }

        return box;
    }

    private Dictionary<TypeSymbol, StructSymbol>? _valueBoxes;

    /// <summary>
    /// The class of the objects that hold a value of this type as <c>any</c> or as an interface. The names of the
    /// elements of a tuple are not part of its type, so they are not of the object either.
    /// </summary>
    internal StructSymbol BoxFor(TypeSymbol type)
    {
        if (type.Struct is { } structure && structure.Definition.Module is var home && (home is null || home == this))
        {
            return structure.Box;
        }

        // For a type of another module, one of its own: each module file has the methods of the boxes it makes.
        type = type.Struct is null ? WithoutNames(type.Named) : type;
        _valueBoxes ??= [];
        if (!_valueBoxes.TryGetValue(type, out StructSymbol? box))
        {
            box = StructSymbol.MakeBox(type.Name, type, type.Struct?.Interfaces ?? []);
            _valueBoxes.Add(type, box);
        }

        return box;
    }

    private TypeSymbol WithoutNames(TypeSymbol type) =>
        type.IsTuple ? TupleType([.. type.Elements.Select(WithoutNames)], new string?[type.Elements.Count])
        : type.IsFixedArray ? WithoutNames(type.ElementType!).FixedArrayOf(type.FixedLength)
        : type.IsValueNullable ? WithoutNames(type.Underlying!).Nullable
        : type;

    /// <summary>How many lambdas the module has made so far, which names the next one.</summary>
    internal int LambdaCount { get; set; }

    /// <summary>A method, a constructor or a static function of a struct: a function of the module that is found through its struct.</summary>
    internal void AddMember(FunctionSymbol function)
    {
        if (function.IsGenericDefinition)
        {
            Generics.Add(function);
            return;
        }

        function.Module = this;
        if (function.FunctionKind == FunctionKind.Extern)
        {
            Externs.Add(function);
            return;
        }

        function.Index = Functions.Count;
        Functions.Add(function);
    }

    private Dictionary<FunctionSymbol, FunctionSymbol>? _copies;

    /// <summary>
    /// The function that has in this module the code of a generic one with its arguments: with several scripts, each
    /// module file has the code it uses, whatever others have. The symbol itself is that of the first one.
    /// </summary>
    internal FunctionSymbol Claim(FunctionSymbol function)
    {
        GenericFunction generic = function.Generic!;
        if (!HasOthers || generic.Home == this)
        {
            return function;
        }

        if (generic.Home is null)
        {
            generic.Home = this;
            return function;
        }

        _copies ??= [];
        if (!_copies.TryGetValue(function, out FunctionSymbol? copy))
        {
            copy = function.Copy(this);
            _copies.Add(function, copy);
        }

        return copy;
    }

    /// <summary>The function that runs in this module for one that types and calls name: its own copy, if it has one.</summary>
    internal FunctionSymbol Own(FunctionSymbol function) => _copies is null ? function : _copies.GetValueOrDefault(function, function);

    /// <summary>Notes the function of this module for one that a type of several has from another.</summary>
    internal void AddCopy(FunctionSymbol function, FunctionSymbol own) => (_copies ??= []).TryAdd(function, own);

    private HashSet<StructSymbol>? _live;

    /// <summary>Whether this module makes objects of a generic class, and so has its virtual methods.</summary>
    internal bool IsLive(StructSymbol type) => HasOthers ? _live?.Contains(type) == true : type.Generic!.IsLive;

    /// <summary>Notes it; false when it was known.</summary>
    internal bool AddLive(StructSymbol type)
    {
        if (HasOthers)
        {
            return (_live ??= []).Add(type);
        }

        bool isNew = !type.Generic!.IsLive;
        type.Generic.IsLive = true;
        return isNew;
    }

    /// <summary>
    /// The functions that give the static fields of generic types of other modules their values, unless a module loaded
    /// before did.
    /// </summary>
    internal List<TypeInitializer> TypeInitializers => field ??= [];

    /// <summary>For the generic types of this module, what says that their static fields have their values: the initializer sets them last.</summary>
    internal List<GlobalSymbol> Ready => field ??= [];

    private Dictionary<string, Import>? _imports;

    /// <summary>The imports that name something, by the name they give it.</summary>
    internal IReadOnlyCollection<Import> Imports => _imports is null ? [] : _imports.Values;

    /// <summary>Whether an import gives a name to a whole module.</summary>
    internal bool HasModuleNames { get; private set; }

    /// <summary>Notes a symbol of another module that this one uses, which can be the name of one more.</summary>
    internal void UseFrom(Symbol symbol) => HasModuleNames |= symbol is ModuleNameSymbol;

    /// <summary>
    /// What the module offers to those that import it with this name: its own symbols that are not private, else
    /// what it imports with <c>public import</c>.
    /// </summary>
    /// <param name="isHidden">Whether it has the name but keeps it for itself.</param>
    /// <param name="toHost">Whether who asks is a module of the host: it sees what is internal in the others.</param>
    internal IReadOnlyList<Symbol> Offered(string name, bool toHost, out bool isHidden)
    {
        isHidden = false;
        if (_members.TryGetValue(name, out List<Symbol>? own))
        {
            IReadOnlyList<Symbol> offered = own.TrueForAll(s => IsOffered(s, toHost)) ? own : own.FindAll(s => IsOffered(s, toHost));
            isHidden = offered.Count == 0;
            return offered;
        }

        if (_imports?.TryGetValue(name, out Import? import) == true)
        {
            isHidden = !import.IsPublic;
            IReadOnlyList<Symbol> passed = import.IsPublic ? import.Resolve() : [];
            if (passed.Count > 0 && IsHost && !toHost && import.From is { } from)
            {
                // One of the host cannot pass on to scripts what is internal in another.
                passed = from.Module.Offered(from.Name.ValueText, toHost: false, out isHidden);
            }

            return passed;
        }

        return [];
    }

    private bool IsOffered(Symbol symbol, bool toHost)
    {
        if (IsDeclarations && !toHost)
        {
            // Its extern functions, and its public types and constants.
            return (symbol is FunctionSymbol { FunctionKind: FunctionKind.Extern } && !Has(symbol, SyntaxKind.PrivateKeyword) && !Has(symbol, SyntaxKind.InternalKeyword)) || symbol is StructSymbol { IsPublic: true } || (symbol is ConstantSymbol && Has(symbol, SyntaxKind.PublicKeyword));
        }

        return !Has(symbol, SyntaxKind.PrivateKeyword) && symbol is not StructSymbol { IsOfLibrary: true };

        static bool Has(Symbol symbol, SyntaxKind modifier)
        {
            DeclarationSyntax? declaration = symbol switch
            {
                FunctionSymbol function => function.Declaration,
                GlobalSymbol global => global.Declaration,
                ConstantSymbol constant => constant.Declaration,
                StructSymbol structure => structure.Declaration,
                EventSymbol raised => raised.Declaration,
                _ => null,
            };
            return declaration?.Modifiers.Items.Any(m => m.Kind == modifier) == true;
        }
    }

    /// <summary>The file it comes from, for a module compiled before: it has no code here, and emits no file.</summary>
    internal ModuleReference? Reference { get; init; }

    /// <summary>Whether its file has metadata, which others can be compiled against.</summary>
    internal bool HasMetadata { get; init; }

    /// <summary>A module of the host: it can declare <c>extern</c> functions.</summary>
    public bool IsHost { get; init; }

    /// <summary>One of the host without code, which emits no file: see <see cref="HostModules.HasCode"/>.</summary>
    internal bool IsDeclarations { get; init; }

    /// <summary>The package it is of, in the compilation of one.</summary>
    internal string PackageIn(string? package) => IsHost ? HostModules.Package : package ?? "";

    /// <summary>
    /// The symbols with this name: several functions, or one global or constant; its own, else imported ones,
    /// else a class of <c>std</c>.
    /// </summary>
    public IReadOnlyList<Symbol> Lookup(string name)
    {
        if (_members.TryGetValue(name, out List<Symbol>? found))
        {
            return found;
        }

        if (_imports?.TryGetValue(name, out Import? import) == true)
        {
            import.IsUsed = true;
            return import.Symbols ?? [];
        }

        return StandardClasses.IsStandard(name) ? [Standard(name)!]
            : name == "Closeable" && Closeable is { } closeable ? [closeable]
            : name == "Comparable" && Comparable is { } comparable ? [comparable]
            : name == "Attribute" && Types.Attribute is { } attribute ? [attribute]
            : [];
    }

    /// <summary>The attributes that its file keeps.</summary>
    internal List<KeptAttribute> Attributes { get; } = [];

    /// <summary>With reflection, the types whose members the file says.</summary>
    internal List<TypeSymbol> Reflected { get; } = [];

    /// <summary>The types that its code gives with <c>typeof</c>, whose names the file has even if nothing makes them.</summary>
    internal List<TypeSymbol> Named { get; } = [];

    /// <summary>With reflection, from where a member of one of them can be used; null for a file without it.</summary>
    internal Func<Symbol, StructSymbol, Thrud.Runtime.Bytecode.ReflectedVisibility>? LevelOf { get; set; }

    /// <summary>Whether it is compiled with other scripts, which can use its types and give it theirs.</summary>
    internal bool HasOthers => Types.HasOthers;

    /// <summary>A class of <c>std</c>, made the first time a module names it; null for a name that is none.</summary>
    internal StructSymbol? Standard(string name)
    {
        if (!StandardClasses.IsStandard(name))
        {
            return null;
        }

        if (!Types.Standard.TryGetValue(name, out StructSymbol? made))
        {
            made = StandardClasses.Make(this, name);
            Types.Standard.Add(name, made);
        }

        return made;
    }

    private Dictionary<StructSymbol, List<FunctionSymbol>>? _standardConstructors;

    /// <summary>
    /// The constructors to call for a type: its own, or for a class of <c>std</c> one of this module, since each
    /// module file has those it calls.
    /// </summary>
    internal List<FunctionSymbol> ConstructorsOf(StructSymbol type)
    {
        if (type is not { StandardName: not null, Constructors: [{ IsStandardConstructor: true } made] } || made.HomeModule == this)
        {
            return type.Constructors;
        }

        _standardConstructors ??= [];
        if (!_standardConstructors.TryGetValue(type, out List<FunctionSymbol>? own))
        {
            own = [StandardClasses.MakeConstructor(this, type)];
            _standardConstructors.Add(type, own);
        }

        return own;
    }

    /// <summary>
    /// <c>Closeable</c>, the interface of <c>using</c>, when some module names it: made from the declaration of the
    /// library with the first one that does.
    /// </summary>
    internal StructSymbol? Closeable => Types.Closeable;

    /// <summary><c>Comparable&lt;T&gt;</c>, the interface of <c>&lt;</c> and <c>&gt;</c>, when some module names it, as <see cref="Closeable"/>.</summary>
    internal StructSymbol? Comparable => Types.Comparable;

    /// <summary><c>Exception</c>, the class of everything that can be thrown.</summary>
    internal StructSymbol ExceptionClass => Standard("Exception")!;

    /// <summary>The import that gives this name, if any.</summary>
    internal Import? Imported(string name) => _imports?.GetValueOrDefault(name);

    /// <summary>Makes something of another module visible with a name of this one; false if the name is imported already.</summary>
    internal bool AddImport(Import import)
    {
        _imports ??= new Dictionary<string, Import>(StringComparer.Ordinal);
        HasModuleNames |= import.From is null;
        return _imports.TryAdd(import.Alias.ValueText, import);
    }

    internal void Add(Symbol symbol)
    {
        if (!_members.TryGetValue(symbol.Name, out List<Symbol>? list))
        {
            list = [];
            _members.Add(symbol.Name, list);
        }

        list.Add(symbol);
        switch (symbol)
        {
            case FunctionSymbol function:
                AddMember(function);
                break;
            case GlobalSymbol global:
                global.Module = this;
                Globals.Add(global);
                break;
            case ConstantSymbol constant:
                Constants.Add(constant);
                break;
            case StructSymbol structure:
                structure.Module = this;
                Structs.Add(structure);
                break;
        }
    }

    public override string ToString() => Name;
}

/// <summary>The static fields of a generic type of another module that get their values from code, and that code.</summary>
/// <param name="Constructor">The static constructor of the type, which goes last; null for none.</param>
/// <param name="Body">A test of whether it was done, a statement for each field, the call of the constructor, and the mark that it is done.</param>
internal sealed record TypeInitializer(FunctionSymbol Function, StructSymbol Type, IReadOnlyList<GlobalSymbol> Globals, FunctionSymbol? Constructor, BoundBlock Body);
