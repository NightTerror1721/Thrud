using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>What a function of the compiler does with the values of a type, or with the keys of a map.</summary>
internal enum SynthesizedKind : byte
{
    Equals,
    Hash,
    KeyHash,
    KeyFind,
    KeyAt,
    KeyInsert,
    KeyAdd,
    KeyRemove,
}

/// <summary>
/// The <c>equals</c> and the <c>hash()</c> that types declare, the functions that compare the values of the others,
/// and those of the maps whose keys the script compares. A module has only those that its code uses.
/// </summary>
internal sealed partial class ModuleBinder
{
    private Dictionary<(TypeSymbol Type, SynthesizedKind Kind), FunctionSymbol>? _synthesized;

    /// <summary>
    /// The interface of the classes that say themselves when two objects are equal, and of the boxes, for the code
    /// that does not know the class of an object: <c>equals(other)</c> and <c>hash()</c>. Null while nothing needs it.
    /// </summary>
    private StructSymbol? _equalityContract;

    /// <summary>The functions that use the interface: they join the module when the first class gets it, and until then the runtime does the same.</summary>
    private readonly List<(FunctionSymbol Function, Action Bind)> _waiting = [];

    private readonly HashSet<StructSymbol> _withContract = [];

    /// <summary>The generic classes of which the module makes objects, and the boxes it makes.</summary>
    private readonly List<StructSymbol> _live = [];

    /// <summary>Whether a type of the module has its own <c>equals</c> or <c>hash()</c>, so that comparing values can run code of the program.</summary>
    internal bool HasEquality { get; private set; }

    /// <summary>Whether a generic definition is being checked, whose code no one runs.</summary>
    internal bool IsChecking => _checked is not null;

    // Declarations.

    /// <summary>
    /// Makes a method the <c>equals(other: T)</c> or the <c>hash()</c> of its type when it is: neither changes the
    /// value, or the other one, so both work through read-only views.
    /// </summary>
    private void CompleteEquality(FunctionSymbol function, List<ParameterSymbol> parameters)
    {
        StructSymbol owner = function.Owner!;
        if (owner.IsInterface || function.HasTypeArguments || function.TakesTypeArguments || function.Name is not ("equals" or "hash"))
        {
            return;
        }

        SyntaxToken name = (SyntaxToken)function.NameToken!;
        bool isHash = function.Name == "hash";
        if (isHash ? parameters.Count != 0 : parameters is not [{ RefKind: RefKind.None or RefKind.In, IsParams: false }])
        {
            return;
        }

        if (!isHash)
        {
            ParameterSymbol other = parameters[0];
            StructSymbol? taken = other.Type.NonNull.Struct ?? other.Type.NonNull.Class;
            if (taken is null || !(owner.IsClass ? owner.DerivesFrom(taken) : taken == owner))
            {
                return;
            }

            if (other.Type.IsNullable)
            {
                Error(Codes.InvalidEquality, name, function.Name, owner.Name, $"take '{taken.Name}', without '?': '==' compares null before it");
                NoOverride();
                return;
            }

            parameters[0] = new ParameterSymbol(other.Name, other.Source!, other.Location, other.Type.As(ViewKind.Readonly), 0, other.RefKind) { Default = other.Default };
        }

        if (function.ReturnType.IsError)
        {
            return;
        }

        TypeSymbol result = isHash ? TypeSymbol.I32 : TypeSymbol.Bool;
        if (function.ReturnType != result)
        {
            Error(Codes.InvalidEquality, name, function.Name, owner.Name, $"give '{result.Name}'");
            NoOverride();
            return;
        }

        function.IsEquality = true;
        function.IsReadonly = true;
        HasEquality = true;
        if (owner.Completer is null)
        {
            for (StructSymbol? parent = owner.Parent; parent is not null; parent = parent.Parent)
            {
                parent.Definition.HasEqualityBelow = true;
            }
        }

        // Its error is one: what it overrides does not matter.
        void NoOverride() => function.IsOverride = function.IsVirtual = false;
    }

    /// <summary>
    /// The slot of an <c>equals</c> or a <c>hash()</c> that no parent declares: a new one, as if a class above every
    /// other had them. False when it is another overload, as any other method.
    /// </summary>
    private bool StartsEquality(StructSymbol structure, FunctionSymbol method, List<FunctionSymbol> vtable)
    {
        SyntaxToken name = (SyntaxToken)method.NameToken!;
        bool isEquals = method.Name == "equals";
        if (isEquals && structure.Parent?.Equality is { } above)
        {
            if (method.IsOverride)
            {
                return false;
            }

            if (structure.Completer is null)
            {
                Error(Codes.EqualityOverload, name, method.Parameters[0].Type.Writable.Name, above.Parameters[0].Type.Writable.Name);
            }

            return false;
        }

        if (isEquals && method.Parameters[0].Type.Class != structure)
        {
            Error(Codes.InvalidEquality, name, method.Name, structure.Name, $"take '{structure.Name}', the class that first declares it");
        }
        else if (!method.IsOverride)
        {
            Error(Codes.InvalidEquality, name, method.Name, structure.Name, "have 'override', since every class has one");
        }

        method.IsVirtual = true;
        method.Slot = vtable.Count;
        vtable.Add(method);
        return true;
    }

    /// <summary>A type with its own <c>equals</c> needs its own <c>hash()</c>: maps look for a key by its hash first.</summary>
    private void CheckEquality()
    {
        if (!HasEquality)
        {
            return;
        }

        foreach (StructSymbol structure in _module.Structs)
        {
            foreach (Symbol member in structure.LookupOwn("equals"))
            {
                if (member is FunctionSymbol { IsEquality: true } equals && structure.Hashing is null)
                {
                    Error(Codes.EqualsWithoutHash, (SyntaxToken)equals.NameToken!, structure.Name);
                    break;
                }
            }
        }
    }

    // Functions of the compiler.

    /// <summary>
    /// The function that compares or hashes the values of a type, or that works on the keys of a map: made the first
    /// time some code uses it.
    /// </summary>
    internal FunctionSymbol SynthesizedFunction(TypeSymbol type, SynthesizedKind kind, SyntaxNode syntax)
    {
        type = type.WithoutViews;
        _synthesized ??= [];
        if (_synthesized.TryGetValue((type, kind), out FunctionSymbol? known))
        {
            return known;
        }

        FunctionSymbol function = kind switch
        {
            SynthesizedKind.Equals => NewSynthesized($"<equals {type.Name}>", TypeSymbol.Bool, ("a", type), ("b", type)),
            SynthesizedKind.Hash => NewSynthesized($"<hash {type.Name}>", TypeSymbol.I32, ("a", type)),
            SynthesizedKind.KeyFind => NewSynthesized($"<find {type.Name}>", TypeSymbol.I32, ("map", type), ("key", type.Class!.MapKey!)),
            SynthesizedKind.KeyAt => NewSynthesized($"<at {type.Name}>", TypeSymbol.I32, ("map", type), ("key", type.Class!.MapKey!)),
            SynthesizedKind.KeyInsert => NewSynthesized($"<insert {type.Name}>", TypeSymbol.I32, ("map", type), ("key", type.Class!.MapKey!)),
            SynthesizedKind.KeyAdd => NewSynthesized($"<add {type.Name}>", TypeSymbol.I32, ("map", type), ("key", type.Class!.MapKey!)),
            _ => NewSynthesized($"<remove {type.Name}>", TypeSymbol.Bool, ("map", type), ("key", type.Class!.MapKey!)),
        };
        _synthesized.Add((type, kind), function);
        // Keys of an interface, for example, are compared by the runtime while no class has its own equality.
        if (kind >= SynthesizedKind.KeyFind && IsAnyObject(type.Class!.MapKey!))
        {
            function.Replacement = PlainKeyFunction(kind, type.Class.MapKey!);
            Wait(function, Bind);
        }
        else
        {
            _module.AddMember(function);
            Bind();
        }

        return function;

        void Bind()
        {
            var binder = new Binder(this, function);
            LambdaBodies.Add(function, kind switch
            {
                SynthesizedKind.Equals => binder.BindEqualsBody(syntax, function),
                SynthesizedKind.Hash => binder.BindHashBody(syntax, function),
                _ => binder.BindKeyBody(syntax, function, kind),
            });
        }
    }

    /// <summary>The function that compares or hashes references whose class is not known: those of an interface, or of code that references share.</summary>
    internal FunctionSymbol ObjectFunction(SynthesizedKind kind)
    {
        _synthesized ??= [];
        if (_synthesized.TryGetValue((TypeSymbol.Environment, kind), out FunctionSymbol? known))
        {
            return known;
        }

        StructSymbol contract = _equalityContract ??= MakeContract();
        SyntaxNode syntax = _module.Tree.Root;
        var methods = (List<Symbol>)contract.Members;
        FunctionSymbol function = kind == SynthesizedKind.Equals
            ? NewSynthesized("<equals>", TypeSymbol.Bool, ("a", TypeSymbol.Environment), ("b", TypeSymbol.Environment))
            : NewSynthesized(kind == SynthesizedKind.Hash ? "<hash>" : "<key hash>", TypeSymbol.I32, ("a", TypeSymbol.Environment));
        var method = (FunctionSymbol)methods[kind == SynthesizedKind.Equals ? 0 : 1];
        function.Replacement = kind == SynthesizedKind.Equals ? IntrinsicFunctions.ObjectEquals : IntrinsicFunctions.ObjectHash;
        _synthesized.Add((TypeSymbol.Environment, kind), function);
        FunctionSymbol otherwise = function.Replacement;
        Wait(function, () => LambdaBodies.Add(function, new Binder(this, function).BindObjectBody(syntax, function, kind, contract, method, otherwise)));
        return function;
    }

    private void Wait(FunctionSymbol function, Action bind)
    {
        // The interface is what decides whether it is needed.
        _equalityContract ??= MakeContract();
        _waiting.Add((function, bind));
    }

    private FunctionSymbol NewSynthesized(string name, TypeSymbol result, params (string Name, TypeSymbol Type)[] parameters)
    {
        Text.SourceText source = _module.Tree.Source;
        return new FunctionSymbol(name, source, default, null, isPublic: false)
        {
            FunctionKind = FunctionKind.Function,
            ExportName = name,
            ReturnType = result,
            Parameters = [.. parameters.Select((p, i) => new ParameterSymbol(p.Name, source, default, p.Type, i))],
        };
    }

    private StructSymbol MakeContract()
    {
        StructSymbol contract = StructSymbol.MakeHidden("<equality>", []);
        contract.IsInterface = true;
        contract.Members.Add(Method("equals", 0, TypeSymbol.Bool, TypeSymbol.Environment));
        contract.Members.Add(Method("hash", 1, TypeSymbol.I32));
        return contract;

        FunctionSymbol Method(string name, int slot, TypeSymbol result, params TypeSymbol[] parameters)
        {
            FunctionSymbol method = NewSynthesized(name, result, [.. parameters.Select(p => ("other", p))]);
            method.Owner = contract;
            method.FunctionKind = FunctionKind.Method;
            method.IsVirtual = method.IsAbstract = method.IsReadonly = true;
            method.Slot = slot;
            method.This = new ParameterSymbol("this", _module.Tree.Source, default, contract.Type, -1);
            return method;
        }
    }

    /// <summary>
    /// When every function of the module is bound: gives the interface to the classes with their own equality and to
    /// the boxes, if some function uses it. Whether there are functions to bind after <paramref name="bound"/>.
    /// </summary>
    private bool CompleteContract(int bound)
    {
        if (_equalityContract is { } contract)
        {
            foreach (StructSymbol structure in _module.Structs)
            {
                if (structure is { IsClass: true, IsInterface: false, Generic: null })
                {
                    Give(structure);
                }
            }

            // By index: a comparison can make boxes.
            for (int i = 0; i < _live.Count; i++)
            {
                Give(_live[i]);
            }

            if (_withContract.Count > 0)
            {
                for (int i = 0; i < _waiting.Count; i++)
                {
                    (FunctionSymbol function, Action bind) = _waiting[i];
                    function.Replacement = null;
                    _module.AddMember(function);
                    bind();
                }

                _waiting.Clear();
            }

            void Give(StructSymbol type)
            {
                if ((type.Boxed is null && type.Equality is null && type.Hashing is null) || !_withContract.Add(type))
                {
                    return;
                }

                type.AddInterface(contract);
                foreach (Symbol member in contract.Members)
                {
                    var required = (FunctionSymbol)member;
                    FunctionSymbol method = ContractMethod(type, required);
                    type.Implementations[required] = method;
                    AddDispatched(required, method);
                }
            }
        }

        return _module.Functions.Count > bound;
    }

    private Dictionary<(StructSymbol, FunctionSymbol), FunctionSymbol>? _contractMethods;

    /// <summary>The method of a class for one of the interface: that of the highest parent with the same one, which calls the virtual method.</summary>
    private FunctionSymbol ContractMethod(StructSymbol type, FunctionSymbol required)
    {
        bool isHash = required.Name == "hash";
        while (type.Boxed is null && type.Parent is { } parent
            && (isHash ? parent.Hashing is not null : parent.Equality is { } above && above.Parameters[0].Type.IsSameAs(type.Equality!.Parameters[0].Type)))
        {
            type = parent;
        }

        _contractMethods ??= [];
        if (_contractMethods.TryGetValue((type, required), out FunctionSymbol? known))
        {
            return known;
        }

        FunctionSymbol method = NewSynthesized(required.Name, required.ReturnType, [.. required.Parameters.Select(p => (p.Name, p.Type))]);
        method.Owner = type;
        method.FunctionKind = FunctionKind.Method;
        method.IsReadonly = true;
        method.ExportName = $"{type.Name}.<{required.Name}>";
        method.This = new ParameterSymbol("this", _module.Tree.Source, default, type.Type, -1);
        _contractMethods.Add((type, required), method);
        _module.AddMember(method);
        LambdaBodies.Add(method, new Binder(this, method).BindContractBody(_module.Tree.Root, method, isHash));
        return method;
    }

    // Keys.

    /// <summary>Whether its values are references of any class, or of one with classes below that have their own equality.</summary>
    private static bool IsAnyObject(TypeSymbol type) =>
        type.IsReference && type.NonNull is var plain && !plain.IsString && !plain.IsArray && !IsPlainClass(plain)
        && (plain.Parameter is not null || plain.Class is { IsInterface: true } or { Equality: null, Hashing: null });

    /// <summary>A class whose objects are only equal to themselves, as those of every class that derives from it.</summary>
    internal static bool IsPlainClass(TypeSymbol type) =>
        type is { Parameter: null, Class: { IsInterface: false, Equality: null, Hashing: null } structure } && !structure.Definition.HasEqualityBelow;

    /// <summary>Whether the runtime compares the keys: numbers, <c>bool</c>, <c>char</c>, enums without data, strings, and objects by identity.</summary>
    internal static bool IsPlainKey(TypeSymbol key) =>
        key.Special is >= SpecialType.Bool and <= SpecialType.F64
        || (key.IsSimpleEnum && key.Struct is { Equality: null, Hashing: null })
        || (key.IsReference && key.NonNull is var plain && (plain.IsString || plain.IsArray || IsPlainClass(plain)));

    internal static FunctionSymbol PlainKeyFunction(SynthesizedKind kind, TypeSymbol key) => kind switch
    {
        SynthesizedKind.KeyFind => IntrinsicFunctions.MapFind(key),
        SynthesizedKind.KeyAt => IntrinsicFunctions.MapAt(key),
        SynthesizedKind.KeyInsert => IntrinsicFunctions.MapInsert(key),
        SynthesizedKind.KeyAdd => IntrinsicFunctions.MapAdd(key),
        _ => IntrinsicFunctions.MapRemove(key),
    };
}
