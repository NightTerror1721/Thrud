using BenchmarkDotNet.Attributes;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;

namespace Thrud.Benchmarks.Compiler;

/// <summary>Lexing and parsing a generated file of about 10,000 lines.</summary>
[MemoryDiagnoser]
public class ParseBenchmark
{
    private SourceText _source = null!;

    [GlobalSetup]
    public void Setup() => _source = SourceText.From(ParseSource.Generate(10_000), "generated.th");

    [Benchmark]
    public int Lex() => SyntaxTree.Lex(_source, out _).Count;

    [Benchmark]
    public int Parse() => SyntaxTree.Parse(_source).Root.Items.Count;
}
