using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>Names of other modules: <c>items.price</c>, after <c>import shop.items</c>, and <c>module.price</c>.</summary>
internal sealed partial class Binder
{
    /// <summary>
    /// The module that an expression before a dot names: one imported, one that it offers in turn with
    /// <c>public import</c>, or with <c>module</c> this one. Null for anything else.
    /// </summary>
    private ModuleSymbol? ModuleNamed(ExpressionSyntax syntax)
    {
        ModuleSymbol own = _owner.Module;
        switch (syntax)
        {
            case NameExpressionSyntax { Name: { Kind: SyntaxKind.Identifier } name }:
            {
                bool isOwn = name.ValueText == "module";
                return !isOwn && !own.HasModuleNames ? null
                    : Lookup(name.ValueText) switch
                    {
                        ModuleNameSymbol named => named.Module,
                        null when isOwn => own,
                        _ => null,
                    };
            }

            case MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: null, Name: { Kind: SyntaxKind.Identifier, IsMissing: false } name } member
                when own.HasModuleNames && ModuleNamed(member.Target) is { } around:
                return MembersOf(around, name.ValueText, out _) is [ModuleNameSymbol inner] ? inner.Module : null;
            default:
                return null;
        }
    }

    /// <summary>The type that an expression names, alone or after its module; null, with no error, for anything else.</summary>
    internal StructSymbol? StructNamed(ExpressionSyntax syntax) => syntax switch
    {
        NameExpressionSyntax { Name: { IsMissing: false } name } => _owner.Module.Lookup(name.ValueText) is [StructSymbol alone] ? alone : null,
        MemberAccessSyntax { Dot.Kind: SyntaxKind.Dot, TypeArguments: null, Name: { IsMissing: false } name, Target: var target } when ModuleNamed(target) is { } module =>
            MembersOf(module, name.ValueText, out _) is [StructSymbol inside] ? inside : null,
        _ => null,
    };

    /// <summary>The module that the first names of a path name, as <see cref="ModuleNamed(ExpressionSyntax)"/>.</summary>
    private ModuleSymbol? ModuleNamed(SeparatedList<SyntaxToken> path, int count)
    {
        bool isOwn = path[0].ValueText == "module";
        ModuleSymbol? module = !isOwn && !_owner.Module.HasModuleNames ? null
            : Lookup(path[0].ValueText) switch
            {
                ModuleNameSymbol named => named.Module,
                null when isOwn => _owner.Module,
                _ => null,
            };
        for (int i = 1; i < count && module is not null; i++)
        {
            module = MembersOf(module, path[i].ValueText, out _) is [ModuleNameSymbol inner] ? inner.Module : null;
        }

        return module;
    }

    /// <summary><c>items.Sword</c> or <c>items.Pool&lt;int&gt;</c>, as a type.</summary>
    private TypeSymbol BindTypeInModule(NamedTypeSyntax syntax)
    {
        SeparatedList<SyntaxToken> path = syntax.Path.Names;
        if (path.Items.Any(n => n.IsMissing))
        {
            return TypeSymbol.Error;
        }

        if (ModuleNamed(path, path.Count - 1) is not { } module)
        {
            Error(Codes.NotAType, syntax, TextOf(syntax.Path));
            return TypeSymbol.Error;
        }

        SyntaxToken name = path[^1];
        switch (FindIn(module, name))
        {
            case null:
                break;
            case StructSymbol structure when syntax.TypeArguments is { } written:
                return InstanceOf(structure, written, syntax)?.Type ?? TypeSymbol.Error;
            case StructSymbol { Generic: { } generic } structure:
                Error(Codes.TypeArgumentCount, name, structure.Name, generic.Parameters.Length, 0);
                break;
            case StructSymbol structure:
                return structure.Type;
            default:
                Error(Codes.NotAType, name, name.ValueText);
                break;
        }

        return TypeSymbol.Error;
    }

    private IReadOnlyList<Symbol> MembersOf(ModuleSymbol module, string name, out bool isHidden)
    {
        if (module != _owner.Module)
        {
            return module.Offered(name, out isHidden);
        }

        isHidden = false;
        return module.Lookup(name);
    }

    /// <summary>
    /// The last name of a module that was reported, since it can be looked at again, and where: what is bound only
    /// to try reports to a list that is thrown away.
    /// </summary>
    private (SyntaxToken Name, DiagnosticBag Diagnostics)? _reported;

    /// <summary>
    /// What a name after a module stands for, as <see cref="Lookup"/> gives it, noted as used from here; null after an
    /// error.
    /// </summary>
    private object? FindIn(ModuleSymbol module, SyntaxToken name)
    {
        IReadOnlyList<Symbol> found = MembersOf(module, name.ValueText, out bool isHidden);
        if (found.Count == 0)
        {
            Report(isHidden ? Codes.PrivateToModule : Codes.NotImportable, module.Name, name.ValueText);
            return null;
        }

        foreach (Symbol symbol in found)
        {
            if (_owner.NotUsableYet(symbol) is { } what)
            {
                Report(Codes.NotSupportedYet, what);
                return null;
            }

            if (symbol is StructSymbol type)
            {
                _owner.NoteType(name, type);
            }
        }

        if (module != _owner.Module)
        {
            foreach (Symbol symbol in found)
            {
                _owner.Module.UseFrom(symbol);
            }
        }

        return found.Count == 1 && found[0] is not FunctionSymbol ? found[0] : found;

        void Report(DiagnosticDescriptor descriptor, params object[] arguments)
        {
            if (_reported is not { } last || last.Name != name || last.Diagnostics != _owner.Diagnostics)
            {
                _reported = (name, _owner.Diagnostics);
                Error(descriptor, name, arguments);
            }
        }
    }
}
