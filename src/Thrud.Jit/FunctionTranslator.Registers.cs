using System.Reflection.Emit;
using Label = System.Reflection.Emit.Label;

namespace Thrud.Jit;

internal sealed unsafe partial class FunctionTranslator
{
    private const int KindCount = (int)Kind.F64 + 1;

    private static readonly Kind[] s_kinds = [Kind.I32, Kind.I64, Kind.F32, Kind.F64];

    /// <summary>The local of each kind of each register, created when first used.</summary>
    private readonly LocalBuilder?[] _locals;

    /// <summary>The place of each register in the frame, for those that are in memory.</summary>
    private readonly int[] _slots;
    private readonly Dictionary<(Type Type, int Index), LocalBuilder> _scratch = [];

    private static Type TypeOf(Kind kind) => kind switch
    {
        Kind.I32 => typeof(int),
        Kind.F32 => typeof(float),
        Kind.F64 => typeof(double),
        _ => typeof(long),
    };

    private LocalBuilder LocalOf(int register, Kind kind) =>
        _locals[(register * KindCount) + (int)kind] ??= _il.DeclareLocal(TypeOf(kind));

    /// <summary>A local for a value that is used within one instruction.</summary>
    private LocalBuilder Scratch(Type type, int index = 0)
    {
        if (!_scratch.TryGetValue((type, index), out LocalBuilder? local))
        {
            local = _il.DeclareLocal(type);
            _scratch.Add((type, index), local);
        }

        return local;
    }

    /// <summary>Takes a value from the stack to a scratch local.</summary>
    private LocalBuilder Keep(Type type, int index = 0)
    {
        LocalBuilder local = Scratch(type, index);
        _il.Emit(OpCodes.Stloc, local);
        return local;
    }

    /// <summary>The kind with which to copy a register's bits, so that nothing is converted if possible.</summary>
    private Kind Resolve(Kind kind, int register)
    {
        if (kind == Kind.Bits32)
        {
            return !_registers.IsMemory(register) && _registers.Has(register, Kind.F32) && !_registers.Has(register, Kind.I32)
                ? Kind.F32
                : Kind.I32;
        }

        if (kind == Kind.Bits64)
        {
            return !_registers.IsMemory(register) && _registers.Has(register, Kind.F64) && !_registers.Has(register, Kind.I64)
                ? Kind.F64
                : Kind.I64;
        }

        return kind;
    }

    /// <summary>Puts a register on the stack.</summary>
    private void Load(int register, Kind kind)
    {
        if (_registers.IsMemory(register))
        {
            LoadRegisterAddress(register);
            LoadIndirect(kind);
            return;
        }

        Kind source = kind;
        if (!_registers.Has(register, kind))
        {
            // Only a register whose upper half is always zero lacks a 64-bit local when one is needed.
            source = _registers.Has(register, Kind.I64) ? Kind.I64
                : _registers.Has(register, Kind.F64) ? Kind.F64
                : _registers.Has(register, Kind.I32) ? Kind.I32
                : Kind.F32;
        }

        _il.Emit(OpCodes.Ldloc, LocalOf(register, source));
        Convert(source, kind);
    }

    /// <summary>Takes a value from the stack to a register, in all the places where it lives.</summary>
    private void Store(int register, Kind kind)
    {
        bool isInFrame = _registers.IsMemory(register) || _registers.IsOwned(register);
        int count = isInFrame ? 1 : 0;
        if (!_registers.IsMemory(register))
        {
            foreach (Kind k in s_kinds)
            {
                count += _registers.Has(register, k) ? 1 : 0;
            }
        }

        if (count == 0)
        {
            _il.Emit(OpCodes.Pop);
            return;
        }

        if (count == 1 && !isInFrame)
        {
            foreach (Kind k in s_kinds)
            {
                if (_registers.Has(register, k))
                {
                    Convert(kind, k);
                    _il.Emit(OpCodes.Stloc, LocalOf(register, k));
                }
            }

            return;
        }

        LocalBuilder value = Keep(TypeOf(kind), StoreScratch);
        if (isInFrame)
        {
            StoreInFrame(register, value, kind);
        }

        if (!_registers.IsMemory(register))
        {
            foreach (Kind k in s_kinds)
            {
                if (_registers.Has(register, k))
                {
                    _il.Emit(OpCodes.Ldloc, value);
                    Convert(kind, k);
                    _il.Emit(OpCodes.Stloc, LocalOf(register, k));
                }
            }
        }
    }

    /// <summary>Index of the scratch locals that <see cref="Store"/> uses, which instructions leave free.</summary>
    private const int StoreScratch = -1;

    /// <summary>The whole register, as the interpreter writes it.</summary>
    private void StoreInFrame(int register, LocalBuilder value, Kind kind)
    {
        LoadRegisterAddress(register);
        _il.Emit(OpCodes.Ldloc, value);
        if (kind == Kind.F64)
        {
            _il.Emit(OpCodes.Stind_R8);
            return;
        }

        Convert(kind, Kind.I64);
        _il.Emit(OpCodes.Stind_I8);
    }

    private void Copy(int to, int from)
    {
        if (to == from)
        {
            return;
        }

        if (_registers.IsMemory(to) || _registers.IsOwned(to))
        {
            Kind kind = Resolve(Kind.Bits64, from);
            Load(from, kind);
            Store(to, kind);
            return;
        }

        // The source has every kind that the destination has, except if it is in memory.
        foreach (Kind k in s_kinds)
        {
            if (_registers.Has(to, k))
            {
                Load(from, k);
                _il.Emit(OpCodes.Stloc, LocalOf(to, k));
            }
        }
    }

    /// <summary>Writes a constant without converting it at run time.</summary>
    private void StoreConstant(int register, ulong bits)
    {
        if (_registers.IsMemory(register) || _registers.IsOwned(register))
        {
            _il.Emit(OpCodes.Ldc_I8, (long)bits);
            Store(register, Kind.I64);
            return;
        }

        foreach (Kind k in s_kinds)
        {
            if (!_registers.Has(register, k))
            {
                continue;
            }

            switch (k)
            {
                case Kind.I32: _il.Emit(OpCodes.Ldc_I4, (int)bits); break;
                case Kind.I64: _il.Emit(OpCodes.Ldc_I8, (long)bits); break;
                case Kind.F32: _il.Emit(OpCodes.Ldc_R4, BitConverter.UInt32BitsToSingle((uint)bits)); break;
                default: _il.Emit(OpCodes.Ldc_R8, BitConverter.UInt64BitsToDouble(bits)); break;
            }

            _il.Emit(OpCodes.Stloc, LocalOf(register, k));
        }
    }

    /// <summary>Updates the locals of a register that something else has written in the frame.</summary>
    private void ReloadLocals(int register)
    {
        if (_registers.IsMemory(register))
        {
            return;
        }

        foreach (Kind k in s_kinds)
        {
            if (_registers.Has(register, k))
            {
                LoadRegisterAddress(register);
                LoadIndirect(k);
                _il.Emit(OpCodes.Stloc, LocalOf(register, k));
            }
        }
    }

    private void LoadRegisterAddress(int register) => LoadSlotAddress(_slots[register]);

    /// <summary>The start of the frame of a function. It may not have any register.</summary>
    private void LoadFrame(Body body) => LoadSlotAddress(body.Slot);

    private void LoadSlotAddress(int slot)
    {
        _il.Emit(OpCodes.Ldarg_1);
        if (slot > 0)
        {
            _il.Emit(OpCodes.Ldc_I4, slot * sizeof(ulong));
            _il.Emit(OpCodes.Add);
        }
    }

    private void LoadIndirect(Kind kind) => _il.Emit(kind switch
    {
        Kind.I32 => OpCodes.Ldind_I4,
        Kind.F32 => OpCodes.Ldind_R4,
        Kind.F64 => OpCodes.Ldind_R8,
        _ => OpCodes.Ldind_I8,
    });

    /// <summary>Changes the kind of the value in the stack keeping its bits, with zeros in the upper half.</summary>
    private void Convert(Kind from, Kind to)
    {
        if (from == to)
        {
            return;
        }

        if (from == Kind.F32)
        {
            Call(typeof(BitConverter), nameof(BitConverter.SingleToInt32Bits));
            from = Kind.I32;
        }
        else if (from == Kind.F64)
        {
            Call(typeof(BitConverter), nameof(BitConverter.DoubleToInt64Bits));
            from = Kind.I64;
        }

        bool toWide = to is Kind.I64 or Kind.F64;
        if (toWide && from == Kind.I32)
        {
            _il.Emit(OpCodes.Conv_U8);
        }
        else if (!toWide && from == Kind.I64)
        {
            _il.Emit(OpCodes.Conv_I4);
        }

        if (to == Kind.F32)
        {
            Call(typeof(BitConverter), nameof(BitConverter.Int32BitsToSingle));
        }
        else if (to == Kind.F64)
        {
            Call(typeof(BitConverter), nameof(BitConverter.Int64BitsToDouble));
        }
    }
}
