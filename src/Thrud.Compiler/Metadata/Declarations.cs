using System.Globalization;
using System.Text;
using Thrud.Compiler.Binding;
using Thrud.Compiler.Emit.Bytecode;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Text;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Metadata;

/// <summary>
/// The names by which modules compiled apart know the functions of each other, and the hashes that say whether a
/// declaration is still as it was.
/// </summary>
internal static class Declarations
{
    /// <summary>
    /// The name of a function for the modules compiled against its own: the same from the symbols of its source and from
    /// those of its outline. For code of a generic type, whose types and parameters its own name does not tell from
    /// others', a mark after <c>#</c> does: traces leave it out.
    /// </summary>
    public static string NameOf(FunctionSymbol function) =>
        function.IsPublic || function.Generic is null ? function.ExportName
        : $"{function.ExportName}#{(uint)ModuleMetadata.HashOf($"{SharedNames.Of(function.Owner!.Type)}({string.Join(", ", function.Parameters.Select(p => SharedNames.Of(p.Type)))})"):x8}";

    /// <summary>
    /// Whether another module can need the function: not those that the compiler makes for code of the module, nor
    /// instances of generic functions, of which each module has its own. A class can give its children methods of a
    /// generic one.
    /// </summary>
    public static bool IsPublished(FunctionSymbol function) =>
        !function.IsLambda
        && (function.Owner is { } owner
            ? owner is { Boxed: null, StandardName: null } && (function.Generic is null || (function.FunctionKind == FunctionKind.Method && function.Default is null && owner.Generic is not null))
            : function.Generic is null && (function.Declaration is not null || function.Event is not null));

    /// <param name="runsOthers">Whether it can run code of other modules, which decides the order of their initial values.</param>
    public static ulong HashOf(FunctionSymbol function, bool runsOthers)
    {
        var text = new StringBuilder();
        Flag(text, function.OpenReason is not null, "open ");
        Flag(text, runsOthers, "runs others ");
        Write(text, function);
        return ModuleMetadata.HashOf(text.ToString());
    }

    public static ulong HashOf(GlobalSymbol global) =>
        ModuleMetadata.HashOf(
            $"{(global.IsWeak ? "weak " : "")}{(global.IsMutable ? "var" : "let")} {SharedNames.WithView(global.Type)}"
            + string.Concat(global.Owner?.Members.OfType<FunctionSymbol>().Where(f => f.AccessorGlobal == global).Select(f => " " + f.Name) ?? []));

    /// <summary>
    /// All that the code of others has of a type: what it is, the types of its fields and where they are, its virtual
    /// methods in order, its interfaces, and how its constructors are called.
    /// </summary>
    public static ulong HashOf(StructSymbol type, string? compiledIn)
    {
        var text = new StringBuilder();
        text.Append(type.IsInterface ? "interface" : type.IsClass ? "class" : "struct");
        Flag(text, type.IsSealed, " sealed");
        Flag(text, type.IsAbstract, " abstract");
        Flag(text, type.IsReadonly, " readonly");
        Flag(text, type.IsStack, " stack");
        Flag(text, type.Equality is not null, " equals");
        Flag(text, type.AnyEquality is not null, " equals any");
        Flag(text, type.Hashing is not null, " hash");
        Flag(text, type.Texting is not null, " toString");
        if (type.Parent is { } parent)
        {
            text.Append(": ").Append(SharedNames.Of(parent.Type));
        }

        foreach (StructSymbol contract in type.Interfaces)
        {
            text.Append(", ").Append(SharedNames.Of(contract.Type));
        }

        TypeSymbol layout = type.IsClass ? type.Body : type.Type;
        text.Append('\n').Append(CultureInfo.InvariantCulture, $"{(type.IsInterface ? 0 : layout.Size)}");
        IReadOnlyList<Member> members = type.IsInterface ? [] : layout.Members;
        int start = type.IsClass && !type.IsInterface ? type.FieldBase : 0;
        for (int i = 0; i < type.Fields.Count; i++)
        {
            FieldSymbol field = type.Fields[i];
            text.Append('\n').Append(CultureInfo.InvariantCulture, $"{field.Name}: {(field.IsWeak ? "weak " : "")}{SharedNames.WithView(field.Type)}");
            if (start + i < members.Count)
            {
                text.Append(CultureInfo.InvariantCulture, $" {members[start + i].Offset}");
            }
        }

        // Using these is using the storage of their property, without a call.
        foreach (FunctionSymbol accessor in type.Members.OfType<FunctionSymbol>().Where(f => f.AccessorField is not null))
        {
            text.Append('\n').Append(accessor.Name);
        }

        if (type.IsInterface)
        {
            foreach (FunctionSymbol method in type.Members.OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method))
            {
                Write(text.Append('\n'), method);
                Flag(text, !method.IsAbstract, " default");
            }
        }
        else if (type.IsClass)
        {
            foreach (FunctionSymbol method in type.VTable)
            {
                Write(text.Append('\n').Append(SharedNames.Of(method.Owner!.Type)).Append('.'), method);
            }
        }

        text.Append('\n').Append(compiledIn);
        return ModuleMetadata.HashOf(text.ToString());
    }

    private static void Flag(StringBuilder text, bool has, string word)
    {
        if (has)
        {
            text.Append(word);
        }
    }

    private static void Write(StringBuilder text, FunctionSymbol function)
    {
        Flag(text, function.IsCoroutine, "co ");
        Flag(text, function.IsVirtual, "virtual ");
        Flag(text, function.IsAbstract, "abstract ");
        Flag(text, function.IsSealed, "sealed ");
        Flag(text, function.ChangesThis, "ref ");
        text.Append(function.Name).Append('(');
        foreach (ParameterSymbol parameter in function.Parameters)
        {
            text.Append(CultureInfo.InvariantCulture, $"{parameter.RefKind} {SharedNames.WithView(parameter.Type)}");
            if (parameter.Default is { } value)
            {
                // A constant, copied into each call that leaves it out.
                text.Append(CultureInfo.InvariantCulture, $" = {value.Bits}");
            }

            text.Append(", ");
        }

        text.Append(") -> ").Append(SharedNames.WithView(function.ReturnType));
        if (function.YieldType is { } yielded)
        {
            text.Append(" yields ").Append(SharedNames.WithView(yielded));
        }
    }

    /// <summary>The metadata of a module, once its code is known.</summary>
    /// <param name="outline">Of its source.</param>
    /// <param name="runsOthers">Whether a function can run code of other modules.</param>
    /// <param name="compiledIn">What others have of a type besides its layout.</param>
    /// <param name="package">The one that the module is of; empty for none.</param>
    public static ModuleMetadata MetadataOf(ModuleSymbol module, string package, Outline outline, Predicate<FunctionSymbol> runsOthers, Func<StructSymbol, string?> compiledIn)
    {
        var declarations = new SortedDictionary<string, ulong>(StringComparer.Ordinal);
        List<(string, string)> open = [];
        List<string> others = [];
        foreach (FunctionSymbol function in module.Functions)
        {
            bool runs = runsOthers(function);
            if (!IsPublished(function) || !declarations.TryAdd("fn " + NameOf(function), HashOf(function, runs)))
            {
                continue;
            }

            if (function.IsClassConstructor && function.OpenReason is { } reason)
            {
                open.Add((NameOf(function), reason));
            }

            if (runs)
            {
                others.Add(NameOf(function));
            }
        }

        foreach (FunctionSymbol function in module.Externs)
        {
            declarations.TryAdd("extern " + function.Name, HashOf(function, runsOthers: false));
        }

        foreach (GlobalSymbol global in module.Globals)
        {
            if (!global.IsShared)
            {
                declarations.TryAdd("let " + NameOf(global), HashOf(global));
            }
        }

        foreach (StructSymbol type in module.Structs)
        {
            if (type is { Generic: null, IsEnum: false, IsOfLibrary: false })
            {
                declarations.TryAdd("type " + type.Name, HashOf(type, compiledIn(type)));
            }
        }

        foreach (IGrouping<string, OutlineEntry> copied in outline.Entries.Where(e => e.Code is not null).GroupBy(e => e.Key!))
        {
            declarations.TryAdd(copied.Key, ModuleMetadata.HashOf(string.Join('\n', copied.Select(e => e.Code))));
        }

        return new ModuleMetadata
        {
            ModuleName = module.Name,
            Package = package,
            Declarations = [.. declarations.Select(d => (d.Key, d.Value))],
            SourcePath = module.Tree.Source.Path,
            Outline = outline.Text,
            OpenConstructors = open,
            RunOthers = others,
        };
    }

    public static string NameOf(GlobalSymbol global) => global.Owner is { } owner ? $"{owner.Name}.{global.Name}" : global.Name;
}
