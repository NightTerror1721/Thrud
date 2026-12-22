using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Thrud.Compiler.Binding;
using Thrud.Compiler.Lowering;
using Thrud.Compiler.Symbols;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>Writes a bound and lowered module as a module file, through the <see cref="ModuleBuilder"/> of the runtime.</summary>
internal static class ModuleEmitter
{
    public static byte[] Emit(BoundModule bound, IReadOnlyList<LoweredFunction> functions, LoweredFunction? initializer)
    {
        ModuleSymbol module = bound.Module;
        var builder = new ModuleBuilder(module.Name) { SourceName = module.Tree.Source.Path };
        var types = new TypeTable(builder);
        foreach (StructSymbol structure in module.Structs)
        {
            if (structure.IsGenericDefinition)
            {
                // Its instances are defined where something needs them.
                continue;
            }

            // An enum without data is an integer: it has no definition. A class is defined by the data of its objects.
            if (structure.IsClass)
            {
                types.IndexOf(structure.Body);
            }
            else if (structure.Type.IsAggregate)
            {
                types.IndexOf(structure.Type);
            }
        }

        foreach (GlobalSymbol global in module.Globals)
        {
            byte[] initial = global.Initializer?.Constant is { } value ? Bytes(value, global.Type.Size) : [];
            string name = global.Owner is { } owner ? $"{owner.Name}.{global.Name}" : global.Name;
            int typeIndex = global.Type.IsAggregate ? types.IndexOf(global.Type) : -1;
            global.Offset = builder.DefineGlobal(name, KindOf(global), typeIndex, global.IsPublic, initial, isInternal: global.IsUsedOutside);
        }

        // A function can release what a caller borrows only through storage that others reach: objects, arrays
        // and globals, which come in as a parameter or a result if not through a class or a global, or through
        // the environment of a closure.
        foreach (FunctionSymbol function in module.UsesOthers ? module.UsedFunctions : [])
        {
            // Its module may be compiled again with other code, and this one not.
            function.WritesReferences = true;
        }

        if (module.UsesOthers || module.Functions.Any(f => f.IsUsedOutside) || module.Structs.Any(s => s.IsClass) || module.Globals.Any(g => g.Type.HasReferences) || module.Functions.Any(f => f.Closure is not null)
            || module.Functions.Any(f => f.ReturnType.HasReferences || f.Parameters.Any(p => p.Type.HasReferences) || f.This is { Type.HasReferences: true }))
        {
            ReferenceWrites.Compute(functions);
        }

        var signature = new System.Text.StringBuilder();
        var hostImports = new Dictionary<FunctionSymbol, int>();
        int HostIndexOf(FunctionSymbol function)
        {
            if (!hostImports.TryGetValue(function, out int index))
            {
                // Resolved once when the module loads, by module, name and signature.
                index = builder.ImportHostFunction(function.HostModule!, function.Name, SignatureOf(function, new System.Text.StringBuilder()));
                hostImports.Add(function, index);
            }

            return index;
        }

        // Resolved once too, by module, name and signature, or kind: the call that results costs what one of the module costs.
        var imports = new Dictionary<Symbol, int>();
        int ImportOf(Symbol symbol)
        {
            if (!imports.TryGetValue(symbol, out int index))
            {
                index = symbol is FunctionSymbol function
                    ? builder.ImportFunction(function.Module!.Name, function.ExportName, SignatureOf(function, new System.Text.StringBuilder()))
                    : builder.ImportGlobal(((GlobalSymbol)symbol).Module!.Name, symbol.Name, KindOf((GlobalSymbol)symbol));
                imports.Add(symbol, index);
            }

            return index;
        }

        var emitter = new FunctionEmitter(module.Tree.Source) { Module = module, ImportedIndexOf = ImportOf, ImportedGlobalIndexOf = ImportOf, TypeIndexOf = types.IndexOf, TestOf = types.TestOf, LiteralIndexOf = builder.AddLiteral, HostIndexOf = HostIndexOf };
        foreach (LoweredFunction function in functions)
        {
            FunctionSymbol symbol = function.Function!;
            FunctionCode code = emitter.Emit(function);
            Assemble(builder, symbol.ExportName, SignatureOf(symbol, signature), (symbol.IsPublic ? FunctionFlags.Public : symbol.IsUsedOutside ? FunctionFlags.Internal : FunctionFlags.None) | (symbol.IsCoroutine ? FunctionFlags.Coroutine : FunctionFlags.None), code);
        }

        if (initializer is not null)
        {
            FunctionCode code = emitter.Emit(initializer);
            builder.Initializer = module.Functions.Count;
            Assemble(builder, "<init>", Signature.Parse("() -> ()"), FunctionFlags.None, code);
        }

        types.Complete();
        return builder.Build();
    }

    private static FieldKind KindOf(GlobalSymbol global) => global.IsWeak ? FieldKind.Weak : global.Type.FieldKind;

    private const string UnreachableText = "The end of the function was reached.";

    private static byte[] Bytes(ConstantValue value, int size)
    {
        // A value larger than a register is only ever a constant of zeros, such as null for a nullable value.
        var bytes = new byte[Math.Max(8, size)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value.Bits);
        return bytes[..size];
    }

    /// <summary>
    /// The registers in and out: the type handles of shared generic code, one per leaf, a pointer for a parameter by reference, this first in a method,
    /// and this again after the result of a method that changes it.
    /// </summary>
    private static Signature SignatureOf(FunctionSymbol function, System.Text.StringBuilder text, bool withThis = true)
    {
        text.Clear().Append('(');
        bool first = true;
        for (int i = 0; i < function.Handles.Length; i++)
        {
            Add(text, "type", ref first);
        }

        if (withThis && function.This is { } self)
        {
            AddLeaves(text, self.Type, ref first);
        }

        foreach (ParameterSymbol parameter in function.Parameters)
        {
            if (parameter.IsByReference)
            {
                Add(text, "ptr", ref first);
            }
            else
            {
                AddLeaves(text, parameter.Type, ref first);
            }
        }

        text.Append(") -> (");
        first = true;
        AddLeaves(text, function.ReturnType, ref first);
        if (function.ChangesThis)
        {
            AddLeaves(text, function.Owner!.Type, ref first);
        }

        return Signature.Parse(text.Append(')').ToString());

        static void AddLeaves(System.Text.StringBuilder text, TypeSymbol type, ref bool first)
        {
            IReadOnlyList<Leaf> leaves = type.Leaves;
            for (int i = 0; i < leaves.Count; i++)
            {
                Add(text, leaves[i].Type.SignatureName, ref first);
            }
        }

        static void Add(System.Text.StringBuilder text, string name, ref bool first)
        {
            if (!first)
            {
                text.Append(", ");
            }

            text.Append(name);
            first = false;
        }
    }

    /// <summary>The type definitions of the structs and tuples that the module's memory holds, made on first use.</summary>
    private sealed class TypeTable(ModuleBuilder builder)
    {
        /// <summary>Kept here, not in the symbols, so that writing a module twice gives each file its own indexes.</summary>
        private readonly Dictionary<TypeSymbol, int> _indexes = [];

        /// <summary>The classes whose objects keep type arguments, given at the end: one may be the class itself.</summary>
        private readonly List<(StructSymbol Type, int[] Arguments)> _arguments = [];

        /// <summary>The classes with objects that have <c>in T</c> or <c>out T</c>, by themselves, a parent or an interface, or that box a struct with one.</summary>
        private List<StructSymbol>? _variant;

        /// <summary>For a struct or a class that converts by variance: an interface without methods that the boxes or the objects of all that convert to it have.</summary>
        private Dictionary<StructSymbol, int>? _tests;

        /// <summary>
        /// The type to test for whether an object is of a class or has an interface. An object seen through a type that
        /// converts by variance is of the class it was made with, and so is the box of a struct: the test is for an
        /// interface.
        /// </summary>
        public (int Index, bool IsInterface) TestOf(TypeSymbol type)
        {
            if (type.Class is not { } tested)
            {
                // Of any: a string or an array.
                return (IndexOf(type), false);
            }

            StructSymbol value = tested.Boxed?.Struct ?? tested;
            if (tested.IsInterface || value.Generic is not { HasVariance: true } || !(value.IsReadonly || type.IsView))
            {
                return (IndexOf(tested.Body), tested.IsInterface);
            }

            _tests ??= [];
            if (!_tests.TryGetValue(value, out int index))
            {
                index = builder.DefineType(new TypeDefinition { Name = $"{value.Name}.<is>", Kind = TypeKind.Interface });
                _tests.Add(value, index);
            }

            return (index, true);
        }

        /// <summary>
        /// Gives each class, besides its interfaces, those of the module to which they convert by variance: a call or
        /// a test through one of them finds the methods as through any other, and costs the same. Every type that the
        /// module uses is known by now.
        /// </summary>
        private void CompleteVariance()
        {
            if (_variant is null)
            {
                return;
            }

            var instances = new Dictionary<StructSymbol, List<StructSymbol>>();
            foreach (TypeSymbol used in _indexes.Keys)
            {
                if (used.Struct is { IsInterface: true, Generic.HasVariance: true } contract)
                {
                    (CollectionsMarshal.GetValueRefOrAddDefault(instances, contract.Definition, out _) ??= []).Add(contract);
                }
            }

            var definitions = new HashSet<StructSymbol>();
            foreach (StructSymbol type in _variant)
            {
                int index = _indexes[type.Body];
                definitions.Clear();
                foreach (StructSymbol written in type.AllInterfaces)
                {
                    if (!definitions.Add(written.Definition) || !instances.TryGetValue(written.Definition, out List<StructSymbol>? contracts))
                    {
                        continue;
                    }

                    foreach (StructSymbol contract in contracts)
                    {
                        if (type.Implemented(contract) is { } own && own != contract)
                        {
                            builder.AddImplementation(index, new InterfaceImplementation(_indexes[contract.Body], MethodsBehind(type, own)));
                        }
                    }
                }

                if (_tests is not null)
                {
                    StructSymbol value = type.Boxed?.Struct ?? type;
                    foreach ((StructSymbol tested, int test) in _tests)
                    {
                        if (value.DerivesFrom(tested) || VariantTypes.AncestorSeenAs(value, tested) is not null)
                        {
                            builder.AddImplementation(index, new InterfaceImplementation(test, []));
                        }
                    }
                }
            }
        }

        private static bool HasVariance(StructSymbol type)
        {
            for (StructSymbol? around = type; around is not null; around = around.Parent)
            {
                if (around.Generic is { HasVariance: true })
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>What a class runs for each method of an interface it has: a slot of its vtable, or a function.</summary>
        private static int[] MethodsBehind(StructSymbol owner, StructSymbol contract)
        {
            List<FunctionSymbol> required = [.. contract.Members.OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method)];
            int[] behind = new int[required.Count];
            for (int i = 0; i < behind.Length; i++)
            {
                FunctionSymbol implementation = owner.Implementations.TryGetValue(required[i], out FunctionSymbol? found) ? found : required[i];
                behind[i] = implementation.Owner is { IsInterface: false } && implementation.IsVirtual ? ~implementation.Slot : implementation.Index;
            }

            return behind;
        }

        /// <summary>
        /// Gives the classes defined their type arguments, which can define more, and then the interfaces they have by
        /// variance.
        /// </summary>
        public void Complete()
        {
            for (int i = 0; i < _arguments.Count; i++)
            {
                (StructSymbol? type, int[] arguments) = _arguments[i];
                int end = arguments.Length;
                for (; type is not null; type = type.Parent)
                {
                    if (type.Generic is not { } generic)
                    {
                        continue;
                    }

                    // Those of the parents come first.
                    for (int j = generic.Parameters.Length - 1; j >= 0; j--)
                    {
                        if (generic.Parameters[j].IsStored)
                        {
                            arguments[--end] = IndexOf(generic.Arguments[j].Class!.Body);
                        }
                    }
                }
            }

            CompleteVariance();
        }

        public int IndexOf(TypeSymbol type)
        {
            if (!_indexes.TryGetValue(type, out int index))
            {
                if (type.WithoutViews is var plain && plain != type)
                {
                    // Views are only for the compiler.
                    index = IndexOf(plain);
                    _indexes.Add(type, index);
                    return index;
                }

                if ((type.IsGenerator || type.IsCoroutine) && type != TypeSymbol.I32.GeneratorOf)
                {
                    // One class for all: a coroutine says nothing of what it gives.
                    index = IndexOf(TypeSymbol.I32.GeneratorOf);
                    _indexes.Add(type, index);
                    return index;
                }

                if (type.Struct is { StandardName: { } standard })
                {
                    // A class of std: the runtime has it, with its layout.
                    index = builder.ImportType(Thrud.Runtime.StandardTypes.ModuleName, standard);
                    _indexes.Add(type, index);
                    return index;
                }

                if (type.IsString)
                {
                    index = builder.ImportType(Thrud.Runtime.StandardTypes.ModuleName, "string");
                    _indexes.Add(type, index);
                    return index;
                }

                string[] names = [.. Enumerable.Range(0, type.Members.Count).Select(type.PartName)];
                index = builder.DefineType(Definition(type, type.Struct?.Name ?? type.Name, names));
                _indexes.Add(type, index);
            }

            return index;
        }

        private TypeDefinition Definition(TypeSymbol type, string name, string[] names)
        {
            if (type.IsArray && type.ElementType is { } element)
            {
                return new TypeDefinition
                {
                    Name = name,
                    Kind = TypeKind.Array,
                    ElementKind = element.FieldKind,
                    ElementType = element.IsAggregate ? IndexOf(element) : -1,
                };
            }

            if (type.Struct is { IsClass: true } owner && (owner.IsInterface || owner.Parent is not null || owner.Generic is not null || owner.VTableLength > 0 || owner.AllInterfaces.Count > 0))
            {
                return ClassDefinition(type, owner, name, names);
            }

            var fields = new List<FieldDefinition>();
            IReadOnlyList<Member> members = type.Members;
            for (int i = 0; i < members.Count; i++)
            {
                TypeSymbol part = members[i].Type;
                if (part.Size == 0)
                {
                    continue;
                }

                int typeIndex = part.IsAggregate ? IndexOf(part) : -1;
                fields.Add(new FieldDefinition(names[i], KindOf(type, i, part), typeIndex, members[i].Offset));
            }

            return new TypeDefinition
            {
                Name = name,
                Kind = type.Struct is { IsClass: true } ? TypeKind.Class : TypeKind.Struct,
                Size = type.Size,
                Alignment = Math.Max(1, type.Alignment),
                Fields = [.. fields],
            };
        }

        /// <summary>The kind of a member of a type: weak for a weak field of a class.</summary>
        private static FieldKind KindOf(TypeSymbol type, int member, TypeSymbol part) =>
            type.Struct is { IsClass: true, IsInterface: false } owner && type.Special == SpecialType.Struct && owner.FieldAt(member) is { IsWeak: true }
                ? FieldKind.Weak
                : part.FieldKind;

        /// <summary>
        /// Whether the class fills its vtable: a generic one of which the module makes no objects has none, and so
        /// gives nothing to the classes that derive from it. The same for a box that is only tested for.
        /// </summary>
        private static bool HasMethods(StructSymbol type) => type.Boxed is null ? type.Generic is null or { IsLive: true } : type.HasBoxes;

        /// <summary>
        /// A class in a hierarchy: its parent, its own fields, the slots it fills and the methods behind its
        /// interfaces; or an interface, with the signatures of its methods.
        /// </summary>
        private TypeDefinition ClassDefinition(TypeSymbol type, StructSymbol owner, string name, string[] names)
        {
            var signature = new System.Text.StringBuilder();
            List<FunctionSymbol> methods = [.. owner.Members.OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method)];
            if (owner.IsInterface)
            {
                return new TypeDefinition
                {
                    Name = name,
                    Kind = TypeKind.Interface,
                    Methods = [.. methods.Select(m => new InterfaceMethodDefinition(m.Name, SignatureOf(m, signature, withThis: false)))],
                };
            }

            int parent = owner.Parent is { } p ? IndexOf(p.Body) : -1;
            var fields = new List<FieldDefinition>();
            IReadOnlyList<Member> members = type.Members;
            for (int i = owner.FieldBase; i < members.Count; i++)
            {
                TypeSymbol part = members[i].Type;
                if (part.Size == 0)
                {
                    continue;
                }

                int typeIndex = part.IsAggregate ? IndexOf(part) : -1;
                fields.Add(new FieldDefinition(names[i], KindOf(type, i, part), typeIndex, members[i].Offset));
            }

            // The slots this class fills: new ones, and those of the parent it overrides, or leaves empty.
            bool hasObjects = HasMethods(owner);
            var virtuals = new List<VirtualMethod>();
            FunctionSymbol[] inherited = owner.Parent is { } above && HasMethods(above) ? above.VTable : [];
            for (int slot = 0; slot < owner.VTable.Length && hasObjects; slot++)
            {
                FunctionSymbol method = owner.VTable[slot];
                if (!method.IsAbstract && (slot >= inherited.Length || inherited[slot] != method))
                {
                    virtuals.Add(new VirtualMethod(slot, method.Index));
                }
            }

            var interfaces = new List<InterfaceImplementation>();
            foreach (StructSymbol contract in hasObjects ? owner.AllInterfaces : [])
            {
                interfaces.Add(new InterfaceImplementation(IndexOf(contract.Body), MethodsBehind(owner, contract)));
            }

            if (hasObjects && (owner.AllInterfaces.Any(i => i.Generic is { HasVariance: true }) || HasVariance(owner.Boxed?.Struct ?? owner)))
            {
                (_variant ??= []).Add(owner);
            }

            int stored = ModuleBinder.StoredCount(owner);
            int[] arguments = stored == 0 || owner.Type.HasParameter() ? [] : new int[stored];
            if (arguments.Length > 0)
            {
                _arguments.Add((owner, arguments));
            }

            return new TypeDefinition
            {
                Name = name,
                Kind = TypeKind.Class,
                Flags = owner.IsAbstract || !hasObjects ? TypeFlags.Abstract : TypeFlags.None,
                TypeArguments = arguments,
                Parent = parent,
                Size = type.Size,
                Alignment = Math.Max(1, type.Alignment),
                Fields = [.. fields],
                VTableLength = owner.VTable.Length,
                VirtualMethods = [.. virtuals],
                Interfaces = [.. interfaces],
            };
        }
    }

    private static bool IsCompareJump(OpCode op) => OpCodeInfo.Get(op).Format == InstructionFormat.ABsC;

    private static bool HasImmediate(OpCode op) => op is >= OpCode.JmpEqK32 and <= OpCode.JmpGeSK32;

    private static int SizeOf(Ir ir, bool expanded) => ir.Kind switch
    {
        IrKind.Instruction => OpCodeInfo.Get(ir.Op).HasExtension ? 2 : 1,
        IrKind.Jump when expanded => HasImmediate(ir.Op) ? 3 : 2,
        IrKind.Jump => 1,
        IrKind.Switch => 1,
        _ => 0,
    };

    /// <summary>
    /// Allocates the registers, lays out the frame and writes the instructions. A fused compare-and-jump whose
    /// target is beyond its 16-bit offset becomes a comparison into a scratch register and a JmpIf.
    /// </summary>
    private static void Assemble(ModuleBuilder builder, string name, Signature signature, FunctionFlags flags, FunctionCode code)
    {
        List<Ir> ir = code.Code;
        (int[] slots, int count, int strong, int weak) = RegisterAllocator.Allocate(ir, code.Virtuals, code.Labels, code.Tables, code.Owned, code.Weak, code.Pairs, code.Regions);

        // Jumps too far for their 16-bit offset, found by repeating the layout; almost always none.
        HashSet<int>? expanded = null;
        int[] positionBuffer = ArrayPool<int>.Shared.Rent(ir.Count + code.Labels);
        Label[] labels = ArrayPool<Label>.Shared.Rent(Math.Max(code.Labels, 1));
        try
        {
            Write(builder, name, signature, flags, code, slots, count, strong, weak, positionBuffer, labels, ref expanded);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(positionBuffer);
            ArrayPool<Label>.Shared.Return(labels);
        }
    }

    private static void Write(
        ModuleBuilder builder, string name, Signature signature, FunctionFlags flags, FunctionCode code, int[] slots, int count, int strong, int weak,
        int[] positionBuffer, Label[] labels, ref HashSet<int>? expanded)
    {
        List<Ir> ir = code.Code;
        Span<int> positions = positionBuffer.AsSpan(0, ir.Count);
        Span<int> labelPositions = positionBuffer.AsSpan(ir.Count, code.Labels);
        bool changed = true;
        while (changed)
        {
            changed = false;
            int position = 0;
            for (int i = 0; i < ir.Count; i++)
            {
                positions[i] = position;
                if (ir[i].Kind == IrKind.Label)
                {
                    labelPositions[ir[i].Label] = position;
                }

                position += SizeOf(ir[i], expanded?.Contains(i) == true);
            }

            for (int i = 0; i < ir.Count; i++)
            {
                if (ir[i].Kind == IrKind.Jump && IsCompareJump(ir[i].Op) && expanded?.Contains(i) != true)
                {
                    int offset = labelPositions[ir[i].Label] - positions[i];
                    if (offset != (short)offset)
                    {
                        (expanded ??= []).Add(i);
                        changed = true;
                    }
                }
            }
        }

        int scratch = expanded is not null ? 2 : 0;
        int shared = Math.Max(signature.Parameters.Length, signature.Results.Length);
        var frame = new FrameLayout(shared, strong, weak, code.MemoryBytes, count + scratch, code.Window);
        HashSet<int> owned = code.Owned, weakOwned = code.Weak;
        int Map(int register) =>
            Registers.IsVirtual(register)
                ? (owned.Count > 0 && owned.Contains(register - Registers.VirtualBase) ? frame.FirstOwned
                    : weakOwned.Count > 0 && weakOwned.Contains(register - Registers.VirtualBase) ? frame.FirstWeak
                    : frame.FirstLocal) + slots[register - Registers.VirtualBase]
            : Registers.IsWindow(register) ? frame.FirstWindow + register - Registers.WindowBase
            : register;

        FunctionBuilder function = builder.DefineFunction(name, signature, frame, flags);
        if (code.MemoryRefs.Count > 0)
        {
            function.MemoryRefs = [.. code.MemoryRefs.Order()];
        }

        for (int i = 0; i < code.Labels; i++)
        {
            labels[i] = function.DefineLabel();
        }

        int first = frame.FirstLocal + count, second = first + 1;

        // The parts of code that each region protects: a region closed around a copy of a finally has several.
        List<(int Region, Label Start, Label End)>? segments = code.Regions.Count > 0 ? [] : null;
        Dictionary<int, (Label Label, int Position)>? open = segments is null ? null : [];
        for (int i = 0; i < ir.Count; i++)
        {
            Ir instruction = ir[i];
            (Operand a, Operand b, Operand c) = Registers.Operands(instruction.Op);
            int A = Registers.IsRegister(a) ? Map(instruction.A) : instruction.A;
            int B = Registers.IsRegister(b) ? Map(instruction.B) : instruction.B;
            int C = Registers.IsRegister(c) ? Map(instruction.C) : instruction.C;
            switch (instruction.Kind)
            {
                case IrKind.Line:
                    function.SetLine(instruction.A);
                    break;
                case IrKind.Keep or IrKind.Catch:
                    break;
                case IrKind.Region when instruction.B == 1:
                {
                    Label start = function.DefineLabel();
                    function.Mark(start);
                    open![instruction.A] = (start, positions[i]);
                    break;
                }

                case IrKind.Region:
                {
                    (Label start, int from) = open![instruction.A];
                    open.Remove(instruction.A);
                    if (positions[i] > from)
                    {
                        Label end = function.DefineLabel();
                        function.Mark(end);
                        segments!.Add((instruction.A, start, end));
                    }

                    break;
                }

                case IrKind.Label:
                    function.Mark(labels[instruction.Label]);
                    break;
                case IrKind.Jump when expanded?.Contains(i) == true:
                    WriteExpanded(function, instruction.Op, A, B, labels[instruction.Label], first, second);
                    break;
                case IrKind.Jump:
                    function.EmitJump(instruction.Op, labels[instruction.Label], A, B);
                    break;
                case IrKind.Switch:
                {
                    int[] table = code.Tables[(int)instruction.Wide];
                    var targets = new Label[table.Length - 1];
                    for (int t = 1; t < table.Length; t++)
                    {
                        targets[t - 1] = labels[table[t]];
                    }

                    function.EmitSwitch(A, targets, labels[table[0]]);
                    break;
                }
                default:
                    switch (OpCodeInfo.Get(instruction.Op).Format)
                    {
                        case InstructionFormat.ABx when instruction.Op == OpCode.Panic && instruction.Wide == FunctionEmitter.UnreachableMessage:
                            function.EmitWide(OpCode.Panic, 0, builder.AddLiteral(UnreachableText));
                            break;
                        case InstructionFormat.ABx or InstructionFormat.AsBx or InstructionFormat.Ax:
                            function.EmitWide(instruction.Op, A, unchecked((int)instruction.Wide));
                            break;
                        case InstructionFormat.AW or InstructionFormat.ABCW:
                            function.EmitExtended(instruction.Op, unchecked((ulong)instruction.Wide), A, B, C);
                            break;
                        default:
                            function.Emit(instruction.Op, A, B, C);
                            break;
                    }

                    break;
            }
        }

        if (segments is { Count: > 0 })
        {
            WriteHandlers(function, code, segments, labels, Map);
        }
    }

    /// <summary>
    /// The table of handlers: for each part of a region, its handlers in order. Inner regions come first, since
    /// the VM takes the first entry that covers the instruction and catches the exception.
    /// </summary>
    private static void WriteHandlers(FunctionBuilder function, FunctionCode code, List<(int Region, Label Start, Label End)> segments, Label[] labels, Func<int, int> map)
    {
        foreach ((int region, Label start, Label end) in segments.OrderByDescending(s => code.Regions[s.Region].Depth))
        {
            foreach ((int label, int type, int register) in code.Regions[region].Handlers)
            {
                function.AddHandler(start, end, labels[label], type, map(register));
            }
        }
    }

    private static void WriteExpanded(FunctionBuilder function, OpCode op, int a, int b, Label target, int scratch, int constant)
    {
        bool negate = false;
        OpCode compare;
        int left = a, right = b;
        if (HasImmediate(op))
        {
            function.EmitWide(OpCode.LoadK32, constant, (short)b);
            right = constant;
            (compare, bool swap) = op switch
            {
                OpCode.JmpEqK32 => (OpCode.Eq32, false),
                OpCode.JmpNeK32 => (OpCode.Ne32, false),
                OpCode.JmpLtSK32 => (OpCode.LtS32, false),
                OpCode.JmpLeSK32 => (OpCode.LeS32, false),
                OpCode.JmpGtSK32 => (OpCode.LtS32, true),
                _ => (OpCode.LeS32, true),
            };
            if (swap)
            {
                (left, right) = (right, left);
            }
        }
        else
        {
            (compare, negate) = op switch
            {
                OpCode.JmpEq32 => (OpCode.Eq32, false),
                OpCode.JmpNe32 => (OpCode.Ne32, false),
                OpCode.JmpLtS32 => (OpCode.LtS32, false),
                OpCode.JmpLeS32 => (OpCode.LeS32, false),
                OpCode.JmpLtU32 => (OpCode.LtU32, false),
                OpCode.JmpLeU32 => (OpCode.LeU32, false),
                OpCode.JmpEq64 => (OpCode.Eq64, false),
                OpCode.JmpNe64 => (OpCode.Ne64, false),
                OpCode.JmpLtS64 => (OpCode.LtS64, false),
                OpCode.JmpLeS64 => (OpCode.LeS64, false),
                OpCode.JmpLtU64 => (OpCode.LtU64, false),
                OpCode.JmpLeU64 => (OpCode.LeU64, false),
                OpCode.JmpEqF32 => (OpCode.EqF32, false),
                OpCode.JmpNeF32 => (OpCode.NeF32, false),
                OpCode.JmpLtF32 => (OpCode.LtF32, false),
                OpCode.JmpLeF32 => (OpCode.LeF32, false),
                OpCode.JmpNotLtF32 => (OpCode.LtF32, true),
                OpCode.JmpNotLeF32 => (OpCode.LeF32, true),
                OpCode.JmpEqF64 => (OpCode.EqF64, false),
                OpCode.JmpNeF64 => (OpCode.NeF64, false),
                OpCode.JmpLtF64 => (OpCode.LtF64, false),
                OpCode.JmpLeF64 => (OpCode.LeF64, false),
                OpCode.JmpNotLtF64 => (OpCode.LtF64, true),
                _ => (OpCode.LeF64, true),
            };
        }

        function.Emit(compare, scratch, left, right);
        function.EmitJump(negate ? OpCode.JmpIfNot : OpCode.JmpIf, target, scratch);
    }
}
