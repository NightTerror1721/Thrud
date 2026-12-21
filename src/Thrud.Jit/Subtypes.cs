using System.Runtime.InteropServices;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using OpCode = Thrud.Runtime.Bytecode.OpCode;

namespace Thrud.Jit;

/// <summary>A function that a virtual call can run, and the types of the objects for which it does.</summary>
internal sealed unsafe class Target(RuntimeFunction* function)
{
    public RuntimeFunction* Function { get; } = function;

    public List<int> Types { get; } = [];
}

/// <summary>
/// The classes that an instance has, by what they extend and implement, to know which functions a virtual call can
/// run. It is only a guess: modules that are loaded later can add others.
/// </summary>
internal sealed unsafe class Subtypes
{
    /// <summary>With more, checking which one it is takes as long as the call.</summary>
    private const int MaxTargets = 3;

    private readonly Dictionary<nint, List<nint>> _types = [];

    public Subtypes(Instance instance)
    {
        for (int i = 0; i < instance.TypeCount; i++)
        {
            TypeDescriptor* type = instance.State->Types[i];
            if (type->VTable == null || type->IsAbstract)
            {
                continue;
            }

            for (int depth = 0; depth <= type->Depth; depth++)
            {
                Add(type->Ancestors[depth], type);
            }

            for (int j = 0; j < type->InterfaceCount; j++)
            {
                Add(type->Interfaces[j].Interface, type);
            }
        }
    }

    /// <param name="call">A <see cref="OpCode.CallVirt"/> or a <see cref="OpCode.CallIface"/>.</param>
    /// <returns>Empty if there are too many.</returns>
    public List<Target> TargetsOf(Instruction call, ModuleContext* context)
    {
        var targets = new List<Target>();
        bool isVirtual = call.Op == OpCode.CallVirt;
        TypeDescriptor* receiver = context->Types[isVirtual ? call.C : call.B];
        if (!_types.TryGetValue((nint)receiver, out List<nint>? types) || (isVirtual && call.B >= receiver->VTableLength))
        {
            return targets;
        }

        foreach (nint item in types)
        {
            var type = (TypeDescriptor*)item;
            RuntimeFunction* function = isVirtual ? type->VTable[call.B] : MethodOf(type, receiver, call.C);
            Target? target = targets.Find(t => t.Function == function);
            if (target is null)
            {
                if (targets.Count == MaxTargets)
                {
                    return [];
                }

                target = new Target(function);
                targets.Add(target);
            }

            target.Types.Add(type->Id);
        }

        return targets;
    }

    private static RuntimeFunction* MethodOf(TypeDescriptor* type, TypeDescriptor* target, int slot)
    {
        InterfaceEntry* entry = type->Interfaces;
        while (entry->Interface != target)
        {
            entry++;
        }

        return entry->Itable[slot];
    }

    private void Add(TypeDescriptor* ancestor, TypeDescriptor* type) =>
        (CollectionsMarshal.GetValueRefOrAddDefault(_types, (nint)ancestor, out _) ??= []).Add((nint)type);
}
