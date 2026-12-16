# Thrud VM and bytecode

Draft, last updated 16 December 2026. Everything is a **proposal** unless marked **decided** or **measured**. Open questions that need Marc's decision are listed at the end; each one names the option this draft recommends.

This document designs the VM before any of it is implemented (roadmap step 1). It refines the "Bytecode and VM" section of [architecture.md](architecture.md); where the two differ, this document is newer and the difference is listed under [Changes to architecture.md](#changes-to-architecturemd).

## Goals

1. **Speed without type checks.** The compiler chooses an instruction per type. The interpreter never inspects a value's type.
2. **No allocation while running.** The interpreter loop allocates no managed memory, boxes nothing and throws no exceptions.
3. **Portable.** Pure .NET 10, unsafe code allowed, no dynamic code, so it runs the same on CoreCLR, NativeAOT and IL2CPP.
4. **Sandboxed.** Every resource a script can consume (instructions, heap, stack, call depth) has a limit checked by the VM.
5. **Same result as IL and C#.** Every instruction has exact semantics that the other two backends can reproduce.
6. **Translatable to IL** one instruction at a time, without analysis the VM does not need.

## Target workload

**Decided 16 December 2026:** the VM is designed for the scripts that users and modders write, not around engine math types. Thrud plays the role of a game's own modding language, like the C-like script language of Neverwinter Nights: event handlers, game rules, quests, dialogue, AI decisions, level triggers. That code is dominated by:

- calls into the game's API, mostly with engine objects as arguments;
- control flow, integer and boolean logic;
- strings, collections and short-lived objects;
- some floating point, rarely tight vector math over thousands of elements.

So the base instruction set has no vector or matrix instructions. `Vector3` and similar types are ordinary structs from the standard library, compiled to scalar instructions. Specialized instructions for them, or for any other pattern, are added only if benchmarks of real scripts justify them. What the design optimizes first is the cost of a host call, of control flow and of object and string handling.

## Overview

```text
 Thrud.Runtime
 ┌───────────────────────────────────────────────────────────────┐
 │ ThrudRuntime  (one per game; immutable after setup)            │
 │   host function registry, intrinsics, loaded modules           │
 │                                                                │
 │ LoadedModule  (shared, read-only, unmanaged)                   │
 │   code, constants, function table, import table, debug info    │
 │                                                                │
 │ Instance      (one per sandbox; single thread)                 │
 │   value stack, call stack, heap, globals, budget, limits       │
 │                                                                │
 │ Interpreter   (static; one method with one switch)             │
 │   Run(ExecState*) → Status                                     │
 └───────────────────────────────────────────────────────────────┘
```

- A **module** is the output of compiling one script or mod. Its code is shared by every instance that loads it.
- An **instance** is a sandbox: its own memory, limits and globals. A mod is usually one instance; a game may put all its own scripts in one instance.
- The **interpreter** is stateless. Everything it needs is in unmanaged memory owned by the instance, so a trap or a budget stop leaves a state that can be inspected, unwound, or (later) resumed.

## Values and registers

A frame is an array of **8-byte registers** (architecture.md). Every scalar value takes exactly one register, whatever its size:

| Type | Registers | Notes |
|---|---:|---|
| `bool` | 1 | 0 or 1, nothing else |
| `i8` `u8` `i16` `u16` `i32` `u32` | 1 | Stored extended to 64 bits (sign or zero) |
| `i64` `u64` | 1 | |
| `f32` `f64` | 1 | An `f32` uses the low 4 bytes |
| Reference (class, array, string) | 1 | 64-bit pointer to the object header, or null |
| Weak reference | 1 | Pointer to the header; the weak count keeps it valid |
| Engine object | 1 | 32-bit index + 32-bit generation, resolved by the host |
| Struct | one per scalar field | Flattened in registers; packed in memory (below) |

**Structs are flattened in registers.** A local `Vector3` takes three registers, one per field, and `mover.velocity.y` is simply one of them. A struct that mixes references and scalars has its reference fields in the owned reference area and its scalar fields with the other locals, because each field is an independent register.

**In memory, structs are packed.** Inside objects, arrays, globals and memory views, a struct has its natural packed layout (fields in declaration order, each aligned to its size), so an array of `Vector3` is 12 bytes per element and matches the engine's layout. Field and element instructions convert between the two forms one field at a time.

Why 8-byte registers with flattening, rather than smaller cells:

- Every instruction reads and writes whole registers: no alignment rules and no partially used registers.
- The IL backend maps each register to one local of its type, which is what let IL match C# in the dispatch measurement.
- The space lost by `f32` and `i32` is a few bytes per frame, irrelevant for the scripts Thrud targets.

Small integers are kept extended to 64 bits so that comparisons and conversions need no special cases. Arithmetic on `i8`/`i16`/`u8`/`u16` uses the 32-bit instruction followed by a `Wrap` instruction (`WrapI8`, `WrapU16`…) that the compiler inserts only where the result can leave the range. Operands are 16-bit, so a frame can address 65,536 registers (512 KiB), far above any real function.

## Instruction encoding

Every instruction is **8 bytes**, little-endian, aligned to 8 bytes. **Decided 16 December 2026:** 16-bit opcode and register operands, register machine, compiler-chosen typed instructions. Marc confirmed the 8-byte size after comparing it with Lua's 4-byte instructions, for these reasons:

- Code size does not matter for the scripts Thrud targets: 20,000 instructions are 160 KB instead of 80 KB, and a hot loop of up to ~4,000 instructions still fits in a 32 KB L1 data cache.
- What costs is the number of dispatches. Lua's 7-bit opcode, 8-bit registers (at most 255 per function) and small constants force extra instructions (`EXTRAARG`, constant loads) that a 16/32-bit operand never needs, and flattened structs need more registers than Lua does.
- Aligned 16-bit fields are read with one load each, with no shifting or masking.

| Format | Layout (bits) | Used for |
|---|---|---|
| `ABC` | op 16 · A 16 · B 16 · C 16 | Three registers, or two registers and a 16-bit immediate |
| `ABx` | op 16 · A 16 · Bx 32 | Register and a 32-bit immediate: `i32`/`f32` constant, function or constant index, long jump offset |
| `Ax` | op 16 · (pad 16) · Ax 32 | Unconditional jump |
| `+W` | any of the above, followed by one 8-byte extension word | 64-bit constants, call descriptors, rare operands |

- A is usually the destination, B and C the sources.
- Jump offsets count instructions (8-byte units) relative to the jumping instruction.
- Opcodes are a `ushort` enum. The first ~250 are used by the interpreter; the space above is reserved for superinstructions, debugging and future extensions.
- An extension word is never a valid place to jump to. The verifier checks this; the decoder skips it.

C# representation:

```csharp
[StructLayout(LayoutKind.Explicit, Size = 8)]
public readonly struct Instruction
{
    [FieldOffset(0)] public readonly OpCode Op;
    [FieldOffset(2)] public readonly ushort A;
    [FieldOffset(4)] public readonly ushort B;
    [FieldOffset(6)] public readonly ushort C;
    [FieldOffset(4)] public readonly int Bx;     // overlaps B and C
    [FieldOffset(4)] public readonly float BxF;  // same bits as Bx
}
```

## Instruction set

The full list will live in `src/Thrud.Runtime/Bytecode/OpCode.cs` once implemented; this section fixes the families and their naming. Names are `Operation` + `Type` (+ `Form`). Forms: `K` = immediate constant in C or Bx, `Imm16` = signed 16-bit in C.

### Moves and constants

| Instruction | Effect |
|---|---|
| `Mov A, B` | Copy one register |
| `MovN A, B, C` | Copy C registers (flattened structs without references) |
| `LoadK32 A, Bx` | `r[A] = Bx` (any `i32`, `u32`, `f32`, `bool` bit pattern, extended) |
| `LoadK64 A` +W | `r[A] = W` |
| `LoadConst A, Bx` | Copy a constant from the module constant pool (structs, large values) |
| `Zero A, C` | Set C registers to zero |

### Integer arithmetic (`I32`, `I64`; unsigned where it differs)

`Add` `Sub` `Mul` `Neg` `And` `Or` `Xor` `Not` `Shl` `Shr` (arithmetic) `ShrU` (logical), plus `K` forms (`AddKI32 A, B, imm16`).
`Div` `Rem` exist in signed and unsigned versions (`DivI32`, `DivU32`…).

- Overflow wraps (two's complement). Shift counts are masked to the width (`& 31`, `& 63`).
- Division by zero and `MinValue / -1` raise a trap. The divisor check is one compare per division.

### Floating point (`F32`, `F64`)

`Add` `Sub` `Mul` `Div` `Neg` `Abs` `Sqrt` `Min` `Max` `Floor` `Ceil` `Round` `Trunc`, plus `FmaF32` / `FmaF64` only when the script asks for a fused multiply-add. `F32` is always computed in 32 bits.

### Comparisons and conversions

- `Eq` `Ne` `Lt` `Le` for each numeric type; `LtU` `LeU` for unsigned. Result is a `bool` register. (`Gt`/`Ge` are emitted with swapped operands.)
- Float comparisons follow IEEE 754: any comparison with `NaN` is false except `Ne`.
- `Conv` instructions between every pair of numeric types that need a change of bits: `ConvI32I64`, `ConvF32I32`… Float to integer **saturates** and `NaN` gives 0 (architecture.md).
- `Wrap` instructions for small integers: `WrapI8` `WrapU8` `WrapI16` `WrapU16`.

### Control flow

| Instruction | Effect |
|---|---|
| `Jmp Ax` | Jump |
| `JmpIf A, Bx` · `JmpIfNot A, Bx` | Jump if the `bool` in A is true / false |
| `JmpLtI32 A, B, C` (and `Le`, `Eq`, `Ne`, for `I32`, `I64`, `F32`, `F64`) | Fused compare and jump; C is a signed 16-bit offset |
| `JmpLtKI32 A, B, C` | Same against a small constant B |
| `Switch A, Bx` | Jump table at constant `Bx`: index in A, default when out of range |

**Measured 16 December 2026:** fusing compare and jump saved 19% in the dispatch benchmark, so fused jumps are part of the base set, not an optimization added later.

### Calls

`Call`, `CallHost`, `CallIntrinsic`, `Ret`, `RetVoid`. See [Calls and returns](#calls-and-returns).

### Globals

`LdGlob*` / `StGlob*` by type: `LdGlobI32 A, Bx`. Bx is a byte offset in the instance's global area for that module, where globals are packed like any other memory.

### Objects, arrays and references

See [Objects and reference counting](#objects-and-reference-counting). Families: `New`, `NewArray`, `LdFld*`/`StFld*` by type, `LdElem*`/`StElem*` by type, `ArrayLen`, `ElemPtr`, `LdInd*`/`StInd*`, `RefCopy`, `RefMove`, `RefRelease`, `WeakFromRef`, `WeakUpgrade`, `IsNull`.

### Size of the set and the instruction cache

Counting the typed variants, the base set is around 200 opcodes. A large `switch` does not fill the L1 instruction cache by itself: the cache holds 64-byte lines, and only the handlers a script actually runs are loaded. The jump table is data, not code.

**Measured 16 December 2026** (`benchmarks/Thrud.Benchmarks/Dispatch/LargeSwitchBenchmark.cs`, cloud Intel Xeon 2.3 GHz, .NET 10.0.16; to repeat on Marc's Ryzen): the same loop run by a `switch` of 8 cases and by one of 250 cases (242 synthetic), and a 122-instruction loop body that uses 8 or 120 different opcodes.

| Variant | Result |
|---|---:|
| Loop, 8-case switch | 6.26 ns per iteration |
| Loop, 250-case switch | 5.26 ns per iteration |
| 250 cases, body with 8 different opcodes | 1.43 ns per instruction |
| 250 cases, body with 120 different opcodes | 1.45 ns per instruction |

- The 250-case `switch` is not slower; the difference in the first two rows is code layout, not size.
- Spreading execution over 120 handlers costs nothing measurable: the handler working set fits in L1.
- The JIT compiled the 250-case method with full optimizations (15.6 KB of IL, 12 KB of machine code, about 48 bytes per handler) and kept `ip` and the register pointer in CPU registers throughout.

The real risk in .NET is not the cache but the JIT: above roughly 60,000 bytes of IL or a few thousand basic blocks, it falls back to minimal optimizations, and a very complex method can lose `ip` and `r` to the stack. Rules that follow:

- A handler does one simple thing or calls a non-inlined helper. Allocation, release to zero, host calls and traps are always helpers.
- The interpreter method's IL size and the JIT's output are checked in CI once it exists (a test that fails above a budget, and a disassembly check on release builds).
- If it ever becomes necessary, the set splits in two levels: the hot opcodes in the main `switch`, the rare ones (unusual conversions, debugging, some intrinsics) behind an `Ext` opcode that dispatches to a second `switch` in another method. The common path pays nothing; rare opcodes pay one extra dispatch.
- The measurement must still be repeated with the real handlers on NativeAOT and IL2CPP.

### Superinstructions

New fused instructions are added only when a benchmark shows they pay off, and only if IL translation stays one instruction at a time. Candidates to measure, chosen from what mod scripts do most: `AddKI32` + `JmpLtI32` (loop increment and test), `LdFld` + fused compare and jump (checking an object's field), `CallHost` followed by `RefMove` (an API call returning an object), and only if real scripts show heavy vector math, vector operations such as `a + b * s`.

## Frames and stacks

Each instance owns two unmanaged stacks, allocated once with its limits:

- **Value stack:** the registers of every active frame, contiguous. The frame base is the only pointer the interpreter needs to address registers.
- **Call stack:** one 16-byte record per active call: return instruction pointer, caller frame base offset, function index, flags. Kept apart so frames stay dense and the unwinder can walk calls without decoding frames.

Layout of a function's frame, decided by the compiler and stored in the function descriptor:

```text
 base ─►┌──────────────────────┐
        │ parameters / results │  written by the caller; results overwrite them
        ├──────────────────────┤
        │ owned references     │  zeroed on entry; released on trap
        ├──────────────────────┤
        │ other locals & temps │  not zeroed (the compiler proves definite assignment)
        ├──────────────────────┤
        │ outgoing call window │  arguments for the next call
        └──────────────────────┘◄─ base + frameSize
```

Function descriptor (in the module, 32 bytes):

| Field | Size | Use |
|---|---:|---|
| Code offset | 4 | First instruction |
| Code length | 4 | In instructions |
| Frame size | 2 | Registers |
| Parameter registers | 2 | |
| Result registers | 2 | |
| Owned reference area | 2 + 2 | First register and count |
| Flags | 2 | Leaf, has loops, uses host calls… |
| Max call window | 2 | |
| Name and debug info | 4 + 4 | Indexes into the debug section |

## Calls and returns

Calls use **overlapping windows**, as in Lua: the caller writes the arguments at the start of its outgoing window, and that window becomes the start of the callee's frame. No arguments are copied.

`Call A, Bx`: A = first register of the window, Bx = function index.

1. Push a call record (return IP, caller base).
2. `newBase = base + A`.
3. Check, with one comparison each: `newBase + frameSize ≤ stackEnd` and `depth < maxDepth`. Failure is a `StackOverflow` trap.
4. Zero the owned reference area (usually 0–4 registers).
5. Charge the call to the budget (see [Limits](#limits)).
6. Jump to the callee's first instruction.

`Ret A, C`: copy C registers from `r[A]` to the start of the frame (register 0), pop the record, continue in the caller. The caller finds the results at the start of its window. `Ret` of a single register has a specialized form.

Rules for references across calls (from architecture.md: parameters borrowed, results counted):

- Reference arguments are **borrowed**: the caller keeps its own owned copy elsewhere in its frame and writes only the pointer into the window. The window never owns anything, so it never needs releasing.
- A returned reference arrives **already counted** in the window. The next instruction after the call must be a `RefMove` into an owned register or a `RefRelease`; the compiler always emits one, and the verifier checks it.

**Direct calls only.** Every `Call` names a fixed function, so the IL backend can call the function directly. Function values and closures will use a separate `CallIndirect` when the language needs them.

**Host calls.** `CallHost A, Bx`: Bx indexes the instance's import table, already resolved at load time to a managed C# function pointer (supported by NativeAOT and IL2CPP):

```csharp
delegate*<HostContext*, ulong* /* window */, Status>
```

The generated adapter reads its arguments straight from the window registers and writes results back to them. The interpreter calls it through a small non-inlined helper that holds the `try/catch`, so no exception handling sits inside the interpreter loop. A managed exception becomes a `HostError` trap.

**Intrinsics.** `CallIntrinsic A, Bx`: same convention, for functions supplied by the runtime itself (math, strings, collections). They are trusted and need no sandbox check.

**Entry from the host.** The host calls a script function through a zero-allocation API:

```csharp
Status Instance.Invoke(FunctionHandle f, ReadOnlySpan<ulong> args, Span<ulong> results);
```

Generated typed wrappers (`instance.Call(handle, creature, damage)`) will hide the registers. Re-entrancy is allowed: a host function may call back into the same instance; depth and budget keep counting.

## Structs in registers

- A struct in a frame is a group of registers, one per scalar field (flattened). Field access is register addressing, done by the compiler.
- Copying a struct without references is `Mov` per field, or `MovN` when the fields are contiguous.
- Reference fields of a struct are ordinary owned registers: copying them uses `RefCopy`, and they are released on a trap like any other owned reference. The VM has no per-type copy routine.
- Loading a struct from memory, or storing it, is one field instruction per field. A large struct the compiler does not want to flatten (for example one with dozens of fields) stays in memory and is accessed through a borrowed pointer (`ElemPtr`). This is a compiler decision that does not change the VM.

## Objects and reference counting

**Decided 16 December 2026:** structs by value, reference counting for classes, arrays and strings, weak references for cycles. Object header (16 bytes): strong count, weak count, type, length or flags.

- References are **raw 64-bit pointers** to the header. Bytecode cannot forge them: there is no instruction that turns an integer into a reference.
- `New A, Bx`: allocate an object of type Bx, zeroed, strong count 1, into owned register A.
- `NewArray A, B, Bx`: array of type Bx with length in B. Elements are stored inline after the header.
- `LdFldF32 A, B, C`: `r[A] = *(float*)(r[B] + 16 + C)`, C = byte offset. One version per memory type (`I8` … `F64`, reference) that converts between the packed memory form and a register.
- `LdElemF32 A, B, C`: element C of array B, **with a bounds check** (one unsigned compare against the header length). `LdElemUncheckedF32` when the compiler proves the index valid.
- `ElemPtr A, B, C`: address of an element or field, for passing large structs or for batch views. The pointer is **borrowed**: valid only while the compiler keeps the owner alive.
- `RefCopy A, B` (increment and store, releasing the old value of A), `RefMove A, B` (take without touching counts, B becomes null), `RefRelease A`.
- Releasing to zero puts the object on the instance's pending list. Freeing walks that list, not the recursion, as architecture.md requires.

**Null.** Reference types in the language are non-nullable by default; nullable references (`T?`) and weak upgrades are checked explicitly with `IsNull` or a fused `JmpIfNull`. Field and element instructions do **not** check for null. This relies on the compiler, and on the verifier if bytecode ever comes from outside (see open question 4).

**Memory views.** A view is a 2-register struct `{pointer, length}` over memory that belongs to an array or to the engine. It uses the same element instructions as arrays, with a bounds check. It is the general mechanism for batches: a game that wants a script to process many objects at once can hand it a view over its own buffer, with no copy. It is not the common case for mod scripts.

## Engine calls and batches

The VM side of the engine boundary (architecture.md, "Engine boundary"):

- Imports are resolved **once per instance at load time**, by name and signature, into the import table. A missing import fails the load, not the call.
- `CallHost` is one indirect call; the adapter reads registers directly, so there is no marshalling. For mod scripts this is the hottest path of all, so its cost is measured from the first benchmark.
- **Events:** most mod code runs because the game calls a handler (`on_damaged`, `on_enter`…). Entering the VM must be cheap: no allocation, a call record and a jump.
- **Batched entry:** where a game does want per-object updates, it can call one script function per frame with a view over its data, instead of one call per object.
- Engine objects are 8-byte handles (index + generation). Using a stale handle is detected by the host and becomes a trap, never a read of freed memory.

## Errors

The interpreter never throws. Every failing path sets a **trap** and leaves the loop:

| Trap | Raised by |
|---|---|
| `DivideByZero`, `Overflow` | Integer division |
| `IndexOutOfRange` | Element instructions |
| `NullReference` | Explicit null checks only |
| `BudgetExhausted` | Backward jumps and calls |
| `StackOverflow` | Calls (stack size or depth) |
| `OutOfMemory` | `New`, `NewArray`, intrinsics |
| `HostError` | Host function returned an error or threw |
| `Panic` | The script's own `panic` / `assert` |
| `InvalidHandle` | Engine object no longer exists |

After a trap, the instance **unwinds**: it walks the call stack from the top, releases each frame's owned reference area (using the descriptor), and returns `Status` plus a `TrapInfo` (trap kind, function, instruction offset). Text messages and line numbers are built from the debug section only when the host asks for them, so a trap allocates nothing.

Hot paths have the error check as a predictable branch to a shared exit label; the trap code itself lives in non-inlined helpers so it does not bloat the loop.

## Limits

| Resource | Check | Where |
|---|---|---|
| Instructions | Budget counter | Backward jumps and calls |
| Stack size | `newBase + frameSize ≤ stackEnd` | Calls |
| Call depth | Counter | Calls |
| Heap | Bytes allocated ≤ instance limit | Allocation |

**Budget charging (proposal).** Code without backward jumps or calls runs at most as many instructions as it contains, so only those need charging:

- A **backward jump** subtracts its own distance (the number of instructions in the loop body). The distance is in the instruction, so the charge costs one subtraction and one branch, and needs no extra operand.
- A **call** subtracts a fixed cost.
- When the counter goes below zero, `BudgetExhausted`.

The IL backend can charge exactly the same amounts, since they are constants of the bytecode, which keeps both backends equivalent on when they stop. The budget is not a precise instruction count, but it is deterministic and bounds the work.

Backward jumps and calls are also **safe points**: the full state is in the instance's stacks at that moment, which makes it possible, later, to pause a script there and resume it (coroutines, or spreading work over frames). That is out of scope for the first VM.

## Module format

A module is one binary blob, little-endian, loaded into unmanaged memory and never changed:

| Section | Contents |
|---|---|
| Header | Magic `THRD`, format version, flags, section offsets |
| Types | Struct and class layouts: size, alignment, field offsets, which fields hold references |
| Constants | 64-bit constants, struct constants, jump tables, string literals (UTF-8) |
| Functions | Descriptors (above) |
| Code | All instructions, 8-byte aligned |
| Imports | Host functions: name, signature hash |
| Exports | Functions and globals the host may use: name, index, signature |
| Globals | Size and initial values of the module's global area |
| Debug (optional) | Function names, line table (instruction offset → line), local names |

Loading checks the header and sizes, resolves imports into the instance's table, allocates globals and, for bytecode not produced by our compiler on the same machine, runs the verifier.

## Verification

Mods are distributed as source and compiled at load time (architecture.md), so the verifier is not on the normal path, but the format is designed so that one is possible and linear:

- Every register operand is within the frame, and `MovN`-style ranges fit.
- Every function declares the **kind of each register** (scalar, owned reference, borrowed reference, handle) in its descriptor's debug-independent part; each instruction's operands must match.
- Jumps land on instruction starts within the same function, never on an extension word.
- Calls and imports match their signatures; each call returning a reference is followed by `RefMove` or `RefRelease`.
- Every path ends in `Ret`.

The verifier and the bytecode loader will be fuzzed.

## Debugging

- The debug section maps instructions to source lines and registers to local names.
- **Breakpoints** patch the opcode to `Break` in a per-instance copy of the code that exists only while a debugger is attached. Without a debugger, there is no cost at all: no check in the loop.
- Stepping uses the same mechanism (temporary breakpoints), and the debugger reads the frame through the descriptors.

## Interpreter structure

```csharp
static Status Run(ExecState* s)
{
    Instruction* ip = s->Ip;
    ulong* r = s->Base;         // registers of the current frame
    long budget = s->Budget;
    while (true)
    {
        switch (ip->Op)
        {
            case OpCode.AddI32: r[ip->A] = (ulong)(long)((int)r[ip->B] + (int)r[ip->C]); ip++; continue;
            case OpCode.JmpLtI32:
                if ((int)r[ip->A] < (int)r[ip->B]) {
                    int off = (short)ip->C;
                    if (off < 0 && (budget += off) < 0) goto budgetExhausted;
                    ip += off;
                } else ip++;
                continue;
            // ...
        }
    }
    // shared exits save ip, base and budget back into *s
}
```

- One method, one `switch`, hot locals (`ip`, `r`, `budget`) kept in registers by the JIT. No `try` in this method, because it prevents the JIT from keeping locals in registers.
- Rare and heavy operations (allocation, release to zero, host calls, traps) are non-inlined helpers.
- The state struct `ExecState` is written back only at calls, traps and exits.
- No generics or virtual calls in the loop, so NativeAOT and IL2CPP compile the same code.

## Translation to IL

The IL backend (`Thrud.Jit`) translates each bytecode function to one `DynamicMethod`, only where `RuntimeFeature.IsDynamicCodeCompiled` is true:

- Each register becomes an IL local of its type, which lets the JIT keep it in a CPU register. **Measured 16 December 2026:** in the dispatch loop this matched plain C#.
- The owned reference area stays in the instance's value stack, so unwinding after a trap works the same way for both backends (architecture.md).
- Calls between translated functions are direct IL calls; calls to functions that were not translated go through the interpreter.
- Budget and limit checks are emitted with the same constants as the VM.
- Traps return the same `Status` and `TrapInfo`.

Since every instruction has a fixed meaning and no instruction depends on runtime type information, the translation is a single pass with a register-to-local mapping and no global analysis.

## Benchmarks for the implementation

Roadmap step 2 implements this design with programs written directly in bytecode (through a small assembler) and measures them. Planned programs:

| Program | Stresses |
|---|---|
| Integer loop (existing dispatch benchmark) | Dispatch, fused jumps |
| Recursive Fibonacci | Calls and returns |
| N-body | Floating point, flattened structs |
| Event handlers: thousands of short calls from the host, each calling the game API with object handles | VM entry and exit, `CallHost`, handles |
| String building and comparison | Strings, intrinsics, allocation |
| Dictionary of objects (inventory, quest state) | Collections, reference counting |
| Sieve of Eratosthenes | Arrays and bounds checks |
| Binary trees | Allocation and reference counting |
| Host call loop | Cost of `CallHost` |

Each is compared with plain C# and with Lua 5.4 (see open question 6), on CoreCLR and NativeAOT. GDScript and IL2CPP are measured in the engine prototype (roadmap step 4).

## Implementation order (roadmap step 2)

1. `Instruction`, `OpCode`, module format, a builder API and a disassembler.
2. A text assembler for tests and benchmarks.
3. Interpreter: scalars, control flow, calls, budget, traps.
4. Instance: stacks, limits, globals, host imports, `Invoke`.
5. Benchmarks against C# and Lua; repeat the dispatch measurement with the full opcode count.
6. Heap, objects, arrays, strings and reference counting (needed for the sieve, binary trees, strings and dictionaries). Given the target workload, this step must not slip.
7. Verifier (can wait until external bytecode is needed).

## Changes to architecture.md

- Structs are flattened in registers and packed in memory.
- Engine math types are ordinary structs with no instructions of their own (decided).
- The budget is charged by backward-jump distance and per call, rather than "per block" (open question 2).

## Open questions

1. **Structs in registers.** Flattened, one register per field (recommended: every value is one register, simple VM and IL) or packed into consecutive registers (fewer registers for small fields, but field access needs extra instructions).
2. **Budget charging.** By backward-jump distance plus a fixed cost per call (recommended: no extra instruction or operand) or an explicit `Tick` instruction at each loop header (exact, but one more dispatch per iteration).
3. **Running out of budget.** Abort the call (recommended for the first VM) or pause and resume later. The design keeps the second possible.
4. **Null checks.** No null checks on non-nullable references (recommended: relies on the compiler) or a check on every field and element access (safer against compiler bugs, costs a compare per access).
5. **Reference representation.** Raw 64-bit pointers (recommended: fastest) or 32-bit offsets into the instance's heap (half the size, a heap that can move, one addition per access).
6. **Lua for comparison.** Real Lua 5.4 called in-process through KeraLua/NLua (recommended: measures the real C interpreter) or a separate `lua` process timed externally.
