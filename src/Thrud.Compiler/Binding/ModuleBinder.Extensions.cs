using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Extensions. <c>extend T { … }</c> is a type that no program can name, whose members are those written in it and
/// whose <c>this</c> is a <c>T</c>. Its functions are functions of the module like any other, so nothing after the
/// binder knows about extensions.
/// </summary>
internal sealed partial class ModuleBinder
{
    /// <summary>The extensions of the module: one for each type that is not generic, and one for each generic <c>extend</c>.</summary>
    private readonly List<StructSymbol> _extensions = [];

    /// <summary>Those that are not generic, to find the one that another <c>extend</c> of the same type adds to.</summary>
    private readonly Dictionary<(object Root, string Name), StructSymbol> _plainExtensions = [];

    /// <summary>The names of the members of extensions; null in a module without extensions, where nothing looks for one.</summary>
    private HashSet<string>? _extensionNames;

    /// <summary>The extensions, as declared, with a member of each name, by the <see cref="RootOf"/> of what they extend.</summary>
    private readonly Dictionary<(string Name, object Root), List<StructSymbol>> _extended = [];

    /// <summary>Whether some extension declares conversions.</summary>
    internal bool HasExtensionConversions => IsExtensionName(ConversionName);

    private List<ExtensionDeclarationSyntax>? _extensionSyntaxes;

    /// <summary>After every other declaration: the types that they extend may be declared after them, or be of a module of the group.</summary>
    private void DeclareExtensions()
    {
        foreach (ExtensionDeclarationSyntax extension in _extensionSyntaxes ?? [])
        {
            DeclareExtension(extension);
        }
    }

    /// <summary>Whether the code being bound sees some extension: of its module, or of one that it imports.</summary>
    internal bool HasExtensions => _names._extensionNames is not null || _names._seen is not null;

    /// <summary>Whether some extension that it sees has a member of the name.</summary>
    internal bool IsExtensionName(string name)
    {
        ModuleBinder names = _names;
        if (names._extensionNames?.Contains(name) == true)
        {
            return true;
        }

        foreach ((ModuleBinder other, _) in names._seen ?? [])
        {
            if (other._extensionNames!.Contains(name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The extensions, as declared, that it sees of the types with the root that have a member of the name; null for none.</summary>
    internal List<StructSymbol>? ExtensionsOf(object root, string name)
    {
        ModuleBinder names = _names;
        List<StructSymbol>? own = names._extended.GetValueOrDefault((name, root));
        if (names._seen is null)
        {
            return own;
        }

        // Most names are of one module: its list, as it is.
        List<StructSymbol>? found = own;
        foreach ((ModuleBinder other, _) in names._seen)
        {
            if (other._extended.TryGetValue((name, root), out List<StructSymbol>? more) && more.Exists(e => MembersSeen(e, name).Count > 0))
            {
                found = found is null ? more : [.. found, .. more];
            }
        }

        return found;
    }

    /// <summary>The members of the name of an extension: of one of another module, those that are not private.</summary>
    internal IReadOnlyList<Symbol> MembersSeen(StructSymbol extension, string name)
    {
        IReadOnlyList<Symbol> members = extension.LookupOwn(name);
        return extension.Source == Source || !members.Any(IsHidden) ? members : [.. members.Where(m => !IsHidden(m))];

        bool IsHidden(Symbol member) => member is FunctionSymbol { IsPrivate: true } or PropertySymbol { IsPrivate: true } || IsOfOtherPackage(member);
    }

    /// <summary>
    /// The modules with extensions that this one imports, also through what they import in public, with the imports that
    /// bring each; null for none.
    /// </summary>
    private List<(ModuleBinder Module, List<Import> Imports)>? _seen;

    /// <summary>
    /// Finds whose extensions this module sees, once those of every module are known. An import brings those of its
    /// module whichever names it asks for, since an extension has none.
    /// </summary>
    private void SeeExtensions()
    {
        foreach (Import import in _module.Imports)
        {
            Visit(ModuleOf(import), import, [_module]);
        }

        void Visit(ModuleSymbol? module, Import import, HashSet<ModuleSymbol> visited)
        {
            if (module is null || !visited.Add(module))
            {
                return;
            }

            if (_context.Binders.TryGetValue(module.Tree.Source, out ModuleBinder? binder) && binder._extensionNames is not null)
            {
                _seen ??= [];
                int index = _seen.FindIndex(s => s.Module == binder);
                if (index < 0)
                {
                    _seen.Add((binder, [import]));
                }
                else if (!_seen[index].Imports.Contains(import))
                {
                    _seen[index].Imports.Add(import);
                }
            }

            foreach (Import offered in module.Imports)
            {
                if (offered.IsPublic)
                {
                    Visit(ModuleOf(offered), import, visited);
                }
            }
        }

        static ModuleSymbol? ModuleOf(Import import) => import.From is { } from ? from.Module : (import.Symbols as IReadOnlyList<Symbol>)?.OfType<ModuleNameSymbol>().FirstOrDefault()?.Module;
    }

    /// <summary>Notes that the code uses an extension: that of another module makes the import that brings it used, the one of the module itself if there is one.</summary>
    internal void UseExtension(StructSymbol extension)
    {
        if (extension.Source == Source || _names._seen is not { } seen)
        {
            return;
        }

        foreach ((ModuleBinder other, List<Import> imports) in seen)
        {
            if (other._module.Tree.Source == extension.Source)
            {
                bool hasModule = imports.Exists(i => i.From is null);
                foreach (Import import in imports)
                {
                    import.IsUsed |= !hasModule || import.From is null;
                }
            }
        }
    }

    /// <summary>
    /// What two types share when an extension of one can be of the other, parents and interfaces apart: the definition
    /// of a type of a program, the kind of a type of the language that is made of others, or the type itself.
    /// </summary>
    internal static object RootOf(TypeSymbol type) =>
        Binder.DeclaredOwner(type) is { } owner ? owner.Definition
            : type.IsList ? "List" : type.IsMap ? "Map" : type.IsSet ? "Set" : type.IsGenerator ? "Generator" : type.IsCoroutine ? "Coroutine" : type.IsArray ? "Array" : type.IsSpan ? "Span"
            : type.IsFixedArray ? "Fixed" : type.IsTuple ? "Tuple" : type.IsFunctionValue ? "Function" : type;

    /// <summary>Declares an extension, once every type of the module has its name.</summary>
    private void DeclareExtension(ExtensionDeclarationSyntax syntax)
    {
        CheckModifiers(syntax, Modifiers.None);
        if (syntax.Attributes.Count > 0)
        {
            // It is no declaration of its own: each member has them.
            Error(Codes.AttributeNotHere, syntax.Attributes, syntax.Attributes.Items[0].Attributes.Items[0].Name.Names[^1].ValueText, "an extension", "its members");
        }

        foreach (SyntaxToken modifier in syntax.Modifiers.Items)
        {
            if (modifier.Kind is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.PrivateKeyword)
            {
                // Each member says who sees it.
                Error(Codes.ModifierNotValid, modifier, modifier.Text);
            }
        }

        TypeParameterSymbol[] parameters = ExtensionParameters(syntax.Type);
        TypeSymbol[] arguments = [.. parameters.Select(p => p.Type)];
        GenericType? generic = parameters.Length == 0 ? null : new GenericType
        {
            Definition = null!,
            Arguments = arguments,
            Parameters = parameters,
            Maker = this,
            HasParameter = true,
            HasNoBases = true,
            Context = NewContext("extend", syntax.Type.Span, arguments, new GenericDefinition(parameters), null),
            StaticContext = NewContext("extend", syntax.Type.Span, arguments, new GenericDefinition(parameters), null),
        };
        TypeSymbol type = new Binder(this, function: null) { GenericAround = generic?.Context }.BindValueType(syntax.Type, allowStackOnly: true);
        if (type.IsError)
        {
            return;
        }

        if (type.IsNullable || type.IsView || type.Parameter is not null)
        {
            Error(Codes.CannotExtend, syntax.Type, type.Name, type.IsNullable ? "it can be null: extend the type without '?'" : "extend the type itself, and write 'readonly fn' for the methods that a readonly value has");
            return;
        }

        // By the name too: tuples with other names for their elements are the same type, but each block uses its own.
        (object, string) key = (RootOf(type), type.Name);
        if (generic is not null || !_plainExtensions.TryGetValue(key, out StructSymbol? extension) || !extension.Type.IsSameAs(type))
        {
            extension = StructSymbol.MakeExtension(type, Source, syntax.Type.Span, syntax, generic, null);
            _extensions.Add(extension);
            if (generic is null)
            {
                _plainExtensions.TryAdd(key, extension);
            }
        }

        DeclareMembers(extension, syntax);
    }

    /// <summary>
    /// The type parameters of an extension: the names in the type arguments, or in the elements, of the type that
    /// name nothing, as <c>T</c> in <c>extend List&lt;T&gt;</c>.
    /// </summary>
    private TypeParameterSymbol[] ExtensionParameters(TypeSyntax type)
    {
        List<TypeParameterSymbol>? parameters = null;
        Visit(type, isWhole: true);
        return parameters is null ? [] : [.. parameters];

        void Visit(SyntaxNode node, bool isWhole)
        {
            if (node is NamedTypeSyntax { TypeArguments: null, Path.Names: [{ IsMissing: false } name] })
            {
                string text = name.ValueText;
                if (!isWhole && parameters?.Exists(p => p.Name == text) != true && _module.Lookup(text).Count == 0 && TypeSymbol.FromName(text) is null
                    && text is not ("List" or "Map" or "Set" or "Span" or "Array" or "any" or "void"))
                {
                    (parameters ??= []).Add(new TypeParameterSymbol(text, Source, name.Span, parameters.Count));
                }

                return;
            }

            foreach (SyntaxElement child in node.Children)
            {
                switch (child)
                {
                    case ExpressionSyntax:
                        // The length of a fixed array.
                        break;
                    case SyntaxNode inner:
                        Visit(inner, isWhole && node is ParenthesizedTypeSyntax);
                        break;
                }
            }
        }
    }

    private void DeclareMembers(StructSymbol extension, ExtensionDeclarationSyntax syntax)
    {
        foreach (SyntaxElement item in syntax.Members.Items)
        {
            switch (item)
            {
                case SyntaxToken:
                    break;
                case FunctionDeclarationSyntax function:
                    DeclareMethod(extension, function);
                    break;
                case PropertyDeclarationSyntax property:
                    DeclareProperty(extension, property);
                    break;
                case OperatorDeclarationSyntax defined:
                    DeclareOperator(extension, defined);
                    break;
                case VariableDeclarationSyntax variable:
                    Error(Codes.ExtensionMember, variable.Binding, "fields");
                    break;
                case ConstructorDeclarationSyntax constructor:
                    Error(Codes.ExtensionMember, constructor.ConstructorWord, "constructors");
                    break;
                case EventDeclarationSyntax eventDeclaration:
                    Error(Codes.ExtensionMember, eventDeclaration.Name, "events");
                    break;
                case DeclarationSyntax declaration:
                    Error(Codes.NotSupportedYet, FirstToken(declaration), Binder.Describe(declaration.Kind) + "s in an extension");
                    break;
                case StatementSyntax statement:
                    Error(Codes.ExpectedMember, statement, Binder.Describe(statement.Kind));
                    break;
            }
        }
    }

    /// <summary>
    /// Indexes the extensions by the names of their members, and gives the parameters of the generic ones the
    /// constraints of the parameters they stand for: in <c>extend Pool&lt;T&gt;</c>, those that <c>Pool</c> asks for.
    /// </summary>
    private void CompleteExtensions()
    {
        if (_extensions.Count == 0)
        {
            return;
        }

        _extensionNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (StructSymbol extension in _extensions)
        {
            object root = RootOf(extension.Type);
            foreach (Symbol member in extension.Members)
            {
                _extensionNames.Add(member.Name);
                if (!_extended.TryGetValue((member.Name, root), out List<StructSymbol>? with))
                {
                    _extended.Add((member.Name, root), with = new List<StructSymbol>(1));
                }

                if (with.Count == 0 || with[^1] != extension)
                {
                    with.Add(extension);
                }
            }

            if (extension.Generic is not null)
            {
                TakeConstraints(extension.Type);
            }

            CompletePropertyTypes(extension);
        }
    }

    private void TakeConstraints(TypeSymbol type)
    {
        if (type.Declared() is not { } generic)
        {
            foreach (TypeSymbol? part in (TypeSymbol?[])[type.Underlying, type.ElementType, type.ListElement, type.MapKey, type.Class?.MapValue, type.GeneratorElement, type.CoroutineResult, .. type.Elements])
            {
                if (part is not null)
                {
                    TakeConstraints(part);
                }
            }

            return;
        }

        for (int i = 0; i < generic.Arguments.Length; i++)
        {
            if (generic.Arguments[i].Parameter is not { } parameter)
            {
                TakeConstraints(generic.Arguments[i]);
                continue;
            }

            TypeParameterSymbol asked = generic.Parameters[i];
            parameter.IsClass |= asked.IsClass;
            parameter.IsStruct |= asked.IsStruct;
            parameter.IsEnum |= asked.IsEnum;
            parameter.HasConstructor |= asked.HasConstructor;
            if (asked.HasType)
            {
                // What meets the constraints of two types can be changed if one of them asks for it.
                parameter.View = parameter.HasType ? (ViewKind)Math.Min((byte)parameter.View, (byte)asked.View) : asked.View;
            }

            parameter.Base ??= asked.Base is { } parent ? InPlace(parent) : null;
            foreach (StructSymbol contract in asked.Interfaces)
            {
                StructSymbol placed = InPlace(contract);
                if (!parameter.Interfaces.Contains(placed))
                {
                    parameter.Interfaces.Add(placed);
                }
            }
        }

        StructSymbol InPlace(StructSymbol constraint) => constraint.Type.Substitute(generic.Parameters, generic.Arguments, _module)!.Class!;
    }

    /// <summary>Checks the overloads of each extension, and warns of the members that the type has already, which are never used.</summary>
    private void CheckExtensions()
    {
        foreach (StructSymbol extension in _extensions)
        {
            CheckOverloads(extension.Members.OfType<FunctionSymbol>());
            foreach (Symbol member in extension.Members)
            {
                if (member is FunctionSymbol { IsConversion: false, Property: null } or PropertySymbol && Binder.HasMember(extension.Type, member.Name))
                {
                    _diagnostics.Add(new Diagnostic(
                        Codes.ExtensionHidden, Source, member.Location, [extension.Name, member.Name == IndexerName ? "[…]" : member.Name], []));
                }
            }
        }
    }
}
