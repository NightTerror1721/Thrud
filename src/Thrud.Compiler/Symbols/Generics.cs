using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Symbols;

/// <summary>A type parameter of a generic function, with what its constraints say about it.</summary>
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

    /// <summary>Its position among the type parameters of its function.</summary>
    public int Ordinal { get; }

    /// <summary>The type it is inside the generic definition, which is checked once with it.</summary>
    public TypeSymbol Type { get; }

    /// <summary>
    /// The type it is in the code that all reference arguments share: a reference of which only the constraints
    /// are known.
    /// </summary>
    public TypeSymbol SharedType => field ??= new TypeSymbol(this, isShared: true);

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

    /// <summary>Whether every argument it accepts is an object of a class.</summary>
    public bool IsObject => IsClass || Base is not null;

    /// <summary>Whether every argument it accepts is of the class or implements the interface.</summary>
    public bool IsSubtypeOf(StructSymbol other) => Base?.IsSubtypeOf(other) == true || Interfaces.Exists(i => i.IsSubtypeOf(other));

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

    /// <summary>The type of each parameter: its own type in the definition.</summary>
    public required TypeSymbol[] Arguments { get; init; }

    /// <summary>What the module knows of the definition, shared by all its instances.</summary>
    public required GenericDefinition Shared { get; init; }

    /// <summary>
    /// The function whose code a call runs: itself, or the one that all reference arguments share. Null until the
    /// definitions of the module are checked, and for one that only another definition names.
    /// </summary>
    public FunctionSymbol? Code { get; set; }

    /// <summary>The type parameters that the code takes as handles; read once the definitions are checked.</summary>
    public TypeParameterSymbol[] Handles => field ??= [.. Shared.Parameters.Where(p => Shared.NeedsHandle[p.Ordinal] && Arguments[p.Ordinal] == p.SharedType)];

    /// <summary>
    /// A function named as a value, which has no caller to give it type handles: it shares code only when that
    /// code needs none.
    /// </summary>
    public bool IsValue { get; init; }

    /// <summary>Where it was first asked for, to report an error that only these arguments give.</summary>
    public SyntaxNode? RequestedBy { get; set; }
}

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

    /// <summary>
    /// The function each call and each function value in the body chose. An instance does not choose again: with
    /// the actual types another overload could fit better.
    /// </summary>
    public Dictionary<(SyntaxNode, string), FunctionSymbol> Choices { get; } = [];

    /// <summary>The types that locals without a written one take from their values, for those that name a parameter.</summary>
    public Dictionary<SyntaxNode, TypeSymbol> LocalTypes { get; } = [];

    /// <summary>The generic functions that the body uses.</summary>
    public List<GenericUse> Uses { get; } = [];

    /// <summary>The functions made from it, by their arguments.</summary>
    public Dictionary<GenericKey, FunctionSymbol> Instances { get; } = [];
}

/// <param name="NoHandles">Used as a value or inside a lambda, where the type handles of the function around are out of reach.</param>
internal readonly record struct GenericUse(FunctionSymbol Function, SyntaxNode Syntax, bool NoHandles);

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

    /// <summary>Whether <paramref name="test"/> accepts a type parameter that the type is or is made with.</summary>
    public static bool Any(TypeSymbol type, Func<TypeParameterSymbol, bool> test)
    {
        switch (type.Special)
        {
            case SpecialType.TypeParameter:
                return test(type.Parameter!);
            case SpecialType.Nullable:
                return Any(type.Underlying!, test);
            case SpecialType.Array or SpecialType.Span or SpecialType.FixedArray:
                return Any(type.ElementType!, test);
            case SpecialType.Class:
                return (type.ListElement is { } item && Any(item, test)) || (type.MapKey is { } key && Any(key, test)) || (type.Class!.MapValue is { } value && Any(value, test));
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
    public static TypeSymbol? Substitute(this TypeSymbol type, TypeParameterSymbol[] parameters, TypeSymbol?[] arguments, ModuleSymbol module)
    {
        if (!type.HasParameter())
        {
            return type;
        }

        switch (type.Special)
        {
            case SpecialType.TypeParameter:
            {
                TypeParameterSymbol parameter = type.Parameter!;
                return parameter.Ordinal < parameters.Length && parameters[parameter.Ordinal] == parameter ? arguments[parameter.Ordinal] : type;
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
            case SpecialType.Class:
                return Replace(type.Class!.MapValue!) is { } value ? Replace(type.MapKey!)?.MapOf(value) : null;
            case SpecialType.Tuple:
                return ReplaceAll(type.Elements) is { } elements ? module.TupleType(elements, [.. type.ElementNames]) : null;
            default:
            {
                FunctionSignature signature = type.Signature!;
                return ReplaceAll(signature.Parameters) is { } types && Replace(signature.Result) is { } result
                    ? module.FunctionType(types, [.. signature.Kinds], result)
                    : null;
            }
        }

        TypeSymbol? Replace(TypeSymbol part) => part.Substitute(parameters, arguments, module);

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
