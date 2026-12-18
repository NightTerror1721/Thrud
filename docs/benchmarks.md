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
| `dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --compiled` | The programs the compiler can build: C#, Lua, LuaJIT, hand-written bytecode and compiled Thrud; then the compiler's speed |
| `dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --filter *VmBenchmark*` | The same programs with BenchmarkDotNet (CoreCLR only), with `InLuaJit` next to `InCSharp`, `InLua` and `InThrud` |
| `--parse`, `--stages [values\|match\|classes]` | The compiler's front end and stages: see [compiler.md](compiler.md) |

The programs are in `benchmarks/Thrud.Benchmarks/Vm/Workloads.cs` and `Dispatch.cs`; each has its C#, Lua 5.4 and bytecode versions side by side, and the ones the compiler can build also have their Thrud source.

## Comparison

**Measured 18 December 2026** on a Ryzen 7 9800X3D, Windows 11, .NET 10.0.16, CoreCLR, `--quick`. Median, µs; lower is better. "÷ C#" is how many times slower than C# Thrud is; "Lua ÷ Thrud" and "LuaJIT ÷ Thrud" are how many times faster than each Lua Thrud is (below 1 means slower).

| Program | C# | Lua | LuaJIT | Thrud | Thrud ÷ C# | Lua ÷ Thrud | LuaJIT ÷ Thrud |
|---|---:|---:|---:|---:|---:|---:|---:|
| loop | 776.7 | 7,017.3 | — | 5,122.7 | 6.6 | 1.37 | — |
| fib | 1,091.5 | 7,851.4 | — | 3,518.5 | 3.2 | 2.23 | — |
| nbody | 38.8 | 1,340.9 | — | 774.0 | 19.9 | 1.73 | — |
| nbody-local | 38.8 | 1,386.1 | — | 716.1 | 18.5 | 1.94 | — |
| events | 45.9 | 960.5 | — | 244.0 | 5.3 | 3.94 | — |
| host | 152.6 | 2,901.4 | — | 639.4 | 4.2 | 4.54 | — |
| strings | 113.1 | 2,132.2 | — | 920.3 | 8.1 | 2.32 | — |
| dictionary | 541.4 | 1,975.4 | — | 4,103.8 | 7.6 | 0.48 | — |
| sieve | 113.0 | 2,508.7 | — | 1,155.5 | 10.2 | 2.17 | — |
| trees | 117.8 | 4,813.0 | — | 1,009.3 | 8.6 | 4.77 | — |
| virtual1 | 343.1 | 24,445.0 | — | 7,922.1 | 23.1 | 3.09 | — |
| virtual3 | 1,115.2 | 28,121.4 | — | 10,565.6 | 9.5 | 2.66 | — |
| iface1 | 1,579.0 | 26,316.3 | — | 7,553.4 | 4.8 | 3.48 | — |
| iface3 | 1,752.1 | 25,311.2 | — | 10,728.5 | 6.1 | 2.36 | — |
| states | 483.2 | 10,322.9 | — | 6,791.9 | 14.1 | 1.52 | — |

Compiled programs (`--compiled`, same machine): "Compiled ÷ bytecode" compares the compiler's output with the hand-written bytecode.

| Program | C# | Lua | LuaJIT | Bytecode | Compiled | Compiled ÷ bytecode | Compiled ÷ C# | Lua ÷ compiled | LuaJIT ÷ compiled |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| loop | 768.6 | 6,078.2 | — | 5,083.8 | 5,063.2 | 1.00 | 6.6 | 1.20 | — |
| fib | 1,085.6 | 7,638.5 | — | 3,108.5 | 3,405.8 | 1.10 | 3.1 | 2.24 | — |
| nbody-local | 38.7 | 1,173.4 | — | 649.2 | 599.8 | 0.92 | 15.5 | 1.96 | — |
| trees | 118.2 | 5,346.5 | — | 1,054.4 | 1,060.8 | 1.01 | 9.0 | 5.04 | — |
| states | 482.0 | 10,388.3 | — | 8,267.8 | 8,409.4 | 1.02 | 17.4 | 1.24 | — |

### Reading the results

- Thrud's interpreter is faster than Lua 5.4 in every program but `dictionary`, whose hash table is written in bytecode while Lua's is C; the standard library's `Map` will be native (see [vm.md](vm.md#measured-results)).
- C# is 3 to 23 times faster than the interpreter. That gap is what the IL and C# backends exist for.
