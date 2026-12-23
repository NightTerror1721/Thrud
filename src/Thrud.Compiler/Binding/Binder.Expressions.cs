using System.Globalization;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

internal sealed partial class Binder
{
    /// <summary>
    /// Binds an expression. <paramref name="target"/> is the type the context expects: numbers without a suffix
    /// take it when their value fits. It is a hint, not a conversion.
    /// </summary>
    public BoundExpression BindExpression(ExpressionSyntax syntax, TypeSymbol? target, bool allowVoid = false)
    {
        BoundExpression result = BindExpressionCore(syntax, target);
        if (!allowVoid && result.Type.IsVoid)
        {
            Error(Codes.ExpressionHasNoValue, syntax);
            return new BoundErrorExpression(syntax);
        }

        return result;
    }

    private BoundExpression BindValue(ExpressionSyntax syntax, TypeSymbol? target) => BindExpression(syntax, target);

    /// <summary>Binds an expression and converts it implicitly to <paramref name="type"/>.</summary>
    public BoundExpression BindConverted(ExpressionSyntax syntax, TypeSymbol type) =>
        Convert(BindValue(syntax, type), type, syntax, isExplicit: false);

    /// <summary>Binds a value that must be known while compiling, of the given type.</summary>
    public ConstantValue? BindConstantValue(ExpressionSyntax syntax, TypeSymbol type) => RequireConstant(BindConverted(syntax, type));

    public ConstantValue? RequireConstant(BoundExpression expression)
    {
        if (expression.Constant is { } value)
        {
            return value;
        }

        if (!expression.Type.IsError && expression is not BoundErrorExpression)
        {
            switch (FindFoldError(expression))
            {
                case (FoldError.DivideByZero, BoundNode where):
                    Error(Codes.ConstantDivisionByZero, where.Syntax);
                    break;
                case (FoldError.Overflow, BoundExpression where):
                    Error(Codes.ConstantOverflow, where.Syntax, where.Type.Name);
                    break;
                default:
                    Error(Codes.NotConstant, expression.Syntax);
                    break;
            }
        }

        return null;
    }

    /// <summary>The operation whose operands are constants but that could not be folded, because it would throw.</summary>
    private static (FoldError, BoundNode?) FindFoldError(BoundExpression expression)
    {
        switch (expression)
        {
            case BoundBinary binary:
                if (binary.Left.Constant is { } left && binary.Right.Constant is { } right)
                {
                    ConstantFolding.Binary(binary.Operator, binary.Type, left, right, binary.IsChecked, out FoldError error);
                    return (error, binary);
                }

                (FoldError, BoundNode?) inLeft = FindFoldError(binary.Left);
                return inLeft.Item1 != FoldError.None ? inLeft : FindFoldError(binary.Right);
            case BoundUnary unary:
                if (unary.Operand.Constant is { } operand)
                {
                    ConstantFolding.Unary(unary.Operator, operand, unary.IsChecked, out FoldError error);
                    return (error, unary);
                }

                return FindFoldError(unary.Operand);
            case BoundConversion conversion:
                if (conversion.Operand.Constant is { } value)
                {
                    ConstantFolding.Convert(value, conversion.Type, conversion.IsChecked, out FoldError error);
                    return (error, conversion);
                }

                return FindFoldError(conversion.Operand);
            default:
                return (FoldError.None, null);
        }
    }

    /// <summary>A literal, or a literal after '-', in parentheses or not: what a global needs to leave out its type.</summary>
    public static bool IsLiteral(ExpressionSyntax syntax)
    {
        syntax = Unparenthesize(syntax);
        if (syntax is PrefixUnarySyntax { Operator.Kind: SyntaxKind.Minus } negation)
        {
            syntax = negation.Operand;
        }

        return syntax is LiteralExpressionSyntax;
    }

    private BoundExpression BindExpressionCore(ExpressionSyntax syntax, TypeSymbol? target)
    {
        switch (syntax)
        {
            case LiteralExpressionSyntax literal:
                return BindLiteral(literal, literal.Token, target, negative: false);
            case ParenthesizedExpressionSyntax parenthesized:
                return BindExpressionCore(parenthesized.Expression, target);
            case NameExpressionSyntax name:
                return BindName(name, target);
            case GenericNameExpressionSyntax generic:
                return BindGenericName(generic, generic.Name, generic.TypeArguments, Lookup(generic.Name.ValueText), target);
            case PrefixUnarySyntax { Operator.Kind: SyntaxKind.Minus, Operand: LiteralExpressionSyntax literal } negation:
                return BindLiteral(negation, literal.Token, target, negative: true);
            case PrefixUnarySyntax { Operator.Kind: SyntaxKind.TryQuestion } tryValue:
                return BindTryValue(tryValue, target);
            case PrefixUnarySyntax { Operator.Kind: SyntaxKind.Identifier } start:
                return BindStart(start, target);
            case PrefixUnarySyntax prefix:
                return BindPrefix(prefix, target);
            case ThrowExpressionSyntax throwExpression:
                return BindThrowExpression(throwExpression, target);
            case PostfixUnarySyntax { Operator.Kind: SyntaxKind.PlusPlus or SyntaxKind.MinusMinus } postfix:
                return BindIncrement(postfix, postfix.Operand, postfix.Operator, isPrefix: false);
            case PostfixUnarySyntax { Operator.Kind: SyntaxKind.Bang } unwrap:
                return BindUnwrap(unwrap);
            case BinaryExpressionSyntax binary:
                return BindBinary(binary, target);
            case AssignmentExpressionSyntax assignment:
                return BindAssignment(assignment);
            case InvocationSyntax invocation:
                return BindInvocation(invocation, target);
            case MemberAccessSyntax member:
                return BindMemberAccess(member, target);
            case ElementAccessSyntax element:
                return BindElementAccess(element);
            case TupleExpressionSyntax tuple:
                return BindTuple(tuple, target);
            case StructLiteralSyntax literal:
                return BindStructLiteral(literal, target);
            case WithExpressionSyntax with:
                return BindWith(with);
            case IfExpressionSyntax ifExpression:
                return BindIfExpression(ifExpression, target);
            case ConditionalExpressionSyntax conditional:
                return BindConditional(conditional, target);
            case KeywordExpressionSyntax { Kind: SyntaxKind.ThisExpression } thisExpression:
                return BindThis(thisExpression);
            case KeywordExpressionSyntax { Kind: SyntaxKind.SuperExpression } super:
                Error(Codes.SuperAlone, super);
                return new BoundErrorExpression(syntax);
            case ImplicitMemberExpressionSyntax implicitMember:
                return BindImplicitMember(implicitMember, target);
            case IsExpressionSyntax isExpression:
                return BindIs(isExpression);
            case CastExpressionSyntax cast:
                return BindCast(cast);
            case MatchExpressionSyntax match:
                return BindMatchExpression(match, target);
            case CollectionExpressionSyntax or MapExpressionSyntax:
                return BindCollectionLiteral(syntax, target);
            case LambdaExpressionSyntax lambda:
                return BindLambda(lambda, target);
            case OperatorCallSyntax { Kind: SyntaxKind.CheckedExpression, Operand: ExpressionSyntax inner }:
                return BindChecked(inner, target);
            case OperatorCallSyntax { Kind: SyntaxKind.TypeofExpression or SyntaxKind.NameofExpression or SyntaxKind.SizeofExpression } operation:
                return BindOperatorCall(operation);
            case InterpolatedStringSyntax interpolated:
                return BindInterpolatedString(interpolated);
            case MissingExpressionSyntax:
                return new BoundErrorExpression(syntax);
            default:
                Error(Codes.NotSupportedYet, syntax, Describe(syntax.Kind));
                return new BoundErrorExpression(syntax);
        }
    }

    /// <summary><c>checked(…)</c>: the expression itself, whose own operators and conversions throw when the result does not fit.</summary>
    private BoundExpression BindChecked(ExpressionSyntax inner, TypeSymbol? target)
    {
        bool outer = _checked;
        _checked = true;
        BoundExpression bound = BindExpressionCore(inner, target);
        _checked = outer;
        return bound;
    }

    // Literals.

    private string TextOf(SyntaxNode syntax) => Source.Text.Substring(syntax.Span.Start, syntax.Span.Length);

    private BoundExpression BindLiteral(ExpressionSyntax syntax, SyntaxToken token, TypeSymbol? target, bool negative)
    {
        switch (token.Kind)
        {
            case SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword when !negative:
                return new BoundLiteral(syntax, ConstantValue.Boolean(token.Kind == SyntaxKind.TrueKeyword));
            case SyntaxKind.CharLiteral when !negative:
                return new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Char, token.IntegerValue));
            case SyntaxKind.ByteLiteral when !negative:
                return new BoundLiteral(syntax, ConstantValue.Integer(TypeSymbol.U8, token.IntegerValue));
            case SyntaxKind.IntegerLiteral:
                return BindIntegerLiteral(syntax, token, target, negative);
            case SyntaxKind.FloatLiteral:
                return BindFloatLiteral(syntax, token, target, negative);
            case SyntaxKind.StringLiteral when !negative:
                return new BoundStringLiteral(syntax, token.StringValue ?? "");
            case SyntaxKind.ByteStringLiteral:
                Error(Codes.NotSupportedYet, syntax, "byte strings");
                return new BoundErrorExpression(syntax);
            case SyntaxKind.NullKeyword:
                return new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Null, 0));
            default:
                // '-' before a bool or a character.
                BoundExpression operand = BindLiteral(((PrefixUnarySyntax)syntax).Operand, token, target, negative: false);
                Error(Codes.UnaryOperatorType, syntax, "-", operand.Type.Name);
                return new BoundErrorExpression(syntax);
        }
    }

    private BoundExpression BindIntegerLiteral(ExpressionSyntax syntax, SyntaxToken token, TypeSymbol? target, bool negative)
    {
        ulong magnitude = token.IntegerValue;
        if (token.Suffix != NumberSuffix.None)
        {
            TypeSymbol type = SuffixType(token.Suffix);
            if (!FitsSigned(type, magnitude, negative))
            {
                Error(Codes.NumberDoesNotFit, syntax, TextOf(syntax), type.Name);
                return new BoundErrorExpression(syntax);
            }

            return new BoundLiteral(syntax, ConstantValue.Integer(type, negative ? 0 - magnitude : magnitude));
        }

        var adaptable = new AdaptableNumber(false, magnitude, negative, 0, 0);
        TypeSymbol? natural = null;
        TypeSymbol[] candidates = token.IsPrefixedNumber
            ? [TypeSymbol.I32, TypeSymbol.U32, TypeSymbol.I64, TypeSymbol.U64]
            : [TypeSymbol.I32, TypeSymbol.I64];
        foreach (TypeSymbol candidate in candidates)
        {
            if (FitsSigned(candidate, magnitude, negative))
            {
                natural = candidate;
                break;
            }
        }

        if (natural is null)
        {
            Error(Codes.NumberDoesNotFit, syntax, TextOf(syntax), token.IsPrefixedNumber ? "u64" : "i64");
            return new BoundErrorExpression(syntax);
        }

        var literal = new BoundLiteral(syntax, ConstantValue.Integer(natural, negative ? 0 - magnitude : magnitude), adaptable);
        return target is not null && Adapt(literal, target) is { } adapted ? adapted : literal;
    }

    private BoundExpression BindFloatLiteral(ExpressionSyntax syntax, SyntaxToken token, TypeSymbol? target, bool negative)
    {
        double value = negative ? -token.FloatValue : token.FloatValue;
        float single = ParseSingle(token, negative);
        switch (token.Suffix)
        {
            case NumberSuffix.F32:
                return new BoundLiteral(syntax, ConstantValue.Single(single));
            case NumberSuffix.F64:
                return new BoundLiteral(syntax, ConstantValue.Double(value));
        }

        var literal = new BoundLiteral(syntax, ConstantValue.Single(single), new AdaptableNumber(true, 0, negative, value, single));
        return target == TypeSymbol.F64 ? Adapt(literal, target)! : literal;
    }

    /// <summary>Reads a float from the text, so that it is rounded once and not through f64.</summary>
    private static float ParseSingle(SyntaxToken token, bool negative)
    {
        if (token.IsPrefixedNumber)
        {
            float prefixed = (float)token.FloatValue;
            return negative ? -prefixed : prefixed;
        }

        // The digits without separators and suffix, copied to the stack: no string per literal.
        ReadOnlySpan<char> written = token.TextChars;
        if (written.EndsWith("f32", StringComparison.Ordinal) || written.EndsWith("f64", StringComparison.Ordinal))
        {
            written = written[..^3];
        }

        Span<char> digits = written.Length <= 128 ? stackalloc char[written.Length] : new char[written.Length];
        int length = 0;
        foreach (char c in written)
        {
            if (c != '_')
            {
                digits[length++] = c;
            }
        }

        _ = float.TryParse(digits[..length], NumberStyles.Float, CultureInfo.InvariantCulture, out float value);
        return negative ? -value : value;
    }

    private static TypeSymbol SuffixType(NumberSuffix suffix) => suffix switch
    {
        NumberSuffix.I8 => TypeSymbol.I8,
        NumberSuffix.I16 => TypeSymbol.I16,
        NumberSuffix.I32 => TypeSymbol.I32,
        NumberSuffix.I64 => TypeSymbol.I64,
        NumberSuffix.U8 => TypeSymbol.U8,
        NumberSuffix.U16 => TypeSymbol.U16,
        NumberSuffix.U32 => TypeSymbol.U32,
        NumberSuffix.U64 => TypeSymbol.U64,
        NumberSuffix.F32 => TypeSymbol.F32,
        _ => TypeSymbol.F64,
    };

    /// <summary>Whether <c>±magnitude</c> is a value of the integer type.</summary>
    private static bool FitsSigned(TypeSymbol type, ulong magnitude, bool negative)
    {
        if (!negative || magnitude == 0)
        {
            return magnitude <= type.MaxValue;
        }

        return type.IsSigned && magnitude <= (ulong)(-(type.MinValue + 1)) + 1;
    }

    /// <summary>The literal as a value of <paramref name="type"/>, or null if it cannot take that type.</summary>
    private static BoundLiteral? Adapt(BoundLiteral literal, TypeSymbol type)
    {
        if (literal.Adaptable is not { } number)
        {
            return null;
        }

        if (literal.Type == type)
        {
            return literal;
        }

        if (number.IsFloat)
        {
            return type.Special switch
            {
                SpecialType.F64 => new BoundLiteral(literal.Syntax, ConstantValue.Double(number.Double), number),
                SpecialType.F32 => new BoundLiteral(literal.Syntax, ConstantValue.Single(number.Single), number),
                _ => null,
            };
        }

        if (type.IsInteger)
        {
            return FitsSigned(type, number.Integer, number.Negative)
                ? new BoundLiteral(literal.Syntax, ConstantValue.Integer(type, number.Negative ? 0 - number.Integer : number.Integer), number)
                : null;
        }

        return type.Special switch
        {
            SpecialType.F32 => new BoundLiteral(literal.Syntax, ConstantValue.Single(number.Negative ? -(float)number.Integer : number.Integer), number),
            SpecialType.F64 => new BoundLiteral(literal.Syntax, ConstantValue.Double(number.Negative ? -(double)number.Integer : number.Integer), number),
            _ => null,
        };
    }

    // Conversions.

    private BoundExpression Convert(BoundExpression expression, TypeSymbol type, SyntaxNode syntax, bool isExplicit)
    {
        if (expression.Type.IsSameAs(type) || expression.Type.IsError || type.IsError)
        {
            return expression;
        }

        if (expression is BoundAggregate { Type.IsTuple: true } tuple && type.IsTuple && tuple.Parts.Count == type.Elements.Count)
        {
            // A tuple written in place converts element by element.
            var parts = new BoundExpression[tuple.Parts.Count];
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = Convert(tuple.Parts[i], type.Elements[i], tuple.Parts[i].Syntax, isExplicit);
                if (parts[i].Type.IsError)
                {
                    return new BoundErrorExpression(syntax);
                }
            }

            return new BoundAggregate(tuple.Syntax, type, parts, tuple.EvaluationOrder);
        }

        if (IsSpanSource(expression.Type, type))
        {
            return Convert(MakeSpan(expression, syntax, type.IsView), type, syntax, isExplicit: false);
        }

        if (type.IsValueNullable && !expression.Type.IsNullable)
        {
            return ToNullableValue(expression, type, syntax, isExplicit);
        }

        if (type.IsNullableFunction && expression.Type.Special == SpecialType.Null)
        {
            return new BoundLiteral(syntax, new ConstantValue(type, 0));
        }

        if (FunctionValueConverts(expression.Type, type))
        {
            // The same two registers: nothing runs.
            return new BoundConversion(syntax, expression, type, isExplicit, null);
        }

        if (VariantTypes.ValueConverts(expression.Type, type))
        {
            // The same registers, which only have another type.
            return expression.Type.Widens(type) ? Seen(expression, type) : new BoundConversion(syntax, expression, type, isExplicit: false, null);
        }

        if (Conversions.IsBoxing(expression.Type, type))
        {
            _owner.Diagnostics.Add(Codes.ValueBoxed, Source, syntax.Span, expression.Type.NonNull.Name, type.NonNull.Writable.Name);
            return Boxed(expression, type, syntax);
        }

        if (ConvertDeclared(expression, type, syntax, isExplicit) is { } declared)
        {
            return declared;
        }

        if (expression.Type.IsAggregate || type.IsAggregate)
        {
            Error(isExplicit ? Codes.NoExplicitConversion : Codes.CannotConvert, syntax, expression.Type.Name, type.Name);
            return new BoundErrorExpression(syntax);
        }

        if (expression is BoundLiteral { Adaptable: not null } literal)
        {
            if (Adapt(literal, type) is { } adapted)
            {
                return adapted;
            }

            if (!isExplicit && !Conversions.IsImplicit(literal.Type, type) && type.IsNumeric && literal.Adaptable.Value.IsFloat == type.IsFloat)
            {
                Error(Codes.NumberDoesNotFit, syntax, TextOf(literal.Syntax), type.Name);
                return new BoundErrorExpression(syntax);
            }
        }

        ConversionKind kind = Conversions.Classify(expression.Type, type);
        if (kind == ConversionKind.Implicit || (isExplicit && kind == ConversionKind.Explicit))
        {
            if (type.IsReference)
            {
                // To a nullable reference: the same pointer; null stays a constant.
                return new BoundConversion(syntax, expression, type, isExplicit, expression.Constant is not null ? new ConstantValue(type, 0) : null);
            }

            TypeSymbol from = expression.Type.Scalar;
            bool isChecked = _checked && type.IsInteger && (from.IsFloat || (from == TypeSymbol.Char ? type.IsSmallInteger : from.IsInteger && !from.FitsIn(type)));
            ConstantValue? constant = expression.Constant is { } value ? ConstantFolding.Convert(value.Scalar, type, isChecked, out _) : null;
            return new BoundConversion(syntax, expression, type, isExplicit, constant, isChecked: isChecked && constant is null);
        }

        Error(isExplicit ? Codes.NoExplicitConversion : Codes.CannotConvert, syntax, expression.Type.Name, type.Name);
        return new BoundErrorExpression(syntax);
    }

    /// <summary>
    /// A value, or null, to a nullable value type: null is a constant of zeros, a value converts to the
    /// underlying type and gets its flag.
    /// </summary>
    private BoundExpression ToNullableValue(BoundExpression expression, TypeSymbol type, SyntaxNode syntax, bool isExplicit)
    {
        if (expression.Type.Special == SpecialType.Null)
        {
            return new BoundLiteral(syntax, new ConstantValue(type, 0));
        }

        BoundExpression value = Convert(expression, type.Underlying!, syntax, isExplicit);
        return value.Type.IsError ? value : new BoundAggregate(syntax, type, [new BoundLiteral(syntax, ConstantValue.True), value], []);
    }

    /// <summary>Whether the expression converts implicitly to the type, for overload resolution.</summary>
    /// <param name="declared">Whether the conversions that types declare count.</param>
    private static bool ConvertsImplicitly(BoundExpression expression, TypeSymbol type, bool declared = true) =>
        expression.Type.IsSameAs(type) || expression.Type.IsError || type.IsError
        || IsSpanSource(expression.Type, type)
        || FunctionValueConverts(expression.Type, type)
        || (type.IsNullableFunction && expression.Type.Special == SpecialType.Null)
        || (type.IsValueNullable && !expression.Type.IsNullable
            && (expression.Type.Special == SpecialType.Null || ConvertsImplicitly(expression, type.Underlying!, declared)))
        || (expression is BoundLiteral literal && Adapt(literal, type) is not null)
        || (expression is BoundAggregate { Type.IsTuple: true } tuple && type.IsTuple && tuple.Parts.Count == type.Elements.Count
            && PartsConvert(tuple, type, declared))
        || (!expression.Type.IsAggregate && !type.IsAggregate && Conversions.IsImplicit(expression.Type, type))
        || Conversions.IsBoxing(expression.Type, type)
        || VariantTypes.ValueConverts(expression.Type, type)
        || (declared && DeclaredConversion(expression, type, isExplicit: false, out _) is not null);

    /// <summary>Apart and without a lambda, since every argument of every call asks.</summary>
    private static bool PartsConvert(BoundAggregate tuple, TypeSymbol type, bool declared)
    {
        for (int i = 0; i < tuple.Parts.Count; i++)
        {
            if (!ConvertsImplicitly(tuple.Parts[i], type.Elements[i], declared))
            {
                return false;
            }
        }

        return true;
    }

    // Names.

    /// <summary>Whether the parser let the token pass, as it does for '_' before ',' or ')'.</summary>
    private bool FollowedByCommaOrParenthesis(SyntaxToken token)
    {
        string text = Source.Text;
        int i = token.Span.End;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        return i < text.Length && text[i] is ',' or ')';
    }

    private BoundExpression BindName(NameExpressionSyntax syntax, TypeSymbol? target)
    {
        SyntaxToken name = syntax.Name;
        if (name.IsMissing)
        {
            return new BoundErrorExpression(syntax);
        }

        if (name.Kind == SyntaxKind.Underscore)
        {
            // Reported by the parser, except before ',' or ')', where only a tuple that is assigned can take it.
            if (FollowedByCommaOrParenthesis(name))
            {
                Error(Codes.UnderscoreAsName, name);
            }

            return new BoundErrorExpression(syntax);
        }

        object? found = Lookup(name.ValueText);
        if (ReferenceEquals(found, s_languageMember))
        {
            return BindMemberAccess(ThisMember(syntax), target);
        }

        return BindFound(syntax, name, found, target);
    }

    /// <summary>The value of what a name stands for, written alone or after its module.</summary>
    private BoundExpression BindFound(ExpressionSyntax syntax, SyntaxToken name, object? found, TypeSymbol? target)
    {
        // The fields and properties of a type are only named alone.
        switch (found)
        {
            case GlobalSymbol { Owner: { } owner } member when !CanSee(member, owner, member.IsPrivate, isProtected: false, syntax):
                return new BoundErrorExpression(syntax);
            case VariableSymbol variable:
                NoteUse(variable, syntax);
                return ReadVariable(syntax, variable);
            case ConstantSymbol constant:
                NoteUse(constant, syntax);
                ConstantValue? value = constant.State == ConstantState.Done ? constant.Value : _owner.Constant(constant, name);
                if (value is not { } known)
                {
                    return new BoundErrorExpression(syntax);
                }

                var literal = new BoundLiteral(syntax, known, constant.Adaptable);
                return target is not null && Adapt(literal, target) is { } adapted ? adapted : literal;
            case FieldSymbol field:
                NoteUse(field, syntax);
                return BindImplicitThisField((NameExpressionSyntax)syntax, field);
            case PropertySymbol property:
                NoteUse(property, syntax);
                return BindImplicitProperty((NameExpressionSyntax)syntax, property);
            case EnumCaseSymbol enumCase:
                return CaseValue(syntax, enumCase);
            case IReadOnlyList<Symbol> overloads:
                return BindFunctionValue(syntax, name.ValueText, overloads, target);
            case StructSymbol or TypeParameterSymbol:
                Error(Codes.NotSupportedYet, syntax, "types as values");
                return new BoundErrorExpression(syntax);
            case EventSymbol symbol:
                return BindEventValue(syntax, symbol, symbol.IsStatic ? null : ImplicitEventReceiver(syntax, symbol));
            case ModuleNameSymbol module:
                Error(Codes.ModuleAsValue, syntax, module.Name);
                return new BoundErrorExpression(syntax);
            default:
                if (TypeSymbol.FromName(name.ValueText) is not null)
                {
                    Error(Codes.NotSupportedYet, syntax, "types as values");
                }
                else
                {
                    Error(Codes.UndefinedName, syntax, name.ValueText);
                }

                return new BoundErrorExpression(syntax);
        }
    }

    // Operators.

    private BoundExpression BindPrefix(PrefixUnarySyntax syntax, TypeSymbol? target)
    {
        switch (syntax.Operator.Kind)
        {
            case SyntaxKind.PlusPlus or SyntaxKind.MinusMinus:
                return BindIncrement(syntax, syntax.Operand, syntax.Operator, isPrefix: true);
            case SyntaxKind.Bang:
                return BindUnary(syntax, UnaryOperator.LogicalNot, BindValue(syntax.Operand, TypeSymbol.Bool), t => t == TypeSymbol.Bool);
            case SyntaxKind.Tilde:
            {
                BoundExpression operand = BindValue(syntax.Operand, target);
                if (BindOperator(syntax, "operator ~", operand, null) is { } defined)
                {
                    return defined;
                }

                if (operand.Type.IsSimpleEnum && operand.Type.Struct!.IsFlags)
                {
                    // On the bits of the integer, then back to the enum.
                    BoundExpression flipped = BindUnary(syntax, UnaryOperator.BitwiseNot, AsScalar(operand), t => t.IsInteger);
                    return AsEnum(flipped, operand.Type);
                }

                return BindUnary(syntax, UnaryOperator.BitwiseNot, operand, t => t.IsInteger);
            }
            case SyntaxKind.Minus:
            {
                BoundExpression operand = BindValue(syntax.Operand, target);
                return BindOperator(syntax, "operator -", operand, null) ?? BindUnary(syntax, UnaryOperator.Negate, operand, t => t.IsSigned || t.IsFloat);
            }

            default:
                Error(Codes.NotSupportedYet, syntax.Operator, $"'{syntax.Operator.Text}'");
                return new BoundErrorExpression(syntax);
        }
    }

    private BoundExpression BindUnary(PrefixUnarySyntax syntax, UnaryOperator op, BoundExpression operand, Func<TypeSymbol, bool> accepts)
    {
        if (operand.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (!accepts(operand.Type))
        {
            Error(Codes.UnaryOperatorType, syntax, syntax.Operator.Text, operand.Type.Name);
            return new BoundErrorExpression(syntax);
        }

        bool isChecked = _checked && op == UnaryOperator.Negate && operand.Type.IsInteger;
        ConstantValue? constant = operand.Constant is { } value ? ConstantFolding.Unary(op, value, isChecked, out _) : null;
        return new BoundUnary(syntax, op, operand, constant, isChecked && constant is null);
    }

    private static BinaryOperator? BinaryOperatorOf(SyntaxKind kind) => kind switch
    {
        SyntaxKind.Plus or SyntaxKind.PlusEquals => BinaryOperator.Add,
        SyntaxKind.Minus or SyntaxKind.MinusEquals => BinaryOperator.Subtract,
        SyntaxKind.Star or SyntaxKind.StarEquals => BinaryOperator.Multiply,
        SyntaxKind.Slash or SyntaxKind.SlashEquals => BinaryOperator.Divide,
        SyntaxKind.Percent or SyntaxKind.PercentEquals => BinaryOperator.Remainder,
        SyntaxKind.Amp or SyntaxKind.AmpEquals => BinaryOperator.And,
        SyntaxKind.Bar or SyntaxKind.BarEquals => BinaryOperator.Or,
        SyntaxKind.Caret or SyntaxKind.CaretEquals => BinaryOperator.Xor,
        SyntaxKind.LessLess or SyntaxKind.LessLessEquals => BinaryOperator.ShiftLeft,
        SyntaxKind.GreaterGreater or SyntaxKind.GreaterGreaterEquals => BinaryOperator.ShiftRight,
        SyntaxKind.EqualsEquals or SyntaxKind.EqualsEqualsEquals => BinaryOperator.Equal,
        SyntaxKind.BangEquals or SyntaxKind.BangEqualsEquals => BinaryOperator.NotEqual,
        SyntaxKind.Less => BinaryOperator.Less,
        SyntaxKind.LessEquals => BinaryOperator.LessOrEqual,
        SyntaxKind.Greater => BinaryOperator.Greater,
        SyntaxKind.GreaterEquals => BinaryOperator.GreaterOrEqual,
        SyntaxKind.AmpAmp => BinaryOperator.LogicalAnd,
        SyntaxKind.BarBar => BinaryOperator.LogicalOr,
        _ => null,
    };

    internal static bool IsComparisonOperator(BinaryOperator op) => IsComparison(op);

    private static bool IsComparison(BinaryOperator op) => op is >= BinaryOperator.Equal and <= BinaryOperator.GreaterOrEqual;

    private static bool IsShift(BinaryOperator op) => op is BinaryOperator.ShiftLeft or BinaryOperator.ShiftRight;

    private BoundExpression BindBinary(BinaryExpressionSyntax syntax, TypeSymbol? target)
    {
        if (syntax.Operator.Kind == SyntaxKind.QuestionQuestion)
        {
            return BindCoalesce(syntax, target);
        }

        if (BinaryOperatorOf(syntax.Operator.Kind) is not { } op)
        {
            Error(Codes.NotSupportedYet, syntax.Operator, $"'{syntax.Operator.Text}'");
            return new BoundErrorExpression(syntax);
        }

        TypeSymbol? operandTarget = op switch
        {
            BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr => TypeSymbol.Bool,
            _ when IsComparison(op) => null,
            // Operators that types define need not give the type of their operands.
            _ when _owner.HasOperators && target is not null && DefinerOf(target.NonNull) is { IsFlags: false } && !(IsTargetTyped(syntax.Left) && IsTargetTyped(syntax.Right)) => null,
            _ => target,
        };
        BoundExpression left, right;
        if (operandTarget is null && IsTargetTyped(syntax.Left) && !IsTargetTyped(syntax.Right) && !IsShift(op))
        {
            // .Epic == r: the other side gives the case its type. Binding order is not evaluation order.
            right = BindValue(syntax.Right, null);
            left = BindValue(syntax.Left, right.Type.IsError ? null : right.Type);
        }
        else
        {
            left = BindValue(syntax.Left, operandTarget);
            TypeSymbol? rightTarget = IsShift(op) ? null : operandTarget ?? (IsTargetTyped(syntax.Right) && !left.Type.IsError ? left.Type : null);
            rightTarget = RightTarget(op, left, syntax.Right, rightTarget);
            if (op is BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr && Facts(left, op == BinaryOperator.LogicalAnd) is { } facts)
            {
                // x != null && x.alive: the right side runs only where the left one says.
                NarrowingState saved = SaveNarrowing();
                AddNarrowed(facts);
                right = BindValue(syntax.Right, rightTarget);
                RestoreNarrowing(saved);
            }
            else
            {
                right = BindValue(syntax.Right, rightTarget);
            }
        }

        return BindBinaryOperation(syntax, op, syntax.Operator, compound: false, left, right);
    }

    /// <summary>Finds the type both operands share, converting one of them if needed; null if there is none.</summary>
    private TypeSymbol? CommonType(ref BoundExpression left, ref BoundExpression right)
    {
        if (left.Type.IsError || right.Type.IsError)
        {
            return TypeSymbol.Error;
        }

        if (left.Type.View != right.Type.View)
        {
            // Both as the stricter view of the two.
            TypeSymbol asLeft = left.Type.SeenWith(right.Type);
            right = Convert(right, right.Type.SeenWith(left.Type), right.Syntax, isExplicit: false);
            left = Convert(left, asLeft, left.Syntax, isExplicit: false);
        }

        if (left.Type.IsSameAs(right.Type))
        {
            return left.Type;
        }

        if (left.Type.IsFunctionValue || right.Type.IsFunctionValue)
        {
            // Function values compare as the type that the other converts to: a nullable one, or null.
            BoundExpression other = left.Type.IsFunctionValue ? right : left;
            TypeSymbol function = left.Type.IsFunctionValue ? left.Type : right.Type;
            TypeSymbol? common = other.Type.Special == SpecialType.Null ? function.Nullable
                : FunctionValueConverts(other.Type, function) ? function
                : FunctionValueConverts(function, other.Type) ? other.Type
                : null;
            if (common is null)
            {
                return null;
            }

            left = Convert(left, common, left.Syntax, isExplicit: false);
            right = Convert(right, common, right.Syntax, isExplicit: false);
            return common;
        }

        if (VariantTypes.ValueConverts(left.Type, right.Type) || VariantTypes.ValueConverts(right.Type, left.Type))
        {
            TypeSymbol wider = VariantTypes.ValueConverts(left.Type, right.Type) ? right.Type : left.Type;
            left = Convert(left, wider, left.Syntax, isExplicit: false);
            right = Convert(right, wider, right.Syntax, isExplicit: false);
            return wider;
        }

        bool leftNull = left.Type.Special == SpecialType.Null, rightNull = right.Type.Special == SpecialType.Null;
        if (left.Type.IsValueNullable || right.Type.IsValueNullable
            || (leftNull && right.Type is { IsReference: false, HasValue: true })
            || (rightNull && left.Type is { IsReference: false, HasValue: true }))
        {
            // A value and null, or a value and its nullable type: both as the nullable type.
            TypeSymbol nullable = left.Type.IsValueNullable ? left.Type
                : right.Type.IsValueNullable ? right.Type
                : (leftNull ? right.Type : left.Type).Nullable;
            if (!ConvertsImplicitly(left, nullable) || !ConvertsImplicitly(right, nullable))
            {
                return null;
            }

            left = Convert(left, nullable, left.Syntax, isExplicit: false);
            right = Convert(right, nullable, right.Syntax, isExplicit: false);
            return nullable;
        }

        if (left.Type.IsAggregate || right.Type.IsAggregate)
        {
            return null;
        }

        if (left.Type.IsReference && right.Type.IsReference && (left.Type.Special == SpecialType.Null || right.Type.Special == SpecialType.Null))
        {
            // x == null: both as the nullable type of x.
            TypeSymbol nullable = (left.Type.Special == SpecialType.Null ? right.Type : left.Type).Nullable;
            left = Convert(left, nullable, left.Syntax, isExplicit: false);
            right = Convert(right, nullable, right.Syntax, isExplicit: false);
            return nullable;
        }

        var leftLiteral = left as BoundLiteral;
        var rightLiteral = right as BoundLiteral;
        bool leftAdapts = leftLiteral?.Adaptable is not null, rightAdapts = rightLiteral?.Adaptable is not null;
        if (leftAdapts && !rightAdapts && Adapt(leftLiteral!, right.Type) is { } adaptedLeft)
        {
            left = adaptedLeft;
            return right.Type;
        }

        if (rightAdapts && !leftAdapts && Adapt(rightLiteral!, left.Type) is { } adaptedRight)
        {
            right = adaptedRight;
            return left.Type;
        }

        if (Conversions.IsImplicit(left.Type, right.Type))
        {
            left = Convert(left, right.Type, left.Syntax, isExplicit: false);
            return right.Type;
        }

        if (Conversions.IsImplicit(right.Type, left.Type))
        {
            right = Convert(right, left.Type, right.Syntax, isExplicit: false);
            return left.Type;
        }

        if (leftAdapts && rightAdapts)
        {
            if (Adapt(leftLiteral!, right.Type) is { } l)
            {
                left = l;
                return right.Type;
            }

            if (Adapt(rightLiteral!, left.Type) is { } r)
            {
                right = r;
                return left.Type;
            }
        }

        return null;
    }

    private void ReportOperandTypes(SyntaxNode syntax, string op, TypeSymbol left, TypeSymbol right)
    {
        if (left.IsInteger && right.IsInteger)
        {
            Error(Codes.MixedIntegerTypes, syntax, op, left.Name, right.Name, left.Name);
        }
        else
        {
            Error(Codes.BinaryOperatorTypes, syntax, op, left.Name, right.Name);
        }
    }

    /// <param name="operatorToken">The operator as written; its text is only read for a diagnostic.</param>
    /// <param name="compound">The operator is a compound assignment such as <c>+=</c>, whose operation is <c>+</c>.</param>
    private BoundExpression BindBinaryOperation(SyntaxNode syntax, BinaryOperator op, SyntaxToken operatorToken, bool compound, BoundExpression left, BoundExpression right)
    {
        string opText() => compound ? operatorToken.Text[..^1] : operatorToken.Text;

        if (left.Type.IsError || right.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (OperatorName(op) is { } name && BindOperator(syntax, name, left, right) is { } defined)
        {
            return defined;
        }

        if ((left.Type.IsString || right.Type.IsString || IsString(left.Type) && IsString(right.Type))
            && BindStringOperation(syntax, op, operatorToken, left, right) is { } text)
        {
            return text;
        }

        bool isEquality = op is BinaryOperator.Equal or BinaryOperator.NotEqual && operatorToken.Kind is not (SyntaxKind.EqualsEqualsEquals or SyntaxKind.BangEqualsEquals);
        if (isEquality && (left.Type.IsValueNullable || right.Type.IsValueNullable) && (left.Type.NonNull.IsReference || right.Type.NonNull.IsReference)
            && BindUnlikeEquality(syntax, op, left, right) is { } held)
        {
            return held;
        }

        if (op is BinaryOperator.Equal or BinaryOperator.NotEqual && (left.Type.IsValueNullable || right.Type.IsValueNullable)
            && operatorToken.Kind is not (SyntaxKind.EqualsEqualsEquals or SyntaxKind.BangEqualsEquals))
        {
            return BindNullableEquality(syntax, op, operatorToken, left, right);
        }

        if (op is >= BinaryOperator.Less and <= BinaryOperator.GreaterOrEqual && _owner.Module.Comparable is { } comparable
            && BindComparison(syntax, op, left, right, comparable) is { } compared)
        {
            return compared;
        }

        TypeSymbol type;
        if (IsShift(op))
        {
            if (!left.Type.IsInteger || !right.Type.IsInteger)
            {
                Error(Codes.BinaryOperatorTypes, syntax, opText(), left.Type.Name, right.Type.Name);
                return new BoundErrorExpression(syntax);
            }

            type = left.Type;
        }
        else
        {
            if (CommonType(ref left, ref right) is not { } common)
            {
                if (isEquality && BindUnlikeEquality(syntax, op, left, right) is { } unlike)
                {
                    return unlike;
                }

                ReportOperandTypes(syntax, opText(), left.Type, right.Type);
                return new BoundErrorExpression(syntax);
            }

            if (common.IsValueNullable)
            {
                if (op is BinaryOperator.Equal or BinaryOperator.NotEqual)
                {
                    return BindNullableEquality(syntax, op, operatorToken, left, right);
                }

                Error(Codes.BinaryOperatorTypes, syntax, opText(), left.Type.Name, right.Type.Name);
                return new BoundErrorExpression(syntax);
            }

            if (common.NonNull.Special == SpecialType.TypeParameter)
            {
                return BindParameterEquality(syntax, op, operatorToken, left, right, common);
            }

            if (common.IsFunctionValue)
            {
                // The same function with the same environment: both registers compared.
                if (op is not (BinaryOperator.Equal or BinaryOperator.NotEqual) || operatorToken.Kind is SyntaxKind.EqualsEqualsEquals or SyntaxKind.BangEqualsEquals)
                {
                    Error(Codes.BinaryOperatorTypes, syntax, opText(), left.Type.Name, right.Type.Name);
                    return new BoundErrorExpression(syntax);
                }

                var functions = new BoundBinary(syntax, op, left, right, TypeSymbol.Bool, null);
                if (functions.ComparesFunctions)
                {
                    MarkValueBranches();
                }

                return functions;
            }

            if (common.IsAggregate)
            {
                bool isIdentity = operatorToken.Kind is SyntaxKind.EqualsEqualsEquals or SyntaxKind.BangEqualsEquals;
                if (op is BinaryOperator.Equal or BinaryOperator.NotEqual && !isIdentity && !HoldsSpan(common))
                {
                    return BindEquality(syntax, op, left, right);
                }

                if (isIdentity)
                {
                    Error(Codes.IdentityOfValues, syntax, opText(), common.Name);
                }
                else
                {
                    Error(Codes.BinaryOperatorTypes, syntax, opText(), left.Type.Name, right.Type.Name);
                }

                return new BoundErrorExpression(syntax);
            }

            if (common.IsSimpleEnum && op is BinaryOperator.Equal or BinaryOperator.NotEqual && OwnEquality(common) is not null
                && operatorToken.Kind is not (SyntaxKind.EqualsEqualsEquals or SyntaxKind.BangEqualsEquals))
            {
                return BindEquality(syntax, op, left, right);
            }

            if (common.IsSimpleEnum)
            {
                return BindEnumOperation(syntax, op, opText(), left, right, common);
            }

            if (operatorToken.Kind is SyntaxKind.EqualsEqualsEquals or SyntaxKind.BangEqualsEquals && !common.IsReference)
            {
                Error(Codes.IdentityOfValues, syntax, opText(), common.Name);
                return new BoundErrorExpression(syntax);
            }

            if (common.IsReference)
            {
                if (op is not (BinaryOperator.Equal or BinaryOperator.NotEqual))
                {
                    Error(Codes.BinaryOperatorTypes, syntax, opText(), left.Type.Name, right.Type.Name);
                    return new BoundErrorExpression(syntax);
                }

                if (operatorToken.Kind is not (SyntaxKind.EqualsEqualsEquals or SyntaxKind.BangEqualsEquals))
                {
                    if (left.Constant is null && right.Constant is null)
                    {
                        return BindEquality(syntax, op, left, right);
                    }
                }

                ConstantValue? same = left.Constant is not null && right.Constant is not null ? ConstantValue.Boolean(op == BinaryOperator.Equal) : null;
                return new BoundBinary(syntax, op, left, right, TypeSymbol.Bool, same);
            }

            bool accepted = op switch
            {
                BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr => common == TypeSymbol.Bool,
                BinaryOperator.And or BinaryOperator.Or or BinaryOperator.Xor => common.IsInteger || common == TypeSymbol.Bool,
                BinaryOperator.Equal or BinaryOperator.NotEqual => common.IsNumeric || common == TypeSymbol.Bool || common == TypeSymbol.Char,
                _ when IsComparison(op) => common.IsNumeric || common == TypeSymbol.Char,
                _ => common.IsNumeric,
            };
            if (!accepted)
            {
                Error(Codes.BinaryOperatorTypes, syntax, opText(), left.Type.Name, right.Type.Name);
                return new BoundErrorExpression(syntax);
            }

            type = IsComparison(op) ? TypeSymbol.Bool : common;
        }

        bool isChecked = _checked && type.IsInteger && (op is BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply);
        ConstantValue? constant = left.Constant is { } a && right.Constant is { } b
            ? ConstantFolding.Binary(op, type, a, b, isChecked, out _)
            : null;

        // false && x and true || x are known whatever x is, but x still runs if it has effects: fold only without them.
        if (constant is null && op is BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr
            && left.Constant is { } known && known.AsBool == (op == BinaryOperator.LogicalOr) && !right.HasSideEffects)
        {
            constant = known;
        }

        return new BoundBinary(syntax, op, left, right, type, constant, isChecked && constant is null);
    }

    // Assignments.

    /// <summary>A place that can be assigned, after reporting why it cannot be; null on error.</summary>
    /// <param name="subscribes">For <c>+=</c> and <c>-=</c>: a value of an event type is given as it is, since they do not change it.</param>
    private BoundExpression? BindAssignablePlace(ExpressionSyntax target, bool isIncrement, bool subscribes = false)
    {
        target = Unparenthesize(target);
        if (_owner.HasExtensions && target is NameExpressionSyntax alone && ReferenceEquals(Lookup(alone.Name.ValueText), s_languageMember))
        {
            target = ThisMember(alone);
        }

        ModuleSymbol? module = target is MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: null, Name.IsMissing: false } inModule ? ModuleNamed(inModule.Target) : null;
        if (target is NameExpressionSyntax || module is not null)
        {
            SyntaxToken name = target is NameExpressionSyntax written ? written.Name : ((MemberAccessSyntax)target).Name;
            if (name.IsMissing)
            {
                return null;
            }

            object? found = module is null ? Lookup(name.ValueText) : FindIn(module, name);
            switch (found)
            {
                case VariableSymbol { Type.NonNull.IsEvent: true } or FieldSymbol { Type.NonNull.IsEvent: true } or PropertySymbol { Type.NonNull.IsEvent: true } when subscribes:
                    return BindValue(target, null);
                case ParameterSymbol { IsMutable: false } parameter:
                    Error(Codes.AssignToParameter, target, parameter.Name);
                    return null;
                case GlobalSymbol { IsMutable: false } global:
                    Error(Codes.AssignToLetGlobal, target, global.Name);
                    return null;
                case LocalSymbol { IsMutable: false } local when isIncrement:
                    Error(Codes.IncrementLet, target, local.Name);
                    return null;
                case GlobalSymbol { Owner: { } owner } global when !CanSee(global, owner, global.IsPrivate, isProtected: false, target):
                    return null;
                case VariableSymbol variable when _enclosing is not null && IsOuter(variable):
                    return CapturePlace(target, variable);
                case LocalSymbol { Box: { } box }:
                    return BoxValue(target, new BoundVariableExpression(target, box));
                case VariableSymbol variable:
                    if (variable is GlobalSymbol stored)
                    {
                        NoteUse(stored, target);
                        NeedsActualStorage(stored);
                    }

                    return new BoundVariableExpression(target, variable);
                case FieldSymbol field:
                    NoteUse(field, target);
                    return CheckMutablePlace(BindImplicitThisField((NameExpressionSyntax)target, field), isIncrement);
                case PropertySymbol property:
                {
                    NoteUse(property, target);
                    _placeSyntax = target;
                    BoundExpression place = BindImplicitProperty((NameExpressionSyntax)target, property);
                    _placeSyntax = null;
                    return place.Type.IsError ? null : CheckMutablePlace(place, isIncrement);
                }

                case ConstantSymbol constant:
                    Error(Codes.AssignToConstant, target, constant.Name);
                    return null;
                case null:
                    if (module is null)
                    {
                        Error(Codes.UndefinedName, target, name.ValueText);
                    }

                    return null;
                default:
                    Error(Codes.NotAssignable, target);
                    return null;
            }
        }

        if (target is MemberAccessSyntax or ElementAccessSyntax or KeywordExpressionSyntax { Kind: SyntaxKind.ThisExpression })
        {
            // A property there is the place itself; inside the receiver, a read.
            ExpressionSyntax? saved = _placeSyntax;
            _placeSyntax = target;
            BoundExpression place = BindExpression(target, null);
            _placeSyntax = saved;
            return place.Type.IsError ? null
                : subscribes && place.Type.NonNull.IsEvent ? ReadPlace(place)
                : CheckMutablePlace(place, isIncrement);
        }

        if (target is not MissingExpressionSyntax)
        {
            Error(Codes.NotAssignable, target);
        }

        return null;
    }

    /// <summary>
    /// The place itself if it can change: a <c>var</c> field of a place that can change, or a variable that
    /// can; inside a constructor, also the <c>let</c> fields of <c>this</c>, which flow analysis assigns once.
    /// A whole <c>let</c> local can be assigned too: flow analysis checks that it happens once.
    /// </summary>
    private BoundExpression? CheckMutablePlace(BoundExpression place, bool isIncrement) =>
        CanChange(place, wholeVariable: !isIncrement || place is not BoundVariableExpression, "its parts cannot be assigned") ? place : null;

    /// <summary>The receiver of a method that changes it, which must be a place that can change.</summary>
    private BoundExpression? CheckMutablePlace(BoundExpression place, string action) =>
        CanChangeThrough(place, place.Syntax, action) && CanChange(place, wholeVariable: false, action) ? place : null;

    /// <summary>Whether the place can change; if not, reports why, with <paramref name="action"/> for the general case.</summary>
    private bool CanChange(BoundExpression place, bool wholeVariable, string action)
    {
        switch (place)
        {
            case BoundVariableExpression { Variable: var variable }:
                if (variable.IsMutable || (wholeVariable && variable is LocalSymbol) || variable == _closing)
                {
                    return true;
                }

                if (variable is GlobalSymbol global)
                {
                    Error(Codes.AssignToLetGlobal, place.Syntax, global.Name);
                }
                else if (variable is ParameterSymbol { Ordinal: >= 0 } parameter && wholeVariable)
                {
                    Error(Codes.AssignToParameter, place.Syntax, parameter.Name);
                }
                else
                {
                    Error(Codes.ChangeReadonlyValue, place.Syntax, action);
                }

                return false;
            case BoundFieldAccess { Receiver.Type.IsSpan: true }:
                // The length of a span is part of its value: a new span is made with a slice.
                Error(Codes.ChangeReadonlyValue, place.Syntax, action);
                return false;
            case BoundFieldAccess access:
                if (access.Field is { IsMutable: false } field && !IsConstructorThis(access.Receiver))
                {
                    Error(Codes.AssignToLetField, place.Syntax, field.Name, field.Owner.Name);
                    return false;
                }

                // The fields of an object change through any reference to it that is not read-only.
                return CanChangeThrough(access.Receiver, place.Syntax, action) && (access.Receiver.Type.IsClass || CanChange(access.Receiver, wholeVariable: false, action));
            case BoundPropertyAccess property:
                return CanAssign(property, action);
            case BoundElementAccess element when FixedArrayOf(element) is { } fixedArray:
                // An element of a fixed array changes it.
                return CanChange(fixedArray, wholeVariable: false, action);
            case BoundElementAccess element:
                // The elements of an array change through any reference to it that is not read-only.
                return CanChangeThrough(element.Array, place.Syntax, action);
            default:
                Error(Codes.ChangeReadonlyValue, place.Syntax, action);
                return false;
        }
    }

    private bool IsConstructorThis(BoundExpression expression) =>
        expression is BoundVariableExpression { Variable: var variable }
        && (variable == _function?.ConstructorThis || (_function is { IsClassConstructor: true } && variable == _function.This));

    private BoundExpression BindAssignment(AssignmentExpressionSyntax syntax)
    {
        if (Unparenthesize(syntax.Target) is NameExpressionSyntax { Name.Kind: SyntaxKind.Underscore } && syntax.Operator.Kind == SyntaxKind.Equals)
        {
            // '_ = value' computes the value and drops it.
            return new BoundDiscard(syntax, BindExpression(syntax.Value, target: null));
        }

        if (syntax.Operator.Kind == SyntaxKind.QuestionQuestionEquals)
        {
            return BindCoalesceAssignment(syntax);
        }

        if (Unparenthesize(syntax.Target) is TupleExpressionSyntax tupleTarget && syntax.Operator.Kind == SyntaxKind.Equals)
        {
            return BindTupleAssignment(syntax, tupleTarget);
        }

        if (syntax.Operator.Kind is SyntaxKind.PlusEquals or SyntaxKind.MinusEquals && EventTarget(syntax.Target) is { } subscribed)
        {
            return BindSubscription(syntax, subscribed.Symbol, subscribed.Receiver);
        }

        BoundExpression? place = BindAssignablePlace(syntax.Target, isIncrement: false,
            subscribes: syntax.Operator.Kind is SyntaxKind.PlusEquals or SyntaxKind.MinusEquals && _owner.Module.Types.HasEventTypes);
        if (syntax.Operator.Kind == SyntaxKind.Equals)
        {
            BoundExpression value = place is null ? BindValue(syntax.Value, null) : BindConverted(syntax.Value, place.Type);
            if (place is BoundVariableExpression { Variable: var variable })
            {
                Assigned(variable, value is BoundConversion { IsExplicit: false } widened && widened.Type.IsReference ? widened.Operand : value);
            }

            if (place is BoundVariableExpression { Variable: { IsWeak: true } weakVariable })
            {
                WarnIfOnlyWeak(value, weakVariable.Name);
            }
            else if (place is BoundFieldAccess { Field: { IsWeak: true } weakField })
            {
                WarnIfOnlyWeak(value, weakField.Name);
            }

            if (place is not null)
            {
                CheckSpanAssignment(place, value);
                WarnIfCycle(place, value);
            }

            return place is null
                ? new BoundErrorExpression(syntax)
                : StoreThroughCollection(syntax, place, value, (target, held) => new BoundAssignment(syntax, target, held)) ?? new BoundAssignment(syntax, place, value);
        }

        BinaryOperator op = BinaryOperatorOf(syntax.Operator.Kind)!.Value;
        if (place is { Type.NonNull.IsEvent: true } && op is BinaryOperator.Add or BinaryOperator.Subtract)
        {
            return BindSubscription(syntax, null, place);
        }

        if (place is null || !CanRead(place))
        {
            BindValue(syntax.Value, null);
            return new BoundErrorExpression(syntax);
        }

        BoundExpression right = BindValue(syntax.Value, RightTarget(op, place, syntax.Value, IsShift(op) ? null : place.Type));
        BoundExpression operation = BindBinaryOperation(syntax, op, syntax.Operator, compound: true, place, right);
        if (operation.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (operation is BoundCall { Function.IsOperator: true })
        {
            return BindTypeCompound(syntax, op, place, right, operation);
        }

        return StoreThroughCollection(syntax, place, right, (target, held) => new BoundCompoundAssignment(
                syntax, target, Convert(BindBinaryOperation(syntax, op, syntax.Operator, compound: true, target, held), target.Type, syntax, isExplicit: false)))
            ?? new BoundCompoundAssignment(syntax, place, Convert(operation, place.Type, syntax, isExplicit: false));
    }

    private BoundExpression BindIncrement(ExpressionSyntax syntax, ExpressionSyntax operand, SyntaxToken op, bool isPrefix)
    {
        BoundExpression? place = BindAssignablePlace(operand, isIncrement: true);
        if (place is null || !CanRead(place))
        {
            return new BoundErrorExpression(syntax);
        }

        if (!place.Type.IsNumeric)
        {
            if (BindTypeIncrement(syntax, place, op.Kind == SyntaxKind.PlusPlus, isPrefix) is { } defined)
            {
                return defined;
            }

            if (place.Type == TypeSymbol.Char)
            {
                Error(Codes.NotSupportedYet, op, "'++' and '--' on char");
            }
            else if (!place.Type.IsError)
            {
                Error(Codes.UnaryOperatorType, syntax, op.Text, place.Type.Name);
            }

            return new BoundErrorExpression(syntax);
        }

        return new BoundIncrement(syntax, place, op.Kind == SyntaxKind.PlusPlus, isPrefix, _checked && place.Type.IsInteger);
    }

    // Calls.

    /// <summary><c>a?.f(…)</c>. Apart, so that the lambda allocates only here, not on every call bound.</summary>
    private BoundExpression BindNullConditionalCall(InvocationSyntax syntax, MemberAccessSyntax member)
    {
        string name = member.Name.ValueText;
        IReadOnlyList<ArgumentSyntax> arguments = syntax.Arguments.Arguments.Items;
        return BindNullConditional(syntax, member.Target, value =>
        {
            value = Constrained(value, name);
            if (_owner.HasExtensions && ExtensionMembers(syntax, value.Type, name) is { } added)
            {
                return BindExtensionCall(syntax, member, value, name, added);
            }

            if (BindLanguageCall(syntax, member, value, name, arguments) is { } language)
            {
                return language;
            }

            if (value.Type.IsString)
            {
                return BindStringCall(syntax, value, member, arguments);
            }

            return MethodsOf(value, member) is { Count: > 0 } methods
                ? BindCall(syntax, name, methods, Inputs(arguments), value)
                : new BoundErrorExpression(syntax);
        });
    }

    /// <summary>A method that every type has, or one of an array, a collection or a span. Null for any other.</summary>
    private BoundExpression? BindLanguageCall(InvocationSyntax syntax, MemberAccessSyntax member, BoundExpression receiver, string name, IReadOnlyList<ArgumentSyntax> arguments)
    {
        if (name is "equals" or "hash" or "toString" or "compareTo" && BindAutomaticMember(syntax, name, receiver, arguments) is { } automatic)
        {
            return automatic;
        }

        TypeSymbol type = receiver.Type;
        return name == "contentEquals" && IsCollection(type) ? BindContentEquals(syntax, receiver, arguments)
            : type.IsList ? BindListCall(syntax, receiver, member, arguments)
            : type.IsSpan ? BindSpanCall(syntax, receiver, member, arguments)
            : type.IsMap || type.IsSet ? BindMapCall(syntax, receiver, member, arguments)
            : type.IsGenerator ? BindGeneratorCall(syntax, receiver, member, arguments)
            : type.IsCoroutine ? BindCoroutineMethod(syntax, receiver, member)
            : IsReflectionClass(type) ? BindReflectionCall(syntax, member, receiver, name, arguments)
            : null;
    }

    /// <summary>A call of what a name stands for, written alone or after its module.</summary>
    private BoundExpression BindCallOf(InvocationSyntax syntax, ExpressionSyntax callee, string name, object found)
    {
        IReadOnlyList<ArgumentSyntax> arguments = syntax.Arguments.Arguments.Items;
        return found switch
        {
            StructSymbol structure => BindConstruction(syntax, structure, Inputs(arguments), deduces: structure.IsGenericDefinition),
            TypeParameterSymbol parameter => BindCreation(syntax, parameter),
            EventSymbol raised => BindRaise(syntax, raised, raised.IsStatic ? null : ImplicitEventReceiver(callee, raised)),

            // A method of the struct around is called on this; a static one, as it is.
            IReadOnlyList<Symbol> overloads => BindCall(syntax, name, overloads, Inputs(arguments), ImplicitReceiver(callee, overloads), implicitReceiver: true),

            // A variable, a field or a property: its value is called.
            _ => BindValueCall(syntax, BindValue(callee, null)),
        };
    }

    private BoundExpression BindInvocation(InvocationSyntax syntax, TypeSymbol? target)
    {
        ExpressionSyntax callee = Unparenthesize(syntax.Target);
        IReadOnlyList<ArgumentSyntax> arguments = syntax.Arguments.Arguments.Items;
        if (_owner.HasExtensions && callee is NameExpressionSyntax alone && ReferenceEquals(Lookup(alone.Name.ValueText), s_languageMember))
        {
            callee = ThisMember(alone);
        }

        switch (callee)
        {
            case NameExpressionSyntax { Name: var name } when !name.IsMissing:
            {
                object? found = Lookup(name.ValueText);
                if (found is null && TypeSymbol.FromName(name.ValueText) is { } type)
                {
                    return BindConversionCall(syntax, type);
                }

                if (found is null && name.ValueText == "Array")
                {
                    return BindArrayCreation(syntax, null, target);
                }

                if (found is null && name.ValueText == "List")
                {
                    return BindListCreation(syntax, null, target);
                }

                if (found is null && name.ValueText is "Map" or "Set")
                {
                    return BindMapCreation(syntax, name.ValueText == "Map", null, target);
                }

                if (found is null && name.ValueText == "print")
                {
                    return BindPrint(syntax, arguments);
                }

                if (found is null && name.ValueText == "freeze")
                {
                    return BindFreeze(syntax, arguments, target);
                }

                if (found is null && s_waits.Contains(name.ValueText))
                {
                    return BindWait(syntax, name.ValueText);
                }

                if (found is null && name.ValueText is "assert" or "panic" or "unreachable")
                {
                    Error(Codes.NotSupportedYet, syntax, $"{name.ValueText} inside an expression");
                    return new BoundErrorExpression(syntax);
                }

                if (found is null)
                {
                    Error(Codes.UndefinedName, callee, name.ValueText);
                    break;
                }

                return BindCallOf(syntax, callee, name.ValueText, found);
            }

            case MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: null, Name.IsMissing: false } inModule when ModuleNamed(inModule.Target) is { } module:
            {
                if (FindIn(module, inModule.Name) is { } found)
                {
                    return BindCallOf(syntax, callee, inModule.Name.ValueText, found);
                }

                break;
            }

            case GenericNameExpressionSyntax { Name.ValueText: "Array", TypeArguments.Arguments.Items: [TypeSyntax element] } generic when Lookup("Array") is null:
                _ = generic;
                return BindArrayCreation(syntax, element, target);
            case GenericNameExpressionSyntax { Name.ValueText: "List", TypeArguments.Arguments.Items: [TypeSyntax item] } when Lookup("List") is null:
                return BindListCreation(syntax, item, target);
            case GenericNameExpressionSyntax { Name.ValueText: "Map" or "Set" } collection when Lookup(collection.Name.ValueText) is null:
                return BindMapCreation(syntax, collection.Name.ValueText == "Map", collection.TypeArguments.Arguments.Items, target);
            case GenericNameExpressionSyntax { Name.IsMissing: false } generic:
                return BindGenericCall(syntax, generic);
            case MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: { } typeArguments, Name.IsMissing: false } generic:
                return BindGenericMemberCall(syntax, generic, typeArguments);
            case ImplicitMemberExpressionSyntax implicitMember when !implicitMember.Name.IsMissing:
            {
                if (ImplicitCase(implicitMember, target) is { } enumCase)
                {
                    return BindCaseCall(syntax, enumCase, arguments);
                }

                break;
            }

            case MemberAccessSyntax member when member.Dot.Kind == SyntaxKind.Dot && member.TypeArguments is null && !member.Name.IsMissing:
            {
                string name = member.Name.ValueText;
                if (StaticTarget(member.Target) is { } structure)
                {
                    bool deduces = LacksArguments(member.Target, structure);
                    if (structure.Lookup(name) is [EnumCaseSymbol enumCase])
                    {
                        return BindCaseCall(syntax, enumCase, arguments, deduces);
                    }

                    if (!deduces && structure.Lookup(name) is [EventSymbol { IsStatic: true } raisedStatic, ..])
                    {
                        return BindRaise(syntax, raisedStatic, null);
                    }

                    List<FunctionSymbol> functions = [.. structure.Lookup(name).OfType<FunctionSymbol>()];
                    if (functions.Count > 0)
                    {
                        return BindCall(syntax, name, functions, Inputs(arguments), receiver: null, deducesOwner: deduces);
                    }

                    if (_owner.HasExtensions && (deduces ? OpenExtensionMembers(structure, name) : ExtensionMembers(syntax, structure.Type, name)) is { } given)
                    {
                        return BindStaticExtensionCall(syntax, member, name, given, deduces);
                    }

                    Error(structure.Lookup(name).Count == 0 ? Codes.NoMember : Codes.NotAFunction, member.Name, structure.Lookup(name).Count == 0 ? structure.Name : $"{structure.Name}.{name}", name);
                    break;
                }

                if (member.Target is KeywordExpressionSyntax { Kind: SyntaxKind.SuperExpression } super)
                {
                    return BindSuperCall(syntax, super, member, arguments);
                }

                if (_owner.HasExtensions && LanguageTarget(member.Target, name) is { } language && ExtensionMembers(syntax, language, name) is { } ofLanguage)
                {
                    return BindStaticExtensionCall(syntax, member, name, ofLanguage, deduces: false);
                }

                BoundExpression receiver = BindReceiver(member.Target);
                if (receiver.Type.IsError)
                {
                    break;
                }

                if (receiver.Type.IsNullable)
                {
                    Error(Codes.MaybeNull, member.Target, receiver.Type.Name);
                    break;
                }

                receiver = Constrained(receiver, name);
                if (_owner.HasExtensions && ExtensionMembers(syntax, receiver.Type, name) is { } added)
                {
                    return BindExtensionCall(syntax, member, receiver, name, added);
                }

                if (BindLanguageCall(syntax, member, receiver, name, arguments) is { } ofLanguageType)
                {
                    return ofLanguageType;
                }

                if (member.Name.Kind == SyntaxKind.IntegerLiteral)
                {
                    // t.0(x): an element of a tuple, called.
                    return BindValueCall(syntax, BindMemberOf(member, receiver, member.Name.Text, member.Name));
                }

                if ((receiver.Type.Struct ?? receiver.Type.Class) is { } eventOwner && eventOwner.Lookup(name) is [EventSymbol { IsStatic: false } raisedMember, ..])
                {
                    return BindRaise(syntax, raisedMember, receiver);
                }

                if ((receiver.Type.Struct ?? receiver.Type.Class) is { } owner && owner.Lookup(name) is [FieldSymbol or PropertySymbol, ..])
                {
                    // A method of the name wins; a field or property is read and its value called.
                    return BindValueCall(syntax, BindMemberOf(member, receiver, name, member.Name));
                }

                if (MethodsOf(receiver, member) is { } methods)
                {
                    if (methods.Count > 0)
                    {
                        return BindCall(syntax, name, methods, Inputs(arguments), receiver);
                    }

                    break;
                }

                if (receiver.Type is { IsSimpleEnum: true, Struct.IsFlags: true } && name == "has" && arguments.Count == 1)
                {
                    return BindHas(syntax, receiver, arguments[0]);
                }

                if (receiver.Type.IsString)
                {
                    return BindStringCall(syntax, receiver, member, arguments);
                }

                if (receiver.Type.IsFloat && name == "sqrt" && arguments.Count == 0)
                {
                    // The first member of the numbers, ahead of the library, because nbody needs it.
                    ConstantValue? folded = receiver.Constant is { } known ? ConstantFolding.Unary(UnaryOperator.SquareRoot, known) : null;
                    return new BoundUnary(syntax, UnaryOperator.SquareRoot, receiver, folded);
                }

                if (receiver.Type.IsAggregate || (receiver.Type.Parameter is not null && name is not ("hash" or "toString" or "equals")))
                {
                    Error(Codes.NoMember, member.Name, receiver.Type.Name, name);
                }
                else
                {
                    Error(Codes.NotSupportedYet, member, $"members of {receiver.Type.Name}");
                }

                break;
            }

            case MemberAccessSyntax { Dot.Kind: SyntaxKind.QuestionDot, TypeArguments: null } member when !member.Name.IsMissing:
                return BindNullConditionalCall(syntax, member);

            case MissingExpressionSyntax:
            case NameExpressionSyntax:
                break;
            case ElementAccessSyntax or InvocationSyntax or PostfixUnarySyntax or KeywordExpressionSyntax { Kind: SyntaxKind.ThisExpression }:
                // handlers[i](x), make()(x), this(x): the value of the expression is called.
                return BindValueCall(syntax, BindReceiver(callee));
            default:
                Error(Codes.NotSupportedYet, syntax.Target, "calls of this kind");
                break;
        }

        BindArgumentsForErrors(syntax.Arguments);
        return new BoundErrorExpression(syntax);
    }

    /// <summary>
    /// <c>x as Enemy</c>, an <c>Enemy?</c> that is null when the object is of another class, and
    /// <c>x as! Enemy</c>, which throws then and keeps the nullability of <c>x</c>. Neither uses a conversion
    /// that the program defines; to a parent or an interface, nothing needs checking.
    /// </summary>
    private BoundExpression BindCast(CastExpressionSyntax syntax)
    {
        BoundExpression value = BindValue(syntax.Value, null);
        TypeSymbol to = BindValueType(syntax.Type);
        if (value.Type.IsError || to.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        bool traps = syntax.Operator.Kind == SyntaxKind.AsBang;
        string what = traps ? "as!" : "as";
        if (!to.IsNullable && Conversions.IsBoxing(value.Type.NonNull, to))
        {
            // Written, so the copy is meant.
            return Boxed(value, value.Type.IsNullable || !traps ? to.Nullable : to, syntax);
        }

        if (to.IsAny && !Conversions.IsObject(value.Type) && Conversions.IsUpcast(value.Type.NonNull, to))
        {
            // A string, an array: the same reference.
            return new BoundConversion(syntax, value, value.Type.IsNullable || !traps ? to.Nullable : to, isExplicit: false, null);
        }

        if (CastTarget(value.Type, to, syntax.Type, what) is not { } target)
        {
            return new BoundErrorExpression(syntax);
        }

        if (target.Class is { Boxed: not null })
        {
            BoundExpression held = Unbox(syntax, value, target, to.NonNull, traps);
            return traps && to.IsNullable ? Convert(held, to.As(held.Type.View), syntax, isExplicit: false) : held;
        }

        // The T of an instance may be nullable, and then so is the result.
        bool nullable = value.Type.IsNullable || !traps || to.IsNullable;
        TypeSymbol result = nullable ? target.Nullable : target;
        if (Conversions.IsAlways(value.Type, target))
        {
            // Always of the class: as is only the conversion, and as! one too.
            return value.Type == result ? value : new BoundConversion(syntax, value, result, isExplicit: false, null);
        }

        return new BoundConversion(syntax, value, result, isExplicit: true, null, traps ? TypeCheck.Trap : TypeCheck.OrNull);
    }

    /// <summary><c>super.m(…)</c>: the method of the parent class, called on this without the vtable.</summary>
    private BoundExpression BindSuperCall(InvocationSyntax syntax, KeywordExpressionSyntax super, MemberAccessSyntax member, IReadOnlyList<ArgumentSyntax> arguments)
    {
        if (_struct is not { IsClass: true, Parent: { } parent } || This is not { } self)
        {
            Error(Codes.SuperOutsideClass, super);
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        string name = member.Name.ValueText;
        List<FunctionSymbol> methods = [.. parent.Lookup(name).OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method)];
        if (methods.Count == 0)
        {
            if (name == "hash" && arguments.Count == 0)
            {
                return CallOf(syntax, IntrinsicFunctions.ObjectHash, ThisRead(super, self));
            }

            if (name == "toString" && arguments.Count == 0)
            {
                return CallOf(syntax, IntrinsicFunctions.ObjectText, ThisRead(super, self));
            }

            if (name == "equals" && PlainArguments(arguments, 1))
            {
                // No parent has its own: the same object.
                BoundExpression other = BindValue((ExpressionSyntax)arguments[0].Value, parent.Type);
                other = Convert(other, (other.Type.IsAny ? TypeSymbol.Any : parent.Type).As(other.Type.View), arguments[0].Value, isExplicit: false);
                return other.Type.IsError ? other : Same(syntax, ThisRead(super, self), other);
            }

            Error(Codes.NoMember, member.Name, parent.Name, name);
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        BoundExpression bound = BindCall(syntax, name, methods, Inputs(arguments), ThisRead(super, self), direct: true);
        if (bound is not BoundCall call)
        {
            return bound;
        }

        if (call.Function.IsAbstract)
        {
            Error(Codes.SuperAbstract, member.Name, name, call.Function.Owner!.Name);
            return new BoundErrorExpression(syntax);
        }

        return new BoundDirectCall(syntax, call.Function, call.Arguments, call.EvaluationOrder, call.Receiver!);
    }

    /// <summary>
    /// The methods named in <paramref name="member"/> of a struct or class value; empty after reporting a member
    /// that is not a function, null for a value of another type.
    /// </summary>
    private List<FunctionSymbol>? MethodsOf(BoundExpression receiver, MemberAccessSyntax member)
    {
        if ((receiver.Type.Struct ?? receiver.Type.Class) is not { } owner)
        {
            return null;
        }

        string name = member.Name.ValueText;
        List<FunctionSymbol> methods = [.. owner.Lookup(name).OfType<FunctionSymbol>()];
        if (methods.Count == 0)
        {
            if (owner.Lookup(name).Count > 0)
            {
                Error(Codes.NotAFunction, member.Name, $"{owner.Name}.{name}");
                return [];
            }

            return owner.IsClass ? Missing() : null;
        }

        return methods;

        List<FunctionSymbol> Missing()
        {
            Error(Codes.NoMember, member.Name, owner.Name, name);
            return [];
        }
    }

    /// <summary>
    /// The struct that an expression names, when it is the name of a struct and not of a value. A generic one
    /// named without type arguments is its definition: see <see cref="LacksArguments"/>.
    /// </summary>
    private StructSymbol? StaticTarget(ExpressionSyntax syntax)
    {
        StructSymbol? type = TypeWritten(syntax);
        if (type is not null)
        {
            NoteUse(type, syntax);
        }

        return type;
    }

    private StructSymbol? TypeWritten(ExpressionSyntax syntax) => Unparenthesize(syntax) switch
    {
        NameExpressionSyntax { Name: { IsMissing: false } name } when Lookup(name.ValueText) is StructSymbol structure => structure,
        GenericNameExpressionSyntax { Name: { IsMissing: false } name } generic when Lookup(name.ValueText) is StructSymbol structure => StaticInstance(structure, generic.TypeArguments, generic),
        MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: { } arguments, Name.IsMissing: false } inModule when ModuleNamed(inModule.Target) is { } module =>
            FindIn(module, inModule.Name) is StructSymbol structure ? StaticInstance(structure, arguments, inModule) : null,
        MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: null, Name.IsMissing: false } member when ModuleNamed(member.Target) is { } module => FindIn(module, member.Name) as StructSymbol,
        _ => null,
    };

    private void BindArgumentsForErrors(ArgumentListSyntax arguments)
    {
        foreach (ArgumentSyntax argument in arguments.Arguments.Items)
        {
            if (argument.Value is ExpressionSyntax value)
            {
                BindExpression(value, target: null, allowVoid: true);
            }
        }
    }

    /// <summary><c>int(x)</c>, <c>u8(x)</c>, <c>float(x)</c>…: an explicit conversion.</summary>
    private BoundExpression BindConversionCall(InvocationSyntax syntax, TypeSymbol type)
    {
        IReadOnlyList<ArgumentSyntax> arguments = syntax.Arguments.Arguments.Items;
        if (arguments.Count != 1 || arguments[0].Name is not null || arguments[0].Modifier is not null || arguments[0].Value is not ExpressionSyntax value)
        {
            Error(Codes.ArgumentCount, syntax, type.Name, 1, arguments.Count);
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        if (!type.HasValue)
        {
            Error(Codes.TypeNotValid, syntax.Target, type.Name);
            return new BoundErrorExpression(syntax);
        }

        BoundExpression operand = BindValue(value, target: null);
        return Convert(operand, type, syntax, isExplicit: true);
    }

    /// <summary>An argument as written: from a call, or a field of a struct literal. Or one already bound, such as an operand.</summary>
    private readonly record struct ArgumentInput(SyntaxToken? Name, SyntaxToken? Modifier, SyntaxNode Value, SyntaxNode Syntax, BoundExpression? Bound = null);

    /// <summary>The arguments of a call, the fields of a struct literal or the operands of an operator, read without copying them.</summary>
    private readonly struct ArgumentInputs
    {
        private readonly IReadOnlyList<ArgumentSyntax>? _arguments;
        private readonly IReadOnlyList<FieldInitializerSyntax>? _fields;
        private readonly BoundExpression[]? _bound;

        public ArgumentInputs(IReadOnlyList<ArgumentSyntax> arguments) => _arguments = arguments;

        public ArgumentInputs(IReadOnlyList<FieldInitializerSyntax> fields) => _fields = fields;

        /// <param name="kind">How the bound arguments are passed.</param>
        public ArgumentInputs(BoundExpression[] bound, RefKind kind = RefKind.None)
        {
            _bound = bound;
            BoundKind = kind;
        }

        public RefKind BoundKind { get; }

        public int Count => _arguments?.Count ?? _bound?.Length ?? _fields!.Count;

        public ArgumentInput this[int index]
        {
            get
            {
                if (_arguments is not null)
                {
                    ArgumentSyntax argument = _arguments[index];
                    return new ArgumentInput(argument.Name, argument.Modifier, argument.Value, argument);
                }

                if (_bound is not null)
                {
                    SyntaxNode syntax = _bound[index].Syntax;
                    return new ArgumentInput(null, null, syntax, syntax, _bound[index]);
                }

                FieldInitializerSyntax field = _fields![index];
                return new ArgumentInput(field.Name, null, field.Value, field);
            }
        }
    }

    private static ArgumentInputs Inputs(IReadOnlyList<ArgumentSyntax> arguments) => new(arguments);

    /// <summary>
    /// A bound argument. A <c>ref</c>, <c>in</c> or <c>out</c> one keeps its place; <c>out let x</c> has no
    /// value until the call is chosen, which gives its type.
    /// </summary>
    private readonly record struct Argument(string? Name, SyntaxToken? NameToken, BoundExpression Value, RefKind Kind, OutDeclarationSyntax? Declaration, SyntaxNode Syntax)
    {
        /// <summary><c>out _</c>: like an <c>out let</c>, it fits any type.</summary>
        public bool IsDiscard { get; init; }

        public bool TakesAnyType => Declaration is not null || IsDiscard;
    }

    /// <summary>
    /// <c>Vec2(1, 2)</c>: a written constructor, or the automatic one, which is no call: the fields' values,
    /// as an aggregate.
    /// </summary>
    /// <param name="deduces">The type is generic and named without type arguments: the arguments give them.</param>
    private BoundExpression BindConstruction(SyntaxNode syntax, StructSymbol structure, ArgumentInputs arguments, bool deduces = false)
    {
        // The same name in the definition and in its instances, for the constructor recorded.
        string name = structure.Definition.Name;
        _codeCalls++;
        if (_function?.IsImplicit == true && structure.Type.IsReference && !IsInstance && !_isThrown)
        {
            _owner.Diagnostics.Add(Codes.ImplicitCreates, Source, syntax.Span, structure.Name);
        }

        NoteUse(structure, syntax);
        List<Symbol>? conversions = null;
        if (_owner.ConversionTargets?.Contains(structure.Definition) == true && arguments.Count == 1
            && arguments[0] is { Name: null, Modifier: null, Value: ExpressionSyntax written } && !NeedsTarget(written))
        {
            // T(x) may be a conversion that the type of x declares, or T itself.
            BoundExpression value = BindValue(written, null);
            if (value.Type.IsError)
            {
                return new BoundErrorExpression(syntax);
            }

            arguments = new ArgumentInputs([value]);
            conversions = ConversionsTo(structure, value, deduces);
            if (conversions.Count > 0 && (structure.IsEnum || structure.IsAbstract))
            {
                return BindCall(syntax, name, conversions, arguments, receiver: null, deducesOwner: deduces);
            }
        }

        if (structure.IsEnum)
        {
            Error(Codes.NotSupportedYet, syntax, $"making a {structure.Name} from a number");
            return new BoundErrorExpression(syntax);
        }

        if (structure.IsAbstract)
        {
            Error(Codes.CannotConstruct, syntax, structure.Name, structure.IsInterface ? "an interface" : "abstract");
            return new BoundErrorExpression(syntax);
        }

        if (structure.Constructors.Count > 0)
        {
            List<FunctionSymbol> constructors = _owner.Module.ConstructorsOf(structure);
            return BindCall(syntax, name, conversions is { Count: > 0 } ? [.. constructors, .. conversions] : constructors, arguments, receiver: null, deducesOwner: deduces);
        }

        if (structure.AutomaticConstructor is not { } automatic)
        {
            if (structure.StandardName is not null)
            {
                Error(Codes.CannotConstruct, syntax, structure.Name, "made only by the runtime");
            }

            return new BoundErrorExpression(syntax);
        }

        BoundExpression bound = BindCall(syntax, name, conversions is { Count: > 0 } ? [automatic, .. conversions] : [automatic], arguments, receiver: null, deducesOwner: deduces);
        if (bound is not BoundCall { Function.IsConversion: false } call)
        {
            return bound;
        }

        automatic = call.Function;
        structure = automatic.Owner!;

        // One part per field: the arguments in their order, then the initial values of the fields left out.
        var parts = new BoundExpression[structure.Fields.Count];
        foreach (FieldSymbol field in structure.Fields)
        {
            BoundExpression? initial = _owner.InitializerOf(field);
            parts[field.Ordinal] = initial ?? new BoundErrorExpression(syntax);
            if (initial?.HasBranches == true)
            {
                MarkValueBranches();
            }
        }

        var order = new List<int>();
        IEnumerable<int> parameterOrder = call.EvaluationOrder.Count > 0 ? call.EvaluationOrder : Enumerable.Range(0, call.Arguments.Count);
        foreach (int index in parameterOrder)
        {
            FieldSymbol field = automatic.Parameters[index].Field!;
            parts[field.Ordinal] = call.Arguments[index];
            order.Add(field.Ordinal);
        }

        foreach (FieldSymbol field in structure.Fields)
        {
            if (!order.Contains(field.Ordinal))
            {
                order.Add(field.Ordinal);
            }
        }

        order = InOrder(order) ? [] : order;
        MarkReordered(parts, order);
        return new BoundAggregate(syntax, structure.Type, parts, order);
    }

    /// <param name="deducesOwner">The generic type of the candidates is named without type arguments: they are deduced too.</param>
    /// <param name="direct">Called without the vtable: <c>super.m(…)</c>.</param>
    private BoundExpression BindCall(
        SyntaxNode syntax, string name, IReadOnlyList<Symbol> candidates, ArgumentInputs inputs, BoundExpression? receiver,
        bool implicitReceiver = false, bool deducesOwner = false, bool direct = false)
    {
        if (Recorded(syntax, name) is { } recorded)
        {
            // An instance of a generic function: its definition chose already.
            candidates = recorded.IsStandardConstructor ? _owner.Module.ConstructorsOf(recorded.Owner!) : [recorded];
            deducesOwner = false;
            if (receiver is { Type: { Class.IsInterface: false } or { Struct: not null } } && recorded.IsInterfaceMethod)
            {
                receiver = new BoundConversion(receiver.Syntax, receiver, recorded.Owner!.Type.As(receiver.Type.View), isExplicit: false, null);
            }
        }

        else
        {
            // What another package keeps for itself does not change which one is called.
            candidates = SeenOf(candidates);
        }

        // With a single candidate, the parameters give the arguments their expected types.
        FunctionSymbol? single = candidates.Count == 1 ? (FunctionSymbol)candidates[0] : null;
        Deduction? deduction = single is not null && (deducesOwner || single.TakesTypeArguments) ? new Deduction(single, deducesOwner) : null;
        bool deduces = deduction is not null || (single is null && (deducesOwner || candidates.Any(c => c is FunctionSymbol { TakesTypeArguments: true })));
        List<(int Argument, LambdaExpressionSyntax Lambda, TypeSymbol Pattern)>? waiting = null;
        var arguments = new List<Argument>(inputs.Count);
        bool named = false, failed = false;
        for (int n = 0; n < inputs.Count; n++)
        {
            ArgumentInput input = inputs[n];
            string? argumentName = input.Name is { IsMissing: false } nameToken ? nameToken.ValueText : null;
            if (argumentName is not null)
            {
                named = true;
            }
            else if (named)
            {
                Error(Codes.PositionalAfterNamed, input.Syntax);
                failed = true;
            }

            RefKind kind = input.Modifier?.Kind switch
            {
                SyntaxKind.RefKeyword => RefKind.Ref,
                SyntaxKind.InKeyword => RefKind.In,
                SyntaxKind.OutKeyword => RefKind.Out,
                null => inputs.BoundKind,
                _ => RefKind.None,
            };
            if (input.Modifier is { } modifier && modifier.Kind is not (SyntaxKind.RefKeyword or SyntaxKind.InKeyword or SyntaxKind.OutKeyword))
            {
                Error(Codes.NotSupportedYet, modifier, $"'{modifier.Text}' arguments");
                failed = true;
            }

            ParameterSymbol? parameter = null;
            if (single is not null)
            {
                parameter = argumentName is null
                    ? arguments.Count < single.Parameters.Count ? single.Parameters[arguments.Count] : single.Parameters.LastOrDefault(p => p.IsParams)
                    : single.Parameters.FirstOrDefault(p => p.Name == argumentName);
            }

            TypeSymbol? expected = parameter?.Type;
            if (single is null && !deduces && argumentName is null && input.Value is LambdaExpressionSyntax)
            {
                // A lambda among overloads: the function type they all expect there gives its parameters' types.
                expected = SameParameterType(candidates, arguments.Count);
            }

            if (parameter is { IsParams: true } && argumentName is null
                && (arguments.Count > parameter.Ordinal || (n + 1 < inputs.Count && inputs[n + 1].Name is null) || input.Value is not (CollectionExpressionSyntax or MapExpressionSyntax)))
            {
                // One of the values of params: of its elements' type, unless a literal alone may be the span.
                expected = parameter.Type.ElementType;
            }

            TypeSymbol? pattern = expected;
            if (deduction is not null && expected is not null)
            {
                // As far as the arguments before it say.
                expected = Known(deduction, expected);
                if (expected is null && input.Bound is null && input.Value is LambdaExpressionSyntax lambda && kind == RefKind.None)
                {
                    // Bound after the others, which may say what its parameters are.
                    (waiting ??= []).Add((arguments.Count, lambda, pattern!));
                    arguments.Add(new Argument(argumentName, input.Name, new BoundErrorExpression(lambda), kind, null, input.Syntax));
                    continue;
                }
            }

            switch (input.Value)
            {
                case var _ when input.Bound is { } known:
                    arguments.Add(new Argument(null, null, known, kind, null, input.Syntax));
                    break;
                case OutDeclarationSyntax declaration when kind == RefKind.Out:
                    arguments.Add(new Argument(argumentName, input.Name, new BoundErrorExpression(declaration), kind, declaration, input.Syntax));
                    break;
                case DiscardBindingSyntax discard when kind == RefKind.Out:
                    arguments.Add(new Argument(argumentName, input.Name, new BoundErrorExpression(discard), kind, null, input.Syntax) { IsDiscard = true });
                    break;
                case ExpressionSyntax value when kind is RefKind.Ref or RefKind.Out:
                    arguments.Add(new Argument(argumentName, input.Name, BindReferencedPlace(value, kind), kind, null, input.Syntax));
                    break;
                case CollectionExpressionSyntax items when expected is null && pattern is not null:
                    arguments.Add(new Argument(argumentName, input.Name, BindDeducedItems(items, pattern), kind, null, input.Syntax));
                    break;
                case ExpressionSyntax value:
                    arguments.Add(new Argument(argumentName, input.Name, BindValue(value, expected), kind, null, input.Syntax));
                    break;
                default:
                    Error(Codes.NotSupportedYet, input.Value, Describe(input.Value.Kind));
                    failed = true;
                    break;
            }

            if (deduction is not null && pattern is not null && !failed)
            {
                Deduce(deduction, pattern, arguments[^1].Value);
            }
        }

        if (waiting is not null)
        {
            foreach ((int argument, LambdaExpressionSyntax lambda, TypeSymbol pattern) in waiting)
            {
                BoundExpression value = BindDeducedLambda(lambda, pattern, deduction!);
                arguments[argument] = arguments[argument] with { Value = value };
                Deduce(deduction!, pattern, value);
            }
        }

        if (failed || arguments.Any(a => a.Value.Type.IsError && !a.TakesAnyType))
        {
            return new BoundErrorExpression(syntax);
        }

        if (deduction is not null)
        {
            // Too many or too few arguments are reported before the types they do not give.
            if (MapArguments(single!, arguments, report: true, syntax) is null || Complete(deduction, syntax) is not { } complete)
            {
                return new BoundErrorExpression(syntax);
            }

            single = complete;
            candidates = [complete];
        }
        else if (deduces)
        {
            candidates = Deduced(candidates, arguments, syntax, deducesOwner);
        }

        var applicable = new List<(FunctionSymbol Function, int[] Map)>();
        for (int c = 0; c < candidates.Count; c++)
        {
            var candidate = (FunctionSymbol)candidates[c];
            if (MapArguments(candidate, arguments, report: false, syntax) is { } map && AllFit(arguments, candidate, map))
            {
                applicable.Add((candidate, map));
            }
        }

        if (applicable.Count == 0)
        {
            if (single is not null)
            {
                // Explain exactly what is wrong with the only candidate.
                if (MapArguments(single, arguments, report: true, syntax) is { } map)
                {
                    for (int i = 0; i < arguments.Count; i++)
                    {
                        if (map[i] < 0)
                        {
                            // A value of params.
                            if (arguments[i].Kind != RefKind.None)
                            {
                                Error(Codes.ArgumentModifier, arguments[i].Syntax, single.Parameters[~map[i]].Name, "a value", "without ref, in or out");
                            }
                            else
                            {
                                Convert(arguments[i].Value, single.Parameters[~map[i]].Type.ElementType!, arguments[i].Value.Syntax, isExplicit: false);
                            }

                            continue;
                        }

                        ParameterSymbol parameter = single.Parameters[map[i]];
                        if (!ModifierFits(arguments[i].Kind, parameter.RefKind))
                        {
                            string word = parameter.RefKind == RefKind.None ? "a value" : parameter.RefKind.ToString().ToLowerInvariant();
                            string form = parameter.RefKind == RefKind.None ? "without ref, in or out" : $"'{word} …'";
                            Error(Codes.ArgumentModifier, arguments[i].Syntax, parameter.Name, word, form);
                        }
                        else if (arguments[i].Kind is RefKind.Ref or RefKind.Out && !arguments[i].TakesAnyType
                            && !arguments[i].Value.Type.IsSameAs(parameter.Type) && !arguments[i].Value.Type.IsError)
                        {
                            Error(Codes.CannotConvert, arguments[i].Value.Syntax, arguments[i].Value.Type.Name, parameter.Type.Name);
                        }
                        else if (arguments[i].Kind is not (RefKind.Ref or RefKind.Out))
                        {
                            Convert(arguments[i].Value, parameter.Type, arguments[i].Value.Syntax, isExplicit: false);
                        }
                    }
                }
            }
            else
            {
                Error(Codes.NoMatchingOverload, syntax, name, string.Join(", ", arguments.Select(a => a.TakesAnyType ? "out" : a.Value.Type.Name)));
            }

            return new BoundErrorExpression(syntax);
        }

        (FunctionSymbol Function, int[] Map) best = applicable[0];
        for (int i = 1; i < applicable.Count; i++)
        {
            if (IsBetter(applicable[i], best, arguments))
            {
                best = applicable[i];
            }
        }

        foreach ((FunctionSymbol Function, int[] Map) other in applicable)
        {
            if (other.Function != best.Function && !IsBetter(best, other, arguments))
            {
                Error(Codes.AmbiguousCall, syntax, best.Function.Display, other.Function.Display);
                return new BoundErrorExpression(syntax);
            }
        }

        FunctionSymbol function = best.Function;
        if (function.Owner is { } declaring && !CanSee(function, declaring, function.IsPrivate, function.IsProtected, syntax))
        {
            return new BoundErrorExpression(syntax);
        }

        if (_owner.HasNotes)
        {
            NoteCall(function, syntax);
        }

        // The receiver: a method needs one, a static function or a constructor has none.
        FunctionSymbol declared = function;
        if (receiver is not null && function is { FunctionKind: FunctionKind.Method, Owner: { IsExtension: true } extension })
        {
            receiver = AsExtended(receiver, extension, syntax);
            if (receiver.Type.IsError)
            {
                return receiver;
            }
        }
        else if (ValueBehind(receiver) is { } behind)
        {
            // A struct in generic code: its own method, called without boxing it.
            if (_owner.ImplementationOf(behind.Type.Struct!, function) is not { } own)
            {
                return new BoundErrorExpression(syntax);
            }

            (function, receiver) = (own, behind);
        }

        if (function.FunctionKind == FunctionKind.Method)
        {
            if (receiver is null)
            {
                Error(Codes.InstanceThroughType, syntax, function.Name, function.Owner!.Name);
                return new BoundErrorExpression(syntax);
            }

            if (function.ChangesThis ? CheckMutablePlace(receiver, $"'{function.Name}' changes it") is null
                : !function.IsReadonly && !CanChangeThrough(receiver, syntax, $"'{function.Name}' may change it"))
            {
                return new BoundErrorExpression(syntax);
            }
        }
        else if (receiver is not null && function.FunctionKind != FunctionKind.Value && !(function.IsClassConstructor && !implicitReceiver))
        {
            if (!implicitReceiver)
            {
                Error(Codes.StaticThroughValue, syntax, function.Name, function.Owner!.Name);
                return new BoundErrorExpression(syntax);
            }

            receiver = null;
        }

        var bound = new BoundExpression[function.Parameters.Count];
        List<BoundExpression>? values = null;
        for (int i = 0; i < arguments.Count; i++)
        {
            if (best.Map[i] < 0)
            {
                (values ??= []).Add(Convert(arguments[i].Value, function.Parameters[~best.Map[i]].Type.ElementType!, arguments[i].Value.Syntax, isExplicit: false));
                continue;
            }

            ParameterSymbol parameter = function.Parameters[best.Map[i]];
            bound[parameter.Ordinal] = BindArgument(arguments[i], parameter);
        }

        for (int i = 0; i < bound.Length; i++)
        {
            // What is left out is what the function called declares, not the one of a struct behind it.
            ParameterSymbol parameter = declared.Parameters[i];
            if (parameter.IsParams && bound[i] is null)
            {
                bound[i] = ParamsSpan(syntax, parameter.Type, values);
                continue;
            }

            bound[i] ??= parameter.DefaultExpression is { } initial ? _owner.InitializerOf(parameter.Field!) ?? initial : new BoundLiteral(syntax, parameter.Default!.Value);
            if (function.Parameters[i].RefKind == RefKind.In && bound[i] is not BoundReference)
            {
                bound[i] = MakeInReference(bound[i], function.Parameters[i]);
            }
        }

        // Arguments run in the order written, then the defaults, which are constants or initial values. The values
        // of params are one argument, where the first of them is.
        int[] order = values is null ? best.Map : [.. best.Map.Select(p => p < 0 ? ~p : p).Distinct()];
        if (order.Length < bound.Length && !InOrder(order))
        {
            order = [.. order, .. Enumerable.Range(0, bound.Length).Except(order)];
        }

        if (function.ChangesThis && receiver is not null)
        {
            CheckReceiverEscape(receiver, bound);
        }

        _codeCalls++;
        Record(syntax, name, declared);
        if (function.Generic is not null || function.Default is not null)
        {
            // A constructor called on this, from the header of another, makes no object.
            bool constructs = function.IsClassConstructor && receiver is null;
            if (constructs)
            {
                NeedsActual(function.Owner!);
            }

            NeedsActualContract(function);
            _owner.Use(function, syntax, noHandles: _enclosing is not null, isDispatched: !direct && function.NeedsDispatch, constructs);
        }

        order = InOrder(order) ? [] : order;
        MarkReordered(bound, order);
        BoundCall call = BoundCall.Create(syntax, function, bound, order, receiver);
        return function.IsCoroutine ? BindCoroutineCall(syntax, call, direct) : call;
    }

    /// <summary>Operands that run in another order than theirs become statements.</summary>
    private void MarkReordered(IReadOnlyList<BoundExpression> operands, IReadOnlyList<int> order)
    {
        if (BoundExpression.Reorders(operands, order))
        {
            MarkValueBranches();
        }
    }

    /// <summary>Whether each position holds its own index: arguments in parameter order.</summary>
    private static bool InOrder(IReadOnlyList<int> order)
    {
        for (int i = 0; i < order.Count; i++)
        {
            if (order[i] != i)
            {
                return false;
            }
        }

        return true;
    }

    private static bool AllFit(List<Argument> arguments, FunctionSymbol candidate, int[] map)
    {
        if (candidate.IsConversion)
        {
            // Its parameter takes what is of its type: no conversion before it.
            return FitOf(arguments[0].Value, candidate.Parameters[0].Type) > 0;
        }

        for (int i = 0; i < arguments.Count; i++)
        {
            if (map[i] < 0
                ? arguments[i].Kind != RefKind.None || !(arguments[i].Value.Type.IsError || ConvertsImplicitly(arguments[i].Value, candidate.Parameters[~map[i]].Type.ElementType!))
                : !Fits(arguments[i], candidate.Parameters[map[i]]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ModifierFits(RefKind argument, RefKind parameter) =>
        argument == parameter || (parameter == RefKind.In && argument == RefKind.None);

    /// <summary>Whether an argument fits a parameter: its modifier, and its type, which must be exact for ref and out.</summary>
    private static bool Fits(Argument argument, ParameterSymbol parameter)
    {
        if (!ModifierFits(argument.Kind, parameter.RefKind))
        {
            return false;
        }

        if (argument.TakesAnyType || argument.Value.Type.IsError)
        {
            return true;
        }

        return argument.Kind is RefKind.Ref or RefKind.Out
            ? argument.Value.Type.IsSameAs(parameter.Type)
            : ConvertsImplicitly(argument.Value, parameter.Type);
    }

    /// <summary>The argument for its parameter: converted, or the reference a ref, in or out parameter receives.</summary>
    private BoundExpression BindArgument(Argument argument, ParameterSymbol parameter)
    {
        switch (parameter.RefKind)
        {
            case RefKind.Ref:
                return new BoundReference(argument.Syntax, argument.Value, null, RefKind.Ref, parameter.Type);
            case RefKind.Out when argument.Declaration is { } declaration:
            {
                if (declaration.Name.Kind == SyntaxKind.Underscore || declaration.Name.IsMissing)
                {
                    return new BoundReference(argument.Syntax, null, null, RefKind.Out, parameter.Type);
                }

                bool isMutable = declaration.LetKeyword.Kind == SyntaxKind.VarKeyword;
                var local = new LocalSymbol(declaration.Name.ValueText, Source, declaration.Name.Span, parameter.Type, isMutable) { IsAddressTaken = true };
                Declare(local, declaration.Name);
                return new BoundReference(argument.Syntax, new BoundVariableExpression(declaration, local), null, RefKind.Out, parameter.Type, local);
            }

            case RefKind.Out:
                return new BoundReference(argument.Syntax, argument.Value is BoundErrorExpression ? null : argument.Value, null, RefKind.Out, parameter.Type);
            case RefKind.In:
                return MakeInReference(Convert(argument.Value, parameter.Type, argument.Value.Syntax, isExplicit: false), parameter);
            default:
                return Convert(argument.Value, parameter.Type, argument.Value.Syntax, isExplicit: false);
        }
    }

    /// <summary>
    /// An <c>in</c> argument points to its place when it is one that memory can hold; any other value is copied
    /// to memory for the call.
    /// </summary>
    private static BoundReference MakeInReference(BoundExpression value, ParameterSymbol parameter)
    {
        if (value.Type.IsSameAs(parameter.Type) && AddressablePlace(value, out _) is null)
        {
            MarkAddressTaken(value);
            return new BoundReference(value.Syntax, value, null, RefKind.In, parameter.Type);
        }

        return new BoundReference(value.Syntax, null, value, RefKind.In, parameter.Type);
    }

    /// <summary>
    /// <c>ref x</c> and <c>out x</c>: a place that can change, which memory can hold. A local whose address is
    /// taken lives in the memory area of the frame.
    /// </summary>
    private BoundExpression BindReferencedPlace(ExpressionSyntax syntax, RefKind kind)
    {
        if (Unparenthesize(syntax) is NameExpressionSyntax { Name.Kind: SyntaxKind.Underscore } && kind == RefKind.Out)
        {
            return new BoundErrorExpression(syntax);
        }

        BoundExpression place = BindValue(syntax, null);
        if (place.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (place is not (BoundVariableExpression or BoundFieldAccess or BoundElementAccess))
        {
            Error(Codes.NotAPlace, syntax, kind.ToString().ToLowerInvariant());
            return new BoundErrorExpression(syntax);
        }

        if (!CanChange(place, wholeVariable: false, $"it cannot be passed as {kind.ToString().ToLowerInvariant()}"))
        {
            return new BoundErrorExpression(syntax);
        }

        if (place.Type.IsStackOnly)
        {
            Error(Codes.NotSupportedYet, syntax, "a ref, in or out span");
            return new BoundErrorExpression(syntax);
        }

        if (place is BoundVariableExpression { Variable: { IsWeak: true } weak })
        {
            Error(Codes.WeakByReference, syntax, weak.Name, kind.ToString().ToLowerInvariant());
            return new BoundErrorExpression(syntax);
        }

        if (place is BoundFieldAccess { Field: { IsWeak: true } weakField })
        {
            Error(Codes.WeakByReference, syntax, weakField.Name, kind.ToString().ToLowerInvariant());
            return new BoundErrorExpression(syntax);
        }

        if (AddressablePlace(place, out string? what) is { } unsupported)
        {
            Error(Codes.NotSupportedYet, unsupported, what!);
            return new BoundErrorExpression(syntax);
        }

        MarkAddressTaken(place);
        return place;
    }

    /// <summary>
    /// Null when the VM can point to the place: a local, a global, a ref parameter, or a field of one, at an
    /// offset a pointer instruction can add; otherwise the syntax to report and what is missing.
    /// </summary>
    private static SyntaxNode? AddressablePlace(BoundExpression place, out string? what)
    {
        what = null;
        int offset = 0;
        BoundExpression root = place;
        while (root is BoundFieldAccess access)
        {
            if (access.Receiver.Type.IsReference)
            {
                // A field of an object: a pointer into it, which keeps no count, while the object lives.
                return null;
            }

            offset += access.Member.Offset;
            root = access.Receiver;
        }

        switch (root)
        {
            case BoundElementAccess { Array: BoundFieldAccess { Field.Owner.ListElement: not null } }:
                // The array of a list is replaced when it grows: a pointer into it could outlive it.
                what = "a ref to an item of a list";
                return place.Syntax;
            case BoundElementAccess { Array: BoundFieldAccess { Field.Owner.MapKey: not null } }:
                // The array of entries is replaced when the map grows.
                what = "a ref to a value of a map";
                return place.Syntax;
            case BoundVariableExpression { Variable: LocalSymbol { IsByReference: true } } when offset == 0:
                return null;
            case BoundVariableExpression { Variable: LocalSymbol { IsByReference: true } }:
                what = "a ref to a field of the variable of a for ref";
                return place.Syntax;
            case BoundVariableExpression { Variable: LocalSymbol or GlobalSymbol }:
            case BoundElementAccess:
                // An element: a pointer into the array, which keeps no count, while the array lives.
                return null;
            case BoundVariableExpression { Variable: ParameterSymbol { IsByReference: true } } when offset == 0:
                return null;
            case BoundVariableExpression { Variable: ParameterSymbol { IsByReference: true } }:
                what = "a ref to a field of a ref, in or out parameter";
                return place.Syntax;
            case BoundVariableExpression { Variable: ParameterSymbol { Ordinal: < 0 } }:
                what = "a ref to this or its fields inside a method";
                return place.Syntax;
            default:
                what = "a ref to this value";
                return place.Syntax;
        }
    }

    private static void MarkAddressTaken(BoundExpression place)
    {
        while (place is BoundFieldAccess access)
        {
            if (access.Receiver.Type.IsReference)
            {
                // The field is in the object, which a pointer reaches without the local.
                return;
            }

            place = access.Receiver;
        }

        if (place is BoundVariableExpression { Variable: LocalSymbol { IsByReference: false } local })
        {
            // The variable of a for ref is already an address.
            local.IsAddressTaken = true;
        }
    }

    /// <summary>The parameter of each argument, or null if the arguments do not fit the parameters.</summary>
    private int[]? MapArguments(FunctionSymbol function, List<Argument> arguments, bool report, SyntaxNode syntax)
    {
        string callee = function.FunctionKind is FunctionKind.Constructor or FunctionKind.AutomaticConstructor ? function.Owner!.Name : function.Name;
        var map = new int[arguments.Count];
        var given = new bool[function.Parameters.Count];
        int positional = 0;
        while (positional < arguments.Count && arguments[positional].Name is null)
        {
            positional++;
        }

        ParameterSymbol? spread = function.Parameters.Count > 0 && function.Parameters[^1].IsParams ? function.Parameters[^1] : null;
        // The values from the position of params fill it; a single one that is a span is passed as it is.
        bool expands = spread is not null
            && (positional > spread.Ordinal + 1 || (positional == spread.Ordinal + 1 && !Fits(arguments[spread.Ordinal], spread)));
        if (positional > function.Parameters.Count && !expands)
        {
            if (report)
            {
                Error(Codes.ArgumentCount, syntax, callee, function.Parameters.Count, arguments.Count);
            }

            return null;
        }

        for (int i = 0; i < arguments.Count; i++)
        {
            if (expands && i < positional && i >= spread!.Ordinal)
            {
                given[spread.Ordinal] = true;
                map[i] = ~spread.Ordinal;
                continue;
            }

            int index = i;
            if (arguments[i].Name is { } argumentName)
            {
                index = -1;
                for (int p = 0; p < function.Parameters.Count; p++)
                {
                    if (function.Parameters[p].Name == argumentName)
                    {
                        index = p;
                        break;
                    }
                }

                if (index < 0)
                {
                    if (report)
                    {
                        Error(Codes.UnknownNamedArgument, arguments[i].NameToken!, callee, argumentName);
                    }

                    return null;
                }

                if (given[index])
                {
                    if (report)
                    {
                        Error(Codes.ArgumentGivenTwice, arguments[i].NameToken!, argumentName);
                    }

                    return null;
                }
            }

            given[index] = true;
            map[i] = index;
        }

        for (int i = 0; i < given.Length; i++)
        {
            if (!given[i] && !function.Parameters[i].HasDefault && !function.Parameters[i].IsParams)
            {
                if (report)
                {
                    if (arguments.All(a => a.Name is null))
                    {
                        Error(Codes.ArgumentCount, syntax, callee, function.Parameters.Count(p => !p.HasDefault), arguments.Count);
                    }
                    else
                    {
                        Error(Codes.MissingArgument, syntax, function.Parameters[i].Name, callee);
                    }
                }

                return null;
            }
        }

        return map;
    }

    /// <summary>Whether no argument fits <paramref name="a"/> worse than <paramref name="b"/>, and one fits it better.</summary>
    private static bool IsBetter((FunctionSymbol Function, int[] Map) a, (FunctionSymbol Function, int[] Map) b, List<Argument> arguments)
    {
        bool better = false;
        if (NeedsDeclared(a, arguments) is var needs && needs != NeedsDeclared(b, arguments))
        {
            // Without a conversion that a type declares, better than with one.
            return !needs;
        }

        for (int i = 0; i < arguments.Count; i++)
        {
            TypeSymbol ta = TargetOf(a, i), tb = TargetOf(b, i);
            int comparison = needs && !ta.IsSameAs(tb) && NeedsDeclared(arguments[i], ta) && NeedsDeclared(arguments[i], tb) ? -1 : CompareTargets(arguments[i].Value, ta, tb);
            if (comparison < 0)
            {
                return false;
            }

            better |= comparison > 0;
        }

        // With the same fit, a function that does not spread values into params is better.
        // Then, one that is not generic, and a constructor before a conversion.
        return better || (((!a.Map.Any(p => p < 0) && b.Map.Any(p => p < 0)) || (!a.Function.HasTypeArguments && b.Function.HasTypeArguments) || (!a.Function.IsConversion && b.Function.IsConversion)) && SameTargets(a, b, arguments.Count));
    }

    /// <summary>Whether some argument only fits through a conversion that a type declares.</summary>
    private static bool NeedsDeclared((FunctionSymbol Function, int[] Map) call, List<Argument> arguments)
    {
        for (int i = 0; i < arguments.Count; i++)
        {
            if (NeedsDeclared(arguments[i], TargetOf(call, i)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool NeedsDeclared(Argument argument, TypeSymbol target) =>
        !argument.TakesAnyType && (HasConversions(argument.Value.Type) || HasConversions(target.NonNull)) && !ConvertsImplicitly(argument.Value, target, declared: false);

    /// <summary>The type an argument converts to: its parameter's, or its elements' for a value of params.</summary>
    private static TypeSymbol TargetOf((FunctionSymbol Function, int[] Map) call, int argument) =>
        call.Map[argument] < 0 ? call.Function.Parameters[~call.Map[argument]].Type.ElementType! : call.Function.Parameters[call.Map[argument]].Type;

    private static bool SameTargets((FunctionSymbol Function, int[] Map) a, (FunctionSymbol Function, int[] Map) b, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (!TargetOf(a, i).IsSameAs(TargetOf(b, i)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>1 if the value fits <paramref name="a"/> better than <paramref name="b"/>, -1 if worse, 0 if equally.</summary>
    private static int CompareTargets(BoundExpression value, TypeSymbol a, TypeSymbol b)
    {
        if (a == b)
        {
            return 0;
        }

        if (value.Type.IsSameAs(a))
        {
            return 1;
        }

        if (value.Type.IsSameAs(b))
        {
            return -1;
        }

        return Conversions.IsBetterTarget(a, b) ? 1 : Conversions.IsBetterTarget(b, a) ? -1 : 0;
    }
}
