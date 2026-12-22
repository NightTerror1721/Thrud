using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// <c>start f(x)</c>: a new coroutine that will run the call, whose arguments are evaluated now. Its function is
/// called directly: a method that a subclass can override is started through a <c>co fn</c> that calls it.
/// </summary>
public sealed class BoundStart(SyntaxNode syntax, BoundCall call, TypeSymbol type) : BoundExpression(syntax, type)
{
    public BoundCall Call { get; } = call;

    protected override bool ComputeHasBranches() => Call.HasBranches;
}

/// <summary>
/// Runs a generator until it gives a value or ends, and says whether it has ended. The value it gave is read by a
/// <see cref="BoundYielded"/>, in the statement that runs next.
/// </summary>
public sealed class BoundResume(SyntaxNode syntax, BoundExpression generator) : BoundExpression(syntax, TypeSymbol.Bool)
{
    public BoundExpression Generator { get; } = generator;

    protected override bool ComputeHasBranches() => Generator.HasBranches;
}

/// <summary>
/// The value that the <see cref="BoundResume"/> just before left, or a copy of the one that a coroutine keeps, a
/// register for each part, at <paramref name="address"/>. Only the initial value of a local.
/// </summary>
public sealed class BoundYielded(SyntaxNode syntax, TypeSymbol type, BoundExpression? address = null) : BoundExpression(syntax, type)
{
    public BoundExpression? Address { get; } = address;
}

/// <summary>
/// <c>yield e</c>: gives a value to whoever resumed the generator, and waits to be resumed again. Without a value, a
/// wait: whoever resumes it is the scheduler.
/// </summary>
public sealed class BoundYield(SyntaxNode syntax, BoundExpression? value) : BoundStatement(syntax)
{
    public BoundExpression? Value { get; } = value;
}
