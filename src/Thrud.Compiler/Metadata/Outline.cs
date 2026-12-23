using System.Text;
using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Metadata;

/// <summary>
/// A declaration as other modules see it: the names that lead to it, those it leads to, and whether its code is copied
/// into the modules that use it.
/// </summary>
internal sealed class OutlineEntry
{
    /// <summary>The names that lead to it, inside <see cref="Owner"/>; none for what comes with the owner.</summary>
    public string[] Names { get; init; } = [];

    /// <summary>For a member: its type.</summary>
    public OutlineEntry? Owner { get; init; }

    /// <summary>Its name among the declarations of the metadata, when a module that uses it depends on more than its signature.</summary>
    public string? Key { get; init; }

    /// <summary>The names in it.</summary>
    public HashSet<string> Mentions { get; } = new(StringComparer.Ordinal);

    /// <summary>The code that others copy, token by token; null for a declaration that has none.</summary>
    public StringBuilder? Code { get; init; }

    /// <summary>Whether that code has bodies.</summary>
    public bool CopiesBodies { get; init; }
}

/// <summary>
/// The declarations of a module as Thrud code, with what other modules need to be compiled against it and no more: no
/// comments, and no bodies but those of generic code and of interfaces. Each line keeps its number, which the errors and
/// the traces of generic code say. The outline of an outline is the same.
/// </summary>
/// <remarks>
/// A body that is left out leaves a stub of the same form. Nothing binds the stubs, nor the values that become 0.
/// </remarks>
internal sealed class Outline
{
    private readonly StringBuilder _text = new();
    private readonly SourceText _source;

    private Outline(SourceText source) => _source = source;

    public string Text { get; private set; } = "";

    public List<OutlineEntry> Entries { get; } = [];

    /// <summary>The modules it imports, and whether whoever imports it sees what they declare.</summary>
    public List<(string Module, bool IsPublic)> Imports { get; } = [];

    /// <param name="tree">Of a file without errors.</param>
    public static Outline Of(SyntaxTree tree)
    {
        var outline = new Outline(tree.Source);
        outline.Write(tree.Root);
        return outline;
    }

    private void Write(CompilationUnitSyntax root)
    {
        var imports = new List<(ImportDeclarationSyntax Syntax, int Start, int End, OutlineEntry Entry)>();
        foreach (SyntaxElement item in root.Items.Items)
        {
            switch (item)
            {
                case ImportDeclarationSyntax import:
                    int start = _text.Length;
                    bool isPublic = import.PublicKeyword is not null;
                    string[] names = NamesOf(import);
                    var brought = new OutlineEntry { Names = names, Key = isPublic ? "import " + string.Join(", ", names) : null, Code = isPublic ? new StringBuilder() : null };
                    Imports.Add((ModuleBinder.PathOf(import), isPublic));
                    if (isPublic)
                    {
                        Entries.Add(brought);
                    }

                    Write(import, brought);
                    imports.Add((import, start, _text.Length, brought));
                    break;
                case ConstAssertSyntax or ModuleAttributesSyntax:
                    Skip((SyntaxNode)item);
                    break;
                case FunctionDeclarationSyntax or VariableDeclarationSyntax or EventDeclarationSyntax:
                    WriteMember((DeclarationSyntax)item, null, "", isGeneric: false, copiesBodies: false);
                    break;
                case ConstantDeclarationSyntax { Binding: NameBindingSyntax { Name.ValueText: var name } }:
                    Write(item, Add(new OutlineEntry { Names = [name], Key = "code " + name, Code = new StringBuilder() }));
                    break;
                case TypeDeclarationSyntax type:
                    WriteType(type, type.Name.ValueText, type.TypeParameters, type.Members);
                    break;
                case EnumDeclarationSyntax type:
                    WriteType(type, type.Name.ValueText, type.TypeParameters, type.Members);
                    break;
                case ExtensionDeclarationSyntax extension:
                    WriteExtension(extension);
                    break;
                default:
                    Write(item, null);
                    break;
            }
        }

        RemoveImports(imports);
        foreach ((ImportDeclarationSyntax syntax, _, _, OutlineEntry brought) in imports)
        {
            if (syntax.PublicKeyword is null && syntax.Names?.Names.Items.Any(n => n.Alias is not null) == true)
            {
                // The code of the module says another name than the declaration has.
                Entries.Add(brought);
            }
        }

        Text = _text.ToString().TrimEnd('\n');
    }

    private static string[] NamesOf(ImportDeclarationSyntax import) =>
        import.Names is { } names ? [.. names.Names.Items.Select(n => (n.Alias ?? n.Name).ValueText)]
        : [(import.Alias ?? import.Path.Names.Items[^1]).ValueText];

    /// <summary>
    /// Leaves out the imports that only bodies left out needed: who compiles against this module does not need those
    /// modules. Code that is copied can use an extension without naming its module, so with some they all stay.
    /// </summary>
    private void RemoveImports(List<(ImportDeclarationSyntax Syntax, int Start, int End, OutlineEntry Entry)> imports)
    {
        if (imports.Count == 0 || Entries.Exists(e => e.CopiesBodies))
        {
            return;
        }

        for (int i = imports.Count - 1; i >= 0; i--)
        {
            (ImportDeclarationSyntax syntax, int start, int end, OutlineEntry entry) = imports[i];
            if (syntax.PublicKeyword is null && !Entries.Exists(e => e.Mentions.Overlaps(entry.Names)))
            {
                int lines = 0;
                for (int c = start; c < end; c++)
                {
                    lines += _text[c] == '\n' ? 1 : 0;
                }

                _text.Remove(start, end - start).Insert(start, "\n", lines);
            }
        }
    }

    private OutlineEntry Add(OutlineEntry entry)
    {
        Entries.Add(entry);
        return entry;
    }

    // Declarations.

    private void WriteType(DeclarationSyntax type, string name, TypeParameterListSyntax? parameters, SyntaxList<SyntaxElement> members)
    {
        if (parameters is not null)
        {
            Write(type, Add(new OutlineEntry { Names = [name], Key = "code " + name, Code = new StringBuilder(), CopiesBodies = true }));
            return;
        }

        bool isEnum = type is EnumDeclarationSyntax;
        OutlineEntry entry = Add(new OutlineEntry { Names = [name], Key = (isEnum ? "code " : "type ") + name, Code = isEnum ? new StringBuilder() : null });
        foreach (SyntaxElement? slot in type.Slots)
        {
            if (slot != members)
            {
                Write(slot, entry);
                continue;
            }

            foreach (SyntaxElement member in members.Items)
            {
                if (member is not DeclarationSyntax declaration)
                {
                    Write(member, entry);
                    continue;
                }

                WriteMember(declaration, entry, name + ".", isGeneric: false, copiesBodies: type.Kind == SyntaxKind.InterfaceDeclaration);
                if (declaration is VariableDeclarationSyntax { Initializer: { } value } && !Has(declaration, SyntaxKind.StaticKeyword))
                {
                    // Who makes one without a constructor gives the fields these values.
                    Mention(value, entry);
                }
            }
        }
    }

    private void WriteExtension(ExtensionDeclarationSyntax extension)
    {
        string prefix = $"extend {TextOf(extension.Type)}.";
        var extended = new OutlineEntry();
        Mention(extension.Type, extended);
        bool isGeneric = IsGeneric(extension.Type);
        foreach (SyntaxElement? slot in extension.Slots)
        {
            if (slot != extension.Members)
            {
                Write(slot, null);
                continue;
            }

            foreach (SyntaxElement member in extension.Members.Items)
            {
                if (member is DeclarationSyntax declaration)
                {
                    int first = Entries.Count;
                    WriteMember(declaration, null, prefix, isGeneric, copiesBodies: false);
                    Entries[first].Mentions.UnionWith(extended.Mentions);
                }
                else
                {
                    Write(member, null);
                }
            }
        }
    }

    /// <summary>Whether a type has arguments, which in an extension can be parameters.</summary>
    private static bool IsGeneric(SyntaxNode type) => type is TypeArgumentListSyntax or ArrayTypeSyntax || type.Children.OfType<SyntaxNode>().Any(IsGeneric);

    /// <param name="owner">For a member of a type.</param>
    /// <param name="prefix">Of its name among the declarations.</param>
    /// <param name="isGeneric">Whether the type it is of is.</param>
    /// <param name="copiesBodies">Whether its body stays though it is not generic.</param>
    private void WriteMember(DeclarationSyntax declaration, OutlineEntry? owner, string prefix, bool isGeneric, bool copiesBodies)
    {
        (string? name, SyntaxNode? body) = declaration switch
        {
            FunctionDeclarationSyntax f => (NameOf(f.Name), f.Body),
            PropertyDeclarationSyntax p => (NameOf(p.Name), p.ArrowBody ?? (SyntaxNode?)p.Accessors),
            VariableDeclarationSyntax { Binding: NameBindingSyntax binding } => (binding.Name.ValueText, null),
            EventDeclarationSyntax e => (e.Name.ValueText, null),
            ConstructorDeclarationSyntax c => (null, c.Body),
            OperatorDeclarationSyntax o => (null, o.Body),
            _ => (null, null),
        };
        bool isCopied = isGeneric || declaration is FunctionDeclarationSyntax { TypeParameters: not null } || (copiesBodies && body is not null);
        OutlineEntry entry = Add(new OutlineEntry
        {
            Names = name is null || (copiesBodies && isCopied) ? [] : [name],
            Owner = owner,
            Key = isCopied ? $"code {prefix}{name ?? "operator"}"
                // The file imports it from the host, not from the module: only so does it depend on how it is declared.
                : declaration is FunctionDeclarationSyntax && HostModules.IsExtern(declaration) ? "extern " + name : null,
            Code = isCopied ? new StringBuilder() : null,
            CopiesBodies = isCopied,
        });
        if (isCopied)
        {
            Write(declaration, entry);
            return;
        }

        switch (declaration)
        {
            case ConstructorDeclarationSyntax constructor:
                foreach (SyntaxElement? slot in constructor.Slots)
                {
                    if (slot is not null && slot == constructor.Body)
                    {
                        Stub(constructor.Body!, "{ }", entry);
                    }
                    else if (slot is not null && (slot == constructor.Colon || slot == constructor.Initializers))
                    {
                        Skip(slot);
                    }
                    else
                    {
                        Write(slot, entry);
                    }
                }

                break;
            case VariableDeclarationSyntax { Type: not null, Initializer: { } value } when owner is null || Has(declaration, SyntaxKind.StaticKeyword):
                foreach (SyntaxElement? slot in declaration.Slots)
                {
                    if (slot == value)
                    {
                        Write(value.EqualsToken, entry);
                        Stub(value.Value, "0", entry);
                    }
                    else
                    {
                        Write(slot, entry);
                    }
                }

                break;
            case PropertyDeclarationSyntax property:
                foreach (SyntaxElement? slot in property.Slots)
                {
                    if (slot is not null && slot == property.ArrowBody)
                    {
                        WriteAccessor(property.ArrowBody, false, entry);
                    }
                    else if (slot == property.Accessors && property.Accessors is { } accessors)
                    {
                        WriteAccessors(accessors, entry);
                    }
                    else
                    {
                        Write(slot, entry);
                    }
                }

                break;
            default:
                foreach (SyntaxElement? slot in declaration.Slots)
                {
                    if (slot is not null && slot == body)
                    {
                        Stub(body, "{ }", entry);
                    }
                    else
                    {
                        Write(slot, entry);
                    }
                }

                break;
        }

        static string? NameOf(SyntaxToken name) => name.Kind == SyntaxKind.ThisKeyword ? null : name.ValueText;
    }

    private void WriteAccessors(AccessorListSyntax accessors, OutlineEntry entry)
    {
        Write(accessors.OpenBrace, entry);
        foreach (SyntaxElement element in accessors.Elements.Items)
        {
            if (element is not AccessorSyntax accessor)
            {
                Write(element, entry);
                continue;
            }

            foreach (SyntaxElement? slot in accessor.Slots)
            {
                if (slot is not null && slot == accessor.Body)
                {
                    WriteAccessor(accessor.Body, accessor.Keyword.ValueText == "set", entry);
                }
                else
                {
                    Write(slot, entry);
                }
            }
        }

        Write(accessors.CloseBrace, entry);
    }

    /// <summary>The body of an accessor: whether the property has storage, and whether using it is using the storage, comes from it.</summary>
    private void WriteAccessor(SyntaxNode? body, bool isSetter, OutlineEntry entry)
    {
        if (body is null || ModuleBinder.IsTrivial(body, isSetter))
        {
            Write(body, entry);
        }
        else
        {
            Stub(body, ModuleBinder.MentionsField(body) ? "=> (field)" : "=> 0", entry);
        }
    }

    private static bool Has(DeclarationSyntax declaration, SyntaxKind modifier) => declaration.Modifiers.Items.Any(m => m.Kind == modifier);

    // Text.

    /// <summary>Writes a piece of code. Initial values go as they are, because what is compiled into others is compared by their text.</summary>
    private void Write(SyntaxElement? element, OutlineEntry? entry)
    {
        switch (element)
        {
            case null:
                break;
            case SyntaxToken token:
                WriteToken(token, entry);
                break;
            case AttributeListSyntax attributes:
                WriteAttributes(attributes, entry);
                break;
            case EqualsValueSyntax { Value: { FirstToken: { } first } value } initializer:
                Write(initializer.EqualsToken, entry);
                WriteSpace(first.LeadingTrivia);
                _text.Append(_source.Text, value.Span.Start, value.Span.Length);
                Mention(value, entry);
                break;
            case SyntaxNode node:
                foreach (SyntaxElement? slot in node.Slots)
                {
                    Write(slot, entry);
                }

                break;
        }
    }

    /// <summary>Of the attributes, those that say something to who uses the declaration.</summary>
    private void WriteAttributes(AttributeListSyntax list, OutlineEntry? entry)
    {
        if (list.Target is not null || !list.Attributes.Items.Any(LanguageAttributes.MattersToOthers))
        {
            Skip(list);
            return;
        }

        WriteSpace(list.FirstToken!.LeadingTrivia);
        int lines = LinesIn(_source.Slice(list.Span));
        bool any = false;
        foreach (AttributeSyntax attribute in list.Attributes.Items)
        {
            if (LanguageAttributes.MattersToOthers(attribute))
            {
                string text = (any ? ", " : "[") + _source.ToString(attribute.Span);
                _text.Append(text);
                if (attribute.Name.Names[0].ValueText == "Flags")
                {
                    // The others only change what the compiler says: what is compiled goes on working.
                    entry?.Code?.Append("[Flags]");
                }

                lines -= LinesIn(_source.Slice(attribute.Span));
                any = true;
            }
        }

        _text.Append(']').Append('\n', lines);
    }

    private void WriteToken(SyntaxToken token, OutlineEntry? entry)
    {
        WriteSpace(token.LeadingTrivia);
        _text.Append(token.TextChars);
        Mention(token, entry);
    }

    /// <summary>The line ends of a text, or a space if it has none.</summary>
    private void WriteSpace(ReadOnlySpan<char> trivia)
    {
        int lines = LinesIn(trivia);
        if (lines > 0)
        {
            _text.Append('\n', lines);
        }
        else if (!trivia.IsEmpty && _text.Length > 0 && _text[^1] != '\n')
        {
            _text.Append(' ');
        }
    }

    private static int LinesIn(ReadOnlySpan<char> text)
    {
        int lines = 0;
        for (int i = 0; i < text.Length; i++)
        {
            lines += text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')) ? 1 : 0;
        }

        return lines;
    }

    private void Stub(SyntaxNode node, string stub, OutlineEntry entry)
    {
        WriteSpace(node.FirstToken!.LeadingTrivia);
        _text.Append(stub).Append('\n', LinesIn(_source.Slice(node.Span)));
        entry.Code?.Append(stub);
    }

    /// <summary>Leaves something out, but for its line ends.</summary>
    private void Skip(SyntaxElement element) => _text.Append('\n', LinesIn(_source.Slice(element.FullSpan)));

    /// <summary>Notes the names and the code of what is written, or of what others see without it.</summary>
    private static void Mention(SyntaxElement element, OutlineEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        if (element is SyntaxToken token)
        {
            if (token.Kind == SyntaxKind.Identifier)
            {
                entry.Mentions.Add(token.ValueText);
            }

            entry.Code?.Append(token.TextChars).Append(' ');
            return;
        }

        foreach (SyntaxElement? slot in ((SyntaxNode)element).Slots)
        {
            if (slot is not null)
            {
                Mention(slot, entry);
            }
        }
    }

    private static string TextOf(SyntaxNode node)
    {
        var entry = new OutlineEntry { Code = new StringBuilder() };
        Mention(node, entry);
        return entry.Code.ToString().Replace(" ", "");
    }
}
