using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>The members that extensions give a type, looked for only when it has none of the name.</summary>
internal sealed partial class Binder
{
    /// <summary>What <see cref="Lookup"/> gives in an extension for a member of a type of the language, which has no symbol.</summary>
    private static readonly object s_languageMember = new();

    private static readonly HashSet<string> s_listMembers =
        ["length", "isEmpty", "first", "last", "add", "insert", "pop", "clear", "reserve", "removeAt", "removeSwap", "toArray"];

    private static readonly HashSet<string> s_arrayMembers = ["length", "isEmpty", "first", "last", "fill", "copyTo", "toArray"];

    private static readonly HashSet<string> s_mapMembers = ["length", "isEmpty", "get", "add", "containsKey", "remove", "clear"];

    private static readonly HashSet<string> s_setMembers = ["length", "isEmpty", "add", "contains", "remove", "clear"];

    private static readonly HashSet<string> s_stringMembers =
        ["byteLength", "isEmpty", "charCount", "contains", "startsWith", "endsWith", "indexOf", "slice", "chars", "fromChars", "fromBytes"];

    private static readonly HashSet<string> s_numberMembers = ["Min", "Max", "abs", "sign", "min", "max", "clamp", "pow", "parse", "tryParse"];

    private static readonly HashSet<string> s_integerMembers =
        ["mod", "countOnes", "leadingZeros", "trailingZeros", "rotateLeft", "rotateRight", "reverseBytes", "isPowerOfTwo"];

    private static readonly HashSet<string> s_floatMembers =
    [
        "Epsilon", "Infinity", "NaN", "isNaN", "isFinite", "isNear", "floor", "ceil", "round", "truncate", "sqrt", "exp", "log", "sin", "cos", "tan",
        "asin", "acos", "atan", "atan2", "lerp", "toRadians", "toDegrees", "toBits", "fromBits",
    ];

    private static readonly HashSet<string> s_charMembers =
        ["isLetter", "isDigit", "isWhitespace", "isUpper", "isLower", "toUpper", "toLower", "digitValue"];

    /// <summary>The struct, the enum, the class or the interface that a program declares; null for a type of the language, lists and maps among them.</summary>
    internal static StructSymbol? DeclaredOwner(TypeSymbol type) => (type.Struct ?? type.Class) is { IsOfLanguage: false } owner ? owner : null;

    /// <summary>Whether a type has a member of the name without any extension, also one of the language that is not built yet.</summary>
    internal static bool HasMember(TypeSymbol type, string name) =>
        name is "equals" or "hash" or "toString"
        || (type.Parameter is { } parameter ? parameter.OwnerOf(name) is not null
            : DeclaredOwner(type) is { } owner ? owner.Lookup(name).Count > 0 || (owner.IsFlags && name == "has") || IsReflectionMember(type, name)
            : IsLanguageMember(type, name));

    private static bool IsLanguageMember(TypeSymbol type, string name)
    {
        if (name == ModuleBinder.IndexerName)
        {
            return type.IsArray || type.IsFixedArray || type.IsSpan || type.IsList || type.IsMap;
        }

        return name == "contentEquals" && IsCollection(type) ? true
            : type.IsList ? s_listMembers.Contains(name) || s_laterListMembers.Contains(name)
            : type.IsMap ? s_mapMembers.Contains(name) || s_laterMapMembers.Contains(name)
            : type.IsSet ? s_setMembers.Contains(name) || s_laterSetMembers.Contains(name)
            : type.IsArray || type.IsFixedArray || type.IsSpan ? s_arrayMembers.Contains(name) || s_laterListMembers.Contains(name) || s_laterSpanMembers.Contains(name)
            : type.IsGenerator ? name is "next" or "cancel"
            : type.IsCoroutine ? s_coroutineMembers.Contains(name)
            : type.IsString ? s_stringMembers.Contains(name) || s_laterStringMembers.Contains(name) || name == "compareTo"
            : type.IsNumeric ? s_numberMembers.Contains(name) || (type.IsFloat ? s_floatMembers : s_integerMembers).Contains(name) || name == "compareTo"
            : type == TypeSymbol.Char ? s_charMembers.Contains(name) || name == "compareTo"
            : type.IsTuple && type.ElementNames.Contains(name);
    }

    /// <summary>
    /// The members of the name that extensions give the type, once it has none itself: those of the extensions of the
    /// nearest type, its own before its parents' and its interfaces', and one written for exactly the type before a
    /// generic one. Null for none.
    /// </summary>
    private IReadOnlyList<Symbol>? ExtensionMembers(SyntaxNode syntax, TypeSymbol type, string name)
    {
        if (!_owner.IsExtensionName(name))
        {
            return null;
        }

        if (IsInstance && (Recorded(syntax, name) ?? (syntax is InvocationSyntax call ? Recorded(Unparenthesize(call.Target), name) : null)) is { } recorded)
        {
            // What the definition chose, also when the actual type has a member of the name or a nearer extension.
            return recorded.Owner is { IsExtension: true } ? [(Symbol?)recorded.Property ?? recorded] : null;
        }

        return HasMember(type, name) ? null : NearestExtensionMembers(type, name);
    }

    private IReadOnlyList<Symbol>? NearestExtensionMembers(TypeSymbol type, string name)
    {
        // Most uses find one: a list only for more.
        StructSymbol? first = null;
        List<StructSymbol>? fitting = null;
        Find(ModuleBinder.RootOf(type));
        StructSymbol? owner = type.Parameter is { } parameter ? parameter.Base : DeclaredOwner(type);
        for (StructSymbol? parent = type.Parameter is null ? owner?.Parent : owner; parent is not null; parent = parent.Parent)
        {
            Find(parent.Definition);
        }

        foreach (StructSymbol contract in owner?.AllInterfaces ?? [])
        {
            Find(contract.Definition);
        }

        foreach (StructSymbol constraint in type.Parameter?.Interfaces ?? [])
        {
            Find(constraint.Definition);
            foreach (StructSymbol contract in constraint.AllInterfaces)
            {
                Find(contract.Definition);
            }
        }

        if (!type.IsAny)
        {
            Find(TypeSymbol.Any.Class!);
        }

        if (fitting is null)
        {
            return first is null ? null : Seen(first);
        }

        var members = new List<Symbol>();
        foreach (StructSymbol extension in fitting)
        {
            if (!fitting.Exists(other => IsNearer(other, extension)))
            {
                members.AddRange(Seen(extension));
            }
        }

        return members;

        IReadOnlyList<Symbol> Seen(StructSymbol extension)
        {
            _owner.UseExtension(extension);
            return _owner.MembersSeen(extension, name);
        }

        void Find(object root)
        {
            foreach (StructSymbol extension in _owner.ExtensionsOf(root, name) ?? [])
            {
                if (ExtensionFor(extension, type) is not { } made || made == first || fitting?.Contains(made) == true)
                {
                    continue;
                }

                if (first is null)
                {
                    first = made;
                }
                else
                {
                    (fitting ??= [first]).Add(made);
                }
            }
        }

        static bool IsNearer(StructSymbol other, StructSymbol extension) =>
            other.Type.IsSameAs(extension.Type) ? other.Generic is null && extension.Generic is not null : extension.Type.IsAny || Conversions.IsUpcast(other.Type, extension.Type);
    }

    /// <summary>The extension with the type arguments that make it one of the type, of a parent or of an interface it has; null when none do.</summary>
    private StructSymbol? ExtensionFor(StructSymbol extension, TypeSymbol type)
    {
        type = type.Writable;
        if (extension.Generic is { } generic)
        {
            var deduction = new Deduction(generic.Context, ofOwner: true);
            deduction.Add(extension.Type, type);
            var arguments = new TypeSymbol[generic.Parameters.Length];
            for (int i = 0; i < arguments.Length; i++)
            {
                if (deduction.Types[i] is not { } argument)
                {
                    return null;
                }

                arguments[i] = argument;
            }

            if (deduction.Conflict is not null)
            {
                return null;
            }

            for (int i = 0; i < arguments.Length; i++)
            {
                if (!IsInstance && _owner.Unmet(generic.Parameters[i], arguments[i], generic.Parameters, arguments) is not null)
                {
                    return null;
                }
            }

            extension = _owner.Instantiate(extension, arguments);
        }

        // A T that its constraint lets only read is a view of itself.
        TypeSymbol seen = extension.Type.As(type.View);
        return type.IsSameAs(extension.Type) || Conversions.IsUpcast(type, seen) || Conversions.IsBoxing(type, seen) ? extension : null;
    }

    /// <summary>The value as the <c>this</c> of an extension: as it is, or as the parent or the interface that is extended.</summary>
    private BoundExpression AsExtended(BoundExpression receiver, StructSymbol extension, SyntaxNode syntax)
    {
        // An interface that a default method or generic code only looks through is no object yet.
        BoundExpression value = ValueBehind(receiver) ?? receiver;
        return value.Type.Writable.IsSameAs(extension.Type) ? value : Convert(value, extension.Type.As(value.Type.View), syntax, isExplicit: false);
    }

    /// <summary>The only property among the members that extensions give, or null after reporting several.</summary>
    private PropertySymbol? ExtensionProperty(SyntaxNode syntax, string name, IReadOnlyList<Symbol> added)
    {
        if (Recorded(syntax, name)?.Property is { } recorded)
        {
            return recorded;
        }

        if (added.Count > 1)
        {
            Error(Codes.AmbiguousCall, syntax, Shown(added[0]), Shown(added[1]));
            return null;
        }

        var property = (PropertySymbol)added[0];
        Record(syntax, name, (property.Getter ?? property.Setter)!);
        return property;

        static string Shown(Symbol member) => member is FunctionSymbol function ? function.Display : Display((PropertySymbol)member);
    }

    /// <summary><c>x.m</c>, where <c>m</c> comes from an extension.</summary>
    private BoundExpression BindExtensionMember(MemberAccessSyntax syntax, BoundExpression receiver, string name, SyntaxToken nameToken, IReadOnlyList<Symbol> added)
    {
        if (added.Any(m => m is PropertySymbol))
        {
            if (ExtensionProperty(syntax, name, added) is not { } property)
            {
                return new BoundErrorExpression(syntax);
            }

            if (property.IsStatic)
            {
                Error(Codes.StaticThroughValue, nameToken, name, property.Owner.Name);
                return new BoundErrorExpression(syntax);
            }

            return BindProperty(syntax, receiver, property, [], nameToken);
        }

        foreach (Symbol member in added)
        {
            var function = (FunctionSymbol)member;
            if (function.FunctionKind != FunctionKind.Method)
            {
                Error(Codes.StaticThroughValue, nameToken, name, function.Owner!.Name);
                return new BoundErrorExpression(syntax);
            }

            if (!CanSee(function, function.Owner!, function.IsPrivate, isProtected: false, nameToken))
            {
                return new BoundErrorExpression(syntax);
            }
        }

        return BindMethodValue(syntax, receiver, name, added, _memberTarget);
    }

    /// <summary><c>x.m(…)</c>, where <c>m</c> comes from an extension: a method, or a property whose value is called.</summary>
    private BoundExpression BindExtensionCall(InvocationSyntax syntax, MemberAccessSyntax member, BoundExpression receiver, string name, IReadOnlyList<Symbol> added) =>
        added.Any(m => m is PropertySymbol)
            ? BindValueCall(syntax, BindExtensionMember(member, receiver, name, member.Name, added))
            : BindCall(syntax, name, added, Inputs(syntax.Arguments.Arguments.Items), receiver);

    /// <summary><c>T.m(…)</c>, where <c>m</c> comes from an extension.</summary>
    private BoundExpression BindStaticExtensionCall(InvocationSyntax syntax, MemberAccessSyntax member, string name, IReadOnlyList<Symbol> added, bool deduces) =>
        added.Any(m => m is PropertySymbol)
            ? BindValueCall(syntax, BindStaticExtensionMember(member, name, added))
            : BindCall(syntax, name, added, Inputs(syntax.Arguments.Arguments.Items), receiver: null, deducesOwner: deduces);

    /// <summary><c>T.m</c>, where <c>m</c> comes from an extension.</summary>
    private BoundExpression BindStaticExtensionMember(MemberAccessSyntax syntax, string name, IReadOnlyList<Symbol> added)
    {
        if (added.Any(m => m is PropertySymbol))
        {
            if (ExtensionProperty(syntax, name, added) is not { } property)
            {
                return new BoundErrorExpression(syntax);
            }

            if (!property.IsStatic)
            {
                Error(Codes.InstanceThroughType, syntax.Name, name, property.Owner.Name);
                return new BoundErrorExpression(syntax);
            }

            return BindProperty(syntax, null, property, [], syntax.Name);
        }

        foreach (Symbol member in added)
        {
            var function = (FunctionSymbol)member;
            if (function.FunctionKind != FunctionKind.Static)
            {
                Error(Codes.InstanceThroughType, syntax.Name, name, function.Owner!.Name);
                return new BoundErrorExpression(syntax);
            }

            if (!CanSee(function, function.Owner!, function.IsPrivate, isProtected: false, syntax.Name))
            {
                return new BoundErrorExpression(syntax);
            }
        }

        return ChooseFunction(syntax, name, added, _memberTarget) is { } chosen ? PlainFunctionValue(syntax, chosen) : new BoundErrorExpression(syntax);
    }

    /// <summary>
    /// The functions that extensions give a type named before a dot without its type arguments, as in
    /// <c>Pool.of(x)</c>: those of the generic extensions of every instance of it, whose arguments the call deduces.
    /// </summary>
    private IReadOnlyList<Symbol>? OpenExtensionMembers(StructSymbol definition, string name)
    {
        List<Symbol>? members = null;
        foreach (StructSymbol extension in _owner.ExtensionsOf(definition, name) ?? [])
        {
            if (extension.Generic is not null)
            {
                _owner.UseExtension(extension);
                (members ??= []).AddRange(_owner.MembersSeen(extension, name).OfType<FunctionSymbol>());
            }
        }

        return members;
    }

    /// <summary>
    /// The type of the language that is named before a dot, such as <c>int</c> or <c>List&lt;int&gt;</c>, when some
    /// extension has a member of the name after it; null otherwise.
    /// </summary>
    private TypeSymbol? LanguageTarget(ExpressionSyntax syntax, string member)
    {
        if (!_owner.IsExtensionName(member))
        {
            return null;
        }

        switch (Unparenthesize(syntax))
        {
            case NameExpressionSyntax { Name: { IsMissing: false } name } when Lookup(name.ValueText) is null:
                return TypeSymbol.FromName(name.ValueText);
            case GenericNameExpressionSyntax { Name.ValueText: "List" or "Set" or "Span" or "Map" } generic when Lookup(generic.Name.ValueText) is null:
            {
                int count = generic.Name.ValueText == "Map" ? 2 : 1;
                if (generic.TypeArguments.Arguments.Count != count || BindTypeArguments(generic.TypeArguments) is not { } arguments)
                {
                    return null;
                }

                return generic.Name.ValueText switch
                {
                    "List" => arguments[0].ListOf,
                    "Set" => arguments[0].SetOf,
                    "Span" => arguments[0].SpanOf,
                    _ => arguments[0].MapOf(arguments[1]),
                };
            }

            default:
                return null;
        }
    }

    /// <summary>In an extension of a type of the language, <c>length</c> alone as <c>this.length</c>: the same syntax each time it is bound.</summary>
    private MemberAccessSyntax ThisMember(NameExpressionSyntax syntax)
    {
        if (!_owner.ThisMembers.TryGetValue(syntax, out MemberAccessSyntax? made))
        {
            made = new MemberAccessSyntax(
                new KeywordExpressionSyntax(SyntaxKind.ThisExpression, syntax.Name),
                new SyntaxToken(syntax.Name.Source, SyntaxKind.Dot, syntax.Name.Start, syntax.Name.Start, syntax.Name.Start, default), syntax.Name, null);
            _owner.ThisMembers.Add(syntax, made);
        }

        return made;
    }

    /// <summary>
    /// The conversions that extensions of the type of a value, or of the type it converts to, declare. They are
    /// written: an extension has no implicit ones.
    /// </summary>
    private IReadOnlyList<Symbol> ExtensionConversions(TypeSymbol from, TypeSymbol to)
    {
        IReadOnlyList<Symbol> source = from.HasValue ? NearestExtensionMembers(from.NonNull, ModuleBinder.ConversionName) ?? [] : [];
        IReadOnlyList<Symbol> target = NearestExtensionMembers(to, ModuleBinder.ConversionName) ?? [];
        return target.Count == 0 ? source : source.Count == 0 ? target : [.. source.Union(target)];
    }
}
