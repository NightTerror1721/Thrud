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

public sealed class ParameterSymbol(string name, SourceText source, TextSpan location, TypeSymbol type, int ordinal)
    : VariableSymbol(name, source, location, type, isMutable: false)
{
    public override SymbolKind Kind => SymbolKind.Parameter;

    public int Ordinal { get; } = ordinal;

    /// <summary>The value the caller passes when it leaves the argument out.</summary>
    public ConstantValue? Default { get; internal set; }
}

public sealed class LocalSymbol(string name, SourceText source, TextSpan location, TypeSymbol type, bool isMutable)
    : VariableSymbol(name, source, location, type, isMutable)
{
    public override SymbolKind Kind => SymbolKind.Local;

    /// <summary>Its number in its function for flow analysis, or -1 for a temporary of lowering, which it does not track.</summary>
    public int Index { get; internal set; } = -1;
}

public sealed class GlobalSymbol(string name, SourceText source, TextSpan location, TypeSymbol type, bool isMutable, bool isPublic, VariableDeclarationSyntax declaration)
    : VariableSymbol(name, source, location, type, isMutable)
{
    public override SymbolKind Kind => SymbolKind.Global;

    public bool IsPublic { get; } = isPublic;

    public VariableDeclarationSyntax Declaration { get; } = declaration;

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

public sealed class FunctionSymbol(string name, SourceText source, TextSpan location, FunctionDeclarationSyntax declaration, bool isPublic)
    : Symbol(name, source, location)
{
    public override SymbolKind Kind => SymbolKind.Function;

    public FunctionDeclarationSyntax Declaration { get; } = declaration;

    public bool IsPublic { get; } = isPublic;

    public IReadOnlyList<ParameterSymbol> Parameters { get; internal set; } = [];

    public TypeSymbol ReturnType { get; internal set; } = TypeSymbol.Void;

    /// <summary>The name in the module file: the plain name, or with its parameter types when overloaded.</summary>
    public string ExportName { get; internal set; } = name;

    /// <summary>Its index among the module's functions.</summary>
    public int Index { get; internal set; }

    /// <summary>The parameters as text, for messages: <c>fib(n: int) -&gt; int</c>.</summary>
    public string Display => $"{Name}({string.Join(", ", Parameters.Select(p => $"{p.Name}: {p.Type}"))})"
        + (ReturnType.IsVoid ? "" : $" -> {ReturnType}");
}
