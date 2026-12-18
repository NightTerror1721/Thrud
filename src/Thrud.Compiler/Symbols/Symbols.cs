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
}

public sealed class GlobalSymbol(string name, SourceText source, TextSpan location, TypeSymbol type, bool isMutable, bool isPublic, VariableDeclarationSyntax declaration)
    : VariableSymbol(name, source, location, type, isMutable)
{
    public override SymbolKind Kind => SymbolKind.Global;

    public bool IsPublic { get; } = isPublic;

    public VariableDeclarationSyntax Declaration { get; } = declaration;

    /// <summary>The struct of a <c>static</c> field, or null for a global of the module.</summary>
    public StructSymbol? Owner { get; internal set; }

    /// <summary>A <c>private</c> static field: visible only inside its struct.</summary>
    public bool IsPrivate { get; internal set; }

    /// <summary>The initial value, bound once its type is known; null when there is none.</summary>
    public BoundExpression? Initializer { get; internal set; }

    /// <summary>Its byte offset in the module's global area, given by the emitter.</summary>
    public int Offset { get; internal set; } = -1;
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
}

public sealed class FunctionSymbol(string name, SourceText source, TextSpan location, DeclarationSyntax? declaration, bool isPublic)
    : Symbol(name, source, location)
{
    public override SymbolKind Kind => SymbolKind.Function;

    /// <summary>A <see cref="FunctionDeclarationSyntax"/>, a <see cref="ConstructorDeclarationSyntax"/>, or null for an automatic constructor.</summary>
    public DeclarationSyntax? Declaration { get; } = declaration;

    public FunctionKind FunctionKind { get; internal set; }

    /// <summary>The struct or enum of a method, a static function or a constructor.</summary>
    public StructSymbol? Owner { get; internal set; }

    /// <summary>The case an <see cref="FunctionKind.EnumCase"/> builds.</summary>
    public EnumCaseSymbol? Case { get; internal set; }

    /// <summary>A <c>private</c> member: visible only inside its struct.</summary>
    public bool IsPrivate { get; internal set; }

    /// <summary>
    /// <c>this</c> of a method: passed in registers before the parameters. A method that is not
    /// <c>readonly</c> also returns it after its result, and the caller stores it back.
    /// </summary>
    public ParameterSymbol? This { get; internal set; }

    /// <summary>The value a written constructor builds, as a local of its body.</summary>
    public LocalSymbol? ConstructorThis { get; internal set; }

    /// <summary>The automatic constructor of a class whose fields all start at zero or null: New is enough, without a call.</summary>
    public bool IsEmptyConstructor { get; internal set; }

    /// <summary>
    /// Whether it may store a reference to a field or a global, itself or through what it calls, which can
    /// release an object; set by the emitter, for the modules that have references.
    /// </summary>
    public bool WritesReferences { get; internal set; }

    /// <summary>A constructor of a class: it receives the new object as <c>this</c> and returns nothing.</summary>
    public bool IsClassConstructor => FunctionKind == FunctionKind.Constructor && Owner is { IsClass: true };

    /// <summary>A <c>readonly fn</c> of a struct: it cannot change <c>this</c>.</summary>
    public bool IsReadonly { get; internal set; }

    /// <summary>A method that can change <c>this</c>, and so returns it.</summary>
    public bool ChangesThis => FunctionKind == FunctionKind.Method && !IsReadonly && Owner is { IsClass: false };

    /// <summary>
    /// Whether the body has an <c>if</c> expression, a conditional or a block expression, which lowering turns
    /// into statements; without them, lowering skips the work of ordering the parts of expressions.
    /// </summary>
    internal bool HasValueBranches { get; set; }

    /// <summary>The body: the block or arrow of a function or a constructor, null for none.</summary>
    public SyntaxNode? Body => Declaration switch
    {
        FunctionDeclarationSyntax function => function.Body,
        ConstructorDeclarationSyntax constructor => constructor.Body,
        _ => null,
    };

    public bool IsPublic { get; } = isPublic;

    public IReadOnlyList<ParameterSymbol> Parameters { get; internal set; } = [];

    public TypeSymbol ReturnType { get; internal set; } = TypeSymbol.Void;

    /// <summary>The name in the module file: the plain name, or with its parameter types when overloaded.</summary>
    public string ExportName { get; internal set; } = name;

    /// <summary>Its index among the module's functions.</summary>
    public int Index { get; internal set; }

    /// <summary>The parameters as text, for messages: <c>fib(n: int) -&gt; int</c>.</summary>
    public string Display => $"{(Owner is null || FunctionKind is FunctionKind.Constructor or FunctionKind.AutomaticConstructor ? "" : Owner.Name + ".")}{Name}("
        + string.Join(", ", Parameters.Select(p => $"{(p.RefKind == RefKind.None ? "" : p.RefKind.ToString().ToLowerInvariant() + " ")}{p.Name}: {p.Type}")) + ")"
        + (ReturnType.IsVoid || FunctionKind is FunctionKind.Constructor or FunctionKind.AutomaticConstructor or FunctionKind.EnumCase ? "" : $" -> {ReturnType}");
}

/// <summary>A struct or an enum declared in the module, with its members.</summary>
public sealed class StructSymbol(string name, SourceText source, TextSpan location, DeclarationSyntax declaration, bool isPublic)
    : Symbol(name, source, location)
{
    private readonly Dictionary<string, List<Symbol>> _members = new(StringComparer.Ordinal);

    public override SymbolKind Kind => SymbolKind.Struct;

    /// <summary>A <see cref="TypeDeclarationSyntax"/>, or an <see cref="EnumDeclarationSyntax"/> for an enum.</summary>
    public DeclarationSyntax Declaration { get; } = declaration;

    public bool IsPublic { get; } = isPublic;

    /// <summary>A <c>readonly struct</c>: its fields are <c>let</c> and its methods <c>readonly</c>.</summary>
    public bool IsReadonly { get; internal set; }

    /// <summary>An enum: it has cases instead of fields. Set before its type is made.</summary>
    public bool IsEnum { get; internal set; }

    /// <summary>An enum with a case that has data: a value with the case and its data, not an integer.</summary>
    public bool HasData { get; internal set; }

    /// <summary><c>[Flags]</c>: its cases are bits that <c>|</c>, <c>&amp;</c> and <c>~</c> combine.</summary>
    public bool IsFlags { get; internal set; }

    /// <summary>The integer type of an enum without data: <c>int</c> unless written.</summary>
    public TypeSymbol EnumBase { get; internal set; } = TypeSymbol.I32;

    /// <summary>The cases of an enum, in order: their tags for an enum with data.</summary>
    public List<EnumCaseSymbol> Cases { get; } = [];

    /// <summary>
    /// The parts of an enum with data, as a struct would have fields: the tag, then the data of each case in
    /// order, apart so that no two cases share a register.
    /// </summary>
    public List<(string Name, TypeSymbol Type)> EnumParts { get; } = [];

    public TypeSymbol Type => field ??= new TypeSymbol(this, IsClass ? SpecialType.Class : !IsEnum ? SpecialType.Struct : HasData ? SpecialType.DataEnum : SpecialType.Enum);

    /// <summary>A class: its values are references to objects on the heap, which hold its fields.</summary>
    public bool IsClass { get; internal set; }

    /// <summary>
    /// The fields of a class as one value, laid out as the data of its objects; the type itself for a struct.
    /// The fields of a class are at these offsets after the object header.
    /// </summary>
    public TypeSymbol Body => IsClass ? field ??= new TypeSymbol(this, SpecialType.Struct) : Type;

    /// <summary>The name of a part, for messages and the module file: a field, or <c>Case.field</c> in an enum.</summary>
    public string PartName(int index) => IsEnum ? EnumParts[index].Name : Fields[index].Name;

    /// <summary>The instance fields, in the order of the declaration, which is their order in memory.</summary>
    public List<FieldSymbol> Fields { get; } = [];

    /// <summary>The written constructors; empty when the struct has its automatic one.</summary>
    public List<FunctionSymbol> Constructors { get; } = [];

    /// <summary>The constructor made from the fields when none is written; null until the fields have their types.</summary>
    public FunctionSymbol? AutomaticConstructor { get; internal set; }

    /// <summary>Methods, static functions and static fields.</summary>
    public List<Symbol> Members { get; } = [];

    /// <summary>Whether its fields are being given their layout: a struct that contains itself.</summary>
    internal bool IsBeingLaidOut { get; set; }

    /// <summary>The fields, methods and static members with this name.</summary>
    public IReadOnlyList<Symbol> Lookup(string name) => _members.TryGetValue(name, out List<Symbol>? found) ? found : [];

    internal void Add(Symbol symbol)
    {
        if (!_members.TryGetValue(symbol.Name, out List<Symbol>? list))
        {
            list = [];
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
public sealed class FieldSymbol(string name, SourceText source, TextSpan location, StructSymbol owner, bool isMutable, bool isPrivate, VariableDeclarationSyntax declaration)
    : Symbol(name, source, location)
{
    public override SymbolKind Kind => SymbolKind.Field;

    public StructSymbol Owner { get; } = owner;

    public VariableDeclarationSyntax Declaration { get; } = declaration;

    public TypeSymbol Type { get; internal set; } = TypeSymbol.Error;

    /// <summary><c>var</c>: it can change after construction. A <c>let</c> field is set only by a constructor.</summary>
    public bool IsMutable { get; } = isMutable;

    /// <summary>Visible only inside its struct.</summary>
    public bool IsPrivate { get; } = isPrivate;

    /// <summary>Its position among the fields.</summary>
    public int Ordinal { get; internal set; }

    /// <summary>The initial value, which constructors assign first; null when there is none.</summary>
    public BoundExpression? Initializer { get; internal set; }

    /// <summary>Where it is inside its struct.</summary>
    public Member Member => Owner.Body.Members[Ordinal];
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
