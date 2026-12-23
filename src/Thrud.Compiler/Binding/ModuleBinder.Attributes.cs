using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Attributes. Those of the language are read with the declaration, since what they say of it is needed as soon as
/// something uses it; those of other classes wait until every type and constant is complete.
/// </summary>
internal sealed partial class ModuleBinder
{
    /// <summary>Those of classes of attributes, not bound yet; null for none, as in most modules.</summary>
    private List<(AttributeSyntax Syntax, AttributeTarget Target, Symbol? On, string Parameter)>? _attributes;

    /// <summary>The classes with <c>[Usage]</c>.</summary>
    private List<(AttributeSyntax Syntax, StructSymbol Class)>? _usages;

    /// <summary><c>Attribute</c>, which attributes implement.</summary>
    private static readonly Lazy<TypeDeclarationSyntax> s_attribute = new(() => Standard("public interface Attribute { }"));

    /// <summary>The attributes of a declaration.</summary>
    /// <param name="on">Its symbol; null for the module.</param>
    /// <param name="declaration">All of it.</param>
    /// <param name="parameter">For those of a parameter of <paramref name="on"/>: its name.</param>
    private void DeclareAttributes(SyntaxList<AttributeListSyntax> lists, AttributeTarget target, Symbol? on, SyntaxNode declaration, string parameter = "")
    {
        if (lists.Count == 0)
        {
            return;
        }

        HashSet<string>? known = null;
        foreach (AttributeListSyntax list in lists.Items)
        {
            if (list.Target is null == (target == AttributeTarget.Module))
            {
                Error(Codes.ModuleAttributePlace, list);
                continue;
            }

            foreach (AttributeSyntax attribute in list.Attributes.Items)
            {
                if (attribute.Name.Names is [{ } name] && LanguageAttributes.Find(name.ValueText) is { } language)
                {
                    if (language.Form == LanguageAttributes.Form.Later)
                    {
                        Error(Codes.NotSupportedYet, attribute, $"[{name.ValueText}]");
                    }
                    else if (CheckUsage(attribute, name.ValueText, language.Usage, target, () => !(known ??= new(StringComparer.Ordinal)).Add(name.ValueText)))
                    {
                        Apply(attribute, name.ValueText, language, target, on, declaration, parameter);
                    }
                }
                else if (target == AttributeTarget.None)
                {
                    Error(Codes.AttributeNotHere, attribute, attribute.Name.Names[^1].ValueText, LanguageAttributes.One(target), LanguageAttributes.Many(AttributeTarget.All));
                }
                else if (_module.Reference is null)
                {
                    (_attributes ??= []).Add((attribute, target, on, parameter));
                }
            }
        }
    }

    /// <summary>Those of a member, once: the instances of a generic type declare theirs again.</summary>
    private void DeclareMemberAttributes(StructSymbol owner, SyntaxList<AttributeListSyntax> lists, AttributeTarget target, Symbol member, SyntaxNode declaration, string parameter = "")
    {
        if (owner.Completer is null)
        {
            DeclareAttributes(lists, target, member, declaration, parameter);
        }
    }

    /// <summary>Whether an attribute can be where it is, once or again.</summary>
    private bool CheckUsage(AttributeSyntax attribute, string name, AttributeUsage usage, AttributeTarget target, Func<bool> isRepeated)
    {
        if ((usage.Targets & target) == 0 && !(target == AttributeTarget.None && name == "Suppress"))
        {
            Error(Codes.AttributeNotHere, attribute, name, LanguageAttributes.One(target), LanguageAttributes.Many(usage.Targets));
            return false;
        }

        if (!usage.Many && isRepeated())
        {
            Error(Codes.AttributeTwice, attribute, name);
            return false;
        }

        return true;
    }

    /// <summary>Does what an attribute of the language says.</summary>
    private void Apply(AttributeSyntax attribute, string name, LanguageAttributes.Known known, AttributeTarget target, Symbol? on, SyntaxNode declaration, string parameter)
    {
        if (known.Form == LanguageAttributes.Form.Usage)
        {
            if (ReadUsage(attribute) is { } usage && on is StructSymbol type)
            {
                type.AttributeUsage = usage;
                (_usages ??= []).Add((attribute, type));
            }

            return;
        }

        if (!ReadText(attribute, name, known, out string? text))
        {
            return;
        }

        switch (name)
        {
            case "Obsolete":
                Note(on!, new UseNote(string.IsNullOrEmpty(text) ? "." : ": " + text, MustUse: false));

                // Its own code, and what is in it, can go on using what is obsolete.
                Suppress(declaration.Span, Codes.Obsolete);
                break;
            case "MustUse":
                Note(on!, new UseNote(null, MustUse: true));
                break;
            case "Suppress" when LanguageAttributes.WarningNamed(text!) is { } warning:
                Suppress(target == AttributeTarget.Module ? _module.Tree.Root.FullSpan : declaration.Span, warning);
                break;
            case "Suppress":
                Error(Codes.UnknownWarning, attribute, text!);
                break;
        }

        if (known.Usage.Keep && _module.Reference is null)
        {
            _module.Attributes.Add(new KeptAttribute(attribute.Span.Start, target, on, parameter, name, null, null, known.Argument.Length == 0 ? [] : [(known.Argument, text ?? "")]));
        }
    }

    private void Note(Symbol on, UseNote note)
    {
        Dictionary<(SourceText, int), UseNote> notes = _context.Notes ??= [];
        (SourceText, int) key = (on.Source!, on.Location.Start);
        notes[key] = notes.TryGetValue(key, out UseNote other) ? new UseNote(note.Obsolete ?? other.Obsolete, note.MustUse || other.MustUse) : note;
    }

    private void Suppress(TextSpan where, DiagnosticDescriptor what) => (_context.Suppressed ??= []).Add((Source, where, what));

    /// <summary>What the uses of a symbol are warned of: found by its declaration, which the instances of generic code share.</summary>
    internal UseNote NoteOf(Symbol symbol) =>
        _context.Notes is { } notes && symbol.Source is { } source ? notes.GetValueOrDefault((source, symbol.Location.Start)) : default;

    /// <summary>Whether any declaration has a <see cref="NoteOf"/>.</summary>
    internal bool HasNotes => _context.Notes is not null;

    /// <summary>The only argument of an attribute of the language, a text between quotes.</summary>
    private bool ReadText(AttributeSyntax attribute, string name, LanguageAttributes.Known known, out string? text)
    {
        text = null;
        IReadOnlyList<ArgumentSyntax> arguments = attribute.Arguments?.Arguments.Items ?? [];
        if (arguments.Count == 0 && known.Form is LanguageAttributes.Form.Plain or LanguageAttributes.Form.MayHaveText)
        {
            return true;
        }

        if (known.Form != LanguageAttributes.Form.Plain && arguments is [{ Modifier: null, Value: LiteralExpressionSyntax { Token: { Kind: SyntaxKind.StringLiteral } literal } } only]
            && (only.Name is null || only.Name.ValueText == known.Argument))
        {
            text = literal.StringValue ?? "";
            return true;
        }

        Error(Codes.AttributeArguments, attribute, name, known.Form switch
        {
            LanguageAttributes.Form.Plain => "no arguments",
            LanguageAttributes.Form.MayHaveText => $"a text between quotes, its {known.Argument}, or nothing",
            _ => $"a text between quotes, its {known.Argument}",
        });
        return false;
    }

    private AttributeUsage? ReadUsage(AttributeSyntax attribute)
    {
        AttributeUsage usage = AttributeUsage.Default;
        var given = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<ArgumentSyntax> arguments = attribute.Arguments?.Arguments.Items ?? [];
        for (int i = 0; i < arguments.Count; i++)
        {
            ArgumentSyntax argument = arguments[i];
            string name = argument.Name?.ValueText ?? (i == 0 ? "on" : "");
            bool? flag = argument.Value is LiteralExpressionSyntax { Token.Kind: SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword } literal ? literal.Token.Kind == SyntaxKind.TrueKeyword : null;
            if (argument.Modifier is null && given.Add(name))
            {
                switch (name)
                {
                    case "on" when argument.Value is ExpressionSyntax value:
                        if (Targets(value) is not { } targets)
                        {
                            return null;
                        }

                        usage = usage with { Targets = targets };
                        continue;
                    case "many" when flag is { } many:
                        usage = usage with { Many = many };
                        continue;
                    case "keep" when flag is { } keep:
                        usage = usage with { Keep = keep };
                        continue;
                }
            }

            Error(Codes.AttributeArguments, argument, "Usage", "where the attribute goes, as .Field | .Property, and 'many' and 'keep', true or false");
            return null;
        }

        return usage;

        AttributeTarget? Targets(ExpressionSyntax value)
        {
            switch (value)
            {
                case ParenthesizedExpressionSyntax inside:
                    return Targets(inside.Expression);
                case BinaryExpressionSyntax { Operator.Kind: SyntaxKind.Bar } both:
                    return Targets(both.Left) is { } left && Targets(both.Right) is { } right ? left | right : null;
                case ImplicitMemberExpressionSyntax { Name: { IsMissing: false } name } when LanguageAttributes.TargetNamed(name.ValueText) is not AttributeTarget.None and var target:
                    return target;
                default:
                    Error(Codes.UnknownTarget, value, Source.ToString(value.Span), LanguageAttributes.TargetNames);
                    return null;
            }
        }
    }

    /// <summary>Those of a local variable, which only the compiler can read.</summary>
    internal void DeclareLocalAttributes(DeclarationSyntax declaration) =>
        DeclareAttributes(declaration.Attributes, AttributeTarget.None, null, declaration);

    /// <summary>The attributes that are objects of a class, once all that their arguments can name is complete.</summary>
    private void BindAttributes()
    {
        foreach ((AttributeSyntax syntax, StructSymbol type) in _usages ?? [])
        {
            if (_module.Reference is null && !IsAttributeClass(type))
            {
                Error(Codes.NotAnAttribute, syntax, type.Name);
            }
        }

        if (_attributes is null)
        {
            return;
        }

        var binder = new Binder(this, function: null);
        var known = new HashSet<(Symbol?, string, StructSymbol)>();
        foreach ((AttributeSyntax syntax, AttributeTarget target, Symbol? on, string parameter) in _attributes)
        {
            if (binder.BindAttributeClass(syntax) is not { } type)
            {
                continue;
            }

            if (!IsAttributeClass(type))
            {
                Error(Codes.NotAnAttribute, syntax.Name, type.Name);
                continue;
            }

            AttributeUsage usage = type.AttributeUsage ?? AttributeUsage.Default;
            if (CheckUsage(syntax, type.Name, usage, target, () => !known.Add((on, parameter, type)))
                && binder.BindAttribute(syntax, type, out BoundCall? made) is { } arguments && usage.Keep)
            {
                _module.Attributes.Add(new KeptAttribute(syntax.Span.Start, target, on, parameter, type.Name, type, made!.Function, arguments)
                {
                    Factory = _context.Reflects && _module.Reference is null && IsReflected(on) ? FactoryOf(made, syntax) : null,
                });
            }
        }

        _attributes = null;
    }

    private bool IsAttributeClass(StructSymbol type) =>
        type is { IsClass: true, IsInterface: false, IsAbstract: false, Generic: null } && _module.Types.Attribute is { } attribute && type.AllInterfaces.Contains(attribute);
}
