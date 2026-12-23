using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Flow;
using Thrud.Compiler.Lowering;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Generic functions. A definition is checked once, with its type parameters as types that only have what their
/// constraints say. Each use with other type arguments asks for an instance, whose body is bound again from the
/// syntax with the actual types: a copy for each value type, and one for all references, unless the code
/// needs the actual class.
/// </summary>
internal sealed partial class ModuleBinder
{
    /// <summary>The definition being checked, whose lambdas are no functions of the module; null outside.</summary>
    private FunctionSymbol? _checked;

    /// <summary>The lambdas of the definition being checked, for its flow analysis.</summary>
    private readonly List<(FunctionSymbol Function, BoundBlock Body)> _checkedLambdas = [];

    /// <summary>The instances asked for before the definitions are checked, which decides who shares code.</summary>
    private List<(FunctionSymbol Function, bool IsDispatched, bool Constructs)>? _requested = [];

    /// <summary>The instance being bound; null for other functions.</summary>
    private FunctionSymbol? _instance;

    /// <summary>For each function that binding an instance made, itself and its lambdas: the instance.</summary>
    private Dictionary<FunctionSymbol, FunctionSymbol>? _instances;

    // Declarations.

    /// <summary>The type parameters written after the name of a function or a type, still without their constraints.</summary>
    /// <param name="around">Those of the type around, which come first.</param>
    private TypeParameterSymbol[] DeclareTypeParameters(TypeParameterListSyntax syntax, TypeParameterSymbol[] around, bool ofType)
    {
        var parameters = new List<TypeParameterSymbol>();
        foreach (TypeParameterSyntax parameter in syntax.Parameters.Items)
        {
            Variance variance = Variance.None;
            if (parameter.Modifier is { } modifier)
            {
                if (modifier.Kind == SyntaxKind.ConstKeyword)
                {
                    Error(Codes.NotSupportedYet, parameter, "constant parameters of generics");
                    continue;
                }

                if (ofType)
                {
                    variance = modifier.Kind == SyntaxKind.OutKeyword ? Variance.Out : Variance.In;
                }
                else
                {
                    // Variance is of types, not of functions.
                    Error(Codes.ModifierNotValid, modifier, modifier.Text);
                }
            }

            if (!TryName(parameter.Name, out string name))
            {
                continue;
            }

            if (parameters.Exists(p => p.Name == name) || Array.Exists(around, p => p.Name == name))
            {
                Error(Codes.DuplicateParameter, parameter.Name, name);
                continue;
            }

            parameters.Add(new TypeParameterSymbol(name, Source, parameter.Name.Span, around.Length + parameters.Count) { Variance = variance });
        }

        return [.. parameters];
    }

    /// <summary>The constraints of a generic function: those after each parameter, and its <c>where</c> clauses.</summary>
    private void CompleteConstraints(FunctionSymbol function, Binder binder)
    {
        var syntax = (FunctionDeclarationSyntax)function.Declaration!;
        GenericFunction generic = function.Generic!;
        CompleteConstraints(function.Name, generic.Shared.Parameters[generic.OwnStart..], syntax.TypeParameters!, syntax.WhereClauses.Items, binder);
    }

    /// <summary>The constraints of a generic type.</summary>
    private void CompleteConstraints(StructSymbol type)
    {
        GenericType generic = type.Generic!;
        var binder = new Binder(this, function: null) { GenericAround = generic.Context };
        if (type.Declaration is TypeDeclarationSyntax syntax)
        {
            CompleteConstraints(type.Name, generic.Parameters, syntax.TypeParameters!, syntax.WhereClauses.Items, binder);
        }
        else
        {
            CompleteConstraints(type.Name, generic.Parameters, ((EnumDeclarationSyntax)type.Declaration).TypeParameters!, [], binder);
        }
    }

    private void CompleteConstraints(string owner, TypeParameterSymbol[] parameters, TypeParameterListSyntax list, IReadOnlyList<WhereClauseSyntax> clauses, Binder binder)
    {
        foreach (TypeParameterSyntax written in list.Parameters.Items)
        {
            if (written.Constraint is { } constraint && Array.Find(parameters, p => p.Name == written.Name.ValueText) is { } parameter)
            {
                AddConstraint(parameter, constraint, binder);
            }
        }

        foreach (WhereClauseSyntax clause in clauses)
        {
            if (clause.Name is not { } name || clause.Constraints is not { } constraints)
            {
                Error(Codes.NotSupportedYet, clause, "conditions on constants");
                continue;
            }

            if (Array.Find(parameters, p => p.Name == name.ValueText) is not { } parameter)
            {
                Error(Codes.UnknownTypeParameter, name, name.ValueText, owner);
                continue;
            }

            foreach (ConstraintSyntax constraint in constraints.Items)
            {
                AddConstraint(parameter, constraint, binder);
            }
        }
    }

    private void AddConstraint(TypeParameterSymbol parameter, ConstraintSyntax syntax, Binder binder)
    {
        if (syntax.FnKeyword is not null)
        {
            Error(Codes.NotSupportedYet, syntax, "constant constraints");
            return;
        }

        if (syntax.Keyword is { } keyword)
        {
            switch (keyword.Kind)
            {
                case SyntaxKind.ClassKeyword:
                    parameter.IsClass = true;
                    break;
                case SyntaxKind.StructKeyword:
                    parameter.IsStruct = true;
                    break;
                case SyntaxKind.EnumKeyword:
                    parameter.IsEnum = true;
                    break;
                default:
                    parameter.HasConstructor = true;
                    break;
            }
        }
        else if (syntax.Type is { } typeSyntax)
        {
            TypeSymbol type = binder.BindValueType(typeSyntax);
            if (type.IsError)
            {
                return;
            }

            ViewKind view = syntax.ConstKeyword is null ? type.View : ViewKind.Const;

            if (type.IsAny)
            {
                Error(Codes.ConstraintInvalid, typeSyntax, type.Name, parameter.Name, "every type meets it");
                return;
            }

            if (type.Class is not { IsOfLanguage: false } constraint)
            {
                Error(Codes.ConstraintInvalid, typeSyntax, type.Name, parameter.Name, "it must be a class, an interface, class, struct, enum or constructor()");
                return;
            }

            if (parameter.HasType && parameter.View != view)
            {
                Error(Codes.ConstraintInvalid, syntax, constraint.Name, parameter.Name, "all its types must be const, all readonly, or none");
                return;
            }

            parameter.View = view;

            if (constraint.IsInterface)
            {
                parameter.Interfaces.Add(constraint);
            }
            else if (parameter.Base is not null)
            {
                Error(Codes.ConstraintInvalid, typeSyntax, type.Name, parameter.Name, $"it already has the class {parameter.Base.Name}");
                return;
            }
            else
            {
                parameter.Base = constraint;
            }
        }

        if ((parameter.IsStruct || parameter.IsEnum) && (parameter.IsObject || (parameter.IsStruct && parameter.IsEnum)))
        {
            Error(Codes.ConstraintInvalid, syntax, "this", parameter.Name, "no type meets it and the others");
        }
    }

    // Instances.

    /// <summary>
    /// The generic function with these type arguments, made once for each: its parameters and its result with
    /// them in place. It is no function of the module until <see cref="Request"/>.
    /// </summary>
    internal FunctionSymbol Construct(FunctionSymbol definition, TypeSymbol[] arguments, bool isValue = false)
    {
        GenericDefinition shared = definition.Generic!.Shared;
        int start = definition.Generic.OwnStart;
        FunctionSymbol from = definition;
        if (start > 0)
        {
            // A function of a type: that of the type with its arguments, and then its own.
            from = MemberOf(Instantiate(definition.Owner!.Definition, arguments[..start]), definition);
            if (!isValue && !from.Generic!.TakesTypes)
            {
                return from;
            }
        }

        var key = new GenericKey(arguments, isValue);
        if (shared.Instances.TryGetValue(key, out FunctionSymbol? known))
        {
            return known;
        }

        var generic = new GenericFunction { Definition = definition, Arguments = arguments, Shared = shared, IsValue = isValue, OwnStart = start };
        var made = new FunctionSymbol(definition.Name, definition.Source!, definition.Location, definition.Declaration, isPublic: false)
        {
            Generic = generic,
            FunctionKind = definition.FunctionKind,
            Owner = from.Owner,
            IsPrivate = definition.IsPrivate,
            IsProtected = definition.IsProtected,
            IsReadonly = definition.IsReadonly,
            IsCoroutine = definition.IsCoroutine,
        };
        made.ExportName = $"{from.ExportName}{made.TypeArgumentList}";
        shared.Instances.Add(key, made);
        if (from.This is { } self)
        {
            made.This = new ParameterSymbol("this", self.Source!, self.Location, self.Type, -1, isMutable: self.IsMutable);
        }

        var parameters = new ParameterSymbol[from.Parameters.Count];
        for (int i = 0; i < parameters.Length; i++)
        {
            ParameterSymbol given = from.Parameters[i];
            TypeSymbol type = Substitute(given.Type);
            parameters[i] = new ParameterSymbol(given.Name, given.Source!, given.Location, type, i, given.RefKind)
            {
                IsParams = given.IsParams,
                Default = given.Default is { } value && value.Type.HasParameter() ? new ConstantValue(Substitute(value.Type), value.Bits) : given.Default,
            };
        }

        made.Parameters = parameters;
        made.ReturnType = Substitute(from.ReturnType);
        if (from.YieldType is { } yielded)
        {
            made.YieldType = Substitute(yielded);
        }

        return made;

        TypeSymbol Substitute(TypeSymbol type) => type.Substitute(shared.Parameters, arguments, _module, start)!;
    }

    /// <summary>A generic function that a body names, by a call or as a value: its code becomes a function of the module.</summary>
    /// <remarks>For the other parameters, see <see cref="GenericUse"/>.</remarks>
    internal void Use(FunctionSymbol function, SyntaxNode syntax, bool noHandles, bool isDispatched = false, bool constructs = false)
    {
        if (function.Default is not null)
        {
            UseDefault(function, syntax);
            return;
        }

        if (function.Generic is null)
        {
            return;
        }

        if (_checked is { } definition)
        {
            definition.Generic!.Shared.Uses.Add(new GenericUse(function, syntax, noHandles, isDispatched, constructs));
            return;
        }

        function = _module.Claim(function);
        function.Generic!.RequestedBy ??= new Place(syntax, Source);
        if (_requested is { } waiting)
        {
            waiting.Add((function, isDispatched, constructs));
        }
        else
        {
            Demand(function, isDispatched, constructs);
        }
    }

    /// <summary>
    /// Decides the code of an instance, and adds it to the module the first time: its body is bound with those of
    /// the other functions. References become the shared type of their parameter, unless the definition is exact.
    /// </summary>
    private void Request(FunctionSymbol function)
    {
        GenericFunction generic = function.Generic!;
        if (generic.Code is not null || generic.Shared.HasErrors)
        {
            return;
        }

        TypeSymbol[] arguments = generic.Arguments;
        int constant = Array.FindIndex(arguments, a => a.View == ViewKind.Const);
        while (constant >= 0 && !generic.Shared.NeedsHandle[constant])
        {
            constant = Array.FindIndex(arguments, constant + 1, a => a.View == ViewKind.Const);
        }

        if (constant >= 0)
        {
            // It finds out whether an object is a T.
            var found = new DiagnosticBag();
            Place at = generic.RequestedBy!;
            found.Add(new Diagnostic(Codes.CastToConst, at.Source, at.Syntax.Span, [arguments[constant].Name]));
            ReportInstance(function, found);
            return;
        }

        TypeSymbol[] canonical = [.. arguments];
        if (!generic.Shared.IsExact && !(generic.IsValue && Array.IndexOf(generic.Shared.NeedsHandle, true) >= 0))
        {
            for (int i = 0; i < canonical.Length; i++)
            {
                // Strings are compared by the runtime: no code shared with objects can do it.
                if (canonical[i].IsReference && !(canonical[i].IsString && generic.Shared.Parameters[i].Interfaces.Exists(c => c.Definition == _module.Comparable)))
                {
                    canonical[i] = generic.Shared.Parameters[i].SharedType;
                }
            }
        }

        if (!generic.IsValue && canonical.AsSpan().SequenceEqual(arguments))
        {
            generic.Code = function;
            _module.AddMember(function);
            return;
        }

        bool ownCode = generic.IsValue && canonical.AsSpan().SequenceEqual(arguments) && Array.IndexOf(generic.Shared.NeedsHandle, true) >= 0;
        if (ownCode)
        {
            // A copy with the class known, which no caller has to say.
            generic.Code = function;
            if (!function.ExportName.EndsWith(".<value>", StringComparison.Ordinal))
            {
                function.ExportName += ".<value>";
            }

            _module.AddMember(function);
            return;
        }

        FunctionSymbol code = _module.Claim(Construct(generic.Definition, canonical));
        code.Generic!.RequestedBy ??= generic.RequestedBy;
        Request(code);
        generic.Code = code.Code;
    }

    /// <summary>Binds the body of an instance, apart from the diagnostics of the module.</summary>
    private BoundBlock BindInstance(FunctionSymbol function)
    {
        DiagnosticBag diagnostics = _diagnostics;
        _diagnostics = new DiagnosticBag();
        _instance = function;
        _names = BinderOf(function.Source);
        (_instances ??= []).Add(function, function);
        BoundBlock body = new Binder(this, function, function.Default?.Owner).BindBody(function.Body);
        _instance = null;
        _names = this;
        DiagnosticBag found = _diagnostics;
        _diagnostics = diagnostics;
        ReportInstance(function, found);
        return body;
    }

    internal void ReportInstance(FunctionSymbol instance, DiagnosticBag found)
    {
        if (found.Items.Count == 0 || (instance.Default is { } method && HasErrors(method.Declaration!, method.Source!)))
        {
            return;
        }

        ReportInstance(
            ((instance.Default is not null || instance.Generic!.OwnStart > 0) && instance.Owner is { } owner ? owner.Name + "." : "") + instance.Name + instance.TypeArgumentList,
            (instance.DefaultFor ?? instance.Generic!.RequestedBy)!, found);
    }

    /// <summary>Whether some code of a module has errors, already reported.</summary>
    private bool HasErrors(SyntaxNode code, SourceText source) =>
        BinderOf(source)._moduleDiagnostics.Items.Any(d => d.Severity == DiagnosticSeverity.Error && d.Source == source && d.Span.Start >= code.Span.Start && d.Span.End <= code.Span.End);

    /// <summary>
    /// Reports, where an instance was asked for, the first error that its types give and those of the definition
    /// do not; its warnings are those of the definition, already given, except that it boxes a value.
    /// </summary>
    private bool ReportInstance(string name, Place requestedBy, DiagnosticBag found)
    {
        Diagnostic? boxed = null;
        foreach (Diagnostic diagnostic in found.Items)
        {
            if (diagnostic.Descriptor == Codes.ValueBoxed)
            {
                boxed ??= diagnostic;
            }
            else if (diagnostic.Severity == DiagnosticSeverity.Error)
            {
                _moduleDiagnostics.Add(new Diagnostic(
                    Codes.InstanceError, requestedBy.Source, requestedBy.Syntax.Span, [name, diagnostic.Message],
                    [new RelatedLocation(diagnostic.Source, diagnostic.Span, "needed here")]));
                return true;
            }
        }

        if (boxed is not null && !Has(_moduleDiagnostics) && !Has(BinderOf(boxed.Source)._moduleDiagnostics))
        {
            // Unless the definition boxes a value of a type it names, which it said.
            _moduleDiagnostics.Add(boxed);
        }

        return false;

        bool Has(DiagnosticBag diagnostics) => diagnostics.Items.Any(d => d.Descriptor == Codes.ValueBoxed && d.Span == boxed.Span && d.Source == boxed.Source);
    }

    /// <summary>A lambda becomes a function of the module, unless it is in a definition, which is only checked.</summary>
    internal void AddLambdaFunction(FunctionSymbol lambda)
    {
        if (_checked is null)
        {
            _module.AddMember(lambda);
        }
    }

    /// <summary>A lambda, or the function behind a method taken as a value, with its body.</summary>
    internal void AddLambda(FunctionSymbol lambda, BoundBlock body)
    {
        if (_checked is not null)
        {
            _checkedLambdas.Add((lambda, body));
            return;
        }

        if (_instance is { } instance)
        {
            _instances!.Add(lambda, instance);
        }

        LambdaBodies.Add(lambda, body);
    }

    // Definitions.

    /// <summary>Checks every definition.</summary>
    private void CheckGenerics()
    {
        foreach (FunctionSymbol definition in _module.Generics)
        {
            if (!definition.Generic!.Shared.IsChecked)
            {
                CheckDefinition(definition);
            }
        }
    }

    /// <summary>
    /// Finds which definitions need the actual class of their arguments, those of all the modules that import each other
    /// together, and then makes the instances asked for so far.
    /// </summary>
    private static void CompleteGenerics(ModuleBinder[] binders)
    {
        PropagateNeeds([.. binders.SelectMany(b => b.Definitions())]);
        CheckExpansion(binders);
        foreach (ModuleBinder binder in binders)
        {
            binder.DemandRequested();
        }
    }

    private void DemandRequested()
    {
        List<(FunctionSymbol Function, bool IsDispatched, bool Constructs)> requested = _requested!;
        _requested = null;
        foreach ((FunctionSymbol function, bool isDispatched, bool constructs) in requested)
        {
            Demand(function, isDispatched, constructs);
        }

        foreach (StructSymbol structure in _module.Structs)
        {
            if (structure is { Generic: null, IsClass: true, IsInterface: false })
            {
                // Its parent or its interfaces may be generic, and their methods its own.
                UseVirtuals(structure, null);
            }
        }
    }

    /// <summary>Binds and analyses the body of a definition, with its parameters as types.</summary>
    private BoundBlock CheckDefinition(FunctionSymbol definition)
    {
        GenericDefinition shared = definition.Generic!.Shared;
        shared.IsChecked = true;
        if (definition is { Body: null, IsClassConstructor: false, AccessorField: null, AccessorGlobal: null, Event: null })
        {
            // Reported with the declaration.
            shared.HasErrors = true;
            return new BoundBlock(definition.Declaration!, []);
        }

        if (definition.IsClassConstructor || definition is { FunctionKind: FunctionKind.Constructor })
        {
            // It gives the fields their initial values.
            shared.Uses.Add(new GenericUse(definition.Owner!.Generic!.Context, definition.Declaration ?? (SyntaxNode)definition.Owner.Declaration, NoHandles: false));
        }

        BoundBlock? body = null;
        CheckContext(definition, () =>
        {
            body = new Binder(this, definition).BindBody(definition.Body);
            return Lowerer.Lower(definition, body);
        });
        return body!;
    }

    private void CheckContext(FunctionSymbol context, Action bind) => CheckContext(context, () =>
    {
        bind();
        return null;
    });

    /// <summary>
    /// Binds code of a definition, whose uses of generic functions are noted in it, and then analyses it with its
    /// lambdas.
    /// </summary>
    private void CheckContext(FunctionSymbol definition, Func<LoweredFunction?> bind)
    {
        int before = _diagnostics.Items.Count;
        (FunctionSymbol? around, int lambdas) = (_checked, _checkedLambdas.Count);
        _checked = definition;
        LoweredFunction? lowered = bind();
        _checked = around;
        if (lowered is not null)
        {
            StackOnlyWaits.Check(FlowAnalysis.Analyze(lowered, _diagnostics, Source), _diagnostics, Source);
        }

        for (int i = lambdas; i < _checkedLambdas.Count; i++)
        {
            (FunctionSymbol lambda, BoundBlock body) = _checkedLambdas[i];
            FlowAnalysis.Analyze(Lowerer.Lower(lambda, body), _diagnostics, Source);
        }

        _checkedLambdas.RemoveRange(lambdas, _checkedLambdas.Count - lambdas);
        for (int i = before; i < _diagnostics.Items.Count; i++)
        {
            definition.Generic!.Shared.HasErrors |= _diagnostics.Items[i].Severity == DiagnosticSeverity.Error;
        }
    }

    /// <summary>Everything that notes its uses: the generic functions, and the values written in generic types.</summary>
    private IEnumerable<FunctionSymbol> Definitions()
    {
        foreach (FunctionSymbol function in _module.Generics)
        {
            yield return function;
        }

        foreach (StructSymbol structure in _module.Structs)
        {
            if (structure.IsGenericDefinition)
            {
                yield return structure.Generic!.Context;
                yield return structure.Generic.StaticContext;
            }
        }
    }

    /// <summary>
    /// To the fixed point: a definition that passes its parameter to one that takes it as a handle needs that handle
    /// too, and one that cannot pass it, or that uses an exact one, is exact.
    /// </summary>
    private static void PropagateNeeds(FunctionSymbol[] definitions)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (FunctionSymbol function in definitions)
            {
                GenericDefinition definition = function.Generic!.Shared;
                if (!definition.IsExact && function.Owner is { IsInterface: true } && Array.IndexOf(definition.NeedsHandle, true) >= 0)
                {
                    // The default method of an interface: neither its caller nor its object has the types.
                    definition.IsExact = true;
                    changed = true;
                }

                if (!definition.IsExact && function.IsEquality && function.Owner is { IsClass: false } && Array.IndexOf(definition.NeedsHandle, true) >= 0)
                {
                    // Called by functions of the compiler, which have no types to give it.
                    definition.IsExact = true;
                    changed = true;
                }

                foreach (GenericUse use in definition.Uses)
                {
                    if (definition.IsExact)
                    {
                        break;
                    }

                    if (use.IsDispatched)
                    {
                        continue;
                    }

                    // What a class keeps in its objects, its methods read there.
                    GenericFunction used = use.Function.Generic!;
                    int first = used.ReadsFromObject && !used.Shared.IsExact ? used.OwnStart : 0;
                    for (int i = first; i < used.Arguments.Length && !definition.IsExact; i++)
                    {
                        TypeSymbol argument = used.Arguments[i];
                        if (!argument.HasParameter())
                        {
                            continue;
                        }

                        if (used.Shared.IsExact || (used.Shared.NeedsHandle[i] && (use.NoHandles || argument.Parameter is null)))
                        {
                            definition.IsExact = true;
                            changed = true;
                        }
                        else if (used.Shared.NeedsHandle[i] && !definition.NeedsHandle[argument.Parameter!.Ordinal])
                        {
                            definition.NeedsHandle[argument.Parameter.Ordinal] = true;
                            changed = true;
                        }
                    }
                }
            }
        }

        foreach (FunctionSymbol function in definitions)
        {
            GenericFunction generic = function.Generic!;
            for (int i = 0; i < generic.OwnStart && generic.ReadsFromObject && !generic.Shared.IsExact; i++)
            {
                generic.Shared.Parameters[i].IsStored |= generic.Shared.NeedsHandle[i];
            }
        }
    }

    /// <summary>
    /// Reports a definition that reaches itself with a type made from its own parameter, such as <c>f&lt;T&gt;</c>
    /// that calls <c>f&lt;(T, T)&gt;</c>: it would need instances without end.
    /// </summary>
    private static void CheckExpansion(ModuleBinder[] binders)
    {
        var expansion = new Expansion();
        foreach ((ModuleBinder binder, FunctionSymbol function) in binders.SelectMany(b => b.Definitions().Select(d => (b, d))))
        {
            foreach (GenericUse use in function.Generic!.Shared.Uses)
            {
                expansion.Add(function, use.Function.Generic!.Definition, use.Function.Generic.Arguments, use.Syntax, binder);
            }

            if (function.IsClassConstructor)
            {
                // A new object brings its virtual methods and those of its interfaces.
                StructSymbol type = function.Owner!;
                foreach (FunctionSymbol method in type.VTable.Concat(type.Implementations.Values))
                {
                    if (method.Generic is { } generic)
                    {
                        expansion.Add(function, generic.Definition, generic.Arguments, type.Declaration, binder);
                    }
                }
            }
        }

        foreach ((Symbol used, SyntaxNode syntax, ModuleBinder binder) in expansion.Endless())
        {
            binder.Error(Codes.EndlessGeneric, syntax, used is FunctionSymbol { FunctionKind: FunctionKind.Constructor, Owner: { } owner } ? owner.Name : used.Name);
            ((FunctionSymbol)used).Generic!.Shared.HasErrors = true;
        }
    }

    /// <summary>The same for a type whose bases, fields or cases have it with larger arguments: <c>class Node&lt;T&gt; { var next: Node&lt;(T, T)&gt;? }</c>.</summary>
    private static void CheckTypeExpansion(ModuleBinder[] binders)
    {
        // Before the other checks: what a type contains is only finite without the fields that this leaves without a type.
        if (!Array.Exists(binders, b => b._hasGenericTypes))
        {
            return;
        }

        var expansion = new Expansion();
        foreach ((ModuleBinder binder, StructSymbol type) in binders.SelectMany(b => b._module.Structs.Select(s => (b, s))))
        {
            binder._definitionsHaveFields = true;
            if (!type.IsGenericDefinition)
            {
                continue;
            }

            if (type.Parent is { } parent)
            {
                AddTypes(type, parent.Type, type.Declaration, binder);
            }

            foreach (StructSymbol contract in type.Interfaces)
            {
                AddTypes(type, contract.Type, type.Declaration, binder);
            }

            foreach (FieldSymbol field in type.Fields)
            {
                AddTypes(type, field.Type, Where(field), binder);
            }

            foreach (EnumCaseSymbol enumCase in type.Cases)
            {
                for (int i = 0; i < enumCase.Fields.Count; i++)
                {
                    AddTypes(type, enumCase.Fields[i].Type, enumCase.Declaration!.Fields!.Parameters[i], binder);
                }
            }
        }

        HashSet<SyntaxNode>? endless = null;
        foreach ((Symbol used, SyntaxNode syntax, ModuleBinder binder) in expansion.Endless())
        {
            binder.Error(Codes.EndlessGeneric, syntax, used.Name);
            (endless ??= []).Add(syntax);
        }

        if (endless is not null)
        {
            foreach (StructSymbol type in binders.SelectMany(b => b._module.Structs))
            {
                foreach (FieldSymbol field in type.Fields)
                {
                    if (endless.Contains(Where(field)))
                    {
                        field.Type = TypeSymbol.Error;
                    }
                }

                foreach (EnumCaseSymbol enumCase in type.Cases)
                {
                    for (int i = 0; i < enumCase.Fields.Count; i++)
                    {
                        if (endless.Contains(enumCase.Declaration!.Fields!.Parameters[i]))
                        {
                            RemoveData(type, enumCase, i);
                        }
                    }
                }
            }
        }

        // Every generic type inside a type, those in its arguments too.
        void AddTypes(StructSymbol around, TypeSymbol type, SyntaxNode syntax, ModuleBinder binder)
        {
            if (type.Declared() is { } generic)
            {
                expansion.Add(around, generic.Definition, generic.Arguments, syntax, binder);
                foreach (TypeSymbol argument in generic.Arguments)
                {
                    AddTypes(around, argument, syntax, binder);
                }

                return;
            }

            foreach (TypeSymbol? part in (TypeSymbol?[])[type.Underlying, type.ElementType, type.ListElement, type.MapKey, type.Class?.MapValue, type.GeneratorElement, type.CoroutineResult, type.Signature?.Result, .. type.Elements, .. type.Signature?.Parameters ?? []])
            {
                if (part is not null)
                {
                    AddTypes(around, part, syntax, binder);
                }
            }
        }
    }

    /// <summary>Which parameters of a generic function or type reach which, alone or inside a larger type.</summary>
    private sealed class Expansion
    {
        private readonly Dictionary<(Symbol, int), List<((Symbol, int) To, bool Grows, SyntaxNode Syntax, ModuleBinder Binder)>> _edges = [];

        public void Add(Symbol around, Symbol used, TypeSymbol[] arguments, SyntaxNode syntax, ModuleBinder binder)
        {
            for (int i = 0; i < arguments.Length; i++)
            {
                TypeSymbol argument = arguments[i];
                (Symbol, int) to = (used, i);

                // T? is no larger than T: its own nullable is itself.
                bool grows = argument.NonNull.Parameter is null;
                GenericTypes.Any(argument, part =>
                {
                    (Symbol, int) from = (around, part.Parameter!.Ordinal);
                    if (!_edges.TryGetValue(from, out var list))
                    {
                        _edges.Add(from, list = []);
                    }

                    list.Add((to, grows, syntax, binder));
                    return false;
                });
            }
        }

        /// <summary>The uses that make a larger type each time around, once for each place.</summary>
        public IEnumerable<(Symbol Used, SyntaxNode Syntax, ModuleBinder Binder)> Endless()
        {
            var reported = new HashSet<SyntaxNode>();
            foreach (((Symbol, int) from, var list) in _edges)
            {
                foreach (((Symbol, int) to, bool grows, SyntaxNode syntax, ModuleBinder binder) in list)
                {
                    if (grows && Reaches(to, from, []) && reported.Add(syntax))
                    {
                        yield return (to.Item1, syntax, binder);
                    }
                }
            }
        }

        private bool Reaches((Symbol, int) from, (Symbol, int) target, HashSet<(Symbol, int)> seen) =>
            from == target || (seen.Add(from) && _edges.TryGetValue(from, out var next) && next.Exists(e => Reaches(e.To, target, seen)));
    }

    // Constraints.

    /// <summary>What a type lacks to be the argument of a parameter, in words; null when it meets every constraint.</summary>
    /// <param name="parameters">All the parameters, which its constraints may name, and with them their arguments.</param>
    internal string? Unmet(TypeParameterSymbol parameter, TypeSymbol argument, TypeParameterSymbol[] parameters, TypeSymbol[] arguments)
    {
        TypeParameterSymbol? given = argument.Parameter;
        if (argument.IsStackOnly)
        {
            return "a type that can live outside the stack";
        }

        // Lists, maps, sets and generators have no type of their own at run time.
        if (parameter.IsClass && !(argument.Class is { IsOfLanguage: false, IsAny: false } || given is { IsObject: true }))
        {
            return "a class or an interface that a module declares";
        }

        if (parameter.IsStruct && !(given is null ? !argument.IsReference && !argument.IsNullable : given.IsStruct || given.IsEnum))
        {
            return "a value type that is not nullable";
        }

        if (parameter.IsEnum && !(argument.IsSimpleEnum || given is { IsEnum: true }))
        {
            return "an enum without data";
        }

        if (parameter.Base is { } parent && WithArguments(parent) is var needed && !Is(needed))
        {
            return $"{Seen(needed)} or a class that derives from it";
        }

        foreach (StructSymbol written in parameter.Interfaces)
        {
            StructSymbol contract = WithArguments(written);
            if (!Is(contract) && !(contract.Definition == _module.Comparable && Binder.IsOrdered(argument) && contract.Generic!.Arguments[0].Writable == argument))
            {
                return $"a type that implements {Seen(contract)}";
            }
        }

        if (parameter.HasConstructor && argument.View == ViewKind.Const && argument.Writable != argument)
        {
            // The constructor could keep the object, and change it.
            return "a type whose new objects are its values, which those of a const type are not";
        }

        return parameter.HasConstructor && !(given is { HasConstructor: true } || HasPlainConstructor(argument)) ? "a public constructor without parameters" : null;

        StructSymbol WithArguments(StructSymbol type) => type.Type.Substitute(parameters, arguments, _module)!.Class!;

        // What the constraints give can change it.
        bool Is(StructSymbol type) => IsSeen() && ((argument.Class ?? argument.Struct)?.IsSubtypeOf(type) ?? given?.IsSubtypeOf(type) ?? false);

        // A readonly one takes any value, which it only reads; a const one those that no one can change.
        bool IsSeen() => parameter.View switch
        {
            ViewKind.Writable => !argument.IsView,
            ViewKind.Const => argument.As(ViewKind.Const) == argument,
            _ => true,
        };

        string Seen(StructSymbol type) => parameter.View switch { ViewKind.Const => "const ", ViewKind.Readonly => "readonly ", _ => "" } + type.Name;
    }

    /// <summary>Whether <c>S()</c> is valid anywhere: a public constructor that takes nothing, or the automatic one when every field has a value.</summary>
    private bool HasPlainConstructor(TypeSymbol type)
    {
        if ((type.Struct ?? type.Class) is not { IsEnum: false, IsAbstract: false, IsInterface: false, IsOfLanguage: false } structure)
        {
            return false;
        }

        return structure.Constructors.Count > 0
            ? structure.Constructors.Exists(c => !c.IsPrivate && !c.IsProtected && !IsOfOtherPackage(c) && c.Parameters.All(p => p.HasDefault || p.IsParams))
            : structure.AutomaticConstructor is { } automatic && automatic.Parameters.All(p => p.HasDefault);
    }
}
