using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// A node of a bound tree: typed, with every name resolved and every conversion explicit. Each node keeps the
/// syntax it comes from, for diagnostics and the line table.
/// </summary>
public abstract class BoundNode(SyntaxNode syntax)
{
    public SyntaxNode Syntax { get; } = syntax;
}

// Expressions.

public abstract class BoundExpression(SyntaxNode syntax, TypeSymbol type) : BoundNode(syntax)
{
    public TypeSymbol Type { get; } = type;

    /// <summary>The value, when it is known while compiling.</summary>
    public virtual ConstantValue? Constant => null;

    /// <summary>Whether evaluating it can change something or fail. Reading a variable cannot.</summary>
    public virtual bool HasSideEffects => true;
}

/// <summary>An expression with an error already reported. Its type converts to anything without more messages.</summary>
public sealed class BoundErrorExpression(SyntaxNode syntax) : BoundExpression(syntax, TypeSymbol.Error)
{
    public override bool HasSideEffects => false;
}

/// <summary>
/// A number written without a suffix, or a constant made of one: it takes the numeric type that the context
/// expects, if its value fits there.
/// </summary>
/// <param name="IsFloat">Written with a point or an exponent.</param>
/// <param name="Integer">The magnitude of an integer.</param>
/// <param name="Negative">Whether a '-' precedes it.</param>
/// <param name="Double">The value of a floating-point literal as an f64, sign included.</param>
/// <param name="Single">The same value as a float, rounded once from the text.</param>
public readonly record struct AdaptableNumber(bool IsFloat, ulong Integer, bool Negative, double Double, float Single);

public sealed class BoundLiteral(SyntaxNode syntax, ConstantValue value, AdaptableNumber? adaptable = null)
    : BoundExpression(syntax, value.Type)
{
    public ConstantValue Value { get; } = value;

    /// <summary>Set for numbers that can still take another type.</summary>
    public AdaptableNumber? Adaptable { get; } = adaptable;

    public override ConstantValue? Constant => Value;

    public override bool HasSideEffects => false;
}

public sealed class BoundVariableExpression(SyntaxNode syntax, VariableSymbol variable) : BoundExpression(syntax, variable.Type)
{
    public VariableSymbol Variable { get; } = variable;

    public override bool HasSideEffects => false;
}

public enum UnaryOperator : byte
{
    Negate,
    BitwiseNot,
    LogicalNot,
}

public sealed class BoundUnary(SyntaxNode syntax, UnaryOperator op, BoundExpression operand, ConstantValue? constant)
    : BoundExpression(syntax, operand.Type)
{
    public UnaryOperator Operator { get; } = op;

    public BoundExpression Operand { get; } = operand;

    public override ConstantValue? Constant { get; } = constant;

    public override bool HasSideEffects => Operand.HasSideEffects;
}

public enum BinaryOperator : byte
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Remainder,
    And,
    Or,
    Xor,
    ShiftLeft,
    ShiftRight,
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    LogicalAnd,
    LogicalOr,
}

/// <summary>
/// An operation on two values. Both operands have the same type, except for shifts, whose count is any
/// integer. The type is that of the operands, or bool for comparisons.
/// </summary>
public sealed class BoundBinary(SyntaxNode syntax, BinaryOperator op, BoundExpression left, BoundExpression right, TypeSymbol type, ConstantValue? constant)
    : BoundExpression(syntax, type)
{
    public BinaryOperator Operator { get; } = op;

    public BoundExpression Left { get; } = left;

    public BoundExpression Right { get; } = right;

    public override ConstantValue? Constant { get; } = constant;

    /// <summary>Division and remainder of integers throw on zero, and signed division on MIN / -1.</summary>
    public override bool HasSideEffects => Left.HasSideEffects || Right.HasSideEffects
        || (Operator is BinaryOperator.Divide or BinaryOperator.Remainder && Left.Type.IsInteger);
}

/// <summary>A conversion between numeric types, or between char and integers; written or implicit.</summary>
public sealed class BoundConversion(SyntaxNode syntax, BoundExpression operand, TypeSymbol type, bool isExplicit, ConstantValue? constant)
    : BoundExpression(syntax, type)
{
    public BoundExpression Operand { get; } = operand;

    public bool IsExplicit { get; } = isExplicit;

    public override ConstantValue? Constant { get; } = constant;

    /// <summary>Only an integer to char can fail.</summary>
    public override bool HasSideEffects => Operand.HasSideEffects || (Type == TypeSymbol.Char && Operand.Type != TypeSymbol.Char);
}

/// <summary><c>x = value</c>. Its value is the value stored.</summary>
public sealed class BoundAssignment(SyntaxNode syntax, VariableSymbol variable, BoundExpression value, bool isInitialization = false)
    : BoundExpression(syntax, variable.Type)
{
    public VariableSymbol Variable { get; } = variable;

    public BoundExpression Value { get; } = value;

    /// <summary>Made by lowering for a variable it manages, such as the counter of a for: no let rules apply.</summary>
    public bool IsInitialization { get; } = isInitialization;
}

/// <summary><c>_ = value</c>: the value is computed and dropped.</summary>
public sealed class BoundDiscard(SyntaxNode syntax, BoundExpression value) : BoundExpression(syntax, TypeSymbol.Void)
{
    public BoundExpression Value { get; } = value;
}

/// <summary><c>x op= value</c>, before lowering. The operation is already typed and converted back.</summary>
public sealed class BoundCompoundAssignment(SyntaxNode syntax, VariableSymbol variable, BoundExpression operation)
    : BoundExpression(syntax, variable.Type)
{
    public VariableSymbol Variable { get; } = variable;

    /// <summary>The new value, which reads the variable once.</summary>
    public BoundExpression Operation { get; } = operation;
}

/// <summary><c>++x</c>, <c>x++</c>, <c>--x</c>, <c>x--</c>, before lowering.</summary>
public sealed class BoundIncrement(SyntaxNode syntax, VariableSymbol variable, bool isIncrement, bool isPrefix)
    : BoundExpression(syntax, variable.Type)
{
    public VariableSymbol Variable { get; } = variable;

    public bool IsIncrement { get; } = isIncrement;

    public bool IsPrefix { get; } = isPrefix;
}

/// <summary>A call, with one argument per parameter, defaults included, in the order the source evaluates them.</summary>
public sealed class BoundCall(SyntaxNode syntax, FunctionSymbol function, IReadOnlyList<BoundExpression> arguments, IReadOnlyList<int> order)
    : BoundExpression(syntax, function.ReturnType)
{
    public FunctionSymbol Function { get; } = function;

    /// <summary>In parameter order.</summary>
    public IReadOnlyList<BoundExpression> Arguments { get; } = arguments;

    /// <summary>The parameter indexes in evaluation order; empty when that is the parameter order.</summary>
    public IReadOnlyList<int> EvaluationOrder { get; } = order;
}

/// <summary>Statements run for their effects, then a value. Made by lowering.</summary>
public sealed class BoundSequence(SyntaxNode syntax, IReadOnlyList<BoundExpression> sideEffects, BoundExpression value)
    : BoundExpression(syntax, value.Type)
{
    public IReadOnlyList<BoundExpression> SideEffects { get; } = sideEffects;

    public BoundExpression Value { get; } = value;

    public override ConstantValue? Constant => SideEffects.Count == 0 ? Value.Constant : null;
}

// Statements.

public abstract class BoundStatement(SyntaxNode syntax) : BoundNode(syntax);

public sealed class BoundBlock(SyntaxNode syntax, IReadOnlyList<BoundStatement> statements) : BoundStatement(syntax)
{
    public IReadOnlyList<BoundStatement> Statements { get; } = statements;
}

public sealed class BoundExpressionStatement(SyntaxNode syntax, BoundExpression expression) : BoundStatement(syntax)
{
    public BoundExpression Expression { get; } = expression;
}

public sealed class BoundLocalDeclaration(SyntaxNode syntax, LocalSymbol local, BoundExpression? initializer) : BoundStatement(syntax)
{
    public LocalSymbol Local { get; } = local;

    public BoundExpression? Initializer { get; } = initializer;
}

public sealed class BoundIf(SyntaxNode syntax, BoundExpression condition, BoundStatement then, BoundStatement? otherwise) : BoundStatement(syntax)
{
    public BoundExpression Condition { get; } = condition;

    public BoundStatement Then { get; } = then;

    public BoundStatement? Else { get; } = otherwise;
}

/// <summary>A loop: where <c>break</c> and <c>continue</c> go.</summary>
public abstract class BoundLoop(SyntaxNode syntax, BoundStatement body, LabelSymbol breakLabel, LabelSymbol continueLabel) : BoundStatement(syntax)
{
    public BoundStatement Body { get; } = body;

    public LabelSymbol BreakLabel { get; } = breakLabel;

    public LabelSymbol ContinueLabel { get; } = continueLabel;
}

public sealed class BoundWhile(SyntaxNode syntax, BoundExpression condition, BoundStatement body, LabelSymbol breakLabel, LabelSymbol continueLabel)
    : BoundLoop(syntax, body, breakLabel, continueLabel)
{
    public BoundExpression Condition { get; } = condition;
}

public sealed class BoundDoWhile(SyntaxNode syntax, BoundStatement body, BoundExpression condition, LabelSymbol breakLabel, LabelSymbol continueLabel)
    : BoundLoop(syntax, body, breakLabel, continueLabel)
{
    public BoundExpression Condition { get; } = condition;
}

/// <summary><c>for i in start..end</c> or <c>start..=end</c>, where the counter is the variable of the loop.</summary>
public sealed class BoundForRange(
    SyntaxNode syntax, LocalSymbol variable, BoundExpression start, BoundExpression end, bool isInclusive,
    BoundStatement body, LabelSymbol breakLabel, LabelSymbol continueLabel)
    : BoundLoop(syntax, body, breakLabel, continueLabel)
{
    public LocalSymbol Variable { get; } = variable;

    public BoundExpression Start { get; } = start;

    public BoundExpression End { get; } = end;

    public bool IsInclusive { get; } = isInclusive;
}

public sealed class BoundReturn(SyntaxNode syntax, BoundExpression? value) : BoundStatement(syntax)
{
    public BoundExpression? Value { get; } = value;
}

public sealed class BoundGoto(SyntaxNode syntax, LabelSymbol label) : BoundStatement(syntax)
{
    public LabelSymbol Label { get; } = label;
}

public sealed class BoundConditionalGoto(SyntaxNode syntax, BoundExpression condition, LabelSymbol label, bool jumpIfTrue) : BoundStatement(syntax)
{
    public BoundExpression Condition { get; } = condition;

    public LabelSymbol Label { get; } = label;

    public bool JumpIfTrue { get; } = jumpIfTrue;
}

public sealed class BoundLabelStatement(SyntaxNode syntax, LabelSymbol label) : BoundStatement(syntax)
{
    public LabelSymbol Label { get; } = label;
}

/// <summary>
/// Marks where a statement of the source starts, in lowered code: flow analysis reports unreachable code from
/// it and the emitter takes the line from it.
/// </summary>
public sealed class BoundStatementStart(SyntaxNode syntax) : BoundStatement(syntax);

/// <summary>A place to jump to. Each loop has two, and lowering makes others.</summary>
/// <summary>A place to jump to. Its name, such as <c>break3</c>, is only made when something asks for it.</summary>
public sealed class LabelSymbol(string kind, int number)
{
    public string Name => $"{kind}{number}";

    /// <summary>The index of the block it starts, set when the control-flow graph of its function is built.</summary>
    internal int Block { get; set; } = -1;

    public override string ToString() => Name;
}
