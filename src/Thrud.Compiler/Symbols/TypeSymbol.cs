using System.Collections.Frozen;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Symbols;

/// <summary>The kinds of types the compiler knows. Later phases add enums, classes and the type constructors.</summary>
public enum SpecialType : byte
{
    /// <summary>The type of an expression that already has an error: it converts to anything, silently.</summary>
    Error,
    Void,
    Never,
    Bool,
    Char,
    I8,
    I16,
    I32,
    I64,
    U8,
    U16,
    U32,
    U64,
    F32,
    F64,

    /// <summary>The type of <c>null</c>, which converts to every nullable reference.</summary>
    Null,

    /// <summary>An immutable UTF-8 text: a reference to a string object of the VM.</summary>
    String,

    /// <summary>A class declared in the module: a reference to an object, <see cref="TypeSymbol.Class"/> says which.</summary>
    Class,

    /// <summary><c>T[]</c>: a reference to an array of <see cref="TypeSymbol.ElementType"/>, its length fixed when made.</summary>
    Array,

    /// <summary><c>T?</c>: <see cref="TypeSymbol.Underlying"/> or null. For a reference, the same pointer, 0 for null.</summary>
    Nullable,

    /// <summary>An enum without data: an integer of <see cref="StructSymbol.EnumBase"/>, with its own type.</summary>
    Enum,

    /// <summary>
    /// A borrowed pointer of the VM, which owns nothing: the first part of a span. Programs cannot name it.
    /// </summary>
    Pointer,

    /// <summary>A struct declared in the module: <see cref="TypeSymbol.Struct"/> says which.</summary>
    Struct,

    /// <summary>A tuple: <see cref="TypeSymbol.Elements"/> and <see cref="TypeSymbol.ElementNames"/>.</summary>
    Tuple,

    /// <summary>An enum with data: a tag and the data of every case, flattened like a struct.</summary>
    DataEnum,

    /// <summary>
    /// <c>Span&lt;T&gt;</c>: a pointer to the first of <see cref="TypeSymbol.ElementType"/>s and their number, two
    /// registers. It lives only in locals, parameters and results.
    /// </summary>
    Span,

    /// <summary>
    /// <c>T[N]</c>: <see cref="TypeSymbol.FixedLength"/> elements of <see cref="TypeSymbol.ElementType"/>, a value
    /// flattened like a tuple of them, packed one after another in memory.
    /// </summary>
    FixedArray,

    /// <summary>
    /// <c>fn(A, B) -&gt; R</c>: a function value, two registers, the descriptor of the function and its
    /// environment. <see cref="TypeSymbol.Signature"/> says what it takes and gives.
    /// </summary>
    Function,

    /// <summary>The descriptor of a function, the first part of a function value. Programs cannot name it.</summary>
    FunctionPointer,

    /// <summary>
    /// A counted reference to an object of any class, or null: the environment of a function value. Programs
    /// cannot name it.
    /// </summary>
    Environment,

    /// <summary>
    /// A type parameter, <see cref="TypeSymbol.Parameter"/>: inside a generic definition, any type its constraints
    /// allow; in the code that reference arguments share, a reference.
    /// </summary>
    TypeParameter,
}

/// <summary>
/// What the holder of a value can do with what it refers to, from less to more strict. Each kind converts to those after
/// it, except to <see cref="Const"/>, which only converts to <see cref="Readonly"/>: what others can change is not constant.
/// </summary>
public enum ViewKind : byte
{
    /// <summary><c>T</c>: change it.</summary>
    Writable,

    /// <summary>
    /// What a <c>readonly fn</c> or a getter reaches from <c>this</c>: as <c>readonly T</c>, but it can return it as
    /// <c>T</c>, since a caller with a read-only view gets the result as read-only. Programs cannot name it.
    /// </summary>
    Reached,

    /// <summary><c>readonly T</c>: only read it.</summary>
    Readonly,

    /// <summary><c>const T</c>: only read it, and no one else can change it either.</summary>
    Const,
}

/// <summary>What a value of a function type is.</summary>
public enum FunctionSort : byte
{
    /// <summary><c>fn(…)</c>.</summary>
    Function,

    /// <summary><c>co fn(…)</c>: called with <c>start</c>, or by another <c>co fn</c>.</summary>
    Coroutine,

    /// <summary>
    /// <c>event(…)</c>: a function that takes a subscriber and whether it leaves, whose environment is the object of
    /// the event. The parameters of the signature are those of the event.
    /// </summary>
    Event,
}

/// <summary>What a function type takes and gives: its parameters, each with how it is passed, and its result.</summary>
public sealed record FunctionSignature(IReadOnlyList<TypeSymbol> Parameters, IReadOnlyList<RefKind> Kinds, TypeSymbol Result, FunctionSort Sort = FunctionSort.Function)
{
    /// <summary>Of an event type, the type of its subscribers; null for others.</summary>
    public TypeSymbol? Handler { get; init; }

    /// <summary>Of an event type, the names of its parameters, which are not part of it; null for others.</summary>
    public IReadOnlyList<string?>? Names { get; init; }

    /// <summary>The same sort, parameters, passed the same way, and result.</summary>
    public bool IsSameAs(FunctionSignature other)
    {
        if (Sort != other.Sort || Parameters.Count != other.Parameters.Count || !Result.IsSameAs(other.Result))
        {
            return false;
        }

        for (int i = 0; i < Parameters.Count; i++)
        {
            if (Kinds[i] != other.Kinds[i] || !Parameters[i].IsSameAs(other.Parameters[i]))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// A scalar inside a value: its register among the flattened registers of the value, its byte offset in the
/// packed memory form, and its type, which is never a struct or a tuple.
/// </summary>
public readonly record struct Leaf(int Slot, int Offset, TypeSymbol Type);

/// <summary>A part of a value: a field of a struct or an element of a tuple, where it starts and what it is.</summary>
public readonly record struct Member(TypeSymbol Type, int Slot, int Offset);

/// <summary>
/// A type. Types are interned, so two types are the same exactly when they are the same object, except tuples,
/// whose element names do not count: <see cref="IsSameAs"/> compares them by their elements.
/// </summary>
public sealed class TypeSymbol
{
    private Leaf[]? _leaves;
    private Member[]? _members;
    private int _size = -1;
    private int _alignment;

    private static readonly TypeSymbol[] s_special = [.. Enum.GetValues<SpecialType>().Select(t => new TypeSymbol(t))];

    /// <summary>
    /// <c>any</c>: a reference to an object that holds a value of any type. To the compiler it is an interface without
    /// members that every type has.
    /// </summary>
    public static TypeSymbol Any { get; } = StructSymbol.MakeAny().Type;

    private static readonly FrozenDictionary<string, TypeSymbol> s_byName = new Dictionary<string, TypeSymbol>
    {
        ["bool"] = Bool,
        ["char"] = Char,
        ["string"] = String,
        ["int"] = I32,
        ["i8"] = I8,
        ["i16"] = I16,
        ["i32"] = I32,
        ["i64"] = I64,
        ["u8"] = U8,
        ["u16"] = U16,
        ["u32"] = U32,
        ["u64"] = U64,
        ["float"] = F32,
        ["f32"] = F32,
        ["f64"] = F64,
        ["void"] = Void,
        ["never"] = Never,
        ["any"] = Any,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private TypeSymbol(SpecialType special) => Special = special;

    internal TypeSymbol(StructSymbol structure, SpecialType special)
    {
        Special = special;
        if (special == SpecialType.Class)
        {
            Class = structure;
        }
        else
        {
            Struct = structure;
        }
    }

    private TypeSymbol(TypeSymbol underlying)
    {
        Special = SpecialType.Nullable;
        Underlying = underlying;
        _view = underlying._view;
    }

    private TypeSymbol(TypeSymbol writable, ViewKind view)
    {
        _writable = writable;
        _view = view;
        Special = writable.Special;
        Struct = writable.Struct;
        Class = writable.Class;
        Parameter = writable.Parameter;
        IsShared = writable.IsShared;
    }

    private TypeSymbol(TypeSymbol element, SpecialType special)
    {
        Special = special;
        ElementType = element;
    }

    private TypeSymbol(TypeSymbol element, int length)
    {
        Special = SpecialType.FixedArray;
        ElementType = element;
        FixedLength = length;
    }

    internal TypeSymbol(TypeParameterSymbol parameter, bool isShared)
    {
        Special = SpecialType.TypeParameter;
        Parameter = parameter;
        IsShared = isShared;
    }

    internal TypeSymbol(FunctionSignature signature)
    {
        Special = SpecialType.Function;
        Signature = signature;
    }

    internal TypeSymbol(TypeSymbol[] elements, string?[] names)
    {
        Special = SpecialType.Tuple;
        Elements = elements;
        ElementNames = names;
    }

    public static TypeSymbol Error => s_special[(int)SpecialType.Error];

    public static TypeSymbol Void => s_special[(int)SpecialType.Void];

    public static TypeSymbol Never => s_special[(int)SpecialType.Never];

    public static TypeSymbol Bool => s_special[(int)SpecialType.Bool];

    public static TypeSymbol Char => s_special[(int)SpecialType.Char];

    public static TypeSymbol I8 => s_special[(int)SpecialType.I8];

    public static TypeSymbol I16 => s_special[(int)SpecialType.I16];

    public static TypeSymbol I32 => s_special[(int)SpecialType.I32];

    public static TypeSymbol I64 => s_special[(int)SpecialType.I64];

    public static TypeSymbol U8 => s_special[(int)SpecialType.U8];

    public static TypeSymbol U16 => s_special[(int)SpecialType.U16];

    public static TypeSymbol U32 => s_special[(int)SpecialType.U32];

    public static TypeSymbol U64 => s_special[(int)SpecialType.U64];

    public static TypeSymbol F32 => s_special[(int)SpecialType.F32];

    public static TypeSymbol F64 => s_special[(int)SpecialType.F64];

    /// <summary>The type of the literal <c>null</c>.</summary>
    public static TypeSymbol Null => s_special[(int)SpecialType.Null];

    public static TypeSymbol String => s_special[(int)SpecialType.String];

    /// <summary>The pointer of a span.</summary>
    public static TypeSymbol Pointer => s_special[(int)SpecialType.Pointer];

    /// <summary>The descriptor of a function value.</summary>
    public static TypeSymbol FunctionPointer => s_special[(int)SpecialType.FunctionPointer];

    /// <summary>The environment of a function value.</summary>
    public static TypeSymbol Environment => s_special[(int)SpecialType.Environment];

    private readonly TypeSymbol? _writable;
    private readonly ViewKind _view;
    private TypeSymbol? _reached;
    private TypeSymbol? _readonly;
    private TypeSymbol? _const;

    /// <summary>
    /// Whether this is a view through which the value cannot change. A view has the class, the struct or the elements
    /// of the type it is of, and what is read through it is a view too. Tuples and fixed arrays, which are copied,
    /// have views as elements instead. A <c>T</c> whose constraint is <c>readonly I</c> or <c>const I</c> is one of itself.
    /// </summary>
    public ViewKind View => _view == ViewKind.Writable && (Parameter ?? Underlying?.Parameter) is { } parameter ? parameter.View : _view;

    /// <summary>Whether it is <c>readonly T</c> or <c>const T</c>, or what a <c>readonly fn</c> reaches from <c>this</c>.</summary>
    public bool IsView => View != ViewKind.Writable;

    /// <summary>The type without the view, or itself.</summary>
    public TypeSymbol Writable => _writable ?? (Underlying is { IsView: true } underlying ? underlying.Writable.Nullable : this);

    /// <summary>
    /// The type seen through a view of the kind: itself when it already is one as strict, or when it holds no
    /// reference, since then it is a copy. The fields of structs must have their types.
    /// </summary>
    public TypeSymbol As(ViewKind view) => view <= View || !MayHaveReferences(view) ? this : MakeView(view);

    /// <summary><c>readonly T</c> as written, when the fields of structs may not have their types yet: see <see cref="Settled"/>.</summary>
    internal TypeSymbol AsWritten => MakeView(ViewKind.Readonly);

    /// <summary><c>const T</c> as written, in the same way.</summary>
    internal TypeSymbol AsWrittenConst => MakeView(ViewKind.Const);

    /// <summary>
    /// This type for a value that has to be of the same type as another one of the other: the stricter view of both,
    /// or <c>readonly</c> for what is constant next to what is not.
    /// </summary>
    internal TypeSymbol SeenWith(TypeSymbol other) =>
        (View == ViewKind.Const) == (other.View == ViewKind.Const) || !MayHaveReferences(ViewKind.Readonly) || !other.MayHaveReferences(ViewKind.Readonly)
            ? As(other.View)
            : Writable.MakeView(ViewKind.Readonly);

    /// <summary>The type of a value read from a place of this type: a view of a struct without references is the struct.</summary>
    internal TypeSymbol Settled => IsView && !Writable.MayHaveReferences(View) ? Writable : this;

    /// <summary>A <c>readonly struct</c>, <c>readonly class</c> or <c>readonly enum</c>: its values are only read, so <c>readonly</c> one is itself.</summary>
    private bool IsReadonlyType => (Struct ?? Class) is { IsReadonly: true };

    /// <summary>
    /// Whether a value can refer to something that others hold and that could change through it: also when an argument
    /// of its type may.
    /// </summary>
    /// <param name="view">The view it is asked for: only for a constant one matters that others change what a value sees as read-only.</param>
    private bool MayHaveReferences(ViewKind view) => view == ViewKind.Const ? MayChange : Special switch
    {
        // What it holds is read-only already.
        SpecialType.Class or SpecialType.Struct or SpecialType.DataEnum when IsReadonlyType => false,
        // Seen through a view, a span and an array do not let their elements change either.
        SpecialType.Class or SpecialType.Array or SpecialType.Span or SpecialType.TypeParameter => true,
        SpecialType.Struct or SpecialType.DataEnum => HasReferences || IsStackOnly || this.HasParameter(),
        SpecialType.Nullable => Underlying!.MayHaveReferences(view),
        SpecialType.FixedArray => ElementType!.MayHaveReferences(view),
        SpecialType.Tuple => Elements.Any(e => e.MayHaveReferences(view)),
        _ => false,
    };

    /// <summary>
    /// Whether what a value of this type refers to may change through someone. Not that of numbers, texts, the values of
    /// reflection and what is made of them, for which <c>const T</c> is <c>T</c>.
    /// </summary>
    private bool MayChange => View != ViewKind.Const && Special switch
    {
        SpecialType.Class => !Class!.IsOfReflection,
        SpecialType.Array or SpecialType.Span or SpecialType.TypeParameter => true,
        SpecialType.Struct or SpecialType.DataEnum => Struct!.Fields.Exists(f => f.Type.MayChange) || Struct.Cases.Exists(c => c.Fields.Any(f => f.Type.MayChange)),
        SpecialType.Nullable => Underlying!.MayChange,
        SpecialType.FixedArray => ElementType!.MayChange,
        SpecialType.Tuple => Elements.Any(e => e.MayChange),
        _ => false,
    };

    /// <summary>
    /// Whether a holder of a value of this type may give it as the other: never as one that can change it when it cannot,
    /// nor as a constant that others can change.
    /// </summary>
    internal bool CanLendTo(TypeSymbol to) => Lends(View, to.View) || !MayHaveReferences(to.View == ViewKind.Const ? ViewKind.Const : ViewKind.Readonly);

    /// <summary>Whether a view of one kind converts to one of the other.</summary>
    internal static bool Lends(ViewKind from, ViewKind to) =>
        from == ViewKind.Const ? to >= ViewKind.Readonly : to != ViewKind.Const && from <= to;

    private TypeSymbol MakeView(ViewKind view)
    {
        if (view <= View || (view == ViewKind.Const ? Class is { IsOfReflection: true } : IsReadonlyType))
        {
            return this;
        }

        switch (Special)
        {
            case SpecialType.Nullable:
                return Underlying!.MakeView(view).Nullable;
            case SpecialType.FixedArray:
                return ElementType!.MakeView(view).FixedArrayOf(FixedLength);
            case SpecialType.Tuple:
                return new TypeSymbol([.. Elements.Select(e => e.MakeView(view))], [.. ElementNames]);
            case SpecialType.Class or SpecialType.Array or SpecialType.Span or SpecialType.Struct or SpecialType.DataEnum or SpecialType.TypeParameter:
                break;
            default:
                return this;
        }

        TypeSymbol writable = Writable;
        if (view >= ViewKind.Readonly && writable.WithWritableParts(view) is var plain && plain != writable)
        {
            // What is read through it is read-only already: readonly List<readonly Item> is readonly List<Item>. The same
            // with const, but readonly List<const Item> says more.
            return plain.MakeView(view);
        }

        ref TypeSymbol? made = ref writable._reached;
        if (view != ViewKind.Reached)
        {
            made = ref view == ViewKind.Readonly ? ref writable._readonly : ref writable._const;
        }

        if (made is null)
        {
            Interlocked.CompareExchange(ref made, new TypeSymbol(writable, view), null);
        }

        return made;
    }

    /// <summary>The type that values of this one have at run time, where arrays and collections of views are of what they are views of.</summary>
    internal TypeSymbol WithoutViews => Writable.WithWritableParts(ViewKind.Const);

    /// <summary>A collection of views as one of what they are views of; any other type as it is.</summary>
    /// <param name="upTo">The strictest view that its parts lose.</param>
    private TypeSymbol WithWritableParts(ViewKind upTo) => this switch
    {
        { IsArray: true, ElementType: var element } when Loses(element!, upTo) => element!.Writable.ArrayOf,
        { IsSpan: true, ElementType: var element } when Loses(element!, upTo) => element!.Writable.SpanOf,
        { IsList: true, ListElement: var element } when Loses(element!, upTo) => element!.Writable.ListOf,
        { IsSet: true, MapKey: var key } when Loses(key!, upTo) => key!.Writable.SetOf,
        { IsMap: true, MapKey: var key, MapValue: var value } when Loses(key!, upTo) || Loses(value!, upTo) => (Loses(key!, upTo) ? key!.Writable : key!).MapOf(Loses(value!, upTo) ? value!.Writable : value!),
        _ => this,
    };

    private static bool Loses(TypeSymbol part, ViewKind upTo) => part.IsView && part.View <= upTo;

    /// <summary>
    /// The type for a variable or a type argument, which programs could name: what is reached from <c>this</c>, also
    /// inside a tuple or a new collection, is read-only.
    /// </summary>
    internal TypeSymbol Named => WithReached(ViewKind.Readonly);

    /// <summary>
    /// The type for a local of a value whose type is deduced: it keeps that it was reached from <c>this</c>, except in
    /// a collection, where others could put what was not.
    /// </summary>
    internal TypeSymbol ForLocal => !HasReached || IsView ? Settled : Special switch
    {
        SpecialType.Tuple => new TypeSymbol([.. Elements.Select(e => e.ForLocal)], [.. ElementNames]),
        SpecialType.FixedArray => ElementType!.ForLocal.FixedArrayOf(FixedLength),
        SpecialType.Nullable => Underlying!.ForLocal.Nullable,
        _ => Named,
    };

    /// <summary>The type of what a <c>readonly fn</c> returns: what it reached from <c>this</c>, as its own type.</summary>
    internal TypeSymbol Released => WithReached(ViewKind.Writable);

    private TypeSymbol WithReached(ViewKind view)
    {
        if (!HasReached)
        {
            return this;
        }

        if (View == ViewKind.Reached)
        {
            return view == ViewKind.Writable ? Writable.WithReached(view) : As(view);
        }

        return Special switch
        {
            SpecialType.Nullable => Underlying!.WithReached(view).Nullable,
            SpecialType.Array => ElementType!.WithReached(view).ArrayOf,
            SpecialType.Span => ElementType!.WithReached(view).SpanOf,
            SpecialType.FixedArray => ElementType!.WithReached(view).FixedArrayOf(FixedLength),
            SpecialType.Tuple => new TypeSymbol([.. Elements.Select(e => e.WithReached(view))], [.. ElementNames]),
            _ when IsList => ListElement!.WithReached(view).ListOf,
            _ when IsSet => MapKey!.WithReached(view).SetOf,
            _ => MapKey!.WithReached(view).MapOf(MapValue!.WithReached(view)),
        };
    }

    private bool HasReached => View switch
    {
        ViewKind.Reached => true,
        ViewKind.Readonly or ViewKind.Const => false,
        _ => Special switch
        {
            SpecialType.Nullable => Underlying!.HasReached,
            SpecialType.Array or SpecialType.Span or SpecialType.FixedArray => ElementType!.HasReached,
            SpecialType.Tuple => Elements.Any(e => e.HasReached),
            SpecialType.Class => Class!.ListElement?.HasReached == true || Class.MapKey?.HasReached == true || Class.MapValue?.HasReached == true,
            _ => false,
        },
    };

    /// <summary>
    /// Whether a value of this type is one of the other with only its views changed, for stricter ones: the same
    /// registers. A value without references is a copy, so its view can go too.
    /// </summary>
    internal bool Widens(TypeSymbol to)
    {
        if (IsSameAs(to))
        {
            return true;
        }

        if (HasReached && Named is var named && !named.IsSameAs(this))
        {
            return named.Widens(to);
        }

        switch (Special)
        {
            case SpecialType.Tuple:
                if (!to.IsTuple || Elements.Count != to.Elements.Count)
                {
                    return false;
                }

                for (int i = 0; i < Elements.Count; i++)
                {
                    if (!Elements[i].Widens(to.Elements[i]))
                    {
                        return false;
                    }
                }

                return true;
            case SpecialType.FixedArray:
                return to.IsFixedArray && FixedLength == to.FixedLength && ElementType!.Widens(to.ElementType!);
            case SpecialType.Nullable when to.IsNullable:
                return Underlying!.Widens(to.Underlying!);
            default:
                return CanLendTo(to) && (to.IsView ? Writable.MakeView(to.View).IsSameAs(to) : Writable.IsSameAs(to));
        }
    }

    /// <summary>The type parameter that this type is; null for other types.</summary>
    public TypeParameterSymbol? Parameter { get; }

    /// <summary>A type parameter in the code that all reference arguments share.</summary>
    public bool IsShared { get; }

    /// <summary>What a function type takes and gives; null for other types.</summary>
    public FunctionSignature? Signature { get; }

    /// <summary>A function type of any sort: they all have the same representation.</summary>
    public bool IsFunction => Special == SpecialType.Function;

    public bool IsEvent => Signature is { Sort: FunctionSort.Event };

    /// <summary>The signature of a function type as a function without a body, for binding the calls of its values.</summary>
    internal FunctionSymbol Invoker => field ??= MakeInvoker();

    private FunctionSymbol MakeInvoker()
    {
        var invoker = new FunctionSymbol(Name, null!, default, null, isPublic: true)
        {
            FunctionKind = FunctionKind.Value,
            ReturnType = Signature!.Result,
            IsCoroutine = Signature.Sort == FunctionSort.Coroutine,
        };
        invoker.Parameters = Signature.Handler is { } handler
            ? [new ParameterSymbol("handler", null!, default, handler, 0), new ParameterSymbol("leaves", null!, default, Bool, 1)]
            : [.. Signature.Parameters.Select((p, i) => new ParameterSymbol($"#{i + 1}", null!, default, p, i, Signature.Kinds[i]))];

        // What it calls is not known, so it may write any reference.
        invoker.WritesReferences = true;
        return invoker;
    }

    /// <summary>A function value or a nullable one: the same two registers, null when the descriptor is 0.</summary>
    public bool IsFunctionValue => NonNull.Special == SpecialType.Function;

    public bool IsString => Special == SpecialType.String;

    public SpecialType Special { get; }

    /// <summary>The struct, for a struct type; the enum, for an enum type.</summary>
    public StructSymbol? Struct { get; }

    /// <summary>The class, for a class type: a reference to one of its objects.</summary>
    public StructSymbol? Class { get; }

    /// <summary>The type that <c>T?</c> holds when it is not null.</summary>
    public TypeSymbol? Underlying { get; }

    /// <summary><c>T?</c> of this type, made once. A nullable type is its own nullable.</summary>
    public TypeSymbol Nullable => Special is SpecialType.Nullable or SpecialType.Null or SpecialType.Error ? this : field ??= new TypeSymbol(this);

    /// <summary><c>T[]</c> of this type, made once.</summary>
    public TypeSymbol ArrayOf => Special == SpecialType.Error ? this : field ??= new TypeSymbol(this, SpecialType.Array);

    private TypeSymbol? _span;

    /// <summary><c>Span&lt;T&gt;</c> of this type, made once, also when two compilations ask at the same time.</summary>
    public TypeSymbol SpanOf
    {
        get
        {
            if (Special == SpecialType.Error)
            {
                return this;
            }

            if (_span is null)
            {
                Interlocked.CompareExchange(ref _span, new TypeSymbol(this, SpecialType.Span), null);
            }

            return _span;
        }
    }

    public bool IsSpan => Special == SpecialType.Span;

    private Dictionary<int, TypeSymbol>? _fixed;

    /// <summary><c>T[N]</c> of this type, made once for each length.</summary>
    public TypeSymbol FixedArrayOf(int length)
    {
        if (IsError)
        {
            return this;
        }

        if (_fixed is null)
        {
            Interlocked.CompareExchange(ref _fixed, [], null);
        }

        lock (_fixed)
        {
            if (!_fixed.TryGetValue(length, out TypeSymbol? type))
            {
                type = new TypeSymbol(this, length);
                _fixed.Add(length, type);
            }

            return type;
        }
    }

    public bool IsFixedArray => Special == SpecialType.FixedArray;

    /// <summary>The number of elements of a <c>T[N]</c>; 0 for other types.</summary>
    public int FixedLength { get; }

    /// <summary>A type that can only be a local, a parameter or a result: a span or a <c>stack struct</c>.</summary>
    public bool IsStackOnly => Special == SpecialType.Span || Struct is { IsStack: true };

    private TypeSymbol? _list;

    /// <summary><c>List&lt;T&gt;</c> of this type, made once, also when two compilations ask at the same time.</summary>
    public TypeSymbol ListOf
    {
        get
        {
            if (Special == SpecialType.Error)
            {
                return this;
            }

            if (_list is null)
            {
                Interlocked.CompareExchange(ref _list, StructSymbol.MakeList(this).Type, null);
            }

            return _list;
        }
    }

    private TypeSymbol? _generator;

    /// <summary><c>Generator&lt;T&gt;</c> of this type, made once.</summary>
    public TypeSymbol GeneratorOf
    {
        get
        {
            if (Special == SpecialType.Error)
            {
                return this;
            }

            if (_generator is null)
            {
                Interlocked.CompareExchange(ref _generator, StructSymbol.MakeGenerator(this).Type, null);
            }

            return _generator;
        }
    }

    /// <summary><c>Generator&lt;T&gt;</c>: a class of the compiler.</summary>
    public bool IsGenerator => Class?.GeneratorElement is not null;

    /// <summary>The type of the values that a generator gives. They are not part of it, so those of a <c>readonly</c> one are not read-only.</summary>
    public TypeSymbol? GeneratorElement => Class?.GeneratorElement;

    private TypeSymbol? _coroutine;

    /// <summary><c>Coroutine&lt;R&gt;</c> of this type, made once.</summary>
    public TypeSymbol CoroutineOf
    {
        get
        {
            if (Special == SpecialType.Error)
            {
                return this;
            }

            if (_coroutine is null)
            {
                Interlocked.CompareExchange(ref _coroutine, StructSymbol.MakeCoroutine(this).Type, null);
            }

            return _coroutine;
        }
    }

    /// <summary><c>Coroutine&lt;R&gt;</c>: a class of the compiler.</summary>
    public bool IsCoroutine => Class?.CoroutineResult is not null;

    /// <summary>What a coroutine gives when it ends, or void.</summary>
    public TypeSymbol? CoroutineResult => Class?.CoroutineResult;

    private TypeSymbol? _set;
    private Dictionary<TypeSymbol, TypeSymbol>? _maps;

    /// <summary><c>Set&lt;T&gt;</c> of this type, made once.</summary>
    public TypeSymbol SetOf
    {
        get
        {
            if (Special == SpecialType.Error)
            {
                return this;
            }

            if (_set is null)
            {
                Interlocked.CompareExchange(ref _set, StructSymbol.MakeMap(this, null).Type, null);
            }

            return _set;
        }
    }

    /// <summary><c>Map&lt;K, V&gt;</c> with this type as the key, made once for each value type.</summary>
    public TypeSymbol MapOf(TypeSymbol value)
    {
        if (IsError || value.IsError)
        {
            return Error;
        }

        if (_maps is null)
        {
            Interlocked.CompareExchange(ref _maps, [], null);
        }

        lock (_maps)
        {
            if (!_maps.TryGetValue(value, out TypeSymbol? map))
            {
                map = StructSymbol.MakeMap(this, value).Type;
                _maps.Add(value, map);
            }

            return map;
        }
    }

    /// <summary><c>Map&lt;K, V&gt;</c>: a class of the compiler.</summary>
    public bool IsMap => Class is { MapKey: not null, MapValue: not null };

    /// <summary><c>Set&lt;T&gt;</c>: a class of the compiler.</summary>
    public bool IsSet => Class is { IsSet: true };

    /// <summary>The type of the keys of a map, or of the elements of a set.</summary>
    public TypeSymbol? MapKey => IsView ? Class?.MapKey?.As(View) : Class?.MapKey;

    /// <summary>The type of the values of a map.</summary>
    public TypeSymbol? MapValue => IsView ? Class?.MapValue?.As(View) : Class?.MapValue;

    /// <summary><c>List&lt;T&gt;</c>: a class of the compiler.</summary>
    public bool IsList => Class?.ListElement is not null;

    /// <summary>The type of the items of a list.</summary>
    public TypeSymbol? ListElement => IsView ? Class?.ListElement?.As(View) : Class?.ListElement;

    /// <summary>The type of the elements of an array.</summary>
    public TypeSymbol? ElementType { get => _writable is { } writable ? writable.ElementType?.As(View) : field; }

    public bool IsArray => Special == SpecialType.Array;

    /// <summary>The type without its <c>?</c>.</summary>
    public TypeSymbol NonNull => Underlying ?? this;

    public bool IsNullable => Special == SpecialType.Nullable;

    /// <summary>
    /// <c>T?</c> of a value type: a presence flag, a <c>bool</c>, then the value, flattened like a tuple of the
    /// two. The flag is 0 for null.
    /// </summary>
    public bool IsValueNullable => Special == SpecialType.Nullable && !Underlying!.IsReference && !Underlying.IsFunction;

    /// <summary><c>(fn() -&gt; R)?</c>: a function value without a flag, whose descriptor is 0 for null.</summary>
    public bool IsNullableFunction => Special == SpecialType.Nullable && Underlying!.IsFunction;

    public bool IsClass => Special == SpecialType.Class;

    /// <summary><c>any</c>, or a view of it.</summary>
    public bool IsAny => Class is { IsAny: true };

    /// <summary>Whether <c>any</c> holds its values in an object made for them: a value that can leave the stack, and is neither null nor a type parameter.</summary>
    internal bool IsHeldInBox => HasValue && !IsNullable && !IsReference && Parameter is null && !IsStackOnly && Special is not (SpecialType.Pointer or SpecialType.FunctionPointer);

    /// <summary>A pointer to an object: a class, its nullable form, or <c>null</c>. One register, counted.</summary>
    public bool IsReference => Special switch
    {
        SpecialType.Class or SpecialType.Array or SpecialType.String or SpecialType.Null or SpecialType.Environment => true,
        SpecialType.Nullable => Underlying!.IsReference,
        SpecialType.TypeParameter => IsShared || Parameter!.IsObject,
        _ => false,
    };

    /// <summary>The types of the elements of a tuple; empty for other types.</summary>
    public IReadOnlyList<TypeSymbol> Elements { get; } = [];

    /// <summary>The names of the elements of a tuple, null where there is none.</summary>
    public IReadOnlyList<string?> ElementNames { get; } = [];

    public bool IsStruct => Special == SpecialType.Struct;

    public bool IsTuple => Special == SpecialType.Tuple;

    public bool IsEnum => Special is SpecialType.Enum or SpecialType.DataEnum;

    /// <summary>An enum without data, held as its integer.</summary>
    public bool IsSimpleEnum => Special == SpecialType.Enum;

    public bool IsDataEnum => Special == SpecialType.DataEnum;

    /// <summary>The type the VM sees: the integer of an enum without data, otherwise the type itself.</summary>
    public TypeSymbol Scalar => Special == SpecialType.Enum ? Struct!.EnumBase : this;

    /// <summary>A struct or a tuple: a value made of several registers, flattened.</summary>
    public bool IsAggregate => Special is >= SpecialType.Struct and <= SpecialType.Function || IsValueNullable || IsNullableFunction;

    /// <summary>
    /// A reference, or a value with a reference among its leaves: its registers own counts, and copying,
    /// storing or dropping it counts them.
    /// </summary>
    public bool HasReferences => IsReference || (IsAggregate && Leaves.Count > 0 && _hasReferences);

    private bool _hasReferences;

    /// <summary>The name used in messages: <c>int</c> and <c>float</c>, never <c>i32</c> and <c>f32</c>.</summary>
    public string Name => _writable is not null ? (View == ViewKind.Const ? "const " : "readonly ") + _writable.Name : Special switch
    {
        SpecialType.Error => "?",
        SpecialType.I32 => "int",
        SpecialType.F32 => "float",
        SpecialType.Struct or SpecialType.Enum or SpecialType.DataEnum => Struct!.Name,
        SpecialType.Class => Class!.Name,
        SpecialType.TypeParameter => Parameter!.Name,
        SpecialType.Nullable when Underlying!.IsFunction => "(" + Underlying.Name + ")?",
        SpecialType.Nullable => Underlying!.Name + "?",
        SpecialType.Array => ElementName + "[]",
        SpecialType.Span => "Span<" + ElementType!.Name + ">",
        SpecialType.FixedArray => ElementName + "[" + FixedLength.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]",
        SpecialType.Pointer => "ptr",
        SpecialType.Tuple => "(" + string.Join(", ", Elements.Select((e, i) => ElementNames[i] is { } n ? $"{n}: {e.Name}" : e.Name)) + ")",
        SpecialType.Function when Signature!.Names is { } names => "event(" + string.Join(", ", Signature.Parameters.Select((p, i) => names[i] is { } n ? $"{n}: {p.Name}" : p.Name)) + ")",
        SpecialType.Function => (Signature!.Sort == FunctionSort.Coroutine ? "co fn(" : "fn(") + string.Join(", ", Signature!.Parameters.Select((p, i) => Signature.Kinds[i] == RefKind.None ? p.Name : $"{Signature.Kinds[i].ToString().ToLowerInvariant()} {p.Name}")) + ")"
            + (Signature.Result.IsVoid ? "" : " -> " + Signature.Result.Name),
        SpecialType.FunctionPointer => "fn",
        SpecialType.Environment => "environment",
        _ => Special.ToString().ToLowerInvariant(),
    };

    private string ElementName => ElementType!.IsView ? "(" + ElementType.Name + ")" : ElementType.Name;

    /// <summary>The same type, or tuples whose elements are the same types in order, whatever their names.</summary>
    public bool IsSameAs(TypeSymbol other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (IsFunction && other.IsFunction)
        {
            return Signature!.IsSameAs(other.Signature!);
        }

        if (IsNullableFunction && other.IsNullableFunction)
        {
            return Underlying!.IsSameAs(other.Underlying!);
        }

        if (!IsTuple || !other.IsTuple || Elements.Count != other.Elements.Count)
        {
            return false;
        }

        for (int i = 0; i < Elements.Count; i++)
        {
            if (!Elements[i].IsSameAs(other.Elements[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The parts of a struct or a tuple, in order, with where each one starts; empty for a scalar. A struct's
    /// fields must have their types first.
    /// </summary>
    public IReadOnlyList<Member> Members
    {
        get
        {
            if (_members is null)
            {
                ComputeLayout();
            }

            return _members!;
        }
    }

    /// <summary>The scalars of the value in order: one for a scalar, one per flattened register for an aggregate.</summary>
    public IReadOnlyList<Leaf> Leaves
    {
        get
        {
            if (_leaves is null)
            {
                ComputeLayout();
            }

            return _leaves!;
        }
    }

    /// <summary>Registers the value takes: one for a scalar, the sum of its parts for an aggregate.</summary>
    public int Slots => IsAggregate ? Leaves.Count : HasValue ? 1 : 0;

    /// <summary>For a fixed array, the registers its elements take, at least one each: also for one that is too large.</summary>
    internal long FixedSlots => (long)FixedLength * Math.Max(1, ElementType!.Slots);

    /// <summary>For a fixed array: whether it has more elements than allowed, an error already reported, and so no members.</summary>
    internal bool IsTooLarge => FixedSlots > Binding.Binder.MaxFixedSlots;

    /// <summary>The alignment in memory: that of its largest part, or its size for a scalar.</summary>
    public int Alignment
    {
        get
        {
            if (_size < 0)
            {
                ComputeLayout();
            }

            return _alignment;
        }
    }

    /// <summary>
    /// The packed layout of the VM: parts in order, each aligned to its own alignment, the whole rounded up
    /// to the largest. The same rule as <c>ModuleBuilder.Layout</c>.
    /// </summary>
    private void ComputeLayout()
    {
        if (_writable is { } same)
        {
            _size = same.Size;
            _alignment = same.Alignment;
            _members = [.. same.Members];
            _leaves = [.. same.Leaves];
            _hasReferences = same.HasReferences;
            return;
        }

        if (!IsAggregate)
        {
            int scalar = HasValue ? ScalarSize : 0;
            _size = scalar;
            _alignment = Math.Max(scalar, 1);
            _members = [];
            _leaves = HasValue ? [new Leaf(0, 0, Scalar)] : [];
            return;
        }

        IEnumerable<TypeSymbol> parts = Special switch
        {
            SpecialType.Struct => Struct!.Fields.Select(f => f.Type),
            SpecialType.DataEnum => Struct!.EnumParts.Select(p => p.Type),
            SpecialType.Nullable when Underlying!.IsFunction => [FunctionPointer, Environment],
            SpecialType.Nullable => [Bool, Underlying!],
            SpecialType.Function => [FunctionPointer, Environment],
            SpecialType.Span => [Pointer, I32],
            // One that is too large is an error: a list of its parts could take all the memory.
            SpecialType.FixedArray => IsTooLarge ? [] : Enumerable.Repeat(ElementType!, FixedLength),
            _ => Elements,
        };
        var members = new List<Member>();
        var leaves = new List<Leaf>();
        int offset = 0, alignment = 1;
        if (Special == SpecialType.Struct && Struct!.Parent is { } parent)
        {
            // The data of a class starts with that of its parent, whole, so its fields keep their offsets.
            TypeSymbol inherited = parent.Body;
            members.AddRange(inherited.Members);
            leaves.AddRange(inherited.Leaves);
            offset = inherited.Size;
            alignment = inherited.Alignment;
        }
        foreach (TypeSymbol part in parts)
        {
            if (!part.HasValue)
            {
                // An error already reported: the part takes no space.
                members.Add(new Member(part, leaves.Count, offset));
                continue;
            }

            offset = (offset + part.Alignment - 1) / part.Alignment * part.Alignment;
            members.Add(new Member(part, leaves.Count, offset));
            foreach (Leaf leaf in part.Leaves)
            {
                leaves.Add(new Leaf(members[^1].Slot + leaf.Slot, offset + leaf.Offset, leaf.Type));
            }

            offset += part.Size;
            alignment = Math.Max(alignment, part.Alignment);
        }

        _members = [.. members];
        _leaves = [.. leaves];
        _hasReferences = leaves.Exists(l => l.Type.IsReference);
        _alignment = alignment;
        _size = (offset + alignment - 1) / alignment * alignment;
    }

    /// <summary>The name of a part of an aggregate, for messages and the module file.</summary>
    public string PartName(int index) =>
        Struct is { } structure ? structure.PartName(index)
        : IsValueNullable ? (index == 0 ? "hasValue" : "value")
        : IsFunctionValue ? (index == 0 ? "function" : "environment")
        : IsSpan ? (index == 0 ? "first" : "length")
        : IsFixedArray ? index.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : ElementNames[index] ?? index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public bool IsError => Special == SpecialType.Error;

    public bool IsVoid => Special == SpecialType.Void;

    public bool IsInteger => Special is >= SpecialType.I8 and <= SpecialType.U64;

    public bool IsSigned => Special is >= SpecialType.I8 and <= SpecialType.I64;

    public bool IsUnsigned => Special is >= SpecialType.U8 and <= SpecialType.U64;

    public bool IsFloat => Special is SpecialType.F32 or SpecialType.F64;

    public bool IsNumeric => IsInteger || IsFloat;

    /// <summary>Whether the type has a value that a register can hold: not void, never or an error.</summary>
    public bool HasValue => Special >= SpecialType.Bool;

    /// <summary>Bits of an integer or floating-point type; 32 for bool and char, which use the 32-bit opcodes.</summary>
    public int Bits => Special switch
    {
        SpecialType.Enum => Struct!.EnumBase.Bits,
        SpecialType.I8 or SpecialType.U8 => 8,
        SpecialType.I16 or SpecialType.U16 => 16,
        SpecialType.I64 or SpecialType.U64 or SpecialType.F64 or SpecialType.Null or SpecialType.String or SpecialType.Class or SpecialType.Array or SpecialType.Nullable or SpecialType.Pointer
            or SpecialType.FunctionPointer or SpecialType.Environment or SpecialType.TypeParameter => 64,
        _ => 32,
    };

    /// <summary>Whether the VM works on it with the 64-bit opcodes.</summary>
    public bool Is64 => Bits == 64;

    /// <summary>An integer of 8 or 16 bits, kept as a valid 32-bit value and wrapped after operations.</summary>
    public bool IsSmallInteger => IsInteger && Bits < 32;

    public long MinValue => Special switch
    {
        SpecialType.I8 => sbyte.MinValue,
        SpecialType.I16 => short.MinValue,
        SpecialType.I32 => int.MinValue,
        SpecialType.I64 => long.MinValue,
        _ => 0,
    };

    public ulong MaxValue => Special switch
    {
        SpecialType.I8 => (ulong)sbyte.MaxValue,
        SpecialType.I16 => (ulong)short.MaxValue,
        SpecialType.I32 => int.MaxValue,
        SpecialType.I64 => long.MaxValue,
        SpecialType.U8 => byte.MaxValue,
        SpecialType.U16 => ushort.MaxValue,
        SpecialType.U32 => uint.MaxValue,
        SpecialType.U64 => ulong.MaxValue,
        _ => 0,
    };

    /// <summary>The name of the type in a signature of the module file.</summary>
    public string SignatureName => Special switch
    {
        SpecialType.Enum => Struct!.EnumBase.SignatureName,
        SpecialType.Bool => "bool",
        SpecialType.Char => "char",
        SpecialType.Pointer => "ptr",
        SpecialType.FunctionPointer => "fn",
        _ when IsReference => "ref",
        _ => Special.ToString().ToLowerInvariant(),
    };

    /// <summary>How a global or field of this type is stored.</summary>
    public FieldKind FieldKind => Special switch
    {
        SpecialType.Struct or SpecialType.Tuple or SpecialType.DataEnum or SpecialType.FixedArray or SpecialType.Span or SpecialType.Function => FieldKind.Struct,
        SpecialType.Nullable when IsNullableFunction => FieldKind.Struct,
        SpecialType.FunctionPointer => FieldKind.Function,
        // A borrowed pointer counts nothing: in memory it is 64 bits.
        SpecialType.Pointer => FieldKind.U64,
        SpecialType.Nullable when IsValueNullable => FieldKind.Struct,
        SpecialType.Enum => Struct!.EnumBase.FieldKind,
        SpecialType.Bool => FieldKind.Bool,
        SpecialType.Char => FieldKind.Char,
        SpecialType.I8 => FieldKind.I8,
        SpecialType.I16 => FieldKind.I16,
        SpecialType.I32 => FieldKind.I32,
        SpecialType.I64 => FieldKind.I64,
        SpecialType.U8 => FieldKind.U8,
        SpecialType.U16 => FieldKind.U16,
        SpecialType.U32 => FieldKind.U32,
        SpecialType.U64 => FieldKind.U64,
        SpecialType.F32 => FieldKind.F32,
        SpecialType.F64 => FieldKind.F64,
        _ when IsReference => FieldKind.Ref,
        _ => throw new InvalidOperationException($"{Name} has no storage."),
    };

    /// <summary>Bytes in memory, packed.</summary>
    public int Size
    {
        get
        {
            if (!IsAggregate)
            {
                return ScalarSize;
            }

            if (_size < 0)
            {
                ComputeLayout();
            }

            return _size;
        }
    }

    private int ScalarSize => Special switch
    {
        SpecialType.Enum => Struct!.EnumBase.ScalarSize,
        SpecialType.Bool or SpecialType.I8 or SpecialType.U8 => 1,
        SpecialType.I16 or SpecialType.U16 => 2,
        _ => Bits / 8,
    };

    /// <summary>A predefined type by its name, such as <c>int</c> or <c>u8</c>, or null.</summary>
    public static TypeSymbol? FromName(ReadOnlySpan<char> name) =>
        s_byName.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out TypeSymbol? type) ? type : null;

    /// <summary>Whether every value of this integer type is also a value of <paramref name="other"/>.</summary>
    public bool FitsIn(TypeSymbol other) => IsInteger && other.IsInteger
        && (IsSigned == other.IsSigned ? Bits <= other.Bits : IsUnsigned && Bits < other.Bits);

    public override string ToString() => Name;
}
