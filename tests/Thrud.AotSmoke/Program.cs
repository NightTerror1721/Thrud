using System.Runtime.CompilerServices;
using Thrud.Runtime.Memory;

if (RuntimeFeature.IsDynamicCodeSupported)
{
    Console.Error.WriteLine("This program must be published with NativeAOT.");
    return 2;
}

using var arena = new NativeArena(1024);
unsafe
{
    int* values = arena.Allocate<int>(16);
    int sum = 0;
    for (int i = 0; i < 16; i++)
    {
        values[i] = i;
        sum += values[i];
    }

    Console.WriteLine($"NativeAOT OK: {sum}");
    return sum == 120 ? 0 : 1;
}
