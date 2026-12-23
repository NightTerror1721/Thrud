using System.Globalization;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Diagnostics;

public enum DiagnosticSeverity
{
    Warning,
    Error,
}

/// <summary>One kind of diagnostic: its code, severity and message, with {0}-style holes for its arguments.</summary>
public sealed class DiagnosticDescriptor
{
    internal DiagnosticDescriptor(int number, DiagnosticSeverity severity, string message, string? name = null)
    {
        Number = number;
        Severity = severity;
        Message = message;
        Name = name;
    }

    /// <summary>The number of the code: TH0001 is 1.</summary>
    public int Number { get; }

    /// <summary>The code, such as TH0001.</summary>
    public string Code => $"TH{Number:D4}";

    public DiagnosticSeverity Severity { get; }

    public string Message { get; }

    /// <summary>The name of a warning, by which <c>[Suppress("name")]</c> silences it; null for an error.</summary>
    public string? Name { get; }

    public override string ToString() => Code;
}

/// <summary>A position in another place that explains a diagnostic, such as "first declared here".</summary>
public readonly record struct RelatedLocation(SourceText Source, TextSpan Span, string Message);

/// <summary>A problem found in a source file.</summary>
public sealed class Diagnostic
{
    private readonly object[] _arguments;

    internal Diagnostic(DiagnosticDescriptor descriptor, SourceText source, TextSpan span, object[] arguments, RelatedLocation[]? related = null)
    {
        Descriptor = descriptor;
        Source = source;
        Span = span;
        _arguments = arguments;
        Related = related ?? [];
    }

    public DiagnosticDescriptor Descriptor { get; }

    public string Code => Descriptor.Code;

    public DiagnosticSeverity Severity => Descriptor.Severity;

    public SourceText Source { get; }

    public TextSpan Span { get; }

    public IReadOnlyList<RelatedLocation> Related { get; }

    public IReadOnlyList<object> Arguments => _arguments;

    public string Message => string.Format(CultureInfo.InvariantCulture, Descriptor.Message, _arguments);

    public LinePosition Position => Source.GetLinePosition(Span.Start);

    /// <summary>The form compilers print: <c>path(line,column): error TH0001: message</c>.</summary>
    public override string ToString()
    {
        LinePosition p = Position;
        string severity = Severity == DiagnosticSeverity.Error ? "error" : "warning";
        return $"{Source.Path}({p.Line},{p.Column}): {severity} {Code}: {Message}";
    }
}

/// <summary>Collects diagnostics while a phase runs.</summary>
public sealed class DiagnosticBag
{
    private readonly List<Diagnostic> _items = [];

    public int Count => _items.Count;

    public IReadOnlyList<Diagnostic> Items => _items;

    public void Add(Diagnostic diagnostic) => _items.Add(diagnostic);

    public void Add(DiagnosticDescriptor descriptor, SourceText source, TextSpan span, params object[] arguments) =>
        _items.Add(new Diagnostic(descriptor, source, span, arguments));

    /// <summary>Removes the diagnostics added after the first <paramref name="count"/>, to undo a speculative parse.</summary>
    public void Truncate(int count) => _items.RemoveRange(count, _items.Count - count);

    public Diagnostic[] ToArray() => [.. _items];
}
