using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Exceptions: <c>throw</c>, <c>try</c> with its <c>catch</c> clauses and <c>finally</c>, and <c>try?</c>. Only
/// objects of <c>Exception</c> and its subclasses are thrown. Lowering turns a <c>try</c> into regions of code
/// with handlers, which cost nothing when nothing is thrown.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>The locals of the exceptions being caught around the code: <c>throw</c> alone rethrows the last.</summary>
    private List<LocalSymbol>? _caught;

    /// <summary>How many <c>finally</c> blocks are around the code, and the word of the innermost, for messages.</summary>
    private int _cleanups;
    private string? _cleanupWord;

    private StructSymbol ExceptionClass => _owner.Module.ExceptionClass;

    /// <summary><c>throw e</c>, or <c>throw</c> alone inside a <c>catch</c>.</summary>
    private BoundStatement BindThrow(JumpStatementSyntax syntax)
    {
        if (syntax.Value is { } value)
        {
            return new BoundThrow(syntax, BindConverted(value, ExceptionClass.Type), isRethrow: false);
        }

        if (_caught is not { Count: > 0 })
        {
            Error(Codes.RethrowOutsideCatch, syntax.Keyword);
            return new BoundBlock(syntax, []);
        }

        return new BoundThrow(syntax, new BoundVariableExpression(syntax, _caught[^1]), isRethrow: true);
    }

    /// <summary><c>x ?? throw e</c>: no value, so the type of the place, or never.</summary>
    private BoundExpression BindThrowExpression(ThrowExpressionSyntax syntax, TypeSymbol? target)
    {
        BoundExpression exception = BindConverted(syntax.Value, ExceptionClass.Type);
        MarkValueBranches();
        return new BoundThrowExpression(syntax, exception, target is { IsError: false, IsVoid: false } ? target : TypeSymbol.Never);
    }

    /// <summary><c>try? e</c>: the value, nullable, or null if it throws.</summary>
    private BoundExpression BindTryValue(PrefixUnarySyntax syntax, TypeSymbol? target)
    {
        BoundExpression operand = BindValue(syntax.Operand, target?.NonNull);
        if (operand.Type.IsError)
        {
            return operand;
        }

        TypeSymbol type = operand.Type.Nullable;
        MarkValueBranches();
        return new BoundTryValue(syntax, Convert(operand, type, syntax.Operand, isExplicit: false), type, ExceptionClass);
    }

    private BoundStatement BindTry(TryStatementSyntax syntax)
    {
        // A variable that the try changes may have either value after it, and in its catches and finally.
        ForgetAssignedIn(syntax);
        NarrowingState before = SaveNarrowing();
        BoundBlock body = BindCleanBlock(syntax.Body);
        RestoreNarrowing(before);

        var catches = new List<BoundCatch>();
        foreach (CatchClauseSyntax clause in syntax.Catches.Items)
        {
            BoundCatch bound = BindCatch(clause);
            RestoreNarrowing(before);
            if (catches.Find(c => c.Filter is null && bound.Type.DerivesFrom(c.Type)) is { } earlier)
            {
                Error(Codes.CatchUnreachable, clause.CatchKeyword, earlier.Type.Name);
            }

            catches.Add(bound);
        }

        BoundBlock? finallyBlock = null;
        if (syntax.Finally is { } finallyClause)
        {
            int outer = _cleanups;
            string? word = _cleanupWord;
            _cleanups++;
            _cleanupWord = "finally";
            finallyBlock = BindCleanBlock(finallyClause.Body);
            _cleanups = outer;
            _cleanupWord = word;
            RestoreNarrowing(before);
        }

        return new BoundTry(syntax, body, catches, finallyBlock, ExceptionClass);
    }

    /// <summary>A block of a try, a catch or a finally, in a scope of its own.</summary>
    private BoundBlock BindCleanBlock(StatementSyntax syntax)
    {
        BoundStatement statement = BindEmbedded(syntax);
        return statement as BoundBlock ?? new BoundBlock(syntax, [statement]);
    }

    private BoundCatch BindCatch(CatchClauseSyntax clause)
    {
        StructSymbol type = ExceptionClass;
        if (clause.Type is { } annotation)
        {
            TypeSymbol written = BindType(annotation.Type);
            if (written.Class is { IsInterface: false } caught && caught.DerivesFrom(ExceptionClass))
            {
                type = caught;
            }
            else if (!written.IsError)
            {
                Error(Codes.CannotConvert, annotation.Type, written.Name, ExceptionClass.Name);
            }
        }

        Scope? saved = _scope;
        _scope = new Scope(_scope);
        SyntaxToken? name = clause.Name is { IsMissing: false } token ? token : null;
        var exception = new LocalSymbol(name?.ValueText ?? "<exception>", Source, name?.Span ?? clause.CatchKeyword.Span, type.Type, isMutable: false);
        if (name is not null)
        {
            Declare(exception, name);
        }

        BoundExpression? filter = clause.Filter is { } condition ? BindCondition(condition) : null;
        (_caught ??= []).Add(exception);
        BoundBlock body = BindCleanBlock(clause.Body);
        _caught.RemoveAt(_caught.Count - 1);
        _scope = saved;
        return new BoundCatch(clause, exception, type, filter, body);
    }

    /// <summary>
    /// The constructor of an exception class of <c>std</c>: its message and inner exception from the arguments.
    /// The trace is set by <c>Throw</c>.
    /// </summary>
    private BoundBlock BindStandardConstructor(FunctionSymbol function)
    {
        SyntaxNode at = _owner.Module.Tree.Root;
        StructSymbol root = ExceptionClass;
        var self = new BoundVariableExpression(at, function.This!);
        var statements = new List<BoundStatement>();
        for (int i = 0; i < root.Fields.Count; i++)
        {
            // The message and the inner exception from the arguments; the trace empty, until a throw.
            FieldSymbol field = root.Fields[i];
            var target = new BoundFieldAccess(at, self, field.Member, field, field.Name);
            BoundExpression value = i < function.Parameters.Count
                ? new BoundVariableExpression(at, function.Parameters[i])
                : new BoundLiteral(at, new ConstantValue(field.Type, 0));
            statements.Add(new BoundExpressionStatement(at, new BoundAssignment(at, target, value, isInitialization: true)));
        }

        return new BoundBlock(at, statements);
    }
}
