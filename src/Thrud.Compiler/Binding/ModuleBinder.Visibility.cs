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
        bool isExtern = false;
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

            isExtern |= modifier.Kind == SyntaxKind.Identifier && modifier.ValueText == "extern";
        }

        // What the host implements is for the scripts, unless it says otherwise.
        return isExtern ? Modifiers.Public : Modifiers.None;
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

        foreach (FunctionSymbol function in _module.Functions.Concat(_module.Externs).Concat(_module.Generics))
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
        _diagnostics.Add(new Diagnostic(descriptor, Source, at, arguments, []));

    private static string Word(Visibility level) => level switch
    {
        Visibility.Private => "private",
        Visibility.Internal => "internal",
        _ => "public",
    };

    // Packages.

    /// <summary>
    /// Whether a symbol is of another package than the names of the code being bound, and not public. The code of a generic
    /// is bound with the names of its own module, so it still sees what is internal there.
    /// </summary>
    internal bool IsOfOtherPackage(Symbol symbol) => _context.Packages is { } packages && IsHidden(symbol, _names.Source, packages);

    /// <summary>The same for the class being completed, whatever code is being bound.</summary>
    private bool IsHiddenFrom(StructSymbol structure, Symbol symbol) => _context.Packages is { } packages && structure.Source is { } source && IsHidden(symbol, source, packages);

    private bool IsHidden(Symbol symbol, SourceText from, Dictionary<SourceText, string> packages) =>
        symbol.Source is { } source && source != from && packages.TryGetValue(source, out string? package) && packages.TryGetValue(from, out string? asks) && package != asks && IsInternal(symbol);

    /// <summary>Those that another package sees: all of them when all are of one package. Without any, the caller finds none.</summary>
    internal IReadOnlyList<Symbol> SeenFromPackage(IReadOnlyList<Symbol> symbols) =>
        _context.Packages is null || !symbols.Any(IsOfOtherPackage) ? symbols : [.. symbols.Where(s => !IsOfOtherPackage(s))];

    /// <summary>Whether only its package sees a declaration that is not private: a protected one is for the subclasses of any.</summary>
    private bool IsInternal(Symbol symbol)
    {
        if (_context.PublicByContract.Contains(symbol))
        {
            return false;
        }

        switch (symbol)
        {
            case StructSymbol type:
                return VisibilityOf(type) != Visibility.Public;
            case FunctionSymbol { Property: { } property }:
                return IsInternal(property);
            case FunctionSymbol { Event: { } raised }:
                return IsInternal(raised);
            case FunctionSymbol { Generic.Definition: { } definition } when definition != symbol:
                return IsInternal(definition);
            // These are as visible as their type: equals and its kind, operators, and constructors that nobody wrote.
            case FunctionSymbol { IsEquality: true } or FunctionSymbol { Declaration: null or OperatorDeclarationSyntax }:
                return false;
            case FunctionSymbol function:
                return WordOf(function) is not (Modifiers.Public or Modifiers.Protected);
        }

        (StructSymbol? owner, SyntaxNode? declaration) = symbol switch
        {
            FieldSymbol field => (field.Owner, field.Declaration),
            PropertySymbol property => (property.Owner, property.Declaration),
            EventSymbol raised => (raised.Owner, raised.Declaration),
            GlobalSymbol global => (global.Owner, global.Declaration),
            ConstantSymbol constant => (null, constant.Declaration),
            _ => ((StructSymbol?)null, (SyntaxNode?)null),
        };
        return owner is not { IsInterface: true } && declaration is not null && Written(declaration) is not (Modifiers.Public or Modifiers.Protected);
    }

    /// <summary>Notes that a member without a word is public, since what it implements or overrides is.</summary>
    private void NotePublic(Symbol member, bool isPublic)
    {
        if (isPublic && (_context.Packages is not null || _context.Reflects))
        {
            _context.PublicByContract.Add(member is FunctionSymbol { Property: { } property } ? property : member is FunctionSymbol { Event: { } raised } ? raised : member);
        }
    }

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
            NotePublic(method, above == Modifiers.Public || _context.PublicByContract.Contains(inherited.Property ?? (Symbol)inherited));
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
