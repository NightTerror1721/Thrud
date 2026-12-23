using System.Collections.Frozen;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Syntax;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Symbols;

/// <summary>What <c>[Usage]</c> says of a class of attributes: where they go, whether one declaration can have several, and whether the module keeps them.</summary>
internal sealed record AttributeUsage(AttributeTarget Targets, bool Many, bool Keep)
{
    public static AttributeUsage Default { get; } = new(AttributeTarget.All, Many: false, Keep: true);
}

/// <summary>An attribute that the module keeps.</summary>
/// <param name="Position">Where it is in the source.</param>
/// <param name="Class">Null for one of the language, which has only a name.</param>
/// <param name="Constructor">The one that its arguments are for; null for one of the language.</param>
internal sealed record KeptAttribute(
    int Position, AttributeTarget Target, Symbol? On, string Parameter, string Name, StructSymbol? Class, FunctionSymbol? Constructor, (string Name, object? Value)[] Arguments)
{
    /// <summary>With reflection, the function that makes it.</summary>
    public FunctionSymbol? Factory { get; init; }
}

/// <summary>What the uses of a declaration are warned of.</summary>
/// <param name="Obsolete">For <c>[Obsolete]</c>, what to say after "is obsolete"; null without it.</param>
internal readonly record struct UseNote(string? Obsolete, bool MustUse);

/// <summary>The attributes of the language, which are none of its classes: the compiler reads them.</summary>
internal static class LanguageAttributes
{
    public enum Form
    {
        /// <summary>No arguments.</summary>
        Plain,

        /// <summary>One text, that can be left out.</summary>
        MayHaveText,

        /// <summary>One text.</summary>
        Text,

        /// <summary><c>Usage(.Field | .Property, many: true, keep: false)</c>.</summary>
        Usage,

        /// <summary>One of a part of the compiler that does not exist yet.</summary>
        Later,
    }

    /// <param name="Argument">The name of the text.</param>
    public sealed record Known(AttributeUsage Usage, Form Form = Form.Plain, string Argument = "");

    private const AttributeTarget Data = AttributeTarget.Field | AttributeTarget.Property;

    private static readonly FrozenDictionary<string, Known> s_known = Make();

    public static Known? Find(string name) => s_known.GetValueOrDefault(name);

    /// <summary>
    /// Whether the modules compiled against one need this attribute of its declarations: it changes what the compiler
    /// says or does where they are used.
    /// </summary>
    public static bool MattersToOthers(AttributeSyntax attribute) =>
        attribute.Name.Names is [{ ValueText: "Flags" or "Usage" or "Obsolete" or "MustUse" }];

    /// <summary>The warning that <c>[Suppress]</c> names; null for none.</summary>
    public static DiagnosticDescriptor? WarningNamed(string name) => Codes.All.FirstOrDefault(d => d.Name == name);

    private static FrozenDictionary<string, Known> Make()
    {
        var known = new Dictionary<string, Known>(StringComparer.Ordinal)
        {
            ["Serializable"] = new(new(AttributeTarget.Class | AttributeTarget.Struct | AttributeTarget.Enum, false, true)),
            ["NonSerialized"] = new(new(Data, false, true)),
            ["FormerlyNamed"] = new(new(Data | AttributeTarget.Class | AttributeTarget.Struct | AttributeTarget.Enum | AttributeTarget.Case, true, true), Form.Text, "name"),
            ["Flags"] = new(new(AttributeTarget.Enum, false, false)),
            ["Usage"] = new(new(AttributeTarget.Class, false, false), Form.Usage),
            ["Obsolete"] = new(new(AttributeTarget.All & ~(AttributeTarget.Module | AttributeTarget.Parameter), false, true), Form.MayHaveText, "message"),
            ["Test"] = new(new(AttributeTarget.Function, false, true)),
            ["MustUse"] = new(new(AttributeTarget.Function, false, false)),
            ["Suppress"] = new(new(AttributeTarget.All & ~AttributeTarget.Parameter, true, false), Form.Text, "warning"),
        };
        string[] later =
        [
            "Inline", "ForceInline", "NoInline", "Pure", "NoAlloc", "Flatten", "Specialize", "NoEscape", "Hot", "Cold", "NoBoundsCheck", "NoBudget",
            "Unroll", "Cost", "Capability", "Requires", "Api", "Since",
        ];
        foreach (string name in later)
        {
            known.Add(name, new Known(AttributeUsage.Default, Form.Later));
        }

        return known.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>The kinds of targets, with how they are written in <c>[Usage]</c> and how the errors say them.</summary>
    private static readonly (AttributeTarget Target, string One, string Many)[] s_targets =
    [
        (AttributeTarget.Module, "the module", "modules"),
        (AttributeTarget.Class, "a class", "classes"),
        (AttributeTarget.Struct, "a struct", "structs"),
        (AttributeTarget.Interface, "an interface", "interfaces"),
        (AttributeTarget.Enum, "an enum", "enums"),
        (AttributeTarget.Case, "a case of an enum", "cases of enums"),
        (AttributeTarget.Field, "a field", "fields"),
        (AttributeTarget.Property, "a property", "properties"),
        (AttributeTarget.Function, "a function", "functions"),
        (AttributeTarget.Constructor, "a constructor", "constructors"),
        (AttributeTarget.Event, "an event", "events"),
        (AttributeTarget.Global, "a global variable", "global variables"),
        (AttributeTarget.Constant, "a constant", "constants"),
        (AttributeTarget.Parameter, "a parameter", "parameters"),
    ];

    public static string One(AttributeTarget target) => Array.Find(s_targets, t => t.Target == target).One ?? "a local variable";

    public static string Many(AttributeTarget targets)
    {
        string[] all = [.. s_targets.Where(t => (targets & t.Target) != 0).Select(t => t.Many)];
        return all.Length switch
        {
            0 => "nothing",
            1 => all[0],
            _ => $"{string.Join(", ", all[..^1])} and {all[^1]}",
        };
    }

    /// <summary>The target that a name in <c>[Usage]</c> says; none for another name.</summary>
    public static AttributeTarget TargetNamed(string name) =>
        name == "Type" ? AttributeTarget.Type : Array.Find(s_targets, t => t.Target.ToString() == name).Target;

    public static string TargetNames { get; } = string.Join(", ", s_targets.Select(t => t.Target.ToString())) + " or Type";
}
