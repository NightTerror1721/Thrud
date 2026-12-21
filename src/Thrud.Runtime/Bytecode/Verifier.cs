namespace Thrud.Runtime.Bytecode;

/// <summary>What the verifier needs to know about a type.</summary>
/// <param name="Fields">Flattened fields, or null if they are not known.</param>
internal sealed record TypeShape(TypeKind Kind, bool IsAbstract, FieldSlot[]? Fields);

/// <summary>
/// Checks the code of a module before it runs: operands and jumps inside their limits, registers used as
/// what they hold, and reference counts that always balance.
/// </summary>
/// <remarks>
/// It finds the mistakes of a compiler. It does <b>not</b> make bytecode from an untrusted source safe,
/// because instructions do not say the type of the objects they access; docs/vm.md, "Verification", lists what
/// is not checked.
/// </remarks>
public static class Verifier
{
    /// <exception cref="InvalidModuleException">The code breaks a rule.</exception>
    public static void Verify(ThrudModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        Verify(module, index => index < module.Types.Count
            ? new TypeShape(module.Types[index].Kind, module.Types[index].Flags.HasFlag(TypeFlags.Abstract), null)
            : null);
    }

    /// <param name="shapeOf">Finds a type by its index, or returns null if it is not known.</param>
    internal static void Verify(ThrudModule module, Func<int, TypeShape?> shapeOf)
    {
        var verifier = new FunctionVerifier(new ModuleFacts(module, shapeOf));
        foreach (FunctionDefinition function in module.Functions)
        {
            verifier.Verify(function);
        }

        GC.KeepAlive(module);
    }

    /// <summary>What a register holds at a point of the code, from least to most committed.</summary>
    internal enum Held : byte
    {
        /// <summary>Written by an instruction that does not say what it writes. Accepted everywhere.</summary>
        Anything,

        /// <summary>Zero: a valid null of any kind and a valid number.</summary>
        Zero,

        /// <summary>64 bits from memory: a number, a handle, a function or a type.</summary>
        Raw64,
        Scalar,
        Function,
        TypeHandle,
        Pointer,
        Ref,
        Weak,

        /// <summary>A reference with a count of its own, which this function must move, release or return.</summary>
        CountedRef,
        CountedWeak,

        /// <summary>Nothing useful: never written, or different things on different paths.</summary>
        Nothing,
    }

    /// <summary>Lookups shared by all the functions of a module.</summary>
    internal sealed class ModuleFacts
    {
        public ModuleFacts(ThrudModule module, Func<int, TypeShape?> shapeOf)
        {
            Module = module;
            Functions = [.. module.Functions.Select(f => f.Signature), .. Signatures(ImportKind.Function)];
            HostFunctions = [.. Signatures(ImportKind.HostFunction)];
            GlobalImports = module.ImportsOf(ImportKind.Global).Count();
            Shapes = [.. Enumerable.Range(0, module.Types.Count + module.ImportsOf(ImportKind.Type).Count()).Select(shapeOf)];
            Globals = new FieldKind?[module.GlobalData.Length];
            foreach (GlobalDefinition global in module.Globals)
            {
                if (global.Kind != FieldKind.Struct)
                {
                    Globals[global.Offset] = global.Kind;
                }
                else if (Shapes[global.TypeIndex]?.Fields is { } fields)
                {
                    foreach (FieldSlot field in fields)
                    {
                        Globals[global.Offset + field.Offset] = field.Kind;
                    }
                }
                else
                {
                    HasUnknownGlobals = true;
                }
            }

            IEnumerable<Signature> Signatures(ImportKind kind) => module.ImportsOf(kind).Select(i => i.Signature!);
        }

        public ThrudModule Module { get; }

        public Signature[] Functions { get; }

        public Signature[] HostFunctions { get; }

        public int GlobalImports { get; }

        public TypeShape?[] Shapes { get; }

        /// <summary>The kind of the scalar that starts at each byte of the global area.</summary>
        public FieldKind?[] Globals { get; }

        public bool HasUnknownGlobals { get; }
    }
}
