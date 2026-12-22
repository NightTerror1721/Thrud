namespace Thrud.Runtime;

/// <summary>Outcome of running a script, and what host functions return.</summary>
public enum Status
{
    Ok,

    /// <summary>A script exception. Inside the VM it unwinds to a handler; the host gets it if none matches.</summary>
    Exception,

    // Errors that become a script exception, so scripts can catch them.
    DivideByZero,
    Overflow,
    IndexOutOfRange,
    NullReference,
    InvalidCast,
    InvalidChar,
    InvalidHandle,
    InvalidCoroutine,

    /// <summary>A collection changed while a <c>for</c> walked it.</summary>
    InvalidOperation,

    /// <summary>A key that a map does not have, read with <c>map[k]</c>.</summary>
    KeyNotFound,

    /// <summary>A coroutine whose end the script waits for was cancelled.</summary>
    Cancelled,
    HostError,

    // Not catchable: they stop the whole call chain.
    BudgetExhausted,
    StackOverflow,
    OutOfMemory,
    Panic,
}

/// <summary>Where and why a script stopped with a status that scripts cannot catch.</summary>
public readonly record struct TrapInfo(Status Status, string Function, int Instruction, int Line, string Message);
