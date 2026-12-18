using System.Buffers;
using System.Buffers.Binary;
using Thrud.Compiler.Binding;
using Thrud.Compiler.Lowering;
using Thrud.Compiler.Symbols;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>Writes a bound and lowered module as a module file, through the <see cref="ModuleBuilder"/> of the runtime.</summary>
internal static class ModuleEmitter
{
    public static byte[] Emit(BoundModule bound, IReadOnlyList<LoweredFunction> functions, LoweredFunction? initializer)
    {
        ModuleSymbol module = bound.Module;
        var builder = new ModuleBuilder(module.Name) { SourceName = module.Tree.Source.Path };
        foreach (GlobalSymbol global in module.Globals)
        {
            byte[] initial = global.Initializer?.Constant is { } value ? Bytes(value, global.Type.Size) : [];
            global.Offset = builder.DefineGlobal(global.Name, global.Type.FieldKind, -1, global.IsPublic, initial);
        }

        var emitter = new FunctionEmitter(module.Tree.Source);
        foreach (LoweredFunction function in functions)
        {
            FunctionSymbol symbol = function.Function!;
            FunctionCode code = emitter.Emit(function);
            Assemble(builder, symbol.ExportName, SignatureOf(symbol), symbol.IsPublic ? FunctionFlags.Public : FunctionFlags.None, code);
        }

        if (initializer is not null)
        {
            FunctionCode code = emitter.Emit(initializer);
            builder.Initializer = module.Functions.Count;
            Assemble(builder, "<init>", Signature.Parse("() -> ()"), FunctionFlags.None, code);
        }

        return builder.Build();
    }

    private const string UnreachableText = "The end of the function was reached.";

    private static byte[] Bytes(ConstantValue value, int size)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value.Bits);
        return bytes[..size];
    }

    private static Signature SignatureOf(FunctionSymbol function)
    {
        string parameters = string.Join(", ", function.Parameters.Select(p => p.Type.SignatureName));
        string results = function.ReturnType.IsVoid ? "" : function.ReturnType.SignatureName;
        return Signature.Parse($"({parameters}) -> ({results})");
    }

    private static bool IsCompareJump(OpCode op) => OpCodeInfo.Get(op).Format == InstructionFormat.ABsC;

    private static bool HasImmediate(OpCode op) => op is >= OpCode.JmpEqK32 and <= OpCode.JmpGeSK32;

    private static int SizeOf(Ir ir, bool expanded) => ir.Kind switch
    {
        IrKind.Instruction => OpCodeInfo.Get(ir.Op).HasExtension ? 2 : 1,
        IrKind.Jump when expanded => HasImmediate(ir.Op) ? 3 : 2,
        IrKind.Jump => 1,
        _ => 0,
    };

    /// <summary>
    /// Allocates the registers, lays out the frame and writes the instructions. A fused compare-and-jump whose
    /// target is beyond its 16-bit offset becomes a comparison into a scratch register and a JmpIf.
    /// </summary>
    private static void Assemble(ModuleBuilder builder, string name, Signature signature, FunctionFlags flags, FunctionCode code)
    {
        List<Ir> ir = code.Code;
        (int[] slots, int count) = RegisterAllocator.Allocate(ir, code.Virtuals, code.Labels);

        // Jumps too far for their 16-bit offset, found by repeating the layout; almost always none.
        HashSet<int>? expanded = null;
        int[] positionBuffer = ArrayPool<int>.Shared.Rent(ir.Count + code.Labels);
        Label[] labels = ArrayPool<Label>.Shared.Rent(Math.Max(code.Labels, 1));
        try
        {
            Write(builder, name, signature, flags, code, slots, count, positionBuffer, labels, ref expanded);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(positionBuffer);
            ArrayPool<Label>.Shared.Return(labels);
        }
    }

    private static void Write(
        ModuleBuilder builder, string name, Signature signature, FunctionFlags flags, FunctionCode code, int[] slots, int count,
        int[] positionBuffer, Label[] labels, ref HashSet<int>? expanded)
    {
        List<Ir> ir = code.Code;
        Span<int> positions = positionBuffer.AsSpan(0, ir.Count);
        Span<int> labelPositions = positionBuffer.AsSpan(ir.Count, code.Labels);
        bool changed = true;
        while (changed)
        {
            changed = false;
            int position = 0;
            for (int i = 0; i < ir.Count; i++)
            {
                positions[i] = position;
                if (ir[i].Kind == IrKind.Label)
                {
                    labelPositions[ir[i].Label] = position;
                }

                position += SizeOf(ir[i], expanded?.Contains(i) == true);
            }

            for (int i = 0; i < ir.Count; i++)
            {
                if (ir[i].Kind == IrKind.Jump && IsCompareJump(ir[i].Op) && expanded?.Contains(i) != true)
                {
                    int offset = labelPositions[ir[i].Label] - positions[i];
                    if (offset != (short)offset)
                    {
                        (expanded ??= []).Add(i);
                        changed = true;
                    }
                }
            }
        }

        int scratch = expanded is not null ? 2 : 0;
        int shared = Math.Max(signature.Parameters.Length, signature.Results.Length);
        var frame = new FrameLayout(shared, 0, 0, 0, count + scratch, code.Window);
        int Map(int register) =>
            Registers.IsVirtual(register) ? frame.FirstLocal + slots[register - Registers.VirtualBase]
            : Registers.IsWindow(register) ? frame.FirstWindow + register - Registers.WindowBase
            : register;

        FunctionBuilder function = builder.DefineFunction(name, signature, frame, flags);
        for (int i = 0; i < code.Labels; i++)
        {
            labels[i] = function.DefineLabel();
        }

        int first = frame.FirstLocal + count, second = first + 1;
        for (int i = 0; i < ir.Count; i++)
        {
            Ir instruction = ir[i];
            (Operand a, Operand b, Operand c) = Registers.Operands(instruction.Op);
            int A = Registers.IsRegister(a) ? Map(instruction.A) : instruction.A;
            int B = Registers.IsRegister(b) ? Map(instruction.B) : instruction.B;
            int C = Registers.IsRegister(c) ? Map(instruction.C) : instruction.C;
            switch (instruction.Kind)
            {
                case IrKind.Line:
                    function.SetLine(instruction.A);
                    break;
                case IrKind.Label:
                    function.Mark(labels[instruction.Label]);
                    break;
                case IrKind.Jump when expanded?.Contains(i) == true:
                    WriteExpanded(function, instruction.Op, A, B, labels[instruction.Label], first, second);
                    break;
                case IrKind.Jump:
                    function.EmitJump(instruction.Op, labels[instruction.Label], A, B);
                    break;
                default:
                    switch (OpCodeInfo.Get(instruction.Op).Format)
                    {
                        case InstructionFormat.ABx when instruction.Op == OpCode.Panic && instruction.Wide == FunctionEmitter.UnreachableMessage:
                            function.EmitWide(OpCode.Panic, 0, builder.AddLiteral(UnreachableText));
                            break;
                        case InstructionFormat.ABx or InstructionFormat.AsBx or InstructionFormat.Ax:
                            function.EmitWide(instruction.Op, A, unchecked((int)instruction.Wide));
                            break;
                        case InstructionFormat.AW or InstructionFormat.ABCW:
                            function.EmitExtended(instruction.Op, unchecked((ulong)instruction.Wide), A, B, C);
                            break;
                        default:
                            function.Emit(instruction.Op, A, B, C);
                            break;
                    }

                    break;
            }
        }
    }

    private static void WriteExpanded(FunctionBuilder function, OpCode op, int a, int b, Label target, int scratch, int constant)
    {
        bool negate = false;
        OpCode compare;
        int left = a, right = b;
        if (HasImmediate(op))
        {
            function.EmitWide(OpCode.LoadK32, constant, (short)b);
            right = constant;
            (compare, bool swap) = op switch
            {
                OpCode.JmpEqK32 => (OpCode.Eq32, false),
                OpCode.JmpNeK32 => (OpCode.Ne32, false),
                OpCode.JmpLtSK32 => (OpCode.LtS32, false),
                OpCode.JmpLeSK32 => (OpCode.LeS32, false),
                OpCode.JmpGtSK32 => (OpCode.LtS32, true),
                _ => (OpCode.LeS32, true),
            };
            if (swap)
            {
                (left, right) = (right, left);
            }
        }
        else
        {
            (compare, negate) = op switch
            {
                OpCode.JmpEq32 => (OpCode.Eq32, false),
                OpCode.JmpNe32 => (OpCode.Ne32, false),
                OpCode.JmpLtS32 => (OpCode.LtS32, false),
                OpCode.JmpLeS32 => (OpCode.LeS32, false),
                OpCode.JmpLtU32 => (OpCode.LtU32, false),
                OpCode.JmpLeU32 => (OpCode.LeU32, false),
                OpCode.JmpEq64 => (OpCode.Eq64, false),
                OpCode.JmpNe64 => (OpCode.Ne64, false),
                OpCode.JmpLtS64 => (OpCode.LtS64, false),
                OpCode.JmpLeS64 => (OpCode.LeS64, false),
                OpCode.JmpLtU64 => (OpCode.LtU64, false),
                OpCode.JmpLeU64 => (OpCode.LeU64, false),
                OpCode.JmpEqF32 => (OpCode.EqF32, false),
                OpCode.JmpNeF32 => (OpCode.NeF32, false),
                OpCode.JmpLtF32 => (OpCode.LtF32, false),
                OpCode.JmpLeF32 => (OpCode.LeF32, false),
                OpCode.JmpNotLtF32 => (OpCode.LtF32, true),
                OpCode.JmpNotLeF32 => (OpCode.LeF32, true),
                OpCode.JmpEqF64 => (OpCode.EqF64, false),
                OpCode.JmpNeF64 => (OpCode.NeF64, false),
                OpCode.JmpLtF64 => (OpCode.LtF64, false),
                OpCode.JmpLeF64 => (OpCode.LeF64, false),
                OpCode.JmpNotLtF64 => (OpCode.LtF64, true),
                _ => (OpCode.LeF64, true),
            };
        }

        function.Emit(compare, scratch, left, right);
        function.EmitJump(negate ? OpCode.JmpIfNot : OpCode.JmpIf, target, scratch);
    }
}
