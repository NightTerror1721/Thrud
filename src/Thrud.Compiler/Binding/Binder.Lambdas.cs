using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Lambdas and what they capture. A lambda is a function of the module, bound by a binder of its own whose
/// names fall back on those of the code around it. A variable of the code around is captured: a <c>let</c>, a
/// parameter or <c>this</c> by copy, taken when the lambda is made; a <c>var</c> by sharing, so it lives in an
/// object that the function and its lambdas reach. Which <c>var</c>s are shared is known before their
/// declaration, from the names that the lambdas of the body use.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>The binder of the code around, for the binder of a lambda; null for others.</summary>
    private readonly Binder? _enclosing;

    /// <summary>The variables of the code around that the lambda used, by name or as <c>this</c>.</summary>
    private HashSet<VariableSymbol>? _outer;

    /// <summary>The slot of each variable the lambda captures, in its closure.</summary>
    private Dictionary<VariableSymbol, int>? _slots;

    /// <summary>The values that fill the slots, each in the code around.</summary>
    private List<BoundExpression>? _sources;

    /// <summary>The names in <c>[weak …]</c>, and <c>this</c>.</summary>
    private HashSet<string>? _weakNames;

    /// <summary>The names that lambdas in the body use: a <c>var</c> with one of them is shared.</summary>
    private HashSet<string>? _capturedNames;

    /// <summary>For a lambda whose result is deduced: whether a <c>return</c> has given it yet.</summary>
    private bool _deducing, _deduced;

    /// <summary>The lambdas made in this body, by the value that makes each, for the warning about cycles.</summary>
    private Dictionary<BoundExpression, FunctionSymbol>? _lambdaValues;

    private Binder(ModuleBinder owner, FunctionSymbol lambda, Binder enclosing)
    {
        _owner = owner;
        _function = lambda;
        _struct = enclosing._struct;
        _enclosing = enclosing;
        GenericAround = enclosing.GenericAround;
        _checked = enclosing._checked;
    }

    /// <summary>Whether a variable is of the code around a lambda: one it captures.</summary>
    private bool IsOuter(VariableSymbol variable) =>
        _enclosing is not null && (_outer?.Contains(variable) == true || variable == This);

    // The names lambdas use.

    /// <summary>
    /// The names used inside the lambdas of a body, at any depth. Only a file that has lambdas is searched;
    /// for one without, the set is null and no <c>var</c> is shared.
    /// </summary>
    private HashSet<string>? CapturedNames(SyntaxNode? body)
    {
        if (body is null || !_owner.Names.Tree.Root.HasLambdas)
        {
            return null;
        }

        HashSet<string>? names = null;
        FindLambdas(body, ref names);
        return names;

        static void FindLambdas(SyntaxNode node, ref HashSet<string>? names)
        {
            foreach (SyntaxElement? child in node.Slots)
            {
                if (child is LambdaExpressionSyntax lambda)
                {
                    names ??= new HashSet<string>(StringComparer.Ordinal);
                    AddNames(lambda.Body, names);
                }
                else if (child is SyntaxNode inner)
                {
                    FindLambdas(inner, ref names);
                }
            }
        }

        static void AddNames(SyntaxNode node, HashSet<string> names)
        {
            if (node is NameExpressionSyntax name)
            {
                names.Add(name.Name.ValueText);
                return;
            }

            foreach (SyntaxElement? child in node.Slots)
            {
                if (child is SyntaxNode inner)
                {
                    AddNames(inner, names);
                }
            }
        }
    }

    /// <summary>Whether a <c>var</c> local with this name must live in an object that lambdas share.</summary>
    private bool IsShared(string name) => _capturedNames is not null && _capturedNames.Contains(name);

    /// <summary>
    /// <c>var x = value</c> where a lambda uses <c>x</c>: the object it lives in, made where it is declared,
    /// so that each run of a loop body gets its own, and its value stored there.
    /// </summary>
    private BoundStatement DeclareShared(VariableDeclarationSyntax syntax, LocalSymbol local, BoundExpression? initializer)
    {
        StructSymbol box = _owner.Module.BoxOf(local.Type);
        var holder = new LocalSymbol($"<{local.Name}>", Source, local.Location, box.Type, isMutable: false);
        local.Box = holder;
        var statements = new List<BoundStatement>(2)
        {
            new BoundLocalDeclaration(syntax, holder, new BoundCall(syntax, box.ListConstructor!, [], [])),
        };
        if (initializer is not null)
        {
            statements.Add(Statement(new BoundAssignment(syntax, BoxValue(syntax, new BoundVariableExpression(syntax, holder)), initializer)));
        }

        return new BoundBlock(syntax, statements);
    }

    /// <summary>The value of a shared <c>var</c>, in the object it lives in.</summary>
    private static BoundFieldAccess BoxValue(SyntaxNode syntax, BoundExpression box)
    {
        FieldSymbol value = box.Type.Class!.Fields[0];
        return new BoundFieldAccess(syntax, box, value.Member, value, value.Name);
    }

    // Reads and assignments of captured variables.

    /// <summary>A variable of the code around, read inside the lambda: its slot, or the value of the shared var it holds.</summary>
    private BoundExpression CaptureRead(SyntaxNode syntax, VariableSymbol variable)
    {
        int slot = SlotOf(syntax, variable);
        if (slot < 0)
        {
            return new BoundErrorExpression(syntax);
        }

        CaptureSlot captured = _function!.Closure!.Slots[slot];
        var read = new BoundCapture(syntax, _function, slot, captured.Type);
        return captured.IsBox ? BoxValue(syntax, read) : read;
    }

    /// <summary>The place a captured variable is assigned in the lambda: only a shared <c>var</c> can be.</summary>
    private BoundExpression? CapturePlace(SyntaxNode syntax, VariableSymbol variable)
    {
        if (variable is not LocalSymbol { Box: not null })
        {
            Error(Codes.AssignCaptured, syntax, variable.Name);
            return null;
        }

        BoundExpression read = CaptureRead(syntax, variable);
        return read.Type.IsError ? null : read;
    }

    /// <summary>
    /// What a lambda captures for a variable of the code around, in that code: the value, as it reads there,
    /// narrowed if it is; or the object a shared <c>var</c> lives in.
    /// </summary>
    private BoundExpression CaptureSource(SyntaxNode syntax, VariableSymbol variable)
    {
        if (IsOuter(variable))
        {
            int slot = SlotOf(syntax, variable);
            return slot < 0 ? new BoundErrorExpression(syntax) : new BoundCapture(syntax, _function!, slot, _function!.Closure!.Slots[slot].Type);
        }

        if (variable is LocalSymbol { Box: { } box })
        {
            return new BoundVariableExpression(syntax, box);
        }

        return variable == This ? new BoundVariableExpression(syntax, variable) : ReadVariable(syntax, variable);
    }

    /// <summary>The slot of a variable the lambda captures, made at its first use; -1 after an error.</summary>
    private int SlotOf(SyntaxNode syntax, VariableSymbol variable)
    {
        _slots ??= [];
        if (_slots.TryGetValue(variable, out int known))
        {
            return known;
        }

        string? why = variable switch
        {
            ParameterSymbol { IsByReference: true } or LocalSymbol { IsByReference: true } => "it points to a value that the lambda could outlive",
            _ when variable.Type.IsStackOnly => $"a {variable.Type.Name} cannot leave the stack",
            _ when variable == This && !variable.Type.IsReference && RootFunction is { } root && (root.ChangesThis || root.FunctionKind == FunctionKind.Constructor)
                => "it is a struct that the method can change, so the lambda would keep a stale copy; make the method readonly",
            _ => null,
        };
        if (why is not null)
        {
            Error(Codes.CannotCapture, syntax, variable == This ? "this" : variable.Name, why);
            _slots.Add(variable, -1);
            return -1;
        }

        if (variable.IsMutable && variable is not LocalSymbol { Box: not null })
        {
            Error(Codes.NotSupportedYet, syntax, $"capturing '{variable.Name}', a var that is not declared alone with var");
            _slots.Add(variable, -1);
            return -1;
        }

        string name = variable == This ? "this" : variable.Name;
        bool weak = _weakNames?.Contains(name) == true;
        BoundExpression source = _enclosing!.CaptureSource(syntax, variable);
        TypeSymbol type = source.Type;
        if (weak)
        {
            if (variable is LocalSymbol { Box: not null })
            {
                Error(Codes.CannotCapture, syntax, name, "a var is shared with the lambda, so it cannot be weak");
                _slots.Add(variable, -1);
                return -1;
            }

            type = type.IsReference && !type.IsNullable ? type.Nullable : type;
            if (!_owner.CanBeWeak(type, syntax, name))
            {
                _slots.Add(variable, -1);
                return -1;
            }

            source = Convert(source, type, syntax, isExplicit: false);
        }

        Closure closure = _function!.Closure ??= new Closure();
        int slot = closure.Slots.Count;
        closure.Slots.Add(new CaptureSlot(variable, type, isBox: variable is LocalSymbol { Box: not null }, weak));
        (_sources ??= []).Add(source);
        _slots.Add(variable, slot);
        return slot;
    }

    /// <summary>The function whose body the outermost binder binds: the one whose this a lambda can capture.</summary>
    private FunctionSymbol? RootFunction => _enclosing is { } enclosing ? enclosing.RootFunction : _function;

    /// <summary>
    /// <c>this</c>, read where it is used: inside a lambda, captured. With <c>[weak this]</c> it can be null,
    /// so a member named alone, which reads it unchecked, is refused.
    /// </summary>
    private BoundExpression ThisRead(SyntaxNode syntax, VariableSymbol self, bool implicitUse = false)
    {
        if (Contract is { } contract)
        {
            return ThisThrough(contract, syntax, self, isReceiver: implicitUse);
        }

        if (_enclosing is null)
        {
            return new BoundVariableExpression(syntax, self);
        }

        BoundExpression read = CaptureRead(syntax, self);
        if (implicitUse && read.Type.IsNullable)
        {
            Error(Codes.MaybeNull, syntax, "weak this");
            return new BoundErrorExpression(syntax);
        }

        return read;
    }

    // Lambdas.

    /// <summary>
    /// <c>(a, b) =&gt; a + b</c>: a function of the module, and the value that names it with what it captures.
    /// The parameters' types come from those written or from the function type expected; the result is that of
    /// the type expected, or deduced from the body.
    /// </summary>
    private BoundExpression BindLambda(LambdaExpressionSyntax syntax, TypeSymbol? target, TypeSymbol?[]? givenParameters = null)
    {
        FunctionSignature? expected = target?.NonNull is { IsFunction: true, IsEvent: false } function ? function.Signature : null;
        IReadOnlyList<LambdaParameterSyntax> parameters = syntax.Parameters is LambdaParameterListSyntax list ? list.Parameters.Items : [(LambdaParameterSyntax)syntax.Parameters];
        int expectedCount = expected?.Parameters.Count ?? givenParameters?.Length ?? parameters.Count;
        if (expectedCount != parameters.Count)
        {
            Error(Codes.LambdaParameterCount, syntax.Parameters, parameters.Count, target?.Name ?? "the function", expectedCount);
            return new BoundErrorExpression(syntax);
        }

        ModuleSymbol module = _owner.Module;
        int number = ++module.LambdaCount;
        var lambda = new FunctionSymbol($"<lambda {number}>", Source, syntax.Arrow.Span, null, isPublic: false)
        {
            FunctionKind = FunctionKind.Function,
            IsLambda = true,
            IsCoroutine = syntax.CoKeyword is not null,
            ExportName = $"{RootFunction?.ExportName ?? "<init>"}.<lambda {number}>",
        };
        var symbols = new ParameterSymbol[parameters.Count];
        bool failed = false;
        for (int i = 0; i < parameters.Count; i++)
        {
            LambdaParameterSyntax parameter = parameters[i];
            RefKind kind = parameter.Modifier?.Kind switch
            {
                SyntaxKind.RefKeyword => RefKind.Ref,
                SyntaxKind.InKeyword => RefKind.In,
                SyntaxKind.OutKeyword => RefKind.Out,
                _ => RefKind.None,
            };
            TypeSymbol? type = parameter.Type is { } annotation ? BindValueType(annotation.Type, allowStackOnly: kind == RefKind.None)
                : expected?.Parameters[i] ?? givenParameters?[i];
            if (type is null)
            {
                Error(Codes.LambdaNeedsTypes, parameter.Name, parameter.Name.ValueText);
                type = TypeSymbol.Error;
            }

            failed |= type.IsError || (lambda.IsCoroutine && !CanGoToCoroutine(parameter, $"co {TextOf(syntax.Parameters)}", parameter.Name.ValueText, kind != RefKind.None, type));
            symbols[i] = new ParameterSymbol(parameter.Name.ValueText, Source, parameter.Name.Span, type, i, kind);
        }

        lambda.Parameters = symbols;
        if (failed)
        {
            return new BoundErrorExpression(syntax);
        }

        _owner.AddLambdaFunction(lambda);
        var binder = new Binder(_owner, lambda, this);
        BoundBlock body = binder.BindLambdaBody(syntax, expected?.Result);
        _owner.AddLambda(lambda, body);

        TypeSymbol valueType = module.FunctionType([.. symbols.Select(p => p.Type)], [.. symbols.Select(p => p.RefKind)], lambda.ReturnType, lambda.IsCoroutine ? FunctionSort.Coroutine : FunctionSort.Function);
        BoundExpression value = MakeClosure(syntax, lambda, valueType, binder._sources);
        if (lambda.Closure is { } closure && closure.Slots.Exists(s => s.Variable == This && !s.IsWeak && s.Type.IsReference))
        {
            (_lambdaValues ??= []).Add(value, lambda);
        }

        return value;
    }

    /// <summary>
    /// The value of a lambda or a bound method: its function and its environment. The environment is null when
    /// it captures nothing, the captured reference itself when that is all it captures, and otherwise a new object
    /// with a field for each value.
    /// </summary>
    private BoundExpression MakeClosure(SyntaxNode syntax, FunctionSymbol function, TypeSymbol type, List<BoundExpression>? sources)
    {
        var pointer = new BoundFunctionPointer(syntax, function);
        if (function.Closure is not { } closure)
        {
            return new BoundAggregate(syntax, type, [pointer, new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Environment, 0))], []);
        }

        if (closure.IsDirect)
        {
            return new BoundAggregate(syntax, type, [pointer, new BoundConversion(syntax, sources![0], TypeSymbol.Environment, isExplicit: false, null)], []);
        }

        if (closure.Class is { } made0)
        {
            // Made already: the function of a method taken as a value, which every value of it shares.
            return EnvironmentObject(syntax, made0, closure, type, pointer, sources!);
        }

        StructSymbol environment = _owner.Module.ClosureClass(closure.Slots);
        closure.Class = environment;
        for (int i = 0; i < closure.Slots.Count; i++)
        {
            closure.Slots[i].Field = environment.Fields[i];
        }

        return EnvironmentObject(syntax, environment, closure, type, pointer, sources!);
    }

    /// <summary>A new environment, its fields stored, and the value that holds it.</summary>
    private BoundExpression EnvironmentObject(SyntaxNode syntax, StructSymbol environment, Closure closure, TypeSymbol type, BoundFunctionPointer pointer, List<BoundExpression> sources)
    {
        var statements = new List<BoundStatement>(closure.Slots.Count + 1);
        BoundExpression made = Held(statements, new BoundCall(syntax, environment.ListConstructor!, [], []), "<closure>");
        for (int i = 0; i < closure.Slots.Count; i++)
        {
            FieldSymbol field = environment.Fields[i];
            statements.Add(Statement(new BoundAssignment(syntax, new BoundFieldAccess(syntax, made, field.Member, field, field.Name), sources[i])));
        }

        return Block(syntax, statements, new BoundAggregate(syntax, type, [pointer, new BoundConversion(syntax, made, TypeSymbol.Environment, isExplicit: false, null)], []));
    }

    /// <summary>The function type that every overload with a parameter at this position has there; null when they differ.</summary>
    private static TypeSymbol? SameParameterType(IReadOnlyList<Symbol> candidates, int position)
    {
        TypeSymbol? found = null;
        foreach (Symbol candidate in candidates)
        {
            if (candidate is FunctionSymbol function && position < function.Parameters.Count)
            {
                TypeSymbol type = function.Parameters[position].Type;
                if (!type.IsFunctionValue || (found is not null && !found.IsSameAs(type)))
                {
                    return null;
                }

                found = type;
            }
        }

        return found;
    }

    /// <summary>
    /// <c>unit.damage</c> as a value: the method with its object. The value calls a function made once per
    /// method, whose environment is the object itself, so taking it allocates nothing. A readonly method of a
    /// struct keeps a copy of the struct; one that can change it cannot be taken.
    /// </summary>
    private BoundExpression BindMethodValue(SyntaxNode syntax, BoundExpression receiver, string name, IReadOnlyList<Symbol> overloads, TypeSymbol? target)
    {
        _memberTarget = null;
        if (ChooseFunction(syntax, name, overloads, target) is not { } method)
        {
            return new BoundErrorExpression(syntax);
        }

        if (method.Owner is { IsExtension: true } extension)
        {
            receiver = AsExtended(receiver, extension, syntax);
        }
        else if (ValueBehind(receiver) is { } value)
        {
            // A struct in generic code: the method of the struct, with a copy of it.
            if (_owner.ImplementationOf(value.Type.Struct!, method) is not { } own)
            {
                return new BoundErrorExpression(syntax);
            }

            (method, receiver) = (own, value);
        }

        if (!method.IsReadonly && !CanChangeThrough(receiver, syntax, $"'{name}' may change it"))
        {
            return new BoundErrorExpression(syntax);
        }

        if (method.ChangesThis)
        {
            Error(Codes.CannotCapture, syntax, name, "the method can change the struct, so the value would keep a stale copy; make the method readonly");
            return new BoundErrorExpression(syntax);
        }

        if (method.Parameters.Any(p => p.RefKind != RefKind.None))
        {
            Error(Codes.NotSupportedYet, syntax, "methods with ref, in or out parameters as values");
            return new BoundErrorExpression(syntax);
        }

        NeedsActualContract(method);
        FunctionSymbol thunk = _owner.ThunkOf(method, syntax);
        Closure closure = thunk.Closure!;
        TypeSymbol type = FunctionTypeOf(method);
        if (receiver.Type.IsView)
        {
            // A readonly method, whose results are as writable as the value.
            TypeSymbol result = method.SeenThrough(method.ReturnType, receiver.Type).Named;
            type = result == method.ReturnType ? type : _owner.Module.FunctionType([.. type.Signature!.Parameters], [.. type.Signature.Kinds], result, type.Signature.Sort);
            receiver = new BoundConversion(syntax, receiver, receiver.Type.Writable, isExplicit: false, null);
        }

        BoundExpression self = Convert(receiver, closure.Slots[0].Type, syntax, isExplicit: false);
        return MakeClosure(syntax, thunk, type, [self]);
    }

    /// <summary>The body of a lambda, in the binder made for it: an expression, a statement or a block.</summary>
    private BoundBlock BindLambdaBody(LambdaExpressionSyntax syntax, TypeSymbol? result)
    {
        FunctionSymbol lambda = _function!;
        _scope = new Scope(null);
        foreach (ParameterSymbol parameter in lambda.Parameters)
        {
            if (parameter.Name != "_" && !_scope.TryAdd(parameter))
            {
                Error(Codes.DuplicateParameter, syntax.Parameters, parameter.Name);
            }
        }

        if (syntax.Captures is { } captures)
        {
            _weakNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (LambdaCaptureSyntax capture in captures.Captures.Items)
            {
                _weakNames.Add(capture.Name.Kind == SyntaxKind.ThisKeyword ? "this" : capture.Name.ValueText);
            }
        }

        // The names that the lambdas of the code around use include those of the lambdas in this one.
        _capturedNames = _enclosing!._capturedNames;
        lambda.ReturnType = result ?? TypeSymbol.Void;
        BoundBlock body;
        if (syntax.Body is ExpressionStatementSyntax { Expression: var expression })
        {
            BoundStatement statement;
            if (result is { IsVoid: false })
            {
                statement = new BoundReturn(syntax.Body, CheckSpanReturn(BindConverted(expression, result)));
            }
            else
            {
                BoundExpression value = BindExpression(expression, target: null, allowVoid: true);
                if (result is null && !value.Type.IsVoid)
                {
                    lambda.ReturnType = DeducedType(value, expression);
                    statement = new BoundReturn(syntax.Body, CheckSpanReturn(value));
                }
                else
                {
                    statement = new BoundExpressionStatement(syntax.Body, value);
                }
            }

            body = new BoundBlock(syntax.Body, [statement]);
        }
        else
        {
            _deducing = result is null;
            body = syntax.Body is BlockSyntax block ? BindBlock(block, newScope: false) : new BoundBlock(syntax.Body, [BindStatement((StatementSyntax)syntax.Body)]);
        }

        if (_weakNames is not null)
        {
            foreach (LambdaCaptureSyntax capture in syntax.Captures!.Captures.Items)
            {
                string name = capture.Name.Kind == SyntaxKind.ThisKeyword ? "this" : capture.Name.ValueText;
                if (lambda.Closure?.Slots.Exists(s => (s.Variable == This ? "this" : s.Variable.Name) == name) != true)
                {
                    // [weak x] for a name the body does not use, or that is not a variable of the code around.
                    Error(Codes.CannotCapture, capture.Name, name, "the lambda does not use it as a variable of the code around");
                }
            }
        }

        return WithParameterCopies(body);
    }

    /// <summary>The result of a lambda, from the value it gives: null has no type of its own.</summary>
    private TypeSymbol DeducedType(BoundExpression value, SyntaxNode at)
    {
        if (value.Type.Special == SpecialType.Null)
        {
            Error(Codes.NullNeedsType, at, "the result");
            return TypeSymbol.Error;
        }

        return value.Type.Named;
    }

    /// <summary>
    /// <c>return</c> in a lambda whose result is deduced: the first gives the type, and the others are
    /// converted to it. Null when the result is known already.
    /// </summary>
    private BoundStatement? BindDeducedReturn(JumpStatementSyntax syntax)
    {
        if (!_deducing || _deduced)
        {
            return null;
        }

        _deduced = true;
        if (syntax.Value is null)
        {
            _function!.ReturnType = TypeSymbol.Void;
            return new BoundReturn(syntax, null);
        }

        BoundExpression value = BindExpression(syntax.Value, target: null, allowVoid: true);
        if (value.Type.IsVoid)
        {
            Error(Codes.ExpressionHasNoValue, syntax.Value);
            return new BoundReturn(syntax, null);
        }

        _function!.ReturnType = DeducedType(value, syntax.Value);
        return new BoundReturn(syntax, CheckSpanReturn(value));
    }

    /// <summary>
    /// <c>this.handler = () =&gt; refresh()</c>: the lambda keeps <c>this</c>, and <c>this</c> keeps the lambda,
    /// a cycle that counting never frees.
    /// </summary>
    private void WarnIfCycle(BoundExpression target, BoundExpression value)
    {
        if (_lambdaValues is null)
        {
            return;
        }

        while (value is BoundConversion conversion)
        {
            value = conversion.Operand;
        }

        if (_lambdaValues.ContainsKey(value) && target is BoundFieldAccess { Receiver: var receiver } && IsThis(receiver))
        {
            Error(Codes.ClosureCycle, value.Syntax);
        }

        bool IsThis(BoundExpression receiver) =>
            receiver is BoundVariableExpression { Variable: var variable } && variable == This
            || receiver is BoundCapture capture && capture.Lambda.Closure!.Slots[capture.Slot].Variable == This;
    }
}
