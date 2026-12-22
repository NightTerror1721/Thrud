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
