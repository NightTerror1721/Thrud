using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Binding;

/// <summary>
/// The operators and the conversions of a type: static functions of it, whose names no program can write.
/// </summary>
internal sealed partial class ModuleBinder
{
    /// <summary>The name of every conversion that a type declares; their parameter and their result tell them apart.</summary>
    internal const string ConversionName = "operator T";

    /// <summary>The operators declared, without those of instances, until their signatures are checked.</summary>
    private readonly List<FunctionSymbol> _operators = [];

    /// <inheritdoc cref="TypePool.HasOperators"/>
    internal bool HasOperators => _module.Types.HasOperators;

    /// <inheritdoc cref="TypePool.ConversionTargets"/>
    internal HashSet<StructSymbol>? ConversionTargets => _module.Types.ConversionTargets;

    private void DeclareOperator(StructSymbol structure, OperatorDeclarationSyntax syntax)
    {
        if (structure.IsInterface)
        {
            Error(Codes.InterfaceMember, syntax.OperatorKeyword, "operators");
            return;
        }

        if (structure.IsExtension && (syntax.OperatorToken is not null || syntax.IsImplicit))
        {
            Error(Codes.ExtensionMember, (SyntaxElement?)syntax.OperatorToken ?? syntax.ConversionType!, syntax.IsImplicit ? "implicit conversions" : "operators");
            return;
        }

        Modifiers modifiers = CheckModifiers(syntax, Modifiers.None);
        string text = syntax.OperatorToken?.Text ?? "";
        string? wrong = syntax.OperatorToken?.Kind switch
        {
            SyntaxKind.EqualsEquals or SyntaxKind.BangEquals => "cannot be defined: it comes from equals",
            SyntaxKind.Less or SyntaxKind.LessEquals or SyntaxKind.Greater or SyntaxKind.GreaterEquals => "cannot be defined: it comes from compareTo, of Comparable<T>",
            SyntaxKind.Bang or SyntaxKind.DotDot or SyntaxKind.DotDotEquals => "cannot be defined",
            not (SyntaxKind.PlusPlus or SyntaxKind.MinusMinus) when syntax.Fixity is { } fixity => $"has no {fixity.ValueText} form",
            _ => null,
        };
        if (wrong is not null)
        {
            Error(Codes.InvalidOperator, syntax.OperatorToken!, text, structure.Name, wrong);
            return;
        }

        string name = syntax.OperatorToken is null ? ConversionName : syntax.Fixity is { } form ? $"operator {form.ValueText} {text}" : "operator " + text;
        SyntaxElement at = (SyntaxElement?)syntax.OperatorToken ?? syntax.ConversionType!;
        var function = new FunctionSymbol(name, Source, at.Span, syntax, modifiers.Has(Modifiers.Public) && structure.IsPublic)
        {
            Owner = structure,
            IsPrivate = modifiers.Has(Modifiers.Private),
            FunctionKind = FunctionKind.Static,
            ExportName = $"{structure.ExportPrefix}.{name}",
        };
        Link(structure, function, []);
        if (syntax.Body is null)
        {
            Error(Codes.FunctionNeedsBody, at, name);
        }

        structure.Add(function);
        Register(function);
        DeclareMemberAttributes(structure, syntax.Attributes, AttributeTarget.Function, function, syntax);
        if (structure.Completer is null)
        {
            _operators.Add(function);
            _module.Types.HasOperators = true;
            structure.HasConversions |= function.IsConversion;
        }
    }

    /// <summary>Checks the signatures of the operators, once every type has its constructors.</summary>
    private void CheckOperators()
    {
        foreach (FunctionSymbol function in _operators)
        {
            var syntax = (OperatorDeclarationSyntax)function.Declaration!;
            IReadOnlyList<ParameterSymbol> parameters = function.Parameters;
            if (function.ReturnType.IsError || parameters.Any(p => p.Type.IsError))
            {
                continue;
            }

            if (function.IsConversion)
            {
                if ((function.ReturnType.Struct ?? function.ReturnType.Class) is { } made)
                {
                    (_module.Types.ConversionTargets ??= []).Add(made.Definition);
                }

                if (!function.IsImplicit && function.ReturnType.Class is { IsOfLanguage: true })
                {
                    Error(Codes.NotSupportedYet, syntax.ConversionType!, "an explicit conversion to a collection");
                }
                else if (WrongConversion(function) is { } reason)
                {
                    Error(Codes.InvalidConversion, syntax.ConversionType!, parameters.Count > 0 ? parameters[0].Type.Name : "nothing", function.ReturnType.Name, reason);
                }
            }
            else if (WrongOperator(function, syntax) is { } reason)
            {
                Error(Codes.InvalidOperator, syntax.OperatorToken!, syntax.OperatorToken!.Text, function.Owner!.Name, reason);
            }
        }
    }

    /// <summary>Why the signature of an operator is not valid; null when it is.</summary>
    private static string? WrongOperator(FunctionSymbol function, OperatorDeclarationSyntax syntax)
    {
        StructSymbol owner = function.Owner!;
        IReadOnlyList<ParameterSymbol> parameters = function.Parameters;
        SyntaxKind kind = syntax.OperatorToken!.Kind;
        bool changes = syntax.Fixity is not null, isStep = !changes && kind is SyntaxKind.PlusPlus or SyntaxKind.MinusMinus;
        if (changes || isStep || kind == SyntaxKind.Tilde ? parameters.Count != 1 : parameters.Count != 2 && !(kind == SyntaxKind.Minus && parameters.Count == 1))
        {
            return changes || isStep || kind == SyntaxKind.Tilde ? "takes one parameter" : kind == SyntaxKind.Minus ? "takes one or two parameters" : "takes two parameters";
        }

        if (changes)
        {
            return parameters[0].RefKind != RefKind.Ref || !IsOf(parameters[0].Type, owner) ? $"takes one parameter, 'ref x: {owner.Name}'"
                : owner.IsReadonly ? "changes its value, and those of a readonly type cannot change: only the step can be defined"
                : null;
        }

        if (WrongParameters(parameters) is { } wrong)
        {
            return wrong;
        }

        if (!parameters.Any(p => IsOf(p.Type, owner)))
        {
            return $"needs a parameter of type {owner.Name}";
        }

        if (function.ReturnType.IsVoid)
        {
            return "must give a value";
        }

        if (isStep && !function.ReturnType.IsSameAs(parameters[0].Type))
        {
            return $"must give a {parameters[0].Type.Name}, as it takes";
        }

        return owner.IsFlags && kind is SyntaxKind.Amp or SyntaxKind.Bar or SyntaxKind.Caret or SyntaxKind.Tilde && parameters.All(p => IsOf(p.Type, owner))
            ? "is the one that every [Flags] enum has"
            : null;
    }

    private static string? WrongParameters(IReadOnlyList<ParameterSymbol> parameters) =>
        parameters.Any(p => p.RefKind is RefKind.Ref or RefKind.Out) ? "cannot take ref or out parameters"
        : parameters.Any(p => p.IsParams || p.HasDefault) ? "cannot have params or default values"
        : null;

    /// <summary>Why a conversion is not valid; null when it is.</summary>
    private static string? WrongConversion(FunctionSymbol function)
    {
        StructSymbol owner = function.Owner!;
        if (function.Parameters is not [var parameter])
        {
            return "it takes one parameter";
        }

        (TypeSymbol from, TypeSymbol to) = (parameter.Type, function.ReturnType);
        if (WrongParameters(function.Parameters) is { } wrong)
        {
            return "it " + wrong;
        }

        if (from.IsNullable || to.IsNullable)
        {
            return "neither can be nullable, since a value converts to its nullable type by itself";
        }

        if (!IsOf(from, owner) && !IsOf(to, owner))
        {
            return $"one of the two must be {owner.Name}, which declares it";
        }

        if (HasConversion(from, to) || HasConversion(to, from))
        {
            return "the language already converts one to the other";
        }

        if (function.IsImplicit)
        {
            return IsInterface(from) || IsInterface(to) ? "an implicit one cannot take or give an interface" : null;
        }

        if (to.Struct is null && to.Class is null && TypeSymbol.FromName(to.Name) is null && to.Parameter is null)
        {
            return "no 'T(x)' can name this type, so it must be implicit";
        }

        StructSymbol? made = to.Struct ?? to.Class;
        IEnumerable<FunctionSymbol> constructors = made?.AutomaticConstructor is { } automatic ? [automatic] : made?.Constructors ?? [];
        return constructors.Any(c => c.Parameters.Count > 0 && c.Parameters[0].Type.IsSameAs(from) && c.Parameters.Skip(1).All(p => p.HasDefault))
            ? $"'{to.Name}(x)' already calls the constructor that takes a {from.Name}"
            : null;
    }

    private static bool HasConversion(TypeSymbol from, TypeSymbol to) =>
        Conversions.Classify(from, to) != ConversionKind.None || Conversions.IsBoxing(from, to) || VariantTypes.ValueConverts(from, to) || Binder.IsSpanSource(from, to);

    private static bool IsInterface(TypeSymbol type) => type.Class is { IsInterface: true };

    private static bool IsOf(TypeSymbol type, StructSymbol owner) => owner.IsExtension ? type.IsSameAs(owner.Type) : (type.Struct ?? type.Class) == owner;
}
