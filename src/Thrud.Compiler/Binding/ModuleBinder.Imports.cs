using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>Imports: the names of other modules that this one sees.</summary>
internal sealed partial class ModuleBinder
{
    /// <summary>
    /// <c>import shop.items</c>, with an alias or not, gives a name to a module; <c>import shop.items.{Sword as S}</c>
    /// gives names to what it offers. The names count from here; what those of the same group stand for is looked
    /// for once all its modules have their declarations.
    /// </summary>
    private void BindImport(ImportDeclarationSyntax syntax)
    {
        if (_module.IsHost)
        {
            Error(Codes.NotSupportedYet, syntax, "imports in host modules");
            return;
        }

        string path = PathOf(syntax);
        if (_context?.Find(path) is not { } module)
        {
            if (!syntax.Path.Names.Items.Any(n => n.IsMissing))
            {
                Error(Codes.UnknownModule, syntax.Path, path);
            }

            return;
        }

        if (module == _module)
        {
            Error(Codes.ImportsItself, syntax.Path);
            return;
        }

        bool isPublic = syntax.PublicKeyword is not null;
        if (syntax.Names is not { } names)
        {
            SyntaxToken alias = syntax.Alias is { IsMissing: false } given ? given : syntax.Path.Names.Items[^1];
            Add(new Import(alias, isPublic) { Symbols = [new ModuleNameSymbol(alias.ValueText, _module.Tree.Source, alias.Span, module)] });
            return;
        }

        foreach (ImportNameSyntax item in names.Names.Items)
        {
            if (!item.Name.IsMissing)
            {
                var import = new Import(item.Alias is { IsMissing: false } given ? given : item.Name, isPublic) { From = (module, item.Name) };
                if (Add(import) && _context.Group?.ContainsKey(module.Tree.Source) != true)
                {
                    // Complete already: an extension below can name it.
                    import.Resolve();
                }
            }
        }

        bool Add(Import import)
        {
            if (_module.AddImport(import))
            {
                return true;
            }

            Error(Codes.ImportedTwice, import.Alias, import.Alias.ValueText);
            return false;
        }
    }

    internal static string PathOf(ImportDeclarationSyntax syntax) => string.Join('.', syntax.Path.Names.Items.Select(n => n.ValueText));

    /// <summary>What each name imported stands for, now that every module of the group has its declarations.</summary>
    private void ResolveImports()
    {
        foreach (Import import in _module.Imports)
        {
            if (import.From is not { } from)
            {
                continue;
            }

            if (import.Resolve().Count == 0)
            {
                Error(import.IsHidden ? Codes.PrivateToModule : Codes.NotImportable, from.Name, from.Module.Name, from.Name.ValueText);
            }
            else if (!from.Module.IsHost)
            {
                foreach (Symbol symbol in import.Symbols!)
                {
                    _module.UseFrom(symbol);
                }
            }
        }
    }

    /// <summary>What this module cannot use yet of what it imports by name, now that signatures are complete.</summary>
    private void CheckImports()
    {
        List<(SyntaxToken Name, StructSymbol Type)> named = _namedTypes!;
        _namedTypes = null;
        foreach ((SyntaxToken name, StructSymbol type) in named)
        {
            if (NotUsableYet(type) is { } what)
            {
                Error(Codes.NotSupportedYet, name, what);
            }
        }

        foreach (Import import in _module.Imports)
        {
            if (import is { From: { } from, Symbols: { } symbols })
            {
                foreach (Symbol symbol in symbols)
                {
                    if (NotUsableYet(symbol) is { } what)
                    {
                        Error(Codes.NotSupportedYet, from.Name, what);
                        break;
                    }
                }
            }
        }
    }

    /// <summary>An import that nothing names; not in a module with errors, whose code may not have been bound whole.</summary>
    private void WarnOfUnusedImports()
    {
        if (_module.Imports.Count == 0 || _diagnostics.Items.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return;
        }

        foreach (Import import in _module.Imports)
        {
            if (!import.IsUsed && !import.IsPublic && !import.Alias.ValueText.StartsWith('_'))
            {
                Error(Codes.UnusedImport, import.Alias, import.Alias.ValueText);
            }
        }
    }

    /// <summary>
    /// The types of other modules that this one named before every type had its members: whether it can use them is
    /// known later. Null from then on.
    /// </summary>
    private List<(SyntaxToken Name, StructSymbol Type)>? _namedTypes = [];

    /// <summary>Notes a type named after its module, <c>items.Sword</c>.</summary>
    internal void NoteType(SyntaxToken name, StructSymbol type) => _namedTypes?.Add((name, type));

    /// <summary>Whether a symbol belongs to another script of the compilation.</summary>
    private bool IsOfOther(Symbol symbol)
    {
        switch (symbol)
        {
            case FunctionSymbol { FunctionKind: FunctionKind.Extern } or ModuleNameSymbol or StructSymbol { IsOfLibrary: true } or StructSymbol { StandardName: not null }:
            case FunctionSymbol { Owner: { IsOfLibrary: true } or { StandardName: not null } }:
                return false;
            default:
                return symbol.Source is { } source && source != _module.Tree.Source && _context?.IsHost(source) == false;
        }
    }

    /// <summary>What a symbol of another script has that this module cannot use yet, in words; null when it can use it.</summary>
    internal string? NotUsableYet(Symbol symbol)
    {
        if (!IsOfOther(symbol))
        {
            return null;
        }

        switch (symbol)
        {
            case FunctionSymbol { Generic: not null }:
                return "generic functions of other modules";
            case StructSymbol { Generic: not null }:
                return "generic types of other modules";
            case FunctionSymbol function:
                return Message("functions", function.Parameters.Select(p => p.Type).Append(function.ReturnType));
            case GlobalSymbol global:
                return Message("variables", [global.Type]);
            case ConstantSymbol constant:
                return Message("constants", [constant.Type]);
            case EventSymbol raised:
                return Message("events", [raised.Handler]);
            case StructSymbol structure when _namedTypes is null:
                return Message("types", [structure.Type]);
            default:
                return null;
        }

        string? Message(string what, IEnumerable<TypeSymbol> types)
        {
            var seen = new HashSet<StructSymbol>();
            foreach (TypeSymbol type in types)
            {
                if (GenericIn(type, seen) is { } generic)
                {
                    return $"{what} of other modules that use the generic type {generic.Name}";
                }
            }

            // Nothing that they reach has one.
            (_usable ??= []).UnionWith(seen);
            return null;
        }
    }

    private HashSet<StructSymbol>? _usable;

    /// <summary>
    /// A generic type of another module that code can reach from a type, by the members that it sees: its code is
    /// compiled in the module that uses it, which this one cannot do yet with that of others.
    /// </summary>
    private StructSymbol? GenericIn(TypeSymbol? type, HashSet<StructSymbol> seen)
    {
        if (type is null)
        {
            return null;
        }

        type = type.WithoutViews;
        if (type.IsNullable)
        {
            return GenericIn(type.Underlying, seen);
        }

        if (type.IsTuple)
        {
            return First(type.Elements);
        }

        if (type.IsArray || type.IsFixedArray || type.IsSpan)
        {
            return GenericIn(type.ElementType, seen);
        }

        if (type.Signature is { } signature)
        {
            return First([.. signature.Parameters, signature.Result]);
        }

        if ((type.Struct ?? type.Class) is not { StandardName: null } structure || !seen.Add(structure) || _usable?.Contains(structure) == true)
        {
            return null;
        }

        if (structure.IsOfLanguage)
        {
            return First([structure.ListElement, structure.MapKey, structure.MapValue, structure.GeneratorElement, structure.CoroutineResult]);
        }

        if (structure.Generic is { } generic)
        {
            return IsOfOther(structure.Definition) ? structure : First(generic.Arguments);
        }

        return !IsOfOther(structure) ? null
            : First([structure.Parent?.Type, .. structure.Interfaces.Select(i => i.Type), .. structure.Cases.SelectMany(c => c.Fields.Select(f => f.Type))])
                ?? First(structure.Fields.Concat<Symbol>(structure.Members).Concat(structure.Constructors).SelectMany(TypesOf));

        StructSymbol? First(IEnumerable<TypeSymbol?> types)
        {
            foreach (TypeSymbol? inside in types)
            {
                if (GenericIn(inside, seen) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        static IEnumerable<TypeSymbol?> TypesOf(Symbol member) => member switch
        {
            FieldSymbol { IsPrivate: false } field => [field.Type],
            GlobalSymbol { IsPrivate: false } global => [global.Type],
            PropertySymbol { IsPrivate: false } property => [property.Type],
            EventSymbol { IsPrivate: false } raised => [raised.Handler],
            FunctionSymbol { IsPrivate: false } function => [.. function.Parameters.Select(p => p.Type), function.ReturnType],
            _ => [],
        };
    }
}
