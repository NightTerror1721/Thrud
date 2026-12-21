using Thrud.Runtime;

namespace Thrud.Benchmarks.Vm;

/// <summary>The translator to IL, which a program published with NativeAOT does not include.</summary>
internal static class IlBackend
{
#if NATIVE_AOT
    public static CodeTranslator? Create() => null;

    public static CodeTranslator? CreateSequential() => null;
#else
    public static CodeTranslator? Create() => new Jit.IlTranslator();

    /// <summary>One that compiles with only one thread.</summary>
    public static CodeTranslator? CreateSequential() => new Jit.IlTranslator { MaxThreads = 1 };
#endif
}
