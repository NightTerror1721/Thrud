using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Thrud.Runtime.Bytecode;

/// <summary>
/// Builds a module file. Indexes returned for imported types and functions are provisional, because the final
/// ones come after the module's own; <see cref="Build"/> replaces them wherever the operand table says that
/// an operand is a type or a function.
/// </summary>
public sealed class ModuleBuilder
{
    // Types also travel in 16-bit operands, so their mark must survive the truncation.
    private const int ImportedType = 0x8000;
    private const int ImportedFunction = 0x4000_0000;

    private readonly List<TypeDefinition> _types = [];
    private readonly List<FunctionBuilder> _functions = [];
    private readonly List<ImportDefinition> _imports = [];
    private readonly List<byte[]> _literals = [];
    private readonly Dictionary<string, int> _literalIndexes = new(StringComparer.Ordinal);
    private readonly List<Func<byte[]>> _constants = [];
    private readonly List<GlobalDefinition> _globals = [];
    private readonly List<(int Offset, byte[] Value)> _globalValues = [];
    private int _globalSize;

    public ModuleBuilder(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    public string Name { get; }

    /// <summary>Source file name for the debug section.</summary>
    public string SourceName { get; set; } = "";

    /// <summary>Function that runs when the module is loaded, or -1.</summary>
    public int Initializer { get; set; } = -1;

    /// <summary>Whether to write the debug section.</summary>
    public bool IncludeDebugInfo { get; set; } = true;

    /// <summary>The types that <see cref="SetShapes"/> gives, and those they mention.</summary>
    public IReadOnlyList<VariantShape> Shapes { get; set; } = [];

    /// <summary>What other modules need to be compiled against the file; null for none.</summary>
    public ModuleMetadata? Metadata { get; set; }

    /// <summary>The attributes that the host can read. A file without any has no section for them.</summary>
    public IReadOnlyList<AttributeDefinition> Attributes { get; set; } = [];

    /// <summary>What reflection reads; null for a file without it.</summary>
    internal ReflectionData? Reflection { get; set; }

    public int DefineType(TypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);
        _types.Add(type);
        return _types.Count - 1;
    }

    /// <summary>Reserves a type index, to let types refer to each other. Complete it with <see cref="SetType"/>.</summary>
    public int DeclareType()
    {
        _types.Add(null!);
        return _types.Count - 1;
    }

    public void SetType(int index, TypeDefinition type) => _types[index] = type;

    /// <summary>Gives a class already defined one more interface: one that is only known to be needed later.</summary>
    public void AddImplementation(int type, InterfaceImplementation implementation)
    {
        ArgumentNullException.ThrowIfNull(implementation);
        _types[type].Add(implementation);
    }

    /// <summary>Gives a shared type already defined its <see cref="TypeDefinition.Shapes"/>.</summary>
    public void SetShapes(int type, int[] shapes) => _types[type].SetShapes(shapes);

    /// <summary>Lets other modules import a type already defined: of any package, or only those of its own.</summary>
    public void Publish(int type, bool isPublic) => _types[type].Publish(isPublic);

    /// <summary>The same for a function that is not public, by its index, with the name that they import it by.</summary>
    public void PublishFunction(int function, string name)
    {
        _functions[function].Flags |= FunctionFlags.Internal;
        _functions[function].Name = name;
    }

    /// <summary>The same for a global that is not public, by its place among them.</summary>
    public void PublishGlobal(int global) => _globals[global] = _globals[global] with { IsInternal = !_globals[global].IsPublic };

    public FunctionBuilder DefineFunction(string name, Signature signature, FrameLayout frame, FunctionFlags flags = 0)
    {
        ArgumentNullException.ThrowIfNull(signature);
        var function = new FunctionBuilder(this, _functions.Count, name, signature, frame, flags);
        _functions.Add(function);
        return function;
    }

    public int ImportHostFunction(string module, string name, Signature signature) =>
        Import(new ImportDefinition(ImportKind.HostFunction, module, name, signature, 0, default));

    /// <param name="hash">That of the function among the <see cref="ModuleMetadata.Declarations"/> of its module, or 0.</param>
    public int ImportFunction(string module, string name, Signature signature, ulong hash = 0) =>
        ImportedFunction | Import(new ImportDefinition(ImportKind.Function, module, name, signature, hash, default));

    public int ImportType(string module, string name, ulong layoutHash = 0) =>
        ImportedType | Import(new ImportDefinition(ImportKind.Type, module, name, null, layoutHash, default));

    public int ImportGlobal(string module, string name, FieldKind kind, ulong hash = 0) =>
        Import(new ImportDefinition(ImportKind.Global, module, name, null, hash, kind));

    /// <summary>Notes that the code depends on declarations of another module as they are now, though no instruction names them.</summary>
    /// <param name="declarations">The <see cref="ModuleMetadata.HashOf"/> of the name of each one, and its hash.</param>
    public void DependOn(string module, IReadOnlyList<(ulong Name, ulong Hash)> declarations) =>
        _imports.Add(new ImportDefinition(ImportKind.Declarations, module, "", null, 0, default) { Declarations = declarations });

    public int AddLiteral(string text)
    {
        if (!_literalIndexes.TryGetValue(text, out int index))
        {
            index = _literals.Count;
            _literals.Add(Encoding.UTF8.GetBytes(text));
            _literalIndexes.Add(text, index);
        }

        return index;
    }

    /// <summary>Adds a constant of flattened registers, for <see cref="OpCode.LoadConstN"/>.</summary>
    public int AddConstant(ReadOnlySpan<ulong> registers)
    {
        byte[] bytes = MemoryMarshal.AsBytes(registers).ToArray();
        _constants.Add(() => bytes);
        return _constants.Count - 1;
    }

    /// <summary>Adds a global and returns its byte offset.</summary>
    /// <param name="initialValue">Its bytes in memory form, or empty for zero.</param>
    /// <param name="layout">The size and the alignment of a struct of another module, which the builder does not know.</param>
    /// <param name="isShared">Every module that defines one with this name uses that of the first one loaded, through an import from no module.</param>
    public int DefineGlobal(string name, FieldKind kind, int typeIndex = -1, bool isPublic = false, ReadOnlySpan<byte> initialValue = default, (int Size, int Alignment)? layout = null, bool isShared = false)
    {
        (int size, int alignment) = kind == FieldKind.Struct
            ? layout ?? (_types[typeIndex].Size, _types[typeIndex].Alignment)
            : (FieldKinds.SizeOf(kind), FieldKinds.SizeOf(kind));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(initialValue.Length, size);
        int offset = AlignUp(_globalSize, alignment);
        _globalSize = offset + size;
        _globals.Add(new GlobalDefinition(name, kind, typeIndex, offset, isPublic, IsShared: isShared));
        _globalValues.Add((offset, initialValue.ToArray()));
        return offset;
    }

    /// <summary>
    /// Gives each field its natural offset, after the first <paramref name="start"/> bytes, which belong to
    /// the parent class.
    /// </summary>
    /// <returns>The fields with offsets, the size and the alignment.</returns>
    public (FieldDefinition[] Fields, int Size, int Alignment) Layout(
        IEnumerable<FieldDefinition> fields, int start = 0, int alignment = 1)
    {
        ArgumentNullException.ThrowIfNull(fields);
        int offset = start;
        var result = new List<FieldDefinition>();
        foreach (FieldDefinition field in fields)
        {
            (int size, int fieldAlignment) = field.Kind == FieldKind.Struct
                ? (_types[field.TypeIndex].Size, _types[field.TypeIndex].Alignment)
                : (FieldKinds.SizeOf(field.Kind), FieldKinds.SizeOf(field.Kind));
            offset = AlignUp(offset, fieldAlignment);
            result.Add(field with { Offset = offset });
            offset += size;
            alignment = Math.Max(alignment, fieldAlignment);
        }

        return ([.. result], AlignUp(offset, alignment), alignment);
    }

    /// <summary>Writes the module file.</summary>
    /// <exception cref="InvalidOperationException">A label was never placed, or a type never completed.</exception>
    public byte[] Build()
    {
        if (_types.Contains(null!))
        {
            throw new InvalidOperationException("A declared type was never completed.");
        }

        // Functions first: finishing them can still add constants. The file is written once, into an array of
        // its final size, and the code of each function is copied straight into it, so that a large module does
        // not copy its code through growing buffers.
        var functions = new ByteWriter();
        functions.Int32(_functions.Count);
        int instructions = 0;
        foreach (FunctionBuilder function in _functions)
        {
            WriteFunction(functions, function, instructions);
            instructions += function.Code.Count;
        }

        var header = new ByteWriter();
        header.String(Name);
        header.Int32(Initializer);
        byte[] headerBytes = header.ToArray();

        const int CodeSection = 3;
        byte[][] sections =
        [
            WriteTypes(), WriteConstants(), functions.ToArray(), [],
            WriteImports(), WriteGlobals(), IncludeDebugInfo ? WriteDebug() : [],
            .. Metadata is null ? Array.Empty<byte[]>() : [Metadata.ToArray()],
            .. Attributes.Count == 0 ? Array.Empty<byte[]>() : [AttributeDefinition.Write(Attributes)],
            .. Reflection is null ? Array.Empty<byte[]>() : [Reflection.Write(FinalType)],
        ];
        int codeLength = instructions * Unsafe.SizeOf<Instruction>();
        int SectionLength(int index) => index == CodeSection ? codeLength : sections[index].Length;

        int first = AlignUp(8 + (sections.Length * 8) + headerBytes.Length, 8);
        int total = first;
        for (int i = 0; i < sections.Length; i++)
        {
            total = AlignUp(total, 8) + SectionLength(i);
        }

        var file = new byte[total];
        Span<byte> span = file;
        BinaryPrimitives.WriteInt32LittleEndian(span, (int)ThrudModule.Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], ThrudModule.FormatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(span[6..], (ushort)((Metadata is null ? 0 : ThrudModule.HasMetadata) | (Attributes.Count == 0 ? 0 : ThrudModule.HasAttributes) | (Reflection is null ? 0 : ThrudModule.HasReflection)));
        int offset = first;
        int position = 8;
        for (int i = 0; i < sections.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(span[position..], offset);
            BinaryPrimitives.WriteInt32LittleEndian(span[(position + 4)..], SectionLength(i));
            position += 8;
            if (i == CodeSection)
            {
                Span<Instruction> code = MemoryMarshal.Cast<byte, Instruction>(span.Slice(offset, codeLength));
                int start = 0;
                foreach (FunctionBuilder function in _functions)
                {
                    Span<Instruction> part = code.Slice(start, function.Code.Count);
                    CollectionsMarshal.AsSpan(function.Code).CopyTo(part);
                    PatchImports(part);
                    start += part.Length;
                }
            }
            else
            {
                sections[i].CopyTo(span[offset..]);
            }

            offset = AlignUp(offset + SectionLength(i), 8);
        }

        headerBytes.CopyTo(span[position..]);
        return file;
    }

    internal int AddConstant(Func<byte[]> contents)
    {
        _constants.Add(contents);
        return _constants.Count - 1;
    }

    private static int AlignUp(int value, int alignment) => (value + alignment - 1) & ~(alignment - 1);

    private int Import(ImportDefinition import)
    {
        int index = 0;
        foreach (ImportDefinition other in _imports)
        {
            if (other.Kind == import.Kind)
            {
                if (other.Module == import.Module && other.Name == import.Name)
                {
                    return index;
                }

                index++;
            }
        }

        _imports.Add(import);
        return index;
    }

    private int FinalType(int index) =>
        index >= 0 && (index & ImportedType) != 0 ? _types.Count + (index & ~ImportedType) : index;

    private int FinalFunction(int index) =>
        index >= 0 && (index & ImportedFunction) != 0 ? _functions.Count + (index & ~ImportedFunction) : index;

    private void PatchImports(Span<Instruction> code)
    {
        for (int i = 0; i < code.Length; i++)
        {
            Instruction ins = code[i];
            OpCodeInfo info = OpCodeInfo.Get(ins.Op);
            if (info.B == Operand.Function)
            {
                code[i] = new Instruction(ins.Op, ins.A, FinalFunction(ins.Bx));
            }
            else if (info.B == Operand.Type)
            {
                code[i] = new Instruction(ins.Op, ins.A, FinalType(ins.Bx));
            }
            else if (info.C == Operand.Type)
            {
                code[i] = new Instruction(ins.Op, ins.A, ins.B, checked((ushort)FinalType(ins.C)));
            }

            i += info.Length - 1;
        }
    }

    private void WriteFunction(ByteWriter w, FunctionBuilder f, int codeOffset)
    {
        f.Finish();
        w.String(f.Name);
        w.String(f.Signature.Text);
        w.UInt16((ushort)f.Flags);
        w.Int32(codeOffset);
        w.Int32(f.Code.Count);
        w.UInt16(checked((ushort)f.Frame.Shared));
        w.UInt16(checked((ushort)f.Frame.Strong));
        w.UInt16(checked((ushort)f.Frame.Weak));
        w.Int32(f.Frame.MemoryBytes);
        w.UInt16(checked((ushort)f.Frame.Locals));
        w.UInt16(checked((ushort)f.Frame.Window));
        w.Int32Array(f.MemoryRefs);
        w.Int32Array(f.MemoryWeakRefs);
        List<HandlerDefinition> handlers = f.Handlers;
        w.Int32(handlers.Count);
        foreach (HandlerDefinition h in handlers)
        {
            w.Int32(h.Start);
            w.Int32(h.End);
            w.Int32(h.Target);
            w.Int32(FinalType(h.Type));
            w.Int32(h.Register);
        }
    }

    private byte[] WriteTypes()
    {
        var w = new ByteWriter();
        w.Int32(_types.Count);
        foreach (TypeDefinition type in _types)
        {
            w.String(type.Name);
            w.Byte((byte)type.Kind);
            w.Byte((byte)type.Flags);
            w.Int32(FinalType(type.Parent));
            w.Int32(type.Size);
            w.Int32(type.Alignment);
            w.Int32(type.Fields.Length);
            foreach (FieldDefinition field in type.Fields)
            {
                w.String(field.Name);
                w.Byte((byte)field.Kind);
                w.Int32(FinalType(field.TypeIndex));
                w.Int32(field.Offset);
            }

            w.Int32(type.VTableLength);
            w.Int32(type.VirtualMethods.Length);
            foreach (VirtualMethod method in type.VirtualMethods)
            {
                w.Int32(method.Slot);
                w.Int32(FinalFunction(method.Function));
            }

            w.Int32(type.Interfaces.Length);
            foreach (InterfaceImplementation implementation in type.Interfaces)
            {
                w.Int32(FinalType(implementation.InterfaceType));
                w.Int32Array(Array.ConvertAll(implementation.Methods, FinalFunction));
            }

            w.Int32(type.Methods.Length);
            foreach (InterfaceMethodDefinition method in type.Methods)
            {
                w.String(method.Name);
                w.String(method.Signature.Text);
            }

            w.Byte((byte)type.ElementKind);
            w.Int32(FinalType(type.ElementType));
            w.Int32Array(Array.ConvertAll(type.TypeArguments, FinalType));
            w.UInt64(type.ComputeLayoutHash());
            if (type.Flags.HasFlag(TypeFlags.Shaped))
            {
                w.Int32Array(type.Shapes);
            }
        }

        if (Shapes.Count > 0)
        {
            w.Int32(Shapes.Count);
            foreach (VariantShape shape in Shapes)
            {
                w.String(shape.Name);
                w.String(shape.Head);
                w.Byte((byte)shape.Flags);
                w.Int32(shape.Arguments.Length);
                foreach (ShapeArgument argument in shape.Arguments)
                {
                    w.Int32(argument.Shape);
                    w.Byte((byte)((int)argument.Rule | (argument.IsNullable ? 4 : 0) | (argument.IsReadonly ? 8 : 0) | (argument.IsConst ? 16 : 0)));
                }

                w.Int32Array(shape.Bases);
            }
        }

        return w.ToArray();
    }

    private byte[] WriteConstants()
    {
        var w = new ByteWriter();
        w.Int32(_literals.Count);
        foreach (byte[] literal in _literals)
        {
            w.ByteArray(literal);
        }

        byte[][] constants = [.. _constants.Select(c => c())];
        w.Int32(constants.Length);
        foreach (byte[] constant in constants)
        {
            w.Int32(constant.Length);
        }

        foreach (byte[] constant in constants)
        {
            w.Bytes(constant);
            w.Bytes(new byte[AlignUp(constant.Length, 8) - constant.Length]);
        }

        return w.ToArray();
    }

    private byte[] WriteImports()
    {
        var w = new ByteWriter();
        w.Int32(_imports.Count);
        foreach (ImportDefinition import in _imports)
        {
            w.Byte((byte)import.Kind);
            w.String(import.Module);
            if (import.Kind == ImportKind.Declarations)
            {
                w.Int32(import.Declarations.Count);
                foreach ((ulong name, ulong hash) in import.Declarations)
                {
                    w.UInt64(name);
                    w.UInt64(hash);
                }

                continue;
            }

            w.String(import.Name);
            if (import.Signature is { } signature)
            {
                w.String(signature.Text);
            }

            w.UInt64(import.Hash);
            w.Byte((byte)import.FieldKind);
        }

        return w.ToArray();
    }

    private byte[] WriteGlobals()
    {
        var w = new ByteWriter();
        w.Int32(_globals.Count);
        foreach (GlobalDefinition global in _globals)
        {
            w.String(global.Name);
            w.Byte((byte)global.Kind);
            w.Int32(FinalType(global.TypeIndex));
            w.Int32(global.Offset);
            w.Byte(global.IsShared ? (byte)3 : global.IsPublic ? (byte)1 : global.IsInternal ? (byte)2 : (byte)0);
        }

        var data = new byte[_globalSize];
        foreach ((int offset, byte[] value) in _globalValues)
        {
            value.CopyTo(data, offset);
        }

        w.ByteArray(data);
        return w.ToArray();
    }

    private byte[] WriteDebug()
    {
        var w = new ByteWriter();
        w.String(SourceName);
        foreach (FunctionBuilder function in _functions)
        {
            w.Int32(function.Lines.Count);
            foreach (LineEntry line in function.Lines)
            {
                w.Int32(line.Instruction);
                w.Int32(line.Line);
            }
        }

        return w.ToArray();
    }
}

/// <summary>A position in a function's code, used as a jump target.</summary>
public readonly record struct Label(int Id);

/// <summary>Emits the code of one function. The frame's areas are chosen by the caller beforehand.</summary>
public sealed class FunctionBuilder
{
    private readonly ModuleBuilder _module;
    private readonly List<int> _labels = [];
    private readonly List<(int Instruction, Label Target)> _jumps = [];
    private readonly List<(Label Start, Label End, Label Target, int Type, int Register)> _handlers = [];

    internal FunctionBuilder(ModuleBuilder module, int index, string name, Signature signature, FrameLayout frame, FunctionFlags flags)
    {
        _module = module;
        Index = index;
        Name = name;
        Signature = signature;
        Frame = frame;
        Flags = flags;
    }

    public int Index { get; }

    public string Name { get; internal set; }

    public Signature Signature { get; }

    public FrameLayout Frame { get; }

    public FunctionFlags Flags { get; internal set; }

    /// <summary>Byte offsets of the strong references in the memory area.</summary>
    public int[] MemoryRefs { get; set; } = [];

    /// <summary>Byte offsets of the weak references in the memory area.</summary>
    public int[] MemoryWeakRefs { get; set; } = [];

    internal List<Instruction> Code { get; } = [];

    internal List<LineEntry> Lines { get; } = [];

    internal List<HandlerDefinition> Handlers { get; } = [];

    public void Emit(OpCode op, int a = 0, int b = 0, int c = 0)
    {
        Require(op, OpCodeInfo.Get(op).Format is InstructionFormat.None or InstructionFormat.A or InstructionFormat.ABC or InstructionFormat.ABsC);
        Code.Add(new Instruction(op, Operand16(a), Operand16(b), Operand16(c)));
    }

    /// <summary>Emits an instruction with a 32-bit second operand.</summary>
    public void EmitWide(OpCode op, int a, int bx)
    {
        Require(op, OpCodeInfo.Get(op).IsWide);
        Code.Add(new Instruction(op, Operand16(a), bx));
    }

    /// <summary>Emits an instruction followed by its extension word.</summary>
    public void EmitExtended(OpCode op, ulong extension, int a, int b = 0, int c = 0)
    {
        Require(op, OpCodeInfo.Get(op).HasExtension);
        Code.Add(new Instruction(op, Operand16(a), Operand16(b), Operand16(c)));
        Code.Add(new Instruction(extension));
    }

    /// <summary>Emits any instruction whose last operand is a jump offset.</summary>
    public void EmitJump(OpCode op, Label target, int a = 0, int b = 0)
    {
        OpCodeInfo info = OpCodeInfo.Get(op);
        Require(op, info.A == Operand.Jump || info.B == Operand.Jump || info.C == Operand.Jump);
        _jumps.Add((Code.Count, target));
        Code.Add(new Instruction(op, Operand16(a), Operand16(b)));
    }

    public void EmitSwitch(int register, ReadOnlySpan<Label> targets, Label otherwise)
    {
        Label[] all = [otherwise, .. targets];
        int position = Code.Count;
        int table = _module.AddConstant(() =>
        {
            // Layout: count, default offset, offsets.
            var bytes = new byte[4 + (all.Length * 4)];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, all.Length - 1);
            for (int i = 0; i < all.Length; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4 + (i * 4)), PositionOf(all[i]) - position);
            }

            return bytes;
        });
        Code.Add(new Instruction(OpCode.Switch, Operand16(register), table));
    }

    public Label DefineLabel()
    {
        _labels.Add(-1);
        return new Label(_labels.Count - 1);
    }

    /// <summary>Places a label at the next instruction.</summary>
    public void Mark(Label label) => _labels[label.Id] = Code.Count;

    /// <summary>Protects the instructions from <paramref name="start"/> to <paramref name="end"/>, exclusive.</summary>
    /// <param name="type">Class caught, or -1 for any.</param>
    /// <param name="register">Owned register that receives the exception.</param>
    public void AddHandler(Label start, Label end, Label target, int type, int register) =>
        _handlers.Add((start, end, target, type, register));

    /// <summary>Records that the next instruction comes from this source line.</summary>
    public void SetLine(int line)
    {
        if (Lines.Count == 0 || Lines[^1].Line != line)
        {
            Lines.Add(new LineEntry(Code.Count, line));
        }
    }

    internal void Finish()
    {
        foreach ((int position, Label target) in _jumps)
        {
            Instruction ins = Code[position];
            int offset = PositionOf(target) - position;
            if (OpCodeInfo.Get(ins.Op).Format != InstructionFormat.ABsC)
            {
                Code[position] = new Instruction(ins.Op, ins.A, offset);
            }
            else if (offset == (short)offset)
            {
                Code[position] = new Instruction(ins.Op, ins.A, ins.B, (ushort)offset);
            }
            else
            {
                throw new InvalidOperationException(
                    $"A jump in '{Name}' is too long for {ins.Op}; use a comparison and {OpCode.JmpIf}.");
            }
        }

        _jumps.Clear();
        Handlers.Clear();
        Handlers.AddRange(_handlers.Select(h => new HandlerDefinition(
            PositionOf(h.Start), PositionOf(h.End), PositionOf(h.Target), h.Type, h.Register)));
    }

    private int PositionOf(Label label) => _labels[label.Id] >= 0
        ? _labels[label.Id]
        : throw new InvalidOperationException($"A label of '{Name}' was never placed.");

    /// <summary>Accepts both the signed and the unsigned reading of 16 bits.</summary>
    private static ushort Operand16(int value) => value is >= short.MinValue and <= ushort.MaxValue
        ? (ushort)value
        : throw new ArgumentOutOfRangeException(nameof(value), value, "The operand does not fit in 16 bits.");

    private static void Require(OpCode op, bool condition)
    {
        if (!condition)
        {
            throw new ArgumentException($"{op} has another format.", nameof(op));
        }
    }
}
