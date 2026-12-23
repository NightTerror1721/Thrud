using System.Runtime.InteropServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

// What an instance creates before running anything, and the type table, which the linker extends.
public sealed unsafe partial class Instance
{
    private const int MaxResumeValues = 16;
    private const int MaxResumeResults = 32;

    private readonly Dictionary<string, nint> _standardTypes = [];
    private readonly List<string> _typeNames = [];

    /// <summary>The names of the types without their module, which <c>toString()</c> gives.</summary>
    private readonly List<string> _simpleNames = [];
    private readonly ulong[] _messages = new ulong[(int)Status.BudgetExhausted];
    private readonly RuntimeFunction* _resumeStubs;
    private readonly RuntimeFunction* _continueStub;
    private int _typeCapacity;

    /// <summary>How each class implements its interfaces, for the subclasses that modules loaded later add.</summary>
    internal Dictionary<nint, Linker.Implementation[]> Implementations { get; } = [];

    /// <summary>The types that the modules share, by their names.</summary>
    internal Dictionary<string, nint> SharedTypes { get; } = [];

    /// <summary>The shared types that convert by variance.</summary>
    internal VariantTypes VariantTypes { get; } = new();

    /// <summary>The storage of the globals that several modules define, by name: that of the first one, with its kind and its type.</summary>
    internal Dictionary<string, (nint Address, FieldKind Kind, nint Type)> SharedGlobals { get; } = [];

    internal IEnumerable<LinkedModule> LoadedModules => _modules.Values;

    internal TypeDescriptor* FindStandardType(string name) => (TypeDescriptor*)_standardTypes.GetValueOrDefault(name);

    /// <summary>Text for an error of the VM. The instance keeps it alive.</summary>
    internal ulong MessageFor(Status status) => _messages[(int)status];

    private string? _ownMessage;

    /// <summary>An error of the VM that needs its own text, which the exception takes next.</summary>
    internal Status Fail(Status status, string message)
    {
        _ownMessage = message;
        return status;
    }

    /// <summary>The text for the exception of an error, with a count for it: that of <see cref="Fail"/>, or the one of its kind.</summary>
    internal ulong TakeMessageFor(Status status)
    {
        ulong message = _ownMessage is { } own ? CreateString(own) : 0;
        _ownMessage = null;
        if (message == 0)
        {
            message = MessageFor(status);
            Heap.Retain(message);
        }

        return message;
    }

    /// <summary>The types as scripts see them, made when one asks.</summary>
    internal Reflection Reflection => field ??= new Reflection(this);

    /// <summary>The names of a type: with its module and without it.</summary>
    internal (string Full, string Simple) NamesOf(int type) => (_typeNames[type], _simpleNames[type]);

    internal int ModuleCount => _modules.Count;

    internal int TypeCount => _typeNames.Count;

    /// <param name="name">With its module, for the host.</param>
    /// <param name="simpleName">Without it, for the script; null for the same.</param>
    internal TypeDescriptor* AddType(string name, string? simpleName = null)
    {
        ExecState* s = _state;
        int count = _typeNames.Count;
        if (count == _typeCapacity)
        {
            _typeCapacity = Math.Max(_typeCapacity * 2, 128);
            TypeDescriptor** types = Blocks.AllocatePointers<TypeDescriptor>(_typeCapacity);
            new Span<nint>(s->Types, count).CopyTo(new Span<nint>(types, _typeCapacity));
            s->Types = types;
        }

        TypeDescriptor* type = Blocks.Allocate<TypeDescriptor>(1);
        type->Id = count;
        s->Types[count] = type;
        _typeNames.Add(name);
        _simpleNames.Add(simpleName ?? name);
        return type;
    }

    /// <summary>The type of the arrays of another type. There is only one, whatever module asks for it.</summary>
    internal TypeDescriptor* ArrayTypeOf(TypeDescriptor* element)
    {
        if (element->ArrayOf != null)
        {
            return element->ArrayOf;
        }

        TypeDescriptor* array = AddType(_typeNames[element->Id] + "[]", _simpleNames[element->Id] + "[]");
        array->Kind = TypeKind.Array;
        array->Element = element;
        SetAncestors(array, null);
        if (element->Kind is TypeKind.Primitive or TypeKind.Struct)
        {
            array->Size = element->Size;
            array->Alignment = element->Alignment;
            array->RefCount = element->RefCount;
            array->WeakCount = element->WeakCount;
            array->Refs = element->Refs;
            array->WeakRefs = element->WeakRefs;
            array->RefAtZero = element->RefAtZero;
            array->WeakAtZero = element->WeakAtZero;
            array->HasFunctions = element->HasFunctions;
            array->MapShape = Intrinsics.ShapeOfEntries(element);
        }
        else
        {
            array->Size = array->Alignment = sizeof(ulong);
            array->RefCount = 1;
            array->Refs = Blocks.Allocate<int>(1);
            array->RefAtZero = true;
        }

        element->ArrayOf = array;
        return array;
    }

    internal void SetAncestors(TypeDescriptor* type, TypeDescriptor* parent)
    {
        type->Depth = parent == null ? 0 : parent->Depth + 1;
        type->Ancestors = Blocks.AllocatePointers<TypeDescriptor>(type->Depth + 1);
        for (int i = 0; i < type->Depth; i++)
        {
            type->Ancestors[i] = parent->Ancestors[i];
        }

        type->Ancestors[type->Depth] = type;
    }

    /// <summary>Stores the flattened fields and derives the reference lists from them.</summary>
    internal void SetFields(TypeDescriptor* type, List<FieldSlot> fields)
    {
        type->FieldCount = fields.Count;
        type->Fields = Blocks.Allocate<FieldSlot>(fields.Count);
        CollectionsMarshal.AsSpan(fields).CopyTo(new Span<FieldSlot>(type->Fields, fields.Count));
        int[] refs = Offsets(FieldKind.Ref), weak = Offsets(FieldKind.Weak);
        type->RefCount = refs.Length;
        type->WeakCount = weak.Length;
        type->Refs = CopyToBlocks(refs);
        type->WeakRefs = CopyToBlocks(weak);
        type->RefAtZero = refs.Length > 0 && refs[0] == 0;
        type->WeakAtZero = weak.Length > 0 && weak[0] == 0;
        type->MapShape = Intrinsics.ShapeOfClass(type);
        type->SizeClass = Heap.SizeClassOf(type);
        type->HasFunctions = fields.Exists(f => f.Kind == FieldKind.Function);

        int[] Offsets(FieldKind kind) => [.. fields.Where(f => f.Kind == kind).Select(f => f.Offset).Order()];
    }

    internal int* CopyToBlocks(ReadOnlySpan<int> values)
    {
        int* result = Blocks.Allocate<int>(values.Length);
        values.CopyTo(new Span<int>(result, values.Length));
        return result;
    }

    private void CreateMainStacks()
    {
        ExecState* s = _state;
        int registers = Options.StackBytes / sizeof(ulong);
        var chunk = (StackChunk*)Blocks.AllocateBytes(sizeof(StackChunk) + ((long)registers * sizeof(ulong)));
        chunk->Capacity = registers;
        StackContext* main = &s->Main;
        main->Chunk = chunk;
        main->StackEnd = s->StackEnd = Frames.End(chunk);

        // The first record stands for "no caller".
        main->CallStart = Blocks.Allocate<CallRecord>(Options.CallDepth + 1);
        main->CallEnd = s->CallEnd = main->CallStart + Options.CallDepth + 1;
        main->State = CoroutineState.Active;
        s->CallTop = main->CallStart;
        s->Context = main;
    }

    private void CreateStandardTypes()
    {
        ExecState* s = _state;
        IReadOnlyList<TypeDefinition> definitions = StandardTypes.Definitions;
        for (int i = 0; i < definitions.Count; i++)
        {
            TypeDefinition definition = definitions[i];
            if (i == (int)StandardType.TraceArray)
            {
                TypeDescriptor* element = s->Types[(int)StandardType.FirstPrimitive + (int)FieldKind.I32];
                _standardTypes.Add(definition.Name, (nint)ArrayTypeOf(element));
                continue;
            }

            TypeDescriptor* type = AddType(definition.Name);
            TypeDescriptor* parent = definition.Parent >= 0 ? s->Types[definition.Parent] : null;
            type->Kind = definition.Kind;
            type->Size = definition.Kind == TypeKind.Coroutine ? sizeof(CoroutineData) : definition.Size;
            type->Alignment = definition.Alignment;
            SetAncestors(type, parent);
            var fields = new List<FieldSlot>();
            if (parent != null)
            {
                fields.AddRange(new ReadOnlySpan<FieldSlot>(parent->Fields, parent->FieldCount));
            }

            if (i is >= (int)StandardType.FirstPrimitive and <= (int)StandardType.LastPrimitive)
            {
                fields.Add(new FieldSlot { Kind = (FieldKind)(i - (int)StandardType.FirstPrimitive) });
            }

            fields.AddRange(definition.Fields.Select(f => new FieldSlot { Offset = f.Offset, Kind = f.Kind }));
            SetFields(type, fields);
            _standardTypes.Add(definition.Name, (nint)type);
        }

        for (Status status = Status.DivideByZero; status < Status.HostError; status++)
        {
            _messages[(int)status] = CreateString(status switch
            {
                Status.DivideByZero => "Division by zero.",
                Status.Overflow => "The result of the division does not fit in its type.",
                Status.IndexOutOfRange => "Index or length out of range.",
                Status.NullReference => "The value is null.",
                Status.InvalidCast => "The object is not of the requested type.",
                Status.InvalidChar => "The number or the bytes are not valid Unicode.",
                Status.InvalidHandle => "The game object no longer exists.",
                Status.InvalidOperation => "The collection changed while it was being walked.",
                Status.KeyNotFound => "The map has no such key.",
                Status.Cancelled => "The coroutine was cancelled.",
                _ => "The coroutine cannot be resumed or suspended here.",
            });
        }

        s->SpareException = Heap.New(s, s->Types[(int)StandardType.HostException]);
    }

    /// <summary>The function through which the scheduler runs a coroutine: it gives and takes no values.</summary>
    private RuntimeFunction* CreateContinueStub()
    {
        // Frame: the coroutine, and the state that it leaves.
        var frame = new FrameLayout(2, 0, 0, 0, 0, 0);
        RuntimeFunction* stub = Blocks.Allocate<RuntimeFunction>(1);
        stub->Code = Blocks.Allocate<Instruction>(2);
        stub->Code[0] = new Instruction(OpCode.CoResume, 1, 0, 0);
        stub->Code[1] = new Instruction(OpCode.Ret, 1, 0);
        stub->Module = Blocks.Allocate<ModuleContext>(1);
        stub->ParameterCount = 1;
        stub->FrameSize = frame.Size;
        stub->Reach = frame.Size;
        stub->Id = AddFunction(null, new FunctionDefinition { Name = "scheduler", Signature = Signature.Parse("()"), Frame = frame });
        return stub;
    }

    /// <summary>
    /// Functions with one <see cref="OpCode.CoResume"/>, one for each number of values, through which the
    /// host resumes coroutines.
    /// </summary>
    private RuntimeFunction* CreateResumeStubs()
    {
        // Frame: the coroutine, and then the window.
        var frame = new FrameLayout(MaxResumeResults + 2, 0, 0, 0, 0, 0);
        int id = AddFunction(null, new FunctionDefinition { Name = "resume", Signature = Signature.Parse("()"), Frame = frame });
        RuntimeFunction* stubs = Blocks.Allocate<RuntimeFunction>(MaxResumeValues + 1);
        ModuleContext* module = Blocks.Allocate<ModuleContext>(1);
        for (int i = 0; i <= MaxResumeValues; i++)
        {
            Instruction* code = Blocks.Allocate<Instruction>(2);
            code[0] = new Instruction(OpCode.CoResume, 1, 0, (ushort)i);
            code[1] = new Instruction(OpCode.Ret, 1, MaxResumeResults + 1);
            stubs[i].Code = code;
            stubs[i].Module = module;
            stubs[i].ParameterCount = MaxResumeValues + 1;
            stubs[i].ResultCount = MaxResumeResults + 1;
            stubs[i].FrameSize = frame.Size;
            stubs[i].Reach = frame.Size;
            stubs[i].Id = id;
        }

        return stubs;
    }
}

/// <summary>A module inside an instance, with its public symbols indexed by name.</summary>
internal sealed unsafe class LinkedModule(ThrudModule module, ModuleContext* context)
{
    private readonly Dictionary<string, int> _functions = Index(module.Functions, f => f.Name, f => f.Flags.HasFlag(FunctionFlags.Public));
    private readonly Dictionary<string, int> _types = Index(module.Types, t => t.Name, t => t.Flags.HasFlag(TypeFlags.Public));
    private readonly Dictionary<string, int> _globals = Index(module.Globals, g => g.Name, g => g.IsPublic);

    public ThrudModule Module { get; } = module;

    public ModuleContext* Context { get; } = context;

    private Dictionary<string, int>? _internalFunctions;
    private Dictionary<string, int>? _internalGlobals;

    /// <summary>A public function.</summary>
    public int FindFunction(string name) => _functions.GetValueOrDefault(name, -1);

    /// <summary>A function that another module can import: a public one, or one for the modules of its package.</summary>
    public int FindImported(string name)
    {
        int index = FindFunction(name);
        return index >= 0 ? index
            : (_internalFunctions ??= Index(Module.Functions, f => f.Name, f => f.Flags.HasFlag(FunctionFlags.Internal))).GetValueOrDefault(name, -1);
    }

    /// <summary>The same for a global.</summary>
    public GlobalDefinition? FindImportedGlobal(string name) =>
        FindGlobal(name) ?? ((_internalGlobals ??= Index(Module.Globals, g => g.Name, g => g.IsInternal)).TryGetValue(name, out int index) ? Module.Globals[index] : null);

    public int FindType(string name) => _types.GetValueOrDefault(name, -1);

    private Dictionary<string, int>? _internalTypes;

    /// <summary>A type that another module can import, as <see cref="FindImported"/>.</summary>
    public int FindImportedType(string name) =>
        FindType(name) is >= 0 and var index ? index
            : (_internalTypes ??= Index(Module.Types, t => t.Name, t => t.Flags.HasFlag(TypeFlags.Internal))).GetValueOrDefault(name, -1);

    public GlobalDefinition? FindGlobal(string name) =>
        _globals.TryGetValue(name, out int index) ? Module.Globals[index] : null;

    public int SizeOf(GlobalDefinition global) =>
        global.Kind == FieldKind.Struct ? Context->Types[global.TypeIndex]->Size : FieldKinds.SizeOf(global.Kind);

    private static Dictionary<string, int> Index<T>(IReadOnlyList<T> items, Func<T, string> name, Func<T, bool> isPublic)
    {
        var result = new Dictionary<string, int>();
        for (int i = 0; i < items.Count; i++)
        {
            if (isPublic(items[i]) && !result.TryAdd(name(items[i]), i))
            {
                throw new ModuleLoadException($"'{name(items[i])}' is published twice.");
            }
        }

        return result;
    }
}
