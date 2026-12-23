using System.Numerics;
using System.Runtime.InteropServices;

namespace Thrud.Runtime.Bytecode;

/// <summary>
/// A loaded module file: immutable and shared by every instance that uses it. The code and the constants
/// live in unmanaged memory owned by this object. The format is described in docs/vm.md, "Module format".
/// </summary>
public sealed unsafe class ThrudModule : IDisposable
{
    internal const uint Magic = 0x44524854; // "THRD"
    internal const ushort FormatVersion = 0;

    /// <summary>In the header, after the version: one more section comes after the others, the metadata.</summary>
    internal const ushort HasMetadata = 1;

    /// <summary>The same for the attributes.</summary>
    internal const ushort HasAttributes = 2;

    /// <summary>The same for what reflection reads, the last section.</summary>
    internal const ushort HasReflection = 4;

    internal enum Section
    {
        Types,
        Constants,
        Functions,
        Code,
        Imports,
        Globals,
        Debug,
        Count,
    }

    private byte* _memory;

    /// <summary>Instances that run this code, plus one until <see cref="Dispose"/>.</summary>
    private int _users = 1;
    private int _isDisposed;
    private int _constantsStart;
    private (int Offset, int Size)[] _constants = [];

    private ThrudModule()
    {
    }

    ~ThrudModule() => Free();

    public string Name { get; private set; } = "";

    public IReadOnlyList<TypeDefinition> Types { get; private set; } = [];

    /// <summary>What the types with <c>in T</c> or <c>out T</c> are, for the conversions between instances of different modules.</summary>
    public IReadOnlyList<VariantShape> Shapes { get; private set; } = [];

    public IReadOnlyList<FunctionDefinition> Functions { get; private set; } = [];

    public IReadOnlyList<ImportDefinition> Imports { get; private set; } = [];

    public IReadOnlyList<GlobalDefinition> Globals { get; private set; } = [];

    /// <summary>What modules compiled against this file can depend on, by the hash of its name; null without metadata.</summary>
    internal Dictionary<ulong, (string Name, ulong Hash)>? Declarations { get; private set; }

    private byte[]? _attributeSection;

    /// <summary>
    /// The attributes of its declarations that are kept in the file, in the order of the source. They are read the first
    /// time that they are asked for, so loading a module does not pay for them.
    /// </summary>
    /// <exception cref="InvalidModuleException">That part of the file is not valid.</exception>
    public IReadOnlyList<AttributeDefinition> Attributes =>
        field ??= _attributeSection is { } section ? AttributeDefinition.Read(section, Functions.Count) : [];

    private byte[]? _reflectionSection;

    /// <summary>
    /// What scripts can ask of its types, read the first time that one asks; null for a module compiled without it.
    /// </summary>
    /// <exception cref="InvalidModuleException">That part of the file is not valid.</exception>
    internal ReflectionData? Reflection =>
        field ??= _reflectionSection is { } section ? ReflectionData.Read(section, Types.Count + ImportsOf(ImportKind.Type).Count(), Functions, Globals.Count) : null;

    /// <summary>String literals, in UTF-8.</summary>
    public IReadOnlyList<byte[]> Literals { get; private set; } = [];

    /// <summary>Initial contents of the global area; its length is the size of the area.</summary>
    public ReadOnlyMemory<byte> GlobalData { get; private set; }

    /// <summary>Function without parameters or results that runs when the module is loaded, or -1.</summary>
    public int Initializer { get; private set; } = -1;

    /// <summary>Name of the source file, or empty.</summary>
    public string SourceName { get; private set; } = "";

    public int ConstantCount => _constants.Length;

    /// <summary>All the instructions of the module.</summary>
    public ReadOnlySpan<Instruction> Code => new(CodePointer, CodeLength);

    internal Instruction* CodePointer => (Instruction*)_memory;

    internal int CodeLength { get; private set; }

    /// <summary>Contents of a constant, aligned to 8 bytes.</summary>
    public ReadOnlySpan<byte> Constant(int index) => new(ConstantPointer(index), _constants[index].Size);

    internal byte* ConstantPointer(int index) => _memory + _constantsStart + _constants[index].Offset;

    public ReadOnlySpan<Instruction> CodeOf(FunctionDefinition function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return Code.Slice(function.CodeOffset, function.CodeLength);
    }

    /// <summary>Imports of one kind, in the order that instructions number them.</summary>
    public IEnumerable<ImportDefinition> ImportsOf(ImportKind kind) => Imports.Where(i => i.Kind == kind);

    /// <summary>
    /// Reads a module file. Checks that the file is well formed, but not what the code does: that is
    /// <see cref="Verifier"/>'s job.
    /// </summary>
    /// <exception cref="InvalidModuleException">The file is not valid.</exception>
    public static ThrudModule Load(ReadOnlySpan<byte> file)
    {
        var header = new ByteReader(file);
        if ((uint)header.Int32() != Magic)
        {
            throw new InvalidModuleException("This is not a Thrud module.");
        }

        ushort version = header.UInt16();
        if (version != FormatVersion)
        {
            throw new InvalidModuleException($"The module uses format {version}; this version reads format {FormatVersion}.");
        }

        ushort flags = header.UInt16();
        if (flags > (HasMetadata | HasAttributes | HasReflection))
        {
            throw new InvalidModuleException("The module has parts that this version does not know.");
        }

        var module = new ThrudModule();
        Span<(int Offset, int Size)> sections = stackalloc (int, int)[(int)Section.Count + 3];
        sections = sections[..((int)Section.Count + BitOperations.PopCount(flags))];
        foreach (ref (int Offset, int Size) section in sections)
        {
            section = (header.Int32(), header.Int32());
            if (section.Offset < 0 || section.Size < 0 || (long)section.Offset + section.Size > file.Length)
            {
                throw new InvalidModuleException("A section lies outside the module.");
            }
        }

        module.Name = header.String();
        module.Initializer = header.Int32();
        var signatures = new Dictionary<string, Signature>();
        module.ReadTypes(Reader(file, sections[(int)Section.Types]), signatures);
        module.ReadImports(Reader(file, sections[(int)Section.Imports]), signatures);
        module.ReadCodeAndConstants(
            Slice(file, sections[(int)Section.Code]), Reader(file, sections[(int)Section.Constants]));
        module.ReadFunctions(Reader(file, sections[(int)Section.Functions]), signatures);
        module.ReadGlobals(Reader(file, sections[(int)Section.Globals]));
        module.ReadDebug(Reader(file, sections[(int)Section.Debug]));
        if ((flags & HasMetadata) != 0)
        {
            ByteReader metadata = Reader(file, sections[(int)Section.Count]);
            module.ReadDeclarations(ref metadata);
        }

        if ((flags & HasAttributes) != 0)
        {
            module._attributeSection = Slice(file, sections[(int)Section.Count + (flags & HasMetadata)]).ToArray();
        }

        if ((flags & HasReflection) != 0)
        {
            module._reflectionSection = Slice(file, sections[^1]).ToArray();
        }

        module.CheckIndexes();
        return module;

        static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> file, (int Offset, int Size) section) =>
            file.Slice(section.Offset, section.Size);

        static ByteReader Reader(ReadOnlySpan<byte> file, (int Offset, int Size) section) => new(Slice(file, section));
    }

    /// <summary>Whether a file, which <see cref="MetadataOf"/> read, has what reflection reads.</summary>
    internal static bool Reflects(ReadOnlySpan<byte> file) => (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(file[6..]) & HasReflection) != 0;

    /// <summary>The metadata section of a file; empty for one without it.</summary>
    internal static ReadOnlySpan<byte> MetadataOf(ReadOnlySpan<byte> file)
    {
        var header = new ByteReader(file);
        if ((uint)header.Int32() != Magic || header.UInt16() != FormatVersion)
        {
            throw new InvalidModuleException("This is not a Thrud module, or it is of another version.");
        }

        if ((header.UInt16() & HasMetadata) == 0)
        {
            return default;
        }

        header.Bytes((int)Section.Count * 8);
        int offset = header.Int32(), size = header.Int32();
        return offset >= 0 && size > 0 && (long)offset + size <= file.Length
            ? file.Slice(offset, size)
            : throw new InvalidModuleException("A section lies outside the module.");
    }

    private void ReadDeclarations(ref ByteReader r)
    {
        (string Name, ulong Hash)[] declarations = ModuleMetadata.ReadDeclarations(ref r);
        Declarations = new Dictionary<ulong, (string, ulong)>(declarations.Length);
        foreach ((string name, ulong hash) in declarations)
        {
            Check(hash != 0 && Declarations.TryAdd(ModuleMetadata.HashOf(name), (name, hash)), name, "declaration");
        }
    }

    /// <summary>Stops using the module here. Instances that loaded it keep it until they are closed.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
        {
            RemoveUser();
        }
    }

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_isDisposed != 0, this);

    internal void AddUser()
    {
        Interlocked.Increment(ref _users);
    }

    internal void RemoveUser()
    {
        if (Interlocked.Decrement(ref _users) == 0)
        {
            Free();
            GC.SuppressFinalize(this);
        }
    }

    private void Free()
    {
        NativeMemory.AlignedFree(_memory);
        _memory = null;
        CodeLength = 0;
    }

    private void ReadTypes(ByteReader r, Dictionary<string, Signature> signatures)
    {
        var types = new TypeDefinition[r.Count(16)];
        for (int i = 0; i < types.Length; i++)
        {
            string name = r.String();
            TypeKind kind = r.Enum(TypeKind.Coroutine);
            var flags = (TypeFlags)r.Byte();
            int parent = r.Int32(), size = r.Int32(), alignment = r.Int32();
            var fields = new FieldDefinition[r.Count(13)];
            for (int f = 0; f < fields.Length; f++)
            {
                fields[f] = new FieldDefinition(r.String(), r.Enum(FieldKind.Struct), r.Int32(), r.Int32());
            }

            int slots = r.Int32();
            var virtuals = new VirtualMethod[r.Count(8)];
            for (int v = 0; v < virtuals.Length; v++)
            {
                virtuals[v] = new VirtualMethod(r.Int32(), r.Int32());
            }

            var interfaces = new InterfaceImplementation[r.Count(8)];
            for (int n = 0; n < interfaces.Length; n++)
            {
                interfaces[n] = new InterfaceImplementation(r.Int32(), r.Int32Array());
            }

            var methods = new InterfaceMethodDefinition[r.Count(8)];
            for (int m = 0; m < methods.Length; m++)
            {
                methods[m] = new InterfaceMethodDefinition(r.String(), r.Signature(signatures));
            }

            types[i] = new TypeDefinition
            {
                Name = name, Kind = kind, Flags = flags, Parent = parent, Size = size, Alignment = alignment,
                Fields = fields, VTableLength = slots, VirtualMethods = virtuals, Interfaces = interfaces,
                Methods = methods, ElementKind = r.Enum(FieldKind.Struct), ElementType = r.Int32(),
                TypeArguments = r.Int32Array(), LayoutHash = r.UInt64(), Shapes = flags.HasFlag(TypeFlags.Shaped) ? r.Int32Array() : [],
            };
        }

        Types = types;
        if (Array.Exists(types, t => t.Shapes.Length > 0))
        {
            ReadShapes(ref r);
        }
    }

    private void ReadShapes(ref ByteReader r)
    {
        var shapes = new VariantShape[r.Count(17)];
        for (int i = 0; i < shapes.Length; i++)
        {
            string name = r.String(), head = r.String();
            var flags = (ShapeFlags)r.Byte();
            var arguments = new ShapeArgument[r.Count(5)];
            for (int a = 0; a < arguments.Length; a++)
            {
                int shape = r.Int32(), how = r.Byte();
                arguments[a] = new ShapeArgument(shape, (ArgumentRule)(how & 3), (how & 4) != 0, (how & 8) != 0, (how & 16) != 0);
            }

            shapes[i] = new VariantShape(name, head, flags, arguments, r.Int32Array());
            Check(Array.TrueForAll(arguments, a => IsShape(a.Shape) && a.Rule <= ArgumentRule.In) && Array.TrueForAll(shapes[i].Bases, IsShape), name, "shape");
        }

        foreach (TypeDefinition type in Types)
        {
            Check(type.Shapes.Length == 0 || (type.Flags.HasFlag(TypeFlags.Shared) && Array.TrueForAll(type.Shapes, IsShape)), type.Name, "shape");
        }

        Shapes = shapes;

        bool IsShape(int index) => (uint)index < (uint)shapes.Length;
    }

    private void ReadImports(ByteReader r, Dictionary<string, Signature> signatures)
    {
        var imports = new ImportDefinition[r.Count(8)];
        for (int i = 0; i < imports.Length; i++)
        {
            ImportKind kind = r.Enum(ImportKind.Declarations);
            string module = r.String();
            if (kind == ImportKind.Declarations)
            {
                var declarations = new (ulong, ulong)[r.Count(16)];
                for (int d = 0; d < declarations.Length; d++)
                {
                    declarations[d] = (r.UInt64(), r.UInt64());
                }

                imports[i] = new ImportDefinition(kind, module, "", null, 0, default) { Declarations = declarations };
                continue;
            }

            string name = r.String();
            Signature? signature = kind is ImportKind.Function or ImportKind.HostFunction ? r.Signature(signatures) : null;
            imports[i] = new ImportDefinition(kind, module, name, signature, r.UInt64(), r.Enum(FieldKind.Struct));
        }

        Imports = imports;
    }

    private void ReadCodeAndConstants(ReadOnlySpan<byte> code, ByteReader r)
    {
        if (code.Length % sizeof(Instruction) != 0)
        {
            throw new InvalidModuleException("The code section has an invalid size.");
        }

        var literals = new byte[r.Count(4)][];
        for (int i = 0; i < literals.Length; i++)
        {
            literals[i] = r.ByteArray();
            if (!System.Text.Unicode.Utf8.IsValid(literals[i]))
            {
                throw new InvalidModuleException("A string literal is not valid UTF-8.");
            }
        }

        var constants = new (int Offset, int Size)[r.Count(4)];
        long offset = 0;
        for (int i = 0; i < constants.Length; i++)
        {
            int size = r.Int32();
            if (size < 0 || offset + size > int.MaxValue - 8)
            {
                throw new InvalidModuleException("A constant has an invalid size.");
            }

            constants[i] = ((int)offset, size);
            offset = (offset + size + 7) & ~7;
        }

        ReadOnlySpan<byte> data = r.Bytes((int)offset);
        _memory = (byte*)NativeMemory.AlignedAlloc((nuint)Math.Max((long)code.Length + data.Length, 1), 64);
        code.CopyTo(new Span<byte>(_memory, code.Length));
        data.CopyTo(new Span<byte>(_memory + code.Length, data.Length));
        CodeLength = code.Length / sizeof(Instruction);
        _constantsStart = code.Length;
        _constants = constants;
        Literals = literals;
    }

    private void ReadFunctions(ByteReader r, Dictionary<string, Signature> signatures)
    {
        var functions = new FunctionDefinition[r.Count(40)];
        for (int i = 0; i < functions.Length; i++)
        {
            string name = r.String();
            Signature signature = r.Signature(signatures);
            var flags = (FunctionFlags)r.UInt16();
            int codeOffset = r.Int32(), codeLength = r.Int32();
            var frame = new FrameLayout(r.UInt16(), r.UInt16(), r.UInt16(), r.Int32(), r.UInt16(), r.UInt16());
            int[] refs = r.Int32Array(), weak = r.Int32Array();
            int handlerCount = r.Count(20);
            HandlerDefinition[] handlers = handlerCount == 0 ? [] : new HandlerDefinition[handlerCount];
            for (int h = 0; h < handlers.Length; h++)
            {
                handlers[h] = new HandlerDefinition(r.Int32(), r.Int32(), r.Int32(), r.Int32(), r.Int32());
            }

            Check(codeOffset >= 0 && codeLength > 0 && (long)codeOffset + codeLength <= CodeLength, name, "code range");
            Check(frame.MemoryBytes is >= 0 and <= ushort.MaxValue * 8 && frame.Size <= ushort.MaxValue, name, "frame");
            Check(frame.Shared >= Math.Max(signature.Parameters.Length, signature.Results.Length), name, "frame");
            CheckOffsets(refs, frame, name);
            CheckOffsets(weak, frame, name);

            functions[i] = new FunctionDefinition
            {
                Name = name, Signature = signature, Flags = flags, CodeOffset = codeOffset, CodeLength = codeLength,
                Frame = frame, MemoryRefs = refs, MemoryWeakRefs = weak, Handlers = handlers,
            };
        }

        Functions = functions;

        static void CheckOffsets(int[] offsets, FrameLayout frame, string name)
        {
            foreach (int offset in offsets)
            {
                Check(offset >= 0 && offset % 8 == 0 && offset + 8 <= frame.MemoryBytes, name, "memory area");
            }
        }
    }

    private void ReadGlobals(ByteReader r)
    {
        var globals = new GlobalDefinition[r.Count(14)];
        for (int i = 0; i < globals.Length; i++)
        {
            string name = r.String();
            FieldKind kind = r.Enum(FieldKind.Struct);
            int typeIndex = r.Int32(), offset = r.Int32();
            byte visibility = r.Byte();
            Check(visibility <= 3, name, "visibility");
            globals[i] = new GlobalDefinition(name, kind, typeIndex, offset, visibility == 1, visibility == 2, visibility == 3);
        }

        Globals = globals;
        GlobalData = r.ByteArray();
    }

    private void ReadDebug(ByteReader r)
    {
        if (r.IsAtEnd)
        {
            return;
        }

        SourceName = r.String();
        IReadOnlyList<FunctionDefinition> functions = Functions;
        for (int i = 0; i < functions.Count; i++)
        {
            var lines = new LineEntry[r.Count(8)];
            for (int l = 0; l < lines.Length; l++)
            {
                lines[l] = new LineEntry(r.Int32(), r.Int32());
            }

            functions[i].Lines = lines;
        }
    }

    private void CheckIndexes()
    {
        int types = Types.Count + ImportsOf(ImportKind.Type).Count();
        int functions = Functions.Count + ImportsOf(ImportKind.Function).Count();
        foreach (TypeDefinition type in Types)
        {
            CheckType(type, types, functions);
        }

        foreach (FunctionDefinition f in Functions)
        {
            foreach (HandlerDefinition h in f.Handlers)
            {
                Check(
                    h.Start >= 0 && h.Start < h.End && h.End <= f.CodeLength && h.Target >= 0 && h.Target < f.CodeLength
                        && h.Type >= -1 && h.Type < types
                        && h.Register >= f.Frame.FirstOwned && h.Register < f.Frame.FirstWeak,
                    f.Name,
                    "exception handler");
            }
        }

        foreach (GlobalDefinition g in Globals)
        {
            Check(IsOptional(g.TypeIndex, types) && IsField(g.Kind, g.TypeIndex, g.Offset, GlobalData.Length), g.Name, "global");
            Check(
                g.Kind < FieldKind.Function || GlobalData.Span[g.Offset..(g.Offset + Math.Max(SizeOf(g.Kind, g.TypeIndex), 0))].IndexOfAnyExcept((byte)0) < 0,
                g.Name,
                "initial value");
        }

        Check(
            Initializer == -1 || ((uint)Initializer < (uint)Functions.Count
                && Functions[Initializer].Signature.Parameters.Length == 0
                && Functions[Initializer].Signature.Results.Length == 0),
            Name,
            "initializer");
    }

    private void CheckType(TypeDefinition type, int types, int functions)
    {
        Check(type.Kind < TypeKind.Primitive && IsOptional(type.Parent, types), type.Name, "kind or parent");
        Check(type.Size is >= 0 and <= ushort.MaxValue && type.Alignment is 1 or 2 or 4 or 8, type.Name, "size");
        Check(type.VTableLength is >= 0 and <= ushort.MaxValue && type.LayoutHash != 0, type.Name, "vtable");
        Check(type.Kind != TypeKind.Array || type.ElementKind != FieldKind.Struct || (uint)type.ElementType < (uint)types, type.Name, "element type");
        Check(IsOptional(type.ElementType, types), type.Name, "element type");
        foreach (FieldDefinition field in type.Fields)
        {
            Check(IsOptional(field.TypeIndex, types) && IsField(field.Kind, field.TypeIndex, field.Offset, type.Size), type.Name, $"field '{field.Name}'");
        }

        foreach (VirtualMethod method in type.VirtualMethods)
        {
            Check((uint)method.Slot < (uint)type.VTableLength && (uint)method.Function < (uint)functions, type.Name, "virtual method");
        }

        foreach (InterfaceImplementation implementation in type.Interfaces)
        {
            Check((uint)implementation.InterfaceType < (uint)types, type.Name, "interface");
            foreach (int method in implementation.Methods)
            {
                Check(method < 0 ? ~method < type.VTableLength : method < functions, type.Name, "interface method");
            }
        }

        foreach (int argument in type.TypeArguments)
        {
            Check((uint)argument < (uint)types, type.Name, "type argument");
        }
    }

    /// <summary>Size of a field, or -1 for a struct of another module, which the linker checks.</summary>
    private int SizeOf(FieldKind kind, int type) =>
        kind != FieldKind.Struct ? FieldKinds.SizeOf(kind) : (uint)type < (uint)Types.Count ? Types[type].Size : -1;

    private bool IsField(FieldKind kind, int type, int offset, int area)
    {
        int size = SizeOf(kind, type);
        int alignment = kind != FieldKind.Struct ? size : (uint)type < (uint)Types.Count ? Types[type].Alignment : 1;
        return offset >= 0 && (kind != FieldKind.Struct || type >= 0) && alignment is 1 or 2 or 4 or 8
            && offset % alignment == 0 && (long)offset + Math.Max(size, 0) <= area;
    }

    private static bool IsOptional(int index, int count) => index >= -1 && index < count;

    private static void Check(bool condition, string symbol, string what)
    {
        if (!condition)
        {
            throw new InvalidModuleException($"'{symbol}' has an invalid {what}.");
        }
    }
}
