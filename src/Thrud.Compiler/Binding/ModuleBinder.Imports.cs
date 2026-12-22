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

    /// <summary>Whether a symbol belongs to another script of the compilation.</summary>
    private bool IsOfOther(Symbol symbol) => symbol switch
    {
        FunctionSymbol { FunctionKind: FunctionKind.Extern } => false,
        ModuleNameSymbol => false,
        _ => symbol.Source is { } source && source != _module.Tree.Source && _context?.IsHost(source) == false,
    };

    /// <summary>
    /// What a symbol of another script has that this module cannot use yet, in words; null when it can use it. Types
    /// that each module defines for itself are not the same one for the VM.
    /// </summary>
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
            case FunctionSymbol function:
                return function.Parameters.Select(p => p.Type).Append(function.ReturnType).FirstOrDefault(t => !IsShared(t)) is { } type ? Message("functions", type) : null;
            case GlobalSymbol global:
                return IsShared(global.Type) ? null : Message("variables", global.Type);
            case ConstantSymbol constant:
                return IsShared(constant.Type) ? null : Message("constants", constant.Type);
            case EventSymbol raised:
                return IsShared(raised.Handler) ? null : Message("events", raised.Handler);
            default:
                return "types of other modules";
        }

        static string Message(string what, TypeSymbol type) => $"{what} of other modules with the type {type.Name}";
    }

    /// <summary>Whether a type is the same one in every module: a value without a definition, a string, or a coroutine.</summary>
    private static bool IsShared(TypeSymbol type)
    {
        if (type.IsError || type.IsVoid || type.IsString || type.IsNumeric || type.Special is SpecialType.Bool or SpecialType.Char)
        {
            return true;
        }

        if (type.IsView)
        {
            return IsShared(type.Writable);
        }

        if (type.IsNullable)
        {
            return IsShared(type.NonNull);
        }

        if (type.IsTuple)
        {
            return type.Elements.All(IsShared);
        }

        if (type.IsFixedArray || type.IsSpan)
        {
            return IsShared(type.ElementType!);
        }

        if (type.Signature is { } signature)
        {
            return signature.Parameters.All(IsShared) && IsShared(signature.Result);
        }

        if (type.IsGenerator)
        {
            return IsShared(type.Class!.GeneratorElement!);
        }

        return type.IsCoroutine && IsShared(type.Class!.CoroutineResult!);
    }
}
