using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>What tells the modules of the host from the others.</summary>
internal static class HostModules
{
    /// <summary>
    /// The package that they are of, whoever compiles them and whatever it is called there: scripts see only what is
    /// public in them. No other package can have this name.
    /// </summary>
    public const string Package = "<host>";

    /// <summary>
    /// Whether a module of the host has more than declarations: <c>extern</c> functions, constants, and structs and
    /// enums of fields and cases alone. With only those it needs no file, since each script has the types it uses; with
    /// more it is a module as any other, whose file has its code.
    /// </summary>
    public static bool HasCode(SyntaxTree tree)
    {
        foreach (SyntaxElement item in tree.Root.Items.Items)
        {
            bool isDeclaration = item switch
            {
                SyntaxToken or ModuleDeclarationSyntax or ModuleAttributesSyntax or ConstantDeclarationSyntax or ConstAssertSyntax => true,
                FunctionDeclarationSyntax function => IsExtern(function),
                TypeDeclarationSyntax { Kind: SyntaxKind.StructDeclaration, TypeParameters: null, Bases: null } structure =>
                    structure.Members.Items.All(m => m is SyntaxToken || (m is VariableDeclarationSyntax field && !IsStatic(field))),
                EnumDeclarationSyntax { TypeParameters: null } enumeration => enumeration.Members.Items.All(m => m is SyntaxToken or EnumCaseSyntax),
                _ => false,
            };
            if (!isDeclaration)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a declaration says <c>extern</c>.</summary>
    public static bool IsExtern(DeclarationSyntax declaration) =>
        declaration.Modifiers.Items.Any(m => m.Kind == SyntaxKind.Identifier && m.ValueText == "extern");

    private static bool IsStatic(DeclarationSyntax member) => member.Modifiers.Items.Any(m => m.Kind == SyntaxKind.StaticKeyword);
}
