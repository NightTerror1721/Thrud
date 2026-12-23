# Benchmarks

Every performance decision is justified with a measurement (see [architecture.md](architecture.md)). This document describes the benchmark harness, the languages Thrud is compared with, how to run it, and the latest comparison of all of them. Results of specific design questions stay in the document of the part they decided: [vm.md](vm.md#measured-results) for the VM, [compiler.md](compiler.md) for the compiler.

## Languages compared

**Decided 18 December 2026** (Marc): compare with as many references as possible, so that Thrud can be placed between them.

| Column | What it is | Why |
|---|---|---|
| C# | The same program in C# 14, .NET 10, Release, run by the host process (RyuJIT on CoreCLR, or NativeAOT) | The ceiling: what the C# backend aims at |
| Lua | Lua 5.4, the official interpreter, in-process through KeraLua | The interpreter Thrud replaces |
| LuaJIT | LuaJIT 2.1, in-process through its Lua 5.1 C API (`lua51.dll`) | The fastest dynamic scripting language in games: a target for the IL backend, and the bar for the interpreter |
| Thrud | The Thrud VM, from hand-written bytecode (`--quick`) or from the compiler (`--compiled`); and, in `--compiled`, what the compiler makes, translated to IL | — |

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
| `dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --compiled` | Every program in C#, Lua, LuaJIT, hand-written bytecode, compiled Thrud and its translation to IL; then the speed of the compiler and of loading a module, with and without IL. With the variable `THRUD_ONLY` set to a program's name, only that program |
| `dotnet publish -c Release -r win-x64 benchmarks/Thrud.Benchmarks -p:PublishAot=true`, then the published program with `--compiled` or `--quick` | The same with NativeAOT. It needs the Visual Studio C++ tools, with `vswhere` on the PATH |
| `dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --filter *VmBenchmark*` | The same programs with BenchmarkDotNet (CoreCLR only), with `InLuaJit` next to `InCSharp`, `InLua` and `InThrud` |
| `dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --warmup` | How long each program takes from loading it until it has run once, 10 times and 100 times, on the interpreter, with all the IL compiled when loading and with only what runs often. `THRUD_ONLY` works here too |
| `--parse`, `--stages [values\|match\|classes\|inheritance\|properties\|valuerefs\|nullables\|arrays\|strings\|lists\|maps\|spans\|fixed\|stackstructs\|host\|functions\|lambdas\|events\|exceptions\|cleanup\|checked\|generics\|generictypes\|contracts\|variance\|generators\|waits]` | The compiler's front end and stages: see [compiler.md](compiler.md) |
| `dotnet run -c Release --project benchmarks/Thrud.HostPrototype -- [bodies]` | The prototype host: one frame of moving bodies in C#, in a Thrud script crossing the boundary in three ways, in Lua 5.4 in two and in LuaJIT in three (see [Prototype host](#prototype-host)). Published with NativeAOT (`dotnet publish -c Release -r win-x64`), the same |

The programs are in `benchmarks/Thrud.Benchmarks/Vm/Workloads.cs` and `Dispatch.cs`; each has its C#, Lua 5.4, bytecode and Thrud versions side by side.

## Comparison

**Measured 21 December 2026** on a Ryzen 7 9800X3D, Windows 11, LuaJIT 2.1 at commit `b82d612`, with `--compiled`: every program, on both runtimes, with everything the language had after phase 7. `checked` came with phase 7c, after the others were measured: a whole run repeated with that VM gave the same results within the noise (Thrud 5 % faster on CoreCLR and 2 % on NativeAOT). Each cell is the median of five runs, alternating CoreCLR and NativeAOT, each run itself a median; µs, lower is better. Every version of a program gives exactly the same result.

- **Bytecode** is the program written by hand in bytecode, and **Compiled** is what the compiler makes of its Thrud source. Both run in the VM's interpreter; [IL](#translated-to-il) is measured apart. CoreCLR or NativeAOT is what compiles the interpreter, and the C# column.
- "Compiled ÷ C#" is how many times slower than C# Thrud is; "Lua ÷ compiled" and "LuaJIT ÷ compiled" are how many times faster than each Lua Thrud is (below 1 means slower).
- The machine had other programs open, Unity among them, and single runs of one program differ by up to 2 times. Read the ratios to one significant figure, and those between 0.8 and 1.2 as a tie.

### On CoreCLR

.NET 10.0.16.

| Program | C# | Lua | LuaJIT | Bytecode | Compiled | Compiled ÷ bytecode | Compiled ÷ C# | Lua ÷ compiled | LuaJIT ÷ compiled |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| loop | 777.6 | 6,143.4 | 964.8 | 5,214.0 | 5,037.2 | 0.97 | 6.5 | 1.22 | 0.19 |
| fib | 1,107.9 | 6,929.1 | 744.6 | 3,294.5 | 3,413.2 | 1.04 | 3.1 | 2.03 | 0.22 |
| nbody | 39.1 | 1,270.3 | 71.8 | 618.2 | 851.6 | 1.38 | 21.8 | 1.49 | 0.08 |
| nbody-local | 40.1 | 1,218.3 | 70.4 | 647.4 | 604.2 | 0.93 | 15.1 | 2.02 | 0.12 |
| events | 45.8 | 1,002.6 | 649.3 | 261.2 | 246.3 | 0.94 | 5.4 | 4.07 | 2.64 |
| host | 154.6 | 2,627.3 | 1,794.4 | 640.6 | 685.4 | 1.07 | 4.4 | 3.83 | 2.62 |
| strings | 117.0 | 2,213.6 | 569.1 | 990.3 | 727.1 | 0.73 | 6.2 | 3.04 | 0.78 |
| dictionary | 518.3 | 2,050.6 | 308.1 | 4,369.6 | 3,187.8 | 0.73 | 6.2 | 0.64 | 0.10 |
| sieve | 116.2 | 2,985.4 | 658.8 | 1,232.1 | 1,304.6 | 1.06 | 11.2 | 2.29 | 0.50 |
| lists | 300.7 | 12,701.3 | 3,966.9 | 3,432.8 | 3,942.8 | 1.15 | 13.1 | 3.22 | 1.01 |
| maps | 435.7 | 1,870.1 | 211.8 | 7,205.5 | 7,320.2 | 1.02 | 16.8 | 0.26 | 0.03 |
| spans | 111.5 | 2,346.4 | 244.2 | 2,746.3 | 2,700.8 | 0.98 | 24.2 | 0.87 | 0.09 |
| fixed | 234.6 | 14,579.4 | 5,629.3 | 6,824.1 | 7,289.7 | 1.07 | 31.1 | 2.00 | 0.77 |
| stackstructs | 114.0 | 4,771.8 | 594.4 | 1,769.8 | 2,328.7 | 1.32 | 20.4 | 2.05 | 0.26 |
| trees | 119.9 | 4,840.7 | 1,151.2 | 1,080.8 | 1,140.9 | 1.06 | 9.5 | 4.24 | 1.01 |
| virtual1 | 365.4 | 27,543.7 | 2,203.4 | 9,527.4 | 10,469.9 | 1.10 | 28.7 | 2.63 | 0.21 |
| virtual3 | 1,154.4 | 30,740.1 | 6,319.0 | 9,900.4 | 10,984.6 | 1.11 | 9.5 | 2.80 | 0.58 |
| iface1 | 1,608.7 | 26,419.5 | 2,213.2 | 7,987.3 | 9,468.4 | 1.19 | 5.9 | 2.79 | 0.23 |
| iface3 | 1,768.4 | 29,523.5 | 6,047.4 | 11,679.9 | 12,368.7 | 1.06 | 7.0 | 2.39 | 0.49 |
| states | 482.3 | 10,344.2 | 427.9 | 6,749.8 | 7,020.1 | 1.04 | 14.6 | 1.47 | 0.06 |
| funcs | 2,535.1 | 22,883.4 | 5,901.9 | 15,040.9 | 14,111.7 | 0.94 | 5.6 | 1.62 | 0.42 |
| closures | 2,520.6 | 19,709.5 | 5,599.7 | 14,663.5 | 18,220.0 | 1.24 | 7.2 | 1.08 | 0.31 |
| subscribers | 3,902.2 | 22,959.4 | 9,787.7 | 15,534.4 | 17,545.4 | 1.13 | 4.5 | 1.31 | 0.56 |
| exceptions | 1,461.1 | 7,450.7 | 2,365.4 | 1,139.5 | 1,466.9 | 1.29 | 1.0 | 5.08 | 1.61 |
| cleanup | 633.8 | 9,585.1 | 1,003.3 | 3,619.6 | 3,510.2 | 0.97 | 5.5 | 2.73 | 0.29 |
| checked | 2,957.9 | 22,729.3 | 5,605.8 | 5,634.5 | 6,269.6 | 1.11 | 2.1 | 3.63 | 0.89 |
| **Geometric mean** | | | | | | **1.05** | **8.3** | **1.98** | **0.35** |

### Translated to IL

**Measured 21 December 2026**, on the same machine and on CoreCLR, which is the only one with a JIT. Each cell is the median of three runs of `--compiled`. "VM" and "IL" run the same bytecode, from the compiler.

| Program | C# | Lua | LuaJIT | VM | IL | IL ÷ C# | VM ÷ IL | Lua ÷ IL | LuaJIT ÷ IL |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| loop | 769.3 | 7,252.3 | 961.5 | 3,523.4 | 767.4 | 1.00 | 4.6 | 9.5 | 1.25 |
| fib | 1,147.2 | 7,976.7 | 761.7 | 3,578.5 | 1,756.3 | 1.53 | 2.0 | 4.5 | 0.43 |
| nbody | 40.2 | 1,224.9 | 74.4 | 686.3 | 57.1 | 1.42 | 12.0 | 21.5 | 1.30 |
| nbody-local | 41.0 | 1,296.3 | 72.1 | 589.3 | 60.4 | 1.47 | 9.8 | 21.5 | 1.19 |
| events | 45.9 | 994.3 | 615.7 | 263.1 | 245.9 | 5.4 | 1.07 | 4.0 | 2.5 |
| host | 154.9 | 2,694.6 | 1,895.4 | 693.0 | 516.9 | 3.3 | 1.34 | 5.2 | 3.7 |
| strings | 116.2 | 2,241.7 | 548.6 | 674.8 | 525.8 | 4.5 | 1.28 | 4.3 | 1.04 |
| dictionary | 474.0 | 2,411.1 | 324.1 | 3,224.1 | 1,624.9 | 3.4 | 2.0 | 1.48 | 0.20 |
| sieve | 119.1 | 2,662.1 | 628.5 | 1,116.9 | 154.3 | 1.30 | 7.2 | 17.3 | 4.1 |
| lists | 312.8 | 11,849.0 | 3,967.5 | 3,151.5 | 753.1 | 2.4 | 4.2 | 15.7 | 5.3 |
| maps | 437.1 | 2,008.5 | 215.4 | 7,719.5 | 5,823.9 | 13.3 | 1.33 | 0.34 | 0.04 |
| spans | 111.7 | 2,352.9 | 238.2 | 2,167.4 | 141.7 | 1.27 | 15.3 | 16.6 | 1.68 |
| fixed | 233.0 | 16,112.9 | 6,146.5 | 5,901.9 | 1,005.9 | 4.3 | 5.9 | 16.0 | 6.1 |
| stackstructs | 117.8 | 5,367.4 | 557.0 | 1,693.4 | 383.5 | 3.3 | 4.4 | 14.0 | 1.45 |
| trees | 121.5 | 5,062.4 | 1,209.2 | 1,100.6 | 609.1 | 5.0 | 1.81 | 8.3 | 2.0 |
| virtual1 | 357.0 | 28,366.4 | 2,344.4 | 11,016.4 | 2,282.1 | 6.4 | 4.8 | 12.4 | 1.03 |
| virtual3 | 1,146.2 | 31,140.5 | 6,526.9 | 11,545.8 | 2,311.9 | 2.0 | 5.0 | 13.5 | 2.8 |
| iface1 | 1,718.6 | 27,950.3 | 2,274.5 | 8,888.6 | 2,412.9 | 1.40 | 3.7 | 11.6 | 0.94 |
| iface3 | 1,800.4 | 28,101.2 | 6,427.5 | 12,482.7 | 4,155.2 | 2.3 | 3.0 | 6.8 | 1.55 |
| states | 497.6 | 11,051.6 | 428.5 | 7,151.4 | 743.3 | 1.49 | 9.6 | 14.9 | 0.58 |
| funcs | 2,636.1 | 19,362.9 | 5,915.0 | 12,860.2 | 3,149.0 | 1.19 | 4.1 | 6.1 | 1.88 |
| closures | 2,518.5 | 22,422.9 | 5,620.2 | 16,391.6 | 3,906.4 | 1.55 | 4.2 | 5.7 | 1.44 |
| subscribers | 3,981.3 | 25,442.5 | 11,428.8 | 14,443.1 | 4,416.3 | 1.11 | 3.3 | 5.8 | 2.6 |
| exceptions | 1,525.3 | 7,378.1 | 2,761.3 | 1,204.8 | 322.7 | 0.21 | 3.7 | 22.9 | 8.6 |
| cleanup | 639.4 | 10,910.4 | 1,004.2 | 3,785.5 | 856.4 | 1.34 | 4.4 | 12.7 | 1.17 |
| checked | 2,967.4 | 26,981.1 | 5,617.1 | 7,339.9 | 3,047.3 | 1.03 | 2.4 | 8.9 | 1.84 |
| **Geometric mean** | | | | | | **2.05** | **3.71** | **8.30** | **1.43** |

- **Against the interpreter**, IL is 3.7 times faster on average, and 10 to 15 in loops over numbers and memory (`nbody`, `spans`, `states`).
- **Against C#**, it takes twice as long on average, where the interpreter took 7.6 times. It ties in `loop` and `checked`, and is within 1.6 times in half of the programs.
- **Against LuaJIT**, it is 1.4 times faster on average and wins or ties in 22 of the 26 programs. LuaJIT keeps `maps`, `dictionary`, `fib` and `states`.
- **Where it gains little**, the time is in the runtime and not in the script: `maps` and `strings` (native functions, faster since then, as explained below), `events` (entering a script from the host, 25 ns each time) and `host` (both faster since then too). Those are the next places to look at, and an improvement there helps the interpreter too.
- **Calls** cost about 6 ns less than in the interpreter, but arguments still travel in memory. In later runs `fib` is at 1.24 times C#, so passing them in CPU registers has little left to gain there. Virtual calls were 6.3 times slower than C# in `virtual1` until their code went in the place of the call too, as explained below.
- `exceptions` is 5 times faster than C#, because a Thrud exception does not use those of .NET.

**Short functions in the place of their calls** ([vm.md](vm.md#short-functions)), **Measured (2026-12-21)**: medians of three alternate runs of the version before and after, in µs. The table above is from before.

| Program | C# | IL before | IL after | Before ÷ after | IL ÷ C# after |
|---|---:|---:|---:|---:|---:|
| stackstructs | 104.8 | 373.3 | 126.2 | 2.96 | 1.20 |
| cleanup | 632.4 | 803.7 | 648.1 | 1.24 | 1.02 |
| fixed | 231.2 | 981.4 | 870.4 | 1.13 | 3.8 |

- `nbody`, `nbody-local` and `sieve` were also 1.13 to 1.39 times faster in these runs, but `sieve` was slower in an earlier set, so those differences are not credited to this change.
- The rest stay within 5 %, except `subscribers`, whose runs vary by 30 % in both versions. Most of their calls are virtual, through function values or to native functions, which this does not touch.
- Loading the module of 556 functions takes the same time (18 ms on 16 threads) and 4 % more managed memory.
- The first version made `exceptions` slower, by 10 to 60 %: a function called 100,000 times carried the code of a constructor that ran in one of each 100 calls, and checked on entry whether it fitted. Now calls outside loops make that check themselves, and those that make what is thrown are not replaced.

**Virtual calls to short functions** ([vm.md](vm.md#virtual-calls)), **Measured (2026-12-22)**: medians of three alternate runs of the version before and after, in µs, for a million calls.

| Program | C# | IL before | IL after | Before ÷ after | IL ÷ C# after |
|---|---:|---:|---:|---:|---:|
| virtual1 | 369.6 | 2,405.7 | 733.0 | 3.3 | 1.98 |
| virtual3 | 1,176.2 | 2,341.3 | 703.7 | 3.3 | 0.60 |
| iface1 | 1,661.4 | 2,503.3 | 605.3 | 4.1 | 0.36 |
| iface3 | 1,899.1 | 4,234.0 | 691.8 | 6.1 | 0.36 |

- Thrud is faster than C# in three of the four because it knows the classes when it compiles, and checks for all of them. The JIT of C# only guesses one from what it has seen. In some runs it guesses right in `iface1` and takes 350 µs.
- These methods have one line, which is the best case: the longer the method, the less the call matters. The programs also have only three classes. A call that can run more than three functions is not faster than before.
- The other programs do not change: `states` was 1.5 times faster in these runs, but it had also given both times before this change. `stackstructs`, which seemed slower in them, gave the same in four more pairs.
- Loading the module of 556 functions takes the same time and less than 1 % more managed memory.

**Maps and strings** ([vm.md](vm.md#maps-and-sets)), **Measured (2026-12-22)**: the version before and after, in µs, alternating them with the process fixed to one core. "C#" is the table above, so the last column is approximate.

| Program | VM before | VM after | | IL before | IL after | | IL ÷ C# after |
|---|---:|---:|---:|---:|---:|---:|---:|
| maps | 6,806 | 4,396 | 1.5× | 5,273 | 1,602 | 3.3× | 3.7 |
| dictionary | 2,832 | 1,978 | 1.4× | 1,582 | 719 | 2.2× | 1.5 |
| strings | 636 | 530 | 1.2× | 509 | 411 | 1.2× | 3.5 |

- Three more rounds, with the machine busier and every time 1.6 times longer, gave the same ratios: 3.0, 2.4 and 1.2 in IL, and 1.7, 1.5 and 1.2 in the interpreter.
- **Maps** checked the class and the entries field by field in each call, and kept what they read in memory instead of in CPU registers. A lookup went from about 17 to about 5 ns, the rest of the loop included.
- **Strings** wrote integers with the general format of .NET, and freed each string through the list that is for objects with others inside.
- With IL, `maps` is now faster than Lua 5.4, and LuaJIT is still 7 times faster in it and 2 in `dictionary`.
- The other 23 programs do not change: in two rounds they stay within 7 %, except `lists` (1.16 times faster in the interpreter) and the programs of virtual calls, which move up to 16 % in both directions.

**Entering scripts, calling the game and creating objects**, **Measured (2026-12-22)**: medians of the version before and after, in µs, alternating them with the process fixed to one core (5 pairs; 12 in `trees`).

| Program | VM before | VM after | | IL before | IL after | |
|---|---:|---:|---:|---:|---:|---:|
| events | 245 | 234 | 1.05× | 240 | 181 | 1.33× |
| host | 678 | 670 | 1.01× | 496 | 344 | 1.44× |
| trees | 929 | 826 | 1.13× | 443 | 378 | 1.18× |

- **`host`:** calling a game function from IL went through two methods of the runtime, and now through one: from 5.0 to 3.4 ns. The interpreter already went through one.
- **`events`:** besides that, entering a script costs about 3 ns less. An event with its two calls to the game takes 18 ns.
- **`trees`:** in shorter sets of runs, with the machine busier, the difference has been up to 1.6 times in IL.
- Removing the `try` around the entry gave nothing that could be told from the noise with IL, so it stays: it keeps the instance usable if a debugger throws.
- In one round of all the programs, no other one was slower in a way that lasted: `sieve` and `iface1` seemed to be, and gave the same time as before when repeated.

**Loading** the generated module of 10,014 lines (556 functions, 16,457 instructions), **Measured (2026-12-21)** in three alternate runs of the version before and after making the loader cheaper:

| | Time before | Time after | Memory before | Memory after |
|---|---:|---:|---:|---:|
| Interpreter, verification included | 16 to 18 ms | 4 to 6 ms | 16,988 KiB | 158 KiB |
| IL, 16 threads | 37 to 45 ms | 24 to 27 ms | 21,801 KiB | 4,971 KiB |
| IL, 1 thread | 208 to 220 ms | 190 to 199 ms | 19,100 KiB | 4,968 KiB |

Memory is managed memory; the memory of the interpreter depends on how far the JIT has optimized the loader, so the "before" column has also given 14 MiB, with times of 4 to 7 ms. What changed:

- **The verifier** was 97 % of the time. It wrote the text of every error before knowing whether there was one, and made its tables again for each function. Now it writes the text only when it fails and uses the same buffers for all the functions. In the larger generated modules (69,000 to 152,000 instructions) it went from 15 to 43 ms and 60 to 160 MiB, to 3 to 8 ms and less than 200 KiB.
- **In a process that has just started**, when the JIT has not optimized anything yet, verifying went from 26 to about 10 ms, and from 160 to about 20 in the module with the most instructions.
- **Reading the file** shares the signatures that are written the same: from 778 to 179 KiB.
- **Linking** looked for each type in a list. With many types (the generated program of `defer` and `using`) it went from about 11 to about 2 ms.

**Compiling only what runs often** ([vm.md](vm.md#when-it-compiles)), **Measured (2026-12-22)**. Loading the same module, medians of three runs:

| | Time | Managed memory | |
|---|---:|---:|---|
| Interpreter | 4.3 ms | 158 KiB | |
| IL, all when loaded, 16 threads | 24.8 ms | 5,187 KiB | |
| IL, all when loaded, 1 thread | 188.9 ms | 5,183 KiB | Nearly the work of the 16 threads together |
| IL, what runs often (the default) | 4.1 ms | 159 KiB | The rest is paid for each function that turns out to run often |

And with `--warmup`, milliseconds from loading a program until it has run once, 10 times and 100 times. Medians of three runs, each the median of five:

| Program | Interpreter | IL when loaded | IL when it runs often |
|---|---:|---:|---:|
| events | 0.52 / 3.7 / 35 | 0.76 / 3.8 / 33 | 0.55 / 3.5 / 33 |
| nbody | 0.93 / 7.1 / 71 | 1.44 / 1.9 / 6.3 | 0.68 / 1.9 / 6.3 |
| lists | 4.0 / 33 / 308 | 2.2 / 8.6 / 75 | 3.5 / 12.6 / 77 |
| fib | 3.3 / 31 / 314 | 2.2 / 14.7 / 142 | 2.1 / 14.5 / 144 |
| virtual1 | 10.4 / 100 / 1,008 | 3.1 / 9.0 / 64 | 10.2 / 26 / 84 |
| All 26, added | 137 / 1,319 / 13,233 | 65 / 339 / 3,106 | 124 / 493 / 3,270 |

- **Once compiled, the speed is the same**: from the run 10 to the 100, 24 of the 26 programs take the same in both ways, within 10 %. The other two are `states` (1.4 times slower), which has given two different times since before this change, and `iface1` (faster).
- **What is lost** is what runs on the interpreter until the code is ready, a few milliseconds for each program. These programs are the worst case, because they are a loop of up to 14 ms in a single call, which stays on the interpreter until it ends. A function that a game calls once per frame is compiled after 30 frames at most, half a second, and before if it works a lot.

**The interpreter** did not get slower by being able to call compiled code: in alternate runs with the previous version, `fib`, `virtual1` and `iface1` gave the same times. `checked` did, by up to 1.5 times in some runs, although the JIT produces the same machine code for its instructions; NativeAOT had shown the same slowdown before. It depends on where the code ends up in memory, not on what it does.

**Where the code of the interpreter ends up**, **Measured (2026-12-22)**. .NET places the method that runs the bytecode, `Interpreter.Run`, at a multiple of 32 bytes, and whether it is also a multiple of 64 depends on what was compiled before it. A test that compiled other methods first, to move it, measured a simple loop at ten addresses: 2.93 ms in all those that are multiples of 64, and 3.63 ms, 24 % more, in all the others. Two versions of the runtime gave the same two times.

So any change in the program could make the interpreter faster or slower without touching it. In `--compiled`, `loop` and `checked` had gone from one version to another 1.4 to 1.5 times slower while the machine code was the same instruction by instruction.

Now the runtime places it at a multiple of 64 when it creates the first instance ([vm.md](vm.md#size-of-the-set-and-the-instruction-cache)). To see what that is worth, all the programs ran on the interpreter with the code placed on purpose in each of the two positions, four alternate rounds. In the bad position they take **8 % more on average**, comparing medians. `loop` takes 1.47 times as long, `stackstructs` 1.3, and `spans`, `sieve` and `fixed` 1.2. `events`, `virtual1` and `virtual3` were 6 to 8 % faster there by the medians, but at most 3 % by the best round of each. The machine had other work, so differences below 10 % say little.

**On NativeAOT the address is not what makes `loop` and `checked` slower.** The benchmark program had the interpreter in the bad position, but another build with it at a multiple of 64 gave about the same times: 4.9 to 5.4 ms in `loop` and 9.8 to 10.2 ms in `checked`. The cause is still not known.

### On NativeAOT

.NET 10.0.15 (the version of the ILCompiler package), default options.

| Program | C# | Lua | LuaJIT | Bytecode | Compiled | Compiled ÷ bytecode | Compiled ÷ C# | Lua ÷ compiled | LuaJIT ÷ compiled |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| loop | 766.1 | 6,009.9 | 957.1 | 4,921.2 | 4,878.2 | 0.99 | 6.4 | 1.23 | 0.20 |
| fib | 670.4 | 6,768.4 | 747.2 | 3,473.4 | 3,568.3 | 1.03 | 5.3 | 1.90 | 0.21 |
| nbody | 36.9 | 1,193.6 | 70.0 | 623.5 | 666.4 | 1.07 | 18.1 | 1.79 | 0.11 |
| nbody-local | 36.9 | 1,185.5 | 70.1 | 649.0 | 590.5 | 0.91 | 16.0 | 2.01 | 0.12 |
| events | 28.6 | 1,158.3 | 691.9 | 270.0 | 269.0 | 1.00 | 9.4 | 4.31 | 2.57 |
| host | 76.3 | 3,195.2 | 1,718.0 | 639.6 | 705.1 | 1.10 | 9.2 | 4.53 | 2.44 |
| strings | 183.4 | 2,070.3 | 543.3 | 1,083.9 | 773.5 | 0.71 | 4.2 | 2.68 | 0.70 |
| dictionary | 844.7 | 1,894.2 | 294.3 | 4,399.3 | 3,928.6 | 0.89 | 4.7 | 0.48 | 0.07 |
| sieve | 122.7 | 2,557.6 | 564.5 | 1,186.8 | 1,210.4 | 1.02 | 9.9 | 2.11 | 0.47 |
| lists | 462.2 | 10,794.4 | 3,666.6 | 4,053.3 | 4,407.4 | 1.09 | 9.5 | 2.45 | 0.83 |
| maps | 671.6 | 1,830.1 | 210.4 | 8,337.0 | 8,181.3 | 0.98 | 12.2 | 0.22 | 0.03 |
| spans | 110.3 | 2,271.0 | 235.0 | 2,692.1 | 2,634.8 | 0.98 | 23.9 | 0.86 | 0.09 |
| fixed | 279.8 | 14,500.8 | 5,513.0 | 6,725.1 | 7,161.9 | 1.06 | 25.6 | 2.02 | 0.77 |
| stackstructs | 110.0 | 4,616.7 | 534.9 | 1,748.6 | 2,217.9 | 1.27 | 20.2 | 2.08 | 0.24 |
| trees | 157.9 | 4,605.0 | 1,115.2 | 1,140.8 | 1,158.7 | 1.02 | 7.3 | 3.97 | 0.96 |
| virtual1 | 458.3 | 24,143.6 | 2,141.9 | 8,187.0 | 9,839.9 | 1.20 | 21.5 | 2.45 | 0.22 |
| virtual3 | 421.2 | 34,862.8 | 7,200.5 | 10,217.3 | 10,851.2 | 1.06 | 25.8 | 3.21 | 0.66 |
| iface1 | 464.2 | 24,557.0 | 2,121.7 | 7,970.2 | 9,807.1 | 1.23 | 21.1 | 2.50 | 0.22 |
| iface3 | 476.3 | 26,107.8 | 6,471.1 | 12,122.3 | 12,265.1 | 1.01 | 25.8 | 2.13 | 0.53 |
| states | 765.6 | 10,034.8 | 427.2 | 6,778.2 | 6,924.5 | 1.02 | 9.0 | 1.45 | 0.06 |
| funcs | 2,820.4 | 18,065.1 | 5,939.0 | 16,505.7 | 17,430.7 | 1.06 | 6.2 | 1.04 | 0.34 |
| closures | 2,534.6 | 16,911.5 | 5,601.5 | 17,192.6 | 18,640.4 | 1.08 | 7.4 | 0.91 | 0.30 |
| subscribers | 3,933.8 | 24,533.5 | 9,792.4 | 20,276.0 | 17,527.4 | 0.86 | 4.5 | 1.40 | 0.56 |
| exceptions | 575.2 | 6,397.6 | 2,379.1 | 1,217.0 | 1,372.7 | 1.13 | 2.4 | 4.66 | 1.73 |
| cleanup | 509.7 | 12,739.7 | 1,006.1 | 4,452.0 | 4,232.8 | 0.95 | 8.3 | 3.01 | 0.24 |
| checked | 2,956.7 | 22,667.4 | 5,601.6 | 7,154.5 | 9,644.9 | 1.35 | 3.3 | 2.35 | 0.58 |
| **Geometric mean** | | | | | | **1.03** | **9.8** | **1.85** | **0.33** |

### Reading the results

The four languages fall in this order on both runtimes: C#, then LuaJIT, then Thrud, then Lua 5.4.

- **CoreCLR against NativeAOT.** The interpreter runs at the same speed on both: the geometric mean of the 26 programs differs by 4 %, less than the noise. The exception is `checked`, 1.5 times slower on NativeAOT in every run; the cause is not known yet. The ratio to C# changes because C# does: NativeAOT is about 1.6 times slower in `strings`, `dictionary`, `lists`, `maps` and `states`, and faster in calls (`fib`, `events`, `host`), in `virtual3` and the interface programs, and in `exceptions`.
- **Against Lua 5.4**, compiled Thrud is twice as fast on average, and clearly faster in 22 of the 26 programs on CoreCLR and in 21 on NativeAOT: most in `exceptions` (5×), `trees`, `events` and `host` (4×). It loses in `maps` (0.2 to 0.3), `dictionary` (0.5 to 0.6) and `spans` (0.9). `closures` is a tie on both runtimes, and `funcs` on NativeAOT.
- **Against LuaJIT**, compiled Thrud is three times slower on average. It is faster where the work crosses into the host (`events` and `host`, 2.4 to 2.6×) or throws (`exceptions`, 1.6 to 1.7×), and ties in `trees`, `lists` and, on CoreCLR, `checked`. LuaJIT is furthest ahead where it compiles a whole loop to machine code: `maps` 35 to 39×, `states` 16×, `dictionary` 10 to 13×, `spans` 11×, `nbody` 10 to 12×.
- **Against C#**, compiled Thrud is 8 times slower on average on CoreCLR and 10 on NativeAOT, from 2 to 7 times in `checked`, `fib`, `loop`, `strings` and the programs of function values, to 20 to 31 in loops over memory (`fixed`, `spans`, `stackstructs`) and in `virtual1`. `exceptions` is a tie on CoreCLR, where throwing a .NET exception is slow, and 2.4 on NativeAOT, where it is cheaper. That gap is what the IL and C# backends exist for, and so is LuaJIT's lead: an interpreter does not reach either. IL already closes most of it ([above](#translated-to-il)).
- **The compiler's output matches the hand-written bytecode**: 1.05 on CoreCLR and 1.03 on NativeAOT on average. The programs that stay above on both runtimes are `stackstructs` (1.3) and `virtual1` and `iface1` (1.1 to 1.2); [compiler.md](compiler.md) has why for each part.
- **Where the interpreter is furthest behind** is maps: they are the only programs where Lua 5.4 is clearly faster, because it reads a table in one instruction, while a lookup in Thrud is a call to a native function and about ten instructions around it ([compiler.md](compiler.md#phase-5-data) has the detail). `spans` is next, with two instructions per element where Lua uses one.

**The compiler itself**, on the generated file of 10,014 lines, median of the five runs: 13 ms on CoreCLR once the JIT has compiled it (10 to 19), and 32 ms on NativeAOT (30 to 41). So NativeAOT compiles 2.4 times slower in the long run, but it has no cold start: the small script of the [prototype host](#prototype-host) takes 1.3 ms the first time, against 149 ms on CoreCLR.

### The programs of phases 5 to 7

The first programs are described in [vm.md](vm.md). These came with the parts of the language that they measure:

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
| generators | 22 Dec 2026 | 1,000 generators of 100 values each, gone through with `for`. In Lua, coroutines with `coroutine.resume`; in C#, an iterator with `yield return`. Its results are in [compiler.md](compiler.md#phase-10-coroutines) until the next full measurement |
| waits | 22 Dec 2026 | 1,000 coroutines that call `waitFrame()` 100 times each, run by the scheduler of the VM. In Lua and C#, a list of coroutines or iterators that the program goes through. Its results are in [compiler.md](compiler.md#phase-10-coroutines) until the next full measurement |

LuaJIT has no `<close>`, so its version of `cleanup` calls the cleanup at the end. In `events` and `host` the compiled script takes the creature as an `i64`, since handles of the host come with phase 13; the host functions behind are the same.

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
| LuaJIT, host calls per body; bodies in tables | The same two scripts in LuaJIT |
| LuaJIT, FFI on host memory | One call into the script per frame, which reads and writes the host's memory through an FFI pointer: LuaJIT's equivalent of the batched entry, but with raw memory access that nothing checks |

**Measured 21 December 2026**, same machine, 10,000 bodies, median frame of the second half of 0.8 s of frames, median of five runs on each runtime:

| Version | CoreCLR µs/frame | ns/body | ÷ C# | NativeAOT µs/frame | ns/body | ÷ C# |
|---|---:|---:|---:|---:|---:|---:|
| C# | 8.9 | 0.9 | 1.0 | 13.5 | 1.4 | 1.0 |
| Thrud, batched entry | 252.0 | 25.2 | 28.3 | 254.1 | 25.4 | 18.8 |
| Thrud, host calls per body | 414.7 | 41.5 | 46.6 | 417.6 | 41.8 | 30.9 |
| Thrud, entry per body | 509.5 | 51.0 | 57.2 | 519.4 | 51.9 | 38.5 |
| Lua, host calls per body | 1,206.4 | 120.6 | 135.6 | 1,527.5 | 152.8 | 113.1 |
| Lua, bodies in tables | 556.7 | 55.7 | 62.6 | 533.2 | 53.3 | 39.5 |
| LuaJIT, host calls per body | 884.6 | 88.5 | 99.4 | 995.7 | 99.6 | 73.8 |
| LuaJIT, bodies in tables | 37.1 | 3.7 | 4.2 | 36.8 | 3.7 | 2.7 |
| LuaJIT, FFI on host memory | 15.4 | 1.5 | 1.7 | 15.5 | 1.6 | 1.1 |

Reading it:

- **Batched entry is the fastest way, and the one to design for.** Thrud's batched script is twice as fast as Lua with its bodies in its own tables, and 4.8 to 6 times as fast as Lua crossing to the host. Its 25 ns per body are the interpreter's: about 30 instructions per body, half of them loads and stores of the body's fields, plus a call to `advance` that is not inlined (inlining is phase 14). That is the same ratio to C# as the other compiled programs (`stackstructs` 21×), and the gap the IL and C# backends exist for.
- **A call to the host costs about 8 ns**, with six `f32` in or out: the version with two per body takes 16 ns more per body than the batched one. In Lua the same call costs about 32 ns on CoreCLR and 50 ns on NativeAOT, where KeraLua's callbacks into .NET are slower. So calls to the host one object at a time stay usable in Thrud, though here they add two thirds to the script's own work.
- **A call from the host into the script costs about 26 ns**, more than two calls to the host: the entry per body takes that much more per body than the batched one, where the work in the script is the same plus a copy of the body in and out. `Invoke` saves and restores the state of the caller, resets the instruction budget, checks the queue of deferred releases and copies the arguments and results; most of that is needed once per entry, not once per object. So per-object entries from the host are the slow path, and batched entry points stay the design (see [compiler.md](compiler.md#prototype-host)).
- **LuaJIT** is the fastest script when it does not cross through C functions: 7 times as fast as Thrud's batched entry with the bodies in its tables, and 16 times through FFI, at 1.1 to 1.7 times C#'s time. Its traces are machine code, which is what the IL and C# backends have to give Thrud. FFI reads any address without checks, so it is not something to give to untrusted code; through C functions, which are the safe way, LuaJIT pays 42 to 48 ns per call and is half as fast as Thrud.
- **NativeAOT** runs Thrud at the same speed as CoreCLR (within 2 % in every version). C#'s own loop is 1.5 times slower there, without the JIT's dynamic optimizations, so the ratios to C# are lower on NativeAOT.
- **Compiling the script** takes 125 to 190 ms the first time on CoreCLR, almost all of it the JIT compiling the compiler, and 1.2 to 1.5 ms on NativeAOT, where the compiler is already machine code. A program that compiles scripts at load time on CoreCLR pays that start once.

These numbers are derived from differences between versions, not measured on their own, so they are approximate.
