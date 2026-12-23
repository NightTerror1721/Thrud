using System.Collections.Frozen;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Symbols;

/// <summary>
/// The classes of <c>std</c>, those of exceptions and those of reflection: the runtime's own module, which every module
/// sees without an import. The runtime defines them and makes those of its own errors, so a module imports them by name and lays them out as
/// the runtime does: <c>message</c> at 0, <c>inner</c> at 8, the stack trace at 16, and in <c>HostException</c>
/// the name of the host's error at 24.
/// </summary>
internal static class StandardClasses
{
    /// <summary>Each class with its parent.</summary>
    private static readonly FrozenDictionary<string, string?> s_parents = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["Exception"] = null,
        ["ArithmeticException"] = "Exception",
        ["DivideByZeroException"] = "ArithmeticException",
        ["OverflowException"] = "ArithmeticException",
        ["IndexOutOfRangeException"] = "Exception",
        ["NullReferenceException"] = "Exception",
        ["InvalidCastException"] = "Exception",
        ["InvalidCharException"] = "Exception",
        ["InvalidHandleException"] = "Exception",
        ["InvalidCoroutineException"] = "Exception",
        ["InvalidOperationException"] = "Exception",
        ["KeyNotFoundException"] = "Exception",
        ["HostException"] = "Exception",
        ["ArgumentException"] = "Exception",
        ["FormatException"] = "Exception",
        ["CancelledException"] = "Exception",
        ["Type"] = null,
        ["FieldInfo"] = null,
        ["PropertyInfo"] = null,
        ["MethodInfo"] = null,
        ["ParamInfo"] = null,
        ["CaseInfo"] = null,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static bool IsStandard(string name) => s_parents.ContainsKey(name);

    /// <summary>
    /// Makes the class, with its fields and its constructor <c>(message: string, inner: Exception? = null)</c>,
    /// which the module emits as a function of its own; <c>HostException</c> has none, since only the runtime
    /// makes one.
    /// </summary>
    public static StructSymbol Make(ModuleSymbol module, string name)
    {
        SourceText source = module.Tree.Source;
        StructSymbol? parent = s_parents[name] is { } parentName ? module.Standard(parentName) : null;
        var made = new StructSymbol(name, source, default, null!, isPublic: true) { IsClass = true, StandardName = name, Parent = parent, IsOfReflection = parent is null && name != "Exception" };
        if (made.IsOfReflection)
        {
            // Made by the runtime alone. In its order, which gives them its offsets.
            made.IsSealed = made.IsReadonly = true;
            AddReflected(module, made);
            return made;
        }

        if (parent is null)
        {
            made.Add(new FieldSymbol("message", source, default, made, isMutable: false, isPrivate: false, null) { Type = TypeSymbol.String });
            made.Add(new FieldSymbol("inner", source, default, made, isMutable: false, isPrivate: false, null) { Type = made.Type.Nullable });
            made.Add(new FieldSymbol("<trace>", source, default, made, isMutable: false, isPrivate: true, null) { Type = TypeSymbol.I32.ArrayOf.Nullable });
        }
        else if (name == "HostException")
        {
            made.IsSealed = true;
            made.Add(new FieldSymbol("hostType", source, default, made, isMutable: false, isPrivate: false, null) { Type = TypeSymbol.String });
            return made;
        }

        // Classes of other modules may derive from it.
        made.HasEqualityBelow = module.Types.MayHaveEqualityBelow(name, isPrivate: false, isSealed: false);
        made.HasTextBelow = module.Types.MayHaveTextBelow(name, isPrivate: false, isSealed: false);
        made.Constructors.Add(MakeConstructor(module, made));
        return made;
    }

    private static void AddReflected(ModuleSymbol module, StructSymbol made)
    {
        TypeSymbol type = made.Name == "Type" ? made.Type : module.Standard("Type")!.Type;
        Add("name", TypeSymbol.String);
        switch (made.Name)
        {
            case "Type":
                Add("fullName", TypeSymbol.String);
                Add("module", TypeSymbol.String);
                Add("parent", type.Nullable);
                Add("<id>", TypeSymbol.I32);
                break;
            case "FieldInfo" or "PropertyInfo":
                Add("type", type);
                Add("owner", type);
                Add("<id>", TypeSymbol.I32);
                Add("isReadonly", TypeSymbol.Bool);
                Add("isStatic", TypeSymbol.Bool);
                break;
            case "MethodInfo":
                Add("returnType", type.Nullable);
                Add("owner", type);
                Add("parameters", module.Standard("ParamInfo")!.Type.ArrayOf.AsWritten);
                Add("<id>", TypeSymbol.I32);
                Add("isStatic", TypeSymbol.Bool);
                break;
            case "ParamInfo":
                Add("type", type);
                Add("<id>", TypeSymbol.I32);
                break;
            default:
                Add("owner", type);
                Add("fields", module.Standard("ParamInfo")!.Type.ArrayOf.AsWritten);
                Add("value", TypeSymbol.I64);
                Add("<id>", TypeSymbol.I32);
                break;
        }

        void Add(string name, TypeSymbol field) =>
            made.Add(new FieldSymbol(name, module.Tree.Source, default, made, isMutable: false, isPrivate: name[0] == '<', null) { Type = field });
    }

    public static FunctionSymbol MakeConstructor(ModuleSymbol module, StructSymbol made)
    {
        SourceText source = module.Tree.Source;
        StructSymbol root = made.Parent is null ? made : module.Standard("Exception")!;
        var constructor = new FunctionSymbol("constructor", source, default, null, isPublic: true)
        {
            Owner = made,
            FunctionKind = FunctionKind.Constructor,
            ExportName = $"<std {made.Name}>.constructor",
            ReturnType = TypeSymbol.Void,
            IsStandardConstructor = true,
        };
        constructor.This = new ParameterSymbol("this", source, default, made.Type, -1);
        var inner = new ParameterSymbol("inner", source, default, root.Type.Nullable, 1) { Default = new ConstantValue(root.Type.Nullable, 0) };
        constructor.Parameters = [new ParameterSymbol("message", source, default, TypeSymbol.String, 0), inner];
        constructor.PendingModule = constructor.HomeModule = module;
        return constructor;
    }
}
