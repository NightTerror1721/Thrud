using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Binding;

/// <summary>Properties and indexers: their accessors, which are methods, and the storage that <c>field</c> names.</summary>
internal sealed partial class ModuleBinder
{
    /// <summary>
    /// The accessors that only read or write their storage and that nothing overrides: their uses become the
    /// field itself, so they are no functions of the module unless an interface needs them.
    /// </summary>
    private readonly List<FunctionSymbol> _direct = [];

    /// <summary>The name of the property that is an indexer: <c>prop this[…]</c>.</summary>
    internal const string IndexerName = "[]";

    private void DeclareProperty(StructSymbol structure, PropertyDeclarationSyntax syntax)
    {
        Modifiers allowed = structure.IsInterface ? Modifiers.None
            : structure is { IsClass: true, IsExtension: false } ? Modifiers.Static | Modifiers.Protected | Modifiers.Abstract | Modifiers.Virtual | Modifiers.Override | Modifiers.Sealed
            : Modifiers.Static;
        Modifiers modifiers = CheckModifiers(syntax, allowed, structure is { IsClass: true, IsExtension: false });
        bool isIndexer = syntax.Name.Kind == SyntaxKind.ThisKeyword;
        bool isStatic = modifiers.Has(Modifiers.Static);
        if (isStatic && (isIndexer || (modifiers & (Modifiers.Abstract | Modifiers.Virtual | Modifiers.Override | Modifiers.Sealed)) != 0))
        {
            Error(Codes.ModifierNotValid, syntax.Modifiers.Items.First(m => m.Kind == SyntaxKind.StaticKeyword), "static");
            isStatic = false;
        }

        if (syntax.Name.IsMissing)
        {
            return;
        }

        string name = isIndexer ? IndexerName : syntax.Name.ValueText;
        bool isAbstract = modifiers.Has(Modifiers.Abstract);
        bool isVirtual = !isStatic && (structure.IsInterface || (modifiers & (Modifiers.Abstract | Modifiers.Virtual | Modifiers.Override)) != 0);
        if (isAbstract && !structure.IsAbstract)
        {
            Error(Codes.AbstractInConcreteClass, syntax.Name, syntax.Name.ValueText, structure.Name);
        }

        var property = new PropertySymbol(name, Source, syntax.Name.Span, structure, syntax)
        {
            IsStatic = isStatic,
            IsIndexer = isIndexer,
            IsPrivate = modifiers.Has(Modifiers.Private),
            IsProtected = modifiers.Has(Modifiers.Protected),
        };
        if (!AddMember(structure, property, syntax.Name))
        {
            return;
        }

        DeclareMemberAttributes(structure, syntax.Attributes, AttributeTarget.Property, property, syntax);

        // The accessors: a computed property is a getter; otherwise those written.
        var accessors = new List<(AccessorSyntax? Syntax, bool IsSetter, SyntaxNode? Body)>();
        if (syntax.ArrowBody is { } arrow)
        {
            accessors.Add((null, false, arrow));
        }
        else if (syntax.Accessors is { } list)
        {
            foreach (AccessorSyntax accessor in list.Accessors)
            {
                bool isSetter = accessor.Keyword.ValueText == "set";
                if (accessors.Any(a => a.IsSetter == isSetter))
                {
                    Error(Codes.DuplicateMember, accessor.Keyword, structure.Name, $"{syntax.Name.ValueText}.{accessor.Keyword.ValueText}");
                    continue;
                }

                accessors.Add((accessor, isSetter, accessor.Body));
            }
        }

        // Storage: an automatic accessor needs it, and so does field in a body.
        bool bodiless = !isAbstract && !structure.IsInterface && accessors.Any(a => a.Body is null);
        bool needsStorage = bodiless || accessors.Any(a => a.Body is not null && MentionsField(a.Body));
        if (needsStorage && structure.IsInterface)
        {
            Error(Codes.InterfaceMember, syntax.Name, "properties with storage");
            needsStorage = false;
        }

        if (needsStorage && structure.IsExtension)
        {
            Error(Codes.ExtensionMember, syntax.Name, "properties with storage");
            return;
        }

        if (needsStorage && structure.IsEnum && !isStatic)
        {
            Error(Codes.EnumMember, syntax.Name, "properties with storage: its data goes in its cases");
            return;
        }

        if (needsStorage && isIndexer)
        {
            Error(Codes.IndexerNeedsBodies, syntax.Name);
            needsStorage = false;
        }

        if (syntax.Initializer is { } initializer && !needsStorage)
        {
            Error(Codes.PropertyValueNeedsStorage, initializer, syntax.Name.ValueText);
        }

        if (needsStorage && isStatic)
        {
            var global = new GlobalSymbol(name, Source, syntax.Name.Span, TypeSymbol.Error, isMutable: true, isPublic: false, declaration: null)
            {
                Owner = structure,
                IsPrivate = true,
                Property = property,
            };
            property.Global = global;
            AddStatic(structure, global);
        }
        else if (needsStorage)
        {
            // Hidden: only its accessors name it, and only its automatic accessors make it public.
            var field = new FieldSymbol(name, Source, syntax.Name.Span, structure, isMutable: true, isPrivate: true, declaration: null)
            {
                Property = property,
                Ordinal = structure.Fields.Count,
            };
            structure.Fields.Add(field);
            property.Field = field;
        }

        bool isPublic = (modifiers.Has(Modifiers.Public) || structure.IsInterface) && structure.IsPublic;
        foreach ((AccessorSyntax? accessorSyntax, bool isSetter, SyntaxNode? written) in accessors)
        {
            // get => field and set => field = value are automatic ones, written out.
            SyntaxNode? body = needsStorage && IsTrivial(written, isSetter) ? null : written;
            bool isPrivate = property.IsPrivate, isProtected = property.IsProtected;
            foreach (SyntaxToken modifier in accessorSyntax?.Modifiers.Items ?? [])
            {
                if (modifier.Kind == SyntaxKind.PrivateKeyword)
                {
                    isPrivate = true;
                }
                else if (modifier.Kind == SyntaxKind.ProtectedKeyword && structure is { IsClass: true, IsInterface: false, IsExtension: false })
                {
                    isProtected = true;
                }
                else
                {
                    Error(Codes.ModifierNotValid, modifier, modifier.Text);
                }
            }

            bool accessorAbstract = !isStatic && (isAbstract || (structure.IsInterface && body is null));
            if (isSetter && needsStorage && structure.IsReadonly && !isStatic)
            {
                Error(Codes.ModifierNotValid, (SyntaxElement?)accessorSyntax?.Keyword ?? syntax.Name, "set");
            }

            if (body is null && !accessorAbstract && !needsStorage)
            {
                Error(Codes.FunctionNeedsBody, (SyntaxElement?)accessorSyntax?.Keyword ?? syntax.Name, $"{syntax.Name.ValueText}.{(isSetter ? "set" : "get")}");
            }

            if (body is not null && isAbstract)
            {
                Error(Codes.ModifierNotValid, syntax.Modifiers.Items.First(m => m.Kind == SyntaxKind.AbstractKeyword), "abstract");
            }

            var function = new FunctionSymbol($"{name}.{(isSetter ? "set" : "get")}", Source, ((SyntaxElement?)accessorSyntax?.Keyword ?? syntax.Name).Span, syntax, isPublic && !isPrivate)
            {
                Owner = structure,
                Property = property,
                IsSetter = isSetter,
                AccessorBody = body,
                IsPrivate = isPrivate,
                IsProtected = isProtected,
                FunctionKind = isStatic ? FunctionKind.Static : FunctionKind.Method,
                IsReadonly = !isStatic && (!isSetter || structure.IsReadonly),
                IsAbstract = accessorAbstract,
                IsOverride = modifiers.Has(Modifiers.Override),
                IsSealed = modifiers.Has(Modifiers.Sealed),
                IsVirtual = isVirtual,
                ExportName = $"{structure.ExportPrefix}.{name}.{(isSetter ? "set" : "get")}",
            };
            if (body is null && !accessorAbstract)
            {
                function.AccessorField = property.Field;
                function.AccessorGlobal = property.Global;
            }

            Link(structure, function, []);

            if (isSetter)
            {
                property.Setter = function;
            }
            else
            {
                property.Getter = function;
            }

            if (!AddMember(structure, function, syntax.Name))
            {
                continue;
            }

            if (accessorSyntax is not null)
            {
                DeclareMemberAttributes(structure, accessorSyntax.Attributes, AttributeTarget.Function, function, accessorSyntax);
            }

            if (structure.Completer is not null)
            {
                // It joins the module with the code that uses it.
            }
            else if (function.IsAbstract)
            {
                _abstract.Add(function);
            }
            else if ((function.AccessorField is not null || function.AccessorGlobal is not null) && !function.IsVirtual)
            {
                // Used as the storage itself; made a function only if an interface needs it.
                _direct.Add(function);
            }
            else
            {
                _module.AddMember(function);
            }
        }

        if (property.Getter is null && property.Setter is null)
        {
            Error(Codes.FunctionNeedsBody, syntax.Name, syntax.Name.ValueText);
        }
    }

    /// <summary><c>get => field</c>, or <c>set => field = value</c>.</summary>
    internal static bool IsTrivial(SyntaxNode? body, bool isSetter) => body is ArrowBodySyntax { Expression: var expression } && (isSetter
        ? expression is AssignmentExpressionSyntax { Operator.Kind: SyntaxKind.Equals, Target: NameExpressionSyntax { Name.ValueText: "field" }, Value: NameExpressionSyntax { Name.ValueText: "value" } }
        : expression is NameExpressionSyntax { Name.ValueText: "field" });

    /// <summary>Whether a body names <c>field</c>, the storage of its property.</summary>
    internal static bool MentionsField(SyntaxNode body)
    {
        var stack = new Stack<SyntaxNode>();
        stack.Push(body);
        while (stack.Count > 0)
        {
            SyntaxNode node = stack.Pop();
            if (node is NameExpressionSyntax { Name.ValueText: "field" })
            {
                return true;
            }

            foreach (SyntaxElement child in node.Children)
            {
                if (child is SyntaxNode inner)
                {
                    stack.Push(inner);
                }
            }
        }

        return false;
    }

    /// <summary>The type of each property, which its storage takes.</summary>
    private void CompletePropertyTypes(StructSymbol structure)
    {
        Binder? binder = null;
        foreach (Symbol member in structure.Members)
        {
            if (member is not PropertySymbol property)
            {
                continue;
            }

            binder ??= new Binder(this, function: null, structure);
            property.Type = binder.BindValueType(property.Declaration.Type.Type);
            if (property.Field is { } field)
            {
                // The storage of a readonly type gives what it holds as read-only, as its fields do.
                property.Type = structure.IsReadonly ? property.Type.AsWritten : property.Type;
                field.Type = property.Type;
            }

            if (property.Global is { } global)
            {
                global.Type = property.Type;
            }
        }
    }

    /// <summary>The parameters of an accessor: those of its indexer, then <c>value</c> for a setter.</summary>
    private void CompleteAccessorSignature(FunctionSymbol function, List<ParameterSymbol> parameters)
    {
        PropertySymbol property = function.Property!;
        if (function.IsSetter)
        {
            parameters.Add(new ParameterSymbol("value", Source, function.Location, property.Type, parameters.Count));
        }

        function.Parameters = parameters;
        function.ReturnType = function.IsSetter ? TypeSymbol.Void : property.Type;
        if (function.FunctionKind == FunctionKind.Method)
        {
            function.This = new ParameterSymbol("this", Source, function.Location, function.Owner!.Type, -1, isMutable: !function.IsReadonly && !function.Owner.IsClass);
        }
    }

    /// <summary>
    /// The accessor that a class gives a property of an interface when it has no function for it: that of an
    /// automatic property, which then becomes a function, or one made from a field with the property's name and
    /// type. Null when the class has neither.
    /// </summary>
    private FunctionSymbol? ImplementWithStorage(StructSymbol structure, FunctionSymbol required)
    {
        if (required.Property is not { IsIndexer: false } wanted)
        {
            return null;
        }

        wanted.Owner.NeedFields();
        for (StructSymbol? type = structure; type is not null; type = type.Parent)
        {
            foreach (Symbol member in type.LookupOwn(wanted.Name))
            {
                if (member is PropertySymbol own && (required.IsSetter ? own.Setter : own.Getter) is { } accessor && IsDirect(accessor))
                {
                    return MakeFunction(accessor, required);
                }

                if (member is FieldSymbol { IsPrivate: false } field && !IsHiddenFrom(structure, field) && (required.IsSetter ? field.IsMutable && field.Type.IsSameAs(wanted.Type) : Binder.KeepsRepresentation(field.Type, wanted.Type)))
                {
                    NotePublic(field, type == structure && VisibilityOf(wanted.Owner) == Visibility.Public);
                    return FieldAccessor(field, required);
                }
            }
        }

        return null;
    }

    /// <summary>The function for an interface of an automatic accessor that is none: itself, or for one of another module, one of this with the same field.</summary>
    private FunctionSymbol MakeFunction(FunctionSymbol accessor, FunctionSymbol required)
    {
        FunctionSymbol definition = accessor.Generic?.Definition ?? accessor;
        if (!_direct.Remove(definition))
        {
            return FieldAccessor(accessor.AccessorField!, required);
        }

        _module.AddMember(definition);
        return accessor;
    }

    /// <summary>The getter or the setter of a field, for an interface: one function per field and kind.</summary>
    private FunctionSymbol FieldAccessor(FieldSymbol field, FunctionSymbol required)
    {
        (FieldSymbol, bool) key = (field, required.IsSetter);
        if (_fieldAccessors.TryGetValue(key, out FunctionSymbol? made))
        {
            return made;
        }

        StructSymbol type = field.Owner;
        string kind = required.IsSetter ? "set" : "get";
        var function = new FunctionSymbol($"{field.Name}.{kind}", Source, field.Location, declaration: null, isPublic: type.IsPublic)
        {
            Owner = type,
            FunctionKind = FunctionKind.Method,
            IsSetter = required.IsSetter,
            AccessorField = field,
            IsReadonly = !required.IsSetter,
            ReturnType = required.IsSetter ? TypeSymbol.Void : field.Type,
            ExportName = $"{type.Name}.{field.Name}.{kind}",
        };
        function.This = new ParameterSymbol("this", Source, field.Location, type.Type, -1);
        if (required.IsSetter)
        {
            function.Parameters = [new ParameterSymbol("value", Source, field.Location, field.Type, 0)];
        }

        if (type.Generic is { } generic)
        {
            // Its body is the field: there is nothing to check, and one of an instance joins with its uses.
            function.Generic = type.IsGenericDefinition
                ? new GenericFunction { Definition = function, Arguments = generic.Arguments, Shared = new GenericDefinition(generic.Parameters), OwnStart = generic.Arguments.Length }
                : InstanceOf(FieldAccessor(type.Definition.Fields[field.Ordinal], required), generic);
        }
        else if (type.IsClass)
        {
            _module.AddMember(function);
        }

        _fieldAccessors.Add(key, function);
        return function;
    }

    private readonly Dictionary<(FieldSymbol, bool), FunctionSymbol> _fieldAccessors = [];

    /// <summary><c>static constructor { … }</c>: a static function without parameters that the module's initializer calls.</summary>
    private void DeclareStaticConstructor(StructSymbol structure, ConstructorDeclarationSyntax syntax)
    {
        if (structure.IsInterface)
        {
            Error(Codes.InterfaceMember, syntax.ConstructorWord, "constructors");
            return;
        }

        foreach (SyntaxToken modifier in syntax.Modifiers.Items)
        {
            if (modifier.Kind != SyntaxKind.StaticKeyword)
            {
                Error(Codes.ModifierNotValid, modifier, modifier.Text);
            }
        }

        if (syntax.Parameters is { Parameters.Count: > 0 } parameters)
        {
            Error(Codes.StaticConstructorShape, parameters, "parameters");
        }

        if (syntax.Initializers is { } initializers)
        {
            Error(Codes.StaticConstructorShape, initializers, "this(…) or super(…)");
        }

        if (structure.StaticConstructor is { } other)
        {
            _diagnostics.Add(new Diagnostic(
                Codes.StaticConstructorTwice, Source, syntax.ConstructorWord.Span, [structure.Name],
                [new RelatedLocation(Source, other.Location, "the other one")]));
            return;
        }

        var function = new FunctionSymbol("static constructor", Source, syntax.ConstructorWord.Span, syntax, isPublic: false)
        {
            Owner = structure,
            FunctionKind = FunctionKind.Static,
            IsPrivate = true,
            ExportName = $"{structure.Name}.static constructor",
        };
        Link(structure, function, []);
        structure.StaticConstructor = function;
        if (structure.Generic is null)
        {
            _module.StaticConstructors.Add(function);
        }
        else if (structure.IsGenericDefinition)
        {
            // Each type made from it runs its own.
            function.Generic!.Shared.IsExact = true;
        }

        Register(function);
    }
}
