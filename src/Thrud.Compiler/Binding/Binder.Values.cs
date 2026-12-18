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
            return new BoundVariableExpression(syntax, self);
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

        return new BoundFieldAccess(syntax, new BoundVariableExpression(syntax, self), field.Member, field, field.Name);
    }

    private BoundExpression BindMemberAccess(MemberAccessSyntax syntax)
    {
        if (syntax.Dot.Kind != SyntaxKind.Dot)
        {
            Error(Codes.NotSupportedYet, syntax.Dot, $"'{syntax.Dot.Text}'");
            return new BoundErrorExpression(syntax);
        }

        if (syntax.TypeArguments is { } typeArguments)
        {
            Error(Codes.NotSupportedYet, typeArguments, "type arguments");
            return new BoundErrorExpression(syntax);
        }

        SyntaxToken nameToken = syntax.Name;
        if (nameToken.IsMissing)
        {
            BindValue(syntax.Target, null);
            return new BoundErrorExpression(syntax);
        }

        string name = nameToken.Kind == SyntaxKind.IntegerLiteral ? nameToken.Text : nameToken.ValueText;
        if (StaticTarget(syntax.Target) is { } structure)
        {
            return BindStaticMember(syntax, structure, name);
        }

        BoundExpression receiver = BindValue(syntax.Target, null);
        TypeSymbol type = receiver.Type;
        if (type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (type.Struct is { } owner)
        {
            IReadOnlyList<Symbol> found = owner.Lookup(name);
            switch (found.Count > 0 ? found[0] : null)
            {
                case FieldSymbol field:
                    if (field.IsPrivate && owner != _struct)
                    {
                        Error(Codes.PrivateMember, nameToken, field.Name, owner.Name);
                        return new BoundErrorExpression(syntax);
                    }

                    return new BoundFieldAccess(syntax, receiver, field.Member, field, field.Name);
                case GlobalSymbol global:
                    Error(Codes.StaticThroughValue, nameToken, global.Name, owner.Name);
                    return new BoundErrorExpression(syntax);
                case FunctionSymbol:
                    Error(Codes.NotSupportedYet, syntax, "methods as values");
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

        Error(Codes.NotSupportedYet, syntax, $"members of {type.Name}");
        return new BoundErrorExpression(syntax);
    }

    /// <summary><c>Vec2.Zero</c>: a static field of a struct.</summary>
    private BoundExpression BindStaticMember(MemberAccessSyntax syntax, StructSymbol structure, string name)
    {
        IReadOnlyList<Symbol> found = structure.Lookup(name);
        switch (found.Count > 0 ? found[0] : null)
        {
            case GlobalSymbol global:
                if (global.IsPrivate && structure != _struct)
                {
                    Error(Codes.PrivateMember, syntax.Name, global.Name, structure.Name);
                    return new BoundErrorExpression(syntax);
                }

                return new BoundVariableExpression(syntax, global);
            case FieldSymbol field:
                Error(Codes.InstanceThroughType, syntax.Name, field.Name, structure.Name);
                return new BoundErrorExpression(syntax);
            case EnumCaseSymbol enumCase:
                return CaseValue(syntax, enumCase);
            case FunctionSymbol:
                Error(Codes.NotSupportedYet, syntax, "functions as values");
                return new BoundErrorExpression(syntax);
            default:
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
                    if (field.IsPrivate && structure != _struct)
                    {
                        Error(Codes.PrivateMember, change.Name, name, structure.Name);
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

            changes.Add((part, BindConverted(change.Value, type.Members[part].Type)));
        }

        return failed ? new BoundErrorExpression(syntax) : new BoundWith(syntax, value, changes);
    }

    // if as an expression and the conditional operator.

    private BoundExpression BindIfExpression(IfExpressionSyntax syntax, TypeSymbol? target)
    {
        BoundExpression condition = BindCondition(syntax.Condition, syntax);
        BoundExpression whenTrue = BindValueBody(syntax.Body, target);
        BoundExpression whenFalse = BindValueBody(syntax.ElseBody, target);
        return MakeConditional(syntax, condition, whenTrue, whenFalse);
    }

    private BoundExpression BindConditional(ConditionalExpressionSyntax syntax, TypeSymbol? target)
    {
        BoundExpression condition = BindCondition(syntax.Condition);
        BoundExpression whenTrue = BindValue(syntax.WhenTrue, target);
        BoundExpression whenFalse = BindValue(syntax.WhenFalse, target);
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
            TypeSymbol elementType = type.Elements[i];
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
    /// A written constructor: the value it builds is a local, <c>this</c>. The initial values of the fields run
    /// first, then the header (<c>this(…)</c> or fields), then the body. Lowering returns <c>this</c>.
    /// </summary>
    private BoundBlock BindConstructorBody(ConstructorDeclarationSyntax syntax, SyntaxNode? body)
    {
        FunctionSymbol function = _function!;
        StructSymbol structure = function.Owner!;
        var self = new LocalSymbol("this", Source, syntax.ConstructorWord.Span, structure.Type, isMutable: true);
        function.ConstructorThis = self;
        var statements = new List<BoundStatement> { new BoundLocalDeclaration(syntax, self, null) };

        bool delegates = syntax.Initializers?.Items.Any(i => i.Target.Kind == SyntaxKind.ThisKeyword) == true;
        if (!delegates)
        {
            foreach (FieldSymbol field in structure.Fields)
            {
                if (field.Initializer is { } initial)
                {
                    if (initial.HasBranches)
                    {
                        MarkValueBranches();
                    }

                    statements.Add(new BoundExpressionStatement(field.Declaration, Assign(field, initial, field.Declaration)));
                }
            }
        }

        if (syntax.Initializers is { } initializers)
        {
            if (delegates && initializers.Count > 1)
            {
                Error(Codes.NotSupportedYet, syntax.Colon!, "this(…) with other parts in the header");
            }

            foreach (ConstructorInitializerSyntax initializer in initializers.Items)
            {
                if (BindConstructorInitializer(initializer, structure, self) is { } statement)
                {
                    statements.Add(statement);
                }
            }
        }

        if (body is not null)
        {
            statements.Add(body is ArrowBodySyntax arrow
                ? new BoundExpressionStatement(arrow, BindExpression(arrow.Expression, target: null, allowVoid: true))
                : BindBlock((BlockSyntax)body, newScope: false));
        }

        return new BoundBlock(syntax, statements);

        BoundAssignment Assign(FieldSymbol field, BoundExpression value, SyntaxNode where) =>
            new(where, new BoundFieldAccess(where, new BoundVariableExpression(where, self), field.Member, field, field.Name), value);
    }

    private BoundStatement? BindConstructorInitializer(ConstructorInitializerSyntax syntax, StructSymbol structure, LocalSymbol self)
    {
        if (syntax.Target.Kind == SyntaxKind.ThisKeyword)
        {
            if (syntax.Arguments is not { } arguments)
            {
                Error(Codes.ExpectedFound, syntax, "'('", "nothing");
                return null;
            }

            // The other constructor builds the whole value; it cannot be this one with the same arguments.
            BoundExpression call = BindCall(syntax, "constructor", structure.Constructors.Where(c => c != _function).ToList(), Inputs(arguments.Arguments.Items), receiver: null);
            return new BoundExpressionStatement(syntax, new BoundAssignment(syntax, self, call));
        }

        if (syntax.Target.Kind == SyntaxKind.SuperKeyword)
        {
            Error(Codes.NotSupportedYet, syntax.Target, "super(…) in a struct");
            return null;
        }

        string name = syntax.Target.ValueText;
        if (structure.Lookup(name) is not [FieldSymbol field, ..])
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
