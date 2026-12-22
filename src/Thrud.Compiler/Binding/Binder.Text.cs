using System.Globalization;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// <c>toString()</c> of any type, which interpolation and <c>print</c> use: the method of the types that declare
/// one, an intrinsic for numbers and for objects, and a function of the compiler for each other type
/// (<see cref="ModuleBinder.SynthesizedFunction"/>).
/// </summary>
internal sealed partial class Binder
{
    /// <summary>The text of a value, as <c>x.toString()</c>; <c>null</c> for null.</summary>
    private BoundExpression TextOf(SyntaxNode syntax, BoundExpression value)
    {
        TypeSymbol type = value.Type;
        if (type.IsString)
        {
            return value;
        }

        if (type.Special == SpecialType.Null)
        {
            return new BoundStringLiteral(syntax, "null");
        }

        if (value.Constant is { } constant && !value.HasSideEffects && ConstantText(constant) is { } text)
        {
            return new BoundStringLiteral(syntax, text);
        }

        if (IntrinsicFunctions.TextOf(type, out TypeSymbol argument) is { } function)
        {
            return CallOf(syntax, function, Convert(value, argument, syntax, isExplicit: false));
        }

        if (_owner.IsChecking)
        {
            // In a definition only its type matters: each instance has the text of its types.
            NoteMethods(syntax, type, SynthesizedKind.Text);
            return new BoundSequence(syntax, [value], new BoundStringLiteral(syntax, ""));
        }

        if (type.IsReference)
        {
            return ReferenceText(syntax, value);
        }

        if (!type.IsValueNullable && type.Struct?.Texting is { } own)
        {
            return MethodCall(syntax, own, value, []);
        }

        return type.IsFunctionValue || type.Slots == 0
            ? Named(syntax, value, type.IsFunctionValue || type.IsFixedArray ? type.Name : type.Struct is { } empty ? $"{empty.Definition.Name}()" : "()")
            : CompilerCall(syntax, _owner.SynthesizedFunction(type, SynthesizedKind.Text, syntax), value);
    }

    /// <summary>A text that is known, after the value runs if it does something.</summary>
    private static BoundExpression Named(SyntaxNode syntax, BoundExpression value, string text)
    {
        var literal = new BoundStringLiteral(syntax, text);
        return value.HasSideEffects ? new BoundSequence(syntax, [value], literal) : literal;
    }

    /// <summary>The text of an object that is not a string, or of a nullable reference.</summary>
    private BoundExpression ReferenceText(SyntaxNode syntax, BoundExpression value)
    {
        TypeSymbol type = value.Type, plain = type.NonNull;
        if (plain.IsString)
        {
            return CallOf(syntax, IntrinsicFunctions.ObjectText, value);
        }

        if (plain.IsArray && !plain.HasParameter())
        {
            // The arrays of references have one class, whatever they hold, but here their type is known.
            return type.IsNullable ? CompilerCall(syntax, _owner.SynthesizedFunction(type, SynthesizedKind.Text, syntax), value) : Named(syntax, value, plain.WithoutViews.Name);
        }

        if (plain is { Parameter: null, Class: { IsInterface: false } known })
        {
            if (known.Texting is { } own)
            {
                return type.IsNullable
                    ? CompilerCall(syntax, _owner.SynthesizedFunction(type, SynthesizedKind.Text, syntax), value)
                    : MethodCall(syntax, own, value, []);
            }

            if (!known.Definition.HasTextBelow)
            {
                return CallOf(syntax, IntrinsicFunctions.ObjectText, value);
            }
        }

        return CompilerCall(syntax, _owner.ObjectFunction(SynthesizedKind.Text), value);
    }

    /// <summary>The body of <c>&lt;text T&gt;(a)</c>: <c>Name(x: 1, y: 2)</c>, the case of an enum, or <c>[1, 2]</c>.</summary>
    internal BoundBlock BindTextBody(SyntaxNode syntax, FunctionSymbol function)
    {
        BoundExpression a = new BoundVariableExpression(syntax, function.Parameters[0]);
        TypeSymbol type = a.Type;
        if (type.IsNullable)
        {
            return new BoundBlock(syntax,
            [
                new BoundIf(syntax, IsNull(syntax, a), Return("null"), null),
                new BoundReturn(syntax, TextOf(syntax, Narrow(a))),
            ]);
        }

        if (type.IsFixedArray)
        {
            return FixedText(syntax, a);
        }

        if (type.IsSimpleEnum)
        {
            return CaseText(syntax, a);
        }

        if (type.Special == SpecialType.DataEnum)
        {
            var cases = new List<BoundMatchCase>();
            TypeSymbol tag = type.Members[0].Type;
            IReadOnlyList<EnumCaseSymbol> all = type.Struct!.Cases;
            foreach (EnumCaseSymbol enumCase in all)
            {
                BoundExpression text = enumCase.HasData
                    ? Parts(syntax, enumCase.Name, enumCase.Fields.Select(f => ((string?)f.Name, PartOf(syntax, a, f.Part))))
                    : new BoundStringLiteral(syntax, enumCase.Name);
                // There is no other tag, so the last case needs no test.
                BoundPattern pattern = enumCase == all[^1] ? new BoundDiscardPattern(syntax, tag) : new BoundConstantPattern(syntax, tag, new ConstantValue(tag, (uint)enumCase.Ordinal));
                cases.Add(new BoundMatchCase(syntax, pattern, null, new BoundReturn(syntax, text)));
            }

            return new BoundBlock(syntax, [new BoundMatchStatement(syntax, PartOf(syntax, a, 0), cases)]);
        }

        IEnumerable<(string?, BoundExpression)> parts = Enumerable.Range(0, type.Members.Count)
            .Select(i => (type.IsTuple ? type.ElementNames[i] : type.PartName(i), PartOf(syntax, a, i)));
        return new BoundBlock(syntax, [new BoundReturn(syntax, Parts(syntax, type.IsTuple ? "" : type.Struct!.Definition.Name, parts))]);

        BoundReturn Return(string text) => new(syntax, new BoundStringLiteral(syntax, text));
    }

    /// <summary><c>Name(x: 1, y: 2)</c>.</summary>
    private BoundExpression Parts(SyntaxNode syntax, string name, IEnumerable<(string? Name, BoundExpression Value)> parts)
    {
        var texts = new List<BoundExpression>();
        string before = name + "(";
        foreach ((string? part, BoundExpression value) in parts)
        {
            texts.Add(new BoundStringLiteral(syntax, part is null ? before : $"{before}{part}: "));
            texts.Add(TextOf(syntax, value));
            before = ", ";
        }

        texts.Add(new BoundStringLiteral(syntax, texts.Count == 0 ? before + ")" : ")"));
        return JoinStrings(syntax, texts);
    }

    private BoundBlock FixedText(SyntaxNode syntax, BoundExpression value)
    {
        var statements = new List<BoundStatement>();
        BoundExpression elements = ElementsOf(syntax, statements, value);
        var local = new LocalSymbol("<text>", Source, syntax.Span, TypeSymbol.String, isMutable: true);
        BoundExpression text = new BoundVariableExpression(syntax, local);
        BoundExpression Element(BoundExpression index) => TextOf(syntax, new BoundElementAccess(syntax, elements, index));
        statements.Add(new BoundLocalDeclaration(syntax, local, JoinStrings(syntax, [new BoundStringLiteral(syntax, "["), Element(Zero(syntax))])));
        statements.Add(EachIndex(syntax, value.Type.FixedLength - 1, i => Statement(new BoundAssignment(syntax, local, JoinStrings(syntax,
            [text, new BoundStringLiteral(syntax, ", "), Element(new BoundBinary(syntax, BinaryOperator.Add, i, IntLiteral(syntax, 1), TypeSymbol.I32, null))])))));
        statements.Add(new BoundReturn(syntax, JoinStrings(syntax, [text, new BoundStringLiteral(syntax, "]")])));
        return new BoundBlock(syntax, statements);
    }

    /// <summary>The name of the case of an enum without data. For a <c>[Flags]</c> value that no case has, those of its bits: <c>Up | Jump</c>.</summary>
    private BoundBlock CaseText(SyntaxNode syntax, BoundExpression value)
    {
        StructSymbol enumeration = value.Type.Struct!;
        TypeSymbol scalar = value.Type.Scalar;
        var statements = new List<BoundStatement>();
        var cases = new List<BoundMatchCase>();
        var seen = new HashSet<ulong>();
        foreach (EnumCaseSymbol enumCase in enumeration.Cases)
        {
            // Of two names for the same value, the first.
            if (seen.Add(enumCase.Value.Bits))
            {
                cases.Add(new BoundMatchCase(syntax, new BoundConstantPattern(syntax, scalar, enumCase.Value.Scalar), null, new BoundReturn(syntax, new BoundStringLiteral(syntax, enumCase.Name))));
            }
        }

        BoundExpression number = AsScalar(value);
        cases.Add(new BoundMatchCase(syntax, new BoundDiscardPattern(syntax, scalar), null, enumeration.IsFlags ? new BoundBlock(syntax, statements) : new BoundReturn(syntax, TextOf(syntax, number))));
        var body = new BoundBlock(syntax, [new BoundMatchStatement(syntax, number, cases)]);
        if (!enumeration.IsFlags)
        {
            return body;
        }

        var restLocal = new LocalSymbol("<rest>", Source, syntax.Span, scalar, isMutable: true);
        var textLocal = new LocalSymbol("<text>", Source, syntax.Span, TypeSymbol.String, isMutable: true);
        BoundExpression rest = new BoundVariableExpression(syntax, restLocal), text = new BoundVariableExpression(syntax, textLocal);
        var zero = new BoundLiteral(syntax, new ConstantValue(scalar, 0));
        statements.Add(new BoundLocalDeclaration(syntax, restLocal, number));
        statements.Add(new BoundLocalDeclaration(syntax, textLocal, new BoundStringLiteral(syntax, "")));
        seen.Clear();
        foreach (EnumCaseSymbol enumCase in enumeration.Cases)
        {
            ConstantValue bit = enumCase.Value.Scalar;
            if (System.Numerics.BitOperations.IsPow2(bit.Bits & SizeMask(scalar)) && seen.Add(bit.Bits))
            {
                var mask = new BoundLiteral(syntax, bit);
                statements.Add(new BoundIf(syntax, Different(syntax, new BoundBinary(syntax, BinaryOperator.And, rest, mask, scalar, null), zero), new BoundBlock(syntax,
                [
                    Append(new BoundStringLiteral(syntax, enumCase.Name)),
                    Statement(new BoundAssignment(syntax, restLocal, new BoundBinary(syntax, BinaryOperator.Xor, rest, mask, scalar, null))),
                ]), null));
            }
        }

        statements.Add(new BoundIf(syntax, Different(syntax, rest, zero), Append(TextOf(syntax, rest)), null));
        statements.Add(new BoundReturn(syntax, text));
        return body;

        BoundStatement Append(BoundExpression added)
        {
            BoundExpression isFirst = new BoundBinary(syntax, BinaryOperator.Equal, new BoundArrayLength(syntax, text), IntLiteral(syntax, 0), TypeSymbol.Bool, null);
            return new BoundIf(syntax, isFirst, Statement(new BoundAssignment(syntax, textLocal, added)),
                Statement(new BoundAssignment(syntax, textLocal, JoinStrings(syntax, [text, new BoundStringLiteral(syntax, " | "), added]))));
        }

        static ulong SizeMask(TypeSymbol type) => type.Size >= 8 ? ulong.MaxValue : (1UL << (type.Size * 8)) - 1;
    }
}
