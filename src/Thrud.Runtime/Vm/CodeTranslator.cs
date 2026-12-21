namespace Thrud.Runtime;

/// <summary>
/// Turns the bytecode of an instance into something faster. The implementation is in Thrud.Jit, apart because it
/// needs a JIT. One object can serve any number of instances.
/// </summary>
public abstract class CodeTranslator
{
    private protected CodeTranslator()
    {
    }

    /// <summary>Whether it works on this platform. If not, instances run everything on the interpreter.</summary>
    public abstract bool IsAvailable { get; }

    /// <summary>
    /// Gives an <see cref="RuntimeFunction.Entry"/> to every function of the modules, which are linked and
    /// verified but have not run yet.
    /// </summary>
    /// <returns>What must stay alive while the instance does.</returns>
    internal abstract object Translate(Instance instance, LinkedModule[] modules);
}
