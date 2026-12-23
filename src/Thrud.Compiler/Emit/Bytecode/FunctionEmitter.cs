using Thrud.Compiler.Binding;
using Thrud.Compiler.Lowering;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Text;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>
/// The code of one function, before its registers are placed. The list belongs to the emitter that made it and
/// is reused by its next function.
/// </summary>
internal readonly struct FunctionCode(List<Ir> code, int virtuals, int window, int labels, int memoryBytes, List<int[]> tables, HashSet<int> owned, HashSet<int> weak, List<int> memoryRefs, HashSet<int> pairs, List<RegionCode> regions)
{
    /// <summary>The regions that <see cref="IrKind.Region"/> marks open and close, with their handlers.</summary>
    public List<RegionCode> Regions { get; } = regions;

    /// <summary>The virtual registers, counted from 0, that start a pair: a span, or a range for ViewSlice.</summary>
    public HashSet<int> Pairs { get; } = pairs;

    /// <summary>The byte offsets of the references in the memory area, which the frame owns.</summary>
    public List<int> MemoryRefs { get; } = memoryRefs;

    public List<Ir> Code { get; } = code;

    /// <summary>The virtual registers, counted from 0, that hold counted references: the allocator puts them in the strong area.</summary>
    public HashSet<int> Owned { get; } = owned;

    /// <summary>The virtual registers, counted from 0, that hold counted weak references, in the weak area.</summary>
    public HashSet<int> Weak { get; } = weak;

    /// <summary>The labels of each <see cref="IrKind.Switch"/>: the default first, then one per index.</summary>
    public List<int[]> Tables { get; } = tables;

    /// <summary>Bytes of the memory area of the frame: the locals whose address is taken, and temporaries for calls.</summary>
    public int MemoryBytes { get; } = memoryBytes;

    public int Virtuals { get; } = virtuals;

    /// <summary>Registers of the outgoing window that the calls use.</summary>
    public int Window { get; } = window;

    public int Labels { get; } = labels;
}

/// <summary>
/// Turns a lowered function into IR: typed instructions, fused compare-and-jump, instructions with a constant
/// operand where one fits, and arguments evaluated straight into the outgoing window. Each local is a virtual
/// register; the allocator places them afterwards.
/// </summary>
/// <remarks>
/// A struct or a tuple is flattened: one register per scalar leaf, so a value of n leaves is n consecutive IR
/// numbers: n virtual registers, n parameters, or n registers of the window. A local whose address is taken
/// lives in the memory area of the frame instead, read and written through one pointer to that area.
/// </remarks>
internal sealed partial class FunctionEmitter
{
    private readonly List<Ir> _code = [];
    private readonly List<int[]> _tables = [];
    private readonly Dictionary<LocalSymbol, int> _locals = [];
    private readonly Dictionary<LocalSymbol, int> _memory = [];
    private readonly Dictionary<ParameterSymbol, int> _parameters = [];

    /// <summary>In shared generic code, the registers of the type handles it received.</summary>
    private readonly Dictionary<TypeParameterSymbol, int> _handles = [];

    /// <summary>Where in the memory area this lives, when a view reaches its elements.</summary>
    private int _thisMemory;

    /// <summary>
    /// The element of a span an assignment writes, while its value is emitted: <c>s[i] op= v</c> reads the same
    /// element, whose address ViewPtr checked once.
    /// </summary>
    private (BoundElementAccess Element, Place Place)? _viewTarget;
    private readonly Dictionary<LabelSymbol, int> _labels = [];
    private readonly List<RegionCode> _regions = [];
    private readonly Dictionary<HandlerRegion, int> _regionIds = [];

    /// <summary>The regions open at this point of the code.</summary>
    private int _openRegions;
    private SourceText _source;
    private FunctionSymbol? _function;
    private int _virtuals;
    private int _labelCount;
    private int _window;
    private int _memoryBytes;

    /// <summary>The pointer to the memory area of the frame, or -1 until something needs it.</summary>
    private int _frame;

    /// <summary>The first register of the window that a call made now may use; the ones below hold arguments.</summary>
    private int _windowBase;

    /// <summary>An emitter for the functions of one file. Its buffers are reused from one function to the next.</summary>
    public FunctionEmitter(SourceText source) => _source = source;

    /// <summary>The message operand of a Panic that marks an end the code never reaches; the module gives it its string.</summary>
    public const long UnreachableMessage = -1;

    /// <summary>Emits one function; the result is valid until the next call.</summary>
    public FunctionCode Emit(LoweredFunction function)
    {
        _code.Clear();
        _tables.Clear();
        _locals.Clear();
        _memory.Clear();
        _parameters.Clear();
        _handles.Clear();
        _labels.Clear();
        _regions.Clear();
        _regionIds.Clear();
        _openRegions = 0;
        _virtuals = 0;
        _labelCount = 0;
        _window = 0;
        _windowBase = 0;
        _memoryBytes = 0;
        _frame = -1;
        _owned.Clear();
        _pairs.Clear();
        _weak.Clear();
        _upgraded.Clear();
        _memoryRefs.Clear();
        _keeps.Clear();
        _borrowedLocals.Clear();
        _function = function.Function;
        if (Module.HasOthers)
        {
            // Code of a generic of another module has the lines of the file of that one.
            _source = _function?.Source ?? Module.Tree.Source;
        }

        if (_function is { } owner)
        {
            // Parameters take consecutive registers: the type handles of shared generic code, this, and then one per
            // leaf, or one pointer by reference.
            int register = 0;
            foreach (TypeParameterSymbol parameter in owner.Handles)
            {
                _handles.Add(parameter, register++);
            }

            if (owner.This is { } self)
            {
                _parameters.Add(self, register);
                register += self.Type.Slots;
            }

            foreach (ParameterSymbol parameter in owner.Parameters)
            {
                _parameters.Add(parameter, register);
                register += parameter.IsByReference ? 1 : parameter.Type.Slots;
            }

            if (owner.ChangesThis && owner.This is { Type.HasReferences: true } changed)
            {
                // The caller lends this, and takes it back counted: the method works on a copy that owns.
                int copy = NewValue(changed.Type);
                Copy(copy, 0, changed.Type);
                _parameters[changed] = copy;
            }

            if (owner.This is { IsInMemory: true } inMemory)
            {
                // A view reaches the elements of this: it lives in memory, and goes back to its registers to return.
                _thisMemory = AllocateValue(inMemory.Type);
                Store(new Place(PlaceKind.Memory, -1, _thisMemory), inMemory.Type, _parameters[inMemory]);
            }
        }

        FindBorrowedLocals(function.Statements);
        _statements = function.Statements;
        _graph = null;
        for (_statement = 0; _statement < _statements.Count; _statement++)
        {
            EmitStatement(_statements[_statement]);
        }

        // A function with a result whose end cannot be reached may still have code that seems to fall through it.
        if (_code.Count == 0 || MayFallThrough())
        {
            Instruction(OpCode.Panic, 0, 0, 0, UnreachableMessage);
        }

        if (_frame >= 0)
        {
            _code.Insert(0, new Ir { Kind = IrKind.Instruction, Op = OpCode.FramePtr, A = _frame, Wide = 0 });
        }

        return new FunctionCode(_code, _virtuals, _window, _labelCount, _memoryBytes, _tables, _owned, _weak, _memoryRefs, _pairs, _regions);
    }

    /// <summary>The number of a region in the function, with its handlers, given the first time it is seen.</summary>
    private int RegionId(HandlerRegion region)
    {
        if (!_regionIds.TryGetValue(region, out int id))
        {
            var handlers = new (int Label, int Type, int Register)[region.Handlers.Count];
            for (int i = 0; i < handlers.Length; i++)
            {
                ExceptionHandler handler = region.Handlers[i];
                int register = Local(handler.Exception);
                if (!IsOwned(register))
                {
                    throw new InvalidOperationException($"The exception of a handler must arrive in an owned register: {handler.Exception.Name}.");
                }

                handlers[i] = (LabelOf(handler.Target), handler.Type is { } type ? TypeIndexOf(type.Body) : -1, register);
            }

            id = _regions.Count;
            _regions.Add(new RegionCode(region.Depth, handlers));
            _regionIds.Add(region, id);
        }

        return id;
    }

    /// <summary>
    /// <c>Throw</c> or <c>Rethrow</c>, which take the reference from an owned register: a new object or a call's
    /// result as it is; a variable or a field counted into a register of its own, since a handler of the
    /// function may still read it.
    /// </summary>
    private void EmitThrow(BoundThrow statement)
    {
        int register;
        switch (Unconverted(statement.Exception))
        {
            case BoundCall { IsConstruction: true } construction:
                register = NewOwned();
                EmitConstruction(construction, register);
                break;
            case BoundCall call:
                register = EmitCall(call, null, raw: true);
                break;
            default:
            {
                int value = ObjectValue(statement.Exception, borrow: true);
                register = NewOwned();
                Instruction(OpCode.RefCopy, register, value);
                break;
            }
        }

        Instruction(statement.IsRethrow ? OpCode.Rethrow : OpCode.Throw, register);
    }

    private bool MayFallThrough()
    {
        for (int i = _code.Count - 1; i >= 0; i--)
        {
            Ir ir = _code[i];
            switch (ir.Kind)
            {
                case IrKind.Line or IrKind.Keep or IrKind.Region:
                    continue;
                case IrKind.Label:
                    return true;
                case IrKind.Jump:
                    return ir.Op != OpCode.Jmp;
                case IrKind.Switch:
                    return false;
                default:
                    return !Registers.EndsBlock(ir.Op);
            }
        }

        return true;
    }

    // IR building.

    private int NewVirtual() => Registers.VirtualBase + _virtuals++;

    /// <summary>Consecutive virtual registers for a value of <paramref name="count"/> leaves.</summary>
    private int NewVirtuals(int count)
    {
        int first = Registers.VirtualBase + _virtuals;
        _virtuals += count;
        return first;
    }

    private int NewLabel() => _labelCount++;

    private int LabelOf(LabelSymbol label)
    {
        if (!_labels.TryGetValue(label, out int id))
        {
            id = NewLabel();
            _labels.Add(label, id);
        }

        return id;
    }

    private void Instruction(OpCode op, int a = 0, int b = 0, int c = 0, long wide = 0) =>
        _code.Add(new Ir { Kind = IrKind.Instruction, Op = op, A = a, B = b, C = c, Wide = wide });

    private void Jump(OpCode op, int label, int a = 0, int b = 0) =>
        _code.Add(new Ir { Kind = IrKind.Jump, Op = op, A = a, B = b, Label = label });

    private void Mark(int label) => _code.Add(new Ir { Kind = IrKind.Label, Label = label });

    private int Local(LocalSymbol local)
    {
        if (!_locals.TryGetValue(local, out int register))
        {
            register = local.IsByReference ? NewVirtual()
                : local.IsWeak ? NewWeak()
                : local.Type.IsReference ? (_borrowedLocals.Contains(local) ? NewVirtual() : NewOwned())
                : NewValue(local.Type);
            _locals.Add(local, register);
        }

        return register;
    }

    /// <summary>Space in the memory area of the frame, aligned for the type.</summary>
    private int Allocate(TypeSymbol type)
    {
        int alignment = Math.Max(1, type.Alignment);
        int offset = (_memoryBytes + alignment - 1) / alignment * alignment;
        _memoryBytes = offset + type.Size;
        return offset;
    }

    private int MemoryOf(LocalSymbol local)
    {
        if (!_memory.TryGetValue(local, out int offset))
        {
            offset = AllocateValue(local.Type);
            _memory.Add(local, offset);
        }

        return offset;
    }

    private int FrameBase()
    {
        if (_frame < 0)
        {
            _frame = NewVirtual();
        }

        return _frame;
    }

    private void Move(int destination, int source)
    {
        if (destination != source)
        {
            Instruction(OpCode.Mov, destination, source);
        }
    }

    /// <summary>Copies a value of <paramref name="count"/> leaves, one register at a time: the registers need not be adjacent once placed.</summary>
    private void MoveRange(int destination, int source, int count)
    {
        if (destination == source)
        {
            return;
        }

        for (int i = 0; i < count; i++)
        {
            Instruction(OpCode.Mov, destination + i, source + i);
        }
    }

    // Places.

    private enum PlaceKind : byte
    {
        /// <summary>Consecutive IR registers from <see cref="Place.Register"/>.</summary>
        Registers,

        /// <summary>Memory at <see cref="Place.Offset"/> from the pointer in <see cref="Place.Register"/>, or from the memory area of the frame when it is -1.</summary>
        Memory,

        /// <summary>The global data at <see cref="Place.Offset"/>.</summary>
        Global,

        /// <summary>The data of the object that <see cref="Place.Register"/> points to, at <see cref="Place.Offset"/> after its header.</summary>
        Object,

        /// <summary>A scalar element of the array in <see cref="Place.Register"/>, whose index is in <see cref="Place.Index"/>.</summary>
        Element,

        /// <summary>
        /// Bytes at <see cref="Place.Offset"/> in an element with parts of the array in <see cref="Place.Register"/>,
        /// whose index is in <see cref="Place.Index"/>: reached through the address that ElemPtr checks and gives.
        /// </summary>
        ElementParts,
    }

    private readonly record struct Place(PlaceKind Kind, int Register, int Offset, int Index = -1, int Stride = 0)
    {
        public Place Field(Member member) => Kind == PlaceKind.Registers
            ? this with { Register = Register + member.Slot }
            : this with { Offset = Offset + member.Offset };
    }

    /// <summary>
    /// Where a variable or a field of one is, or null for a value that is no place. A field of an object evaluates
    /// the reference to it now: borrowed with <paramref name="borrow"/>, so only for an immediate use.
    /// </summary>
    private Place? PlaceOf(BoundExpression expression, bool borrow = true) => expression switch
    {
        BoundVariableExpression { Variable: var variable } => PlaceOfVariable(variable),
        BoundFieldAccess access when access.Receiver.Type.IsClass => new Place(PlaceKind.Object, ObjectValue(access.Receiver, borrow), access.Member.Offset),
        BoundFieldAccess access when PlaceOf(access.Receiver, borrow) is { } receiver => receiver.Field(access.Member),
        BoundElementAccess element => PlaceOfElement(element, borrow),
        _ => null,
    };

    /// <summary>
    /// An element: the array, then the index; for a list or a map, the index first. A scalar is reached by its index; a value with parts, by its
    /// address, which ElemPtr checks once.
    /// </summary>
    private Place PlaceOfElement(BoundElementAccess element, bool borrow)
    {
        if (_viewTarget is { } target && ReferenceEquals(target.Element, element))
        {
            return target.Place;
        }

        if (element.Array.Type.IsSpan)
        {
            // An element of a span: its address, which ViewPtr checks against the length, then memory there.
            int view = EmitExpression(element.Array, null);
            int at = EmitExpression(element.Index, null);
            int pointer = NewVirtual();
            Instruction(OpCode.ViewPtr, pointer, view, at, wide: (uint)element.Type.Size);
            return new Place(PlaceKind.Memory, pointer, 0);
        }

        int index = element.IndexFirst ? EmitExpression(element.Index, null) : -1;
        int array = ObjectValue(element.Array, borrow);
        index = index < 0 ? EmitExpression(element.Index, null) : index;
        TypeSymbol type = element.Type;
        if (!type.IsAggregate)
        {
            return new Place(PlaceKind.Element, array, 0, index, type.Size);
        }

        return new Place(PlaceKind.ElementParts, array, 0, index, type.Size);
    }

    /// <summary>The address of bytes at <paramref name="offset"/> in an element with parts, with the check of its index.</summary>
    private int ElementPointer(Place place, int offset)
    {
        int pointer = NewVirtual();
        Instruction(OpCode.ElemPtr, pointer, place.Register, place.Index, wide: (long)(uint)place.Stride | ((long)offset << 32));
        return pointer;
    }

    /// <summary>An element with parts as memory at its address, checked once for all the parts read or written.</summary>
    private Place AtAddress(Place place) =>
        place.Kind == PlaceKind.ElementParts ? new Place(PlaceKind.Memory, ElementPointer(place, place.Offset), 0) : place;

    private Place PlaceOfVariable(VariableSymbol variable)
    {
        switch (variable)
        {
            case LocalSymbol { IsByReference: true } reference:
                return new Place(PlaceKind.Memory, Local(reference), 0);
            case LocalSymbol local:
                return local.IsAddressTaken ? new Place(PlaceKind.Memory, -1, MemoryOf(local)) : new Place(PlaceKind.Registers, Local(local), 0);
            case ParameterSymbol { IsInMemory: true }:
                return new Place(PlaceKind.Memory, -1, _thisMemory);
            case ParameterSymbol parameter:
                int register = _parameters[parameter];
                return parameter.IsByReference ? new Place(PlaceKind.Memory, register, 0) : new Place(PlaceKind.Registers, register, 0);
            default:
                var global = (GlobalSymbol)variable;
                if (IsImported(global))
                {
                    int pointer = NewVirtual();
                    GlobalPointer(pointer, global);
                    return new Place(PlaceKind.Memory, pointer, 0);
                }

                return new Place(PlaceKind.Global, -1, global.Offset);
        }
    }

    /// <summary>The pointer and the 8-bit offset of the instructions that read and write memory.</summary>
    private (int Pointer, int Offset) Address(Place place, int offset)
    {
        offset += place.Offset;
        if (place.Register >= 0)
        {
            return (place.Register, offset);
        }

        if (offset < 256)
        {
            return (FrameBase(), offset);
        }

        int pointer = NewVirtual();
        Instruction(OpCode.FramePtr, pointer, wide: offset);
        return (pointer, 0);
    }

    /// <summary>Reads a place into the registers from <paramref name="destination"/>.</summary>
    private void Load(Place place, TypeSymbol type, int destination)
    {
        if (place.Kind == PlaceKind.Registers)
        {
            Copy(destination, place.Register, type);
            return;
        }

        IReadOnlyList<Leaf> leaves = type.Leaves;
        if (leaves.Count > 1)
        {
            place = AtAddress(place);
        }

        for (int i = 0; i < leaves.Count; i++)
        {
            LoadLeaf(place, leaves[i], destination + leaves[i].Slot);
        }
    }

    /// <summary>Writes the registers from <paramref name="source"/> to a place.</summary>
    private void Store(Place place, TypeSymbol type, int source)
    {
        if (place.Kind == PlaceKind.Registers)
        {
            Copy(place.Register, source, type);
            return;
        }

        IReadOnlyList<Leaf> leaves = type.Leaves;
        if (leaves.Count > 1)
        {
            place = AtAddress(place);
        }

        for (int i = 0; i < leaves.Count; i++)
        {
            Leaf leaf = leaves[i];
            StoreLeaf(place, leaf, leaf.Type.IsReference ? Kept(source + leaf.Slot) : source + leaf.Slot);
        }
    }

    /// <summary>A pointer to a place, which memory holds, into <paramref name="destination"/>.</summary>
    private void PointerTo(Place place, int destination)
    {
        switch (place.Kind)
        {
            case PlaceKind.Global:
                Instruction(OpCode.GlobPtr, destination, wide: place.Offset);
                break;
            case PlaceKind.Memory when place.Register < 0:
                Instruction(OpCode.FramePtr, destination, wide: place.Offset);
                break;
            case PlaceKind.Memory when place.Offset == 0:
                Move(destination, place.Register);
                break;
            case PlaceKind.Memory:
            {
                // A pointer plus an offset: the address of element 0 of a view of one element there, with the offset.
                int view = NewPair();
                Move(view, place.Register);
                Instruction(OpCode.LoadK32, view + 1, wide: 1);
                int zero = NewVirtual();
                Instruction(OpCode.LoadK32, zero, wide: 0);
                Instruction(OpCode.ViewPtr, destination, view, zero, wide: (long)place.Offset << 32);
                break;
            }
            case PlaceKind.Object:
                Instruction(OpCode.FldPtr, destination, place.Register, place.Offset);
                break;
            case PlaceKind.Element:
                Instruction(OpCode.ElemPtr, destination, place.Register, place.Index, wide: (long)(uint)place.Stride);
                break;
            case PlaceKind.ElementParts:
                Instruction(OpCode.ElemPtr, destination, place.Register, place.Index, wide: (long)(uint)place.Stride | ((long)place.Offset << 32));
                break;
            default:
                throw new InvalidOperationException("The binder only lets memory places be passed by reference.");
        }
    }

    private static OpCode LoadIndirect(TypeSymbol type) => type.Special switch
    {
        SpecialType.Bool or SpecialType.U8 => OpCode.LdInd8U,
        SpecialType.I8 => OpCode.LdInd8S,
        SpecialType.I16 => OpCode.LdInd16S,
        SpecialType.U16 => OpCode.LdInd16U,
        _ when type.Is64 => OpCode.LdInd64,
        _ => OpCode.LdInd32,
    };

    private static OpCode StoreIndirect(TypeSymbol type) => type.Size switch
    {
        1 => OpCode.StInd8,
        2 => OpCode.StInd16,
        4 => OpCode.StInd32,
        _ => OpCode.StInd64,
    };

    private static OpCode LoadElement(TypeSymbol type) => type.Special switch
    {
        SpecialType.Bool or SpecialType.U8 => OpCode.LdElem8U,
        SpecialType.I8 => OpCode.LdElem8S,
        SpecialType.I16 => OpCode.LdElem16S,
        SpecialType.U16 => OpCode.LdElem16U,
        _ when type.Is64 => OpCode.LdElem64,
        _ => OpCode.LdElem32,
    };

    private static OpCode StoreElement(TypeSymbol type) => type.Size switch
    {
        1 => OpCode.StElem8,
        2 => OpCode.StElem16,
        4 => OpCode.StElem32,
        _ => OpCode.StElem64,
    };

    private static OpCode LoadField(TypeSymbol type) => type.Special switch
    {
        SpecialType.Bool or SpecialType.U8 => OpCode.LdFld8U,
        SpecialType.I8 => OpCode.LdFld8S,
        SpecialType.I16 => OpCode.LdFld16S,
        SpecialType.U16 => OpCode.LdFld16U,
        _ when type.Is64 => OpCode.LdFld64,
        _ => OpCode.LdFld32,
    };

    private static OpCode StoreField(TypeSymbol type) => type.Size switch
    {
        1 => OpCode.StFld8,
        2 => OpCode.StFld16,
        4 => OpCode.StFld32,
        _ => OpCode.StFld64,
    };

    // Statements.

    private void EmitStatement(BoundStatement statement)
    {
        EmitStatementCore(statement);
        EmitKeeps();
    }

    private void EmitStatementCore(BoundStatement statement)
    {
        switch (statement)
        {
            case BoundStatementStart start:
                _code.Add(new Ir { Kind = IrKind.Line, A = _source.GetLinePosition(start.Syntax.Span.Start).Line });
                break;
            case BoundLocalDeclaration { Local.IsWeak: true } weakDeclaration:
                if (weakDeclaration.Initializer is { } weakValue)
                {
                    Instruction(OpCode.WeakFromRef, Local(weakDeclaration.Local), ObjectValue(weakValue, borrow: true));
                }

                break;
            case BoundLocalDeclaration { Local.IsByReference: true, Initializer: BoundReference reference } byReference:
                // The variable of a for ref: the address of the element, checked once.
                if (reference.Place is BoundElementAccess { Array.Type.IsSpan: true } spanElement)
                {
                    Instruction(OpCode.ViewPtr, Local(byReference.Local), EmitExpression(spanElement.Array, null), EmitExpression(spanElement.Index, null), wide: (uint)spanElement.Type.Size);
                }
                else
                {
                    EmitReference(reference, Local(byReference.Local), borrow: true);
                }

                break;
            case BoundKeepAlive keep:
                // Only for the allocator: the array that spans point into keeps its register to here.
                _code.Add(new Ir { Kind = IrKind.Keep, A = Local(keep.Local) });
                break;
            case BoundLocalDeclaration { Local.IsAddressTaken: false, Initializer: BoundCall { IsConstruction: true } construction } declaration:
                // A new local: the object is built in its register, which its own initializer cannot read.
                EmitConstruction(construction, Local(declaration.Local));
                break;
            case BoundLocalDeclaration { Initializer: BoundYielded } yielded:
                EmitYielded(yielded.Local, ((BoundYielded)yielded.Initializer).Address);
                break;
            case BoundYield yield:
                EmitYield(yield);
                break;
            case BoundLocalDeclaration declaration:
                if (declaration.Initializer is { } initializer)
                {
                    if (declaration.Local.IsAddressTaken)
                    {
                        Store(PlaceOfVariable(declaration.Local), initializer.Type, EmitExpression(initializer, null));
                    }
                    else
                    {
                        EmitExpression(initializer, Local(declaration.Local));
                    }
                }

                break;
            case BoundExpressionStatement { Expression.Type.IsReference: true } expression:
                EmitDroppedObject(expression.Expression);
                break;
            case BoundExpressionStatement expression:
                EmitExpression(expression.Expression, null);
                break;
            case BoundLabelStatement label:
                Mark(LabelOf(label.Label));
                break;
            case BoundGoto jump:
                Jump(OpCode.Jmp, LabelOf(jump.Label));
                break;
            case BoundConditionalGoto conditional:
                EmitConditionalJump(conditional.Condition, LabelOf(conditional.Label), conditional.JumpIfTrue);
                break;
            case BoundReturn returnStatement:
                EmitReturn(returnStatement.Value);
                break;
            case BoundSwitch table:
            {
                int index = EmitExpression(table.Index, null);
                var labels = new int[table.Targets.Count + 1];
                labels[0] = LabelOf(table.Otherwise);
                for (int i = 0; i < table.Targets.Count; i++)
                {
                    labels[i + 1] = LabelOf(table.Targets[i]);
                }

                _code.Add(new Ir { Kind = IrKind.Switch, Op = OpCode.Switch, A = index, Wide = _tables.Count });
                _tables.Add(labels);
                break;
            }

            case BoundRegionStart start:
                _code.Add(new Ir { Kind = IrKind.Region, A = RegionId(start.Region), B = 1 });
                _openRegions++;
                break;
            case BoundRegionEnd end:
                _code.Add(new Ir { Kind = IrKind.Region, A = RegionId(end.Region), B = 0 });
                _openRegions--;
                break;
            case BoundCatchEntry entry:
                _code.Add(new Ir { Kind = IrKind.Catch, A = Local(entry.Exception) });
                break;
            case BoundThrow throwStatement:
                EmitThrow(throwStatement);
                break;
            case BoundUnreachable { Message: { } message }:
                Instruction(OpCode.Panic, 0, wide: LiteralIndexOf(message));
                break;
            case BoundUnreachable:
                Instruction(OpCode.Panic, 0, 0, 0, UnreachableMessage);
                break;
            default:
                throw new InvalidOperationException($"Cannot emit {statement.GetType().Name}.");
        }
    }

    /// <summary>
    /// A result of one register returns from it; a larger one is built in the window, which is contiguous. A
    /// method that changes this returns this after its result.
    /// </summary>
    private void EmitReturn(BoundExpression? value)
    {
        int self = _function?.ChangesThis == true ? _function.Owner!.Type.Slots : 0;
        if (value is { Type.IsReference: true } && self == 0)
        {
            EmitReturnObject(value);
            return;
        }

        int slots = value?.Type.Slots ?? 0;
        if (value is { Type.HasReferences: true } || (self > 0 && _function!.Owner!.Type.HasReferences))
        {
            EmitReturnCounted(value, slots, self);
            return;
        }

        if (self == 0 && slots <= 1)
        {
            if (value is null)
            {
                Instruction(OpCode.Ret0);
            }
            else if (slots == 0)
            {
                EmitExpression(value, null);
                Instruction(OpCode.Ret0);
            }
            else
            {
                Instruction(OpCode.Ret1, EmitExpression(value, null));
            }

            return;
        }

        if (value is not null)
        {
            EmitExpression(value, Registers.Window(0));
        }

        if (_function!.This is { IsInMemory: true } inMemory)
        {
            Load(new Place(PlaceKind.Memory, -1, _thisMemory), inMemory.Type, _parameters[inMemory]);
        }

        if (value is null && slots == 0)
        {
            // this is already in the first registers.
            if (self == 1)
            {
                Instruction(OpCode.Ret1, 0);
            }
            else
            {
                Instruction(OpCode.Ret, 0, self);
            }

            return;
        }

        MoveRange(Registers.Window(slots), 0, self);
        _window = Math.Max(_window, slots + self);
        if (slots + self == 1)
        {
            Instruction(OpCode.Ret1, Registers.Window(0));
        }
        else
        {
            Instruction(OpCode.Ret, Registers.Window(0), slots + self);
        }
    }

    /// <summary>
    /// A return whose result, or this, holds references: built counted, then taken into the window, so the
    /// caller receives the counts.
    /// </summary>
    private void EmitReturnCounted(BoundExpression? value, int slots, int self)
    {
        if (value is not null)
        {
            if (value.Type.HasReferences)
            {
                int result = EmitExpression(value, null);
                if (self > 0 && _function!.Owner!.Type.HasReferences)
                {
                    // A part of this, or this itself, is counted apart: this is taken after it.
                    int changed = _parameters[_function.This!];
                    if (result < changed + self && changed < result + value.Type.Slots)
                    {
                        int copy = NewValue(value.Type);
                        Copy(copy, result, value.Type);
                        result = copy;
                    }
                }

                TakeInto(Registers.Window(0), result, value.Type);
            }
            else
            {
                EmitExpression(value, Registers.Window(0));
            }
        }

        if (self > 0)
        {
            TypeSymbol type = _function!.Owner!.Type;
            int changed = _parameters[_function.This!];
            if (_function.This!.IsInMemory)
            {
                Load(new Place(PlaceKind.Memory, -1, _thisMemory), type, changed);
            }

            if (type.HasReferences)
            {
                TakeInto(Registers.Window(slots), changed, type);
            }
            else
            {
                MoveRange(Registers.Window(slots), changed, self);
            }
        }

        _window = Math.Max(_window, slots + self);
        if (slots + self == 0)
        {
            Instruction(OpCode.Ret0);
        }
        else if (slots + self == 1)
        {
            Instruction(OpCode.Ret1, Registers.Window(0));
        }
        else
        {
            Instruction(OpCode.Ret, Registers.Window(0), slots + self);
        }
    }

    // Expressions.

    /// <summary>
    /// Emits an expression and returns the register that holds its value. With <paramref name="destination"/>,
    /// the value ends there; the last instruction writes it directly when it can.
    /// </summary>
    private int EmitExpression(BoundExpression expression, int? destination)
    {
        if (expression.Type.IsReference)
        {
            return EmitObject(expression, destination);
        }

        if (expression.Constant is { } constant && expression is not (BoundAssignment or BoundCall or BoundSequence))
        {
            int target = destination ?? NewVirtual();
            LoadConstant(target, constant);
            return target;
        }

        switch (expression)
        {
            case BoundVariableExpression or BoundFieldAccess or BoundElementAccess when PlaceOf(expression) is { } place:
                return EmitRead(place, expression.Type, destination);
            case BoundArrayLength length:
            {
                int array = ObjectValue(length.Array, borrow: true);
                int target = destination ?? NewVirtual();
                Instruction(OpCode.ArrayLen, target, array);
                return target;
            }

            case BoundCheckedIndex check:
            {
                int index = EmitExpression(check.Index, destination);
                int count = EmitExpression(check.Count, null);
                int inside = NewLabel();
                Jump(OpCode.JmpLtU32, inside, index, count);
                EmitCall(new BoundCall(check.Syntax, IntrinsicFunctions.IndexOutOfRange, [], [], TypeSymbol.Void), null);
                Mark(inside);
                return index;
            }

            case BoundNextChar next:
            {
                // The position lives in a register, which the instruction moves past the character.
                int text = ObjectValue(next.Text, borrow: true);
                int target = destination ?? NewVirtual();
                Instruction(OpCode.Utf8Next, target, text, Kept(PlaceOfVariable(next.Position).Register));
                return target;
            }

            case BoundFieldAccess access:
            {
                // A part of a value that is no place, such as a call result.
                int whole = EmitExpression(access.Receiver, null);
                int part = whole + access.Member.Slot;
                if (destination is { } d)
                {
                    Copy(d, part, access.Type);
                    return d;
                }

                return part;
            }

            case BoundAggregate aggregate:
                return EmitAggregate(aggregate, destination);
            case BoundEnvironment:
            {
                int target = destination ?? NewVirtual();
                Instruction(OpCode.LdEnv, target);
                return target;
            }

            case BoundFunctionPointer pointer:
            {
                int target = destination ?? NewVirtual();
                if (pointer.Function.FunctionKind == FunctionKind.Extern)
                {
                    Instruction(OpCode.LoadHostFunc, target, wide: HostIndexOf(pointer.Function));
                }
                else
                {
                    Instruction(OpCode.LoadFunc, target, wide: IndexOf(pointer.Function));
                }

                return target;
            }

            case BoundDeconstruction deconstruction:
                EmitDeconstruction(deconstruction);
                return destination ?? 0;
            case BoundAssignment assignment:
                return EmitAssignment(assignment, destination);
            case BoundUnary unary:
                return EmitUnary(unary, destination);
            case BoundBinary { Operator: BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr }:
                return EmitBoolean(expression, destination);
            case BoundBinary binary when Binder.IsComparisonOperator(binary.Operator):
                return EmitBoolean(expression, destination);
            case BoundBinary binary:
                return EmitBinary(binary, destination);
            case BoundConversion conversion:
                return EmitConversion(conversion, destination);
            case BoundTypeTest test:
                return EmitTypeTest(test, destination);
            case BoundCall call:
                return EmitCall(call, destination);
            case BoundResume resume:
            {
                int ended = EmitResume(resume);
                if (destination is { } d)
                {
                    Instruction(OpCode.Mov, d, ended);
                    return d;
                }

                return ended;
            }
            case BoundSequence sequence:
                foreach (BoundExpression effect in sequence.SideEffects)
                {
                    EmitExpression(effect, null);
                }

                return EmitExpression(sequence.Value, destination);
            default:
                throw new InvalidOperationException($"Cannot emit {expression.GetType().Name}.");
        }
    }

    private void LoadConstant(int register, ConstantValue value)
    {
        if (!value.Type.Is64)
        {
            Instruction(OpCode.LoadK32, register, wide: value.Low32);
        }
        else if ((long)value.Bits is >= int.MinValue and <= int.MaxValue)
        {
            Instruction(OpCode.LoadKS64, register, wide: (int)(long)value.Bits);
        }
        else if (value.Bits <= uint.MaxValue)
        {
            Instruction(OpCode.LoadK32, register, wide: (uint)value.Bits);
        }
        else
        {
            Instruction(OpCode.LoadK64, register, wide: (long)value.Bits);
        }
    }

    private int EmitRead(Place place, TypeSymbol type, int? destination)
    {
        if (place.Kind == PlaceKind.Registers && destination is null)
        {
            return place.Register;
        }

        int target = destination ?? NewValue(type);
        Load(place, type, target);
        return target;
    }

    private static OpCode LoadGlobal(TypeSymbol type) => type.Special switch
    {
        SpecialType.Bool or SpecialType.U8 => OpCode.LdGlob8U,
        SpecialType.I8 => OpCode.LdGlob8S,
        SpecialType.I16 => OpCode.LdGlob16S,
        SpecialType.U16 => OpCode.LdGlob16U,
        _ when type.Is64 => OpCode.LdGlob64,
        _ => OpCode.LdGlob32,
    };

    private static OpCode StoreGlobal(TypeSymbol type) => type.Size switch
    {
        1 => OpCode.StGlob8,
        2 => OpCode.StGlob16,
        4 => OpCode.StGlob32,
        _ => OpCode.StGlob64,
    };

    private int EmitAssignment(BoundAssignment assignment, int? destination)
    {
        TypeSymbol type = assignment.Type;
        VariableSymbol? whole = assignment.Variable;
        if (destination is null && IsZeroInitialization(assignment))
        {
            // A new object's fields are already zero.
            return 0;
        }

        if (type.IsReference)
        {
            return EmitObjectAssignment(assignment, destination);
        }

        // The receiver of a field of an object is evaluated first: borrowed if the value cannot release it.
        Place place = whole is not null ? PlaceOfVariable(whole) : PlaceOf(assignment.Target, borrow: !MayRelease(assignment.Value))!.Value;
        int result;
        if (place.Kind == PlaceKind.Registers)
        {
            // A value of several leaves is written one leaf at a time: if it reads the target, or a handler could see
            // the target half written, it is built apart first.
            result = place.Register;
            if ((type.Slots > 1 || type.HasReferences)
                && (Mentions(assignment.Value, whole ?? RootOf(assignment.Target)) || MayThrowHalfway(assignment.Value)))
            {
                Copy(result, EmitExpression(assignment.Value, null), type);
            }
            else
            {
                EmitExpression(assignment.Value, result);
            }
        }
        else
        {
            (BoundElementAccess, Place)? outer = _viewTarget;
            if (assignment.Target is BoundElementAccess { Array.Type.IsSpan: true } element)
            {
                _viewTarget = (element, place);
            }

            result = EmitExpression(assignment.Value, destination);
            _viewTarget = outer;
            Store(place, type, result);
        }

        if (destination is { } d && d != result)
        {
            Copy(d, result, type);
            return d;
        }

        return result;
    }

    /// <summary>Whether a handler of this function may run with part of the value written. A call or a copy gives it whole.</summary>
    private bool MayThrowHalfway(BoundExpression value) => _openRegions > 0
        && value is not (BoundCall or BoundVariableExpression or BoundFieldAccess or BoundElementAccess)
        && Lowerer.CanRaise(value)
        && !(value is BoundAggregate aggregate && WritesLiteralsLast(aggregate));

    /// <summary>
    /// Inside a region, a value with one part to compute, of one register, and literals: a number made nullable, as
    /// in <c>try? f()</c>. The literals are written after it, so nothing is written when it throws.
    /// </summary>
    private bool WritesLiteralsLast(BoundAggregate aggregate)
    {
        if (_openRegions == 0)
        {
            return false;
        }

        int computed = 0;
        foreach (BoundExpression part in aggregate.Parts)
        {
            if (part is not BoundLiteral && (++computed > 1 || part.Type.Slots != 1))
            {
                return false;
            }
        }

        return computed == 1;
    }

    private static VariableSymbol? RootOf(BoundExpression place)
    {
        while (place is BoundFieldAccess access)
        {
            place = access.Receiver;
        }

        return (place as BoundVariableExpression)?.Variable;
    }

    /// <summary>Whether evaluating the expression may read the variable; true when unsure.</summary>
    internal static bool Mentions(BoundExpression expression, VariableSymbol? variable) => expression switch
    {
        _ when variable is null => true,
        BoundLiteral or BoundStringLiteral or BoundErrorExpression or BoundFunctionPointer or BoundEnvironment => false,
        BoundNextChar next => next.Position == variable || Mentions(next.Text, variable),
        BoundVariableExpression read => read.Variable == variable,
        BoundUnary unary => Mentions(unary.Operand, variable),
        BoundTypeTest test => Mentions(test.Operand, variable),
        BoundBinary binary => Mentions(binary.Left, variable) || Mentions(binary.Right, variable),
        BoundConversion conversion => Mentions(conversion.Operand, variable),
        BoundFieldAccess access => Mentions(access.Receiver, variable),
        BoundElementAccess element => Mentions(element.Array, variable) || Mentions(element.Index, variable),
        BoundArrayLength length => Mentions(length.Array, variable),
        BoundCheckedIndex check => Mentions(check.Index, variable) || Mentions(check.Count, variable),
        BoundAggregate aggregate => aggregate.Parts.Any(p => Mentions(p, variable)),
        BoundAssignment assignment => assignment.Variable == variable || (assignment.Variable is null && Mentions(assignment.Target, variable)) || Mentions(assignment.Value, variable),
        BoundCall call => (call.Receiver is { } r && Mentions(r, variable)) || call.Arguments.Any(a => Mentions(a, variable)),
        BoundReference reference => (reference.Place is { } p && Mentions(p, variable)) || (reference.Value is { } v && Mentions(v, variable)),
        BoundSequence sequence => sequence.SideEffects.Any(e => Mentions(e, variable)) || Mentions(sequence.Value, variable),
        BoundNewArray array => Mentions(array.Length, variable),
        BoundDeconstruction deconstruction => Mentions(deconstruction.Target, variable) || Mentions(deconstruction.Value, variable),
        BoundTupleTarget targets => targets.Elements.Any(e => e is not null && Mentions(e, variable)),
        BoundStart start => Mentions(start.Call, variable),
        BoundResume resume => Mentions(resume.Generator, variable),
        BoundYielded yielded => yielded.Address is { } address && Mentions(address, variable),
        _ => true,
    };

    /// <summary>Each part straight into its registers. Built in the window, a call in a part uses the window after it.</summary>
    private int EmitAggregate(BoundAggregate aggregate, int? destination)
    {
        int target = destination ?? NewValue(aggregate.Type);
        if (WritesLiteralsLast(aggregate))
        {
            EmitParts(aggregate, target, literals: false);
            EmitParts(aggregate, target, literals: true);
        }
        else
        {
            EmitParts(aggregate, target, literals: null);
        }

        return target;
    }

    /// <summary>All the parts, or only the literals or the rest.</summary>
    private void EmitParts(BoundAggregate aggregate, int target, bool? literals)
    {
        IReadOnlyList<Member> members = aggregate.Type.Members;
        int saved = _windowBase;
        IReadOnlyList<int> order = aggregate.EvaluationOrder;
        for (int q = 0; q < aggregate.Parts.Count; q++)
        {
            int i = order.Count > 0 ? order[q] : q;
            if (literals is { } only && aggregate.Parts[i] is BoundLiteral != only)
            {
                continue;
            }

            int at = target + members[i].Slot;
            if (Registers.IsWindow(at))
            {
                _windowBase = at - Registers.WindowBase;
            }

            EmitExpression(aggregate.Parts[i], at);
        }

        _windowBase = saved;
    }

    /// <summary>
    /// <c>(a, b) = value</c>: the value, then each target from its leaves. A value that reads a target is built
    /// apart first, so that no target sees another one already written.
    /// </summary>
    private void EmitDeconstruction(BoundDeconstruction deconstruction)
    {
        TypeSymbol type = deconstruction.Value.Type;
        int value;
        if (TargetsMentioned(deconstruction.Target, deconstruction.Value))
        {
            value = NewValue(type);
            EmitExpression(deconstruction.Value, value);
        }
        else
        {
            value = EmitExpression(deconstruction.Value, null);
        }

        StoreTargets(deconstruction.Target, type, value);
    }

    private static bool TargetsMentioned(BoundTupleTarget target, BoundExpression value)
    {
        foreach (BoundExpression? element in target.Elements)
        {
            if (element is BoundTupleTarget nested ? TargetsMentioned(nested, value) : element is not null && Mentions(value, RootOf(element)))
            {
                return true;
            }
        }

        return false;
    }

    private void StoreTargets(BoundTupleTarget target, TypeSymbol type, int value)
    {
        IReadOnlyList<Member> members = type.Members;
        for (int i = 0; i < target.Elements.Count; i++)
        {
            int part = value + members[i].Slot;
            switch (target.Elements[i])
            {
                case BoundTupleTarget nested:
                    StoreTargets(nested, members[i].Type, part);
                    break;
                case { } element:
                    Store(PlaceOf(element)!.Value, members[i].Type, part);
                    break;
            }
        }
    }

    private int EmitUnary(BoundUnary unary, int? destination)
    {
        TypeSymbol type = unary.Type;
        int operand = EmitExpression(unary.Operand, null);
        if (unary.IsChecked)
        {
            return EmitCheckedNegation(type, operand, destination);
        }

        int target = destination ?? NewVirtual();
        switch (unary.Operator)
        {
            case UnaryOperator.LogicalNot:
                Instruction(OpCode.NotB, target, operand);
                break;
            case UnaryOperator.SquareRoot:
                Instruction(type == TypeSymbol.F64 ? OpCode.SqrtF64 : OpCode.SqrtF32, target, operand);
                break;
            case UnaryOperator.Negate:
                Instruction(type.Special switch
                {
                    SpecialType.F32 => OpCode.NegF32,
                    SpecialType.F64 => OpCode.NegF64,
                    _ => type.Is64 ? OpCode.Neg64 : OpCode.Neg32,
                }, target, operand);
                Wrap(type, target);
                break;
            case UnaryOperator.BitwiseNot:
                Instruction(type.Is64 ? OpCode.Not64 : OpCode.Not32, target, operand);
                if (type.IsUnsigned)
                {
                    Wrap(type, target);
                }

                break;
        }

        return target;
    }

    /// <summary>Brings a small integer back to its range after an operation that may leave it.</summary>
    private void Wrap(TypeSymbol type, int register)
    {
        OpCode? wrap = type.Special switch
        {
            SpecialType.I8 => OpCode.Wrap8S,
            SpecialType.U8 => OpCode.Wrap8U,
            SpecialType.I16 => OpCode.Wrap16S,
            SpecialType.U16 => OpCode.Wrap16U,
            _ => null,
        };
        if (wrap is { } op)
        {
            Instruction(op, register, register);
        }
    }

    /// <summary>Whether it may use the window of calls, for what is not known here too: a wrong no loses a value.</summary>
    private static bool ContainsCall(BoundExpression expression) => expression switch
    {
        BoundLiteral or BoundStringLiteral or BoundVariableExpression or BoundErrorExpression or BoundFunctionPointer or BoundEnvironment or BoundCapture => false,
        BoundArrayLength length => ContainsCall(length.Array),
        BoundElementAccess element => ContainsCall(element.Array) || ContainsCall(element.Index),
        BoundCheckedIndex check => ContainsCall(check.Index) || ContainsCall(check.Count),
        BoundUnary unary => ContainsCall(unary.Operand),
        BoundTypeTest test => ContainsCall(test.Operand),
        BoundBinary binary => ContainsCall(binary.Left) || ContainsCall(binary.Right),
        BoundConversion conversion => ContainsCall(conversion.Operand),
        BoundAssignment assignment => ContainsCall(assignment.Value),
        BoundSequence sequence => sequence.SideEffects.Any(ContainsCall) || ContainsCall(sequence.Value),
        BoundFieldAccess access => ContainsCall(access.Receiver),
        BoundAggregate aggregate => aggregate.Parts.Any(ContainsCall),
        BoundDeconstruction deconstruction => ContainsCall(deconstruction.Value),
        _ => true,
    };

    /// <summary>
    /// Evaluates the left operand, and keeps it out of the window when the right one makes a call that would
    /// overwrite it.
    /// </summary>
    private int EmitLeft(BoundExpression left, BoundExpression right)
    {
        int register = EmitExpression(left, null);
        if (Registers.IsWindow(register) && ContainsCall(right))
        {
            int saved = NewVirtual();
            Move(saved, register);
            return saved;
        }

        return register;
    }

    private static bool IsCommutative(BinaryOperator op) =>
        op is BinaryOperator.Add or BinaryOperator.Multiply or BinaryOperator.And or BinaryOperator.Or or BinaryOperator.Xor;

    /// <summary>A constant that fits the signed 16 bits of the instructions with a constant operand.</summary>
    private static bool FitsImmediate(TypeSymbol type, ConstantValue value, out int immediate)
    {
        long signed = type.Is64 ? (long)value.Bits : (int)value.Low32;
        immediate = (int)signed;
        return signed is >= short.MinValue and <= short.MaxValue;
    }

    private int EmitBinary(BoundBinary binary, int? destination)
    {
        TypeSymbol type = binary.Type;
        BinaryOperator op = binary.Operator;
        BoundExpression left = binary.Left, right = binary.Right;
        if (IsCommutative(op) && left.Constant is not null && right.Constant is null && type.IsInteger)
        {
            (left, right) = (right, left);
        }

        if (op is BinaryOperator.ShiftLeft or BinaryOperator.ShiftRight)
        {
            return EmitShift(binary, destination);
        }

        if (binary.IsChecked)
        {
            return EmitCheckedArithmetic(op, type, left, right, destination);
        }

        // Instructions with a constant operand: integers only, add (and subtract), multiply, and, or, xor.
        if (type.IsInteger && right.Constant is { } constant && !left.Type.IsError)
        {
            int k = 0;
            bool fits = op switch
            {
                BinaryOperator.Subtract => FitsImmediate(type, constant, out k) && k != short.MinValue,
                BinaryOperator.Add or BinaryOperator.Multiply or BinaryOperator.And or BinaryOperator.Or or BinaryOperator.Xor => FitsImmediate(type, constant, out k),
                _ => false,
            };
            if (fits)
            {
                int operand = EmitExpression(left, null);
                int target = destination ?? NewVirtual();
                OpCode kop = (op, type.Is64) switch
                {
                    (BinaryOperator.Add or BinaryOperator.Subtract, false) => OpCode.AddK32,
                    (BinaryOperator.Add or BinaryOperator.Subtract, true) => OpCode.AddK64,
                    (BinaryOperator.Multiply, false) => OpCode.MulK32,
                    (BinaryOperator.Multiply, true) => OpCode.MulK64,
                    (BinaryOperator.And, false) => OpCode.AndK32,
                    (BinaryOperator.And, true) => OpCode.AndK64,
                    (BinaryOperator.Or, false) => OpCode.OrK32,
                    (BinaryOperator.Or, true) => OpCode.OrK64,
                    (_, false) => OpCode.XorK32,
                    _ => OpCode.XorK64,
                };
                Instruction(kop, target, operand, (ushort)(short)(op == BinaryOperator.Subtract ? -k : k));
                if (op is BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply)
                {
                    Wrap(type, target);
                }

                return target;
            }
        }

        int a = EmitLeft(left, right);
        int b = EmitExpression(right, null);
        int result = destination ?? NewVirtual();
        Instruction(ArithmeticOp(op, type), result, a, b);
        if (op is BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply)
        {
            Wrap(type, result);
        }

        return result;
    }

    private static OpCode ArithmeticOp(BinaryOperator op, TypeSymbol type)
    {
        if (type == TypeSymbol.F32 || type == TypeSymbol.F64)
        {
            bool f64 = type == TypeSymbol.F64;
            return op switch
            {
                BinaryOperator.Add => f64 ? OpCode.AddF64 : OpCode.AddF32,
                BinaryOperator.Subtract => f64 ? OpCode.SubF64 : OpCode.SubF32,
                BinaryOperator.Multiply => f64 ? OpCode.MulF64 : OpCode.MulF32,
                BinaryOperator.Divide => f64 ? OpCode.DivF64 : OpCode.DivF32,
                _ => f64 ? OpCode.RemF64 : OpCode.RemF32,
            };
        }

        bool w = type.Is64, signed = type.IsSigned;
        return op switch
        {
            BinaryOperator.Add => w ? OpCode.Add64 : OpCode.Add32,
            BinaryOperator.Subtract => w ? OpCode.Sub64 : OpCode.Sub32,
            BinaryOperator.Multiply => w ? OpCode.Mul64 : OpCode.Mul32,
            BinaryOperator.Divide => (w, signed, type.Special) switch
            {
                (true, true, _) => OpCode.DivS64,
                (true, false, _) => OpCode.DivU64,
                (false, true, SpecialType.I8) => OpCode.DivS8,
                (false, true, SpecialType.I16) => OpCode.DivS16,
                (false, true, _) => OpCode.DivS32,
                _ => OpCode.DivU32,
            },
            BinaryOperator.Remainder => (w, signed) switch
            {
                (true, true) => OpCode.RemS64,
                (true, false) => OpCode.RemU64,
                (false, true) => OpCode.RemS32,
                _ => OpCode.RemU32,
            },
            BinaryOperator.And or BinaryOperator.LogicalAnd => w ? OpCode.And64 : OpCode.And32,
            BinaryOperator.Or or BinaryOperator.LogicalOr => w ? OpCode.Or64 : OpCode.Or32,
            _ => w ? OpCode.Xor64 : OpCode.Xor32,
        };
    }

    /// <summary>Shift counts are masked to the width: by the VM for 32 and 64 bits, here for the small integers.</summary>
    private int EmitShift(BoundBinary binary, int? destination)
    {
        TypeSymbol type = binary.Type;
        bool left = binary.Operator == BinaryOperator.ShiftLeft;
        bool w = type.Is64;
        if (binary.Right.Constant is { } count)
        {
            int value = EmitExpression(binary.Left, null);
            int target = destination ?? NewVirtual();
            OpCode op = (left, type.IsSigned, w) switch
            {
                (true, _, false) => OpCode.ShlK32,
                (true, _, true) => OpCode.ShlK64,
                (false, true, false) => OpCode.ShrSK32,
                (false, true, true) => OpCode.ShrSK64,
                (false, false, false) => OpCode.ShrUK32,
                _ => OpCode.ShrUK64,
            };
            Instruction(op, target, value, ConstantFolding.ShiftCount(type, count));
            if (left)
            {
                Wrap(type, target);
            }

            return target;
        }

        int a = EmitLeft(binary.Left, binary.Right);
        int b = EmitExpression(binary.Right, null);
        if (type.IsSmallInteger)
        {
            int masked = NewVirtual();
            Instruction(OpCode.AndK32, masked, b, type.Bits - 1);
            b = masked;
        }

        int result = destination ?? NewVirtual();
        Instruction((left, type.IsSigned, w) switch
        {
            (true, _, false) => OpCode.Shl32,
            (true, _, true) => OpCode.Shl64,
            (false, true, false) => OpCode.ShrS32,
            (false, true, true) => OpCode.ShrS64,
            (false, false, false) => OpCode.ShrU32,
            _ => OpCode.ShrU64,
        }, result, a, b);
        if (left)
        {
            Wrap(type, result);
        }

        return result;
    }

    /// <summary>A comparison or a logical operator as a value: compared into a bool, or through jumps.</summary>
    private int EmitBoolean(BoundExpression expression, int? destination)
    {
        if (expression is BoundBinary { Left.Type.IsReference: true } identity && Binder.IsComparisonOperator(identity.Operator))
        {
            return EmitObjectCompare(identity, destination);
        }

        if (expression is BoundBinary binary && Binder.IsComparisonOperator(binary.Operator))
        {
            TypeSymbol type = binary.Left.Type;
            BinaryOperator op = binary.Operator;
            BoundExpression left = binary.Left, right = binary.Right;
            if (op is BinaryOperator.Greater or BinaryOperator.GreaterOrEqual)
            {
                // a > b is b < a: evaluate in order, then swap the registers.
                int first = EmitLeft(left, right);
                int second = EmitExpression(right, null);
                int target = destination ?? NewVirtual();
                Instruction(CompareOp(op == BinaryOperator.Greater ? BinaryOperator.Less : BinaryOperator.LessOrEqual, type), target, second, first);
                return target;
            }

            int a = EmitLeft(left, right);
            int b = EmitExpression(right, null);
            int result = destination ?? NewVirtual();
            Instruction(CompareOp(op, type), result, a, b);
            return result;
        }

        int value = destination ?? NewVirtual();
        int otherwise = NewLabel(), end = NewLabel();
        EmitConditionalJump(expression, otherwise, jumpIfTrue: false);
        Instruction(OpCode.LoadK32, value, wide: 1);
        Jump(OpCode.Jmp, end);
        Mark(otherwise);
        Instruction(OpCode.LoadK32, value, wide: 0);
        Mark(end);
        return value;
    }

    private static OpCode CompareOp(BinaryOperator op, TypeSymbol type)
    {
        bool w = type.Is64, signed = type.IsSigned;
        return (type.Special, op) switch
        {
            (SpecialType.F32, BinaryOperator.Equal) => OpCode.EqF32,
            (SpecialType.F32, BinaryOperator.NotEqual) => OpCode.NeF32,
            (SpecialType.F32, BinaryOperator.Less) => OpCode.LtF32,
            (SpecialType.F32, _) => OpCode.LeF32,
            (SpecialType.F64, BinaryOperator.Equal) => OpCode.EqF64,
            (SpecialType.F64, BinaryOperator.NotEqual) => OpCode.NeF64,
            (SpecialType.F64, BinaryOperator.Less) => OpCode.LtF64,
            (SpecialType.F64, _) => OpCode.LeF64,
            (_, BinaryOperator.Equal) => w ? OpCode.Eq64 : OpCode.Eq32,
            (_, BinaryOperator.NotEqual) => w ? OpCode.Ne64 : OpCode.Ne32,
            (_, BinaryOperator.Less) => (w, signed) switch
            {
                (true, true) => OpCode.LtS64,
                (true, false) => OpCode.LtU64,
                (false, true) => OpCode.LtS32,
                _ => OpCode.LtU32,
            },
            _ => (w, signed) switch
            {
                (true, true) => OpCode.LeS64,
                (true, false) => OpCode.LeU64,
                (false, true) => OpCode.LeS32,
                _ => OpCode.LeU32,
            },
        };
    }

    // Conditional jumps.

    private void EmitConditionalJump(BoundExpression condition, int label, bool jumpIfTrue)
    {
        if (condition.Constant is { } known)
        {
            if (known.AsBool == jumpIfTrue)
            {
                Jump(OpCode.Jmp, label);
            }

            return;
        }

        switch (condition)
        {
            case BoundUnary { Operator: UnaryOperator.LogicalNot } not:
                EmitConditionalJump(not.Operand, label, !jumpIfTrue);
                return;
            case BoundBinary { Operator: BinaryOperator.LogicalAnd } and:
                if (jumpIfTrue)
                {
                    int skip = NewLabel();
                    EmitConditionalJump(and.Left, skip, false);
                    EmitConditionalJump(and.Right, label, true);
                    Mark(skip);
                }
                else
                {
                    EmitConditionalJump(and.Left, label, false);
                    EmitConditionalJump(and.Right, label, false);
                }

                return;
            case BoundBinary { Operator: BinaryOperator.LogicalOr } or:
                if (jumpIfTrue)
                {
                    EmitConditionalJump(or.Left, label, true);
                    EmitConditionalJump(or.Right, label, true);
                }
                else
                {
                    int skip = NewLabel();
                    EmitConditionalJump(or.Left, skip, true);
                    EmitConditionalJump(or.Right, label, false);
                    Mark(skip);
                }

                return;
            case BoundBinary binary when Binder.IsComparisonOperator(binary.Operator):
                EmitCompareJump(binary, label, jumpIfTrue);
                return;
            case BoundSequence sequence:
                // Its effects, then a jump on its value.
                foreach (BoundExpression effect in sequence.SideEffects)
                {
                    EmitExpression(effect, null);
                }

                EmitConditionalJump(sequence.Value, label, jumpIfTrue);
                return;
        }

        int value = EmitExpression(condition, null);
        Jump(jumpIfTrue ? OpCode.JmpIf : OpCode.JmpIfNot, label, value);
    }

    private static BinaryOperator Negate(BinaryOperator op) => op switch
    {
        BinaryOperator.Equal => BinaryOperator.NotEqual,
        BinaryOperator.NotEqual => BinaryOperator.Equal,
        BinaryOperator.Less => BinaryOperator.GreaterOrEqual,
        BinaryOperator.LessOrEqual => BinaryOperator.Greater,
        BinaryOperator.Greater => BinaryOperator.LessOrEqual,
        _ => BinaryOperator.Less,
    };

    private static BinaryOperator Swap(BinaryOperator op) => op switch
    {
        BinaryOperator.Less => BinaryOperator.Greater,
        BinaryOperator.LessOrEqual => BinaryOperator.GreaterOrEqual,
        BinaryOperator.Greater => BinaryOperator.Less,
        BinaryOperator.GreaterOrEqual => BinaryOperator.LessOrEqual,
        _ => op,
    };

    private void EmitCompareJump(BoundBinary binary, int label, bool jumpIfTrue)
    {
        if (binary.Left.Type.IsReference)
        {
            EmitObjectCompareJump(binary, label, jumpIfTrue);
            return;
        }

        TypeSymbol type = binary.Left.Type;
        BoundExpression left = binary.Left, right = binary.Right;
        BinaryOperator op = binary.Operator;

        if (type.Special == SpecialType.FunctionPointer && (IsNull(right) || IsNull(left)))
        {
            // A function value against null: its function is 0, which the null jumps test as they test a reference.
            bool jumpIfNull = (op == BinaryOperator.Equal) == jumpIfTrue;
            Jump(jumpIfNull ? OpCode.JmpIfNull : OpCode.JmpIfNotNull, label, EmitExpression(IsNull(right) ? left : right, null));
            return;
        }

        if (type.IsFloat)
        {
            int fa = EmitLeft(left, right);
            int fb = EmitExpression(right, null);
            EmitFloatCompareJump(op, type == TypeSymbol.F64, fa, fb, label, jumpIfTrue);
            return;
        }

        if (!jumpIfTrue)
        {
            op = Negate(op);
        }

        // A constant on the left goes to the right, where the instructions take it.
        bool swapped = false;
        if (left.Constant is not null && right.Constant is null)
        {
            (left, right) = (right, left);
            op = Swap(op);
            swapped = true;
        }

        if (right.Constant is { } constant && HasCompareImmediate(op, type, constant, out int k))
        {
            int register = EmitExpression(left, null);
            OpCode kop = op switch
            {
                BinaryOperator.Equal => OpCode.JmpEqK32,
                BinaryOperator.NotEqual => OpCode.JmpNeK32,
                BinaryOperator.Less => OpCode.JmpLtSK32,
                BinaryOperator.LessOrEqual => OpCode.JmpLeSK32,
                BinaryOperator.Greater => OpCode.JmpGtSK32,
                _ => OpCode.JmpGeSK32,
            };
            Jump(kop, label, register, (ushort)(short)k);
            return;
        }

        // Evaluate in source order, then arrange the registers for the instruction.
        int first = EmitLeft(swapped ? right : left, swapped ? left : right);
        int second = EmitExpression(swapped ? left : right, null);
        (int a, int b) = swapped ? (second, first) : (first, second);
        if (op is BinaryOperator.Greater or BinaryOperator.GreaterOrEqual)
        {
            (a, b) = (b, a);
            op = Swap(op);
        }

        bool w = type.Is64, signed = type.IsSigned;
        OpCode jump = (op, w, signed) switch
        {
            (BinaryOperator.Equal, false, _) => OpCode.JmpEq32,
            (BinaryOperator.Equal, true, _) => OpCode.JmpEq64,
            (BinaryOperator.NotEqual, false, _) => OpCode.JmpNe32,
            (BinaryOperator.NotEqual, true, _) => OpCode.JmpNe64,
            (BinaryOperator.Less, false, true) => OpCode.JmpLtS32,
            (BinaryOperator.Less, false, false) => OpCode.JmpLtU32,
            (BinaryOperator.Less, true, true) => OpCode.JmpLtS64,
            (BinaryOperator.Less, true, false) => OpCode.JmpLtU64,
            (_, false, true) => OpCode.JmpLeS32,
            (_, false, false) => OpCode.JmpLeU32,
            (_, true, true) => OpCode.JmpLeS64,
            _ => OpCode.JmpLeU64,
        };
        Jump(jump, label, a, b);
    }

    /// <summary>
    /// The compares with a constant read the register as signed 32 bits: right for the signed types and for
    /// values that are never negative there (u8, u16, char); u32 only for equality.
    /// </summary>
    private static bool HasCompareImmediate(BinaryOperator op, TypeSymbol type, ConstantValue constant, out int k)
    {
        k = (int)constant.Low32;
        if (type.Is64 || k is < short.MinValue or > short.MaxValue)
        {
            return false;
        }

        bool ordered = type.IsSigned || type.IsSmallInteger || type == TypeSymbol.Char;
        return op is BinaryOperator.Equal or BinaryOperator.NotEqual || ordered;
    }

    private void EmitFloatCompareJump(BinaryOperator op, bool f64, int a, int b, int label, bool jumpIfTrue)
    {
        if (op is BinaryOperator.Greater or BinaryOperator.GreaterOrEqual)
        {
            (a, b) = (b, a);
            op = Swap(op);
        }

        OpCode jump = (op, jumpIfTrue) switch
        {
            (BinaryOperator.Equal, true) or (BinaryOperator.NotEqual, false) => f64 ? OpCode.JmpEqF64 : OpCode.JmpEqF32,
            (BinaryOperator.NotEqual, true) or (BinaryOperator.Equal, false) => f64 ? OpCode.JmpNeF64 : OpCode.JmpNeF32,
            (BinaryOperator.Less, true) => f64 ? OpCode.JmpLtF64 : OpCode.JmpLtF32,
            (BinaryOperator.Less, false) => f64 ? OpCode.JmpNotLtF64 : OpCode.JmpNotLtF32,
            (_, true) => f64 ? OpCode.JmpLeF64 : OpCode.JmpLeF32,
            _ => f64 ? OpCode.JmpNotLeF64 : OpCode.JmpNotLeF32,
        };
        Jump(jump, label, a, b);
    }

    // Conversions.

    private int EmitConversion(BoundConversion conversion, int? destination)
    {
        if (conversion.Operand.Type.IsFunctionValue)
        {
            // The same two registers; x! checks the function, which is zero for null.
            int whole = EmitExpression(conversion.Operand, null);
            if (conversion.IsExplicit && conversion.Operand.Type.IsNullable && !conversion.Type.IsNullable)
            {
                Instruction(OpCode.CheckNotNull, whole);
            }

            if (destination is { } d)
            {
                Copy(d, whole, conversion.Type);
                return d;
            }

            return whole;
        }

        if (conversion.Operand.Type.IsValueNullable)
        {
            // x!: the flag checked, then the value after it.
            int whole = EmitExpression(conversion.Operand, null);
            Instruction(OpCode.CheckNotNull, whole);
            int value = whole + conversion.Operand.Type.Members[1].Slot;
            if (destination is { } d)
            {
                Copy(d, value, conversion.Type);
                return d;
            }

            return value;
        }

        TypeSymbol from = conversion.Operand.Type.Scalar, to = conversion.Type.Scalar;
        if (from == TypeSymbol.Char)
        {
            from = TypeSymbol.U32;
        }

        int source = EmitExpression(conversion.Operand, null);
        if (conversion.IsChecked)
        {
            return EmitCheckedConversion(from, to, source, destination);
        }

        if (to == TypeSymbol.Char && from.Is64)
        {
            return EmitWideToChar(source, destination);
        }

        List<OpCode> steps = ConversionSteps(from, to);
        if (steps.Count == 0)
        {
            if (destination is { } d)
            {
                Move(d, source);
                return d;
            }

            return source;
        }

        int target = destination ?? NewVirtual();
        foreach (OpCode step in steps)
        {
            Instruction(step, target, source);
            source = target;
        }

        return target;
    }

    /// <summary>
    /// A 64-bit integer to a char: the check sees only 32 bits, so a value above the last character becomes a
    /// surrogate first, which the check rejects as well.
    /// </summary>
    private int EmitWideToChar(int source, int? destination)
    {
        int target = destination ?? NewVirtual();
        int limit = NewVirtual();
        int checkedValue = NewVirtual();
        int ok = NewLabel();
        Instruction(OpCode.Wrap64To32, checkedValue, source);
        Instruction(OpCode.LoadK32, limit, wide: 0x10FFFF);
        Jump(OpCode.JmpLeU64, ok, source, limit);
        Instruction(OpCode.LoadK32, checkedValue, wide: 0xD800);
        Mark(ok);
        Instruction(OpCode.CheckChar, target, checkedValue);
        return target;
    }

    private static OpCode? WrapOf(TypeSymbol type) => type.Special switch
    {
        SpecialType.I8 => OpCode.Wrap8S,
        SpecialType.U8 => OpCode.Wrap8U,
        SpecialType.I16 => OpCode.Wrap16S,
        SpecialType.U16 => OpCode.Wrap16U,
        _ => null,
    };

    private static OpCode? SaturateOf(TypeSymbol type) => type.Special switch
    {
        SpecialType.I8 => OpCode.Sat8S,
        SpecialType.U8 => OpCode.Sat8U,
        SpecialType.I16 => OpCode.Sat16S,
        SpecialType.U16 => OpCode.Sat16U,
        _ => null,
    };

    /// <summary>The instructions that convert a value between numeric types, or to a char; none for the same bits.</summary>
    internal static List<OpCode> ConversionSteps(TypeSymbol from, TypeSymbol to)
    {
        var steps = new List<OpCode>();
        if (to == TypeSymbol.Char)
        {
            steps.Add(OpCode.CheckChar);
            return steps;
        }

        if (from == to)
        {
            return steps;
        }

        if (from.IsInteger && to.IsInteger)
        {
            if (from.Is64 && !to.Is64)
            {
                steps.Add(OpCode.Wrap64To32);
                if (WrapOf(to) is { } wrap)
                {
                    steps.Add(wrap);
                }
            }
            else if (!from.Is64 && to.Is64)
            {
                steps.Add(from.IsSigned ? OpCode.ExtS32To64 : OpCode.ExtU32To64);
            }
            else if (!to.Is64 && to.IsSmallInteger && !from.FitsIn(to) && WrapOf(to) is { } wrap)
            {
                steps.Add(wrap);
            }

            return steps;
        }

        if (from.IsInteger)
        {
            bool f64 = to == TypeSymbol.F64;
            steps.Add((from.Is64, from.IsSigned, f64) switch
            {
                (false, true, false) => OpCode.ConvS32ToF32,
                (false, true, true) => OpCode.ConvS32ToF64,
                (false, false, false) => OpCode.ConvU32ToF32,
                (false, false, true) => OpCode.ConvU32ToF64,
                (true, true, false) => OpCode.ConvS64ToF32,
                (true, true, true) => OpCode.ConvS64ToF64,
                (true, false, false) => OpCode.ConvU64ToF32,
                _ => OpCode.ConvU64ToF64,
            });
            return steps;
        }

        bool fromF64 = from == TypeSymbol.F64;
        if (to.IsFloat)
        {
            steps.Add(fromF64 ? OpCode.ConvF64ToF32 : OpCode.ConvF32ToF64);
            return steps;
        }

        steps.Add((to.Special, fromF64) switch
        {
            (SpecialType.I64, false) => OpCode.ConvF32ToS64,
            (SpecialType.I64, true) => OpCode.ConvF64ToS64,
            (SpecialType.U64, false) => OpCode.ConvF32ToU64,
            (SpecialType.U64, true) => OpCode.ConvF64ToU64,
            (SpecialType.U32, false) => OpCode.ConvF32ToU32,
            (SpecialType.U32, true) => OpCode.ConvF64ToU32,
            (_, false) => OpCode.ConvF32ToS32,
            _ => OpCode.ConvF64ToS32,
        });
        if (SaturateOf(to) is { } saturate)
        {
            steps.Add(saturate);
        }

        return steps;
    }

    // Calls.

    /// <summary>
    /// The types that shared generic code tests objects against, in the first registers of the window: a class
    /// named here, or the handle that this function received itself. Gives how many there are.
    /// </summary>
    private int EmitHandles(FunctionSymbol function, int start)
    {
        TypeParameterSymbol[] handles = Module.Own(function).Handles;
        for (int i = 0; i < handles.Length; i++)
        {
            TypeSymbol argument = function.Generic!.Arguments[handles[i].Ordinal];
            if (argument.Parameter is { } parameter)
            {
                EmitHandle(Registers.Window(start + i), parameter);
            }
            else
            {
                Instruction(OpCode.LoadType, Registers.Window(start + i), wide: TypeIndexOf(argument.Class!.Body));
            }
        }

        return handles.Length;
    }

    /// <summary>The type that a parameter stands for in shared code: received as a handle, or kept by the class of this.</summary>
    private void EmitHandle(int target, TypeParameterSymbol parameter)
    {
        if (_handles.TryGetValue(parameter, out int handle))
        {
            Instruction(OpCode.Mov, target, handle);
            return;
        }

        StructSymbol owner = _function!.Owner!;
        int index = Binding.ModuleBinder.StoredCount(owner.Parent);
        foreach (TypeParameterSymbol other in owner.Generic!.Parameters)
        {
            if (other == parameter)
            {
                break;
            }

            index += other.IsStored ? 1 : 0;
        }

        Instruction(OpCode.LdTypeArg, target, _parameters[_function.This!], index);
    }

    private int HandleOf(TypeParameterSymbol parameter)
    {
        if (_handles.TryGetValue(parameter, out int handle))
        {
            return handle;
        }

        int register = NewVirtual();
        EmitHandle(register, parameter);
        return register;
    }

    /// <summary>
    /// Each argument is computed straight into its registers of the window: the receiver first, then one
    /// register per leaf, or a pointer for a parameter by reference. A call inside an argument uses the window
    /// after it, so the arguments before it stay in place. A method that changes its receiver returns it after
    /// its result, and it is stored back.
    /// </summary>
    /// <param name="raw">A reference result stays in the window with its count, which the caller takes at once.</param>
    /// <param name="self">For a construction: the owned register of the new object, which is this.</param>
    /// <param name="creates">For <c>start</c>: the owned register of the new coroutine, which gets the arguments instead of a call.</param>
    private int EmitCall(BoundCall call, int? destination, bool raw = false, int self = -1, int creates = -1)
    {
        FunctionSymbol function = call.Function;
        if (function == IntrinsicFunctions.Freeze && IsGivenUp(call.Arguments[0]))
        {
            call = new BoundCall(call.Syntax, function, [call.Arguments[0], new BoundLiteral(call.Syntax, ConstantValue.Boolean(true))], [], call.Type);
        }

        if (function.FunctionKind == FunctionKind.Inline)
        {
            return EmitInline(call, destination);
        }

        if (function.IsEmptyConstructor && call.Receiver is BoundVariableExpression)
        {
            // super() of a parent whose fields all start at zero: the object already is.
            return Registers.Window(_windowBase);
        }
        if (function.ReturnType.IsReference && !raw && creates < 0)
        {
            return EmitObject(call, destination);
        }

        int start = _windowBase;
        int header = creates >= 0 ? CoroutineHeader : 0;
        _windowBase += header;
        int k = header + EmitHandles(function, start + header);
        Place? storeBack = null;
        int callee = call is BoundValueCall value ? EmitCallee(value) : -1;
        if (callee >= 0)
        {
            // The function value is not passed: it stays outside the window, where CallFunc reads it.
        }
        else if (self >= 0)
        {
            Instruction(OpCode.Mov, Registers.Window(start + k), Kept(self));
            k++;
        }
        else if (call.Receiver is { } receiver)
        {
            if (function.ChangesThis)
            {
                // The place is found once, for the value and for the store after the call; its object, if any,
                // is borrowed only if nothing can release it before then.
                Place found = PlaceOf(receiver, borrow: !Writes(function) && !MayReleaseFrom(call, 0))!.Value;
                if (found.Index >= 0 && Registers.IsWindow(found.Index))
                {
                    // An index that another call gave: this one writes the window before the store.
                    int index = NewVirtual();
                    Instruction(OpCode.Mov, index, found.Index);
                    found = found with { Index = index };
                }

                storeBack = found;
                if (receiver.Type.HasReferences && MayReleaseFrom(call, 0))
                {
                    // The method counts this when it starts, but the arguments come first.
                    int counted = NewValue(receiver.Type);
                    Load(storeBack.Value, receiver.Type, counted);
                    Copy(Registers.Window(start + k), counted, receiver.Type);
                }
                else
                {
                    EmitRead(storeBack.Value, receiver.Type, Registers.Window(start + k));
                }
            }
            else if (receiver.Type.IsReference)
            {
                ObjectValue(receiver, borrow: !Writes(function) && !MayReleaseFrom(call, 0), Registers.Window(start + k));
            }
            else
            {
                EmitValueArgument(call, receiver, 0, Registers.Window(start + k));
            }

            k += receiver.Type.Slots;
        }

        IReadOnlyList<BoundExpression> arguments = call.Arguments;
        for (int i = 0; i < arguments.Count; i++)
        {
            ParameterSymbol parameter = function.Parameters[i];
            _windowBase = start + k;
            if (parameter.IsByReference)
            {
                // The object that holds the place keeps a count while anything after it may release it.
                EmitReference((BoundReference)arguments[i], Registers.Window(start + k), borrow: !Writes(function) && !MayReleaseFrom(call, i + 1));
                k++;
            }
            else if (parameter.Type.IsReference)
            {
                EmitObjectArgument(call, arguments[i], i + 1, Registers.Window(start + k));
                k++;
            }
            else
            {
                EmitValueArgument(call, arguments[i], i + 1, Registers.Window(start + k));
                k += parameter.Type.Slots;
            }
        }

        _windowBase = start;
        if (creates >= 0)
        {
            if (callee >= 0)
            {
                Instruction(OpCode.Mov, Registers.Window(start), callee);
                Instruction(OpCode.Mov, Registers.Window(start + 1), callee + 1);
            }
            else
            {
                Instruction(OpCode.LoadFunc, Registers.Window(start), wide: IndexOf(function));
                Instruction(OpCode.LoadK32, Registers.Window(start + 1), wide: 0);
            }

            Instruction(OpCode.CoCreate, creates, Registers.Window(start), k - header);
            _window = Math.Max(_window, start + k);
            return creates;
        }

        int slots = function.ReturnType.Slots;
        int changed = function.ChangesThis ? function.Owner!.Type.Slots : 0;
        _window = Math.Max(_window, start + Math.Max(Math.Max(k, slots + changed), 1));
        if (callee >= 0)
        {
            Instruction(OpCode.CallFunc, Registers.Window(start), callee);
        }
        else
        {
            EmitDispatch(call, Registers.Window(start));
        }

        TypeSymbol returned = function.ReturnType;
        int taken = -1;
        if (returned.HasReferences && !returned.IsReference && slots > 0)
        {
            // Counted results leave the window before anything else can run.
            taken = TakeResults(Registers.Window(start), returned, destination);
        }

        if (storeBack is { } place)
        {
            if (call.Receiver!.Type.HasReferences)
            {
                int held = -1;
                if (returned.IsReference && (place.Kind is PlaceKind.Element or PlaceKind.ElementParts))
                {
                    // Reaching the element can fail: until then the result is owned too.
                    held = NewOwned();
                    Instruction(OpCode.RefMove, held, Registers.Window(start));
                }

                StoreBackCounted(place, call.Receiver.Type, Registers.Window(start + slots));
                if (held >= 0)
                {
                    Instruction(OpCode.RefTake, Registers.Window(start), held);
                }
            }
            else
            {
                Store(place, call.Receiver.Type, Registers.Window(start + slots));
            }
        }

        if (taken >= 0)
        {
            return taken;
        }

        int result = Registers.Window(start);
        if (destination is { } d && slots > 0)
        {
            MoveRange(d, result, slots);
            return d;
        }

        return result;
    }

    /// <summary>
    /// The function value that a call runs, in two adjacent registers outside the window, where CallFunc reads
    /// it. CallFunc borrows the environment, so it must stay counted until the call returns. A value in registers
    /// keeps its own count, unless an argument may assign it: one with effects, or one passed by reference,
    /// which the function called could assign. A value in memory, which the function called may change, has its
    /// function loaded straight into the pair and its environment counted first. The environment's register is
    /// owned and lives apart, so the pair borrows a copy of it.
    /// </summary>
    private int EmitCallee(BoundValueCall call)
    {
        BoundExpression callee = call.Receiver;
        TypeSymbol type = callee.Type;
        int pair = NewPair();
        Place? place = callee is BoundVariableExpression or BoundFieldAccess or BoundElementAccess ? PlaceOf(callee) : null;
        int value;
        if (place is { Kind: PlaceKind.Registers } own)
        {
            value = own.Register;
            if (call.Arguments.Any(a => a.HasSideEffects || a is BoundReference))
            {
                value = NewValue(type);
                Copy(value, own.Register, type);
            }
        }
        else if (place is { } kept && call.KeepsCallee)
        {
            // Something else keeps the environment alive, and nothing changes the memory: borrowed.
            kept = AtAddress(kept);
            LoadLeaf(kept, type.Leaves[0], pair);
            LoadLeaf(kept, type.Leaves[1], pair + 1);
            return pair;
        }
        else if (place is { } stored)
        {
            int environment = NewOwned();
            stored = AtAddress(stored);
            LoadLeaf(stored, type.Leaves[0], pair);
            LoadLeaf(stored, type.Leaves[1], environment);
            Instruction(OpCode.Mov, pair + 1, Kept(environment));
            return pair;
        }
        else
        {
            value = NewValue(type);
            EmitExpression(callee, value);
        }

        Instruction(OpCode.Mov, pair, value);
        Instruction(OpCode.Mov, pair + 1, Kept(value + 1));
        return pair;
    }

    /// <summary>
    /// The call itself: of the function, or through the vtable of the object for a virtual method that a
    /// subclass may override, or through its interface. A method that no class can override for the type of
    /// the receiver is called directly, and so is super.m().
    /// </summary>
    private void EmitDispatch(BoundCall call, int window)
    {
        FunctionSymbol function = call.Function;
        if (function.FunctionKind == FunctionKind.Intrinsic)
        {
            if (function == IntrinsicFunctions.Freeze && call.Arguments[1] is BoundLiteral { Constant.AsBool: true })
            {
                _code.Add(new Ir { Kind = IrKind.ReleaseDead });
            }

            Instruction(OpCode.CallIntrinsic, window, wide: Thrud.Runtime.Intrinsics.Find(function.Name));
            return;
        }

        if (function.FunctionKind == FunctionKind.Extern)
        {
            Instruction(OpCode.CallHost, window, wide: HostIndexOf(function));
            return;
        }

        if (call is not BoundDirectCall && function.IsVirtual && call.Receiver is { } receiver && Conversions.ClassOf(receiver.Type) is { } type)
        {
            if (function.IsInterfaceMethod && type.IsInterface)
            {
                Instruction(OpCode.CallIface, window, TypeIndexOf(function.Owner!.Body), function.Slot);
                return;
            }

            if (!type.IsInterface && (type.IsSealed || function.IsSealed) && type.VTable.Length > function.Slot && function.Slot >= 0
                && Module.Own(type.IsSealed ? type.VTable[function.Slot] : function) is { HasCode: true } only)
            {
                // Only this class, or none that overrides it: the method its objects run.
                Instruction(OpCode.Call, window, wide: IndexOf(only));
                return;
            }

            if (!function.IsInterfaceMethod)
            {
                Instruction(OpCode.CallVirt, window, function.Slot, TypeIndexOf(type.Body));
                return;
            }
        }

        Instruction(OpCode.Call, window, wide: IndexOf(function));
    }

    /// <summary>
    /// The operations of spans, written in place: a span is two adjacent registers, the pointer and the length,
    /// as ViewPtr and ViewSlice read them.
    /// </summary>
    private int EmitInline(BoundCall call, int? destination)
    {
        int target = destination ?? NewValue(call.Type);
        IReadOnlyList<BoundExpression> arguments = call.Arguments;
        if (call.Function == IntrinsicFunctions.SpanSlice)
        {
            int view = EmitExpression(arguments[0], null);
            int range = NewPair();
            EmitExpression(arguments[1], range);
            EmitExpression(arguments[2], range + 1);
            Instruction(OpCode.ViewSlice, target, view, range, wide: (uint)call.Type.ElementType!.Size);
            return target;
        }

        if (call.Function == IntrinsicFunctions.SpanOfFixed)
        {
            EmitReference((BoundReference)arguments[0], target, borrow: true);
            EmitExpression(arguments[1], target + 1);
            return target;
        }

        if (call.Function == IntrinsicFunctions.SpanEmpty)
        {
            Instruction(OpCode.FramePtr, target, wide: Allocate(TypeSymbol.I64));
            Instruction(OpCode.LoadK32, target + 1, wide: 0);
            return target;
        }

        // A span of an array: the array is a variable, which the binder keeps alive for as long as the span.
        int array = ObjectValue(arguments[0], borrow: true);
        if (call.Function == IntrinsicFunctions.SpanOfList)
        {
            int count = EmitExpression(arguments[1], null);
            Instruction(OpCode.ArrayView, target, Kept(array));
            Move(target + 1, count);
        }
        else
        {
            Instruction(OpCode.ArrayView, target, Kept(array));
        }

        return target;
    }

    /// <summary>
    /// The pointer for a parameter by reference: to the place, or to a temporary in the memory of the frame for
    /// an <c>in</c> value or an <c>out _</c>.
    /// </summary>
    private void EmitReference(BoundReference reference, int destination, bool borrow)
    {
        if (reference.Place is { } place)
        {
            PointerTo(PlaceOf(place, borrow)!.Value, destination);
            return;
        }

        var temporary = new Place(PlaceKind.Memory, -1, AllocateValue(reference.Type));
        if (reference.Value is { } value)
        {
            Store(temporary, reference.Type, EmitExpression(value, null));
        }

        PointerTo(temporary, destination);
    }
}
