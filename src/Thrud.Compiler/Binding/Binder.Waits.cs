using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// The functions that wait, and what a <c>Coroutine&lt;R&gt;</c> has. A wait is a <c>Yield</c> without values, after an
/// intrinsic that says until when; alone, it is until the next frame.
/// </summary>
internal sealed partial class Binder
{
    // How a coroutine ended, as coroutine.outcome gives it.
    private const int NoOutcome = 0;
    private const int HasResult = 1;
    private const int WasCancelled = 3;

    private static readonly HashSet<string> s_waits =
        ["wait", "waitReal", "waitFrame", "waitFrames", "waitUntil", "waitWhile", "waitFor", "waitAll", "waitAny"];

    private static readonly HashSet<string> s_coroutineMembers = ["isRunning", "isFinished", "isCancelled", "result", "exception", "cancel", "bindTo"];

    /// <summary>A call of one of <see cref="s_waits"/>, when the module has nothing with that name.</summary>
    private BoundExpression BindWait(InvocationSyntax syntax, string name)
    {
        IReadOnlyList<ArgumentSyntax> arguments = syntax.Arguments.Arguments.Items;
        if (!CanWait(syntax, name))
        {
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        // Anything can run meanwhile.
        _codeCalls++;
        switch (name)
        {
            case "waitFrame" when arguments.Count == 0:
                return Block(syntax, [new BoundYield(syntax, null)], NoValue(syntax));
            case "waitFrames" when PlainArguments(arguments, 1):
                return WaitUntil(syntax, IntrinsicFunctions.WaitFrames, BindConverted((ExpressionSyntax)arguments[0].Value, TypeSymbol.I32));
            case "wait" or "waitReal" when PlainArguments(arguments, 1):
                return WaitUntil(syntax, name == "wait" ? IntrinsicFunctions.WaitTime : IntrinsicFunctions.WaitRealTime, BindConverted((ExpressionSyntax)arguments[0].Value, TypeSymbol.F64));
            case "waitUntil" or "waitWhile" when PlainArguments(arguments, 1):
                return BindWaitCondition(syntax, (ExpressionSyntax)arguments[0].Value, isUntil: name == "waitUntil");
            case "waitFor" when PlainArguments(arguments, 1) || (arguments.Count == 2 && PlainArguments([arguments[0]], 1) && arguments[1] is { Name.ValueText: "timeout", Modifier: null, Value: ExpressionSyntax }):
                return BindWaitFor(syntax, (ExpressionSyntax)arguments[0].Value, arguments.Count == 2 ? (ExpressionSyntax)arguments[1].Value : null);
            case "waitAll" or "waitAny" when arguments.Count > 0 && PlainArguments(arguments, arguments.Count):
                return BindWaitMany(syntax, name, arguments);
        }

        BindArgumentsForErrors(syntax.Arguments);
        Error(Codes.WaitArguments, syntax, name, name switch
        {
            "wait" or "waitReal" => "a number of seconds",
            "waitFrame" => "no arguments",
            "waitFrames" => "a number of frames",
            "waitUntil" or "waitWhile" => "a function that says whether to go on, a fn() -> bool",
            "waitFor" => "an event or a coroutine, and then, optionally, 'timeout: seconds'",
            _ => "one or more coroutines",
        });
        return new BoundErrorExpression(syntax);
    }

    private bool CanWait(SyntaxNode syntax, string name)
    {
        if (syntax == _started)
        {
            Error(Codes.StartNeedsCall, syntax);
            return false;
        }

        if (_function is not { IsCoroutine: true } function)
        {
            Error(Codes.WaitOutsideCoroutine, syntax, name);
            return false;
        }

        if (_cleanups > 0)
        {
            Error(Codes.WaitInCleanup, syntax, _cleanupWord!, $"call '{name}'");
            return false;
        }

        if (function.YieldType is not null)
        {
            Error(Codes.GeneratorCall, syntax, name, $"it waits, and a generator such as '{function.Name}' cannot");
            return false;
        }

        return true;
    }

    private BoundExpression WaitUntil(SyntaxNode syntax, FunctionSymbol request, BoundExpression value) =>
        value.Type.IsError ? value : Block(syntax, [Statement(CallOf(syntax, request, value)), new BoundYield(syntax, null)], NoValue(syntax));

    /// <summary><c>waitUntil(f)</c>: <c>let &lt;f&gt; = f; while !&lt;f&gt;() { waitFrame() }</c>.</summary>
    private BoundExpression BindWaitCondition(InvocationSyntax syntax, ExpressionSyntax written, bool isUntil)
    {
        BoundExpression function = BindConverted(written, _owner.Module.FunctionType([], [], TypeSymbol.Bool));
        if (function.Type.IsError)
        {
            return function;
        }

        var statements = new List<BoundStatement>();
        BoundExpression held = Steady(function) ? function : Held(statements, function, "<condition>");
        BoundExpression goesOn = new BoundValueCall(syntax, held.Type.Invoker, [], [], held);
        if (isUntil)
        {
            goesOn = new BoundUnary(syntax, UnaryOperator.LogicalNot, goesOn, null);
        }

        statements.Add(new BoundWhile(syntax, goesOn, new BoundBlock(syntax, [new BoundYield(syntax, null)]), new LabelSymbol("break", 0), new LabelSymbol("continue", 0)));
        return Block(syntax, statements, NoValue(syntax));
    }

    /// <summary><c>waitFor(x)</c> and <c>waitFor(x, timeout: s)</c>, of an event or a coroutine.</summary>
    private BoundExpression BindWaitFor(InvocationSyntax syntax, ExpressionSyntax written, ExpressionSyntax? timeout)
    {
        var statements = new List<BoundStatement>();
        if (EventTarget(written) is { } target)
        {
            return BindWaitForEvent(syntax, written, target.Symbol, target.Receiver, timeout);
        }

        BoundExpression value = BindValue(written, null);
        if (value.Type.NonNull.IsEvent)
        {
            return BindWaitForEvent(syntax, written, null, value, timeout);
        }

        value = AsCoroutine(written, value);
        BoundExpression? limit = timeout is null ? null : BindConverted(timeout, TypeSymbol.F64);
        if (value.Type.IsError || limit is { Type.IsError: true })
        {
            return new BoundErrorExpression(syntax);
        }

        BoundExpression coroutine = Steady(value) ? value : Held(statements, value, "<coroutine>");
        limit = limit is null || Steady(limit) ? limit : Held(statements, limit, "<timeout>");
        statements.Add(Statement(CallOf(syntax, IntrinsicFunctions.CoroutineAwait, coroutine)));
        statements.Add(WaitForEnds(syntax, all: false, limit));

        // Its result, or what it threw.
        TypeSymbol result = coroutine.Type.CoroutineResult!;
        var given = new List<BoundStatement> { Statement(CallOf(syntax, IntrinsicFunctions.CoroutineCheck, coroutine)) };
        BoundExpression? kept = result.IsVoid ? null : KeptValue(syntax, given, coroutine, result);
        if (limit is null)
        {
            statements.AddRange(given);
            return Block(syntax, statements, kept ?? NoValue(syntax));
        }

        return Block(syntax, statements, InTime(syntax, Outcome(syntax, coroutine, BinaryOperator.NotEqual, NoOutcome), given, kept));
    }

    /// <summary>
    /// <c>if coroutine.wait_ends(all) { [coroutine.wait_time(limit)]; Yield }</c>: what was given to <c>coroutine.await</c>
    /// may have ended already.
    /// </summary>
    private static BoundIf WaitForEnds(SyntaxNode syntax, bool all, BoundExpression? limit)
    {
        var wait = new List<BoundStatement>();
        if (limit is not null)
        {
            wait.Add(Statement(CallOf(syntax, IntrinsicFunctions.WaitTime, limit)));
        }

        wait.Add(new BoundYield(syntax, null));
        return new BoundIf(syntax, CallOf(syntax, IntrinsicFunctions.WaitEnds, new BoundLiteral(syntax, ConstantValue.Boolean(all))), new BoundBlock(syntax, wait), null);
    }

    /// <summary>What a wait with a limit gives: the value or null; without a value, whether it came in time.</summary>
    private BoundExpression InTime(SyntaxNode syntax, BoundExpression came, List<BoundStatement> given, BoundExpression? value)
    {
        MarkValueBranches();
        if (value is null)
        {
            return given.Count == 0 ? came
                : new BoundConditional(syntax, came, new BoundBlockExpression(syntax, given, True(syntax)), new BoundLiteral(syntax, ConstantValue.Boolean(false)), TypeSymbol.Bool);
        }

        TypeSymbol result = value.Type.Nullable;
        return new BoundConditional(syntax, came, new BoundBlockExpression(syntax, given, Convert(value, result, syntax, isExplicit: false)),
            Convert(new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Null, 0)), result, syntax, isExplicit: false), result);
    }

    /// <summary>A copy of the values that a coroutine keeps: its results, or what its event gave.</summary>
    private BoundExpression KeptValue(SyntaxNode syntax, List<BoundStatement> statements, BoundExpression coroutine, TypeSymbol type) =>
        Held(statements, new BoundYielded(syntax, type, CallOf(syntax, IntrinsicFunctions.CoroutineValues, coroutine)), "<value>");

    private static BoundExpression Outcome(SyntaxNode syntax, BoundExpression coroutine, BinaryOperator comparison, int outcome) =>
        new BoundBinary(syntax, comparison, CallOf(syntax, IntrinsicFunctions.CoroutineOutcome, coroutine), IntLiteral(syntax, outcome), TypeSymbol.Bool, null);

    /// <summary>
    /// Subscribes to the event a function that keeps its data in the coroutine and wakes it, waits, and always
    /// unsubscribes it.
    /// </summary>
    /// <param name="symbol">The event, or null for a value of an event type, which is then the receiver.</param>
    private BoundExpression BindWaitForEvent(InvocationSyntax syntax, ExpressionSyntax written, EventSymbol? symbol, BoundExpression? receiver, ExpressionSyntax? timeout)
    {
        BoundExpression? limit = timeout is null ? null : BindConverted(timeout, TypeSymbol.F64);
        TypeSymbol type = symbol?.Handler ?? receiver!.Type.NonNull.Signature!.Handler!;
        if (type.IsError || limit is { Type.IsError: true } || !CanReachEvent(written, symbol, receiver))
        {
            return new BoundErrorExpression(syntax);
        }

        var statements = new List<BoundStatement>();
        receiver = receiver is null || Steady(receiver) ? receiver : Held(statements, receiver, "<owner>");
        limit = limit is null || Steady(limit) ? limit : Held(statements, limit, "<timeout>");
        BoundExpression current = Held(statements, CallOf(syntax, IntrinsicFunctions.CoroutineCurrent), "<current>");
        var waker = new BoundAggregate(syntax, type, [new BoundFunctionPointer(syntax, _owner.WakerOf(type, syntax)), current], []);
        BoundExpression handler = Held(statements, waker, "<waker>");
        statements.Add(Statement(Subscription(syntax, symbol, receiver, handler, joins: true)));
        var wait = new BoundBlock(syntax,
        [
            Statement(limit is null ? CallOf(syntax, IntrinsicFunctions.WaitEvent) : CallOf(syntax, IntrinsicFunctions.WaitTime, limit)),
            new BoundYield(syntax, null),
        ]);
        var leave = new BoundBlock(syntax, [Statement(Subscription(syntax, symbol, receiver, handler, joins: false))]);
        statements.Add(new BoundTry(syntax, wait, [], leave, ExceptionClass));

        IReadOnlyList<TypeSymbol> parameters = type.Signature!.Parameters;
        var given = new List<BoundStatement>();
        BoundExpression? value = parameters.Count == 0 ? null
            : KeptValue(syntax, given, current, parameters.Count == 1 ? parameters[0] : _owner.Module.TupleType([.. parameters], symbol is null ? [.. receiver!.Type.Signature!.Names!] : NamesOf(symbol)));
        if (limit is null)
        {
            statements.AddRange(given);
            return Block(syntax, statements, value ?? NoValue(syntax));
        }

        var came = new BoundBinary(syntax, BinaryOperator.GreaterOrEqual, CallOf(syntax, IntrinsicFunctions.CoroutineWoken), IntLiteral(syntax, 0), TypeSymbol.Bool, null);
        return Block(syntax, statements, InTime(syntax, came, given, value));
    }

    /// <summary><c>waitAll(a, b)</c> and <c>waitAny(a, b)</c>.</summary>
    private BoundExpression BindWaitMany(InvocationSyntax syntax, string name, IReadOnlyList<ArgumentSyntax> arguments)
    {
        bool all = name == "waitAll";
        var statements = new List<BoundStatement>();
        var coroutines = new BoundExpression[arguments.Count];
        bool failed = false;
        for (int i = 0; i < coroutines.Length; i++)
        {
            BoundExpression value = BindCoroutine((ExpressionSyntax)arguments[i].Value);
            failed |= value.Type.IsError;
            coroutines[i] = failed || Steady(value) ? value : Held(statements, value, $"<c{i}>");
        }

        if (failed)
        {
            return new BoundErrorExpression(syntax);
        }

        statements.AddRange(coroutines.Select(c => Statement(CallOf(syntax, IntrinsicFunctions.CoroutineAwait, c))));
        statements.Add(WaitForEnds(syntax, all, limit: null));
        if (!all)
        {
            return Block(syntax, statements, CallOf(syntax, IntrinsicFunctions.CoroutineWoken));
        }

        statements.AddRange(coroutines.Select(c => Statement(CallOf(syntax, IntrinsicFunctions.CoroutineCheck, c))));
        return Block(syntax, statements, NoValue(syntax));
    }

    /// <summary>A <c>Coroutine&lt;R&gt;</c> to wait for.</summary>
    private BoundExpression BindCoroutine(ExpressionSyntax syntax) => AsCoroutine(syntax, BindValue(syntax, null));

    private BoundExpression AsCoroutine(ExpressionSyntax syntax, BoundExpression value)
    {
        if (value.Type.IsError || value.Type.IsCoroutine)
        {
            return value;
        }

        if (value.Type is { IsNullable: true, Underlying.IsCoroutine: true })
        {
            Error(Codes.MaybeNull, syntax, value.Type.Name);
        }
        else
        {
            Error(Codes.CannotWaitFor, syntax, value.Type.Name);
        }

        return new BoundErrorExpression(syntax);
    }

    // Coroutine<R>.

    private BoundExpression BindCoroutineProperty(SyntaxNode syntax, BoundExpression coroutine, string name, SyntaxToken nameToken)
    {
        TypeSymbol result = coroutine.Type.CoroutineResult!;
        switch (name)
        {
            case "isRunning":
                return Outcome(syntax, coroutine, BinaryOperator.Equal, NoOutcome);
            case "isFinished":
                return Outcome(syntax, coroutine, BinaryOperator.NotEqual, NoOutcome);
            case "isCancelled":
                return Outcome(syntax, coroutine, BinaryOperator.Equal, WasCancelled);
            case "exception":
                BoundExpression exception = CallOf(syntax, IntrinsicFunctions.CoroutineException, coroutine);
                return new BoundConversion(syntax, exception, ExceptionClass.Type.Nullable, isExplicit: false, null);
            case "result" when !result.IsVoid:
            {
                var statements = new List<BoundStatement>();
                BoundExpression held = Steady(coroutine) ? coroutine : Held(statements, coroutine, "<coroutine>");
                var given = new List<BoundStatement>();
                BoundExpression value = KeptValue(syntax, given, held, result);
                return Block(syntax, statements, InTime(syntax, Outcome(syntax, held, BinaryOperator.Equal, HasResult), given, value));
            }

            default:
                Error(Codes.NoMember, nameToken, coroutine.Type.Name, name);
                return new BoundErrorExpression(syntax);
        }
    }

    private BoundExpression BindCoroutineMethod(InvocationSyntax syntax, BoundExpression coroutine, MemberAccessSyntax member)
    {
        string name = member.Name.ValueText;
        if (name == "cancel" && syntax.Arguments.Arguments.Items.Count == 0)
        {
            if (!CanChangeThrough(coroutine, syntax, "'cancel' changes it"))
            {
                return new BoundErrorExpression(syntax);
            }

            // Its pending blocks run now.
            _codeCalls++;
            return CallOf(syntax, IntrinsicFunctions.CoroutineCancel, coroutine);
        }

        BindArgumentsForErrors(syntax.Arguments);
        if (name == "cancel")
        {
            Error(Codes.NoMatchingOverload, syntax, "Coroutine.cancel", "()");
        }
        else if (name == "bindTo")
        {
            // It takes an object of the host, and those come with the classes of the host.
            Error(Codes.NotSupportedYet, syntax, "Coroutine.bindTo");
        }
        else
        {
            Error(Codes.NoMember, member.Name, coroutine.Type.Name, name);
        }

        return new BoundErrorExpression(syntax);
    }
}
