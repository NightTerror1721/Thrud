using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Emit.Bytecode;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Binding;

/// <summary>A module after binding: its symbols, the body of each function and the initializers of its globals.</summary>
public sealed class BoundModule
{
    private readonly ModuleBinder _binder;

    internal BoundModule(ModuleBinder binder, IReadOnlyDictionary<FunctionSymbol, BoundBlock> bodies, IReadOnlyDictionary<FunctionSymbol, FunctionSymbol>? instances)
    {
        (_binder, Module, Bodies, Instances) = (binder, binder.Module, bodies, instances);
    }

    /// <summary>Reports what is wrong with an instance of generic code, where it was asked for.</summary>
    internal void Report(FunctionSymbol instance, DiagnosticBag found) => _binder.ReportInstance(instance, found);

    public ModuleSymbol Module { get; }

    public IReadOnlyDictionary<FunctionSymbol, BoundBlock> Bodies { get; }

    /// <summary>
    /// For the instances of generic functions and the lambdas in them: the instance. What is wrong with their code
    /// was reported with the definition. Null without generics.
    /// </summary>
    public IReadOnlyDictionary<FunctionSymbol, FunctionSymbol>? Instances { get; }
}

/// <summary>The modifiers a declaration can have.</summary>
[Flags]
internal enum Modifiers
{
    None = 0,
    Public = 1,
    Private = 2,
    Internal = 4,
    Protected = 8,
    Static = 16,
    Readonly = 32,
    Abstract = 64,
    Virtual = 128,
    Override = 256,
    Sealed = 512,
    Weak = 1024,
    Co = 2048,
}

internal static class ModifiersExtensions
{
    /// <summary>As <c>HasFlag</c>, which allocates in code that the JIT has not optimized yet.</summary>
    public static bool Has(this Modifiers modifiers, Modifiers flag) => (modifiers & flag) == flag;
}

/// <summary>
/// Binds one module: collects its declarations, completes their signatures and types, then binds every body.
/// Constants are computed the first time something needs them, so their order does not matter.
/// </summary>
internal sealed partial class ModuleBinder : TypeCompleter
{
    private readonly ModuleSymbol _module;

    /// <summary>Where errors go: apart while an instance of a generic function or type is bound.</summary>
    private DiagnosticBag _diagnostics;

    private readonly DiagnosticBag _moduleDiagnostics;

    private readonly ModuleContext _context;

    /// <summary>
    /// Whose names the code being bound uses: this module, or while it binds its copy of code of a generic of
    /// another, that one. What is made goes to this module always.
    /// </summary>
    private ModuleBinder _names;

    /// <summary>The place among those of the compilation: after the modules it imports, those of its group apart.</summary>
    private readonly int _order;

    /// <summary>The methods without a body: abstract ones, and those of interfaces without a default.</summary>
    private readonly List<FunctionSymbol> _abstract = [];

    private ModuleBinder(ModuleSymbol module, DiagnosticBag diagnostics, ModuleContext context)
    {
        _module = module;
        _diagnostics = diagnostics;
        _moduleDiagnostics = diagnostics;
        _context = context;
        _names = this;
        _order = context.Binders.Count;
        context.Binders.TryAdd(module.Tree.Source, this);
    }

    /// <summary>The module whose names the code being bound uses.</summary>
    internal ModuleSymbol Names => _names._module;

    /// <summary>The file of the code being bound.</summary>
    internal SourceText Source => _names._module.Tree.Source;

    /// <summary>The binder of the module of a file.</summary>
    private ModuleBinder BinderOf(SourceText? source) =>
        source is null || source == _module.Tree.Source ? this : _context.Binders.GetValueOrDefault(source, this);

    /// <param name="isHost">A module of the host: it declares <c>extern</c> functions and the types they use, and emits no file.</param>
    public static BoundModule Bind(SyntaxTree tree, string name, DiagnosticBag diagnostics, ModuleContext context, bool isHost = false) =>
        Bind([(tree, name, diagnostics)], context, isHost)[0];

    /// <summary>
    /// Binds the modules that import each other, or one alone. Each stage ends in all of them before the next begins,
    /// so that what one needs of another is as far as what it needs of itself.
    /// </summary>
    /// <param name="reference">For a module compiled before: its file. Its bodies are not bound, except those of generic code.</param>
    /// <param name="hasMetadata">Whether the file of each says what others need to be compiled against it.</param>
    public static BoundModule[] Bind(
        IReadOnlyList<(SyntaxTree Tree, string Name, DiagnosticBag Diagnostics)> group, ModuleContext context, bool isHost = false, Func<int, ModuleReference?>? reference = null, bool hasMetadata = false)
    {
        var binders = new ModuleBinder[group.Count];
        context.Group = group.Count > 1 ? new Dictionary<SourceText, ModuleBinder>(group.Count) : null;
        for (int i = 0; i < binders.Length; i++)
        {
            (SyntaxTree tree, string name, DiagnosticBag diagnostics) = group[i];
            binders[i] = new ModuleBinder(new ModuleSymbol(name, tree, context.Types) { IsHost = isHost, Reference = reference?.Invoke(i), HasMetadata = hasMetadata }, diagnostics, context);
            context.Group?.Add(tree.Source, binders[i]);
            if (!context.TryAdd(binders[i]._module))
            {
                diagnostics.Add(Codes.DuplicateModule, tree.Source, default, name);
            }
        }

        foreach (Action<ModuleBinder[]> stage in s_stages)
        {
            stage(binders);
        }

        context.Group = null;
        return [.. binders.Select(b => new BoundModule(b, b._bodies, b._instances))];
    }

    private static readonly Action<ModuleBinder[]>[] s_stages =
    [
        Each(b => b.CollectDeclarations()),
        Each(b => b.ResolveImports()),
        Each(b => b.DeclareExtensions()),
        Each(b => b.CompleteBases()),
        Each(b => b.CheckInheritanceCycles()),
        Each(b => b.OrderTypes()),
        Each(b => b.CompleteTypes()),
        Each(b => b.SeeExtensions()),
        CheckTypeExpansion,
        Each(b => b.CheckTypes()),
        Each(b => b.CompleteSignatures()),
        Each(b => b.MakeAutomaticConstructors()),
        ParentsFirst((b, structure) => b.BuildVirtuals(structure)),
        Each(b => b.CheckMembers()),
        Each(b => b.CompleteValues()),
        Each(b => b.BindAttributes()),
        Each(b => b.CheckVisibility()),
        Each(b => b.BindInitializers()),
        ParentsFirst((_, structure) => FindEmptyConstructor(structure)),
        Each(b => b.CheckDefinitions()),
        ParentsFirst((b, structure) => b.BindConstructors(structure)),
        Each(b => b.CheckGenerics()),
        CompleteGenerics,
        Each(b => b.BindBodies()),
        Each(b => b.OrderStatics()),
    ];

    private static Action<ModuleBinder[]> Each(Action<ModuleBinder> stage) => binders =>
    {
        foreach (ModuleBinder binder in binders)
        {
            stage(binder);
        }
    };

    /// <summary>A stage that goes type by type, those of all the modules together, each one after its parent.</summary>
    private static Action<ModuleBinder[]> ParentsFirst(Action<ModuleBinder, StructSymbol> stage) => binders =>
    {
        if (binders is [{ } alone])
        {
            foreach (StructSymbol structure in alone._ordered)
            {
                stage(alone, structure);
            }

            return;
        }

        foreach ((ModuleBinder binder, StructSymbol structure) in binders.SelectMany(b => b._ordered.Select(s => (b, s))).OrderBy(p => Depth(p.s)))
        {
            stage(binder, structure);
        }
    };

    private readonly Dictionary<FunctionSymbol, BoundBlock> _bodies = [];

    private bool _hasGenericTypes;

    private bool _hasBases;

    /// <summary>The types, parents before their children once their bases are known: for vtables, layouts and constructors.</summary>
    private IReadOnlyList<StructSymbol> _ordered = [];

    private void CompleteBases()
    {
        foreach (StructSymbol structure in _module.Structs)
        {
            if (structure.IsGenericDefinition)
            {
                _hasGenericTypes = true;
                CompleteConstraints(structure);
            }
        }

        foreach (StructSymbol structure in _module.Structs)
        {
            ResolveBases(structure);
            _hasBases |= structure.IsClass && (structure.Parent is not null || structure.Interfaces.Count > 0 || (_module.HasOthers && !structure.IsInterface));
        }
    }

    private void CheckInheritanceCycles()
    {
        if (_hasBases)
        {
            foreach (StructSymbol structure in _module.Structs)
            {
                CheckInheritanceCycle(structure);
            }
        }
    }

    private void OrderTypes()
    {
        // Parents before their children, for vtables, layouts and constructors.
        _ordered = _module.Structs;
        if (_hasBases)
        {
            _ordered = [.. _module.Structs.OrderBy(Depth)];
        }

        foreach (StructSymbol structure in _module.Structs)
        {
            if (structure.IsEnum)
            {
                NumberCases(structure);
            }
        }
    }

    /// <summary>The types of the fields, the cases and the properties, and what extensions add.</summary>
    private void CompleteTypes()
    {
        foreach (StructSymbol structure in _module.Structs)
        {
            if (structure.IsEnum)
            {
                CompleteCaseData(structure);
            }
            else
            {
                CompleteFieldTypes(structure);
            }
        }

        foreach (StructSymbol structure in _module.Structs)
        {
            CompletePropertyTypes(structure);
        }

        CompleteExtensions();
    }

    private void CheckTypes()
    {
        foreach (StructSymbol structure in _hasGenericTypes ? [.. _module.Structs.OrderBy(s => !s.IsGenericDefinition)] : _module.Structs)
        {
            // Definitions first: a type made from one that contains itself would go on without end.
            CheckContainment(structure);
        }

        CheckFixedArrays();
    }

    private void CompleteSignatures()
    {
        foreach (EventSymbol symbol in _events)
        {
            CompleteEvent(symbol);
        }

        foreach (FunctionSymbol function in _module.Functions)
        {
            CompleteSignature(function);
            if (function.FunctionKind == FunctionKind.Extern)
            {
                CheckExternSignature(function);
            }
        }

        foreach (FunctionSymbol function in _module.Generics)
        {
            CompleteSignature(function);
        }

        foreach (FunctionSymbol function in _abstract)
        {
            CompleteSignature(function);
        }

        foreach (FunctionSymbol function in _direct)
        {
            CompleteSignature(function);
        }
    }

    private void MakeAutomaticConstructors()
    {
        foreach (StructSymbol structure in _module.Structs)
        {
            MakeAutomaticConstructor(structure);
        }
    }

    /// <summary>The checks between members, once every type has its vtable.</summary>
    private void CheckMembers()
    {
        if (_hasGenericTypes)
        {
            foreach (StructSymbol structure in _module.Structs)
            {
                CheckVariance(structure);
            }
        }

        CheckOverloads(_module.Functions.Concat(_module.Generics).Where(f => f.Owner is null));
        foreach (StructSymbol structure in _module.Structs)
        {
            CheckOverloads(structure.Members.OfType<FunctionSymbol>());
            CheckOverloads(structure.Constructors);
        }

        CheckExtensions();
        CheckOperators();
        CheckEquality();
    }

    /// <summary>The types of the globals, and the constants.</summary>
    private void CompleteValues()
    {
        foreach (GlobalSymbol global in _module.Globals)
        {
            CompleteGlobalType(global);
        }

        if (_hasGenericTypes)
        {
            foreach (StructSymbol structure in _module.Structs)
            {
                foreach (GlobalSymbol global in structure.Generic?.Globals ?? [])
                {
                    CompleteGlobalType(global);
                }
            }
        }

        foreach (ConstantSymbol constant in _module.Constants)
        {
            Constant(constant);
        }
    }

    private void BindInitializers()
    {
        // Those written: a value that uses a generic type adds the static fields of that instance, bound later.
        int written = _module.Reference is null ? _module.Globals.Count : 0;
        for (int i = 0; i < written; i++)
        {
            BindGlobalInitializer(_module.Globals[i]);
        }

        foreach (StructSymbol structure in _module.Structs)
        {
            BindFieldInitializers(structure);
        }
    }

    private void CheckDefinitions()
    {
        if (_hasGenericTypes)
        {
            foreach (StructSymbol structure in _module.Structs)
            {
                CheckStaticFields(structure);
            }
        }

        CheckWrittenConstraints();
    }

    /// <summary>The constructors of the classes of a module with inheritance, bound before the other functions.</summary>
    private readonly Dictionary<FunctionSymbol, BoundBlock> _constructors = [];

    /// <summary>The constructors of a class, after those of its parent: a child places super(…) by whether its parent's are open.</summary>
    private void BindConstructors(StructSymbol structure)
    {
        if (!_hasBases || !structure.IsClass || structure.IsInterface)
        {
            return;
        }

        if (_module.Reference is { } reference && structure.Generic is null)
        {
            foreach (FunctionSymbol constructor in structure.Constructors)
            {
                constructor.OpenReason = reference.WhyOpen(Metadata.Declarations.NameOf(constructor));
            }

            return;
        }

        foreach (FunctionSymbol constructor in structure.Constructors)
        {
            _constructors.Add(constructor, constructor.Generic is null ? new Binder(this, constructor).BindBody(constructor.Body) : CheckDefinition(constructor));
        }

        ComputeOpen(structure, _constructors);
    }

    private void BindBodies()
    {
        if (_module.Reference is not null)
        {
            ReportTypeErrors();
            return;
        }

        BindStaticFields();

        // By index: binding a body adds the lambdas in it, whose bodies are bound with it.
        for (int i = 0; i < _module.Functions.Count || CompleteContract(i); i++)
        {
            BindStaticFields();
            FunctionSymbol function = _module.Functions[i];
            if (_constructors.TryGetValue(function, out BoundBlock? done) || LambdaBodies.TryGetValue(function, out done))
            {
                _bodies.Add(function, done);
            }
            else if (function.Generic is not null || function.Default is not null)
            {
                _bodies.Add(function, BindInstance(function));
            }
            else if (function.Body is { } || function.FunctionKind == FunctionKind.Constructor || function.AccessorField is not null || function.AccessorGlobal is not null || function.Event is not null)
            {
                _bodies.Add(function, new Binder(this, function).BindBody(function.Body));
            }

            BindStaticFields();
        }

        ReportTypeErrors();
        WarnOfUnusedImports();
    }

    public ModuleSymbol Module => _module;

    /// <summary>The bodies of the lambdas, bound with the code they are in.</summary>
    internal Dictionary<FunctionSymbol, BoundBlock> LambdaBodies { get; } = [];

    /// <summary>For the names that an extension of a type of the language uses alone, the member of <c>this</c> that each is.</summary>
    internal Dictionary<NameExpressionSyntax, MemberAccessSyntax> ThisMembers => _names._thisMembers ??= [];

    private Dictionary<NameExpressionSyntax, MemberAccessSyntax>? _thisMembers;

    private Dictionary<FunctionSymbol, FunctionSymbol>? _thunks;

    /// <summary>
    /// The function that a method taken as a value calls: one for each method, whose environment is the object,
    /// or for a struct a copy of it, and which calls the method with it.
    /// </summary>
    internal FunctionSymbol ThunkOf(FunctionSymbol method, SyntaxNode syntax)
    {
        _thunks ??= [];
        if (_thunks.TryGetValue(method, out FunctionSymbol? known))
        {
            return known;
        }

        var parameters = new ParameterSymbol[method.Parameters.Count];
        var arguments = new BoundExpression[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            ParameterSymbol parameter = method.Parameters[i];
            parameters[i] = new ParameterSymbol(parameter.Name, parameter.Source!, parameter.Location, parameter.Type, i);
            arguments[i] = new BoundVariableExpression(syntax, parameters[i]);
        }

        var thunk = new FunctionSymbol($"<value of {method.Name}>", Source, method.Location, null, isPublic: false)
        {
            FunctionKind = FunctionKind.Function,
            IsLambda = true,
            IsCoroutine = method.IsCoroutine,
            ExportName = $"{method.ExportName}.<value>",
            Parameters = parameters,
            ReturnType = method.ReturnType,
        };
        TypeSymbol selfType = method.Owner!.Type;
        var self = new LocalSymbol("this", method.Source!, method.Location, selfType, isMutable: false);
        var closure = new Closure();
        closure.Slots.Add(new CaptureSlot(self, selfType, isBox: false, isWeak: false));
        thunk.Closure = closure;
        if (!closure.IsDirect)
        {
            closure.Class = _module.ClosureClass(closure.Slots);
            closure.Slots[0].Field = closure.Class.Fields[0];
        }

        BoundExpression call = BoundCall.Create(syntax, method, arguments, [], new BoundCapture(syntax, thunk, 0, selfType));
        BoundStatement body = method.ReturnType.IsVoid ? new BoundExpressionStatement(syntax, call) : new BoundReturn(syntax, call);
        if (_checked is null)
        {
            _module.AddMember(thunk);
            _thunks.Add(method, thunk);
        }

        Use(method, syntax, noHandles: true, isDispatched: method.NeedsDispatch);
        AddLambda(thunk, new BoundBlock(syntax, [body]));
        return thunk;
    }

    /// <summary>
    /// The function that a value of an event calls, one for each event: it takes a subscriber and whether it leaves,
    /// and its environment is the object of the event.
    /// </summary>
    internal FunctionSymbol ValueFunctionOf(EventSymbol symbol, SyntaxNode syntax)
    {
        bool isOfOther = IsOfOther(symbol);
        if ((isOfOther ? _eventValues?.GetValueOrDefault(symbol) : symbol.ValueFunction) is { } known)
        {
            return known;
        }

        var handler = new ParameterSymbol("handler", symbol.Source!, symbol.Location, symbol.Handler, 0);
        var leaves = new ParameterSymbol("leaves", symbol.Source!, symbol.Location, TypeSymbol.Bool, 1);
        var function = new FunctionSymbol($"<value of {symbol.Name}>", Source, symbol.Location, null, isPublic: false)
        {
            FunctionKind = FunctionKind.Function,
            IsLambda = true,
            ExportName = $"{symbol.Display}.<value>",
            Parameters = [handler, leaves],
            ReturnType = TypeSymbol.Void,
        };
        BoundExpression? receiver = null;
        if (!symbol.IsStatic)
        {
            TypeSymbol owner = symbol.Owner!.Type;
            function.Closure = new Closure();
            function.Closure.Slots.Add(new CaptureSlot(new LocalSymbol("this", symbol.Source!, symbol.Location, owner, isMutable: false), owner, isBox: false, isWeak: false));
            receiver = new BoundCapture(syntax, function, 0, owner);
        }

        if (_checked is null)
        {
            _module.AddMember(function);
            if (isOfOther)
            {
                (_eventValues ??= []).Add(symbol, function);
            }
            else
            {
                symbol.ValueFunction = function;
            }
        }

        AddLambda(function, new BoundBlock(syntax, [new BoundIf(syntax, new BoundVariableExpression(syntax, leaves), Change(symbol.Unsubscribe), Change(symbol.Subscribe))]));
        return function;

        BoundExpressionStatement Change(FunctionSymbol change)
        {
            Use(change, syntax, noHandles: true, isDispatched: change.NeedsDispatch);
            return new(syntax, BoundCall.Create(syntax, change, [new BoundVariableExpression(syntax, handler)], [], receiver));
        }
    }

    /// <summary>For events of other modules, the function of this one that a value of each calls.</summary>
    private Dictionary<EventSymbol, FunctionSymbol>? _eventValues;

    private Dictionary<FunctionSymbol, FunctionSymbol>? _starters;

    /// <summary>
    /// The <c>co fn</c> that <c>start</c> runs for a method that a subclass or an implementation can give: it takes the
    /// object and the arguments, and calls the method.
    /// </summary>
    internal FunctionSymbol StarterOf(FunctionSymbol method, SyntaxNode syntax)
    {
        _starters ??= [];
        if (_starters.TryGetValue(method, out FunctionSymbol? known))
        {
            return known;
        }

        var self = new ParameterSymbol("this", method.Source!, method.Location, method.Owner!.Type, 0);
        var parameters = new ParameterSymbol[method.Parameters.Count + 1];
        var arguments = new BoundExpression[method.Parameters.Count];
        parameters[0] = self;
        for (int i = 0; i < arguments.Length; i++)
        {
            ParameterSymbol parameter = method.Parameters[i];
            parameters[i + 1] = new ParameterSymbol(parameter.Name, parameter.Source!, parameter.Location, parameter.Type, i + 1);
            arguments[i] = new BoundVariableExpression(syntax, parameters[i + 1]);
        }

        var starter = new FunctionSymbol($"<start of {method.Name}>", Source, method.Location, null, isPublic: false)
        {
            FunctionKind = FunctionKind.Function,
            IsLambda = true,
            IsCoroutine = true,
            YieldType = method.YieldType,
            ExportName = $"{method.ExportName}.<start>",
            Parameters = parameters,
            ReturnType = method.ReturnType,
        };
        BoundExpression call = BoundCall.Create(syntax, method, arguments, [], new BoundVariableExpression(syntax, self));
        BoundStatement body = method.ReturnType.IsVoid ? new BoundExpressionStatement(syntax, call) : new BoundReturn(syntax, call);
        if (_checked is null)
        {
            _module.AddMember(starter);
            _starters.Add(method, starter);
        }

        Use(method, syntax, noHandles: true, isDispatched: true);
        AddLambda(starter, new BoundBlock(syntax, [body]));
        return starter;
    }

    private Dictionary<TypeSymbol, FunctionSymbol>? _wakers;

    /// <summary>
    /// The function that a coroutine subscribes to an event of this type to wait for it. Its environment is the
    /// coroutine, and <c>coroutine.wake</c> takes its parameters from its frame: it is a <c>co fn</c> so that it always
    /// has one, also where the others are compiled.
    /// </summary>
    internal FunctionSymbol WakerOf(TypeSymbol handler, SyntaxNode syntax)
    {
        _wakers ??= [];
        if (_wakers.TryGetValue(handler, out FunctionSymbol? known))
        {
            return known;
        }

        SourceText source = Source;
        var waker = new FunctionSymbol("<wake>", source, syntax.Span, null, isPublic: false)
        {
            FunctionKind = FunctionKind.Function,
            IsLambda = true,
            IsCoroutine = true,
            ExportName = $"<wake>.{_wakers.Count}",
            Parameters = [.. handler.Signature!.Parameters.Select((p, i) => new ParameterSymbol($"p{i}", source, syntax.Span, p, i))],
            ReturnType = TypeSymbol.Void,
        };
        if (_checked is null)
        {
            _module.AddMember(waker);
            _wakers.Add(handler, waker);
        }

        var wake = new BoundCall(syntax, IntrinsicFunctions.CoroutineWake, [], []);
        AddLambda(waker, new BoundBlock(syntax, [new BoundExpressionStatement(syntax, wake)]));
        return waker;
    }

    public DiagnosticBag Diagnostics => _diagnostics;

    internal static string ModuleName(SyntaxTree tree, string defaultName)
    {
        foreach (SyntaxElement item in tree.Root.Items.Items)
        {
            if (item is ModuleDeclarationSyntax declaration && declaration.Path.Names.Count > 0)
            {
                return string.Join('.', declaration.Path.Names.Items.Select(n => n.ValueText));
            }
        }

        return defaultName;
    }

    private void Error(DiagnosticDescriptor descriptor, SyntaxElement where, params object[] arguments) =>
        _diagnostics.Add(descriptor, Source, where.Span, arguments);

    private void CollectDeclarations()
    {
        foreach (SyntaxElement item in _module.Tree.Root.Items.Items)
        {
            switch (item)
            {
                case SyntaxToken:
                    break;
                case ModuleDeclarationSyntax module:
                    DeclareAttributes(module.Attributes, AttributeTarget.Module, null, module);
                    break;
                case ModuleAttributesSyntax written:
                    DeclareAttributes(written.Attributes, AttributeTarget.Module, null, written);
                    break;
                case ImportDeclarationSyntax import:
                    BindImport(import);
                    break;
                case FunctionDeclarationSyntax function:
                    DeclareFunction(function);
                    break;
                case VariableDeclarationSyntax variable:
                    DeclareGlobal(variable);
                    break;
                case ConstantDeclarationSyntax constant:
                    DeclareConstant(constant);
                    break;
                case TypeDeclarationSyntax { Kind: SyntaxKind.StructDeclaration } structure:
                    DeclareStruct(structure, isClass: false);
                    break;
                case TypeDeclarationSyntax { Kind: SyntaxKind.ClassDeclaration } type:
                    DeclareStruct(type, isClass: true);
                    break;
                case TypeDeclarationSyntax { Kind: SyntaxKind.InterfaceDeclaration } type:
                    DeclareStruct(type, isClass: true, isInterface: true);
                    break;
                case EnumDeclarationSyntax enumeration:
                    DeclareEnum(enumeration);
                    break;
                case EventDeclarationSyntax eventDeclaration:
                    DeclareEvent(null, eventDeclaration);
                    break;
                case ExtensionDeclarationSyntax extension:
                    (_extensionSyntaxes ??= []).Add(extension);
                    break;
                case DeclarationSyntax declaration:
                    Error(Codes.NotSupportedYet, declaration, Binder.Describe(declaration.Kind));
                    break;
                case StatementSyntax statement:
                    Error(Codes.LooseStatement, statement);
                    break;
            }
        }

        // Closeable, the interface of using, is declared in the first module that names it and declares none of its own.
        if (!_module.IsHost && Source.Text.Contains("Closeable", StringComparison.Ordinal) && _module.Lookup("Closeable").Count == 0)
        {
            DeclareStruct(s_closeable.Value, isClass: true, isInterface: true);
            _module.Types.Closeable = (StructSymbol)_module.Lookup("Closeable")[0];
            _module.Types.Closeable.IsOfLibrary = true;
        }

        // And Comparable, the interface of < and >.
        if (!_module.IsHost && Source.Text.Contains("Comparable", StringComparison.Ordinal) && _module.Lookup("Comparable").Count == 0)
        {
            DeclareStruct(s_comparable.Value, isClass: true, isInterface: true);
            _module.Types.Comparable = (StructSymbol)_module.Lookup("Comparable")[0];
            _module.Types.Comparable.IsOfLibrary = true;
        }

        // And Attribute, of attributes.
        if (!_module.IsHost && Source.Text.Contains("ttribute", StringComparison.Ordinal) && (_context.Reflects || Source.Text.Contains("Attribute", StringComparison.Ordinal)) && _module.Lookup("Attribute").Count == 0)
        {
            DeclareStruct(s_attribute.Value, isClass: true, isInterface: true);
            _module.Types.Attribute = (StructSymbol)_module.Lookup("Attribute")[0];
            _module.Types.Attribute.IsOfLibrary = true;
        }
    }

    private static readonly Lazy<TypeDeclarationSyntax> s_closeable = new(() => Standard("public interface Closeable { fn close() }"));

    private static readonly Lazy<TypeDeclarationSyntax> s_comparable = new(() =>
        Standard("public interface Comparable<in T> { readonly fn compareTo(other: readonly T) -> int }"));

    private static TypeDeclarationSyntax Standard(string text) => SyntaxTree.Parse(text, "<std>").Root.Items.Items.OfType<TypeDeclarationSyntax>().Single();

    private static bool HasModifier(DeclarationSyntax declaration, SyntaxKind kind)
    {
        IReadOnlyList<SyntaxToken> modifiers = declaration.Modifiers.Items;
        for (int i = 0; i < modifiers.Count; i++)
        {
            if (modifiers[i].Kind == kind)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Checks the modifiers of a top-level declaration and says whether it is public.</summary>
    private bool CheckModifiers(DeclarationSyntax declaration) => CheckModifiers(declaration, Modifiers.None).Has(Modifiers.Public);

    /// <summary>The old form: visibility, static and readonly.</summary>
    private bool CheckModifiers(DeclarationSyntax declaration, out bool isPrivate, out bool isStatic, out bool isReadonly, bool allowStatic = false, bool allowReadonly = false, bool inClass = false, bool allowWeak = false)
    {
        Modifiers allowed = (allowStatic ? Modifiers.Static : 0) | (allowReadonly ? Modifiers.Readonly : 0) | (inClass ? Modifiers.Protected : 0) | (allowWeak ? Modifiers.Weak : 0);
        Modifiers found = CheckModifiers(declaration, allowed, inClass);
        isPrivate = found.Has(Modifiers.Private);
        isStatic = found.Has(Modifiers.Static);
        isReadonly = found.Has(Modifiers.Readonly);
        return found.Has(Modifiers.Public);
    }

    /// <summary>
    /// The modifiers of a declaration: visibility always, and those in <paramref name="allowed"/>. Each other
    /// one is reported as not valid, or as not built yet when a class will take it.
    /// </summary>
    private Modifiers CheckModifiers(DeclarationSyntax declaration, Modifiers allowed, bool inClass = false)
    {
        Modifiers found = Modifiers.None;
        foreach (SyntaxToken modifier in declaration.Modifiers.Items)
        {
            Modifiers flag = modifier.Kind switch
            {
                SyntaxKind.PublicKeyword => Modifiers.Public,
                SyntaxKind.PrivateKeyword => Modifiers.Private,
                SyntaxKind.InternalKeyword => Modifiers.Internal,
                SyntaxKind.ProtectedKeyword => Modifiers.Protected,
                SyntaxKind.StaticKeyword => Modifiers.Static,
                SyntaxKind.ReadonlyKeyword => Modifiers.Readonly,
                SyntaxKind.AbstractKeyword => Modifiers.Abstract,
                SyntaxKind.VirtualKeyword => Modifiers.Virtual,
                SyntaxKind.OverrideKeyword => Modifiers.Override,
                SyntaxKind.SealedKeyword => Modifiers.Sealed,
                SyntaxKind.WeakKeyword => Modifiers.Weak,
                SyntaxKind.CoKeyword => Modifiers.Co,
                _ => Modifiers.None,
            };
            if (flag is Modifiers.Public or Modifiers.Private or Modifiers.Internal || (flag != Modifiers.None && allowed.Has(flag)))
            {
                found |= flag;
            }
            else if (modifier.Kind == SyntaxKind.Identifier && modifier.ValueText == "stack" && declaration is TypeDeclarationSyntax { Keyword.Kind: SyntaxKind.StructKeyword })
            {
                // A stack struct: read by DeclareStruct.
            }
            else if (modifier.Kind == SyntaxKind.Identifier && modifier.ValueText == "implicit" && declaration is OperatorDeclarationSyntax { OperatorToken: null })
            {
                // A conversion that is used without writing it.
            }
            else if (modifier.Kind == SyntaxKind.Identifier && modifier.ValueText == "extern")
            {
                if (!_module.IsHost)
                {
                    Error(Codes.ExternOutsideHost, modifier);
                }
                else if (declaration is not FunctionDeclarationSyntax)
                {
                    Error(Codes.NotSupportedYet, modifier, "extern " + Binder.Describe(declaration.Kind) + "s");
                }

                // An extern fn: read by DeclareFunction.
            }
            else
            {
                Error(Codes.ModifierNotValid, modifier, modifier.Text);
            }
        }

        return found;
    }

    private bool TryName(SyntaxToken name, out string text)
    {
        text = name.ValueText;
        return !name.IsMissing && text.Length > 0;
    }

    private bool CheckUnique(Symbol symbol, SyntaxToken name)
    {
        if (_module.Imported(symbol.Name) is { } imported)
        {
            _diagnostics.Add(new Diagnostic(
                Codes.DuplicateDeclaration, Source, name.Span, [symbol.Name],
                [new RelatedLocation(Source, imported.Alias.Span, "imported here")]));
            return false;
        }

        foreach (Symbol other in _module.Lookup(symbol.Name))
        {
            if ((symbol is FunctionSymbol && other is FunctionSymbol) || other is StructSymbol { IsOfReflection: true })
            {
                // Those of reflection have names that programs use for their own: there, that is the one.
                continue;
            }

            _diagnostics.Add(new Diagnostic(
                Codes.DuplicateDeclaration, Source, name.Span, [symbol.Name],
                [new RelatedLocation(Source, other.Location, "first declared here")]));
            return false;
        }

        return true;
    }

    private void DeclareFunction(FunctionDeclarationSyntax syntax)
    {
        Modifiers modifiers = CheckModifiers(syntax, Modifiers.Co);
        bool isPublic = modifiers.Has(Modifiers.Public);
        // Outside a host module, 'extern' is reported with the modifiers, and the missing body is not.
        bool saysExtern = syntax.Modifiers.Items.Any(m => m.Kind == SyntaxKind.Identifier && m.ValueText == "extern");
        bool isExtern = _module.IsHost && saysExtern;
        if (NewFunction(null, syntax, isPublic || isExtern, needsBody: !saysExtern, isCoroutine: modifiers.Has(Modifiers.Co)) is not { } function || !CheckUnique(function, syntax.Name))
        {
            return;
        }

        if (isExtern)
        {
            if (function.IsGenericDefinition)
            {
                Error(Codes.NotSupportedYet, syntax.Name, "generic extern functions");
                return;
            }

            if (function.IsCoroutine)
            {
                Error(Codes.NotSupportedYet, syntax.Name, "extern co fn");
                return;
            }

            if (syntax.Body is { } body)
            {
                Error(Codes.ExternWithBody, body, function.Name);
            }

            if (_module.Lookup(function.Name).Count > 0)
            {
                // The host registers a function by its module and name.
                Error(Codes.NotSupportedYet, syntax.Name, "overloads of extern functions");
            }

            function.FunctionKind = FunctionKind.Extern;

            // The host may call back into the script, which may release what the caller borrows.
            function.WritesReferences = true;
        }
        else if (_module.IsHost)
        {
            Error(Codes.NotSupportedYet, syntax.Name, "Thrud code in host modules");
        }

        _module.Add(function);
        DeclareAttributes(syntax.Attributes, AttributeTarget.Function, function, syntax);
    }

    /// <summary>
    /// The values an extern function exchanges with the host: numbers, structs of values, spans and references
    /// to places. Objects need counting conventions on both sides, which come with extern classes.
    /// </summary>
    private void CheckExternSignature(FunctionSymbol function)
    {
        var syntax = (FunctionDeclarationSyntax)function.Declaration!;
        foreach (ParameterSymbol parameter in function.Parameters)
        {
            if (parameter.Type.HasReferences || (parameter.Type.IsSpan && parameter.Type.ElementType!.HasReferences))
            {
                Error(Codes.NotSupportedYet, syntax.Name, "references in extern functions");
                return;
            }
        }

        if (function.ReturnType.HasReferences || function.ReturnType.IsStackOnly)
        {
            Error(Codes.NotSupportedYet, syntax.Name, function.ReturnType.IsStackOnly ? "spans returned by extern functions" : "references in extern functions");
        }
    }

    private FunctionSymbol? NewFunction(StructSymbol? owner, FunctionDeclarationSyntax syntax, bool isPublic, bool needsBody, bool isCoroutine)
    {
        if (!TryName(syntax.Name, out string name))
        {
            return null;
        }

        // A function of an instance has the type parameters of its definition.
        TypeParameterSymbol[] parameters = syntax.TypeParameters is { } typeParameters && owner?.Completer is null
            ? DeclareTypeParameters(typeParameters, owner?.Generic?.Parameters ?? [], ofType: false)
            : [];

        // A generic one is never public in the module file: its instances belong to the modules that use them.
        var function = new FunctionSymbol(name, Source, syntax.Name.Span, syntax, isPublic && parameters.Length == 0) { Owner = owner, IsCoroutine = isCoroutine };
        if (parameters.Length == 0 && syntax.WhereClauses.Count > 0 && syntax.TypeParameters is null)
        {
            Error(Codes.NotGeneric, syntax.WhereClauses, name);
        }

        if (owner is not null)
        {
            Link(owner, function, parameters);
        }
        else if (parameters.Length > 0)
        {
            function.Generic = new GenericFunction { Definition = function, Arguments = [.. parameters.Select(p => p.Type)], Shared = new GenericDefinition(parameters), IsOpen = true };
        }

        if (syntax.Yields is { } yields && !isCoroutine)
        {
            Error(Codes.YieldsWithoutCo, yields.YieldsKeyword, name);
        }

        if (syntax.Body is null && needsBody)
        {
            Error(Codes.FunctionNeedsBody, syntax.Name, name);
        }

        return function;
    }

    // Structs.

    /// <summary>
    /// A struct, a class, or an interface: a class whose values are references to objects of the classes that
    /// implement it.
    /// </summary>
    private void DeclareStruct(TypeDeclarationSyntax syntax, bool isClass, bool isInterface = false)
    {
        Modifiers modifiers = CheckModifiers(syntax, isInterface ? Modifiers.None : isClass ? Modifiers.Abstract | Modifiers.Sealed | Modifiers.Readonly : Modifiers.Readonly);
        bool isPublic = modifiers.Has(Modifiers.Public);
        if (!TryName(syntax.Name, out string name))
        {
            return;
        }

        if (syntax.TypeParameters is { } typeParameters && _module.IsHost)
        {
            Error(Codes.NotSupportedYet, typeParameters, "generic types in host modules");
        }

        if (syntax.Bases is { } bases && !isClass && _module.IsHost)
        {
            Error(Codes.NotSupportedYet, bases, "Thrud code in host modules");
        }

        if (syntax.WhereClauses.Count > 0 && syntax.TypeParameters is null)
        {
            Error(Codes.NotGeneric, syntax.WhereClauses, name);
        }

        if (modifiers.Has(Modifiers.Abstract) && modifiers.Has(Modifiers.Sealed))
        {
            Error(Codes.ModifierNotValid, syntax.Modifiers.Items.First(m => m.Kind == SyntaxKind.SealedKeyword), "sealed");
            modifiers &= ~Modifiers.Sealed;
        }

        GenericType? generic = DeclareGenericType(name, syntax.Name, syntax.TypeParameters);
        var structure = new StructSymbol(name, Source, syntax.Name.Span, syntax, isPublic && generic is null)
        {
            Generic = generic,
            IsReadonly = modifiers.Has(Modifiers.Readonly),
            IsStack = !isClass && !isInterface && syntax.Modifiers.Items.Any(m => m.Kind == SyntaxKind.Identifier && m.ValueText == "stack"),
            IsClass = isClass,
            IsInterface = isInterface,
            IsAbstract = modifiers.Has(Modifiers.Abstract) || isInterface,
            IsSealed = modifiers.Has(Modifiers.Sealed),
            IsPrivate = modifiers.Has(Modifiers.Private),
            HasEqualityBelow = isClass && _module.Types.MayHaveEqualityBelow(name, modifiers.Has(Modifiers.Private), modifiers.Has(Modifiers.Sealed)),
            HasTextBelow = isClass && _module.Types.MayHaveTextBelow(name, modifiers.Has(Modifiers.Private), modifiers.Has(Modifiers.Sealed)),
        };
        if (generic is not null)
        {
            generic.Definition = structure;
        }

        if (!CheckUnique(structure, syntax.Name))
        {
            return;
        }

        _module.Add(structure);
        DeclareAttributes(syntax.Attributes, isInterface ? AttributeTarget.Interface : isClass ? AttributeTarget.Class : AttributeTarget.Struct, structure, syntax);
        if (_module.IsHost && isClass)
        {
            Error(Codes.NotSupportedYet, syntax.Name, "classes in host modules");
        }

        DeclareMembers(structure, syntax);
    }

    private void DeclareMembers(StructSymbol structure, TypeDeclarationSyntax syntax)
    {
        (bool isClass, bool isInterface) = (structure.IsClass, structure.IsInterface);
        foreach (SyntaxElement item in syntax.Members.Items)
        {
            switch (item)
            {
                case SyntaxToken:
                    break;
                case FunctionDeclarationSyntax or ConstructorDeclarationSyntax or PropertyDeclarationSyntax or OperatorDeclarationSyntax when _module.IsHost:
                    Error(Codes.NotSupportedYet, FirstToken((SyntaxNode)item), "Thrud code in host modules");
                    break;
                case VariableDeclarationSyntax variable when isInterface:
                    Error(Codes.InterfaceMember, variable.Binding, "fields");
                    break;
                case ConstructorDeclarationSyntax constructor when isInterface:
                    Error(Codes.InterfaceMember, constructor.ConstructorWord, "constructors");
                    break;
                case VariableDeclarationSyntax variable:
                    DeclareStructVariable(structure, variable);
                    break;
                case FunctionDeclarationSyntax function:
                    DeclareMethod(structure, function);
                    break;
                case ConstructorDeclarationSyntax constructor:
                    DeclareConstructor(structure, constructor);
                    break;
                case PropertyDeclarationSyntax property:
                    DeclareProperty(structure, property);
                    break;
                case EventDeclarationSyntax eventDeclaration:
                    DeclareEvent(structure, eventDeclaration);
                    break;
                case OperatorDeclarationSyntax defined:
                    DeclareOperator(structure, defined);
                    break;
                case DeclarationSyntax declaration:
                    Error(Codes.NotSupportedYet, FirstToken(declaration), Binder.Describe(declaration.Kind) + (isInterface ? "s in an interface" : isClass ? "s in a class" : "s in a struct"));
                    break;
                case StatementSyntax statement:
                    Error(Codes.ExpectedMember, statement, Binder.Describe(statement.Kind));
                    break;
            }
        }

        if (structure.Generic is not null && isClass && !isInterface && structure.Constructors.Count == 0)
        {
            // Among its functions from the start, for its instances.
            AddAutomaticClassConstructor(structure);
        }
    }

    private static SyntaxElement FirstToken(SyntaxNode syntax) => (SyntaxElement?)syntax.FirstToken ?? syntax;

    /// <summary>A member's name must be unique in its struct, except between the overloads of a function.</summary>
    private bool AddMember(StructSymbol structure, Symbol member, SyntaxToken name)
    {
        foreach (Symbol other in structure.LookupOwn(member.Name))
        {
            if ((member is FunctionSymbol && other is FunctionSymbol) || (member is PropertySymbol { IsIndexer: true } && other is PropertySymbol { IsIndexer: true }))
            {
                // Overloads, indexers among them: their parameter types tell them apart.
                continue;
            }

            _diagnostics.Add(new Diagnostic(
                Codes.DuplicateMember, Source, name.Span, [structure.Name, member.Name],
                [new RelatedLocation(Source, other.Location, "first declared here")]));
            return false;
        }

        structure.Add(member);
        return true;
    }

    private void DeclareStructVariable(StructSymbol structure, VariableDeclarationSyntax syntax)
    {
        bool isPublic = CheckModifiers(syntax, out bool isPrivate, out bool isStatic, out _, allowStatic: true, inClass: structure.IsClass, allowWeak: structure.IsClass);
        bool isWeak = HasModifier(syntax, SyntaxKind.WeakKeyword) && structure.IsClass;
        if (syntax.ElseBody is { } elseBody)
        {
            Error(Codes.NotSupportedYet, elseBody, "let … else");
        }

        if (syntax.Binding is not NameBindingSyntax binding)
        {
            Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
            return;
        }

        if (!TryName(binding.Name, out string name))
        {
            return;
        }

        bool isMutable = syntax.Keyword.Kind == SyntaxKind.VarKeyword;
        if (isMutable && structure.IsReadonly && !isStatic)
        {
            Error(Codes.ModifierNotValid, syntax.Keyword, "var");
            isMutable = false;
        }

        if (isStatic)
        {
            var global = new GlobalSymbol(name, Source, binding.Name.Span, TypeSymbol.Error, isMutable, isPublic && structure.IsPublic, syntax)
            {
                Owner = structure,
                IsPrivate = isPrivate,
                IsWeak = isWeak,
            };
            if (AddMember(structure, global, binding.Name))
            {
                AddStatic(structure, global);
                DeclareMemberAttributes(structure, syntax.Attributes, AttributeTarget.Field, global, syntax);
            }

            return;
        }

        bool isProtected = HasModifier(syntax, SyntaxKind.ProtectedKeyword);
        var field = new FieldSymbol(name, Source, binding.Name.Span, structure, isMutable, isPrivate, syntax) { IsProtected = isProtected, IsWeak = isWeak };
        if (AddMember(structure, field, binding.Name))
        {
            DeclareMemberAttributes(structure, syntax.Attributes, AttributeTarget.Field, field, syntax);
        }
    }

    private void DeclareMethod(StructSymbol structure, FunctionDeclarationSyntax syntax)
    {
        Modifiers allowed = Modifiers.Co | (structure.IsInterface ? Modifiers.Readonly
            : structure is { IsClass: true, IsExtension: false } ? Modifiers.Static | Modifiers.Protected | Modifiers.Abstract | Modifiers.Virtual | Modifiers.Override | Modifiers.Sealed | Modifiers.Readonly
            : Modifiers.Static | Modifiers.Readonly);
        Modifiers modifiers = CheckModifiers(syntax, allowed, structure is { IsClass: true, IsExtension: false });
        bool isStatic = modifiers.Has(Modifiers.Static), isReadonly = modifiers.Has(Modifiers.Readonly);


        bool isAbstract = modifiers.Has(Modifiers.Abstract) || (structure.IsInterface && syntax.Body is null);
        if (isStatic && isReadonly)
        {
            Error(Codes.ModifierNotValid, syntax.Modifiers.Items.First(m => m.Kind == SyntaxKind.ReadonlyKeyword), "readonly");
        }

        if (isStatic && syntax.Name.Kind == SyntaxKind.ThisKeyword)
        {
            // A caller is called on a value; Curve(…) is a constructor.
            Error(Codes.ModifierNotValid, syntax.Modifiers.Items.First(m => m.Kind == SyntaxKind.StaticKeyword), "static");
            isStatic = false;
            modifiers &= ~Modifiers.Static;
        }

        if (isStatic && (modifiers & (Modifiers.Abstract | Modifiers.Virtual | Modifiers.Override | Modifiers.Sealed)) != 0)
        {
            Error(Codes.ModifierNotValid, syntax.Modifiers.Items.First(m => m.Kind is SyntaxKind.AbstractKeyword or SyntaxKind.VirtualKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.SealedKeyword), "static");
            modifiers &= ~(Modifiers.Abstract | Modifiers.Virtual | Modifiers.Override | Modifiers.Sealed);
            isAbstract = false;
        }

        // One of virtual, abstract and override; sealed only on an override.
        foreach (SyntaxToken modifier in syntax.Modifiers.Items)
        {
            bool wrong = modifier.Kind switch
            {
                SyntaxKind.VirtualKeyword => modifiers.Has(Modifiers.Abstract) || modifiers.Has(Modifiers.Override) || structure.IsSealed,
                SyntaxKind.SealedKeyword => !modifiers.Has(Modifiers.Override),
                SyntaxKind.AbstractKeyword => modifiers.Has(Modifiers.Sealed) || syntax.Body is not null,
                _ => false,
            };
            if (wrong)
            {
                Error(Codes.ModifierNotValid, modifier, modifier.Text);
            }
        }

        if (isAbstract && !structure.IsAbstract && !isStatic)
        {
            Error(Codes.AbstractInConcreteClass, syntax.Name, syntax.Name.ValueText, structure.Name);
        }

        bool isPublic = modifiers.Has(Modifiers.Public) || structure.IsInterface;
        if (NewFunction(structure, syntax, isPublic && structure.IsPublic, needsBody: !isAbstract, isCoroutine: modifiers.Has(Modifiers.Co)) is not { } function)
        {
            return;
        }
        function.IsPrivate = modifiers.Has(Modifiers.Private);
        function.IsProtected = modifiers.Has(Modifiers.Protected);
        function.FunctionKind = isStatic ? FunctionKind.Static : FunctionKind.Method;
        function.IsReadonly = !isStatic && (isReadonly || structure.IsReadonly);
        function.IsAbstract = isAbstract && !isStatic;
        function.IsOverride = modifiers.Has(Modifiers.Override);
        function.IsSealed = modifiers.Has(Modifiers.Sealed);
        function.IsVirtual = !isStatic && (structure.IsInterface || (modifiers & (Modifiers.Abstract | Modifiers.Virtual | Modifiers.Override)) != 0);
        function.ExportName = $"{structure.ExportPrefix}.{function.Name}";
        if (function.Generic is { TakesTypes: true } && function.IsVirtual)
        {
            Error(Codes.GenericVirtual, syntax.Name, function.Name);
            return;
        }

        if (AddMember(structure, function, syntax.Name))
        {
            DeclareMemberAttributes(structure, syntax.Attributes, AttributeTarget.Function, function, syntax);

            // A method without a body is no function of the module: only a slot to fill.
            if (!function.IsAbstract)
            {
                Register(function);
            }
            else if (structure.Completer is null)
            {
                _abstract.Add(function);
            }
        }
    }

    /// <summary>A static field, or the storage of a static property or event: a global of the module, unless its type is generic.</summary>
    private void AddStatic(StructSymbol structure, GlobalSymbol global)
    {
        if (structure.Generic is { } generic)
        {
            generic.Globals.Add(global);
        }
        else
        {
            global.Module = _module;
            _module.Globals.Add(global);
        }
    }

    private void DeclareConstructor(StructSymbol structure, ConstructorDeclarationSyntax syntax)
    {
        bool isPublic = CheckModifiers(syntax, out bool isPrivate, out bool isStatic, out _, allowStatic: true, inClass: structure.IsClass);
        bool isProtected = HasModifier(syntax, SyntaxKind.ProtectedKeyword);
        if (isStatic)
        {
            DeclareStaticConstructor(structure, syntax);
            return;
        }

        if (syntax.OpenBracket is { } bracket)
        {
            Error(Codes.NotSupportedYet, bracket, "constructors of this kind");
        }

        var function = new FunctionSymbol("constructor", Source, syntax.ConstructorWord.Span, syntax, isPublic && structure.IsPublic)
        {
            Owner = structure,
            IsPrivate = isPrivate,
            IsProtected = isProtected,
            FunctionKind = FunctionKind.Constructor,
            ExportName = $"{structure.Name}.constructor",
        };
        Link(structure, function, []);
        structure.Constructors.Add(function);
        Register(function);
        DeclareMemberAttributes(structure, syntax.Attributes, AttributeTarget.Constructor, function, syntax);
    }

    // Enums.

    private void DeclareEnum(EnumDeclarationSyntax syntax)
    {
        bool isFlags = syntax.Attributes.Count > 0 && syntax.Attributes.Items.Any(l => l.Attributes.Items.Any(a => a.Name.Names is [{ ValueText: "Flags" }]));
        Modifiers modifiers = CheckModifiers(syntax, Modifiers.Readonly);
        bool isPublic = modifiers.Has(Modifiers.Public);
        if (!TryName(syntax.Name, out string name))
        {
            return;
        }

        if (syntax.TypeParameters is { } typeParameters && _module.IsHost)
        {
            Error(Codes.NotSupportedYet, typeParameters, "generic types in host modules");
        }

        bool hasData = false;
        foreach (EnumCaseSyntax caseSyntax in syntax.Cases)
        {
            hasData |= caseSyntax.Fields is { Parameters.Count: > 0 };
        }

        if (isFlags && hasData)
        {
            Error(Codes.FlagsWithData, syntax.Name);
            hasData = false;
        }

        GenericType? generic = DeclareGenericType(name, syntax.Name, syntax.TypeParameters);
        var enumeration = new StructSymbol(name, Source, syntax.Name.Span, syntax, isPublic && generic is null)
        {
            Generic = generic,
            IsReadonly = modifiers.Has(Modifiers.Readonly),
            IsEnum = true,
            IsPrivate = modifiers.Has(Modifiers.Private),
            HasData = hasData,
            IsFlags = isFlags,
        };
        if (generic is not null)
        {
            generic.Definition = enumeration;
        }

        if (!CheckUnique(enumeration, syntax.Name))
        {
            return;
        }

        _module.Add(enumeration);
        DeclareAttributes(syntax.Attributes, AttributeTarget.Enum, enumeration, syntax);
        DeclareMembers(enumeration, syntax);
    }

    private void DeclareMembers(StructSymbol enumeration, EnumDeclarationSyntax syntax)
    {
        foreach (SyntaxElement item in syntax.Members.Items)
        {
            switch (item)
            {
                case SyntaxToken:
                    break;
                case EnumCaseSyntax caseSyntax:
                    if (TryName(caseSyntax.Name, out string caseName))
                    {
                        var enumCase = new EnumCaseSymbol(caseName, Source, caseSyntax.Name.Span, enumeration, enumeration.Cases.Count, caseSyntax);
                        if (AddMember(enumeration, enumCase, caseSyntax.Name))
                        {
                            enumeration.Cases.Add(enumCase);
                            DeclareMemberAttributes(enumeration, caseSyntax.Attributes, AttributeTarget.Case, enumCase, caseSyntax);
                        }
                    }

                    break;
                case FunctionDeclarationSyntax function:
                    DeclareMethod(enumeration, function);
                    break;
                case VariableDeclarationSyntax variable when variable.Modifiers.Items.Any(m => m.Kind == SyntaxKind.StaticKeyword):
                    DeclareStructVariable(enumeration, variable);
                    break;
                case VariableDeclarationSyntax variable:
                    Error(Codes.EnumMember, variable.Binding, "fields: its data goes in its cases");
                    break;
                case PropertyDeclarationSyntax property:
                    DeclareProperty(enumeration, property);
                    break;
                case OperatorDeclarationSyntax defined:
                    DeclareOperator(enumeration, defined);
                    break;
                case ConstructorDeclarationSyntax constructor:
                    Error(Codes.EnumMember, constructor.ConstructorWord, "constructors");
                    break;
                case DeclarationSyntax declaration:
                    Error(Codes.NotSupportedYet, FirstToken(declaration), Binder.Describe(declaration.Kind) + "s in an enum");
                    break;
                case StatementSyntax statement:
                    Error(Codes.ExpectedMember, statement, Binder.Describe(statement.Kind));
                    break;
            }
        }

        if (enumeration.IsFlags && enumeration.Lookup("None").Count == 0)
        {
            // A [Flags] enum always has None, with no bit set.
            var none = new EnumCaseSymbol("None", Source, syntax.Name.Span, enumeration, enumeration.Cases.Count, null);
            enumeration.Add(none);
            enumeration.Cases.Add(none);
        }
    }

    /// <summary>The type of the numbers of an enum, which its first base names when it is no interface.</summary>
    private static TypeSymbol? IntegerBase(TypeSyntax syntax) =>
        syntax is NamedTypeSyntax { TypeArguments: null, Path.Names: [var only] } ? TypeSymbol.FromName(only.ValueText) : null;

    /// <summary>
    /// The integer type and the number of each case of an enum without data. A case without a number is the
    /// previous one plus 1; in a <c>[Flags]</c> enum, the next bit above every number before it.
    /// </summary>
    private void NumberCases(StructSymbol enumeration)
    {
        var syntax = (EnumDeclarationSyntax)enumeration.Declaration;
        var binder = new Binder(this, function: null, enumeration);
        if (syntax.Bases is { } bases)
        {
            for (int i = 0; i < bases.Types.Count; i++)
            {
                TypeSyntax baseSyntax = bases.Types[i];
                if (i > 0 || IntegerBase(baseSyntax) is not { } type)
                {
                    // An interface: see ResolveBases.
                    break;
                }

                if (enumeration.HasData)
                {
                    Error(Codes.EnumDataNumbers, baseSyntax);
                }
                else if (!type.IsInteger)
                {
                    Error(Codes.EnumBaseType, baseSyntax, type.Name);
                }
                else
                {
                    enumeration.EnumBase = type;
                }
            }
        }

        if (enumeration.HasData)
        {
            return;
        }

        TypeSymbol integer = enumeration.EnumBase;
        var seen = new Dictionary<ulong, EnumCaseSymbol>();
        ulong next = enumeration.IsFlags ? 1UL : 0UL, highest = 0;
        bool overflowed = false;
        foreach (EnumCaseSymbol enumCase in enumeration.Cases)
        {
            ulong number;
            if (enumCase.Declaration is null)
            {
                number = 0;
            }
            else if (enumCase.Declaration.Value is { } written)
            {
                if (binder.BindConstantValue(written.Value, integer) is not { } constant)
                {
                    continue;
                }

                number = constant.AsExtended;
                overflowed = false;
            }
            else if (overflowed || (enumeration.IsFlags ? next == 0 : !ConstantValue.Fits(integer, next, integer.IsSigned)))
            {
                Error(Codes.EnumValueRange, enumCase.Declaration.Name, enumCase.Name, integer.Name);
                continue;
            }
            else
            {
                number = next;
            }

            if (enumeration.IsFlags)
            {
                highest |= number;
                next = highest == 0 ? 1 : 1UL << (64 - System.Numerics.BitOperations.LeadingZeroCount(highest));
                overflowed = next == 0 || !ConstantValue.Fits(integer, next, signed: false);
            }
            else
            {
                next = number + 1;
                overflowed = integer.IsSigned ? (long)number == long.MaxValue : number == ulong.MaxValue;
            }

            ulong bits = ConstantValue.Normalize(integer, number);
            if (seen.TryGetValue(bits, out EnumCaseSymbol? other))
            {
                Error(Codes.DuplicateEnumValue, (SyntaxElement?)enumCase.Declaration?.Name ?? syntax.Name, enumCase.Name, new ConstantValue(integer, bits), other.Name);
            }
            else
            {
                seen.Add(bits, enumCase);
            }

            enumCase.Value = new ConstantValue(enumeration.Type, bits);
        }
    }

    /// <summary>
    /// The data of each case of an enum with data, as parts after the tag, and the function its calls are
    /// checked with: its data are parameters, by position or by name, with default values.
    /// </summary>
    private void CompleteCaseData(StructSymbol enumeration)
    {
        var binder = new Binder(this, function: null, enumeration);
        if (!enumeration.HasData)
        {
            foreach (EnumCaseSymbol enumCase in enumeration.Cases)
            {
                if (enumCase.Declaration?.Fields is { } empty)
                {
                    Error(Codes.CaseHasNoData, empty, enumCase.Name);
                }
            }

            return;
        }

        if (enumeration.EnumParts.Count > 0)
        {
            // Done already, for one of its instances.
            return;
        }

        enumeration.EnumParts.Add(("tag", TypeSymbol.I32));
        foreach (EnumCaseSymbol enumCase in enumeration.Cases)
        {
            EnumCaseSyntax syntax = enumCase.Declaration!;
            if (syntax.Value is { } number)
            {
                Error(Codes.EnumDataNumbers, number);
            }

            if (syntax.Fields is not { Parameters.Count: > 0 } list)
            {
                continue;
            }

            var parameters = new List<ParameterSymbol>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (ParameterSyntax parameter in list.Parameters.Items)
            {
                if (parameter.Modifier is { } modifier)
                {
                    Error(Codes.ModifierNotValid, modifier, modifier.Text);
                }

                DeclareMemberAttributes(enumeration, parameter.Attributes, AttributeTarget.Parameter, enumCase, parameter, parameter.Name.ValueText);
                string name = parameter.Name.ValueText;
                TypeSymbol type = parameter.Type is null ? TypeSymbol.Error : binder.BindValueType(parameter.Type.Type);
                type = enumeration.IsReadonly ? type.AsWritten : type;
                if (!names.Add(name) && !parameter.Name.IsMissing)
                {
                    Error(Codes.DuplicateParameter, parameter.Name, name);
                }

                int part = enumeration.EnumParts.Count;
                enumeration.EnumParts.Add(($"{enumCase.Name}.{name}", type));
                enumCase.Fields.Add((name, type, part));
                var symbol = new ParameterSymbol(name, Source, parameter.Name.Span, type, parameters.Count);
                if (parameter.Default is { } defaultValue)
                {
                    symbol.Default = binder.BindConstantValue(defaultValue.Value, type);
                }

                parameters.Add(symbol);
            }

            enumCase.Constructor = new FunctionSymbol(enumCase.Name, Source, enumCase.Location, null, enumeration.IsPublic)
            {
                Owner = enumeration,
                Case = enumCase,
                FunctionKind = FunctionKind.EnumCase,
                ReturnType = enumeration.Type,
                Parameters = parameters,
            };
            LinkConstructor(enumeration, enumCase.Constructor, enumeration.IsGenericDefinition ? null : enumeration.Definition.Cases[enumCase.Ordinal].Constructor);
        }
    }

    private void CompleteFieldTypes(StructSymbol structure)
    {
        var binder = new Binder(this, function: null, structure);
        foreach (FieldSymbol field in structure.Fields)
        {
            if (field.Declaration is not { } syntax)
            {
                // The storage of a property takes the type of the property.
                continue;
            }

            if (structure.Completer is not null && structure.Definition.Fields[field.Ordinal].Type.IsError && _definitionsHaveFields)
            {
                // It has an error in the definition, such as containing itself.
                continue;
            }

            if (syntax.Type is { } type)
            {
                // Only a stack struct has fields of spans and other stack structs.
                field.Type = binder.BindValueType(type.Type, allowStackOnly: structure.IsStack);
                if (field.Type.IsStackOnly && syntax.Initializer is { } initial)
                {
                    Error(Codes.NotSupportedYet, initial.Value, "initial values of fields of stack-only types");
                }
            }
            else if (syntax.Initializer is { } initializer && Binder.IsLiteral(initializer.Value))
            {
                field.Type = binder.BindExpression(initializer.Value, target: null).Type;
            }
            else if (syntax.Initializer is { } construction && ConstructedType(construction.Value, binder) is { } built)
            {
                field.Type = built;
            }
            else
            {
                Error(syntax.Initializer is null ? Codes.VariableNeedsTypeOrValue : Codes.GlobalNeedsType, syntax.Binding, field.Name);
            }

            if (field.Type.Special == SpecialType.Null)
            {
                Error(Codes.NullNeedsType, syntax.Binding, field.Name);
                field.Type = TypeSymbol.Error;
            }

            if (structure.IsReadonly)
            {
                field.Type = field.Type.AsWritten;
            }

            if (field.IsWeak && !CanBeWeak(field.Type, syntax.Binding, field.Name))
            {
                field.IsWeak = false;
            }
        }
    }

    /// <summary>A struct that contains itself, directly or through other structs and tuples, would have no size.</summary>
    private void CheckContainment(StructSymbol structure)
    {
        foreach (FieldSymbol field in structure.Fields)
        {
            if (Contains(field.Type, structure, []))
            {
                Error(Codes.StructContainsItself, Where(field), structure.Name, field.Name);
                field.Type = TypeSymbol.Error;
            }
        }

        foreach (EnumCaseSymbol enumCase in structure.Cases)
        {
            for (int i = 0; i < enumCase.Fields.Count; i++)
            {
                (string name, TypeSymbol type, int part) = enumCase.Fields[i];
                if (Contains(type, structure, []))
                {
                    Error(Codes.StructContainsItself, WhereData(enumCase, i), structure.Name, $"{enumCase.Name}.{name}");
                    RemoveData(structure, enumCase, i);
                }
            }
        }

        static bool Contains(TypeSymbol type, StructSymbol target, HashSet<StructSymbol> seen)
        {
            while (type.IsValueNullable || type.IsFixedArray)
            {
                type = type.Underlying ?? type.ElementType!;
            }

            if (type.IsTuple)
            {
                return type.Elements.Any(e => Contains(e, target, seen));
            }

            if (type.Struct is not { } inner)
            {
                return false;
            }

            return inner.Definition == target || (seen.Add(inner)
                && (inner.Fields.Any(f => Contains(f.Type, target, seen)) || inner.EnumParts.Any(p => Contains(p.Type, target, seen))));
        }
    }

    /// <summary>Whether the fields of the definitions have their types, and those with an error none, which their instances follow.</summary>
    private bool _definitionsHaveFields;

    private static SyntaxElement WhereData(EnumCaseSymbol enumCase, int index) => enumCase.Declaration!.Fields!.Parameters[index].Name;

    /// <summary>Leaves a value of an enum case without a type, after an error.</summary>
    private static void RemoveData(StructSymbol enumeration, EnumCaseSymbol enumCase, int index)
    {
        (string name, _, int part) = enumCase.Fields[index];
        enumCase.Fields[index] = (name, TypeSymbol.Error, part);
        enumeration.EnumParts[part] = (enumeration.EnumParts[part].Name, TypeSymbol.Error);
    }

    /// <summary>The fixed arrays written before every field has its type, and the instance they are written in; null from then on.</summary>
    private List<(TypeSymbol Type, SyntaxNode Syntax, StructSymbol? Instance)>? _fixedArrays = [];

    /// <summary>
    /// Whether a fixed array has a size that is allowed, which is reported when not. While the fields of the
    /// module get their types that is left for later: the element can be a struct declared further on.
    /// </summary>
    internal bool CheckFixedArray(TypeSymbol type, SyntaxNode syntax)
    {
        if (_fixedArrays is not null)
        {
            _fixedArrays.Add((type, syntax, _apart));
            return true;
        }

        long slots = type.FixedSlots;
        if (slots <= Binder.MaxFixedSlots)
        {
            return true;
        }

        Error(Codes.FixedArrayTooLarge, syntax, type.Name, Binder.MaxFixedSlots, slots);
        return false;
    }

    private void CheckFixedArrays()
    {
        List<(TypeSymbol Type, SyntaxNode Syntax, StructSymbol? Instance)> written = _fixedArrays!;
        _fixedArrays = null;
        foreach ((TypeSymbol type, SyntaxNode syntax, StructSymbol? instance) in written)
        {
            if (instance is null)
            {
                CheckFixedArray(type, syntax);
            }
            else
            {
                (DiagnosticBag around, StructSymbol? outer) = StartApart(instance);
                CheckFixedArray(type, syntax);
                EndApart(instance, around, outer);
            }
        }
    }

    /// <summary>
    /// A struct without a written constructor gets one with its fields that are not private, in order;
    /// those with an initial value are optional.
    /// </summary>
    private void MakeAutomaticConstructor(StructSymbol structure)
    {
        if (structure is { Generic: not null, IsClass: true, Constructors: [{ Declaration: null }] })
        {
            CheckFieldValues(structure);
            return;
        }

        if (structure.Constructors.Count > 0 || structure.IsEnum)
        {
            return;
        }

        if (structure.IsInterface)
        {
            return;
        }

        if (structure.IsClass)
        {
            CheckFieldValues(structure);
            AddAutomaticClassConstructor(structure);
            return;
        }

        var function = new FunctionSymbol(structure.Name, Source, structure.Location, null, structure.IsPublic)
        {
            Owner = structure,
            FunctionKind = FunctionKind.AutomaticConstructor,
            ReturnType = structure.Type,
        };
        LinkConstructor(structure, function, structure.IsGenericDefinition ? null : structure.Definition.AutomaticConstructor);
        var parameters = new List<ParameterSymbol>();
        foreach (FieldSymbol field in structure.Fields)
        {
            if (field.IsPrivate)
            {
                if (InitialValue(field) is null)
                {
                    Error(Codes.PrivateFieldNeedsConstructor, Where(field), field.Name, structure.Name);
                }

                continue;
            }

            parameters.Add(new ParameterSymbol(field.Name, Source, field.Location, field.Type, parameters.Count) { Field = field });
        }

        function.Parameters = parameters;
        structure.AutomaticConstructor = function;
    }

    /// <summary>Every field of a class without a written constructor needs an initial value.</summary>
    private void CheckFieldValues(StructSymbol structure)
    {
        foreach (FieldSymbol field in structure.Fields)
        {
            if (InitialValue(field) is null && field.Event is null && !(field.Type.IsFixedArray && Binder.HasZeroValue(field.Type)))
            {
                Error(Codes.ClassNeedsConstructor, Where(field), structure.Name, field.Name);
            }
        }
    }

    /// <summary>
    /// A class without a written constructor has one without parameters, which gives the fields their initial
    /// values. Unlike that of a struct, it is a function, called after New.
    /// </summary>
    private void AddAutomaticClassConstructor(StructSymbol structure)
    {

        // That of an abstract class is for its subclasses only.
        var function = new FunctionSymbol("constructor", Source, structure.Location, null, structure.IsPublic)
        {
            Owner = structure,
            FunctionKind = FunctionKind.Constructor,
            ExportName = $"{structure.Name}.constructor",
            IsProtected = structure.IsAbstract,
        };
        Link(structure, function, []);
        function.This = new ParameterSymbol("this", Source, structure.Location, structure.Type, -1);
        structure.Constructors.Add(function);
        Register(function);
    }

    /// <summary>
    /// The initial values of the fields. Constructors assign them first; the automatic constructor uses them
    /// for the arguments left out, as constants when they are.
    /// </summary>
    private void BindFieldInitializers(StructSymbol structure)
    {
        if (structure.Generic is not { } generic)
        {
            Bind();
        }
        else if (!generic.HasInitializers)
        {
            generic.HasInitializers = true;
            CheckContext(generic.Context, Bind);
        }

        void Bind()
        {
            var binder = new Binder(this, function: null, structure);
            foreach (FieldSymbol field in structure.Fields)
            {
                BindFieldInitializer(field, binder);
            }

            SetDefaults(structure);
        }
    }

    private static void BindFieldInitializer(FieldSymbol field, Binder binder)
    {
        if (BindInitialValue(field, binder) is { } value)
        {
            field.Initializer = value;
        }
    }

    private static BoundExpression? BindInitialValue(FieldSymbol field, Binder binder)
    {
        if (InitialValue(field) is { } initializer)
        {
            return binder.BindInitializer(initializer, field.Type);
        }

        // An event has no subscribers yet, so no array. A fixed array without a value starts with zeros.
        return field.Event is not null || (field.Type.IsFixedArray && Binder.HasZeroValue(field.Type)) ? binder.ZeroOf(field.Type, Where(field)) : null;
    }

    /// <summary>The initial values as those of the arguments left out in the automatic constructor of a struct.</summary>
    private static void SetDefaults(StructSymbol structure)
    {
        if (structure.AutomaticConstructor is { } automatic)
        {
            foreach (ParameterSymbol parameter in automatic.Parameters)
            {
                if (parameter.Field!.Initializer is { } value)
                {
                    if (value.Constant is { } constant)
                    {
                        parameter.Default = constant;
                    }
                    else
                    {
                        parameter.DefaultExpression = value;
                    }
                }
            }
        }
    }

    /// <summary>Whether a weak variable or field may have this type: a nullable class or interface. Reports it when not.</summary>
    internal bool CanBeWeak(TypeSymbol type, SyntaxElement at, string name)
    {
        if (type.IsError || (type.IsNullable && Conversions.IsObject(type) && !type.NonNull.IsAny))
        {
            return !type.IsError;
        }

        Error(Codes.WeakNeedsNullableClass, at, name, type.Name);
        return false;
    }

    /// <summary>The initial value written for a field, or for the property it stores; null for none.</summary>
    internal static ExpressionSyntax? InitialValue(FieldSymbol field) =>
        field.Declaration is { } declaration ? declaration.Initializer?.Value : field.Event is not null ? null : field.Property!.Declaration.Initializer?.Value;

    /// <summary>Where a field is written: its name, or that of its property.</summary>
    internal static SyntaxNode Where(FieldSymbol field) =>
        (SyntaxNode?)field.Declaration?.Binding ?? (SyntaxNode?)field.Event?.Declaration ?? field.Property!.Declaration;

    /// <summary>A value that a new object already has: zero, false or null.</summary>
    internal static bool IsZero(BoundExpression value) => value.Constant is { Bits: 0 } && !value.Type.IsAggregate;

    private void DeclareGlobal(VariableDeclarationSyntax syntax)
    {
        bool isPublic = CheckModifiers(syntax, Modifiers.Weak).Has(Modifiers.Public);
        if (_module.IsHost)
        {
            Error(Codes.NotSupportedYet, syntax.Binding, "globals in host modules");
        }

        if (syntax.ElseBody is { } elseBody)
        {
            Error(Codes.NotSupportedYet, elseBody, "let … else");
        }

        if (syntax.Binding is not NameBindingSyntax binding)
        {
            Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
            return;
        }

        if (!TryName(binding.Name, out string name))
        {
            return;
        }

        bool isMutable = syntax.Keyword.Kind == SyntaxKind.VarKeyword;
        var global = new GlobalSymbol(name, Source, binding.Name.Span, TypeSymbol.Error, isMutable, isPublic, syntax)
        {
            IsWeak = HasModifier(syntax, SyntaxKind.WeakKeyword),
        };
        if (CheckUnique(global, binding.Name))
        {
            _module.Add(global);
            DeclareAttributes(syntax.Attributes, AttributeTarget.Global, global, syntax);
        }
    }

    private void DeclareConstant(ConstantDeclarationSyntax syntax)
    {
        CheckModifiers(syntax);
        if (syntax.Binding is not NameBindingSyntax binding)
        {
            Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
            return;
        }

        if (!TryName(binding.Name, out string name))
        {
            return;
        }

        var constant = new ConstantSymbol(name, Source, binding.Name.Span, syntax);
        if (CheckUnique(constant, binding.Name))
        {
            _module.Add(constant);
            DeclareAttributes(syntax.Attributes, AttributeTarget.Constant, constant, syntax);
        }
    }

    private void CompleteSignature(FunctionSymbol function)
    {
        if (function.Event is not null || function.IsStandardConstructor)
        {
            // Made complete with its event, or with its class of std.
            return;
        }

        IReadOnlyList<ParameterSyntax> list = function.Declaration switch
        {
            FunctionDeclarationSyntax f => f.Parameters.Parameters.Items,
            ConstructorDeclarationSyntax { Parameters: { } c } => c.Parameters.Items,
            OperatorDeclarationSyntax o => o.Parameters.Parameters.Items,
            PropertyDeclarationSyntax { Parameters: { } p } when function.Property is not null => p.Items,
            _ => [],
        };

        // A type in the signature can need other signatures, which then take a binder of their own.
        Binder binder = _signatures ?? new Binder(this, function: null);
        _signatures = null;
        binder.TurnTo(function);
        BindSignature(function, list, binder);
        _signatures = binder;
    }

    /// <summary>The binder of <see cref="CompleteSignature"/>, while no signature uses it.</summary>
    private Binder? _signatures;

    private void BindSignature(FunctionSymbol function, IReadOnlyList<ParameterSyntax> list, Binder binder)
    {
        if (function is { IsGenericDefinition: true, Generic.TakesTypes: true })
        {
            CompleteConstraints(function, binder);
        }

        var parameters = new List<ParameterSymbol>(list.Count);
        HashSet<string>? names = list.Count > 1 ? new HashSet<string>(StringComparer.Ordinal) : null;
        foreach (ParameterSyntax parameter in list)
        {
            if (parameter.Attributes.Count > 0 && (function.Generic is null || function.IsGenericDefinition))
            {
                DeclareAttributes(parameter.Attributes, AttributeTarget.Parameter, function, parameter, parameter.Name.ValueText);
            }

            RefKind refKind = RefKind.None;
            bool isParams = false;
            if (parameter.Modifier is { } modifier)
            {
                switch (modifier.Kind)
                {
                    case SyntaxKind.Identifier when modifier.ValueText == "params":
                        isParams = true;
                        break;
                    case SyntaxKind.RefKeyword:
                        refKind = RefKind.Ref;
                        break;
                    case SyntaxKind.InKeyword:
                        refKind = RefKind.In;
                        break;
                    case SyntaxKind.OutKeyword:
                        refKind = RefKind.Out;
                        break;
                    default:
                        Error(Codes.NotSupportedYet, modifier, $"'{modifier.Text}' parameters");
                        break;
                }
            }

            string name = parameter.Name.ValueText;
            // The parser always gives a parameter its type, or reports that it is missing.
            TypeSymbol type = parameter.Type is null ? TypeSymbol.Error : binder.BindValueType(parameter.Type.Type, allowStackOnly: true);
            if (refKind != RefKind.None && type.IsStackOnly)
            {
                Error(Codes.NotSupportedYet, parameter.Name, type.IsSpan ? "a ref, in or out span" : "a ref, in or out stack struct");
                type = TypeSymbol.Error;
            }

            if (refKind != RefKind.None && type.Size > 256)
            {
                // Fields are reached through the pointer with an offset of one byte.
                Error(Codes.NotSupportedYet, parameter.Name, "a ref, in or out parameter larger than 256 bytes");
            }

            if (names?.Add(name) == false && !parameter.Name.IsMissing)
            {
                Error(Codes.DuplicateParameter, parameter.Name, name);
            }

            var symbol = new ParameterSymbol(name, Source, parameter.Name.Span, type, parameters.Count, refKind);
            if (isParams)
            {
                if (parameter != list[^1] || !(type.IsSpan || type.IsError) || parameter.Default is not null)
                {
                    Error(Codes.ParamsParameter, parameter.Modifier!);
                }
                else if (type.IsSpan)
                {
                    // A type with an error is already reported, and is no params.
                    symbol.IsParams = true;
                }
            }

            if (parameter.Default is { } defaultValue)
            {
                if (refKind != RefKind.None)
                {
                    Error(Codes.ModifierNotValid, parameter.Modifier!, parameter.Modifier!.Text);
                }

                symbol.Default = binder.BindConstantValue(defaultValue.Value, type);
            }

            parameters.Add(symbol);
        }

        if (function.Property is not null)
        {
            CompleteAccessorSignature(function, parameters);
            return;
        }

        if (function.AccessorField is { } storage)
        {
            // The getter or setter that a field gives a property of an interface: made complete.
            return;
        }

        function.Parameters = parameters;
        if (function == function.Owner?.StaticConstructor)
        {
            return;
        }

        if (function.FunctionKind == FunctionKind.Constructor)
        {
            // A struct's constructor returns the value; a class's receives the new object as this.
            if (function.Owner!.IsClass)
            {
                function.This = new ParameterSymbol("this", Source, function.Location, function.Owner.Type, -1);
            }
            else
            {
                function.ReturnType = function.Owner.Type;
            }

            return;
        }

        if (function.Declaration is OperatorDeclarationSyntax defined)
        {
            function.ReturnType = defined.ConversionType is { } converted ? binder.BindValueType(converted)
                : defined.ReturnType is { } result ? binder.BindReturnType(result.Type)
                : TypeSymbol.Void;
            if (function.IsConversion)
            {
                function.ExportName = $"{function.Owner!.ExportPrefix}.operator {function.ReturnType.Name}";
            }

            return;
        }

        var syntax = (FunctionDeclarationSyntax)function.Declaration!;
        function.ReturnType = syntax.ReturnType is { } returnType ? binder.BindReturnType(returnType.Type) : TypeSymbol.Void;
        if (function.FunctionKind == FunctionKind.Method)
        {
            if (!function.Owner!.IsExtension)
            {
                CompleteEquality(function, parameters);
            }

            // The this of a class is a reference: its fields change through it, the reference itself never.
            function.This = new ParameterSymbol("this", Source, function.Location, function.Owner!.Type, -1, isMutable: !function.IsReadonly && !function.Owner.IsClass);
        }

        if (function.IsCoroutine)
        {
            CompleteCoroutine(function, syntax, binder);
        }
    }

    /// <summary>
    /// What a <c>co fn</c> yields, and what it cannot take: its frame outlives the call that starts it, so nothing in
    /// it may point into the frame of the caller.
    /// </summary>
    private void CompleteCoroutine(FunctionSymbol function, FunctionDeclarationSyntax syntax, Binder binder)
    {
        if (function.IsEquality)
        {
            Error(Codes.CoroutineShape, syntax.Name, function.Name, "be what '==', a hash or a text calls");
            function.IsCoroutine = false;
            return;
        }

        if (syntax.Yields is { } yields)
        {
            function.YieldType = binder.BindValueType(yields.Type);
            if (syntax.ReturnType is { } returnType)
            {
                Error(Codes.CoroutineShape, returnType, function.Name, "yield values and give a result with '->' too: it ends with 'return'");
                function.ReturnType = TypeSymbol.Void;
            }
        }

        if (function.ChangesThis)
        {
            Error(Codes.CoroutineShape, syntax.Name, function.Name, "change the struct it is a method of: make it readonly");
        }

        if (function.This is { Type.IsStackOnly: true } self)
        {
            Error(Codes.CoroutineShape, syntax.Name, function.Name, $"be a method of {self.Type.Name}: its caller may go on before it ends");
        }

        for (int i = 0; i < function.Parameters.Count; i++)
        {
            ParameterSymbol parameter = function.Parameters[i];
            binder.CanGoToCoroutine(syntax.Parameters.Parameters.Items[i], function.Name, parameter.Name, parameter.IsByReference, parameter.Type);
        }
    }

    /// <summary>
    /// Overloads must differ in their parameter types, where <c>ref</c> and <c>out</c> count and <c>in</c> does
    /// not; public ones get the types in their exported name.
    /// </summary>
    private void CheckOverloads(IEnumerable<FunctionSymbol> functions)
    {
        static string Types(FunctionSymbol function, Func<TypeSymbol, string> name) =>
            string.Join(",", function.Parameters.Select(p => (p.RefKind == RefKind.None ? "" : p.RefKind.ToString().ToLowerInvariant() + " ") + name(p.Type)));

        static (TypeSymbol, bool) Key(ParameterSymbol p) => (p.Type, p.RefKind is RefKind.Ref or RefKind.Out);

        bool SameParameters(FunctionSymbol a, FunctionSymbol b)
        {
            if (a.IsConversion && !a.ReturnType.IsSameAs(b.ReturnType))
            {
                return false;
            }

            if (a.Generic is { } generic && b.Generic is { } other)
            {
                if (generic.Arguments.Length != other.Arguments.Length)
                {
                    return false;
                }
                // f<T>(x: T) and f<U>(x: U): the same with the same names.
                return a.Parameters.Select(p => (p.Type.Substitute(generic.Shared.Parameters, other.Arguments, _module)!, p.RefKind is RefKind.Ref or RefKind.Out)).SequenceEqual(b.Parameters.Select(Key));
            }

            return a.Generic is null && b.Generic is null && a.Parameters.Select(Key).SequenceEqual(b.Parameters.Select(Key));
        }

        foreach (IGrouping<string, FunctionSymbol> group in functions.GroupBy(f => f.Name))
        {
            List<FunctionSymbol> overloads = [.. group];
            for (int i = 1; i < overloads.Count; i++)
            {
                for (int j = 0; j < i; j++)
                {
                    if (SameParameters(overloads[i], overloads[j]))
                    {
                        _diagnostics.Add(new Diagnostic(
                            Codes.DuplicateOverload, Source, overloads[i].Location, [overloads[i].IsConversion ? $"operator {overloads[i].ReturnType}" : overloads[i].Name],
                            [new RelatedLocation(Source, overloads[j].Location, "the other overload")]));
                        break;
                    }
                }
            }

            // A generic function is not in the module file, and its instances have their types in the name.
            if (overloads.Count > 1 && overloads[0].Owner?.Generic is null && overloads.Count(f => f.Generic is null) != 1)
            {
                foreach (FunctionSymbol function in overloads)
                {
                    function.ExportName = $"{function.ExportName}({Types(function, t => t.Name)})";
                }

                if (_module.HasOthers && overloads.DistinctBy(f => f.ExportName).Count() < overloads.Count)
                {
                    // Types of different modules with the same name.
                    foreach (FunctionSymbol function in overloads)
                    {
                        function.ExportName = $"{function.ExportName}({Types(function, t => SharedNames.Of(t))})";
                    }
                }
            }
        }
    }

    /// <summary>
    /// The type that <c>S(…)</c>, <c>E.Case</c> or <c>E.Case(…)</c> gives, which gives a field or a global its
    /// type without binding the value.
    /// </summary>
    private TypeSymbol? ConstructedType(ExpressionSyntax value, Binder binder)
    {
        ExpressionSyntax syntax = Binder.Unparenthesize(value);
        if (syntax is InvocationSyntax invocation)
        {
            syntax = invocation.Target;
            if (binder.StructNamed(syntax) is { IsEnum: false, Generic: null } structure)
            {
                return structure.Type;
            }

            if (binder.DeclaredTypeNamed(syntax) is { } instance)
            {
                return instance is { IsEnum: false } ? instance.Type : null;
            }
        }

        if (syntax is MemberAccessSyntax { Target: var written, Name: { IsMissing: false } name2 } && binder.DeclaredTypeNamed(written) is { IsEnum: true } made)
        {
            return made.Lookup(name2.ValueText) is [EnumCaseSymbol] ? made.Type : null;
        }

        return syntax is MemberAccessSyntax { Target: var target, Name: { IsMissing: false } member }
            && binder.StructNamed(target) is { IsEnum: true, Generic: null } enumeration
            && enumeration.Lookup(member.ValueText) is [EnumCaseSymbol]
            ? enumeration.Type
            : null;
    }

    private void CompleteGlobalType(GlobalSymbol global)
    {
        if (global.Declaration is not { } syntax)
        {
            // The storage of a static property takes the type of the property.
            return;
        }

        Binder binder = StaticBinder(global);
        if (syntax.Type is { } type)
        {
            global.Type = binder.BindValueType(type.Type);
        }
        else if (syntax.Initializer is { } initializer)
        {
            if (Binder.IsLiteral(initializer.Value))
            {
                global.Type = binder.BindExpression(initializer.Value, target: null).Type;
            }
            else if (ConstructedType(initializer.Value, binder) is { } built)
            {
                global.Type = built;
            }
            else
            {
                Error(Codes.GlobalNeedsType, syntax.Binding);
            }
        }
        else
        {
            Error(Codes.VariableNeedsTypeOrValue, syntax.Binding, global.Name);
        }

        if (global.IsWeak && !CanBeWeak(global.Type, syntax.Binding, global.Name))
        {
            global.IsWeak = false;
        }
    }

    private void BindGlobalInitializer(GlobalSymbol global)
    {
        if (global.InitialValue is { } initializer)
        {
            global.Initializer = StaticBinder(global).BindInitializer(initializer, global.Type);
        }
    }

    private Binder StaticBinder(GlobalSymbol global) => new(this, function: null, global.Owner) { GenericAround = global.Owner?.Generic?.StaticContext };

    /// <summary>The static fields of a generic type and their values, which only its instances have.</summary>
    private void CheckStaticFields(StructSymbol structure)
    {
        if (structure is { IsGenericDefinition: true, Generic: { Globals.Count: > 0 } generic })
        {
            CheckContext(generic.StaticContext, () =>
            {
                foreach (GlobalSymbol global in generic.Globals)
                {
                    BindGlobalInitializer(global);
                }
            });
        }
    }

    /// <summary>Computes a constant the first time it is needed; null if it has an error or a cycle.</summary>
    public ConstantValue? Constant(ConstantSymbol constant, SyntaxElement? use = null)
    {
        if (constant.State == ConstantState.NotStarted && constant.Source != _module.Tree.Source && _context.Group?.GetValueOrDefault(constant.Source!) is { } other)
        {
            // Its module computes it.
            return other.Constant(constant);
        }

        switch (constant.State)
        {
            case ConstantState.Done:
                return constant.Value;
            case ConstantState.InProgress:
                Error(Codes.ConstantCycle, use ?? constant.Declaration.Binding, constant.Name);
                return null;
        }

        constant.State = ConstantState.InProgress;
        ConstantDeclarationSyntax syntax = constant.Declaration;
        var binder = new Binder(this, function: null);
        TypeSymbol? type = syntax.Type is { } annotation ? binder.BindValueType(annotation.Type) : null;
        if (syntax.Value is not { } value)
        {
            Error(Codes.NotConstant, syntax.Binding);
            constant.Type = type ?? TypeSymbol.Error;
        }
        else if (type is null)
        {
            BoundExpression bound = binder.BindExpression(value.Value, target: null);
            constant.Type = bound.Type;
            constant.Value = binder.RequireConstant(bound);
            if (bound is BoundLiteral { Adaptable: { } adaptable })
            {
                constant.Adaptable = adaptable;
            }
        }
        else
        {
            constant.Type = type;
            constant.Value = binder.BindConstantValue(value.Value, type);
        }

        if (constant.Type.HasValue is false && !constant.Type.IsError)
        {
            Error(Codes.TypeNotValid, syntax.Binding, constant.Type.Name);
            constant.Value = null;
        }

        constant.State = ConstantState.Done;
        return constant.Value;
    }
}
