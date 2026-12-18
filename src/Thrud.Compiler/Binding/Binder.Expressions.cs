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
                case (FoldError.Overflow, BoundBinary where):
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
                    ConstantFolding.Binary(binary.Operator, binary.Type, left, right, out FoldError error);
                    return (error, binary);
                }

                (FoldError, BoundNode?) inLeft = FindFoldError(binary.Left);
                return inLeft.Item1 != FoldError.None ? inLeft : FindFoldError(binary.Right);
            case BoundUnary unary:
                return FindFoldError(unary.Operand);
            case BoundConversion conversion:
                if (conversion.Operand.Constant is { } value)
                {
                    ConstantFolding.Convert(value, conversion.Type, out FoldError error);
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
            case PrefixUnarySyntax { Operator.Kind: SyntaxKind.Minus, Operand: LiteralExpressionSyntax literal } negation:
                return BindLiteral(negation, literal.Token, target, negative: true);
            case PrefixUnarySyntax prefix:
                return BindPrefix(prefix, target);
            case PostfixUnarySyntax { Operator.Kind: SyntaxKind.PlusPlus or SyntaxKind.MinusMinus } postfix:
                return BindIncrement(postfix, postfix.Operand, postfix.Operator, isPrefix: false);
            case BinaryExpressionSyntax binary:
                return BindBinary(binary, target);
            case AssignmentExpressionSyntax assignment:
                return BindAssignment(assignment);
            case InvocationSyntax invocation:
                return BindInvocation(invocation);
            case MissingExpressionSyntax:
                return new BoundErrorExpression(syntax);
            default:
                Error(Codes.NotSupportedYet, syntax, Describe(syntax.Kind));
                return new BoundErrorExpression(syntax);
        }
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
            case SyntaxKind.StringLiteral or SyntaxKind.ByteStringLiteral:
                Error(Codes.NotSupportedYet, syntax, "strings");
                return new BoundErrorExpression(syntax);
            case SyntaxKind.NullKeyword:
                Error(Codes.NotSupportedYet, syntax, "null");
                return new BoundErrorExpression(syntax);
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
        if (expression.Type == type || expression.Type.IsError || type.IsError)
        {
            return expression;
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
            ConstantValue? constant = expression.Constant is { } value ? ConstantFolding.Convert(value, type, out _) : null;
            return new BoundConversion(syntax, expression, type, isExplicit, constant);
        }

        Error(isExplicit ? Codes.NoExplicitConversion : Codes.CannotConvert, syntax, expression.Type.Name, type.Name);
        return new BoundErrorExpression(syntax);
    }

    /// <summary>Whether the expression converts implicitly to the type, for overload resolution.</summary>
    private static bool ConvertsImplicitly(BoundExpression expression, TypeSymbol type) =>
        expression.Type == type || expression.Type.IsError || type.IsError
        || (expression is BoundLiteral literal && Adapt(literal, type) is not null)
        || Conversions.IsImplicit(expression.Type, type);

    // Names.

    private BoundExpression BindName(NameExpressionSyntax syntax, TypeSymbol? target)
    {
        SyntaxToken name = syntax.Name;
        if (name.IsMissing)
        {
            return new BoundErrorExpression(syntax);
        }

        if (name.Kind == SyntaxKind.Underscore)
        {
            // Reported by the parser, except as the target of '_ = value', which is bound elsewhere.
            return new BoundErrorExpression(syntax);
        }

        switch (Lookup(name.ValueText))
        {
            case VariableSymbol variable:
                return new BoundVariableExpression(syntax, variable);
            case ConstantSymbol constant:
                ConstantValue? value = constant.State == ConstantState.Done ? constant.Value : _owner.Constant(constant, name);
                if (value is not { } known)
                {
                    return new BoundErrorExpression(syntax);
                }

                var literal = new BoundLiteral(syntax, known, constant.Adaptable);
                return target is not null && Adapt(literal, target) is { } adapted ? adapted : literal;
            case IReadOnlyList<Symbol>:
                Error(Codes.NotSupportedYet, syntax, "functions as values");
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
                return BindUnary(syntax, UnaryOperator.BitwiseNot, BindValue(syntax.Operand, target), t => t.IsInteger);
            case SyntaxKind.Minus:
                return BindUnary(syntax, UnaryOperator.Negate, BindValue(syntax.Operand, target), t => t.IsSigned || t.IsFloat);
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

        ConstantValue? constant = operand.Constant is { } value ? ConstantFolding.Unary(op, value) : null;
        return new BoundUnary(syntax, op, operand, constant);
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
        SyntaxKind.EqualsEquals => BinaryOperator.Equal,
        SyntaxKind.BangEquals => BinaryOperator.NotEqual,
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
        if (BinaryOperatorOf(syntax.Operator.Kind) is not { } op)
        {
            Error(Codes.NotSupportedYet, syntax.Operator, $"'{syntax.Operator.Text}'");
            return new BoundErrorExpression(syntax);
        }

        TypeSymbol? operandTarget = op switch
        {
            BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr => TypeSymbol.Bool,
            _ when IsComparison(op) => null,
            _ => target,
        };
        BoundExpression left = BindValue(syntax.Left, operandTarget);
        BoundExpression right = BindValue(syntax.Right, IsShift(op) ? null : operandTarget);
        return BindBinaryOperation(syntax, op, syntax.Operator, compound: false, left, right);
    }

    /// <summary>Finds the type both operands share, converting one of them if needed; null if there is none.</summary>
    private TypeSymbol? CommonType(ref BoundExpression left, ref BoundExpression right)
    {
        if (left.Type.IsError || right.Type.IsError)
        {
            return TypeSymbol.Error;
        }

        if (left.Type == right.Type)
        {
            return left.Type;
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
                ReportOperandTypes(syntax, opText(), left.Type, right.Type);
                return new BoundErrorExpression(syntax);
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

        ConstantValue? constant = left.Constant is { } a && right.Constant is { } b
            ? ConstantFolding.Binary(op, type, a, b, out _)
            : null;

        // false && x and true || x are known whatever x is, but x still runs if it has effects: fold only without them.
        if (constant is null && op is BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr
            && left.Constant is { } known && known.AsBool == (op == BinaryOperator.LogicalOr) && !right.HasSideEffects)
        {
            constant = known;
        }

        return new BoundBinary(syntax, op, left, right, type, constant);
    }

    // Assignments.

    /// <summary>The variable a place names, after reporting why it cannot be assigned; null on error.</summary>
    private VariableSymbol? BindAssignableVariable(ExpressionSyntax target, bool isIncrement)
    {
        target = Unparenthesize(target);
        if (target is not NameExpressionSyntax { Name: var name })
        {
            if (target is not MissingExpressionSyntax)
            {
                Error(Codes.NotAssignable, target);
            }

            return null;
        }

        if (name.IsMissing)
        {
            return null;
        }

        switch (Lookup(name.ValueText))
        {
            case ParameterSymbol parameter:
                Error(Codes.AssignToParameter, target, parameter.Name);
                return null;
            case GlobalSymbol { IsMutable: false } global:
                Error(Codes.AssignToLetGlobal, target, global.Name);
                return null;
            case LocalSymbol { IsMutable: false } local when isIncrement:
                Error(Codes.IncrementLet, target, local.Name);
                return null;
            case VariableSymbol variable:
                return variable;
            case ConstantSymbol constant:
                Error(Codes.AssignToConstant, target, constant.Name);
                return null;
            case null:
                Error(Codes.UndefinedName, target, name.ValueText);
                return null;
            default:
                Error(Codes.NotAssignable, target);
                return null;
        }
    }

    private BoundExpression BindAssignment(AssignmentExpressionSyntax syntax)
    {
        if (Unparenthesize(syntax.Target) is NameExpressionSyntax { Name.Kind: SyntaxKind.Underscore } && syntax.Operator.Kind == SyntaxKind.Equals)
        {
            // '_ = value' computes the value and drops it.
            return new BoundDiscard(syntax, BindExpression(syntax.Value, target: null));
        }

        if (syntax.Operator.Kind == SyntaxKind.QuestionQuestionEquals)
        {
            Error(Codes.NotSupportedYet, syntax.Operator, "'??='");
            return new BoundErrorExpression(syntax);
        }

        VariableSymbol? variable = BindAssignableVariable(syntax.Target, isIncrement: false);
        if (syntax.Operator.Kind == SyntaxKind.Equals)
        {
            BoundExpression value = variable is null ? BindValue(syntax.Value, null) : BindConverted(syntax.Value, variable.Type);
            return variable is null ? new BoundErrorExpression(syntax) : new BoundAssignment(syntax, variable, value);
        }

        BinaryOperator op = BinaryOperatorOf(syntax.Operator.Kind)!.Value;
        if (variable is null)
        {
            BindValue(syntax.Value, null);
            return new BoundErrorExpression(syntax);
        }

        var current = new BoundVariableExpression(syntax.Target, variable);
        BoundExpression right = BindValue(syntax.Value, IsShift(op) ? null : variable.Type);
        BoundExpression operation = BindBinaryOperation(syntax, op, syntax.Operator, compound: true, current, right);
        if (operation.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        return new BoundCompoundAssignment(syntax, variable, Convert(operation, variable.Type, syntax, isExplicit: false));
    }

    private BoundExpression BindIncrement(ExpressionSyntax syntax, ExpressionSyntax operand, SyntaxToken op, bool isPrefix)
    {
        VariableSymbol? variable = BindAssignableVariable(operand, isIncrement: true);
        if (variable is null)
        {
            return new BoundErrorExpression(syntax);
        }

        if (!variable.Type.IsNumeric)
        {
            if (variable.Type == TypeSymbol.Char)
            {
                Error(Codes.NotSupportedYet, op, "'++' and '--' on char");
            }
            else if (!variable.Type.IsError)
            {
                Error(Codes.UnaryOperatorType, syntax, op.Text, variable.Type.Name);
            }

            return new BoundErrorExpression(syntax);
        }

        return new BoundIncrement(syntax, variable, op.Kind == SyntaxKind.PlusPlus, isPrefix);
    }

    // Calls.

    private BoundExpression BindInvocation(InvocationSyntax syntax)
    {
        ExpressionSyntax target = Unparenthesize(syntax.Target);
        if (target is not NameExpressionSyntax { Name: var name } || name.IsMissing)
        {
            if (target is not MissingExpressionSyntax)
            {
                Error(Codes.NotSupportedYet, syntax.Target, "calls of this kind");
            }

            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        object? found = Lookup(name.ValueText);
        if (found is null && TypeSymbol.FromName(name.ValueText) is { } type)
        {
            return BindConversionCall(syntax, type);
        }

        switch (found)
        {
            case IReadOnlyList<Symbol> overloads:
                return BindCall(syntax, name.ValueText, [.. overloads.Cast<FunctionSymbol>()]);
            case null:
                Error(Codes.UndefinedName, target, name.ValueText);
                break;
            default:
                Error(Codes.NotAFunction, target, name.ValueText);
                break;
        }

        BindArgumentsForErrors(syntax.Arguments);
        return new BoundErrorExpression(syntax);
    }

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

    private readonly record struct Argument(string? Name, SyntaxToken? NameToken, BoundExpression Value);

    private BoundExpression BindCall(InvocationSyntax syntax, string name, List<FunctionSymbol> candidates)
    {
        // With a single candidate, the parameters give the arguments their expected types.
        FunctionSymbol? single = candidates.Count == 1 ? candidates[0] : null;
        var arguments = new List<Argument>();
        bool named = false, failed = false;
        foreach (ArgumentSyntax argument in syntax.Arguments.Arguments.Items)
        {
            if (argument.Modifier is { } modifier)
            {
                Error(Codes.NotSupportedYet, modifier, $"'{modifier.Text}' arguments");
                failed = true;
            }

            string? argumentName = argument.Name is { IsMissing: false } nameToken ? nameToken.ValueText : null;
            if (argumentName is not null)
            {
                named = true;
            }
            else if (named)
            {
                Error(Codes.PositionalAfterNamed, argument);
                failed = true;
            }

            if (argument.Value is not ExpressionSyntax valueSyntax)
            {
                Error(Codes.NotSupportedYet, argument.Value, Describe(argument.Value.Kind));
                failed = true;
                continue;
            }

            TypeSymbol? target = null;
            if (single is not null)
            {
                ParameterSymbol? parameter = argumentName is null
                    ? arguments.Count < single.Parameters.Count ? single.Parameters[arguments.Count] : null
                    : single.Parameters.FirstOrDefault(p => p.Name == argumentName);
                target = parameter?.Type;
            }

            arguments.Add(new Argument(argumentName, argument.Name, BindValue(valueSyntax, target)));
        }

        if (failed || arguments.Any(a => a.Value.Type.IsError))
        {
            return new BoundErrorExpression(syntax);
        }

        var applicable = new List<(FunctionSymbol Function, int[] Map)>();
        foreach (FunctionSymbol candidate in candidates)
        {
            if (MapArguments(candidate, arguments, report: false, syntax) is { } map
                && arguments.Select((a, i) => ConvertsImplicitly(a.Value, candidate.Parameters[map[i]].Type)).All(ok => ok))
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
                        Convert(arguments[i].Value, single.Parameters[map[i]].Type, arguments[i].Value.Syntax, isExplicit: false);
                    }
                }
            }
            else
            {
                Error(Codes.NoMatchingOverload, syntax, name, string.Join(", ", arguments.Select(a => a.Value.Type.Name)));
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
        var bound = new BoundExpression[function.Parameters.Count];
        for (int i = 0; i < arguments.Count; i++)
        {
            ParameterSymbol parameter = function.Parameters[best.Map[i]];
            bound[parameter.Ordinal] = Convert(arguments[i].Value, parameter.Type, arguments[i].Value.Syntax, isExplicit: false);
        }

        for (int i = 0; i < bound.Length; i++)
        {
            bound[i] ??= new BoundLiteral(syntax, function.Parameters[i].Default!.Value);
        }

        // Arguments run in the order written; defaults are constants and need no order.
        int[] order = best.Map;
        bool inOrder = order.Select((p, i) => p == i).All(same => same);
        return new BoundCall(syntax, function, bound, inOrder ? [] : order);
    }

    /// <summary>The parameter of each argument, or null if the arguments do not fit the parameters.</summary>
    private int[]? MapArguments(FunctionSymbol function, List<Argument> arguments, bool report, SyntaxNode syntax)
    {
        var map = new int[arguments.Count];
        var given = new bool[function.Parameters.Count];
        int positional = arguments.TakeWhile(a => a.Name is null).Count();
        if (positional > function.Parameters.Count)
        {
            if (report)
            {
                Error(Codes.ArgumentCount, syntax, function.Name, function.Parameters.Count, arguments.Count);
            }

            return null;
        }

        for (int i = 0; i < arguments.Count; i++)
        {
            int index = i;
            if (arguments[i].Name is { } argumentName)
            {
                index = function.Parameters.ToList().FindIndex(p => p.Name == argumentName);
                if (index < 0)
                {
                    if (report)
                    {
                        Error(Codes.UnknownNamedArgument, arguments[i].NameToken!, function.Name, argumentName);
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
            if (!given[i] && function.Parameters[i].Default is null)
            {
                if (report)
                {
                    if (arguments.All(a => a.Name is null))
                    {
                        Error(Codes.ArgumentCount, syntax, function.Name, function.Parameters.Count(p => p.Default is null), arguments.Count);
                    }
                    else
                    {
                        Error(Codes.MissingArgument, syntax, function.Parameters[i].Name, function.Name);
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
        for (int i = 0; i < arguments.Count; i++)
        {
            TypeSymbol ta = a.Function.Parameters[a.Map[i]].Type, tb = b.Function.Parameters[b.Map[i]].Type;
            int comparison = CompareTargets(arguments[i].Value, ta, tb);
            if (comparison < 0)
            {
                return false;
            }

            better |= comparison > 0;
        }

        return better;
    }

    /// <summary>1 if the value fits <paramref name="a"/> better than <paramref name="b"/>, -1 if worse, 0 if equally.</summary>
    private static int CompareTargets(BoundExpression value, TypeSymbol a, TypeSymbol b)
    {
        if (a == b)
        {
            return 0;
        }

        if (value.Type == a)
        {
            return 1;
        }

        if (value.Type == b)
        {
            return -1;
        }

        return Conversions.IsBetterTarget(a, b) ? 1 : Conversions.IsBetterTarget(b, a) ? -1 : 0;
    }
}
