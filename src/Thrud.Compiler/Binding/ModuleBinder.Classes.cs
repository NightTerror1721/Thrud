using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>Inheritance: parents and interfaces, vtables, overrides, the methods behind interfaces, and open constructors.</summary>
internal sealed partial class ModuleBinder
{
    /// <summary>
    /// The parent and the interfaces of a class, those an interface extends, and those a struct or an enum
    /// implements. The parent is a class and goes first; the rest are interfaces. In an enum, its integer type
    /// goes first.
    /// </summary>
    private void ResolveBases(StructSymbol structure)
    {
        if ((structure.Declaration is EnumDeclarationSyntax enumeration ? enumeration.Bases : (structure.Declaration as TypeDeclarationSyntax)?.Bases) is not { } bases)
        {
            return;
        }

        var binder = new Binder(this, function: null) { GenericAround = structure.Generic?.Context };
        for (int i = 0; i < bases.Types.Count; i++)
        {
            TypeSyntax syntax = bases.Types[i];
            if (i == 0 && structure.IsEnum && IntegerBase(syntax) is not null)
            {
                continue;
            }

            TypeSymbol type = binder.BindValueType(syntax);
            if (type.IsError)
            {
                continue;
            }

            string? wrong = null;
            if (type.IsAny)
            {
                wrong = "a value of any type is already one";
            }
            else if (type.Class is not { } other)
            {
                wrong = structure.IsClass ? $"{type.Name} is not a class or an interface"
                    : structure.IsEnum && type.IsInteger ? "the type of its numbers goes first" : $"{type.Name} is not an interface";
            }
            else if (!structure.IsClass && !other.IsInterface)
            {
                wrong = $"{(structure.IsEnum ? "an enum" : "a struct")} has no parent, only interfaces";
            }
            else if (structure.IsStack)
            {
                wrong = "a stack struct cannot leave the stack, so it is never the value of an interface";
            }
            else if (other.IsInterface)
            {
                if (structure.Interfaces.Contains(other))
                {
                    wrong = "it is written twice";
                }
                else
                {
                    structure.Interfaces.Add(other);
                }
            }
            else if (structure.IsInterface)
            {
                wrong = "an interface extends only interfaces";
            }
            else if (i > 0)
            {
                wrong = structure.Parent is null ? "the parent goes first" : "a class has one parent";
            }
            else if (other.IsSealed)
            {
                wrong = $"'{other.Name}' is sealed";
            }
            else if (structure.IsReadonly != other.IsReadonly)
            {
                wrong = structure.IsReadonly ? "the parent of a readonly class is another readonly class" : $"'{other.Name}' is readonly, and so must be its subclasses";
            }
            else
            {
                structure.Parent = other;
            }

            if (wrong is not null)
            {
                Error(Codes.InvalidBase, syntax, type.Name, structure.Name, wrong);
            }
        }
    }

    /// <summary>A class or an interface that reaches itself through its bases loses them, so that nothing loops.</summary>
    private void CheckInheritanceCycle(StructSymbol structure)
    {
        if (Reaches(structure, structure, []))
        {
            Error(Codes.InheritanceCycle, ((TypeDeclarationSyntax)structure.Declaration).Name, structure.Name);
            structure.Parent = null;
            structure.Interfaces.Clear();
            if (structure.Generic is { } generic)
            {
                generic.HasNoBases = true;
            }
        }

        // By definitions: a generic type that reaches itself does so with any arguments.
        static bool Reaches(StructSymbol from, StructSymbol target, HashSet<StructSymbol> seen)
        {
            if (!seen.Add(from))
            {
                return false;
            }

            if (from.Parent?.Definition is { } parent && (parent == target || Reaches(parent, target, seen)))
            {
                return true;
            }

            foreach (StructSymbol extended in from.Interfaces.Select(i => i.Definition))
            {
                if (extended == target || Reaches(extended, target, seen))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>How many classes are above it: parents come before their children.</summary>
    private static int Depth(StructSymbol structure)
    {
        int depth = 0;
        for (StructSymbol? parent = structure.Parent; parent is not null; parent = parent.Parent)
        {
            depth++;
        }

        return depth;
    }

    /// <summary>Same parameter types, with ref and out, as overloads compare them.</summary>
    private static bool SameParameters(FunctionSymbol a, FunctionSymbol b)
    {
        if (a.Parameters.Count != b.Parameters.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Parameters.Count; i++)
        {
            ParameterSymbol x = a.Parameters[i], y = b.Parameters[i];
            if (!x.Type.Settled.IsSameAs(y.Type.Settled) || (x.RefKind is RefKind.Ref or RefKind.Out) != (y.RefKind is RefKind.Ref or RefKind.Out))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The method of a parent class with this name and these parameters, the nearest one.</summary>
    private static FunctionSymbol? InheritedMethod(StructSymbol structure, FunctionSymbol method)
    {
        for (StructSymbol? type = structure.Parent; type is not null; type = type.Parent)
        {
            foreach (Symbol member in type.LookupOwn(method.Name))
            {
                if (member is FunctionSymbol { FunctionKind: FunctionKind.Method } found && SameParameters(found, method))
                {
                    return found;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The vtable of a class, after that of its parent: a new slot for each virtual or abstract method, and the
    /// slot of the method it overrides for an override. A class that is not abstract fills every slot. An
    /// interface numbers its methods instead.
    /// </summary>
    private void BuildVirtuals(StructSymbol structure)
    {
        if (!structure.IsClass)
        {
            if (structure.Interfaces.Count > 0)
            {
                Implement(structure);
            }

            return;
        }

        if (structure.Parent is null && structure.Interfaces.Count == 0 && !structure.IsInterface && !HasVirtual(structure))
        {
            return;
        }

        CheckInstances(structure);
        List<FunctionSymbol> methods = [.. structure.Members.OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method)];
        if (structure.IsInterface)
        {
            for (int i = 0; i < methods.Count; i++)
            {
                methods[i].Slot = i;
            }

            return;
        }

        var vtable = new List<FunctionSymbol>(structure.Parent?.VTable ?? []);
        foreach (FunctionSymbol method in methods)
        {
            FunctionSymbol? inherited = InheritedMethod(structure, method);
            SyntaxToken name = (SyntaxToken)method.NameToken!;
            if (inherited is null && method.IsEquality && StartsEquality(structure, method, vtable))
            {
                continue;
            }

            if (!method.IsOverride)
            {
                if (inherited is not null)
                {
                    Error(Codes.HidesParentMethod, name, method.Name, inherited.Owner!.Name,
                        inherited.IsVirtual ? "write 'override'" : $"give it another name, or make it virtual in '{inherited.Owner.Name}' and write 'override'");
                }

                if (method.IsVirtual)
                {
                    method.Slot = vtable.Count;
                    vtable.Add(method);
                }

                continue;
            }

            if (inherited is not null && IsHiddenFrom(structure, inherited))
            {
                Error(Codes.InternalToPackage, name, inherited.Owner!.Name, method.Name);
                continue;
            }

            if (inherited is not { IsVirtual: true })
            {
                Error(Codes.NothingToOverride, name, method.Name, structure.Name);
                method.IsVirtual = false;
                continue;
            }

            if (inherited.IsSealed)
            {
                Error(Codes.OverrideSealed, name, method.Name, inherited.Owner!.Name);
            }
            else if (inherited.IsReadonly && !method.IsReadonly && method.Property is null)
            {
                Error(Codes.NotReadonly, name, method.Name, inherited.Owner!.Name);
            }
            else if (!SameCoroutine(inherited, method))
            {
                Error(Codes.CoroutineMatch, name, method.Name, CoroutineKind(inherited), inherited.Owner!.Name);
            }
            else if (!inherited.ReturnType.IsSameAs(method.ReturnType) && !method.ReturnType.IsError && !inherited.ReturnType.IsError)
            {
                Error(Codes.OverrideReturnType, name, method.Name, inherited.ReturnType.Name, inherited.Owner!.Name);
            }

            if (structure.Completer is null)
            {
                TakeVisibility(inherited, method);
            }

            method.Slot = inherited.Slot;
            vtable[method.Slot] = method;
            AddDispatched(inherited, method);
        }

        structure.VTable = [.. vtable];
        if (!structure.IsAbstract)
        {
            foreach (FunctionSymbol slot in structure.VTable)
            {
                if (slot.IsAbstract)
                {
                    Error(Codes.AbstractNotImplemented, ((TypeDeclarationSyntax)structure.Declaration).Name, structure.Name, slot.Display);
                }
            }
        }

        // The method behind each method of each interface: of the class or a parent, else the default.
        foreach (StructSymbol contract in structure.AllInterfaces)
        {
            foreach (FunctionSymbol required in contract.Members.OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method))
            {
                FunctionSymbol? found = Implementation(structure, required);
                if (found is not null && IsDirect(found))
                {
                    // An automatic accessor that its class reaches as a field: the interface needs it as a function.
                    found = MakeFunction(found, required);
                }

                found ??= ImplementWithStorage(structure, required);
                if (found is null && required.IsAbstract)
                {
                    Error(Codes.InterfaceNotImplemented, ((TypeDeclarationSyntax)structure.Declaration).Name, structure.Name, required.Display, contract.Name);
                    continue;
                }

                found ??= required;
                CheckReadonly(structure, required, found);
                structure.Implementations[required] = found;
                if (found != required)
                {
                    AddDispatched(required, found);
                }
                else
                {
                    CheckOneDefault(structure, required);
                }
            }
        }
    }

    /// <summary>Two interfaces, neither of which extends the other, that bring a default for the same member.</summary>
    private void CheckOneDefault(StructSymbol structure, FunctionSymbol taken)
    {
        StructSymbol contract = taken.Owner!;
        foreach (StructSymbol other in structure.AllInterfaces)
        {
            if (other == contract)
            {
                return;
            }

            if (Implementation(other, taken) is { IsAbstract: false } && !other.IsSubtypeOf(contract) && !contract.IsSubtypeOf(other))
            {
                Error(Codes.TwoDefaults, NameOf(structure), structure.Name, taken.Name, other.Name, contract.Name);
                return;
            }
        }
    }

    /// <summary>Whether two methods run the same way when they are called: both are a <c>co fn</c> that yields the same, or none is.</summary>
    private static bool SameCoroutine(FunctionSymbol required, FunctionSymbol found) =>
        required.IsCoroutine == found.IsCoroutine
        && (required.YieldType is { } yielded ? found.YieldType is { } given && (yielded.IsError || given.IsError || yielded.IsSameAs(given)) : found.YieldType is null);

    private static string CoroutineKind(FunctionSymbol function) =>
        !function.IsCoroutine ? "plain fn" : function.YieldType is { } yielded ? $"co fn that yields {yielded.Name}" : "co fn that yields nothing";

    /// <summary>A <c>readonly fn</c> of an interface is implemented only by another, and a <c>co fn</c> too.</summary>
    private void CheckReadonly(StructSymbol structure, FunctionSymbol required, FunctionSymbol found)
    {
        TakeVisibility(structure, required, found);
        NotePublic(found, found != required && found.Owner == structure && VisibilityOf(required.Owner!) == Visibility.Public);
        if (required.IsReadonly && !found.IsReadonly && required.Property is null)
        {
            Error(Codes.NotReadonly, found.Owner == structure && found.NameToken is { } name ? name : NameOf(structure), found.Name, required.Owner!.Name);
        }
        else if (!SameCoroutine(required, found))
        {
            Error(Codes.CoroutineMatch, found.Owner == structure && found.NameToken is { } name ? name : NameOf(structure), found.Name, CoroutineKind(required), required.Owner!.Name);
        }
    }

    private static SyntaxToken NameOf(StructSymbol structure) =>
        structure.Declaration is EnumDeclarationSyntax enumeration ? enumeration.Name : ((TypeDeclarationSyntax)structure.Declaration).Name;

    private static bool HasVirtual(StructSymbol structure)
    {
        foreach (Symbol member in structure.Members)
        {
            if (member is FunctionSymbol { IsVirtual: true } or FunctionSymbol { Name: "equals" or "hash" or "toString", IsEquality: true })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A method of the class, or of a parent, that matches a method of an interface in name and parameters, with the
    /// same result or a more specific one that needs no conversion.
    /// </summary>
    private FunctionSymbol? Implementation(StructSymbol structure, FunctionSymbol required)
    {
        for (StructSymbol? type = structure; type is not null; type = type.Parent)
        {
            foreach (Symbol member in type.LookupOwn(required.Name))
            {
                if (member is FunctionSymbol { FunctionKind: FunctionKind.Method, IsPrivate: false } found
                    && SameParameters(found, required) && !IsHiddenFrom(structure, found) && Binder.KeepsRepresentation(found.ReturnType, required.ReturnType))
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static void AddDispatched(FunctionSymbol called, FunctionSymbol runs)
    {
        List<FunctionSymbol> list = called.Dispatched ??= [];
        if (!list.Contains(runs))
        {
            list.Add(runs);
        }
    }

    /// <summary>
    /// Whether each constructor of a class is open: it uses this other than to give its fields their values,
    /// or calls an open constructor with super(…) or this(…). Its bound body gives the constructors it calls.
    /// </summary>
    private void ComputeOpen(StructSymbol structure, Dictionary<FunctionSymbol, BoundBlock> bodies)
    {
        var state = new Dictionary<FunctionSymbol, bool>();
        foreach (FunctionSymbol constructor in structure.Constructors)
        {
            Open(constructor);
        }

        void Open(FunctionSymbol constructor)
        {
            if (!state.TryAdd(constructor, false))
            {
                return;
            }

            SyntaxNode? because = constructor.Declaration is ConstructorDeclarationSyntax declaration ? UseOfThis(structure, declaration) : null;
            string? reason = because is null ? null : Reason(because);
            if (reason is null && bodies.TryGetValue(constructor, out BoundBlock? body))
            {
                foreach (BoundStatement statement in body.Statements)
                {
                    if (statement is BoundExpressionStatement { Expression: BoundCall { Function.IsClassConstructor: true, Receiver: not null } call })
                    {
                        if (call.Function.Owner == structure)
                        {
                            Open(call.Function);
                        }

                        if (call.Function.IsOpen)
                        {
                            because = call.Syntax;
                            reason = call.Function.Owner == structure ? "it calls this(…) of one that is" : "it calls super(…) of one that is";
                            break;
                        }
                    }
                }
            }

            constructor.OpenReason = reason;
        }
    }

    /// <summary>Whether using a property calls an accessor, which may read any field; an automatic one that is no function does not.</summary>
    private bool RunsCode(PropertySymbol property) =>
        (property.Getter is { } getter && !IsDirect(getter)) || (property.Setter is { } setter && !IsDirect(setter));

    private bool IsDirect(FunctionSymbol accessor)
    {
        FunctionSymbol definition = accessor.Generic?.Definition ?? accessor;
        return _direct.Contains(definition)
            || (definition is { Generic: null, Module: null, IsVirtual: false } && (definition.AccessorField is not null || definition.AccessorGlobal is not null) && IsOfOther(definition));
    }

    private static string Reason(SyntaxNode because) => because switch
    {
        NameExpressionSyntax name => $"it uses the property {name.Name.ValueText}",
        InvocationSyntax { Target: NameExpressionSyntax name } => $"it calls {name.Name.ValueText}()",
        MemberAccessSyntax { Name: var name } => $"it calls this.{name.ValueText}",
        KeywordExpressionSyntax { Kind: SyntaxKind.SuperExpression } => "it uses super",
        _ => "it uses this",
    };

    /// <summary>
    /// The first place in a constructor that uses this for something other than its fields: this alone, a
    /// method of this, or super.
    /// </summary>
    private SyntaxNode? UseOfThis(StructSymbol structure, ConstructorDeclarationSyntax declaration)
    {
        var stack = new Stack<SyntaxNode>();
        if (declaration.Body is { } body)
        {
            stack.Push(body);
        }

        if (declaration.Initializers is { } initializers)
        {
            foreach (ConstructorInitializerSyntax initializer in initializers.Items)
            {
                stack.Push(initializer);
            }
        }

        while (stack.Count > 0)
        {
            SyntaxNode node = stack.Pop();
            switch (node)
            {
                case MemberAccessSyntax { Target: KeywordExpressionSyntax { Kind: SyntaxKind.ThisExpression } } access:
                    if (structure.Lookup(access.Name.ValueText) is [FieldSymbol, ..] || (structure.Lookup(access.Name.ValueText) is [PropertySymbol { IsStatic: false } own] && !RunsCode(own)))
                    {
                        continue;
                    }

                    return access;
                case KeywordExpressionSyntax { Kind: SyntaxKind.ThisExpression or SyntaxKind.SuperExpression } keyword:
                    return keyword;
                case InvocationSyntax { Target: NameExpressionSyntax { Name: var name } } invocation
                    when structure.Lookup(name.ValueText).Any(s => s is FunctionSymbol { FunctionKind: FunctionKind.Method }):
                    return invocation;
                case NameExpressionSyntax { Name: var name } named when structure.Lookup(name.ValueText) is [PropertySymbol { IsStatic: false } property] && RunsCode(property):
                    return named;

            }

            foreach (SyntaxElement child in node.Children)
            {
                if (child is SyntaxNode inner)
                {
                    stack.Push(inner);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the automatic constructor of a class does nothing that New does not: its fields all start at
    /// zero or null, and so do those of its parents. Parents are done first.
    /// </summary>
    private static void FindEmptyConstructor(StructSymbol structure)
    {
        if (structure.IsClass && !structure.IsInterface && structure.Constructors is [{ Declaration: null } automatic])
        {
            bool empty = structure.Parent is null || structure.Parent.Constructors is [{ IsEmptyConstructor: true }];
            foreach (FieldSymbol field in structure.Fields)
            {
                empty &= field.Initializer is null || IsZero(field.Initializer);
            }

            automatic.IsEmptyConstructor = empty;
        }
    }
}
