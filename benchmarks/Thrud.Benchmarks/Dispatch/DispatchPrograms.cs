using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace Thrud.Benchmarks.Dispatch;

// Throwaway experiment to choose the dispatch technique. This is not the Thrud bytecode.
//
//   for (i = 0; i < n; i++) { acc += i * 3; acc ^= i; }

internal enum Op : ushort { MulImm, Add, Xor, AddImm, Less, JumpIf, JumpIfLess, Return }

[StructLayout(LayoutKind.Sequential, Size = 8)]
internal readonly struct Instr(Op op, short a, short b = 0, short c = 0)
{
    public readonly Op Op = op;
    public readonly short A = a;
    public readonly short B = b;
    public readonly short C = c;
}

internal static unsafe class DispatchPrograms
{
    // Registers: 0 = n, 1 = acc, 2 = i, 3 = temporary, 4 = condition.
    public static readonly Instr[] Simple =
    [
        new(Op.MulImm, 3, 2, 3),
        new(Op.Add, 1, 1, 3),
        new(Op.Xor, 1, 1, 2),
        new(Op.AddImm, 2, 2, 1),
        new(Op.Less, 4, 2, 0),
        new(Op.JumpIf, 4, -5),
        new(Op.Return, 1),
    ];

    public static readonly Instr[] Fused =
    [
        new(Op.MulImm, 3, 2, 3),
        new(Op.Add, 1, 1, 3),
        new(Op.Xor, 1, 1, 2),
        new(Op.AddImm, 2, 2, 1),
        new(Op.JumpIfLess, 2, 0, -4),
        new(Op.Return, 1),
    ];

    public static long RunNative(long n)
    {
        long acc = 0, i = 0;
        do
        {
            acc += i * 3;
            acc ^= i;
            i++;
        }
        while (i < n);
        return acc;
    }

    public static long RunSwitch(Instr* ip, long* r)
    {
        while (true)
        {
            switch (ip->Op)
            {
                case Op.MulImm: r[ip->A] = r[ip->B] * ip->C; ip++; break;
                case Op.Add: r[ip->A] = r[ip->B] + r[ip->C]; ip++; break;
                case Op.Xor: r[ip->A] = r[ip->B] ^ r[ip->C]; ip++; break;
                case Op.AddImm: r[ip->A] = r[ip->B] + ip->C; ip++; break;
                case Op.Less: r[ip->A] = r[ip->B] < r[ip->C] ? 1 : 0; ip++; break;
                case Op.JumpIf: ip += r[ip->A] != 0 ? ip->B : 1; break;
                case Op.JumpIfLess: ip += r[ip->A] < r[ip->B] ? ip->C : 1; break;
                case Op.Return: return r[ip->A];
            }
        }
    }

    private static readonly delegate*<Instr*, long*, Instr*>* s_handlers = CreateHandlers();

    private static delegate*<Instr*, long*, Instr*>* CreateHandlers()
    {
        var table = (delegate*<Instr*, long*, Instr*>*)NativeMemory.AllocZeroed(8, (nuint)sizeof(void*));
        table[(int)Op.MulImm] = &MulImm;
        table[(int)Op.Add] = &Add;
        table[(int)Op.Xor] = &Xor;
        table[(int)Op.AddImm] = &AddImm;
        table[(int)Op.Less] = &Less;
        table[(int)Op.JumpIf] = &JumpIf;
        table[(int)Op.JumpIfLess] = &JumpIfLess;
        return table;

        static Instr* MulImm(Instr* ip, long* r) { r[ip->A] = r[ip->B] * ip->C; return ip + 1; }
        static Instr* Add(Instr* ip, long* r) { r[ip->A] = r[ip->B] + r[ip->C]; return ip + 1; }
        static Instr* Xor(Instr* ip, long* r) { r[ip->A] = r[ip->B] ^ r[ip->C]; return ip + 1; }
        static Instr* AddImm(Instr* ip, long* r) { r[ip->A] = r[ip->B] + ip->C; return ip + 1; }
        static Instr* Less(Instr* ip, long* r) { r[ip->A] = r[ip->B] < r[ip->C] ? 1 : 0; return ip + 1; }
        static Instr* JumpIf(Instr* ip, long* r) => ip + (r[ip->A] != 0 ? ip->B : 1);
        static Instr* JumpIfLess(Instr* ip, long* r) => ip + (r[ip->A] < r[ip->B] ? ip->C : 1);
    }

    public static long RunPointers(Instr* ip, long* r)
    {
        var handlers = s_handlers;
        while (ip->Op != Op.Return)
        {
            ip = handlers[(int)ip->Op](ip, r);
        }

        return r[ip->A];
    }

    /// <summary>Translates the fused program to IL, with one local per register.</summary>
    public static Func<long, long> CompileToIl()
    {
        var method = new DynamicMethod("thrud_dispatch", typeof(long), [typeof(long)], typeof(DispatchPrograms).Module);
        ILGenerator il = method.GetILGenerator();
        var locals = new LocalBuilder[4];
        for (int i = 0; i < locals.Length; i++)
        {
            locals[i] = il.DeclareLocal(typeof(long));
        }

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Stloc, locals[0]);

        var labels = new Label[Fused.Length];
        for (int i = 0; i < labels.Length; i++)
        {
            labels[i] = il.DefineLabel();
        }

        for (int pc = 0; pc < Fused.Length; pc++)
        {
            Instr ins = Fused[pc];
            il.MarkLabel(labels[pc]);
            switch (ins.Op)
            {
                case Op.MulImm: EmitImmediate(ins, OpCodes.Mul); break;
                case Op.AddImm: EmitImmediate(ins, OpCodes.Add); break;
                case Op.Add: EmitBinary(ins, OpCodes.Add); break;
                case Op.Xor: EmitBinary(ins, OpCodes.Xor); break;
                case Op.JumpIfLess:
                    il.Emit(OpCodes.Ldloc, locals[ins.A]);
                    il.Emit(OpCodes.Ldloc, locals[ins.B]);
                    il.Emit(OpCodes.Blt, labels[pc + ins.C]);
                    break;
                case Op.Return:
                    il.Emit(OpCodes.Ldloc, locals[ins.A]);
                    il.Emit(OpCodes.Ret);
                    break;
                default: throw new NotSupportedException(ins.Op.ToString());
            }
        }

        return method.CreateDelegate<Func<long, long>>();

        void EmitImmediate(Instr ins, OpCode op)
        {
            il.Emit(OpCodes.Ldloc, locals[ins.B]);
            il.Emit(OpCodes.Ldc_I8, (long)ins.C);
            il.Emit(op);
            il.Emit(OpCodes.Stloc, locals[ins.A]);
        }

        void EmitBinary(Instr ins, OpCode op)
        {
            il.Emit(OpCodes.Ldloc, locals[ins.B]);
            il.Emit(OpCodes.Ldloc, locals[ins.C]);
            il.Emit(op);
            il.Emit(OpCodes.Stloc, locals[ins.A]);
        }
    }
}
