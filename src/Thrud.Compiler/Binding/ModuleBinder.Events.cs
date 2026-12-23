using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Binding;

/// <summary>
/// Events: their storage, a field of the object or a global for static ones and those of the module, and
/// the two functions that change it, <c>+=</c> and <c>-=</c>. An interface has only the two functions,
/// which the event of the same name in a class implements.
/// </summary>
internal sealed partial class ModuleBinder
{
    private readonly List<EventSymbol> _events = [];

    /// <summary>The names of the events of the module's types: a member with one of them may be an event.</summary>
    internal HashSet<string>? EventNames => _module.Types.EventNames;

    /// <summary><c>event damaged(amount: int)</c> in a struct, a class, an interface, or the module when <paramref name="structure"/> is null.</summary>
    private void DeclareEvent(StructSymbol? structure, EventDeclarationSyntax syntax)
    {
        Modifiers allowed = structure is null || structure.IsInterface ? Modifiers.None : Modifiers.Static;
        Modifiers modifiers = CheckModifiers(syntax, allowed, structure?.IsClass == true);
        if (_module.IsHost)
        {
            Error(Codes.NotSupportedYet, syntax.EventKeyword, "events in host modules");
            return;
        }

        if (!TryName(syntax.Name, out string name))
        {
            return;
        }

        bool isStatic = structure is null || modifiers.Has(Modifiers.Static);
        if (structure is { IsClass: false } && !isStatic)
        {
            // A copy of a struct would have copies of its subscribers.
            Error(Codes.EventInStruct, syntax.Name, name, structure.Name);
            isStatic = true;
        }

        bool isPublic = (modifiers.Has(Modifiers.Public) || structure?.IsInterface == true) && (structure?.IsPublic ?? true);
        var symbol = new EventSymbol(name, Source, syntax.Name.Span, syntax, isPublic)
        {
            Owner = structure,
            IsStatic = isStatic,
            IsPrivate = modifiers.Has(Modifiers.Private),
        };
        if (structure is null ? !CheckUnique(symbol, syntax.Name) : !AddMember(structure, symbol, syntax.Name))
        {
            return;
        }

        if (structure is null)
        {
            _module.Add(symbol);
        }
        else
        {
            (_module.Types.EventNames ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
        }

        if (structure?.Completer is null)
        {
            DeclareAttributes(syntax.Attributes, AttributeTarget.Event, symbol, syntax);
        }

        symbol.Subscribe = EventFunction(symbol, removes: false);
        symbol.Unsubscribe = EventFunction(symbol, removes: true);
        structure?.Generic?.Events.Add(symbol);
        if (structure?.Completer is null)
        {
            _events.Add(symbol);
        }

        if (structure?.IsInterface == true)
        {
            return;
        }

        if (isStatic)
        {
            var global = new GlobalSymbol(name, Source, syntax.Name.Span, TypeSymbol.Error, isMutable: true, isPublic: false, declaration: null)
            {
                Owner = structure,
                IsPrivate = true,
                Event = symbol,
            };
            symbol.Global = global;
            if (structure is null)
            {
                global.Module = _module;
                _module.Globals.Add(global);
            }
            else
            {
                AddStatic(structure, global);
            }
        }
        else
        {
            // Hidden, as the storage of a property is: only the event names it.
            var field = new FieldSymbol(name, Source, syntax.Name.Span, structure!, isMutable: true, isPrivate: true, declaration: null)
            {
                Event = symbol,
                Ordinal = structure!.Fields.Count,
            };
            structure.Fields.Add(field);
            symbol.Field = field;
        }
    }

    /// <summary><c>&lt;add damaged&gt;</c> or <c>&lt;remove damaged&gt;</c>: abstract in an interface, made from the storage elsewhere.</summary>
    private FunctionSymbol EventFunction(EventSymbol symbol, bool removes)
    {
        StructSymbol? owner = symbol.Owner;
        string name = $"<{(removes ? "remove" : "add")} {symbol.Name}>";
        var function = new FunctionSymbol(name, Source, symbol.Location, declaration: null, symbol.IsPublic)
        {
            Owner = owner,
            FunctionKind = owner is null ? FunctionKind.Function : symbol.IsStatic ? FunctionKind.Static : FunctionKind.Method,
            IsPrivate = symbol.IsPrivate,
            Event = symbol,
            Removes = removes,
            ExportName = owner is null ? name : $"{owner.Name}.{name}",
        };
        if (owner is not null)
        {
            Link(owner, function, []);
        }

        if (owner?.IsInterface == true)
        {
            function.IsAbstract = true;
            function.IsVirtual = true;
            AddMember(owner, function, symbol.Declaration.Name);
            if (owner.Completer is null)
            {
                _abstract.Add(function);
            }

            return function;
        }

        if (owner is not null)
        {
            // A member, so that a class finds the one an interface asks for.
            AddMember(owner, function, symbol.Declaration.Name);
        }

        Register(function);
        return function;
    }

    /// <summary>The types of the parameters, and with them those of the subscribers, of the storage and of the two functions.</summary>
    private void CompleteEvent(EventSymbol symbol)
    {
        var binder = new Binder(this, function: null, symbol.Owner);
        IReadOnlyList<ParameterSyntax> list = symbol.Declaration.Parameters.Parameters.Items;
        var types = new TypeSymbol[list.Count];
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < list.Count; i++)
        {
            ParameterSyntax parameter = list[i];
            if (parameter.Modifier is { } modifier)
            {
                Error(Codes.EventParameter, modifier, symbol.Name);
            }
            else if (parameter.Default is { } defaultValue)
            {
                Error(Codes.EventParameter, defaultValue, symbol.Name);
            }

            if (!names.Add(parameter.Name.ValueText) && !parameter.Name.IsMissing)
            {
                Error(Codes.DuplicateParameter, parameter.Name, parameter.Name.ValueText);
            }

            types[i] = parameter.Type is null ? TypeSymbol.Error : binder.BindValueType(parameter.Type.Type);
        }

        TypeSymbol handler = types.Any(t => t.IsError) ? TypeSymbol.Error : _module.FunctionType(types, new RefKind[types.Length], TypeSymbol.Void);
        symbol.Handler = handler;
        TypeSymbol storage = handler.ArrayOf.Nullable;
        if (symbol.Field is { } field)
        {
            field.Type = storage;
        }

        if (symbol.Global is { } global)
        {
            global.Type = storage;
        }

        foreach (FunctionSymbol function in (ReadOnlySpan<FunctionSymbol>)[symbol.Subscribe, symbol.Unsubscribe])
        {
            function.Pending = null;
            function.Parameters = [new ParameterSymbol("handler", Source, symbol.Location, handler, 0)];
            if (function.FunctionKind == FunctionKind.Method)
            {
                function.This = new ParameterSymbol("this", Source, symbol.Location, symbol.Owner!.Type, -1);
            }
        }
    }
}
