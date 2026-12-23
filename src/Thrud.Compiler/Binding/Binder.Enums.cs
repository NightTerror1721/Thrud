using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>The values of enums: their cases, written whole or as <c>.Case</c>, and the operators on them.</summary>
internal sealed partial class Binder
{
    /// <summary><c>.Case</c> or <c>.Case(…)</c>: an expression whose type comes from where it is used.</summary>
    private static bool IsTargetTyped(ExpressionSyntax syntax) => Unparenthesize(syntax) switch
    {
        ImplicitMemberExpressionSyntax => true,
        InvocationSyntax invocation => Unparenthesize(invocation.Target) is ImplicitMemberExpressionSyntax,
        _ => false,
    };

    /// <summary>The case that <c>.Name</c> names in the enum the context expects; null after reporting why there is none.</summary>
    private EnumCaseSymbol? ImplicitCase(ImplicitMemberExpressionSyntax syntax, TypeSymbol? target)
    {
        string name = syntax.Name.ValueText;
        if (target is null)
        {
            Error(Codes.ImplicitMemberNeedsType, syntax, name);
            return null;
        }

        if (target.IsError)
        {
            return null;
        }

        if (target.IsValueNullable)
        {
            // Rarity? expects a Rarity, or null.
            target = target.Underlying!;
        }

        if (target.Struct is { IsEnum: true } enumeration)
        {
            if (enumeration.Lookup(name) is [EnumCaseSymbol enumCase])
            {
                return enumCase;
            }

            Error(Codes.UnknownCase, syntax.Name, enumeration.Name, name);
            return null;
        }

        Error(Codes.NoMember, syntax.Name, target.Name, name);
        return null;
    }

    private BoundExpression BindImplicitMember(ImplicitMemberExpressionSyntax syntax, TypeSymbol? target) =>
        !syntax.Name.IsMissing && ImplicitCase(syntax, target) is { } enumCase ? CaseValue(syntax, enumCase) : new BoundErrorExpression(syntax);

    /// <summary><c>Rarity.Epic</c>, or <c>Effect.None</c> in an enum with data: a case without data.</summary>
    private BoundExpression CaseValue(SyntaxNode syntax, EnumCaseSymbol enumCase)
    {
        NoteUse(enumCase, syntax);
        if (enumCase.HasData)
        {
            Error(Codes.CaseNeedsData, syntax, enumCase.Name);
            return new BoundErrorExpression(syntax);
        }

        StructSymbol enumeration = enumCase.Owner;
        if (!enumeration.HasData)
        {
            return new BoundLiteral(syntax, enumCase.Value);
        }

        return DataCase(syntax, enumCase, []);
    }

    /// <summary><c>Effect.Damage(10, kind: .Fire)</c>: the data are checked as the arguments of a call.</summary>
    /// <param name="deduces">The enum is generic and named without type arguments: the data give them.</param>
    private BoundExpression BindCaseCall(InvocationSyntax syntax, EnumCaseSymbol enumCase, IReadOnlyList<ArgumentSyntax> arguments, bool deduces = false)
    {
        if (enumCase.Constructor is not { } constructor)
        {
            Error(Codes.CaseHasNoData, syntax.Target, enumCase.Name);
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        if (BindCall(syntax, enumCase.Name, [constructor], Inputs(arguments), receiver: null, deducesOwner: deduces) is not BoundCall call)
        {
            return new BoundErrorExpression(syntax);
        }

        // BindCall marked the function if the order needs temporaries.
        return DataCase(syntax, call.Function.Case!, call.Arguments, call.EvaluationOrder);
    }

    /// <summary>
    /// A value of an enum with data: the tag, the data of the case in their parts, and zero in the parts of the
    /// other cases, so that no register is left without a value.
    /// </summary>
    private static BoundAggregate DataCase(SyntaxNode syntax, EnumCaseSymbol enumCase, IReadOnlyList<BoundExpression> data, IReadOnlyList<int>? dataOrder = null)
    {
        TypeSymbol type = enumCase.Owner.Type;
        IReadOnlyList<Member> members = type.Members;
        var parts = new BoundExpression[members.Count];
        parts[0] = new BoundLiteral(syntax, new ConstantValue(TypeSymbol.I32, (uint)enumCase.Ordinal));
        for (int i = 0; i < data.Count; i++)
        {
            parts[enumCase.Fields[i].Part] = data[i];
        }

        for (int i = 1; i < parts.Length; i++)
        {
            parts[i] ??= Zero(syntax, members[i].Type);
        }

        if (dataOrder is not { Count: > 0 })
        {
            return new BoundAggregate(syntax, type, parts, []);
        }

        // The data run in the order written; the tag and the zeros are constants.
        var order = new List<int>(parts.Length) { 0 };
        foreach (int index in dataOrder)
        {
            order.Add(enumCase.Fields[index].Part);
        }

        for (int i = 1; i < parts.Length; i++)
        {
            if (!order.Contains(i))
            {
                order.Add(i);
            }
        }

        return new BoundAggregate(syntax, type, parts, InOrder(order) ? [] : order);
    }

    /// <summary>A value with every bit zero, of any type.</summary>
    internal static BoundExpression Zero(SyntaxNode syntax, TypeSymbol type)
    {
        if (!type.IsAggregate)
        {
            return new BoundLiteral(syntax, new ConstantValue(type, 0));
        }

        IReadOnlyList<Member> members = type.Members;
        var parts = new BoundExpression[members.Count];
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i] = Zero(syntax, members[i].Type);
        }

        return new BoundAggregate(syntax, type, parts, []);
    }

    /// <summary>The integer of an enum without data, for an operation of the integers: no code.</summary>
    private static BoundExpression AsScalar(BoundExpression value) => value.Type.IsSimpleEnum
        ? new BoundConversion(value.Syntax, value, value.Type.Scalar, isExplicit: true, value.Constant?.Scalar)
        : value;

    /// <summary>An integer back as the enum it came from: no code.</summary>
    private static BoundExpression AsEnum(BoundExpression value, TypeSymbol type) => value.Type.IsError
        ? value
        : new BoundConversion(value.Syntax, value, type, isExplicit: true, value.Constant is { } known ? known with { Type = type } : null);

    /// <summary>
    /// <c>==</c> and <c>!=</c> on any enum without data; <c>|</c>, <c>&amp;</c> and <c>^</c> only on a
    /// <c>[Flags]</c> one, whose result is the enum again.
    /// </summary>
    private BoundExpression BindEnumOperation(SyntaxNode syntax, BinaryOperator op, string text, BoundExpression left, BoundExpression right, TypeSymbol type)
    {
        BoundExpression a = AsScalar(left), b = AsScalar(right);
        TypeSymbol scalar = type.Scalar;
        if (op is BinaryOperator.Equal or BinaryOperator.NotEqual)
        {
            ConstantValue? folded = a.Constant is { } x && b.Constant is { } y ? ConstantFolding.Binary(op, TypeSymbol.Bool, x, y, out _) : null;
            return new BoundBinary(syntax, op, a, b, TypeSymbol.Bool, folded);
        }

        if (op is BinaryOperator.And or BinaryOperator.Or or BinaryOperator.Xor)
        {
            if (!type.Struct!.IsFlags)
            {
                Error(Codes.FlagsOnly, syntax, text, type.Name);
                return new BoundErrorExpression(syntax);
            }

            ConstantValue? folded = a.Constant is { } x && b.Constant is { } y ? ConstantFolding.Binary(op, scalar, x, y, out _) : null;
            return AsEnum(new BoundBinary(syntax, op, a, b, scalar, folded), type);
        }

        Error(Codes.BinaryOperatorTypes, syntax, text, left.Type.Name, right.Type.Name);
        return new BoundErrorExpression(syntax);
    }

    /// <summary><c>keys.has(.Jump)</c> on a <c>[Flags]</c> enum: <c>(keys &amp; Jump) == Jump</c>, with every bit of the argument set.</summary>
    private BoundExpression BindHas(InvocationSyntax syntax, BoundExpression receiver, ArgumentSyntax argument)
    {
        TypeSymbol type = receiver.Type;
        if (argument.Name is not null || argument.Modifier is not null || argument.Value is not ExpressionSyntax value)
        {
            Error(Codes.ArgumentCount, syntax, "has", 1, 1);
            return new BoundErrorExpression(syntax);
        }

        BoundExpression flags = Convert(BindValue(value, type), type, value, isExplicit: false);
        if (flags.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        // The argument is read twice, so it must be a constant or a variable: no effect runs twice.
        if (flags.Constant is null && !BoundIsPattern.IsStable(flags))
        {
            Error(Codes.NotSupportedYet, value, "'has' with a value that is not a constant or a variable");
            return new BoundErrorExpression(syntax);
        }

        TypeSymbol scalar = type.Scalar;
        BoundExpression mask = AsScalar(flags);
        BoundExpression self = AsScalar(receiver);
        ConstantValue? masked = self.Constant is { } x && mask.Constant is { } y ? ConstantFolding.Binary(BinaryOperator.And, scalar, x, y, out _) : null;
        var and = new BoundBinary(syntax, BinaryOperator.And, self, mask, scalar, masked);
        ConstantValue? result = masked is { } m ? ConstantFolding.Binary(BinaryOperator.Equal, TypeSymbol.Bool, m, mask.Constant!.Value, out _) : null;
        return new BoundBinary(syntax, BinaryOperator.Equal, and, mask, TypeSymbol.Bool, result);
    }
}
