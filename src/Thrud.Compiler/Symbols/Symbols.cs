using Thrud.Compiler.Binding;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Symbols;

public enum SymbolKind : byte
{
    Function,
    Parameter,
    Local,
    Global,
    Constant,
    Struct,
    Field,
    EnumCase,
    Property,
    Event,
    TypeParameter,
    Module,
}

/// <summary>How a parameter receives its argument.</summary>
public enum RefKind : byte
{
    /// <summary>A copy of the value, in registers.</summary>
    None,

    /// <summary>A borrowed pointer to a place the callee may read and change.</summary>
    Ref,

    /// <summary>A borrowed pointer the callee only reads: no copy of a large struct.</summary>
    In,

    /// <summary>A borrowed pointer to a place the callee must assign before it returns.</summary>
    Out,
}

/// <summary>Something a name can refer to.</summary>
public abstract class Symbol(string name, SourceText? source, TextSpan location)
{
    public abstract SymbolKind Kind { get; }

    public string Name { get; } = name;

    /// <summary>The file of the declaration, or null for symbols the compiler makes.</summary>
    public SourceText? Source { get; } = source;

    /// <summary>The name in the declaration.</summary>
    public TextSpan Location { get; } = location;

    public override string ToString() => Name;
}

/// <summary>A parameter, a local or a global: something with a type that holds a value.</summary>
public abstract class VariableSymbol(string name, SourceText? source, TextSpan location, TypeSymbol type, bool isMutable)
    : Symbol(name, source, location)
{
    public TypeSymbol Type { get; internal set; } = type;

    /// <summary><c>var</c>: assigned any number of times. A <c>let</c> is assigned exactly once.</summary>
    public bool IsMutable { get; } = isMutable;

    /// <summary><c>weak</c>: it does not keep its object alive, and reads as null once the object is gone.</summary>
    public bool IsWeak { get; internal set; }
}

public sealed class ParameterSymbol(string name, SourceText source, TextSpan location, TypeSymbol type, int ordinal, RefKind refKind = RefKind.None, bool isMutable = false)
    : VariableSymbol(name, source, location, type, isMutable || refKind is RefKind.Ref or RefKind.Out)
{
    public override SymbolKind Kind => SymbolKind.Parameter;

    /// <summary>Its position among the written parameters; -1 for <c>this</c>.</summary>
    public int Ordinal { get; } = ordinal;

    public RefKind RefKind { get; } = refKind;

    /// <summary>Whether its register holds a pointer to the value instead of the value.</summary>
    public bool IsByReference => RefKind != RefKind.None;

    /// <summary>Its number in its function for flow analysis, when it is an <c>out</c>, or -1.</summary>
    public int Index { get; internal set; } = -1;

    /// <summary>
    /// Whether the function keeps it in the memory area of its frame, so that a view reaches its elements:
    /// the <c>this</c> of a method that changes it, stored there when the function starts and read back when it
    /// returns.
    /// </summary>
    public bool IsInMemory { get; internal set; }

    /// <summary><c>params</c>: the last parameter, a span, which the arguments from its position fill.</summary>
    public bool IsParams { get; internal set; }

    /// <summary>
    /// The value of an optional parameter of an automatic constructor whose field has an initial value that
    /// is not a constant.
    /// </summary>
    public BoundExpression? DefaultExpression { get; internal set; }

    /// <summary>The field a parameter of an automatic constructor gives its value to.</summary>
    public FieldSymbol? Field { get; internal set; }

    public bool HasDefault => Default is not null || DefaultExpression is not null;

    /// <summary>The value the caller passes when it leaves the argument out.</summary>
    public ConstantValue? Default { get; internal set; }
}

public sealed class LocalSymbol(string name, SourceText source, TextSpan location, TypeSymbol type, bool isMutable)
    : VariableSymbol(name, source, location, type, isMutable)
{
    public override SymbolKind Kind => SymbolKind.Local;

    /// <summary>
    /// The number of its first bit in its function for flow analysis, which tracks each register of a struct
    /// apart; -1 for a temporary of lowering, which it does not track.
    /// </summary>
    public int Index { get; internal set; } = -1;

    /// <summary>
    /// Whether a <c>ref</c>, <c>in</c> or <c>out</c> argument points to it, so it lives in the memory area of
    /// the frame instead of in registers.
    /// </summary>
    public bool IsAddressTaken { get; internal set; }

    /// <summary>
    /// One more than how many loops were open where the lowerer met its declaration, or 0 before then and for
    /// locals declared by patterns: the loops it is outside of may read its length once. A byte, which fits in
    /// the padding of the symbol.
    /// </summary>
    internal byte LoopDepth { get; set; }

    /// <summary>
    /// The variable of a <c>for</c> over an array: it lives for one run of the body, from its declaration to the
    /// increment of the index.
    /// </summary>
    internal bool IsElementOfFor { get; set; }

    /// <summary>The view through which a <c>for</c> walks a fixed array, which the function or an object it holds keeps: it can stay across a wait.</summary>
    internal bool WalksFixedArray { get; init; }

    /// <summary>
    /// The variable of a <c>for ref</c>: a pointer to the element, which reads and assignments go through. It
    /// is one register, whatever its type.
    /// </summary>
    public bool IsByReference { get; internal set; }

    /// <summary>
    /// For a span: the depth of the block whose end the memory it points to may not outlive, -1 for memory that
    /// the caller lends, 0 for memory of the whole call. A span assigned to it must last as long.
    /// </summary>
    internal int SpanScope { get; set; }

    /// <summary>
    /// For a <c>var</c> that a lambda captures: the local that holds the object it lives in, shared with the
    /// lambdas, whose field <c>value</c> its reads and assignments use. Null for other locals.
    /// </summary>
    internal LocalSymbol? Box { get; set; }
}

public sealed class GlobalSymbol(string name, SourceText source, TextSpan location, TypeSymbol type, bool isMutable, bool isPublic, VariableDeclarationSyntax? declaration)
    : VariableSymbol(name, source, location, type, isMutable)
{
    public override SymbolKind Kind => SymbolKind.Global;

    public bool IsPublic { get; } = isPublic;

    /// <summary>The declaration; null for the storage of a static property, and for a variable of the compiler, as the one with the <c>Type</c> of a type.</summary>
    public VariableDeclarationSyntax? Declaration { get; } = declaration;

    /// <summary>The static property whose storage it is; null for a written global.</summary>
    public PropertySymbol? Property { get; internal set; }

    /// <summary>The static event or the event of the module whose subscribers it holds; null for others.</summary>
    public EventSymbol? Event { get; internal set; }

    /// <summary>Where it is written: its declaration, or that of its property or event.</summary>
    public SyntaxNode Syntax => (SyntaxNode?)Declaration ?? (SyntaxNode?)Event?.Declaration ?? (SyntaxNode?)Property?.Declaration ?? Module!.Tree.Root;

    /// <summary>The initial value as written, or that of its property; null for none, and for an event.</summary>
    public ExpressionSyntax? InitialValue => Declaration is { } declaration ? declaration.Initializer?.Value : Property?.Declaration.Initializer?.Value;

    /// <summary>The struct of a <c>static</c> field, or null for a global of the module.</summary>
    public StructSymbol? Owner { get; internal set; }

    /// <summary>A <c>private</c> static field: visible only inside its struct.</summary>
    public bool IsPrivate { get; internal set; }

    /// <summary>The initial value, bound once its type is known; null when there is none.</summary>
    public BoundExpression? Initializer { get; internal set; }

    /// <summary>The module whose file has it; null for that of a generic type until its code joins one.</summary>
    internal ModuleSymbol? Module { get; set; }

    /// <summary>Its byte offset in the module's global area, given by the emitter.</summary>
    public int Offset { get; internal set; } = -1;

    /// <summary>
    /// For a static field of a generic type as a module file defines it, with several scripts: the field. Every module
    /// that uses the type defines it, and the first one loaded gives the storage to all.
    /// </summary>
    internal GlobalSymbol? Original { get; private set; }

    /// <summary>Whether modules share its storage by name.</summary>
    internal bool IsShared => Original is not null || Owner is { Generic: not null, Definition.Module.HasOthers: true };

    /// <summary>The field as the file of a module defines it, with the initial value that the module binds.</summary>
    internal GlobalSymbol DefinedIn(ModuleSymbol module)
    {
        var copy = (GlobalSymbol)MemberwiseClone();
        copy.Original = this;
        copy.Module = module;
        copy.Initializer = null;
        return copy;
    }
}

/// <summary>A <c>const</c>: a name for a value known while compiling, copied wherever it is used.</summary>
public sealed class ConstantSymbol(string name, SourceText source, TextSpan location, ConstantDeclarationSyntax declaration)
    : Symbol(name, source, location)
{
    public override SymbolKind Kind => SymbolKind.Constant;

    public ConstantDeclarationSyntax Declaration { get; } = declaration;

    /// <summary>Null until it is computed, and when it has an error.</summary>
    public ConstantValue? Value { get; internal set; }

    public TypeSymbol Type { get; internal set; } = TypeSymbol.Error;

    /// <summary>Set when the constant has no written type and its value is a number that can take another type.</summary>
    public AdaptableNumber? Adaptable { get; internal set; }

    internal ConstantState State { get; set; }
}

internal enum ConstantState : byte
{
    NotStarted,
    InProgress,
    Done,
}

public enum FunctionKind : byte
{
    Function,

    /// <summary>A method of a struct: it receives the struct as <c>this</c>.</summary>
    Method,

    /// <summary>A function of a struct that does not receive one: <c>static fn</c>.</summary>
    Static,

    /// <summary>A written constructor: it returns the new value.</summary>
    Constructor,

    /// <summary>The constructor a struct has when none is written. It is not a function in the module: its call is the fields' values.</summary>
    AutomaticConstructor,

    /// <summary>A case of an enum with data, called with its values. Like the automatic constructor, its call is a value, not a call.</summary>
    EnumCase,

    /// <summary>A function of the runtime, called with <c>CallIntrinsic</c>; its name is the one of the intrinsic.</summary>
    Intrinsic,

    /// <summary>
    /// An operation of the compiler written as a call, such as making a span: its arguments are bound and lowered
    /// as any call's, and the emitter writes its instructions in place.
    /// </summary>
    Inline,

    /// <summary>An <c>extern fn</c> of a host module: the host implements it, and a call is <c>CallHost</c>.</summary>
    Extern,

    /// <summary>
    /// The signature of a function type as a function, so that a call of a function value binds its arguments
    /// as any call does; the call is <c>CallFunc</c> on the value.
    /// </summary>
    Value,
}

public sealed class FunctionSymbol(string name, SourceText source, TextSpan location, DeclarationSyntax? declaration, bool isPublic)
    : Symbol(name, source, location)
{
    public override SymbolKind Kind => SymbolKind.Function;

    /// <summary>A <see cref="FunctionDeclarationSyntax"/>, a <see cref="ConstructorDeclarationSyntax"/>, an <see cref="OperatorDeclarationSyntax"/>, or null for an automatic constructor.</summary>
    public DeclarationSyntax? Declaration { get; } = declaration;

    /// <summary>An operator or a conversion that a type defines.</summary>
    internal bool IsOperator => Declaration is OperatorDeclarationSyntax;

    /// <summary>A conversion that a type defines, <c>operator T(x: S)</c>.</summary>
    internal bool IsConversion => Declaration is OperatorDeclarationSyntax { OperatorToken: null };

    /// <summary>A conversion that is used without writing it.</summary>
    internal bool IsImplicit => Declaration is OperatorDeclarationSyntax { IsImplicit: true };

    public FunctionKind FunctionKind { get; internal set; }

    /// <summary>The struct or enum of a method, a static function or a constructor.</summary>
    public StructSymbol? Owner { get; internal set; }

    /// <summary>The case an <see cref="FunctionKind.EnumCase"/> builds.</summary>
    public EnumCaseSymbol? Case { get; internal set; }

    /// <summary>A <c>private</c> member: visible only inside its struct.</summary>
    public bool IsPrivate { get; internal set; }

    /// <summary>A <c>protected</c> member of a class: visible inside it and its subclasses.</summary>
    public bool IsProtected { get; internal set; }

    /// <summary>
    /// A method called through the vtable of its class, or through the interface it belongs to: <c>virtual</c>,
    /// <c>abstract</c>, <c>override</c>, or a method of an interface.
    /// </summary>
    public bool IsVirtual { get; internal set; }

    /// <summary>A method without a body that subclasses or implementations give: <c>abstract</c>, or of an interface without a default.</summary>
    public bool IsAbstract { get; internal set; }

    /// <summary><c>override</c>: it replaces <see cref="Overridden"/> in the vtable.</summary>
    public bool IsOverride { get; internal set; }

    /// <summary><c>sealed override</c>: no subclass replaces it, so a call to it needs no vtable.</summary>
    public bool IsSealed { get; internal set; }

    /// <summary>Its slot in the vtable of its class, or its position among the methods of its interface; -1 for none.</summary>
    public int Slot
    {
        get
        {
            Owner?.NeedVirtuals();
            return field;
        }

        internal set;
    } = -1;

    /// <summary>
    /// The methods that a call to this one may run instead: its overrides, and the implementations of an
    /// interface method. Null when there are none.
    /// </summary>
    public List<FunctionSymbol>? Dispatched { get; internal set; }

    /// <summary>A method of an interface: called with CallIface.</summary>
    public bool IsInterfaceMethod => Owner is { IsInterface: true } && FunctionKind == FunctionKind.Method;

    /// <summary>Whether a call on a value of its owner's type must look up the method at run time.</summary>
    public bool NeedsDispatch => IsVirtual && !IsSealed && Owner is { IsSealed: false };

    /// <summary>
    /// For a constructor of a class: whether it calls methods of the new object, or uses it other than to
    /// give its own fields their values, so that a subclass must assign its fields before calling it.
    /// </summary>
    public bool IsOpen => OpenReason is not null;

    /// <summary>Why a constructor is open, in words, such as "it calls describe()"; null when it is closed.</summary>
    public string? OpenReason { get => Generic is { } generic && generic.Definition != this ? generic.Definition.OpenReason : field; internal set; }

    /// <summary>
    /// <c>this</c> of a method: passed in registers before the parameters. A method that is not
    /// <c>readonly</c> also returns it after its result, and the caller stores it back.
    /// </summary>
    public ParameterSymbol? This
    {
        get
        {
            CompleteSignature();
            return field;
        }

        internal set;
    }

    /// <summary>A <c>co fn</c>: it can wait, so only another one calls it; others start it.</summary>
    public bool IsCoroutine { get; internal set; }

    /// <summary>The type of the values that a generator, a <c>co fn</c> with <c>yields</c>, gives; null for other functions.</summary>
    public TypeSymbol? YieldType
    {
        get
        {
            CompleteSignature();
            return field;
        }

        internal set;
    }

    /// <summary>For a member of a generic type with its arguments: what gives it its parameters and its result, the first time they are read.</summary>
    internal TypeCompleter? Pending { get; set; }

    private void CompleteSignature()
    {
        if (Pending is { } completer)
        {
            Pending = null;
            completer.CompleteMember(this);
        }
    }

    /// <summary>The value a written constructor builds, as a local of its body.</summary>
    public LocalSymbol? ConstructorThis { get; internal set; }

    /// <summary>The automatic constructor of a class whose fields all start at zero or null: New is enough, without a call.</summary>
    public bool IsEmptyConstructor { get => Generic is { } generic && generic.Definition != this ? generic.Definition.IsEmptyConstructor : field; internal set; }

    /// <summary>The constructor of an exception class of <c>std</c>: it gives the fields their arguments.</summary>
    public bool IsStandardConstructor { get; internal set; }

    /// <summary>
    /// For a constructor of <c>std</c> not called yet: the module it joins when a call to it is bound, so that a
    /// module emits only those it calls.
    /// </summary>
    internal ModuleSymbol? PendingModule { get; set; }

    /// <summary>For a constructor of <c>std</c>: the module whose code calls it.</summary>
    internal ModuleSymbol? HomeModule { get; set; }

    /// <summary>A function a call is bound to: a constructor of <c>std</c> joins its module the first time.</summary>
    internal static FunctionSymbol Used(FunctionSymbol function)
    {
        if (function.PendingModule is { } module)
        {
            function.PendingModule = null;
            module.AddMember(function);
        }

        return function;
    }

    /// <summary>
    /// Whether it may store a reference to a field or a global, itself or through what it calls, which can
    /// release an object; set by the emitter, for the modules that have references. While a module is emitted, those
    /// of other modules do: their code can change without this module being compiled again.
    /// </summary>
    /// <remarks>
    /// Which methods a virtual call of a generic type may run is not known in the code that references share: it may.
    /// </remarks>
    public bool WritesReferences { get => (Generic is not null && NeedsDispatch) || (Code == this ? field : Code.WritesReferences); internal set; }

    /// <summary>For a function that gives the entry of a key of a map, or throws: the one that adds the key when it is new; null for others.</summary>
    internal FunctionSymbol? MapInsertion { get; set; }

    /// <summary>
    /// For a function of the compiler that asks an object whether it is equal to another, in a module where no
    /// object says so itself: the intrinsic that does the same, which lowering calls instead. Null otherwise.
    /// </summary>
    internal FunctionSymbol? Replacement { get; set; }

    /// <summary>
    /// Whether it is the <c>equals(other: T)</c> or the <c>hash()</c> of its type, which <c>==</c>, maps and sets
    /// use, or its <c>toString()</c>. Such a method changes nothing: its <c>this</c> and its <c>other</c> are read-only.
    /// </summary>
    internal bool IsEquality
    {
        get
        {
            if (Name is not ("equals" or "hash" or "toString"))
            {
                // Without asking for the signature, which may be of an instance that nothing uses.
                return false;
            }

            CompleteSignature();
            return field;
        }

        set;
    }

    /// <summary>For an <see cref="IsEquality"/>: whether it is <c>equals(other: any)</c>, which compares with values of other types.</summary>
    internal bool TakesAny => Parameters is [{ Type.IsAny: true }];

    /// <summary>For a generic function, its definition or one with its type arguments: which it is; null for others.</summary>
    internal GenericFunction? Generic { get; set; }

    /// <summary>A generic function as declared: it is checked, but only its instances are functions of the module.</summary>
    public bool IsGenericDefinition => Generic is { } generic && generic.Definition == this;

    /// <summary>Whether it has type parameters of its own that a call must give, written or deduced.</summary>
    internal bool TakesTypeArguments => Generic is { IsOpen: true };

    /// <summary>Whether it has type parameters of its own, or their arguments.</summary>
    internal bool HasTypeArguments => Generic is { TakesTypes: true };

    /// <summary>The function whose code a call to this one runs: another for an instance that shares code.</summary>
    public FunctionSymbol Code => Generic?.Code ?? this;

    /// <summary>
    /// The type parameters whose actual types the code takes as handles, before its other parameters: those of the
    /// code that references share. Empty for other functions.
    /// </summary>
    internal TypeParameterSymbol[] Handles => Code.Generic?.Handles ?? [];

    /// <summary>The module whose file has it, or that declares it for an <c>extern fn</c>; null until it joins one.</summary>
    internal ModuleSymbol? Module { get; set; }

    /// <summary>The host module of an <c>extern fn</c>, which the host registers it under.</summary>
    public string? HostModule => FunctionKind == FunctionKind.Extern ? Module?.Name : null;

    /// <summary>
    /// Its type as a value, once something names it as one.
    /// </summary>
    internal TypeSymbol? ValueType { get; set; }

    /// <summary>For a lambda or a bound method that captures: what it captures and where its environment keeps it; null for others.</summary>
    internal Closure? Closure { get; set; }

    /// <summary>A lambda, or the function behind a method taken with its object: made by the compiler.</summary>
    public bool IsLambda { get; internal set; }

    /// <summary>A constructor of a class: it receives the new object as <c>this</c> and returns nothing.</summary>
    public bool IsClassConstructor => FunctionKind == FunctionKind.Constructor && Owner is { IsClass: true };

    /// <summary>A <c>readonly fn</c>: it cannot change <c>this</c>.</summary>
    public bool IsReadonly
    {
        get
        {
            if (Pending is not null && Name is "equals" or "hash" or "toString" or "compareTo")
            {
                // They are, when they are those of their type: see IsEquality.
                CompleteSignature();
            }

            return field;
        }

        internal set;
    }

    /// <summary>Whether it is a function of the module, or shares the code of one: false for a member of a generic type that nothing uses.</summary>
    internal bool HasCode => Generic is null || Generic.Code is not null;

    /// <summary>A method that can change <c>this</c>, and so returns it.</summary>
    public bool ChangesThis => FunctionKind == FunctionKind.Method && !IsReadonly && Owner is { IsClass: false };

    /// <summary>
    /// Whether the body has an <c>if</c> expression, a conditional or a block expression, which lowering turns
    /// into statements; without them, lowering skips the work of ordering the parts of expressions.
    /// </summary>
    internal bool HasValueBranches { get; set; }

    /// <summary>The body: the block or arrow of a function, a constructor or an accessor, null for none.</summary>
    public SyntaxNode? Body => Declaration switch
    {
        FunctionDeclarationSyntax function => function.Body,
        ConstructorDeclarationSyntax constructor => constructor.Body,
        OperatorDeclarationSyntax defined => defined.Body,
        PropertyDeclarationSyntax => AccessorBody,
        _ => null,
    };

    /// <summary>What only an accessor has, apart, so that other functions do not grow.</summary>
    private sealed class AccessorData
    {
        public PropertySymbol? Property;
        public bool IsSetter;
        public SyntaxNode? Body;
        public FieldSymbol? Field;
        public GlobalSymbol? Global;
        public EventSymbol? Event;
        public bool Removes;
        public FunctionSymbol? Default;
        public Place? DefaultFor;
    }

    private AccessorData? _accessor;

    private AccessorData Accessor => _accessor ??= new AccessorData();

    /// <summary>The <c>get</c> or <c>set</c> of a property, as a method or a static function; null for other functions.</summary>
    public PropertySymbol? Property { get => _accessor?.Property; internal set => Accessor.Property = value; }

    /// <summary>A <c>set</c>: its last parameter is <c>value</c>, and it returns nothing.</summary>
    public bool IsSetter { get => _accessor?.IsSetter ?? false; internal set => Accessor.IsSetter = value; }

    /// <summary>The written body of an accessor: a block or an arrow; null for an automatic one.</summary>
    internal SyntaxNode? AccessorBody { get => _accessor?.Body; set => Accessor.Body = value; }

    /// <summary>
    /// An accessor that only reads or writes a field: an automatic one, or a field that implements a
    /// property of an interface. Its body is made from the field.
    /// </summary>
    public FieldSymbol? AccessorField { get => _accessor?.Field; internal set => Accessor.Field = value; }

    /// <summary>
    /// The type of what a method gives when it is called on a value: as strict as its view. What the code of a program
    /// gives of a constant is only read-only, since it could be something else that others change; a field, also as a
    /// property, and what the library gives are of the constant.
    /// </summary>
    internal TypeSymbol SeenThrough(TypeSymbol type, TypeSymbol receiver) =>
        type.As(receiver.View != ViewKind.Const || Declaration is null || (AccessorField is not null && !IsVirtual && !IsAbstract && !IsOverride) ? receiver.View : ViewKind.Readonly);

    /// <summary>A static accessor that only reads or writes a global: of an automatic static property.</summary>
    public GlobalSymbol? AccessorGlobal { get => _accessor?.Global; internal set => Accessor.Global = value; }

    /// <summary>The function that subscribes to an event, or with <see cref="Removes"/> unsubscribes; null for others.</summary>
    public EventSymbol? Event { get => _accessor?.Event; internal set => Accessor.Event = value; }

    /// <summary>The function of an event that removes a subscriber.</summary>
    public bool Removes { get => _accessor?.Removes ?? false; internal set => Accessor.Removes = value; }

    /// <summary>
    /// For the copy of a default method of an interface that a struct or an enum runs without boxing: the method.
    /// Its body is the same, with the value as <c>this</c>. Null for other functions.
    /// </summary>
    internal FunctionSymbol? Default { get => _accessor?.Default; init => Accessor.Default = value; }

    /// <summary>For such a copy, where it was first asked for; null until then.</summary>
    internal Place? DefaultFor { get => _accessor?.DefaultFor; set => Accessor.DefaultFor = value; }

    /// <summary>A generic function with its arguments, as another module has it: the same, with its own code.</summary>
    internal FunctionSymbol Copy(ModuleSymbol home)
    {
        // Its signature first, which is completed once.
        CompleteSignature();
        var copy = (FunctionSymbol)MemberwiseClone();
        copy.Generic = Generic!.Copy(home);
        copy.Module = null;
        copy.Closure = null;
        copy.ConstructorThis = null;
        copy.HasValueBranches = false;
        copy.WritesReferences = false;
        return copy;
    }

    /// <summary>The token that names it, for messages: its name, or the name of its property.</summary>
    public SyntaxElement? NameToken => Declaration switch
    {
        FunctionDeclarationSyntax function => function.Name,
        ConstructorDeclarationSyntax constructor => constructor.ConstructorWord,
        OperatorDeclarationSyntax defined => (SyntaxElement?)defined.OperatorToken ?? defined.ConversionType,
        PropertyDeclarationSyntax property => property.Name,
        _ => null,
    };

    public bool IsPublic { get; internal set; } = isPublic;

    public IReadOnlyList<ParameterSymbol> Parameters
    {
        get
        {
            CompleteSignature();
            return field;
        }

        internal set;
    } = [];

    public TypeSymbol ReturnType
    {
        get
        {
            CompleteSignature();
            return field;
        }

        internal set;
    } = TypeSymbol.Void;

    /// <summary>The name in the module file: the plain name, or with its parameter types when overloaded.</summary>
    public string ExportName { get; internal set; } = name;

    /// <summary>Its index among the module's functions.</summary>
    public int Index { get => Code == this ? field : Code.Index; internal set; }

    /// <summary><c>&lt;int, T&gt;</c>, for messages and names, without those of its type; empty for a function that is not generic.</summary>
    internal string TypeArgumentList => Generic is { TakesTypes: true } generic ? "<" + string.Join(", ", generic.Arguments.Skip(generic.OwnStart).Select(a => a.Name)) + ">" : "";

    /// <summary>The parameters as text, for messages: <c>fib(n: int) -&gt; int</c>.</summary>
    public string Display => Property is { } property
        ? $"{Owner!.Name}.{(property.IsIndexer ? "this[…]" : property.Name)} {{ {(IsSetter ? "set" : "get")} }}"
        : IsConversion ? $"{Owner!.Name}.operator {ReturnType}({string.Join(", ", Parameters.Select(p => $"{p.Name}: {p.Type}"))})"
        : $"{(Owner is null || FunctionKind is FunctionKind.Constructor or FunctionKind.AutomaticConstructor ? "" : Owner.Name + ".")}{Name}{TypeArgumentList}("
        + string.Join(", ", Parameters.Select(p => $"{(p.RefKind == RefKind.None ? "" : p.RefKind.ToString().ToLowerInvariant() + " ")}{p.Name}: {p.Type}")) + ")"
        + (ReturnType.IsVoid || FunctionKind is FunctionKind.Constructor or FunctionKind.AutomaticConstructor or FunctionKind.EnumCase ? "" : $" -> {ReturnType}");
}

/// <summary>
/// <c>event damaged(amount: int)</c>: functions that anyone can join with <c>+=</c> and leave with <c>-=</c>, and
/// that only the declaring type raises. Its subscribers are an array of function values, null without any, that
/// each change replaces: a raise walks the array it read, so changes during it count from the next one.
/// </summary>
public sealed class EventSymbol(string name, SourceText source, TextSpan location, EventDeclarationSyntax declaration, bool isPublic)
    : Symbol(name, source, location)
{
    public override SymbolKind Kind => SymbolKind.Event;

    public EventDeclarationSyntax Declaration { get; } = declaration;

    public bool IsPublic { get; } = isPublic;

    /// <summary>Visible only inside its type.</summary>
    public bool IsPrivate { get; internal set; }

    /// <summary>The type that declares it; null for an event of the module.</summary>
    public StructSymbol? Owner { get; internal set; }

    /// <summary>Of its type, not of each object: always so for an event of the module.</summary>
    public bool IsStatic { get; internal set; }

    /// <summary>The type of its subscribers: <c>fn(amount: int)</c>, with no result.</summary>
    public TypeSymbol Handler { get; internal set; } = TypeSymbol.Error;

    /// <summary>The field of an instance event; null for a static one and in an interface.</summary>
    public FieldSymbol? Field { get; internal set; }

    /// <summary>The global of a static event or one of the module.</summary>
    public GlobalSymbol? Global { get; internal set; }

    /// <summary><c>+=</c>: a method, or a static function, that takes the subscriber.</summary>
    public FunctionSymbol Subscribe { get; internal set; } = null!;

    /// <summary><c>-=</c>: removes the last subscriber equal to the one given.</summary>
    public FunctionSymbol Unsubscribe { get; internal set; } = null!;

    /// <summary>The function that a value of the event calls, once it is needed.</summary>
    internal FunctionSymbol? ValueFunction { get; set; }

    public string Display => Owner is null ? Name : $"{Owner.Name}.{Name}";
}

/// <summary>A struct or an enum declared in the module, with its members.</summary>
public sealed class StructSymbol(string name, SourceText source, TextSpan location, DeclarationSyntax declaration, bool isPublic)
    : Symbol(name, source, location)
{
    private readonly Dictionary<string, List<Symbol>> _members = new(StringComparer.Ordinal);

    public override SymbolKind Kind => SymbolKind.Struct;

    /// <summary>
    /// For <c>List&lt;T&gt;</c>, a class of the compiler: the type of its items. Such a class has no declaration
    /// and two fields, its array of items at offset 0 and how many are used at offset 8, the shape the list
    /// intrinsics of the runtime check.
    /// </summary>
    public TypeSymbol? ListElement { get; private init; }

    /// <summary>
    /// For <c>Generator&lt;T&gt;</c>, a class of the compiler: the type of the values it gives. Its objects are the
    /// coroutines of the runtime, which do not say what they yield.
    /// </summary>
    public TypeSymbol? GeneratorElement { get; private init; }

    /// <summary>A class of the language itself made for the types it holds, a collection or a generator: it has no declaration.</summary>
    internal bool IsOfLanguage => ListElement is not null || MapKey is not null || GeneratorElement is not null || CoroutineResult is not null;

    /// <summary>For <c>Coroutine&lt;R&gt;</c>, a class of the compiler as that of generators: what it gives when it ends, or void.</summary>
    public TypeSymbol? CoroutineResult { get; private init; }

    /// <summary>The fields of a list: <c>items</c>, then <c>count</c>.</summary>
    public FieldSymbol ListItems => Fields[0];

    public FieldSymbol ListCount => Fields[1];

    /// <summary>
    /// The constructor of a list, a map, a set or another class of the compiler, which only makes the object:
    /// its fields are given by the code that builds it.
    /// </summary>
    public FunctionSymbol? ListConstructor { get; private set; }

    /// <summary>
    /// A class of the compiler with these fields, all <c>var</c>, and the constructor that only makes the object:
    /// the environment of a closure, or the object a shared <c>var</c> lives in.
    /// </summary>
    internal static StructSymbol MakeHidden(string name, IReadOnlyList<(string Name, TypeSymbol Type, bool IsWeak)> fields, bool isOfModule = false)
    {
        var made = new StructSymbol(name, null!, default, null!, isPublic: false) { IsClass = true, IsOfModule = isOfModule };
        for (int i = 0; i < fields.Count; i++)
        {
            made.Fields.Add(new FieldSymbol(fields[i].Name, null!, default, made, isMutable: true, isPrivate: true, null) { Type = fields[i].Type, Ordinal = i, IsWeak = fields[i].IsWeak });
        }

        made.ListConstructor = new FunctionSymbol("constructor", null!, default, null, isPublic: true)
        {
            Owner = made,
            FunctionKind = FunctionKind.Constructor,
            ReturnType = TypeSymbol.Void,
            Parameters = [],
            IsEmptyConstructor = true,
        };
        return made;
    }

    /// <summary>
    /// For a struct or an enum: the class of the objects that hold a copy of one as a value of an interface or of
    /// <c>any</c>, with a field, <c>value</c>, and its interfaces. Made when first asked for.
    /// </summary>
    internal StructSymbol Box => field ??= MakeBox(Name, Type, Interfaces);

    /// <summary>The class of the objects that hold a value of a type; <see cref="ModuleSymbol.BoxFor"/> keeps one for each.</summary>
    internal static StructSymbol MakeBox(string name, TypeSymbol held, IReadOnlyList<StructSymbol> interfaces)
    {
        StructSymbol box = MakeHidden($"{name}.<box>", [("value", held, false)]);
        box.IsSealed = true;
        box.Boxed = held;
        box.Interfaces.AddRange(interfaces);
        return box;
    }

    /// <summary>For the class of a box: the type of the value it holds; null for others.</summary>
    internal TypeSymbol? Boxed { get; private set; }

    /// <summary>
    /// What <see cref="TypeSymbol.Any"/> is made of. No module changes it, so all share it, and the types that it makes
    /// when first asked are made here: two compilations could ask at the same time.
    /// </summary>
    internal static StructSymbol MakeAny()
    {
        var any = new StructSymbol("any", null!, default, null!, isPublic: true) { IsClass = true, IsInterface = true, IsAny = true };
        _ = any.Body;
        _ = any.Type.Nullable;
        return any;
    }

    internal bool IsAny { get; private init; }

    /// <summary>For the class of a box: whether the module makes any, and so has its methods.</summary>
    internal bool HasBoxes { get; set; }

    /// <summary>Makes <c>List&lt;T&gt;</c>; <see cref="TypeSymbol.ListOf"/> keeps one for each element type.</summary>
    internal static StructSymbol MakeList(TypeSymbol element)
    {
        // Made by the compiler, so it has no file and no declaration.
        var list = new StructSymbol($"List<{element.Name}>", null!, default, null!, isPublic: true) { IsClass = true, ListElement = element };
        list.Fields.Add(new FieldSymbol("items", null!, default, list, isMutable: true, isPrivate: true, null) { Type = element.ArrayOf, Ordinal = 0 });
        list.Fields.Add(new FieldSymbol("count", null!, default, list, isMutable: true, isPrivate: true, null) { Type = TypeSymbol.I32, Ordinal = 1 });
        list.ListConstructor = new FunctionSymbol("constructor", null!, default, null, isPublic: true)
        {
            Owner = list,
            FunctionKind = FunctionKind.Constructor,
            ReturnType = TypeSymbol.Void,
            Parameters = [],
            IsEmptyConstructor = true,
        };
        return list;
    }

    /// <summary>Makes <c>Generator&lt;T&gt;</c>; <see cref="TypeSymbol.GeneratorOf"/> keeps one for each type of values.</summary>
    internal static StructSymbol MakeGenerator(TypeSymbol element) =>
        new($"Generator<{element.Name}>", null!, default, null!, isPublic: true) { IsClass = true, IsSealed = true, GeneratorElement = element, StandardName = "coroutine" };

    /// <summary>Makes <c>Coroutine&lt;R&gt;</c>; <see cref="TypeSymbol.CoroutineOf"/> keeps one for each type of results.</summary>
    internal static StructSymbol MakeCoroutine(TypeSymbol result) =>
        new($"Coroutine<{result.Name}>", null!, default, null!, isPublic: true) { IsClass = true, IsSealed = true, CoroutineResult = result, StandardName = "coroutine" };

    /// <summary>
    /// For <c>Map&lt;K, V&gt;</c> and <c>Set&lt;T&gt;</c>, classes of the compiler: the type of the keys. Such a
    /// class has five fields, the shape the map intrinsics of the runtime check: its array of entries at 0, its
    /// array of buckets at 8, and at 16, 20 and 24 how many entries live, how many places of the array are used
    /// and a version that changes when a key comes or goes.
    /// </summary>
    public TypeSymbol? MapKey { get; private init; }

    /// <summary>The type of the values of a map; null in a set, whose entries have none.</summary>
    public TypeSymbol? MapValue { get; private init; }

    public bool IsSet => MapKey is not null && MapValue is null;

    public FieldSymbol MapEntries => Fields[0];

    public FieldSymbol MapCount => Fields[2];

    public FieldSymbol MapUsed => Fields[3];

    public FieldSymbol MapVersion => Fields[4];

    /// <summary>
    /// The struct of an entry: the next one of its bucket plus one, or -1 once removed; the hash; the key; and in a
    /// map, the value.
    /// </summary>
    public StructSymbol MapEntry => MapEntries.Type.ElementType!.Struct!;

    public FieldSymbol EntryNext => Fields[0];

    public FieldSymbol EntryKey => Fields[2];

    public FieldSymbol EntryValue => Fields[3];

    /// <summary>Makes <c>Map&lt;K, V&gt;</c>, or <c>Set&lt;K&gt;</c> without a value; <see cref="TypeSymbol"/> keeps one of each.</summary>
    internal static StructSymbol MakeMap(TypeSymbol key, TypeSymbol? value)
    {
        string name = value is null ? $"Set<{key.Name}>" : $"Map<{key.Name}, {value.Name}>";
        var entry = new StructSymbol($"{name}.Entry", null!, default, null!, isPublic: true);
        entry.Fields.Add(Hidden("next", entry, TypeSymbol.I32, 0));
        entry.Fields.Add(Hidden("hash", entry, TypeSymbol.I32, 1));
        entry.Fields.Add(Hidden("key", entry, key, 2));
        if (value is not null)
        {
            entry.Fields.Add(Hidden("value", entry, value, 3));
        }

        var map = new StructSymbol(name, null!, default, null!, isPublic: true) { IsClass = true, MapKey = key, MapValue = value };
        entry.EntryOf = map;
        map.Fields.Add(Hidden("entries", map, entry.Type.ArrayOf, 0));
        map.Fields.Add(Hidden("buckets", map, TypeSymbol.I32.ArrayOf, 1));
        map.Fields.Add(Hidden("count", map, TypeSymbol.I32, 2));
        map.Fields.Add(Hidden("used", map, TypeSymbol.I32, 3));
        map.Fields.Add(Hidden("version", map, TypeSymbol.I32, 4));
        map.ListConstructor = new FunctionSymbol("constructor", null!, default, null, isPublic: true)
        {
            Owner = map,
            FunctionKind = FunctionKind.Constructor,
            ReturnType = TypeSymbol.Void,
            Parameters = [],
            IsEmptyConstructor = true,
        };
        return map;

        static FieldSymbol Hidden(string name, StructSymbol owner, TypeSymbol type, int ordinal) =>
            new(name, null!, default, owner, isMutable: true, isPrivate: true, null) { Type = type, Ordinal = ordinal };
    }

    /// <summary>The module that declares it; null for an instance, for which its definition says, and for a type of the compiler.</summary>
    internal ModuleSymbol? Module { get; set; }

    /// <summary>An interface that the compiler gives to the modules that name it, <c>Closeable</c> or <c>Comparable&lt;T&gt;</c>: it is of none.</summary>
    internal bool IsOfLibrary { get; set; }

    /// <summary>For a class of attributes with <c>[Usage]</c>: what it says.</summary>
    internal AttributeUsage? AttributeUsage { get; set; }

    /// <summary>A class that only the code of one module names: the environment of a closure, or the object a shared <c>var</c> lives in.</summary>
    internal bool IsOfModule { get; init; }

    /// <summary>Declared <c>private</c>: only its module names it.</summary>
    internal bool IsPrivate { get; init; }

    /// <summary>For the struct of the entries of a map or a set: which.</summary>
    internal StructSymbol? EntryOf { get; private set; }

    /// <summary>A <see cref="TypeDeclarationSyntax"/>, or an <see cref="EnumDeclarationSyntax"/> for an enum.</summary>
    public DeclarationSyntax Declaration { get; } = declaration;

    /// <summary>
    /// For a class of <c>std</c>, the runtime's module, its name there: the module imports it instead of defining
    /// it, and has no declaration of it.
    /// </summary>
    public string? StandardName { get; internal init; }

    /// <summary><c>Type</c>, or one of what its lists have: only the runtime makes them, and nothing changes them.</summary>
    internal bool IsOfReflection { get; init; }

    public bool IsPublic { get; } = isPublic;

    /// <summary>A <c>readonly struct</c>: its fields are <c>let</c> and its methods <c>readonly</c>.</summary>
    public bool IsReadonly { get; internal set; }

    /// <summary>A <c>stack struct</c>: a value of the stack only, which can have fields of spans and other stack structs.</summary>
    public bool IsStack { get; internal set; }

    /// <summary>An enum: it has cases instead of fields. Set before its type is made.</summary>
    public bool IsEnum { get; internal set; }

    /// <summary>An enum with a case that has data: a value with the case and its data, not an integer.</summary>
    public bool HasData { get; internal set; }

    /// <summary><c>[Flags]</c>: its cases are bits that <c>|</c>, <c>&amp;</c> and <c>~</c> combine.</summary>
    public bool IsFlags { get; internal set; }

    /// <summary>For a generic type, its definition or one with its type arguments: which it is; null for others.</summary>
    internal GenericType? Generic { get; init; }

    /// <summary>A generic type as declared, with its own parameters as arguments: it is checked, but only its instances are types of the module.</summary>
    public bool IsGenericDefinition => Generic is { } generic && generic.Definition == this;

    /// <summary>The type as declared: itself, or that of an instance.</summary>
    public StructSymbol Definition => Generic?.Definition ?? this;

    /// <summary>For a type that is not an instance: whether it declares conversions.</summary>
    internal bool HasConversions { get; set; }

    /// <summary>For a generic type with its arguments: what fills it, a part at a time, when something reads that part.</summary>
    internal TypeCompleter? Completer { get; init; }

    private TypeParts _completed;

    private void Need(TypeParts part)
    {
        if (Completer is { } completer && (_completed & part) == 0)
        {
            Fill(completer, part);
        }
    }

    private void Fill(TypeCompleter completer, TypeParts part)
    {
        if (part is not (TypeParts.Members or TypeParts.Bases))
        {
            Need(TypeParts.Members);
        }

        // While its members are declared, its fields are only listed.
        TypeParts listed = part == TypeParts.Members ? TypeParts.Fields : 0;
        _completed |= part | listed;
        completer.Complete(this, part);
        _completed &= ~listed;
    }

    /// <summary>The types of its fields, properties, events, static fields and cases.</summary>
    internal void NeedFields() => Need(TypeParts.Fields);

    /// <summary>The vtable, the slots of its methods and what implements its interfaces.</summary>
    internal void NeedVirtuals() => Need(TypeParts.Virtuals);

    /// <summary>The integer type of an enum without data: <c>int</c> unless written.</summary>
    public TypeSymbol EnumBase { get => Completer is null ? field : Definition.EnumBase; internal set; } = TypeSymbol.I32;

    /// <summary>The cases of an enum, in order: their tags for an enum with data.</summary>
    public List<EnumCaseSymbol> Cases
    {
        get
        {
            Need(TypeParts.Fields);
            return field;
        }
    } = [];

    /// <summary>
    /// The parts of an enum with data, as a struct would have fields: the tag, then the data of each case in
    /// order, apart so that no two cases share a register.
    /// </summary>
    public List<(string Name, TypeSymbol Type)> EnumParts
    {
        get
        {
            Need(TypeParts.Fields);
            return field;
        }
    } = [];

    /// <summary>The type of its values; for an extension, the type extended.</summary>
    public TypeSymbol Type
    {
        get => field ??= new TypeSymbol(this, IsClass ? SpecialType.Class : !IsEnum ? SpecialType.Struct : HasData ? SpecialType.DataEnum : SpecialType.Enum);
        private init;
    }

    /// <summary>
    /// The members of <c>extend T { … }</c>: a type that no program can name, without values of its own, whose
    /// <c>this</c> is a <c>T</c>. <see cref="IsClass"/> says then that a method cannot replace <c>this</c>, as in a
    /// class: a <c>T</c> that is a reference, a function value or a span.
    /// </summary>
    public bool IsExtension { get; private init; }

    /// <summary>The name before those of its members in the module file, where an extension does not take that of its type.</summary>
    internal string ExportPrefix => IsExtension ? "extend " + Name : Name;

    /// <summary>Makes the extension of a type, or with <paramref name="completer"/> one of a generic extension with its type arguments.</summary>
    internal static StructSymbol MakeExtension(TypeSymbol type, SourceText source, TextSpan location, DeclarationSyntax declaration, GenericType? generic, TypeCompleter? completer)
    {
        StructSymbol? extended = type.Struct ?? type.Class;
        var made = new StructSymbol(type.Name, source, location, declaration, isPublic: generic is null && (extended is null || extended.IsPublic))
        {
            Type = type,
            IsExtension = true,
            IsClass = type.IsReference || type.IsSpan || type.IsFunctionValue,
            IsReadonly = extended is { IsReadonly: true },
            Generic = generic,
            Completer = completer,
        };
        if (generic is { Definition: null })
        {
            generic.Definition = made;
        }

        return made;
    }

    /// <summary>A class or an interface: its values are references to objects on the heap, which hold its fields.</summary>
    public bool IsClass { get; internal set; }

    /// <summary>An interface: a class with methods and no fields or objects of its own.</summary>
    public bool IsInterface { get; internal set; }

    /// <summary>An <c>abstract class</c>: it has no objects of its own, and can have abstract methods.</summary>
    public bool IsAbstract { get; internal set; }

    /// <summary>A <c>sealed class</c>: no class derives from it.</summary>
    public bool IsSealed { get; internal set; }

    /// <summary>The class it derives from, or null.</summary>
    public StructSymbol? Parent
    {
        get
        {
            Need(TypeParts.Bases);
            return field;
        }

        internal set;
    }

    /// <summary>The interfaces written in its declaration: those a type implements, or those an interface extends.</summary>
    public List<StructSymbol> Interfaces
    {
        get
        {
            Need(TypeParts.Bases);
            return field;
        }
    } = [];

    /// <summary>In a class that is no instance: whether one that derives from it, in any module, says itself when two objects are equal.</summary>
    internal bool HasEqualityBelow { get; set; }

    /// <summary>In a class that is no instance: whether one that derives from it has its own <c>toString()</c>.</summary>
    internal bool HasTextBelow { get; set; }

    /// <summary>
    /// The method that says when two values are equal: the nearest <c>equals(other: T)</c> of this type or of its
    /// parents, with the most derived <c>T</c> when it has several. Null when it is the automatic one.
    /// </summary>
    internal FunctionSymbol? Equality
    {
        get
        {
            for (StructSymbol? type = this; type is not null; type = type.Parent)
            {
                FunctionSymbol? best = null;
                foreach (Symbol member in type.LookupOwn("equals"))
                {
                    if (member is FunctionSymbol { IsEquality: true, Parameters: [var other] } found && Taken(other) is { } taken && DerivesFrom(taken)
                        && (best is null || taken.DerivesFrom(Taken(best.Parameters[0])!)))
                    {
                        best = found;
                    }
                }

                if (best is not null)
                {
                    return best;
                }
            }

            return null;

            static StructSymbol? Taken(ParameterSymbol other) => other.Type.Writable is var type ? type.Struct ?? type.Class : null;
        }
    }

    /// <summary>The nearest <c>equals(other: any)</c> of this type or of its parents; null when it is the automatic one.</summary>
    internal FunctionSymbol? AnyEquality
    {
        get
        {
            for (StructSymbol? type = this; type is not null; type = type.Parent)
            {
                foreach (Symbol member in type.LookupOwn("equals"))
                {
                    if (member is FunctionSymbol { IsEquality: true, TakesAny: true } found)
                    {
                        return found;
                    }
                }
            }

            return null;
        }
    }

    /// <summary>The nearest <c>hash()</c> of this type or of its parents; null when it is the automatic one.</summary>
    internal FunctionSymbol? Hashing => NearestOf("hash");

    /// <summary>The nearest <c>toString()</c> of this type or of its parents; null when it is the automatic one.</summary>
    internal FunctionSymbol? Texting => NearestOf("toString");

    private FunctionSymbol? NearestOf(string name)
    {
        for (StructSymbol? type = this; type is not null; type = type.Parent)
        {
            foreach (Symbol member in type.LookupOwn(name))
            {
                if (member is FunctionSymbol { IsEquality: true } found)
                {
                    return found;
                }
            }
        }

        return null;
    }

    /// <summary>Gives a class, or the class of a box, one more interface, of the compiler, once it has the others.</summary>
    internal void AddInterface(StructSymbol contract)
    {
        var all = (List<StructSymbol>)AllInterfaces;
        if (!all.Contains(contract))
        {
            all.Add(contract);
        }
    }

    /// <summary>Slots of its vtable: those of the parent, then one for each new virtual method.</summary>
    public int VTableLength => VTable.Length;

    /// <summary>The method each slot of its vtable calls in this class; an abstract one where none is given.</summary>
    public FunctionSymbol[] VTable
    {
        get
        {
            Need(TypeParts.Virtuals);
            return field;
        }

        internal set;
    } = [];

    /// <summary>For a class: the method that implements each method of its interfaces, a default of the interface where it gives none.</summary>
    public Dictionary<FunctionSymbol, FunctionSymbol> Implementations
    {
        get
        {
            Need(TypeParts.Virtuals);
            return field;
        }
    } = [];

    /// <summary>The number of fields its parents give an object before its own.</summary>
    public int FieldBase => Parent is null ? 0 : Parent.FieldBase + Parent.Fields.Count;

    /// <summary>
    /// Every interface it implements or extends: its own, theirs and those of its parents, each once, in
    /// order.
    /// </summary>
    public IReadOnlyList<StructSymbol> AllInterfaces
    {
        get
        {
            if (field is null)
            {
                var all = new List<StructSymbol>();
                if (Parent is not null)
                {
                    all.AddRange(Parent.AllInterfaces);
                }

                foreach (StructSymbol direct in Interfaces)
                {
                    if (!all.Contains(direct))
                    {
                        all.Add(direct);
                    }

                    foreach (StructSymbol inherited in direct.AllInterfaces)
                    {
                        if (!all.Contains(inherited))
                        {
                            all.Add(inherited);
                        }
                    }
                }

                field = all;
            }

            return field;
        }
    }

    /// <summary>
    /// The interface through which a value of this type is one of <paramref name="contract"/>: that one, or another
    /// instance of it that converts by variance. Null when there is none.
    /// </summary>
    internal StructSymbol? Implemented(StructSymbol contract)
    {
        if (this == contract || AllInterfaces.Contains(contract))
        {
            return contract;
        }

        if (contract.Generic is not { HasVariance: true })
        {
            return null;
        }

        if (VariantTypes.Converts(this, contract))
        {
            return this;
        }

        foreach (StructSymbol type in AllInterfaces)
        {
            if (VariantTypes.Converts(type, contract))
            {
                return type;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a value of this type is also one of <paramref name="other"/>: itself, a parent, or an interface it
    /// has, also by variance.
    /// </summary>
    public bool IsSubtypeOf(StructSymbol other)
    {
        if (other.IsAny)
        {
            return true;
        }

        for (StructSymbol? type = this; type is not null; type = type.Parent)
        {
            if (type == other)
            {
                return true;
            }
        }

        return other.IsInterface && Implemented(other) is not null;
    }

    /// <summary>Whether it derives from <paramref name="other"/>, or is it.</summary>
    public bool DerivesFrom(StructSymbol other)
    {
        for (StructSymbol? type = this; type is not null; type = type.Parent)
        {
            if (type == other)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The fields of a class as one value, laid out as the data of its objects; the type itself for a struct.
    /// The fields of a class are at these offsets after the object header.
    /// </summary>
    public TypeSymbol Body => IsClass ? field ??= new TypeSymbol(this, SpecialType.Struct) : Type;

    /// <summary>The name of a part, for messages and the module file: a field, or <c>Case.field</c> in an enum.</summary>
    public string PartName(int index) => IsEnum ? EnumParts[index].Name : FieldAt(index).Name;

    /// <summary>A field of an object by its position among all its fields, those of its parents first.</summary>
    public FieldSymbol FieldAt(int index) => index >= FieldBase ? Fields[index - FieldBase] : Parent!.FieldAt(index);

    /// <summary>The instance fields, in the order of the declaration, which is their order in memory.</summary>
    public List<FieldSymbol> Fields
    {
        get
        {
            Need(TypeParts.Fields);
            return field;
        }
    } = [];

    /// <summary>The written constructors; empty when the struct has its automatic one.</summary>
    public List<FunctionSymbol> Constructors
    {
        get
        {
            Need(TypeParts.Members);
            return field;
        }
    } = [];

    /// <summary>The constructor made from the fields when none is written; null until the fields have their types.</summary>
    public FunctionSymbol? AutomaticConstructor
    {
        get
        {
            Need(TypeParts.AutomaticConstructor);
            return field;
        }

        internal set;
    }

    /// <summary><c>static constructor { … }</c>, run once when the module is loaded; null for none.</summary>
    public FunctionSymbol? StaticConstructor
    {
        get
        {
            Need(TypeParts.Members);
            return field;
        }

        internal set;
    }

    /// <summary>Methods, static functions and static fields.</summary>
    public List<Symbol> Members
    {
        get
        {
            Need(TypeParts.Members);
            return field;
        }
    } = [];

    /// <summary>Whether its fields are being given their layout: a struct that contains itself.</summary>
    internal bool IsBeingLaidOut { get; set; }

    /// <summary>The fields, methods and static members with this name declared in this type.</summary>
    public IReadOnlyList<Symbol> LookupOwn(string name) => Own(name) ?? [];

    private List<Symbol>? Own(string name)
    {
        if (Completer is null)
        {
            return _members.GetValueOrDefault(name);
        }

        Need(TypeParts.Members);
        if (_members.TryGetValue(name, out List<Symbol>? found) && found[0] is not FunctionSymbol)
        {
            // A field, a property, an event, a case or a static field: with its type.
            Need(TypeParts.Fields);
        }

        return found;
    }

    /// <summary>
    /// The members with this name: its own, or else those of the nearest parent that has some; for an
    /// interface, else those of the interfaces it extends.
    /// </summary>
    public IReadOnlyList<Symbol> Lookup(string name)
    {
        if (Own(name) is { } found)
        {
            return found;
        }

        if (Parent is not null)
        {
            return Parent.Lookup(name);
        }

        if (IsInterface)
        {
            foreach (StructSymbol extended in Interfaces)
            {
                if (extended.Lookup(name) is { Count: > 0 } inherited)
                {
                    return inherited;
                }
            }
        }

        return [];
    }

    internal void Add(Symbol symbol)
    {
        if (!_members.TryGetValue(symbol.Name, out List<Symbol>? list))
        {
            // Most names have one member.
            list = new List<Symbol>(1);
            _members.Add(symbol.Name, list);
        }

        list.Add(symbol);
        if (symbol is FieldSymbol field)
        {
            field.Ordinal = Fields.Count;
            Fields.Add(field);
        }
        else
        {
            Members.Add(symbol);
        }
    }
}

/// <summary>A field of a struct instance.</summary>
public sealed class FieldSymbol(string name, SourceText source, TextSpan location, StructSymbol owner, bool isMutable, bool isPrivate, VariableDeclarationSyntax? declaration)
    : Symbol(name, source, location)
{
    public override SymbolKind Kind => SymbolKind.Field;

    public StructSymbol Owner { get; } = owner;

    /// <summary>The declaration; null for the storage of a property.</summary>
    public VariableDeclarationSyntax? Declaration { get; } = declaration;

    public TypeSymbol Type { get; internal set; } = TypeSymbol.Error;

    /// <summary><c>var</c>: it can change after construction. A <c>let</c> field is set only by a constructor.</summary>
    public bool IsMutable { get; } = isMutable;

    /// <summary>Visible only inside its struct.</summary>
    public bool IsPrivate { get; } = isPrivate;

    /// <summary>Its position among the fields.</summary>
    public int Ordinal { get; internal set; }

    /// <summary>The initial value, which constructors assign first; null when there is none.</summary>
    public BoundExpression? Initializer
    {
        get
        {
            if (!_hasInitializer && Owner.Completer is { } completer)
            {
                _hasInitializer = true;
                completer.CompleteInitializer(this);
            }

            return field;
        }

        internal set;
    }

    private bool _hasInitializer;

    /// <summary>Visible inside its class and its subclasses.</summary>
    public bool IsProtected { get; internal set; }

    /// <summary><c>weak</c>: it does not keep its object alive, and reads as null once the object is gone.</summary>
    public bool IsWeak { get; internal set; }

    /// <summary>The property whose storage it is, named <c>field</c> in its accessors; null for a written field.</summary>
    public PropertySymbol? Property { get; internal set; }

    /// <summary>The event whose subscribers it holds; null for others.</summary>
    public EventSymbol? Event { get; internal set; }

    /// <summary>Where it is inside its struct, or inside the objects of its class, after the fields of the parents.</summary>
    public Member Member => Owner.Body.Members[Owner.FieldBase + Ordinal];
}

/// <summary>A case of an enum: a number for an enum without data, a tag and its values for one with data.</summary>
public sealed class EnumCaseSymbol(string name, SourceText source, TextSpan location, StructSymbol owner, int ordinal, EnumCaseSyntax? declaration)
    : Symbol(name, source, location)
{
    public override SymbolKind Kind => SymbolKind.EnumCase;

    public StructSymbol Owner { get; } = owner;

    /// <summary>Null for the <c>None</c> a <c>[Flags]</c> enum always has.</summary>
    public EnumCaseSyntax? Declaration { get; } = declaration;

    /// <summary>Its position among the cases, which is the tag of an enum with data.</summary>
    public int Ordinal { get; } = ordinal;

    /// <summary>The value of a case of an enum without data, of the enum's type.</summary>
    public ConstantValue Value { get; internal set; }

    /// <summary>The data, as parts of the enum value: each one's name, type and index among the parts.</summary>
    public List<(string Name, TypeSymbol Type, int Part)> Fields { get; } = [];

    /// <summary>What a call to the case checks its arguments with, when it has data.</summary>
    public FunctionSymbol? Constructor { get; internal set; }

    public bool HasData => Fields.Count > 0;
}

/// <summary>
/// A property, <c>prop name: T { get; set }</c>, or an indexer, <c>prop this[i: int]: T</c>: a getter and a
/// setter, which are methods, and the storage that <c>field</c> names in them.
/// </summary>
public sealed class PropertySymbol(string name, SourceText source, TextSpan location, StructSymbol owner, PropertyDeclarationSyntax declaration)
    : Symbol(name, source, location)
{
    public override SymbolKind Kind => SymbolKind.Property;

    public StructSymbol Owner { get; } = owner;

    public PropertyDeclarationSyntax Declaration { get; } = declaration;

    public TypeSymbol Type { get; internal set; } = TypeSymbol.Error;

    /// <summary><c>static prop</c>: of the type, with a global for storage.</summary>
    public bool IsStatic { get; internal set; }

    /// <summary><c>prop this[…]</c>: read and written with <c>value[…]</c>.</summary>
    public bool IsIndexer { get; internal set; }

    public FunctionSymbol? Getter { get; internal set; }

    public FunctionSymbol? Setter { get; internal set; }

    /// <summary>The storage of an instance property that has one: automatic, or one whose accessors use <c>field</c>.</summary>
    public FieldSymbol? Field { get; internal set; }

    /// <summary>The storage of a static property that has one.</summary>
    public GlobalSymbol? Global { get; internal set; }

    public bool IsPrivate { get; internal set; }

    public bool IsProtected { get; internal set; }
}

/// <summary>
/// What a lambda or a bound method captures, each value in a slot of its environment. The environment is an
/// object of a class the compiler makes, with a field for each slot; or, when the only slot holds a strong
/// reference, that reference itself, so that a lambda that captures only an object, such as <c>this</c>, or only
/// one shared <c>var</c>, allocates nothing when it is made.
/// </summary>
internal sealed class Closure
{
    public List<CaptureSlot> Slots { get; } = [];

    /// <summary>The class of the environment, made once the slots are known; null when the environment is the only slot's value.</summary>
    public StructSymbol? Class { get; set; }

    /// <summary>Whether the environment is the value of the only slot, without an object around it.</summary>
    public bool IsDirect => Slots.Count == 1 && Slots[0].Type.IsReference && !Slots[0].IsWeak;

    /// <summary>The type of the environment inside the function: its class, or the type of the only slot.</summary>
    public TypeSymbol EnvironmentType => IsDirect ? Slots[0].Type : Class!.Type;
}

/// <summary>
/// One value a closure captures: a copy of a <c>let</c>, a parameter or <c>this</c>, the object a shared
/// <c>var</c> lives in, or a weak reference for <c>[weak x]</c>.
/// </summary>
internal sealed class CaptureSlot(VariableSymbol variable, TypeSymbol type, bool isBox, bool isWeak)
{
    public VariableSymbol Variable { get; } = variable;

    /// <summary>The type of the slot: of the value, or of the object of a shared <c>var</c>.</summary>
    public TypeSymbol Type { get; } = type;

    /// <summary>The slot holds the object a shared <c>var</c> lives in.</summary>
    public bool IsBox { get; } = isBox;

    public bool IsWeak { get; } = isWeak;

    /// <summary>Its field in the class of the environment, once that is made.</summary>
    public FieldSymbol? Field { get; set; }
}
