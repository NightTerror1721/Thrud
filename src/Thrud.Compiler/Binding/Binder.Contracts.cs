using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>Structs and enums as values of the interfaces they implement: reached through one, boxed and unboxed.</summary>
internal sealed partial class Binder
{
    /// <summary>The struct that <c>using</c> closes at the end, whose <c>close()</c> can change it.</summary>
    private LocalSymbol? _closing;

    /// <summary>In the copy of a default method for a struct or an enum: the interface that declares it.</summary>
    private StructSymbol? Contract => RootFunction?.Default?.Owner;

    /// <summary>
    /// The struct or the enum that an expression reaches through an interface, as generic code does with a <c>T</c>:
    /// its members are called on the value itself. Null for any other receiver.
    /// </summary>
    private static BoundExpression? ValueBehind(BoundExpression? receiver) =>
        receiver is BoundConversion { Type.Class.IsInterface: true, Operand: { Type.Struct: not null } value } ? value : null;

    /// <summary>
    /// <c>this</c> in the copy of a default method: the value seen through the interface when a member of it is
    /// used, and otherwise a box with a copy, since there its type is the interface.
    /// </summary>
    private BoundExpression ThisThrough(StructSymbol contract, SyntaxNode syntax, VariableSymbol self, bool isReceiver)
    {
        BoundExpression value = _enclosing is null ? new BoundVariableExpression(syntax, self) : CaptureRead(syntax, self);
        return value.Type.IsError ? value
            : isReceiver ? new BoundConversion(syntax, value, contract.Type, isExplicit: false, null)
            : Convert(value, contract.Type, syntax, isExplicit: false);
    }

    /// <summary>
    /// Whether an object can change through this reference to it: through any but the <c>this</c> of a
    /// <c>readonly fn</c>. If not, reports it.
    /// </summary>
    private bool CanChangeThis(BoundExpression receiver, SyntaxNode at, string action)
    {
        if (RootFunction is not { IsReadonly: true, Owner.IsClass: true } function)
        {
            return true;
        }

        while (receiver is BoundConversion conversion)
        {
            receiver = conversion.Operand;
        }

        VariableSymbol? read = receiver switch
        {
            BoundVariableExpression variable => variable.Variable,
            BoundCapture capture => capture.Lambda.Closure!.Slots[capture.Slot].Variable,
            _ => null,
        };
        if (read is null || read != function.This)
        {
            return true;
        }

        Error(Codes.ChangeReadonlyValue, at, action);
        return false;
    }

    /// <summary>A copy of a struct or an enum in a new object, as an interface it implements; null for a null one.</summary>
    private BoundExpression Boxed(BoundExpression value, TypeSymbol type, SyntaxNode syntax)
    {
        StructSymbol structure = value.Type.NonNull.Struct!;
        NeedsActual(structure);
        StructSymbol box = _owner.UseBox(structure, syntax);
        if (value.Type.IsNullable)
        {
            (BoundExpression read, BoundExpression? store) = Once(value);
            MarkValueBranches();
            var boxed = new BoundConditional(syntax, NotNull(syntax, read), InBox(Narrow(read)), new BoundLiteral(syntax, new ConstantValue(type, 0)), type);
            return store is null ? boxed : new BoundSequence(syntax, [store], boxed);
        }

        return InBox(value);

        BoundExpression InBox(BoundExpression content)
        {
            var made = new LocalSymbol("<box>", Source, syntax.Span, box.Type, isMutable: false);
            var read = new BoundVariableExpression(syntax, made);
            return new BoundSequence(
                syntax,
                [
                    new BoundAssignment(syntax, made, new BoundCall(syntax, box.ListConstructor!, [], []), isInitialization: true),
                    new BoundAssignment(syntax, Unboxed(syntax, read), content),
                ],
                new BoundConversion(syntax, read, type, isExplicit: false, null));
        }
    }

    /// <summary>What a box holds.</summary>
    internal static BoundFieldAccess Unboxed(SyntaxNode syntax, BoundExpression box)
    {
        FieldSymbol value = box.Type.Class!.Fields[0];
        return new BoundFieldAccess(syntax, box, value.Member, value, value.Name);
    }

    /// <summary><c>x as Barrel</c> and <c>x as! Barrel</c>: a copy of what the box holds, when it holds one.</summary>
    private BoundExpression Unbox(SyntaxNode syntax, BoundExpression value, TypeSymbol box, bool traps)
    {
        TypeSymbol content = box.Class!.Boxed!.Type;
        if (traps && !value.Type.IsNullable)
        {
            return Unboxed(syntax, new BoundConversion(syntax, value, box, isExplicit: true, null, TypeCheck.Trap));
        }

        (BoundExpression read, BoundExpression? store) = Once(value);
        BoundExpression test = traps ? NotNull(syntax, read) : new BoundTypeTest(syntax, read, box);
        var known = new BoundConversion(syntax, Narrow(read), box, isExplicit: traps, null, traps ? TypeCheck.Trap : TypeCheck.None);
        MarkValueBranches();
        var result = new BoundConditional(syntax, test, Convert(Unboxed(syntax, known), content.Nullable, syntax, isExplicit: false), new BoundLiteral(syntax, new ConstantValue(content.Nullable, 0)), content.Nullable);
        return store is null ? result : new BoundSequence(syntax, [store], result);
    }
}
