using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>Structs, tuples, their members, and <c>if</c> as an expression.</summary>
internal sealed partial class Binder
{
    // Members.

    private BoundExpression BindThis(KeywordExpressionSyntax syntax)
    {
        if (This is { } self)
        {
            return ThisRead(syntax, self);
        }

        Error(Codes.ThisOutsideMember, syntax);
        return new BoundErrorExpression(syntax);
    }

    /// <summary>A field named alone inside a method or a constructor: a field of <c>this</c>.</summary>
    private BoundExpression BindImplicitThisField(NameExpressionSyntax syntax, FieldSymbol field)
    {
        if (This is not { } self)
        {
            Error(Codes.InstanceThroughType, syntax, field.Name, field.Owner.Name);
            return new BoundErrorExpression(syntax);
        }

        if (!CanSee(field, field.Owner, field.IsPrivate, field.IsProtected, syntax))
        {
            return new BoundErrorExpression(syntax);
        }

        BoundExpression receiver = ThisRead(syntax, self, implicitUse: true);
        return receiver.Type.IsError ? receiver : new BoundFieldAccess(syntax, receiver, field.Member, field, field.Name);
    }

    /// <summary>The overloads that the package of the code being bound sees; if it sees none, all of them, for the error.</summary>
    private IReadOnlyList<Symbol> SeenOf(IReadOnlyList<Symbol> overloads) => _owner.SeenFromPackage(overloads) is { Count: > 0 } seen ? seen : overloads;

    /// <summary>Whether a member is public or of the same package as the code being bound; reports it when not.</summary>
    private bool SeesInPackage(Symbol member, StructSymbol owner, SyntaxElement at)
    {
        if (!_owner.IsOfOtherPackage(member))
        {
            return true;
        }

        Error(Codes.InternalToPackage, at, owner.Name, member is FunctionSymbol { FunctionKind: FunctionKind.Constructor } ? "constructor" : member.Name);
        return false;
    }

    /// <summary>
    /// Whether the code being bound may use a member: a private one only inside the type that declares it, a
    /// protected one inside that class and those that derive from it. Reports it when not.
    /// </summary>
    private bool CanSee(Symbol member, StructSymbol owner, bool isPrivate, bool isProtected, SyntaxElement at)
    {
        string name = member is FunctionSymbol { FunctionKind: FunctionKind.Constructor } ? $"{owner.Name}.constructor" : member.Name;
        if (isPrivate && !IsAround(owner))
        {
            Error(Codes.PrivateMember, at, name, owner.Name);
            return false;
        }

        if (isProtected && !DerivesFromAny(_struct, owner))
        {
            Error(Codes.ProtectedMember, at, name, owner.Name);
            return false;
        }

        if (!SeesInPackage(member, owner, at))
        {
            return false;
        }

        if (member is not FunctionSymbol { Property: null })
        {
            // Of the overloads, what is looked at may not be the one that is used: that is noted when it is chosen.
            NoteUse(member, at);
        }

        return true;

        static bool DerivesFromAny(StructSymbol? type, StructSymbol owner)
        {
            for (; type is not null; type = type.Parent)
            {
                if (type.Definition == owner.Definition)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Whether the code being bound is inside the type, with these or other type arguments.</summary>
    private bool IsAround(StructSymbol type) => _struct is { } around && around.Definition == type.Definition;

    /// <summary><c>a?.b</c>. Apart, so that the lambda allocates only here, not on every member bound.</summary>
    private BoundExpression BindNullConditionalMember(MemberAccessSyntax syntax)
    {
        string member = syntax.Name.ValueText;
        return BindNullConditional(syntax, syntax.Target, value => BindMemberOf(syntax, value, member, syntax.Name));
    }

    /// <summary>The type expected of the member access being bound: it chooses among overloaded methods.</summary>
    private TypeSymbol? _memberTarget;

    private BoundExpression BindMemberAccess(MemberAccessSyntax syntax, TypeSymbol? target)
    {
        TypeSymbol? saved = _memberTarget;
        _memberTarget = null;
        try
        {
            return BindMemberAccessCore(syntax, target is { IsFunctionValue: true } ? target : null);
        }
        finally
        {
            _memberTarget = saved;
        }
    }

    private BoundExpression BindMemberAccessCore(MemberAccessSyntax syntax, TypeSymbol? target)
    {
        if (syntax.Dot.Kind == SyntaxKind.QuestionDot && syntax.TypeArguments is null && !syntax.Name.IsMissing)
        {
            return BindNullConditionalMember(syntax);
        }

        if (syntax.Dot.Kind != SyntaxKind.Dot)
        {
            Error(Codes.NotSupportedYet, syntax.Dot, $"'{syntax.Dot.Text}'");
            return new BoundErrorExpression(syntax);
        }

        if (syntax.TypeArguments is { } typeArguments)
        {
            if (!syntax.Name.IsMissing && ModuleNamed(syntax.Target) is { } inside)
            {
                return FindIn(inside, syntax.Name) is { } found ? BindGenericName(syntax, syntax.Name, typeArguments, found, target) : new BoundErrorExpression(syntax);
            }

            Error(Codes.NotSupportedYet, typeArguments, "type arguments");
            return new BoundErrorExpression(syntax);
        }

        SyntaxToken nameToken = syntax.Name;
        if (nameToken.IsMissing)
        {
            BindValue(syntax.Target, null);
            return new BoundErrorExpression(syntax);
        }

        if (ModuleNamed(syntax.Target) is { } module)
        {
            return FindIn(module, nameToken) is { } found ? BindFound(syntax, nameToken, found, target) : new BoundErrorExpression(syntax);
        }

        string name = nameToken.Kind == SyntaxKind.IntegerLiteral ? nameToken.Text : nameToken.ValueText;
        if (StaticTarget(syntax.Target) is { } structure)
        {
            if (LacksArguments(syntax.Target, structure))
            {
                Error(Codes.TypeArgumentCount, syntax.Target, structure.Name, structure.Generic!.Parameters.Length, 0);
                return new BoundErrorExpression(syntax);
            }

            _memberTarget = target;
            return BindStaticMember(syntax, structure, name);
        }

        if (_owner.HasExtensions && LanguageTarget(syntax.Target, name) is { } language && ExtensionMembers(syntax, language, name) is { } added)
        {
            _memberTarget = target;
            return BindStaticExtensionMember(syntax, name, added);
        }

        // The type expected chooses among methods of the member only: the receiver is bound without it.
        BoundExpression receiver = BindReceiver(syntax.Target);
        _memberTarget = target;
        return BindMemberOf(syntax, receiver, name, nameToken);
    }

    /// <summary>What a member or an element is read from: a value, or <c>super</c>, which is this as its parent.</summary>
    private BoundExpression BindReceiver(ExpressionSyntax target)
    {
        if (Contract is not null && Unparenthesize(target) is KeywordExpressionSyntax { Kind: SyntaxKind.ThisExpression } named)
        {
            return ThisRead(named, This!, implicitUse: true);
        }

        if (target is not KeywordExpressionSyntax { Kind: SyntaxKind.SuperExpression } super)
        {
            return BindValue(target, null);
        }

        if (_struct is not { IsClass: true, Parent: { } parent } || This is not { } self)
        {
            Error(Codes.SuperOutsideClass, super);
            return new BoundErrorExpression(super);
        }

        BoundExpression value = ThisRead(super, self);
        return new BoundConversion(super, value, parent.Type.As(value.Type.View), isExplicit: false, null);
    }

    /// <summary>A member of a value: a field of a struct or of an object, or an element of a tuple.</summary>
    private BoundExpression BindMemberOf(MemberAccessSyntax syntax, BoundExpression receiver, string name, SyntaxToken nameToken)
    {
        TypeSymbol type = receiver.Type;
        if (type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (type.IsNullable)
        {
            Error(Codes.MaybeNull, syntax.Target, type.Name);
            return new BoundErrorExpression(syntax);
        }

        receiver = Constrained(receiver, name);
        type = receiver.Type;
        if (_owner.HasExtensions && ExtensionMembers(syntax, type, name) is { } added)
        {
            return BindExtensionMember(syntax, receiver, name, nameToken, added);
        }

        if (type.IsString)
        {
            return BindStringProperty(syntax, receiver, name, nameToken);
        }

        if (type.IsList)
        {
            return BindListProperty(syntax, receiver, name, nameToken);
        }

        if (type.IsMap || type.IsSet)
        {
            return BindMapProperty(syntax, receiver, name, nameToken);
        }

        if (type.IsSpan)
        {
            return BindSpanProperty(syntax, receiver, name, nameToken);
        }

        if (type.IsCoroutine)
        {
            return BindCoroutineProperty(syntax, receiver, name, nameToken);
        }

        if (type.IsFixedArray && name == "length")
        {
            return FixedLength(syntax, receiver);
        }

        if (type.IsArray)
        {
            if (name == "length")
            {
                return new BoundArrayLength(syntax, receiver);
            }

            Error(Codes.NotSupportedYet, nameToken, $"members of {type.Name}");
            return new BoundErrorExpression(syntax);
        }

        if (IsReflectionClass(type) && BindReflectionProperty(syntax, receiver, name, nameToken) is { } reflected)
        {
            return reflected;
        }

        if ((type.Struct ?? type.Class) is { } owner)
        {
            IReadOnlyList<Symbol> found = SeenOf(owner.Lookup(name));
            switch (found.Count > 0 ? found[0] : null)
            {
                case FieldSymbol field:
                    if (!CanSee(field, field.Owner, field.IsPrivate, field.IsProtected, nameToken))
                    {
                        return new BoundErrorExpression(syntax);
                    }

                    return new BoundFieldAccess(syntax, receiver, field.Member, field, field.Name);
                case PropertySymbol { IsStatic: false } property:
                    return BindProperty(syntax, receiver, property, [], nameToken);
                case GlobalSymbol or PropertySymbol:
                    Error(Codes.StaticThroughValue, nameToken, name, owner.Name);
                    return new BoundErrorExpression(syntax);
                case FunctionSymbol { FunctionKind: FunctionKind.Method } method:
                    if (!CanSee(method, method.Owner!, method.IsPrivate, method.IsProtected, nameToken))
                    {
                        return new BoundErrorExpression(syntax);
                    }

                    return BindMethodValue(syntax, receiver, name, found, _memberTarget);
                case FunctionSymbol:
                    Error(Codes.StaticThroughValue, nameToken, name, owner.Name);
                    return new BoundErrorExpression(syntax);
                case EventSymbol { IsStatic: false } raised:
                    return BindEventValue(syntax, raised, receiver);
                case EventSymbol:
                    Error(Codes.StaticThroughValue, nameToken, name, owner.Name);
                    return new BoundErrorExpression(syntax);
                case null when name == "trace" && owner.DerivesFrom(_owner.Module.ExceptionClass):
                    // The trace as text comes with the library of strings.
                    Error(Codes.NotSupportedYet, nameToken, "the trace of an exception");
                    return new BoundErrorExpression(syntax);
                default:
                    Error(Codes.NoMember, nameToken, owner.Name, name);
                    return new BoundErrorExpression(syntax);
            }
        }

        if (type.IsTuple)
        {
            int index = -1;
            if (nameToken.Kind == SyntaxKind.IntegerLiteral)
            {
                index = int.TryParse(name, out int number) && number < type.Elements.Count ? number : -1;
            }
            else
            {
                for (int i = 0; i < type.ElementNames.Count; i++)
                {
                    if (type.ElementNames[i] == name)
                    {
                        index = i;
                        break;
                    }
                }
            }

            if (index < 0)
            {
                Error(Codes.NoMember, nameToken, type.Name, name);
                return new BoundErrorExpression(syntax);
            }

            return new BoundFieldAccess(syntax, receiver, type.Members[index], null, name);
        }

        if (type.Parameter is not null)
        {
            Error(Codes.NoMember, nameToken, type.Name, name);
        }
        else
        {
            Error(Codes.NotSupportedYet, syntax, $"members of {type.Name}");
        }

        return new BoundErrorExpression(syntax);
    }

    /// <summary>
    /// <c>a?.b</c> and <c>a?.m()</c>: the access on <c>a</c> when it is not null, otherwise null. <c>a</c> is evaluated
    /// once, into a temporary unless it is a local or a parameter. The result is the nullable form of the
    /// member's type, or nothing for a method without one.
    /// </summary>
    private BoundExpression BindNullConditional(ExpressionSyntax syntax, ExpressionSyntax receiverSyntax, Func<BoundExpression, BoundExpression> access)
    {
        BoundExpression receiver = Unnarrowed(BindValue(receiverSyntax, null));
        if (receiver.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (!receiver.Type.IsNullable)
        {
            Error(Codes.NeverNull, receiverSyntax, receiver.Type.Name, "?.");
            return new BoundErrorExpression(syntax);
        }

        (BoundExpression read, BoundExpression? store) = Once(receiver);
        BoundExpression value = access(Narrow(read));
        if (value.Type.IsError)
        {
            return value;
        }

        TypeSymbol type;
        if (value.Type.IsVoid || syntax == _statement)
        {
            // As a statement, its value is dropped: a call of anything, only when the receiver is not null.
            type = TypeSymbol.Void;
        }
        else
        {
            type = value.Type.Nullable;
            value = Convert(value, type, syntax, isExplicit: false);
        }

        MarkValueBranches();
        BoundExpression otherwise = type.IsVoid ? new BoundSequence(syntax, [], new BoundLiteral(syntax, ConstantValue.False)) : new BoundLiteral(syntax, new ConstantValue(type, 0));
        var conditional = new BoundConditional(syntax, NotNull(syntax, read), value, otherwise, type);
        return store is null ? conditional : new BoundSequence(syntax, [store], conditional);
    }

    /// <summary>
    /// A value read more than once: a local or a parameter as it is, anything else through a temporary that
    /// <paramref name="store"/> assigns.
    /// </summary>
    private static (BoundExpression Read, BoundExpression? Store) Once(BoundExpression value)
    {
        if (value is BoundVariableExpression { Variable: LocalSymbol or ParameterSymbol })
        {
            return (value, null);
        }

        var temporary = new LocalSymbol("<value>", value.Syntax.FirstToken!.Source, value.Syntax.Span, value.Type, isMutable: false);
        return (new BoundVariableExpression(value.Syntax, temporary), new BoundAssignment(value.Syntax, temporary, value, isInitialization: true));
    }

    /// <summary>A nullable reference known not to be null here, as its non-nullable type: no check, no instruction.</summary>
    private static BoundExpression Narrow(BoundExpression value) =>
        value.Type.IsNullable ? new BoundConversion(value.Syntax, value, value.Type.NonNull, isExplicit: false, null) : value;

    /// <summary><c>value != null</c>.</summary>
    private static BoundExpression NotNull(SyntaxNode syntax, BoundExpression value) =>
        new BoundBinary(syntax, BinaryOperator.NotEqual, value, new BoundLiteral(syntax, new ConstantValue(value.Type, 0)), TypeSymbol.Bool, null);

    /// <summary><c>Vec2.Zero</c>: a static field of a struct.</summary>
    private BoundExpression BindStaticMember(MemberAccessSyntax syntax, StructSymbol structure, string name)
    {
        IReadOnlyList<Symbol> found = SeenOf(structure.Lookup(name));
        switch (found.Count > 0 ? found[0] : null)
        {
            case GlobalSymbol global:
                if (!CanSee(global, structure, global.IsPrivate, isProtected: false, syntax.Name))
                {
                    return new BoundErrorExpression(syntax);
                }

                NeedsActualStorage(global);

                return new BoundVariableExpression(syntax, global);
            case PropertySymbol { IsStatic: true } property:
                return BindProperty(syntax, null, property, [], syntax.Name);
            case FieldSymbol or PropertySymbol:
                Error(Codes.InstanceThroughType, syntax.Name, name, structure.Name);
                return new BoundErrorExpression(syntax);
            case EnumCaseSymbol enumCase:
                return CaseValue(syntax, enumCase);
            case EventSymbol { IsStatic: true } raised:
                return BindEventValue(syntax, raised, null);
            case FunctionSymbol { FunctionKind: FunctionKind.Static } function:
                if (!CanSee(function, structure, function.IsPrivate, function.IsProtected, syntax.Name))
                {
                    return new BoundErrorExpression(syntax);
                }

                return ChooseFunction(syntax, name, found, _memberTarget) is { } chosen ? PlainFunctionValue(syntax, chosen) : new BoundErrorExpression(syntax);
            case FunctionSymbol or EventSymbol:
                Error(Codes.InstanceThroughType, syntax.Name, name, structure.Name);
                return new BoundErrorExpression(syntax);
            default:
                if (_owner.HasExtensions && ExtensionMembers(syntax, structure.Type, name) is { } added)
                {
                    return BindStaticExtensionMember(syntax, name, added);
                }

                Error(Codes.NoMember, syntax.Name, structure.Name, name);
                return new BoundErrorExpression(syntax);
        }
    }

    // Tuples and struct literals.

    private BoundExpression BindTuple(TupleExpressionSyntax syntax, TypeSymbol? target)
    {
        IReadOnlyList<TupleElementSyntax> elements = syntax.Elements.Items;
        TypeSymbol? expected = target is { IsTuple: true } && target.Elements.Count == elements.Count ? target : null;
        var parts = new BoundExpression[elements.Count];
        var types = new TypeSymbol[elements.Count];
        var names = new string?[elements.Count];
        bool failed = false;
        for (int i = 0; i < elements.Count; i++)
        {
            TypeSymbol? elementTarget = expected?.Elements[i];
            BoundExpression value = BindValue(elements[i].Value, elementTarget);
            if (elementTarget is not null && ConvertsImplicitly(value, elementTarget))
            {
                value = Convert(value, elementTarget, elements[i].Value, isExplicit: false);
            }

            if (value.Type.Special == SpecialType.Null)
            {
                Error(Codes.NullInTuple, value.Syntax);
                value = new BoundErrorExpression(value.Syntax);
            }
            else if (RejectStackOnly(value.Type, value.Syntax))
            {
                value = new BoundErrorExpression(value.Syntax);
            }

            parts[i] = value;
            types[i] = value.Type;
            names[i] = elements[i].Name is { IsMissing: false } name ? name.ValueText : null;
            failed |= value.Type.IsError;
        }

        CheckDuplicateNames(names, [.. elements.Select(e => (SyntaxElement?)e.Name)]);
        if (failed)
        {
            return new BoundErrorExpression(syntax);
        }

        return new BoundAggregate(syntax, _owner.Module.TupleType(types, names), parts, []);
    }

    /// <summary>
    /// <c>{ x: 1, y: 2 }</c>: a struct built from named arguments when the context expects one, otherwise a tuple
    /// with names.
    /// </summary>
    private BoundExpression BindStructLiteral(StructLiteralSyntax syntax, TypeSymbol? target)
    {
        IReadOnlyList<FieldInitializerSyntax> fields = syntax.Fields.Items;
        if (target?.Struct is { IsEnum: false } structure)
        {
            return BindConstruction(syntax, structure, new ArgumentInputs(fields));
        }

        TypeSymbol? expected = target is { IsTuple: true } && target.Elements.Count == fields.Count ? target : null;
        var parts = new BoundExpression[fields.Count];
        var types = new TypeSymbol[fields.Count];
        var names = new string?[fields.Count];
        bool failed = false;
        for (int i = 0; i < fields.Count; i++)
        {
            names[i] = fields[i].Name.ValueText;
            int at = expected is null ? -1 : IndexOf(expected.ElementNames, names[i]);
            TypeSymbol? elementTarget = at >= 0 ? expected!.Elements[at] : null;
            BoundExpression value = BindValue(fields[i].Value, elementTarget);
            if (elementTarget is not null && ConvertsImplicitly(value, elementTarget))
            {
                value = Convert(value, elementTarget, fields[i].Value, isExplicit: false);
            }

            if (value.Type.Special == SpecialType.Null)
            {
                Error(Codes.NullInTuple, value.Syntax);
                value = new BoundErrorExpression(value.Syntax);
            }
            else if (RejectStackOnly(value.Type, value.Syntax))
            {
                value = new BoundErrorExpression(value.Syntax);
            }

            parts[i] = value;
            types[i] = value.Type;
            failed |= value.Type.IsError;
        }

        CheckDuplicateNames(names, [.. fields.Select(f => (SyntaxElement?)f.Name)]);
        if (failed)
        {
            return new BoundErrorExpression(syntax);
        }

        return new BoundAggregate(syntax, _owner.Module.TupleType(types, names), parts, []);
    }


    private static int IndexOf(IReadOnlyList<string?> names, string? name)
    {
        for (int i = 0; i < names.Count; i++)
        {
            if (names[i] == name)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary><c>v with { x: 0 }</c>: changes visible fields, and <c>let</c> ones only under the automatic constructor.</summary>
    private BoundExpression BindWith(WithExpressionSyntax syntax)
    {
        BoundExpression value = BindValue(syntax.Value, null);
        TypeSymbol type = value.Type;
        if (type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (!type.IsStruct && !(type.IsTuple && type.ElementNames.Any(n => n is not null)))
        {
            Error(Codes.WithNeedsStruct, syntax.Value, type.Name);
            return new BoundErrorExpression(syntax);
        }

        var changes = new List<(int Part, BoundExpression Value)>();
        bool failed = false;
        foreach (FieldInitializerSyntax change in syntax.Changes.Fields.Items)
        {
            string name = change.Name.ValueText;
            int part = -1;
            if (type.Struct is { } structure)
            {
                if (structure.Lookup(name) is [FieldSymbol field, ..])
                {
                    part = field.Ordinal;
                    if (!CanSee(field, structure, field.IsPrivate, isProtected: false, change.Name))
                    {
                        failed = true;
                    }
                    else if (!field.IsMutable && structure.Constructors.Count > 0)
                    {
                        Error(Codes.WithLetField, change.Name, name, structure.Name);
                        failed = true;
                    }
                }
            }
            else
            {
                part = IndexOf(type.ElementNames, name);
            }

            if (part < 0)
            {
                if (!change.Name.IsMissing)
                {
                    Error(Codes.NoMember, change.Name, type.Name, name);
                }

                BindValue(change.Value, null);
                failed = true;
                continue;
            }

            changes.Add((part, BindConverted(change.Value, type.View == ViewKind.Const ? type.Members[part].Type.As(type.View) : type.Members[part].Type)));
        }

        return failed ? new BoundErrorExpression(syntax) : new BoundWith(syntax, value, changes);
    }

    // if as an expression and the conditional operator.

    private BoundExpression BindIfExpression(IfExpressionSyntax syntax, TypeSymbol? target)
    {
        // The names of let in the condition are seen in the first branch only.
        Scope? saved = _scope;
        _scope = new Scope(_scope);
        NarrowingState before = SaveNarrowing();
        BoundExpression condition = BindCondition(syntax.Condition, syntax);
        BoundExpression whenTrue = BindValueBody(syntax.Body, target);
        _scope = saved;
        RestoreNarrowing(before);
        AddNarrowed(Facts(condition, whenTrue: false));
        BoundExpression whenFalse = BindValueBody(syntax.ElseBody, target);
        RestoreNarrowing(before);
        return MakeConditional(syntax, condition, whenTrue, whenFalse);
    }

    private BoundExpression BindConditional(ConditionalExpressionSyntax syntax, TypeSymbol? target)
    {
        NarrowingState before = SaveNarrowing();
        BoundExpression condition = BindCondition(syntax.Condition);
        AddNarrowed(Facts(condition, whenTrue: true));
        BoundExpression whenTrue = BindValue(syntax.WhenTrue, target);
        RestoreNarrowing(before);
        AddNarrowed(Facts(condition, whenTrue: false));
        BoundExpression whenFalse = BindValue(syntax.WhenFalse, target);
        RestoreNarrowing(before);
        return MakeConditional(syntax, condition, whenTrue, whenFalse);
    }

    private BoundExpression MakeConditional(SyntaxNode syntax, BoundExpression condition, BoundExpression whenTrue, BoundExpression whenFalse)
    {
        if (whenTrue.Type.IsError || whenFalse.Type.IsError || condition.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (CommonType(ref whenTrue, ref whenFalse) is not { } type)
        {
            Error(Codes.BranchTypes, syntax, whenTrue.Type.Name, whenFalse.Type.Name);
            return new BoundErrorExpression(syntax);
        }

        // A known condition chooses its branch, and a branch whose value is known keeps it.
        if (condition.Constant is { } known && !condition.HasSideEffects)
        {
            return known.AsBool ? whenTrue : whenFalse;
        }

        MarkValueBranches();
        return new BoundConditional(syntax, condition, whenTrue, whenFalse, type);
    }

    /// <summary>A branch of an <c>if</c> expression: <c>=&gt; value</c>, an <c>else if</c>, or a block ending in its value.</summary>
    private BoundExpression BindValueBody(SyntaxNode syntax, TypeSymbol? target)
    {
        switch (syntax)
        {
            case ArrowExpressionSyntax arrow:
                return BindValue(arrow.Value, target);
            case IfExpressionSyntax nested:
                return BindIfExpression(nested, target);
            case BlockSyntax block:
            {
                Scope? saved = _scope;
                _scope = new Scope(_scope);
                var statements = new List<BoundStatement>();
                StatementSyntax? last = null;
                foreach (SyntaxElement item in block.Items.Items)
                {
                    if (item is StatementSyntax statement)
                    {
                        if (last is not null)
                        {
                            statements.Add(BindStatement(last));
                        }

                        last = statement;
                    }
                }

                BoundExpression value;
                if (last is ExpressionStatementSyntax { Expression: var expression })
                {
                    value = BindValue(expression, target);
                }
                else
                {
                    if (last is not null)
                    {
                        statements.Add(BindStatement(last));
                    }

                    Error(Codes.BranchNeedsValue, last ?? (SyntaxNode)block);
                    value = new BoundErrorExpression(block);
                }

                _scope = saved;
                if (statements.Count == 0)
                {
                    return value;
                }

                MarkValueBranches();
                return new BoundBlockExpression(block, statements, value);
            }

            default:
                return new BoundErrorExpression(syntax);
        }
    }

    /// <summary>Tells lowering that this function has expressions that become statements.</summary>
    private void MarkValueBranches()
    {
        if (_function is { } function)
        {
            function.HasValueBranches = true;
        }
    }

    // Destructuring.

    /// <summary><c>(a, b) = (b, a)</c>: every target is a place, <c>_</c>, or a nested tuple of those.</summary>
    private BoundExpression BindTupleAssignment(AssignmentExpressionSyntax syntax, TupleExpressionSyntax targetSyntax)
    {
        BoundTupleTarget? target = BindTupleTarget(targetSyntax);
        BoundExpression value = BindValue(syntax.Value, target is { Type.IsError: false } ? target.Type : null);
        if (target is null || value.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        // With a discard, the value gives the type of what it drops.
        TypeSymbol? type = target.Type.IsError ? CompleteTargetType(target, value.Type, syntax.Value) : target.Type;
        if (type is null)
        {
            return new BoundErrorExpression(syntax);
        }

        value = Convert(value, type, syntax.Value, isExplicit: false);
        return value.Type.IsError ? new BoundErrorExpression(syntax) : new BoundDeconstruction(syntax, target, value, isInitialization: false);
    }

    private TypeSymbol? CompleteTargetType(BoundTupleTarget target, TypeSymbol value, SyntaxNode where)
    {
        if (!value.IsTuple)
        {
            Error(Codes.NotDestructurable, where, value.Name);
            return null;
        }

        if (value.Elements.Count != target.Elements.Count)
        {
            Error(Codes.TupleLength, where, value.Elements.Count, target.Elements.Count);
            return null;
        }

        var types = new TypeSymbol[target.Elements.Count];
        for (int i = 0; i < types.Length; i++)
        {
            switch (target.Elements[i])
            {
                case null:
                    types[i] = value.Elements[i];
                    break;
                case BoundTupleTarget nested:
                    if (CompleteTargetType(nested, value.Elements[i], where) is not { } inner)
                    {
                        return null;
                    }

                    types[i] = inner;
                    break;
                case { } place:
                    types[i] = place.Type;
                    break;
            }
        }

        return _owner.Module.TupleType(types, new string?[types.Length]);
    }

    private BoundTupleTarget? BindTupleTarget(TupleExpressionSyntax syntax)
    {
        IReadOnlyList<TupleElementSyntax> elements = syntax.Elements.Items;
        var targets = new BoundExpression?[elements.Count];
        var types = new TypeSymbol[elements.Count];
        bool failed = false, discarded = false;
        for (int i = 0; i < elements.Count; i++)
        {
            ExpressionSyntax element = Unparenthesize(elements[i].Value);
            if (elements[i].Name is { } name)
            {
                Error(Codes.NotAssignable, name);
                failed = true;
            }

            switch (element)
            {
                case NameExpressionSyntax { Name.Kind: SyntaxKind.Underscore }:
                    discarded = true;
                    types[i] = TypeSymbol.Error;
                    break;
                case TupleExpressionSyntax nested:
                    targets[i] = BindTupleTarget(nested);
                    failed |= targets[i] is null;
                    types[i] = targets[i]?.Type ?? TypeSymbol.Error;
                    discarded |= types[i].IsError;
                    break;
                default:
                    targets[i] = BindAssignablePlace(element, isIncrement: false);
                    failed |= targets[i] is null;
                    types[i] = targets[i]?.Type ?? TypeSymbol.Error;
                    break;
            }
        }

        if (failed)
        {
            return null;
        }

        // A discard takes any type, so the tuple has no single type to give the value.
        TypeSymbol type = discarded ? TypeSymbol.Error : _owner.Module.TupleType(types, new string?[types.Length]);
        return new BoundTupleTarget(syntax, type, targets);
    }

    /// <summary><c>let (name, (w, h)) = value</c>: new locals for the elements of a tuple.</summary>
    private BoundStatement BindDestructuring(VariableDeclarationSyntax syntax, TupleBindingSyntax binding, BoundExpression? value, bool isMutable)
    {
        if (value is null)
        {
            Error(Codes.VariableNeedsTypeOrValue, binding, "(…)");
            return new BoundBlock(syntax, []);
        }

        if (value.Type.IsError)
        {
            return new BoundBlock(syntax, []);
        }

        var declarations = new List<BoundStatement>();
        BoundTupleTarget? target = DestructureTarget(binding, value.Type, isMutable, declarations);
        if (target is null)
        {
            return new BoundBlock(syntax, []);
        }

        declarations.Add(new BoundExpressionStatement(syntax, new BoundDeconstruction(syntax, target, value, isInitialization: true)));
        return new BoundBlock(syntax, declarations);
    }

    private BoundTupleTarget? DestructureTarget(TupleBindingSyntax binding, TypeSymbol type, bool isMutable, List<BoundStatement> declarations)
    {
        IReadOnlyList<BindingSyntax> elements = binding.Elements.Items;
        if (!type.IsTuple)
        {
            Error(Codes.NotDestructurable, binding, type.Name);
            return null;
        }

        if (type.Elements.Count != elements.Count)
        {
            Error(Codes.TupleLength, binding, type.Elements.Count, elements.Count);
            return null;
        }

        var targets = new BoundExpression?[elements.Count];
        for (int i = 0; i < elements.Count; i++)
        {
            TypeSymbol elementType = type.Elements[i].ForLocal;
            switch (elements[i])
            {
                case NameBindingSyntax name:
                    var local = new LocalSymbol(name.Name.ValueText, Source, name.Name.Span, elementType, isMutable);
                    if (!name.Name.IsMissing)
                    {
                        Declare(local, name.Name);
                    }

                    declarations.Add(new BoundLocalDeclaration(name, local, null));
                    targets[i] = new BoundVariableExpression(name, local);
                    break;
                case TupleBindingSyntax nested:
                    targets[i] = DestructureTarget(nested, elementType, isMutable, declarations);
                    if (targets[i] is null)
                    {
                        return null;
                    }

                    break;
                default:
                    targets[i] = null;
                    break;
            }
        }

        return new BoundTupleTarget(binding, type, targets);
    }

    // Constructors.

    /// <summary>
    /// A constructor. In a struct, the value it builds is a local, <c>this</c>, which lowering returns; in a class,
    /// <c>this</c> is the new object, received as a parameter. The initial values of the fields run first, then
    /// the header (<c>this(…)</c> or fields), then the body. The automatic constructor of a class has only the
    /// initial values.
    /// </summary>
    private BoundBlock BindConstructorBody(ConstructorDeclarationSyntax? syntax, SyntaxNode? body)
    {
        FunctionSymbol function = _function!;
        StructSymbol structure = function.Owner!;
        var statements = new List<BoundStatement>();
        VariableSymbol self;
        if (structure.IsClass)
        {
            self = function.This!;
        }
        else
        {
            // It is the result: a stack struct takes only values that its caller lends, as a parameter does.
            var local = new LocalSymbol("this", Source, syntax!.ConstructorWord.Span, structure.Type, isMutable: true) { SpanScope = -1 };
            function.ConstructorThis = local;
            statements.Add(new BoundLocalDeclaration(syntax, local, null));
            self = local;
        }

        SyntaxNode where = (SyntaxNode?)syntax ?? structure.Declaration;
        bool delegates = syntax?.Initializers?.Items.Any(i => i.Target.Kind == SyntaxKind.ThisKeyword) == true;
        if (!delegates)
        {
            foreach (FieldSymbol field in structure.Fields)
            {
                if (_owner.InitializerOf(field) is { } initial)
                {
                    if (initial.HasBranches)
                    {
                        MarkValueBranches();
                    }

                    // Into a new object, the first store of each field: one of zero can be left out.
                    SyntaxNode at = ModuleBinder.Where(field);
                    statements.Add(new BoundExpressionStatement(at, Assign(field, initial, at, structure.IsClass)));
                }
            }
        }

        // The constructor of the parent: where the header calls it, or else first when it is closed and
        // after the header when it is open, so that the fields it may read through a virtual call have values.
        // Whether it is open is known once it is bound, so its place is decided after the header.
        StructSymbol? parent = structure.IsClass && !delegates ? structure.Parent : null;
        int start = statements.Count, superAt = -1;
        FunctionSymbol? called = null;
        HashSet<FieldSymbol>? assignedBeforeSuper = parent is not null && parent.Constructors.Any(c => c.IsOpen) ? [] : null;
        if (syntax?.Initializers is { } initializers)
        {
            if (delegates && initializers.Count > 1)
            {
                Error(Codes.NotSupportedYet, syntax.Colon!, "this(…) with other parts in the header");
            }

            for (int i = 0; i < initializers.Count; i++)
            {
                ConstructorInitializerSyntax initializer = initializers[i];
                bool isSuper = initializer.Target.Kind == SyntaxKind.SuperKeyword && parent is not null;
                if (isSuper && superAt >= 0)
                {
                    Error(Codes.DuplicateSuper, initializer.Target);
                    continue;
                }

                if (BindConstructorInitializer(initializer, structure, self) is { } statement)
                {
                    statements.Add(statement);
                    if (isSuper)
                    {
                        called = (statement as BoundExpressionStatement)?.Expression is BoundCall call ? call.Function : null;
                    }
                    else if (assignedBeforeSuper is not null && superAt < 0
                        && statement is BoundExpressionStatement { Expression: BoundAssignment { Target: BoundFieldAccess { Field: { } field } } })
                    {
                        assignedBeforeSuper.Add(field);
                    }
                }

                if (isSuper)
                {
                    superAt = i;
                }
            }
        }

        if (parent is not null)
        {
            if (superAt < 0)
            {
                if (ImplicitSuper(parent, where, self) is { } implicitSuper)
                {
                    called = (implicitSuper.Expression as BoundCall)?.Function;
                    if (called is { IsOpen: true })
                    {
                        statements.Add(implicitSuper);
                    }
                    else
                    {
                        statements.Insert(start, implicitSuper);
                    }
                }
            }
            else if (superAt > 0 && called is not { IsOpen: true })
            {
                Error(Codes.SuperFirst, syntax!.Initializers![superAt].Target, parent.Name);
            }

            // What an open parent may read through this must have its value before it runs.
            if (called is { IsOpen: true } && assignedBeforeSuper is not null)
            {
                foreach (FieldSymbol field in structure.Fields)
                {
                    if (field.Initializer is null && !assignedBeforeSuper.Contains(field))
                    {
                        Error(Codes.ParentOpen, syntax is null ? where : superAt >= 0 ? syntax.Initializers![superAt] : syntax.ConstructorWord,
                            parent.Name, called.OpenReason!, field.Name);
                    }
                }
            }
        }

        if (body is not null)
        {
            statements.Add(body is ArrowBodySyntax arrow
                ? new BoundExpressionStatement(arrow, BindExpression(arrow.Expression, target: null, allowVoid: true))
                : BindBlock((BlockSyntax)body, newScope: false));
        }

        return new BoundBlock(where, statements);

        BoundAssignment Assign(FieldSymbol field, BoundExpression value, SyntaxNode at, bool isInitialization) =>
            new(at, new BoundFieldAccess(at, new BoundVariableExpression(at, self), field.Member, field, field.Name), value, isInitialization);
    }

    /// <summary>super() when the header does not call it: the constructor of the parent without arguments.</summary>
    private BoundExpressionStatement? ImplicitSuper(StructSymbol parent, SyntaxNode where, VariableSymbol self)
    {
        List<FunctionSymbol> candidates = [.. _owner.Module.ConstructorsOf(parent).Where(c => c.Parameters.All(p => p.Default is not null || p.DefaultExpression is not null))];
        if (candidates.Count != 1)
        {
            Error(Codes.ParentNeedsArguments, where is ConstructorDeclarationSyntax c ? c.ConstructorWord : where is TypeDeclarationSyntax t ? t.Name : where, parent.Name);
            return null;
        }

        // Kept when the parent's does nothing, so that flow analysis sees its fields assigned; the emitter drops it.
        BoundExpression call = BindCall(where, "super", candidates, Inputs([]), new BoundVariableExpression(where, self));
        if (call is not BoundCall)
        {
            return null;
        }

        return new BoundExpressionStatement(where, call);
    }

    private BoundStatement? BindConstructorInitializer(ConstructorInitializerSyntax syntax, StructSymbol structure, VariableSymbol self)
    {
        if (syntax.Target.Kind == SyntaxKind.ThisKeyword)
        {
            if (syntax.Arguments is not { } arguments)
            {
                Error(Codes.ExpectedFound, syntax, "'('", "nothing");
                return null;
            }

            // The other constructor builds the whole value; it cannot be this one with the same arguments.
            List<FunctionSymbol> others = [.. structure.Constructors.Where(c => c != _function)];
            if (structure.IsClass)
            {
                // The other constructor works on the same object.
                return new BoundExpressionStatement(syntax, BindCall(syntax, "constructor", others, Inputs(arguments.Arguments.Items), new BoundVariableExpression(syntax, self)));
            }

            BoundExpression call = BindCall(syntax, "constructor", others, Inputs(arguments.Arguments.Items), receiver: null);
            return new BoundExpressionStatement(syntax, new BoundAssignment(syntax, self, call));
        }

        if (syntax.Target.Kind == SyntaxKind.SuperKeyword)
        {
            if (!structure.IsClass || structure.Parent is not { } parent)
            {
                Error(structure.IsClass ? Codes.SuperOutsideClass : Codes.NotSupportedYet, syntax.Target, "super(…) in a struct");
                return null;
            }

            if (syntax.Arguments is not { } superArguments)
            {
                Error(Codes.ExpectedFound, syntax, "'('", "nothing");
                return null;
            }

            // The constructor of the parent works on the same object, as this(…) does.
            return new BoundExpressionStatement(syntax, BindCall(syntax, "super", _owner.Module.ConstructorsOf(parent), Inputs(superArguments.Arguments.Items), new BoundVariableExpression(syntax, self)));
        }

        string name = syntax.Target.ValueText;
        if (structure.LookupOwn(name) is not [FieldSymbol field, ..])
        {
            if (!syntax.Target.IsMissing)
            {
                Error(Codes.NoMember, syntax.Target, structure.Name, name);
            }

            return null;
        }

        if (syntax.Value is not { } valueSyntax)
        {
            Error(Codes.ExpectedFound, syntax, "'='", "nothing");
            return null;
        }

        // Flow analysis keeps the header from reading this before it is complete.
        BoundExpression value = BindConverted(valueSyntax, field.Type);
        var target = new BoundFieldAccess(syntax, new BoundVariableExpression(syntax, self), field.Member, field, field.Name);
        return new BoundExpressionStatement(syntax, new BoundAssignment(syntax, target, value));
    }
}
