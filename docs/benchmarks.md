# Benchmarks

Every performance decision is justified with a measurement (see [architecture.md](architecture.md)). This document describes the benchmark harness, the languages Thrud is compared with, how to run it, and the latest comparison of all of them. Results of specific design questions stay in the document of the part they decided: [vm.md](vm.md#measured-results) for the VM, [compiler.md](compiler.md) for the compiler.

## Languages compared

**Decided 18 December 2026** (Marc): compare with as many references as possible, so that Thrud can be placed between them.

| Column | What it is | Why |
|---|---|---|
| C# | The same program in C# 14, .NET 10, Release, run by the host process (RyuJIT on CoreCLR, or NativeAOT) | The ceiling: what the C# backend aims at |
| Lua | Lua 5.4, the official interpreter, in-process through KeraLua | The interpreter Thrud replaces |
| LuaJIT | LuaJIT 2.1, in-process through its Lua 5.1 C API (`lua51.dll`) | The fastest dynamic scripting language in games: a target for the IL backend, and the bar for the interpreter |
| Thrud | The Thrud VM, from hand-written bytecode (`--quick`) or from the compiler (`--compiled`) | — |

All of them run in the same process and call the same host functions (`get_hp`, `set_hp`) the same way: Lua and LuaJIT through C functions, Thrud through `CallHost`. Before measuring, the harness checks that every language gives exactly the same result, so no language skips work.

### The LuaJIT programs

LuaJIT speaks Lua 5.1. Most Lua 5.4 programs run on it unchanged; three need the way LuaJIT code writes what Lua 5.3 added (`benchmarks/Thrud.Benchmarks/Vm/LuaJitPrograms.cs`):

- `loop` overflows 64-bit integers on purpose. Lua 5.1 numbers are doubles, so it uses FFI 64-bit integers (`1LL`), which wrap as in C#, and the `bit` library for `^` and `>>>`. It returns the number as text (`-123LL`), because the C API can only give a double.
- `states` uses `bit.band` instead of `&`.
- The dispatch programs use `math.floor(a / 2)` instead of `a // 2`.

### Building LuaJIT

LuaJIT is not in the repository. `benchmarks/luajit/build.ps1` clones the official repository at a fixed commit (so every machine measures the same LuaJIT), builds it with the Visual Studio C++ tools (`msvcbuild.bat`) and leaves `lua51.dll` in `benchmarks/luajit/bin`, which git ignores. The benchmark project copies the library next to the program when it exists. Without it, the LuaJIT columns show `-`. The environment variable `THRUD_LUAJIT` can point to another `lua51.dll`.

## Running

From the repository root, Release:

| Command | What it measures |
|---|---|
| `dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --quick [name]` | Every VM program in C#, Lua, LuaJIT and Thrud (hand-written bytecode), in seconds; median of the second half of 0.8 s of runs. Also works with NativeAOT |
| `dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --compiled` | The programs the compiler can build: C#, Lua, LuaJIT, hand-written bytecode and compiled Thrud; then the compiler's speed. With the variable `THRUD_ONLY` set to a program's name, only that program |
| `dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --filter *VmBenchmark*` | The same programs with BenchmarkDotNet (CoreCLR only), with `InLuaJit` next to `InCSharp`, `InLua` and `InThrud` |
| `--parse`, `--stages [values\|match\|classes\|inheritance\|properties\|valuerefs\|nullables\|arrays\|strings\|lists\|maps\|spans\|fixed\|stackstructs\|host\|functions]` | The compiler's front end and stages: see [compiler.md](compiler.md) |
| `dotnet run -c Release --project benchmarks/Thrud.HostPrototype -- [bodies]` | The prototype host: one frame of moving bodies in C#, in a Thrud script crossing the boundary in three ways, and in Lua 5.4 in two (see [Prototype host](#prototype-host)). Published with NativeAOT (`dotnet publish -c Release -r win-x64`), the same |

The programs are in `benchmarks/Thrud.Benchmarks/Vm/Workloads.cs` and `Dispatch.cs`; each has its C#, Lua 5.4 and bytecode versions side by side, and the ones the compiler can build also have their Thrud source.

## Comparison

**Measured 18 December 2026** on a Ryzen 7 9800X3D, Windows 11, .NET 10.0.16, CoreCLR, LuaJIT 2.1 at commit `b82d612`. Each cell is the median of three runs of `--quick`, each run itself a median; µs, lower is better. "Thrud ÷ C#" is how many times slower than C# Thrud is; "Lua ÷ Thrud" and "LuaJIT ÷ Thrud" are how many times faster than each Lua Thrud is (below 1 means slower). Runs differ by up to about 30 % in some programs (`loop` and `dictionary` most), so read the ratios to one significant figure.

| Program | C# | Lua | LuaJIT | Thrud | Thrud ÷ C# | Lua ÷ Thrud | LuaJIT ÷ Thrud |
|---|---:|---:|---:|---:|---:|---:|---:|
| loop | 773.2 | 6,409.7 | 960.9 | 3,423.1 | 4.4 | 1.87 | 0.28 |
| fib | 1,101.3 | 7,515.3 | 748.6 | 3,007.8 | 2.7 | 2.50 | 0.25 |
| nbody | 38.8 | 1,156.8 | 70.2 | 668.9 | 17.2 | 1.73 | 0.10 |
| nbody-local | 38.8 | 1,174.2 | 84.5 | 630.5 | 16.3 | 1.86 | 0.13 |
| events | 45.8 | 949.9 | 600.9 | 240.5 | 5.3 | 3.95 | 2.50 |
| host | 152.6 | 2,539.5 | 1,770.7 | 628.0 | 4.1 | 4.04 | 2.82 |
| strings | 113.2 | 2,058.9 | 535.6 | 961.3 | 8.5 | 2.14 | 0.56 |
| dictionary | 466.5 | 1,871.5 | 323.8 | 4,978.6 | 10.7 | 0.38 | 0.07 |
| sieve | 115.6 | 2,640.0 | 540.4 | 951.4 | 8.2 | 2.77 | 0.57 |
| trees | 119.2 | 4,681.2 | 1,195.4 | 989.8 | 8.3 | 4.73 | 1.21 |
| virtual1 | 344.5 | 24,300.4 | 2,127.6 | 7,934.6 | 23.0 | 3.06 | 0.27 |
| virtual3 | 1,113.5 | 29,166.8 | 6,118.2 | 9,640.9 | 8.7 | 3.03 | 0.63 |
| iface1 | 1,588.3 | 24,976.5 | 2,126.0 | 7,186.4 | 4.5 | 3.48 | 0.30 |
| iface3 | 1,770.2 | 26,147.1 | 5,980.4 | 11,152.1 | 6.3 | 2.34 | 0.54 |
| states | 480.0 | 11,743.8 | 428.0 | 6,805.9 | 14.2 | 1.73 | 0.06 |

Compiled programs (`--compiled`, same machine, median of three runs). "Compiled ÷ bytecode" compares the compiler's output with the hand-written bytecode; each column's median is taken on its own, so in `loop` and `nbody-local` that ratio shows mostly the noise between runs (the single runs gave 0.72 to 1.22).

| Program | C# | Lua | LuaJIT | Bytecode | Compiled | Compiled ÷ bytecode | Compiled ÷ C# | Lua ÷ compiled | LuaJIT ÷ compiled |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| loop | 772.4 | 7,769.8 | 967.3 | 6,775.9 | 5,049.4 | 0.75 | 6.5 | 1.54 | 0.19 |
| fib | 1,101.1 | 7,063.3 | 753.6 | 3,317.5 | 3,258.0 | 0.98 | 3.0 | 2.17 | 0.23 |
| nbody-local | 39.4 | 1,202.6 | 70.3 | 654.9 | 790.5 | 1.21 | 20.1 | 1.52 | 0.09 |
| trees | 163.4 | 6,885.4 | 1,419.1 | 1,354.2 | 1,396.8 | 1.03 | 8.5 | 4.93 | 1.02 |
| states | 781.3 | 13,027.0 | 432.4 | 8,813.9 | 8,775.3 | 1.00 | 11.2 | 1.48 | 0.05 |

### Reading the results

The four languages fall in this order: C#, then LuaJIT, then Thrud, then Lua 5.4.

- **Against Lua 5.4**, Thrud's interpreter is 1.7 to 4.7 times as fast in every program but `dictionary`, whose hash table is written in bytecode while Lua's is C. The native `Map` of phase 5 makes it a quarter faster, still below Lua (see [Programs added later](#programs-added-later)).
- **Against LuaJIT**, the interpreter is faster only where the work crosses into the host or allocates: `host` (2.8×), `events` (2.5×) and `trees` (1.2×). Those are the cases the design optimizes, and the ones LuaJIT's trace compiler does not compile: calls to C functions through the Lua API run interpreted. Everywhere else LuaJIT is 1.6 to 16 times faster than the interpreter: `states` 16×, `dictionary` 14×, `nbody` 10×, `fib` 4×, `loop` 3.6×.
- **LuaJIT against C#**: LuaJIT takes 0.7 to 1.3 times C#'s time in `fib`, `dictionary`, `states`, `loop` and `iface1`, and 2 to 13 times elsewhere, most in host calls (`events` 13×, `host` 12×) and allocation (`trees` 10×). So LuaJIT's speed is reachable only by compiling to machine code: the IL backend and the C# backend are what can match or pass it, as an interpreter cannot. The interpreter's target stays Lua 5.4 and the host crossings.
- C# is 3 to 23 times faster than the interpreter. That gap is what the IL and C# backends exist for.
### Programs added later

These came after the comparison above, so they have no LuaJIT column yet; it is filled when the table is measured again with LuaJIT.

| Program | Added | What it does |
|---|---|---|
| lists | 20 Dec 2026 | A list grown from empty with 100,000 `add`, walked with `for`, changed in place through its indexes and emptied with `pop`. In Lua, a table with `#t + 1`, `ipairs` and `t[#t] = nil`; in C#, `List<int>` |
| maps | 20 Dec 2026 | 100,000 counts into a map of 1,000 integer keys, a walk over its keys and values, 500 removals, then 100,000 additions to a set of 4,096 integers. In Lua, tables with `pairs`; in C#, `Dictionary<int, int>` and `HashSet<int>` |
| spans | 20 Dec 2026 | 100 windows of 5,000 elements of an array of 10,000 integers, each summed by a function that takes a `Span<int>`, then the first half of the array changed with `for ref`. In Lua, a function that takes the table and two indexes; in C#, `Span<int>` and `foreach (ref int x in …)` |
| fixed | 20 Dec 2026 | 100,000 turns that add to one of eight counters of an inventory, a struct with an `int[8]`, through a method that takes the slot, and sum three values with a function that takes `params`. In Lua, a table of eight numbers and a function of `...`; in C#, an `[InlineArray(8)]` struct and `params ReadOnlySpan<int>` |
| stackstructs | 20 Dec 2026 | A reader over an `int[]` of 100,000 elements, a `stack struct` with a `Span<int>` and a position, advanced by a method that changes it, multiplying the elements two by two. In Lua, a table with the array and the position; in C#, a `ref struct` |
| funcs | 20 Dec 2026 | An array of four function values, one called per iteration with the running sum and the index, 1,000,000 times. In Lua, a table of four local functions; in C#, an array of `Func<long, long, long>` |
| subscribers | 20 Dec 2026 | An event of a class with four subscribers, lambdas that change a shared variable, raised 250,000 times by a method of the class. In Lua, a table of four closures walked with a numeric `for`; in C#, an `event Action<long>` raised with `?.Invoke` |
| closures | 20 Dec 2026 | An array of four closures, three that keep a number and one that changes a shared variable, one called per iteration with the running sum plus the index, 1,000,000 times. In Lua, a table of four closures with an upvalue; in C#, an array of `Func<long, long>` of lambdas |
| exceptions | 21 Dec 2026 | A call inside a `try` 100,000 times, which throws an exception class of the script once in a hundred, caught by class one frame up. In Lua, `pcall` and `error` with a table; in C#, a class derived from `Exception` and `try`/`catch` |
| cleanup | 21 Dec 2026 | A function 100,000 times that takes a resource with `using`, changes a field with `defer` and returns. In Lua, two `<close>` variables; in C#, `using` and `try`/`finally` |
| checked | 21 Dec 2026 | A loop of 1,000,000 turns with a conversion to `u8`, a product, a sum and a sum of 64 bits, all inside `checked`. In Lua, each result compared with its limits; in C#, its own `checked` |

**Measured 20 December 2026**, same machine, CoreCLR, `--compiled`, three runs (five for `stackstructs`), µs, the median of each column:

| Program | C# | Lua | Bytecode | Compiled | Compiled ÷ bytecode | Compiled ÷ C# | Lua ÷ compiled |
|---|---:|---:|---:|---:|---:|---:|---:|
| lists | 298.1 | 10,533.6 | 3,084.1 | 3,671.6 | 1.19 | 12.3 | 2.87 |
| maps | 417.5 | 1,794.2 | 6,842.5 | 6,822.9 | 1.00 | 16.3 | 0.26 |
| spans | 107.7 | 2,244.1 | 2,618.1 | 2,623.2 | 1.00 | 24.4 | 0.86 |
| fixed | 231.2 | 13,990.8 | 6,674.0 | 7,211.7 | 1.08 | 31.1 | 1.94 |
| stackstructs | 103.7 | 4,825.6 | 1,738.8 | 2,216.9 | 1.27 | 21.4 | 2.17 |
| funcs ¹ | 2,504.6 | 17,922.8 | 10,702.3 | 11,162.5 | 1.04 | 4.5 | 1.61 |
| closures ² | 2,495.0 | 16,675.8 | 11,662.0 | 15,199.0 | 1.30 | 6.1 | 1.10 |
| subscribers ³ | 4,023.8 | 28,844.1 | 16,686.8 | 16,103.8 | 0.97 | 4.0 | 1.79 |
| exceptions ⁴ | 1,626.0 | 7,585.3 | 1,177.2 | 1,260.9 | 1.05 | 0.8 | 6.12 |
| cleanup ⁵ | 812.5 | 15,351.5 | 5,826.7 | 6,189.3 | 1.07 | 7.6 | 2.49 |
| checked ⁶ | 2,957.0 | 22,973.3 | – | 5,589.6 | 6,222.0 | 1.11 | 2.1 | 3.68 |
| dictionary | 466.4 | 1,804.9 | 3,974.8 | 3,011.5 | 0.76 | 6.5 | 0.60 |

¹ Measured the same day, four runs, after the others. Calling a value costs C# a delegate call; the 4.5 is the smallest gap to C# of these programs, since C# pays for the indirect calls too.

² Measured the same day, four runs, after `funcs`. The compiled version counts the environment of each closure it calls, which the hand-written one borrows; that is the 1.30 ([compiler.md](compiler.md#phase-6-functions-as-values) has why).

³ Measured the same day, seven runs, with Unity open on the machine: each run's ratio to the hand-written bytecode went from 0.68 to 1.27. A raise borrows the environment of each subscriber, as the hand-written version does, since nothing writes an array of subscribers once it is made; before that the compiled version was 1.34.

⁴ Measured 21 December 2026, three runs. The only program where the compiled version is faster than C#: a .NET exception costs about 1.5 µs, and a script's is an object and a search of the table of handlers ([compiler.md](compiler.md#phase-7-errors-and-cleanup) has the rest).

⁵ Measured 21 December 2026, three runs; each run's ratio to the hand-written bytecode went from 0.95 to 1.16. C# inlines the two small methods; LuaJIT has no `<close>`, so its version calls the cleanup at the end.

⁶ Measured 21 December 2026, three runs. The same loop without `checked` takes a similar time ([compiler.md](compiler.md#phase-7-errors-and-cleanup)). LuaJIT was not built on the machine.

`dictionary` is in the comparison above, with its hash table written in bytecode; since the fourth part of phase 5 it also has a Thrud version, which uses the native `Map` and is a quarter faster than that bytecode, though still slower than Lua ([compiler.md](compiler.md#phase-5-data) has why).

## Prototype host

Step 4 of the [roadmap](architecture.md#roadmap): `benchmarks/Thrud.HostPrototype`, a plain .NET program with no engine. The host keeps 10,000 bodies, each a position and a velocity of three `f32`, in one array that the GC does not move. One frame moves every body, bounces it off the ground and lets it fall; every version does exactly that work and must leave the same bodies as C# (the Thrud ones bit for bit, Lua within 10⁻⁴, since it computes in doubles). The script is compiled by the host from source against a host module, `game.world`, with `extern fn count`, `body` and `setBody`.

| Version | How it crosses the boundary |
|---|---|
| C# | It does not: a loop over the array |
| Thrud, batched entry | One call into the script per frame, `update(bodies: Span<Body>, dt)`, which changes the host's memory in place with `for ref` |
| Thrud, host calls per body | One call into the script per frame, which calls the host twice per body: `body(i)` returns six `f32` and `setBody(i, b)` takes them |
| Thrud, entry per body | The host calls `step(b, dt) -> Body` once per body, with `Instance.Invoke` |
| Lua, host calls per body | As the second Thrud version, with C functions of the Lua API that return and take six numbers |
| Lua, bodies in tables | Lua's own tables, with no crossing: what the interpreter costs alone |

**Measured 20 December 2026**, same machine, 10,000 bodies, median frame of the second half of 0.8 s of frames, two runs on CoreCLR and three on NativeAOT, which differ by under 3 %:

| Version | CoreCLR µs/frame | ns/body | ÷ C# | NativeAOT µs/frame | ns/body | ÷ C# |
|---|---:|---:|---:|---:|---:|---:|
| C# | 8.9 | 0.9 | 1.0 | 13.4 | 1.3 | 1.0 |
| Thrud, batched entry | 238 | 23.8 | 26.7 | 244 | 24.4 | 18.2 |
| Thrud, host calls per body | 400 | 40.0 | 44.9 | 401 | 40.1 | 30.0 |
| Thrud, entry per body | 470 | 47.0 | 52.8 | 500 | 50.0 | 37.3 |
| Lua, host calls per body | 1,140 | 114 | 128 | 1,463 | 146 | 109 |
| Lua, bodies in tables | 526 | 52.7 | 59.2 | 500 | 50.0 | 37.3 |

Reading it:

- **Batched entry is the fastest way, and the one to design for.** Thrud's batched script is twice as fast as Lua with its bodies in its own tables, and 4.8 to 6 times as fast as Lua crossing to the host. Its 24 ns per body are the interpreter's: about 30 instructions per body, half of them loads and stores of the body's fields, plus a call to `advance` that is not inlined (inlining is phase 14). That is the same ratio to C# as the other compiled programs (`stackstructs` 21×), and the gap the IL and C# backends exist for.
- **A call to the host costs about 8 ns**, with six `f32` in or out: the version with two per body takes 16 ns more per body than the batched one. In Lua the same call costs about 31 ns on CoreCLR and 48 ns on NativeAOT, where KeraLua's callbacks into .NET are slower. So calls to the host one object at a time stay usable in Thrud, though here they add two thirds to the script's own work.
- **A call from the host into the script costs about 23 ns**, more than two calls to the host: the entry per body takes that much more per body than the batched one, where the work in the script is the same plus a copy of the body in and out. `Invoke` saves and restores the state of the caller, resets the instruction budget, checks the queue of deferred releases and copies the arguments and results; most of that is needed once per entry, not once per object. So per-object entries from the host are the slow path, and batched entry points stay the design (see [compiler.md](compiler.md#prototype-host)).
- **NativeAOT** runs Thrud at the same speed as CoreCLR (within 3 % in the batched version, 6 % in the entry per body). C#'s own loop is 1.5 times slower there, without the JIT's dynamic optimizations, so the ratios to C# are lower on NativeAOT.
- **Compiling the script** takes 115 to 160 ms the first time on CoreCLR, almost all of it the JIT compiling the compiler, and 1.5 ms on NativeAOT, where the compiler is already machine code. A game that compiles mods at load time on CoreCLR pays that start once.

These numbers are derived from differences between versions, not measured on their own, so they are approximate.
