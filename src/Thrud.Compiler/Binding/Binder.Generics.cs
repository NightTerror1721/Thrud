using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Generic functions in a body: the type arguments of a call, written or deduced, what can be done with a value
/// whose type is a parameter, and the choices that a definition records for its instances.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>
    /// The generic function around the code, a definition or an instance, also from its lambdas; null for other
    /// code. Set apart for a definition whose signature is being bound, before there is a body.
    /// </summary>
    internal FunctionSymbol? GenericAround { get; set; }

    /// <summary>Whether the code is bound again with actual types: the definition was already checked.</summary>
    private bool IsInstance => GenericAround is { IsGenericDefinition: false };

    /// <summary>The type parameter with this name of the function being bound; null for none.</summary>
    private TypeParameterSymbol? TypeParameter(string name)
    {
        if (_enclosing is null && GenericAround?.Generic is { } generic)
        {
            foreach (TypeParameterSymbol parameter in generic.Shared.Parameters)
            {
                if (parameter.Name == name)
                {
                    return parameter;
                }
            }
        }

        return null;
    }

    /// <summary>What a type parameter stands for here: itself in the definition, its argument in an instance.</summary>
    private TypeSymbol TypeOf(TypeParameterSymbol parameter) => GenericAround!.Generic!.Arguments[parameter.Ordinal];

    /// <summary>A type found while checking the definition, with the arguments of the instance being bound.</summary>
    private TypeSymbol InInstance(TypeSymbol type)
    {
        GenericFunction generic = GenericAround!.Generic!;
        return type.Substitute(generic.Shared.Parameters, generic.Arguments, _owner.Module)!;
    }

    // Choices.

    /// <summary>In an instance, the function that the definition chose for this call or value, with the actual types.</summary>
    private FunctionSymbol? Recorded(SyntaxNode syntax, string name)
    {
        if (GenericAround is not { IsGenericDefinition: false } instance || !instance.Generic!.Shared.Choices.TryGetValue((syntax, name), out FunctionSymbol? chosen))
        {
            return null;
        }

        return chosen.Generic is { } generic ? _owner.Construct(generic.Definition, [.. generic.Arguments.Select(InInstance)], generic.IsValue) : chosen;
    }

    /// <summary>In a definition, keeps the function chosen for its instances.</summary>
    private void Record(SyntaxNode syntax, string name, FunctionSymbol function)
    {
        if (GenericAround is { IsGenericDefinition: true } definition
            && function.FunctionKind is not (FunctionKind.Value or FunctionKind.Intrinsic or FunctionKind.Inline))
        {
            definition.Generic!.Shared.Choices[(syntax, name)] = function;
        }
    }

    /// <summary>
    /// The type of a local without a written one: in an instance, the one it has in the definition, since a value
    /// may be narrower with the actual types, such as a <c>T</c> known not to be null when <c>T</c> is <c>int?</c>.
    /// </summary>
    private BoundExpression WithRecordedType(SyntaxNode syntax, BoundExpression value)
    {
        if (GenericAround is not { } around || value.Type.IsError)
        {
            return value;
        }

        Dictionary<SyntaxNode, TypeSymbol> types = around.Generic!.Shared.LocalTypes;
        if (around.IsGenericDefinition)
        {
            if (value.Type.HasParameter() || (value.Type.IsView && Array.Exists(around.Generic.Shared.Parameters, p => p.View != ViewKind.Writable)))
            {
                // Also what a T that is only read gives, which could be changed in an instance for a type without the view.
                types[syntax] = value.Type;
            }

            return value;
        }

        return types.TryGetValue(syntax, out TypeSymbol? type) ? Convert(value, InInstance(type), value.Syntax, isExplicit: false) : value;
    }

    // Type arguments.

    /// <summary>What the arguments of a call say so far about the type parameters of a function.</summary>
    /// <param name="ofOwner">The type arguments of the type around are deduced too; otherwise they are known.</param>
    private sealed class Deduction(FunctionSymbol function, bool ofOwner)
    {
        public FunctionSymbol Function { get; } = function;

        /// <summary>The first parameter to deduce.</summary>
        public int Start { get; } = ofOwner ? 0 : function.Generic!.OwnStart;

        public TypeParameterSymbol[] Parameters { get; } = function.Generic!.Shared.Parameters;

        public TypeSymbol?[] Types { get; } =
            [.. function.Generic!.Arguments.Select((a, i) => !ofOwner && i < function.Generic.OwnStart ? a : null)];

        /// <summary>For each parameter, whether only number literals gave its type, which can still take another.</summary>
        private readonly bool[] _fromLiteral = new bool[function.Generic!.Arguments.Length];

        /// <summary>The types known only from values that receive them, which can still become narrower.</summary>
        private readonly bool[] _receives = new bool[function.Generic!.Arguments.Length];

        /// <summary>The first parameter that got two types, with them.</summary>
        public (TypeParameterSymbol Parameter, TypeSymbol First, TypeSymbol Second)? Conflict { get; private set; }

        /// <summary>Matches the type of a parameter with that of its argument.</summary>
        /// <param name="receives">
        /// The value given receives values of the type, as a <c>Sink&lt;T&gt;</c> does: one for a wider type serves too.
        /// </param>
        public void Add(TypeSymbol pattern, TypeSymbol actual, bool isLiteral = false, bool receives = false)
        {
            if (actual.IsError || actual.Special == SpecialType.Null || !actual.HasValue)
            {
                return;
            }

            if (pattern.IsView && actual.IsView && pattern.Writable != pattern)
            {
                // readonly T from a readonly Orc: T is Orc.
                (pattern, actual) = (pattern.Writable, actual.Writable);
            }

            actual = actual.Named.Settled;

            if (pattern.Declared() is { HasParameter: true } wanted)
            {
                if (InstanceIn(actual.NonNull, wanted.Definition) is { } found)
                {
                    for (int i = 0; i < wanted.Arguments.Length; i++)
                    {
                        Add(wanted.Arguments[i], found.Arguments[i], receives: receives != (wanted.Parameters[i].Variance == Variance.In));
                    }
                }

                return;
            }

            switch (pattern.Special)
            {
                case SpecialType.TypeParameter when pattern.Parameter!.Ordinal >= Start && pattern.Parameter.Ordinal < Parameters.Length && Parameters[pattern.Parameter.Ordinal] == pattern.Parameter:
                    Merge(pattern.Parameter.Ordinal, actual, isLiteral, receives);
                    break;
                case SpecialType.Nullable:
                    Add(pattern.Underlying!, actual.NonNull, isLiteral, receives);
                    break;
                case SpecialType.Array when actual.IsArray:
                case SpecialType.Span when actual.IsSpan || actual.IsArray || actual.IsFixedArray:
                    Add(pattern.ElementType!, actual.ElementType!);
                    break;
                case SpecialType.Span when actual.IsList:
                    Add(pattern.ElementType!, actual.ListElement!);
                    break;
                case SpecialType.FixedArray when actual.IsFixedArray && actual.FixedLength == pattern.FixedLength:
                    Add(pattern.ElementType!, actual.ElementType!);
                    break;
                case SpecialType.Class when pattern.IsList && actual.IsList:
                    Add(pattern.ListElement!, actual.ListElement!);
                    break;
                case SpecialType.Class when pattern.IsGenerator && actual.NonNull.IsGenerator:
                    Add(pattern.GeneratorElement!, actual.NonNull.GeneratorElement!, receives: receives);
                    break;
                case SpecialType.Class when pattern.IsCoroutine && actual.NonNull.IsCoroutine:
                    Add(pattern.CoroutineResult!, actual.NonNull.CoroutineResult!, receives: receives);
                    break;
                case SpecialType.Class when (pattern.IsSet && actual.IsSet) || (pattern.IsMap && actual.IsMap):
                    Add(pattern.MapKey!, actual.MapKey!);
                    if (pattern.IsMap)
                    {
                        Add(pattern.MapValue!, actual.MapValue!);
                    }

                    break;
                case SpecialType.Tuple when actual.IsTuple && actual.Elements.Count == pattern.Elements.Count:
                    for (int i = 0; i < pattern.Elements.Count; i++)
                    {
                        Add(pattern.Elements[i], actual.Elements[i]);
                    }

                    break;
                case SpecialType.Function when actual.NonNull is { IsFunction: true, Signature: { } given } && given.Sort == pattern.Signature!.Sort && given.Parameters.Count == pattern.Signature.Parameters.Count:
                    for (int i = 0; i < given.Parameters.Count; i++)
                    {
                        Add(pattern.Signature.Parameters[i], given.Parameters[i], receives: pattern.IsEvent ? receives : !receives);
                    }

                    Add(pattern.Signature.Result, given.Result, receives: receives);
                    break;
            }
        }

        /// <summary>The instance of a generic type that a type is, or that it has as a parent or an interface.</summary>
        private static GenericType? InstanceIn(TypeSymbol type, StructSymbol definition)
        {
            if (type.Parameter is { } parameter)
            {
                return (parameter.Base is { } known ? InstanceIn(known.Type, definition) : null)
                    ?? parameter.Interfaces.Select(i => InstanceIn(i.Type, definition)).FirstOrDefault(i => i is not null);
            }

            for (StructSymbol? around = type.Struct ?? type.Class; around is not null; around = around.Parent)
            {
                if (around.Definition == definition)
                {
                    return around.Generic;
                }
            }

            return definition.IsInterface ? type.Class?.AllInterfaces.FirstOrDefault(i => i.Definition == definition)?.Generic : null;
        }

        private void Merge(int ordinal, TypeSymbol type, bool isLiteral, bool receives)
        {
            TypeSymbol? known = Types[ordinal];
            if (known is null || (_fromLiteral[ordinal] && !isLiteral && Takes(type, known)))
            {
                Types[ordinal] = type;
                _fromLiteral[ordinal] = isLiteral;
                _receives[ordinal] = receives;
                return;
            }

            if (receives && _receives[ordinal] && KeepsRepresentation(type, known))
            {
                // Both receive: what the narrower one takes, the other does too.
                Types[ordinal] = type;
                return;
            }

            if (_receives[ordinal] && !receives && KeepsRepresentation(type, known))
            {
                // A value that what is known receives.
                Types[ordinal] = type;
                _receives[ordinal] = false;
                return;
            }

            if (receives && KeepsRepresentation(known, type))
            {
                return;
            }

            if (known.IsSameAs(type) || (isLiteral && !_fromLiteral[ordinal] && Takes(known, type)) || Accepts(known, type))
            {
                return;
            }

            if (Accepts(type, known))
            {
                Types[ordinal] = type;
                return;
            }

            Conflict ??= (Parameters[ordinal], known, type);
        }

        /// <summary>Whether a literal of the second type can be of the first: 1 can be a float, but 1.5 cannot be an int.</summary>
        private static bool Takes(TypeSymbol to, TypeSymbol literal) => to.NonNull.IsNumeric && (to.NonNull.IsFloat || !literal.IsFloat);

        /// <summary>Whether a value of the second type converts by itself to the first.</summary>
        private static bool Accepts(TypeSymbol to, TypeSymbol from) =>
            from.Nullable == to || (!from.IsAggregate && !to.IsAggregate && Conversions.IsImplicit(from, to)) || FunctionValueConverts(from, to) || VariantTypes.ValueConverts(from, to);
    }

    private TypeSymbol? Known(Deduction deduction, TypeSymbol type) => type.Substitute(deduction.Parameters, deduction.Types, _owner.Module, deduction.Start);

    /// <summary>The name of a function in messages: for a constructor, that of its type.</summary>
    private static string NameOf(FunctionSymbol function) =>
        function is { FunctionKind: FunctionKind.Constructor or FunctionKind.AutomaticConstructor, Owner: { } owner } ? owner.Definition.Name : function.Name;

    /// <summary>The function with the type arguments deduced; null when one is missing or does not fit, which is reported if asked.</summary>
    private FunctionSymbol? Complete(Deduction deduction, SyntaxNode? reportAt)
    {
        FunctionSymbol definition = deduction.Function;
        if (deduction.Conflict is var (parameter, first, second))
        {
            if (reportAt is not null)
            {
                Error(Codes.DeducedTypes, reportAt, parameter.Name, NameOf(definition), first.Name, second.Name);
            }

            return null;
        }

        var arguments = new TypeSymbol[deduction.Types.Length];
        for (int i = 0; i < arguments.Length; i++)
        {
            if (deduction.Types[i] is not { } type)
            {
                if (reportAt is not null)
                {
                    Error(Codes.CannotDeduce, reportAt, deduction.Parameters[i].Name, i < definition.Generic!.OwnStart ? definition.Owner!.Definition.Name : NameOf(definition));
                }

                return null;
            }

            arguments[i] = type;
        }

        return MeetsConstraints(definition, arguments, deduction.Start, reportAt) ? _owner.Construct(definition.Generic!.Definition, arguments) : null;
    }

    private bool MeetsConstraints(FunctionSymbol definition, TypeSymbol[] arguments, int start, SyntaxNode? reportAt)
    {
        if (IsInstance)
        {
            // Checked with the definition: what its parameters promise, its arguments give.
            return true;
        }

        TypeParameterSymbol[] parameters = definition.Generic!.Shared.Parameters;
        for (int i = start; i < arguments.Length; i++)
        {
            if (_owner.Unmet(parameters[i], arguments[i], parameters, arguments) is { } missing)
            {
                if (reportAt is not null)
                {
                    Error(Codes.ConstraintNotMet, reportAt, arguments[i].Name, parameters[i].Name, i < definition.Generic.OwnStart ? definition.Owner!.Definition.Name : NameOf(definition), missing);
                }

                return false;
            }
        }

        return true;
    }

    /// <summary>The type arguments written; null after an error in one.</summary>
    private TypeSymbol[]? BindTypeArguments(TypeArgumentListSyntax written)
    {
        IReadOnlyList<SyntaxNode> items = written.Arguments.Items;
        var arguments = new TypeSymbol[items.Count];
        bool failed = false;
        for (int i = 0; i < arguments.Length; i++)
        {
            if (items[i] is TypeSyntax type)
            {
                arguments[i] = BindValueType(type);
            }
            else
            {
                Error(Codes.NotSupportedYet, items[i], "constant arguments of generics");
                arguments[i] = TypeSymbol.Error;
            }

            failed |= arguments[i].IsError;
        }

        return failed ? null : arguments;
    }

    /// <summary><c>Pool&lt;Bullet&gt;</c> where a type is written.</summary>
    private TypeSymbol BindGenericType(SyntaxNode syntax, SyntaxToken name, TypeArgumentListSyntax written)
    {
        switch (Lookup(name.ValueText))
        {
            case StructSymbol structure:
                NoteUse(structure, name);
                return InstanceOf(structure, written, syntax)?.Type ?? TypeSymbol.Error;
            case null when name.ValueText is "List" or "Span" or "Set" or "Map" or "Generator" or "Coroutine":
                Error(Codes.TypeArgumentCount, written, name.ValueText, name.ValueText == "Map" ? 2 : 1, written.Arguments.Items.Count);
                break;
            case null when TypeSymbol.FromName(name.ValueText) is null:
                Error(Codes.NotSupportedYet, name, $"the type '{name.ValueText}'");
                break;
            case null or TypeParameterSymbol:
                Error(Codes.NotGeneric, written, name.ValueText);
                break;
            default:
                Error(Codes.NotAType, name, name.ValueText);
                break;
        }

        return TypeSymbol.Error;
    }

    /// <summary>The generic type with the type arguments written; null after an error.</summary>
    private StructSymbol? InstanceOf(StructSymbol structure, TypeArgumentListSyntax written, SyntaxNode syntax)
    {
        TypeSymbol[]? arguments = BindTypeArguments(written);
        if (structure.Generic is not { } generic)
        {
            Error(Codes.NotGeneric, written, structure.Name);
            return null;
        }

        int count = written.Arguments.Items.Count;
        if (count != generic.Parameters.Length)
        {
            Error(Codes.TypeArgumentCount, written, structure.Name, generic.Parameters.Length, count);
            return null;
        }

        if (arguments is null)
        {
            return null;
        }

        StructSymbol made = _owner.Instantiate(structure.Definition, arguments);
        made.Generic!.RequestedBy ??= new Place(syntax, Source);

        // Inside an instance, checked with the definition.
        return IsInstance || made.IsGenericDefinition || _owner.CheckConstraints(made, syntax) ? made : null;
    }

    /// <summary>The generic type that a name with type arguments gives, without reporting why it is none.</summary>
    internal StructSymbol? DeclaredTypeNamed(ExpressionSyntax syntax)
    {
        (object? found, TypeArgumentListSyntax? written) = syntax switch
        {
            GenericNameExpressionSyntax { Name: { IsMissing: false } name } generic => (Lookup(name.ValueText), generic.TypeArguments),
            MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: { } arguments, Name: { IsMissing: false } name } member when ModuleNamed(member.Target) is { } module =>
                (MembersOf(module, name.ValueText, out _) is [StructSymbol inside] ? inside : null, arguments),
            _ => (null, null),
        };
        return found is StructSymbol { Generic: not null } structure ? _owner.Quietly(() => InstanceOf(structure, written!, syntax)) : null;
    }

    /// <summary>The last type before a dot that had an error, reported once although it is looked at again.</summary>
    private SyntaxNode? _rejected;

    /// <summary><c>Pool&lt;Bullet&gt;</c> before a dot.</summary>
    private StructSymbol? StaticInstance(StructSymbol structure, TypeArgumentListSyntax written, ExpressionSyntax syntax)
    {
        if (syntax == _rejected)
        {
            return null;
        }

        StructSymbol? made = InstanceOf(structure, written, syntax);
        if (made is null)
        {
            _rejected = syntax;
        }
        else
        {
            _owner.UseStatics(made);
        }

        return made;
    }

    /// <summary>
    /// Whether a type named before a dot is generic and has no type arguments, also inside its own definition: only
    /// a call can deduce them.
    /// </summary>
    private static bool LacksArguments(ExpressionSyntax syntax, StructSymbol structure) =>
        structure.IsGenericDefinition && Unparenthesize(syntax) is NameExpressionSyntax;

    /// <summary>The candidates that take the type arguments written, with them; null after an error.</summary>
    private List<Symbol>? WithTypeArguments(string name, IReadOnlyList<Symbol> candidates, TypeArgumentListSyntax written)
    {
        TypeSymbol[]? arguments = BindTypeArguments(written);
        int count = written.Arguments.Items.Count;
        List<FunctionSymbol> generic = [.. candidates.OfType<FunctionSymbol>().Where(f => f.TakesTypeArguments)];
        if (generic.Count == 0)
        {
            Error(Codes.NotGeneric, written, name);
            return null;
        }

        List<FunctionSymbol> fitting = [.. generic.Where(f => f.Generic!.Arguments.Length - f.Generic.OwnStart == count)];
        if (fitting.Count == 0)
        {
            Error(Codes.TypeArgumentCount, written, name, generic[0].Generic!.Arguments.Length - generic[0].Generic!.OwnStart, count);
            return null;
        }

        if (arguments is null)
        {
            return null;
        }

        var made = new List<Symbol>();
        foreach (FunctionSymbol function in fitting)
        {
            GenericFunction own = function.Generic!;
            TypeSymbol[] all = own.OwnStart == 0 ? arguments : [.. own.Arguments.AsSpan(0, own.OwnStart), .. arguments];
            if (MeetsConstraints(function, all, own.OwnStart, fitting.Count == 1 ? written : null))
            {
                made.Add(_owner.Construct(own.Definition, all));
            }
        }

        if (made.Count == 0 && fitting.Count > 1)
        {
            Error(Codes.NoMatchingOverload, written, name, string.Join(", ", arguments.Select(a => a.Name)));
        }

        return made.Count == 0 ? null : made;
    }

    /// <summary>
    /// The candidates of a call with overloads, each generic one with the type arguments that the arguments give
    /// it; those that they do not fit are left out.
    /// </summary>
    private List<Symbol> Deduced(IReadOnlyList<Symbol> candidates, List<Argument> arguments, SyntaxNode syntax, bool deducesOwner)
    {
        var made = new List<Symbol>(candidates.Count);
        foreach (Symbol candidate in candidates)
        {
            var function = (FunctionSymbol)candidate;
            if (!(deducesOwner && function.Owner!.IsGenericDefinition) && !function.TakesTypeArguments)
            {
                made.Add(function);
                continue;
            }

            if (MapArguments(function, arguments, report: false, syntax) is not { } map)
            {
                continue;
            }

            var deduction = new Deduction(function, deducesOwner);
            for (int i = 0; i < arguments.Count; i++)
            {
                Deduce(deduction, map[i] < 0 ? function.Parameters[~map[i]].Type.ElementType! : function.Parameters[map[i]].Type, arguments[i].Value);
            }

            if (Complete(deduction, reportAt: null) is { } complete)
            {
                made.Add(complete);
            }
        }

        return made;
    }

    private static void Deduce(Deduction deduction, TypeSymbol pattern, BoundExpression value)
    {
        if (value is not BoundErrorExpression)
        {
            deduction.Add(pattern, value.Type, value is BoundLiteral { Adaptable: not null });
        }
    }

    /// <summary>
    /// A lambda for a parameter whose function type is not whole yet: the types known give its parameters theirs,
    /// and its result gives the others.
    /// </summary>
    private BoundExpression BindDeducedLambda(LambdaExpressionSyntax lambda, TypeSymbol pattern, Deduction deduction)
    {
        if (Known(deduction, pattern) is { } whole || pattern.NonNull.Signature is not { } signature)
        {
            return BindLambda(lambda, Known(deduction, pattern));
        }

        return BindLambda(lambda, null, [.. signature.Parameters.Select(p => Known(deduction, p))]);
    }

    /// <summary><c>[a, b]</c> for a parameter such as <c>T[]</c> or <c>Span&lt;T&gt;</c>: the items say what <c>T</c> is.</summary>
    private BoundExpression BindDeducedItems(CollectionExpressionSyntax syntax, TypeSymbol pattern)
    {
        if (syntax.Elements.Items.Count == 0 || pattern.NonNull is not ({ IsArray: true } or { IsSpan: true } or { IsFixedArray: true }))
        {
            return BindValue(syntax, null);
        }

        if (BindInferredItems(syntax) is not { } items)
        {
            return new BoundErrorExpression(syntax);
        }

        if (pattern.NonNull.IsArray)
        {
            return items;
        }

        TypeSymbol element = items.Type.ElementType!;
        List<BoundExpression> values = [.. items.Elements.Select(e => e.Value)];
        if (pattern.IsSpan)
        {
            // In the memory of the frame, as when the type is known, unless it is too large.
            return (long)values.Count * Math.Max(1, element.Slots) <= MaxFixedSlots
                ? ParamsSpan(syntax, element.SpanOf, values)
                : NewList(syntax, element.ListOf, items, items.Length);
        }

        return new BoundAggregate(syntax, element.FixedArrayOf(values.Count), values, []);
    }

    /// <summary>A generic function named as a value, with the type arguments that the expected type gives it.</summary>
    private FunctionSymbol? DeducedFrom(FunctionSymbol definition, TypeSymbol? expected, SyntaxNode? reportAt)
    {
        var deduction = new Deduction(definition, ofOwner: false);
        if (expected?.Signature is { } signature && signature.Parameters.Count == definition.Parameters.Count)
        {
            for (int i = 0; i < signature.Parameters.Count; i++)
            {
                deduction.Add(definition.Parameters[i].Type, signature.Parameters[i]);
            }

            deduction.Add(definition.ReturnType, signature.Result);
        }

        return Complete(deduction, reportAt);
    }

    /// <summary><c>f&lt;int&gt;</c> as a value: what the name stands for, written alone or after its module.</summary>
    private BoundExpression BindGenericName(ExpressionSyntax syntax, SyntaxToken nameToken, TypeArgumentListSyntax typeArguments, object? found, TypeSymbol? target)
    {
        string name = nameToken.ValueText;
        switch (found)
        {
            case IReadOnlyList<Symbol> overloads:
                return WithTypeArguments(name, overloads, typeArguments) is { } candidates
                    ? BindFunctionValue(syntax, name, candidates, target)
                    : new BoundErrorExpression(syntax);
            case null when TypeSymbol.FromName(name) is null && name is not ("List" or "Array" or "Map" or "Set" or "Span"):
                Error(Codes.UndefinedName, nameToken, name);
                break;
            case StructSymbol structure when structure.Generic is not null:
                if (syntax != _rejected && InstanceOf(structure, typeArguments, syntax) is not null)
                {
                    Error(Codes.NotSupportedYet, syntax, "types as values");
                }

                break;
            case null:
                Error(Codes.NotSupportedYet, syntax, "types as values");
                break;
            default:
                Error(Codes.NotGeneric, typeArguments, name);
                break;
        }

        return new BoundErrorExpression(syntax);
    }

    /// <summary><c>f&lt;int&gt;(…)</c>.</summary>
    private BoundExpression BindGenericCall(InvocationSyntax syntax, GenericNameExpressionSyntax callee)
    {
        string name = callee.Name.ValueText;
        return BindGenericCallOf(syntax, callee, callee.Name, callee.TypeArguments, Lookup(name));
    }

    /// <summary>The same of what a name stands for, written alone or after its module.</summary>
    private BoundExpression BindGenericCallOf(InvocationSyntax syntax, ExpressionSyntax callee, SyntaxToken nameToken, TypeArgumentListSyntax typeArguments, object? found)
    {
        string name = nameToken.ValueText;
        switch (found)
        {
            case IReadOnlyList<Symbol> overloads:
                if (WithTypeArguments(name, overloads, typeArguments) is { } candidates)
                {
                    return BindCall(syntax, name, candidates, Inputs(syntax.Arguments.Arguments.Items), ImplicitReceiver(callee, overloads), implicitReceiver: true);
                }

                break;
            case null:
                Error(Codes.UndefinedName, nameToken, name);
                break;
            case StructSymbol structure:
                if (InstanceOf(structure, typeArguments, callee) is { } made)
                {
                    return BindConstruction(syntax, made, Inputs(syntax.Arguments.Arguments.Items));
                }

                break;
            default:
                Error(Codes.NotGeneric, typeArguments, name);
                break;
        }

        BindArgumentsForErrors(syntax.Arguments);
        return new BoundErrorExpression(syntax);
    }

    /// <summary><c>x.f&lt;int&gt;(…)</c> and <c>Type.f&lt;int&gt;(…)</c>.</summary>
    private BoundExpression BindGenericMemberCall(InvocationSyntax syntax, MemberAccessSyntax member, TypeArgumentListSyntax typeArguments)
    {
        if (ModuleNamed(member.Target) is { } module)
        {
            if (FindIn(module, member.Name) is { } named)
            {
                return BindGenericCallOf(syntax, member, member.Name, typeArguments, named);
            }

            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        string name = member.Name.ValueText;
        BoundExpression? receiver = null;
        StructSymbol? owner = StaticTarget(member.Target);
        if (owner is not null && LacksArguments(member.Target, owner))
        {
            // All the type arguments are deduced, or all are written.
            Error(Codes.TypeArgumentCount, member.Target, owner.Name, owner.Generic!.Parameters.Length, 0);
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        if (owner is null)
        {
            receiver = Constrained(BindReceiver(member.Target), name);
            if (receiver.Type.IsError)
            {
                BindArgumentsForErrors(syntax.Arguments);
                return new BoundErrorExpression(syntax);
            }

            if (receiver.Type.IsNullable)
            {
                Error(Codes.MaybeNull, member.Target, receiver.Type.Name);
                BindArgumentsForErrors(syntax.Arguments);
                return new BoundErrorExpression(syntax);
            }

            if (name == "attribute" && IsReflectionClass(receiver.Type))
            {
                return BindReflectionAttribute(syntax, member, receiver, typeArguments);
            }

            owner = receiver.Type.Struct ?? receiver.Type.Class;
        }

        IReadOnlyList<Symbol> found = owner?.Lookup(name) ?? [];
        if (_owner.HasExtensions && ExtensionMembers(syntax, receiver?.Type ?? owner!.Type, name) is { } added)
        {
            found = added;
        }

        if (found.Count == 0 || found[0] is not FunctionSymbol)
        {
            Error(found.Count == 0 ? Codes.NoMember : Codes.NotAFunction, member.Name, found.Count == 0 ? owner?.Name ?? receiver!.Type.Name : $"{owner!.Name}.{name}", name);
        }
        else if (WithTypeArguments(name, found, typeArguments) is { } candidates)
        {
            return BindCall(syntax, name, candidates, Inputs(syntax.Arguments.Arguments.Items), receiver);
        }

        BindArgumentsForErrors(syntax.Arguments);
        return new BoundErrorExpression(syntax);
    }

    /// <summary>For functions named alone in a type: this, on which its methods are called; null for others.</summary>
    private BoundExpression? ImplicitReceiver(SyntaxNode callee, IReadOnlyList<Symbol> overloads) =>
        overloads[0] is FunctionSymbol { Owner: not null } && This is { } self
            && (_enclosing is null || overloads.Any(o => o is FunctionSymbol { FunctionKind: FunctionKind.Method }))
            ? ThisRead(callee, self, implicitUse: true)
            : null;

    // Values of a type parameter.

    /// <summary>
    /// A value whose type is a parameter, as the class or the interface among its constraints that has the member;
    /// any other value as it is. In an instance, a struct is seen through the same interface, and so is a class that
    /// takes the member's default from it.
    /// </summary>
    private BoundExpression Constrained(BoundExpression receiver, string member)
    {
        if (receiver.Type.Parameter is { } parameter)
        {
            if (parameter.OwnerOf(member) is not { } owner)
            {
                return receiver;
            }

            if (owner.IsInterface && GenericAround is { IsGenericDefinition: true } definition)
            {
                definition.Generic!.Shared.Contracts[(receiver.Syntax, member)] = owner;
            }

            return new BoundConversion(receiver.Syntax, receiver, owner.Type.As(receiver.Type.View), isExplicit: false, null);
        }

        return IsInstance && (receiver.Type.Struct is not null || (receiver.Type.Class is { } type && type.Lookup(member).Count == 0))
            && GenericAround!.Generic!.Shared.Contracts.TryGetValue((receiver.Syntax, member), out StructSymbol? contract)
                ? new BoundConversion(receiver.Syntax, receiver, InInstance(contract.Type).As(receiver.Type.View), isExplicit: false, null)
                : receiver;
    }

    /// <summary><c>T()</c>: the constructor of the argument, which makes each class have a copy of the code.</summary>
    private BoundExpression BindCreation(InvocationSyntax syntax, TypeParameterSymbol parameter)
    {
        if (syntax.Arguments.Arguments.Count > 0)
        {
            Error(Codes.ArgumentCount, syntax, parameter.Name, 0, syntax.Arguments.Arguments.Count);
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        TypeSymbol type = TypeOf(parameter);
        if (type.Parameter is null)
        {
            return BindConstruction(syntax, (type.Struct ?? type.Class)!, Inputs([]));
        }

        if (!parameter.HasConstructor)
        {
            Error(Codes.NoConstructorConstraint, syntax.Target, parameter.Name);
            return new BoundErrorExpression(syntax);
        }

        GenericAround!.Generic!.Shared.IsExact = true;
        return new BoundCall(syntax, parameter.Creator, [], []);
    }

    /// <summary>
    /// Notes in the definition that the type itself, with the actual arguments, takes part when it runs: to make an
    /// object, to test one, to call an interface or to reach static fields. Each class needs its copy of the code.
    /// </summary>
    private void NeedsActual(StructSymbol type)
    {
        if (GenericAround is { IsGenericDefinition: true } definition && type.Type.IsOpen())
        {
            definition.Generic!.Shared.IsExact = true;
        }
    }

    /// <summary>The same for a method called through the interface that declares it.</summary>
    private void NeedsActualContract(FunctionSymbol method)
    {
        if (method.IsInterfaceMethod)
        {
            NeedsActual(method.Owner!);
        }
    }

    /// <summary>The same for a static field, of which each type has its own.</summary>
    private void NeedsActualStorage(GlobalSymbol global)
    {
        if (global.Owner is { } owner)
        {
            NeedsActual(owner);
        }
    }

    /// <summary>
    /// Notes in the definition that its shared code tests objects against a parameter, whose type comes as a handle,
    /// or against a type made with one, for which there is none.
    /// </summary>
    private void NeedsTypeOf(TypeSymbol type)
    {
        if (type.Parameter is null)
        {
            if (GenericAround is { IsGenericDefinition: true } around && type.IsOpen())
            {
                around.Generic!.Shared.IsExact = true;
            }

            return;
        }

        if (type.Parameter is { } parameter && GenericAround is { IsGenericDefinition: true } definition)
        {
            GenericDefinition shared = definition.Generic!.Shared;
            if (_enclosing is null)
            {
                shared.NeedsHandle[parameter.Ordinal] = true;
            }
            else
            {
                // A lambda has no handles: each class gets its copy.
                shared.IsExact = true;
            }
        }
    }

    /// <summary>
    /// <c>==</c> and <c>===</c> on values of a type parameter. In shared code the class of a <c>T</c> is that of the
    /// object: a string is compared by its text, and one with its own <c>equals</c> with it.
    /// </summary>
    private BoundExpression BindParameterEquality(SyntaxNode syntax, BinaryOperator op, SyntaxToken operatorToken, BoundExpression left, BoundExpression right, TypeSymbol common)
    {
        bool isIdentity = operatorToken.Kind is SyntaxKind.EqualsEqualsEquals or SyntaxKind.BangEqualsEquals;
        if (op is not (BinaryOperator.Equal or BinaryOperator.NotEqual))
        {
            Error(Codes.BinaryOperatorTypes, syntax, operatorToken.Text, left.Type.Name, right.Type.Name);
            return new BoundErrorExpression(syntax);
        }

        if (isIdentity && !Conversions.IsObject(common))
        {
            Error(Codes.IdentityOfValues, syntax, operatorToken.Text, common.Name);
            return new BoundErrorExpression(syntax);
        }

        return !common.IsReference || isIdentity || left.Constant is not null || right.Constant is not null
            ? new BoundBinary(syntax, op, left, right, TypeSymbol.Bool, null)
            : BindEquality(syntax, op, left, right);
    }
}
