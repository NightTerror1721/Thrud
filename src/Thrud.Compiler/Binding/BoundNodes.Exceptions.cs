using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// <c>throw e</c>, or <c>throw</c> alone in a <c>catch</c>, which throws the exception caught again with its
/// trace. Also a statement of lowered code.
/// </summary>
public sealed class BoundThrow(SyntaxNode syntax, BoundExpression exception, bool isRethrow) : BoundStatement(syntax)
{
    public BoundExpression Exception { get; } = exception;

    /// <summary><c>throw</c> alone: the trace of the exception is kept.</summary>
    public bool IsRethrow { get; } = isRethrow;
}

/// <summary>
/// <c>throw e</c> inside an expression, as in <c>x ?? throw e</c>. It has no value, so it takes the type that its
/// place expects, or <c>never</c>.
/// </summary>
public sealed class BoundThrowExpression(SyntaxNode syntax, BoundExpression exception, TypeSymbol type) : BoundExpression(syntax, type)
{
    public BoundExpression Exception { get; } = exception;

    protected override bool ComputeHasBranches() => true;
}

/// <summary>A <c>catch</c>: the class it catches, the local the exception arrives in, a condition and its block.</summary>
public sealed class BoundCatch(SyntaxNode syntax, LocalSymbol exception, StructSymbol type, BoundExpression? filter, BoundBlock body) : BoundNode(syntax)
{
    /// <summary>The variable of the clause, or a hidden one when it has no name.</summary>
    public LocalSymbol Exception { get; } = exception;

    /// <summary>The class caught: <c>Exception</c> for a clause without a type.</summary>
    public StructSymbol Type { get; } = type;

    /// <summary>The condition after <c>if</c>: when it is false, the next clauses are tried.</summary>
    public BoundExpression? Filter { get; } = filter;

    public BoundBlock Body { get; } = body;
}

/// <summary><c>try { … } catch … finally { … }</c>, with at least a catch or a finally.</summary>
public sealed class BoundTry(SyntaxNode syntax, BoundBlock body, IReadOnlyList<BoundCatch> catches, BoundBlock? finallyBlock, StructSymbol root) : BoundStatement(syntax)
{
    /// <summary>The class <c>Exception</c>, which every exception derives from.</summary>
    public StructSymbol Root { get; } = root;

    public BoundBlock Body { get; } = body;

    public IReadOnlyList<BoundCatch> Catches { get; } = catches;

    public BoundBlock? Finally { get; } = finallyBlock;
}

/// <summary><c>try? e</c>: the value of <c>e</c>, or null if it throws. Its type is that of <c>e</c>, nullable.</summary>
public sealed class BoundTryValue(SyntaxNode syntax, BoundExpression operand, TypeSymbol type, StructSymbol root) : BoundExpression(syntax, type)
{
    /// <summary>The class <c>Exception</c>, which every exception derives from.</summary>
    public StructSymbol Root { get; } = root;

    public BoundExpression Operand { get; } = operand;

    protected override bool ComputeHasBranches() => true;
}

/// <summary>Where an exception of a class goes when it is thrown inside a region: a label, and the local it arrives in.</summary>
public sealed class ExceptionHandler(LabelSymbol target, StructSymbol? type, LocalSymbol exception)
{
    public LabelSymbol Target { get; } = target;

    /// <summary>The class caught; null for any.</summary>
    public StructSymbol? Type { get; } = type;

    public LocalSymbol Exception { get; } = exception;
}

/// <summary>
/// The handlers of a part of lowered code. The code between a <see cref="BoundRegionStart"/> and its
/// <see cref="BoundRegionEnd"/> is protected by them, in order; a region can be closed and opened again, around a
/// copy of a finally, which its own handlers must not cover.
/// </summary>
public sealed class HandlerRegion(IReadOnlyList<ExceptionHandler> handlers, int depth)
{
    public IReadOnlyList<ExceptionHandler> Handlers { get; } = handlers;

    /// <summary>How many regions are around it: those inside are searched first.</summary>
    public int Depth { get; } = depth;
}

/// <summary>Lowered code: the handlers of a region cover the code from here.</summary>
public sealed class BoundRegionStart(SyntaxNode syntax, HandlerRegion region) : BoundStatement(syntax)
{
    public HandlerRegion Region { get; } = region;
}

/// <summary>Lowered code: the handlers of a region cover the code up to here.</summary>
public sealed class BoundRegionEnd(SyntaxNode syntax, HandlerRegion region) : BoundStatement(syntax)
{
    public HandlerRegion Region { get; } = region;
}

/// <summary>Lowered code, after the label of a handler: the exception arrives in its local, which owns it.</summary>
public sealed class BoundCatchEntry(SyntaxNode syntax, LocalSymbol exception) : BoundStatement(syntax)
{
    public LocalSymbol Exception { get; } = exception;
}
