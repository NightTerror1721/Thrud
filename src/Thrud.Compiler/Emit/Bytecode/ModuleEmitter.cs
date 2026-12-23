using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Thrud.Compiler.Binding;
using Thrud.Compiler.Lowering;
using Thrud.Compiler.Metadata;
using Thrud.Compiler.Symbols;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>Writes a bound and lowered module as a module file, through the <see cref="ModuleBuilder"/> of the runtime.</summary>
internal static partial class ModuleEmitter
{
    /// <summary>
    /// Writes the modules of a compilation. Their files are finished together, at the end: only then is it known what
    /// each one gives to the others.
    /// </summary>
    /// <param name="references">The modules compiled before that these use.</param>
    /// <param name="runOthers">To write metadata, the functions that can run code of modules not known; null for files without it.</param>
    /// <param name="package">The one that the modules are of, those of the host apart.</param>
    public static byte[][] Emit(
        IReadOnlyList<(BoundModule Module, List<LoweredFunction> Functions, LoweredFunction? Initializer)> modules, IReadOnlyList<ModuleSymbol> references, HashSet<FunctionSymbol>? runOthers, string? package)
    {
        var session = new Session();
        var outputs = new Output[modules.Count];
        for (int i = 0; i < outputs.Length; i++)
        {
            ModuleSymbol module = modules[i].Module.Module;
            outputs[i] = new Output(module, session) { Package = module.PackageIn(package) };
            session.Sources.TryAdd(module.Tree.Source, module.Name);
            session.Outputs.TryAdd(module, outputs[i]);
        }

        if (runOthers is not null || references.Count > 0)
        {
            Describe(outputs, references, runOthers, session);
        }

        foreach (Output output in outputs)
        {
            DefineTypes(output);
        }

        for (int i = 0; i < outputs.Length; i++)
        {
            Emit(outputs[i], modules[i].Functions, modules[i].Initializer);
        }

        foreach (Output output in outputs)
        {
            output.Publish();
            if (output.Module.Attributes.Count > 0)
            {
                output.Builder.Attributes = [.. output.Module.Attributes.OrderBy(a => a.Position).Select(a => DefinitionOf(output.Module, a))];
            }
        }

        if (outputs is [{ Module.HasOthers: true }, ..])
        {
            foreach (Output output in outputs)
            {
                output.Types.GiveShapes();
            }
        }

        return Array.ConvertAll(outputs, o => o.Builder.Build());
    }

    /// <summary>
    /// Gives each file its metadata, if it has it, and what it depends on of others that have it, those of the same
    /// compilation among them: each file can be compiled again alone.
    /// </summary>
    private static void Describe(Output[] outputs, IReadOnlyList<ModuleSymbol> references, HashSet<FunctionSymbol>? runOthers, Session session)
    {
        var dependencies = new Dependencies();
        foreach (ModuleSymbol module in references)
        {
            session.Sources.TryAdd(module.Tree.Source, module.Name);
            session.Declarations.Add(module.Name, module.Reference!.Declarations.Value);
            dependencies.Add(module.Name, module.Reference.Outline);
        }

        foreach (Output output in outputs)
        {
            ModuleSymbol module = output.Module;
            Outline outline = Outline.Of(module.Tree);
            dependencies.Add(module.Name, outline);
            if (runOthers is not null)
            {
                ModuleMetadata metadata = Declarations.MetadataOf(module, output.Package, outline, runOthers.Contains, TypeTable.CompiledInOf);
                output.Builder.Metadata = metadata;
                session.Declarations.Add(module.Name, metadata.Declarations.ToDictionary(d => d.Name, d => d.Hash, StringComparer.Ordinal));
            }
        }

        foreach (Output output in outputs)
        {
            IEnumerable<(string Module, string Key)> used = dependencies.Of(output.Module.Name, output.Module.Tree);
            if (output.Module.Attributes.Exists(a => a.Class is not null))
            {
                // The file has the arguments of their constructors, though it calls none.
                used = used.Concat(output.Module.Attributes.Where(a => a.Class is not null && a.Class.Module != output.Module)
                    .Select(a => (a.Class!.Module!.Name, "fn " + Declarations.NameOf(a.Constructor!)))).Distinct();
            }

            foreach (IGrouping<string, (string Module, string Key)> of in used.GroupBy(d => d.Module))
            {
                (ulong Name, ulong Hash)[] known = [.. of.Select(d => (ModuleMetadata.HashOf(d.Key), session.HashOf(of.Key, d.Key))).Where(d => d.Item2 != 0)];
                if (known.Length > 0)
                {
                    output.Builder.DependOn(of.Key, known);
                }
            }
        }
    }

    /// <summary>What the modules written together share.</summary>
    private sealed class Session
    {
        public Dictionary<ModuleSymbol, Output> Outputs { get; } = [];

        /// <summary>The names of the modules, by their files.</summary>
        public Dictionary<Text.SourceText, string> Sources { get; } = [];

        /// <summary>The hashes of the types that some module imports.</summary>
        public Dictionary<TypeSymbol, ulong> Layouts { get; } = [];

        /// <summary>For the modules with metadata, by name: the hashes of their declarations.</summary>
        public Dictionary<string, Dictionary<string, ulong>> Declarations { get; } = new(StringComparer.Ordinal);

        /// <summary>The hash of a declaration; 0 for one of a module without metadata, or that is not among its declarations.</summary>
        public ulong HashOf(string module, string declaration) => Declarations.GetValueOrDefault(module)?.GetValueOrDefault(declaration) ?? 0;
    }

    /// <summary>A module file while it is written.</summary>
    private sealed class Output
    {
        private readonly Session _session;
        private readonly Dictionary<Symbol, int> _imports = [];
        private readonly Dictionary<FunctionSymbol, int> _hostImports = [];
        private readonly System.Text.StringBuilder _text = new();

        /// <summary>What other modules import of this one; null for nothing.</summary>
        private HashSet<Symbol>? _used;

        public Output(ModuleSymbol module, Session session)
        {
            Module = module;
            _session = session;
            Builder = new ModuleBuilder(module.Name) { SourceName = module.Tree.Source.Path };
            Types = new TypeTable(this);
        }

        public ModuleSymbol Module { get; }

        public string Package { get; init; } = "";

        public ModuleBuilder Builder { get; }

        public TypeTable Types { get; }

        /// <summary>The import of a function of the host, resolved once when the module loads, by module, name and signature.</summary>
        public int HostIndexOf(FunctionSymbol function)
        {
            if (!_hostImports.TryGetValue(function, out int index))
            {
                index = Builder.ImportHostFunction(function.HostModule!, function.Name, SignatureOf(function, _text));
                _hostImports.Add(function, index);
            }

            return index;
        }

        /// <summary>
        /// The import of a function or a global of another module, resolved once too, by module, name and signature, or
        /// kind: the call that results costs what one of the module costs.
        /// </summary>
        public int ImportOf(Symbol symbol)
        {
            if (!_imports.TryGetValue(symbol, out int index))
            {
                if (symbol is FunctionSymbol function)
                {
                    ModuleSymbol home = function.Code.Module!;
                    string name = home.HasMetadata && Declarations.IsPublished(function.Code) ? Declarations.NameOf(function.Code)
                        : _session.Outputs.TryGetValue(home, out Output? output) ? output.NameFor(function.Code)
                        : throw new InvalidOperationException($"'{home.Name}', compiled before, does not publish '{function.Code.ExportName}'.");
                    index = Builder.ImportFunction(home.Name, name, SignatureOf(function.Code, _text), _session.HashOf(home.Name, "fn " + name));
                }
                else
                {
                    var global = (GlobalSymbol)symbol;
                    if (global.IsShared)
                    {
                        // Of no module: the first one loaded that defines it.
                        symbol = global.Original ?? global;
                        if (_imports.TryGetValue(symbol, out index))
                        {
                            return index;
                        }

                        index = Builder.ImportGlobal("", ModuleEmitter.NameOf(global), ModuleEmitter.KindOf(global));
                    }
                    else
                    {
                        string name = ModuleEmitter.NameOf(global);
                        index = Builder.ImportGlobal(global.Module!.Name, name, ModuleEmitter.KindOf(global), _session.HashOf(global.Module.Name, "let " + name));
                        Use(global.Module, global);
                    }
                }

                _imports.Add(symbol, index);
            }

            return index;
        }

        /// <summary>The import of a type that another module declares.</summary>
        public int ImportOf(StructSymbol structure, TypeSymbol type)
        {
            if (!_session.Layouts.TryGetValue(type, out ulong hash))
            {
                hash = TypeTable.LayoutOf(structure, type).ComputeLayoutHash();
                _session.Layouts.Add(type, hash);
            }

            Use(structure.Module!, structure);
            return Builder.ImportType(structure.Module!.Name, structure.Name, hash);
        }

        /// <summary>The index of a function in the code of this module.</summary>
        public int IndexOf(FunctionSymbol function)
        {
            function = Module.Own(function);
            return function.Code.Module is { } home && home != Module ? ImportOf(function) : function.Index;
        }

        /// <summary>
        /// The name of a function in the file: with the module that declares it, for code of a generic of another one,
        /// whose lines are those of that file.
        /// </summary>
        public string NameOf(FunctionSymbol function) =>
            Module.HasOthers && function.Source is { } source && source != Module.Tree.Source && _session.Sources.TryGetValue(source, out string? name)
                ? $"{name}::{function.ExportName}"
                : function.ExportName;

        private void Use(ModuleSymbol home, Symbol symbol)
        {
            // One with metadata publishes all.
            if (!home.HasMetadata)
            {
                (_session.Outputs[home]._used ??= []).Add(symbol);
            }
        }

        /// <summary>
        /// The name by which other modules import a function of this one: its own, unless another that they import has it
        /// too, as those that the compiler makes for types with the same name.
        /// </summary>
        private string NameFor(FunctionSymbol function)
        {
            _names ??= [];
            if (_names.TryGetValue(function, out string? known))
            {
                return known;
            }

            string name = function.ExportName;
            for (int i = 2; !_taken.Add(name) && !function.IsPublic; i++)
            {
                name = $"{function.ExportName}#{i}";
            }

            _names.Add(function, name);
            return name;
        }

        private Dictionary<FunctionSymbol, string>? _names;

        private readonly HashSet<string> _taken = new(StringComparer.Ordinal);

        /// <summary>Lets the modules that use something of this one import it.</summary>
        public void Publish()
        {
            foreach ((FunctionSymbol function, string name) in _names ?? [])
            {
                if (!function.IsPublic)
                {
                    Builder.PublishFunction(function.Index, name);
                }
            }

            if (Module.HasMetadata)
            {
                PublishAll();
                return;
            }

            foreach (Symbol symbol in _used ?? [])
            {
                switch (symbol)
                {
                    case GlobalSymbol { IsPublic: false } global:
                        Builder.PublishGlobal(Module.Globals.IndexOf(global));
                        break;
                    case StructSymbol structure:
                        Builder.Publish(Types.IndexOf(structure.IsClass ? structure.Body : structure.Type), structure.IsPublic);
                        break;
                }
            }
        }

        /// <summary>
        /// The same for modules compiled later, of which nothing is known: with generic code of this one they can use
        /// what is private too.
        /// </summary>
        private void PublishAll()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (FunctionSymbol function in Module.Functions)
            {
                if (Declarations.IsPublished(function) && names.Add(Declarations.NameOf(function)) && !function.IsPublic)
                {
                    Builder.PublishFunction(function.Index, Declarations.NameOf(function));
                }
            }

            for (int i = 0; i < Module.Globals.Count; i++)
            {
                if (!Module.Globals[i].IsPublic && !Module.Globals[i].IsShared)
                {
                    Builder.PublishGlobal(i);
                }
            }

            foreach (StructSymbol structure in Module.Structs)
            {
                if (HasDefinition(structure) && !structure.IsOfLibrary)
                {
                    Builder.Publish(Types.IndexOf(structure.IsClass ? structure.Body : structure.Type), structure.IsPublic);
                }
            }
        }
    }

    private static AttributeDefinition DefinitionOf(ModuleSymbol module, KeptAttribute attribute)
    {
        // Generic code has an index in its instances only, and the storage of a property that is used without a call, none.
        int function = attribute.On is FunctionSymbol { Generic: null } code && code.Module == module && code.Index < module.Functions.Count && module.Functions[code.Index] == code ? code.Index : -1;
        string name = attribute.On switch
        {
            null => "",
            FunctionSymbol f => f.ExportName,
            GlobalSymbol { Owner: { } owner } => $"{owner.Name}.{attribute.On.Name}",
            FieldSymbol f => $"{f.Owner.Name}.{f.Name}",
            PropertySymbol p => $"{p.Owner.ExportPrefix}.{p.Name}",
            EnumCaseSymbol c => $"{c.Owner.Name}.{c.Name}",
            EventSymbol { Owner: { } owner } => $"{owner.Name}.{attribute.On.Name}",
            Symbol other => other.Name,
        };
        return new AttributeDefinition(attribute.Target, name, attribute.Parameter, function, attribute.Class?.Module?.Name ?? "", attribute.Name, attribute.Arguments);
    }

    private static string NameOf(GlobalSymbol global) => global.IsShared ? $"{SharedNames.Of(global.Owner!.Type)}.{global.Name}" : global.Owner is { } owner ? $"{owner.Name}.{global.Name}" : global.Name;

    /// <summary>
    /// Whether the file of its module defines a type: a generic one has its instances where something needs them, and an
    /// enum without data is an integer.
    /// </summary>
    private static bool HasDefinition(StructSymbol structure) => !structure.IsGenericDefinition && (structure.IsClass || structure.Type.IsAggregate);

    private static void DefineTypes(Output output)
    {
        TypeTable types = output.Types;
        foreach (StructSymbol structure in output.Module.Structs)
        {
            if (HasDefinition(structure))
            {
                // A class is defined by the data of its objects.
                types.IndexOf(structure.IsClass ? structure.Body : structure.Type);
            }
        }
    }

    private static void Emit(Output output, IReadOnlyList<LoweredFunction> functions, LoweredFunction? initializer)
    {
        ModuleSymbol module = output.Module;
        ModuleBuilder builder = output.Builder;
        TypeTable types = output.Types;
        foreach (GlobalSymbol global in module.Globals)
        {
            byte[] initial = global.Initializer?.Constant is { } value ? Bytes(value, global.Type.Size) : [];
            int typeIndex = global.Type.IsAggregate ? types.IndexOf(global.Type) : -1;
            global.Offset = builder.DefineGlobal(NameOf(global), KindOf(global), typeIndex, global.IsPublic, initial, (global.Type.Size, Math.Max(1, global.Type.Alignment)), global.IsShared);
        }

        // A function can release what a caller borrows only through storage that others reach: objects, arrays
        // and globals, which come in as a parameter or a result if not through a class or a global, or through
        // the environment of a closure.
        if (module.HasOthers || module.Structs.Any(s => s.IsClass) || module.Globals.Any(g => g.Type.HasReferences) || module.Functions.Any(f => f.Closure is not null)
            || module.Functions.Any(f => f.ReturnType.HasReferences || f.Parameters.Any(p => p.Type.HasReferences) || f.This is { Type.HasReferences: true }))
        {
            ReferenceWrites.Compute(functions, module);
        }

        var signature = new System.Text.StringBuilder();
        var emitter = new FunctionEmitter(module.Tree.Source) { Module = module, ImportedIndexOf = output.ImportOf, ImportedGlobalIndexOf = output.ImportOf, TypeIndexOf = types.IndexOf, TestOf = types.TestOf, LiteralIndexOf = builder.AddLiteral, HostIndexOf = output.HostIndexOf };
        foreach (LoweredFunction function in functions)
        {
            FunctionSymbol symbol = function.Function!;
            FunctionCode code = emitter.Emit(function);
            Assemble(builder, output.NameOf(symbol), SignatureOf(symbol, signature), (symbol.IsPublic ? FunctionFlags.Public : FunctionFlags.None) | (symbol.IsCoroutine ? FunctionFlags.Coroutine : FunctionFlags.None), code);
        }

        if (initializer is not null)
        {
            FunctionCode code = emitter.Emit(initializer);
            builder.Initializer = module.Functions.Count;
            Assemble(builder, "<init>", Signature.Parse("() -> ()"), FunctionFlags.None, code);
        }

        if (module.LevelOf is { } levelOf)
        {
            builder.Reflection = new ReflectionWriter(output, levelOf).Write();
        }

        types.Complete();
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
    private sealed class TypeTable(Output output)
    {
        private readonly ModuleBuilder _builder = output.Builder;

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
                index = _builder.DefineType(output.Module.HasOthers
                    ? new TypeDefinition { Name = $"{SharedNames.Of(value.Type)}.<is>", Kind = TypeKind.Interface, Flags = TypeFlags.Shared }
                    : new TypeDefinition { Name = $"{value.Name}.<is>", Kind = TypeKind.Interface });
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
                            _builder.AddImplementation(index, new InterfaceImplementation(_indexes[contract.Body], MethodsBehind(type, own)));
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
                            _builder.AddImplementation(index, new InterfaceImplementation(test, []));
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Says what each type with <c>in T</c> or <c>out T</c> of the module is, and each one that it tests for: the
        /// module that writes a class does not know with which others an object of it will be seen.
        /// </summary>
        public void GiveShapes()
        {
            var shapes = new TypeShapes();
            var found = new SortedDictionary<int, List<int>>();
            foreach ((TypeSymbol used, int index) in _indexes)
            {
                if (used.Struct is { IsClass: true } type && (type.Boxed?.Struct ?? type) is { Generic.HasVariance: true } value)
                {
                    Add(index, value);
                }
            }

            foreach ((StructSymbol tested, int index) in _tests ?? [])
            {
                Add(index, tested);
            }

            foreach ((int index, List<int> known) in found)
            {
                _builder.SetShapes(index, [.. known]);
            }

            _builder.Shapes = shapes.All;

            void Add(int index, StructSymbol type)
            {
                if (!found.TryGetValue(index, out List<int>? known))
                {
                    found.Add(index, known = []);
                }

                int shape = shapes.Of(type.Type);
                if (!known.Contains(shape))
                {
                    known.Add(shape);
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
        private int[] MethodsBehind(StructSymbol owner, StructSymbol contract)
        {
            List<FunctionSymbol> required = [.. contract.Members.OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method)];
            int[] behind = new int[required.Count];
            for (int i = 0; i < behind.Length; i++)
            {
                FunctionSymbol implementation = output.Module.Own(owner.Implementations.TryGetValue(required[i], out FunctionSymbol? found) ? found : required[i]);
                behind[i] = implementation.Owner is { IsInterface: false } && implementation.IsVirtual ? ~implementation.Slot : output.IndexOf(implementation);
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
                    index = _builder.ImportType(Thrud.Runtime.StandardTypes.ModuleName, standard);
                    _indexes.Add(type, index);
                    return index;
                }

                if (type.IsString)
                {
                    index = _builder.ImportType(Thrud.Runtime.StandardTypes.ModuleName, "string");
                    _indexes.Add(type, index);
                    return index;
                }

                TypeFlags flags = TypeFlags.None;
                string name = type.Struct?.Name ?? type.Name;
                if (output.Module.HasOthers && !type.IsArray)
                {
                    if (type.Struct is { Generic: null, IsOfLibrary: false, Module: { IsDeclarations: false } home } declared)
                    {
                        if (home != output.Module)
                        {
                            index = output.ImportOf(declared, type);
                            _indexes.Add(type, index);
                            return index;
                        }
                    }
                    else if (type.Struct is not { IsOfModule: true })
                    {
                        flags = TypeFlags.Shared;
                        name = SharedNames.Of(type);
                    }
                }

                index = _builder.DefineType(Definition(type, name, NamesOf(type), flags));
                _indexes.Add(type, index);
            }

            return index;
        }

        /// <summary>The types that the file has until now, with their indexes.</summary>
        public KeyValuePair<TypeSymbol, int>[] Defined => [.. _indexes];

        private static string[] NamesOf(TypeSymbol type) => [.. Enumerable.Range(0, type.Members.Count).Select(type.PartName)];

        /// <summary>
        /// A type with no more than what the modules that import it depend on, which the definition that its own module
        /// writes has too: that one may not be made yet.
        /// </summary>
        public static TypeDefinition LayoutOf(StructSymbol structure, TypeSymbol type)
        {
            if (structure.IsInterface)
            {
                return new TypeDefinition { Name = structure.Name, Kind = TypeKind.Interface, Methods = MethodsOf(structure) };
            }

            string[] names = NamesOf(type);
            var fields = new List<FieldDefinition>();
            IReadOnlyList<Member> members = type.Members;
            for (int i = structure.IsClass ? structure.FieldBase : 0; i < members.Count; i++)
            {
                if (members[i].Type is { Size: > 0 } part)
                {
                    fields.Add(new FieldDefinition(names[i], KindOf(type, i, part), -1, members[i].Offset));
                }
            }

            return new TypeDefinition
            {
                Name = structure.Name,
                Kind = structure.IsClass ? TypeKind.Class : TypeKind.Struct,
                Size = type.Size,
                Alignment = Math.Max(1, type.Alignment),
                Fields = [.. fields],
                VTableLength = structure.IsClass ? structure.VTableLength : 0,
                CompiledIn = CompiledInOf(structure),
            };
        }

        /// <summary>
        /// What code of other modules has of a type besides its layout: which constructors it does not call and which it
        /// calls after giving the fields their values, and the initial values of a struct without a written constructor.
        /// </summary>
        public static string? CompiledInOf(StructSymbol structure)
        {
            if (structure is not { Generic: null, Module.HasOthers: true, IsEnum: false })
            {
                return null;
            }

            if (structure.IsClass)
            {
                return string.Concat(structure.Constructors.Select(c => c.IsEmptyConstructor ? 'e' : c.IsOpen ? 'o' : 'c'));
            }

            return structure.AutomaticConstructor is null ? null
                : string.Join('\n', structure.Fields.Select(f => ModuleBinder.InitialValue(f) is { } value ? structure.Source!.Text.AsSpan(value.Span.Start, value.Span.Length).ToString() : ""));
        }

        private static InterfaceMethodDefinition[] MethodsOf(StructSymbol contract)
        {
            var signature = new System.Text.StringBuilder();
            return [.. contract.Members.OfType<FunctionSymbol>().Where(f => f.FunctionKind == FunctionKind.Method)
                .Select(m => new InterfaceMethodDefinition(m.Name, SignatureOf(m, signature, withThis: false)))];
        }

        private TypeDefinition Definition(TypeSymbol type, string name, string[] names, TypeFlags flags)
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
                return ClassDefinition(type, owner, name, names, flags);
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
                Flags = flags | HashesOf(type.Struct),
                Size = type.Size,
                Alignment = Math.Max(1, type.Alignment),
                Fields = [.. fields],
                CompiledIn = type.Struct is { } structure ? CompiledInOf(structure) : null,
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
        private bool HasMethods(StructSymbol type) => type.Boxed is null ? type.Generic is null || output.Module.IsLive(type) : type.HasBoxes;

        /// <summary>
        /// A class in a hierarchy: its parent, its own fields, the slots it fills and the methods behind its
        /// interfaces; or an interface, with the signatures of its methods.
        /// </summary>
        private TypeDefinition ClassDefinition(TypeSymbol type, StructSymbol owner, string name, string[] names, TypeFlags flags)
        {
            if (owner.IsInterface)
            {
                return new TypeDefinition
                {
                    Name = name,
                    Kind = TypeKind.Interface,
                    Flags = flags,
                    Methods = MethodsOf(owner),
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
                    virtuals.Add(new VirtualMethod(slot, output.IndexOf(method)));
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
                Flags = flags | (owner.IsAbstract || !hasObjects ? TypeFlags.Abstract : TypeFlags.None),
                TypeArguments = arguments,
                Parent = parent,
                Size = type.Size,
                Alignment = Math.Max(1, type.Alignment),
                Fields = [.. fields],
                VTableLength = owner.VTable.Length,
                VirtualMethods = [.. virtuals],
                Interfaces = [.. interfaces],
                CompiledIn = CompiledInOf(owner),
            };
        }
    }

    /// <summary>
    /// For a map or a set whose keys the script hashes: whether a copy, with copies of the keys, has the same hashes.
    /// Nothing for keys that the runtime hashes, or whose class is only known by the object, which it asks.
    /// </summary>
    private static TypeFlags HashesOf(StructSymbol? type)
    {
        if (type?.MapKey is not { HasReferences: true } key || ModuleBinder.IsPlainKey(key))
        {
            return TypeFlags.None;
        }

        return !key.IsReference ? (HashesObjects(key) ? TypeFlags.HashesObjects : TypeFlags.KeepsHashes)
            : HashesObjects(key) ? TypeFlags.None : TypeFlags.KeepsHashes;

        // A type with its own hash makes it from what it holds.
        static bool HashesObjects(TypeSymbol type) =>
            type.IsNullable ? HashesObjects(type.NonNull)
            : type.IsReference ? !type.IsString && type.Class is not { IsInterface: false, Hashing: not null }
            : type.Struct is { Hashing: not null } ? false
            : type.IsTuple ? type.Elements.Any(HashesObjects)
            : type.IsFixedArray ? HashesObjects(type.ElementType!)
            : type.Struct is { } structure && (structure.Fields.Exists(f => HashesObjects(f.Type)) || structure.Cases.Exists(c => c.Fields.Any(f => HashesObjects(f.Type))));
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
