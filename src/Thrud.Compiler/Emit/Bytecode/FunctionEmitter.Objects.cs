using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>
/// References: each local of a class type is an owned register, which holds a count; parameters and this are
/// borrowed from the caller. A reference that an expression makes, from a call, a new object or a counted load,
/// goes to an owned temporary. A borrowed load, which takes no count, is used only where nothing can release the
/// object before its last use.
/// </summary>
/// <remarks>
/// Releasing code is a store of a reference to a field or a global, an assignment of a reference local, and a
/// call of a function that stores references, directly or through its callees (<see cref="FunctionSymbol.WritesReferences"/>).
/// A borrowed copy of an owned register never outlives its statement, so every owned register a statement reads
/// is kept until the end of it, and its slot is not reused before.
/// </remarks>
internal sealed partial class FunctionEmitter
{
    /// <summary>The virtual registers, counted from 0, that are owned: they live in the strong area of the frame.</summary>
    private readonly HashSet<int> _owned = [];

    /// <summary>The owned registers the current statement has read, kept until its end.</summary>
    private readonly List<int> _keeps = [];

    /// <summary>The <c>let</c> locals of a reference type that borrow their object instead of counting it.</summary>
    private readonly HashSet<LocalSymbol> _borrowedLocals = [];

    /// <summary>The index of a string in the literals of the module, for LoadStr and Panic.</summary>
    public Func<string, int> LiteralIndexOf { get; init; } = _ => throw new InvalidOperationException("No literals.");

    /// <summary>The index of the type definition of a class, for New.</summary>
    public Func<TypeSymbol, int> TypeIndexOf { get; init; } = _ => throw new InvalidOperationException("No type table for classes.");

    /// <summary>The type to test for whether an object is of a class or has an interface, and whether it is an interface.</summary>
    public Func<TypeSymbol, (int Index, bool IsInterface)> TestOf { get; init; } = _ => throw new InvalidOperationException("No type table for classes.");

    /// <summary>The index of a function of another module, for Call and LoadFunc.</summary>
    public Func<FunctionSymbol, int> ImportedIndexOf { get; init; } = _ => throw new InvalidOperationException("No imports of functions.");

    /// <summary>The index of the import of a global of another module.</summary>
    public Func<GlobalSymbol, int> ImportedGlobalIndexOf { get; init; } = _ => throw new InvalidOperationException("No imports of globals.");

    /// <summary>The module being emitted.</summary>
    public required ModuleSymbol Module { get; init; }

    /// <summary>The index of a function in the code of this module.</summary>
    private int IndexOf(FunctionSymbol function)
    {
        function = Module.Own(function);
        return function.Code.Module is { } module && module != Module ? ImportedIndexOf(function) : function.Index;
    }

    /// <summary>Whether a call may store a reference: see <see cref="FunctionSymbol.WritesReferences"/>.</summary>
    private bool Writes(FunctionSymbol function) => Module.Own(function).WritesReferences;

    /// <summary>Whether a global is reached through a pointer: one of another module, or one that several share.</summary>
    private bool IsImported(GlobalSymbol global) => global.IsShared || (global.Module is { } module && module != Module);

    /// <summary>The address of a global into a register.</summary>
    private void GlobalPointer(int pointer, GlobalSymbol global)
    {
        if (IsImported(global))
        {
            Instruction(OpCode.ExtGlobPtr, pointer, wide: ImportedGlobalIndexOf(global));
        }
        else
        {
            Instruction(OpCode.GlobPtr, pointer, wide: global.Offset);
        }
    }

    /// <summary>The index of an extern function in the imports of the module.</summary>
    public Func<FunctionSymbol, int> HostIndexOf { get; init; } = _ => throw new InvalidOperationException("No imports for extern functions.");

    private int NewOwned()
    {
        int register = NewVirtual();
        _owned.Add(register - Registers.VirtualBase);
        return register;
    }

    /// <summary>The virtual registers, counted from 0, that start a pair of adjacent slots: spans, and the ranges of ViewSlice.</summary>
    private readonly HashSet<int> _pairs = [];

    /// <summary>Two adjacent registers, for a range.</summary>
    private int NewPair()
    {
        int first = NewVirtuals(2);
        _pairs.Add(first - Registers.VirtualBase);
        return first;
    }

    private bool IsOwned(int register) => Registers.IsVirtual(register) && _owned.Contains(register - Registers.VirtualBase);

    /// <summary>The virtual registers, counted from 0, that hold a counted weak reference: in the weak area of the frame.</summary>
    private readonly HashSet<int> _weak = [];

    /// <summary>The temporaries of the statement being emitted that hold the object of a weak read.</summary>
    private readonly List<int> _upgraded = [];

    private int NewWeak()
    {
        int register = NewVirtual();
        _weak.Add(register - Registers.VirtualBase);
        return register;
    }

    private static bool IsWeak(BoundExpression expression) =>
        expression is BoundVariableExpression { Variable.IsWeak: true } or BoundFieldAccess { Field.IsWeak: true };

    /// <summary>
    /// A weak variable or field read: its weak reference, then the object counted in an owned register, or
    /// null once it is gone.
    /// </summary>
    private void EmitWeakRead(BoundExpression read, int owned)
    {
        int weak;
        switch (read)
        {
            case BoundVariableExpression { Variable: LocalSymbol local }:
                weak = Local(local);
                break;
            case BoundVariableExpression { Variable: GlobalSymbol global }:
            {
                weak = NewWeak();
                int pointer = NewVirtual();
                GlobalPointer(pointer, global);
                Instruction(OpCode.LdIndWeak, weak, pointer, 0);
                break;
            }

            default:
            {
                var access = (BoundFieldAccess)read;
                weak = NewWeak();
                Instruction(OpCode.LdFldWeak, weak, ObjectValue(access.Receiver, borrow: true), access.Member.Offset);
                break;
            }
        }

        Instruction(OpCode.WeakUpgrade, owned, weak);
    }

    /// <summary>A store to a weak variable or field: a weak reference made from the value.</summary>
    private void EmitWeakStore(BoundAssignment assignment, int value)
    {
        if (assignment.Variable is LocalSymbol local)
        {
            Instruction(OpCode.WeakFromRef, Local(local), value);
            return;
        }

        int weak = NewWeak();
        Instruction(OpCode.WeakFromRef, weak, value);
        if (assignment.Variable is GlobalSymbol global)
        {
            int pointer = NewVirtual();
            GlobalPointer(pointer, global);
            Instruction(OpCode.StIndWeak, weak, pointer, 0);
            return;
        }

        Place place = PlaceOf(assignment.Target, borrow: true)!.Value;
        Instruction(OpCode.StFldWeak, weak, place.Register, place.Offset);
    }

    private int Kept(int register)
    {
        if (IsOwned(register) && !_keeps.Contains(register))
        {
            _keeps.Add(register);
        }

        return register;
    }

    /// <summary>At the end of a statement: the owned registers it read stay live to here.</summary>
    private void EmitKeeps()
    {
        if (_keeps.Count == 0)
        {
            return;
        }

        if (EndsWithJumpAway())
        {
            // return f(g(), h()): the results of g and h live until the return, not only to their last read,
            // so that no other temporary takes their registers, and their objects, while f runs.
            int end = _code.Count - 1;
            foreach (int register in _keeps)
            {
                _code.Insert(end, new Ir { Kind = IrKind.Keep, A = register });
            }
        }
        else
        {
            foreach (int register in _keeps)
            {
                _code.Add(new Ir { Kind = IrKind.Keep, A = register });
            }

            // What a weak read counted lives no longer than its statement, so that the object can go.
            foreach (int register in _upgraded)
            {
                Instruction(OpCode.RefRelease, register);
            }
        }

        _keeps.Clear();
        _upgraded.Clear();
    }

    private bool EndsWithJumpAway() =>
        _code.Count > 0 && _code[^1] is var last
            && ((last.Kind == IrKind.Jump && last.Op == OpCode.Jmp) || last.Kind == IrKind.Switch || (last.Kind == IrKind.Instruction && Registers.EndsBlock(last.Op)));

    /// <summary>
    /// Whether an object is of a type: IsIface for an interface, IsType for a class, and IsTypeDyn for a type
    /// parameter, whose type the function received as a handle.
    /// </summary>
    private void TestType(int target, int value, TypeSymbol type)
    {
        if (type.NonNull.Parameter is { } parameter)
        {
            Instruction(OpCode.IsTypeDyn, target, value, HandleOf(parameter));
            return;
        }

        (int index, bool isInterface) = TestOf(type.NonNull);
        Instruction(isInterface ? OpCode.IsIface : OpCode.IsType, target, value, index);
    }

    /// <summary>Throws unless the object is of the type.</summary>
    private void CheckType(int value, TypeSymbol type)
    {
        if (type.NonNull.Parameter is { } parameter)
        {
            Instruction(OpCode.CheckTypeDyn, value, HandleOf(parameter));
            return;
        }

        Instruction(OpCode.CheckType, value, wide: TestOf(type.NonNull).Index);
    }

    /// <summary><c>x is Enemy</c>: whether the object is of the class, or implements the interface; false for null.</summary>
    private int EmitTypeTest(BoundTypeTest test, int? destination)
    {
        int value = ObjectValue(test.Operand, borrow: true);
        int target = destination ?? NewVirtual();
        TestType(target, Kept(value), test.Tested);
        return target;
    }

    /// <summary>
    /// <c>x as Enemy</c>: the reference when the object is one, else null. A temporary that owns its count
    /// releases it then; a borrowed copy becomes null.
    /// </summary>
    private int EmitAsOrNull(BoundConversion cast, bool borrow, int? into)
    {
        int value = ObjectValue(cast.Operand, borrow);
        int skip = NewLabel();
        int test = NewVirtual();
        if (IsOwned(value) && !IsVariable(cast.Operand))
        {
            TestType(test, value, cast.Type);
            Jump(OpCode.JmpIf, skip, test);
            Instruction(OpCode.RefRelease, value);
            Mark(skip);
            return Deliver(value, into);
        }

        int result = into ?? NewVirtual();
        Instruction(OpCode.Mov, result, Kept(value));
        TestType(test, value, cast.Type);
        Jump(OpCode.JmpIf, skip, test);
        Instruction(OpCode.LoadK32, result, wide: 0);
        Mark(skip);
        return result;
    }

    private static bool IsNull(BoundExpression expression) =>
        expression.Constant is { Bits: 0 } && expression is not (BoundAssignment or BoundCall or BoundSequence);

    /// <summary>
    /// A reference into a register: counted into <paramref name="destination"/> when it is owned, otherwise a
    /// borrowed copy there, or, without one, any register that holds it.
    /// </summary>
    private int EmitObject(BoundExpression expression, int? destination)
    {
        if (destination is { } owned && IsOwned(owned))
        {
            EmitObjectInto(expression, owned);
            return owned;
        }

        return ObjectValue(expression, borrow: true, destination);
    }

    /// <summary>
    /// A register that holds the reference now. With <paramref name="borrow"/>, a load from a field or a global
    /// takes no count, so the caller must use it before any releasing code runs. A non-owned
    /// <paramref name="into"/> receives it.
    /// </summary>
    private int ObjectValue(BoundExpression expression, bool borrow, int? into = null)
    {
        if (IsNull(expression))
        {
            int target = into ?? NewVirtual();
            Instruction(OpCode.LoadK32, target, wide: 0);
            return target;
        }

        if (IsWeak(expression))
        {
            int counted = NewOwned();
            EmitWeakRead(expression, counted);
            _upgraded.Add(counted);
            return Deliver(counted, into);
        }

        switch (expression)
        {
            case BoundVariableExpression { Variable: GlobalSymbol global } when !IsImported(global):
            {
                if (borrow)
                {
                    int target = into ?? NewVirtual();
                    Instruction(OpCode.LdGlobRefB, target, wide: global.Offset);
                    return target;
                }

                int counted = NewOwned();
                Instruction(OpCode.LdGlobRef, counted, wide: global.Offset);
                return Deliver(counted, into);
            }

            case BoundVariableExpression { Variable: var variable }:
            {
                Place place = PlaceOfVariable(variable);
                return place.Kind == PlaceKind.Registers ? Deliver(place.Register, into) : LoadReference(place, expression.Type, borrow, into);
            }

            case BoundFieldAccess access when !access.Receiver.Type.IsReference:
            {
                // A reference inside a value: in its registers, or in the memory that holds the value.
                if (PlaceOf(access) is { } place)
                {
                    return place.Kind == PlaceKind.Registers ? Deliver(place.Register, into) : LoadReference(place, expression.Type, borrow, into);
                }

                return Deliver(EmitExpression(access.Receiver, null) + access.Member.Slot, into);
            }

            case BoundFieldAccess access:
            {
                int receiver = ObjectValue(access.Receiver, borrow: true);
                if (borrow)
                {
                    int target = into ?? NewVirtual();
                    Instruction(OpCode.LdFldRefB, target, receiver, access.Member.Offset);
                    return target;
                }

                int counted = NewOwned();
                Instruction(OpCode.LdFldRef, counted, receiver, access.Member.Offset);
                return Deliver(counted, into);
            }

            case BoundElementAccess element:
                return LoadReference(PlaceOfElement(element, borrow: true), expression.Type, borrow, into);
            case BoundNewArray array:
            {
                int created = NewOwned();
                EmitNewArray(array, created);
                return Deliver(created, into);
            }

            case BoundStringLiteral literal:
            {
                int created = NewOwned();
                Instruction(OpCode.LoadStr, created, wide: LiteralIndexOf(literal.Value));
                return Deliver(created, into);
            }

            case BoundEnvironment:
            {
                // Borrowed from the call, which keeps it until the function returns.
                int target = into ?? NewVirtual();
                Instruction(OpCode.LdEnv, target);
                return target;
            }

            case BoundConversion { Check: TypeCheck.OrNull } cast:
                return EmitAsOrNull(cast, borrow, into);
            case BoundConversion conversion:
            {
                int value = ObjectValue(conversion.Operand, borrow, into);
                if (conversion.Check == TypeCheck.Trap)
                {
                    CheckType(value, conversion.Type);
                }
                else if (conversion.IsExplicit && conversion.Operand.Type.IsNullable && !conversion.Type.IsNullable)
                {
                    Instruction(OpCode.CheckNotNull, value);
                }

                return value;
            }

            case BoundCall { IsConstruction: true } construction:
            {
                int created = NewOwned();
                EmitConstruction(construction, created);
                return Deliver(created, into);
            }

            case BoundStart start:
            {
                int created = NewOwned();
                EmitStart(start, created);
                return Deliver(created, into);
            }

            case BoundCall call:
            {
                int result = EmitCall(call, null, raw: true);
                int counted = NewOwned();
                Instruction(OpCode.RefMove, counted, result);
                return Deliver(counted, into);
            }

            case BoundAssignment assignment:
                return Deliver(EmitAssignment(assignment, null), into);
            case BoundSequence sequence:
                foreach (BoundExpression effect in sequence.SideEffects)
                {
                    EmitExpression(effect, null);
                }

                return ObjectValue(sequence.Value, borrow, into);
            default:
                throw new InvalidOperationException($"Cannot emit the reference {expression.GetType().Name}.");
        }
    }

    /// <summary>A register that holds a reference, as is, or copied into a non-owned one.</summary>
    private int Deliver(int register, int? into)
    {
        Kept(register);
        if (into is { } target && target != register)
        {
            Instruction(OpCode.Mov, target, register);
            return target;
        }

        return register;
    }

    /// <summary>A reference counted into an owned register, which releases what the register held.</summary>
    private void EmitObjectInto(BoundExpression expression, int owned)
    {
        if (IsNull(expression))
        {
            Instruction(OpCode.RefRelease, owned);
            return;
        }

        if (IsWeak(expression))
        {
            EmitWeakRead(expression, owned);
            return;
        }

        switch (expression)
        {
            case BoundVariableExpression { Variable: GlobalSymbol global } when !IsImported(global):
                Instruction(OpCode.LdGlobRef, owned, wide: global.Offset);
                return;
            case BoundVariableExpression { Variable: var variable }:
            {
                Place place = PlaceOfVariable(variable);
                if (place.Kind != PlaceKind.Registers)
                {
                    LoadLeaf(place, new Leaf(0, 0, expression.Type), owned);
                }
                else if (place.Register != owned)
                {
                    Instruction(OpCode.RefCopy, owned, Kept(place.Register));
                }

                return;
            }

            case BoundFieldAccess access when !access.Receiver.Type.IsReference:
            {
                if (PlaceOf(access) is { Kind: not PlaceKind.Registers } place)
                {
                    LoadLeaf(place, new Leaf(0, 0, expression.Type), owned);
                    return;
                }

                int source = PlaceOf(access) is { } registers ? registers.Register : EmitExpression(access.Receiver, null) + access.Member.Slot;
                if (source != owned)
                {
                    Instruction(OpCode.RefCopy, owned, Kept(source));
                }

                return;
            }

            case BoundFieldAccess access:
                // The value is read before the register is released, so x = x.next is one instruction.
                Instruction(OpCode.LdFldRef, owned, ObjectValue(access.Receiver, borrow: true), access.Member.Offset);
                return;
            case BoundCall { IsConstruction: true } construction:
            {
                // The arguments may read the register: the object goes to a temporary until it is built.
                int created = NewOwned();
                EmitConstruction(construction, created);
                Instruction(OpCode.RefMove, owned, created);
                return;
            }

            case BoundCall call:
                Instruction(OpCode.RefMove, owned, EmitCall(call, null, raw: true));
                return;
            case BoundStart start:
                // The arguments are read before the register is released.
                EmitStart(start, owned);
                return;
            case BoundElementAccess element:
                // The element is read before the register is released, so a = a[i] is one instruction.
                LoadLeaf(PlaceOfElement(element, borrow: true), new Leaf(0, 0, expression.Type), owned);
                return;
            case BoundNewArray array:
                EmitNewArray(array, owned);
                return;
            case BoundStringLiteral literal:
                Instruction(OpCode.LoadStr, owned, wide: LiteralIndexOf(literal.Value));
                return;
            case BoundConversion { Check: TypeCheck.OrNull } cast:
            {
                EmitObjectInto(cast.Operand, owned);
                int skip = NewLabel();
                int test = NewVirtual();
                TestType(test, owned, cast.Type);
                Jump(OpCode.JmpIf, skip, test);
                Instruction(OpCode.RefRelease, owned);
                Mark(skip);
                return;
            }

            case BoundConversion { Check: TypeCheck.Trap } trap:
                EmitObjectInto(trap.Operand, owned);
                CheckType(owned, trap.Type);
                return;
            case BoundConversion { IsExplicit: true } check when check.Operand.Type.IsNullable && !check.Type.IsNullable:
            {
                // Checked before the register changes.
                int value = ObjectValue(check.Operand, borrow: true);
                Instruction(OpCode.CheckNotNull, value);
                if (IsOwned(value) && value != owned && !IsVariable(check.Operand))
                {
                    Instruction(OpCode.RefMove, owned, value);
                }
                else if (value != owned)
                {
                    Instruction(OpCode.RefCopy, owned, value);
                }

                return;
            }

            case BoundConversion conversion:
                EmitObjectInto(conversion.Operand, owned);
                return;
            case BoundSequence sequence:
                foreach (BoundExpression effect in sequence.SideEffects)
                {
                    EmitExpression(effect, null);
                }

                EmitObjectInto(sequence.Value, owned);
                return;
            default:
            {
                int value = ObjectValue(expression, borrow: true);
                if (value != owned)
                {
                    Instruction(OpCode.RefCopy, owned, value);
                }

                return;
            }
        }
    }

    /// <summary>A new array of zeros, into an owned register. The length is computed first, so it can read the register.</summary>
    private void EmitNewArray(BoundNewArray array, int owned)
    {
        int length = EmitExpression(array.Length, null);
        Instruction(OpCode.NewArray, owned, length, TypeIndexOf(array.Type));
    }

    /// <summary>
    /// The first store of a field of the object that a class constructor builds, of zero or null: New gave it
    /// that already.
    /// </summary>
    private bool IsZeroInitialization(BoundAssignment assignment) =>
        assignment.IsInitialization && _function is { IsClassConstructor: true } constructor
            && assignment.Target is BoundFieldAccess { Receiver: BoundVariableExpression { Variable: var receiver } }
            && receiver == constructor.This && (ModuleBinder.IsZero(assignment.Value) || ((assignment.Type.HasReferences || assignment.Type.IsValueNullable) && IsZeroValue(assignment.Value)));

    /// <summary>A value with references whose every part is zero or null, such as an enum case without data.</summary>
    private static bool IsZeroValue(BoundExpression value) => value switch
    {
        BoundAggregate aggregate => aggregate.Parts.All(p => ModuleBinder.IsZero(p) || IsZeroValue(p)),
        _ => false,
    };

    /// <summary>An assignment of a reference: to an owned local, to a global, or to a field of an object.</summary>
    private int EmitObjectAssignment(BoundAssignment assignment, int? destination)
    {
        int value;
        switch (assignment.Variable)
        {
            case { IsWeak: true }:
            case null when assignment.Target is BoundFieldAccess { Field.IsWeak: true }:
                value = ObjectValue(assignment.Value, borrow: true);
                EmitWeakStore(assignment, value);
                break;
            case LocalSymbol { IsAddressTaken: false } local:
                value = Local(local);
                EmitObjectInto(assignment.Value, value);
                break;
            case GlobalSymbol global when !IsImported(global):
                value = ObjectValue(assignment.Value, borrow: true);
                Instruction(OpCode.StGlobRef, value, wide: global.Offset);
                break;
            case { } variable:
            {
                // A local whose address is taken, a parameter by reference or a global of another module: through the pointer.
                Place place = PlaceOfVariable(variable);
                value = ObjectValue(assignment.Value, borrow: true);
                StoreLeaf(place, new Leaf(0, 0, assignment.Type), value);
                break;
            }

            case null:
            {
                Place place = PlaceOf(assignment.Target, borrow: !MayRelease(assignment.Value))!.Value;
                if (place.Kind == PlaceKind.Registers)
                {
                    // A reference inside a local value, which owns it.
                    value = place.Register;
                    EmitObjectInto(assignment.Value, value);
                    break;
                }

                value = ObjectValue(assignment.Value, borrow: true);
                StoreLeaf(place, new Leaf(0, 0, assignment.Type), value);
                break;
            }
        }

        if (destination is { } target && IsOwned(target))
        {
            if (target != value)
            {
                Instruction(OpCode.RefCopy, target, Kept(value));
            }

            return target;
        }

        return Deliver(value, destination);
    }

    /// <summary>The value under conversions that change nothing, such as from <c>T</c> to <c>T?</c>.</summary>
    private static BoundExpression Unconverted(BoundExpression expression) =>
        expression is BoundConversion { IsExplicit: false } conversion ? Unconverted(conversion.Operand) : expression;

    private static bool IsVariable(BoundExpression expression) => expression switch
    {
        BoundVariableExpression => true,
        BoundConversion conversion => IsVariable(conversion.Operand),
        _ => false,
    };

    /// <summary>
    /// <c>Node(…)</c>: a new object, whose fields are zero, then its constructor with the object as this, unless
    /// the constructor only gives them zeros.
    /// </summary>
    private void EmitConstruction(BoundCall construction, int owned)
    {
        FunctionSymbol constructor = construction.Function;
        Instruction(OpCode.New, owned, wide: TypeIndexOf(constructor.Owner!.Body));
        if (!constructor.IsEmptyConstructor)
        {
            EmitCall(construction, null, raw: true, self: owned);
        }
    }

    /// <summary>
    /// A return of a reference carries a count: a call's result as it is, an owned register's taken, a borrowed
    /// one copied first.
    /// </summary>
    private void EmitReturnObject(BoundExpression value)
    {
        if (IsNull(value))
        {
            int zero = NewVirtual();
            Instruction(OpCode.LoadK32, zero, wide: 0);
            Instruction(OpCode.Ret1, zero);
            return;
        }

        if (value is BoundCall { IsConstruction: false } call)
        {
            Instruction(OpCode.Ret1, EmitCall(call, null, raw: true));
            return;
        }

        int register;
        if (Unconverted(value) is BoundVariableExpression { Variable: LocalSymbol { IsAddressTaken: false } local } && IsOwned(Local(local)))
        {
            register = Local(local);
        }
        else
        {
            // Counted where it is made: a load from a field with its count, a call's result moved.
            register = NewOwned();
            EmitObjectInto(value, register);
        }

        int result = NewVirtual();
        Instruction(OpCode.RefTake, result, register);
        Instruction(OpCode.Ret1, result);
    }

    /// <summary>A reference whose value is dropped: a call's count is released at once.</summary>
    private void EmitDroppedObject(BoundExpression expression)
    {
        if (expression is BoundCall { IsConstruction: false } call)
        {
            Instruction(OpCode.RefRelease, EmitCall(call, null, raw: true));
            return;
        }

        ObjectValue(expression, borrow: true);
    }

    // Comparisons of references: identity, or null.

    private void EmitObjectCompareJump(BoundBinary binary, int label, bool jumpIfTrue)
    {
        bool jumpIfSame = (binary.Operator == BinaryOperator.Equal) == jumpIfTrue;
        bool weak = IsWeak(binary.Left) || IsWeak(binary.Right);
        if (!weak && (IsNull(binary.Right) || IsNull(binary.Left)))
        {
            BoundExpression other = IsNull(binary.Right) ? binary.Left : binary.Right;
            Jump(jumpIfSame ? OpCode.JmpIfNull : OpCode.JmpIfNotNull, label, ObjectValue(other, borrow: true));
            return;
        }

        // A weak read is released before the jump, so that its object is not kept on either path.
        int same = weak ? EmitObjectCompare(binary, null, sameness: true) : EmitObjectEquality(binary);
        Jump(jumpIfSame ? OpCode.JmpIf : OpCode.JmpIfNot, label, same);
    }

    private int EmitObjectCompare(BoundBinary binary, int? destination, bool sameness = false)
    {
        int target = destination ?? NewVirtual();
        int upgraded = _upgraded.Count;
        if (IsNull(binary.Right) || IsNull(binary.Left))
        {
            Instruction(OpCode.IsNull, target, ObjectValue(IsNull(binary.Right) ? binary.Left : binary.Right, borrow: true));
        }
        else
        {
            Instruction(OpCode.Mov, target, EmitObjectEquality(binary));
        }

        // The objects that weak reads counted are not needed once compared.
        for (int i = upgraded; i < _upgraded.Count; i++)
        {
            Instruction(OpCode.RefRelease, _upgraded[i]);
        }

        _upgraded.RemoveRange(upgraded, _upgraded.Count - upgraded);
        if (sameness)
        {
            return target;
        }

        if (binary.Operator == BinaryOperator.NotEqual)
        {
            Instruction(OpCode.NotB, target, target);
        }

        return target;
    }

    /// <summary>Whether two references are the same object; the left one is counted if the right one may release it.</summary>
    private int EmitObjectEquality(BoundBinary binary)
    {
        int left = ObjectValue(binary.Left, borrow: !MayRelease(binary.Right));
        int right = ObjectValue(binary.Right, borrow: true);
        int same = NewVirtual();
        Instruction(OpCode.RefEq, same, left, right);
        return same;
    }

    /// <summary>
    /// The <c>let</c> locals that can borrow: in a function that stores no reference to a field or a global and
    /// calls nothing that does, an object reached from a parameter, a global or another such local keeps its
    /// owner until the function returns. Such a local is loaded without a count, and nothing releases it.
    /// </summary>
    private void FindBorrowedLocals(IReadOnlyList<BoundStatement> statements)
    {
        if (_function is null)
        {
            return;
        }

        if (statements is [BoundLocalDeclaration { Initializer: BoundEnvironment, Local: var environment }, ..])
        {
            // The environment of a lambda: its call keeps it.
            _borrowedLocals.Add(environment);
        }

        if (_function.WritesReferences && !_function.IsClassConstructor)
        {
            FindBorrowedElements(statements);
            return;
        }

        // Most functions have no such local: the search for stores runs only when one does.
        bool any = false;
        for (int i = 0; i < statements.Count && !any; i++)
        {
            any = statements[i] is BoundLocalDeclaration { Local: { IsMutable: false, IsAddressTaken: false, Type.IsReference: true }, Initializer: { } initializer } && IsBorrowedRoot(Unchecked(initializer));
        }

        if (!any)
        {
            return;
        }

        for (int i = 0; i < statements.Count; i++)
        {
            if (StatementStores(statements[i]))
            {
                return;
            }
        }

        foreach (BoundStatement statement in statements)
        {
            if (statement is BoundLocalDeclaration { Local: { IsMutable: false, IsAddressTaken: false, Type.IsReference: true } local, Initializer: { } initializer } && IsBorrowedRoot(Unchecked(initializer)))
            {
                _borrowedLocals.Add(local);
            }
        }
    }

    /// <summary>
    /// In a function that stores references: the variables of <c>for</c> loops over arrays whose bodies store none.
    /// The array cannot change while the loop walks it, since a <c>let</c> or a parameter holds it, and nothing
    /// in the body can replace the element, so it keeps the object for the whole run of the body.
    /// </summary>
    private void FindBorrowedElements(IReadOnlyList<BoundStatement> statements)
    {
        for (int i = 0; i < statements.Count; i++)
        {
            if (statements[i] is not BoundLocalDeclaration
                {
                    Local: { IsElementOfFor: true, IsAddressTaken: false, Type.IsReference: true } local,
                    Initializer: BoundElementAccess { Array: BoundVariableExpression { Variable: var array }, Index: BoundVariableExpression { Variable: LocalSymbol index } },
                }
                || array is not (ParameterSymbol { IsByReference: false } or LocalSymbol { IsMutable: false }) || array.IsWeak)
            {
                continue;
            }

            // The body: up to the increment of the index, which only the loop writes.
            bool stores = false;
            int end = i + 1;
            for (; end < statements.Count; end++)
            {
                if (statements[end] is BoundExpressionStatement { Expression: BoundAssignment { Variable: var written } } && written == index)
                {
                    break;
                }

                if (StatementStores(statements[end]))
                {
                    stores = true;
                    break;
                }
            }

            if (!stores && end < statements.Count)
            {
                _borrowedLocals.Add(local);
            }
        }
    }

    /// <summary>
    /// A load from a field or an element of an object that keeps its owner, or from a global; or an array that
    /// a parameter or another such local already holds, as the one that a <c>for</c> walks.
    /// </summary>
    private bool IsBorrowedRoot(BoundExpression value) => value switch
    {
        BoundVariableExpression { Variable: GlobalSymbol { IsWeak: false } } => true,
        BoundFieldAccess { Field.IsWeak: false, Receiver: var receiver } when receiver.Type.IsReference => IsOwnerKept(Unchecked(receiver)),
        BoundElementAccess element => IsOwnerKept(Unchecked(element.Array)),
        BoundVariableExpression { Variable: ParameterSymbol { IsByReference: false } or LocalSymbol } when value.Type.IsArray => IsOwnerKept(value),
        _ => false,
    };

    private bool IsOwnerKept(BoundExpression receiver) => receiver switch
    {
        BoundEnvironment => true,
        BoundVariableExpression { Variable: ParameterSymbol or GlobalSymbol { IsWeak: false } } => true,
        BoundVariableExpression { Variable: LocalSymbol local } => _borrowedLocals.Contains(local),
        _ => IsBorrowedRoot(receiver),
    };

    /// <summary>The value under conversions, checked or not, which keep the same register.</summary>
    private static BoundExpression Unchecked(BoundExpression expression) =>
        expression is BoundConversion conversion && conversion.Operand.Type.IsReference ? Unchecked(conversion.Operand) : expression;

    private bool StatementStores(BoundStatement statement) => statement switch
    {
        BoundExpressionStatement s => Stores(s.Expression),
        BoundLocalDeclaration { Initializer: { } initializer } => Stores(initializer),
        BoundReturn { Value: { } value } => Stores(value),
        BoundConditionalGoto g => Stores(g.Condition),
        BoundSwitch t => Stores(t.Index),
        BoundStatementStart or BoundLabelStatement or BoundGoto or BoundUnreachable or BoundLocalDeclaration or BoundReturn or BoundKeepAlive => false,
        _ => true,
    };

    /// <summary>Whether the expression stores a reference to a field or a global, or calls what may.</summary>
    private bool Stores(BoundExpression expression) => expression switch
    {
        BoundLiteral or BoundStringLiteral or BoundVariableExpression or BoundErrorExpression or BoundNextChar or BoundFunctionPointer or BoundEnvironment => false,
        BoundUnary unary => Stores(unary.Operand),
        BoundTypeTest test => Stores(test.Operand),
        BoundBinary binary => Stores(binary.Left) || Stores(binary.Right),
        BoundConversion conversion => Stores(conversion.Operand),
        BoundFieldAccess access => Stores(access.Receiver),
        BoundElementAccess element => Stores(element.Array) || Stores(element.Index),
        BoundArrayLength length => Stores(length.Array),
        BoundCheckedIndex check => Stores(check.Index) || Stores(check.Count),
        BoundNewArray array => Stores(array.Length),
        BoundAggregate aggregate => StoresAny(aggregate.Parts),
        BoundAssignment assignment => (assignment.Type.HasReferences && !IsOwnStorage(assignment, null)) || Stores(assignment.Value)
            || (assignment.Variable is null && Stores(assignment.Target)),
        BoundCall call => (call.IsConstruction ? !call.Function.IsEmptyConstructor && Writes(call.Function) : Writes(call.Function))
            || StoresBack(call, null) || (call.Receiver is { } receiver && Stores(receiver)) || StoresAny(call.Arguments),
        BoundReference reference => (reference.Place is { } place && Stores(place)) || (reference.Value is { } value && Stores(value)),
        BoundSequence sequence => StoresAny(sequence.SideEffects) || Stores(sequence.Value),
        BoundDeconstruction deconstruction => Stores(deconstruction.Value) || TargetsStore(deconstruction.Target, deconstruction.Value.Type, null),
        _ => true,
    };

    /// <summary>A method that changes a value with references, called on a place outside the function's own storage.</summary>
    internal static bool StoresBack(BoundCall call, FunctionSymbol? function) =>
        call.Function.ChangesThis && call.Receiver is { Type.HasReferences: true } receiver && !IsOwnPlace(receiver, function);

    /// <summary>Whether a deconstruction stores a reference outside the function's own storage.</summary>
    internal static bool TargetsStore(BoundTupleTarget target, TypeSymbol type, FunctionSymbol? function)
    {
        IReadOnlyList<Member> members = type.Members;
        for (int i = 0; i < target.Elements.Count; i++)
        {
            TypeSymbol part = members[i].Type;
            bool stores = target.Elements[i] switch
            {
                BoundTupleTarget nested => TargetsStore(nested, part, function),
                { } element => part.HasReferences && !IsOwnPlace(element, function),
                _ => false,
            };
            if (stores)
            {
                return true;
            }
        }

        return false;
    }

    // Whether code may release an object.

    /// <summary>
    /// Whether evaluating the expression may release an object that a borrowed reference points to: it stores a
    /// reference, or calls a function that may. True when unsure.
    /// </summary>
    private bool MayRelease(BoundExpression expression) => expression switch
    {
        BoundLiteral or BoundStringLiteral or BoundVariableExpression or BoundErrorExpression or BoundNextChar or BoundFunctionPointer or BoundEnvironment => false,
        BoundUnary unary => MayRelease(unary.Operand),
        BoundTypeTest test => MayRelease(test.Operand),
        BoundBinary binary => MayRelease(binary.Left) || MayRelease(binary.Right),
        BoundConversion conversion => MayRelease(conversion.Operand),
        BoundFieldAccess access => MayRelease(access.Receiver),
        BoundElementAccess element => MayRelease(element.Array) || MayRelease(element.Index),
        BoundArrayLength length => MayRelease(length.Array),
        BoundCheckedIndex check => MayRelease(check.Index) || MayRelease(check.Count),
        BoundNewArray array => MayRelease(array.Length),
        BoundAggregate aggregate => MayReleaseAny(aggregate.Parts),
        BoundAssignment assignment => assignment.Type.HasReferences || MayRelease(assignment.Value) || (assignment.Variable is null && MayRelease(assignment.Target)),
        BoundCall call => (call.IsConstruction ? !call.Function.IsEmptyConstructor && Writes(call.Function) : Writes(call.Function))
            || (call.Function.ChangesThis && call.Receiver is { Type.HasReferences: true }) || (call.Receiver is { } receiver && MayRelease(receiver)) || MayReleaseAny(call.Arguments),
        BoundReference reference => (reference.Place is { } place && MayRelease(place)) || (reference.Value is { } value && MayRelease(value)),
        BoundSequence sequence => MayReleaseAny(sequence.SideEffects) || MayRelease(sequence.Value),
        _ => true,
    };

    private bool MayReleaseAny(IReadOnlyList<BoundExpression> expressions)
    {
        for (int i = 0; i < expressions.Count; i++)
        {
            if (MayRelease(expressions[i]))
            {
                return true;
            }
        }

        return false;
    }

    private bool StoresAny(IReadOnlyList<BoundExpression> expressions)
    {
        for (int i = 0; i < expressions.Count; i++)
        {
            if (Stores(expressions[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a call may release what its arguments borrow, from argument <paramref name="from"/> on.</summary>
    private bool MayReleaseFrom(BoundCall call, int from)
    {
        IReadOnlyList<BoundExpression> arguments = call.Arguments;
        for (int i = from; i < arguments.Count; i++)
        {
            if (MayRelease(arguments[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the arguments from <paramref name="from"/> on assign the variable.</summary>
    private static bool AssignsFrom(BoundCall call, int from, VariableSymbol variable)
    {
        IReadOnlyList<BoundExpression> arguments = call.Arguments;
        for (int i = from; i < arguments.Count; i++)
        {
            if (Assigns(arguments[i], variable))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Assigns(BoundExpression expression, VariableSymbol variable) => expression switch
    {
        BoundNextChar next => next.Position == variable,
        BoundLiteral or BoundStringLiteral or BoundVariableExpression or BoundErrorExpression or BoundFunctionPointer or BoundEnvironment => false,
        BoundAssignment assignment => assignment.Variable == variable || Assigns(assignment.Value, variable),
        BoundUnary unary => Assigns(unary.Operand, variable),
        BoundTypeTest test => Assigns(test.Operand, variable),
        BoundBinary binary => Assigns(binary.Left, variable) || Assigns(binary.Right, variable),
        BoundConversion conversion => Assigns(conversion.Operand, variable),
        BoundFieldAccess access => Assigns(access.Receiver, variable),
        BoundElementAccess element => Assigns(element.Array, variable) || Assigns(element.Index, variable),
        BoundArrayLength length => Assigns(length.Array, variable),
        BoundCheckedIndex check => Assigns(check.Index, variable) || Assigns(check.Count, variable),
        BoundNewArray array => Assigns(array.Length, variable),
        BoundAggregate aggregate => aggregate.Parts.Any(p => Assigns(p, variable)),
        BoundCall call => (call.Receiver is { } receiver && Assigns(receiver, variable)) || call.Arguments.Any(a => Assigns(a, variable)),
        BoundSequence sequence => sequence.SideEffects.Any(e => Assigns(e, variable)) || Assigns(sequence.Value, variable),
        _ => true,
    };

    /// <summary>
    /// A reference argument in the window, borrowed when nothing after it can release its object before the call
    /// ends: no later argument, and not the function called. A local that a later argument assigns is copied.
    /// </summary>
    private void EmitObjectArgument(BoundCall call, BoundExpression argument, int index, int window)
    {
        bool released = Writes(call.Function) || MayReleaseFrom(call, index);
        if (argument is BoundVariableExpression { Variable: LocalSymbol { IsWeak: false, IsAddressTaken: false } local } && AssignsFrom(call, index, local))
        {
            int copy = NewOwned();
            Instruction(OpCode.RefCopy, copy, Kept(Local(local)));
            Deliver(copy, window);
            return;
        }

        ObjectValue(argument, borrow: !released, window);
    }
}

/// <summary>
/// Which functions may store a reference to a field or a global, directly or through the functions they call:
/// a borrowed reference passed to one of them could lose its object during the call.
/// </summary>
internal static class ReferenceWrites
{
    /// <param name="module">
    /// The module of the functions. Those of others write, whatever they do now: their code can change without this
    /// module being compiled again. So does a call that a class of another module may answer.
    /// </param>
    public static void Compute(IReadOnlyList<Lowering.LoweredFunction> functions, ModuleSymbol module)
    {
        var calls = new Dictionary<FunctionSymbol, List<(FunctionSymbol Callee, bool Virtual)>>();

        // The methods called through a vtable or an interface: such a call writes when what it may run does.
        var dispatch = new Dictionary<FunctionSymbol, bool>();
        foreach (Lowering.LoweredFunction lowered in functions)
        {
            FunctionSymbol function = lowered.Function!;
            var callees = new List<(FunctionSymbol Callee, bool Virtual)>();
            // While a co fn waits, anything can run.
            bool writes = function.IsCoroutine;
            foreach (BoundStatement statement in lowered.Statements)
            {
                BoundExpression? expression = statement switch
                {
                    BoundExpressionStatement s => s.Expression,
                    BoundLocalDeclaration d => d.Initializer,
                    BoundReturn r => r.Value,
                    BoundConditionalGoto g => g.Condition,
                    BoundSwitch t => t.Index,
                    BoundYield y => y.Value,
                    _ => null,
                };
                if (expression is not null)
                {
                    writes |= Visit(expression, function, callees, module);
                }
            }

            function.WritesReferences = writes;
            calls[function] = callees;
            foreach ((FunctionSymbol callee, _) in callees)
            {
                if (callee.Dispatched is not null)
                {
                    // Also when called directly: the emitter asks the method called, whichever way.
                    AddDispatch(callee, dispatch, module);
                }
            }
        }

        if (module.HasOthers)
        {
            foreach ((FunctionSymbol callee, _) in calls.Values.SelectMany(c => c))
            {
                callee.WritesReferences |= IsOfOther(callee) || (callee is { IsVirtual: true, IsSealed: false, Owner: { IsSealed: false, IsPrivate: false } });
            }

            foreach (FunctionSymbol target in dispatch.Keys.SelectMany(m => m.Dispatched!).Select(module.Own))
            {
                target.WritesReferences |= IsOfOther(target);
            }
        }

        bool IsOfOther(FunctionSymbol function) => function.Code.Module is { } home && home != module;

        // To the fixed point: a function that calls one that writes, writes. Each call and each override is
        // looked at once per round, so a method with many overrides called from many places stays linear.
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach ((FunctionSymbol method, bool known) in dispatch)
            {
                if (!known && DispatchWrites(method, dispatch, module))
                {
                    dispatch[method] = true;
                    changed = true;
                }
            }

            foreach ((FunctionSymbol function, List<(FunctionSymbol Callee, bool Virtual)> callees) in calls)
            {
                if (function.WritesReferences)
                {
                    continue;
                }

                foreach ((FunctionSymbol callee, bool isVirtual) in callees)
                {
                    if (callee.WritesReferences || (isVirtual && dispatch[callee]))
                    {
                        function.WritesReferences = true;
                        changed = true;
                        break;
                    }
                }
            }
        }

        // A virtual or interface method writes when what it may dispatch to does: the emitter asks the method called.
        foreach ((FunctionSymbol method, bool writes) in dispatch)
        {
            method.WritesReferences |= writes;
        }
    }

    /// <summary>The method and, through their overrides and implementations, every method a call of it may run.</summary>
    private static void AddDispatch(FunctionSymbol method, Dictionary<FunctionSymbol, bool> dispatch, ModuleSymbol module)
    {
        if (!dispatch.TryAdd(method, false))
        {
            return;
        }

        foreach (FunctionSymbol target in method.Dispatched!.Select(module.Own))
        {
            if (target.Dispatched is not null)
            {
                AddDispatch(target, dispatch, module);
            }
        }
    }

    /// <summary>Whether a call of the method may run one that writes, as far as this round knows.</summary>
    private static bool DispatchWrites(FunctionSymbol method, Dictionary<FunctionSymbol, bool> dispatch, ModuleSymbol module)
    {
        foreach (FunctionSymbol target in method.Dispatched!.Select(module.Own))
        {
            if (target.WritesReferences || (target.Dispatched is not null && dispatch[target]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the expression stores a reference itself; adds the functions it calls.</summary>
    private static bool Visit(BoundExpression expression, FunctionSymbol function, List<(FunctionSymbol Callee, bool Virtual)> callees, ModuleSymbol module)
    {
        switch (expression)
        {
            case BoundAssignment assignment:
            {
                bool writes = assignment.Type.HasReferences && !FunctionEmitter.IsOwnStorage(assignment, function) && !IsOwnField(assignment.Target, function);
                if (assignment.Variable is null)
                {
                    writes |= Visit(assignment.Target, function, callees, module);
                }

                return Visit(assignment.Value, function, callees, module) | writes;
            }

            case BoundCall call:
            {
                if (!(call.IsConstruction && call.Function.IsEmptyConstructor))
                {
                    // A virtual call may run any override, and an interface call any implementation.
                    callees.Add((module.Own(call.Function), call is not BoundDirectCall && call.Function.Dispatched is not null));
                }

                bool writes = FunctionEmitter.StoresBack(call, function) | (call.Receiver is { } receiver && Visit(receiver, function, callees, module));
                foreach (BoundExpression argument in call.Arguments)
                {
                    writes |= Visit(argument, function, callees, module);
                }

                return writes;
            }

            case BoundUnary unary:
                return Visit(unary.Operand, function, callees, module);
            case BoundTypeTest test:
                return Visit(test.Operand, function, callees, module);
            case BoundBinary binary:
                return Visit(binary.Left, function, callees, module) | Visit(binary.Right, function, callees, module);
            case BoundConversion conversion:
                return Visit(conversion.Operand, function, callees, module);
            case BoundFieldAccess access:
                return Visit(access.Receiver, function, callees, module);
            case BoundElementAccess element:
                return Visit(element.Array, function, callees, module) | Visit(element.Index, function, callees, module);
            case BoundArrayLength length:
                return Visit(length.Array, function, callees, module);
            case BoundCheckedIndex check:
                return Visit(check.Index, function, callees, module) | Visit(check.Count, function, callees, module);
            case BoundNewArray array:
                return Visit(array.Length, function, callees, module);
            case BoundSequence sequence:
            {
                bool writes = Visit(sequence.Value, function, callees, module);
                foreach (BoundExpression effect in sequence.SideEffects)
                {
                    writes |= Visit(effect, function, callees, module);
                }

                return writes;
            }

            case BoundAggregate aggregate:
            {
                bool writes = false;
                foreach (BoundExpression part in aggregate.Parts)
                {
                    writes |= Visit(part, function, callees, module);
                }

                return writes;
            }

            case BoundStart start:
            {
                // It only creates the coroutine: the call runs later.
                bool writes = start.Call.Receiver is { } started && Visit(started, function, callees, module);
                foreach (BoundExpression argument in start.Call.Arguments)
                {
                    writes |= Visit(argument, function, callees, module);
                }

                return writes;
            }

            case BoundResume resume:
                Visit(resume.Generator, function, callees, module);
                return true;
            case BoundDeconstruction deconstruction:
                return Visit(deconstruction.Value, function, callees, module) | FunctionEmitter.TargetsStore(deconstruction.Target, deconstruction.Value.Type, function);
            case BoundReference reference:
                return (reference.Place is { } place && Visit(place, function, callees, module)) | (reference.Value is { } value && Visit(value, function, callees, module));
            default:
                return false;
        }
    }

    /// <summary>
    /// A field of the object a class constructor builds: what it held, the object itself counted, so releasing
    /// it frees nothing that a caller borrows.
    /// </summary>
    private static bool IsOwnField(BoundExpression target, FunctionSymbol function) =>
        function.IsClassConstructor && target is BoundFieldAccess { Receiver: BoundVariableExpression { Variable: var receiver } } && receiver == function.This;
}
