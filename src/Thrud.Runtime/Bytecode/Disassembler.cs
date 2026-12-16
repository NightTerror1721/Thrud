using System.Globalization;
using System.Text;

namespace Thrud.Runtime.Bytecode;

/// <summary>Writes a module's contents as text, for people. Names are resolved where the module has them.</summary>
public static class Disassembler
{
    public static string Disassemble(ThrudModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var text = new StringBuilder();
        text.Append("module ").AppendLine(module.Name);
        foreach (ImportDefinition import in module.Imports)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"import {import.Kind} {import.Module}.{import.Name} {import.Signature}");
        }

        foreach (TypeDefinition type in module.Types)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"type {type.Name}: {type.Kind}, {type.Size} bytes");
            foreach (FieldDefinition field in type.Fields)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"  +{field.Offset} {field.Name}: {field.Kind}");
            }
        }

        foreach (GlobalDefinition global in module.Globals)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"global +{global.Offset} {global.Name}: {global.Kind}");
        }

        foreach (FunctionDefinition function in module.Functions)
        {
            text.AppendLine().Append(Disassemble(module, function));
        }

        return text.ToString();
    }

    public static string Disassemble(ThrudModule module, FunctionDefinition function)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(function);
        var text = new StringBuilder();
        FrameLayout frame = function.Frame;
        text.AppendLine(CultureInfo.InvariantCulture, $"fn {function.Name}{function.Signature}");
        text.AppendLine(CultureInfo.InvariantCulture,
            $"  ; frame {frame.Size}: shared {frame.Shared}, strong {frame.Strong}, weak {frame.Weak}, locals {frame.Locals}, window {frame.Window}, memory {frame.MemoryBytes} bytes");
        ReadOnlySpan<Instruction> code = module.CodeOf(function);
        for (int i = 0; i < code.Length; i++)
        {
            text.Append(CultureInfo.InvariantCulture, $"  {i,4}  ").AppendLine(Format(module, function, i));
            i += OpCodeInfo.IsDefined(code[i].Op) ? OpCodeInfo.Get(code[i].Op).Length - 1 : 0;
        }

        foreach (HandlerDefinition h in function.Handlers)
        {
            string type = h.Type < 0 ? "any" : TypeName(module, h.Type);
            text.AppendLine(CultureInfo.InvariantCulture, $"  catch {type} in {h.Start}..{h.End} -> {h.Target}, r{h.Register}");
        }

        return text.ToString();
    }

    /// <summary>One instruction, such as <c>JmpLtS32 r1, r0, -> 4</c>.</summary>
    public static string Format(ThrudModule module, FunctionDefinition function, int position)
    {
        ArgumentNullException.ThrowIfNull(module);
        ReadOnlySpan<Instruction> code = module.CodeOf(function);
        Instruction ins = code[position];
        if (!OpCodeInfo.IsDefined(ins.Op))
        {
            return $"??? 0x{ins.Bits:X16}";
        }

        OpCodeInfo info = OpCodeInfo.Get(ins.Op);
        var operands = new List<string>();
        Add(info.A, info.Format == InstructionFormat.Ax ? ins.Bx : ins.A);
        Add(info.B, info.IsWide ? ins.Bx : ins.B);
        Add(info.C, ins.C);
        if (info.HasExtension && position + 1 < code.Length)
        {
            ulong w = code[position + 1].Bits;
            operands.Add(info.Format == InstructionFormat.AW ? $"0x{w:X}" : $"{(uint)w}, {w >> 32}");
        }

        return operands.Count == 0 ? ins.Op.ToString() : $"{ins.Op} {string.Join(", ", operands)}";

        void Add(Operand operand, int value)
        {
            if (operand != Operand.None)
            {
                bool wide = info.IsWide || info.Format == InstructionFormat.Ax;
                operands.Add(FormatOperand(module, operand, value, position, wide));
            }
        }
    }

    private static string FormatOperand(ThrudModule module, Operand operand, int value, int position, bool wide) => operand switch
    {
        Operand.Imm => ((short)value).ToString(CultureInfo.InvariantCulture),
        Operand.Jump => $"-> {position + (wide ? value : (short)value)}",
        Operand.Type => TypeName(module, value),
        Operand.Function => Name(module, ImportKind.Function, value, module.Functions.Count, i => module.Functions[i].Name),
        Operand.HostImport => Name(module, ImportKind.HostFunction, value, 0, _ => ""),
        Operand.GlobalImport => Name(module, ImportKind.Global, value, 0, _ => ""),
        Operand.Intrinsic => Intrinsics.NameOf(value) ?? $"intrinsic {value}",
        Operand.Literal when (uint)value < (uint)module.Literals.Count => $"\"{Encoding.UTF8.GetString(module.Literals[value])}\"",
        Operand.Message => value < 0 ? "none" : FormatOperand(module, Operand.Literal, value, position, wide),
        Operand.GlobalOffset => module.Globals.FirstOrDefault(g => g.Offset == value)?.Name ?? $"+{value}",
        Operand.FieldOffset or Operand.PointerOffset or Operand.FrameOffset => $"+{value}",
        Operand.Constant or Operand.JumpTable => $"k{value}",
        Operand.Bits32 or Operand.Int32 or Operand.Shift or Operand.Count or Operand.Slot or Operand.Literal
            => value.ToString(CultureInfo.InvariantCulture),
        _ => $"r{value}",
    };

    private static string TypeName(ThrudModule module, int index) =>
        Name(module, ImportKind.Type, index, module.Types.Count, i => module.Types[i].Name);

    private static string Name(ThrudModule module, ImportKind kind, int index, int own, Func<int, string> ownName)
    {
        if ((uint)index < (uint)own)
        {
            return ownName(index);
        }

        ImportDefinition? import = module.ImportsOf(kind).ElementAtOrDefault(index - own);
        return import is null ? $"?{index}" : $"{import.Module}.{import.Name}";
    }
}
