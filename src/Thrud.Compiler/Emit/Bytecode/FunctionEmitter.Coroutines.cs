using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>Coroutines: <c>CoCreate</c>, <c>CoResume</c> and <c>Yield</c>.</summary>
internal sealed partial class FunctionEmitter
{
    /// <summary>The registers before the arguments of a coroutine: its function, and an environment, which is null.</summary>
    private const int CoroutineHeader = 2;

    /// <summary><c>start f(x)</c>: the arguments as for a call, after the function, and the new object in an owned register.</summary>
    private void EmitStart(BoundStart start, int owned) => EmitCall(start.Call, null, creates: owned);

    /// <summary>
    /// Runs a generator until its next value. In the window: whether it has ended, then the value. The generator is
    /// counted meanwhile, since what it runs may drop whatever else holds it.
    /// </summary>
    private int EmitResume(BoundResume resume)
    {
        int generator = ObjectValue(resume.Generator, borrow: false);
        _window = Math.Max(_window, _windowBase + 1 + resume.Generator.Type.GeneratorElement!.Slots);
        Instruction(OpCode.CoResume, Registers.Window(_windowBase), generator, 0);
        return Registers.Window(_windowBase);
    }

    /// <summary>
    /// The value that the resume just before left in the window, or a copy of the one at an address, with a register for
    /// each part, into its local.
    /// </summary>
    private void EmitYielded(LocalSymbol local, BoundExpression? address)
    {
        TypeSymbol type = local.Type;
        int source = Registers.Window(1);
        int pointer = address is null ? -1 : EmitExpression(address, null);
        if (!local.IsAddressTaken)
        {
            Take(Local(local));
        }
        else if (type.HasReferences || pointer >= 0)
        {
            int taken = type.IsReference ? NewOwned() : NewValue(type);
            Take(taken);
            Store(PlaceOfVariable(local), type, taken);
        }
        else
        {
            Store(PlaceOfVariable(local), type, source);
        }

        void Take(int target)
        {
            foreach (Leaf leaf in type.Leaves)
            {
                if (pointer >= 0)
                {
                    Instruction(leaf.Type.IsReference ? OpCode.LdIndRef : LoadIndirect(leaf.Type), target + leaf.Slot, pointer, leaf.Slot * sizeof(ulong));
                }
                else
                {
                    Instruction(leaf.Type.IsReference ? OpCode.RefMove : OpCode.Mov, target + leaf.Slot, source + leaf.Slot);
                }
            }
        }
    }

    /// <summary>
    /// <c>yield e</c>: the value in the window, with a count for each of its references, which goes with it. A copy,
    /// since a local it comes from is still there afterwards.
    /// </summary>
    private void EmitYield(BoundYield statement)
    {
        int window = Registers.Window(0);
        if (statement.Value is null)
        {
            _window = Math.Max(_window, 1);
            Instruction(OpCode.Yield, window, 0, 0);
            return;
        }

        TypeSymbol type = statement.Value.Type;
        if (type.IsReference)
        {
            int counted = NewOwned();
            EmitObjectInto(statement.Value, counted);
            Instruction(OpCode.RefTake, window, counted);
        }
        else if (type.HasReferences)
        {
            int counted = NewValue(type);
            EmitExpression(statement.Value, counted);
            TakeInto(window, counted, type);
        }
        else
        {
            EmitExpression(statement.Value, window);
        }

        // Which values are references, for the case that it cannot suspend and has to release them.
        int references = 0;
        foreach (Leaf leaf in type.Leaves)
        {
            references |= leaf.Type.IsReference ? 1 << leaf.Slot : 0;
        }

        _window = Math.Max(_window, Math.Max(type.Slots, 1));
        Instruction(OpCode.Yield, window, type.Slots, references);
    }
}
