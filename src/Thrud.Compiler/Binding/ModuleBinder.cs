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
            binder.CompleteFieldTypes(structure);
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
                    DeclareStruct(structure);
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
    private bool CheckModifiers(DeclarationSyntax declaration, out bool isPrivate, out bool isStatic, out bool isReadonly, bool allowStatic = false, bool allowReadonly = false)
    {
        if (declaration.Attributes.Count > 0)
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

    private void DeclareStruct(TypeDeclarationSyntax syntax)
    {
        bool isPublic = CheckModifiers(syntax, out _, out _, out bool isReadonly, allowReadonly: true);
        if (!TryName(syntax.Name, out string name))
        {
            return;
        }

        if (syntax.TypeParameters is { } typeParameters)
        {
            Error(Codes.NotSupportedYet, typeParameters, "generic structs");
        }

        if (syntax.Bases is { } bases)
        {
            Error(Codes.NotSupportedYet, bases, "interfaces");
        }

        if (syntax.WhereClauses.Count > 0)
        {
            Error(Codes.NotSupportedYet, syntax.WhereClauses, "generic constraints");
        }

        var structure = new StructSymbol(name, _module.Tree.Source, syntax.Name.Span, syntax, isPublic) { IsReadonly = isReadonly };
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
                    Error(Codes.NotSupportedYet, FirstToken(declaration), Binder.Describe(declaration.Kind) + "s in a struct");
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
        bool isPublic = CheckModifiers(syntax, out bool isPrivate, out bool isStatic, out _, allowStatic: true);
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
        bool isPublic = CheckModifiers(syntax, out bool isPrivate, out bool isStatic, out bool isReadonly, allowStatic: true, allowReadonly: true);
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
        bool isPublic = CheckModifiers(syntax, out bool isPrivate, out _, out _);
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
            else if (syntax.Initializer is { } construction && ConstructedStruct(construction.Value) is { } built)
            {
                field.Type = built.Type;
            }
            else
            {
                Error(syntax.Initializer is null ? Codes.VariableNeedsTypeOrValue : Codes.GlobalNeedsType, syntax.Binding, field.Name);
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

            return inner == target || (seen.Add(inner) && inner.Fields.Any(f => Contains(f.Type, target, seen)));
        }
    }

    /// <summary>
    /// A struct without a written constructor gets one with its fields that are not private, in order;
    /// those with an initial value are optional.
    /// </summary>
    private void MakeAutomaticConstructor(StructSymbol structure)
    {
        if (structure.Constructors.Count > 0)
        {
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
            function.ReturnType = function.Owner!.Type;
            return;
        }

        var syntax = (FunctionDeclarationSyntax)function.Declaration!;
        function.ReturnType = syntax.ReturnType is { } returnType ? binder.BindReturnType(returnType.Type) : TypeSymbol.Void;
        if (function.FunctionKind == FunctionKind.Method)
        {
            function.This = new ParameterSymbol("this", _module.Tree.Source, function.Location, function.Owner!.Type, -1, isMutable: !function.IsReadonly);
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

    /// <summary>The struct that <c>S(…)</c> builds, which gives a field or a global its type without binding the value.</summary>
    private StructSymbol? ConstructedStruct(ExpressionSyntax value) =>
        Binder.Unparenthesize(value) is InvocationSyntax { Target: NameExpressionSyntax { Name: { IsMissing: false } name } }
            && _module.Lookup(name.ValueText) is [StructSymbol structure]
            ? structure
            : null;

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
            else if (ConstructedStruct(initializer.Value) is { } built)
            {
                global.Type = built.Type;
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
