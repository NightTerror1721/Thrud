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
    private List<FunctionSymbol>? _requested = [];

    /// <summary>The instance being bound; null for other functions.</summary>
    private FunctionSymbol? _instance;

    /// <summary>For each function that binding an instance made, itself and its lambdas: the instance.</summary>
    private Dictionary<FunctionSymbol, FunctionSymbol>? _instances;

    // Declarations.

    /// <summary>The type parameters written after the name of a function, still without their constraints.</summary>
    private TypeParameterSymbol[] DeclareTypeParameters(TypeParameterListSyntax syntax)
    {
        var parameters = new List<TypeParameterSymbol>();
        foreach (TypeParameterSyntax parameter in syntax.Parameters.Items)
        {
            if (parameter.Modifier is { } modifier)
            {
                if (modifier.Kind == SyntaxKind.ConstKeyword)
                {
                    Error(Codes.NotSupportedYet, parameter, "constant parameters of generics");
                    continue;
                }

                // Variance is of types, not of functions.
                Error(Codes.ModifierNotValid, modifier, modifier.Text);
            }

            if (!TryName(parameter.Name, out string name))
            {
                continue;
            }

            if (parameters.Exists(p => p.Name == name))
            {
                Error(Codes.DuplicateParameter, parameter.Name, name);
                continue;
            }

            parameters.Add(new TypeParameterSymbol(name, _module.Tree.Source, parameter.Name.Span, parameters.Count));
        }

        return [.. parameters];
    }

    /// <summary>The constraints of a generic function: those after each parameter, and its <c>where</c> clauses.</summary>
    private void CompleteConstraints(FunctionSymbol function, Binder binder)
    {
        var syntax = (FunctionDeclarationSyntax)function.Declaration!;
        TypeParameterSymbol[] parameters = function.Generic!.Shared.Parameters;
        foreach (TypeParameterSyntax written in syntax.TypeParameters!.Parameters.Items)
        {
            if (written.Constraint is { } constraint && Array.Find(parameters, p => p.Name == written.Name.ValueText) is { } parameter)
            {
                AddConstraint(parameter, constraint, binder);
            }
        }

        foreach (WhereClauseSyntax clause in syntax.WhereClauses.Items)
        {
            if (clause.Name is not { } name || clause.Constraints is not { } constraints)
            {
                Error(Codes.NotSupportedYet, clause, "conditions on constants");
                continue;
            }

            if (Array.Find(parameters, p => p.Name == name.ValueText) is not { } parameter)
            {
                Error(Codes.UnknownTypeParameter, name, name.ValueText, function.Name);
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
        if (syntax.ConstKeyword is not null || syntax.FnKeyword is not null)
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

            if (type.Class is not { ListElement: null, MapKey: null } constraint)
            {
                Error(Codes.ConstraintInvalid, typeSyntax, type.Name, parameter.Name, "it must be a class, an interface, class, struct, enum or constructor()");
                return;
            }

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
        var key = new GenericKey(arguments, isValue);
        if (shared.Instances.TryGetValue(key, out FunctionSymbol? known))
        {
            return known;
        }

        var generic = new GenericFunction { Definition = definition, Arguments = arguments, Shared = shared, IsValue = isValue };
        var made = new FunctionSymbol(definition.Name, definition.Source!, definition.Location, definition.Declaration, isPublic: false)
        {
            Generic = generic,
            FunctionKind = definition.FunctionKind,
            Owner = definition.Owner,
            IsPrivate = definition.IsPrivate,
            IsProtected = definition.IsProtected,
            IsReadonly = definition.IsReadonly,
        };
        made.ExportName = $"{definition.ExportName}{made.TypeArgumentList}";
        shared.Instances.Add(key, made);
        if (definition.This is { } self)
        {
            made.This = new ParameterSymbol("this", self.Source!, self.Location, self.Type, -1, isMutable: self.IsMutable);
        }

        var parameters = new ParameterSymbol[definition.Parameters.Count];
        for (int i = 0; i < parameters.Length; i++)
        {
            ParameterSymbol from = definition.Parameters[i];
            TypeSymbol type = Substitute(from.Type);
            parameters[i] = new ParameterSymbol(from.Name, from.Source!, from.Location, type, i, from.RefKind)
            {
                IsParams = from.IsParams,
                Default = from.Default is { } value && value.Type.HasParameter() ? new ConstantValue(Substitute(value.Type), value.Bits) : from.Default,
            };
        }

        made.Parameters = parameters;
        made.ReturnType = Substitute(definition.ReturnType);
        return made;

        TypeSymbol Substitute(TypeSymbol type) => type.Substitute(shared.Parameters, arguments, _module)!;
    }

    /// <summary>A generic function that a body names, by a call or as a value: its code becomes a function of the module.</summary>
    /// <param name="noHandles">See <see cref="GenericUse"/>.</param>
    internal void Use(FunctionSymbol function, SyntaxNode syntax, bool noHandles)
    {
        if (function.Generic is not { } generic)
        {
            return;
        }

        if (_checked is { } definition)
        {
            definition.Generic!.Shared.Uses.Add(new GenericUse(function, syntax, noHandles));
            return;
        }

        generic.RequestedBy ??= syntax;
        if (_requested is { } waiting)
        {
            waiting.Add(function);
        }
        else
        {
            Request(function);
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
        TypeSymbol[] canonical = [.. arguments];
        if (!generic.Shared.IsExact && !(generic.IsValue && Array.IndexOf(generic.Shared.NeedsHandle, true) >= 0))
        {
            for (int i = 0; i < canonical.Length; i++)
            {
                if (canonical[i].IsReference)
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
            function.ExportName += ".<value>";
            _module.AddMember(function);
            return;
        }

        FunctionSymbol code = Construct(generic.Definition, canonical);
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
        (_instances ??= []).Add(function, function);
        BoundBlock body = new Binder(this, function).BindBody(function.Body);
        _instance = null;
        ReportInstance(function, _diagnostics, diagnostics);
        _diagnostics = diagnostics;
        return body;
    }

    /// <summary>
    /// Reports, where an instance was asked for, the first error that its types give and those of the definition
    /// do not; its warnings are those of the definition, already given.
    /// </summary>
    internal static void ReportInstance(FunctionSymbol instance, DiagnosticBag found, DiagnosticBag diagnostics)
    {
        foreach (Diagnostic diagnostic in found.Items)
        {
            if (diagnostic.Severity == DiagnosticSeverity.Error)
            {
                diagnostics.Add(new Diagnostic(
                    Codes.InstanceError, instance.Source!, instance.Generic!.RequestedBy!.Span, [instance.Name + instance.TypeArgumentList, diagnostic.Message],
                    [new RelatedLocation(diagnostic.Source, diagnostic.Span, "needed here")]));
                return;
            }
        }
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

    /// <summary>
    /// Checks every definition, finds which need the actual class of their arguments, and then makes the instances
    /// asked for so far.
    /// </summary>
    private void CheckGenerics()
    {
        foreach (FunctionSymbol definition in _module.Generics)
        {
            if (definition.Body is not { } syntax)
            {
                definition.Generic!.Shared.HasErrors = true;
                continue;
            }

            int before = _diagnostics.Items.Count;
            _checked = definition;
            _checkedLambdas.Clear();
            BoundBlock body = new Binder(this, definition).BindBody(syntax);
            _checked = null;
            FlowAnalysis.Analyze(Lowerer.Lower(definition, body), _diagnostics, _module.Tree.Source);
            foreach ((FunctionSymbol lambda, BoundBlock lambdaBody) in _checkedLambdas)
            {
                FlowAnalysis.Analyze(Lowerer.Lower(lambda, lambdaBody), _diagnostics, _module.Tree.Source);
            }

            for (int i = before; i < _diagnostics.Items.Count; i++)
            {
                definition.Generic!.Shared.HasErrors |= _diagnostics.Items[i].Severity == DiagnosticSeverity.Error;
            }
        }

        PropagateNeeds();
        CheckExpansion();
        List<FunctionSymbol> requested = _requested!;
        _requested = null;
        foreach (FunctionSymbol function in requested)
        {
            Request(function);
        }
    }

    /// <summary>
    /// To the fixed point: a definition that passes its parameter to one that takes it as a handle needs that handle
    /// too, and one that cannot pass it, or that uses an exact one, is exact.
    /// </summary>
    private void PropagateNeeds()
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (FunctionSymbol function in _module.Generics)
            {
                GenericDefinition definition = function.Generic!.Shared;
                foreach (GenericUse use in definition.Uses)
                {
                    if (definition.IsExact)
                    {
                        break;
                    }

                    GenericFunction used = use.Function.Generic!;
                    for (int i = 0; i < used.Arguments.Length && !definition.IsExact; i++)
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
    }

    /// <summary>
    /// Reports a definition that reaches itself with a type made from its own parameter, such as <c>f&lt;T&gt;</c>
    /// that calls <c>f&lt;(T, T)&gt;</c>: it would need instances without end.
    /// </summary>
    private void CheckExpansion()
    {
        // An edge goes from each parameter to those that receive it, alone or inside a larger type.
        var edges = new Dictionary<TypeParameterSymbol, List<(TypeParameterSymbol To, bool Grows, GenericUse Use)>>();
        foreach (FunctionSymbol function in _module.Generics)
        {
            foreach (GenericUse use in function.Generic!.Shared.Uses)
            {
                GenericFunction used = use.Function.Generic!;
                for (int i = 0; i < used.Arguments.Length; i++)
                {
                    TypeSymbol argument = used.Arguments[i];
                    TypeParameterSymbol to = used.Shared.Parameters[i];

                    // T? is no larger than T: its own nullable is itself.
                    bool grows = argument.NonNull.Parameter is null;
                    GenericTypes.Any(argument, from =>
                    {
                        if (!edges.TryGetValue(from, out var list))
                        {
                            edges.Add(from, list = []);
                        }

                        list.Add((to, grows, use));
                        return false;
                    });
                }
            }
        }

        var reported = new HashSet<SyntaxNode>();
        foreach ((TypeParameterSymbol from, var list) in edges)
        {
            foreach ((TypeParameterSymbol to, bool grows, GenericUse use) in list)
            {
                if (grows && Reaches(to, from, []) && reported.Add(use.Syntax))
                {
                    Error(Codes.EndlessGeneric, use.Syntax, use.Function.Name);
                    use.Function.Generic!.Shared.HasErrors = true;
                }
            }
        }

        bool Reaches(TypeParameterSymbol from, TypeParameterSymbol target, HashSet<TypeParameterSymbol> seen) =>
            from == target || (seen.Add(from) && edges.TryGetValue(from, out var next) && next.Exists(e => Reaches(e.To, target, seen)));
    }

    // Constraints.

    /// <summary>What a type lacks to be the argument of a parameter, in words; null when it meets every constraint.</summary>
    internal static string? Unmet(TypeParameterSymbol parameter, TypeSymbol argument)
    {
        TypeParameterSymbol? given = argument.Parameter;
        if (argument.IsStackOnly)
        {
            return "a type that can live outside the stack";
        }

        // Lists, maps and sets have no type of their own at run time until generic classes do.
        if (parameter.IsClass && !(argument.Class is { ListElement: null, MapKey: null } || given is { IsObject: true }))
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

        if (parameter.Base is { } parent && !Is(parent))
        {
            return $"{parent.Name} or a class that derives from it";
        }

        foreach (StructSymbol contract in parameter.Interfaces)
        {
            if (!Is(contract))
            {
                return $"a type that implements {contract.Name}";
            }
        }

        return parameter.HasConstructor && !(given is { HasConstructor: true } || HasPlainConstructor(argument)) ? "a public constructor without parameters" : null;

        bool Is(StructSymbol type) => argument.Class?.IsSubtypeOf(type) ?? given?.IsSubtypeOf(type) ?? false;
    }

    /// <summary>Whether <c>S()</c> is valid anywhere: a public constructor that takes nothing, or the automatic one when every field has a value.</summary>
    private static bool HasPlainConstructor(TypeSymbol type)
    {
        if ((type.Struct ?? type.Class) is not { IsEnum: false, IsAbstract: false, IsInterface: false, ListElement: null, MapKey: null } structure)
        {
            return false;
        }

        return structure.Constructors.Count > 0
            ? structure.Constructors.Exists(c => !c.IsPrivate && !c.IsProtected && c.Parameters.All(p => p.HasDefault || p.IsParams))
            : structure.AutomaticConstructor is { } automatic && automatic.Parameters.All(p => p.HasDefault);
    }
}
