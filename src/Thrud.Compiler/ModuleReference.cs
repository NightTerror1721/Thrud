using Thrud.Compiler.Binding;
using Thrud.Compiler.Metadata;
using Thrud.Compiler.Syntax;
using Thrud.Compiler.Text;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler;

/// <summary>How to compile.</summary>
public sealed record CompilationOptions
{
    /// <summary>
    /// Whether the files say what others need to be compiled against them, without the source: see
    /// <see cref="ModuleReference"/>. Then all that is not private can be used by modules not known yet.
    /// </summary>
    public bool Metadata { get; init; }

    /// <summary>
    /// The package that the sources are of; null for none, as when all is compiled for one program. What is <c>internal</c> in a module is
    /// hidden from those of any other package, so whoever compiles a package says its name, never its source.
    /// </summary>
    /// <exception cref="ArgumentException">It is the name kept for the modules of the host.</exception>
    public string? Package
    {
        get;
        init => field = value != HostModules.Package ? value : throw new ArgumentException($"'{value}' is the package of the host's modules, which have it without saying it.", nameof(value));
    }

    /// <summary>
    /// Whether the files say the members of their types, for the scripts that ask with <c>typeof</c>. They do without it when some
    /// script compiled with them uses it, or a reference that does; modules compiled before need this.
    /// </summary>
    public bool Reflection { get; init; }
}

/// <summary>
/// A module compiled before, with metadata, that other modules can import. It can be given to many compilations, which
/// read it once.
/// </summary>
public sealed class ModuleReference
{
    private readonly Lazy<SyntaxTree> _tree;
    private readonly Lazy<Outline> _outline;

    private ModuleReference(ModuleMetadata metadata, bool reflects)
    {
        Metadata = metadata;
        Reflects = reflects;
        _tree = new Lazy<SyntaxTree>(() => SyntaxTree.Parse(SourceText.From(metadata.Outline, metadata.SourcePath)));
        _outline = new Lazy<Outline>(() => Outline.Of(_tree.Value));
        Declarations = new Lazy<Dictionary<string, ulong>>(() => metadata.Declarations.ToDictionary(d => d.Name, d => d.Hash, StringComparer.Ordinal));
    }

    public string Name => Metadata.ModuleName;

    /// <summary>The package that it was compiled for; null for none, and for a module of the host.</summary>
    public string? Package => Metadata.Package is { Length: > 0 } package && !IsHost ? package : null;

    /// <summary>Whether it is a module of the host.</summary>
    public bool IsHost => Metadata.Package == HostModules.Package;

    internal ModuleMetadata Metadata { get; }

    /// <summary>Whether its file says what reflection reads.</summary>
    internal bool Reflects { get; }

    internal SyntaxTree Tree => _tree.Value;

    internal Outline Outline => _outline.Value;

    internal Lazy<Dictionary<string, ulong>> Declarations { get; }

    /// <summary>Why a constructor is open; null for one that is not.</summary>
    internal string? WhyOpen(string constructor)
    {
        foreach ((string open, string reason) in Metadata.OpenConstructors)
        {
            if (open == constructor)
            {
                return reason;
            }
        }

        return null;
    }

    /// <summary>Whether a function can run code of the modules that call it.</summary>
    internal bool RunsOthers(string function) => (_runOthers ??= new HashSet<string>(Metadata.RunOthers, StringComparer.Ordinal)).Contains(function);

    private HashSet<string>? _runOthers;

    /// <summary>Reads what a module file says to those that import it.</summary>
    /// <exception cref="InvalidModuleException">The file is not valid, or it was compiled without metadata.</exception>
    public static ModuleReference From(ReadOnlySpan<byte> file) =>
        new(ModuleMetadata.Read(file) ?? throw new InvalidModuleException("The module was compiled without metadata, so nothing can be compiled against it."), ThrudModule.Reflects(file));
}
