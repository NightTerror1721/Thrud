using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>What a function of the compiler does with the values of a type, or with the keys of a map.</summary>
internal enum SynthesizedKind : byte
{
    Equals,
    Hash,
    Text,
    Contents,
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
    /// An interface of the compiler, for the code that does not know the class of an object: the classes that
    /// declare its methods and the boxes have it.
    /// </summary>
    private sealed class HiddenContract(StructSymbol type)
    {
        public StructSymbol Type { get; } = type;

        /// <summary>The functions that use it: they join the module when the first class gets it, and until then the runtime does the same.</summary>
        public List<(FunctionSymbol Function, Action Bind)> Waiting { get; } = [];

        public HashSet<StructSymbol> Implementers { get; } = [];
    }

    /// <summary><c>equals(other)</c> and <c>hash()</c> of an object. Null while nothing needs them.</summary>
    private HiddenContract? _equalityContract;

    /// <summary><c>toString()</c> of an object. Null while nothing needs it.</summary>
    private HiddenContract? _textContract;

    /// <summary>The generic classes of which the module makes objects, and the boxes it makes.</summary>
    private readonly List<StructSymbol> _live = [];

    /// <summary>Whether a type of the module has its own <c>equals</c> or <c>hash()</c>.</summary>
    private bool _hasEquality;

    /// <summary>Whether a type has its own <c>equals</c> or <c>hash()</c>, so that comparing values can run code of the program.</summary>
    internal bool HasEquality => _hasEquality || _module.Types.HasEquality;

    /// <summary>Whether a type has its own <c>equals(other: any)</c>, so that values of different types may be equal.</summary>
    internal bool HasAnyEquality { get => field || _module.Types.HasAnyEquality; private set; }

    /// <summary>Whether a type has its own <c>toString()</c>.</summary>
    internal bool HasText { get => field || _module.Types.HasText; private set; }

    /// <summary>Whether a generic definition is being checked, whose code no one runs.</summary>
    internal bool IsChecking => _checked is not null;

    // Declarations.

    /// <summary>
    /// Makes a method the <c>equals(other: T)</c>, the <c>equals(other: any)</c>, the <c>hash()</c> or the <c>toString()</c> of its type when it is:
    /// none changes the value, or the other one, so they work through read-only views.
    /// </summary>
    private void CompleteEquality(FunctionSymbol function, List<ParameterSymbol> parameters)
    {
        StructSymbol owner = function.Owner!;
        if (function.Name == "compareTo" && _module.Comparable is { } comparable && parameters is [{ RefKind: RefKind.None, IsParams: false } compared]
            && Compares(owner, compared.Type.Writable, comparable))
        {
            // The one of Comparable<T>, which changes nothing either.
            parameters[0] = ReadonlyOf(compared);
            function.IsReadonly = true;
            return;
        }

        if (owner.IsInterface || function.HasTypeArguments || function.TakesTypeArguments || function.Name is not ("equals" or "hash" or "toString"))
        {
            return;
        }

        SyntaxToken name = (SyntaxToken)function.NameToken!;
        bool isEquals = function.Name == "equals", isText = function.Name == "toString";
        if (!isEquals ? parameters.Count != 0 : parameters is not [{ RefKind: RefKind.None or RefKind.In, IsParams: false }])
        {
            return;
        }

        if (isEquals)
        {
            ParameterSymbol other = parameters[0];
            StructSymbol? taken = other.Type.NonNull.Struct ?? other.Type.NonNull.Class;
            if (taken is null || !(taken.IsAny || (owner.IsClass ? owner.DerivesFrom(taken) : taken == owner)))
            {
                return;
            }

            if (other.Type.IsNullable)
            {
                Error(Codes.InvalidEquality, name, function.Name, owner.Name, $"take '{taken.Name}', without '?': '==' compares null before it");
                NoOverride();
                return;
            }

            parameters[0] = ReadonlyOf(other);
        }

        if (function.ReturnType.IsError)
        {
            return;
        }

        TypeSymbol result = isText ? TypeSymbol.String : isEquals ? TypeSymbol.Bool : TypeSymbol.I32;
        if (function.ReturnType != result)
        {
            Error(Codes.InvalidEquality, name, function.Name, owner.Name, $"give '{result.Name}'");
            NoOverride();
            return;
        }

        function.IsEquality = true;
        function.IsReadonly = true;
        _hasEquality |= !isText;
        HasAnyEquality |= isEquals && parameters[0].Type.IsAny;
        HasText |= isText;
        if (owner.Completer is null)
        {
            for (StructSymbol? parent = owner.Parent; parent is not null; parent = parent.Parent)
            {
                parent.Definition.HasEqualityBelow |= !isText;
                parent.Definition.HasTextBelow |= isText;
            }
        }

        // Its error is one: what it overrides does not matter.
        void NoOverride() => function.IsOverride = function.IsVirtual = false;

        static ParameterSymbol ReadonlyOf(ParameterSymbol other) =>
            new(other.Name, other.Source!, other.Location, other.Type.As(ViewKind.Readonly), 0, other.RefKind) { Default = other.Default };
    }

    /// <summary>Whether a type, a parent or an interface of either says that it implements <c>Comparable</c> of another.</summary>
    private static bool Compares(StructSymbol type, TypeSymbol other, StructSymbol comparable)
    {
        for (StructSymbol? around = type; around is not null; around = around.Parent)
        {
            foreach (StructSymbol contract in around.Interfaces)
            {
                if ((contract.Definition == comparable && contract.Generic!.Arguments[0].Writable.IsSameAs(other)) || Compares(contract, other, comparable))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The slot of an <c>equals</c>, a <c>hash()</c> or a <c>toString()</c> that no parent declares: a new one, as if a class above every
    /// other had them. False when it is another overload, as any other method.
    /// </summary>
    private bool StartsEquality(StructSymbol structure, FunctionSymbol method, List<FunctionSymbol> vtable)
    {
        SyntaxToken name = (SyntaxToken)method.NameToken!;
        bool isEquals = method.Name == "equals";
        bool isTyped = isEquals && !method.TakesAny;
        if (isTyped && structure.Parent?.Equality is { } above)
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

        if (isTyped && method.Parameters[0].Type.Class != structure)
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
        if (!_hasEquality)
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
            SynthesizedKind.Text => NewSynthesized($"<text {type.Name}>", TypeSymbol.String, ("a", type)),
            SynthesizedKind.Contents => NewSynthesized($"<contents {type.Name}>", TypeSymbol.Bool, ("a", type), ("b", type)),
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
            (_equalityContract ??= EqualityContract()).Waiting.Add((function, Bind));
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
                SynthesizedKind.Text => binder.BindTextBody(syntax, function),
                SynthesizedKind.Contents => binder.BindContentsBody(syntax, function),
                _ => binder.BindKeyBody(syntax, function, kind),
            });
        }
    }

    /// <summary>The function that compares or hashes, or gives the text of, references whose class is not known: those of an interface, or of code that references share.</summary>
    internal FunctionSymbol ObjectFunction(SynthesizedKind kind)
    {
        _synthesized ??= [];
        if (_synthesized.TryGetValue((TypeSymbol.Environment, kind), out FunctionSymbol? known))
        {
            return known;
        }

        HiddenContract hidden = kind == SynthesizedKind.Text ? _textContract ??= TextContract() : _equalityContract ??= EqualityContract();
        StructSymbol contract = hidden.Type;
        SyntaxNode syntax = Names.Tree.Root;
        var methods = (List<Symbol>)contract.Members;
        FunctionSymbol function = kind == SynthesizedKind.Equals
            ? NewSynthesized("<equals>", TypeSymbol.Bool, ("a", TypeSymbol.Environment), ("b", TypeSymbol.Environment))
            : kind == SynthesizedKind.Text ? NewSynthesized("<text>", TypeSymbol.String, ("a", TypeSymbol.Environment))
            : NewSynthesized(kind == SynthesizedKind.Hash ? "<hash>" : "<key hash>", TypeSymbol.I32, ("a", TypeSymbol.Environment));
        var method = (FunctionSymbol)methods[kind is SynthesizedKind.Equals or SynthesizedKind.Text ? 0 : 1];
        function.Replacement = kind == SynthesizedKind.Equals ? IntrinsicFunctions.ObjectEquals : kind == SynthesizedKind.Text ? IntrinsicFunctions.ObjectText : IntrinsicFunctions.ObjectHash;
        _synthesized.Add((TypeSymbol.Environment, kind), function);
        FunctionSymbol otherwise = function.Replacement;
        hidden.Waiting.Add((function, () => LambdaBodies.Add(function, new Binder(this, function).BindObjectBody(syntax, function, kind, contract, method, otherwise))));
        return function;
    }

    private FunctionSymbol NewSynthesized(string name, TypeSymbol result, params (string Name, TypeSymbol Type)[] parameters)
    {
        Text.SourceText source = Source;
        return new FunctionSymbol(name, source, default, null, isPublic: false)
        {
            FunctionKind = FunctionKind.Function,
            ExportName = name,
            ReturnType = result,
            Parameters = [.. parameters.Select((p, i) => new ParameterSymbol(p.Name, source, default, p.Type, i))],
        };
    }

    private HiddenContract EqualityContract() =>
        new(_module.Types.EqualityContract ??= MakeContract("<equality>", ("equals", TypeSymbol.Bool, [TypeSymbol.Environment]), ("hash", TypeSymbol.I32, [])));

    private HiddenContract TextContract() => new(_module.Types.TextContract ??= MakeContract("<text>", ("toString", TypeSymbol.String, [])));

    private StructSymbol MakeContract(string contractName, params (string Name, TypeSymbol Result, TypeSymbol[] Parameters)[] methods)
    {
        StructSymbol contract = StructSymbol.MakeHidden(contractName, []);
        contract.IsInterface = true;
        for (int i = 0; i < methods.Length; i++)
        {
            contract.Members.Add(Method(methods[i].Name, i, methods[i].Result, methods[i].Parameters));
        }

        return contract;

        FunctionSymbol Method(string name, int slot, TypeSymbol result, TypeSymbol[] parameters)
        {
            FunctionSymbol method = NewSynthesized(name, result, [.. parameters.Select(p => ("other", p))]);
            method.Owner = contract;
            method.FunctionKind = FunctionKind.Method;
            method.IsVirtual = method.IsAbstract = method.IsReadonly = true;
            method.Slot = slot;
            method.This = new ParameterSymbol("this", Source, default, contract.Type, -1);
            return method;
        }
    }

    /// <summary>
    /// When every function of the module is bound: gives the interfaces of the compiler to the classes that declare
    /// their methods and to the boxes, if some function uses them. Whether there are functions to bind after <paramref name="bound"/>.
    /// </summary>
    private bool CompleteContract(int bound)
    {
        CompleteReflection();
        if (_module.HasOthers)
        {
            // Another module can compare what this one makes, and give it what it compares.
            _equalityContract ??= _live.Count > 0 || _hasEquality ? EqualityContract() : null;
            _textContract ??= _live.Count > 0 || HasText ? TextContract() : null;
        }

        // What the functions of one need can use the other: the loop that binds them comes back here.
        Complete(_equalityContract, type => type.Equality is not null || type.Hashing is not null);
        Complete(_textContract, type => type.Texting is not null);
        while (CompleteReflection())
        {
            // It can make boxes, which need them too.
            Complete(_equalityContract, type => type.Equality is not null || type.Hashing is not null);
            Complete(_textContract, type => type.Texting is not null);
        }

        return _module.Functions.Count > bound;

        void Complete(HiddenContract? hidden, Func<StructSymbol, bool> declares)
        {
            if (hidden is null)
            {
                return;
            }

            StructSymbol contract = hidden.Type;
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

            if (hidden.Waiting.Count > 0 && (hidden.Implementers.Count > 0 || _module.HasOthers))
            {
                for (int i = 0; i < hidden.Waiting.Count; i++)
                {
                    (FunctionSymbol function, Action bind) = hidden.Waiting[i];
                    function.Replacement = null;
                    _module.AddMember(function);
                    bind();
                }

                hidden.Waiting.Clear();
            }

            void Give(StructSymbol type)
            {
                if ((type.Boxed is null && !declares(type)) || !hidden.Implementers.Add(type))
                {
                    return;
                }

                type.AddInterface(contract);
                foreach (Symbol member in contract.Members)
                {
                    var required = (FunctionSymbol)member;
                    FunctionSymbol method = ContractMethod(type, required);
                    if (!type.Implementations.TryAdd(required, method))
                    {
                        // A type of several modules, each with its own.
                        _module.AddCopy(type.Implementations[required], method);
                    }

                    AddDispatched(required, method);
                }
            }
        }
    }

    private Dictionary<(StructSymbol, FunctionSymbol), FunctionSymbol>? _contractMethods;

    /// <summary>The method of a class for one of the interface: that of the highest parent with the same one, which calls the virtual method.</summary>
    private FunctionSymbol ContractMethod(StructSymbol type, FunctionSymbol required)
    {
        while (type.Boxed is null && type.Parent is { } parent
            && (required.Name == "hash" ? parent.Hashing is not null : required.Name == "toString" ? parent.Texting is not null
                : type.AnyEquality is not null ? parent.AnyEquality is not null
                : parent.Equality is { } above && above.Parameters[0].Type.IsSameAs(type.Equality!.Parameters[0].Type)))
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
        method.This = new ParameterSymbol("this", Source, default, type.Type, -1);
        _contractMethods.Add((type, required), method);
        _module.AddMember(method);
        LambdaBodies.Add(method, new Binder(this, method).BindContractBody(Names.Tree.Root, method));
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
