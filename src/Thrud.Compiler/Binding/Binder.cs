using System.Text;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Binds the body of one function, or one initializer of a global or constant: resolves names, checks types,
/// makes every conversion explicit and folds constants.
/// </summary>
internal sealed partial class Binder
{
    private readonly ModuleBinder _owner;
    private readonly FunctionSymbol? _function;
    private StructSymbol? _struct;
    private List<LoopContext> Loops => field ??= [];
    private Scope? _scope;

    /// <summary>Whether the code being bound is written inside <c>checked</c>.</summary>
    private bool _checked;

    /// <param name="structure">The struct whose members are visible by name: that of the function, or of a field's initial value.</param>
    public Binder(ModuleBinder owner, FunctionSymbol? function, StructSymbol? structure = null)
    {
        _owner = owner;
        _function = function;
        _struct = structure ?? function?.Owner;
        GenericAround = function is null ? structure?.Generic?.Context : function.Generic is null ? null : function;
    }

    /// <summary>Makes a binder of signatures ready for another function: there is one signature for each function, and a binder is large.</summary>
    internal void TurnTo(FunctionSymbol function)
    {
        _struct = function.Owner;
        GenericAround = function.Generic is null ? null : function;
        _rejected = null;
    }

    /// <summary><c>this</c> where there is one: the receiver of a method, or the value a constructor builds.</summary>
    private VariableSymbol? This => _enclosing is { } enclosing ? enclosing.This : (VariableSymbol?)_function?.This ?? _function?.ConstructorThis;

    private SourceText Source => _owner.Source;

    private void Error(DiagnosticDescriptor descriptor, SyntaxElement where, params object[] arguments) =>
        _owner.Diagnostics.Add(descriptor, Source, where.Span, arguments);

    /// <summary>A name for a construct, in messages about what is not supported yet: "match statement".</summary>
    public static string Describe(SyntaxKind kind)
    {
        string name = kind.ToString();
        var text = new StringBuilder();
        foreach (char c in name)
        {
            if (char.IsUpper(c) && text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(char.ToLowerInvariant(c));
        }

        return text.ToString().Replace(" expression", "", StringComparison.Ordinal) switch
        {
            "" => name,
            string s => s,
        };
    }

    // Types.

    /// <summary>
    /// A type written for a value: a parameter, a variable, a constant. A span only where
    /// <paramref name="allowStackOnly"/> says so: for locals and parameters.
    /// </summary>
    public TypeSymbol BindValueType(TypeSyntax syntax, bool allowStackOnly = false)
    {
        TypeSymbol type = BindType(syntax);
        if (!type.HasValue && !type.IsError)
        {
            Error(Codes.TypeNotValid, syntax, type.Name);
            return TypeSymbol.Error;
        }

        if (!allowStackOnly && RejectStackOnly(type, syntax))
        {
            return TypeSymbol.Error;
        }

        return type;
    }

    public TypeSymbol BindReturnType(TypeSyntax syntax) => BindType(syntax);

    private TypeSymbol BindType(TypeSyntax syntax)
    {
        if (syntax is NamedTypeSyntax { Path.Names: [{ ValueText: "Span" }], TypeArguments.Arguments.Items: [TypeSyntax spanElement] } && Lookup("Span") is null)
        {
            TypeSymbol element = BindValueType(spanElement);
            return element.IsError ? element : element.SpanOf;
        }

        if (syntax is NamedTypeSyntax { Path.Names: [{ ValueText: "List" }], TypeArguments.Arguments.Items: [TypeSyntax itemSyntax] } && Lookup("List") is null)
        {
            TypeSymbol item = BindValueType(itemSyntax);
            return item.IsError ? item : item.ListOf;
        }

        if (syntax is NamedTypeSyntax { Path.Names: [{ ValueText: "Generator" }], TypeArguments.Arguments.Items: [TypeSyntax givenSyntax] } && Lookup("Generator") is null)
        {
            TypeSymbol given = BindValueType(givenSyntax);
            return given.IsError ? given : given.GeneratorOf;
        }

        if (syntax is NamedTypeSyntax { Path.Names: [{ ValueText: "Coroutine" }], TypeArguments.Arguments.Items: [TypeSyntax resultSyntax] } && Lookup("Coroutine") is null)
        {
            // void too: one that gives nothing.
            TypeSymbol result = resultSyntax is NamedTypeSyntax { TypeArguments: null, Path.Names: [{ ValueText: "void" }] } ? TypeSymbol.Void : BindValueType(resultSyntax);
            return result.IsError ? result : result.CoroutineOf;
        }

        if (syntax is NamedTypeSyntax { TypeArguments: not null } generic && BindMapType(generic) is { } collection)
        {
            return collection;
        }

        if (syntax is NamedTypeSyntax { TypeArguments: { } written, Path.Names: [{ IsMissing: false } genericName] })
        {
            return BindGenericType(syntax, genericName, written);
        }

        if (syntax is NamedTypeSyntax { TypeArguments: null } named && named.Path.Names.Count == 1)
        {
            SyntaxToken name = named.Path.Names[0];
            if (name.IsMissing)
            {
                return TypeSymbol.Error;
            }

            if (TypeSymbol.FromName(name.ValueText) is { } type)
            {
                return type;
            }

            switch (Lookup(name.ValueText))
            {
                case StructSymbol { Generic: { } generics } structure:
                    Error(Codes.TypeArgumentCount, name, structure.Name, generics.Parameters.Length, 0);
                    break;
                case StructSymbol structure:
                    NoteUse(structure, name);
                    return structure.Type;
                case TypeParameterSymbol parameter:
                    return TypeOf(parameter);
                case null:
                    Error(Codes.NotSupportedYet, name, $"the type '{name.ValueText}'");
                    break;
                default:
                    Error(Codes.NotAType, name, name.ValueText);
                    break;
            }

            return TypeSymbol.Error;
        }

        if (syntax is NamedTypeSyntax inModule && inModule.Path.Names.Count > 1)
        {
            return BindTypeInModule(inModule);
        }

        if (syntax is TupleTypeSyntax tuple)
        {
            return BindTupleType(tuple);
        }

        if (syntax is NullableTypeSyntax nullable)
        {
            TypeSymbol underlying = BindValueType(nullable.Type);
            if (underlying.IsError)
            {
                return underlying;
            }

            if (underlying.IsNullable)
            {
                // T? where T is int? is int?.
                if (!IsInstance)
                {
                    Error(Codes.NullableOfNullable, syntax, underlying.Name);
                }

                return underlying;
            }

            return underlying.Nullable;
        }

        if (syntax is ParenthesizedTypeSyntax parenthesized)
        {
            return BindType(parenthesized.Type);
        }

        if (syntax is FunctionTypeSyntax function)
        {
            return BindFunctionType(function);
        }

        if (syntax is EventTypeSyntax eventType)
        {
            return BindEventType(eventType);
        }

        if (syntax is ArrayTypeSyntax { Length: null } array)
        {
            TypeSymbol element = BindValueType(array.ElementType);
            return element.IsError ? element : element.ArrayOf;
        }

        if (syntax is ArrayTypeSyntax { Length: { } lengthSyntax } fixedArray)
        {
            return BindFixedArrayType(fixedArray, lengthSyntax);
        }

        if (syntax is ModifiedTypeSyntax { Modifier.Kind: SyntaxKind.ReadonlyKeyword } view)
        {
            return BindType(view.Type).AsWritten;
        }

        if (syntax is ModifiedTypeSyntax { Modifier.Kind: SyntaxKind.ConstKeyword } constant)
        {
            return BindType(constant.Type).AsWrittenConst;
        }

        Error(Codes.NotSupportedYet, syntax, Describe(syntax.Kind));
        return TypeSymbol.Error;
    }

    /// <summary>
    /// <c>[co] fn(int, ref Vec2) -&gt; bool</c>: the parameters, each with how it is passed, and the result. Names do
    /// not belong to the type.
    /// </summary>
    private TypeSymbol BindFunctionType(FunctionTypeSyntax syntax)
    {
        IReadOnlyList<TupleTypeElementSyntax> parameters = syntax.Parameters.Items;
        var types = new TypeSymbol[parameters.Count];
        var kinds = new RefKind[parameters.Count];
        bool failed = false;
        for (int i = 0; i < parameters.Count; i++)
        {
            TypeSyntax type = parameters[i].Type;
            if (type is ModifiedTypeSyntax { Modifier.Kind: SyntaxKind.RefKeyword or SyntaxKind.InKeyword or SyntaxKind.OutKeyword } modified)
            {
                kinds[i] = modified.Modifier.Kind switch
                {
                    SyntaxKind.RefKeyword => RefKind.Ref,
                    SyntaxKind.InKeyword => RefKind.In,
                    _ => RefKind.Out,
                };
                type = modified.Type;
            }

            types[i] = BindValueType(type, allowStackOnly: kinds[i] == RefKind.None);
            failed |= types[i].IsError
                || (syntax.CoKeyword is not null && !CanGoToCoroutine(parameters[i], TextOf(syntax), parameters[i].Name?.ValueText ?? types[i].Name, kinds[i] != RefKind.None, types[i]));
        }

        TypeSymbol result = syntax.ReturnType is { } returned ? BindReturnType(returned.Type) : TypeSymbol.Void;
        if (result.IsStackOnly)
        {
            Error(Codes.NotSupportedYet, syntax.ReturnType!.Type, $"function types that return {result.Name}");
            return TypeSymbol.Error;
        }

        return failed || result.IsError ? TypeSymbol.Error
            : _owner.Module.FunctionType(types, kinds, result, syntax.CoKeyword is null ? FunctionSort.Function : FunctionSort.Coroutine);
    }

    /// <summary><c>event(amount: int, Creature?)</c>. The names are for what waiting for one gives.</summary>
    private TypeSymbol BindEventType(EventTypeSyntax syntax)
    {
        IReadOnlyList<TupleTypeElementSyntax> parameters = syntax.Parameters.Items;
        var types = new TypeSymbol[parameters.Count];
        var names = new string?[parameters.Count];
        bool failed = false;
        for (int i = 0; i < types.Length; i++)
        {
            types[i] = BindValueType(parameters[i].Type);
            failed |= types[i].IsError;
            if (parameters[i].Name is { } name)
            {
                if (Array.IndexOf(names, name.ValueText) >= 0)
                {
                    Error(Codes.DuplicateParameter, name, name.ValueText);
                    failed = true;
                }

                names[i] = name.ValueText;
            }
        }

        return failed ? TypeSymbol.Error
            : _owner.Module.EventType(_owner.Module.FunctionType(types, new RefKind[types.Length], TypeSymbol.Void), names);
    }

    /// <summary>
    /// Whether a <c>co fn</c> can take a parameter: its frame outlives the call that starts it, so nothing in it may
    /// point into the frame of the caller.
    /// </summary>
    internal bool CanGoToCoroutine(SyntaxNode syntax, string function, string name, bool isByReference, TypeSymbol type)
    {
        if (!isByReference && !type.IsStackOnly)
        {
            return true;
        }

        Error(Codes.CoroutineShape, syntax, function,
            isByReference ? $"take '{name}' by reference: its caller may go on before it ends" : $"take a span, '{name}': its caller may go on before it ends");
        return false;
    }

    private TypeSymbol BindTupleType(TupleTypeSyntax syntax)
    {
        IReadOnlyList<TupleTypeElementSyntax> elements = syntax.Elements.Items;
        var types = new TypeSymbol[elements.Count];
        var names = new string?[elements.Count];
        bool failed = false;
        for (int i = 0; i < elements.Count; i++)
        {
            types[i] = BindValueType(elements[i].Type);
            names[i] = elements[i].Name is { IsMissing: false } name ? name.ValueText : null;
            failed |= types[i].IsError;
        }

        if (elements.Count < 2 && !(elements.Count == 1 && names[0] is not null))
        {
            Error(Codes.TupleLength, syntax, elements.Count, "at least 2");
            return TypeSymbol.Error;
        }

        CheckDuplicateNames(names, elements.Select(e => (SyntaxElement?)e.Name).ToArray());
        return failed ? TypeSymbol.Error : _owner.Module.TupleType(types, names);
    }

    /// <summary>The names of the elements of a tuple are unique.</summary>
    private void CheckDuplicateNames(string?[] names, SyntaxElement?[] where)
    {
        for (int i = 1; i < names.Length; i++)
        {
            if (names[i] is { } name && Array.IndexOf(names, name, 0, i) >= 0)
            {
                Error(Codes.DuplicateParameter, where[i]!, name);
            }
        }
    }

    // Names.

    private sealed class Scope(Scope? parent)
    {
        // Made at the first name: most scopes, such as the one around a condition, never get one.
        private Dictionary<string, Symbol>? _symbols;

        public Scope? Parent { get; } = parent;

        public bool TryAdd(Symbol symbol) => (_symbols ??= new(StringComparer.Ordinal)).TryAdd(symbol.Name, symbol);

        public Symbol? Find(string name)
        {
            for (Scope? scope = this; scope is not null; scope = scope.Parent)
            {
                if (scope._symbols is { } symbols && symbols.TryGetValue(name, out Symbol? symbol))
                {
                    return symbol;
                }
            }

            return null;
        }
    }

    /// <param name="Cleanups">How many finally blocks were around the loop: a jump from inside more of them would leave one.</param>
    private readonly record struct LoopContext(string? Label, LabelSymbol Break, LabelSymbol Continue, int Cleanups);

    /// <summary>
    /// Locals and parameters first, then the members of the struct around, then the module: one symbol, or the
    /// functions of that name.
    /// </summary>
    private object? Lookup(string name)
    {
        if (_onlyTypes && TypeCalled(name) is { } type)
        {
            return type;
        }

        if (_scope?.Find(name) is { } local)
        {
            return local;
        }

        if (_enclosing is { } enclosing)
        {
            // In a lambda, the names of the code around: its variables are captured where they are used.
            object? outer = enclosing.Lookup(name);
            if (outer is LocalSymbol or ParameterSymbol)
            {
                (_outer ??= []).Add((VariableSymbol)outer);
            }

            return outer;
        }

        if (_function?.Property is { } property && name == "field" && ((Symbol?)property.Field ?? property.Global) is { } storage)
        {
            // The storage of the property, in its accessors.
            return storage;
        }

        if (TypeParameter(name) is { } typeParameter)
        {
            return typeParameter;
        }

        if (_struct is { IsExtension: true } extension)
        {
            // The members of the type, then those written in the extension.
            if (DeclaredOwner(extension.Type) is not { } extended)
            {
                if (IsLanguageMember(extension.Type, name))
                {
                    return s_languageMember;
                }
            }
            else if (extended.Lookup(name) is { Count: > 0 } known)
            {
                return known.Count == 1 && known[0] is not FunctionSymbol ? known[0] : known;
            }
        }

        if (_struct?.Lookup(name) is { Count: > 0 } own)
        {
            return own.Count == 1 && own[0] is not FunctionSymbol ? own[0] : own;
        }

        IReadOnlyList<Symbol> members = _owner.Names.Lookup(name);
        return members.Count switch
        {
            0 => null,
            1 when members[0] is not FunctionSymbol => members[0],
            _ => members,
        };
    }

    /// <summary>Adds a local or local constant, unless another visible local has its name.</summary>
    private void Declare(Symbol symbol, SyntaxToken name)
    {
        if (_scope!.Find(symbol.Name) is not null)
        {
            Error(Codes.LocalHidesLocal, name, symbol.Name);
            return;
        }

        _scope.TryAdd(symbol);
    }

    // Bodies.

    public BoundBlock BindBody(SyntaxNode? body) => WithParameterCopies(BindBodyCore(body));

    private BoundBlock BindBodyCore(SyntaxNode? body)
    {
        FunctionSymbol function = _function!;
        _scope = new Scope(null);
        _capturedNames = CapturedNames(body);
        if (function is { IsReadonly: true, This: { } self })
        {
            // Not with the signature, when the fields of structs may not have their types yet.
            self.Type = self.Type.As(ViewKind.Reached);
        }

        foreach (ParameterSymbol parameter in function.Parameters)
        {
            // A repeated name was reported with the signature.
            _scope.TryAdd(parameter);
        }

        if (function.IsStandardConstructor)
        {
            return BindStandardConstructor(function);
        }

        if (function.FunctionKind == FunctionKind.Constructor)
        {
            return BindConstructorBody(function.Declaration as ConstructorDeclarationSyntax, body);
        }

        if (function.Event is not null)
        {
            return BindEventFunction(function);
        }

        if (body is null)
        {
            return BindStorageAccessor(function);
        }

        if (body is ArrowBodySyntax arrow)
        {
            BoundStatement statement;
            if (function.ReturnType.IsVoid)
            {
                statement = new BoundExpressionStatement(arrow, BindExpression(arrow.Expression, target: null, allowVoid: true));
            }
            else
            {
                List<BoundStatement>? saved = _keepAlive;
                _keepAlive = null;
                _blockDepth = 1;
                statement = new BoundReturn(arrow, CheckSpanReturn(BindResult(arrow.Expression, function.ReturnType)));
                _blockDepth = 0;
                if (_keepAlive is { } keeps)
                {
                    keeps.Insert(0, statement);
                    _keepAlive = saved;
                    return new BoundBlock(body, keeps);
                }

                _keepAlive = saved;
            }

            return new BoundBlock(body, [statement]);
        }

        return BindBlock((BlockSyntax)body!, newScope: false);
    }

    private BoundBlock BindBlock(BlockSyntax block, bool newScope = true)
    {
        Scope? saved = _scope;
        if (newScope)
        {
            _scope = new Scope(_scope);
        }

        List<BoundStatement> statements = WithKeepAlives(() =>
        {
            var bound = new List<BoundStatement>();
            BindStatements(block.Items.Items, 0, bound);
            return bound;
        });

        _scope = saved;
        return new BoundBlock(block, statements);
    }

    /// <summary>The body of an if, a loop or an else: a block, an arrow statement or an else-if.</summary>
    private BoundStatement BindEmbedded(SyntaxNode syntax)
    {
        Scope? saved = _scope;
        _scope = new Scope(_scope);
        BoundStatement result;
        if (syntax is BlockSyntax block)
        {
            result = BindBlock(block, newScope: false);
        }
        else
        {
            // A single statement is a block of its own, which may keep the arrays of its spans.
            List<BoundStatement> statements = WithKeepAlives(() => syntax switch
            {
                ArrowStatementSyntax arrow => [BindStatement(arrow.Statement)],
                StatementSyntax statement => [BindStatement(statement)],
                _ => [],
            });
            result = statements.Count == 1 ? statements[0] : new BoundBlock(syntax, statements);
        }

        _scope = saved;
        return result;
    }

    private BoundStatement BindStatement(StatementSyntax syntax)
    {
        switch (syntax)
        {
            case BlockSyntax block:
                return BindBlock(block);
            case CheckedStatementSyntax checkedStatement:
            {
                bool outer = _checked;
                _checked = true;
                BoundStatement body = BindBlock(checkedStatement.Body);
                _checked = outer;
                return body;
            }

            case ExpressionStatementSyntax statement:
                return BindExpressionStatement(statement);
            case ArrowStatementSyntax arrow:
                return BindStatement(arrow.Statement);
            case VariableDeclarationSyntax variable:
                return BindLocalDeclaration(variable);
            case ConstantDeclarationSyntax constant:
                return BindLocalConstant(constant);
            case IfStatementSyntax ifStatement:
                return BindIf(ifStatement);
            case WhileStatementSyntax whileStatement:
                return BindWhile(whileStatement);
            case DoWhileStatementSyntax doWhile:
                return BindDoWhile(doWhile);
            case ForStatementSyntax forStatement:
                return BindFor(forStatement);
            case JumpStatementSyntax { Kind: SyntaxKind.ReturnStatement } returnStatement:
                return BindReturn(returnStatement);
            case LoopJumpStatementSyntax jump:
                return BindLoopJump(jump);
            case JumpStatementSyntax { Kind: SyntaxKind.YieldStatement } yieldStatement:
                return BindYield(yieldStatement);
            case JumpStatementSyntax { Kind: SyntaxKind.ThrowStatement } throwStatement:
                return BindThrow(throwStatement);
            case TryStatementSyntax tryStatement:
                return BindTry(tryStatement);
            case MatchStatementSyntax match:
                return BindMatchStatement(match);
            case DeferStatementSyntax or UsingStatementSyntax:
            {
                // Alone as the body of an if or a loop: the block ends with it.
                var bound = new List<BoundStatement>();
                BindStatements([syntax], 0, bound);
                return bound.Count == 1 ? bound[0] : new BoundBlock(syntax, bound);
            }

            case FunctionDeclarationSyntax function:
                Error(Codes.NotSupportedYet, function.Name, "nested functions");
                return new BoundBlock(syntax, []);
            default:
                Error(Codes.NotSupportedYet, FirstToken(syntax), Describe(syntax.Kind));
                return new BoundBlock(syntax, []);
        }
    }

    private static SyntaxElement FirstToken(SyntaxNode syntax) => (SyntaxElement?)syntax.FirstToken ?? syntax;

    private BoundStatement BindExpressionStatement(ExpressionStatementSyntax syntax)
    {
        if (IsStop(syntax.Expression, out InvocationSyntax stop, out string stopName))
        {
            return BindStop(stop, stopName);
        }

        ExpressionSyntax? outer = _statement;
        _statement = syntax.Expression is ParenthesizedExpressionSyntax ? null : syntax.Expression;
        BoundExpression expression = BindExpression(syntax.Expression, target: null, allowVoid: true);
        _statement = outer;
        // x?.f(), and calls the binder writes out as code, such as the raise of an event, give nothing to use. The
        // methods of the language, such as next() or the add() of a set, are calls like any other.
        bool isCall = syntax.Expression is InvocationSyntax { Target: MemberAccessSyntax { Dot.Kind: SyntaxKind.QuestionDot } }
            || (syntax.Expression is InvocationSyntax && expression.Type.IsVoid)
            || syntax.Expression is InvocationSyntax { Target: MemberAccessSyntax }
            || (syntax.Expression is PrefixUnarySyntax { Operator.Kind: SyntaxKind.Identifier } && expression.Type.IsCoroutine)
            || (syntax.Expression is InvocationSyntax { Target: NameExpressionSyntax called } && s_waits.Contains(called.Name.ValueText));
        if (expression is not (BoundCall or BoundAssignment or BoundCompoundAssignment or BoundIncrement or BoundDiscard or BoundDeconstruction or BoundErrorExpression)
            && !expression.Type.IsError && !isCall
            || (expression is BoundCall { Function.IsOperator: true } && syntax.Expression is not (AssignmentExpressionSyntax or PostfixUnarySyntax or PrefixUnarySyntax { Operator.Kind: SyntaxKind.PlusPlus or SyntaxKind.MinusMinus })))
        {
            _owner.Diagnostics.Add(Codes.ValueNotUsed, Source, syntax.Span);
        }

        return new BoundExpressionStatement(syntax, expression);
    }

    private BoundStatement BindLocalDeclaration(VariableDeclarationSyntax syntax)
    {
        bool isWeak = false;
        foreach (SyntaxToken modifier in syntax.Modifiers.Items)
        {
            if (modifier.Kind == SyntaxKind.WeakKeyword && syntax.Binding is NameBindingSyntax && syntax.ElseBody is null)
            {
                isWeak = true;
                continue;
            }

            Error(Codes.ModifierNotValid, modifier, modifier.Text);
        }

        if (syntax.Attributes.Count > 0 && !IsInstance)
        {
            _owner.DeclareLocalAttributes(syntax);
        }

        if (syntax.ElseBody is { } elseBody)
        {
            if (syntax.Binding is NameBindingSyntax binding)
            {
                return BindLetElse(syntax, binding, elseBody);
            }

            Error(Codes.NotSupportedYet, syntax.Binding, "patterns in let … else");
        }

        TypeSymbol? declared = syntax.Type is { } annotation ? BindValueType(annotation.Type, allowStackOnly: true) : null;
        BoundExpression? initializer = null;
        if (syntax.Initializer is { } value)
        {
            initializer = declared is null ? BindValue(value.Value, target: null) : BindConverted(value.Value, declared);
        }
        else if (declared is { IsFixedArray: true } && HasZeroValue(declared))
        {
            // A fixed array without a value starts with zeros.
            initializer = ZeroOf(declared, syntax.Type!);
        }

        TypeSymbol type = declared ?? initializer?.Type ?? TypeSymbol.Error;
        if (isWeak && declared is null && type.IsReference && !type.IsNullable && Conversions.ClassOf(type) is not null)
        {
            // A weak local becomes null when its object goes: weak let w = node is a Node?.
            type = type.Nullable;
            initializer = new BoundConversion(initializer!.Syntax, initializer, type, isExplicit: false, null);
        }

        if (declared is null && initializer is not null && type.Special != SpecialType.Null)
        {
            initializer = WithRecordedType(syntax, initializer);
            type = initializer.Type.ForLocal;
        }

        if (type.Special == SpecialType.Null)
        {
            Error(Codes.NullNeedsType, syntax.Binding, syntax.Binding is NameBindingSyntax named ? named.Name.ValueText : "_");
            type = TypeSymbol.Error;
        }

        switch (syntax.Binding)
        {
            case NameBindingSyntax name:
                if (declared is null && initializer is null)
                {
                    Error(Codes.VariableNeedsTypeOrValue, name, name.Name.ValueText);
                }

                bool isMutable = syntax.Keyword.Kind == SyntaxKind.VarKeyword;
                var local = new LocalSymbol(name.Name.ValueText, Source, name.Name.Span, type, isMutable)
                {
                    IsWeak = isWeak && _owner.CanBeWeak(type, name, name.Name.ValueText),
                };
                if (!name.Name.IsMissing)
                {
                    Declare(local, name.Name);
                }

                if (isMutable && !local.IsWeak && IsShared(local.Name) && !type.IsError && !type.IsStackOnly && (initializer is not null || HasZeroValue(type)))
                {
                    // A var that a lambda may use lives in an object they share; it is not narrowed.
                    return DeclareShared(syntax, local, initializer);
                }

                if (local.IsWeak && initializer is not null)
                {
                    WarnIfOnlyWeak(initializer, name.Name.ValueText);
                }

                if (initializer is not null)
                {
                    Assigned(local, initializer is BoundConversion { IsExplicit: false, Type.IsReference: true } widened ? widened.Operand : initializer);
                }

                SetSpanScope(local, initializer);

                return new BoundLocalDeclaration(syntax, local, initializer);
            case DiscardBindingSyntax:
                // let _ = value: the value is computed and dropped.
                return initializer is null ? new BoundBlock(syntax, []) : new BoundExpressionStatement(syntax, initializer);
            case TupleBindingSyntax tuple:
                return BindDestructuring(syntax, tuple, initializer, syntax.Keyword.Kind == SyntaxKind.VarKeyword);
            default:
                Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
                return new BoundBlock(syntax, []);
        }
    }

    private BoundStatement BindLocalConstant(ConstantDeclarationSyntax syntax)
    {
        foreach (SyntaxToken modifier in syntax.Modifiers.Items)
        {
            Error(Codes.ModifierNotValid, modifier, modifier.Text);
        }

        if (syntax.Binding is not NameBindingSyntax name)
        {
            Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
            return new BoundBlock(syntax, []);
        }

        if (syntax.Attributes.Count > 0 && !IsInstance)
        {
            _owner.DeclareLocalAttributes(syntax);
        }

        var constant = new ConstantSymbol(name.Name.ValueText, Source, name.Name.Span, syntax);
        TypeSymbol? type = syntax.Type is { } annotation ? BindValueType(annotation.Type) : null;
        if (syntax.Value is not { } value)
        {
            Error(Codes.NotConstant, syntax.Binding);
            constant.Type = type ?? TypeSymbol.Error;
        }
        else if (type is null)
        {
            BoundExpression bound = BindExpression(value.Value, target: null);
            constant.Type = bound.Type;
            constant.Value = RequireConstant(bound);
            constant.Adaptable = (bound as BoundLiteral)?.Adaptable;
        }
        else
        {
            constant.Type = type;
            constant.Value = BindConstantValue(value.Value, type);
        }

        constant.State = ConstantState.Done;
        if (!name.Name.IsMissing)
        {
            Declare(constant, name.Name);
        }

        return new BoundBlock(syntax, []);
    }

    /// <summary>
    /// The parts of a condition, joined by &amp;&amp;: each one sees the names and the narrowing that the ones
    /// before it give. What they narrow stays in place for the caller to restore.
    /// </summary>
    private BoundExpression BindCondition(SeparatedList<ExpressionSyntax> conditions, SyntaxNode owner)
    {
        if (conditions.Count == 0)
        {
            return new BoundErrorExpression(owner);
        }

        BoundExpression? result = null;
        for (int i = 0; i < conditions.Count; i++)
        {
            BoundExpression bound = BindCondition(conditions[i]);
            result = result is null ? bound
                : result.Type.IsError || bound.Type.IsError ? new BoundErrorExpression(owner)
                : new BoundBinary(owner, BinaryOperator.LogicalAnd, result, bound, TypeSymbol.Bool, null);
            AddNarrowed(Facts(bound, whenTrue: true));
        }

        return result!;
    }

    private BoundExpression BindCondition(ExpressionSyntax syntax)
    {
        if (syntax is LetConditionSyntax let)
        {
            return BindLetCondition(let);
        }

        BoundExpression condition = BindExpression(syntax, target: TypeSymbol.Bool);
        if (condition.Type != TypeSymbol.Bool && !condition.Type.IsError)
        {
            Error(Codes.ConditionNotBool, syntax, condition.Type.Name);
            return new BoundErrorExpression(syntax);
        }

        return condition;
    }

    private BoundStatement BindIf(IfStatementSyntax syntax)
    {
        if (syntax.ConstKeyword is { } constKeyword)
        {
            Error(Codes.NotSupportedYet, constKeyword, "const if");
        }

        // The names a pattern of the condition gives are seen in the branches, and no further; those of let, only
        // in the first, because they have no value in the other.
        Scope? saved = _scope;
        _scope = new Scope(_scope);
        NarrowingState before = SaveNarrowing();
        BoundExpression condition = BindCondition(syntax.Condition, syntax);
        BoundStatement then = BindEmbedded(syntax.Body);
        NarrowingState afterThen = SaveNarrowing();
        RestoreNarrowing(before);
        AddNarrowed(Facts(condition, whenTrue: false));
        if (HasLet(syntax.Condition))
        {
            _scope = saved;
        }

        BoundStatement? otherwise = syntax.Else is { } elseClause ? BindEmbedded(elseClause.Body) : null;
        _scope = saved;

        // After the if: what the branch that continues knows, when the other one leaves.
        bool thenLeaves = Leaves(then), elseLeaves = otherwise is not null && Leaves(otherwise);
        if (thenLeaves && !elseLeaves)
        {
            // Already in place: the state after the else, or after a false condition.
        }
        else if (elseLeaves && !thenLeaves)
        {
            RestoreNarrowing(afterThen);
        }
        else
        {
            RestoreNarrowing(before);
        }

        return new BoundIf(syntax, condition, then, otherwise);
    }

    private LoopContext EnterLoop(LabelSyntax? label)
    {
        string? name = label is { Name.IsMissing: false } ? label.Name.ValueText : null;
        if (name is not null && Loops.Any(l => l.Label == name))
        {
            Error(Codes.DuplicateLoopLabel, label!.Name, name);
        }

        var context = new LoopContext(name, new LabelSymbol("break", Loops.Count), new LabelSymbol("continue", Loops.Count), _cleanups);
        Loops.Add(context);
        return context;
    }

    private void LeaveLoop() => Loops.RemoveAt(Loops.Count - 1);

    private BoundStatement BindWhile(WhileStatementSyntax syntax)
    {
        Scope? saved = _scope;
        _scope = new Scope(_scope);
        ForgetAssignedIn(syntax);
        NarrowingState before = SaveNarrowing();
        BoundExpression condition = BindCondition(syntax.Condition, syntax);
        LoopContext loop = EnterLoop(syntax.Label);
        BoundStatement body = BindEmbedded(syntax.Body);
        LeaveLoop();
        _scope = saved;
        RestoreNarrowing(before);
        return new BoundWhile(syntax, condition, body, loop.Break, loop.Continue);
    }

    private BoundStatement BindDoWhile(DoWhileStatementSyntax syntax)
    {
        ForgetAssignedIn(syntax);
        LoopContext loop = EnterLoop(syntax.Label);
        BoundStatement body = BindEmbedded(syntax.Body);
        LeaveLoop();

        // The condition sees the scope around the loop, not the locals of the body.
        BoundExpression condition = BindCondition(syntax.Condition);
        return new BoundDoWhile(syntax, body, condition, loop.Break, loop.Continue);
    }

    private BoundStatement BindFor(ForStatementSyntax syntax)
    {
        if (syntax.ConstKeyword is { } constKeyword)
        {
            Error(Codes.NotSupportedYet, constKeyword, "const for");
        }

        ExpressionSyntax collection = Unparenthesize(syntax.Collection);
        if (syntax.RefKeyword is { } refKeyword && collection is RangeExpressionSyntax)
        {
            Error(Codes.ForRefCollection, refKeyword, "a range");
        }

        BoundExpression start, end;
        bool inclusive = false;
        TypeSymbol type = TypeSymbol.Error;
        if (collection is RangeExpressionSyntax { Start: { } startSyntax, End: { } endSyntax } range)
        {
            inclusive = range.Operator.Kind == SyntaxKind.DotDotEquals;
            (start, end, type) = BindRangeEnds(startSyntax, endSyntax, range);
        }
        else if (collection is RangeExpressionSyntax)
        {
            Error(Codes.NotSupportedYet, syntax.Collection, "open ranges");
            start = end = new BoundErrorExpression(syntax.Collection);
        }
        else if (collection is InvocationSyntax { Target: MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: null, Name.ValueText: "chars" } chars, Arguments.Arguments.Items.Count: 0 })
        {
            BoundExpression text = BindValue(chars.Target, null);
            if (text.Type.IsString)
            {
                if (syntax.RefKeyword is { } charsRef)
                {
                    Error(Codes.ForRefCollection, charsRef, "the characters of a string");
                }

                return BindForChars(syntax, text);
            }

            if (text.Type is { IsNullable: true, Underlying.IsString: true })
            {
                Error(Codes.MaybeNull, chars.Target, text.Type.Name);
            }
            else if (!text.Type.IsError)
            {
                Error(Codes.NotSupportedYet, syntax.Collection, $"for over {text.Type.Name}.chars()");
            }

            start = end = new BoundErrorExpression(syntax.Collection);
        }
        else
        {
            BoundExpression value = BindValue(collection, null);
            if (syntax.RefKeyword is not null && !value.Type.IsFixedArray)
            {
                // Reported here; the loop is still bound, for its body.
                CanChangeThrough(value, syntax.Collection, "it cannot be walked with for ref");
            }

            if (value.Type.IsArray || value.Type.IsSpan)
            {
                return BindForArray(syntax, value);
            }

            if (value.Type.IsFixedArray)
            {
                if (syntax.RefKeyword is not null)
                {
                    // Reported here; the loop is still bound, for its body.
                    CanChange(value, wholeVariable: false, "it cannot be walked with for ref");
                }

                BoundExpression view = FixedView(value, syntax.Collection);
                (_fixedViews ??= [])[view] = value;
                return BindForArray(syntax, view);
            }

            if (value.Type.IsList)
            {
                return BindForList(syntax, value);
            }

            if (value.Type.IsMap || value.Type.IsSet)
            {
                return BindForMap(syntax, value);
            }

            if (value.Type.IsGenerator)
            {
                return BindForGenerator(syntax, value);
            }

            if (value.Type is { IsNullable: true, Underlying: { IsArray: true } or { IsList: true } or { IsMap: true } or { IsSet: true } or { IsGenerator: true } })
            {
                Error(Codes.MaybeNull, syntax.Collection, value.Type.Name);
            }
            else if (!value.Type.IsError)
            {
                Error(Codes.NotSupportedYet, syntax.Collection, $"for over {value.Type.Name}");
            }

            start = end = new BoundErrorExpression(syntax.Collection);
        }

        Scope? saved = _scope;
        _scope = new Scope(_scope);
        LocalSymbol variable;
        switch (syntax.Binding)
        {
            case NameBindingSyntax name:
                variable = new LocalSymbol(name.Name.ValueText, Source, name.Name.Span, type, isMutable: false);
                if (!name.Name.IsMissing)
                {
                    Declare(variable, name.Name);
                }

                break;
            default:
                if (syntax.Binding is not DiscardBindingSyntax)
                {
                    Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
                }

                variable = new LocalSymbol("_", Source, syntax.Binding.Span, type, isMutable: false);
                break;
        }

        ForgetAssignedIn(syntax);
        LoopContext loop = EnterLoop(syntax.Label);
        BoundStatement body = BindEmbedded(syntax.Body);
        LeaveLoop();
        _scope = saved;
        return new BoundForRange(syntax, variable, start, end, inclusive, body, loop.Break, loop.Continue);
    }

    private (BoundExpression Start, BoundExpression End, TypeSymbol Type) BindRangeEnds(ExpressionSyntax startSyntax, ExpressionSyntax endSyntax, SyntaxNode range)
    {
        BoundExpression start = BindValue(startSyntax, target: null);
        BoundExpression end = BindValue(endSyntax, target: null);
        TypeSymbol? type = CommonType(ref start, ref end);
        if (type is null)
        {
            ReportOperandTypes(range, "..", start.Type, end.Type);
            return (new BoundErrorExpression(startSyntax), new BoundErrorExpression(endSyntax), TypeSymbol.Error);
        }

        if (!type.IsInteger && !type.IsError)
        {
            Error(Codes.RangeEndsType, range, type.Name);
            return (start, end, TypeSymbol.Error);
        }

        return (start, end, type);
    }

    internal static ExpressionSyntax Unparenthesize(ExpressionSyntax syntax)
    {
        while (syntax is ParenthesizedExpressionSyntax parenthesized)
        {
            syntax = parenthesized.Expression;
        }

        return syntax;
    }

    private BoundStatement BindReturn(JumpStatementSyntax syntax)
    {
        if (_cleanups > 0)
        {
            Error(Codes.LeaveCleanup, syntax.Keyword, _cleanupWord!, "return");
        }

        if (_function is null)
        {
            return new BoundReturn(syntax, null);
        }

        if (_function.FunctionKind == FunctionKind.Constructor)
        {
            // Lowering makes it return the value built.
            if (syntax.Value is { } value)
            {
                Error(Codes.ReturnValueInVoid, value, $"{_function.Owner!.Name}.constructor");
                BindExpression(value, target: null, allowVoid: true);
            }

            return new BoundReturn(syntax, null);
        }

        if (BindDeducedReturn(syntax) is { } deduced)
        {
            return deduced;
        }

        TypeSymbol type = _function.ReturnType;
        if (syntax.Value is null)
        {
            if (!type.IsVoid && !type.IsError)
            {
                Error(Codes.ReturnNeedsValue, syntax.Keyword, _function.Name, type.Name);
            }

            return new BoundReturn(syntax, null);
        }

        if (type.IsVoid)
        {
            Error(Codes.ReturnValueInVoid, syntax.Value, _function.Name);
            BindExpression(syntax.Value, target: null, allowVoid: true);
            return new BoundReturn(syntax, null);
        }

        return new BoundReturn(syntax, CheckSpanReturn(BindResult(syntax.Value, type)));
    }

    /// <summary>
    /// The value a function returns. That of a <c>readonly fn</c> or a getter may be of what it reached from
    /// <c>this</c>, as its own type: a caller with a read-only view gets it as read-only.
    /// </summary>
    private BoundExpression BindResult(ExpressionSyntax syntax, TypeSymbol type) =>
        _function is { IsReadonly: true } ? Convert(Released(BindValue(syntax, type)), type, syntax, isExplicit: false) : BindConverted(syntax, type);

    private static BoundExpression Released(BoundExpression value) =>
        value.Type.Released is var released && released == value.Type ? value
        : value is BoundAggregate { Type.IsTuple: true } tuple
            ? new BoundAggregate(tuple.Syntax, released, [.. tuple.Parts.Select(Released)], tuple.EvaluationOrder)
            : Seen(value, released);

    /// <summary>
    /// A value through another view of its type. The branches of a choice take it instead of the whole, so that the
    /// code for them is that of the same program without views.
    /// </summary>
    private static BoundExpression Seen(BoundExpression value, TypeSymbol type) => value switch
    {
        _ when value.Type == type => value,
        BoundLiteral { Constant: { } constant } => new BoundLiteral(value.Syntax, new ConstantValue(type, constant.Bits)),
        BoundConditional choice => new BoundConditional(choice.Syntax, choice.Condition, Seen(choice.WhenTrue, type), Seen(choice.WhenFalse, type), type),
        BoundSequence sequence => new BoundSequence(sequence.Syntax, sequence.SideEffects, Seen(sequence.Value, type)),
        BoundBlockExpression { Type.IsStackOnly: false } block => new BoundBlockExpression(block.Syntax, block.Statements, Seen(block.Value, type)),
        BoundConversion { IsExplicit: false, Check: TypeCheck.None, Constant: null, Type.IsReference: true } conversion => new BoundConversion(conversion.Syntax, conversion.Operand, type, isExplicit: false, null),
        _ => new BoundConversion(value.Syntax, value, type, isExplicit: false, value.Constant is null ? null : new ConstantValue(type, 0)),
    };

    private BoundStatement BindLoopJump(LoopJumpStatementSyntax syntax)
    {
        bool isBreak = syntax.Kind == SyntaxKind.BreakStatement;
        if (Loops.Count == 0)
        {
            Error(Codes.JumpOutsideLoop, syntax.Keyword, syntax.Keyword.Text);
            return new BoundBlock(syntax, []);
        }

        LoopContext loop = Loops[^1];
        if (syntax.Label is { IsMissing: false } label)
        {
            int index = Loops.FindLastIndex(l => l.Label == label.ValueText);
            if (index < 0)
            {
                Error(Codes.UnknownLoopLabel, label, label.ValueText);
                return new BoundBlock(syntax, []);
            }

            loop = Loops[index];
        }

        if (loop.Cleanups < _cleanups)
        {
            // Its loop is outside the finally: no jump, so that every copy of the finally stays whole.
            Error(Codes.LeaveCleanup, syntax.Keyword, _cleanupWord!, syntax.Keyword.Text);
            return new BoundBlock(syntax, []);
        }

        return new BoundGoto(syntax, isBreak ? loop.Break : loop.Continue);
    }
}
