using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Generic types. A definition goes through every step as another type does, with its parameters as types, so its
/// errors are given once. A type made from it declares the same members again from the same syntax, with the
/// actual types, a part at a time and only when something reads that part.
/// </summary>
internal sealed partial class ModuleBinder
{
    /// <summary>The types written in declarations, whose constraints are checked once every type is complete; null from then on.</summary>
    private List<(StructSymbol Type, SyntaxNode Syntax)>? _unchecked = [];

    /// <summary>The static fields of instances that the module uses, whose values are still to be bound.</summary>
    private readonly Queue<GlobalSymbol> _staticFields = new();

    private bool _hasInstanceStatics;

    // Declarations.

    /// <summary>What a type with type parameters has, for its definition.</summary>
    private GenericType? DeclareGenericType(string name, SyntaxToken at, TypeParameterListSyntax? syntax)
    {
        if (syntax is null)
        {
            return null;
        }

        TypeParameterSymbol[] parameters = DeclareTypeParameters(syntax, [], ofType: true);
        if (parameters.Length == 0)
        {
            return null;
        }

        TypeSymbol[] arguments = [.. parameters.Select(p => p.Type)];
        return new GenericType
        {
            Definition = null!,
            Arguments = arguments,
            Parameters = parameters,
            Maker = this,
            HasParameter = true,
            Context = NewContext(name, at.Span, arguments, new GenericDefinition(parameters), null),
            StaticContext = NewContext(name, at.Span, arguments, new GenericDefinition(parameters), null),
        };
    }

    private FunctionSymbol NewContext(string name, Text.TextSpan at, TypeSymbol[] arguments, GenericDefinition shared, FunctionSymbol? definition)
    {
        var context = new FunctionSymbol(name, Source, at, null, isPublic: false) { FunctionKind = FunctionKind.Static };
        context.Generic = new GenericFunction { Definition = definition ?? context, Arguments = arguments, Shared = shared, OwnStart = arguments.Length };
        return context;
    }

    /// <summary>The generic type with these arguments, made once for each; the definition itself for its own parameters.</summary>
    public override StructSymbol Instantiate(StructSymbol definition, TypeSymbol[] arguments)
    {
        GenericType generic = definition.Generic!;
        if (generic.Maker != this)
        {
            return generic.Maker.Instantiate(definition, arguments);
        }

        if (arguments.AsSpan().SequenceEqual(generic.Arguments))
        {
            return definition;
        }

        var key = new GenericKey(arguments, isValue: false);
        if (generic.Instances.TryGetValue(key, out StructSymbol? known))
        {
            return known;
        }

        TypeSymbol? extended = definition.IsExtension ? definition.Type.Substitute(generic.Parameters, arguments, _module)! : null;
        string name = extended?.Name ?? $"{definition.Name}<{string.Join(", ", arguments.Select(a => a.Name))}>";
        var given = new GenericType
        {
            Definition = definition,
            Arguments = arguments,
            Parameters = generic.Parameters,
            Maker = this,
            HasParameter = Array.Exists(arguments, a => a.HasParameter()),
            Context = NewContext(name, definition.Location, arguments, generic.Context.Generic!.Shared, generic.Context),
            StaticContext = NewContext(name, definition.Location, arguments, generic.StaticContext.Generic!.Shared, generic.StaticContext),
        };
        if (extended is not null)
        {
            StructSymbol extension = StructSymbol.MakeExtension(extended, definition.Source!, definition.Location, definition.Declaration, given, this);
            generic.Instances.Add(key, extension);
            return extension;
        }

        var made = new StructSymbol(name, definition.Source!, definition.Location, definition.Declaration, isPublic: false)
        {
            IsReadonly = definition.IsReadonly,
            IsStack = definition.IsStack,
            IsClass = definition.IsClass,
            IsInterface = definition.IsInterface,
            IsAbstract = definition.IsAbstract,
            IsSealed = definition.IsSealed,
            IsEnum = definition.IsEnum,
            HasData = definition.HasData,
            IsFlags = definition.IsFlags,
            Completer = this,
            Generic = given,
        };
        generic.Instances.Add(key, made);
        return made;
    }

    /// <summary>
    /// A function just declared in a type: in a generic one, a definition, or in an instance the function at the same
    /// place of the definition with the actual types, which take their place when something reads its signature.
    /// </summary>
    private void Link(StructSymbol structure, FunctionSymbol function, TypeParameterSymbol[] own)
    {
        if (structure.Generic is not { } type)
        {
            if (own.Length > 0)
            {
                function.Generic = new GenericFunction { Definition = function, Arguments = [.. own.Select(p => p.Type)], Shared = new GenericDefinition(own), IsOpen = true };
            }

            return;
        }

        int place = type.Functions.Count;
        type.Functions.Add(function);
        if (structure.IsGenericDefinition)
        {
            function.Generic = new GenericFunction
            {
                Definition = function,
                Arguments = [.. type.Arguments, .. own.Select(p => p.Type)],
                Shared = new GenericDefinition([.. type.Parameters, .. own]),
                OwnStart = type.Arguments.Length,
                IsOpen = own.Length > 0,
                Member = place,
            };
            return;
        }

        function.Generic = InstanceOf(type.Definition.Generic!.Functions[place], type);
        function.Pending = this;
    }

    /// <summary>What says that a function of an instance comes from one of the definition.</summary>
    private static GenericFunction InstanceOf(FunctionSymbol definition, GenericType type)
    {
        GenericFunction from = definition.Generic!;
        return new GenericFunction
        {
            Definition = definition,
            Arguments = [.. type.Arguments, .. from.Arguments.Skip(from.OwnStart)],
            Shared = from.Shared,
            OwnStart = from.OwnStart,
            IsOpen = from.IsOpen,
            Member = from.Member,
        };
    }

    /// <summary>For a constructor that is no code of its own, of a struct without a written one or of an enum case.</summary>
    private static void LinkConstructor(StructSymbol structure, FunctionSymbol function, FunctionSymbol? definition)
    {
        if (structure.Generic is { } type)
        {
            function.Generic = definition is not null && !structure.IsGenericDefinition
                ? InstanceOf(definition, type)
                : new GenericFunction { Definition = function, Arguments = type.Arguments, Shared = type.Context.Generic!.Shared, OwnStart = type.Arguments.Length };
        }
    }

    /// <summary>
    /// A function with a body joins the module, or its generic definitions. One of an instance does not yet: it
    /// joins when some code uses it.
    /// </summary>
    private void Register(FunctionSymbol function)
    {
        if (function.Owner?.Completer is null)
        {
            _module.AddMember(function);
        }
    }

    /// <summary>The function of a type that comes from this one of its definition.</summary>
    private FunctionSymbol MemberOf(StructSymbol type, FunctionSymbol definition)
    {
        if (type.IsGenericDefinition)
        {
            return definition;
        }

        if (type.Generic!.Maker != this)
        {
            return ((ModuleBinder)type.Generic.Maker).MemberOf(type, definition);
        }

        if (definition.Case is { } enumCase)
        {
            type.NeedFields();
            return type.Cases[enumCase.Ordinal].Constructor!;
        }

        if (definition.FunctionKind == FunctionKind.AutomaticConstructor)
        {
            return type.AutomaticConstructor!;
        }

        if (definition.Generic!.Member < 0)
        {
            return FieldAccessor(type.Fields[definition.AccessorField!.Ordinal], definition);
        }

        _ = type.Members;
        return type.Generic.Functions[definition.Generic.Member];
    }

    // Completing instances.

    public override void Complete(StructSymbol type, TypeParts part)
    {
        StructSymbol definition = type.Definition;
        (DiagnosticBag around, StructSymbol? outer) = StartApart(type);
        switch (part)
        {
            case TypeParts.Members when type.IsExtension:
                DeclareMembers(type, (ExtensionDeclarationSyntax)type.Declaration);
                break;
            case not TypeParts.Fields when type.IsExtension:
                break;
            case TypeParts.Members when type.IsEnum:
                DeclareMembers(type, (EnumDeclarationSyntax)type.Declaration);
                break;
            case TypeParts.Members:
                DeclareMembers(type, (TypeDeclarationSyntax)type.Declaration);
                break;
            case TypeParts.Bases:
                if (!definition.Generic!.HasNoBases)
                {
                    ResolveBases(type);
                }

                break;
            case TypeParts.Fields:
                CompleteTypes(type);
                break;
            case TypeParts.Virtuals:
                type.Parent?.NeedVirtuals();
                BuildVirtuals(type);
                break;
            case TypeParts.AutomaticConstructor when definition.AutomaticConstructor is not null:
                MakeAutomaticConstructor(type);
                SetDefaults(type);
                break;
        }

        EndApart(type, around, outer);
    }

    private void CompleteTypes(StructSymbol type)
    {
        StructSymbol definition = type.Definition;
        if (type.IsEnum && !type.HasData)
        {
            for (int i = 0; i < type.Cases.Count; i++)
            {
                type.Cases[i].Value = new ConstantValue(type.Type, definition.Cases[i].Value.Bits);
            }
        }
        else if (type.IsEnum)
        {
            InModule(() => CompleteCaseData(definition));
            CompleteCaseData(type);
            for (int i = 0; i < type.Cases.Count; i++)
            {
                EnumCaseSymbol from = definition.Cases[i], made = type.Cases[i];
                for (int j = 0; j < made.Fields.Count; j++)
                {
                    if (from.Fields[j].Type.IsError)
                    {
                        // It would contain itself.
                        made.Fields[j] = (made.Fields[j].Name, TypeSymbol.Error, made.Fields[j].Part);
                        type.EnumParts[made.Fields[j].Part] = (type.EnumParts[made.Fields[j].Part].Name, TypeSymbol.Error);
                    }
                }
            }
        }
        else
        {
            CompleteFieldTypes(type);
        }

        CompletePropertyTypes(type);

        foreach (EventSymbol symbol in type.Generic!.Events)
        {
            CompleteEvent(symbol);
        }

        foreach (GlobalSymbol global in type.Generic.Globals)
        {
            CompleteGlobalType(global);
        }
    }

    public override void CompleteMember(FunctionSymbol function)
    {
        StructSymbol owner = function.Owner!;
        if (function.Property is not null || function.Event is not null)
        {
            // From the type of the property, or with the event.
            owner.NeedFields();
        }

        (DiagnosticBag around, StructSymbol? outer) = StartApart(owner);
        CompleteSignature(function);
        EndApart(owner, around, outer);
    }

    public override void CompleteInitializer(FieldSymbol field)
    {
        StructSymbol type = field.Owner;
        InModule(() => BindFieldInitializers(type.Definition));
        FunctionSymbol context = type.Generic!.Context;

        // With several scripts, only to know it: see InitializerOf.
        InContext(type, context, () => BindFieldInitializer(field, new Binder(this, function: null, type)), isCode: !_module.HasOthers);
    }

    /// <summary>
    /// The initial value of a field as code of this module: a lambda in it, or a generic function that it calls, is a
    /// function of each module that makes values of the type. So it is for any type of a module compiled before, whose
    /// file does not say what functions its initial values have.
    /// </summary>
    internal BoundExpression? InitializerOf(FieldSymbol field) =>
        _module.HasOthers && field is { Initializer: { Constant: null } known, Owner: { IsGenericDefinition: false } type }
        && (type.Generic is not null || (type.Module is { Reference: not null } home && home != _module))
            ? OwnInitializer(field, type, known)
            : field.Initializer;

    private BoundExpression OwnInitializer(FieldSymbol field, StructSymbol type, BoundExpression known)
    {
        _initializers ??= [];
        if (_initializers.TryGetValue(field, out BoundExpression? own))
        {
            return own;
        }

        // Its errors were given with the other.
        DiagnosticBag diagnostics = _diagnostics;
        if (type.Generic is { } generic)
        {
            InContext(type, generic.Context, Bind, isCode: true);
        }
        else
        {
            (FunctionSymbol? definition, FunctionSymbol? instance, ModuleBinder names) = (_checked, _instance, _names);
            (_checked, _instance, _names) = (null, null, BinderOf(type.Source));
            Bind();
            (_checked, _instance, _names) = (definition, instance, names);
        }

        _diagnostics = diagnostics;
        _initializers.Add(field, own ?? known);
        return own ?? known;

        void Bind()
        {
            _diagnostics = new DiagnosticBag();
            own = BindInitialValue(field, new Binder(this, function: null, type));
            _diagnostics = diagnostics;
        }
    }

    private Dictionary<FieldSymbol, BoundExpression>? _initializers;

    /// <summary>Runs a step of a definition that an instance needs before its turn, with the diagnostics of the module.</summary>
    private void InModule(Action step)
    {
        (DiagnosticBag diagnostics, StructSymbol? apart) = (_diagnostics, _apart);
        (_diagnostics, _apart) = (_moduleDiagnostics, null);
        step();
        (_diagnostics, _apart) = (diagnostics, apart);
    }

    /// <summary>Binds something that will be bound again: its errors are given then.</summary>
    internal T Quietly<T>(Func<T> bind)
    {
        (DiagnosticBag diagnostics, List<(StructSymbol, SyntaxNode)>? written) = (_diagnostics, _unchecked);
        _diagnostics = new DiagnosticBag();
        _unchecked = written is null ? null : [];
        int arrays = _fixedArrays?.Count ?? 0;
        T result = bind();
        _fixedArrays?.RemoveRange(arrays, _fixedArrays.Count - arrays);
        (_diagnostics, _unchecked) = (diagnostics, written);
        return result;
    }

    /// <summary>From here to <see cref="EndApart"/>, which takes what this returns, the diagnostics are those of an instance.</summary>
    private (DiagnosticBag Around, StructSymbol? Outer) StartApart(StructSymbol type)
    {
        (DiagnosticBag, StructSymbol?) around = (_diagnostics, _apart);
        _apart = type;
        _diagnostics = _emptyBag ?? new DiagnosticBag();
        _emptyBag = null;
        return around;
    }

    private void EndApart(StructSymbol type, DiagnosticBag around, StructSymbol? outer)
    {
        if (_diagnostics.Items.Count > 0)
        {
            _context.TypeErrors.Add((type, _diagnostics));
        }
        else
        {
            _emptyBag = _diagnostics;
        }

        (_diagnostics, _apart) = (around, outer);
    }

    /// <summary>The instance whose declaration is being bound; null in the module's own.</summary>
    private StructSymbol? _apart;

    /// <summary>A bag without diagnostics, for the next step of an instance: most have none.</summary>
    private DiagnosticBag? _emptyBag;

    /// <summary>
    /// Binds a value written in an instance, outside its functions: as code of the module, or, for an instance made
    /// with the parameters of a definition, only to know its type and its effects there.
    /// </summary>
    /// <param name="isCode">Whether it can be code of the module.</param>
    private void InContext(StructSymbol type, FunctionSymbol context, Action step, bool isCode = true)
    {
        (FunctionSymbol? definition, FunctionSymbol? instance, int lambdas, ModuleBinder names) = (_checked, _instance, _checkedLambdas.Count, _names);
        context.Generic!.RequestedBy ??= RequestedOf(type);
        _names = BinderOf(type.Source);
        _checked = !isCode || type.Type.IsOpen() ? NewContext(type.Name, type.Location, type.Generic!.Arguments, new GenericDefinition(type.Generic.Parameters), null) : null;
        _instance = context;
        (DiagnosticBag around, StructSymbol? outer) = StartApart(type);
        step();
        EndApart(type, around, outer);
        _checkedLambdas.RemoveRange(lambdas, _checkedLambdas.Count - lambdas);
        (_checked, _instance, _names) = (definition, instance, names);
    }

    /// <summary>Where a generic type with its arguments was first named.</summary>
    private static Place RequestedOf(StructSymbol type) => type.Generic!.RequestedBy ?? new Place(type.Declaration, type.Source!);

    /// <summary>
    /// Reports the errors that only the arguments of an instance give, where it was first written. An error inside
    /// the definition, already reported, may be the reason of any other.
    /// </summary>
    private void ReportTypeErrors()
    {
        var reported = new HashSet<StructSymbol>();
        foreach ((StructSymbol type, DiagnosticBag found) in _context.TypeErrors)
        {
            if (!reported.Contains(type) && !HasErrors(type.Declaration, type.Source!) && ReportInstance(type.Name, RequestedOf(type), found))
            {
                reported.Add(type);
            }
        }

        _context.TypeErrors.Clear();
    }

    // Constraints.

    /// <summary>
    /// Whether the arguments written for a generic type meet its constraints, which is reported when not. In a
    /// declaration that is known later, once every type has its bases and its constructors.
    /// </summary>
    internal bool CheckConstraints(StructSymbol type, SyntaxNode syntax)
    {
        if (_unchecked is not null)
        {
            _unchecked.Add((type, syntax));
            return true;
        }

        GenericType generic = type.Generic!;
        for (int i = 0; i < generic.Arguments.Length; i++)
        {
            if (Unmet(generic.Parameters[i], generic.Arguments[i], generic.Parameters, generic.Arguments) is { } missing)
            {
                Error(Codes.ConstraintNotMet, syntax, generic.Arguments[i].Name, generic.Parameters[i].Name, generic.Definition.Name, missing);
                return false;
            }
        }

        return true;
    }

    private void CheckWrittenConstraints()
    {
        List<(StructSymbol Type, SyntaxNode Syntax)> written = _unchecked!;
        _unchecked = null;
        foreach ((StructSymbol type, SyntaxNode syntax) in written)
        {
            CheckConstraints(type, syntax);
        }
    }

    // What the program uses.

    /// <summary>
    /// A function of a generic type that code of the module calls: its type gets its static fields, and with a new
    /// object its virtual methods.
    /// </summary>
    private void Demand(FunctionSymbol function, bool isDispatched, bool constructs)
    {
        if (function.Owner is { Generic: not null } owner)
        {
            UseStatics(owner);
            if (constructs && function.IsClassConstructor && _module.AddLive(owner))
            {
                _live.Add(owner);
                UseVirtuals(owner, function.Generic!.RequestedBy);
            }

            if (isDispatched || function.IsAbstract || function.IsEmptyConstructor || function.FunctionKind is FunctionKind.AutomaticConstructor or FunctionKind.EnumCase)
            {
                // Its objects bring the method, or there is no function to call.
                return;
            }
        }

        Request(function);
    }

    /// <summary>The functions that the vtable and the interfaces of a class need, those of generic types among them.</summary>
    private void UseVirtuals(StructSymbol type, Place? requestedBy)
    {
        foreach (FunctionSymbol method in type.VTable)
        {
            UseGeneric(method);
        }

        foreach (FunctionSymbol method in type.Implementations.Values)
        {
            UseGeneric(method);
        }

        void UseGeneric(FunctionSymbol method)
        {
            if (method is { IsAbstract: false, Generic: not null })
            {
                FunctionSymbol own = _module.Claim(method);
                own.Generic!.RequestedBy ??= requestedBy ?? new Place(type.Declaration, type.Source!);
                Demand(own, isDispatched: false, constructs: false);
            }
        }
    }

    /// <summary>The static fields of an instance, and its static constructor, join the module the first time its code uses the type.</summary>
    internal void UseStatics(StructSymbol type)
    {
        GenericType generic = type.Generic!;
        if (_checked is not null || generic.HasParameter || !(_module.HasOthers ? (_withStatics ??= []).Add(type) : !generic.HasStatics))
        {
            return;
        }

        generic.HasStatics = true;
        GenericType definition = generic.Definition.Generic!;
        if (definition.Globals.Count == 0 && generic.Definition.StaticConstructor is null)
        {
            return;
        }

        _hasInstanceStatics = true;
        type.NeedFields();
        foreach (GlobalSymbol global in generic.Globals)
        {
            GlobalSymbol defined = _module.HasOthers ? global.DefinedIn(_module) : global;
            defined.Module = _module;
            _module.Globals.Add(defined);
            _staticFields.Enqueue(defined);
        }

        if (type.StaticConstructor is { } declared)
        {
            FunctionSymbol constructor = _module.Claim(declared);
            _module.StaticConstructors.Add(constructor);
            constructor.Generic!.RequestedBy ??= RequestedOf(type);
            if (_requested is { } waiting)
            {
                waiting.Add((constructor, false, false));
            }
            else
            {
                Request(constructor);
            }
        }
    }

    /// <summary>With several scripts, the generic types whose static fields the module defines.</summary>
    private HashSet<StructSymbol>? _withStatics;

    /// <summary>The values of the static fields of the instances used so far.</summary>
    private void BindStaticFields()
    {
        while (_staticFields.TryDequeue(out GlobalSymbol? global))
        {
            InContext(global.Owner!, global.Owner!.Generic!.StaticContext, () => BindGlobalInitializer(global));
        }
    }

    /// <summary>Static fields and constructors run in the order of their declarations, those of instances with their definition's.</summary>
    private void OrderStatics()
    {
        if (_hasInstanceStatics && _module.Reference is null)
        {
            Sort(_module.Globals);
            Sort(_module.StaticConstructors);
            foreach (StructSymbol type in (_withStatics ?? []).OrderBy(t => BinderOf(t.Source)._order).ThenBy(t => t.Location.Start))
            {
                InitializeShared(type);
            }
        }

        static void Sort<T>(List<T> symbols)
            where T : Symbol
        {
            List<T> ordered = [.. symbols.OrderBy(s => s.Location.Start)];
            symbols.Clear();
            symbols.AddRange(ordered);
        }
    }

    /// <summary>
    /// With several scripts, the static fields of a generic type are of all of them, and the first module loaded that
    /// uses the type gives them their values: when code has to do it, one more field says that it is done. For a type
    /// of another module, that code is a function apart, which runs before what this module gives its own.
    /// </summary>
    private void InitializeShared(StructSymbol type)
    {
        GlobalSymbol[] assigned = [.. _module.Globals.Where(g => g.Owner == type && g.Initializer is { Constant: null })];
        FunctionSymbol? constructor = _module.StaticConstructors.Find(c => c.Owner == type);
        if (assigned.Length == 0 && constructor is null)
        {
            return;
        }

        SourceText source = type.Source!;
        if (BinderOf(source) is var home && home != this && _context.Group?.ContainsKey(source) == true && home._withStatics?.Contains(type) == true)
        {
            // Loaded together with the module that declares it, which gives them.
            foreach (GlobalSymbol global in assigned)
            {
                global.Initializer = null;
            }

            _module.StaticConstructors.Remove(constructor!);
            return;
        }

        GlobalSymbol ready = new GlobalSymbol("<ready>", source, type.Location, TypeSymbol.Bool, isMutable: true, isPublic: false, null) { Owner = type }.DefinedIn(_module);
        _module.Globals.Add(ready);
        if (BinderOf(source) == this)
        {
            // Nobody uses the type before the module that declares it is loaded.
            _module.Ready.Add(ready);
            return;
        }

        SyntaxNode syntax = type.Declaration;
        List<BoundStatement> statements = [new BoundIf(syntax, new BoundVariableExpression(syntax, ready), new BoundReturn(syntax, null), null)];
        foreach (GlobalSymbol global in assigned)
        {
            statements.Add(Assign(global, global.Initializer!));
            global.Initializer = null;
        }

        if (constructor is not null)
        {
            _module.StaticConstructors.Remove(constructor);
            statements.Add(new BoundExpressionStatement(constructor.Declaration!, BoundCall.Create(constructor.Declaration!, constructor, [], [], null)));
        }

        statements.Add(Assign(ready, new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Bool, 1))));
        var function = new FunctionSymbol("<init>", source, type.Location, null, isPublic: false)
        {
            FunctionKind = FunctionKind.Function,
            ExportName = $"{type.Name}.<init>",
            ReturnType = TypeSymbol.Void,
            HasValueBranches = true,
        };
        _module.AddMember(function);
        var body = new BoundBlock(syntax, statements);
        _module.TypeInitializers.Add(new TypeInitializer(function, type, assigned, constructor, body));
        _bodies.Add(function, body);
        (_instances ??= []).Add(function, type.Generic!.StaticContext);

        static BoundExpressionStatement Assign(GlobalSymbol global, BoundExpression value)
        {
            SyntaxNode at = value.Syntax;
            return new(at, new BoundAssignment(at, global, value, isInitialization: true));
        }
    }

    /// <summary>
    /// The parameters whose arguments the objects of a class keep in their type: those that shared code reads from
    /// them, after those of the parents.
    /// </summary>
    internal static int StoredCount(StructSymbol? type)
    {
        int count = 0;
        for (; type is not null; type = type.Parent)
        {
            count += type.Generic?.Parameters.Count(p => p.IsStored) ?? 0;
        }

        return count;
    }
}
