using Thrud.Compiler.Emit.Bytecode;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Binding;

/// <summary>Reflection: the objects of the types that the code names, the types that the file describes, and what makes the attributes.</summary>
internal sealed partial class ModuleBinder
{
    /// <summary>Whether some code of the program, or of a module it uses, reflects: only then do files say more of their types.</summary>
    internal bool Reflects => _context.Reflects;

    private Dictionary<string, GlobalSymbol>? _typeObjects;

    /// <summary>
    /// Where the module keeps the <c>Type</c> of a type that its code names: a variable of its own, null until the first use.
    /// </summary>
    internal GlobalSymbol TypeObjectOf(TypeSymbol type)
    {
        string name = SharedNames.Of(type);
        TypeSymbol kept = _module.Standard("Type")!.Type.Nullable;
        if (_checked is not null)
        {
            // Only checked: what it uses does not join the module.
            return new GlobalSymbol(name, Source, default, kept, isMutable: true, isPublic: false, null);
        }

        _typeObjects ??= new Dictionary<string, GlobalSymbol>(StringComparer.Ordinal);
        if (!_typeObjects.TryGetValue(name, out GlobalSymbol? known))
        {
            known = new GlobalSymbol($"<type {name}>", Source, default, kept, isMutable: true, isPublic: false, null) { Module = _module };
            _module.Globals.Add(known);
            _module.Named.Add(type);
            _typeObjects.Add(name, known);
            Reflect(type);
        }

        return known;
    }

    // The types that the file describes.

    private HashSet<TypeSymbol>? _reflected;
    private int _describedLive;
    private int _describedTypes;

    /// <summary>
    /// The file says the members of a type, if it is its place: the module that declares it, or for an instance of a
    /// generic one any that uses it.
    /// </summary>
    private void Reflect(TypeSymbol type)
    {
        type = type.WithoutViews;
        if (type.IsNullable)
        {
            type = type.Underlying!;
        }

        if (type.IsArray || type.IsFixedArray)
        {
            Reflect(type.ElementType!);
            return;
        }

        if ((type.Struct ?? type.Class) is not { } structure || structure.Boxed is not null || structure.EntryOf is not null || structure.IsOfModule || structure.IsAny)
        {
            return;
        }

        foreach (TypeSymbol? part in (TypeSymbol?[])[structure.ListElement, structure.MapKey, structure.MapValue])
        {
            if (part is not null)
            {
                Reflect(part);
            }
        }

        if (structure.IsOfLanguage || structure.StandardName is not null || structure.IsGenericDefinition || type.HasParameter()
            || (structure.Generic is null && structure.Module != _module))
        {
            return;
        }

        if ((_reflected ??= []).Add(type))
        {
            _module.Reflected.Add(type);
        }
    }

    /// <summary>
    /// Takes the types that the code bound until now uses, and those of their fields, whose values need a box to be read
    /// as <c>any</c>. Whether there were more.
    /// </summary>
    private bool CompleteReflection()
    {
        if (!_context.Reflects || _module.IsDeclarations || _module.Reference is not null)
        {
            return false;
        }

        if (_module.LevelOf is null)
        {
            _module.LevelOf = LevelOf;
            foreach (StructSymbol structure in _module.Structs)
            {
                Reflect(structure.Type);
            }
        }

        bool found = false;
        for (; _describedLive < _live.Count || _describedTypes < _module.Reflected.Count; found = true)
        {
            if (_describedLive < _live.Count)
            {
                StructSymbol live = _live[_describedLive++];
                Reflect(live.Boxed ?? live.Type);
                continue;
            }

            StructSymbol structure = _module.Reflected[_describedTypes++] is var type ? (type.Struct ?? type.Class)! : null!;
            SyntaxNode syntax = structure.Declaration;
            if (structure.Parent is { } parent)
            {
                Reflect(parent.Type);
            }

            foreach (StructSymbol contract in structure.AllInterfaces)
            {
                Reflect(contract.Type);
            }

            IEnumerable<TypeSymbol> fields = structure.Fields.Where(IsReflected).Select(f => f.Type)
                .Concat(structure.Members.OfType<GlobalSymbol>().Where(g => g.Property is null && g.Event is null).Select(g => g.Type));
            foreach (TypeSymbol field in fields)
            {
                TypeSymbol held = field.WithoutViews.NonNull;
                Reflect(held);
                if (held.IsHeldInBox)
                {
                    UseBox(held, syntax);
                }
            }
        }

        return found;
    }

    /// <summary>Whether it is a field that the program declares, not the storage of a property or an event.</summary>
    internal static bool IsReflected(FieldSymbol field) => field.Property is null && field.Declaration is not null;

    /// <summary>From where a member of a type can be used, by its word and that of the type.</summary>
    private ReflectedVisibility LevelOf(Symbol member, StructSymbol owner)
    {
        (bool isPrivate, bool isProtected) = member switch
        {
            FieldSymbol field => (field.IsPrivate, field.IsProtected),
            PropertySymbol property => (property.IsPrivate, property.IsProtected),
            FunctionSymbol function => (function.IsPrivate, function.IsProtected),
            GlobalSymbol global => (global.IsPrivate, false),
            _ => (false, false),
        };
        return isPrivate ? ReflectedVisibility.Private
            : isProtected ? ReflectedVisibility.Protected
            : VisibilityOf(owner) switch
            {
                Visibility.Private => ReflectedVisibility.Module,
                Visibility.Internal => ReflectedVisibility.Internal,
                _ => IsInternal(member) ? ReflectedVisibility.Internal : ReflectedVisibility.Public,
            };
    }

    // Attributes.

    /// <summary>Whether reflection gives what has an attribute: a type or one of its members, and so the parameters of its methods.</summary>
    private static bool IsReflected(Symbol? on) =>
        on is StructSymbol or FieldSymbol or PropertySymbol or EnumCaseSymbol or FunctionSymbol { Owner: not null, FunctionKind: FunctionKind.Method or FunctionKind.Static } or GlobalSymbol { Owner: not null };

    /// <summary>The function that makes an attribute, which runs when a script asks for it.</summary>
    private FunctionSymbol FactoryOf(BoundExpression made, AttributeSyntax syntax)
    {
        TypeSymbol attribute = _module.Types.Attribute!.Type;
        FunctionSymbol function = NewSynthesized($"<attribute {_module.Attributes.Count}>", attribute);
        function.HasValueBranches = true;
        _module.AddMember(function);
        LambdaBodies.Add(function, new BoundBlock(syntax, [new BoundReturn(syntax, new BoundConversion(syntax, made, attribute, isExplicit: false, null))]));
        return function;
    }

    private FunctionSymbol? _allAttributes;

    /// <summary>The function of the module that makes all the attributes of a type or a member, as an array that nobody changes.</summary>
    internal FunctionSymbol AllAttributes()
    {
        if (_allAttributes is null)
        {
            FunctionSymbol function = NewSynthesized("<attributes>", _module.Types.Attribute!.Type.ArrayOf.As(ViewKind.Readonly), ("of", TypeSymbol.Environment));
            function.HasValueBranches = true;
            BoundBlock body = new Binder(this, function).BindAllAttributes(_module.Tree.Root, function);
            if (_checked is not null)
            {
                return function;
            }

            _allAttributes = function;
            _module.AddMember(function);
            LambdaBodies.Add(function, body);
        }

        return _allAttributes;
    }

    /// <summary>The package of the module whose names the code being bound uses.</summary>
    internal string PackageOfNames => _context.Packages?.GetValueOrDefault(Source) ?? _context.Package;
}
