using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// <c>defer</c> and <c>using</c>: the rest of the block becomes the body of a <c>try</c> whose <c>finally</c> is
/// the deferred block, or the call of <c>close()</c>. So they cost what a <c>finally</c> costs: nothing on the
/// way in, a copy of the cleanup at each way out, and a handler for exceptions. Several run in reverse order,
/// since each one wraps the ones after it.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>The statements of a block from <paramref name="start"/>, with each <c>defer</c> or <c>using</c> wrapping those after it.</summary>
    private void BindStatements(IReadOnlyList<SyntaxElement> items, int start, List<BoundStatement> bound)
    {
        for (int i = start; i < items.Count; i++)
        {
            switch (items[i])
            {
                case DeferStatementSyntax defer:
                    bound.Add(BindDefer(defer, items, i + 1));
                    return;
                case UsingStatementSyntax usingStatement:
                    BindUsing(usingStatement, items, i + 1, bound);
                    return;
                case StatementSyntax statement:
                    bound.Add(BindStatement(statement));
                    break;
            }
        }
    }

    /// <summary>
    /// The rest of the block, in a scope of its own, so that the cleanup sees only what was declared before it.
    /// Gives the narrowing from before it, which the cleanup starts from, as a finally does.
    /// </summary>
    private BoundBlock BindRest(SyntaxNode syntax, IReadOnlyList<SyntaxElement> items, int start, out NarrowingState before)
    {
        // The cleanup runs after any of it, so what it changes may have either value there.
        for (int i = start; i < items.Count; i++)
        {
            if (items[i] is SyntaxNode node)
            {
                ForgetAssignedIn(node);
            }
        }

        before = SaveNarrowing();
        Scope? saved = _scope;
        _scope = new Scope(_scope);
        var rest = new List<BoundStatement>();
        BindStatements(items, start, rest);
        _scope = saved;
        RestoreNarrowing(before);
        return new BoundBlock(syntax, rest);
    }

    private BoundStatement BindDefer(DeferStatementSyntax syntax, IReadOnlyList<SyntaxElement> items, int start)
    {
        BoundBlock rest = BindRest(syntax, items, start, out NarrowingState before);
        BoundBlock cleanup = BindCleanup(syntax.Body, "defer");
        RestoreNarrowing(before);
        return new BoundTry(syntax, rest, [], cleanup, ExceptionClass);
    }

    private BoundBlock BindCleanup(StatementSyntax body, string word)
    {
        int outer = _cleanups;
        string? outerWord = _cleanupWord;
        _cleanups++;
        _cleanupWord = word;
        BoundBlock cleanup = BindCleanBlock(body);
        _cleanups = outer;
        _cleanupWord = outerWord;
        return cleanup;
    }

    /// <summary><c>using x = e</c>: <c>let x = e</c>, then the rest of the block, then <c>x.close()</c>, skipped when it is null.</summary>
    private void BindUsing(UsingStatementSyntax syntax, IReadOnlyList<SyntaxElement> items, int start, List<BoundStatement> bound)
    {
        TypeSymbol? annotated = syntax.Type is { } annotation ? BindType(annotation.Type) : null;
        BoundExpression value = annotated is { IsError: false } ? BindConverted(syntax.Value.Value, annotated) : BindValue(syntax.Value.Value, null);
        TypeSymbol type = annotated ?? value.Type.ForLocal;
        LocalSymbol local;
        switch (syntax.Binding)
        {
            case NameBindingSyntax name:
                local = new LocalSymbol(name.Name.ValueText, Source, name.Name.Span, type, isMutable: false);
                Declare(local, name.Name);
                break;
            case DiscardBindingSyntax:
                local = new LocalSymbol("<using>", Source, syntax.Binding.Span, type, isMutable: false);
                break;
            default:
                Error(Codes.NotSupportedYet, syntax.Binding, "using with a tuple");
                BindStatements(items, start, bound);
                return;
        }

        bound.Add(new BoundLocalDeclaration(syntax, local, value));
        BoundBlock rest = BindRest(syntax, items, start, out _);
        BoundStatement? close = type.IsError ? null : BindClose(syntax, local);
        if (close is null)
        {
            bound.Add(rest);
            return;
        }

        bound.Add(new BoundTry(syntax, rest, [], new BoundBlock(syntax, [close]), ExceptionClass));
    }

    /// <summary>The call of <c>close()</c> on the local, through its type, so a struct is not boxed; null after an error.</summary>
    private BoundStatement? BindClose(UsingStatementSyntax syntax, LocalSymbol local)
    {
        TypeSymbol type = local.Type;
        TypeSymbol plain = type.IsNullable ? type.NonNull : type;
        StructSymbol? closeable = _owner.Module.Closeable;
        StructSymbol? owner = plain.Parameter is { } parameter ? parameter.OwnerOf("close") : plain.Struct ?? plain.Class;
        if (owner is null || closeable is null || !owner.IsSubtypeOf(closeable))
        {
            Error(Codes.NotCloseable, syntax.Value.Value, type.Name);
            return null;
        }

        if (type.IsNullable && !type.IsReference)
        {
            Error(Codes.NotSupportedYet, syntax.Value.Value, "using with a nullable struct");
            return null;
        }

        List<FunctionSymbol> methods = [.. owner.Lookup("close").OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method && f.Parameters.Count == 0)];
        BoundExpression read = new BoundVariableExpression(syntax, local);
        if (type.IsNullable)
        {
            read = new BoundConversion(syntax, read, plain, isExplicit: false, null);
        }

        // close() may change the struct, which nothing uses after it.
        _closing = local;
        BoundExpression call = BindCall(syntax, "close", methods, Inputs([]), Constrained(read, "close"));
        _closing = null;
        BoundStatement statement = new BoundExpressionStatement(syntax, call);
        if (!type.IsNullable)
        {
            return statement;
        }

        var isSet = new BoundBinary(syntax, BinaryOperator.NotEqual, new BoundVariableExpression(syntax, local), new BoundLiteral(syntax, new ConstantValue(type, 0)), TypeSymbol.Bool, null);
        return new BoundIf(syntax, isSet, statement, null);
    }
}
