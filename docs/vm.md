# Thrud VM and bytecode

Draft, last updated 16 December 2026. Everything is a **proposal** unless marked **decided** or **measured**. The decisions taken on the open questions are listed at the end. The opcode-by-opcode reference is [opcodes.md](opcodes.md).

**Implemented 16 December 2026** (roadmap step 2) in `src/Thrud.Runtime/Vm` and `src/Thrud.Runtime/Bytecode`. The text describes what the code does; what is designed but not implemented yet says so, and [What the implementation changed](#what-the-implementation-changed) lists the differences with the first design.

This document was written before implementing the VM (roadmap step 1). It refines the "Bytecode and VM" section of [architecture.md](architecture.md); where the two differ, this document is newer and the difference is listed under [Changes to architecture.md](#changes-to-architecturemd).

## Goals

1. **Speed without type checks.** The compiler chooses an instruction per type. The interpreter never inspects a value's type.
2. **No allocation while running.** The interpreter loop allocates no managed memory, boxes nothing and throws no exceptions.
3. **Portable.** Pure .NET 10, unsafe code allowed, no dynamic code, so it runs the same on CoreCLR, NativeAOT and other ahead-of-time toolchains.
4. **Sandboxed.** Every resource a script can consume (instructions, heap, stack, call depth) has a limit checked by the VM.
5. **Same result as IL and C#.** Every instruction has exact semantics that the other two backends can reproduce.
6. **Translatable to IL** one instruction at a time, without analysis the VM does not need.

## Target workload

**Decided 16 December 2026:** the VM is designed for the scripts that users and modders write, not around math types. Thrud plays the role of a modding and level scripting language: event handlers, rules, quests, dialogue, AI decisions, level triggers. That code is dominated by:

- calls into the host's API, mostly with host objects as arguments;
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

- A **module** is the output of compiling one script. Its code is shared by every instance that loads it, and stays in memory until the module is disposed and the last of those instances is closed.
- An **instance** is a sandbox: its own memory, limits and globals. An untrusted package is usually one instance; a program may put all its own scripts in one.
- The **interpreter** is stateless. Everything it needs is in unmanaged memory owned by the instance, so a trap or a budget stop leaves a state that can be inspected, unwound, or (later) resumed.

## Type model: value types and reference types

**Decided 16 December 2026** (Marc): to the script writer everything is an object, with methods, properties, constructors and interfaces. Internally, every type is either a **value type** or a **reference type**, as `struct` and `class` in C#.

| | Value types | Reference types |
|---|---|---|
| Declared with | `struct`, and every primitive (`bool`, integers, floats, `char`, host handles) | `class`, arrays, strings, closures' environments |
| Storage | Inline: flattened in registers, packed in memory | On the instance's heap, behind a 64-bit pointer |
| Header | None | 16 bytes: counts, type, length or flags |
| Copy | Copies the value | Copies the reference (counted) |
| Lifetime | The variable or field that holds it | Reference counting, weak references for cycles |
| Equality | By value (fields), unless the type defines `==` | By identity, unless the type defines `==` |
| Methods | Yes, dispatched statically | Yes, static or virtual |
| Inheritance | No (decided 16 December 2026): interfaces and composition only | Single inheritance |
| Interfaces | Yes | Yes |
| As an interface value | Boxed: `Box` copies it into a heap object | Directly: the reference |
| Null | Never (`T?` is a value plus a flag) | Only `T?`, and weak references |

How object-oriented features map to the VM for value types:

- **Methods** are functions whose first parameters are the flattened fields of `this`, by value. Calls are always `Call`: no vtable, no header.
- **Mutating methods** (that change `this`) receive `this`'s fields and return them updated, copy-in copy-out as Swift's `inout`. The compiler writes them back to the register, field or element they came from. No pointer into registers is ever needed.
- **Primitives are objects too**: `x.abs()` on an `i32` is a `Call` to a function of the standard library, or a single opcode when one exists (`AbsF32`).
- **Interfaces** are implemented by value types like by classes. Code that is generic over an interface (`fn f<T: Damageable>(x: T)`) is **monomorphized**: compiled once per concrete type, with static calls and no boxing. Only when a value type is stored as an interface value (`let d: Damageable = health`) is it boxed, which allocates. The compiler reports every boxing, so it never happens unnoticed in a frame.
- A boxed value is an ordinary heap object of a compiler-generated reference type with the same fields and the itables of the value type's interfaces. The compiler makes it with `New` and a store for each field; `Box` does both when the fields are in adjacent registers. Unboxing is `CheckType` followed by field loads, and produces a copy.

### Nullable types

**Decided 16 December 2026** (Marc): every type, value or reference, has a nullable version `T?` that is a different type from `T`.

- **Nullable references** have the same representation as non-nullable ones: a pointer, with 0 for null. `T` to `T?` costs nothing; the difference is enforced by the compiler. Field and element instructions only ever receive non-nullable references, which is why they need no null check.
- **Nullable value types** are a presence flag plus the value, like C#'s `Nullable<T>`. In registers the flag is one extra `bool` register before the flattened fields; in memory it is one byte before the packed value, with the value's alignment.
- **No flag where 0 already means none:** host handles, function values (function pointer 0) and interface values (object 0) use the same space when nullable.
- **Opcodes:** tests and `if let`/`?.`/`??` use `JmpIfNull`, `JmpIfNotNull`, `IsNull`, `JmpIf` and `JmpIfNot` on the pointer or the flag. Force-unwrap `x!` is `CheckNotNull`, which traps with `NullReference` when the register is 0; it works on every representation because all of them use 0 for none. That is the only opcode specific to nullability.
- Boxing a `T?` gives null when it has no value, as in C#.

## Values and registers

A frame is an array of **8-byte registers** (architecture.md). Every scalar value takes exactly one register, whatever its size:

| Type | Registers | Notes |
|---|---:|---|
| `bool` | 1 | 0 or 1, nothing else |
| `i8` `u8` `i16` `u16` `i32` `u32` | 1 | Low 4 bytes; high 4 bytes zero |
| `i64` `u64` | 1 | |
| `char` | 1 | 32-bit Unicode scalar value (0–0x10FFFF, no surrogates); low 4 bytes |
| `f32` `f64` | 1 | An `f32` uses the low 4 bytes |
| Reference (class, array, string) | 1 | 64-bit pointer to the object header, or null |
| Weak reference | 1 | Pointer to the header; the weak count keeps it valid |
| Host object | 1 | 32-bit index + 32-bit generation, resolved by the host |
| Struct | one per scalar field | Flattened in registers; packed in memory (below) |

**Structs are flattened in registers.** A local `Vector3` takes three registers, one per field, and `mover.velocity.y` is simply one of them. A struct that mixes references and scalars has its reference fields in the owned reference area and its scalar fields with the other locals, because each field is an independent register.

**In memory, structs are packed.** Inside objects, arrays, globals and memory views, a struct has its natural packed layout (fields in declaration order, each aligned to its size), so an array of `Vector3` is 12 bytes per element and can match a host's layout. Field and element instructions convert between the two forms one field at a time.

Why 8-byte registers with flattening, rather than smaller cells:

- Every instruction reads and writes whole registers: no alignment rules and no partially used registers.
- The IL backend maps each register to one local of its type, which is what let IL match C# in the dispatch measurement.
- The space lost by `f32` and `i32` is a few bytes per frame, irrelevant for the scripts Thrud targets.

32-bit values (`i32`, `u32`, `f32`, `bool`) live in the low 4 bytes of a register; every instruction that writes one zeroes the high 4 bytes, and readers ignore them. Because of that, addition, subtraction, multiplication, bitwise operations and equality are shared by signed and unsigned types, and only division, remainder, right shift, ordering and conversions come in signed and unsigned versions. Small integers (`i8`/`i16`/`u8`/`u16`) are kept as valid 32-bit values; their arithmetic uses the 32-bit instruction followed by a `Wrap` instruction (`Wrap8S`, `Wrap16U`…) that the compiler inserts only where the result can leave the range. Operands are 16-bit, so a frame can address 65,536 registers (512 KiB), far above any real function.

## Instruction encoding

Every instruction is **8 bytes**, little-endian, aligned to 8 bytes. **Decided 16 December 2026:** 16-bit opcode and register operands, register machine, compiler-chosen typed instructions. Marc confirmed the 8-byte size after comparing it with Lua's 4-byte instructions, for these reasons:

- Code size does not matter for the scripts Thrud targets: 20,000 instructions are 160 KB instead of 80 KB, and a hot loop of up to ~4,000 instructions still fits in a 32 KB L1 data cache.
- What costs is the number of dispatches. Lua's 7-bit opcode, 8-bit registers (at most 255 per function) and small constants force extra instructions (`EXTRAARG`, constant loads) that a 16/32-bit operand never needs, and flattened structs need more registers than Lua does.
- Aligned 16-bit fields are read with one load each, with no shifting or masking.

**Struct, not `ulong` with shifts (measured 16 December 2026, Ryzen 7 9800X3D).** Marc asked whether reading the instruction once as a `ulong` and extracting the operands with shifts would be faster. The struct is only a name for parts of the 8 bytes: in the JIT's output each operand is a single `movzx reg, word ptr [ip+n]`. The whole VM was built both ways and the nine programs run alternately, four times each: with `ulong` eight programs were 6–11% slower and the integer loop tied. The struct stays.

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

The exact reference, opcode by opcode (ID, name, format, operands, semantics, traps), is **[opcodes.md](opcodes.md)**: 311 opcodes in 20 families. **Approved by Marc on 16 December 2026** as the set to implement. This section explains how the set is organized.

| Family | Count | Notes |
|---|---:|---|
| Control flow and calls | 17 | `Jmp`, `JmpIf`, `JmpIfNull`, `Switch`, `Call`, `CallHost`, `CallIntrinsic`, `Ret`, `Throw`, `Rethrow`, `Panic`… |
| Moves and constants | 7 | `Mov`, `MovN`, `LoadK32`, `LoadK64` (+W)… |
| 32-bit and 64-bit integers | 29 + 23 | Wrapping arithmetic, `S`/`U` variants only where signedness matters, `K` forms with a 16-bit constant, `Wrap` and `DivS8`/`DivS16` for small integers |
| 32-bit and 64-bit floats | 15 + 15 | IEEE 754, no implicit FMA, `Min`/`Max` with defined NaN and −0 behavior |
| Comparisons | 21 | Produce a `bool`; `Gt`/`Ge` are emitted with swapped operands |
| Compare and jump | 30 | Fused, 16-bit offset; `K` forms against a constant; float `NotLt`/`NotLe` because of NaN |
| Conversions | 26 | Float to integer saturates, NaN gives 0; `Sat8S`… clamp to small integer ranges; `CheckChar` validates a `char` |
| Memory: globals, fields, elements, pointers | 14 + 16 + 14 + 15 | Same shape in every mode: six loads by width, owned and borrowed reference loads, four stores by width, reference store, and an address instruction |
| References and objects | 15 | `RefCopy`, `RefMove`, `RefRelease`, `CheckNotNull`, weak references, `New`, `NewArray`, `ArrayLen`, `LoadStr`, `Utf8Next` |
| Inheritance and interfaces | 6 | `CallVirt`, `CallIface`, `IsType`, `IsIface`, `Box`, `CheckType` |
| Function values | 4 | `LoadFunc`, `LoadHostFunc`, `CallFunc`, `LdEnv` |
| Coroutines | 3 | `CoCreate`, `CoResume`, `Yield` |
| Modules and generics | 7 | `ExtGlobPtr`, `LoadType`, `LdTypeArg`, `NewDyn`, `NewArrayDyn`, `IsTypeDyn`, `CheckTypeDyn` |

Naming: operation, then `S`/`U` if signedness matters, then the width or type (`DivS32`, `AddF64`, `LdFld16U`). A `K` after the operation means a constant operand (`AddK32`, `JmpLtSK32`).

IDs are dense so that the `switch` compiles to one jump table. They are not stable until the module format reaches version 1.

**Measured 16 December 2026:** fusing compare and jump saved 19% in the dispatch benchmark, so fused jumps are part of the base set, not an optimization added later.

Elements are always bounds-checked in this first set. Unchecked variants, for indexes the compiler proves valid, are a candidate superinstruction to add once benchmarks show the check matters.

### Size of the set and the instruction cache

Counting the typed variants, the base set is around 200 opcodes. A large `switch` does not fill the L1 instruction cache by itself: the cache holds 64-byte lines, and only the handlers a script actually runs are loaded. The jump table is data, not code.

**Measured 16 December 2026** (`benchmarks/Thrud.Benchmarks/Dispatch/LargeSwitchBenchmark.cs`, cloud Intel Xeon 2.3 GHz and Ryzen 7 9800X3D, .NET 10.0.16): the same loop run by a `switch` of 8 cases and by one of 250 cases (242 synthetic), and a 122-instruction loop body that uses 8 or 120 different opcodes.

| Variant | Xeon | Ryzen |
|---|---:|---:|
| Loop, 8-case switch, per iteration | 6.26 ns | 3.53 ns |
| Loop, 250-case switch, per iteration | 5.26 ns | 4.03 ns |
| 250 cases, body with 8 different opcodes, per instruction | 1.43 ns | 0.89 ns |
| 250 cases, body with 120 different opcodes, per instruction | 1.45 ns | 0.90 ns |

- The 250-case `switch` is faster on one machine and 14% slower on the other, so its size is not what decides; code layout is the likely cause, but this was not proved.
- Spreading execution over 120 handlers costs nothing measurable: the handler working set fits in L1.
- The JIT compiled the 250-case method with full optimizations (15.6 KB of IL, 12 KB of machine code, about 48 bytes per handler) and kept `ip` and the register pointer in CPU registers throughout.

The real risk in .NET is not the cache but the JIT: above roughly 60,000 bytes of IL or a few thousand basic blocks, it falls back to minimal optimizations, and a very complex method can lose `ip` and `r` to the stack. Rules that follow:

- A handler does one simple thing or calls a non-inlined helper. Allocation, release to zero, host calls and traps are always helpers.
- The interpreter method's IL size and the JIT's output are checked in CI once it exists (a test that fails above a budget, and a disassembly check on release builds).
- If it ever becomes necessary, the set splits in two levels: the hot opcodes in the main `switch`, the rare ones (unusual conversions, debugging, some intrinsics) behind an `Ext` opcode that dispatches to a second `switch` in another method. The common path pays nothing; rare opcodes pay one extra dispatch.
- With the real 282 handlers, RyuJIT compiles `Interpreter.Run` with full optimizations to 11,567 bytes, and `ip`, the register pointer, the call record, the module and the budget stay in CPU registers; with the 28 of `checked` it is 13,010 bytes (**measured 21 December 2026**), and no program got slower. All handlers share one indirect jump. NativeAOT is measured below.
- **Where the code is.** `Interpreter.Run` must begin at a multiple of 64 bytes, the size of the lines in which the processor reads code. .NET only promises 32, and at the other half of the addresses scripts are 8 % slower on average and up to 1.5 times ([benchmarks.md](benchmarks.md#translated-to-il)). **Implemented 22 December 2026:** creating the first instance compiles the method, after as many small methods as are needed for the next free place to be a good one (`InterpreterPlacement`, on x64). This also takes the 15 ms of compiling it out of the first call to a script. If another thread compiles something at that moment it can fail, and only the speed changes. On NativeAOT the place is decided when the game is built.

### Superinstructions

New fused instructions are added only when a benchmark shows they pay off, and only if IL translation stays one instruction at a time. Candidates to measure, chosen from what scripts that extend a program do most: `AddK32` + `JmpLtS32` (loop increment and test), `LdFld` + fused compare and jump (checking an object's field), `CallHost` followed by `RefMove` (an API call returning an object), and only if real scripts show heavy vector math, vector operations such as `a + b * s`.

## Frames and stacks

Each instance owns two unmanaged stacks, allocated once with its limits:

- **Value stack:** the registers of every active frame, contiguous. The frame base is the only pointer the interpreter needs to address registers.
- **Call stack:** one 32-byte record per active call: return instruction pointer, function, caller's frame base and the environment of a function value (null for `Call`). The low 3 bits of the return pointer mark the records that need more work on return: entry from the host, change of stack chunk and end of a coroutine. Kept apart so frames stay dense and the unwinder can walk calls without decoding frames.

Layout of a function's frame, decided by the compiler and stored in the function descriptor:

```text
 base ─►┌──────────────────────┐
        │ parameters / results │  written by the caller; results overwrite them
        ├──────────────────────┤
        │ owned references     │  strong, then weak; zeroed on entry, released on exit
        ├──────────────────────┤
        │ memory area          │  address-taken locals, packed; zeroed on entry
        ├──────────────────────┤
        │ other locals & temps │  not zeroed (the compiler proves definite assignment)
        ├──────────────────────┤
        │ outgoing call window │  arguments for the next call
        └──────────────────────┘◄─ base + frameSize
```

The window must be last: a callee's frame starts at the window and overwrites everything after it. (The first design had the memory area after it, and calls destroyed it.)

A function in the module file has its name, flags (`Public`, `Coroutine`, `Internal`), signature, position and length of its code, the size of each part of the frame, the offsets of the references inside the memory area and its exception handlers. The linker turns it into a `RuntimeFunction` in unmanaged memory, with pointers instead of indexes.

## Calls and returns

Calls use **overlapping windows**, as in Lua: the caller writes the arguments at the start of its outgoing window, and that window becomes the start of the callee's frame. No arguments are copied.

`Call A, Bx`: A = first register of the window, Bx = function index.

1. Push a call record (return IP, caller base, environment).
2. `newBase = base + A`.
3. Check, with one comparison each: `newBase + frameSize ≤ stackEnd` and `depth < maxDepth`. Failure is a `StackOverflow` trap.
4. Zero the owned reference area (usually 0–4 registers).
5. Charge the call to the budget (see [Limits](#limits)).
6. Jump to the callee's first instruction.

`Ret A, B`: copy B registers from `r[A]` to the start of the frame (register 0), release the owned reference area (strong, then weak), pop the record, continue in the caller. The caller finds the results at the start of its window. `Ret1` and `Ret0` are the one-result and no-result forms. Because `Ret` releases the owned area itself, the compiler emits no `RefRelease` before returning, and a reference being returned is first taken out of the owned area with `RefTake`. (`RefMove` does not work for that: it releases what its destination held, and a window register may hold anything.)

Rules for references across calls (from architecture.md: parameters borrowed, results counted):

- Reference arguments are **borrowed**: the caller keeps its own owned copy elsewhere in its frame and writes only the pointer into the window. The window never owns anything, so it never needs releasing.
- A returned reference arrives **already counted** in the window. It must be moved to an owned register (`RefMove`, `WeakMove`), released or returned before any instruction that can fail, because unwinding only knows the owned area; the verifier checks it.

**Direct calls first.** `Call` names a fixed function, so the IL backend can call it directly; the compiler uses it for every non-virtual method and for virtual methods it can resolve statically (sealed classes, final methods, known dynamic type). Dynamic dispatch uses `CallVirt` and `CallIface`, and function values use `CallFunc`, below.

**Host calls.** `CallHost A, Bx`: Bx indexes the instance's import table, already resolved at load time to a managed C# function pointer (supported by NativeAOT and ahead-of-time toolchains):

```csharp
delegate*<HostContext*, ulong* /* window */, Status>
```

The generated adapter reads its arguments straight from the window registers and writes results back to them. The interpreter calls it through a small non-inlined helper that holds the `try/catch`, so no exception handling sits inside the interpreter loop. A managed exception becomes a `HostError` trap.

**Intrinsics.** `CallIntrinsic A, Bx`: same convention, for functions supplied by the runtime itself (math, strings, collections). They are trusted and need no sandbox check.

**Entry from the host.** The host calls a script function through a zero-allocation API:

```csharp
Status Instance.Invoke(FunctionHandle f, ReadOnlySpan<ulong> args, Span<ulong> results);
```

Generated typed wrappers (`instance.Call(handle, creature, damage)`) will hide the registers. Re-entrancy is allowed: a host function may call back into the same instance; depth and budget keep counting, and there is a limit of 100 nested entries, because each one uses the .NET stack.

An entry costs about 10 ns, so what it asks of .NET shows. **Implemented 22 December 2026:** whether another thread has left objects to release (`ReleaseDeferred`) is a flag, not a question to the queue; and the limit of the .NET stack is asked once per thread and remembered, since a stack does not move.

## Structs in registers

- A struct in a frame is a group of registers, one per scalar field (flattened). Field access is register addressing, done by the compiler.
- Copying a struct without references is `Mov` per field, or `MovN` when the fields are contiguous.
- Reference fields of a struct are ordinary owned registers: copying them uses `RefCopy`, and they are released on a trap like any other owned reference. The VM has no per-type copy routine.
- Loading a struct from memory, or storing it, is one field instruction per field. A large struct the compiler does not want to flatten (for example one with dozens of fields) stays in memory and is accessed through a borrowed pointer (`GlobPtr`, `FldPtr`, `ElemPtr`). This is a compiler decision that does not change the VM.

## Objects and reference counting

**Decided 16 December 2026:** structs by value, reference counting for classes, arrays and strings, weak references for cycles. Object header (16 bytes): strong count, weak count, type, length or flags.

- References are **raw 64-bit pointers** to the header. Bytecode cannot forge them: there is no instruction that turns an integer into a reference.
- `New A, Bx`: allocate an object of type Bx, zeroed, strong count 1, into owned register A.
- `NewArray A, B, Bx`: array of type Bx with length in B. Elements are stored inline after the header.
- `LdFld32 A, B, C`: `r[A] = *(u32*)(r[B] + 16 + C)`, C = byte offset. One version per memory width (8, 16, 32, 64 bits, signed or unsigned where it matters) plus reference loads and stores; they convert between the packed memory form and a register.
- `LdElem32 A, B, C`: element C of array B, **with a bounds check** (one unsigned compare against the header length).
- `ElemPtr A, B, C`: address of an element or field, for passing large structs or for batch views. The pointer is **borrowed**: valid only while the compiler keeps the owner alive.
- `RefCopy A, B` (increment and store, releasing the old value of A), `RefMove A, B` (take without touching counts, B becomes null), `RefRelease A`.
- Releasing to zero puts the object on the instance's pending list. Freeing walks that list, not the recursion, as architecture.md requires. An object without references inside, such as a string, is freed at once.
- **The size of the block is worked out once per type** (`SizeClass`, in its descriptor), so creating an object takes the first free block of that list and freeing it puts it back. Arrays, strings and objects of more than 2 KiB work it out each time. **Implemented 22 December 2026.**

**Null.** Reference types in the language are non-nullable by default; nullable references (`T?`) and weak upgrades are checked explicitly with `IsNull` or a fused `JmpIfNull`. Field and element instructions do **not** check for null. This relies on the compiler, and on the verifier if bytecode ever comes from outside (see open question 4).

**Memory views.** A view is a 2-register struct `{pointer, length}` over memory that belongs to an array or to the host. It uses the same element instructions as arrays, with a bounds check. It is the general mechanism for batches: a host that wants a script to process many objects at once can hand it a view over its own buffer, with no copy. It is not the common case.

## Classes, inheritance and interfaces

**Decided 16 December 2026:** single inheritance for classes, plus interfaces (Marc's choice).

- **Type descriptors.** The header's type field is an index into the instance's type table. Each class descriptor holds its vtable, its depth in the hierarchy, its ancestors indexed by depth, and its list of implemented interfaces with one itable each. Descriptors are built at load time in unmanaged memory and never change.
- **Field layout.** A subclass places its own fields after its parent's, so a parent's field offsets stay valid and `LdFld`/`StFld` need nothing new.
- **Methods.** A method is a function whose first parameter is `this`, borrowed. Non-virtual calls, and virtual calls the compiler can resolve, use `Call`. Others use `CallVirt A, B, C`: the function is `typeOf(r[A]).vtable[B]`, two loads more than `Call`. C is the class that the compiler knows for the object; the interpreter does not read it, and the IL backend uses it to know [which functions can run](#virtual-calls).
- **Interfaces as single references** (decided 17 December 2026, Marc). A value of interface type is only the reference to the object, one register, so converting to an interface emits nothing, an interface fits wherever a reference does, and variance can turn `Source<Orc>` into `Source<Damageable>` for free. `CallIface A, B, C` calls method slot C of interface B. Each module keeps one cache per interface with the last type seen and its itable: when the type repeats, the call costs one comparison more than `CallVirt`; otherwise it searches the type's short interface list and replaces the cache. This replaces the first design, fat values of two registers (object and itable) built with a `ToIface` instruction; see the measurements below.
- **Type tests.** `IsType` (and `CheckType`, which traps with `InvalidCast`) are constant time: compare the ancestor at the target's depth. `IsIface` searches the short interface list.

## Properties, constructors, enums and references

How these language features map to the VM (**decided 16 December 2026**, Marc):

- **Properties** are methods: a getter function and a setter function, called with `Call`, `CallVirt` or `CallIface` like any method, so they can be virtual and part of interfaces. An auto-property has a hidden backing field. The compiler inlines trivial getters and setters of non-virtual properties, which leaves a single `LdFld`/`StFld`. No opcodes.
- **Constructors** are functions. For a class: `New` (zeroed object) followed by `Call` to the constructor with the object as `this`; the order in which a constructor assigns its fields and calls its parent's is fixed by the compiler ([language.md](language.md#order-of-construction)) and needs nothing from the VM. For a struct: a function that returns the flattened fields. Static constructors run once per instance, when the module is loaded. No opcodes.
- **Enums** (decided: cases can carry data, as in Swift and Rust). An enum is a value type.
  - Without data, it is its integer tag: integer opcodes and `Switch`, flags included.
  - With data, it is the tag plus the fields of its cases. In registers every case's fields are flattened one after another, with no overlap, so a reference field always has its own owned register (zero when its case is not active) and unwinding stays simple. In memory, scalar fields of different cases share the same bytes; reference fields never share bytes with anything else, for the same reason.
  - `match` is `Switch` on the tag, then ordinary register or field access. No new opcodes.
  - An enum whose cases refer to the enum itself (a tree, a list) needs a reference somewhere, as in Rust: the recursive case holds a class or an array.
- **`ref`, `in` and `out`** are borrowed pointers, read and written with the `Ind` family. A pointer can point to a field (`FldPtr`), an element (`ElemPtr`), a global (`GlobPtr`) or a local (`FramePtr`). Locals whose address is taken live in the frame's **memory area**, packed like heap memory, so a pointer has the same layout whatever it points to. The compiler enforces C#'s safety rules: a reference never outlives what it points to, is never stored in the heap, and keeps the owner of a field or element alive while it exists. `in` is read-only and `out` must be assigned before returning, both checked by the compiler.

## Function values and closures

**Decided 16 December 2026** (Marc: plain functions used as values should not be objects):

- A function value is two registers: a pointer to the function descriptor and an **environment**, a strong reference to the captured data, or null for a plain function. A plain function used as a value allocates nothing.
- `LoadFunc` loads the function pointer; the environment is set with `ZeroN` (plain function) or `RefCopy`/`RefMove` (closure).
- `CallFunc A, B` calls the value in `r[B]`/`r[B+1]`. The environment goes into the call record, not into the arguments, so a plain function and a closure with the same parameters have the same signature and are interchangeable. `Call` sets the environment to null.
- Inside a closure, `LdEnv` gives the environment as a borrowed reference; captured variables are its fields (`LdFld`/`StFld`).
- A bound method (`enemy.attack` used as a callback) is a small compiler-generated closure whose environment is the object.
- **Game functions as values.** `LoadHostFunc` loads the descriptor of an import, marked as a host function. `CallFunc` checks that mark with one predictable branch and, for a host function, calls its adapter as `CallHost` does. The host can also return such function values from its API (a registered handler, for example). Scripts can only obtain descriptors of imports the game granted.

## Coroutines

**Decided 16 December 2026** (Marc): stackful coroutines, so that a script can wait (`wait(2.0)`, wait for an event) in the middle of any nested call and resume in a later frame.

### Representation

- A coroutine is a reference-type object that owns a **value stack and a call stack of its own**. The interpreter already reads every register through `base` and keeps the stacks in `ExecState`, so switching coroutine is swapping those pointers: no copying, no OS thread, no .NET `async`.
- `CoCreate` makes one from a function value and its arguments; `CoResume` runs it until it yields or finishes; `Yield` suspends it, passing values both ways. References that come out of a coroutine carry a count, like results; those sent into it are borrowed, like arguments. The values of the first resume are ignored, because no `Yield` is waiting for them: the arguments go in `CoCreate`. Waiting is a `Yield` to the [scheduler](#the-scheduler), which resumes the coroutine when it is due.
- Stacks are made of **chunks** (start at 1 KiB, double up to 64 KiB, then 64 KiB each) taken from a per-instance pool. A frame never spans two chunks, so registers stay contiguous and `FramePtr` pointers stay valid: nothing is ever moved.
- **Cancelling** (`coroutine.cancel (ref) -> ()`, implemented 22 December 2026) ends a suspended coroutine: its frames are unwound from where it waits, and the handlers without a type, those of `finally`, run on its own stack, as if whoever cancels had called them. Handlers of a class do not see it. One that has ended stays as it is; one that is running, or waiting for another that it resumed, raises `InvalidCoroutine`, unless it is of [the scheduler](#the-scheduler). If a handler throws, that exception replaces the cancellation and comes out of the call. `coroutine.state (ref) -> (i32)` gives 2 for one that has ended.
- A coroutine that is **released** without cancelling it runs no handlers: only its references are released.
- A finished or released coroutine unwinds its frames (releasing their references) and returns its chunks to the pool. Coroutines count towards the instance's memory limit and have their own depth limit.

### The scheduler

**Implemented 22 December 2026.** Each instance has one, and it is part of the VM: the host only calls `Instance.RunFrame(seconds, realSeconds)` once per frame, on the thread that owns the instance, with the time of the game (0 during a pause) and the real time since the last one.

- **`coroutine.start`** gives a coroutine that has not begun to the scheduler, which keeps a count on it until it ends, and runs it until its first wait. The host does the same with `Instance.Start`. A scheduled coroutine is resumed only by the scheduler: `CoResume` raises `InvalidCoroutine`.
- **A wait is a `Yield` without values.** Alone, it waits for the next frame. Before it, an intrinsic says until when: `coroutine.wait_frames`, `wait_time`, `wait_real_time`, `wait_event` or, for the end of others, `await` for each and `wait_ends (bool) -> (bool)`, which takes whether it waits for all of them or for any, and gives whether there is still something to wait for. `wait_time` with one of the last two is a limit. `coroutine.woken` then says what ended the wait: the position of the coroutine, 0 for an event, or −1 when the time passed.
- **The lists are inside the coroutines,** so waiting allocates nothing: linked lists for the next frame and for those woken, and pairing heaps, ordered by when each is due and then by who asked first, for frames, game time and real time. A frame does not look at those that are not due. Only waiting for another coroutine takes a small block for each one, from the heap of the instance.
- **The order in a frame:** those waiting for the next frame, frames, game time and real time, and then those woken by an event or by the end of another. Those woken during a call from the host run when the outermost call ends, so they go on in the same frame, after all the subscribers.
- **Budget.** Each due coroutine has its own. The woken ones share one, so that two that wake each other cannot hold the frame; what is left goes on the next time. The first stretch, in `coroutine.start`, uses the budget of its caller.
- **What it ends with** stays in the coroutine: its results, which `coroutine.values` gives the address of, or its exception. `coroutine.outcome` is 0 while it has not ended, 1 with results, 2 with an exception and 3 when it was cancelled or a limit stopped it; `coroutine.check` raises the exception, or `Cancelled`.
- **Exceptions that nobody sees** go to `Instance.CoroutineFailed` at the end of the frame or call, unless by then someone has waited for the coroutine or read its exception. Any other stop, such as the budget, goes there at once.
- **Cancelling** one that waits takes it out of its queue, runs its `finally` handlers at once and wakes whoever waits for it, with outcome 3. An exception from those handlers comes out of `coroutine.cancel`, and the coroutine still counts as cancelled. One that is running, itself or because it started what cancels it, is only marked: it ends when it next suspends, or normally if it returns before. Then nobody is there to take an exception of its handlers, so the coroutine ends with it.
- **An event** wakes with an ordinary subscriber, a function whose environment is the coroutine: `coroutine.wake` keeps the parameters of that function in the coroutine and puts it in the list of the woken.

### Performance analysis

| Where | Cost | Why |
|---|---|---|
| Code that never suspends | **None** | The call path keeps its single check `newBase + frameSize ≤ chunkEnd`; running out of a chunk takes the slow path that today raises `StackOverflow` and will link a new chunk instead |
| Calls on a chunk boundary | Small, rare | The emptied chunk is kept as the next one (one cached chunk per stack), so a loop that calls across the boundary does not allocate and free each time (Go's "hot split" problem) |
| `Yield` / `CoResume` | About a call each | Save three pointers, load three |
| `CoCreate` | One object plus a chunk from the pool | Pool reuse means no allocation in steady state |
| Memory | 1 KiB minimum per live coroutine | 1,000 waiting NPC scripts ≈ 1 MiB |

Three real limitations, and how the design deals with them:

1. **The IL and C# backends cannot suspend.** Code they generate runs on the .NET stack, which cannot be saved and restored without .NET's own state machines. So functions that can suspend are **marked** in the language (`co fn`, syntax to be settled; marking **decided 16 December 2026**): only a `co fn` may yield or call another `co fn`, and the compiler knows statically which code may suspend. Every other function is compiled to IL or C# as usual. `co fn` functions run on the VM (later the IL and C# backends could turn them into state machines, which the marking also makes possible). Calls between `co fn` functions are ordinary calls on the coroutine's stack: no `await` at each call, and the stack is still a real stack. The verifier rejects a direct call from another function to a `co fn`, but a virtual call or a function value can still reach one, so `Yield` also checks that every active function of the coroutine is a `co fn`, and raises `InvalidCoroutine` otherwise (**decided 21 December 2026**). The rule is the same on every backend, whether or not that function was compiled. The check costs one comparison per active call, and 1 of the budget for every 8.
2. **No suspending across a host call.** If a script calls the game and the game calls back into a script, the callback cannot yield: the game's C# frames are in between. The VM raises `InvalidCoroutine`, as Lua does with "attempt to yield across a C-call boundary". With `co fn` marking the compiler rejects most of these cases before they run.
3. **Budget.** The instruction budget is charged per resume, so a coroutine cannot dodge it by yielding.

Because the whole state of a suspended coroutine lives in its stacks, and each function descriptor says what kind of value each register holds, suspended coroutines can be **serialized** (see [serialization.md](serialization.md)). This is the main advantage over coroutines implemented with .NET state machines.

## Strings

**Decided 16 December 2026** (Marc): strings are UTF-8 internally.

- A string is an immutable reference-type object: the 16-byte header, whose length field is the size **in bytes**, followed by the bytes. Strings are always valid UTF-8: every way of creating one from bytes validates them.
- Strings that are pure ASCII have their own type, `std.ascii_string`, a subclass of `std.string` (the header has no room for a flag), so for them byte index equals character index and indexing is constant time.
- Characters (`char`, 32-bit) are reached by iterating: `Utf8Next` decodes one character and advances a byte index. Indexing by character position on a non-ASCII string is linear, so the library offers iteration and byte-index slices instead of `s[i]`.
- Ordinal comparison is a byte comparison, because UTF-8 preserves the order of code points. Equality first compares pointers. Hashing runs on the bytes.
- Literals are stored in UTF-8 in the module and interned once per instance (`LoadStr`).
- Concatenation, slicing, search and formatting are intrinsics; a string builder avoids quadratic concatenation in loops.
- **Decided (20 Dec 2026)**, for the compiler of strings:
  - `string.concat3` and `string.concat4` join three and four strings with one allocation, sized from the lengths of the parts, as `string.concat` does with two. A chain of `+` or an interpolation is one call of these for up to four parts; a longer one joins four at a time.
  - `string.equals` takes null on either side, which equals only null, so `==` between `string?` values needs no test before the call.
  - `string.starts_with`, `string.ends_with` and `string.char_count` (the bytes that start a character, or the length for an ASCII string) charge what they read, as the others do.
  - `std.print` gives a line to `Instance.Output`, an `Action<Instance, string>` that the host sets. Without one, the line is dropped: a script reaches no console or file unless the host gives it one. The output can call functions of the instance, and an exception it throws reaches the script as a `HostException`.
- **Cost at the host boundary:** .NET strings are UTF-16, so passing a string to a .NET host transcodes it. The bindings will cache conversions of the same string object, and let host APIs take UTF-8 or interned names where the host has them. To be measured in the prototype host.

## Lists

**Decided (20 Dec 2026)**, for the compiler of lists ([compiler.md](compiler.md#phase-5-data)):

- A list is an object of a class that the compiler makes for each element type, with two fields: `items`, a reference to an array whose length is the capacity, at offset 0, and `count`, an `i32`, at offset 8. Reading, writing and adding items are ordinary loads and stores in the script; only what moves items or allocates is an intrinsic:

| Intrinsic | Signature | Does |
|---|---|---|
| `list.grow` | `(ref, i32) -> ()` | Makes the capacity at least the number given, and at least 4 and twice the old one: a new array, the items moved with one copy, the old array released |
| `list.truncate` | `(ref, i32) -> ()` | Sets the count lower, releases the items past it and zeroes their slots |
| `list.insert` | `(ref, i32) -> ()` | Opens a zeroed slot at an index from 0 to the count, growing when full; the script then stores the item |
| `list.remove_at` | `(ref, i32) -> ()` | Releases an item and moves those after it one place down |
| `list.remove_swap` | `(ref, i32) -> ()` | Releases an item and moves the last one into its place |
| `array.equals` | `(ref, ref, i32) -> (bool)` | Whether the first elements of two arrays of the same type have the same bytes; the compiler uses it only where equal values do |
| `list.to_array` | `(ref) -> (ref)` | A new array of the items, of their exact length, with their counts |
| `std.index_out_of_range` | `() -> ()` | Throws `IndexOutOfRangeException`: the call that a failed check of an index against the count jumps to |
| `std.collection_modified` | `() -> ()` | Throws `InvalidOperationException`: a `for` saw the count change |

- **The intrinsics check the object they receive:** a class with exactly those two fields, an array in the first, and a count no larger than its length. Anything else fails with `IndexOutOfRange`, so bytecode from outside cannot make them read or write past an array. Moving and copying items charge their bytes, as the string intrinsics do.
- **Slots past the count are zero**, also in an array of a class that cannot be null. The compiler reads an item only after it checks its index against the count, with no code in between, and the store that follows code which may remove items checks the index again ([compiler.md](compiler.md#phase-5-data)).
- **`InvalidOperation`** is a new status of the VM for "something that cannot be done now", which becomes `InvalidOperationException`.

## Maps and sets

**Decided (20 Dec 2026)**, for the compiler of maps and sets ([compiler.md](compiler.md#phase-5-data)):

- A map or a set is an object of a class that the compiler makes for each key and value type, with five fields: `entries`, a reference to an array of entries, at offset 0; `buckets`, a reference to an `i32[]` whose length is a power of two, at 8; `count`, the live entries, at 16; `used`, the places of `entries` used, removed ones included, at 20; and `version`, at 24, which changes each time a key is added or removed. An entry is a struct: `next`, the next entry of its bucket plus one, 0 at the end of the chain and -1 once removed, at 0; `hash` at 4; the key at 8; and in a map the value after it. Buckets hold the first entry of their chain plus one, 0 when empty.
- **Entries are added at the end**, so the array keeps the order in which keys were added, and a `for` walks it from 0 to `used`, skipping removed ones. Removing an entry releases its key and value and leaves zeros with `next` -1; removing the last live one starts the array again from 0. When the array is full, it is made again with the live entries in order: twice as large, and at least 4, when more than three quarters of it would be live, the same size otherwise. The buckets are made again each time, as many as the power of two at or above the capacity.
- **Finding and changing keys are intrinsics** that give the index of an entry; the script reads and writes the value in the entry itself. Each one that takes a key has two versions, one with the key in a value register and `_ref` with the key in a reference register, which share their code:

| Intrinsic | Signature | Does |
|---|---|---|
| `map.find`, `map.find_ref` | `(ref, u64) -> (i32)`, `(ref, ref) -> (i32)` | The index of the entry of the key, or -1 |
| `map.at`, `map.at_ref` | the same | The index of the entry of the key, or `KeyNotFound` |
| `map.insert`, `map.insert_ref` | the same | The index of the entry of the key, added with a zero value when new |
| `map.add`, `map.add_ref` | the same | The index of a new entry for the key, or -1 when the key was there |
| `map.remove`, `map.remove_ref` | `(ref, u64) -> (bool)`, `(ref, ref) -> (bool)` | Removes the entry of the key; whether there was one |
| `map.remove_at` | `(ref, i32) -> ()` | Removes the live entry at an index that `map.find` gave |
| `map.clear` | `(ref) -> ()` | Releases every entry and keeps the arrays |
| `map.reserve` | `(ref, i32) -> ()` | Room for at least that many entries |
| `map.first` | `(ref, i32) -> (i32)` | The first entry whose hash is the one given, or -1 |
| `map.next` | `(ref, i32) -> (i32)` | The next entry of the same chain with the same hash as this one, or -1 |
| `map.append` | `(ref, i32) -> (i32)` | The index of a new entry with that hash, its key and value zero |
| `std.key_not_found` | `() -> ()` | Always fails with `KeyNotFound` |
| `object.hash` | `(ref) -> (i32)` | The hash that agrees with `object.equals`: of the bytes of a string, of the identity of others, 0 for null |
| `math.hash_f32`, `math.hash_f64` | `(f32) -> (i32)`, `(f64) -> (i32)` | One hash for `0.0` and `-0.0`, and one for every NaN |
| `fn.hash` | `(fn) -> (i32)` | The hash of the function of a function value, without its environment |
| `object.equals` | `(ref, ref) -> (bool)` | Whether two objects are equal when shared generic code does not know their type: two strings by their bytes, others by identity; null equals only null |
| `object.to_string` | `(ref) -> (ref)` | The text of an object without its own: a string is itself, any other the name of its type without its module, null gives `null` |
| `object.freeze` | `(ref, bool) -> (ref)` | The object with all that is reached from it, in place or copied (see [Freezing](#freezing)) |

- **Keys.** Only the bytes of the key's kind count. `0.0` and `-0.0` are one key, and every NaN is one key. A reference whose object is a string compares by its bytes, with the hash of `string.hash`; any other reference by identity. Other keys are mixed into a hash with a shift, a multiply and a shift.
- **Keys that the script compares.** Structs, tuples, nullable values and objects with their own `equals` are keys that the runtime cannot compare. The script walks the chain itself with `map.first` and `map.next`, compares each candidate, and adds a key with `map.append`; the entry then has a zero key that the script writes. The other intrinsics refuse such a map with `InvalidCast`, except those that take no key. A comparison can run code that changes the map: `map.next` then fails with `InvalidOperation` if its entry is past the places used. Otherwise the key may not be found, or be added twice, but nothing is read outside the array. **Implemented 22 December 2026.**
- **The intrinsics check the object they receive:** a class with those five fields, an array of structs whose first fields are `next`, `hash` and a key of a kind a key can be, buckets of the standard `i32[]` of a power-of-two length, and counts within the array. Another shape fails with `InvalidCast`, and a count or a chain that points outside the array with `IndexOutOfRange`; a chain is followed at most `used` steps. So bytecode from outside that writes the fields can make a map wrong, but never read or write past its arrays.
- **The shape is checked once per type.** Whether a class has the fields of a map, and which keys the entries of an array have, does not change, so it is worked out when the type is created and kept in its descriptor (`MapShape`). Each call only compares that, and checks the lengths, the counts and the indexes, which do change. **Implemented 22 December 2026.**
- **Lookups have a short path** for what is nearly always the case: a right map with entries, whose keys are integers of 4 or 8 bytes, or references to strings. It works only with locals, which the JIT keeps in CPU registers, and leaves everything else to the general code, errors included. When it finds that a key is new, the general code adds it without looking again.
- **Work is charged** to the budget: each step of a chain, the bytes of a string key that is hashed or compared, and the bytes moved when the array is made again. Keys chosen to collide make a script slower only to itself.
- **`KeyNotFound`** is a new status of the VM, which becomes `KeyNotFoundException`.

## Freezing

**Implemented 23 December 2026.** `object.freeze (ref, bool) -> (ref)` gives an object that no one can change, with everything reached from it through strong references. The second argument says whether the caller gives up its count of the object.

- **It walks the graph without recursion.** The objects found go to a list, the first 16 on the native stack and the rest in the memory of the instance. Each one is marked with its place in the list, in the `Type` field of its header, so shared references and cycles need no table. No script code runs meanwhile, and the types are back before returning, also with an error.
- **In place.** The walk counts the strong and weak references that come from inside. If the caller gives up its count and every count of every object is explained by those, no one else can reach them, and the same object is returned.
- **With a copy.** Otherwise all the copies are made first, so that running out of memory leaves everything as it was, and then filled: each reference to an object of the graph becomes one to its copy, with counts that are already known.
- **Shared, not copied:** strings, the objects of reflection, and the environments of function values.
- **Weak references** to an object outside the graph become null in both cases, so the result does not depend on which one it was.
- **Maps.** A key that is an object compared by identity has another hash once copied, so the entries of the copy get theirs again and go to new chains. The flag `KeepsHashes` of the class of a map says that the script makes the hashes from what the keys hold, so they do not change; `HashesObjects` says that they depend on which objects the keys hold, and copying a map with entries then fails with `InvalidOperation`. When only the object knows, as in a `Map<any, V>`, the hidden interface `<equality>` of its class says it.
- **A coroutine** or a generator in the graph fails with `InvalidOperation`.
- **The budget** pays for each object and its bytes, and for the entries of a map that is chained again.

## Views

**Decided (20 Dec 2026)**, for the compiler of spans ([compiler.md](compiler.md#phase-5-data)):

- A view is a pair of adjacent registers: at A a borrowed pointer to its first element, at A + 1 its length as an `i32`. The pointer counts no reference; the compiler keeps the owner alive while the view can be used, as for `ElemPtr`.
- **`ArrayView A, B`** makes the view of the whole array B: the address of its first element and its length. It does not check for null, like the other element instructions.
- **`ViewSlice A, B, C, W`** makes the view of elements `r[C]` to `r[C + 1]`, the end excluded, of view B, whose elements are W bytes. It fails with `IndexOutOfRange` unless `0 <= start <= end <= length`. A and B may be the same pair.
- **`ViewPtr A, B, C, W`** gives the address of element `r[C]` of view B, with a bounds check against its length; the loads and stores through pointers read and write it.
- The verifier checks that both registers of a pair are in the frame and outside the memory area, that the register written by `ArrayView` and `ViewSlice` is not an owned one, and that the start and end of `ViewSlice` are numbers.

**Decided (20 Dec 2026)**, for fixed arrays, span literals and `params`: a view of memory that is not an array is built with the instructions that exist, with no new opcode. Its pointer comes from `FramePtr` (a local, a literal or the values of `params` in the memory area of the frame), `GlobPtr` (a global), `FldPtr` (a field of an object), `ElemPtr` (an element of an array) or a `ref` parameter, and its length from `LoadK32`. A view of no elements points to eight bytes of the memory area that nothing reads. The bounds checks of `ViewPtr` and `ViewSlice` are the same for every source.

## Generics

**Decided 16 December 2026** (Marc): as in .NET.

- **Value-type arguments are specialized:** `List<i32>` and `List<Vector3>` each get their own code, with no boxing.
- **Reference-type arguments share one copy of the code:** `List<Enemy>` and `List<Item>` run the same functions, because every reference is a pointer.
- Shared code that needs the actual type (`new T()`, `x is T`, `T[]`) receives it as a **type handle**: shared generic functions take their type arguments as hidden leading parameters, loaded with `LoadType`; methods of generic classes read them from the object with `LdTypeArg`. `NewDyn`, `NewArrayDyn`, `IsTypeDyn` and `CheckTypeDyn` take the type from a register.
- **Implemented 22 December 2026 for functions:** a handle is passed only for the parameters that the code tests; `T()` makes a copy for each class instead of using `NewDyn`, and arrays of references need no element type yet, so `NewArrayDyn` is not used. See [compiler.md](compiler.md#phase-8-generics).
- **Implemented 22 December 2026 for types:** each class with its type arguments has a type descriptor of its own, with its fields, vtable, interfaces and type arguments, those of its parents first; the functions in it are shared. A method takes no hidden parameter: it reads the type with `LdTypeArg`. Structs and enums have no descriptor in their values, so their functions take handles as parameters, like generic functions.
- Interface constraints on value types are still monomorphized, so calls are static and nothing is boxed.
- Instantiations are created by the compiler of the module that uses them, from the generic definition published in the defining module's metadata (see [modules.md](modules.md)). Each module file has its own copy of the code it uses (**implemented 22 December 2026** for the modules of one compilation).

## Host calls and batches

The VM side of the host boundary (architecture.md, "Host boundary"):

- Imports are resolved **once per instance at load time**, by name and signature, into the import table. A missing import fails the load, not the call.
- `CallHost` is one indirect call; the adapter reads registers directly, so there is no marshalling. For scripts that extend a program this is the hottest path of all, so its cost is measured from the first benchmark.
- **Events:** most of that code runs because the host calls a handler (`on_damaged`, `on_enter`…). Entering the VM must be cheap: no allocation, a call record and a jump.
- **Batched entry:** where a host does want per-object updates, it can call one script function per frame with a view over its data, instead of one call per object.
- Host objects are 8-byte handles (index + generation). Using a stale handle is detected by the host and becomes a trap, never a read of freed memory.

## Errors and exceptions

**Decided 16 December 2026** (Marc): scripts can catch exceptions raised by Thrud itself, by the game and by the user's own code.

**Exceptions are objects.** They are instances of the standard class `Exception` or of a subclass, so users define their own by inheriting from it. Each one carries a message, an optional inner exception and the stack trace (function and instruction offsets, turned into text and lines from the debug section only when asked for).

The standard classes are types of the `std` module that every module imports by name: `Exception`, `ArithmeticException`, `DivideByZeroException`, `OverflowException`, `IndexOutOfRangeException`, `NullReferenceException`, `InvalidCastException`, `InvalidCharException`, `InvalidHandleException`, `InvalidCoroutineException`, `InvalidOperationException`, `KeyNotFoundException`, `HostException`, and, for the library, `ArgumentException`, `FormatException` and `CancelledException` (added 21 December 2026).

**Three sources, one mechanism:**

| Source | Becomes |
|---|---|
| `throw e` in a script | `Throw` with the user's object |
| A VM error: `DivideByZero`, `Overflow`, `IndexOutOfRange`, `NullReference`, `InvalidCast`, `InvalidChar`, `InvalidHandle`, `InvalidCoroutine`, `InvalidOperation`, `KeyNotFound`, `Cancelled` | An instance of the matching standard subclass (`ArithmeticException`, `IndexOutOfRangeException`…) created by the VM, then the same unwinding |
| The game: a host function returns an error or throws a .NET exception | A `HostException` with the .NET type name and message (the .NET object itself never enters the script) |

**Zero cost when nothing is thrown.** `try` emits no instruction. Each function has a table of handlers in the module: protected range of instructions, start of the handler, class caught (or any) and the owned register that receives the exception. Throwing:

1. Search the current function's table for an entry whose range contains the throwing instruction and whose type matches (`IsType` logic, constant time).
2. If found: store the exception in the handler's register and continue at the handler. The frame stays as it is; its owned references remain valid and are released normally.
3. If not: release the frame's owned area and memory area, pop the frame, and repeat from the caller's call instruction.
4. If the search reaches the host boundary: return `Status.Exception` and the object to the host, which can turn it into a .NET exception.

`finally` is compiled as a copy of its block on each normal exit, plus a catch-any handler that runs it and ends with `Rethrow`. `catch (E e) when (cond)` is a handler that tests the condition and rethrows if false.

**Not catchable: limits and panics.** `BudgetExhausted`, `StackOverflow`, `OutOfMemory` and `Panic` stop the whole call chain straight back to the host, without running handlers or `finally` blocks. A script must not be able to catch the limit that stops it, or untrusted code could keep running forever; and running code after the memory limit would need memory. `Panic` is for failed assertions and unreachable code. The host can still choose to resume the instance afterwards or discard it.

**Cost of a throw:** an allocation (the exception object; the VM keeps one preallocated per instance for the rare case where creating it fails) plus a table search per frame left. That is fine for errors, and the documentation will advise against exceptions for ordinary control flow.

**Inside the interpreter** nothing changes: every failure is still a predictable branch to a shared exit label that calls a non-inlined helper, and the loop has no `try`. The IL backend uses the same tables and the same unwinder, so the three backends agree on which handler runs.

## Limits

| Resource | Check | Where |
|---|---|---|
| Instructions | Budget counter | Backward jumps, calls and exceptions |
| Stack size | `newBase + frameSize ≤ stackEnd` | Calls |
| Call depth | Counter | Calls |
| Heap | Bytes allocated ≤ instance limit | Allocation |

**Budget charging (decided 16 December 2026).** Code without backward jumps or calls runs at most as many instructions as it contains, so only those need charging:

- A **jump with offset ≤ 0** subtracts `1 − offset`: the number of instructions in the loop body, the jump included, so even a jump to itself costs 1. The offset is in the instruction, so the charge costs one subtraction and one branch, and needs no extra operand.
- `Switch` tables may only jump forward, so they never charge.
- A **call** subtracts a fixed cost, `CallCost` = 4, plus 1 for every 8 registers that the frame must zero (owned references and memory area). Most functions own fewer than 8, so they pay only the fixed part; without it, calling a function with a huge frame would be almost free. Creating a coroutine costs the same, over its whole frame.
- A call **from the host** subtracts only the part of the frame, not the fixed 4 (**21 December 2026**: before, it was free).
- An **exception** subtracts 100, caught or not. A handler can be placed before the code that fails, which makes a loop without any backward jump.
- Instructions and intrinsics whose work depends on a size (`NewArray`, `string.concat`, `array.copy`…) subtract 1 per 16 bytes. Otherwise a short loop creating large arrays would run for minutes within its budget. `string.index_of` charges what it really compares, because with repetitive strings that is far more than the length of the text.
- When the counter goes below zero, `BudgetExhausted`.

The IL backend charges exactly the same amounts at the same points, since they are constants of the bytecode, so both backends stop at the same instruction with the same budget left. The tests compare it. The budget is not a precise instruction count, but it is deterministic and bounds the work.

Backward jumps and calls are also **safe points**: the full state is in the instance's stacks at that moment, which makes it possible, later, to pause a script there and resume it (coroutines, or spreading work over frames). That is out of scope for the first VM.

## Module format

A module is one binary blob, little-endian, loaded into unmanaged memory and never changed:

| Section | Contents |
|---|---|
| Header | Magic `THRD`, format version, section offsets, module name, initializer |
| Types | Struct and class layouts: size, alignment, fields with their offsets, virtual methods, interfaces |
| Constants | Groups of 64-bit constants, jump tables, string literals (UTF-8) |
| Functions | Descriptors (above), with their exception handlers: protected range, handler start, caught type, register for the exception |
| Code | All instructions, 8-byte aligned |
| Imports | Symbols from other modules and host functions: module, name, kind, signature or layout hash (see [modules.md](modules.md)) |
| Globals | Name, type and offset of each global, and the initial contents of the global area |
| Debug | Line table (instruction → line) and source file |
| Metadata | Only if the header has its flag: what other modules need to be compiled against the file (see [modules.md](modules.md#compiling-against-a-file)) |
| Attributes | Only if the header has its flag: a table of texts, and for each attribute its target, name, function, class and arguments, each value with a byte that says its type. Loading copies the section and does not look at it: it is checked and read the first time somebody asks for `ThrudModule.Attributes`, which gives `InvalidModuleException` if it is not valid |
| Reflection | Only if the header has its flag: the package, and for each type its names, its index in the file, its parent, its interfaces and its members, with a mark for those of an interface (see [Reflection](#reflection)). Numbers are packed: one byte from -1 to 126. Loading copies the section, and it is checked and read when the first script asks for a `Type` |

Exports are not a section: public types, functions and globals carry a flag. Functions and globals that are not public but that another module uses carry the flag `Internal`: the linker finds them for an import, and the functions of the host API do not. So do the types that are not public. A type with the flag `Shared` is of no module, and all the modules that define it use one in each instance (see [modules.md](modules.md#linking)); the same for a global with that flag, which is imported from a module without name. A shared type with the flag `Shaped` is followed by the indexes of its *shapes*, and a module with any has them at the end of its types: for each type that [variance](modules.md#linking) needs to compare, its name, the generic type that it is of, its arguments with their rule (`in`, `out` or the same) and the types above it. Instructions number functions and types with the module's own first and the imported ones after them.

An import of kind `Declarations` names nothing for the code: it lists, for a module, hashes of the names of declarations and the hash that each must still have. The runtime reads the hashes in the metadata and skips the rest.

`ThrudModule.Load` checks every size, offset and index, so a corrupt file gives `InvalidModuleException` and nothing else. Tests load all the truncated versions of a module and 40,000 corrupted ones. The format version stays at 0, with no compatibility between versions, until the language is usable.

## Reflection

**Implemented 23 December 2026.** Each instance has its own view of its types, in C#, made when the first script asks.

- **A type is found by its name**, the one that the compiler gives it in all the files (`shop.items::Sword`), or by the descriptor of an object. The members come from the module that declares it, and for an instance of a generic type from the first loaded that uses it. Attributes come from the definition.
- **`Type`, `FieldInfo` and the others are classes of `std`**, with a hidden number that says which entry they are. The instance keeps one object for each and the lists that it gave, by type, list and who asked: a literal with the package, the module and the type of the code.
- **Intrinsics:** `type.named`, `type.of_object`, `type.members`, `type.is_subtype_of`, `field.read`, `attribute.find`, `attribute.count` and `attribute.at`. The last three give the function that makes an attribute, or how many there are.
- **What a file says is not believed.** `field.read` first compares the place of the field with the layout of the class that the instance knows, and the functions of attributes must be `() -> (ref)`. A wrong section gives wrong names, or the exception of a module without data, but never reads outside an object. The tests change each of its bytes. Visibility is as trustworthy as the bytecode that asks, which says who it is.

## Verification

Untrusted packages are distributed as source and compiled at load time (architecture.md), so the verifier is mainly a safety net against our own compiler's mistakes. It runs on every load unless `InstanceOptions.Verify` is false.

**First pass, each instruction on its own:** the opcode exists; registers are inside the frame and not in the memory area; only reference instructions write owned registers; jumps and handlers land on the start of an instruction of the same function; the code cannot run past its end; `Switch` only jumps forward; indexes, constants, shifts and offsets are in range; types are of the right kind (`New` with a class that is not abstract…); globals are accessed with their type; `co fn` functions are only called from others.

**Second pass, following the paths:** what each register holds (number, reference, pointer, function…) is inferred from the signatures, the owned areas and the instructions, so the module does not declare it. It checks that:

- operands are what the instruction expects and are written before being read, on every path;
- arguments and results match the signatures of direct, host and intrinsic calls;
- a call overwrites its window and everything after it;
- a counted reference outside the owned area is moved, released or returned exactly once, and before anything that can fail.

**It must cost little**, because it runs on every load. One verifier goes through all the functions of a module with the same buffers, so what it allocates does not depend on the amount of code, and the text of an error is written only when there is one. States are kept only at jump targets, one byte for each register, and the pending targets are followed in the order of the code, which repeats less.

**What it does not prove.** Bytecode from an untrusted source is **not safe** even if it passes, so a game must only load modules it compiled itself:

- Field offsets, virtual slots and interface slots, because instructions do not say the class of the object.
- Arguments and results of `CallVirt`, `CallIface`, `CallFunc`, `CoResume` and `Yield`.
- Null references, and whether the owner of a borrowed reference or pointer is still alive.
- That a 64-bit number read from memory is really a function or a type: those kinds share their load instructions with integers.
- That the length of a view matches its memory: a view made by `ArrayView` or `ViewSlice` is right, but its length is a number like any other, which bytecode can write.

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
            case OpCode.Add32: r[ip->A] = (uint)r[ip->B] + (uint)r[ip->C]; ip++; continue;
            case OpCode.JmpLtS32:
                if ((int)r[ip->A] < (int)r[ip->B]) {
                    int off = (short)ip->C;
                    if (off <= 0 && (budget -= 1 - off) < 0) goto budgetExhausted;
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
- No generics or virtual calls in the loop, so ahead-of-time compilers produce the same code.

## Translation to IL

**Implemented 21 December 2026.** The IL backend (`Thrud.Jit`) translates each bytecode function to one `DynamicMethod`, only where `RuntimeFeature.IsDynamicCodeCompiled` is true. It is opt-in, per instance:

```csharp
runtime.CreateInstance(new InstanceOptions { Translator = new IlTranslator() });
```

Without a JIT the option is ignored, and so it is in a debuggable instance, because breakpoints are an instruction of the interpreter. `Thrud.Runtime` does not reference `Thrud.Jit`: it only knows the base class `CodeTranslator`, so ahead-of-time builds leave the translator out.

Every instruction has a fixed meaning and none depends on run-time type information, so the translation is a single pass over the bytecode, after another one that decides where each register lives. The code is made for one instance: the addresses of its globals, types, literals and functions are constants in it.

### Registers

| Register | Where it lives |
|---|---|
| Most of them | IL locals, which the JIT keeps in CPU registers |
| Owned references | A local **and** the instance's value stack: compiled code reads the local, and unwinding after an error reads the stack, the same way for both backends |
| Call windows, the values of `Box` and `CoCreate`, and the exception of `Throw` | Only the value stack, because something else reads or writes them there |
| Memory area | The value stack, as in the interpreter |

Bytecode registers have no type, and the compiler reuses them. A register gets one local for each type that some instruction reads from it (`int`, `long`, `float`, `double`), and a write updates all of them, converting the bits. Nearly always there is only one; when there are more, the JIT deletes the writes that nobody reads. A copy takes the types of its destination.

### Calls

A function that was translated has a pointer in `RuntimeFunction.Entry`, `Status (ExecState*, ulong* frame)`. The caller, compiled or not, pushes the call record first; the callee removes it and leaves its results at the start of the frame. The rest have a pointer to a method that runs them on the interpreter, so compiled code calls everything the same way: directly, through the pointer in the function descriptor, with arguments and results in the window.

- **The interpreter pays nothing** for calls between interpreted functions. Its only check, whether the frame fits in the stack, uses `RuntimeFunction.Reach`, which is the frame size in interpreted functions and more than any stack in compiled ones and in those whose calls are [being counted](#when-it-compiles), so these take the slow path of the check, and there they are told apart.
- **Records of calls from or to compiled code** carry a tag. The interpreter returns to .NET when it leaves such a call, and the unwinder stops there. Stack traces ignore it: they are the same on both backends.
- **Errors.** A compiled function that fails jumps to code at its end, which saves the point of execution and calls the same unwinder. If the function has a handler for it, the unwinder gives its index and the code jumps there; if not, it releases the frame and the function returns the status, and the caller does the same with its own handlers. There are no .NET exceptions.
- **The .NET stack.** Compiled calls use it, and its size depends on the thread, while the limit of nested calls (`CallDepth`) must not. Each compiled function compares the stack pointer with a limit on entry; past it, asks .NET whether there is room; and when there is not, runs on the interpreter, which does not use the .NET stack for calls. So recursion as deep as the limit works on any thread, and `StackOverflow` comes at the same call.

### Short functions

**Implemented 21 December 2026.** The code of a short function goes in the place of the calls to it, so that a getter, an operator of a struct or a constructor costs what its instructions cost. Its registers become more IL locals of the caller, and arguments and results are copies between locals.

- **Which ones:** up to 24 words of bytecode, without handlers, and that call nothing or only other functions like them (up to 3 levels and 48 words in total). They are called with `Call`, or through a class or an interface as the next section explains. `CallFunc` does not say which function runs, so it stays as a call. A function takes up to 600 words from others; if its IL is then too long to compile, up to 150, and if it still is, none. A call that makes what the next instruction throws stays as a call: it is code that seldom runs, and it would only make the function around it longer.
- **Nothing else changes.** The budget is charged as if it had been called. Room in the value stack and in the call records is checked before the call, or once on entry for the calls in loops; if there is none, it makes the real calls, which are also in its code, so `StackOverflow` comes at the same call.
- **Errors.** There is no call record while the inlined code runs. When one of its instructions fails, the code at the end of the method makes the records that are missing and goes on as if the functions had been called, so traces and handlers are the same.
- **Only inside a module**, as [language.md](language.md#inlining) decides for all the backends.

#### Virtual calls

**Implemented 22 December 2026.** `CallVirt` and `CallIface` say a class or an interface, and when a module is compiled all its classes are known. So the translator looks at which functions the call can run: those that the classes loaded until then, the ones of the module included, have in that slot. If there are up to three, the code of the short ones goes in the place of the call, after a check of which one it is:

- With up to four classes in total, it compares the type in the header of the object with each of them, and reads neither the vtable nor the itable.
- With more classes, it finds the function as always and compares it with the possible ones. This is the case of a method that nearly no class of a large hierarchy overrides.
- If it is none of them, it makes the real call. That covers the functions that are too long, those of other modules, and the classes of modules that are loaded later, so nothing has to be compiled again.

With more than three functions, checking them would cost as much as the call, so it stays as it was. The program does not have to run first: the choice comes from the classes and not from what the program has done, so the code is the same every time.

This is not the inlining of the compiler's optimizer (phase 14), which will help the three backends and let the code of both functions be optimized together. This one works on bytecode and only removes what a call costs in IL.

### What stays on the interpreter

- `co fn` functions, and those that contain `CoResume`.
- Functions with more than 1,000 registers or 15,000 instructions, or that give more than 60,000 bytes of IL, where the JIT stops optimizing.

### When it compiles

**Implemented 22 December 2026.** Everything starts on the interpreter, and what runs often is compiled in another thread while the script goes on. Most functions run rarely, and the JIT takes far longer than the rest of the compiler and the loader together: about a third of a millisecond for each function. Compiling a function on its first call would stop the program for that long, in a game in the middle of a frame.

- **What counts.** A function is compiled after 30 calls (`IlTranslator.CallsBeforeCompiling`). Each 1,024 units of budget that a call spends, with what it calls, count as one call more, so a function that the game calls once per frame and does a lot does not wait for 30 frames.
- **It costs nothing afterwards.** While calls to a function are being counted, its `Reach` is more than any stack has, so the interpreter calls it as if it were compiled, through `Entry`, which counts and runs it on another level of the interpreter. When there are enough calls, `Reach` is again the size of the frame, until the compiled code is ready. The loop of the interpreter does not know about counters, and its code is the same as without them.
- **The thread** is one of the pool of .NET, with less priority than normal, and only while there is something to compile. Functions wait in a queue, shared by all the instances that use the same `IlTranslator`, and are compiled one by one.
- **The change** is two writes, `Entry` and then `Reach`, which the calls that begin from then on see. Those in progress end on the interpreter. As both backends give the same results and spend the same budget, the moment does not matter.
- **Loading and closing.** The thread takes `Instance.CodeLock` to write the IL and to put the code in its place, but not while the JIT works, which is nearly all the time. `Load` and `Dispose` take it too, so they wait for one function at most, and only while its IL is written. A closed instance forgets its pending functions.
- **What it does not do:** change to compiled code in the middle of a function. A loop that never ends its only call stays on the interpreter, although the functions that it calls do not.

With `CallsBeforeCompiling = 0`, all the functions are compiled when their module is loaded, on several threads (`IlTranslator.MaxThreads`, by default one per processor), before any of its code runs. It is for games that prefer to wait on a loading screen and to have the full speed from the first frame.

### Checking that both backends agree

The results, the errors, their traces and lines, the live objects and the **budget left** must be the same. Every call that the tests make through `Script` (assembly) or `CompiledScript` (Thrud) is repeated on the other backend in a second instance, and all of that is compared (`tests/Thrud.Tests/Twin.cs`). In them, IL is compiled when the module is loaded. With `THRUD_BACKEND=il`, the tests use IL for the first instance too, which covers those that work directly with it, such as the ones with game functions; and with `THRUD_BACKEND=hot`, the first instance compiles each function after two calls, so the code changes in the middle of the tests. `tests/Thrud.Tests/Jit` adds what only this backend can get wrong: a program that stops at about 200 different points because the budget ends, and at others because memory does, recursion on a thread with a small stack, and calls between compiled code, coroutines and the game.

Two things can differ. A chain of calls between scripts and the game is limited by the .NET stack as well, so the number of nested entries that fit can change. And maps whose keys are objects place them by address, so the steps of a search, and their charge, change from one instance to another, also on the same backend.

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

Each is compared with plain C# and with Lua 5.4 (see open question 6), on CoreCLR and NativeAOT. Since 18 December 2026 they are also compared with LuaJIT; the harness and the latest comparison of every language are in [benchmarks.md](benchmarks.md).

### Measured results

**Measured 16 December 2026** on a Ryzen 7 9800X3D, Windows 11, .NET 10.0.16, with BenchmarkDotNet (`benchmarks/Thrud.Benchmarks/Vm`). Mean time in µs; Lua is 5.4 through KeraLua, without JIT. The programs are written by hand in bytecode, so they show the VM, not the future compiler.

| Program | C# | Lua | Thrud | Thrud ÷ C# | Lua ÷ Thrud |
|---|---:|---:|---:|---:|---:|
| Integer loop | 789 | 6732 | 5410 | 6.9 | 1.2 |
| Fibonacci | 739 | 7349 | 3328 | 4.5 | 2.2 |
| N-body | 40.7 | 1268 | 664 | 16 | 1.9 |
| Event handlers | 30.7 | 800 | 244 | 7.9 | 3.3 |
| Host call loop | 108 | 2399 | 603 | 5.6 | 4.0 |
| Strings | 104 | 2104 | 867 | 8.4 | 2.4 |
| Dictionary | 505 | 2047 | 4304 | 8.5 | **0.48** |
| Sieve | 141 | 2829 | 1219 | 8.7 | 2.3 |
| Binary trees | 125 | 4037 | 958 | 7.7 | 4.2 |

With NativeAOT (one of three similar runs of `--quick`, medians in µs):

| Program | C# | Lua | Thrud | Lua ÷ Thrud |
|---|---:|---:|---:|---:|
| Integer loop | 768 | 6744 | 5127 | 1.3 |
| Fibonacci | 680 | 7140 | 4083 | 1.7 |
| N-body | 37.0 | 1231 | 648 | 1.9 |
| Event handlers | 28.7 | 1198 | 271 | 4.4 |
| Host call loop | 76.4 | 3404 | 658 | 5.2 |
| Strings | 195 | 2363 | 1124 | 2.1 |
| Dictionary | 868 | 2022 | 4997 | **0.40** |
| Sieve | 131 | 2789 | 1217 | 2.3 |
| Binary trees | 166 | 5057 | 1204 | 4.2 |

- Thrud is faster than Lua in eight of nine programs, and most where games spend their time: events, host calls and short-lived objects. It allocates no managed memory.
- **The dictionary is about twice as slow as Lua.** The hash table itself is written in bytecode, while Lua's is C. The standard library's dictionary should therefore be native, through intrinsics.
- **The integer loop is unstable between processes:** earlier runs with the same loop code gave 3.3 ms instead of 5.1–5.4. The cause is unknown. The shared indirect jump is the first suspect, and finding out is the most promising next optimization of dispatch.
- The distance to C# is what the IL and C# backends are for.

### Interface calls

**Measured 17 December 2026**, same machine, CoreCLR, `--quick` (median of three runs, µs). A million calls to a one-line method over an array of 300 objects: with one class everywhere (1), or cycling through three (3). The previous design had no instruction for a reference loaded from an array other than `ToIface` before each call, which is what its column shows; an array of fat values would have made it cost about as much as `CallVirt`.

| Program | C# | Lua | Thrud | Before: fat values |
|---|---:|---:|---:|---:|
| `CallVirt`, 1 type | 345 | 23 500 | 7800 | 7730 |
| `CallVirt`, 3 types | 1100 | 23 300 | 9440 | 9480 |
| `CallIface`, 1 type | 343 | 23 500 | 7770 | 8970 |
| `CallIface`, 3 types | 1240 | 24 500 | 10 640 | 10 580 |

- When a call site keeps seeing the same type, which is the usual case, an interface call costs the same as a virtual one.
- When the type changes on every call, the cache always misses and the search costs about 1 ns more per call than `CallVirt` (11 %). Inlining the search into the interpreter did not reduce it. A cache per call site would not help here either, because it is one site. Where the dynamic type is known, the IL and C# backends call the method directly.

## What the implementation changed

**Found 16 December 2026** while implementing and testing:

- **Frame layout:** the memory area moved before the locals, so that calls do not overwrite it.
- **Four new opcodes**, 282 in total: `RefTake` (take a reference out of the owned area to return or yield it), `WeakMove` (receive a weak reference from a call), `LdIndWeak` and `StIndWeak` (weak references in globals and arrays).
- **Budget:** creating arrays, large frames, exceptions and the intrinsics that work on many bytes also charge it.
- **Call records** take 32 bytes instead of 24, with pointers instead of indexes.
- **Register kinds** are inferred by the verifier instead of stored in the module.
- **ASCII strings** are marked by type instead of by a flag.
- **Not implemented yet**, because they need the compiler or a host: serialization, and the string builder and collections of the standard library.

## Changes to architecture.md

- Structs are flattened in registers and packed in memory.
- Math types are ordinary structs with no instructions of their own (decided).
- The budget is charged by backward-jump distance and per call, rather than "per block" (decided).

## Decisions on the open questions

**Decided 16 December 2026:** Marc chose the recommended option for all six.

1. **Structs in registers:** flattened, one register per field.
2. **Budget charging:** by backward-jump distance plus a fixed cost per call (`CallCost`), not an explicit `Tick` instruction.
3. **Running out of budget:** the call is aborted with `BudgetExhausted`. Pausing and resuming stays possible for later, since budget checks happen at safe points.
4. **Null checks:** none on non-nullable references; nullable and weak references are checked explicitly. This relies on the compiler, and on the verifier for external bytecode.
5. **Reference representation:** raw 64-bit pointers.
6. **Lua for comparison:** real Lua 5.4 in-process through KeraLua.

Also decided the same day: instructions are 8 bytes (see *Instruction encoding*).

**Decided 16 December 2026:** the full integer range `i8` `i16` `i32` `i64` `u8` `u16` `u32` `u64` and a 32-bit `char` holding any Unicode scalar value, like Rust and Swift, rather than a 16-bit UTF-16 unit as in C#. Small integers reuse the 32-bit opcodes; they add `DivS8`, `DivS16` (the `MIN / -1` check) and `Sat8S`, `Sat8U`, `Sat16S`, `Sat16U` (saturating float conversion). `char` adds only `CheckChar`.
