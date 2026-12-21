using Thrud.Jit;
using Thrud.Runtime;

namespace Thrud.Tests;

/// <summary>Which backend the tests use.</summary>
/// <remarks>
/// The scripts of <see cref="Vm.Script"/> and <see cref="Compiler.CompiledScript"/> run on both, and each call must
/// end in the same way. What a test does directly with the instance happens only in one, which is the interpreter
/// unless the variable THRUD_BACKEND is "il".
/// </remarks>
internal static class Backends
{
    private static readonly bool s_isIlFirst = Environment.GetEnvironmentVariable("THRUD_BACKEND") == "il";

    public static CodeTranslator? First => s_isIlFirst ? new IlTranslator() : null;

    public static CodeTranslator? Second => s_isIlFirst ? null : new IlTranslator();

    public static Instance CreateInstance() => new ThrudRuntime().CreateInstance(new InstanceOptions { Translator = First });
}
