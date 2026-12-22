using Thrud.Jit;
using Thrud.Runtime;

namespace Thrud.Tests;

/// <summary>Which backend the tests use.</summary>
/// <remarks>
/// The scripts of <see cref="Vm.Script"/> and <see cref="Compiler.CompiledScript"/> run on both, and each call must
/// end in the same way. What a test does directly with the instance happens only in one, which is the interpreter
/// unless the variable THRUD_BACKEND is "il", or "hot" to compile the functions while they run.
/// </remarks>
internal static class Backends
{
    private static readonly string? s_first = Environment.GetEnvironmentVariable("THRUD_BACKEND");

    /// <summary>One that compiles everything when it is loaded.</summary>
    public static CodeTranslator Il => new IlTranslator { CallsBeforeCompiling = 0 };

    public static CodeTranslator? First => s_first switch
    {
        "il" => Il,
        "hot" => new IlTranslator { CallsBeforeCompiling = 2 },
        _ => null,
    };

    public static CodeTranslator? Second => First is null ? Il : null;

    public static Instance CreateInstance() => new ThrudRuntime().CreateInstance(new InstanceOptions { Translator = First });
}
