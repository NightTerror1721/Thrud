using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Symbols;

/// <summary>A type parameter of a generic function or type, with what its constraints say about it.</summary>
public sealed class TypeParameterSymbol : Symbol
{
    private readonly SourceText _source;

    internal TypeParameterSymbol(string name, SourceText source, TextSpan location, int ordinal)
        : base(name, source, location)
    {
        _source = source;
        Ordinal = ordinal;
        Type = new TypeSymbol(this, isShared: false);
    }

    public override SymbolKind Kind => SymbolKind.TypeParameter;

    /// <summary>Its position among the type parameters of its type, or of its function, which come after those of the type around.</summary>
    public int Ordinal { get; }

    /// <summary>The type it is inside the generic definition, which is checked once with it.</summary>
    public TypeSymbol Type { get; }

    /// <summary>
    /// The type it is in the code that all reference arguments share: a reference of which only the constraints
    /// are known.
    /// </summary>
    public TypeSymbol SharedType => field ??= new TypeSymbol(this, isShared: true);

    /// <summary><c>in T</c> or <c>out T</c>, of a type.</summary>
    public Variance Variance { get; internal init; }

    /// <summary><c>T: class</c>.</summary>
    public bool IsClass { get; internal set; }

    /// <summary><c>T: struct</c>: a value type that is not nullable.</summary>
    public bool IsStruct { get; internal set; }

    /// <summary><c>T: enum</c>: an enum without data.</summary>
    public bool IsEnum { get; internal set; }

    /// <summary><c>T: constructor()</c>: <c>T()</c> makes one.</summary>
    public bool HasConstructor { get; internal set; }

    /// <summary>The class of <c>T: BaseClass</c>.</summary>
    public StructSymbol? Base { get; internal set; }

    /// <summary>The interfaces its arguments implement.</summary>
    public List<StructSymbol> Interfaces { get; } = [];

    /// <summary>
    /// For one of a generic class: whether the type of its objects keeps the argument, because some code reads it from
    /// the object.
    /// </summary>
    internal bool IsStored { get; set; }

    /// <summary>Whether a constraint is a class or an interface.</summary>
    internal bool HasType => Base is not null || Interfaces.Count > 0;

    /// <summary>Whether a constraint names a type parameter, as <c>T: Comparable&lt;T&gt;</c> does.</summary>
    internal bool HasOpenConstraint => Base?.Type.HasParameter() == true || Interfaces.Exists(i => i.Type.HasParameter());

    /// <summary>
    /// The view of its constraints, the same in all: with <c>T: readonly I</c> or <c>T: const I</c> a <c>T</c> is only
    /// read, and with the second no one else can change it either.
    /// </summary>
    public ViewKind View { get; internal set; }

    /// <summary>Whether every argument it accepts is an object of a class.</summary>
    public bool IsObject => IsClass || Base is not null;

    /// <summary>Whether an argument can be a nullable type: no constraint excludes it.</summary>
    internal bool MayBeNull => !IsClass && !IsStruct && !IsEnum && Base is null && Interfaces.Count == 0;

    /// <summary>Whether every argument it accepts is of the class or implements the interface.</summary>
    public bool IsSubtypeOf(StructSymbol other) => (other.IsAny && !MayBeNull) || Base?.IsSubtypeOf(other) == true || Interfaces.Exists(i => i.IsSubtypeOf(other));

    /// <summary>The constraint that gives a member of this name; null when none does.</summary>
    public StructSymbol? OwnerOf(string member) =>
        Base is { } parent && parent.Lookup(member).Count > 0 ? parent : Interfaces.Find(i => i.Lookup(member).Count > 0);

    /// <summary>
    /// <c>T()</c> inside the definition: a function that gives a <c>T</c>. An instance calls the constructor of
    /// its argument instead.
    /// </summary>
    internal FunctionSymbol Creator => field ??= new FunctionSymbol(Name, _source, Location, null, isPublic: false) { FunctionKind = FunctionKind.Static, ReturnType = Type };
}

/// <summary>What only a generic function has: a definition, or one with its type arguments.</summary>
internal sealed class GenericFunction
{
    /// <summary>The function as declared, with its type parameters.</summary>
    public required FunctionSymbol Definition { get; set; }

    /// <summary>The type of each parameter, those of the type around first: its own type in the definition.</summary>
    public required TypeSymbol[] Arguments { get; init; }

    /// <summary>How many of the parameters are those of the type around.</summary>
    public int OwnStart { get; init; }

    /// <summary>Whether it has type parameters of its own.</summary>
    public bool TakesTypes => Arguments.Length > OwnStart;

    /// <summary>Its own type parameters have no arguments yet: a call deduces them.</summary>
    public bool IsOpen { get; init; }

    /// <summary>For a function declared in a generic type: its place among those of the type; -1 for others.</summary>
    public int Member { get; init; } = -1;

    /// <summary>The arguments of the type around come from the object: a method or a constructor of a class.</summary>
    public bool ReadsFromObject => OwnStart > 0 && Definition is { Owner: { IsClass: true, IsInterface: false, IsExtension: false } } and ({ FunctionKind: FunctionKind.Method } or { IsClassConstructor: true });

    /// <summary>What the module knows of the definition, shared by all its instances.</summary>
    public required GenericDefinition Shared { get; init; }

    /// <summary>
    /// The function whose code a call runs: itself, or the one that all reference arguments share. Null until the
    /// definitions of the module are checked, and for one that only another definition names.
    /// </summary>
    public FunctionSymbol? Code { get; set; }

    /// <summary>The type parameters that the code takes as handles; read once the definitions are checked.</summary>
    public TypeParameterSymbol[] Handles => field ??=
        [.. Shared.Parameters.Where(p => Shared.NeedsHandle[p.Ordinal] && Arguments[p.Ordinal] == p.SharedType && !(p.Ordinal < OwnStart && ReadsFromObject))];

    /// <summary>
    /// A function named as a value, which has no caller to give it type handles: it shares code only when that
    /// code needs none.
    /// </summary>
    public bool IsValue { get; init; }

    /// <summary>Where it was first asked for, to report an error that only these arguments give.</summary>
    public Place? RequestedBy { get; set; }

    /// <summary>With several scripts, the module that has the code: each other one that uses it has a copy, see <see cref="ModuleSymbol.Claim"/>.</summary>
    public ModuleSymbol? Home { get; set; }

    /// <summary>The same for the copy of the function in another module, which has its own code.</summary>
    public GenericFunction Copy(ModuleSymbol home)
    {
        var copy = (GenericFunction)MemberwiseClone();
        copy.Code = null;
        copy.RequestedBy = null;
        copy.Home = home;
        return copy;
    }
}

/// <summary>A place in the code of a module.</summary>
internal sealed record Place(SyntaxNode Syntax, SourceText Source);

/// <summary>A generic definition: its parameters, and what checking its body found, which its instances follow.</summary>
internal sealed class GenericDefinition(TypeParameterSymbol[] parameters)
{
    public TypeParameterSymbol[] Parameters { get; } = parameters;

    /// <summary>
    /// The code needs the actual type in a way that a type handle does not serve, such as <c>T()</c>: each class
    /// gets a copy of its own.
    /// </summary>
    public bool IsExact { get; set; }

    /// <summary>The parameters whose type the shared code takes as a handle, for <c>x is T</c>.</summary>
    public bool[] NeedsHandle { get; } = new bool[parameters.Length];

    /// <summary>Its body has errors, already reported: no instance is made.</summary>
    public bool HasErrors { get; set; }

    /// <summary>Its body is checked.</summary>
    public bool IsChecked { get; set; }

    /// <summary>
    /// The function each call and each function value in the body chose. An instance does not choose again: with
    /// the actual types another overload could fit better.
    /// </summary>
    public Dictionary<(SyntaxNode, string), FunctionSymbol> Choices => field ??= [];

    /// <summary>
    /// The interface through which a member of a <c>T</c> is reached, by the syntax of the value and the name of the
    /// member. An instance for a struct reaches the same member, whatever others the struct has.
    /// </summary>
    public Dictionary<(SyntaxNode, string), StructSymbol> Contracts => field ??= [];

    /// <summary>The types that locals without a written one take from their values, for those that name a parameter.</summary>
    public Dictionary<SyntaxNode, TypeSymbol> LocalTypes => field ??= [];

    /// <summary>The generic functions that the body uses.</summary>
    public List<GenericUse> Uses => field ??= [];

    /// <summary>The functions made from it, by their arguments.</summary>
    public Dictionary<GenericKey, FunctionSymbol> Instances => field ??= [];
}

/// <param name="NoHandles">Used as a value or inside a lambda, where the type handles of the function around are out of reach.</param>
/// <param name="IsDispatched">Called through the vtable of the object: which code runs does not depend on the caller.</param>
/// <param name="Constructs">A constructor of a class called for a new object, not by <c>super(…)</c> or <c>this(…)</c>.</param>
internal readonly record struct GenericUse(FunctionSymbol Function, SyntaxNode Syntax, bool NoHandles, bool IsDispatched = false, bool Constructs = false);

/// <summary>The parts of a generic type with its arguments, each filled when something first reads it.</summary>
[Flags]
internal enum TypeParts
{
    /// <summary>Its members, still without their types.</summary>
    Members = 1,

    /// <summary>Its parent and its interfaces.</summary>
    Bases = 2,

    /// <summary>The types of its fields, properties, events, static fields and cases.</summary>
    Fields = 4,

    /// <summary>The vtable, the slots and what implements each interface.</summary>
    Virtuals = 8,

    /// <summary>The constructor of a struct without a written one, with the initial values of its fields.</summary>
    AutomaticConstructor = 16,
}

/// <summary>What makes the instances of the generic types of a module and fills them: its binder.</summary>
internal abstract class TypeCompleter
{
    public abstract StructSymbol Instantiate(StructSymbol definition, TypeSymbol[] arguments);

    public abstract void Complete(StructSymbol type, TypeParts part);

    public abstract void CompleteMember(FunctionSymbol function);

    public abstract void CompleteInitializer(FieldSymbol field);
}

/// <summary>
/// What only a generic type has: a definition, or one with its type arguments, which declares again the members of
/// the definition from its syntax, with the actual types.
/// </summary>
internal sealed class GenericType
{
    public required StructSymbol Definition { get; set; }

    /// <summary>The type of each parameter: its own type in the definition.</summary>
    public required TypeSymbol[] Arguments { get; init; }

    public required TypeParameterSymbol[] Parameters { get; init; }

    /// <summary>What makes and fills its instances.</summary>
    public required TypeCompleter Maker { get; init; }

    /// <summary>
    /// A function that is none: what the code outside functions is bound in, such as the initial values of the
    /// fields, with the parameters of the type.
    /// </summary>
    public required FunctionSymbol Context { get; init; }

    /// <summary>The same for its static fields, whose values no constructor needs.</summary>
    public required FunctionSymbol StaticContext { get; init; }

    /// <summary>Whether an argument is or has a type parameter.</summary>
    public bool HasParameter { get; init; }

    /// <summary>Whether a parameter is <c>in T</c> or <c>out T</c>.</summary>
    public bool HasVariance
    {
        get
        {
            foreach (TypeParameterSymbol parameter in Parameters)
            {
                if (parameter.Variance != Variance.None)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>In a definition: the types made from it, by their arguments.</summary>
    public Dictionary<GenericKey, StructSymbol> Instances => field ??= [];

    /// <summary>The functions declared in it, in order: one of an instance is at the place of the one it comes from.</summary>
    public List<FunctionSymbol> Functions => field ??= [];

    /// <summary>Its static fields, and the storage of its static properties and events, in order.</summary>
    public List<GlobalSymbol> Globals => field ??= [];

    public List<EventSymbol> Events => field ??= [];

    /// <summary>In a definition that reached itself through its bases: it has none, and neither do its instances.</summary>
    public bool HasNoBases { get; set; }

    /// <summary>In a definition: its initial values are bound, or being bound.</summary>
    public bool HasInitializers { get; set; }

    /// <summary>A class of which the program makes objects, or a parent of one: its virtual methods are emitted. With several scripts, see <see cref="ModuleSymbol.IsLive"/>.</summary>
    public bool IsLive { get; set; }

    /// <summary>Its static fields and its static constructor are in the initializer of the module. With several scripts, each module knows its own.</summary>
    public bool HasStatics { get; set; }

    /// <summary>Where it was first named, to report an error that only these arguments give.</summary>
    public Place? RequestedBy { get; set; }
}

/// <summary>The type arguments of an instance, compared by identity: types are interned.</summary>
internal readonly struct GenericKey(TypeSymbol[] arguments, bool isValue) : IEquatable<GenericKey>
{
    private readonly TypeSymbol[] _arguments = arguments;
    private readonly bool _isValue = isValue;

    public bool Equals(GenericKey other) => _isValue == other._isValue && _arguments.AsSpan().SequenceEqual(other._arguments);

    public override bool Equals(object? other) => other is GenericKey key && Equals(key);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(_isValue);
        foreach (TypeSymbol argument in _arguments)
        {
            hash.Add(argument);
        }

        return hash.ToHashCode();
    }
}

/// <summary>Types with type parameters inside.</summary>
internal static class GenericTypes
{
    /// <summary>Whether the type is a type parameter or is made with one.</summary>
    public static bool HasParameter(this TypeSymbol type) => Any(type, _ => true);

    /// <summary>Whether it is made with a type parameter of a definition, not of the code that references share.</summary>
    public static bool IsOpen(this TypeSymbol type) => Any(type, p => !p.IsShared);

    /// <summary>The generic type that a declared one is, with its arguments; null for other types.</summary>
    public static GenericType? Declared(this TypeSymbol type) => (type.Struct ?? type.Class)?.Generic;

    /// <summary>Whether <paramref name="test"/> accepts a type parameter that the type is or is made with.</summary>
    public static bool Any(TypeSymbol type, Func<TypeSymbol, bool> test)
    {
        if (type.Declared() is { } declared)
        {
            // Not with a lambda: it would allocate in every call of this method.
            if (declared.HasParameter)
            {
                foreach (TypeSymbol argument in declared.Arguments)
                {
                    if (Any(argument, test))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        switch (type.Special)
        {
            case SpecialType.TypeParameter:
                return test(type);
            case SpecialType.Nullable:
                return Any(type.Underlying!, test);
            case SpecialType.Array or SpecialType.Span or SpecialType.FixedArray:
                return Any(type.ElementType!, test);
            case SpecialType.Class:
                return (type.Class!.ListElement is { } item && Any(item, test)) || (type.Class.MapKey is { } key && Any(key, test)) || (type.Class.MapValue is { } value && Any(value, test)) || (type.Class.GeneratorElement is { } given && Any(given, test)) || (type.Class.CoroutineResult is { } result && Any(result, test));
            case SpecialType.Tuple:
                foreach (TypeSymbol element in type.Elements)
                {
                    if (Any(element, test))
                    {
                        return true;
                    }
                }

                return false;
            case SpecialType.Function:
                foreach (TypeSymbol parameter in type.Signature!.Parameters)
                {
                    if (Any(parameter, test))
                    {
                        return true;
                    }
                }

                return Any(type.Signature.Result, test);
            default:
                return false;
        }
    }

    /// <summary>
    /// The type with each of the parameters replaced by its argument; null when it names one whose argument is
    /// null, not known yet.
    /// </summary>
    /// <param name="start">The first parameter to replace: those of the type around may have their arguments already.</param>
    public static TypeSymbol? Substitute(this TypeSymbol type, TypeParameterSymbol[] parameters, TypeSymbol?[] arguments, ModuleSymbol module, int start = 0)
    {
        if (!type.HasParameter())
        {
            return type;
        }

        if (type.Writable != type && !type.IsNullable)
        {
            // The fields of a struct may not have their types yet.
            return type.Writable.Substitute(parameters, arguments, module, start) is { } seen ? type.View switch { ViewKind.Readonly => seen.AsWritten, ViewKind.Const => seen.AsWrittenConst, var view => seen.As(view) } : null;
        }

        if (type.Declared() is { } declared)
        {
            return ReplaceAll(declared.Arguments) is { } replaced ? declared.Maker.Instantiate(declared.Definition, replaced).Type : null;
        }

        switch (type.Special)
        {
            case SpecialType.TypeParameter:
            {
                TypeParameterSymbol parameter = type.Parameter!;
                return parameter.Ordinal >= start && parameter.Ordinal < parameters.Length && parameters[parameter.Ordinal] == parameter ? arguments[parameter.Ordinal] : type;
            }

            case SpecialType.Nullable:
                return Replace(type.Underlying!)?.Nullable;
            case SpecialType.Array:
                return Replace(type.ElementType!)?.ArrayOf;
            case SpecialType.Span:
                return Replace(type.ElementType!)?.SpanOf;
            case SpecialType.FixedArray:
                return Replace(type.ElementType!)?.FixedArrayOf(type.FixedLength);
            case SpecialType.Class when type.IsList:
                return Replace(type.ListElement!)?.ListOf;
            case SpecialType.Class when type.IsSet:
                return Replace(type.MapKey!)?.SetOf;
            case SpecialType.Class when type.IsGenerator:
                return Replace(type.GeneratorElement!)?.GeneratorOf;
            case SpecialType.Class when type.IsCoroutine:
                return Replace(type.CoroutineResult!)?.CoroutineOf;
            case SpecialType.Class:
                return Replace(type.Class!.MapValue!) is { } value ? Replace(type.MapKey!)?.MapOf(value) : null;
            case SpecialType.Tuple:
                return ReplaceAll(type.Elements) is { } elements ? module.TupleType(elements, [.. type.ElementNames]) : null;
            default:
            {
                FunctionSignature signature = type.Signature!;
                if (signature.Names is { } names)
                {
                    return Replace(signature.Handler!) is { } handler ? module.EventType(handler, names) : null;
                }

                return ReplaceAll(signature.Parameters) is { } types && Replace(signature.Result) is { } result
                    ? module.FunctionType(types, [.. signature.Kinds], result, signature.Sort)
                    : null;
            }
        }

        TypeSymbol? Replace(TypeSymbol part) => part.Substitute(parameters, arguments, module, start);

        TypeSymbol[]? ReplaceAll(IReadOnlyList<TypeSymbol> parts)
        {
            var replaced = new TypeSymbol[parts.Count];
            for (int i = 0; i < replaced.Length; i++)
            {
                if (Replace(parts[i]) is not { } one)
                {
                    return null;
                }

                replaced[i] = one;
            }

            return replaced;
        }
    }
}
