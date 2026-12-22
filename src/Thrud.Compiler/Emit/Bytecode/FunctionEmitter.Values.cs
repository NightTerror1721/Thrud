using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>
/// Values with references: a struct, a tuple or an enum with data whose leaves include references. Each such
/// leaf is a register of its own, owned like a local of a class type wherever the value is a local or a
/// temporary, and borrowed where it is a parameter or in the window. Copying a value counts its references
/// into owned registers, storing it uses the stores that count, and a call returns them counted.
/// </summary>
/// <remarks>
/// A value without references takes none of these paths, so its code is the same as before they existed.
/// </remarks>
internal sealed partial class FunctionEmitter
{
    /// <summary>The offsets of the references in the memory area of the frame, which Ret and unwinding release.</summary>
    private readonly List<int> _memoryRefs = [];

    /// <summary>Consecutive virtual registers for a new value, owned for the leaves that are references.</summary>
    private void MarkPairs(TypeSymbol type, int first)
    {
        foreach (Member member in type.Members)
        {
            if (member.Type.IsSpan)
            {
                _pairs.Add(first + member.Slot);
            }
            else if (member.Type.IsStackOnly && member.Type.IsAggregate)
            {
                MarkPairs(member.Type, first + member.Slot);
            }
        }
    }

    private int NewValue(TypeSymbol type)
    {
        int first = NewVirtuals(type.Slots);
        if (type.IsSpan)
        {
            _pairs.Add(first - Registers.VirtualBase);
        }
        else if (type.IsStackOnly && type.IsAggregate)
        {
            // The spans inside a stack struct: each one two adjacent registers, as the instructions of views need.
            MarkPairs(type, first - Registers.VirtualBase);
        }

        if (type.HasReferences)
        {
            foreach (Leaf leaf in type.Leaves)
            {
                if (leaf.Type.IsReference)
                {
                    _owned.Add(first - Registers.VirtualBase + leaf.Slot);
                }
            }
        }

        return first;
    }

    /// <summary>
    /// Copies a value: its references counted into the registers that own, borrowed into the others, such as
    /// the window, with their source kept to the end of the statement.
    /// </summary>
    private void Copy(int destination, int source, TypeSymbol type)
    {
        if (!type.HasReferences)
        {
            MoveRange(destination, source, type.Slots);
            return;
        }

        if (destination == source)
        {
            return;
        }

        foreach (Leaf leaf in type.Leaves)
        {
            int to = destination + leaf.Slot, from = source + leaf.Slot;
            if (leaf.Type.IsReference && IsOwned(to))
            {
                Instruction(OpCode.RefCopy, to, Kept(from));
            }
            else
            {
                Instruction(OpCode.Mov, to, leaf.Type.IsReference ? Kept(from) : from);
            }
        }
    }

    /// <summary>Whether every reference of a value in these registers is owned.</summary>
    private bool OwnsAll(int register, TypeSymbol type)
    {
        foreach (Leaf leaf in type.Leaves)
        {
            if (leaf.Type.IsReference && !IsOwned(register + leaf.Slot))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The results of a call, which come counted, out of the window: the references moved into owned registers
    /// before anything can fail, the rest copied.
    /// </summary>
    private int TakeResults(int window, TypeSymbol type, int? destination)
    {
        int target = destination is { } d && Registers.IsVirtual(d) && OwnsAll(d, type) ? d : NewValue(type);
        foreach (Leaf leaf in type.Leaves)
        {
            Instruction(leaf.Type.IsReference ? OpCode.RefMove : OpCode.Mov, target + leaf.Slot, window + leaf.Slot);
        }

        if (destination is { } other && other != target)
        {
            Copy(other, target, type);
            return other;
        }

        return target;
    }

    /// <summary>
    /// <c>this</c> returned counted by a method that changes it, back into its place: moved into owned
    /// registers, or stored and released.
    /// </summary>
    private void StoreBackCounted(Place place, TypeSymbol type, int source)
    {
        if (place.Kind is PlaceKind.Element or PlaceKind.ElementParts)
        {
            // Reaching the element can fail, so the references leave the window first.
            Store(place, type, TakeResults(source, type, null));
            return;
        }

        foreach (Leaf leaf in type.Leaves)
        {
            int from = source + leaf.Slot;
            if (!leaf.Type.IsReference)
            {
                StoreLeaf(place, leaf, from);
            }
            else if (place.Kind == PlaceKind.Registers)
            {
                Instruction(OpCode.RefMove, place.Register + leaf.Slot, from);
            }
            else
            {
                StoreLeaf(place, leaf, from);
                Instruction(OpCode.RefRelease, from);
            }
        }
    }

    /// <summary>One leaf of a value in memory, with the store that counts for a reference.</summary>
    private void StoreLeaf(Place place, Leaf leaf, int source)
    {
        bool reference = leaf.Type.IsReference;
        switch (place.Kind)
        {
            case PlaceKind.Registers:
                Move(place.Register + leaf.Slot, source);
                break;
            case PlaceKind.Global:
                Instruction(reference ? OpCode.StGlobRef : StoreGlobal(leaf.Type), source, wide: place.Offset + leaf.Offset);
                break;
            case PlaceKind.Object:
                Instruction(reference ? OpCode.StFldRef : StoreField(leaf.Type), source, place.Register, place.Offset + leaf.Offset);
                break;
            case PlaceKind.Element:
                Instruction(reference ? OpCode.StElemRef : StoreElement(leaf.Type), source, place.Register, place.Index);
                break;
            case PlaceKind.ElementParts:
                Instruction(reference ? OpCode.StIndRef : StoreIndirect(leaf.Type), source, ElementPointer(place, place.Offset + leaf.Offset), 0);
                break;
            default:
            {
                (int pointer, int offset) = Address(place, leaf.Offset);
                Instruction(reference ? OpCode.StIndRef : StoreIndirect(leaf.Type), source, pointer, offset);
                break;
            }
        }
    }

    /// <summary>One leaf of a value in memory into a register: a reference counted when the register owns.</summary>
    private void LoadLeaf(Place place, Leaf leaf, int destination)
    {
        bool reference = leaf.Type.IsReference, counted = reference && IsOwned(destination);
        switch (place.Kind)
        {
            case PlaceKind.Global:
                Instruction(!reference ? LoadGlobal(leaf.Type) : counted ? OpCode.LdGlobRef : OpCode.LdGlobRefB, destination, wide: place.Offset + leaf.Offset);
                break;
            case PlaceKind.Object:
                Instruction(!reference ? LoadField(leaf.Type) : counted ? OpCode.LdFldRef : OpCode.LdFldRefB, destination, place.Register, place.Offset + leaf.Offset);
                break;
            case PlaceKind.Element:
                Instruction(!reference ? LoadElement(leaf.Type) : counted ? OpCode.LdElemRef : OpCode.LdElemRefB, destination, place.Register, place.Index);
                break;
            case PlaceKind.ElementParts:
                Instruction(!reference ? LoadIndirect(leaf.Type) : counted ? OpCode.LdIndRef : OpCode.LdIndRefB, destination, ElementPointer(place, place.Offset + leaf.Offset), 0);
                break;
            default:
            {
                (int pointer, int offset) = Address(place, leaf.Offset);
                Instruction(!reference ? LoadIndirect(leaf.Type) : counted ? OpCode.LdIndRef : OpCode.LdIndRefB, destination, pointer, offset);
                break;
            }
        }
    }

    /// <summary>
    /// A reference that a place in memory holds: borrowed with <paramref name="borrow"/>, otherwise counted into
    /// an owned temporary.
    /// </summary>
    private int LoadReference(Place place, TypeSymbol type, bool borrow, int? into)
    {
        var leaf = new Leaf(0, 0, type);
        if (borrow)
        {
            int target = into ?? NewVirtual();
            LoadLeaf(place, leaf, target);
            return target;
        }

        int counted = NewOwned();
        LoadLeaf(place, leaf, counted);
        return Deliver(counted, into);
    }

    /// <summary>Space in the memory area for a value; its references are released when the frame ends.</summary>
    private int AllocateValue(TypeSymbol type)
    {
        int offset = Allocate(type);
        if (type.HasReferences)
        {
            foreach (Leaf leaf in type.Leaves)
            {
                if (leaf.Type.IsReference)
                {
                    _memoryRefs.Add(offset + leaf.Offset);
                }
            }
        }

        return offset;
    }

    /// <summary>
    /// Whether an argument of a value with references must be counted before the call: what comes after it, or
    /// the function, may release what it would borrow, or a later argument assigns the local it reads.
    /// </summary>
    private void EmitValueArgument(BoundCall call, BoundExpression argument, int index, int window)
    {
        TypeSymbol type = argument.Type;
        bool counted = type.HasReferences
            && (call.Function.WritesReferences || MayReleaseFrom(call, index)
                || (argument is BoundVariableExpression { Variable: LocalSymbol local } && AssignsFrom(call, index, local)));
        if (!counted)
        {
            EmitExpression(argument, window);
            return;
        }

        int temporary = NewValue(type);
        EmitExpression(argument, temporary);
        Copy(window, temporary, type);
    }

    /// <summary>
    /// A value with references returned: counted, then taken out of its owned registers into the window, which
    /// owns nothing.
    /// </summary>
    private void TakeInto(int window, int source, TypeSymbol type)
    {
        if (!OwnsAll(source, type))
        {
            int copy = NewValue(type);
            Copy(copy, source, type);
            source = copy;
        }

        foreach (Leaf leaf in type.Leaves)
        {
            Instruction(leaf.Type.IsReference ? OpCode.RefTake : OpCode.Mov, window + leaf.Slot, source + leaf.Slot);
        }
    }

    /// <summary>
    /// Whether an assignment writes only storage of this function: a local, a field of one, or of the
    /// <c>this</c> of a value, never through an object, a global or a pointer.
    /// </summary>
    internal static bool IsOwnStorage(BoundAssignment assignment, FunctionSymbol? function)
    {
        if (assignment.Variable is { } whole)
        {
            return whole is LocalSymbol || IsOwnRoot(whole, function);
        }

        return IsOwnPlace(assignment.Target, function);
    }

    /// <summary>Whether a place is a local, the this of a value, or a part of one, reached through no object.</summary>
    internal static bool IsOwnPlace(BoundExpression target, FunctionSymbol? function)
    {
        while (target is BoundFieldAccess access)
        {
            if (access.Receiver.Type.IsReference)
            {
                return false;
            }

            target = access.Receiver;
        }

        return target is BoundVariableExpression { Variable: var root } && (root is LocalSymbol || IsOwnRoot(root, function));
    }

    private static bool IsOwnRoot(VariableSymbol variable, FunctionSymbol? function) =>
        function is { Owner.IsClass: false } && variable == function.This;
}
