using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Functions as values: a function named as a value, the conversions between function types, and the calls of
/// a function value. A value is two registers, the descriptor and the environment, null for a plain function.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>The type of a function as a value: its parameters, how each is passed, and its result.</summary>
    private TypeSymbol FunctionTypeOf(FunctionSymbol function)
    {
        if (function.ValueType is { } known)
        {
            return known;
        }

        IReadOnlyList<ParameterSymbol> parameters = function.Parameters;
        var types = new TypeSymbol[parameters.Count];
        var kinds = new RefKind[parameters.Count];
        for (int i = 0; i < types.Length; i++)
        {
            types[i] = parameters[i].Type;
            kinds[i] = parameters[i].RefKind;
        }

        TypeSymbol type = _owner.Module.FunctionType(types, kinds, function.ReturnType, function.IsCoroutine ? FunctionSort.Coroutine : FunctionSort.Function);
        function.ValueType = type;
        return type;
    }

    /// <summary>
    /// A function named without a call: <c>let op: fn(int, int) -&gt; int = add</c>. With overloads, the
    /// expected type chooses one. A plain function as a value allocates nothing: its environment is null.
    /// </summary>
    private BoundExpression BindFunctionValue(SyntaxNode syntax, string name, IReadOnlyList<Symbol> overloads, TypeSymbol? target)
    {
        if (overloads.Count > 0 && overloads.All(o => o is FunctionSymbol { FunctionKind: FunctionKind.Method }) && This is { } self)
        {
            // A method named alone: this one, with this.
            BoundExpression receiver = ThisRead(syntax, self, implicitUse: true);
            return receiver.Type.IsError ? receiver : BindMethodValue(syntax, receiver, name, overloads, target);
        }

        foreach (Symbol symbol in overloads)
        {
            if (symbol is not FunctionSymbol { FunctionKind: FunctionKind.Function or FunctionKind.Extern or FunctionKind.Static })
            {
                Error(Codes.NotSupportedYet, syntax, "this kind of function as a value");
                return new BoundErrorExpression(syntax);
            }
        }

        return ChooseFunction(syntax, name, overloads, target) is { } chosen ? PlainFunctionValue(syntax, chosen) : new BoundErrorExpression(syntax);
    }

    /// <summary>A function that needs no environment as a value: its descriptor, and null.</summary>
    private BoundAggregate PlainFunctionValue(SyntaxNode syntax, FunctionSymbol function)
    {
        if (function.Generic is { } generic)
        {
            // Whoever calls the value knows nothing of its type arguments: no handles.
            function = _owner.Construct(generic.Definition, generic.Arguments, isValue: true);
            _owner.Use(function, syntax, noHandles: true);
        }

        return new(syntax, FunctionTypeOf(function), [new BoundFunctionPointer(syntax, function), new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Environment, 0))], []);
    }

    /// <summary>The function a name stands for as a value: the only one, or among overloads the one the expected type fits; null after an error.</summary>
    private FunctionSymbol? ChooseFunction(SyntaxNode syntax, string name, IReadOnlyList<Symbol> overloads, TypeSymbol? target)
    {
        overloads = SeenOf(overloads);
        if (overloads[0] is FunctionSymbol { Owner: { } owner } first && !SeesInPackage(first, owner, syntax))
        {
            return null;
        }

        FunctionSymbol? chosen = Recorded(syntax, name) ?? (overloads.Count == 1 ? (FunctionSymbol)overloads[0] : null);
        TypeSymbol? expected = target is { IsFunctionValue: true } ? target.NonNull : null;
        if (chosen is { TakesTypeArguments: true })
        {
            chosen = DeducedFrom(chosen, expected, syntax);
            if (chosen is null)
            {
                return null;
            }
        }

        if (chosen is null)
        {
            IEnumerable<FunctionSymbol> candidates = overloads.OfType<FunctionSymbol>()
                .Select(f => f.TakesTypeArguments ? DeducedFrom(f, expected, reportAt: null) : f).OfType<FunctionSymbol>();
            List<FunctionSymbol> fitting = expected is null ? [] : [.. candidates.Where(f => ConvertsAsFunction(FunctionTypeOf(f), expected))];
            if (fitting.Count > 1 && fitting.Count(f => !f.HasTypeArguments) == 1)
            {
                fitting = [fitting.Find(f => !f.HasTypeArguments)!];
            }

            if (fitting.Count != 1)
            {
                Error(Codes.OverloadNeedsType, syntax, name, expected is null ? "no function type is expected" : fitting.Count == 0 ? $"none fits {expected.Name}" : $"several fit {expected.Name}");
                return null;
            }

            chosen = fitting[0];
        }

        if (chosen.YieldType is not null)
        {
            Error(Codes.NotSupportedYet, syntax, "a generator's function as a value");
            return null;
        }

        if (chosen.Parameters.Any(p => p.IsParams))
        {
            Error(Codes.NotSupportedYet, syntax, "functions with params as values");
            return null;
        }

        Record(syntax, name, chosen);
        if (chosen.Owner is null)
        {
            // One of a type was noted when it was looked at.
            NoteUse(chosen, syntax);
        }

        return chosen;
    }

    /// <summary>
    /// Whether a function value of one type can stand for one of another with nothing run: the same way of
    /// passing each parameter, parameters that accept more and a result that gives less, through the
    /// conversions that keep the representation. <c>ref</c> and <c>out</c> parameters must be the same type. An event
    /// is the reverse: its parameters are what it gives to its subscribers.
    /// </summary>
    internal static bool ConvertsAsFunction(TypeSymbol from, TypeSymbol to)
    {
        FunctionSignature a = from.Signature!, b = to.Signature!;
        if (a.Sort != b.Sort || a.Parameters.Count != b.Parameters.Count || !KeepsRepresentation(a.Result, b.Result))
        {
            return false;
        }

        for (int i = 0; i < a.Parameters.Count; i++)
        {
            if (a.Kinds[i] != b.Kinds[i])
            {
                return false;
            }

            bool fits = a.Kinds[i] is RefKind.Ref or RefKind.Out
                ? a.Parameters[i].IsSameAs(b.Parameters[i])
                : from.IsEvent ? KeepsRepresentation(a.Parameters[i], b.Parameters[i])
                : KeepsRepresentation(b.Parameters[i], a.Parameters[i]);
            if (!fits)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The same type, or a conversion that changes nothing in the registers: of a reference or of a function value.</summary>
    internal static bool KeepsRepresentation(TypeSymbol from, TypeSymbol to) =>
        from.IsSameAs(to)
        || (from.IsReference && to.IsReference && from.Special != SpecialType.Null && Conversions.IsImplicit(from, to))
        || FunctionValueConverts(from, to)
        || VariantTypes.ValueConverts(from, to);

    /// <summary>A function value to another function type, or to a nullable one; a nullable one only to a nullable one.</summary>
    internal static bool FunctionValueConverts(TypeSymbol from, TypeSymbol to) =>
        from.IsFunctionValue && to.IsFunctionValue && (to.IsNullable || !from.IsNullable)
        && (from.NonNull.IsSameAs(to.NonNull) || ConvertsAsFunction(from.NonNull, to.NonNull));

    /// <summary>The callers, <c>fn this</c>, of a struct, a class or an interface; null for other types.</summary>
    private static List<FunctionSymbol>? CallersOf(TypeSymbol type) =>
        (type.Struct ?? type.Class) is { } owner && owner.Lookup("this") is { Count: > 0 } found && found.Any(s => s is FunctionSymbol)
            ? [.. found.OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method)]
            : null;

    /// <summary>
    /// <c>f(x)</c> on a value of a function type: the arguments bind against its parameters as for any call,
    /// positionally, since a function type has no names and no defaults.
    /// </summary>
    private BoundExpression BindValueCall(InvocationSyntax syntax, BoundExpression callee)
    {
        if (callee.Type.IsError)
        {
            BindArgumentsForErrors(syntax.Arguments);
            return callee;
        }

        if (callee.Type.IsNullableFunction || (callee.Type.IsNullable && CallersOf(callee.Type.NonNull) is { Count: > 0 }))
        {
            Error(Codes.MaybeNull, syntax.Target, callee.Type.Name);
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        callee = Constrained(callee, "this");
        if (CallersOf(callee.Type) is { Count: > 0 } callers)
        {
            // curve(0.5): the caller of its type, fn this, a method like any other.
            return BindCall(syntax, "this", callers, Inputs(syntax.Arguments.Arguments.Items), callee);
        }

        if (callee.Type.IsEvent)
        {
            Error(Codes.RaiseOutside, syntax.Target, "the type that declares it", TextOf(syntax.Target));
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        if (!callee.Type.IsFunction)
        {
            Error(Codes.NotAFunction, syntax.Target, TextOf(syntax.Target));
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        foreach (ArgumentSyntax argument in syntax.Arguments.Arguments.Items)
        {
            if (argument.Name is { IsMissing: false } named)
            {
                Error(Codes.NotSupportedYet, named, "named arguments of function values");
                BindArgumentsForErrors(syntax.Arguments);
                return new BoundErrorExpression(syntax);
            }
        }

        return BindCall(syntax, TextOf(syntax.Target), [callee.Type.Invoker], Inputs(syntax.Arguments.Arguments.Items), callee);
    }
}
