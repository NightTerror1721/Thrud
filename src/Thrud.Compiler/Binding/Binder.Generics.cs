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
    internal FunctionSymbol? GenericAround { get; init; }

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
            if (value.Type.HasParameter())
            {
                types[syntax] = value.Type;
            }

            return value;
        }

        return types.TryGetValue(syntax, out TypeSymbol? type) ? Convert(value, InInstance(type), value.Syntax, isExplicit: false) : value;
    }

    // Type arguments.

    /// <summary>What the arguments of a call say so far about the type parameters of a function.</summary>
    private sealed class Deduction(FunctionSymbol function)
    {
        public FunctionSymbol Function { get; } = function;

        public TypeParameterSymbol[] Parameters { get; } = function.Generic!.Shared.Parameters;

        public TypeSymbol?[] Types { get; } = new TypeSymbol?[function.Generic!.Arguments.Length];

        /// <summary>For each parameter, whether only number literals gave its type, which can still take another.</summary>
        private readonly bool[] _fromLiteral = new bool[function.Generic!.Arguments.Length];

        /// <summary>The first parameter that got two types, with them.</summary>
        public (TypeParameterSymbol Parameter, TypeSymbol First, TypeSymbol Second)? Conflict { get; private set; }

        /// <summary>Matches the type of a parameter with that of its argument.</summary>
        public void Add(TypeSymbol pattern, TypeSymbol actual, bool isLiteral = false)
        {
            if (actual.IsError || actual.Special == SpecialType.Null || !actual.HasValue)
            {
                return;
            }

            switch (pattern.Special)
            {
                case SpecialType.TypeParameter when pattern.Parameter!.Ordinal < Parameters.Length && Parameters[pattern.Parameter.Ordinal] == pattern.Parameter:
                    Merge(pattern.Parameter.Ordinal, actual, isLiteral);
                    break;
                case SpecialType.Nullable:
                    Add(pattern.Underlying!, actual.NonNull, isLiteral);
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
                case SpecialType.Class when (pattern.IsSet && actual.IsSet) || (pattern.IsMap && actual.IsMap):
                    Add(pattern.MapKey!, actual.MapKey!);
                    if (pattern.IsMap)
                    {
                        Add(pattern.Class!.MapValue!, actual.Class!.MapValue!);
                    }

                    break;
                case SpecialType.Tuple when actual.IsTuple && actual.Elements.Count == pattern.Elements.Count:
                    for (int i = 0; i < pattern.Elements.Count; i++)
                    {
                        Add(pattern.Elements[i], actual.Elements[i]);
                    }

                    break;
                case SpecialType.Function when actual.NonNull is { IsFunction: true, Signature: { } given } && given.Parameters.Count == pattern.Signature!.Parameters.Count:
                    for (int i = 0; i < given.Parameters.Count; i++)
                    {
                        Add(pattern.Signature.Parameters[i], given.Parameters[i]);
                    }

                    Add(pattern.Signature.Result, given.Result);
                    break;
            }
        }

        private void Merge(int ordinal, TypeSymbol type, bool isLiteral)
        {
            TypeSymbol? known = Types[ordinal];
            if (known is null || (_fromLiteral[ordinal] && !isLiteral && Takes(type, known)))
            {
                Types[ordinal] = type;
                _fromLiteral[ordinal] = isLiteral;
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
            from.Nullable == to || (!from.IsAggregate && !to.IsAggregate && Conversions.IsImplicit(from, to)) || FunctionValueConverts(from, to);
    }

    private TypeSymbol? Known(Deduction deduction, TypeSymbol type) => type.Substitute(deduction.Parameters, deduction.Types, _owner.Module);

    /// <summary>The function with the type arguments deduced; null when one is missing or does not fit, which is reported if asked.</summary>
    private FunctionSymbol? Complete(Deduction deduction, SyntaxNode? reportAt)
    {
        FunctionSymbol definition = deduction.Function;
        if (deduction.Conflict is var (parameter, first, second))
        {
            if (reportAt is not null)
            {
                Error(Codes.DeducedTypes, reportAt, parameter.Name, definition.Name, first.Name, second.Name);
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
                    Error(Codes.CannotDeduce, reportAt, deduction.Parameters[i].Name, definition.Name);
                }

                return null;
            }

            arguments[i] = type;
        }

        return MeetsConstraints(definition, arguments, reportAt) ? _owner.Construct(definition, arguments) : null;
    }

    private bool MeetsConstraints(FunctionSymbol definition, TypeSymbol[] arguments, SyntaxNode? reportAt)
    {
        if (IsInstance)
        {
            // Checked with the definition: what its parameters promise, its arguments give.
            return true;
        }

        TypeParameterSymbol[] parameters = definition.Generic!.Shared.Parameters;
        for (int i = 0; i < arguments.Length; i++)
        {
            if (ModuleBinder.Unmet(parameters[i], arguments[i]) is { } missing)
            {
                if (reportAt is not null)
                {
                    Error(Codes.ConstraintNotMet, reportAt, arguments[i].Name, parameters[i].Name, definition.Name, missing);
                }

                return false;
            }
        }

        return true;
    }

    /// <summary>The candidates that take the type arguments written, with them; null after an error.</summary>
    private List<Symbol>? WithTypeArguments(string name, IReadOnlyList<Symbol> candidates, TypeArgumentListSyntax written)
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

        List<FunctionSymbol> generic = [.. candidates.OfType<FunctionSymbol>().Where(f => f.IsGenericDefinition)];
        if (generic.Count == 0)
        {
            Error(Codes.NotGeneric, written, name);
            return null;
        }

        List<FunctionSymbol> fitting = [.. generic.Where(f => f.Generic!.Arguments.Length == arguments.Length)];
        if (fitting.Count == 0)
        {
            Error(Codes.TypeArgumentCount, written, name, generic[0].Generic!.Arguments.Length, arguments.Length);
            return null;
        }

        if (failed)
        {
            return null;
        }

        var made = new List<Symbol>();
        foreach (FunctionSymbol function in fitting)
        {
            if (MeetsConstraints(function, arguments, fitting.Count == 1 ? written : null))
            {
                made.Add(_owner.Construct(function, arguments));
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
    private List<Symbol> Deduced(IReadOnlyList<Symbol> candidates, List<Argument> arguments, SyntaxNode syntax)
    {
        var made = new List<Symbol>(candidates.Count);
        foreach (Symbol candidate in candidates)
        {
            var function = (FunctionSymbol)candidate;
            if (!function.IsGenericDefinition)
            {
                made.Add(function);
                continue;
            }

            if (MapArguments(function, arguments, report: false, syntax) is not { } map)
            {
                continue;
            }

            var deduction = new Deduction(function);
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
        var deduction = new Deduction(definition);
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

    /// <summary><c>f&lt;int&gt;</c> as a value.</summary>
    private BoundExpression BindGenericName(GenericNameExpressionSyntax syntax, TypeSymbol? target)
    {
        string name = syntax.Name.ValueText;
        switch (Lookup(name))
        {
            case IReadOnlyList<Symbol> overloads:
                return WithTypeArguments(name, overloads, syntax.TypeArguments) is { } candidates
                    ? BindFunctionValue(syntax, name, candidates, target)
                    : new BoundErrorExpression(syntax);
            case null when TypeSymbol.FromName(name) is null && name is not ("List" or "Array" or "Map" or "Set" or "Span"):
                Error(Codes.UndefinedName, syntax.Name, name);
                break;
            case StructSymbol or null:
                Error(Codes.NotSupportedYet, syntax, "types as values");
                break;
            default:
                Error(Codes.NotGeneric, syntax.TypeArguments, name);
                break;
        }

        return new BoundErrorExpression(syntax);
    }

    /// <summary><c>f&lt;int&gt;(…)</c>.</summary>
    private BoundExpression BindGenericCall(InvocationSyntax syntax, GenericNameExpressionSyntax callee)
    {
        string name = callee.Name.ValueText;
        switch (Lookup(name))
        {
            case IReadOnlyList<Symbol> overloads:
                if (WithTypeArguments(name, overloads, callee.TypeArguments) is { } candidates)
                {
                    return BindCall(syntax, name, candidates, Inputs(syntax.Arguments.Arguments.Items), ImplicitReceiver(callee, overloads), implicitReceiver: true);
                }

                break;
            case null:
                Error(Codes.UndefinedName, callee.Name, name);
                break;
            case StructSymbol:
                Error(Codes.NotSupportedYet, callee, "generic types");
                break;
            default:
                Error(Codes.NotGeneric, callee.TypeArguments, name);
                break;
        }

        BindArgumentsForErrors(syntax.Arguments);
        return new BoundErrorExpression(syntax);
    }

    /// <summary><c>x.f&lt;int&gt;(…)</c> and <c>Type.f&lt;int&gt;(…)</c>.</summary>
    private BoundExpression BindGenericMemberCall(InvocationSyntax syntax, MemberAccessSyntax member, TypeArgumentListSyntax typeArguments)
    {
        string name = member.Name.ValueText;
        BoundExpression? receiver = null;
        StructSymbol? owner = StaticTarget(member.Target);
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

            owner = receiver.Type.Struct ?? receiver.Type.Class;
        }

        IReadOnlyList<Symbol> found = owner?.Lookup(name) ?? [];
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
    /// any other value as it is.
    /// </summary>
    private static BoundExpression Constrained(BoundExpression receiver, string member) =>
        receiver.Type.Parameter?.OwnerOf(member) is { } owner
            ? new BoundConversion(receiver.Syntax, receiver, owner.Type, isExplicit: false, null)
            : receiver;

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

    /// <summary>Notes in the definition that its shared code tests objects against a parameter, whose type comes as a handle.</summary>
    private void NeedsTypeOf(TypeSymbol type)
    {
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
    /// <c>==</c> and <c>===</c> on values of a type parameter. In shared code a <c>T</c> may be a string, which is
    /// compared by its text; one known to be a class is compared by identity.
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

        if (!common.IsReference || isIdentity || Conversions.IsObject(common) || left.Constant is not null || right.Constant is not null)
        {
            return new BoundBinary(syntax, op, left, right, TypeSymbol.Bool, null);
        }

        BoundExpression equal = CallOf(syntax, IntrinsicFunctions.ObjectEquals, left, right);
        return op == BinaryOperator.Equal ? equal : new BoundUnary(syntax, UnaryOperator.LogicalNot, equal, null);
    }
}
