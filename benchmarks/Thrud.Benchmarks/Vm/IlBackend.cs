using Thrud.Runtime;

namespace Thrud.Benchmarks.Vm;

/// <summary>The translator to IL, which a program published with NativeAOT does not include.</summary>
internal static class IlBackend
{
#if NATIVE_AOT
    public static CodeTranslator? Create() => null;

    public static CodeTranslator? CreateSequential() => null;

    public static CodeTranslator? CreateBackground() => null;
#else
    public static CodeTranslator? Create() => new Jit.IlTranslator { CallsBeforeCompiling = 0 };

    /// <summary>One that compiles with only one thread.</summary>
    public static CodeTranslator? CreateSequential() => new Jit.IlTranslator { CallsBeforeCompiling = 0, MaxThreads = 1 };

    /// <summary>One that compiles only what runs often, while it runs.</summary>
    public static CodeTranslator? CreateBackground() => new Jit.IlTranslator();
#endif
}
