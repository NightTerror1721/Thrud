using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>A module after binding: its symbols, the body of each function and the initializers of its globals.</summary>
public sealed class BoundModule(ModuleSymbol module, IReadOnlyDictionary<FunctionSymbol, BoundBlock> bodies)
{
    public ModuleSymbol Module { get; } = module;

    public IReadOnlyDictionary<FunctionSymbol, BoundBlock> Bodies { get; } = bodies;
}

/// <summary>
/// Binds one module: collects its declarations, completes their signatures and types, then binds every body.
/// Constants are computed the first time something needs them, so their order does not matter.
/// </summary>
internal sealed class ModuleBinder
{
    private readonly ModuleSymbol _module;
    private readonly DiagnosticBag _diagnostics;

    private ModuleBinder(ModuleSymbol module, DiagnosticBag diagnostics)
    {
        _module = module;
        _diagnostics = diagnostics;
    }

    public static BoundModule Bind(SyntaxTree tree, string defaultName, DiagnosticBag diagnostics)
    {
        var module = new ModuleSymbol(ModuleName(tree, defaultName), tree);
        var binder = new ModuleBinder(module, diagnostics);
        binder.CollectDeclarations();
        foreach (StructSymbol structure in module.Structs)
        {
            if (structure.IsEnum)
            {
                binder.NumberCases(structure);
            }
        }

        foreach (StructSymbol structure in module.Structs)
        {
            if (structure.IsEnum)
            {
                binder.CompleteCaseData(structure);
            }
            else
            {
                binder.CompleteFieldTypes(structure);
            }
        }

        foreach (StructSymbol structure in module.Structs)
        {
            binder.CheckContainment(structure);
        }

        foreach (FunctionSymbol function in module.Functions)
        {
            binder.CompleteSignature(function);
        }

        foreach (StructSymbol structure in module.Structs)
        {
            binder.MakeAutomaticConstructor(structure);
        }

        binder.CheckOverloads(module.Functions.Where(f => f.Owner is null));
        foreach (StructSymbol structure in module.Structs)
        {
            binder.CheckOverloads(structure.Members.OfType<FunctionSymbol>());
            binder.CheckOverloads(structure.Constructors);
        }

        foreach (GlobalSymbol global in module.Globals)
        {
            binder.CompleteGlobalType(global);
        }

        foreach (ConstantSymbol constant in module.Constants)
        {
            binder.Constant(constant);
        }

        foreach (GlobalSymbol global in module.Globals)
        {
            binder.BindGlobalInitializer(global);
        }

        foreach (StructSymbol structure in module.Structs)
        {
            binder.BindFieldInitializers(structure);
        }

        var bodies = new Dictionary<FunctionSymbol, BoundBlock>();
        foreach (FunctionSymbol function in module.Functions)
        {
            if (function.Body is { } body || function.FunctionKind == FunctionKind.Constructor)
            {
                bodies.Add(function, new Binder(binder, function).BindBody(function.Body));
            }
        }

        return new BoundModule(module, bodies);
    }

    public ModuleSymbol Module => _module;

    public DiagnosticBag Diagnostics => _diagnostics;

    private static string ModuleName(SyntaxTree tree, string defaultName)
    {
        foreach (SyntaxElement item in tree.Root.Items.Items)
        {
            if (item is ModuleDeclarationSyntax declaration && declaration.Path.Names.Count > 0)
            {
                return string.Join('.', declaration.Path.Names.Items.Select(n => n.ValueText));
            }
        }

        return defaultName;
    }

    private void Error(DiagnosticDescriptor descriptor, SyntaxElement where, params object[] arguments) =>
        _diagnostics.Add(descriptor, _module.Tree.Source, where.Span, arguments);

    private void CollectDeclarations()
    {
        foreach (SyntaxElement item in _module.Tree.Root.Items.Items)
        {
            switch (item)
            {
                case SyntaxToken:
                case ModuleDeclarationSyntax:
                    break;
                case ImportDeclarationSyntax import:
                    Error(Codes.NotSupportedYet, import, "imports");
                    break;
                case FunctionDeclarationSyntax function:
                    DeclareFunction(function);
                    break;
                case VariableDeclarationSyntax variable:
                    DeclareGlobal(variable);
                    break;
                case ConstantDeclarationSyntax constant:
                    DeclareConstant(constant);
                    break;
                case TypeDeclarationSyntax { Kind: SyntaxKind.StructDeclaration } structure:
                    DeclareStruct(structure, isClass: false);
                    break;
                case TypeDeclarationSyntax { Kind: SyntaxKind.ClassDeclaration } type:
                    DeclareStruct(type, isClass: true);
                    break;
                case EnumDeclarationSyntax enumeration:
                    DeclareEnum(enumeration);
                    break;
                case DeclarationSyntax declaration:
                    Error(Codes.NotSupportedYet, declaration, Binder.Describe(declaration.Kind));
                    break;
                case StatementSyntax statement:
                    Error(Codes.LooseStatement, statement);
                    break;
            }
        }
    }

    /// <summary>Checks the modifiers of a top-level declaration and says whether it is public.</summary>
    private bool CheckModifiers(DeclarationSyntax declaration) => CheckModifiers(declaration, out _, out _, out _);

    /// <summary>
    /// The modifiers of a declaration: visibility, and the ones a struct and its members accept. Each one the
    /// caller does not ask for, by leaving its flag null, is reported as not valid.
    /// </summary>
    private bool CheckModifiers(DeclarationSyntax declaration, out bool isPrivate, out bool isStatic, out bool isReadonly, bool allowStatic = false, bool allowReadonly = false, bool inClass = false)
    {
        if (declaration.Attributes.Count > 0 && declaration is not EnumDeclarationSyntax)
        {
            Error(Codes.NotSupportedYet, declaration.Attributes, "attributes");
        }

        bool isPublic = false;
        isPrivate = isStatic = isReadonly = false;
        foreach (SyntaxToken modifier in declaration.Modifiers.Items)
        {
            switch (modifier.Kind)
            {
                case SyntaxKind.PublicKeyword:
                    isPublic = true;
                    break;
                case SyntaxKind.PrivateKeyword:
                    isPrivate = true;
                    break;
                case SyntaxKind.InternalKeyword:
                    break;
                case SyntaxKind.StaticKeyword when allowStatic:
                    isStatic = true;
                    break;
                case SyntaxKind.ReadonlyKeyword when allowReadonly:
                    isReadonly = true;
                    break;
                case SyntaxKind.AbstractKeyword or SyntaxKind.VirtualKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.SealedKeyword or SyntaxKind.WeakKeyword when inClass:
                    Error(Codes.NotSupportedYet, modifier, $"'{modifier.Text}'");
                    break;
                default:
                    Error(Codes.ModifierNotValid, modifier, modifier.Text);
                    break;
            }
        }

        return isPublic;
    }

    private bool TryName(SyntaxToken name, out string text)
    {
        text = name.ValueText;
        return !name.IsMissing && text.Length > 0;
    }

    private bool CheckUnique(Symbol symbol, SyntaxToken name)
    {
        foreach (Symbol other in _module.Lookup(symbol.Name))
        {
            if (symbol is FunctionSymbol && other is FunctionSymbol)
            {
                continue;
            }

            _diagnostics.Add(new Diagnostic(
                Codes.DuplicateDeclaration, _module.Tree.Source, name.Span, [symbol.Name],
                [new RelatedLocation(_module.Tree.Source, other.Location, "first declared here")]));
            return false;
        }

        return true;
    }

    private void DeclareFunction(FunctionDeclarationSyntax syntax)
    {
        bool isPublic = CheckModifiers(syntax);
        if (NewFunction(syntax, isPublic) is { } function && CheckUnique(function, syntax.Name))
        {
            _module.Add(function);
        }
    }

    private FunctionSymbol? NewFunction(FunctionDeclarationSyntax syntax, bool isPublic)
    {
        if (!TryName(syntax.Name, out string name))
        {
            return null;
        }

        var function = new FunctionSymbol(name, _module.Tree.Source, syntax.Name.Span, syntax, isPublic);
        if (syntax.TypeParameters is { } typeParameters)
        {
            Error(Codes.NotSupportedYet, typeParameters, "generic functions");
        }

        if (syntax.Yields is { } yields)
        {
            Error(Codes.NotSupportedYet, yields, "generators");
        }

        if (syntax.WhereClauses.Count > 0)
        {
            Error(Codes.NotSupportedYet, syntax.WhereClauses, "generic constraints");
        }

        if (syntax.Body is null)
        {
            Error(Codes.FunctionNeedsBody, syntax.Name, name);
        }

        return function;
    }

    // Structs.

    /// <summary>A struct, or a class: a struct whose values are references to objects that hold its fields.</summary>
    private void DeclareStruct(TypeDeclarationSyntax syntax, bool isClass)
    {
        bool isPublic = CheckModifiers(syntax, out _, out _, out bool isReadonly, allowReadonly: !isClass, inClass: isClass);
        if (!TryName(syntax.Name, out string name))
        {
            return;
        }

        if (syntax.TypeParameters is { } typeParameters)
        {
            Error(Codes.NotSupportedYet, typeParameters, isClass ? "generic classes" : "generic structs");
        }

        if (syntax.Bases is { } bases)
        {
            Error(Codes.NotSupportedYet, bases, isClass ? "inheritance and interfaces" : "interfaces");
        }

        if (syntax.WhereClauses.Count > 0)
        {
            Error(Codes.NotSupportedYet, syntax.WhereClauses, "generic constraints");
        }

        var structure = new StructSymbol(name, _module.Tree.Source, syntax.Name.Span, syntax, isPublic) { IsReadonly = isReadonly, IsClass = isClass };
        if (!CheckUnique(structure, syntax.Name))
        {
            return;
        }

        _module.Add(structure);
        foreach (SyntaxElement item in syntax.Members.Items)
        {
            switch (item)
            {
                case SyntaxToken:
                    break;
                case VariableDeclarationSyntax variable:
                    DeclareStructVariable(structure, variable);
                    break;
                case FunctionDeclarationSyntax function:
                    DeclareMethod(structure, function);
                    break;
                case ConstructorDeclarationSyntax constructor:
                    DeclareConstructor(structure, constructor);
                    break;
                case DeclarationSyntax declaration:
                    Error(Codes.NotSupportedYet, FirstToken(declaration), Binder.Describe(declaration.Kind) + (isClass ? "s in a class" : "s in a struct"));
                    break;
                case StatementSyntax statement:
                    Error(Codes.ExpectedMember, statement, Binder.Describe(statement.Kind));
                    break;
            }
        }
    }

    private static SyntaxElement FirstToken(SyntaxNode syntax) => (SyntaxElement?)syntax.FirstToken ?? syntax;

    /// <summary>A member's name must be unique in its struct, except between the overloads of a function.</summary>
    private bool AddMember(StructSymbol structure, Symbol member, SyntaxToken name)
    {
        foreach (Symbol other in structure.Lookup(member.Name))
        {
            if (member is FunctionSymbol && other is FunctionSymbol)
            {
                continue;
            }

            _diagnostics.Add(new Diagnostic(
                Codes.DuplicateMember, _module.Tree.Source, name.Span, [structure.Name, member.Name],
                [new RelatedLocation(_module.Tree.Source, other.Location, "first declared here")]));
            return false;
        }

        structure.Add(member);
        return true;
    }

    private void DeclareStructVariable(StructSymbol structure, VariableDeclarationSyntax syntax)
    {
        bool isPublic = CheckModifiers(syntax, out bool isPrivate, out bool isStatic, out _, allowStatic: true, inClass: structure.IsClass);
        if (syntax.ElseBody is { } elseBody)
        {
            Error(Codes.NotSupportedYet, elseBody, "let … else");
        }

        if (syntax.Binding is not NameBindingSyntax binding)
        {
            Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
            return;
        }

        if (!TryName(binding.Name, out string name))
        {
            return;
        }

        bool isMutable = syntax.Keyword.Kind == SyntaxKind.VarKeyword;
        if (isMutable && structure.IsReadonly && !isStatic)
        {
            Error(Codes.ModifierNotValid, syntax.Keyword, "var");
            isMutable = false;
        }

        if (isStatic)
        {
            var global = new GlobalSymbol(name, _module.Tree.Source, binding.Name.Span, TypeSymbol.Error, isMutable, isPublic && structure.IsPublic, syntax)
            {
                Owner = structure,
                IsPrivate = isPrivate,
            };
            if (AddMember(structure, global, binding.Name))
            {
                _module.Globals.Add(global);
            }

            return;
        }

        AddMember(structure, new FieldSymbol(name, _module.Tree.Source, binding.Name.Span, structure, isMutable, isPrivate, syntax), binding.Name);
    }

    private void DeclareMethod(StructSymbol structure, FunctionDeclarationSyntax syntax)
    {
        bool isPublic = CheckModifiers(syntax, out bool isPrivate, out bool isStatic, out bool isReadonly, allowStatic: true, allowReadonly: !structure.IsClass, inClass: structure.IsClass);
        if (isStatic && isReadonly)
        {
            Error(Codes.ModifierNotValid, syntax.Modifiers.Items.First(m => m.Kind == SyntaxKind.ReadonlyKeyword), "readonly");
        }

        if (NewFunction(syntax, isPublic && structure.IsPublic) is not { } function)
        {
            return;
        }

        function.Owner = structure;
        function.IsPrivate = isPrivate;
        function.FunctionKind = isStatic ? FunctionKind.Static : FunctionKind.Method;
        function.IsReadonly = !isStatic && (isReadonly || structure.IsReadonly);
        function.ExportName = $"{structure.Name}.{function.Name}";
        if (AddMember(structure, function, syntax.Name))
        {
            _module.AddMember(function);
        }
    }

    private void DeclareConstructor(StructSymbol structure, ConstructorDeclarationSyntax syntax)
    {
        bool isPublic = CheckModifiers(syntax, out bool isPrivate, out bool isStatic, out _, allowStatic: structure.IsClass);
        if (isStatic)
        {
            Error(Codes.NotSupportedYet, syntax.ConstructorWord, "static constructors");
            return;
        }

        if (syntax.OpenBracket is { } bracket)
        {
            Error(Codes.NotSupportedYet, bracket, "constructors of this kind");
        }

        var function = new FunctionSymbol("constructor", _module.Tree.Source, syntax.ConstructorWord.Span, syntax, isPublic && structure.IsPublic)
        {
            Owner = structure,
            IsPrivate = isPrivate,
            FunctionKind = FunctionKind.Constructor,
            ExportName = $"{structure.Name}.constructor",
        };
        structure.Constructors.Add(function);
        _module.AddMember(function);
    }

    // Enums.

    private void DeclareEnum(EnumDeclarationSyntax syntax)
    {
        bool isFlags = false;
        foreach (AttributeListSyntax list in syntax.Attributes.Items)
        {
            foreach (AttributeSyntax attribute in list.Attributes.Items)
            {
                if (list.Target is null && attribute.Arguments is null && attribute.Name.Names.Count == 1 && attribute.Name.Names[0].ValueText == "Flags")
                {
                    isFlags = true;
                }
                else
                {
                    Error(Codes.NotSupportedYet, attribute, "attributes other than [Flags]");
                }
            }
        }

        bool isPublic = CheckModifiers(syntax);
        if (!TryName(syntax.Name, out string name))
        {
            return;
        }

        if (syntax.TypeParameters is { } typeParameters)
        {
            Error(Codes.NotSupportedYet, typeParameters, "generic enums");
        }

        bool hasData = false;
        foreach (EnumCaseSyntax caseSyntax in syntax.Cases)
        {
            hasData |= caseSyntax.Fields is { Parameters.Count: > 0 };
        }

        if (isFlags && hasData)
        {
            Error(Codes.FlagsWithData, syntax.Name);
            hasData = false;
        }

        var enumeration = new StructSymbol(name, _module.Tree.Source, syntax.Name.Span, syntax, isPublic)
        {
            IsEnum = true,
            HasData = hasData,
            IsFlags = isFlags,
        };
        if (!CheckUnique(enumeration, syntax.Name))
        {
            return;
        }

        _module.Add(enumeration);
        foreach (SyntaxElement item in syntax.Members.Items)
        {
            switch (item)
            {
                case SyntaxToken:
                    break;
                case EnumCaseSyntax caseSyntax:
                    if (TryName(caseSyntax.Name, out string caseName))
                    {
                        var enumCase = new EnumCaseSymbol(caseName, _module.Tree.Source, caseSyntax.Name.Span, enumeration, enumeration.Cases.Count, caseSyntax);
                        if (AddMember(enumeration, enumCase, caseSyntax.Name))
                        {
                            enumeration.Cases.Add(enumCase);
                        }
                    }

                    if (caseSyntax.Attributes.Count > 0)
                    {
                        Error(Codes.NotSupportedYet, caseSyntax.Attributes, "attributes");
                    }

                    break;
                case FunctionDeclarationSyntax function:
                    DeclareMethod(enumeration, function);
                    break;
                case VariableDeclarationSyntax variable when variable.Modifiers.Items.Any(m => m.Kind == SyntaxKind.StaticKeyword):
                    DeclareStructVariable(enumeration, variable);
                    break;
                case VariableDeclarationSyntax variable:
                    Error(Codes.EnumMember, variable.Binding, "fields: its data goes in its cases");
                    break;
                case ConstructorDeclarationSyntax constructor:
                    Error(Codes.EnumMember, constructor.ConstructorWord, "constructors");
                    break;
                case DeclarationSyntax declaration:
                    Error(Codes.NotSupportedYet, FirstToken(declaration), Binder.Describe(declaration.Kind) + "s in an enum");
                    break;
                case StatementSyntax statement:
                    Error(Codes.ExpectedMember, statement, Binder.Describe(statement.Kind));
                    break;
            }
        }

        if (isFlags && enumeration.Lookup("None").Count == 0)
        {
            // A [Flags] enum always has None, with no bit set.
            var none = new EnumCaseSymbol("None", _module.Tree.Source, syntax.Name.Span, enumeration, enumeration.Cases.Count, null);
            enumeration.Add(none);
            enumeration.Cases.Add(none);
        }
    }

    /// <summary>
    /// The integer type and the number of each case of an enum without data. A case without a number is the
    /// previous one plus 1; in a <c>[Flags]</c> enum, the next bit above every number before it.
    /// </summary>
    private void NumberCases(StructSymbol enumeration)
    {
        var syntax = (EnumDeclarationSyntax)enumeration.Declaration;
        var binder = new Binder(this, function: null, enumeration);
        if (syntax.Bases is { } bases)
        {
            for (int i = 0; i < bases.Types.Count; i++)
            {
                TypeSyntax baseSyntax = bases.Types[i];
                TypeSymbol? type = baseSyntax is NamedTypeSyntax { TypeArguments: null, Path.Names: [var only] } ? TypeSymbol.FromName(only.ValueText) : null;
                if (i > 0 || type is null)
                {
                    Error(Codes.NotSupportedYet, baseSyntax, "interfaces");
                }
                else if (enumeration.HasData)
                {
                    Error(Codes.EnumDataNumbers, baseSyntax);
                }
                else if (!type.IsInteger)
                {
                    Error(Codes.EnumBaseType, baseSyntax, type.Name);
                }
                else
                {
                    enumeration.EnumBase = type;
                }
            }
        }

        if (enumeration.HasData)
        {
            return;
        }

        TypeSymbol integer = enumeration.EnumBase;
        var seen = new Dictionary<ulong, EnumCaseSymbol>();
        ulong next = enumeration.IsFlags ? 1UL : 0UL, highest = 0;
        bool overflowed = false;
        foreach (EnumCaseSymbol enumCase in enumeration.Cases)
        {
            ulong number;
            if (enumCase.Declaration is null)
            {
                number = 0;
            }
            else if (enumCase.Declaration.Value is { } written)
            {
                if (binder.BindConstantValue(written.Value, integer) is not { } constant)
                {
                    continue;
                }

                number = constant.AsExtended;
                overflowed = false;
            }
            else if (overflowed || (enumeration.IsFlags ? next == 0 : !ConstantValue.Fits(integer, next, integer.IsSigned)))
            {
                Error(Codes.EnumValueRange, enumCase.Declaration.Name, enumCase.Name, integer.Name);
                continue;
            }
            else
            {
                number = next;
            }

            if (enumeration.IsFlags)
            {
                highest |= number;
                next = highest == 0 ? 1 : 1UL << (64 - System.Numerics.BitOperations.LeadingZeroCount(highest));
                overflowed = next == 0 || !ConstantValue.Fits(integer, next, signed: false);
            }
            else
            {
                next = number + 1;
                overflowed = integer.IsSigned ? (long)number == long.MaxValue : number == ulong.MaxValue;
            }

            ulong bits = ConstantValue.Normalize(integer, number);
            if (seen.TryGetValue(bits, out EnumCaseSymbol? other))
            {
                Error(Codes.DuplicateEnumValue, (SyntaxElement?)enumCase.Declaration?.Name ?? syntax.Name, enumCase.Name, new ConstantValue(integer, bits), other.Name);
            }
            else
            {
                seen.Add(bits, enumCase);
            }

            enumCase.Value = new ConstantValue(enumeration.Type, bits);
        }
    }

    /// <summary>
    /// The data of each case of an enum with data, as parts after the tag, and the function its calls are
    /// checked with: its data are parameters, by position or by name, with default values.
    /// </summary>
    private void CompleteCaseData(StructSymbol enumeration)
    {
        var binder = new Binder(this, function: null, enumeration);
        if (!enumeration.HasData)
        {
            foreach (EnumCaseSymbol enumCase in enumeration.Cases)
            {
                if (enumCase.Declaration?.Fields is { } empty)
                {
                    Error(Codes.CaseHasNoData, empty, enumCase.Name);
                }
            }

            return;
        }

        enumeration.EnumParts.Add(("tag", TypeSymbol.I32));
        foreach (EnumCaseSymbol enumCase in enumeration.Cases)
        {
            EnumCaseSyntax syntax = enumCase.Declaration!;
            if (syntax.Value is { } number)
            {
                Error(Codes.EnumDataNumbers, number);
            }

            if (syntax.Fields is not { Parameters.Count: > 0 } list)
            {
                continue;
            }

            var parameters = new List<ParameterSymbol>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (ParameterSyntax parameter in list.Parameters.Items)
            {
                if (parameter.Modifier is { } modifier)
                {
                    Error(Codes.ModifierNotValid, modifier, modifier.Text);
                }

                if (parameter.Attributes.Count > 0)
                {
                    Error(Codes.NotSupportedYet, parameter.Attributes, "attributes");
                }

                string name = parameter.Name.ValueText;
                TypeSymbol type = parameter.Type is null ? TypeSymbol.Error : binder.BindValueType(parameter.Type.Type);
                if (!names.Add(name) && !parameter.Name.IsMissing)
                {
                    Error(Codes.DuplicateParameter, parameter.Name, name);
                }

                if (type.IsReference)
                {
                    Error(Codes.NotSupportedYet, parameter.Type!.Type, "references in enums");
                    type = TypeSymbol.Error;
                }

                int part = enumeration.EnumParts.Count;
                enumeration.EnumParts.Add(($"{enumCase.Name}.{name}", type));
                enumCase.Fields.Add((name, type, part));
                var symbol = new ParameterSymbol(name, _module.Tree.Source, parameter.Name.Span, type, parameters.Count);
                if (parameter.Default is { } defaultValue)
                {
                    symbol.Default = binder.BindConstantValue(defaultValue.Value, type);
                }

                parameters.Add(symbol);
            }

            enumCase.Constructor = new FunctionSymbol(enumCase.Name, _module.Tree.Source, enumCase.Location, null, enumeration.IsPublic)
            {
                Owner = enumeration,
                Case = enumCase,
                FunctionKind = FunctionKind.EnumCase,
                ReturnType = enumeration.Type,
                Parameters = parameters,
            };
        }
    }

    private void CompleteFieldTypes(StructSymbol structure)
    {
        var binder = new Binder(this, function: null, structure);
        foreach (FieldSymbol field in structure.Fields)
        {
            VariableDeclarationSyntax syntax = field.Declaration;
            if (syntax.Type is { } type)
            {
                field.Type = binder.BindValueType(type.Type);
            }
            else if (syntax.Initializer is { } initializer && Binder.IsLiteral(initializer.Value))
            {
                field.Type = binder.BindExpression(initializer.Value, target: null).Type;
            }
            else if (syntax.Initializer is { } construction && ConstructedType(construction.Value) is { } built)
            {
                field.Type = built;
            }
            else
            {
                Error(syntax.Initializer is null ? Codes.VariableNeedsTypeOrValue : Codes.GlobalNeedsType, syntax.Binding, field.Name);
            }

            if (field.Type.IsReference && !structure.IsClass)
            {
                Error(Codes.NotSupportedYet, syntax.Binding, "references in structs");
                field.Type = TypeSymbol.Error;
            }
            else if (field.Type.Special == SpecialType.Null)
            {
                Error(Codes.NullNeedsType, syntax.Binding, field.Name);
                field.Type = TypeSymbol.Error;
            }
        }
    }

    /// <summary>A struct that contains itself, directly or through other structs and tuples, would have no size.</summary>
    private void CheckContainment(StructSymbol structure)
    {
        foreach (FieldSymbol field in structure.Fields)
        {
            if (Contains(field.Type, structure, []))
            {
                Error(Codes.StructContainsItself, field.Declaration.Binding, structure.Name, field.Name);
                field.Type = TypeSymbol.Error;
            }
        }

        foreach (EnumCaseSymbol enumCase in structure.Cases)
        {
            for (int i = 0; i < enumCase.Fields.Count; i++)
            {
                (string name, TypeSymbol type, int part) = enumCase.Fields[i];
                if (Contains(type, structure, []))
                {
                    Error(Codes.StructContainsItself, enumCase.Declaration!.Fields!.Parameters[i].Name, structure.Name, $"{enumCase.Name}.{name}");
                    enumCase.Fields[i] = (name, TypeSymbol.Error, part);
                    structure.EnumParts[part] = (structure.EnumParts[part].Name, TypeSymbol.Error);
                }
            }
        }

        static bool Contains(TypeSymbol type, StructSymbol target, HashSet<StructSymbol> seen)
        {
            if (type.IsTuple)
            {
                return type.Elements.Any(e => Contains(e, target, seen));
            }

            if (type.Struct is not { } inner)
            {
                return false;
            }

            return inner == target || (seen.Add(inner)
                && (inner.Fields.Any(f => Contains(f.Type, target, seen)) || inner.EnumParts.Any(p => Contains(p.Type, target, seen))));
        }
    }

    /// <summary>
    /// A struct without a written constructor gets one with its fields that are not private, in order;
    /// those with an initial value are optional.
    /// </summary>
    private void MakeAutomaticConstructor(StructSymbol structure)
    {
        if (structure.Constructors.Count > 0 || structure.IsEnum)
        {
            return;
        }

        if (structure.IsClass)
        {
            MakeAutomaticClassConstructor(structure);
            return;
        }

        var function = new FunctionSymbol(structure.Name, _module.Tree.Source, structure.Location, null, structure.IsPublic)
        {
            Owner = structure,
            FunctionKind = FunctionKind.AutomaticConstructor,
            ReturnType = structure.Type,
        };
        var parameters = new List<ParameterSymbol>();
        foreach (FieldSymbol field in structure.Fields)
        {
            if (field.IsPrivate)
            {
                if (field.Declaration.Initializer is null)
                {
                    Error(Codes.PrivateFieldNeedsConstructor, field.Declaration.Binding, field.Name, structure.Name);
                }

                continue;
            }

            parameters.Add(new ParameterSymbol(field.Name, _module.Tree.Source, field.Location, field.Type, parameters.Count) { Field = field });
        }

        function.Parameters = parameters;
        structure.AutomaticConstructor = function;
    }

    /// <summary>
    /// A class without a written constructor has one without parameters, which gives the fields their initial
    /// values; every field needs one. Unlike that of a struct, it is a function, called after New.
    /// </summary>
    private void MakeAutomaticClassConstructor(StructSymbol structure)
    {
        foreach (FieldSymbol field in structure.Fields)
        {
            if (field.Declaration.Initializer is null)
            {
                Error(Codes.ClassNeedsConstructor, field.Declaration.Binding, structure.Name, field.Name);
            }
        }

        var function = new FunctionSymbol("constructor", _module.Tree.Source, structure.Location, null, structure.IsPublic)
        {
            Owner = structure,
            FunctionKind = FunctionKind.Constructor,
            ExportName = $"{structure.Name}.constructor",
        };
        function.This = new ParameterSymbol("this", _module.Tree.Source, structure.Location, structure.Type, -1);
        structure.Constructors.Add(function);
        _module.AddMember(function);
    }

    /// <summary>
    /// The initial values of the fields. Constructors assign them first; the automatic constructor uses them
    /// for the arguments left out, as constants when they are.
    /// </summary>
    private void BindFieldInitializers(StructSymbol structure)
    {
        var binder = new Binder(this, function: null, structure);
        foreach (FieldSymbol field in structure.Fields)
        {
            if (field.Declaration.Initializer is { } initializer)
            {
                field.Initializer = binder.BindConverted(initializer.Value, field.Type);
            }
        }

        // A new object is zeroed: an automatic constructor that only gives fields zero or null does nothing.
        if (structure.IsClass && structure.Constructors is [{ Declaration: null } empty])
        {
            empty.IsEmptyConstructor = structure.Fields.All(f => f.Initializer is null || IsZero(f.Initializer));
        }

        if (structure.AutomaticConstructor is { } automatic)
        {
            foreach (ParameterSymbol parameter in automatic.Parameters)
            {
                if (parameter.Field!.Initializer is { } value)
                {
                    if (value.Constant is { } constant)
                    {
                        parameter.Default = constant;
                    }
                    else
                    {
                        parameter.DefaultExpression = value;
                    }
                }
            }
        }
    }

    /// <summary>A value that a new object already has: zero, false or null.</summary>
    internal static bool IsZero(BoundExpression value) => value.Constant is { Bits: 0 } && !value.Type.IsAggregate;

    private void DeclareGlobal(VariableDeclarationSyntax syntax)
    {
        bool isPublic = CheckModifiers(syntax);
        if (syntax.ElseBody is { } elseBody)
        {
            Error(Codes.NotSupportedYet, elseBody, "let … else");
        }

        if (syntax.Binding is not NameBindingSyntax binding)
        {
            Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
            return;
        }

        if (!TryName(binding.Name, out string name))
        {
            return;
        }

        bool isMutable = syntax.Keyword.Kind == SyntaxKind.VarKeyword;
        var global = new GlobalSymbol(name, _module.Tree.Source, binding.Name.Span, TypeSymbol.Error, isMutable, isPublic, syntax);
        if (CheckUnique(global, binding.Name))
        {
            _module.Add(global);
        }
    }

    private void DeclareConstant(ConstantDeclarationSyntax syntax)
    {
        CheckModifiers(syntax);
        if (syntax.Binding is not NameBindingSyntax binding)
        {
            Error(Codes.NotSupportedYet, syntax.Binding, "destructuring");
            return;
        }

        if (!TryName(binding.Name, out string name))
        {
            return;
        }

        var constant = new ConstantSymbol(name, _module.Tree.Source, binding.Name.Span, syntax);
        if (CheckUnique(constant, binding.Name))
        {
            _module.Add(constant);
        }
    }

    private void CompleteSignature(FunctionSymbol function)
    {
        ParameterListSyntax? list = function.Declaration switch
        {
            FunctionDeclarationSyntax f => f.Parameters,
            ConstructorDeclarationSyntax c => c.Parameters,
            _ => null,
        };
        var binder = new Binder(this, function: null, function.Owner);
        var parameters = new List<ParameterSymbol>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (ParameterSyntax parameter in list?.Parameters.Items ?? [])
        {
            if (parameter.Attributes.Count > 0)
            {
                Error(Codes.NotSupportedYet, parameter.Attributes, "attributes");
            }

            RefKind refKind = RefKind.None;
            if (parameter.Modifier is { } modifier)
            {
                switch (modifier.Kind)
                {
                    case SyntaxKind.RefKeyword:
                        refKind = RefKind.Ref;
                        break;
                    case SyntaxKind.InKeyword:
                        refKind = RefKind.In;
                        break;
                    case SyntaxKind.OutKeyword:
                        refKind = RefKind.Out;
                        break;
                    default:
                        Error(Codes.NotSupportedYet, modifier, $"'{modifier.Text}' parameters");
                        break;
                }
            }

            string name = parameter.Name.ValueText;
            // The parser always gives a parameter its type, or reports that it is missing.
            TypeSymbol type = parameter.Type is null ? TypeSymbol.Error : binder.BindValueType(parameter.Type.Type);
            if (refKind != RefKind.None && type.IsReference)
            {
                // The pointer would reach a reference that the frame or the heap owns: that needs the stores that count.
                Error(Codes.NotSupportedYet, parameter.Modifier!, "ref, in and out parameters of reference types");
                refKind = RefKind.None;
            }

            if (refKind != RefKind.None && type.Size > 256)
            {
                // Fields are reached through the pointer with an offset of one byte.
                Error(Codes.NotSupportedYet, parameter.Name, "a ref, in or out parameter larger than 256 bytes");
            }

            if (!names.Add(name) && !parameter.Name.IsMissing)
            {
                Error(Codes.DuplicateParameter, parameter.Name, name);
            }

            var symbol = new ParameterSymbol(name, _module.Tree.Source, parameter.Name.Span, type, parameters.Count, refKind);
            if (parameter.Default is { } defaultValue)
            {
                if (refKind != RefKind.None)
                {
                    Error(Codes.ModifierNotValid, parameter.Modifier!, parameter.Modifier!.Text);
                }

                symbol.Default = binder.BindConstantValue(defaultValue.Value, type);
            }

            parameters.Add(symbol);
        }

        function.Parameters = parameters;
        if (function.FunctionKind == FunctionKind.Constructor)
        {
            // A struct's constructor returns the value; a class's receives the new object as this.
            if (function.Owner!.IsClass)
            {
                function.This = new ParameterSymbol("this", _module.Tree.Source, function.Location, function.Owner.Type, -1);
            }
            else
            {
                function.ReturnType = function.Owner.Type;
            }

            return;
        }

        var syntax = (FunctionDeclarationSyntax)function.Declaration!;
        function.ReturnType = syntax.ReturnType is { } returnType ? binder.BindReturnType(returnType.Type) : TypeSymbol.Void;
        if (function.FunctionKind == FunctionKind.Method)
        {
            // The this of a class is a reference: its fields change through it, the reference itself never.
            function.This = new ParameterSymbol("this", _module.Tree.Source, function.Location, function.Owner!.Type, -1, isMutable: !function.IsReadonly && !function.Owner.IsClass);
        }
    }

    /// <summary>
    /// Overloads must differ in their parameter types, where <c>ref</c> and <c>out</c> count and <c>in</c> does
    /// not; public ones get the types in their exported name.
    /// </summary>
    private void CheckOverloads(IEnumerable<FunctionSymbol> functions)
    {
        static (TypeSymbol, bool) Key(ParameterSymbol p) => (p.Type, p.RefKind is RefKind.Ref or RefKind.Out);

        foreach (IGrouping<string, FunctionSymbol> group in functions.GroupBy(f => f.Name))
        {
            List<FunctionSymbol> overloads = [.. group];
            for (int i = 1; i < overloads.Count; i++)
            {
                for (int j = 0; j < i; j++)
                {
                    if (overloads[i].Parameters.Select(Key).SequenceEqual(overloads[j].Parameters.Select(Key)))
                    {
                        _diagnostics.Add(new Diagnostic(
                            Codes.DuplicateOverload, _module.Tree.Source, overloads[i].Location, [overloads[i].Name],
                            [new RelatedLocation(_module.Tree.Source, overloads[j].Location, "the other overload")]));
                        break;
                    }
                }
            }

            if (overloads.Count > 1)
            {
                foreach (FunctionSymbol function in overloads)
                {
                    function.ExportName = $"{function.ExportName}({string.Join(",", function.Parameters.Select(p => (p.RefKind == RefKind.None ? "" : p.RefKind.ToString().ToLowerInvariant() + " ") + p.Type.Name))})";
                }
            }
        }
    }

    /// <summary>
    /// The type that <c>S(…)</c>, <c>E.Case</c> or <c>E.Case(…)</c> gives, which gives a field or a global its
    /// type without binding the value.
    /// </summary>
    private TypeSymbol? ConstructedType(ExpressionSyntax value)
    {
        ExpressionSyntax syntax = Binder.Unparenthesize(value);
        if (syntax is InvocationSyntax invocation)
        {
            syntax = invocation.Target;
            if (syntax is NameExpressionSyntax { Name: { IsMissing: false } name } && _module.Lookup(name.ValueText) is [StructSymbol { IsEnum: false } structure])
            {
                return structure.Type;
            }
        }

        return syntax is MemberAccessSyntax { Target: NameExpressionSyntax { Name: { IsMissing: false } type }, Name: { IsMissing: false } member }
            && _module.Lookup(type.ValueText) is [StructSymbol { IsEnum: true } enumeration]
            && enumeration.Lookup(member.ValueText) is [EnumCaseSymbol]
            ? enumeration.Type
            : null;
    }

    private void CompleteGlobalType(GlobalSymbol global)
    {
        VariableDeclarationSyntax syntax = global.Declaration;
        var binder = new Binder(this, function: null, global.Owner);
        if (syntax.Type is { } type)
        {
            global.Type = binder.BindValueType(type.Type);
        }
        else if (syntax.Initializer is { } initializer)
        {
            if (Binder.IsLiteral(initializer.Value))
            {
                global.Type = binder.BindExpression(initializer.Value, target: null).Type;
            }
            else if (ConstructedType(initializer.Value) is { } built)
            {
                global.Type = built;
            }
            else
            {
                Error(Codes.GlobalNeedsType, global.Declaration.Binding);
            }
        }
        else
        {
            Error(Codes.VariableNeedsTypeOrValue, global.Declaration.Binding, global.Name);
        }
    }

    private void BindGlobalInitializer(GlobalSymbol global)
    {
        if (global.Declaration.Initializer is { } initializer)
        {
            var binder = new Binder(this, function: null, global.Owner);
            global.Initializer = binder.BindConverted(initializer.Value, global.Type);
        }
    }

    /// <summary>Computes a constant the first time it is needed; null if it has an error or a cycle.</summary>
    public ConstantValue? Constant(ConstantSymbol constant, SyntaxElement? use = null)
    {
        switch (constant.State)
        {
            case ConstantState.Done:
                return constant.Value;
            case ConstantState.InProgress:
                Error(Codes.ConstantCycle, use ?? constant.Declaration.Binding, constant.Name);
                return null;
        }

        constant.State = ConstantState.InProgress;
        ConstantDeclarationSyntax syntax = constant.Declaration;
        var binder = new Binder(this, function: null);
        TypeSymbol? type = syntax.Type is { } annotation ? binder.BindValueType(annotation.Type) : null;
        if (syntax.Value is not { } value)
        {
            Error(Codes.NotConstant, syntax.Binding);
            constant.Type = type ?? TypeSymbol.Error;
        }
        else if (type is null)
        {
            BoundExpression bound = binder.BindExpression(value.Value, target: null);
            constant.Type = bound.Type;
            constant.Value = binder.RequireConstant(bound);
            if (bound is BoundLiteral { Adaptable: { } adaptable })
            {
                constant.Adaptable = adaptable;
            }
        }
        else
        {
            constant.Type = type;
            constant.Value = binder.BindConstantValue(value.Value, type);
        }

        if (constant.Type.HasValue is false && !constant.Type.IsError)
        {
            Error(Codes.TypeNotValid, syntax.Binding, constant.Type.Name);
            constant.Value = null;
        }

        constant.State = ConstantState.Done;
        return constant.Value;
    }
}
