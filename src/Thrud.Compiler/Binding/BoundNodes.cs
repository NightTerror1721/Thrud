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

    /// <summary>
    /// Whether it contains an <c>if</c> expression, a conditional or a block: lowering turns those into
    /// statements, so the parts evaluated before them must be computed first. Not stored, so that no
    /// expression grows: lowering asks only in functions that have such expressions.
    /// </summary>
    public bool HasBranches => ComputeHasBranches();

    protected virtual bool ComputeHasBranches() => false;

    /// <summary>
    /// Whether operands that the source evaluates in <paramref name="order"/>, which is not theirs, need temporaries
    /// to keep it: lowering computes them in statements.
    /// </summary>
    internal static bool Reorders(IReadOnlyList<BoundExpression> operands, IReadOnlyList<int> order)
    {
        if (order.Count > 0)
        {
            for (int i = 0; i < operands.Count; i++)
            {
                if (operands[i].HasSideEffects)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Whether any of the expressions has branches; a loop, so that nothing is allocated.</summary>
    protected static bool AnyHasBranches(IReadOnlyList<BoundExpression> expressions)
    {
        for (int i = 0; i < expressions.Count; i++)
        {
            if (expressions[i].HasBranches)
            {
                return true;
            }
        }

        return false;
    }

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

    /// <summary><c>x.sqrt()</c> on a float: correctly rounded, so every platform gives the same bits.</summary>
    SquareRoot,
}

public sealed class BoundUnary(SyntaxNode syntax, UnaryOperator op, BoundExpression operand, ConstantValue? constant, bool isChecked = false)
    : BoundExpression(syntax, operand.Type)
{
    public UnaryOperator Operator { get; } = op;

    public BoundExpression Operand { get; } = operand;

    public override ConstantValue? Constant { get; } = constant;

    /// <summary>The negation of an integer inside <c>checked</c>: it throws on the minimum.</summary>
    public bool IsChecked { get; } = isChecked;

    public override bool HasSideEffects => Operand.HasSideEffects || IsChecked;

    protected override bool ComputeHasBranches() => Operand.HasBranches;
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
public sealed class BoundBinary(SyntaxNode syntax, BinaryOperator op, BoundExpression left, BoundExpression right, TypeSymbol type, ConstantValue? constant, bool isChecked = false)
    : BoundExpression(syntax, type)
{
    public BinaryOperator Operator { get; } = op;

    public BoundExpression Left { get; } = left;

    public BoundExpression Right { get; } = right;

    public override ConstantValue? Constant { get; } = constant;

    /// <summary>An addition, subtraction or multiplication of integers inside <c>checked</c>: it throws when the result does not fit.</summary>
    public bool IsChecked { get; } = isChecked;

    /// <summary>Division and remainder of integers throw on zero, and signed division on MIN / -1.</summary>
    public override bool HasSideEffects => Left.HasSideEffects || Right.HasSideEffects || IsChecked
        || (Operator is BinaryOperator.Divide or BinaryOperator.Remainder && Left.Type.IsInteger);

    /// <summary>Two function values: each is compared in two parts, so both go to temporaries first. Not a test against null.</summary>
    internal bool ComparesFunctions => Operator is BinaryOperator.Equal or BinaryOperator.NotEqual && Left.Type.IsFunctionValue
        && Left is not BoundLiteral { Constant.Bits: 0 } && Right is not BoundLiteral { Constant.Bits: 0 };

    protected override bool ComputeHasBranches() => Left.HasBranches || Right.HasBranches || ComparesFunctions;
}

/// <summary>A conversion between numeric types, or between char and integers; written or implicit.</summary>
public sealed class BoundConversion(SyntaxNode syntax, BoundExpression operand, TypeSymbol type, bool isExplicit, ConstantValue? constant, TypeCheck check = TypeCheck.None, bool isChecked = false)
    : BoundExpression(syntax, type)
{
    public BoundExpression Operand { get; } = operand;

    public bool IsExplicit { get; } = isExplicit;

    public override ConstantValue? Constant { get; } = constant;

    /// <summary>For a reference to a subclass: how the class of the object is checked. None when it is known.</summary>
    public TypeCheck Check { get; } = check;

    /// <summary>A conversion to an integer that may not fit, inside <c>checked</c>: it throws when it does not.</summary>
    public bool IsChecked { get; } = isChecked;

    /// <summary>Only another view of the same reference, as from <c>T</c> to <c>readonly T</c>: nothing runs.</summary>
    public bool IsSameReference => Type.IsReference && Check == TypeCheck.None && Constant is null && Operand.Type.Writable == Type.Writable;

    /// <summary>An integer to char can fail, and so can <c>as!</c>.</summary>
    public override bool HasSideEffects => Operand.HasSideEffects || IsChecked || (Type == TypeSymbol.Char && Operand.Type != TypeSymbol.Char) || Check == TypeCheck.Trap;

    protected override bool ComputeHasBranches() => Operand.HasBranches;
}

/// <summary>
/// <c>x = value</c>, where the target is a place: a variable, or a field or element of one, as a chain of
/// <see cref="BoundFieldAccess"/> over a <see cref="BoundVariableExpression"/>. Its value is the value stored.
/// </summary>
public sealed class BoundAssignment : BoundExpression
{
    /// <summary>The variable itself when the target is a whole variable, which is most assignments; otherwise the place.</summary>
    private object _target;

    public BoundAssignment(SyntaxNode syntax, BoundExpression target, BoundExpression value, bool isInitialization = false)
        : this(syntax, target.Type, target is BoundVariableExpression { Variable: var whole } ? whole : target, value, isInitialization)
    {
    }

    public BoundAssignment(SyntaxNode syntax, VariableSymbol variable, BoundExpression value, bool isInitialization = false)
        : this(syntax, variable.Type, variable, value, isInitialization)
    {
    }

    private BoundAssignment(SyntaxNode syntax, TypeSymbol type, object target, BoundExpression value, bool isInitialization)
        : base(syntax, type)
    {
        _target = target;
        Value = value;
        IsInitialization = isInitialization;
    }

    /// <summary>The place assigned. For a whole variable it is made when first asked for.</summary>
    public BoundExpression Target => _target as BoundExpression ?? (BoundExpression)(_target = new BoundVariableExpression(Syntax, (VariableSymbol)_target));

    /// <summary>The property or indexer assigned, without making a node for a whole variable; null for others.</summary>
    public BoundPropertyAccess? Property => _target as BoundPropertyAccess;

    /// <summary>The variable, when the target is a whole variable.</summary>
    public VariableSymbol? Variable => _target as VariableSymbol ?? (_target as BoundVariableExpression)?.Variable;

    public BoundExpression Value { get; }

    /// <summary>Made by lowering for a variable it manages, such as the counter of a for: no let rules apply.</summary>
    public bool IsInitialization { get; }

    /// <summary>The same assignment of another value.</summary>
    public BoundAssignment WithValue(BoundExpression value) => new(Syntax, Type, _target, value, IsInitialization);

    protected override bool ComputeHasBranches() => Value.HasBranches || (_target as BoundExpression)?.HasBranches == true;
}

/// <summary><c>_ = value</c>: the value is computed and dropped.</summary>
public sealed class BoundDiscard(SyntaxNode syntax, BoundExpression value) : BoundExpression(syntax, TypeSymbol.Void)
{
    public BoundExpression Value { get; } = value;

    protected override bool ComputeHasBranches() => Value.HasBranches;
}

/// <summary><c>x op= value</c>, before lowering. The operation is already typed and converted back.</summary>
public sealed class BoundCompoundAssignment(SyntaxNode syntax, BoundExpression target, BoundExpression operation)
    : BoundExpression(syntax, target.Type)
{
    /// <summary>The place, whose parts lowering evaluates once.</summary>
    public BoundExpression Target { get; } = target;

    /// <summary>The new value, which reads the target once.</summary>
    public BoundExpression Operation { get; } = operation;

    protected override bool ComputeHasBranches() => Operation.HasBranches || Target.HasBranches;
}

/// <summary><c>++x</c>, <c>x++</c>, <c>--x</c>, <c>x--</c>, before lowering.</summary>
/// <param name="step">For a type that defines them, its function: the step, or a form that takes the place by <c>ref</c>, whose result is the value.</param>
public sealed class BoundIncrement(SyntaxNode syntax, BoundExpression target, bool isIncrement, bool isPrefix, bool isChecked = false, FunctionSymbol? step = null)
    : BoundExpression(syntax, step?.ReturnType ?? target.Type)
{
    public FunctionSymbol? Step { get; } = step;

    public BoundExpression Target { get; } = target;

    public bool IsIncrement { get; } = isIncrement;

    public bool IsPrefix { get; } = isPrefix;

    /// <summary>On an integer inside <c>checked</c>: it throws at the end of its range.</summary>
    public bool IsChecked { get; } = isChecked;

    protected override bool ComputeHasBranches() => Target.HasBranches;
}

/// <summary>
/// A part of a value: a field of a struct, <c>v.x</c>, or an element of a tuple, <c>t.0</c>. A chain of them over
/// a variable is a place.
/// </summary>
public sealed class BoundFieldAccess(SyntaxNode syntax, BoundExpression receiver, Member member, FieldSymbol? field, string name)
    : BoundExpression(syntax, member.Type.As(receiver.Type.View))
{
    public BoundExpression Receiver { get; } = receiver;

    /// <summary>Where the part is inside the receiver.</summary>
    public Member Member { get; } = member;

    /// <summary>The field, or null for an element of a tuple.</summary>
    public FieldSymbol? Field { get; } = field;

    /// <summary>The name written: the field, the element's name or its number.</summary>
    public string Name { get; } = name;

    public override bool HasSideEffects => Receiver.HasSideEffects;

    protected override bool ComputeHasBranches() => Receiver.HasBranches;
}

/// <summary><c>array[index]</c>: an element, a place. The index is an <c>int</c>; the VM checks it.</summary>
public sealed class BoundElementAccess(SyntaxNode syntax, BoundExpression array, BoundExpression index)
    : BoundExpression(syntax, array.Type.ElementType!)
{
    public BoundExpression Array { get; } = array;

    public BoundExpression Index { get; } = index;

    /// <summary>
    /// Whether the index comes first: the array of a list or a map is a field that changes when it grows, which
    /// the index may make it do, and the check of the index reads the count of the list.
    /// </summary>
    internal bool IndexFirst => Index.HasSideEffects && Array is BoundFieldAccess { Field.Owner: { } owner } && (owner.ListElement is not null || owner.MapKey is not null);

    /// <summary>An index out of range throws.</summary>
    public override bool HasSideEffects => true;

    protected override bool ComputeHasBranches() => Array.HasBranches || Index.HasBranches;
}

/// <summary>A string written in the source, or made from such strings while compiling.</summary>
public sealed class BoundStringLiteral(SyntaxNode syntax, string value) : BoundExpression(syntax, TypeSymbol.String)
{
    public string Value { get; } = value;

    public override bool HasSideEffects => false;
}

/// <summary>
/// The character of <see cref="Text"/> that starts at the byte position in <see cref="Position"/>, which moves
/// past it; <see cref="End"/> once the text is done. <c>Utf8Next</c>, for <c>for c in s.chars()</c>.
/// </summary>
public sealed class BoundNextChar(SyntaxNode syntax, BoundExpression text, LocalSymbol position) : BoundExpression(syntax, TypeSymbol.Char)
{
    /// <summary>What <c>Utf8Next</c> gives at the end, which no character has.</summary>
    public const uint End = 0xFFFFFFFF;

    /// <summary>A variable, which nothing else changes while the loop runs.</summary>
    public BoundExpression Text { get; } = text;

    /// <summary>A local that only this node changes.</summary>
    public LocalSymbol Position { get; } = position;
}

/// <summary>
/// The index of an item of a list, checked against its count: <paramref name="index"/>, after a jump over a call
/// of <c>std.index_out_of_range</c> when it is not below <paramref name="count"/>, compared as unsigned. One
/// expression, so that the check makes no statements and no branches for lowering.
/// </summary>
public sealed class BoundCheckedIndex(SyntaxNode syntax, BoundExpression index, BoundExpression count) : BoundExpression(syntax, TypeSymbol.I32)
{
    public BoundExpression Index { get; } = index;

    public BoundExpression Count { get; } = count;

    /// <summary>It may throw.</summary>
    public override bool HasSideEffects => true;

    protected override bool ComputeHasBranches() => Index.HasBranches || Count.HasBranches;
}

/// <summary><c>array.length</c>.</summary>
public sealed class BoundArrayLength(SyntaxNode syntax, BoundExpression array) : BoundExpression(syntax, TypeSymbol.I32)
{
    public BoundExpression Array { get; } = array;

    public override bool HasSideEffects => Array.HasSideEffects;

    protected override bool ComputeHasBranches() => Array.HasBranches;
}

/// <summary>
/// An array made from its elements, each at its position: <c>[a, b]</c>, or <c>[0: a, 3: b]</c>, where the
/// positions left out are zero.
/// </summary>
public sealed class BoundArrayLiteral(SyntaxNode syntax, TypeSymbol type, int length, IReadOnlyList<(int Position, BoundExpression Value)> elements)
    : BoundExpression(syntax, type)
{
    public int Length { get; } = length;

    public IReadOnlyList<(int Position, BoundExpression Value)> Elements { get; } = elements;

    public override bool HasSideEffects => true;

    protected override bool ComputeHasBranches() => Elements.Any(e => e.Value.HasBranches);
}

/// <summary>A new array of <c>length</c> elements, all zero.</summary>
public sealed class BoundNewArray(SyntaxNode syntax, TypeSymbol type, BoundExpression length, BoundExpression? fill = null, BoundExpression? generator = null) : BoundExpression(syntax, type)
{
    public BoundExpression Length { get; } = length;

    /// <summary>The value of every element, evaluated once; null for zeros.</summary>
    public BoundExpression? Fill { get; } = fill;

    /// <summary><c>Array(n, i =&gt; …)</c>: the function that gives each element from its index; null for others.</summary>
    public BoundExpression? Generator { get; } = generator;

    /// <summary>A negative length throws, and the array counts against the budget.</summary>
    public override bool HasSideEffects => true;

    /// <summary>A fill is a loop.</summary>
    protected override bool ComputeHasBranches() => Fill is not null || Generator is not null || Length.HasBranches;
}

/// <summary>
/// A struct made by its automatic constructor, or a tuple: one value per part, in the order of the parts, and
/// the order in which the source evaluates them.
/// </summary>
public sealed class BoundAggregate(SyntaxNode syntax, TypeSymbol type, IReadOnlyList<BoundExpression> parts, IReadOnlyList<int> order)
    : BoundExpression(syntax, type)
{
    public IReadOnlyList<BoundExpression> Parts { get; } = parts;

    /// <summary>The part indexes in evaluation order; empty when that is the order of the parts.</summary>
    public IReadOnlyList<int> EvaluationOrder { get; } = order;

    public override bool HasSideEffects => Parts.Any(p => p.HasSideEffects);

    protected override bool ComputeHasBranches() => AnyHasBranches(Parts) || Reorders(Parts, EvaluationOrder);
}

/// <summary><c>value with { x: 1 }</c>: a copy with some parts replaced, before lowering.</summary>
public sealed class BoundWith(SyntaxNode syntax, BoundExpression value, IReadOnlyList<(int Part, BoundExpression Value)> changes)
    : BoundExpression(syntax, value.Type)
{
    public BoundExpression Value { get; } = value;

    /// <summary>The parts to replace, in the order written.</summary>
    public IReadOnlyList<(int Part, BoundExpression Value)> Changes { get; } = changes;

    protected override bool ComputeHasBranches() => Value.HasBranches || Changes.Any(c => c.Value.HasBranches);
}

/// <summary><c>if c { a } else { b }</c> as an expression, or <c>c ? a : b</c>. Lowering turns it into jumps.</summary>
public sealed class BoundConditional(SyntaxNode syntax, BoundExpression condition, BoundExpression whenTrue, BoundExpression whenFalse, TypeSymbol type)
    : BoundExpression(syntax, type)
{
    public BoundExpression Condition { get; } = condition;

    public BoundExpression WhenTrue { get; } = whenTrue;

    public BoundExpression WhenFalse { get; } = whenFalse;

    protected override bool ComputeHasBranches() => true;
}

/// <summary>A block whose last expression is its value: a branch of an <c>if</c> expression.</summary>
public sealed class BoundBlockExpression(SyntaxNode syntax, IReadOnlyList<BoundStatement> statements, BoundExpression value)
    : BoundExpression(syntax, value.Type)
{
    public IReadOnlyList<BoundStatement> Statements { get; } = statements;

    public BoundExpression Value { get; } = value;

    protected override bool ComputeHasBranches() => true;
}

/// <summary>
/// The argument of a <c>ref</c>, <c>in</c> or <c>out</c> parameter: the address of a place. Without a place, an
/// <c>in</c> argument is a copy of a value in memory, and <c>out _</c> a place nobody reads.
/// </summary>
public sealed class BoundReference(SyntaxNode syntax, BoundExpression? place, BoundExpression? value, RefKind kind, TypeSymbol type, LocalSymbol? declared = null)
    : BoundExpression(syntax, type)
{
    /// <summary>The place pointed to: a variable or a field of one; null for <c>out _</c> and for a value.</summary>
    public BoundExpression? Place { get; } = place;

    /// <summary>An <c>in</c> argument that is not a place: copied to memory for the call.</summary>
    public BoundExpression? Value { get; } = value;

    public RefKind Kind { get; } = kind;

    /// <summary>The local of <c>out let x</c>, declared by the call.</summary>
    public LocalSymbol? Declared { get; } = declared;

    protected override bool ComputeHasBranches() => (Place ?? Value)?.HasBranches == true;
}

/// <summary>
/// <c>(a, b) = value</c>, or <c>let (a, b) = value</c>: the whole value is computed, then each target gets
/// its part. A target is a place, null for <c>_</c>, or a <see cref="BoundTupleTarget"/> for a nested tuple.
/// </summary>
public sealed class BoundDeconstruction(SyntaxNode syntax, BoundTupleTarget target, BoundExpression value, bool isInitialization)
    : BoundExpression(syntax, TypeSymbol.Void)
{
    public BoundTupleTarget Target { get; } = target;

    public BoundExpression Value { get; } = value;

    /// <summary>The targets are new locals of a declaration.</summary>
    public bool IsInitialization { get; } = isInitialization;

    protected override bool ComputeHasBranches() => Value.HasBranches;
}

/// <summary>The targets of a deconstruction, one per element of a tuple.</summary>
public sealed class BoundTupleTarget(SyntaxNode syntax, TypeSymbol type, IReadOnlyList<BoundExpression?> elements) : BoundExpression(syntax, type)
{
    public IReadOnlyList<BoundExpression?> Elements { get; } = elements;
}

/// <summary>
/// A call, with one argument per parameter, defaults included, in the order the source evaluates them. A
/// method has its receiver; a method that changes it stores it back when it returns, so its receiver is a place.
/// </summary>
public class BoundCall(SyntaxNode syntax, FunctionSymbol function, IReadOnlyList<BoundExpression> arguments, IReadOnlyList<int> order, TypeSymbol? type = null)
    : BoundExpression(syntax, type ?? (function.IsClassConstructor ? function.Owner!.Type : function.ReturnType))
{
    /// <summary>
    /// <c>Node(…)</c>: a new object, then its constructor. A constructor called on this, from the header of another,
    /// is a method call instead.
    /// </summary>
    public bool IsConstruction => Function.IsClassConstructor && Receiver is null;

    public FunctionSymbol Function { get; } = FunctionSymbol.Used(function);

    /// <summary>The struct a method works on, evaluated before the arguments; null for other functions.</summary>
    public virtual BoundExpression? Receiver => null;

    /// <summary>In parameter order.</summary>
    public IReadOnlyList<BoundExpression> Arguments { get; } = arguments;

    /// <summary>The parameter indexes in evaluation order; empty when that is the parameter order.</summary>
    public IReadOnlyList<int> EvaluationOrder { get; } = order;

    /// <summary>A call, with its receiver if it has one: only method calls carry the field.</summary>
    public static BoundCall Create(SyntaxNode syntax, FunctionSymbol function, IReadOnlyList<BoundExpression> arguments, IReadOnlyList<int> order, BoundExpression? receiver) =>
        receiver is null ? new BoundCall(syntax, function, arguments, order)
        : function.FunctionKind == FunctionKind.Value ? new BoundValueCall(syntax, function, arguments, order, receiver)
        : new BoundMethodCall(syntax, function, arguments, order, receiver);

    protected override bool ComputeHasBranches() => Receiver?.HasBranches == true || AnyHasBranches(Arguments) || Reorders(Arguments, EvaluationOrder);
}

/// <summary>
/// The descriptor of a function of the module, or of an <c>extern fn</c>: the first part of a function value,
/// which <c>LoadFunc</c> or <c>LoadHostFunc</c> gives.
/// </summary>
public sealed class BoundFunctionPointer(SyntaxNode syntax, FunctionSymbol function) : BoundExpression(syntax, TypeSymbol.FunctionPointer)
{
    public FunctionSymbol Function { get; } = function;

    public override bool HasSideEffects => false;
}

/// <summary>
/// A value a lambda captured, read inside it: a slot of its environment. Lowering makes it a read of the
/// environment, once the class of the environment is known. For a shared <c>var</c>, the object it lives in.
/// </summary>
public sealed class BoundCapture(SyntaxNode syntax, FunctionSymbol lambda, int slot, TypeSymbol type) : BoundExpression(syntax, type)
{
    public FunctionSymbol Lambda { get; } = lambda;

    public int Slot { get; } = slot;

    public override bool HasSideEffects => false;
}

/// <summary>The environment of the function value being run, borrowed from its call: <c>LdEnv</c>. Made by lowering.</summary>
public sealed class BoundEnvironment(SyntaxNode syntax, TypeSymbol type) : BoundExpression(syntax, type)
{
    public override bool HasSideEffects => false;
}

/// <summary>
/// <c>f(x)</c> where <c>f</c> is a function value: the value is the receiver, evaluated before the arguments,
/// and the function is the invoker of its type, so the arguments bind as any call's. The call is <c>CallFunc</c>.
/// </summary>
public sealed class BoundValueCall(SyntaxNode syntax, FunctionSymbol invoker, IReadOnlyList<BoundExpression> arguments, IReadOnlyList<int> order, BoundExpression callee)
    : BoundCall(syntax, invoker, arguments, order, invoker.ReturnType)
{
    public override BoundExpression Receiver { get; } = callee;

    /// <summary>
    /// The memory that holds the value does not change while the call runs, and something else keeps it alive:
    /// an element of the array of an event's subscribers, which no one writes once it is made. Its environment
    /// is borrowed rather than counted.
    /// </summary>
    public bool KeepsCallee { get; init; }
}

/// <summary>A call of a method on a struct.</summary>
public class BoundMethodCall(SyntaxNode syntax, FunctionSymbol function, IReadOnlyList<BoundExpression> arguments, IReadOnlyList<int> order, BoundExpression receiver)
    : BoundCall(syntax, function, arguments, order, function.SeenThrough(function.ReturnType, receiver.Type))
{
    public override BoundExpression Receiver { get; } = receiver;
}

/// <summary><c>super.m()</c>: the method of the parent itself, never one that overrides it.</summary>
public sealed class BoundDirectCall(SyntaxNode syntax, FunctionSymbol function, IReadOnlyList<BoundExpression> arguments, IReadOnlyList<int> order, BoundExpression receiver)
    : BoundMethodCall(syntax, function, arguments, order, receiver);

/// <summary>How a conversion of a reference to a subclass checks the class of the object.</summary>
public enum TypeCheck : byte
{
    /// <summary>The class is known: nothing runs.</summary>
    None,

    /// <summary><c>as!</c>: InvalidCastException when the object is of another class.</summary>
    Trap,

    /// <summary><c>as</c>: null when the object is of another class.</summary>
    OrNull,
}

/// <summary>Whether a reference is to an object of a class, or of one that derives from it or implements it; false for null.</summary>
public sealed class BoundTypeTest(SyntaxNode syntax, BoundExpression operand, TypeSymbol tested) : BoundExpression(syntax, TypeSymbol.Bool)
{
    public BoundExpression Operand { get; } = operand;

    /// <summary>A class, an interface or a type parameter.</summary>
    public TypeSymbol Tested { get; } = tested;

    public override bool HasSideEffects => Operand.HasSideEffects;

    protected override bool ComputeHasBranches() => Operand.HasBranches;
}

/// <summary>Statements run for their effects, then a value. Made by lowering.</summary>
public sealed class BoundSequence(SyntaxNode syntax, IReadOnlyList<BoundExpression> sideEffects, BoundExpression value)
    : BoundExpression(syntax, value.Type)
{
    public IReadOnlyList<BoundExpression> SideEffects { get; } = sideEffects;

    public BoundExpression Value { get; } = value;

    public override ConstantValue? Constant => SideEffects.Count == 0 ? Value.Constant : null;

    protected override bool ComputeHasBranches() => AnyHasBranches(SideEffects) || Value.HasBranches;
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
public sealed class BoundStatementStart(SyntaxNode syntax) : BoundStatement(syntax)
{
    /// <summary>A statement of a copy of a finally, on a way out of its try: it is not reported unreachable, since its original is checked.</summary>
    public bool IsCopy { get; init; }
}

/// <summary>
/// The end of the block of the spans made from an array that <see cref="Local"/> holds: the array stays alive to
/// here. It runs nothing.
/// </summary>
public sealed class BoundKeepAlive(SyntaxNode syntax, LocalSymbol local) : BoundStatement(syntax)
{
    public LocalSymbol Local { get; } = local;
}

/// <summary>A place to jump to. Its name, such as <c>break3</c>, is only made when something asks for it.</summary>
public sealed class LabelSymbol(string kind, int number)
{
    public string Name => $"{kind}{number}";

    /// <summary>The index of the block it starts, set when the control-flow graph of its function is built.</summary>
    internal int Block { get; set; } = -1;

    public override string ToString() => Name;
}

// Patterns.

/// <summary>A pattern, checked against a value of <see cref="Type"/>.</summary>
public abstract class BoundPattern(SyntaxNode syntax, TypeSymbol type) : BoundNode(syntax)
{
    /// <summary>The type of the value it matches.</summary>
    public TypeSymbol Type { get; } = type;

    /// <summary>Whether it gives a name to a part of the value.</summary>
    public abstract bool HasBindings { get; }
}

/// <summary><c>_</c>: anything.</summary>
public sealed class BoundDiscardPattern(SyntaxNode syntax, TypeSymbol type) : BoundPattern(syntax, type)
{
    public override bool HasBindings => false;
}

/// <summary>A name: anything, and the value becomes a new local.</summary>
public sealed class BoundBindingPattern(SyntaxNode syntax, LocalSymbol local) : BoundPattern(syntax, local.Type)
{
    public LocalSymbol Local { get; } = local;

    public override bool HasBindings => true;
}

/// <summary><c>is Enemy</c> or <c>is Enemy e</c>: a reference to an object of that class, which the name gets as one.</summary>
public sealed class BoundTypePattern(SyntaxNode syntax, TypeSymbol type, TypeSymbol tested, BoundBindingPattern? binding) : BoundPattern(syntax, type)
{
    /// <summary>A class, an interface or a type parameter.</summary>
    public TypeSymbol Tested { get; } = tested;

    public BoundBindingPattern? Binding { get; } = binding;

    public override bool HasBindings => Binding is not null;
}

/// <summary>A literal, or a case of an enum without data: that value.</summary>
public sealed class BoundConstantPattern(SyntaxNode syntax, TypeSymbol type, ConstantValue value) : BoundPattern(syntax, type)
{
    public ConstantValue Value { get; } = value;

    public override bool HasBindings => false;
}

/// <summary><c>1..10</c>, <c>'a'..='z'</c>, <c>..0</c>: the ends are constants of the type; no low end is no limit.</summary>
public sealed class BoundRangePattern(SyntaxNode syntax, TypeSymbol type, ConstantValue? low, ConstantValue high, bool isInclusive)
    : BoundPattern(syntax, type)
{
    public ConstantValue? Low { get; } = low;

    public ConstantValue High { get; } = high;

    public bool IsInclusive { get; } = isInclusive;

    public override bool HasBindings => false;
}

/// <summary><c>&lt; 10</c>, <c>== limit</c>: a comparison of the value with another, which can be a variable.</summary>
public sealed class BoundRelationalPattern(SyntaxNode syntax, TypeSymbol type, BinaryOperator op, BoundExpression value)
    : BoundPattern(syntax, type)
{
    public BinaryOperator Operator { get; } = op;

    public BoundExpression Value { get; } = value;

    public override bool HasBindings => false;
}

/// <summary><c>.Damage(amount, _)</c>: a case of an enum with data and a pattern for each of its values, null where none is given.</summary>
public sealed class BoundCasePattern(SyntaxNode syntax, TypeSymbol type, EnumCaseSymbol enumCase, IReadOnlyList<BoundPattern?> fields)
    : BoundPattern(syntax, type)
{
    public EnumCaseSymbol Case { get; } = enumCase;

    /// <summary>One per value of the case, in order.</summary>
    public IReadOnlyList<BoundPattern?> Fields { get; } = fields;

    public override bool HasBindings => Fields.Any(f => f?.HasBindings == true);
}

/// <summary><c>(0, y)</c> on a tuple, or <c>{ hp: 0, name }</c> on a struct: a pattern for some of its parts, null where none is given.</summary>
public sealed class BoundPartsPattern(SyntaxNode syntax, TypeSymbol type, IReadOnlyList<BoundPattern?> parts) : BoundPattern(syntax, type)
{
    /// <summary>One per member of the type, in order.</summary>
    public IReadOnlyList<BoundPattern?> Parts { get; } = parts;

    public override bool HasBindings => Parts.Any(p => p?.HasBindings == true);
}

/// <summary><c>a | b</c>: either one. Every alternative gives the same locals.</summary>
public sealed class BoundOrPattern(SyntaxNode syntax, TypeSymbol type, IReadOnlyList<BoundPattern> alternatives) : BoundPattern(syntax, type)
{
    public IReadOnlyList<BoundPattern> Alternatives { get; } = alternatives;

    public override bool HasBindings => Alternatives[0].HasBindings;
}

/// <summary><c>value is pattern</c>.</summary>
public sealed class BoundIsPattern(SyntaxNode syntax, BoundExpression value, BoundPattern pattern) : BoundExpression(syntax, TypeSymbol.Bool)
{
    public BoundExpression Value { get; } = value;

    public BoundPattern Pattern { get; } = pattern;

    /// <summary>
    /// A pattern that names nothing, on a variable, is a plain condition; otherwise lowering makes statements
    /// for it: the value goes to a temporary and the names are assigned between the tests.
    /// </summary>
    protected override bool ComputeHasBranches() => Pattern.HasBindings || !IsStable(Value);

    /// <summary>A read that gives the same value each time and costs nothing to repeat: a variable or a part of one.</summary>
    public static bool IsStable(BoundExpression value) => value switch
    {
        BoundVariableExpression or BoundLiteral => true,
        BoundFieldAccess access => IsStable(access.Receiver),
        _ => false,
    };
}

/// <summary>A case of a <c>match</c>: its pattern, its condition after <c>if</c>, and its body, a statement or a value.</summary>
public sealed class BoundMatchCase(SyntaxNode syntax, BoundPattern pattern, BoundExpression? guard, BoundNode body) : BoundNode(syntax)
{
    public BoundPattern Pattern { get; } = pattern;

    public BoundExpression? Guard { get; } = guard;

    /// <summary>A <see cref="BoundStatement"/> in a match statement, a <see cref="BoundExpression"/> in a match expression.</summary>
    public BoundNode Body { get; } = body;
}

public sealed class BoundMatchStatement(SyntaxNode syntax, BoundExpression subject, IReadOnlyList<BoundMatchCase> cases) : BoundStatement(syntax)
{
    public BoundExpression Subject { get; } = subject;

    public IReadOnlyList<BoundMatchCase> Cases { get; } = cases;
}

public sealed class BoundMatchExpression(SyntaxNode syntax, BoundExpression subject, IReadOnlyList<BoundMatchCase> cases, TypeSymbol type)
    : BoundExpression(syntax, type)
{
    public BoundExpression Subject { get; } = subject;

    public IReadOnlyList<BoundMatchCase> Cases { get; } = cases;

    protected override bool ComputeHasBranches() => true;
}

/// <summary>
/// After lowering: a jump through a table. <see cref="Index"/> is a 32-bit value; the target at that
/// position, or <see cref="Otherwise"/> when it is past the end.
/// </summary>
public sealed class BoundSwitch(SyntaxNode syntax, BoundExpression index, IReadOnlyList<LabelSymbol> targets, LabelSymbol otherwise) : BoundStatement(syntax)
{
    public BoundExpression Index { get; } = index;

    public IReadOnlyList<LabelSymbol> Targets { get; } = targets;

    public LabelSymbol Otherwise { get; } = otherwise;
}

/// <summary>
/// A place that no value can reach, such as the end of a match that covers every value, or a stop that the
/// script asks for: <c>panic</c>, <c>unreachable()</c> or a failed <c>assert</c>. Either ends the script with
/// an error that it cannot catch.
/// </summary>
/// <param name="message">The text of the error; null for the one of the compiler, an end that no path reaches.</param>
public sealed class BoundUnreachable(SyntaxNode syntax, string? message = null) : BoundStatement(syntax)
{
    public string? Message { get; } = message;
}

/// <summary>
/// A property or an indexer that is assigned, <c>p.hp = v</c>, <c>p.hp += v</c> or <c>p[i]++</c>: a place that
/// lowering turns into calls of its accessors, or into its storage. Reads are bound as those calls already.
/// </summary>
public sealed class BoundPropertyAccess(SyntaxNode syntax, BoundExpression? receiver, PropertySymbol property, IReadOnlyList<BoundExpression> arguments, bool direct = false)
    : BoundExpression(syntax, receiver is null ? property.Type : property.Getter?.SeenThrough(property.Type, receiver.Type) ?? property.Type.As(receiver.Type.View))
{
    /// <summary><c>super.p</c>: the accessors of the parent itself, never ones that override them.</summary>
    public bool Direct { get; } = direct;

    /// <summary>The object or the struct; null for a static property.</summary>
    public BoundExpression? Receiver { get; } = receiver;

    public PropertySymbol Property { get; } = property;

    /// <summary>The indexes of an indexer; empty for a property.</summary>
    public IReadOnlyList<BoundExpression> Arguments { get; } = arguments;

    protected override bool ComputeHasBranches() => (Receiver?.HasBranches ?? false) || AnyHasBranches(Arguments);
}
