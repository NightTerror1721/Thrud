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
        foreach (FunctionSymbol function in module.Functions)
        {
            binder.CompleteSignature(function);
        }

        binder.CheckOverloads();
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

        var bodies = new Dictionary<FunctionSymbol, BoundBlock>();
        foreach (FunctionSymbol function in module.Functions)
        {
            if (function.Declaration.Body is { } body)
            {
                bodies.Add(function, new Binder(binder, function).BindBody(body));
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
    private bool CheckModifiers(DeclarationSyntax declaration)
    {
        if (declaration.Attributes.Count > 0)
        {
            Error(Codes.NotSupportedYet, declaration.Attributes, "attributes");
        }

        bool isPublic = false;
        foreach (SyntaxToken modifier in declaration.Modifiers.Items)
        {
            switch (modifier.Kind)
            {
                case SyntaxKind.PublicKeyword:
                    isPublic = true;
                    break;
                case SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword:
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
        if (!TryName(syntax.Name, out string name))
        {
            return;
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

        if (CheckUnique(function, syntax.Name))
        {
            _module.Add(function);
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
        FunctionDeclarationSyntax syntax = function.Declaration;
        var binder = new Binder(this, function: null);
        var parameters = new List<ParameterSymbol>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (ParameterSyntax parameter in syntax.Parameters.Parameters.Items)
        {
            if (parameter.Attributes.Count > 0)
            {
                Error(Codes.NotSupportedYet, parameter.Attributes, "attributes");
            }

            if (parameter.Modifier is { } modifier)
            {
                Error(Codes.NotSupportedYet, modifier, $"'{modifier.Text}' parameters");
            }

            string name = parameter.Name.ValueText;
            // The parser always gives a parameter its type, or reports that it is missing.
            TypeSymbol type = parameter.Type is null ? TypeSymbol.Error : binder.BindValueType(parameter.Type.Type);

            if (!names.Add(name) && !parameter.Name.IsMissing)
            {
                Error(Codes.DuplicateParameter, parameter.Name, name);
            }

            var symbol = new ParameterSymbol(name, _module.Tree.Source, parameter.Name.Span, type, parameters.Count);
            if (parameter.Default is { } defaultValue)
            {
                symbol.Default = binder.BindConstantValue(defaultValue.Value, type);
            }

            parameters.Add(symbol);
        }

        function.Parameters = parameters;
        function.ReturnType = syntax.ReturnType is { } returnType ? binder.BindReturnType(returnType.Type) : TypeSymbol.Void;
    }

    /// <summary>Overloads must differ in their parameter types; public ones get the types in their exported name.</summary>
    private void CheckOverloads()
    {
        foreach (IGrouping<string, FunctionSymbol> group in _module.Functions.GroupBy(f => f.Name))
        {
            List<FunctionSymbol> overloads = [.. group];
            for (int i = 1; i < overloads.Count; i++)
            {
                for (int j = 0; j < i; j++)
                {
                    if (overloads[i].Parameters.Select(p => p.Type).SequenceEqual(overloads[j].Parameters.Select(p => p.Type)))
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
                    function.ExportName = $"{function.Name}({string.Join(",", function.Parameters.Select(p => p.Type.Name))})";
                }
            }
        }
    }

    private void CompleteGlobalType(GlobalSymbol global)
    {
        VariableDeclarationSyntax syntax = global.Declaration;
        var binder = new Binder(this, function: null);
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
            var binder = new Binder(this, function: null);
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
