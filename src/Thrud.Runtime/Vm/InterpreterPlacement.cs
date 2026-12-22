using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Thrud.Runtime;

/// <summary>
/// Puts the code of the interpreter at a multiple of 64 bytes. The processor reads code in lines of that size, and
/// .NET only promises 32: at the other half of the addresses, scripts can be 1.5 times slower.
/// </summary>
/// <remarks>
/// .NET cannot be asked for it, but it places one method after another. So this compiles small ones before, until the
/// next free place is a good one. If another thread compiles something in between it may fail, and the only consequence
/// is the speed. With NativeAOT the place is decided when the game is built.
/// </remarks>
internal static unsafe class InterpreterPlacement
{
    private const int LineBytes = 64;

    private static readonly Lock s_lock = new();
    private static bool s_isReady;

    /// <summary>Compiles the interpreter, if there is a JIT and it is not done yet.</summary>
    public static void Prepare()
    {
        if (Volatile.Read(ref s_isReady) || !RuntimeFeature.IsDynamicCodeCompiled)
        {
            return;
        }

        lock (s_lock)
        {
            if (s_isReady)
            {
                return;
            }

            if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
            {
                FillLine();
            }

            RuntimeHelpers.PrepareMethod(typeof(Interpreter).GetMethod(nameof(Interpreter.Run))!.MethodHandle);
            Volatile.Write(ref s_isReady, true);
        }
    }

    private static void FillLine()
    {
        MethodInfo[] fillers =
        [
            typeof(Filler<byte>).GetMethod(nameof(Filler<>.Run))!,
            typeof(Filler<short>).GetMethod(nameof(Filler<>.Run))!,
            typeof(Filler<int>).GetMethod(nameof(Filler<>.Run))!,
            typeof(Filler<long>).GetMethod(nameof(Filler<>.Run))!,
        ];
        nint previous = 0;
        foreach (MethodInfo filler in fillers)
        {
            // The distance between two equal methods says where the next one goes.
            nint current = Compile(filler);
            if (previous != 0 && (current + (current - previous)) % LineBytes == 0)
            {
                return;
            }

            previous = current;
        }
    }

    /// <returns>The address of its machine code.</returns>
    private static nint Compile(MethodInfo method)
    {
        Type[] arguments = method.DeclaringType!.GetGenericArguments();
        RuntimeHelpers.PrepareMethod(method.MethodHandle, [.. arguments.Select(t => t.TypeHandle)]);
        byte* code = (byte*)method.MethodHandle.GetFunctionPointer();

        // The pointer can be to a jump: "jmp offset" or "jmp [offset]".
        for (int i = 0; i < 4; i++)
        {
            if (code[0] == 0xE9)
            {
                code += 5 + *(int*)(code + 1);
            }
            else if (code[0] == 0xFF && code[1] == 0x25)
            {
                code = *(byte**)(code + 6 + *(int*)(code + 2));
            }
            else
            {
                break;
            }
        }

        return (nint)code;
    }

    /// <summary>
    /// Never runs. With its header it takes 96 bytes, an odd number of halves of a line, so that each one changes in
    /// which half the next method begins. The loop makes .NET align it like the interpreter.
    /// </summary>
    private static class Filler<T>
        where T : unmanaged
    {
        [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
        public static int Run(int n)
        {
            int sum = 0;
            for (int i = 0; i < n; i++)
            {
                sum += (i ^ n) * 12345;
                sum ^= (i + n) * 23456;
                sum += (i - n) * 34567;
            }

            return sum;
        }
    }
}
