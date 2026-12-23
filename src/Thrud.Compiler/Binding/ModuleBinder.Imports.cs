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
        string path = PathOf(syntax);
        if (_context.Find(path) is not { } module)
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

        if (_module.IsHost && !module.IsHost)
        {
            // It is the same for every package: it cannot need what one of them brings.
            Error(Codes.HostImportsScript, syntax.Path, path);
            return;
        }

        bool isPublic = syntax.PublicKeyword is not null;
        if (syntax.Names is not { } names)
        {
            SyntaxToken alias = syntax.Alias is { IsMissing: false } given ? given : syntax.Path.Names.Items[^1];
            Add(new Import(alias, isPublic) { Symbols = [new ModuleNameSymbol(alias.ValueText, Source, alias.Span, module)] });
            return;
        }

        foreach (ImportNameSyntax item in names.Names.Items)
        {
            if (!item.Name.IsMissing)
            {
                var import = new Import(item.Alias is { IsMissing: false } given ? given : item.Name, isPublic) { From = (module, item.Name), IsOfHost = _module.IsHost };
                Add(import);
            }
        }

        void Add(Import import)
        {
            if (!_module.AddImport(import))
            {
                Error(Codes.ImportedTwice, import.Alias, import.Alias.ValueText);
            }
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

            if (import.Resolve() is { Count: > 0 } found && (import.Symbols = SeenFromPackage(found)).Count == 0)
            {
                Error(Codes.InternalToPackage, from.Name, from.Module.Name, from.Name.ValueText);
            }
            else if (import.Symbols!.Count == 0)
            {
                Error(import.IsHidden ? Codes.PrivateToModule : Codes.NotImportable, from.Name, from.Module.Name, from.Name.ValueText);
            }
            else if (!from.Module.IsDeclarations)
            {
                foreach (Symbol symbol in import.Symbols!)
                {
                    _module.UseFrom(symbol);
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

    /// <summary>Whether a symbol belongs to another script of the compilation.</summary>
    private bool IsOfOther(Symbol symbol)
    {
        switch (symbol)
        {
            case FunctionSymbol { FunctionKind: FunctionKind.Extern } or ModuleNameSymbol or StructSymbol { IsOfLibrary: true } or StructSymbol { StandardName: not null }:
            case FunctionSymbol { Owner: { IsOfLibrary: true } or { StandardName: not null } }:
                return false;
            default:
                return symbol.Source is { } source && source != _module.Tree.Source && !_context.IsDeclarations(source);
        }
    }
}
