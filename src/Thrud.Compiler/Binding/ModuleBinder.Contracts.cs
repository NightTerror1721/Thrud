using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Structs and enums that implement interfaces. Their members are called directly, also in generic code, which is
/// compiled for each of them; only a value stored as an interface is boxed, in an object of a class made for it.
/// </summary>
internal sealed partial class ModuleBinder
{
    /// <summary>What a struct or an enum has for each member of each of its interfaces: its own, else the default.</summary>
    private void Implement(StructSymbol structure)
    {
        CheckInstances(structure);
        foreach (StructSymbol contract in structure.AllInterfaces)
        {
            if (contract.Members.OfType<EventSymbol>().FirstOrDefault() is { } asked)
            {
                Error(Codes.InvalidBase, NameOf(structure), contract.Name, structure.Name, $"it asks for the event '{asked.Name}', which only a class can have");
                continue;
            }

            foreach (FunctionSymbol required in contract.Members.OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method))
            {
                FunctionSymbol? found = Implementation(structure, required) ?? ImplementWithStorage(structure, required);
                if (found is null && required.IsAbstract)
                {
                    Error(Codes.InterfaceNotImplemented, NameOf(structure), structure.Name, required.Display, contract.Name);
                    continue;
                }

                found ??= required;
                CheckReadonly(structure, required, found);
                structure.Implementations[required] = found;
                if (found == required)
                {
                    CheckOneDefault(structure, required);
                }
            }
        }
    }

    // Without boxing.

    private Dictionary<(StructSymbol, FunctionSymbol), FunctionSymbol>? _defaults;
    private Dictionary<(StructSymbol, PropertySymbol), PropertySymbol>? _properties;

    /// <summary>
    /// The function that a call of a method of an interface runs on a struct or an enum: its own, or a copy of the
    /// default one with the value as <c>this</c>. Null when it has none, which its declaration reports.
    /// </summary>
    internal FunctionSymbol? ImplementationOf(StructSymbol structure, FunctionSymbol required)
    {
        structure.NeedVirtuals();
        if (!structure.Implementations.TryGetValue(required, out FunctionSymbol? found))
        {
            // Through another instance of the interface, to which its own converts by variance.
            if (structure.Implemented(required.Owner!) is not { } contract || contract == required.Owner)
            {
                return null;
            }

            return ImplementationOf(structure, MemberOf(contract, required.Generic!.Definition));
        }

        return found == required ? DefaultOf(structure, required) : found;
    }

    /// <summary>The same for a property of an interface: one whose accessors are those of the struct or the enum.</summary>
    internal PropertySymbol? ImplementationOf(StructSymbol structure, PropertySymbol required)
    {
        _properties ??= [];
        if (_properties.TryGetValue((structure, required), out PropertySymbol? known))
        {
            return known;
        }

        FunctionSymbol? getter = required.Getter is { } get ? ImplementationOf(structure, get) : null;
        FunctionSymbol? setter = required.Setter is { } set ? ImplementationOf(structure, set) : null;
        if (getter is null != required.Getter is null || setter is null != required.Setter is null)
        {
            return null;
        }

        var made = new PropertySymbol(required.Name, required.Source!, required.Location, structure, required.Declaration)
        {
            Type = required.Type,
            IsIndexer = required.IsIndexer,
            Getter = getter,
            Setter = setter,
        };
        _properties.Add((structure, required), made);
        return made;
    }

    private FunctionSymbol DefaultOf(StructSymbol structure, FunctionSymbol method)
    {
        _defaults ??= [];
        if (_defaults.TryGetValue((structure, method), out FunctionSymbol? known))
        {
            return known;
        }

        var made = new FunctionSymbol(method.Name, method.Source!, method.Location, method.Declaration, isPublic: false)
        {
            Owner = structure,
            FunctionKind = FunctionKind.Method,
            IsReadonly = method.IsReadonly,
            IsCoroutine = method.IsCoroutine,
            YieldType = method.YieldType,
            Property = method.Property,
            IsSetter = method.IsSetter,
            AccessorBody = method.AccessorBody,
            Default = method,
            ReturnType = method.ReturnType,
            Parameters = CopyOf(method.Parameters),
            ExportName = $"{structure.Name}.{method.ExportName}",
        };
        made.This = new ParameterSymbol("this", method.Source!, method.Location, structure.Type, -1, isMutable: !method.IsReadonly);
        if (method.Generic is { } generic)
        {
            // Of a generic interface: its body names the type parameters, and has its choices noted.
            made.Generic = new GenericFunction { Definition = generic.Definition, Arguments = generic.Arguments, Shared = generic.Shared, OwnStart = generic.OwnStart, Code = made };
        }

        _defaults.Add((structure, method), made);
        return made;
    }

    private static ParameterSymbol[] CopyOf(IReadOnlyList<ParameterSymbol> parameters)
    {
        var copies = new ParameterSymbol[parameters.Count];
        for (int i = 0; i < copies.Length; i++)
        {
            ParameterSymbol from = parameters[i];
            copies[i] = new ParameterSymbol(from.Name, from.Source!, from.Location, from.Type, i, from.RefKind) { IsParams = from.IsParams, Default = from.Default };
        }

        return copies;
    }

    /// <summary>A copy of a default method joins the module the first time some code calls it.</summary>
    private void UseDefault(FunctionSymbol function, SyntaxNode syntax)
    {
        if (_checked is null && function.DefaultFor is null)
        {
            if (IsOfOther(function.Default!))
            {
                // Its copy for this type would be bound with the names of the other module.
                Error(Codes.NotSupportedYet, syntax, $"calling the default '{function.Default!.Name}' of an interface of another module on a struct or an enum");
                return;
            }

            function.DefaultFor = syntax;
            _module.AddMember(function);
        }
    }

    /// <summary>Whether the method that a copy comes from has errors, which are then those of the copy too.</summary>
    private static bool HasErrors(FunctionSymbol method, DiagnosticBag diagnostics)
    {
        Text.TextSpan body = method.Declaration!.Span;
        return diagnostics.Items.Any(d => d.Severity == DiagnosticSeverity.Error && d.Span.Start >= body.Start && d.Span.End <= body.End);
    }

    // Boxes.

    /// <summary>
    /// The class of the boxes of a type, of which some code makes one: for a struct or an enum, with a method for each
    /// one of its interfaces, which calls that of the value it holds.
    /// </summary>
    internal StructSymbol UseBox(TypeSymbol held, SyntaxNode syntax)
    {
        StructSymbol box = _module.BoxFor(held);
        if (box.HasBoxes || _checked is not null)
        {
            return box;
        }

        box.HasBoxes = true;
        _live.Add(box);
        if (held.Struct is not { } structure)
        {
            return box;
        }

        structure.NeedVirtuals();
        var made = new Dictionary<FunctionSymbol, FunctionSymbol>();
        foreach (StructSymbol contract in structure.AllInterfaces)
        {
            foreach (FunctionSymbol required in contract.Members.OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method))
            {
                if (!structure.Implementations.TryGetValue(required, out FunctionSymbol? found))
                {
                    continue;
                }

                if (found == required)
                {
                    // The default one runs on the box, as on any object.
                    box.Implementations[required] = required;
                    Use(required, syntax, noHandles: true);
                    continue;
                }

                if (!made.TryGetValue(found, out FunctionSymbol? method))
                {
                    method = BoxMethod(box, required, found, IsOfOther(structure) ? syntax : structure.Declaration);
                    made.Add(found, method);
                    Use(found, syntax, noHandles: true);
                }

                box.Implementations[required] = method;
                AddDispatched(required, method);
            }
        }

        return box;
    }

    /// <summary><c>fn damage(amount: int) { this.value.damage(amount) }</c>, of a box.</summary>
    private FunctionSymbol BoxMethod(StructSymbol box, FunctionSymbol required, FunctionSymbol runs, SyntaxNode syntax)
    {
        StructSymbol structure = box.Boxed!.Struct!;
        var method = new FunctionSymbol(required.Name, structure.Source!, structure.Location, null, isPublic: false)
        {
            Owner = box,
            FunctionKind = FunctionKind.Method,
            ReturnType = runs.ReturnType,
            IsCoroutine = runs.IsCoroutine,
            YieldType = runs.YieldType,
            Parameters = CopyOf(runs.Parameters),
            ExportName = $"{box.Name}.{required.Name}",
        };
        method.This = new ParameterSymbol("this", structure.Source!, structure.Location, box.Type, -1);
        var arguments = new BoundExpression[method.Parameters.Count];
        for (int i = 0; i < arguments.Length; i++)
        {
            ParameterSymbol parameter = method.Parameters[i];
            var read = new BoundVariableExpression(syntax, parameter);
            arguments[i] = parameter.IsByReference ? new BoundReference(syntax, read, null, parameter.RefKind, parameter.Type) : read;
        }

        BoundExpression value = Binder.Unboxed(syntax, new BoundVariableExpression(syntax, method.This));
        BoundExpression call = runs.AccessorField is null ? BoundCall.Create(syntax, runs, arguments, [], value)
            : runs.IsSetter ? Binder.Set(syntax, value, runs, [], arguments[0])
            : Binder.Get(syntax, value, runs, []);
        BoundStatement body = method.ReturnType.IsVoid ? new BoundExpressionStatement(syntax, call) : new BoundReturn(syntax, call);
        _module.AddMember(method);
        LambdaBodies.Add(method, new BoundBlock(syntax, [body]));
        return method;
    }
}
