using System.Text;

namespace Thrud.Runtime.Bytecode;

/// <summary>
/// What a module file says, when it was compiled with metadata, to those that compile other modules against it without
/// its source. The runtime only reads <see cref="Declarations"/>, to know whether those modules are still up to date.
/// </summary>
public sealed class ModuleMetadata
{
    /// <summary>
    /// What other modules can have in their code, each with a hash of all they depend on. The first word of a name says
    /// what it is: <c>fn</c>, <c>let</c>, <c>type</c>, <c>import</c> for names of others that it passes on, or <c>code</c> for
    /// what is compiled into those that use it.
    /// </summary>
    public IReadOnlyList<(string Name, ulong Hash)> Declarations { get; init; } = [];

    public string ModuleName { get; init; } = "";

    /// <summary>The package that the module is of, whose other modules are the only ones that see what is <c>internal</c>; empty for none, as when all is compiled for one program.</summary>
    public string Package { get; init; } = "";

    /// <summary>The path of the source, for the errors in the generic code that others compile.</summary>
    public string SourcePath { get; init; } = "";

    /// <summary>The declarations of the module, as Thrud code, without the bodies that no other module needs.</summary>
    public string Outline { get; init; } = "";

    /// <summary>The constructors after which a derived class cannot give its fields their values, and why.</summary>
    public IReadOnlyList<(string Constructor, string Reason)> OpenConstructors { get; init; } = [];

    /// <summary>The functions that can run code they got from another module: function values, overrides or coroutines.</summary>
    public IReadOnlyList<string> RunOthers { get; init; } = [];

    /// <summary>A hash of a text that is the same on every machine: FNV-1a over its UTF-8.</summary>
    public static ulong HashOf(string text)
    {
        ulong hash = 0xCBF29CE484222325;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
        {
            hash = (hash ^ b) * 0x100000001B3;
        }

        return hash == 0 ? 1 : hash;
    }

    /// <summary>The metadata of a module file; null for one compiled without it.</summary>
    /// <exception cref="InvalidModuleException">The file is not valid.</exception>
    public static ModuleMetadata? Read(ReadOnlySpan<byte> file)
    {
        ReadOnlySpan<byte> section = ThrudModule.MetadataOf(file);
        if (section.IsEmpty)
        {
            return null;
        }

        var r = new ByteReader(section);
        (string, ulong)[] declarations = ReadDeclarations(ref r);
        string name = r.String(), path = r.String(), outline = r.String();
        var open = new (string, string)[r.Count(8)];
        for (int i = 0; i < open.Length; i++)
        {
            open[i] = (r.String(), r.String());
        }

        var others = new string[r.Count(4)];
        for (int i = 0; i < others.Length; i++)
        {
            others[i] = r.String();
        }

        return new ModuleMetadata { ModuleName = name, Package = r.String(), Declarations = declarations, SourcePath = path, Outline = outline, OpenConstructors = open, RunOthers = others };
    }

    internal static (string Name, ulong Hash)[] ReadDeclarations(ref ByteReader r)
    {
        var declarations = new (string, ulong)[r.Count(12)];
        for (int i = 0; i < declarations.Length; i++)
        {
            declarations[i] = (r.String(), r.UInt64());
        }

        return declarations;
    }

    internal byte[] ToArray()
    {
        var w = new ByteWriter();
        w.Int32(Declarations.Count);
        foreach ((string name, ulong hash) in Declarations)
        {
            w.String(name);
            w.UInt64(hash);
        }

        w.String(ModuleName);
        w.String(SourcePath);
        w.String(Outline);
        w.Int32(OpenConstructors.Count);
        foreach ((string constructor, string reason) in OpenConstructors)
        {
            w.String(constructor);
            w.String(reason);
        }

        w.Int32(RunOthers.Count);
        foreach (string function in RunOthers)
        {
            w.String(function);
        }

        w.String(Package);
        return w.ToArray();
    }
}
