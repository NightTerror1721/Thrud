using System.Runtime.InteropServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>
/// Puts a group of modules into an instance: lays out their types, resolves their imports and builds the
/// tables that instructions index. See docs/modules.md, "Linking".
/// </summary>
internal sealed unsafe class Linker(Instance instance)
{
    private readonly NativeBlocks _blocks = instance.Blocks;
    private readonly Dictionary<string, Draft> _drafts = [];

    /// <summary>The module and the index of each descriptor, made the first time that one is looked for.</summary>
    private Dictionary<nint, (Draft Draft, int Index)>? _definitions;

    /// <summary>The shared types made while linking these modules.</summary>
    private readonly List<string> _made = [];

    /// <summary>The shared globals that these modules brought.</summary>
    private readonly List<string> _madeGlobals = [];

    /// <summary>The conversions that these modules brought.</summary>
    private readonly List<(string From, nint To)> _madeConversions = [];

    /// <summary>The classes made while linking these modules, of which <see cref="Instance.Implementations"/> keeps the interfaces.</summary>
    private readonly List<nint> _madeClasses = [];

    /// <summary>What the shared types that were there before had, for those that get interfaces.</summary>
    private readonly List<(nint Type, bool IsAbstract, nint VTable, nint Interfaces, Implementation[] Implementations)> _changed = [];

    /// <exception cref="ModuleLoadException">They do not fit; the instance can go on, and load others, as if they had never come.</exception>
    public LinkedModule[] Link(ReadOnlySpan<ThrudModule> modules)
    {
        try
        {
            return LinkAll(modules);
        }
        catch
        {
            Undo();
            throw;
        }
    }

    /// <summary>Shared types are found by their name, so none can stay half made, or with methods of a module that was not loaded.</summary>
    private void Undo()
    {
        foreach (string name in _made)
        {
            instance.SharedTypes.Remove(name);
        }

        foreach (string name in _madeGlobals)
        {
            instance.SharedGlobals.Remove(name);
        }

        foreach ((string from, nint to) in _madeConversions)
        {
            instance.Conversions[from].Remove(to);
        }

        for (int i = _changed.Count - 1; i >= 0; i--)
        {
            (nint address, bool isAbstract, nint table, nint interfaces, Implementation[] implementations) = _changed[i];
            var type = (TypeDescriptor*)address;
            type->VTable = (RuntimeFunction**)table;
            type->IsAbstract = isAbstract;
            type->Interfaces = (InterfaceEntry*)interfaces;
            type->InterfaceCount = implementations.Length;
            instance.Implementations[address] = implementations;
        }

        // Last: the loop above also goes over these.
        foreach (nint address in _madeClasses)
        {
            instance.Implementations.Remove(address);
        }
    }

    private LinkedModule[] LinkAll(ReadOnlySpan<ThrudModule> modules)
    {
        // Every symbol of every module first, so that they can refer to each other in any order.
        var order = new List<Draft>();
        foreach (ThrudModule module in modules)
        {
            ArgumentNullException.ThrowIfNull(module);
            module.ThrowIfDisposed();
            if (module.Name == StandardTypes.ModuleName || instance.FindModule(module.Name) is not null)
            {
                throw new ModuleLoadException($"There is already a module called '{module.Name}'.");
            }

            var draft = new Draft(module, _blocks.Allocate<ModuleContext>(1));
            if (!_drafts.TryAdd(module.Name, draft))
            {
                throw new ModuleLoadException($"The module '{module.Name}' appears twice.");
            }

            order.Add(draft);
        }

        foreach (Draft draft in order)
        {
            CheckDeclarations(draft);
        }

        foreach (Draft draft in order)
        {
            CreateSymbols(draft);
        }

        foreach (Draft draft in order)
        {
            for (int i = 0; i < draft.Types.Length; i++)
            {
                ResolveType(draft, i);
            }

            for (int i = 0; i < draft.Module.Types.Count; i++)
            {
                SetTypeArguments(draft, i);
            }
        }

        foreach (Draft draft in order)
        {
            CreateGlobals(draft);
        }

        foreach (Draft draft in order)
        {
            ResolveFunctions(draft);
            ResolveGlobals(draft);
            CompleteFunctions(draft);
            CreateLiterals(draft);
        }

        foreach (Draft draft in order)
        {
            for (int i = 0; i < draft.Module.Types.Count; i++)
            {
                BuildMethods(draft, i);
            }
        }

        AddConverted(order);
        if (instance.Options.Verify)
        {
            foreach (Draft draft in order)
            {
                Verifier.Verify(draft.Module, index => ShapeOf(draft.Context->Types[index]));
            }
        }

        foreach (Draft draft in order)
        {
            instance.AddModule(draft.Linked);
        }

        return [.. order.Select(d => d.Linked)];
    }

    /// <summary>
    /// Checks that what the module has of others in its code is still as when it was compiled: first of all, so that
    /// the error is about that and not about what it causes.
    /// </summary>
    private void CheckDeclarations(Draft draft)
    {
        foreach (ImportDefinition import in draft.Module.Imports)
        {
            bool isList = import.Kind == ImportKind.Declarations;
            if (!isList && (import.Hash == 0 || import.Kind is ImportKind.Type or ImportKind.HostFunction))
            {
                continue;
            }

            // One that is missing is an error if something of it is imported.
            if ((_drafts.TryGetValue(import.Module, out Draft? other) ? other.Module : instance.FindModule(import.Module)?.Module) is not { } home)
            {
                continue;
            }

            if (!isList)
            {
                Check(ModuleMetadata.HashOf((import.Kind == ImportKind.Function ? "fn " : "let ") + import.Name), import.Hash, import.Name);
                continue;
            }

            foreach ((ulong name, ulong hash) in import.Declarations)
            {
                Check(name, hash, "something that it no longer has");
            }

            void Check(ulong name, ulong hash, string otherwise)
            {
                (string Name, ulong Hash) now = default;
                if (home.Declarations?.TryGetValue(name, out now) != true || now.Hash != hash)
                {
                    throw new ModuleLoadException(
                        $"'{draft.Module.Name}' was compiled with another version of '{home.Name}', where {(now.Name is { } known ? $"'{known[(known.IndexOf(' ') + 1)..]}'" : otherwise)} was not the same: compile it again.");
                }
            }
        }
    }

    private void CreateSymbols(Draft draft)
    {
        ThrudModule module = draft.Module;
        ModuleContext* context = draft.Context;
        context->Types = _blocks.AllocatePointers<TypeDescriptor>(draft.Types.Length);
        context->InterfaceCaches = _blocks.Allocate<InterfaceCache>(draft.Types.Length);
        new Span<InterfaceCache>(context->InterfaceCaches, draft.Types.Length).Fill(new InterfaceCache { Type = -1 });
        context->Functions = _blocks.AllocatePointers<RuntimeFunction>(draft.FunctionCount);
        Instruction* code = module.CodePointer;
        if (instance.Options.IsDebuggable)
        {
            code = _blocks.Allocate<Instruction>(module.CodeLength);
            module.Code.CopyTo(new Span<Instruction>(code, module.CodeLength));
        }

        RuntimeFunction* functions = _blocks.Allocate<RuntimeFunction>(module.Functions.Count);
        for (int i = 0; i < module.Functions.Count; i++)
        {
            FunctionDefinition definition = module.Functions[i];
            FrameLayout frame = definition.Frame;
            RuntimeFunction* f = functions + i;
            context->Functions[i] = f;
            f->Code = code + definition.CodeOffset;
            f->Module = context;
            f->FrameSize = frame.Size;
            f->Reach = frame.Size;
            f->IsCoroutine = definition.Flags.HasFlag(FunctionFlags.Coroutine);
            f->FirstOwned = frame.FirstOwned;
            f->StrongCount = frame.Strong;
            f->WeakCount = frame.Weak;
            f->FirstMemory = frame.FirstMemory;
            f->Cleanup = frame.Strong + frame.Weak + frame.MemoryWords;
            f->MemoryRefCount = definition.MemoryRefs.Length;
            f->MemoryWeakCount = definition.MemoryWeakRefs.Length;
            f->MemoryRefs = instance.CopyToBlocks(definition.MemoryRefs);
            f->MemoryWeakRefs = instance.CopyToBlocks(definition.MemoryWeakRefs);
            f->ParameterCount = definition.Signature.Parameters.Length;
            f->ResultCount = definition.Signature.Results.Length;
            f->Parameters = _blocks.Allocate<RegisterKind>(f->ParameterCount);
            definition.Signature.Parameters.CopyTo(new Span<RegisterKind>(f->Parameters, f->ParameterCount));
            f->Results = _blocks.Allocate<RegisterKind>(f->ResultCount);
            definition.Signature.Results.CopyTo(new Span<RegisterKind>(f->Results, f->ResultCount));
            f->Id = instance.AddFunction(draft.Linked, definition);
        }

        context->Constants = (byte**)_blocks.AllocatePointers<byte>(module.ConstantCount);
        for (int i = 0; i < module.ConstantCount; i++)
        {
            context->Constants[i] = module.ConstantPointer(i);
        }
    }

    private static TypeShape ShapeOf(TypeDescriptor* type) =>
        new(type->Kind, type->IsAbstract, new ReadOnlySpan<FieldSlot>(type->Fields, type->FieldCount).ToArray());

    // ---- Types ----

    /// <summary>Returns the descriptor of a type of a module, building it and those it needs if necessary.</summary>
    private TypeDescriptor* ResolveType(Draft draft, int index)
    {
        ref TypeState state = ref draft.Types[index];
        TypeDescriptor** slot = &draft.Context->Types[index];
        if (state == TypeState.Done)
        {
            return *slot;
        }

        string name = draft.TypeName(index);
        if (state == TypeState.InProgress)
        {
            throw new ModuleLoadException($"The type '{name}' contains or inherits from itself.");
        }

        state = TypeState.InProgress;
        int own = draft.Module.Types.Count;
        if (index >= own)
        {
            *slot = ImportType(draft, draft.TypeImports[index - own]);
        }
        else
        {
            TypeDefinition definition = draft.Module.Types[index];
            *slot = definition.Kind == TypeKind.Array
                ? instance.ArrayTypeOf(ElementType(draft, definition))
                : definition.Flags.HasFlag(TypeFlags.Shared) ? SharedType(draft, definition)
                : BuildType(draft, definition);
        }

        draft.Types[index] = TypeState.Done;
        return *slot;
    }

    private TypeDescriptor* ElementType(Draft draft, TypeDefinition array)
    {
        if (array.ElementKind == FieldKind.Struct || (array.ElementKind == FieldKind.Ref && array.ElementType >= 0))
        {
            TypeDescriptor* element = ResolveType(draft, array.ElementType);
            bool isStruct = element->Kind == TypeKind.Struct;
            return isStruct == (array.ElementKind == FieldKind.Struct) && element->Kind != TypeKind.Primitive
                ? element
                : throw Invalid(array.Name, "element type");
        }

        return instance.State->Types[(int)StandardType.FirstPrimitive + (int)array.ElementKind];
    }

    private TypeDescriptor* ImportType(Draft draft, ImportDefinition import)
    {
        if (import.Module == StandardTypes.ModuleName)
        {
            TypeDescriptor* standard = instance.FindStandardType(import.Name);
            return standard != null ? standard : throw Missing(draft, import);
        }

        TypeDescriptor* type;
        TypeDefinition definition;
        if (_drafts.TryGetValue(import.Module, out Draft? other))
        {
            int index = other.Linked.FindImportedType(import.Name);
            if (index < 0)
            {
                throw Missing(draft, import);
            }

            type = ResolveType(other, index);
            definition = other.Module.Types[index];
        }
        else
        {
            LinkedModule? linked = instance.FindModule(import.Module);
            int index = linked?.FindImportedType(import.Name) ?? -1;
            if (index < 0)
            {
                throw Missing(draft, import);
            }

            type = linked!.Context->Types[index];
            definition = linked.Module.Types[index];
        }

        return import.Hash == 0 || import.Hash == definition.LayoutHash
            ? type
            : throw new ModuleLoadException(
                $"'{draft.Module.Name}' was compiled with another version of '{import.Module}.{import.Name}'.");
    }

    /// <summary>
    /// The type with this name that the instance has already, if a module brought it, or a new one. The names say the
    /// module of every type in them, so two modules only give the same name to what is the same type.
    /// </summary>
    private TypeDescriptor* SharedType(Draft draft, TypeDefinition definition)
    {
        if (!instance.SharedTypes.TryGetValue(definition.Name, out nint known))
        {
            TypeDescriptor* made = BuildType(draft, definition);
            instance.SharedTypes.Add(definition.Name, (nint)made);
            _made.Add(definition.Name);
            return made;
        }

        var type = (TypeDescriptor*)known;
        TypeDescriptor* parent = definition.Parent >= 0 ? ResolveType(draft, definition.Parent) : null;
        List<FieldSlot> fields = FieldsOf(draft, definition, parent);
        if (type->Kind != definition.Kind || type->Size != definition.Size || type->Alignment != definition.Alignment
            || type->VTableLength != definition.VTableLength || (type->Depth == 0 ? null : type->Ancestors[type->Depth - 1]) != parent
            || !MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(fields)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<FieldSlot>(type->Fields, type->FieldCount))))
        {
            throw Different(draft, definition.Name);
        }

        return type;
    }

    private static ModuleLoadException Different(Draft draft, string name) =>
        new($"'{draft.Module.Name}' defines '{name}' in another way than a module loaded before.");

    private TypeDescriptor* BuildType(Draft draft, TypeDefinition definition)
    {
        TypeDescriptor* parent = null;
        if (definition.Parent >= 0)
        {
            parent = ResolveType(draft, definition.Parent);
            if (definition.Kind != TypeKind.Class || parent->Kind != TypeKind.Class
                || parent->Size > definition.Size || parent->VTableLength > definition.VTableLength)
            {
                throw Invalid(definition.Name, "parent");
            }
        }

        List<FieldSlot> fields = FieldsOf(draft, definition, parent);
        CheckOverlaps(definition, fields);
        TypeDescriptor* type = definition.Flags.HasFlag(TypeFlags.Shared)
            ? instance.AddType(definition.Name.Replace("::", ".", StringComparison.Ordinal), WithoutModules(definition.Name))
            : instance.AddType($"{draft.Module.Name}.{definition.Name}", definition.Name);
        type->Kind = definition.Kind;
        type->IsAbstract = definition.Flags.HasFlag(TypeFlags.Abstract) || definition.Kind == TypeKind.Interface;
        type->Size = definition.Size;
        type->Alignment = definition.Alignment;
        type->VTableLength = definition.VTableLength;
        instance.SetAncestors(type, parent);
        instance.SetFields(type, fields);
        return type;
    }

    /// <summary><c>List&lt;Sword&gt;</c> for <c>List&lt;shop.items::Sword&gt;</c>.</summary>
    private static string WithoutModules(string name)
    {
        int separator = name.IndexOf("::", StringComparison.Ordinal);
        if (separator < 0)
        {
            return name;
        }

        var text = new System.Text.StringBuilder(name.Length);
        int from = 0;
        for (; separator >= 0; separator = name.IndexOf("::", from, StringComparison.Ordinal))
        {
            int start = separator;
            while (start > from && (char.IsLetterOrDigit(name[start - 1]) || name[start - 1] is '_' or '.'))
            {
                start--;
            }

            text.Append(name, from, start - from);
            from = separator + 2;
        }

        return text.Append(name, from, name.Length - from).ToString();
    }

    /// <summary>The fields of a type, those of its parent first.</summary>
    private List<FieldSlot> FieldsOf(Draft draft, TypeDefinition definition, TypeDescriptor* parent)
    {
        var fields = new List<FieldSlot>();
        if (parent != null)
        {
            fields.AddRange(new ReadOnlySpan<FieldSlot>(parent->Fields, parent->FieldCount));
        }

        foreach (FieldDefinition field in definition.Fields)
        {
            if (parent != null && field.Offset < parent->Size)
            {
                throw Invalid(definition.Name, $"field '{field.Name}'");
            }

            AddFields(draft, definition, field, fields);
        }

        return fields;
    }

    private void AddFields(Draft draft, TypeDefinition owner, FieldDefinition field, List<FieldSlot> fields)
    {
        if (field.Kind != FieldKind.Struct)
        {
            fields.Add(new FieldSlot { Offset = field.Offset, Kind = field.Kind });
            return;
        }

        TypeDescriptor* type = ResolveType(draft, field.TypeIndex);
        if (type->Kind != TypeKind.Struct || field.Offset + type->Size > owner.Size || field.Offset % type->Alignment != 0)
        {
            throw Invalid(owner.Name, $"field '{field.Name}'");
        }

        for (int i = 0; i < type->FieldCount; i++)
        {
            FieldSlot inner = type->Fields[i];
            inner.Offset += field.Offset;
            fields.Add(inner);
        }
    }

    private void SetTypeArguments(Draft draft, int index)
    {
        TypeDescriptor* type = draft.Context->Types[index];
        int[] arguments = draft.Module.Types[index].TypeArguments;
        type->TypeArguments = _blocks.AllocatePointers<TypeDescriptor>(arguments.Length);
        for (int i = 0; i < arguments.Length; i++)
        {
            type->TypeArguments[i] = ResolveType(draft, arguments[i]);
        }
    }

    /// <summary>
    /// Scalars of different enum cases share bytes, but a reference or any other pointer never shares them
    /// with anything.
    /// </summary>
    private static void CheckOverlaps(TypeDefinition definition, List<FieldSlot> fields)
    {
        // 0 free, 1 scalar, 2 pointer.
        var bytes = new byte[definition.Size];
        foreach (FieldSlot field in fields)
        {
            byte mark = field.Kind >= FieldKind.Function ? (byte)2 : (byte)1;
            foreach (ref byte b in bytes.AsSpan(field.Offset, FieldKinds.SizeOf(field.Kind)))
            {
                if (b + mark > 2)
                {
                    throw Invalid(definition.Name, "layout: a reference shares its bytes with another field");
                }

                b = mark;
            }
        }
    }

    // ---- Functions and globals ----

    private void CreateGlobals(Draft draft)
    {
        ThrudModule module = draft.Module;
        foreach (GlobalDefinition global in module.Globals)
        {
            if (global.Kind == FieldKind.Struct)
            {
                TypeDescriptor* type = draft.Context->Types[global.TypeIndex];
                if (type->Kind != TypeKind.Struct || global.Offset + type->Size > module.GlobalData.Length
                    || global.Offset % type->Alignment != 0)
                {
                    throw Invalid(global.Name, "type");
                }

                // The module could not check it without knowing the size: it may contain references.
                if (module.GlobalData.Span.Slice(global.Offset, type->Size).IndexOfAnyExcept((byte)0) >= 0)
                {
                    throw Invalid(global.Name, "initial value");
                }
            }
        }

        if (!Heap.TryCharge(&instance.State->Heap, module.GlobalData.Length))
        {
            throw new ModuleLoadException($"The globals of '{module.Name}' do not fit in the instance's memory.");
        }

        draft.Context->Globals = (byte*)_blocks.AllocateBytes(module.GlobalData.Length);
        module.GlobalData.Span.CopyTo(new Span<byte>(draft.Context->Globals, module.GlobalData.Length));
        foreach (GlobalDefinition global in module.Globals)
        {
            if (!global.IsShared)
            {
                continue;
            }

            nint type = global.Kind == FieldKind.Struct ? (nint)draft.Context->Types[global.TypeIndex] : 0;
            if (instance.SharedGlobals.TryAdd(global.Name, ((nint)(draft.Context->Globals + global.Offset), global.Kind, type)))
            {
                _madeGlobals.Add(global.Name);
            }
            else if (instance.SharedGlobals[global.Name] is var known && (known.Kind != global.Kind || known.Type != type))
            {
                throw Different(draft, global.Name);
            }
        }
    }

    private void ResolveFunctions(Draft draft)
    {
        ModuleContext* context = draft.Context;
        int next = draft.Module.Functions.Count;
        foreach (ImportDefinition import in draft.Module.ImportsOf(ImportKind.Function))
        {
            LinkedModule module = FindModule(draft, import);
            int index = module.FindImported(import.Name);
            if (index < 0)
            {
                throw Missing(draft, import);
            }

            CheckSignature(draft, import, module.Module.Functions[index].Signature);
            context->Functions[next++] = module.Context->Functions[index];
        }

        ImportDefinition[] hostImports = [.. draft.Module.ImportsOf(ImportKind.HostFunction)];
        context->HostFunctions = _blocks.AllocatePointers<RuntimeFunction>(hostImports.Length);
        for (int i = 0; i < hostImports.Length; i++)
        {
            ImportDefinition import = hostImports[i];
            bool isAllowed = instance.Options.AllowedHostModules?.Contains(import.Module) ?? true;
            HostFunction host = (isAllowed ? instance.Runtime.Find(import.Module, import.Name) : null)
                ?? throw Missing(draft, import);
            CheckSignature(draft, import, host.Signature);
            RuntimeFunction* f = _blocks.Allocate<RuntimeFunction>(1);
            f->Host = host.Pointer;
            f->Module = context;
            f->ParameterCount = host.Signature.Parameters.Length;
            f->ResultCount = host.Signature.Results.Length;
            context->HostFunctions[i] = f;
        }
    }

    private void ResolveGlobals(Draft draft)
    {
        ImportDefinition[] imports = [.. draft.Module.ImportsOf(ImportKind.Global)];
        draft.Context->ImportedGlobals = (byte**)_blocks.AllocatePointers<byte>(imports.Length);
        for (int i = 0; i < imports.Length; i++)
        {
            if (imports[i].Module.Length == 0)
            {
                // Shared by the modules that define it, this one among them.
                (nint address, FieldKind kind, _) = instance.SharedGlobals.TryGetValue(imports[i].Name, out var shared) ? shared : throw Missing(draft, imports[i]);
                draft.Context->ImportedGlobals[i] = kind == imports[i].FieldKind ? (byte*)address : throw Different(draft, imports[i].Name);
                continue;
            }

            LinkedModule module = FindModule(draft, imports[i]);
            GlobalDefinition global = module.FindImportedGlobal(imports[i].Name) ?? throw Missing(draft, imports[i]);
            if (global.Kind != imports[i].FieldKind)
            {
                throw new ModuleLoadException(
                    $"'{draft.Module.Name}' imports '{imports[i].Module}.{global.Name}' as {imports[i].FieldKind}, but it is {global.Kind}.");
            }

            draft.Context->ImportedGlobals[i] = module.Context->Globals + global.Offset;
        }
    }

    /// <summary>Adds the exception handlers, which need the types.</summary>
    private void CompleteFunctions(Draft draft)
    {
        for (int i = 0; i < draft.Module.Functions.Count; i++)
        {
            HandlerDefinition[] handlers = draft.Module.Functions[i].Handlers;
            RuntimeFunction* f = draft.Context->Functions[i];
            f->HandlerCount = handlers.Length;
            f->Handlers = _blocks.Allocate<HandlerEntry>(handlers.Length);
            for (int h = 0; h < handlers.Length; h++)
            {
                f->Handlers[h] = new HandlerEntry
                {
                    Start = handlers[h].Start,
                    End = handlers[h].End,
                    Target = handlers[h].Target,
                    Register = handlers[h].Register,
                    Type = handlers[h].Type < 0 ? null : draft.Context->Types[handlers[h].Type],
                };
            }
        }
    }

    private void CreateLiterals(Draft draft)
    {
        IReadOnlyList<byte[]> literals = draft.Module.Literals;
        draft.Context->Literals = _blocks.AllocatePointers<ObjectHeader>(literals.Count);
        for (int i = 0; i < literals.Count; i++)
        {
            ObjectHeader* literal = Strings.Create(instance.State, literals[i]);
            if (literal == null)
            {
                throw new ModuleLoadException($"The strings of '{draft.Module.Name}' do not fit in the instance's memory.");
            }

            draft.Context->Literals[i] = literal;
        }
    }

    // ---- Virtual and interface methods ----

    /// <summary>Builds the vtable and the itables of a class, after those of its parent.</summary>
    private void BuildMethods(Draft draft, int index)
    {
        TypeDefinition definition = draft.Module.Types[index];
        TypeDescriptor* type = draft.Context->Types[index];
        if (definition.Kind is TypeKind.Array or TypeKind.Interface or TypeKind.Struct)
        {
            if (definition.Kind == TypeKind.Interface && definition.Flags.HasFlag(TypeFlags.Shared)
                && !MethodsOf(type).Select(m => (m.Name, m.Signature.Text)).SequenceEqual(definition.Methods.Select(m => (m.Name, m.Signature.Text))))
            {
                throw Different(draft, definition.Name);
            }

            return;
        }

        if (type->VTable != null)
        {
            if (definition.Flags.HasFlag(TypeFlags.Shared))
            {
                AddInterfaces(draft, definition, type);
            }

            return;
        }

        TypeDescriptor* parent = definition.Parent >= 0 ? draft.Context->Types[definition.Parent] : null;
        if (parent != null && parent->VTable == null && FindDefinition(parent) is { } found)
        {
            BuildMethods(found.Draft, found.Index);
        }

        BuildTable(draft, definition, type, parent);
    }

    private void BuildTable(Draft draft, TypeDefinition definition, TypeDescriptor* type, TypeDescriptor* parent)
    {
        // Never null, even when empty: that is how to know that it is built.
        type->VTable = _blocks.AllocatePointers<RuntimeFunction>(Math.Max(type->VTableLength, 1));
        int inherited = parent == null ? 0 : parent->VTableLength;
        for (int i = 0; i < inherited; i++)
        {
            type->VTable[i] = parent->VTable[i];
        }

        foreach (VirtualMethod method in definition.VirtualMethods)
        {
            RuntimeFunction* function = draft.Context->Functions[method.Function];
            RuntimeFunction* replaced = type->VTable[method.Slot];
            if (replaced != null && !HasSameShape(function, replaced))
            {
                throw Invalid(definition.Name, $"override of the virtual method {method.Slot}");
            }

            type->VTable[method.Slot] = function;
        }

        for (int i = 0; i < type->VTableLength; i++)
        {
            if (type->VTable[i] == null && !type->IsAbstract)
            {
                throw Invalid(definition.Name, $"vtable: the virtual method {i} has no implementation");
            }
        }

        BuildInterfaces(draft, definition, type, parent);
    }

    private void BuildInterfaces(Draft draft, TypeDefinition definition, TypeDescriptor* type, TypeDescriptor* parent)
    {
        // The parent's interfaces are built again, because this class may override the methods behind them.
        var implementations = new List<Implementation>();
        if (parent != null && instance.Implementations.TryGetValue((nint)parent, out Implementation[]? inherited))
        {
            implementations.AddRange(inherited);
        }

        foreach (InterfaceImplementation own in definition.Interfaces)
        {
            TypeDescriptor* target = InterfaceOf(draft, definition, own);
            implementations.RemoveAll(i => i.Interface == (nint)target);
            implementations.Add(new Implementation((nint)target, own.Methods, draft));
        }

        SetInterfaces(definition.Name, type, implementations);
    }

    /// <summary>
    /// A type that several modules define has what any of them gives it: one that only tests for a box makes none of
    /// its methods, and one that boxes a value does. The same for a generic class of which only some make objects: its
    /// vtable is that of the first one that does, after those of its parents, which come before it in the module.
    /// </summary>
    private void AddInterfaces(Draft draft, TypeDefinition definition, TypeDescriptor* type)
    {
        Implementation[] before = instance.Implementations[(nint)type];
        bool isAbstract = type->IsAbstract && definition.Flags.HasFlag(TypeFlags.Abstract);
        if (isAbstract != type->IsAbstract || definition.Interfaces.Length > 0)
        {
            _changed.Add(((nint)type, type->IsAbstract, (nint)type->VTable, (nint)type->Interfaces, before));
        }

        if (isAbstract != type->IsAbstract)
        {
            type->IsAbstract = isAbstract;
            BuildTable(draft, definition, type, definition.Parent >= 0 ? draft.Context->Types[definition.Parent] : null);
            return;
        }

        List<Implementation>? implementations = null;
        foreach (InterfaceImplementation own in definition.Interfaces)
        {
            TypeDescriptor* target = InterfaceOf(draft, definition, own);
            if (TypeSystem.FindItable(type, target) == null)
            {
                implementations ??= [.. before];
                implementations.Add(new Implementation((nint)target, own.Methods, draft));
            }
        }

        if (implementations is not null)
        {
            SetInterfaces(definition.Name, type, implementations);
        }
    }

    /// <summary>
    /// Gives each class the interfaces to which it converts by variance that some module names: those of the new
    /// modules to every class, and to the new classes those that were known. The methods are the ones it has already.
    /// </summary>
    private void AddConverted(List<Draft> drafts)
    {
        foreach (Draft draft in drafts)
        {
            for (int i = 0; i < draft.Module.Types.Count; i++)
            {
                TypeDefinition definition = draft.Module.Types[i];
                foreach (string from in definition.ConvertedFrom)
                {
                    if (definition.Kind != TypeKind.Interface || !definition.Flags.HasFlag(TypeFlags.Shared))
                    {
                        throw Invalid(definition.Name, "conversion");
                    }

                    nint to = (nint)draft.Context->Types[i];
                    List<nint> known = CollectionsMarshal.GetValueRefOrAddDefault(instance.Conversions, from, out _) ??= [];
                    if (!known.Contains(to))
                    {
                        known.Add(to);
                        _madeConversions.Add((from, to));
                    }
                }
            }
        }

        if (instance.Conversions.Count == 0)
        {
            return;
        }

        var targets = new Dictionary<nint, List<nint>>();
        foreach ((string from, List<nint> to) in instance.Conversions)
        {
            if (to.Count > 0 && instance.SharedTypes.TryGetValue(from, out nint type))
            {
                targets.Add(type, to);
            }
        }

        foreach ((nint address, Implementation[] before) in instance.Implementations.ToArray())
        {
            var type = (TypeDescriptor*)address;
            List<Implementation>? implementations = null;
            foreach (Implementation own in before)
            {
                Add(own.Interface, own);
            }

            for (int depth = 0; depth <= type->Depth; depth++)
            {
                Add((nint)type->Ancestors[depth], null);
            }

            if (implementations is not null)
            {
                _changed.Add((address, type->IsAbstract, (nint)type->VTable, (nint)type->Interfaces, before));
                SetInterfaces("a class", type, implementations);
            }

            // By an interface it runs the methods of that one, and by its class it is only tested.
            void Add(nint from, Implementation? own)
            {
                foreach (nint to in targets.GetValueOrDefault(from) ?? [])
                {
                    if (!(implementations?.Exists(i => i.Interface == to) ?? Array.Exists(before, i => i.Interface == to)))
                    {
                        (implementations ??= [.. before]).Add(own is null ? new Implementation(to, [], drafts[0]) : own with { Interface = to });
                    }
                }
            }
        }
    }

    private static TypeDescriptor* InterfaceOf(Draft draft, TypeDefinition definition, InterfaceImplementation implementation)
    {
        TypeDescriptor* type = draft.Context->Types[implementation.InterfaceType];
        return type->Kind == TypeKind.Interface ? type : throw Invalid(definition.Name, "interface");
    }

    private void SetInterfaces(string name, TypeDescriptor* type, List<Implementation> implementations)
    {
        if (!instance.Implementations.ContainsKey((nint)type))
        {
            _madeClasses.Add((nint)type);
        }

        instance.Implementations[(nint)type] = [.. implementations];
        type->InterfaceCount = implementations.Count;
        type->Interfaces = _blocks.Allocate<InterfaceEntry>(implementations.Count);
        for (int i = 0; i < implementations.Count; i++)
        {
            Implementation implementation = implementations[i];
            InterfaceMethodDefinition[] methods = MethodsOf((TypeDescriptor*)implementation.Interface);
            if (methods.Length != implementation.Methods.Length)
            {
                throw Invalid(name, "implementation of an interface");
            }

            RuntimeFunction** itable = _blocks.AllocatePointers<RuntimeFunction>(Math.Max(methods.Length, 1));
            for (int m = 0; m < methods.Length; m++)
            {
                int method = implementation.Methods[m];
                itable[m] = method < 0 ? type->VTable[~method] : implementation.Draft.Context->Functions[method];
                if (itable[m] != null && !HasShape(itable[m], methods[m].Signature))
                {
                    throw Invalid(name, $"implementation of '{methods[m].Name}'");
                }
            }

            type->Interfaces[i] = new InterfaceEntry { Interface = (TypeDescriptor*)implementation.Interface, Itable = itable };
        }
    }

    private InterfaceMethodDefinition[] MethodsOf(TypeDescriptor* type) =>
        FindDefinition(type) is { } found ? found.Draft.Module.Types[found.Index].Methods : [];

    /// <summary>
    /// The definition of a descriptor, in the modules being linked or in those already there. Only once all the
    /// types are resolved.
    /// </summary>
    private (Draft Draft, int Index)? FindDefinition(TypeDescriptor* type)
    {
        if (_definitions is null)
        {
            _definitions = [];
            foreach (Draft draft in _drafts.Values.Concat(instance.LoadedModules.Select(m => new Draft(m))))
            {
                for (int i = 0; i < draft.Module.Types.Count; i++)
                {
                    // Modules can share a descriptor: the first one stays.
                    _definitions.TryAdd((nint)draft.Context->Types[i], (draft, i));
                }
            }
        }

        return _definitions.TryGetValue((nint)type, out (Draft, int) found) ? found : null;
    }

    private static bool HasSameShape(RuntimeFunction* a, RuntimeFunction* b) =>
        a->ResultCount == b->ResultCount
        && new ReadOnlySpan<RegisterKind>(a->Parameters, a->ParameterCount)
            .SequenceEqual(new ReadOnlySpan<RegisterKind>(b->Parameters, b->ParameterCount));

    /// <summary>Whether a method matches an interface's signature, which does not list the receiver.</summary>
    private static bool HasShape(RuntimeFunction* f, Signature signature) =>
        f->ResultCount == signature.Results.Length
        && f->ParameterCount == signature.Parameters.Length + 1
        && f->Parameters[0] == RegisterKind.Ref
        && new ReadOnlySpan<RegisterKind>(f->Parameters + 1, f->ParameterCount - 1).SequenceEqual(signature.Parameters);

    // ---- Errors ----

    private LinkedModule FindModule(Draft draft, ImportDefinition import) =>
        _drafts.GetValueOrDefault(import.Module)?.Linked
        ?? instance.FindModule(import.Module)
        ?? throw Missing(draft, import);

    private static void CheckSignature(Draft draft, ImportDefinition import, Signature actual)
    {
        if (!actual.Equals(import.Signature))
        {
            throw new ModuleLoadException(
                $"'{draft.Module.Name}' imports '{import.Module}.{import.Name}' as {import.Signature}, but it is {actual}.");
        }
    }

    private static ModuleLoadException Missing(Draft draft, ImportDefinition import) =>
        new($"'{draft.Module.Name}' imports '{import.Module}.{import.Name}', which does not exist or is not available.");

    private static ModuleLoadException Invalid(string symbol, string what) => new($"'{symbol}' has an invalid {what}.");

    internal enum TypeState : byte
    {
        Pending,
        InProgress,
        Done,
    }

    internal sealed record Implementation(nint Interface, int[] Methods, Draft Draft);

    /// <summary>A module while it is being linked.</summary>
    internal sealed class Draft
    {
        public Draft(ThrudModule module, ModuleContext* context)
            : this(new LinkedModule(module, context))
        {
        }

        public Draft(LinkedModule linked)
        {
            Linked = linked;
            TypeImports = [.. Module.ImportsOf(ImportKind.Type)];
            Types = new TypeState[Module.Types.Count + TypeImports.Length];
            FunctionCount = Module.Functions.Count + Module.ImportsOf(ImportKind.Function).Count();
        }

        public LinkedModule Linked { get; }

        public ThrudModule Module => Linked.Module;

        public ModuleContext* Context => Linked.Context;

        public ImportDefinition[] TypeImports { get; }

        public int FunctionCount { get; }

        public TypeState[] Types { get; }

        public string TypeName(int index) =>
            index < Module.Types.Count ? Module.Types[index].Name : TypeImports[index - Module.Types.Count].Name;
    }
}
