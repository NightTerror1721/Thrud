using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>Coroutines: calls of a <c>co fn</c>, <c>start</c>, <c>yield</c>, and generators.</summary>
internal sealed partial class Binder
{
    /// <summary>The operand of the <c>start</c> being bound, until the call it names is found.</summary>
    private InvocationSyntax? _started;

    /// <summary>The state of a coroutine that has ended, as <c>coroutine.state</c> gives it.</summary>
    private const int FinishedState = 2;

    private const int MaxYieldedParts = 16;

    /// <summary><c>start f(x)</c>, and <c>start co () =&gt; { … }</c>, which calls the lambda.</summary>
    private BoundExpression BindStart(PrefixUnarySyntax syntax, TypeSymbol? target)
    {
        if (syntax.Operand is LambdaExpressionSyntax { CoKeyword: not null, Parameters: LambdaParameterListSyntax { Parameters.Items.Count: 0 } } lambda)
        {
            BoundExpression value = BindLambda(lambda, target: null);
            return value.Type.IsError ? value : Start(syntax, new BoundValueCall(syntax, value.Type.Invoker, [], [], value), yielded: null, direct: false);
        }

        if (Unparenthesize(syntax.Operand) is not InvocationSyntax call)
        {
            BindExpression(syntax.Operand, target: null, allowVoid: true);
            Error(Codes.StartNeedsCall, syntax.Operand);
            return new BoundErrorExpression(syntax);
        }

        InvocationSyntax? outer = _started;
        _started = call;
        BoundExpression started = BindExpression(call, target, allowVoid: true);
        bool found = _started is null;
        _started = outer;
        if (!found && !started.Type.IsError)
        {
            Error(Codes.StartNeedsCall, syntax.Operand);
            return new BoundErrorExpression(syntax);
        }

        return started;
    }

    /// <summary>
    /// A call of a <c>co fn</c>, whose arguments are bound: what <c>start</c> makes of it, or a call as any other
    /// from another <c>co fn</c> that can wait for it.
    /// </summary>
    private BoundExpression BindCoroutineCall(SyntaxNode syntax, BoundCall call, bool direct)
    {
        FunctionSymbol function = call.Function;
        TypeSymbol? yielded = function.YieldType;
        if (yielded is not null && call.Receiver is { } receiver)
        {
            // As a result: what a method reached from a read-only object is read-only for its caller.
            yielded = function.SeenThrough(yielded, receiver.Type);
        }

        if (_started is not null && ReferenceEquals(syntax, _started))
        {
            _started = null;
            return Start(syntax, call, yielded, direct);
        }

        if (_function is not { IsCoroutine: true } caller)
        {
            Error(Codes.CoroutineCalled, syntax, function.FunctionKind == FunctionKind.Value && syntax is InvocationSyntax { Target: var target } ? TextOf(target) : function.Name);
            return new BoundErrorExpression(syntax);
        }

        if (_cleanups > 0)
        {
            Error(Codes.WaitInCleanup, syntax, _cleanupWord!, $"call '{function.Name}', a co fn");
            return new BoundErrorExpression(syntax);
        }

        string? problem = (caller.YieldType, yielded) switch
        {
            (null, null) => null,
            (null, _) => $"it yields values, which '{caller.Name}' does not: go through them with 'for x in start {function.Name}(…)'",
            (_, null) => $"it may wait, and a generator such as '{caller.Name}' cannot",
            ({ IsError: true }, _) or (_, { IsError: true }) => null,
            var (own, given) when own.IsSameAs(caller.IsReadonly ? given.Released : given) => null,
            var (own, given) => $"it yields {given.Name}, and '{caller.Name}' yields {own.Name}",
        };
        if (problem is not null)
        {
            Error(Codes.GeneratorCall, syntax, function.Name, problem);
            return new BoundErrorExpression(syntax);
        }

        return call;
    }

    private BoundExpression Start(SyntaxNode syntax, BoundCall call, TypeSymbol? yielded, bool direct)
    {
        FunctionSymbol function = call.Function;
        TypeSymbol result = yielded ?? (call.Receiver is { } from ? function.SeenThrough(function.ReturnType, from.Type) : function.ReturnType);
        if (result.IsError || (yielded is null && RejectStackOnly(result, syntax)))
        {
            return new BoundErrorExpression(syntax);
        }

        if (direct && function.IsAbstract)
        {
            Error(Codes.SuperAbstract, syntax, function.Name, function.Owner!.Name);
            return new BoundErrorExpression(syntax);
        }

        if (!direct && function.NeedsDispatch && call.Receiver is { } receiver)
        {
            // Which method runs is found by a call, inside the coroutine.
            FunctionSymbol starter = _owner.StarterOf(function, syntax);
            call = new BoundCall(syntax, starter, [receiver, .. call.Arguments], call.EvaluationOrder.Count == 0 ? [] : [0, .. call.EvaluationOrder.Select(i => i + 1)]);
        }

        if (yielded is not null)
        {
            return new BoundStart(syntax, call, yielded.GeneratorOf);
        }

        // It runs until its first wait, and anything can happen in it.
        _codeCalls++;
        var statements = new List<BoundStatement>();
        BoundExpression coroutine = Held(statements, new BoundStart(syntax, call, result.CoroutineOf), "<coroutine>");
        statements.Add(Statement(CallOf(syntax, IntrinsicFunctions.CoroutineStart, coroutine)));
        return Block(syntax, statements, coroutine);
    }

    /// <summary><c>yield e</c>.</summary>
    private BoundStatement BindYield(JumpStatementSyntax syntax)
    {
        if (_function?.YieldType is not { } type)
        {
            Error(Codes.YieldOutsideGenerator, syntax.Keyword);
            BindValue(syntax.Value!, null);
            return new BoundBlock(syntax, []);
        }

        if (_cleanups > 0)
        {
            Error(Codes.WaitInCleanup, syntax.Keyword, _cleanupWord!, "yield");
        }

        if (type is { HasReferences: true, Slots: > MaxYieldedParts })
        {
            // Yield says with one bit which of its values are references.
            Error(Codes.NotSupportedYet, syntax.Value!, $"yielding a value of more than {MaxYieldedParts} parts with references");
        }

        // Whoever resumed it runs meanwhile.
        _codeCalls++;
        return new BoundYield(syntax, BindResult(syntax.Value!, type));
    }

    // Generators.

    /// <summary><c>next()</c> and <c>cancel()</c>.</summary>
    private BoundExpression BindGeneratorCall(InvocationSyntax syntax, BoundExpression generator, MemberAccessSyntax member, IReadOnlyList<ArgumentSyntax> arguments)
    {
        string name = member.Name.ValueText;
        if (name is not ("next" or "cancel"))
        {
            BindArgumentsForErrors(syntax.Arguments);
            if (s_laterListMembers.Contains(name))
            {
                Error(Codes.NotSupportedYet, syntax, $"Generator.{name}");
            }
            else
            {
                Error(Codes.NoMember, member.Name, generator.Type.Name, name);
            }

            return new BoundErrorExpression(syntax);
        }

        if (arguments.Count > 0)
        {
            BindArgumentsForErrors(syntax.Arguments);
            Error(Codes.NoMatchingOverload, syntax, $"Generator.{name}", "()");
            return new BoundErrorExpression(syntax);
        }

        if (!CanChangeThrough(generator, syntax, $"'{name}' changes it"))
        {
            return new BoundErrorExpression(syntax);
        }

        _codeCalls++;
        return name == "cancel" ? CallOf(syntax, IntrinsicFunctions.CoroutineCancel, generator) : BindNext(syntax, generator);
    }

    /// <summary>
    /// <c>g.next()</c>: <c>finished(g) || resume(g) ? null : { let &lt;value&gt; = what it gave; &lt;value&gt; }</c>.
    /// </summary>
    private BoundExpression BindNext(SyntaxNode syntax, BoundExpression generator)
    {
        TypeSymbol element = generator.Type.GeneratorElement!;
        TypeSymbol result = element.Nullable;
        var statements = new List<BoundStatement>();
        BoundExpression held = Steady(generator) ? generator : Held(statements, generator, "<generator>");
        var given = new List<BoundStatement>();
        BoundExpression value = Held(given, new BoundYielded(syntax, element), "<value>");
        MarkValueBranches();
        // The null last, so that a ?? after it can take its place.
        var next = new BoundConditional(syntax, GivesValue(syntax, held, isNew: false),
            new BoundBlockExpression(syntax, given, Convert(value, result, syntax, isExplicit: false)),
            Convert(new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Null, 0)), result, syntax, isExplicit: false), result);
        return Block(syntax, statements, next);
    }

    /// <summary>
    /// Runs a generator, and whether it gave a value. One that ended before gives no more: only one that nothing else
    /// reaches needs no test for that.
    /// </summary>
    private static BoundExpression GivesValue(SyntaxNode syntax, BoundExpression generator, bool isNew)
    {
        var resumed = new BoundUnary(syntax, UnaryOperator.LogicalNot, new BoundResume(syntax, generator), null);
        if (isNew)
        {
            return resumed;
        }

        var live = new BoundBinary(syntax, BinaryOperator.NotEqual, CallOf(syntax, IntrinsicFunctions.CoroutineState, generator), IntLiteral(syntax, FinishedState), TypeSymbol.Bool, null);
        return new BoundBinary(syntax, BinaryOperator.LogicalAnd, live, resumed, TypeSymbol.Bool, null);
    }

    /// <summary>
    /// <c>for x in generator</c>: each turn runs it until the next value, and leaving the loop in any other way cancels
    /// it, which runs its pending <c>finally</c> blocks.
    /// </summary>
    private BoundStatement BindForGenerator(ForStatementSyntax syntax, BoundExpression generator)
    {
        SyntaxNode at = syntax.Collection;
        if (syntax.RefKeyword is { } refKeyword)
        {
            Error(Codes.ForRefCollection, refKeyword, "a generator");
        }
        else
        {
            CanChangeThrough(generator, at, "going through it changes it");
        }

        var statements = new List<BoundStatement>();
        BoundExpression held = Held(statements, generator, "<generator>");
        TypeSymbol element = generator.Type.GeneratorElement!;

        Scope? saved = _scope;
        _scope = new Scope(_scope);
        LocalSymbol variable = ForVariable(syntax, element, byReference: false);
        ForgetAssignedIn(syntax);
        _codeCalls++;
        LoopContext loop = EnterLoop(syntax.Label);
        BoundStatement body = BindEmbedded(syntax.Body);
        LeaveLoop();
        _scope = saved;

        BoundExpression gives = GivesValue(at, held, isNew: generator is BoundStart);
        var each = new List<BoundStatement>();
        BoundExpression condition = gives;
        if (element.HasReferences)
        {
            // The value comes counted: it is taken before anything else can run, a jump back included.
            condition = True(at);
            each.Add(new BoundIf(at, new BoundUnary(at, UnaryOperator.LogicalNot, gives, null), new BoundGoto(at, loop.Break), null));
        }

        each.Add(new BoundLocalDeclaration(syntax.Binding, variable, new BoundYielded(syntax.Binding, element)));
        each.Add(body);
        var turns = new BoundWhile(syntax, condition, new BoundBlock(syntax.Body, each), loop.Break, loop.Continue);
        var cancel = new BoundBlock(at, [Statement(CallOf(at, IntrinsicFunctions.CoroutineCancel, held))]);
        statements.Add(new BoundTry(syntax, new BoundBlock(syntax, [turns]), [], cancel, ExceptionClass));
        return new BoundBlock(syntax, statements);
    }
}
