# Thrud architecture

Draft, last updated 16 December 2026. Everything is a proposal unless marked **decided** or **measured**.

## Overview

**Decided 23 December 2026:** Thrud is a general-purpose language. Games, and the mods that players write for them, are a demanding use, which is why latency and isolation weigh so much in this design, but nothing in the language or the runtime is only for them. Modules are grouped in **packages** (an application, a library, a plugin, a mod), and `internal` means visible in the whole package.

```text
.thrud source
   │  lexing, parsing, names, types
   ▼
typed IR ───────────► C# generator ──► compiled with the host
   │  optimization
   ▼
typed bytecode ─────► VM (every platform)
   │
   └────────────────► IL (only where a JIT is available)
```

| Project | Contents | NativeAOT |
|---|---|---|
| `Thrud.Runtime` | Unmanaged memory, bytecode format, verifier and VM | Yes |
| `Thrud.Compiler` | Parsing, types, IR, bytecode and C# emitters | Yes |
| `Thrud.Jit` | Bytecode to IL translation | No |
| `Thrud.Tests` | Tests, including comparison between backends | – |
| `Thrud.AotSmoke` | Checks that the core publishes and runs with NativeAOT | Yes |
| `Thrud.Benchmarks` | Performance measurements | – |

`Thrud.Runtime` depends on nothing else. A host program can ship only the runtime if it does not need to compile scripts on the user's machine. Integrations with particular engines or programs will be separate extensions, outside the core, built only on the public host API and on the language's own mechanisms, and usable by any other program in the same way.

`Thrud.Runtime` contains the VM ([vm.md](vm.md)). `Thrud.Compiler` contains the compiler ([compiler.md](compiler.md)) and the bytecode assembler. `Thrud.Jit` translates bytecode to IL ([vm.md](vm.md#translation-to-il)).

## Platforms

Everything targets `net10.0` only.

Any .NET 10 program can host Thrud. The IL backend is enabled only when `RuntimeFeature.IsDynamicCodeCompiled` is true. Elsewhere, scripts run on the VM, so the VM has to be fast on its own.

## Host requirements

**Decided 17 December 2026** (Marc): the language, its library and the runtime exist on their own. Nothing in them refers to, or is designed for, a particular engine or program. Integrations come later, as extensions that use only what the public API and the language offer, so any other project can do the same.

What the core assumes of any host:

- **Execution:** with or without a JIT. The VM is the common base; IL is an optional accelerator where dynamic code is allowed.
- **Ahead-of-time compilation:** the runtime and compiler use no dynamic code, so they run under NativeAOT and any other toolchain that compiles IL ahead of time.
- **Objects of the host:** opaque 8-byte handles, resolved by the host.
- **Threads:** a Thrud instance belongs to a single thread; the host calls it from that thread.
- **Reload:** a host may unload and reload the runtime. All unmanaged memory has an owner and is freed on unload; there is no static state.
- **Math types:** the language does not define axes, handedness or "forward". `Vector2/3/4`, `Vector2i/3i`, `Quaternion`, `Matrix4x4`, `Color`, `Color32` and `Rect` are library structs with a fixed packed layout of numbers; a host whose types share that layout can pass arrays of them by pointer, and checks it at startup.

The bindings generator will target `netstandard2.0`, as Roslyn source generators require. The code it generates will use .NET 10.

## Data layout

- Every Thrud value is an unmanaged type whose layout is known at compile time. There is no tagged dynamic value and no boxing.
- Each function has a frame of 8-byte registers on an unmanaged stack. Structs are flattened into one register per field; in memory they are packed ([vm.md](vm.md)).
- **Decided 16 December 2026:** the VM is designed for the scripts that extend a program (event handlers, rules, API calls), not around math types. `Vector3` and similar are ordinary library structs with no instructions of their own. In memory they have a fixed packed layout, so arrays of them can be passed by pointer to a host with the same layout; the host checks this at startup with `sizeof` and field offsets.
- Host objects are not pointers in scripts. They are 8-byte identifiers, made of an index and a generation, that the host resolves. A destroyed object is detected instead of reading freed memory.
- Temporary per-frame memory comes from `NativeArena`, which is emptied all at once.

## Memory management

**Decided 16 December 2026:** structs by value and reference counting. The details below are a proposal.

**Structs.** They are copied by value and live in registers, inside other structs or in contiguous arrays. Copying a struct without references is a byte copy, and only those structs can be passed to the host in batches. Copying a struct that contains references increments their counts.

**Classes, arrays and strings.** They live in their instance's unmanaged heap. Each object has a 16-byte header:

| Field | Size | Use |
|---|---:|---|
| Strong references | 4 bytes | At zero, the object is destroyed |
| Weak references | 4 bytes | At zero, once destroyed, its memory is freed |
| Type | 4 bytes | Tells which fields are references |
| Length or flags | 4 bytes | Number of elements in arrays and strings |

Counts are not atomic, because each instance belongs to a single thread. The instance's memory limit must make count overflow impossible.

**Reducing count traffic.** Parameters are borrowed: the caller keeps the object alive and the callee does not touch the count. Results are returned already counted. The compiler removes increment and decrement pairs that cancel out.

**Cycles.** They are broken with weak references (`weak`), which become null as soon as the object is destroyed. An unbroken cycle uses memory until the instance is closed. In development, closing an instance will list the objects that were still alive.

**Freeing.** It uses a pending list instead of recursive calls, so a very long linked list in a script cannot exhaust the stack. The work can be spread over frames. If memory runs out, pending work is finished before reporting an error. There will be no user-written destructors, so spreading the work does not change a script's result.

**Errors.** Registers holding references occupy a fixed area of the frame, zeroed on entry. If a script fails, that area is walked to release what it held. The IL backend keeps its references there too.

**References held by the host.** The host retains and releases them explicitly. A release from another thread, such as the .NET GC's finalizer thread, is queued until the instance's thread runs.

## Bytecode and VM

The detailed design is in [vm.md](vm.md). This section keeps the summary and the dispatch measurement.

Instructions are 8 bytes, with a 16-bit opcode and three 16-bit operands, and work on registers. The compiler picks the instruction for the type (`AddI32`, `AddF32`, `AddVec3`…), so the VM does not check types.

**Measured 16 December 2026:** an integer loop of 5 instructions with compare and jump fused, or 6 without, on a Ryzen 7 9800X3D with .NET 10.0.16. The code is in `benchmarks/Thrud.Benchmarks/Dispatch`.

| Technique | ns per iteration | Relative to C# |
|---|---:|---:|
| Plain C# | 0.39 | 1.0× |
| Translated to IL | 0.39 | 1.0× |
| VM with `switch` | 2.99 | 7.7× |
| VM with `switch`, not fused | 3.69 | 9.4× |
| VM with function pointers | 8.12 | 20.8× |
| VM with function pointers, not fused | 10.17 | 26.0× |

Conclusions:

- The VM will be a single loop around a `switch`.
- Fusing frequent instructions pays off: it saves 19% in this loop.
- The IL backend can match C# in numeric code.

This is a minimal loop with only 8 opcodes, no instruction limit and no memory access, measured only on CoreCLR. A `switch` with hundreds of cases may behave worse, so it was repeated with the real VM, against Lua and on NativeAOT: see [vm.md](vm.md#measured-results).

## Host boundary

1. **Generated bindings.** For each exposed function, a source generator creates a static adapter that reads its arguments directly from the register frame. No reflection and no `object[]`.
2. **Resolved at load time.** Each import is bound once by name and signature. After that, a call is a jump through an indexed function pointer. If a function is missing, the script does not load.
   Host modules are declared in `.d.thrud` files and implemented in C#; each call counts its declared cost against the instruction budget ([language.md](language.md#host-interoperability)).
3. **Batches.** The API will offer operations on memory views (`positions[i] += velocities[i] * dt`), with a single crossing for many objects.
4. **Batched entry.** The host calls once per frame and script type, not once per object.

## Same result in all three backends

The language fixes every point where C#, IL and C++ can differ:

- Integers are two's complement, with wrapping overflow and masked shifts.
- Dividing an integer by zero, or `MinValue` by -1, raises a Thrud error.
- Converting floating point to integer saturates, and `NaN` gives 0.
- `float` (`f32`) is computed in 32 bits. `a * b + c` does not become an FMA unless the script asks for it.
- Evaluation order is left to right.
- Array accesses always check bounds, unless the compiler proves the check unnecessary.

Sine, cosine and similar functions can vary between platforms. If they must match bit for bit, for example in deterministic multiplayer, they will need our own implementation.

Each test program will run on all three backends and the results will be compared, errors included.

## Security

A VM that does not check types can be corrupted by tampered bytecode. Hence these rules:

- Untrusted packages, such as mods and plugins, are distributed **as source code** and compiled when loaded. If external bytecode is ever accepted, it first goes through a verifier that checks types, registers, jumps and imports.
- A script sees only the imports the host grants it. It has no access to .NET, files or the network.
- **Instructions:** a counter decremented per block, on backward jumps and on calls. The VM and IL count the same way.
- **Memory:** each instance has its own heap with a maximum size. Closing the instance frees all of it.
- **Recursion:** limits on depth and on unmanaged stack size.
- Memory is always handed out zeroed, so data from another script does not leak.

Isolation is in-process: a bug in the VM or in a binding can break it. The verifier and the bindings will need fuzz testing.

## Syntax

**Decided 16 December 2026:** a style close to Rust and Swift. The complete design is in [language.md](language.md). This was the first example, which set the direction:

```rust
struct Mover {
    var position: Vector3
    var velocity: Vector3

    fn update(dt: float) {
        let step = velocity * dt
        if position.y < 0.0 { velocity.y = -velocity.y }
        position += step
    }
}
```

- `let` declares something that does not change and `var` something that does.
- Blocks use braces, types go after the name and statements need no semicolon.

## Roadmap

**Decided 16 December 2026:** the VM, its bytecode and its internal structure come first. Their design is agreed before any implementation starts.

1. Design the VM: bytecode, instruction set, internal structure.
2. Implement it, with programs written directly in bytecode, and measure it against Lua and C#. **Done 16 December 2026**; results in [vm.md](vm.md#measured-results).
3. Design the language ([language.md](language.md)), **done 17 December 2026**. Then build the whole compiler in phases, as planned in [compiler.md](compiler.md#phases) (**decided 17 December 2026**); the phases also cover the language parts of steps 7 and 8, and say where steps 4 to 6 fit between them.
4. **Prototype host:** a plain .NET program, with no engine, where the same script moves thousands of host objects through bindings and batches, on CoreCLR and NativeAOT. Measure the cost of crossing the boundary and correct the design before growing the language. **Done 20 December 2026**; results in [benchmarks.md](benchmarks.md#prototype-host) and what they change in [compiler.md](compiler.md#prototype-host).
5. Add IL and the tests that compare backends. **First part done 21 December 2026** (translation of every function that cannot suspend, and every test on both backends): design in [vm.md](vm.md#translation-to-il), results in [benchmarks.md](benchmarks.md#comparison). **22 December 2026:** short functions and virtual calls to them run in the place of the call, and only the functions that run often are compiled, in the background ([vm.md](vm.md#when-it-compiles)). Looking for a key in a map is 2 to 3 times faster ([vm.md](vm.md#maps-and-sets)), and with IL an event of the game is 1.3 times faster and creating and freeing objects 1.2.
6. Bindings generator.
7. Arrays, strings and classes, with reference counting.
8. C# generation, package loading and tools.
9. Later, and separately: integration extensions for particular engines, built only on the public API.
