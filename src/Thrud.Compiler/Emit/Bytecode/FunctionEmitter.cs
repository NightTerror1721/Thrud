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
internal readonly struct FunctionCode(List<Ir> code, int virtuals, int window, int labels)
{
    public List<Ir> Code { get; } = code;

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
internal sealed class FunctionEmitter
{
    private readonly List<Ir> _code = [];
    private readonly Dictionary<LocalSymbol, int> _locals = [];
    private readonly Dictionary<LabelSymbol, int> _labels = [];
    private readonly SourceText _source;
    private int _virtuals;
    private int _labelCount;
    private int _window;

    /// <summary>The first register of the window that a call made now may use; the ones below hold arguments.</summary>
    private int _windowBase;

    /// <summary>An emitter for the functions of one file. Its buffers are reused from one function to the next.</summary>
    public FunctionEmitter(SourceText source) => _source = source;

    /// <summary>The message operand of a Panic that marks an end the code never reaches; the module gives it its string.</summary>
    public const long UnreachableMessage = -1;

    public static FunctionCode Emit(LoweredFunction function, SourceText source) => new FunctionEmitter(source).Emit(function);

    /// <summary>Emits one function; the result is valid until the next call.</summary>
    public FunctionCode Emit(LoweredFunction function)
    {
        _code.Clear();
        _locals.Clear();
        _labels.Clear();
        _virtuals = 0;
        _labelCount = 0;
        _window = 0;
        _windowBase = 0;
        FunctionEmitter emitter = this;
        foreach (BoundStatement statement in function.Statements)
        {
            emitter.EmitStatement(statement);
        }

        // A function with a result whose end cannot be reached may still have code that seems to fall through it.
        if (emitter._code.Count == 0 || emitter.MayFallThrough())
        {
            emitter.Instruction(OpCode.Panic, 0, 0, 0, UnreachableMessage);
        }

        return new FunctionCode(emitter._code, emitter._virtuals, emitter._window, emitter._labelCount);
    }

    private bool MayFallThrough()
    {
        for (int i = _code.Count - 1; i >= 0; i--)
        {
            Ir ir = _code[i];
            switch (ir.Kind)
            {
                case IrKind.Line:
                    continue;
                case IrKind.Label:
                    return true;
                case IrKind.Jump:
                    return ir.Op != OpCode.Jmp;
                default:
                    return !Registers.EndsBlock(ir.Op);
            }
        }

        return true;
    }

    // IR building.

    private int NewVirtual() => Registers.VirtualBase + _virtuals++;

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
            register = NewVirtual();
            _locals.Add(local, register);
        }

        return register;
    }

    private void Move(int destination, int source)
    {
        if (destination != source)
        {
            Instruction(OpCode.Mov, destination, source);
        }
    }

    // Statements.

    private void EmitStatement(BoundStatement statement)
    {
        switch (statement)
        {
            case BoundStatementStart start:
                _code.Add(new Ir { Kind = IrKind.Line, A = _source.GetLinePosition(start.Syntax.Span.Start).Line });
                break;
            case BoundLocalDeclaration declaration:
                if (declaration.Initializer is { } initializer)
                {
                    EmitExpression(initializer, Local(declaration.Local));
                }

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
            case BoundReturn { Value: { } value }:
                Instruction(OpCode.Ret1, EmitExpression(value, null));
                break;
            case BoundReturn:
                Instruction(OpCode.Ret0);
                break;
            default:
                throw new InvalidOperationException($"Cannot emit {statement.GetType().Name}.");
        }
    }

    // Expressions.

    /// <summary>
    /// Emits an expression and returns the register that holds its value. With <paramref name="destination"/>,
    /// the value ends there; the last instruction writes it directly when it can.
    /// </summary>
    private int EmitExpression(BoundExpression expression, int? destination)
    {
        if (expression.Constant is { } constant && expression is not (BoundAssignment or BoundCall or BoundSequence))
        {
            int target = destination ?? NewVirtual();
            LoadConstant(target, constant);
            return target;
        }

        switch (expression)
        {
            case BoundVariableExpression variable:
                return EmitRead(variable.Variable, destination);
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
            case BoundCall call:
                return EmitCall(call, destination);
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

    private int EmitRead(VariableSymbol variable, int? destination)
    {
        int source;
        switch (variable)
        {
            case ParameterSymbol parameter:
                source = parameter.Ordinal;
                break;
            case LocalSymbol local:
                source = Local(local);
                break;
            case GlobalSymbol global:
                int target = destination ?? NewVirtual();
                Instruction(LoadGlobal(global.Type), target, wide: global.Offset);
                return target;
            default:
                throw new InvalidOperationException();
        }

        if (destination is { } d)
        {
            Move(d, source);
            return d;
        }

        return source;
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
        switch (assignment.Variable)
        {
            case LocalSymbol local:
                int register = Local(local);
                EmitExpression(assignment.Value, register);
                if (destination is { } d)
                {
                    Move(d, register);
                    return d;
                }

                return register;
            case GlobalSymbol global:
                int value = EmitExpression(assignment.Value, destination);
                Instruction(StoreGlobal(global.Type), value, wide: global.Offset);
                return value;
            default:
                throw new InvalidOperationException("Parameters are never assigned.");
        }
    }

    private int EmitUnary(BoundUnary unary, int? destination)
    {
        TypeSymbol type = unary.Type;
        int operand = EmitExpression(unary.Operand, null);
        int target = destination ?? NewVirtual();
        switch (unary.Operator)
        {
            case UnaryOperator.LogicalNot:
                Instruction(OpCode.NotB, target, operand);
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

    private static bool ContainsCall(BoundExpression expression) => expression switch
    {
        BoundCall => true,
        BoundUnary unary => ContainsCall(unary.Operand),
        BoundBinary binary => ContainsCall(binary.Left) || ContainsCall(binary.Right),
        BoundConversion conversion => ContainsCall(conversion.Operand),
        BoundAssignment assignment => ContainsCall(assignment.Value),
        BoundSequence sequence => sequence.SideEffects.Any(ContainsCall) || ContainsCall(sequence.Value),
        _ => false,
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
        TypeSymbol type = binary.Left.Type;
        BoundExpression left = binary.Left, right = binary.Right;
        BinaryOperator op = binary.Operator;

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
        TypeSymbol from = conversion.Operand.Type, to = conversion.Type;
        if (from == TypeSymbol.Char)
        {
            from = TypeSymbol.U32;
        }

        int source = EmitExpression(conversion.Operand, null);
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
    /// Each argument is computed straight into its register of the window. A call inside argument i uses the
    /// window from i on, so the arguments before it stay in place.
    /// </summary>
    private int EmitCall(BoundCall call, int? destination)
    {
        int start = _windowBase;
        IReadOnlyList<BoundExpression> arguments = call.Arguments;
        for (int i = 0; i < arguments.Count; i++)
        {
            _windowBase = start + i;
            EmitExpression(arguments[i], Registers.Window(start + i));
        }

        _windowBase = start;
        int size = Math.Max(arguments.Count, call.Function.ReturnType.IsVoid ? 0 : 1);
        _window = Math.Max(_window, start + Math.Max(size, 1));
        Instruction(OpCode.Call, Registers.Window(start), wide: call.Function.Index);
        int result = Registers.Window(start);
        if (destination is { } d && !call.Function.ReturnType.IsVoid)
        {
            Move(d, result);
            return d;
        }

        return result;
    }
}
