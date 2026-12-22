using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Binding;

/// <summary>From where a declaration can be used, each level wider than the one before.</summary>
internal enum Visibility : byte
{
    Private,
    Internal,
    Public,
}

/// <summary>
/// Visibility: what a declaration can mention, which whoever sees it must see too, and that of the members that
/// override or implement others.
/// </summary>
internal sealed partial class ModuleBinder
{
    /// <summary>The word of visibility of a declaration; none is the visibility by default.</summary>
    private static Modifiers Written(SyntaxNode? declaration)
    {
        foreach (SyntaxToken modifier in (declaration as DeclarationSyntax)?.Modifiers.Items ?? [])
        {
            Modifiers word = modifier.Kind switch
            {
                SyntaxKind.PublicKeyword => Modifiers.Public,
                SyntaxKind.PrivateKeyword => Modifiers.Private,
                SyntaxKind.InternalKeyword => Modifiers.Internal,
                SyntaxKind.ProtectedKeyword => Modifiers.Protected,
                _ => Modifiers.None,
            };
            if (word != Modifiers.None)
            {
                return word;
            }
        }

        return Modifiers.None;
    }

    private static Visibility VisibilityOf(StructSymbol type)
    {
        type = type.Definition;
        return type.IsOfLibrary || type.IsOfLanguage || type.StandardName is not null || type.Declaration is null ? Visibility.Public : LevelOf(Written(type.Declaration), Visibility.Public);
    }

    /// <summary>The level of a word, never beyond that of what contains the declaration: a protected member is seen by the subclasses wherever they are.</summary>
    private static Visibility LevelOf(Modifiers word, Visibility around) => word switch
    {
        Modifiers.Private => Visibility.Private,
        Modifiers.Public or Modifiers.Protected => around,
        _ => around < Visibility.Internal ? around : Visibility.Internal,
    };

    /// <summary>The first type in one that is seen from less places than <paramref name="level"/>; null when none is.</summary>
    private static StructSymbol? HiddenIn(TypeSymbol? type, Visibility level)
    {
        if (type is null)
        {
            return null;
        }

        type = type.WithoutViews;
        if (type.IsNullable)
        {
            return HiddenIn(type.Underlying, level);
        }

        if (type.IsTuple)
        {
            return First(type.Elements, level);
        }

        if (type.IsArray || type.IsFixedArray || type.IsSpan)
        {
            return HiddenIn(type.ElementType, level);
        }

        if (type.Signature is { } signature)
        {
            return First(signature.Parameters, level) ?? HiddenIn(signature.Result, level);
        }

        if ((type.Struct ?? type.Class) is not { } structure)
        {
            return null;
        }

        return structure.IsOfLanguage ? First([structure.ListElement, structure.MapKey, structure.MapValue, structure.GeneratorElement, structure.CoroutineResult], level)
            : VisibilityOf(structure) < level ? structure
            : structure.Generic is { } generic && !structure.IsGenericDefinition ? First(generic.Arguments, level)
            : null;

        static StructSymbol? First(IReadOnlyList<TypeSymbol?> types, Visibility level)
        {
            for (int i = 0; i < types.Count; i++)
            {
                if (HiddenIn(types[i], level) is { } found)
                {
                    return found;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Whoever sees a declaration sees the types that it mentions. A module with nothing public and no private type,
    /// as most are, has nothing to check.
    /// </summary>
    private void CheckVisibility()
    {
        Visibility lowest = _module.Structs.Exists(s => VisibilityOf(s) == Visibility.Private) ? Visibility.Internal : Visibility.Public;
        foreach (StructSymbol structure in _module.Structs)
        {
            Visibility level = VisibilityOf(structure);
            if (level < lowest || structure.IsOfLibrary)
            {
                continue;
            }

            Check(structure, level, [structure.Parent?.Type, .. structure.Interfaces.Select(i => i.Type), .. structure.Cases.SelectMany(c => c.Fields.Select(f => f.Type)), .. ConstraintsOf(structure.Generic?.Parameters)]);
            CheckMembers(structure, level);
        }

        foreach (FunctionSymbol function in _module.Functions.Concat(_module.Generics))
        {
            if (function.Owner is null && function.Declaration is not null && LevelOf(Written(function.Declaration), Visibility.Public) is var level && level >= lowest)
            {
                Check(function, level, TypesOf(function));
            }
        }

        foreach (GlobalSymbol global in _module.Globals)
        {
            if (global is { Owner: null, Declaration: { } declaration } && LevelOf(Written(declaration), Visibility.Public) is var level && level >= lowest)
            {
                Check(global, level, [global.Type]);
            }
        }

        foreach (ConstantSymbol constant in _module.Constants)
        {
            if (LevelOf(Written(constant.Declaration), Visibility.Public) is var level && level >= lowest)
            {
                Check(constant, level, [constant.Type]);
            }
        }

        foreach (EventSymbol raised in _events)
        {
            if (raised.Owner is null && LevelOf(Written(raised.Declaration), Visibility.Public) is var level && level >= lowest)
            {
                Check(raised, level, [raised.Handler]);
            }
        }

        foreach (StructSymbol extension in _extensions)
        {
            Visibility extended = HiddenIn(extension.Type, Visibility.Internal) is not null ? Visibility.Private : HiddenIn(extension.Type, Visibility.Public) is not null ? Visibility.Internal : Visibility.Public;
            CheckMembers(extension, extended);
        }

        void CheckMembers(StructSymbol structure, Visibility around)
        {
            foreach (Symbol member in structure.Fields.Concat<Symbol>(structure.Members.Where(m => m is not FieldSymbol)).Concat(structure.Constructors))
            {
                (SyntaxNode? declaration, IEnumerable<TypeSymbol?> types) = member switch
                {
                    FieldSymbol field => (field.Declaration, [field.Type]),
                    GlobalSymbol { Declaration: { } written } global => (written, [global.Type]),
                    PropertySymbol property => (property.Declaration, [property.Type, .. (property.Getter ?? property.Setter)?.Parameters.Select(p => p.Type) ?? []]),
                    EventSymbol raised => (raised.Declaration, [raised.Handler]),
                    // What it overrides was checked.
                    FunctionSymbol { Property: null, Event: null, IsOverride: false, Declaration: { } written } function => ((SyntaxNode?)written, TypesOf(function)),
                    _ => (null, (IEnumerable<TypeSymbol?>)[]),
                };
                if (declaration is null)
                {
                    continue;
                }

                Visibility level = structure.IsInterface || declaration is OperatorDeclarationSyntax ? around : LevelOf(Written(declaration), around);
                if (level >= lowest)
                {
                    Check(member, level, types);
                }
            }
        }

        void Check(Symbol symbol, Visibility level, IEnumerable<TypeSymbol?> types)
        {
            foreach (TypeSymbol? type in types)
            {
                if (HiddenIn(type, level) is { } hidden)
                {
                    string name = symbol is FunctionSymbol { FunctionKind: FunctionKind.Constructor, Owner: { } owner } ? $"{owner.Name}.constructor" : symbol is FunctionSymbol function ? function.Name : symbol.Name;
                    Report(Codes.MentionsHidden, symbol.Location, name, Word(level), hidden.Name, Word(VisibilityOf(hidden)));
                    return;
                }
            }
        }

        static IEnumerable<TypeSymbol?> TypesOf(FunctionSymbol function) =>
            [.. function.Parameters.Select(p => p.Type), function.ReturnType, function.YieldType, .. ConstraintsOf(function.Generic?.Shared.Parameters.Skip(function.Generic.OwnStart))];

        static IEnumerable<TypeSymbol?> ConstraintsOf(IEnumerable<TypeParameterSymbol>? parameters) =>
            parameters?.SelectMany(p => p.Interfaces.Select(i => i.Type).Append(p.Base?.Type)) ?? [];
    }

    private void Report(DiagnosticDescriptor descriptor, TextSpan at, params object[] arguments) =>
        _diagnostics.Add(new Diagnostic(descriptor, _module.Tree.Source, at, arguments, []));

    private static string Word(Visibility level) => level switch
    {
        Visibility.Private => "private",
        Visibility.Internal => "internal",
        _ => "public",
    };

    // Members that take the place of others.

    /// <summary>The word that the visibility of a method comes from: its own, or that of what it overrides.</summary>
    private static Modifiers WordOf(FunctionSymbol method)
    {
        while (Written(method.Declaration) is var word)
        {
            if (word != Modifiers.None)
            {
                return word;
            }

            if (method.Owner is { IsInterface: true })
            {
                return Modifiers.Public;
            }

            if (!method.IsOverride || InheritedMethod(method.Owner!, method) is not { } above)
            {
                break;
            }

            method = above;
        }

        return Modifiers.Internal;
    }

    /// <summary>An override is seen from where the method that it overrides is, and says nothing of it or the same.</summary>
    private void TakeVisibility(FunctionSymbol inherited, FunctionSymbol method)
    {
        Modifiers above = WordOf(inherited);
        if (Written(method.Declaration) is var word && word == Modifiers.None)
        {
            SetVisibility(method, above == Modifiers.Public, above == Modifiers.Protected);
        }
        else if (word != above)
        {
            Report(Codes.OverrideVisibility, method.Location, method.Name, above.ToString().ToLowerInvariant(), inherited.Owner!.Name);
        }
    }

    /// <summary>The same for a member that implements one of an interface: it can also be seen from more places.</summary>
    private void TakeVisibility(StructSymbol structure, FunctionSymbol required, FunctionSymbol method)
    {
        if (method.Owner != structure || method.Declaration is null || method.IsOverride || structure.Completer is not null)
        {
            return;
        }

        Visibility asked = VisibilityOf(required.Owner!), around = VisibilityOf(structure);
        asked = asked < around ? asked : around;
        Modifiers word = Written(method.Declaration);
        if (word == Modifiers.None)
        {
            if (VisibilityOf(required.Owner!) == Visibility.Public)
            {
                SetVisibility(method, isPublic: true, isProtected: false);
            }
        }
        else if (word == Modifiers.Protected || LevelOf(word, around) < asked)
        {
            Report(Codes.OverrideVisibility, method.Location, method.Name, Word(asked), required.Owner!.Name);
        }
    }

    private static void SetVisibility(FunctionSymbol method, bool isPublic, bool isProtected)
    {
        method.IsPublic = isPublic && method.Owner!.IsPublic && !method.IsPrivate;
        method.IsProtected |= isProtected;
        if (method.Property is { } property)
        {
            property.IsProtected |= isProtected;
        }
    }
}
