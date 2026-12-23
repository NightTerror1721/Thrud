using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Emit.Bytecode;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary><c>typeof</c>, <c>nameof</c>, <c>sizeof</c> and <c>alignof</c>, and the members of <c>Type</c> and what it gives.</summary>
internal sealed partial class Binder
{
    /// <summary>The lists that <c>type.members</c> gives, by the numbers that the runtime has for them, with the class of what is in each.</summary>
    private static readonly (string Name, string Of)[] s_typeLists =
        [("fields", "FieldInfo"), ("properties", "PropertyInfo"), ("methods", "MethodInfo"), ("cases", "CaseInfo"), ("interfaces", "Type")];

    private BoundExpression BindOperatorCall(OperatorCallSyntax syntax)
    {
        switch (syntax.Kind)
        {
            case SyntaxKind.NameofExpression:
                return BindNameof(syntax, (PathSyntax)syntax.Operand);
            case SyntaxKind.SizeofExpression:
                return BindSizeof(syntax, (TypeSyntax)syntax.Operand);
            default:
                return BindTypeof(syntax);
        }
    }

    // sizeof and alignof.

    private BoundExpression BindSizeof(OperatorCallSyntax syntax, TypeSyntax operand)
    {
        TypeSymbol type = BindValueType(operand);
        if (type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (type.IsOpen())
        {
            // Each instance has its own: this one is no constant.
            return new BoundConversion(syntax, new BoundLiteral(syntax, ConstantValue.Integer(TypeSymbol.I32, 1)), TypeSymbol.I32, isExplicit: true, null);
        }

        int size = syntax.Keyword.Kind == SyntaxKind.SizeofKeyword ? type.Size : Math.Max(1, type.Alignment);
        return new BoundLiteral(syntax, ConstantValue.Integer(TypeSymbol.I32, (ulong)size));
    }

    // nameof.

    /// <summary>The last name of a path, once it is known that each one names something that the code can use.</summary>
    private BoundExpression BindNameof(OperatorCallSyntax syntax, PathSyntax path)
    {
        SeparatedList<SyntaxToken> names = path.Names;
        if (names.Items.Any(n => n.IsMissing))
        {
            return new BoundErrorExpression(syntax);
        }

        int next = 1;
        object? found = Lookup(names[0].ValueText);
        if (ReferenceEquals(found, s_languageMember))
        {
            return names.Count == 1 ? new BoundStringLiteral(syntax, names[0].ValueText) : NoMember(names[1], names[0].ValueText);
        }

        if (found is ModuleNameSymbol || (found is null && names.Count > 1 && names[0].ValueText == "module"))
        {
            // As many names as name modules, and then what the last one has.
            while (next < names.Count && ModuleNamed(names, next + 1) is not null)
            {
                next++;
            }

            if (next == names.Count)
            {
                return new BoundStringLiteral(syntax, names[^1].ValueText);
            }

            found = ModuleNamed(names, next) is { } module ? FindIn(module, names[next]) : null;
            if (found is null)
            {
                return new BoundErrorExpression(syntax);
            }

            next++;
        }

        if (found is null && TypeSymbol.FromName(names[0].ValueText) is { } known)
        {
            found = known;
        }

        if (found is null)
        {
            Error(Codes.UndefinedName, names[0], names[0].ValueText);
            return new BoundErrorExpression(syntax);
        }

        Note(found, names[next - 1]);
        for (; next < names.Count; next++)
        {
            SyntaxToken name = names[next];
            TypeSymbol? type = found switch
            {
                TypeSymbol of => of,
                StructSymbol of => of.Type,
                TypeParameterSymbol parameter => parameter.Type,
                VariableSymbol variable => variable.Type,
                FieldSymbol field => field.Type,
                PropertySymbol property => property.Type,
                _ => null,
            };
            if (type is { IsError: true })
            {
                return new BoundErrorExpression(syntax);
            }

            type = type?.WithoutViews.NonNull;
            StructSymbol? owner = type is null ? null : type.Parameter is { } constrained ? constrained.OwnerOf(name.ValueText) : DeclaredOwner(type);
            if (owner is null)
            {
                if (type is null || !HasMember(type, name.ValueText))
                {
                    return NoMember(name, type?.Name ?? names[next - 1].ValueText);
                }

                // A member of the language, which has none that a name can say.
                found = name;
                continue;
            }

            IReadOnlyList<Symbol> members = SeenOf(owner.Lookup(name.ValueText));
            if (members.Count == 0)
            {
                return NoMember(name, owner.Name);
            }

            (bool isPrivate, bool isProtected, StructSymbol declaring) = members[0] switch
            {
                FieldSymbol field => (field.IsPrivate, field.IsProtected, field.Owner),
                PropertySymbol property => (property.IsPrivate, property.IsProtected, property.Owner),
                FunctionSymbol function => (function.IsPrivate, function.IsProtected, function.Owner ?? owner),
                GlobalSymbol global => (global.IsPrivate, false, global.Owner ?? owner),
                EventSymbol raised => (raised.IsPrivate, false, raised.Owner ?? owner),
                _ => (false, false, owner),
            };
            if (!CanSee(members[0], declaring, isPrivate, isProtected, name))
            {
                return new BoundErrorExpression(syntax);
            }

            found = members.Count == 1 ? members[0] : members;
        }

        return new BoundStringLiteral(syntax, names[^1].ValueText);

        void Note(object symbol, SyntaxToken at)
        {
            if (symbol is Symbol one)
            {
                NoteUse(one, at);
            }
        }

        BoundExpression NoMember(SyntaxToken name, string owner)
        {
            Error(Codes.NoMember, name, owner, name.ValueText);
            return new BoundErrorExpression(syntax);
        }
    }

    // typeof.

    private BoundExpression BindTypeof(OperatorCallSyntax syntax)
    {
        if (NamedType(syntax.Operand, syntax.TypeWord is not null, out ExpressionSyntax? expression) is { } named)
        {
            return named.IsError ? new BoundErrorExpression(syntax) : TypeObject(syntax, named);
        }

        BoundExpression value = BindValue(expression!, null);
        TypeSymbol type = value.Type;
        if (type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        if (type.IsNullable)
        {
            Error(Codes.MaybeNull, expression!, type.Name);
            return new BoundErrorExpression(syntax);
        }

        if (type.IsAny || type.Class is { IsSealed: false, IsOfLanguage: false } || type.Parameter is { IsObject: true })
        {
            // The object says its class.
            return new BoundConversion(syntax, CallOf(syntax, IntrinsicFunctions.TypeOfObject, value), TypeClass.Type, isExplicit: false, null);
        }

        BoundExpression made = TypeObject(syntax, type);
        return value.HasSideEffects ? new BoundSequence(syntax, [value], made) : made;
    }

    private bool _onlyTypes;

    /// <summary>The type with this name, past any variable that hides it.</summary>
    private Symbol? TypeCalled(string name)
    {
        Binder outermost = this;
        while (outermost._enclosing is { } enclosing)
        {
            outermost = enclosing;
        }

        return outermost.TypeParameter(name) ?? _owner.Names.Lookup(name).FirstOrDefault(s => s is StructSymbol);
    }

    private StructSymbol TypeClass => _owner.Module.Standard("Type")!;

    /// <summary>
    /// The type that the operand of <c>typeof</c> names, or null when it is a value, which is <paramref name="expression"/>:
    /// of a name that is both, the value.
    /// </summary>
    private TypeSymbol? NamedType(SyntaxNode operand, bool isType, out ExpressionSyntax? expression)
    {
        expression = null;
        if (operand is TypeSyntax type)
        {
            if (isType)
            {
                // Whatever values have the same names.
                _onlyTypes = true;
                TypeSymbol asked = BindValueType(type);
                _onlyTypes = false;
                return asked;
            }

            if (Indexed(type) is not { } indexed)
            {
                return BindValueType(type);
            }

            expression = indexed;
            return null;
        }

        expression = (ExpressionSyntax)operand;
        ExpressionSyntax inner = Unparenthesize(expression);
        if (inner is NameExpressionSyntax { Name: { IsMissing: false } alone })
        {
            object? found = Lookup(alone.ValueText);
            return found is StructSymbol or TypeParameterSymbol || (found is null && TypeSymbol.FromName(alone.ValueText) is not null) ? BindValueType(Written(inner)) : null;
        }

        return inner is MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: null, Name.IsMissing: false } member && ModuleNamed(member.Target) is { } module
            && MembersOf(module, member.Name.ValueText, out _) is [StructSymbol]
            ? BindValueType(Written(inner))
            : null;

        // The same names, as a type.
        static NamedTypeSyntax Written(ExpressionSyntax syntax)
        {
            var parts = new List<SyntaxElement>();
            Add(syntax);
            return new NamedTypeSyntax(new PathSyntax(new SeparatedList<SyntaxToken>([.. parts])), null);

            void Add(ExpressionSyntax part)
            {
                if (part is MemberAccessSyntax access)
                {
                    Add(access.Target);
                    parts.Add(access.Dot);
                    parts.Add(access.Name);
                }
                else
                {
                    parts.Add(((NameExpressionSyntax)part).Name);
                }
            }
        }
    }

    /// <summary><c>items[0]</c>, which reads as a type, a fixed array of <c>items</c>: the element, when <c>items</c> is a value.</summary>
    private ExpressionSyntax? Indexed(TypeSyntax syntax)
    {
        if (syntax is not ArrayTypeSyntax { Length: { } length } array)
        {
            return null;
        }

        ExpressionSyntax? target = array.ElementType is NamedTypeSyntax { TypeArguments: null } named ? Value(named.Path.Names) : Indexed(array.ElementType);
        return target is null ? null : new ElementAccessSyntax(target, array.OpenBracket, new SeparatedList<ExpressionSyntax>([length]), array.CloseBracket);

        ExpressionSyntax? Value(SeparatedList<SyntaxToken> names)
        {
            object? found = Lookup(names[0].ValueText);
            if (found is null or StructSymbol or TypeParameterSymbol or ModuleNameSymbol)
            {
                // Of a module only a variable or a constant can be indexed.
                if (names.Count == 1 || found is TypeParameterSymbol || (names.Count > 1 && ModuleNamed(names, names.Count - 1) is { } module && MembersOf(module, names[^1].ValueText, out _) is [StructSymbol]))
                {
                    return null;
                }
            }

            ExpressionSyntax value = new NameExpressionSyntax(names[0]);
            for (int i = 1; i < names.Count; i++)
            {
                SyntaxToken name = names[i];
                value = new MemberAccessSyntax(value, new SyntaxToken(name.Source, SyntaxKind.Dot, name.Start, name.Start, name.Start, default), name, null);
            }

            return value;
        }
    }

    /// <summary>
    /// The object of a type known while compiling. The module keeps it in a variable from the first time, so that
    /// afterwards it costs a read and a comparison.
    /// </summary>
    private BoundExpression TypeObject(SyntaxNode syntax, TypeSymbol type)
    {
        type = type.WithoutViews;
        if (type.IsOpen() && GenericAround is { IsGenericDefinition: true } definition)
        {
            // Which one it is, each instance knows.
            definition.Generic!.Shared.IsExact = true;
        }

        if (type.IsOpen())
        {
            // Code that never runs: nothing keeps it.
            return new BoundConversion(syntax, CallOf(syntax, IntrinsicFunctions.TypeNamed, new BoundStringLiteral(syntax, "")), TypeClass.Type, isExplicit: false, null);
        }

        BoundExpression kept = new BoundVariableExpression(syntax, _owner.TypeObjectOf(type));
        BoundExpression made = CallOf(syntax, IntrinsicFunctions.TypeNamed, new BoundStringLiteral(syntax, SharedNames.Of(type)));
        var test = new BoundBinary(syntax, BinaryOperator.Equal, kept, new BoundLiteral(syntax, new ConstantValue(kept.Type, 0)), TypeSymbol.Bool, null);
        MarkValueBranches();
        return Narrow(new BoundConditional(syntax, test, new BoundAssignment(syntax, kept, new BoundConversion(syntax, made, kept.Type, isExplicit: false, null)), kept, kept.Type));
    }

    /// <summary>The name of the type of an expression that <see cref="TypeObject"/> made; null for others.</summary>
    private static string? TypeIn(BoundExpression expression) =>
        expression is BoundConditional { WhenTrue: BoundAssignment { Value: BoundConversion { Operand: BoundCall { Arguments: [BoundStringLiteral name] } call } } }
            && call.Function == IntrinsicFunctions.TypeNamed ? name.Value : null;

    // Members of Type, and of what its lists have.

    private static bool IsReflectionClass(TypeSymbol type) =>
        type.Class is { IsOfReflection: true };

    /// <summary>Whether a class of reflection has a member that is not one of its fields.</summary>
    private static bool IsReflectionMember(TypeSymbol type, string name) =>
        IsReflectionClass(type) && (name is "attributes" or "attribute"
            || (type.Class!.StandardName == "Type" && (name == "isSubtypeOf" || Array.Exists(s_typeLists, l => l.Name == name)))
            || (type.Class.StandardName == "FieldInfo" && name == "read"));

    /// <summary><c>t.fields</c>, <c>t.attributes</c>…; null for a field of the object.</summary>
    private BoundExpression? BindReflectionProperty(SyntaxNode syntax, BoundExpression receiver, string name, SyntaxToken nameToken)
    {
        if (!IsReflectionMember(receiver.Type, name))
        {
            return null;
        }

        if (name == "attributes")
        {
            FunctionSymbol all = _owner.AllAttributes();
            return CallOf(syntax, all, new BoundConversion(syntax, receiver, TypeSymbol.Environment, isExplicit: false, null));
        }

        int list = Array.FindIndex(s_typeLists, l => l.Name == name);
        if (list < 0)
        {
            Error(Codes.NotSupportedYet, nameToken, $"{name} as a value");
            return new BoundErrorExpression(syntax);
        }

        // What it gives depends on who asks: only what this code could use.
        string around = _struct is { IsExtension: false } owner ? SharedNames.OfDefinition(owner) : "";
        var asker = new BoundStringLiteral(syntax, $"{_owner.PackageOfNames}|{_owner.Names.Name}|{around}");
        BoundExpression found = CallOf(syntax, IntrinsicFunctions.TypeMembers, receiver, new BoundLiteral(syntax, ConstantValue.Integer(TypeSymbol.I32, (ulong)list)), asker);
        return new BoundConversion(syntax, found, _owner.Module.Standard(s_typeLists[list].Of)!.Type.ArrayOf.As(ViewKind.Readonly), isExplicit: false, null);
    }

    /// <summary><c>t.isSubtypeOf(other)</c> and <c>f.read(object)</c>; null for others.</summary>
    private BoundExpression? BindReflectionCall(InvocationSyntax syntax, MemberAccessSyntax member, BoundExpression receiver, string name, IReadOnlyList<ArgumentSyntax> arguments)
    {
        if (!IsReflectionMember(receiver.Type, name))
        {
            return null;
        }

        if (name == "attribute")
        {
            Error(Codes.NotSupportedYet, member.Name, "attribute without the class of the attribute, as in attribute<Range>()");
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        if (name is not ("isSubtypeOf" or "read"))
        {
            BoundExpression list = BindReflectionProperty(member, receiver, name, member.Name)!;
            Error(Codes.NotAFunction, member, TextOf(member));
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(list.Syntax);
        }

        bool reads = name == "read";
        if (!PlainArguments(arguments, 1))
        {
            Error(Codes.ArgumentCount, syntax, $"{receiver.Type.Name}.{name}", 1, arguments.Count);
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        // A field is only read, so an object that can only be read will do; and for a static one, null.
        TypeSymbol expected = reads ? TypeSymbol.Any.As(ViewKind.Readonly).Nullable : TypeClass.Type;
        BoundExpression argument = BindConverted((ExpressionSyntax)arguments[0].Value, expected);
        if (argument.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        BoundExpression call = CallOf(syntax, reads ? IntrinsicFunctions.FieldRead : IntrinsicFunctions.TypeIsSubtypeOf, receiver, argument);
        return reads ? new BoundConversion(syntax, call, TypeSymbol.Any.As(ViewKind.Readonly).Nullable, isExplicit: false, null) : call;
    }

    /// <summary>
    /// <c>x.attribute&lt;Range&gt;()</c>: the attribute of that class, or of one that derives from it, made now; null when there is none.
    /// </summary>
    private BoundExpression BindReflectionAttribute(InvocationSyntax syntax, MemberAccessSyntax member, BoundExpression receiver, TypeArgumentListSyntax typeArguments)
    {
        if (typeArguments.Arguments.Items is not [TypeSyntax written] || syntax.Arguments.Arguments.Count != 0)
        {
            bool isCount = typeArguments.Arguments.Count != 1;
            Error(isCount ? Codes.TypeArgumentCount : Codes.ArgumentCount, isCount ? typeArguments : syntax, "attribute", isCount ? 1 : 0, isCount ? typeArguments.Arguments.Count : syntax.Arguments.Arguments.Count);
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        TypeSymbol type = BindValueType(written);
        if (type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        StructSymbol attribute = _owner.Module.Types.Attribute!;
        if (!(type.Class is { } wanted && (wanted == attribute || wanted.AllInterfaces.Contains(attribute)))
            && !(type.Parameter is { } parameter && (parameter.Interfaces.Contains(attribute) || parameter.Base?.AllInterfaces.Contains(attribute) == true)))
        {
            Error(Codes.NotAnAttribute, written, type.Name);
            return new BoundErrorExpression(syntax);
        }

        TypeSymbol maker = _owner.Module.FunctionType([], [], attribute.Type).Nullable;
        BoundExpression pointer = CallOf(syntax, IntrinsicFunctions.AttributeFind, new BoundConversion(syntax, receiver, TypeSymbol.Environment, isExplicit: false, null), TypeObject(written, type));
        (BoundExpression read, BoundExpression? store) = Once(MakerOf(syntax, pointer, maker));
        BoundExpression made = CallMaker(syntax, Narrow(read), attribute);
        TypeSymbol result = type.WithoutViews.Nullable;
        made = type.Class == attribute ? new BoundConversion(syntax, made, result, isExplicit: false, null)
            : new BoundConversion(syntax, made, result, isExplicit: true, null, TypeCheck.Trap);
        MarkValueBranches();
        var chosen = new BoundConditional(syntax, NotNull(syntax, read), made, new BoundLiteral(syntax, new ConstantValue(result, 0)), result);
        return store is null ? chosen : new BoundSequence(syntax, [store], chosen);
    }

    /// <summary>A function that makes an attribute, as a value: it has no environment.</summary>
    private static BoundExpression MakerOf(SyntaxNode syntax, BoundExpression pointer, TypeSymbol type) =>
        new BoundAggregate(syntax, type, [pointer, new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Environment, 0))], []);

    private static BoundExpression CallMaker(SyntaxNode syntax, BoundExpression maker, StructSymbol attribute) =>
        new BoundValueCall(syntax, maker.Type.Invoker, [], [], maker);

    /// <summary>The body of the function that makes all the attributes of an object of reflection, its parameter.</summary>
    internal BoundBlock BindAllAttributes(SyntaxNode syntax, FunctionSymbol function)
    {
        StructSymbol attribute = _owner.Module.Types.Attribute!;
        TypeSymbol array = attribute.Type.ArrayOf;
        var of = new BoundVariableExpression(syntax, function.Parameters[0]);
        LocalSymbol count = Local("<count>", TypeSymbol.I32), made = Local("<attributes>", array), index = Local("<index>", TypeSymbol.I32);
        TypeSymbol maker = _owner.Module.FunctionType([], [], attribute.Type);
        BoundExpression each = MakerOf(syntax, CallOf(syntax, IntrinsicFunctions.AttributeAt, of, Read(index)), maker);
        var store = new BoundExpressionStatement(syntax, new BoundAssignment(syntax, new BoundElementAccess(syntax, Read(made), Read(index)), CallMaker(syntax, each, attribute)));
        LoopContext loop = EnterLoop(null);
        LeaveLoop();
        return new BoundBlock(syntax,
        [
            new BoundLocalDeclaration(syntax, count, CallOf(syntax, IntrinsicFunctions.AttributeCount, of)),
            new BoundLocalDeclaration(syntax, made, new BoundNewArray(syntax, array, Read(count))),
            new BoundForRange(syntax, index, Zero(syntax), Read(count), isInclusive: false, new BoundBlock(syntax, [store]), loop.Break, loop.Continue),
            new BoundReturn(syntax, new BoundConversion(syntax, Read(made), function.ReturnType, isExplicit: false, null)),
        ]);

        LocalSymbol Local(string name, TypeSymbol type) => new(name, Source, default, type, isMutable: false);

        BoundExpression Read(LocalSymbol local) => new BoundVariableExpression(syntax, local);
    }
}
