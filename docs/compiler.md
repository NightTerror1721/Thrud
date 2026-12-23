# Thrud compiler

The design of the compiler and the plan for building it. It is not implemented yet. The language it compiles is [language.md](language.md), and its main output is the bytecode of [vm.md](vm.md) and [opcodes.md](opcodes.md).

**Decided 17 December 2026** (Marc): the whole compiler is planned first, then implemented in phases. Each phase compiles a larger part of the language and ends with tests and measurements. The rest of this document is a proposal until each part is marked **decided**.

## Goals

1. **The code it produces is fast.** Static types pick specialized instructions, and the compiled code of a benchmark must run as fast as the same benchmark written by hand in bytecode. The benchmarks in `benchmarks/Thrud.Benchmarks/Vm` are the reference.
2. **It compiles fast and light.** Much code is compiled from source when it is loaded, often on the user's machine, so compilation time is part of loading time, and what the compiler allocates is garbage the host's process has to collect. Time, bytes allocated and collections are measured for each stage from the first phase (see [Compile-time cost](#compile-time-cost)).
3. **It runs anywhere the runtime runs.** No reflection, no dynamic code, no `System.Linq.Expressions`, so it publishes with NativeAOT and with other ahead-of-time toolchains. It depends only on `Thrud.Runtime`.
4. **Errors help.** Every mistake in a script is a diagnostic with a code, a position and a message that any user can understand. A user error never throws a .NET exception. One error does not hide the rest: parsing and checking recover and continue.
5. **One meaning, three outputs.** The typed representation fixes every decision (evaluation order, conversions, overflow, which method is called), so the VM, IL and C# backends only translate it.
6. **Ready for tools.** Positions, symbols and types are kept so that an editor service (diagnostics while typing, hover, go to definition, completion) can be built on the same compiler later, without a second parser.

## Pipeline

```text
source files (.thrud, .d.thrud)
   │  lexer              tokens, with newlines and comments kept as trivia
   ▼
syntax trees             one per file, every token and position
   │  declarations       symbols of every module of the compilation, lazily completed
   ▼
semantic model           types, members, imports, visibility
   │  binder             names, types, overloads, conversions, constant folding
   ▼
bound trees              typed, one node per operation, nothing left to infer
   │  flow analysis      definite assignment, null narrowing, reachability, exhaustiveness
   │  lowering           loops, patterns, defer/using, closures, properties, interpolation…
   ▼
lowered trees ──────────► C# generator
   │  bytecode emitter   control-flow graph, ownership, registers, frame layout
   ▼
module file ────────────► VM, and IL through Thrud.Jit
```

- The **lowered tree** is the "typed IR" of [architecture.md](architecture.md#overview): typed, structured (loops and blocks are still there) and with every construct reduced to a small core. The C# generator writes it as structured C#. The bytecode emitter builds a control-flow graph from it.
- The **IL** backend starts from the bytecode, as vm.md already describes, so it needs nothing from the compiler.
- The **verifier** runs on every module the compiler writes, in every test. A module it rejects is a compiler bug.

## Projects and public API

Everything lives in `Thrud.Compiler`, in these folders:

| Folder | Contents |
|---|---|
| `Text` | Source files, positions, line maps |
| `Diagnostics` | Diagnostic codes, severities, messages, the diagnostic bag |
| `Syntax` | Tokens, lexer, syntax nodes, parser |
| `Symbols` | Modules, types, functions, fields, locals, type parameters |
| `Binding` | Binder, bound nodes, conversions, overload resolution, constant folding |
| `Flow` | Flow analysis on bound trees |
| `Lowering` | Rewrites from bound trees to lowered trees |
| `Emit/Bytecode` | Control-flow graph, ownership, register allocation, `ModuleBuilder` output |
| `Emit/CSharp` | C# generator |
| `Assembly` | The existing assembler, kept for VM tests |

The entry point, for hosts and tests:

```csharp
var compilation = Compilation.Create(
    sources: [SourceFile.From("shop/items.thrud", text)],
    references: [stdModule, hostApi],          // compiled modules and .d.thrud declarations
    options: new CompilationOptions { Optimize = true, Defines = ... });

CompileResult result = compilation.Emit();     // diagnostics, and one module file per module
```

**Built so far (18 Dec 2026):** `Compilation.Create(params SourceText[])` and `Emit()`, which gives a `CompileResult` with the diagnostics of every file, sorted by position, and one `CompiledModule` (name and module file bytes) per file when there are no errors. The modules come in the order in which they must be loaded, each after those it imports ([phase 11](#phase-11-modules)). References and options arrive with modules compiled apart. A file without a `module` line is named after its relative path, so `ai/boss.thrud` is `ai.boss`. With an absolute path, only the file name is used.

A compilation holds every module of one cycle group, or more ([modules.md](modules.md#cycles)). It is immutable: changing a file makes a new compilation that reuses the syntax trees of the files that did not change, which is what an editor service needs.

## Front end

### Lexer

- Hand-written, one pass over the text, no regular expressions. **Decided (18 Dec 2026):** the text is a .NET `string` and positions are UTF-16 code units, not UTF-8 bytes. Editors and the .NET tools count positions the same way, and C# compares and slices strings without decoding them. `SourceText.FromUtf8` decodes a file once and reports invalid UTF-8 there.
- Tokens are classes with their kind, the start of their leading trivia, their start and end, and flags (a line end before it, missing, doc comment, escaped name). Their text is read from the source when needed. A token that cannot be used is kept as skipped trivia of the next token, so no character of the file is ever dropped.
- Comments, spaces and line ends are trivia that come before a token. The parser decides whether a line end ends a statement, following [End of statement](language.md#end-of-statement), from the flag on the token.
- The lexer always emits a single `>`; the parser joins two or three adjacent ones into `>>`, `>=` and `>>=` where an operator is expected, so `List<List<int>>` needs no special case. `as!` and `try?` are joined the same way.
- String interpolation is lexed into parts, with a stack of modes for nested strings: the start, text, `{`, the expression inside as ordinary tokens, the `:format`, `}`, and the end. The parser sees ordinary expressions.
- Literals are checked here: digits, separators, suffixes, escapes, characters of byte literals and the indentation of `"""` strings. Whether an integer with a suffix fits its type is left to the binder, because `-128i8` fits only once the sign is applied; only integers beyond `u64` are rejected here.

### Parser

- Recursive descent, with precedence climbing for binary operators, following the [grammar](language.md#grammar). No parser generator: the grammar needs context (line ends, `const (` at the start of a statement, `<` as a comparison or type arguments), and a hand-written parser gives better messages and recovery.
- **Permissive about where items go.** **Decided (18 Dec 2026):** declarations are statements in the tree, and the parser accepts any declaration or statement in a file, a block or a type. The binder says what may not go where ("a `return` outside a function", "a constructor in an enum"), with the meaning in mind. Only the order of `module` and `import` lines is checked while parsing.
- **Recovery:** a missing token is inserted as a missing token, of zero width, with a diagnostic; an unexpected item is skipped to the end of its statement (a line end, `;` or `}` outside any bracket), and its tokens are kept as skipped trivia. One error is reported per position, so that one mistake does not give a cascade. The tree is always complete, so the later phases run on files with errors.
- **Syntax nodes** are immutable classes with their tokens and children in text order. Every token of the file is in the tree, so its text can be rebuilt exactly; a formatter and an editor service need that. A test walks the tokens of every tree it parses and checks that they cover the text with no gap.
- `<` after a name is read as type arguments when what follows closes with `>` and is followed by a token that cannot continue a comparison (`(`, `.`, `)`, `,`, a line end…), as C# does. It is tried speculatively and undone if it does not fit.
- Inside `(` and `[` line ends do not end statements; a block inside them makes them count again. In the condition of `if`, `while`, `for`, `match`, a guard or a `catch` filter, `{` starts the body, not a literal, and a lambda needs parentheses.
- Nesting deeper than 200 levels stops with a diagnostic instead of overflowing the stack.

### Diagnostics

- Codes `TH0001`… grouped by phase: 0xxx lexer, 1xxx parser, 2xxx names and types, 3xxx flow, 4xxx constants, 5xxx host interoperability, 9xxx warnings. The list lives in one file and docs/diagnostics.md is generated from it.
- Each diagnostic has a span, a severity, its arguments and optional related positions ("first declared here").
- Warnings of [language-reference.md](language-reference.md#warnings) are diagnostics with severity warning, and can be turned into errors or off by code.

## Semantic model

### Symbols

- One symbol per declaration: module, type (struct, class, interface, enum, alias, extension), function, constructor, property, indexer, operator, field, enum case, event, parameter, local, type parameter.
- **Order does not matter** in a module or a cycle group: declarations are collected first, and each symbol completes its own parts (bases, signature, layout) the first time someone asks for them. A symbol that is asked for while it is being completed is a cycle, and gives a diagnostic instead of a stack overflow (`struct A { var b: B }` with `struct B { var a: A }`).
- Symbols of compiled references come from the module file and its metadata, and those of `.d.thrud` files from their syntax trees. Both look the same to the binder.

### Types

- Types are interned: `List<int>` is the same object wherever it appears, so comparing types is comparing references.
- Nullable types (`T?`), `readonly T`, `const T`, tuples, function types, fixed arrays and spans are type constructors over other types.
- Each type knows its **layout** for the bytecode: number of registers, which are owned references, and its packed size and alignment in memory. The emitter takes it from there.

### Binder

- Resolves every name to a symbol, with the rules of scope, imports and [visibility](language.md#visibility).
- Picks overloads, inserts implicit conversions as explicit nodes, and checks types. After binding, nothing is left implicit: every conversion, every call to a property accessor or operator method, every `equals` behind `==` is its own node.
- **Target typing:** literals (`[]`, `[:]`, `{…}`, `.case`, numbers, lambdas) take their type from where they go, as described in language.md.
- **Constant folding:** expressions of constants are computed here, with the exact rules of the VM (wrapping, masked shifts, saturating conversions), so `const` values and folded code give the same result as running them.

### Flow analysis

On bound trees, through a small control-flow graph of each function:

- definite assignment of locals, `out` parameters and the fields of a struct and of `this` in a constructor;
- null narrowing after `!= null`, `is`, `let` in conditions and early returns;
- reachability, missing returns and unreachable code;
- exhaustiveness of `match`, with the missing cases in the message;
- what a `co fn` may call, and where `yield` may appear.

## Lowering

Each rewrite turns a construct into simpler ones, so the backends handle few node kinds:

| Construct | Becomes |
|---|---|
| `for` over ranges, arrays, spans and lists | A counted loop, no iterator object |
| `for` over anything else | Calls to `iterator()`, `next()`, through the interface or directly when the type is known |
| `match`, `is` with patterns, `let … else` | Tests and jumps, `Switch` for dense integer cases, a decision tree that tests each value once |
| `defer`, `using` | `try`/`finally`, or the code copied on each exit when the block cannot throw |
| `?.`, `??`, `!`, `as` | Null tests and jumps |
| Properties, indexers, operators, `==` | Calls, or the instruction itself when the type is primitive ([How `==` compiles](language.md#how--compiles)) |
| Closures and lambdas | A generated environment class, and the function with `LdEnv` |
| String interpolation, chains of `+` on strings | One call of `string.concat`, `concat3` or `concat4` for up to four parts, each sized ahead from its parts |
| Collection literals | One allocation of the right size and stores |
| `with` | A copy and stores of the changed fields |
| `const if`, `const for` | The chosen branch, the unrolled body |
| Compound assignment, `++`, `--` | Read, operation, write, each part evaluated once |

## Bytecode emitter

1. **Control-flow graph** of basic blocks over virtual registers, typed. Each value has a kind: number, owned reference, borrowed reference, pointer, function.
2. **Ownership.** References that are borrowed (parameters, fields read only for a call) get no counting instructions. The emitter inserts `RefCopy`, `RefMove`, `RefTake` and `RefRelease` only where a reference must be kept, then removes pairs that cancel, as [architecture.md](architecture.md#memory-management) requires.
3. **Instruction choice.** Typed instructions, fused compare-and-jump, instructions with a constant operand (`AddK32`…), so most constants need no register.
4. **Register allocation.** Liveness over the graph, then a linear scan that reuses registers whose values are dead. Owned references go in the owned area of the frame, address-taken locals in the memory area, and the arguments of each call are built directly in the outgoing window, so a call copies nothing. Values that live across a call stay out of the window.
5. **Frame layout and descriptors:** the size of each part of the frame, exception handlers, the debug line table and register names.
6. **Output** through the `ModuleBuilder` of `Thrud.Runtime`, the same one the assembler uses, and verification.

## Compile-time evaluation

`const fn` functions, `const(…)` and constant parameters run while compiling ([Compile-time evaluation](language.md#compile-time-evaluation)). They are compiled to bytecode and run **in the VM**, in an instance created by the compiler with strict limits of instructions, memory and depth. The semantics are therefore exactly those of run time, with one implementation, and a constant function that loops forever stops at the limit with a diagnostic. Folding simple expressions stays in the binder, because it is much faster than starting a call.

## Testing and measuring

- **Lexer and parser:** tests of the tree and of the diagnostics for each construct of the grammar, and a test that rebuilds the exact text of every file from its tree.
- **Diagnostics:** each code has at least one test that triggers it.
- **End to end:** small programs in `tests/Thrud.Tests/Compiler/CompilerTests.cs`, each with the result or the exception it must give. Every case is compiled, verified when it is loaded, and run. **Decided (18 Dec 2026):** the cases are written inline, as test data, while they are short; longer programs, from phase 3 on, go in `.thrud` files in `tests/Thrud.Tests/Compiler/Cases` with the expected output in comments. Every case runs on the VM and on IL, and the results are compared ([vm.md](vm.md#checking-that-both-backends-agree)); when the C# backend exists, on all three.
- **Fuzzing** of the lexer and parser with random and mutated files: they must never throw, loop or overflow the stack.
- **Benchmarks:**
  - Speed of the compiled code: each VM benchmark is rewritten in Thrud and compared with its hand-written bytecode version, against Lua and C#.
  - Speed of the compiler: lines per second and allocations per line, for each phase, on a generated file of 10,000 lines and on the real test cases.
- **NativeAOT:** `Thrud.AotSmoke` compiles and runs a script, so the compiler is published with NativeAOT in every phase.

## Compile-time cost

What the compiler costs is measured by `Thrud.Benchmarks --stages`. It reports the time and the bytes allocated by each stage, and the collections of the runtime with their reason. With `THRUD_ALLOC=1` it also samples allocations by type. With `THRUD_HASH=1` it prints a hash of the module it writes, to check that a change in the compiler leaves its output identical. `--stages values` measures a file of the structs and tuples of phase 3 instead, `--stages match` one of its enums and patterns, `--stages classes` one of the classes and null safety of phase 4, `--stages inheritance` one of its inheritance and interfaces, `--stages properties` one of its properties, indexers and weak fields, `--stages valuerefs` one of its values that hold references, and `--stages nullables` one of its nullable value types. With `THRUD_HASH=1`, each kind also loads its module in a runtime, so the verifier checks every function of the file.

**Decided (18 Dec 2026):** these rules keep the compiler light without changing what was decided for the trees and the stages:

- **The syntax trees keep one object per token and per node**, as phase 1 decided, because tools need them. Everything after the trees allocates as little as it can.
- **Work sets are rented, not allocated.** Flow analysis and register allocation keep the sets of every block as words in one array from `ArrayPool`, with no `BitArray`, no closures and no LINQ. The emitter reuses its buffers from one function to the next.
- **Nothing large goes to the large object heap except the module file itself.** Objects above 85 KB are only freed by a full collection. The tokens of a file are kept in chunks of 8,192. The `ModuleBuilder` of the runtime writes the file once, into an array of its final size, and copies the code of each function straight into it.
- **Text is not copied.** The lexer gives every identifier of a file with the same name the same string. Operator text and label names are only made when a diagnostic or a debugger needs them, and float literals are parsed from the source text without a copy.
- **An instruction of the IR takes 24 bytes**, with the label of a jump stored in its wide operand.

**Measured (18 Dec 2026)**, CoreCLR 10, the generated file of 10,014 lines, median. The first table is the whole compilation (`--compiled`), before and after these changes:

| | Time | Lines per second | Allocated per line |
|---|---|---|---|
| Before | 35.0 ms | 286,000 | 4,679 bytes |
| After | 9.5 ms | 1,050,000 | 2,276 bytes |

By stage, after (`--stages`):

| Stage | Time | Allocated per line | Allocated in all |
|---|---|---|---|
| Parse | 2.8 ms | 1,195 bytes | 11.4 MB |
| Bind | 1.2 ms | 432 bytes | 4.1 MB |
| Lower | 0.6 ms | 274 bytes | 2.6 MB |
| Flow analysis | 1.7 ms | 129 bytes (was 735) | 1.2 MB |
| Emit | 2.5 ms | 249 bytes (was 1,906) | 2.4 MB |
| of which register allocation | 0.3 ms | 5 bytes (was 1,196) | 0 |

On the file of phase 1 (`--parse`), lexing went from 805 to 662 bytes per line and parsing from 1,861 to 1,717, at the same speed.

Full collections fell from 2 in 3 compilations to 1 in 14, and almost all that remain come from the module file, which is the output. The loop and fib benchmarks are unchanged: their compiled code is the same.

The syntax tree is now half of what a compilation allocates. To go further, the tree could be split into a shared immutable part and a part with positions, as Roslyn does. That changes the tree design of phase 1, so it waits until an editor service or a measurement asks for it.

## Phases

Each phase is one pull request or a few, and ends when its cases compile, pass the verifier, run, and its benchmarks are written down in this document, together with what it costs to compile (`--stages`): a phase must not make the code of the earlier ones slower or heavier to compile. A phase extends the lexer, parser and tests only for what it adds, except phase 1, which parses the whole grammar.

| # | Phase | Contents | Done when |
|---|---|---|---|
| 1 | **Front end** | `Text`, `Diagnostics`, lexer and parser for the **whole** grammar, syntax trees with every token | Every example of language.md parses without errors; text rebuilds exactly; fuzzing finds nothing; parsing speed measured |
| 2 | **First subset** | Symbols, binder, flow analysis and bytecode emitter for primitive types, locals, `let`/`var`, operators, `if`, `while`, `do`, `for` over ranges, `break`/`continue` with labels, functions, recursion, globals, `const` values | The `loop` and `fib` benchmarks compiled from Thrud run as fast as their bytecode versions; compilation speed measured |
| 3 | **Values** | Structs, tuples and destructuring, enums with and without data, `match` and every pattern, `if` and `match` as expressions, the ternary, `ref`, `in` and `out` | Structs stay in registers; `match` on an enum compiles to `Switch`; `nbody` with its bodies in struct locals matches its bytecode version |
| 4 | **References** | Classes, construction order, inheritance, `virtual`/`override`, interfaces, `is` and `as`, null safety, `weak`, properties and indexers, reference counting with its optimizations | The object and dispatch benchmarks match their bytecode versions; counting instructions per call are counted in tests |
| 5 | **Data** | Arrays, `List`, `Map`, `Set`, collection literals, spans and views, fixed arrays, `stack struct`, strings, `char`, interpolation, `std` basics (`print`, `assert`…) | The collection and string benchmarks match their bytecode versions, and so does `nbody` over an array of structs |
| 6 | **Functions as values** | Function types, lambdas, closures, bound methods, `fn this` callers, events with `+=` and `-=` | Plain functions as values allocate nothing |
| 7 | **Errors and cleanup** | `throw`, `try`/`catch`/`finally`, `defer`, `using` and `Closeable`, standard exceptions, `checked` with its new opcodes ([opcodes.md](opcodes.md#checked-arithmetic-and-conversions)) | Exceptions of the runtime, of the host and of scripts are caught the same way |
| 8 | **Generics** | Generic types and functions, constraints, specialization for value types, shared code with type handles for references, variance; structs that implement interfaces, with boxing and `readonly fn` in interfaces (moved from phase 4) | `List<int>` and `List<Vector3>` are specialized; `List<Enemy>` and `List<Item>` share code |
| 9 | **Read-only types and type operators** | First `readonly T`, `readonly class` and `readonly enum`, with variance through them; then operators of a type, conversions, `++` and `--` of a type, extensions, `equals`, `hash()`, `toString()` | `==` on a struct without `equals` compiles to field comparisons, and on primitives to one instruction |
| 10 | **Coroutines** | `co fn`, `yield`, generators, `wait…`, `Coroutine<R>`, cancellation | The coroutine benchmark matches its bytecode version |
| 11 | **Modules** | Several modules and files, imports, visibility, cycle groups, initialization order, metadata section, attributes, reflection, exported constants and generic definitions | Modules compiled apart link and run; changing a public layout forces recompiling dependents |
| 12 | **Compile time and immutable values** | `const T`, `freeze` and the `const` types, with the constants of reference types; `const fn`, `const(…)`, constant parameters and generic parameters, `const if`, `const match`, `const for`, compile-time reflection, `Build` and `Host` constants | Constant functions run in the VM with limits, and their errors are diagnostics |
| 13 | **Host** | `extern` declarations, `.d.thrud` files, host modules, `bindTo` of a coroutine and the end of the waits for an event whose object is gone, `on` and `extern event`, `extern co fn`, `[Cost]`, permissions | A host module declared in `.d.thrud` and implemented in C# is called from a script |
| 14 | **Optimizer** | Inlining, removing bounds checks that are proven, propagating constants and copies, removing dead code, more counting removal | Each optimization has a benchmark that justifies it |
| 15 | **C# backend** | C# generation from lowered trees | Every end-to-end case gives the same result on the VM, IL and C# |
| 16 | **Tools** | Formatter, editor service, debug information for the debugger, `serialize` and `deserialize` | – |

### Phase 1: front end

**Done (18 Dec 2026).** Every example of language.md and language-reference.md parses; the only errors are on lines that leave code out with `…` or that the example marks as an error. The text of every tree rebuilds exactly. Each code of the lexer and parser has a test that triggers it. Fuzzing with random pieces and mutated examples runs in every test run (6,000 inputs and every prefix of the longest example), and a longer run of 400,000 found nothing after the fixes it led to.

**Measured (18 Dec 2026)**, `Thrud.Benchmarks --parse`, CoreCLR 10, a generated file of 10,006 lines (297 KiB), median:

| Step | Time | Lines per second | Allocated per line |
|---|---|---|---|
| Lexing | 1.43 ms | 7.0 million | 805 bytes |
| Lexing and parsing | 4.01 ms | 2.5 million | 1,861 bytes |

The front end is far from being the cost of a compilation. Allocation comes mostly from one object per token and per node; if editor services need less, the tree can be split into a shared immutable part and a part with positions, as Roslyn does.

### Phase 2: first subset

**Done (18 Dec 2026).** The pipeline runs from source to a module that the VM verifies and runs: binder, lowering, flow analysis and bytecode emitter, for primitive types, locals, operators, `if`, `while`, `do`, `for` over ranges, labeled `break` and `continue`, functions with overloads, named arguments and defaults, recursion, globals and constants. Each new diagnostic has a test that triggers it, and the NativeAOT smoke test compiles and runs a script.

Decided while building it (18 Dec 2026):

- **What is not built yet** gives TH2001 with the name of the construct, so every program parses and the message says what is missing. That covers imports, types other than the primitives, strings, `char` with `++` and `--`, functions as values, `let` in conditions, `??=` and nested functions.
- **Globals.** A global whose value is a constant gets it as the initial bytes of the module, so it costs nothing at load. The others are set by a module initializer, `<init>`, in the order of the file unless one needs another written after it ([phase 11](#phase-11-modules)). Modules are initialized in the order of their imports.
- **Constants** are computed when first used, so their order does not matter, and a cycle is TH4002. A division by zero or an overflow in a constant expression is an error (TH4003, TH4004), because running it would always throw.
- **Overloads.** An exact type beats a conversion, and a conversion to a narrower type beats one to a wider type. A public function with overloads is exported as `name(int,float)`, so each one keeps its own name for the host; one without overloads keeps its name.
- **Loops** are rotated: the test is at the bottom, so each iteration runs one compare-and-jump. `while` jumps to the test first; a `for` over a range tests once before the loop. Its end is evaluated once: a constant stays in the instruction when it fits the 16 bits of `JmpLtSK32` and its relatives, and anything else goes into a hidden local.
- **Flow analysis** takes constant conditions as fixed: after `while true` without `break`, the code is unreachable and needs no return. Unreachable code is reported once, at the first statement of each unreachable run.
- **Registers.** Each local and each temporary is a virtual register. Liveness and a linear scan place them in the locals area, and two values share a register only when one is dead before the other is written. Parameters stay in their own registers, and arguments are evaluated directly into the outgoing window, where the result of the call also lands. A value that is in the window and must survive a later call in the same expression is moved out first.
- **Jumps out of range.** A compare-and-jump has a 16-bit offset. When its target is farther away, the emitter writes the comparison into a scratch register and a `JmpIf`, and repeats the layout until every jump fits.
- **The end of a function** that the code never reaches gets a `Panic`, so the verifier sees no path that falls off the end.

**Measured (18 Dec 2026)**, `Thrud.Benchmarks --compiled`, CoreCLR 10, median:

| Program | Hand-written bytecode | Compiled from Thrud | Ratio |
|---|---|---|---|
| `loop` | 4,964 µs | 4,881 µs | 0.98 |
| `fib` | 3,111 µs | 3,114 µs | 1.00 |

The compiled `fib` and `loop` are the same instructions as the hand-written ones, except one extension of the result of `run` from `int` to `i64`. The difference is noise.

Compiling a generated file of 10,014 lines (155 KiB) takes **9.5 ms**, which is **1.05 million lines per second**, with 2,276 bytes allocated per line. See [Compile-time cost](#compile-time-cost) for the measurements of each stage and what changed to get there.

### Phase 3: values

**Done (18 Dec 2026)**, in two pull requests. The first builds structs, tuples, destructuring, `ref`, `in` and `out`, `if` as an expression and the ternary. The second builds enums, `match` and the patterns.

**First part done (18 Dec 2026).** Structs with fields, initial values, `let` and `var` fields, private fields, `readonly struct`, methods, `readonly fn`, static functions and fields, written constructors with a header (`: field = value` or `: this(…)`) and the automatic constructor; struct literals `{ x: 1 }` where a struct is expected; `with`; tuples with and without names, `.0` and names to read them, destructuring in `let` and in assignment, nested and with `_`; several results; `ref`, `in` and `out` parameters, with `out let x` and `out _`; struct and tuple globals; `if` as an expression, with `=>` or a block ending in its value, and `? :`. Each new diagnostic has a test that triggers it, and 42 programs run on the VM.

Decided while building it (18 Dec 2026):

- **A struct is flattened into registers**, one per scalar leaf, in the order of its fields; a tuple too. Each leaf is its own virtual register, so the allocator places and reuses them one by one, and a struct that is never passed by reference never touches memory. Copying a struct is one `Mov` per leaf, because the registers of a value need not be next to each other once placed.
- **Memory layout.** In memory (globals, the frame, a pointer), a struct is packed with the natural alignment of each field, without reordering, like the runtime's `Layout`. Its type definition is written to the module only when memory holds it: for its structs, and for a tuple in a global.
- **Calls.** A struct argument takes one register of the window per leaf, the receiver of a method first. A result of several registers is built in the window and returned with `Ret`. A method that is not `readonly` gets `this` in its registers, may change them, and returns them after its result, so the caller stores them back into the place it called on: there is no pointer to `this` and nothing is in memory. That is why it can only be called on a place that can change.
- **References.** `ref`, `in` and `out` pass a pointer. A local whose address is taken lives in the memory area of the frame for the whole function, read and written with `LdInd` and `StInd` through one pointer to that area made at the start; the other locals stay in registers. An `in` argument that is not a place, and `out _`, get a temporary in the same area. The VM cannot add to a pointer yet, so `ref` to a field of a parameter by reference is not supported yet, nor a parameter by reference of a struct above 256 bytes, the reach of the 8-bit offset of `LdInd` (see [What the VM still needs](language.md#what-the-vm-still-needs)). `ref` to `this` inside a method is not supported either, since `this` is in registers.
- **Flow analysis per leaf.** A struct local has one bit per leaf, so a field can be assigned before the others and the struct is complete when every leaf is; the messages name the field that is missing. An `out` parameter must be assigned on every path before a return (TH3004), and a written constructor must assign every field that has no initial value (TH3005). The `let` fields of `this` can be assigned once in a constructor, and nowhere else.
- **Constructors.** A written constructor builds a local `this`: the initial values of the fields run first, then the header, then the body, and it returns `this`. `this(…)` in the header assigns the whole value from the other constructor and skips the initial values. The automatic constructor is no function: a call to it is the value of each field, in the order the arguments are written.
- **`if` and `? :` as expressions** become jumps that write the target directly: the local being declared, the variable being assigned, or the return of each branch. Elsewhere they write a hidden temporary. When an operand evaluated earlier could change before the branch runs, it is computed into a temporary first, so the order of evaluation stays the one written. Lowering does this work only in functions that have such an expression; the binder marks them.
- **A value that reads its target**, as in `v = Vec(v.y, v.x)` or `(a, b) = (b, a)`, is built in fresh registers and then copied; any other value is built straight into the target.
- **A field or a global can omit its type** when its value is a literal or a call to a constructor, `S(…)`: the name gives the type without binding the value.
- **`x.sqrt()`** on `f32` and `f64` comes ahead of the library, because `nbody` needs it. It is one instruction, `SqrtF32` or `SqrtF64`, correctly rounded, and constants fold.
- **Not built yet** gives TH2001 with the name of the construct: generic structs, properties, indexers, operators and `==` on structs and tuples (since phase 9), `?.`, methods and functions as values, and constructors written as callers.

**Measured (18 Dec 2026)**, CoreCLR 10, median. `nbody-local` keeps the five bodies in struct locals and changes them through `ref` helpers. Its hand-written version keeps them in the memory of the frame too:

| Program | Hand-written bytecode | Compiled from Thrud | Ratio |
|---|---|---|---|
| `nbody-local` | 803 µs | 813 µs | 1.01 |

The array version of `nbody` needs arrays, so it is the criterion of phase 5.

Compile cost. On the file of phase 2, the output is byte for byte the same as before this phase (same SHA-256), and the cost is the same within the noise of the machine: 2,287 bytes per line against 2,276, and the same time when the two compilers run one after the other. Two things kept it there: a call stores a receiver only when it has one, and an assignment to a whole variable keeps the variable instead of a node for it. On a generated file of the values of this phase (`--stages values`: 10,011 lines, 358 KiB, struct methods, `ref`, `out`, `with`, tuples, `if` expressions), whose lines are more than twice as long:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 19.5 ms | 2,980 bytes |
| Bind | 11.4 ms | 1,205 bytes |
| Lower | 3.6 ms | 519 bytes |
| Flow analysis | 5.5 ms | 188 bytes |
| Emit | 10.5 ms | 501 bytes |

The tree is still the largest part, as in phase 2.

**Second part done (18 Dec 2026).** Enums without data, with a base type and numbers, and `[Flags]` enums with `|`, `&`, `^`, `~`, `has` and `.None`; enums with data, built by position or by name with default values; methods of enums, with `this`; `.Case` where the type is known; `match` as a statement and as an expression, with guards; every pattern of this phase: `_`, names, constants, ranges with or without a low end, comparisons, enum cases with their data by position or by name, tuples, fields, and `|` with names; `is` with a pattern in conditions, with `&&`, in `while` and as a value. Each new diagnostic (TH2059 to TH2076) has a test that triggers it, and 83 programs run on the VM.

Decided while building it (18 Dec 2026):

- **An enum without data is its base type** in registers and in memory: one register, and no instruction to convert it to its number with `int(r)`. Its operations are those of the integer, so comparing or switching on it costs the same as on an `int`.
- **An enum with data is flattened like a struct**: the tag first, as an `i32`, then the fields of every case one after the other. The cases do not share registers yet: sharing would need the allocator to know that only one case is alive at a time, and it waits for a measurement that shows the cost. Building a case writes its tag and its data, and zero in the fields of the other cases, so the value is always fully assigned for the flow analysis and for copies.
- **Exhaustiveness** uses the usefulness algorithm of Maranget, over the cases of enums, `bool`, tuples and the fields of structs. Ranges, comparisons and other numbers are not split into intervals: on numbers, a match needs `case _` unless a name or `_` covers the rest. A case with a guard does not count. When something is missing, the message gives an example of a value no case matches, such as `.Damage(_, _)` or `(false, _)`. A case that the cases before it already cover is an error.
- **`match` becomes jumps.** Each case tests its pattern on the value, which is evaluated once and kept in a temporary only when it could change or is not a variable; then its guard, then its body. The last case without a guard is never tested, because exhaustiveness already proves it matches. A match that is an expression writes the target of its value directly, or returns each value, like `if` as an expression.
- **`Switch`** is used for a match on an enum, an integer or a `char` whose cases name at least 3 numbers and whose numbers are dense: the span from the smallest to the largest at most 3 times their count, and at most 1,024 entries. 64-bit values are not switched on. Each number named gets a group with the cases that can match it, in order, and the other numbers share one group. A body that only one group reaches is written in that group, so a match on an enum with one case per value is one `Switch` and the bodies, with no jump in between. On an enum without `[Flags]`, the entries of numbers that no case can have go to one of the groups, since the value cannot hold them.
- **The names of a pattern** are new `let` locals, seen in the guard and the body of their case, or in the branch of the `if` or the body of the `while` whose condition gives them. A name for a part of a value that cannot change during the case is not a copy: its reads read the part. Names given by `|` are copies, since each side gives them from different parts.
- **`is` in a condition** splits `&&`, `||` and `!` into jumps when a pattern gives names, so the names have a value exactly where the condition is true. As a value, it is the comparisons and nothing else when it gives no names.
- **A match that every value matches** still ends in a `Panic` when it has a guard on its last case or a `Switch` whose table can go outside the cases, so that the verifier never sees a path that falls through. Exhaustiveness proves it is never reached.
- **Not built yet** gives TH2001 with the name of the construct, or a missing member: generic enums, enums that implement interfaces, `r.name`, `Rarity.all`, `from`, `parse` and `tryParse`, a number converted to an enum, `const match`, `has` with an argument that is not a constant or a variable, type patterns `is Enemy` (phase 4), string patterns (phase 5) and `null` patterns. An enum with large cases stays in registers: keeping them in memory comes with a measurement that needs it.

**Measured (18 Dec 2026)**, CoreCLR 10, median. `states` is a state machine of five states, a match on an enum in a loop of a million iterations. Its hand-written version uses `Switch` as a simple compiler would:

| Program | Hand-written bytecode | Compiled from Thrud | Ratio |
|---|---|---|---|
| `states` | 9,387 µs | 9,299 µs | 0.99 |

The compiled loop is the same instructions as the hand-written one. Against the other languages (`--quick states`): C# 880 µs, Lua 14,145 µs, Thrud 9,301 µs, so Thrud is 1.52 times as fast as Lua here. All the programs of earlier phases keep their ratio: `loop` 0.98, `fib` 0.99, `nbody-local` 1.02.

Compile cost. On the file of phase 2, the output is byte for byte the same as before (same SHA-256). The binder now opens a scope around the condition of each `if` and `while`, for the names of patterns; to keep that free, a scope makes its table of names only when it gets its first one. With that, a compilation allocates 2,279 bytes per line against 2,287 before this part, and takes 15.2 ms in both on the same machine that day (slower than the day of phase 2). On the file of phase 3 values, the cost is the same within noise. On a generated file of enums and patterns (`--stages match`: 10,013 lines, 307 KiB, enums with data, matches with guards, ranges, `|` with names, `is` and `has`):

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 8.4 ms | 2,170 bytes |
| Bind | 7.5 ms | 1,375 bytes |
| Lower | 3.1 ms | 683 bytes |
| Flow analysis | 4.3 ms | 275 bytes |
| Emit | 6.0 ms | 377 bytes |

Binding costs more per line than for structs because of exhaustiveness, which builds its matrix of patterns for each match, and lowering because a match writes its tests and bodies as new trees. Neither is near the cost of the tree.

### Phase 4: references

Phase 4 comes in parts. **First part done (18 Dec 2026):** classes with fields, initial values, written constructors with `: this(…)`, methods and static members; construction with `C(…)`; nullable types `T?` of classes, `null`, `==` and `!=` against `null`, `===` and `!==`; `?.` on fields and calls, `??`, `??=`, `!`, `if let`, `while let`, `let … else`; null narrowing; and reference counting, with the borrowing that keeps it off most reads. Each new diagnostic (TH2077 to TH2083, TH9004) has a test that triggers it, and the class programs run on the VM with a check that no object is left alive when they end.

Decided while building it (18 Dec 2026):

- **A class is a reference in one register.** Its fields are a struct in the object, after the 16-byte header of the VM, packed as in phase 3. The module gets one type definition per class, of kind `Class`, with the layout of its fields. `T?` is the same register, with 0 for `null`.
- **Construction** is `New` into a counted register and a call to the constructor with the object as `this`. The VM zeroes a new object, so the initial values `0`, `false` and `null` are not written, and a constructor left with nothing to do is not called at all.
- **Ownership.** Locals and temporaries of a reference type are counted: they live in the strong area of the frame, which the VM zeroes on entry and releases at `Ret`, and the allocator gives them a pool of their own. Parameters and `this` are borrowed. A call returns its result counted, and the caller moves it into a counted register with `RefMove`. A function returns a counted value with `RefTake`, or the result of a call as it came. A counted temporary is released when its register is reused or when the function returns, not at the end of the statement.
- **Borrowing.** Loading a field or a global of a reference type with `LdFldRefB` or `LdGlobRefB` costs no counting, and it is safe as long as nothing can release the object before its last use. The emitter borrows when nothing between the load and the use can store a reference: the code in between is checked, and so is every function it calls. `WritesReferences` marks each function that may store a reference to a field or a global, directly or through what it calls; it is a fixed point over the calls of the module, computed once and only when the module has classes or reference globals. Stores to the fields of a new object inside its own constructor do not count, because nothing else can see the object yet.
- **A `let` local of a field or a global borrows** for the whole function when the function stores no reference anywhere, nor calls what does: the object it reads keeps its owner until the function returns. So `let left = node.left else { return 1 }` is one `LdFldRefB` and a jump, with no counting.
- **Borrowed copies keep their source.** A statement that reads a counted register ends with a `Keep` of it in the IR, which only extends its life: no instruction is written for it, but the allocator cannot give its slot to another value while a borrowed copy may still use it.
- **Comparisons.** A test against `null` is `JmpIfNull`, `JmpIfNotNull` or `IsNull`. Comparing two references is `RefEq`. `==` is the same while no class of the hierarchy has its own `equals` ([phase 9](#phase-9-read-only-types-and-type-operators)).
- **Null narrowing** is done by the binder, which knows the scopes: after `x != null`, `x == null` with a branch that leaves, `&&`, `||`, `!` and `let`, a local or a parameter of type `T?` reads as `T` where the test holds. An assignment of a value that may be null ends it, and a loop forgets the variables it assigns before binding its body. A check on a variable that is already narrowed is redundant, not an error. Fields are not narrowed, because a call can change them: `if let` gives a name for their value.
- **`?.` as a statement** has no value, so its member may have any type, and it gives no warning that a value is not used.
- **Flow analysis** checks the fields of `this` in a class constructor as it did for structs, bit by bit. A `return` before every field is assigned gives TH3005, and `: this(…)` assigns them all.
- **Not built yet** gives TH2001 with the name of the construct: inheritance, `super(…)`, `virtual` and `override`, interfaces, `is` and `as` with types, `weak`, properties and indexers, generic classes, static constructors, references in structs, tuples and enums, `ref`, `in` and `out` parameters of reference types, nullable value types, `??=` on a place reached through a call, and patterns in `let` conditions and in `let … else`. These are the next parts of the phase.

**Measured (18 Dec 2026)**, CoreCLR 10, median. `trees` builds a binary tree of depth 14 and counts its nodes; its hand-written version counts the objects as a simple compiler would:

| Program | Hand-written bytecode | Compiled from Thrud | Ratio |
|---|---|---|---|
| `trees` | 900 µs | 957 µs | 1.06 |

`build` compiles to the same instructions as the hand-written version. `count` has one more `LdFldRefB` and one `CheckNotNull` for `node.right!`, which the hand-written version does not check, and one `Mov` that keeps the first result across the second call. Against the other languages (`--quick trees`, the hand-written version): C# 142 µs, Lua 5,245 µs, Thrud 908 µs, so Thrud is 5.8 times as fast as Lua here, and 5.5 times compiled from Thrud. All the programs of earlier phases keep their ratio: `loop` 0.98, `fib` 1.00, `nbody-local` 1.02, `states` 1.00.

Compile cost. On the files of phase 2 and phase 3 (`--stages`, `--stages values`, `--stages match`), the output is byte for byte the same as before this part (same SHA-256). On the file of phase 2, binding allocates 421 bytes per line against 418, and every stage takes the same time within the noise of the machine, with the two compilers run one after the other. Three things kept it there: the state of narrowing is only allocated when a function narrows something, the lambdas of `?.` are made only where `?.` is written, and `WritesReferences` is not computed in modules without classes or reference globals. On a generated file of classes (`--stages classes`: 10,002 lines, 291 KiB, constructors, fields of references, `while let`, `?.`, `??`, `??=`, `let … else` and narrowing):

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 4.5 ms | 1,831 bytes |
| Bind | 2.9 ms | 911 bytes |
| Lower | 1.8 ms | 653 bytes |
| Flow analysis | 3.9 ms | 252 bytes |
| Emit | 5.8 ms | 314 bytes |

The tree is still the largest part, as in the earlier phases.

**Second part done (18 Dec 2026):** inheritance with one parent; `virtual`, `override`, `abstract` and `sealed` on methods, and `abstract` and `sealed` on classes; `protected`; `super(…)` in the header and `super.m()`; the order of construction with open and closed parents; interfaces with methods, default implementations and interfaces that extend others; the conversion of a class to its parents and interfaces; `is T` and `is T x` as patterns, in conditions and in `match`; `as` and `as!`; and narrowing by type after `is`. Each new diagnostic (TH2084 to TH2103) has a test that triggers it, and the programs of the part run on the VM with the check that no object is left alive.

Decided while building it (18 Dec 2026):

- **An object of a subclass starts with the data of its parent.** The layout of a class is that of its parent, whole, then its own fields from the parent's size, so a field keeps its offset in every subclass and a method of the parent reads it with the same instruction. The type definition lists only the own fields, with those offsets, and the index of the parent.
- **vtables.** A class takes the slots of its parent and adds one for each `virtual` or `abstract` method. An `override` fills the slot of the method it replaces, which must have the same parameters and result. A method of the parent with the same parameters must be overridden, not hidden. The definition lists the slots that the class fills; the runtime copies the rest from the parent. An abstract method has a slot and no function, so it is not a function of the module.
- **Interfaces.** An interface is a type definition of kind `Interface` with the signature of each method, without the receiver. A class lists every interface it has, those of its parents and those that its interfaces extend, because the runtime knows no interface parents. For each method of the interface it gives a function, or `~slot` when the method that implements it is virtual, so that a subclass that overrides it changes the interface too. A method that the class does not implement takes the default of the interface. A default is reached through a value of the interface type: on a value of the class, only the methods of the class and its parents are found, so a subclass that implements the method later changes it for every caller.
- **Which call.** A method that is not virtual is `Call`. A virtual one is `CallVirt` with its slot, except when no subclass can change it for the type of the receiver: the method is `sealed`, or the class of the receiver is, and then it is `Call` to the method that the class runs. `super.m()` is always `Call`. On a value of interface type, a method of the interface is `CallIface`.
- **Which functions a call may run.** A virtual or interface call may run any override or implementation. `WritesReferences` follows those too, so a virtual call that may store a reference keeps its receiver counted.
- **Construction.** The parent's constructor is a call with the object as `this`, like `this(…)`. Without `super(…)` in the header, the compiler calls the parent's constructor without arguments. A constructor is open when it calls a method of `this`, uses `this` other than to reach a field, or calls an open constructor. What decides the order is the parent's constructor that is called, not the others it has. When it is closed, `super(…)` goes first in the header and the implicit one goes before the header; when it is open, the implicit one goes after the header, and every own field without an initial value must be assigned in the header before `super(…)`. A parent whose fields all start at zero has a constructor that does nothing: `super()` is then left out of the code, but not of flow analysis, which counts the parent's fields as assigned by it.
- **Conversions.** A class converts to a parent or an interface it has, and an interface to one that it extends, with no instruction. `x as T` is a `T?`: `IsType` (or `IsIface`), and `null` when it fails. `x as! T` keeps the nullability of `x` and is `CheckType`, which lets `null` through and throws `InvalidCastException` when the object is of another class. Neither uses a conversion that the program defines. A cast that can never succeed is an error; one that always succeeds is only the conversion.
- **Type tests.** `x is T` is `IsType` or `IsIface`, false for `null`. `x is T e` gives `e` the same reference, as a `T`, with no instruction. After `is T` on a local or a parameter, it reads as `T` where the test holds, as with null narrowing, until it is assigned. A type pattern never covers its type in a `match`.
- **Not built yet** gives TH2001: `readonly fn` in interfaces and structs that implement interfaces (they need boxing), `weak`, properties, generic classes and interfaces, and recording in the module whether a constructor is open, which matters once a class can derive from one in another module.

**Measured (18 Dec 2026)**, CoreCLR 10, median. The dispatch programs call `area()` a million times, on 300 objects of one class or of three, through an abstract class or an interface. Their hand-written versions keep the objects in an array, which the compiler cannot build until phase 5, so the compiled ones walk a list of the same objects, which adds a counted load of the next object to every call:

| Program | Hand-written bytecode | Compiled from Thrud | Ratio |
|---|---|---|---|
| `virtual1` | 7,868 µs | 10,001 µs | 1.27 |
| `virtual3` | 9,458 µs | 10,306 µs | 1.09 |
| `iface1` | 7,211 µs | 7,882 µs | 1.09 |
| `iface3` | 10,832 µs | 11,491 µs | 1.06 |

The loop of the compiled version is the call, its window and the load of the next object, the same instructions as the hand-written one except for that load. Against the other languages, on the hand-written `virtual1` (`--quick virtual1`): C# 356 µs, Lua 25,186 µs, Thrud 8,026 µs, so Thrud is 3.1 times as fast as Lua. The other programs keep their ratio: `loop` 1.00, `fib` 1.01, `nbody-local` 0.97, `trees` 1.07, `states` 1.00.

Compile cost. On the files of phase 2, phase 3 and the first part of phase 4, the output is byte for byte the same as before this part (same SHA-256). Binding allocates 423 bytes per line on the file of phase 2, against 421, and 869 on the file of classes, against 861: the symbols carry the slot, the flags of a method and the functions it may dispatch to. The narrowing by type is kept apart from null narrowing, so code without `is` copies no more than before, and a class with no parent, interface or virtual method gets no vtable. On a generated file of inheritance (`--stages inheritance`: 10,019 lines, 266 KiB, an abstract class with an interface, a subclass every four functions with `super(…)`, overrides and `super.m()`, and functions with `is`, `as`, virtual and interface calls):

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 5.3 ms | 1,738 bytes |
| Bind | 4.0 ms | 855 bytes |
| Lower | 1.4 ms | 365 bytes |
| Flow analysis | 2.7 ms | 150 bytes |
| Emit | 6.0 ms | 399 bytes |

**Third part done (18 Dec 2026):** `weak` fields, globals and locals; properties, automatic, computed with `=>`, and with `get` and `set` that use `field` and `value`, with an initial value, restricted accessors (`private set`), `static`, `virtual`, `abstract`, `override` and `sealed`, and in interfaces, where a field or a property of the class implements them; indexers, `prop this[…]`; and static constructors. Each new diagnostic (TH2104 to TH2112, TH9005) has a test that triggers it, and the programs of the part run on the VM with the check that no object is left alive. `CountingTests` counts the counting instructions that typical calls emit, so a change that adds one fails a test.

Decided while building it (18 Dec 2026):

- **A weak reference is read through a counted temporary.** Reading a weak field is `LdFldWeak`, a weak global `GlobPtr` and `LdIndWeak`, then `WeakUpgrade` into a counted register, which is null when the object is gone. The temporary is released at the end of the statement, or before the jump of a test against `null`, so a weak read never keeps its object alive past its use. A store is `WeakFromRef` into a weak register, then `StFldWeak` or `StIndWeak`. Weak locals live in the weak area of the frame, after the counted one.
- **Weak values are never narrowed.** The object can go between two reads, so `if w != null` does not make `w` non-null: `if let x = w` gives a counted reference instead. A weak local without a type that is given a non-null object takes the nullable type. A weak variable must be of a nullable class or interface type (TH2104). Storing a new object, which nothing else refers to, in a weak place is a warning (TH9005): it is freed at once.
- **Accessors are methods.** A property is a member of its type with a getter and a setter, `hp.get` and `hp.set`, which are methods or static functions with the rest of the rules of methods: vtable slots, overrides, interface slots. The setter takes `value` after the indexes. A struct's setter changes `this` and returns it, as a method that is not `readonly`.
- **Storage.** A property that has an automatic accessor, or whose accessors use `field`, has a hidden field, or a hidden global when it is static, named only through `field`. Its initial value goes to the storage the way a field's does, without calling `set`, and the rules of fields without a value apply to it. An indexer has no storage. `get => field` and `set => field = value` count as automatic.
- **Automatic accessors cost a field.** An automatic accessor that nothing overrides is no function of the module: a read is the field or the global itself, and an assignment a store. It becomes a function only when an interface needs it. A virtual one is a function, so overrides can replace it.
- **Assignments.** A read of a property is bound as the call of its getter. As the target of an assignment, a property is a place that lowering turns into a setter call; a compound assignment or an increment evaluates the receiver and the indexes once, into temporaries when they are not locals or parameters, then calls the getter and the setter. A struct receiver stays the place, which the setter changes. `??=` on a property is not built yet.
- **Interfaces.** A property of an interface asks for its accessors. A class gives them with a property of the same name, or with a field of the same name and type that is not private, for which the compiler makes the accessor that the interface calls; a `let` field gives only a getter.
- **Constructors.** A constructor that uses a property whose accessors are functions is open, as one that calls a method of `this`; an automatic property is its field, and assigning it counts as assigning the field.
- **Static constructors.** `static constructor { … }` is a static function without parameters. The initializer of the module calls them after giving the globals their values, in the order the types are written, unless something needs one before ([phase 11](#phase-11-modules)). A type has at most one (TH2111), with no parameters and no `this(…)` or `super(…)` (TH2112).
- **Which functions may write references.** The fixed point that computes `WritesReferences` now keeps one entry per method called through a vtable or an interface, instead of adding every override to the callees of every caller: a virtual method with an override in every class, called from every function, made it quadratic.
- **Not built yet** gives TH2001: references in structs, tuples and enums; `ref`, `in` and `out` parameters of reference types; nullable value types; `??=` on a property; overloaded indexers; `super.p` for a property; generic classes and interfaces; and `readonly fn` in interfaces. These are the last part of the phase.

**Measured (18 Dec 2026)**, CoreCLR 10, median. An automatic property compiles to the same instructions as a field (`PropertyTests.AutomaticCostsAField`), so its cost is that of the field. Borrowed references through automatic properties cost no counting instruction; a virtual getter that returns a reference costs one `RefMove`, and a weak read one `WeakUpgrade`.

Compile cost. On the files of phase 2, phase 3 and the first two parts of phase 4, the output is byte for byte the same as before this part (same SHA-256), and each module loads and passes the verifier. Binding allocates 424 bytes per line on the file of phase 2, against 423, and lowering 290 against 289. What only accessors need lives in an object of their own, so other functions do not grow, and lowering looks at the target of an assignment without making a node for a whole variable. With the change to `WritesReferences`, emitting the file of inheritance allocates 396 bytes per line, against 399. On a generated file of properties (`--stages properties`: 10,013 lines, 235 KiB, a class with every kind of property, an indexer, a weak field and a static constructor, a subclass every four functions that overrides a virtual property, and functions that read, assign, increment and index them):

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 4.8 ms | 1,672 bytes |
| Bind | 3.2 ms | 725 bytes |
| Lower | 1.1 ms | 369 bytes |
| Flow analysis | 1.9 ms | 95 bytes |
| Emit | 5.2 ms | 442 bytes |

Before the change to `WritesReferences`, emitting that file took 9.6 ms and 665 bytes per line.

**Fourth part done (18 Dec 2026):** references inside structs, tuples and enums with data, in locals, parameters, results, fields of objects and globals; methods that change a struct with references; and `ref`, `in` and `out` of references and of values that hold them, including a `ref` to a field of an object. Each new diagnostic (TH2113, TH2114) has a test that triggers it, and the programs of the part run on the VM with the check that no object is left alive. `CountingTests` adds the counting instructions of values with references.

Decided while building it (18 Dec 2026):

- **A reference inside a value is a register of its own.** A struct, a tuple or an enum with data is flattened as before, and each leaf that is a reference is an owned register wherever the value is a local or a temporary, so the frame releases it at `Ret` and on a trap. Parameters and the window borrow, as for a reference alone. A value without references takes none of these paths: its code is the same instruction for instruction (same SHA-256 on every earlier benchmark file).
- **Copies count, stores count, results come counted.** Copying a value into owned registers is `RefCopy` for each reference and `Mov` for the rest; into the window it is a borrowed `Mov`, with its source kept to the end of the statement. Loading it from memory uses `LdFldRef`, `LdGlobRef` or `LdIndRef` into owned registers and the borrowed forms into the window; storing uses `StFldRef`, `StGlobRef` or `StIndRef`. A function returns the references of a value with `RefTake`, counting first those it only borrows, and the caller moves them out of the window with `RefMove` before anything else runs.
- **Arguments.** A value with references is passed borrowed, like a reference, unless the function called may store references, an argument after it may release one, or a later argument assigns the local it reads: then it is counted into a temporary first.
- **Methods that change this.** On a struct with references, such a method counts `this` into registers of its own when it starts and returns it counted. The caller moves the references back into the place, or stores them and releases the counts.
- **What writes references.** `WritesReferences` and the borrowing checks treat an assignment of a value with references as a store unless it writes only the function's own storage: a local, or a part of one, or the `this` of a struct, reached through no object. Writing through a `ref` parameter is a store, and so is a method that changes this on a place outside the function.
- **`ref`, `in` and `out` of references.** A pointer reads with `LdIndRefB` or `LdIndRef` and writes with `StIndRef`. A local whose address is taken lives in the memory area, and the function lists the offsets of its references, and of those of the temporaries for `in` values and `out _`, so that `Ret` and unwinding release them. A `ref` to a field of an object no longer makes the local that holds the object live in memory, and the object is counted while the call, or a later argument, may release it. A weak variable or field cannot be passed by reference (TH2114). `null` alone cannot be an element of a tuple without a type (TH2113).
- **A constructor that gives a field a value of zeros**, such as an enum case without data, writes nothing for it: `New` already did.

**Measured (18 Dec 2026).** On the files of phase 2, phase 3 and the first three parts of phase 4, the output is byte for byte the same as before this part (same SHA-256), and each module loads and passes the verifier. Every stage allocates the same bytes per line as before on them (424 for binding the file of phase 2). On a generated file of values with references (`--stages valuerefs`: 10,010 lines, 253 KiB, a struct with a reference and a method that changes it, an enum with data and a `match`, a class that holds both, a global, and functions that copy, store, return, deconstruct and pass them by `ref`):

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 4.9 ms | 2,074 bytes |
| Bind | 3.5 ms | 998 bytes |
| Lower | 0.8 ms | 272 bytes |
| Flow analysis | 1.4 ms | 72 bytes |
| Emit | 4.6 ms | 408 bytes |

**Fifth part done (18 Dec 2026):** nullable value types (`int?`, `Vec?`, an enum or a struct with references made nullable) in locals, parameters, results, fields of objects and structs, globals, and through `ref` and `out`, with `null`, `!`, `??`, `?.`, `==` and `!=`, `if let`, `while let`, `let … else` and narrowing; `??=` on a property and an indexer; `super.p` and `super[i]`; and overloaded indexers. Each new diagnostic (TH2115) has a test that triggers it, and the programs of the part run on the VM with the check that no object is left alive.

Decided while building it (18 Dec 2026):

- **A nullable value is a pair.** `T?` of a value type is an aggregate of two parts, a `bool` flag and the value, laid out like a tuple of the two: in registers the flag is the first register, in memory its byte comes first and the value follows with its own alignment (vm.md, "Nullable types"). Everything that works on aggregates (copies, stores, fields, the memory area, references inside) works on it unchanged. `null` is a value of zeros, so a field or a global without a value needs no code.
- **The binder keeps the forms of nullable references, lowering makes them parts.** A comparison with `null` stays a comparison and a narrowed read stays a conversion while binding, so narrowing and its checks are the same code for both kinds. Lowering turns `x != null` into a read of the flag, a narrowed read into a read of the value, and `null` into zeros; `x!` is `CheckNotNull` on the flag, then the value. A narrowed local costs nothing: its value is already in its own register.
- **`==` with a nullable value.** With `null` it tests the flag. Otherwise `null` equals only `null` and two values compare as their type does: `a == b` is `a.has == b.has && (!a.has || a.value == b.value)`, and with a value that is not nullable, `a.has && a.value == b`. Structs compare as `==` on structs does since phase 9. A side that is read twice goes to a temporary unless it is a local or a parameter; a constant never does.
- **`a?.b ?? c` is one test.** When `c` is not nullable, the access and the default share the test of `a`, with no nullable value in between. As a statement, `a ??= b` and `a?.m()` only test and run their branch, with no value and no jump over an empty `else`.
- **`??=` on a property** calls `get` once and `set` only when `get` gave null. The receiver and the indexes are evaluated again for `set`, so they must have no effects, as for a field.
- **`super.p`** calls the parent's own accessors, never ones that override them, like `super.m()`; on an automatic property of the parent it is its field. `super` alone is not a value (TH2115).
- **Overloaded indexers** are chosen like overloads: the one whose index types the indexes convert to, and the one they already have when several do. Their accessors get the index types in their exported names, as overloads do.
- **Structs that implement interfaces move to phase 8.** They need boxing, and `readonly fn` in interfaces only matters for them. Phase 8 compiles code generic over an interface once per value type, with no boxing, so boxing is built there with the case that is left: storing a struct as a value of an interface type. Generic classes and interfaces go there too.

**Measured (18 Dec 2026).** On the files of phase 2, phase 3 and the first four parts of phase 4, the output is byte for byte the same as before this part, except the file of classes: its `root ??= extra` no longer reads `root` again when the assignment does not run, and its module goes from 401,051 to 396,355 bytes. Binding allocates the same 424 bytes per line on the file of phase 2. On a generated file of nullable values (`--stages nullables`: 10,013 lines, 254 KiB, `int?` and a struct `?` in results, locals, fields and a global, with `??`, `?.`, `!`, `==`, `if let` and narrowing, `??=` on a property, `super.p` in an override and two indexers):

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 7.2 ms | 1,941 bytes |
| Bind | 4.5 ms | 1,155 bytes |
| Lower | 2.5 ms | 694 bytes |
| Flow analysis | 4.7 ms | 283 bytes |
| Emit | 8.4 ms | 504 bytes |

Phase 4 is done with this part, except what moved to phase 8: structs that implement interfaces, `readonly fn` in interfaces, and generic classes and interfaces.

### Phase 5: data

Phase 5 is built in five parts, each a pull request:

1. **Arrays:** `T[]`, `Array<T>(n)`, `Array(n, fill: v)`, array literals and indexed literals, elements, `length` and `for` over arrays.
2. **Strings and `char`:** literals, interpolation, the members of `string` that the VM has as intrinsics, `for` over characters, and `std` basics (`print`, `assert`).
3. **`List`:** lists with their literals, their members that need no functions as values, and `for` over them.
4. **`Map` and `Set`:** the hash collections, native in the VM, with their literals, and `for` over them.
5. **Views:** spans and memory views, fixed arrays `T[N]`, `stack struct`, slices and `for ref`.

**Decided (20 Dec 2026):** the third part of the plan, the three collections, is split in two pull requests, lists first, since `Map` and `Set` need a hash table in the VM and lists do not.

**Decided (20 Dec 2026):** the fifth part is split in two pull requests too. The first has `Span<T>`, made from arrays and lists, slices, `for` and `for ref` over arrays, lists and spans, and the members of spans that need no functions as values. The second has fixed arrays `T[N]`, `stack struct`, `params` and spans over memory of the frame, which all need memory in the frame that the first does not.

**Decided (20 Dec 2026):** the second pull request has fixed arrays, span literals and `params`, and `stack struct` moves to a third one. A `stack struct` holds spans and `ref` fields, so it needs pairs of registers inside a struct and scopes for its fields, which nothing else in this part needs; until then it gives TH2001.

`Array(n, i => …)` needs functions as values and comes with phase 6.

**First part done (20 Dec 2026):** arrays of numbers, `bool`, enums, structs, tuples, nullable values, references and arrays, in locals, parameters, results, fields of objects and globals; `Array<T>(n)`, `Array(n, fill: v)`, `[a, b]` and `[0: a, 3: b]` where the expected type is an array; reading and writing elements and parts of them, `+=` and `++` on them, `ref` to an element, `length`, `==` as identity, and `for` over an array. Each new diagnostic (TH2116 to TH2118) has a test that triggers it, and the programs of the part run on the VM with the check that no object is left alive.

Decided while building it (20 Dec 2026):

- **`T[]` is a reference type** with its element type. Its type definition in the module has the element kind and, for a struct or a tuple, the index of its layout, so elements of structs are packed inline as the VM lays them out.
- **Elements.** A scalar element is read with `LdElem…` and written with `StElem…`, which check the index. An element with parts is reached through the address that `ElemPtr` checks and gives, once for each part read or written, with the stride and the offset of the part in the instruction. A reference element is read without a count where nothing can release it before its use, and stored with `StElemRef`. `ref a[i]` is `ElemPtr`, a pointer into the array that keeps no count, as for a field of an object.
- **Making arrays.** `Array<T>(n)` is `NewArray`, which gives zeros; its type needs a zero value, as language.md says (TH2116). `Array(n, fill: v)` evaluates `v` once and stores it in each element in a loop; a fill of zeros is dropped. A literal is `NewArray` of its length, then a store for each element that is not zero, in the order written. An indexed literal needs constant positions from 0, each once (TH2117), and gaps need a zero value. The element type comes from `<T>`, from the expected type, or from the fill (TH2118 without any). `[a, b]` without an expected array type is a list (part 3).
- **Compound assignments of elements** evaluate the array and the index once: a part that a call computes, or that the operation may change, goes to a temporary first; a local, a parameter or a constant is read again. `a[i]++` used as a value keeps the old value in a temporary. In `a[i] = v`, when `v` may change a variable that the array or the index reads, as in `a[i] = i++`, that variable is read into a temporary before `v`, so the element is the one written.
- **`for` over an array** is a counter from 0 to the length and an element load at the start of the body. The array is evaluated once; one that a `let` or a parameter holds is walked as it is, any other one is held in a temporary. In a function that stores references, the variable of such a loop still borrows its element when the body stores none: the array cannot change while it is walked.
- **Values that a loop cannot change are computed once, before it.** The length of an array that a `let` or a parameter holds is read before the outermost loop inside its scope, and a constant that a store into memory needs in a register (an element, a field of an object, a global) is loaded before the outermost loop, at most four for each outermost loop. The end of a `for` over a range that is a `let` or a parameter is read where it is, without a copy. This is the minimum that phase 14 extends; sieve needed it to match its bytecode version.
- **Not built yet** gives TH2001: slices, spreads in literals, `for ref`, destructuring in `for`, fixed arrays, lists and maps without an expected array type (since built, in parts 3 and 4), and the members of arrays other than `length`.

**Measured (20 Dec 2026)**, CoreCLR 10, `--compiled`, two runs; this machine varies by up to about 15 % between runs, so the ratios are ranges:

| Program | Compiled ÷ hand-written bytecode |
|---|---|
| `sieve` (`Array<bool>`, a `for` and a `while`) | 0.91 to 1.05 |
| `nbody` (its bodies in an array of structs, each pair changed through `ref` to two elements) | 1.05 to 1.12 |
| `virtual1`, over an array | 1.23 to 1.31 |
| `virtual3`, over an array | 1.01 to 1.04 |
| `iface1`, over an array | 1.11 to 1.28 |
| `iface3`, over an array | 1.07 to 1.21 |

Before loops computed their constants and lengths once, `sieve` was 1.25. The dispatch programs now walk an array, as their hand-written versions do, instead of a list. Their compiled loop is the hand-written one plus one `Mov` per call, from the variable of the `for` to the window, which copy propagation (phase 14) removes. `nbody` calls two functions per pair where the hand-written version has the code inline.

Compile cost. On the files of phase 3 and phase 4, the output is byte for byte the same as before this part. The file of phase 2 goes from 226,243 to 221,795 bytes, since `for i in 0..n` no longer copies `n` when it is a parameter or a `let`. Binding allocates the same 424 bytes per line on the file of phase 2. On a generated file of arrays (`--stages arrays`: 10,010 lines, 308 KiB, arrays of numbers, structs and objects made by `Array`, a fill, literals and an indexed literal, with element writes, `+=` and `++`, a global array, and `for` over arrays), in a run where the file of nullable values took 9.9 ms to parse and 5.8 ms to bind:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 16.4 ms | 2,652 bytes |
| Bind | 8.4 ms | 958 bytes |
| Lower | 4.7 ms | 882 bytes |
| Flow analysis | 7.7 ms | 193 bytes |
| Emit | 15.0 ms | 464 bytes |

**Second part done (20 Dec 2026):** the type `string`, its literals (raw ones included) and interpolation of `bool`, `char`, integers, floats and strings; `+` between strings and `+=`; `==` and `!=` by contents, with `string?` on either side, and `<`, `<=`, `>`, `>=`; the members `byteLength`, `isEmpty`, `charCount()`, `contains`, `startsWith`, `endsWith`, `indexOf(s, from:)` and `slice(a..b)`; `for c in s.chars()`; `print`, `assert`, `panic` and `unreachable()`. Strings work in locals, parameters, results, fields, globals and arrays. The programs of the part run on the VM with the check that no object is left alive.

Decided while building it (20 Dec 2026):

- **`string` is a reference type** of the language, not a class of the module: its operations are calls of the intrinsics of the runtime ([vm.md](vm.md#strings)), bound as calls of functions of the compiler, so lowering, counting and register allocation treat them as any other call, and the emitter writes `CallIntrinsic`.
- **Literals** are `LoadStr` of a literal of the module, which keeps each text once. A literal in a loop is loaded once, before the outermost loop, into a register that keeps its count, at most four for each outermost loop, as constants and lengths are.
- **Joins.** A chain of `+` and an interpolation become one list of parts: adjacent literals are merged while compiling, empty ones dropped, and each call joins up to four parts with one allocation (`concat`, `concat3`, `concat4`); a longer list joins four at a time, from the left. A constant in an interpolation is written as text while compiling. A value is written with the `string.from_*` intrinsic of its type; small integers widen first. Formats after `:` and values that need `toString()` come later.
- **Comparisons.** `==` and `!=` call `string.equals`, which takes null on either side; `===` and a comparison with `null` stay identity. Two literals compare while compiling. `<` and the others compare the result of `string.compare` with 0: byte by byte, which in UTF-8 is code point by code point.
- **Members.** `byteLength` is the `ArrayLen` of the string, and, as for an array in a `let`, it is read once before a loop. `contains` is `string.index_of` from 0 compared with 0. `indexOf` gives `int?`, null when the text is not found, as the other `indexOf` of the library do. `slice(a..b)` and `slice(a..=b)` take byte positions, with the start or the end left out; it is `string.slice` of the start and the length, and the text and the start go to temporaries when they are read twice and may change. A slice outside the text, or one that cuts a character, throws.
- **`for c in s.chars()`** is a rotated loop of `Utf8Next`, which decodes a character and moves a byte position in a register: one `Utf8Next` and one compare and jump per character. The string is walked as it is when a `let` or a parameter holds it, and held in a temporary otherwise.
- **`print(x)`** calls `std.print`, which gives the line to the output that the host sets; without one it goes nowhere. A value that is not a string is written as interpolation writes it.
- **`assert(c)`, `assert(c, "message")`, `panic("message")` and `unreachable()`** are statements: a jump over a `Panic` with a literal message, which ends the script with an error it cannot catch. `assert` without a message says the condition as written: `Assertion failed: hp > 0`. They end flow as `return` does, so a function that ends in `panic` needs no `return`.
- **Fixed on the way.** In a statement that ends in a jump, such as `return f(g(), h())`, the objects that `g()` and `h()` return lost their registers after their last read, so the second one could release the first before the call. Their registers now stay live to the end of the statement, as in any other statement.
- **Not built yet** gives TH2001: formats in interpolation, interpolating a span or a stack struct, `assert` and `panic` with messages that are not literals, those three inside an expression (they need the type `never`), byte strings, `chars()` outside a `for`, `const` strings, string patterns in `match`, the members of `char`, and the members of `string` that need the library (`split`, `replace`, `trim`, `toUpper`…).

**Measured (20 Dec 2026)**, CoreCLR 10, `--compiled`, two runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled |
|---|---|---|
| `strings` (`$"item {i}:{i % 10}"`, `byteLength` and `==` in a loop of 10,000) | 0.47 to 0.73 | 3.2 to 3.7 |

The hand-written version joins with three calls of `string.concat`, so it allocates three strings per iteration where the compiled one allocates one with `concat4`.

Compile cost. On every file of earlier parts, the output is byte for byte the same as before this part, and binding allocates the same 426 bytes per line on the file of phase 2 as `develop` does on this machine. On a generated file of strings (`--stages strings`: 10,001 lines, 405 KiB, interpolations, joins with `+`, `==` and `<`, the members, `slice`, `indexOf`, `for` over characters and `assert`), in a run where the file of nullable values took 8.1 ms to parse and 5.2 ms to bind:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 13.9 ms | 2,881 bytes |
| Bind | 4.9 ms | 920 bytes |
| Lower | 3.3 ms | 698 bytes |
| Flow analysis | 6.7 ms | 276 bytes |
| Emit | 16.7 ms | 736 bytes |

**Third part done (20 Dec 2026):** `List<T>` of every type that arrays take, in locals, parameters, results, fields of objects and globals; `List<T>()`, `List()` and `[]` where the type is known; `[a, b]` and `[0: a, 3: b]` where a list is expected, and `[a, b]` without an expected array type, of the closest common type of its items; reading and writing items and parts of them, `+=` and `++` on them; `length`, `isEmpty`, `first`, `last`, `add`, `insert`, `pop`, `removeAt`, `removeSwap`, `clear`, `reserve` and `toArray`; and `for` over a list. Each new diagnostic (TH2119 and TH2120) has a test that triggers it, and the programs of the part run on the VM with the check that no object is left alive.

Decided while building it (20 Dec 2026):

- **`List<T>` is a class that the compiler makes** for each element type, until the library can declare it: a type `List<T>` in the module, with two fields, `items`, a `T[]` whose length is the capacity, and `count`. Its code is the binder's: each member is a few loads and stores in the function that uses it, and what moves items or allocates is an intrinsic of the runtime ([vm.md](vm.md#lists)). The intrinsics check the shape of the object they receive, so bytecode that passes them another class fails with an error, never a wrong access.
- **Making lists.** `List<T>()` is `New` and an empty array. A literal is the array of its items, made as an array literal is, and its count; an indexed literal fills its gaps with zeros, as for arrays. The element type comes from `<T>`, from the expected type, or from the items (TH2119 without any, TH2120 when the items have no common type). The capacity grows to the largest of what is needed, 4, and twice the old one.
- **Items.** `l[i]` checks `i` against the count, with one unsigned compare and jump over a call of `std.index_out_of_range`, which throws `IndexOutOfRangeException`; the array then checks its own length, as for any element. The check is one node of the bound tree, which the emitter writes, so it makes no statements or branches for lowering: it halved the time of binding and lowering a file of lists. The index is evaluated, and checked, before the array is read, since the index may make the list grow. In a store whose value may run code, the value is computed first, then the index is checked again and the array read: that code may add or remove items, and slots past the count are zero even when the type cannot be null. A store into a field of an object in a list reads the object before the value, as C# does. `ref l[i]` is not allowed (TH2001), because the array changes when the list grows.
- **Members** are bound where they are used. `add` is a compare of the count with the length of the array, a call of `list.grow` only when it is full, a store and the new count. `pop`, `first` and `last` give `T?`. `x ?? d` after any of them is one test, as `a?.b ?? d` already was: when the left side is a conditional that gives null in one branch, that branch gives `d` instead. The same now applies to `indexOf` of strings. `clear` keeps the capacity. `toArray` copies the items into a new array of their exact length.
- **`for x in l`** walks the array of the list from 0 to the count. When the body cannot change the list, because it calls no code (a function, a method, a property, a constructor) and no member that adds or removes, the array and the count are read once before the loop, as for an array. Otherwise each turn compares the count with the one at the start and throws `InvalidOperationException` (`std.collection_modified`) when they differ, then reads the array again; changing items in place is allowed. A removal and an add in the same turn keep the count and are not detected, but the loop still reads only items below the count.
- **Not built yet** gives TH2001: the members that need functions as values or the library (`addAll`, `remove`, `contains`, `indexOf`, `sort`, `map`…), spreads and slices, `for ref`, an assignment to an item of a list that is not in a variable or a field of one, and `ref` to an item.

**Measured (20 Dec 2026)**, CoreCLR 10, `--compiled`, three runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `lists` (100,000 `add`, a `for` over the list, `l[i] += 1` over its indexes, then `pop` until empty) | 1.16 to 1.23 | 2.8 to 2.9 | 11.5 to 13.5 |

The hand-written version reads the array once before the loop over the indexes and does not check the index against the count, which it knows is below it. The compiled one checks it and reads the array in each `l[i]`; proving that the index is below the count is for the optimizer of phase 14. `for x in l` and `add` are the same in both.

Compile cost. On every file of earlier parts the output is byte for byte the same as before this part, except the file of strings, which goes from 759,231 to 705,983 bytes because `indexOf(…) ?? d` is now one test. Binding allocates the same 426 bytes per line on the file of phase 2 as `develop` does on this machine. On a generated file of lists (`--stages lists`: 10,004 lines, 285 KiB, lists made empty and from literals of numbers, structs and objects, `add` in a loop, items written with `+=` and `++`, a global list, `first`, `insert`, `pop`, `removeSwap` and `for` over lists), in a run where the file of nullable values took 5.3 ms to parse and 3.2 ms to bind:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 9.7 ms | 2,470 bytes |
| Bind | 6.4 ms | 1,418 bytes |
| Lower | 6.9 ms | 1,313 bytes |
| Flow analysis | 8.5 ms | 256 bytes |
| Emit | 15.0 ms | 688 bytes |

Each line of this file does more than one of the file of arrays: most are a member of a list, which the binder writes as several loads, stores and a test. Before the check of an index was one node, binding took 8.5 ms and 1,595 bytes per line, and lowering 13.0 ms and 1,619 bytes per line.

**Fourth part done (20 Dec 2026):** `Map<K, V>` and `Set<T>` with keys of numbers, `bool`, `char`, enums, strings, classes and arrays, in locals, parameters, results, fields of objects and globals; `Map<K, V>()`, `Map()`, `Set<T>()`, `Set()` and `[:]` or `[]` where the type is known; `[k: v]` literals, with or without an expected type, and `[a, b]` where a set is expected; `m[k]` read and written, parts of a value written, `+=` and `++` on them; `length`, `containsKey`, `get`, `add`, `remove` and `clear` of maps, and `length`, `contains`, `add`, `remove` and `clear` of sets; and `for (k, v) in m`, `for e in m` and `for x in s`. Each new diagnostic (TH2121 to TH2124) has a test that triggers it, and the programs of the part run on the VM with the check that no object is left alive.

Decided while building it (20 Dec 2026):

- **`Map<K, V>` and `Set<T>` are classes that the compiler makes** for each key and value type, until the library can declare them, as for lists: five fields, `entries`, an array of a struct `Entry` that the compiler also makes, `buckets`, `count`, `used` and `version`. An entry holds the link to the next entry of its bucket, the hash, the key and, in a map, the value. The hash table is native: finding, adding and removing a key are intrinsics of the runtime ([vm.md](vm.md#maps-and-sets)), which give the index of an entry; reading and writing a value are loads and stores of that entry in the script. A set is the same class without values.
- **Order.** Entries are added at the end of the array, so a `for` walks them in the order their keys were added, as language.md says, whatever their hashes. Removing a key leaves a hole that the next growth closes; removing one and adding it again moves it to the end.
- **Keys.** A key of numbers, `bool`, `char` or an enum compares by its bits, with `0.0` and `-0.0` one key and every NaN one key; a string by its bytes; any other reference by identity. Since phase 9 the script compares keys of other types, and objects with their own `equals`. Each key intrinsic has a version that takes the key in a value register and one that takes it in a reference register, since the verifier checks the kind of every register.
- **Making maps.** `Map<K, V>()` is `New` and an empty array of entries; the buckets come with the first key. A literal is the array of its exact size, then one insertion per entry in the order written, so a key computed twice keeps the last value. A constant or string key written twice in a literal is an error (TH2123), and a set literal keeps the first of each value. Without an expected type, `[k: v]` is a `Map` of the closest common type of its keys and of its values (TH2121 when there is none to infer from, such as `[:]`, TH2122 when they have no common type). `[a, b]` where a map is expected, and `[k: v]` where a set is, give TH2124.
- **Values.** `m[k]` calls `map.at`, which gives the index of the entry or throws `KeyNotFoundException`, and reads the value from the entry at that index. `m[k] = v` evaluates the map, the key and the value, then calls `map.insert`, which finds or adds the entry, and stores the value: a value that throws leaves the map as it was, and a value that changes the map is stored in the entry as it is after the change. `m[k] += v` and `m[k]++` find the entry once with `map.at`; when the value may run code, the value is computed first and the entry found again. A store into a field of an object in a map reads the object before the value, as for lists. `ref m[k]` is not allowed (TH2001), because the entries move when the map grows.
- **Members.** `get` is `map.find` and a read of the value, giving `V?`, and `m.get(k) ?? d` is one test. `containsKey` and `contains` compare the index with -1. `add` of a set gives whether the value was new; `add(k, v)` of a map adds only a new key and gives whether it did. `remove` of a set gives whether the value was there; `remove(k)` of a map gives the value, as `V?`: `map.find`, a copy of the value, then `map.remove_at` of that index. `clear` keeps the capacity.
- **`for` over a map or a set** walks the array of entries from 0 to `used`, read once before the loop, and skips removed entries. When the body may change the map, because it calls code or assigns to a key, each turn compares the version with the one at the start and throws `InvalidOperationException` when they differ. Changing the value of a key that is there does not change the version.
- **Intrinsics that store no references change no variable.** Lowering treated every call as one that may write, so `m[k] += 1` held the map and the key in temporaries and found the entry twice. A call of an intrinsic that is not marked as writing references, with arguments that do not write, is now treated as a read. No program of earlier parts changes.
- **Not built yet** gives TH2001: `keys`, `values`, `getOrAdd`, the set operations (`union`…), spreads, `for ref`, an assignment to a value of a map that is not in a variable or a field of one, and `ref` to a value.

**Measured (20 Dec 2026)**, CoreCLR 10, `--compiled`, three runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `maps` (100,000 counts into a `Map<int, int>` with `get` and `m[k] =`, a `for (k, v)`, 500 `remove`, then 100,000 `add` into a `Set<int>`) | 0.98 to 1.01 | 0.26 to 0.27 | 15.4 to 16.6 |
| `dictionary` (100,000 reads of a `Map<string, Item>` of 100 keys), now compiled from Thrud | 0.74 to 0.77 | 0.59 to 0.64 | 6.0 to 6.5 |

The compiled programs match their bytecode versions, and `dictionary`, whose hand-written version has its own hash table in bytecode, is a quarter faster with the native one. Lua is still faster: about 4 times in `maps` and 1.6 in `dictionary`. A lookup in a loop costs about 19 ns, of which the native function is about 7 (checking the map, the key and the chain); the rest is the call and the ten instructions around it, where Lua reads a table in one instruction. Closing that gap is for the IL and C# backends and the optimizer of phase 14, or for instructions that find a key and read its value at once, which would need their own measurement.

Compile cost. On every file of earlier parts the output is byte for byte the same as before this part. Binding allocates the same 426 bytes per line on the file of phase 2. On a generated file of maps (`--stages maps`: 10,004 lines, 355 KiB, maps and sets made empty and from literals of numbers, structs, objects and strings, counts with `get` and `m[k] =`, values written with `+=`, a global map, `remove`, `containsKey` and `for` over maps), in a run where the file of nullable values took 6.6 ms to parse and 3.4 ms to bind:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 8.2 ms | 3,226 bytes |
| Bind | 5.8 ms | 1,810 bytes |
| Lower | 6.6 ms | 1,651 bytes |
| Flow analysis | 11.2 ms | 396 bytes |
| Emit | 17.8 ms | 859 bytes |

Parsing takes 8.2 ms with `DOTNET_gcConcurrent=0`. With the default background collector, a gen2 collection lands in the parse of nearly every run and the median is 70 ms; on the other files those collections land in other stages and cost little. Most lines of this file are a key lookup, which the binder writes as a call and the loads and stores of an entry, so it emits more per line than the file of lists.

**Fifth part, first pull request, done (20 Dec 2026):** `Span<T>` of any element type in locals, parameters and results; an array or a list where a span is expected; slices `a[i..j]`, `a[i..=j]`, `a[..j]`, `a[i..]` and `a[..]` of arrays, lists and spans; elements read, written, with `+=` and `++`, and passed by `ref`; `length`, `isEmpty`, `toArray` and `toList`; `for` over spans; and `for ref` over arrays, lists and spans. Each new diagnostic (TH2125 to TH2128) has a test that triggers it, and the programs of the part run on the VM with the check that no object is left alive.

Decided while building it (20 Dec 2026):

- **A span is two registers,** a borrowed pointer to its first element and its length, as the [VM](vm.md#views) has it. The compiler gives the two registers of every span value adjacent places, as the instructions need, and a pointer is a kind of value of its own that only the compiler uses. A parameter of type `Span<T>` is two parameters, `ptr` and `i32`, and a span result is two results.
- **Making spans.** An array becomes a span with `ArrayView`, and a list with `ArrayView` of its items and its count as the length. A slice is `ViewSlice` of the span of what is sliced: it checks `0 <= start <= end <= length`, else `IndexOutOfRangeException`, and a missing end is the length. `s[i]` is `ViewPtr`, which checks the index, and a load or a store through the pointer; `for` and `for ref` over a span take each pointer once.
- **The owner stays alive.** The pointer counts no reference, so the compiler keeps the array alive while the span can be used: an array that a parameter or a `let` holds is already alive, and any other one, the items of a list included, is held in a hidden local to the end of the block that made the span, also when the block ends with a `return`, a `break` or a `continue`. The value of a field or a global has no block: when it makes spans, it is computed into a hidden local first, and the arrays are held until then. So a list that grows after a span was made of it leaves the span on its old items, with the length it had: the span never sees freed memory, and does not see the change.
- **Where a span can go.** A span is a value of the stack: it can be the type of a local, a parameter or a result, and nothing else (TH2125): not a field, a global, an element, a part of a tuple, a nullable value or a `ref`. Each span value has a scope, as in C#: a span parameter can be returned; a span of an array parameter lives as long as the call, and so cannot be returned (TH2127), since the array may die when the call ends; a span of a local array lives as long as its block. A span cannot be assigned to a variable that lives longer than its memory (TH2126). The result of a call has the shortest scope of the spans passed to it.
- **`for ref x in c`** makes `x` the address of each element, taken once per turn, so assigning `x` and its fields writes the element. Over a list, when the body may change the list, the items of each turn are held to the end of the turn, and the version check of `for` throws `InvalidOperationException` after a change. `for ref` over a range, the characters of a string, a map or a set gives TH2128.
- **Element types must match.** A `Span<i64>` is not made from an `int[]`, and a `Span<Animal>` not from a `Dog[]`: spans can be written through, so a span of a parent class would let a script store an `Animal` in an array of `Dog`. Read-only spans would allow it and come later.
- **`toArray` and `toList`** make an array of the span's length and copy each element in a loop. The copy is shallow: objects are shared.
- **A call keeps its type through lowering.** Lowering rebuilt every call from its function, so a call made with a type of its own lost it. Nothing used that before spans, and no program of earlier parts changes.
- **Not built yet** gives TH2001: the members of spans that need functions as values or `equals` (`indexOf`, `contains`, `sort`…), `ref`, `in` and `out` spans, and spans of frame memory, fixed arrays and `params`, which come with the second pull request. Spans in lambdas and across `wait` are refused once those exist.

**Measured (20 Dec 2026)**, CoreCLR 10, `--compiled`, three runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `spans` (100 windows of 5,000 elements of an `int[]` of 10,000 summed through `Span<int>`, then half of it changed with `for ref`) | 1.00 | 0.86 | 24.3 to 24.4 |

The compiled program matches its bytecode version. Lua is 14 % faster: each element is a `ViewPtr` and a load, two instructions, where Lua reads a table in one, and the sum in `i64` adds a widening. An instruction that loads an element of a view at once would cut one instruction per element, and is for the optimizer of phase 14 to measure.

Compile cost. On every file of earlier parts the output is byte for byte the same as before this part. On a generated file of spans (`--stages spans`: 10,002 lines, 328 KiB, spans of array and list literals passed to functions, slices, spans returned from a span parameter, `for ref` over a slice and over a list of structs, elements and `length` of a span local, `for` over a slice of objects and `toArray`), with `DOTNET_gcConcurrent=0`, in a run where the file of lists took 6.5 ms to parse and 5.1 ms to bind:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 7.5 ms | 2,978 bytes |
| Bind | 6.7 ms | 1,954 bytes |
| Lower | 6.2 ms | 1,587 bytes |
| Flow analysis | 9.1 ms | 299 bytes |
| Emit | 18.7 ms | 765 bytes |

Each line of this file makes or walks a span, and most hold an array or a list in a hidden local, so binding allocates more per line than the file of lists; it is less than the file of maps on every stage after parsing.

**Fifth part, second pull request, done (20 Dec 2026):** fixed arrays `T[N]` of any element type, nested ones included, in locals, parameters, results, fields of structs and objects, globals, elements of arrays and tuples; their literals, exact or by position; their zero value when they have no initial one; elements read and written by a constant or a variable index, with `+=`, `++` and `ref`; `length`; slices; `for` and `for ref` over them; a fixed array where a span is expected; span literals, `[]` included, with nothing allocated; and `params`. Each new diagnostic (TH2129 to TH2133) has a test that triggers it, and the programs of the part run on the VM with the check that no object is left alive.

Decided while building it (20 Dec 2026):

- **A fixed array is a value of N parts,** flattened like a tuple of N elements: in registers while nothing needs its address, copied part by part, and returned in registers. The size of its value is limited to 4,096 registers (TH2130), so that it fits in a frame. Its length is a constant `int` of at least 1 (TH2129), and its literal must have exactly N elements (TH2132); with positions, `[0: a, 3: b]`, the others are zero, if the element type has a zero value.
- **A constant index is a part,** checked while compiling (TH2131), with no instruction. A variable index, a slice, `for`, `for ref` and a span reach the elements through a view of their memory (`ViewPtr`, which checks the index): a local whose elements are reached that way lives in the memory area of the frame, like a local passed by `ref`. A field of an object, an element of an array and a global are reached where they are, with the object or the array held for the block. A parameter is copied to the memory area once, when the function starts.
- **The `this` of a method that changes it** is stored in the memory area when the method starts, when a view reaches its fixed arrays, and read back into its registers when it returns. A struct with references does not do this yet (TH2001), since its counts would have to move with it.
- **A fixed array of a `let` or a parameter seen as a span** is a copy in the memory area for the block, since a span can be written through and the value cannot change. Read-only spans will let these read the value where it is.
- **Span literals and `params`.** `[a, b, c]` where a span is expected is a fixed array in the memory area of the frame, for the block: no allocation, where the first pull request made a list. The values that `params` receives are the same. A call with no values passes a span of no elements; a single value that is already a span is passed as it is. In overload resolution, a function that does not spread values into `params` is better than one that does, with the same fit. A literal too large for a frame, or one with spreads, is still made as a list.
- **A fixed array in an item of a list or a value of a map** is reached through the collection, held for the block, with its array read when the view is made. `l[i].a[j] = v` and `l[i].a[j] op= v`, when `v` runs code, run the list, the indexes and `v` in that order, and only then make the view, since `v` may make the list grow and replace its array. A view made before the list grows, such as that of a `for ref` whose body adds to the list, stays on the old array, as a span of a list does.
- **`s[i] op= v`** checks the address of the element once: the read and the write of a compound assignment to an element of a span share the pointer of one `ViewPtr`. This helps spans as well, and changes no program of earlier parts.
- **Not built yet** gives TH2001: `stack struct`, which came with the third pull request, and views of the fixed arrays of `this` in a method that changes a struct with references. `T?[N]` does not parse yet, as `T?[]` does not.

**Measured (20 Dec 2026)**, CoreCLR 10, `--compiled`, three runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `fixed` (100,000 turns that add to one of eight counters in a struct with `int[8]`, by a method that takes the slot, and sum three values with a `params` function) | 1.02 to 1.11 | 1.91 to 2.08 | 31.1 to 31.5 |

The compiled program is close to its bytecode version, which is what the compiler could write with the same calling convention. Most of the cost is that convention: the method that changes the inventory receives its eight counters in registers, stores them in memory to index them, and loads them back to return them, sixteen instructions for one addition. C# passes `this` by reference. Passing large structs by reference to methods that change them is for the optimizer of phase 14 to measure.

Compile cost. On every file of earlier parts, spans included, the output is byte for byte the same as before this pull request. On a generated file of fixed arrays (`--stages fixed`: 10,013 lines, 279 KiB, fixed array locals with literals and a variable index, a nested fixed array, `for ref` and `for` over them, a struct with an `int[8]` and its methods, and calls with span literals and `params`), with `DOTNET_gcConcurrent=0`, in a run where the file of lists took 6.8 ms to parse and 7.6 ms to bind:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 7.7 ms | 2,554 bytes |
| Bind | 6.3 ms | 1,629 bytes |
| Lower | 4.5 ms | 813 bytes |
| Flow analysis | 4.7 ms | 213 bytes |
| Emit | 9.9 ms | 650 bytes |

Fixed arrays are values with nothing to hold or count, so every stage after parsing allocates less per line than the file of lists.

**Fifth part, third pull request, done (20 Dec 2026):** `stack struct` and `readonly stack struct`, with fields of spans, of other stack structs and of any type a struct can hold; their constructors, methods that read them and methods that change them; and the checks that keep the spans they hold from outliving their memory. The programs of the part run on the VM with the check that no object is left alive, and the diagnostics it reuses (TH2125 to TH2127) have tests for stack structs.

Decided while building it (20 Dec 2026):

- **A stack struct is a struct** flattened in registers, one per field, with each of its spans two adjacent registers, as the instructions of views need, also inside other stack structs. It follows every rule of a struct and every rule of a span: it can be a local, a parameter or a result, and nothing else (TH2125); it has no zero value while it holds a span, since a span has none.
- **Its scope is the shortest of its spans.** A stack struct made of parts lives as long as the shortest of its stack-only parts, and one with none lives for any time. A field of one has its scope. A call that returns one, or a span, takes the shortest scope of its stack-only arguments and of its receiver, so `w.rest()` lives as long as `w`.
- **Assigning to a field checks the whole variable.** A span or a stack struct assigned to a field of a stack struct, at any depth, must live as long as the variable the field is part of (TH2126). A parameter, `this` of a method and of a constructor included, takes only values that live longer than the call: a method or a constructor cannot store in `this` a span of its own locals.
- **A method that changes a stack struct** may store its stack-only arguments in it, so they must live as long as the variable that holds the receiver (TH2126).
- **The returned value of a function** must come from its stack-only parameters (TH2127), as for spans.
- **In memory** a span field is 16 bytes, the pointer and the length. Nothing stores a stack struct in memory yet; the type table describes it so that the layout is known when debugging data and `ref` parameters need it.
- **Not built yet** gives TH2001: `ref` fields, which only the core library's `Span` needs, and the core library is not written in Thrud yet; `ref`, `in` and `out` stack struct parameters; and initial values of fields of a stack-only type. A stack struct that implements an interface is an error (TH2084, since phase 8), and so is one used as a generic argument; lambdas and `wait` refuse them once those exist.

**Measured (20 Dec 2026)**, CoreCLR 10, `--compiled`, five runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `stackstructs` (a reader over an `int[]` of 100,000 elements, a stack struct with a `Span<int>` and a position, advanced by a method that changes it) | 1.19 to 1.29 | 2.04 to 2.32 | 21.0 to 22.5 |

The hand-written version is what the compiler could write if a method that changes a struct returned only its `var` fields. The compiled one returns all of `this`, the span that cannot change included: four results where two do, and three more `Mov` for each call. Returning only the fields that a method can change (not the `let` fields, which only a constructor sets) changes the calling convention of every method that changes a struct, and so the output of every file with one. It is measured here and left for its own pull request or the optimizer of phase 14, along with passing large structs by reference.

Compile cost. On every file of earlier parts, fixed arrays included, the output is byte for byte the same as before this pull request. On a generated file of stack structs (`--stages stackstructs`: 10,001 lines, 256 KiB, a reader over a span with methods that read and change it, a stack struct of two of them, readers made from a list literal and from a slice, passed to a function, copied, and changed through a field), with `DOTNET_gcConcurrent=0`, in a run where the file of lists took 6.7 ms to parse and 8.2 ms to bind:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 5.8 ms | 2,427 bytes |
| Bind | 6.1 ms | 1,527 bytes |
| Lower | 3.4 ms | 726 bytes |
| Flow analysis | 5.2 ms | 180 bytes |
| Emit | 9.0 ms | 511 bytes |

Stack structs are values with nothing to hold or count, so every stage allocates less per line than the file of fixed arrays.

Phase 5 is done with this pull request, except `ref` fields, which come with the first type of the core library written in Thrud that needs one, and what each part above leaves for later phases.

### Prototype host

Step 4 of the [roadmap](architecture.md#roadmap) comes after phase 5, with the minimum of phase 13 brought forward.

**Decided (20 Dec 2026):** it is built in two pull requests. The first gives the compiler what a script needs to call the host: host modules, imports of their names, and `extern fn`. The second is the prototype program, which moves thousands of host objects one call at a time and in batches, on CoreCLR and NativeAOT, compared with C# and Lua, and measures the cost of crossing. In the prototype a host object is an `int` index into the host's arrays: `extern class` and its handles are phase 13.

**First pull request, done (20 Dec 2026):** host modules, `import m.{a, b as c}` of their names, and `extern fn` with parameters and results of numbers, enums, structs of values, spans of values and places by `ref`, `in` and `out`, each call a `CallHost`. Each new diagnostic (TH2134 to TH2139) has a test that triggers it, and the scripts run against host functions written in C# that check what they receive.

Decided while building it (20 Dec 2026):

- **A host module is source the host gives to the compiler,** apart from the scripts: `Compilation.Create(scripts, hostModules)`. It is bound first, with its own diagnostics, and emits no file, since the host implements it. It is the text of a `.d.thrud` file; generating those files from the host's C# code and checking them against what the host registers come with phase 13 and the bindings generator.
- **What a host module can hold** for now: `extern fn`, structs and enums of values, and constants. Thrud code in it (functions with bodies, methods, constructors and properties), globals and classes give TH2001: running a host module's own code needed linking between modules, and came with the ninth pull request of [phase 11](#phase-11-modules). `extern` outside a host module is an error (TH2134), and so is an `extern fn` with a body (TH2135).
- **An `extern fn` is public**, as language.md says for the `extern` declarations of host modules. Its call writes the arguments in the window as any call does and is `CallHost` with the index of an import of the module file, made once per function with the module, the name and the signature in registers; the VM resolves it to the function the host registered when the module loads, and a missing one fails the load. The host can call back into the script, so for counting an `extern fn` counts as a function that writes references: nothing that the caller borrows stays borrowed across it.
- **Values only for now.** Strings, arrays, lists and objects as parameters or results of an `extern fn` give TH2001, since the host would have to follow the counting conventions of the VM; they come with `extern class`. So do spans returned by the host, which need the scope of host memory, and overloads of an `extern fn`, which the host registers by module and name.
- **Imports.** `import game.api.{count, Vec2 as V}` makes those names of a host module visible in the script, with an alias if given; a name the module does not have, or does not make public, is an error (TH2137), and so is a name imported twice (TH2138). A module that does not exist gives TH2136. Imports between scripts, imports of a whole module for qualified names (`api.count`) and `public import` came with [phase 11](#phase-11-modules). A declaration of the script with the name of an import is TH2004. A struct of a host module is the same type in every script that imports it, and each script's module file describes its layout, as for its own types.
- **Batched entry needs nothing new.** A script function with a `Span<T>` parameter takes the host's memory: the host passes a pointer and a length, and the script reads and writes the elements in place. The host keeps the memory where it is during the call.

Compile cost. On every file of earlier parts the output is byte for byte the same as before this pull request.

**Second pull request, done (20 Dec 2026):** the prototype program, `benchmarks/Thrud.HostPrototype`: 10,000 host bodies moved by C#, by a Thrud script compiled by the host against a host module, crossing in three ways, and by Lua 5.4 in two, on CoreCLR and NativeAOT. Its results are in [benchmarks.md](benchmarks.md#prototype-host). It needed no change to the compiler or the VM: the first pull request was enough for a script to move host objects one by one and in batches, and every Thrud version leaves the same bodies as C#, bit for bit.

**Measured (20 Dec 2026):** what the prototype says for the design.

- **Batched entry stays the way to cross**, as [architecture.md](architecture.md) planned: the batched script is twice as fast as Lua with no crossing at all, and its cost is the interpreter's, not the boundary's.
- **A call to the host is cheap, about 8 ns** with six values in or out, a quarter of a Lua C function's. No change is needed in `CallHost` or in how an `extern fn` passes values in registers.
- **A call from the host into the script is the expensive crossing, about 23 ns.** So the bindings generator of phase 13 makes entry points that take spans of host objects, as `update(bodies: Span<Body>, dt)` does here, and the docs of the bindings warn against calling a script once per object. A cheaper `Invoke`, which skips per entry what only the first entry of a frame needs, goes to phase 14, to be done when a measurement justifies it.
- **NativeAOT costs Thrud nothing**: the same speed as CoreCLR within 3 to 6 %. The core needs no change for it.
- **Compiling at load time** on CoreCLR has a first cost of 115 to 160 ms, the JIT compiling the compiler; on NativeAOT it is 1.5 ms. That is a cost of the host's runtime, outside the compiler's own budget.

Compile cost, measured with `--stages host` on a generated file of 10,001 lines whose functions call a host module (structs in and out, enums, defaults, `out`, span literals, imported constants), CoreCLR, two runs: Parse 10.6 to 10.8 ms, Bind 9.2 to 10.0 ms, Lower 3.8 to 3.9 ms, Flow 5.1 to 5.3 ms, Emit 8.2 to 8.5 ms, with 1,362 bytes per line in Bind, against 1,449 in the file of lists. The host module is bound once outside the measure, as a host does; looking up imported names costs nothing visible. On every file of earlier parts the output is byte for byte the same as before this pull request.

### Phase 6: functions as values

**Decided (20 Dec 2026):** the phase is built in three pull requests. The first gives function types, functions named as values (those of the module and `extern fn`), calls of a function value, nullable function values, `==`, and function values in every place a value can be. The second adds lambdas, closures, bound methods and `Array(n, i => …)`. The third adds `fn this` callers and events with `+=` and `-=`.

**First pull request, done (20 Dec 2026):** function types `fn(int, ref T) -> R`, with names in them allowed and ignored and `in`, `ref` and `out` part of the type; a function of the module or an `extern fn` named without a call, the expected type choosing among overloads (TH2140 when there is none or it fits none or several); conversions between function types; `(fn(…) -> R)?` with `null`, narrowing, `if let`, `let … else`, `??` and `!`; `==` and `!=`; and calls of a function value read from a local, a parameter, a field, a property, a global, an element of an array, list or map, a tuple, a call's result or `x!`. The programs run on the VM with the check that no object is left alive, host functions included.

Decided while building it (20 Dec 2026):

- **A function value is two registers**, as [vm.md](vm.md) gives it: the descriptor, from `LoadFunc` or `LoadHostFunc`, and the environment, a counted reference that is null for a plain function. In memory it is 16 bytes, the function first. A nullable one has no flag: the same two registers, null when the function is zero. So naming a plain function allocates nothing, and storing it is two stores.
- **A function type is interned per module** by its parameters, how each is passed, and its result. Each type has an invoker, a function symbol with its signature, so a call of a value binds its arguments with the same code as any call and is a call whose receiver is the value.
- **A call of a value is `CallFunc`** with the value in two adjacent registers outside the window. The environment's register is owned and lives apart from the descriptor's, so the call borrows a copy of both: a local or a parameter is used where it is unless an argument may assign it; a value in memory has its function loaded straight into the pair and its environment counted first, since the function called may change the place it came from. For counting, a call of a value writes references, as a call of the host does: nothing the caller borrows stays borrowed across it.
- **Conversions of function types change nothing in the registers**, so they run no code: a parameter may accept a class's parent or an interface, a result may give a subclass, a non-nullable reference or a function type that converts in turn. A conversion that changes the representation, such as `int` to `i64`, does not make one function type fit another, since it would need a function in between.
- **`==` compares the function and the environment**, two comparisons; against `null`, the function only.
- **A method wins over a field.** `x.f(…)` calls the method `f` if the type has one; otherwise a field or a property of function type is read and its value called.
- **Not built yet** gives TH2001: methods and static methods as values (bound methods are the second pull request), functions with a `params` parameter as values, named arguments in a call of a value, and coroutine function types, which come with phase 10. Function types in the signature of an `extern fn` are refused as any type with references is: the host would have to count environments.
- **Reference counting now runs for globals of value types that hold references**, such as a global function value, and not only for globals of reference types. No program of earlier parts has one, so their output is unchanged.

**Measured (20 Dec 2026)**, CoreCLR 10, `--compiled`, four runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `funcs` (an array of four function values, one called per iteration, 1,000,000 times) | 1.02 to 1.07 | 1.56 to 1.67 | 4.4 to 4.5 |

A function value against `null` is one `JmpIfNull` or `JmpIfNotNull` on its function. The hand-written version borrows the environment of the element it calls, since it knows that nothing changes the array; the compiled one counts it, which for a null environment costs a test, and copies it into the pair. C# calls delegates from an array. A plain function value allocates nothing: a test runs a loop of calls and assignments of function values and checks that the managed heap and the script's heap are unchanged, and that the function has no instruction that allocates.

Compile cost. On every file of earlier parts the output is byte for byte the same as before this pull request. On a generated file of function values (`--stages functions`: 10,002 lines, 264 KiB, function values in locals, parameters, class fields with initial values, nullable fields with `if let`, struct fields in an array literal walked with `for`, compared and called), CoreCLR, in a run where the file of classes took 6.2 ms to parse and 4.5 ms to bind:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 9.0 ms | 2,562 bytes |
| Bind | 9.3 ms | 1,525 bytes |
| Lower | 5.7 ms | 814 bytes |
| Flow analysis | 8.6 ms | 318 bytes |
| Emit | 15.7 ms | 629 bytes |

Its lines are denser than those of the file of classes, with a call or a function value in almost every one, which is why each stage takes longer per line. The binder keeps the type of a function as a value on the function, with the module it was made in, so a function named many times interns its type once.

**Second pull request, done (20 Dec 2026):** lambdas with an expression, a statement or a block as body; captures of `let` variables, parameters and `this` by copy, and of `var` variables by sharing; nested lambdas, which capture through the lambdas around them; `[weak x]` and `[weak this]`; a method with its object (`unit.damage`, `shape.area` through an interface, a method named alone inside its class) and static functions (`Unit.make`) as values, the expected type choosing among overloads; and `Array(n, i => …)`. The programs run on the VM with the check that no object is left alive, environments included.

Decided while building it (20 Dec 2026):

- **A lambda is a function of the module**, with its own body bound by a binder whose names fall back on those of the code around it. A local or parameter found that way is captured where it is used; `this` in a lambda is the `this` of the code around, captured too. Its name in the file is `{function}.<lambda N>`.
- **A shared `var` is chosen by name, before it is declared.** When the file has a lambda, each body is searched once for the names used inside its lambdas; a `var` with one of those names lives in an object of one field, `<var T>`, made where it is declared, so each run of a loop body gets its own. The search may choose a `var` that no lambda captures, which costs that object and nothing else. A shared `var` is read and written through its object everywhere, so it is not narrowed: stricter than narrowing a `var` that a lambda can change, and simpler to explain. One declared without a value starts at zero, so the check that a variable is assigned before it is read does not cover it; a type without a zero value needs a value there (TH2001 otherwise).
- **The environment** is null when the lambda captures nothing, so the value is a plain function's. When it captures a single strong reference, `this` of a class, an object or one shared `var`, the environment is that reference and nothing is allocated. Otherwise it is an object with a field per capture. Those classes are shared by the types of their fields: a module with a thousand lambdas that keep an `int` has one class for them.
- **Inside the lambda** the environment is read once, with `LdEnv`, into a local that borrows it from the call, and each captured value is a field of it or the local itself.
- **A captured value is the value as it reads where the lambda is made**, so a `let` that was narrowed there is not null inside. A `[weak x]` capture is a weak field, nullable inside; a member named alone after `[weak this]` is an error (TH2079), since it reads `this` without checking it.
- **A method with its object calls a function made once per method**, whose environment is the object. Taking a class or interface method as a value allocates nothing, and calling it is one call more than calling the method. A `readonly` struct method keeps a copy of the struct in an environment object; one that can change the struct cannot be taken (TH2143), nor can a method with `ref`, `in` or `out` parameters yet (TH2001).
- **The types of a lambda's parameters** come from the expected function type, from what is written, or for `Array(n, …)` from the index, `int`. Among overloads, a lambda argument takes the function type that every candidate has at its position. Without any, TH2142. The result is the expected type's, else deduced from the expression or from the first `return` of a block, which later ones must convert to.
- **`Array(n, f)` is a loop of `a[i] = f(i)`.** When `f` is a function with no environment, such as a lambda that captures nothing, the loop calls it directly with `Call`; otherwise it holds the value once and calls it with `CallFunc`.
- **Errors:** TH2141 when a lambda has more or fewer parameters than the type expected; TH2143 for capturing `ref`, `in`, `out`, a span, a `for ref` variable or the `this` of a struct in a method that can change it; TH2144 for assigning a captured `let`; and the warning TH9006 when a lambda that keeps `this` strongly is stored in a field of `this`. Coroutine lambdas give TH2001 until phase 10.

**Measured (20 Dec 2026)**, CoreCLR 10, `--compiled`, four runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `closures` (an array of four closures, three that keep a number and one that changes a shared `var`, one called per iteration, 1,000,000 times) | 1.26 to 1.35 | 1.03 to 1.29 | 5.9 to 6.3 |

The gap to the hand-written version is the environment of the element called: the compiled code counts it, an increment and a release per call now that the environment is not null, since the function called could change the array; the hand-written one borrows it, knowing that nothing does. Reading what was captured is one `LdEnv` and a field load, as in the hand-written version. A test checks that a lambda that captures nothing, a method with its object and a lambda that captures only `this` leave no object alive while kept in globals, and that one that keeps an `int` leaves exactly one.

Compile cost. On every file of earlier parts the output is byte for byte the same as before this pull request. On a generated file of lambdas (`--stages lambdas`: 10,009 lines, 269 KiB; in each function of about ten lines, a lambda that changes a shared `var`, a method with its object, `Array(n, i => …)`, a nested lambda that captures through another, a lambda without captures, a closure returned by a function and one returned by a method), CoreCLR, five runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 7.5 to 19 ms | 2,561 bytes |
| Bind | 11 to 57 ms | 2,303 bytes |
| Lower | 6.7 to 8.2 ms | 1,021 bytes |
| Flow analysis | 6.7 to 9.5 ms | 422 bytes |
| Emit | 19 to 23 ms | 1,519 bytes |

Each lambda is a function, so a file with five of them in every ten lines has six times the functions of an ordinary one, and binding and emitting cost what that many functions cost. Binding takes about 11 ms when no full collection falls in it and 40 to 57 ms when one does; the file is large enough that the trees of earlier runs are still alive. Two choices keep it down: the search for captured names walks the slots of each node without an enumerator and is made once per body, the lambdas inside inheriting it; and the classes of environments are shared, which also keeps the module's table of types small.

**Third pull request, done (20 Dec 2026):** callers, `fn this`, in structs, classes and interfaces, called on any expression of their type (`curve(0.5)`, `box.curve(0.5)`, `curves[i](0.5)`, `this(t)` inside the type), overloaded, and through an interface with `CallIface`; and events in classes, interfaces and the module, and static ones in structs and classes, with `+=`, `-=` and raises from the declaring type. The programs run on the VM with the check that no object is left alive, arrays of subscribers included.

Decided while building it (20 Dec 2026):

- **A caller is a method named `this`**, so it is declared, checked, overloaded, made virtual and implemented for an interface as any method is. A call of a value whose type has callers binds against them with the value as receiver; a nullable one is TH2079, as a nullable function value is. `static fn this` is TH2035. A caller is no function value: a value of its type does not convert to a function type.
- **The subscribers of an event are an array of function values, null without any.** `+=` and `-=` never change an array: they make a new one, one longer with the subscriber at the end, or one shorter without the last subscriber equal to the one given, and store it; the last one to leave stores null. So an event without subscribers costs one reference and no allocation, and a raise reads the array once and walks it: subscribers who join or leave during a raise count from the next one, with no copy and no check in the loop. Subscribing allocates, as it does in C#; raising, which happens far more often, does not.
- **The storage is a hidden field** of the object for an instance event, and a hidden global for a static event or one of the module. The two changes are functions of the event, `<add e>` and `<remove e>`, methods of its type or static functions; an interface event is those two methods, abstract, which the event of the same name in a class implements. So `+=` through an interface is a `CallIface`.
- **A raise is code at the place it is written**: its arguments are evaluated first, even without subscribers, then `let s = storage; if s != null { for i in 0..s.length { s[i](args) } }`. The local keeps the array alive while it runs, and since no one writes an array of subscribers, each call borrows the environment of its element instead of counting it.
- **Only the declaring type raises**, in its methods and the lambdas inside them, not its subclasses (TH2147); an event of the module is raised by its module. An instance event in a struct is TH2145, since a copy of the struct would copy its subscribers. The parameters of an event cannot be `ref`, `in` or `out` or have defaults (TH2146). A subscriber must have exactly the event's function type, without a result.
- **Subscribing to an event of `this` a closure that keeps `this` strongly** is the warning TH9006, as storing it in a field is.
- **Not built yet** gives TH2001: events of host modules, which come with phase 13. Events as values came with coroutines, in phase 10.

**Measured (20 Dec 2026)**, CoreCLR 10, `--compiled`, seven runs with Unity open on the machine:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `subscribers` (an event of a class with four subscribers that change a shared `var`, raised 250,000 times by a method of the class) | 0.68 to 1.27, median 0.97 | 1.30 to 1.95, median 1.79 | 3.7 to 6.1, median 4.0 |

The compiled raise is the hand-written loop: the array read once, its length, and per subscriber `ElemPtr`, the function, the environment borrowed with `LdIndRefB`, and `CallFunc`. Counting the environment instead, as a call of an element of an ordinary array must, made it 1.34 times the hand-written version. A test checks that raising events without subscribers, of an object and of the module, leaves no new object alive.

Compile cost. On every file of earlier parts the output is byte for byte the same as before this pull request. On a generated file of callers and events (`--stages events`: 10,008 lines, 226 KiB; per function of about twenty lines, a class with an event, a caller and a method that raises it, and a function that subscribes a lambda kept in a local and one written in place, subscribes a function to an event of the module, raises both in a loop, leaves, and calls two callers), CoreCLR, four runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 9.2 to 9.7 ms | 1,994 bytes |
| Bind | 7.7 to 13 ms | 1,939 bytes |
| Lower | 4.8 to 6.2 ms | 1,055 bytes |
| Flow analysis | 8.3 to 10 ms | 488 bytes |
| Emit | 18 to 20 ms | 1,385 bytes |

Each event adds two functions and a field to its type, and each lambda is a function, which is what binding and emitting cost here. Whether `x.e += f` is a subscription is decided from the names of the module's events before the receiver is bound, so a receiver that is no event's is bound once, and a file without events pays nothing for them.

### Phase 7: errors and cleanup

**Decided (21 Dec 2026):** the phase is built in three pull requests. The first gives exceptions: the standard exception classes, classes of the script that derive from them, `throw` as a statement and an expression, `throw` alone, `try` with `catch`, filters and `finally`, and `try?`. The second adds `defer`, `using` and `Closeable`. The third adds `checked`, with the opcodes it needs in the VM. The VM already has `Throw`, `Rethrow`, the table of handlers and the unwinder ([vm.md](vm.md#errors-and-exceptions)), so the first two pull requests change the compiler only, except for the three standard exceptions the VM lacks.

**First pull request, done (21 Dec 2026):** the standard exception classes, classes of the script that derive from them with `super(message)`, `throw` as a statement and inside an expression (`x ?? throw e`, `c ? a : throw e`), `throw` alone in a `catch`, `try` with `catch` clauses by class and with `if` conditions, `finally`, and `try?`. Exceptions of the script, of the VM (`/` by zero, an index out of range, `x!`, `as!`) and of the host are caught the same way. The programs run on the VM with the check that no object is left alive, the exceptions included, and an uncaught exception reaches the host with its trace.

Decided while building it (21 Dec 2026):

- **The standard classes are the VM's `std` types**, which every module imports by name when it uses one; they are not declared in the module. `ArgumentException`, `FormatException` and `CancelledException` are added to the VM's standard types, under `Exception`. Each class but `HostException` has a constructor `(message: string, inner: Exception? = null)`, which the module that calls it emits as an ordinary function, `<std X>.constructor`: a module emits only those it calls. `HostException` is sealed and has no constructor, since only the VM makes it. `trace` as text gives TH2001 until the library of strings: the VM keeps the trace as function and instruction pairs, and turns them into text only when asked.
- **A `try` is regions of code with handlers**, and nothing runs on entering or leaving one. The clauses without a condition, up to the first with one, are entries of the function's table of handlers with their classes, so the VM chooses among them. From the first clause with a condition on, one entry catches what those clauses can (any, or the class of a single clause), and code tests each one's class with `IsType` and its condition, then throws the exception again with `Rethrow`, which keeps its trace. So a filtered clause costs nothing until an exception reaches it, and an exception that no clause takes goes on as if the try were not there.
- **A `finally` is a copy of its code at each way out**: after the body and the catches, before each `return`, `break` and `continue` that leaves it, and in a handler that catches anything, runs it and rethrows. Around each copy the regions inside the try are closed and opened again after the jump, so an exception in the copy goes to the handlers outside the try, as it would from the finally itself. A `return` evaluates its value before the finally runs. The loops inside a copy get labels of their own. Only the copy in the handler is checked for unreachable code, so a `try` whose body always returns is no warning.
- **`try? e`** is `t = e` inside a region whose handler catches anything and sets `t` to null. Its operand must have a value (TH2034).
- **A `throw` takes the reference from its register**, as `Throw` does: a new object or the result of a call is thrown as it is, and a variable or a field is copied into a register of its own first, since a handler in the same function may still read it.
- **The exception of a handler arrives in an owned register**, which releases what it held. The allocator adds an edge from every block of a region to each of its handlers, so a value read in a handler lives through the whole region, and the register of the exception is not shared with a value alive when the exception is thrown. Flow analysis gives a handler what was surely assigned where its region opened, and what may have been anywhere in it.
- **Errors**: a clause after one without a condition that catches its class or a parent is TH2148; `throw` alone outside a `catch` is TH2149; `return`, `break` or `continue` that would leave a `finally` is TH2150; throwing or catching something that is not an exception is TH2008.

**Measured (21 Dec 2026)**, CoreCLR 10, `--compiled`, three runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `exceptions` (a call inside a try 100,000 times, which throws a class of the script once in a hundred, caught by class one frame up) | 1.05 to 1.12, median 1.05 | 5.40 to 6.26, median 6.12 | 0.7 to 0.8, median 0.8 |

The protected code is the same as without the try, plus one jump over the handler at the end of the body; a throw costs the object, its trace and a search of the table per frame left. C# is slower here because a .NET exception costs about 1.5 µs each in this program, most of the time it takes. The compiled version calls the constructor of `GameError`, which calls that of `Exception`; the hand-written one stores the fields in place.

Compile cost. On every file of earlier parts the output is byte for byte the same as before this pull request. On a generated file of exceptions (`--stages exceptions`: 10,021 lines, 171 KiB; per function of about thirty lines, a class of exception with a constructor, a check that throws it, and a function with a loop around a try with a filtered clause, a catch-all and a finally that a `break` leaves through, a `try?`, and a `return` through a finally), CoreCLR, three runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 4.2 to 4.8 ms | 1,281 bytes |
| Bind | 3.1 to 4.9 ms | 785 bytes |
| Lower | 1.5 to 2.1 ms | 417 bytes |
| Flow analysis | 3.9 to 5.2 ms | 436 bytes |
| Emit | 6.5 to 9.0 ms | 583 bytes |

The register allocator shares one list of handlers among the blocks that are in the same regions, which took its allocation from 112 to 35 bytes per line; a file without `try` pays nothing for them.

**Second pull request, done (21 Dec 2026):** `defer`, `using` with a name or `_`, and `Closeable`. Several run in reverse order, on every way out of their block: its end, `return`, `break`, `continue` and an exception. The programs run on the VM with the check that no object is left alive.

Decided while building it (21 Dec 2026):

- **`defer` and `using` are a `try` with a `finally` around the rest of their block**, made by the binder: the statements after them become the body, in a scope of their own, so the cleanup sees only what was declared before it. So they cost what a `finally` costs, and the ones after them are inside, which gives the reverse order. `using x = e` is `let x = e`, then that try, whose finally calls `x.close()`; with a nullable `x` the call is skipped when it is null. `using` with a nullable struct gives TH2001 until structs implement interfaces.
- **The call of `close()` goes through the type of the value**, not through `Closeable`, so a class whose type is known is called directly and an interface is called through its table.
- **`Closeable` is declared when a module names it**, from the declaration of the library, `interface Closeable { fn close() }`; the modules of a compilation share it ([phase 11](#phase-11-modules)). A module whose text does not contain the word pays nothing. An interface of the module's own with that name is not the library's: `using` on it gives TH2151, like a type that does not implement it.
- **A try whose body cannot throw has no region and no handler**: its finally is only the copies at each way out. Lowering checks the code of the body once it is lowered: jumps, labels, and reads, writes and arithmetic of numbers, bools and chars in locals cannot throw, and anything else, a call or a field included, may. Integer `/` and `%` may, and so may a conversion to `char`. The limits that stop a script (budget, stack, memory) cannot be caught, so they do not count. What the cleanup itself does does not matter.
- **Code that cannot be reached is not emitted.** Flow analysis, which finds it already, gives the emitter the function without the statements of unreachable blocks, keeping the marks of regions and the labels where handlers start. This removes the copy of a cleanup after a body that always returns, and the `Panic` at the end of a function that seemed to fall through it. It also changes files of earlier parts: those of `match`, spans, stack structs and exceptions now emit fewer instructions or smaller frames, with the same results.
- **Errors**: `return`, `break` or `continue` that would leave a deferred block is TH2150, as for `finally`; `using` on a value whose type does not implement `Closeable` is TH2151.

**Measured (21 Dec 2026)**, CoreCLR 10, `--compiled`, three runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `cleanup` (a function 100,000 times that takes a resource with `using`, changes a field with `defer` and returns; Lua 5.4 with two `<close>` variables, C# with `using` and `try`/`finally`) | 0.95 to 1.16, median 1.07 | 2.08 to 2.49, median 2.49 | 7.6 to 7.7, median 7.6 |

The compiled code is the hand-written code with the deferred field change in place of a call: both cleanups are copied before the `return`, and the handlers cost nothing when nothing is thrown. C# is faster because its JIT inlines `Take` and `Dispose`. LuaJIT has no `<close>`, so its version calls the cleanup at the end (`benchmarks/Thrud.Benchmarks/Vm/LuaJitPrograms.cs`).

Compile cost. On a generated file of cleanup (`--stages cleanup`: 10,001 lines, 196 KiB; per function of about twenty lines, a closeable class and a function with a `using`, a `defer` that calls, and a loop whose body defers code that cannot throw and leaves through `continue`, with two `return`s), CoreCLR, two runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 5.9 to 6.1 ms | 1,511 bytes |
| Bind | 5.3 to 5.4 ms | 1,007 bytes |
| Lower | 3.1 to 3.3 ms | 606 to 638 bytes |
| Flow analysis | 6.5 to 6.7 ms | 793 bytes |
| Emit | 29 to 33 ms | 802 bytes |

The emitter's own work on this file is about 8 ms (4 ms choosing instructions, 4 ms allocating registers and writing them, measured inside the stage); the rest of the time is collections of gen2, which the 528 KB module starts when it is written. Copying the cleanups at each way out is what makes the module large: here each function has five copies. The same file without `using`, or without the outer `defer`, emits in 7 to 8 ms.

**Third pull request, done (21 Dec 2026):** `checked(…)` and `checked { … }`, with 28 opcodes in the VM. It closes the phase.

Decided while building it (21 Dec 2026):

- **`checked` is a state of the binder, not a node.** While it binds what is written inside, each `+`, `-`, `*`, negation, `++` and `--` of integers, and each conversion to an integer that may not fit, is marked as checked; the later stages see only the mark. The binder of a lambda starts with the state of the code around it. Conversions that always fit and constants that fold are not marked, so they cost nothing.
- **The opcodes** are in [opcodes.md](opcodes.md#checked-arithmetic-and-conversions): add, subtract and multiply for `i32`, `u32`, `i64` and `u64`; adding a constant, which `++` and `--` use; range checks of the small integers, whose operations are done in 32 bits; and conversions. A conversion is one to three of them. A checked negation is `0 - x`. There is no checked multiplication by a constant: the constant is loaded first.
- **A destination is written only by the last instruction**, so `x = checked(u8(big))` inside a `try` leaves `x` as it was when it throws.
- **An assignment that throws leaves its variable as it was**, also with a value of several registers, such as a tuple or a nullable number. They are written one by one, so inside a region a value that may throw after the first is built apart and then copied; when only one part is computed, as in a number made nullable, the constant parts are written after it and there is no copy. The review of this part found that `t = (5, f())` did not do so.
- **Constants** follow the same rules: an operation that does not fit is left to run and throw, and where a constant is required it is TH4004, which until now was only for division.
- **A `try` keeps its handler** when its body has checked operations, since they can throw.

**Measured (21 Dec 2026)**, CoreCLR 10, `--compiled`, three runs:

| Program | Compiled ÷ hand-written bytecode | Lua ÷ compiled | Compiled ÷ C# |
|---|---|---|---|
| `checked` (a loop of 1,000,000 turns with a conversion to `u8`, a product, a sum and a sum of 64 bits, all checked; Lua compares with the limits, C# with its `checked`) | 1.11 | 3.60 to 3.75, median 3.68 | 2.1 |

The opcodes earn their place: the same loop written without them, computing in `i64` and comparing with the limits, took 12.6 to 18.9 ms, against 6.2 to 9.8 ms with `checked`. The loop without any check took 5.8 to 8.8 ms, so the cost of checking is smaller than what the time of the same code changes from one process to another.

The interpreter's method grows from 11,732 to 13,010 bytes. The other programs of `--quick`, two runs of each version, did not get slower: the largest ratio to the time before is 1.06, within what the runs of one version differ.

Compile cost. The output of the generated files of earlier parts is byte for byte the same as before this pull request, except the one of exceptions, where `try?` writes the same instructions in another order. On a generated file of checked arithmetic (`--stages checked`: 10,003 lines, 229 KiB; per function of about sixteen lines, a checked block with a loop of compound assignments, `++` and conversions between sizes, and a checked expression inside a `try`), CoreCLR, two runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 3.8 to 3.9 ms | 1,605 bytes |
| Bind | 1.9 to 2.0 ms | 561 bytes |
| Lower | 0.7 ms | 350 bytes |
| Flow analysis | 1.6 ms | 191 bytes |
| Emit | 3.6 to 3.7 ms | 339 bytes |

### Phase 8: generics

**Decided (22 Dec 2026):** the phase is built in four pull requests. The first gives generic functions: free functions, static functions and methods that are not virtual, with constraints, deduction, a copy for each value type and shared code for references. The second gives generic classes, structs, interfaces and enums, whose methods read their type arguments from the object. The third gives structs and enums that implement interfaces, with boxing and `readonly fn` in interfaces. The fourth gives variance.

**First pull request, done (22 Dec 2026):** `fn f<T>(…)` with `T: Interface`, `T: BaseClass`, `T: class`, `T: struct`, `T: enum` and `T: constructor()`, also in `where`; type arguments deduced or written; generic functions as values. The programs run on the VM and as IL with the same results.

Decided while building it (22 Dec 2026):

- **A definition is checked once, and each instance is bound again from the syntax.** The check gives `T` a type of its own that only has what its constraints say, so the errors of a generic function are reported where it is written, even if nothing calls it. An instance binds the same body with the actual types, so the later stages only see types they already knew. A definition writes nothing in the module.
- **References share one instance.** Every reference argument (class, interface, string, array, list) becomes the shared type of its parameter, a reference of which only the constraints are known. Values, tuples and function values keep their type. The instance for `int` is the same bytecode as the function written for `int`, which a test checks.
- **Type handles** are the hidden first parameters of shared code, one for each type parameter that the code tests with `is`, `as` or `as!`. The caller passes the class with `LoadType`, or the handle it received. Which parameters need one is found for the whole module, to the fixed point: a function that passes its `T` to one that needs it needs it too.
- **Some definitions get a copy for each class** instead: those that use `T()`, and those that would need a handle inside a lambda or a function value, which have nowhere to receive it. A function value of a function that needs handles also has its own copy.
- **The definition chooses the overloads.** What each call in the body chose is kept for the instances, so `g(x)` inside `f<T>` calls the same function whatever `T` is. The type of a local without a written one is kept too.
- **`==` on a `T`** means that of the actual type. In shared code it is the intrinsic `object.equals`: strings by their text, other objects by identity, or with their own `equals` since phase 9. With a class constraint it is identity, with no call, while no class that can be the argument has its own.
- **Deduction** goes over the arguments from left to right, and an argument that converts to the type already found, or the reverse, does not conflict. A number literal takes the type of the other arguments when it can: `1` with a `float` is a `float`, and an `int` with `2.5` gives `float`. A lambda whose parameter types are not known yet waits for the other arguments, and its result can give the types still missing. A literal such as `[1, 2]` for a `Span<T>` stays in the frame, as when the type is written. With overloads, a function that is not generic wins over a generic one that fits the same.
- **Errors:** an argument that does not meet a constraint is TH2152; a type that cannot be deduced, TH2153, or that gets two types, TH2154; the wrong number of type arguments, TH2155, or some for a function that is not generic, TH2156; types that grow without end, TH2157; a generic method that is virtual or of an interface, TH2158; a mistake in `where`, TH2160 and TH2161; `T()` without its constraint, TH2162. An error that only some types give, such as a map whose key has no fields, is TH2159 at the call that asks for them.
- **Not built yet** gives TH2001: `is` and `as` on a `T` that may be a value, which need boxing; `extern` generic functions; and constant parameters, which are phase 12. A `List`, `Map` or `Set` does not meet `T: class`.

Building it found an error of earlier phases: in `f(4) + g("abc").byteLength`, the call on the right overwrote the result of the one on the left, and the sum was wrong. It happened when the right side was a call inside `length`, `byteLength` or an index. An expression that the emitter does not know is now taken as one that may call.

**Measured (22 Dec 2026).** On every file of earlier parts the output is byte for byte the same as before this pull request. On the file of phase 2, binding allocates 480 bytes per line against 478, and takes 1.38 to 1.43 ms against 1.40 to 1.46 ms.

Compile cost. On a generated file of generics (`--stages generics`: 10,024 lines, 277 KiB; per group of about 23 lines, a generic function without constraints used with two number types and two classes, one with a constraint, a deduced result and a lambda, and a function that calls them), CoreCLR, with `DOTNET_gcConcurrent=0`, two runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 6.8 ms | 2,578 bytes |
| Bind | 18 to 19 ms | 3,198 to 3,206 bytes |
| Lower | 3.9 to 5.3 ms | 967 to 975 bytes |
| Flow analysis | 5.3 to 6.2 ms | 383 bytes |
| Emit | 14 to 22 ms | 1,111 bytes |

Binding is the largest stage here because it includes the check of each definition, with its lowering and flow analysis, and binds the body again for each instance. With the default background collector, collections of gen2 land in it, and it took 77 to 87 ms in two runs, made before the last improvements to the binder.

**Second pull request, done (22 Dec 2026):** generic classes, structs, interfaces and enums, with inheritance, virtual and abstract members, properties, indexers, events, static fields and constructors, lambdas and generic methods inside them; constraints with type arguments, such as `T: Comparable<T>`; and `T` as an argument of other generic types. The programs run on the VM and as IL with the same results.

Decided while building it (22 Dec 2026):

- **An instance is the same syntax declared again** with the actual types. `Pair<int, string>` is a type symbol of its own, made once for each list of arguments. Its members, bases, field types, vtable and automatic constructor are filled apart and only when something reads them, so a type that is only named costs little, and types that name each other need no order. A function of an instance is linked by its position to that of the definition.
- **The definition is a type with its own parameters as arguments**, and goes through every check as another type does. `Pool<T>` inside `Pool<T>` is the definition itself. It writes nothing in the module.
- **Classes have a descriptor for each instance and share the functions.** `Bag<Enemy>` and `Bag<Item>` are two types in the module, with their name, layout and type arguments, whose vtables point to the same functions. A function that makes an object with the parameters, such as `Node(value)` in `Stack<T>`, has one copy for each class, because the object must know its actual type.
- **Handles.** A method of a class reads them from the object with `LdTypeArg`. The arguments of the parents come first, so an inherited method finds its own at the same place in every child. The functions of structs and enums, and the static ones, take them as hidden parameters, like generic functions.
- **Only what is used is compiled.** A function of an instance joins the module when code calls it. The virtual methods of a class join when the program creates an object of it or of a child; a class of which none is created is written as abstract and without methods. Static fields join, with their initial values and the static constructor, when a function that can read them is used.
- **The name alone always deduces**, also inside the type. `Node<T>` is written when it is the type around. The error for a name without arguments where they cannot be deduced is TH2155.
- **An error that only some arguments give** is TH2159 where the type was first written with them. Errors of the definition are reported once.
- **Endless types** are found with the graph that already served functions, now with the types as nodes too: a type that needs itself with a larger argument, in a field, in a parent or in a body, is TH2157.
- **Not built yet** gives TH2001: variance; and what the first pull request left out. Generic types in host modules came with phase 11.

Building it found an error of earlier phases: `struct S { var x: S? }` and `struct S { var x: S[2] }` have no size, but only a field of type `S` was reported, and these overflowed the stack of the compiler. They are TH2041 now. The size of a fixed array is checked once every field has its type: before, `struct A { var x: B[2] }` with `B` declared further on made the compiler fail. An array that is too large (TH2130) has no parts in the layout of its type, so that an error cannot take the memory of a thousand million elements.

**Measured (22 Dec 2026).** On the 23 files of earlier parts, generic functions included, the output is byte for byte the same as before this pull request. Signatures now share one binder and generic definitions make their tables when first used, which more than pays for the new fields of each symbol: on the file of phase 2, binding allocates 466 bytes per line against 478. On the file of generic functions it allocates 3,302 against 3,206.

Compile cost. On a generated file of generic types (`--stages generictypes`: 10,050 lines, 202 KiB; per group of about 58 lines, an interface, a struct, an enum, a class with a virtual method, a child of it with constraints, and a function that uses them with numbers, structs and two classes), CoreCLR, with `DOTNET_gcConcurrent=0`, two runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 5.3 to 5.9 ms | 1,721 bytes |
| Bind | 25 to 29 ms | 4,549 to 4,555 bytes |
| Lower | 4.2 to 4.7 ms | 457 bytes |
| Flow analysis | 4.1 to 4.3 ms | 234 bytes |
| Emit | 15 to 29 ms | 1,417 bytes |

Binding is again the largest stage: it checks each definition and then binds, for each instance, what the program uses of it. With the default background collector it took 77 ms in one run.

**Third pull request, done (22 Dec 2026):** structs and enums that implement interfaces, used without boxing in generic code and boxed when stored as the interface; `is`, `as`, `as!` and `match` that give the struct back; `readonly fn` in interfaces and classes; and computed properties and indexers in enums, which an interface can ask for. The programs run on the VM and as IL with the same results.

Decided while building it (22 Dec 2026):

- **Generic code calls the struct's own members.** The definition notes through which interface each member of a `T` is reached. An instance for a struct binds the same syntax again, finds the member in that interface and replaces it with what the struct has: its method, its property or its field. A field that implements a property is read and written as a field.
- **Each struct that uses a default gets a copy of it**, `Barrel.Damageable.isDead`, with the struct as `this`, made when some code calls it. So a default costs a direct call, and nothing inside it is boxed unless it uses `this` as a value. An error that only the struct gives in it is TH2159 where it was first asked for.
- **A `T` that is a struct follows the rules of structs.** A definition may call a method that is not `readonly` on a `let` or a parameter of type `T`, which is right for a class. With a struct it would change a copy and lose the change, so the use with one is TH2159. The alternative, an error in the definition, would make generic code for classes write `ref` for no reason.
- **A box is a class made for the struct**, `Barrel.<box>`, with one field, `value`, and the interfaces of the struct. Each method behind its interfaces calls the struct's on that field. A default runs on the box as on any object. The class and its methods are in the module only if some code makes a box, or tests for one.
- **Boxing is a `New` and the stores of the fields**, not the opcode `Box`, which takes the fields from adjacent registers: the values go from where they are straight to the object, and no register is copied before.
- **Boxing gives a warning**, TH9007, except when it is written: `barrel as! Damageable`. In generic code the warning is where the instance is used, since only there the type is known.
- **`x is Barrel` does not narrow `x`.** What it holds is a copy, so it needs a name: `x is Barrel b`.
- **Two defaults for the same member** are an error in the type that gets both (TH2164), in classes too, where it was not checked. An ordinary method that implements a `readonly fn` is TH2163.
- **A `readonly fn` of a class cannot assign the fields of `this`, its properties, or call its methods that are not `readonly`** (TH2045). What `this` refers to is read-only too since [phase 9](#phase-9-read-only-types-and-type-operators).
- **Not built yet** gives TH2001: interfaces of the structs of a host module. A member whose result is more specific than the interface asks comes with variance, and until then is TH2092.

Building it found an error of earlier phases: a call that skips an optional parameter with a named argument, such as `f(b: 1)` with `a` and `b` optional, made the compiler fail.

**Measured (22 Dec 2026).** On the 23 files of earlier parts the output is byte for byte the same as before this pull request, and binding the file of phase 2 allocates 467 bytes per line against 466. In a loop of 100,000 turns that calls a method that changes a struct of two fields and a default that reads it, on CoreCLR, in microseconds, two runs:

| How it is called | Interpreter | IL |
|---|---|---|
| Generic function with the struct as `T` | 2,058 to 2,234 | 83 to 84 |
| The same function written for the struct | 2,045 to 2,355 | 84 to 87 |
| Through the interface, with a struct boxed once | 3,210 to 3,613 | 358 to 378 |
| Through the interface, with an object of a class | 1,770 to 2,554 | 312 to 580 |

Passing the struct 100,000 times to a function that reads it takes 816 to 1,187 µs in the interpreter and 59 to 61 µs as IL when the function is generic, and 2,848 to 3,067 µs and 1,220 to 1,380 µs when each call boxes it: about 12 ns per box as IL.

Compile cost. On a generated file (`--stages contracts`: 10,026 lines, 218 KiB; per group of about 45 lines, an interface with a default, a struct, an enum and a class that implement it, a generic function, and a function that calls it with the three, boxes the struct and takes it back), CoreCLR, with `DOTNET_gcConcurrent=0`, two runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 5.7 to 5.9 ms | 1,554 bytes |
| Bind | 9.4 to 9.5 ms | 1,905 bytes |
| Lower | 1.8 to 1.9 ms | 339 bytes |
| Flow analysis | 3.4 ms | 313 bytes |
| Emit | 51 ms | 1,318 bytes |

Most of the time of emitting is not its own: writing the arrays of the module, 698 KB in one file, reaches the limit of the large object heap in most runs, and a collection of gen2 falls there. In one run measured by parts, making the code of all functions took 9 ms and writing the file, with that collection, 53 ms; on the file of generic types, writing it without a collection took 3 ms.

**Fourth pull request, done (22 Dec 2026):** `in T` and `out T` in types, conversions between instances of interfaces and of `readonly struct`, `is`, `as` and `match` that follow them, and members whose result is more specific than the interface asks. The programs run on the VM and as IL with the same results. With it phase 8 is done.

Decided while building it (22 Dec 2026):

- **The compiler lists the converted interfaces in each class.** When a class that has `Source<Orc>` is written and the module uses `Source<Creature>` anywhere, the class gets that interface too, with the same methods behind. The design left this to the VM, comparing type arguments in `IsIface` and `CheckTypeDyn`. The list is better: a call or a test runs the code it already ran, with its cache, so nothing is slower during the frame, and no opcode or verifier rule changes. It only holds classes of which the program makes objects and interfaces that the module names, so it stays short. Between modules the linker completes the list (phase 11).
- **A box of a `readonly struct` is tested through an interface without methods.** `x is Box<Creature>` must accept a boxed `Box<Orc>`, whose class is another. The boxes of all that convert have the hidden interface `Box<Creature>.<is>`, made only when some code tests for it. The conversion of the struct itself emits nothing.
- **A variant parameter in a position that does not suit it** is TH2165, at the type where it is written. In a class or a struct only the read-only members count, as in the language.
- **Two instances of an interface of which one converts to the other** are TH2166, also when one comes from the parent.
- **An interface of itself.** `class C: Sink<Sink<C>>` can make a conversion ask the same question without end. The compiler looks 16 types deep and then answers no.
- **Through `readonly`:** classes, structs that are not `readonly`, enums and collections convert since [phase 9](#phase-9-read-only-types-and-type-operators).

**Measured (22 Dec 2026).** On the 23 files of earlier parts and on those of the second and third pull requests, the output is byte for byte the same as before, and binding the file of phase 2 allocates the same 467 bytes per line. In a loop of 100,000 turns, on CoreCLR, in microseconds, the same in two runs unless both are given:

| What the loop does | Interpreter | IL |
|---|---|---|
| Calls through `Source<A>` an object that implements it | 1,088 to 1,115 | 76 |
| Calls through `Source<A>` an object that implements `Source<B>` | 1,088 to 1,090 | 96 |
| Alternates two objects, both of `Source<A>` | 1,364 to 1,369 | 129 |
| Alternates objects of two classes of `Source<B>` | 1,457 to 1,460 | 143 |
| `s is Source<B>` on a `Source<A>` | 459 to 460 | 53 |

The interpreter takes the same with the conversion and without it. As IL, the call compares the type of the object with each known implementation in order; the first row is the first one of the list and the second row the second, which probably explains the 0.2 ns between them.

Compile cost. On a generated file (`--stages variance`: 10,043 lines, 214 KiB; per group, an interface that gives values and one that receives them, a `readonly struct`, a class for each interface, two functions, and one that uses them through other instances and tests for one), CoreCLR, with `DOTNET_gcConcurrent=0`, five runs, of which the last three only measured binding and emitting. The longer times of emitting have a collection of gen2, and in one run its median allocated 2,773 bytes per line, without a known cause:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 4.1 ms | 1,749 bytes |
| Bind | 11 to 16 ms | 2,364 bytes |
| Lower | 0.7 ms | 175 bytes |
| Flow analysis | 1.1 ms | 143 bytes |
| Emit | 9 to 20 ms | 1,123 to 1,132 bytes |

### Phase 9: read-only types and type operators

**Decided (22 Dec 2026, Marc):** the phase starts with `readonly T`, `readonly class` and `readonly enum`, which the design had and no phase named. They come before the operators because classes, enums and ordinary structs convert by variance only through them, and because what `this` refers to in a `readonly fn` is not read-only until they exist.

`const T`, `freeze` and the `const` types ([language.md](language.md#immutable-const)), which had no phase either, go to phase 12.

**Decided (22 Dec 2026, Marc):** the result of a `readonly fn` or a getter is as writable as the value it is called on ([language.md](language.md#read-only-readonly)). The alternative, writing `-> readonly T`, would give a read-only result also to who can change the object, and each container would need two methods.

**First pull request, done (22 Dec 2026):** `readonly T` as a type, and the read-only `this` of a `readonly fn` and of getters. The second one brings `readonly class` and `readonly enum`, and the variance of classes, structs, enums and collections through `readonly`.

- **A view is another type symbol of the same type**, made once for each type. It has the class, the struct or the elements of the type, and what is read through it is computed from it as a view: the element of a `readonly List<Item>` is a `readonly Item` because the list is a view. So nothing that reads a list, a map or a field knows about `readonly`.
- **Tuples and fixed arrays have views as elements** instead of a view of their own, because they are copied. `readonly (T?)` is `(readonly T)?`, and `readonly List<readonly Item>` is `readonly List<Item>`. Numbers, `string`, enums without data and function types have no view. A view of a struct without references converts back to the struct, since reading it copies it.
- **There are two kinds of view.** What a `readonly fn` or a getter reaches from `this` is read-only, and can also be returned as its own type. The compiler keeps it apart with a kind of view that programs cannot write, and that passes on through locals, conditions and tuples. As an argument of a generic function, in a collection held by a local or as the result of a lambda, it becomes an ordinary `readonly T`.
- **Nothing reaches the module.** Views are dropped before emitting, and an array or a list of `readonly Item` has the same type at run time as one of `Item`. A program with `readonly` gives the same module, byte for byte, as without it, except for instances such as `Box<readonly Item>`, which are types apart so that `is` can tell them from `Box<Item>`, also between modules compiled apart since phase 12.
- **A `readonly fn` that calls a function with what it reaches** needs that function to take `readonly T`: `readonly fn map<U>(f: fn(readonly T) -> U)`. With `fn(T) -> U` it would hand out something that can change.
- **`as`, `as!`, `is` and `match` keep the view**: none of them can remove it.
- **A key only looked for can be a view**: `contains`, `containsKey`, `get` and `m[k]` accept a `readonly Item` in a map whose keys are `Item`. To add it, it must be an `Item`.
- **A `readonly Span<T>` of a fixed array points to it**, also when the array is a `let` or a parameter, which an ordinary span copies.
- **Getters of classes are now `readonly`** as the design says, so one that assigns a field is TH2045.
- **Not built yet:** constraints such as `T: readonly Damageable` (built in phase 12), and recording `readonly` in the signatures of the module, which comes with imports between modules.

Compile cost. On a generated file (`--stages readonly`: 10,013 lines; per group, a class with a list, an array and a map, its `readonly fn` and getters, and functions that take it as `readonly`), CoreCLR, with `DOTNET_gcConcurrent=0`, three runs, next to the same file without the word (`--stages readonly-off`):

| Stage | With `readonly` | Without | Allocated per line, with and without |
|---|---|---|---|
| Parse | 5.0 to 5.7 ms | 4.7 to 5.2 ms | 1,983 and 1,950 bytes |
| Bind | 5.7 to 6.9 ms | 5.2 to 5.8 ms | 1,364 and 1,304 bytes |
| Lower | 2.5 to 3.2 ms | 2.4 to 2.7 ms | 732 and 718 bytes |
| Flow analysis | 3.9 to 4.9 ms | 3.8 to 4.5 ms | 314 bytes both |
| Emit | 10.4 to 14.4 ms | 10.3 to 10.8 ms | 895 to 897 and 888 to 889 bytes |

In files without `readonly`, binding allocates the same (classes), 8 bytes more per line (maps) or about 50 more (generic types, 1%), and the times do not change beyond the noise.

**Second pull request, done (22 Dec 2026):** `readonly class` and `readonly enum`; and the conversions of classes, structs, enums, arrays, lists, sets, maps and spans whose values are only read: `List<Orc>` to `readonly List<Creature>`, `Box<Orc>` to `readonly Box<Creature>`.

- **A `readonly` type has no views.** Its fields have the type `readonly T` as if it were written, so its values give read-only things by themselves and `readonly X` is the same symbol as `X`.
- **A method of a `readonly` type that returns what it holds says so** (decided 22 Dec 2026): `fn get() -> readonly T`. The rule for the `readonly fn` of other types, whose result follows the value they are called on, does not serve here: `Slot<Orc>` converts to a writable `Source<Orc>`, the interface it implements, and its result would come out writable.
- **A conversion of what is only read emits nothing**, as with interfaces. The verifier and the opcodes do not know the class of a reference, so nothing changes there.
- **The argument of a generic type converts as written.** `readonly List<List<Orc>>` is a `readonly List<List<Creature>>`, because all that a list gives through a view is read-only. `readonly Box<Box<Orc>>` is not a `readonly Box<Box<Creature>>`: a method such as `readonly fn each(f: fn(T))` would hand `f` a `Box<Orc>` that it could change. For the same reason a field `Box<Box<T>>` or a base `Source<List<T>>` is TH2165 in a type with `out T`. `readonly fn all() -> List<T>` is valid in a class, where a view gives the list as read-only.
- **`is`, `as` and `match` on a view follow the conversion**: a `Box<Orc>` seen as read-only is a `Box<Creature>`, and seen as writable it is not. The test uses the hidden interface `Box<Creature>.<is>` that boxes of structs already had, now also in the objects of the classes that convert, and only when some code tests for it.
- **A method that is not virtual runs the instance of the view.** A `readonly fn empty() -> Box<T>` called on a `Box<Orc>` seen as `readonly Box<Creature>` makes a `Box<Creature>`. A virtual one makes a `Box<Orc>`.
- **A property with storage of a `readonly` type cannot have `set`** (TH2035). A `readonly class` with a parent that is not `readonly`, or the reverse, is TH2084.

Compile cost. On a generated file (`--stages readonlytypes`: 10,043 lines, 241 KiB; per group, a `readonly class`, a `readonly enum` and a class with `out T`, and functions that use them and a list through instances of the parent class), CoreCLR, with `DOTNET_gcConcurrent=0`, three runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 6.7 to 7.4 ms | 1,903 bytes |
| Bind | 15 to 16 ms | 2,939 to 2,952 bytes |
| Lower | 2.3 to 2.6 ms | 369 to 379 bytes |
| Flow analysis | 2.4 to 2.7 ms | 185 bytes |
| Emit | 65 to 68 ms | 753 bytes |

Emit took 11 ms in another run, with the concurrent collector, in which binding took 72 ms instead: probably a collection of gen2 that falls in one or the other. On the files of generic types and of read-only types, binding allocates the same as before or 2 bytes more per line, and the times do not change beyond the noise. The 27 generated files of earlier parts give the same module, byte for byte.

**Third pull request, done (22 Dec 2026):** the operators of a type (`+ - * / % & | ^ << >> ~` and unary `-`) with their compound assignments, `++` and `--` as a step or as separate forms, and conversions, explicit and implicit.

- **An operator is a static function** whose name no program can write (`operator +`), and using it is a call: overloads, `in` parameters, generics, counting and both backends work as in any call. `V.add(v, w)` and `v + w` emit the same number of instructions.
- **A generic definition chooses the operator, and its instances use the same one**, as with calls. An operation that is of the language in the definition does not become a call in an instance.
- **`x += y` and `++x` read the place once.** `x++` as a value keeps the old value in a temporary. A form that takes the place by `ref` points to it when it can, and otherwise (a property, an item of a list, a value of a map, a captured value) works on a copy that goes back.
- **An operator can make a list grow while one of its items is being changed.** `rows[0].a[1] += x`, with `a` a fixed array, runs the operator first and takes the address of the item again to store the result.
- **An implicit conversion may share its parameter type with a constructor** (decided 22 Dec 2026), also the automatic one: `T(x)` then calls the constructor. An explicit one would never be called, so it is TH2168.
- **Implicit conversions do not apply to the operands of the operators of the language, nor to conditions** (decided 22 Dec 2026): `angle + 1.0` needs `float(angle)`. Otherwise an operation could run code of a type that defines no operator.
- **Diagnostics:** TH2167 for an operator and TH2168 for a conversion that cannot be declared, with the reason; the warnings TH9008, an implicit conversion that throws, and TH9009, one that creates an object. Both look only at the body of the conversion, not at what it calls.
- **Not built yet** (TH2001): explicit conversions to a `List`, `Map` or `Set`, and `==` and `<` on types, which came with later pull requests of the phase. Conversions in extensions came with the sixth.

Building it found errors of earlier phases, now fixed: the compiler failed on a `ref` or `in` argument that was a variable captured by a lambda, or an element whose index had a `?:` or a `match`, and on a `ref` argument before another with a `?:`. Three gave wrong results:

- `f().x += 1` and `f().x++` called `f` more than once.
- In an assignment to a field or an item whose value had a `?:`, a `??` or a `match`, the value ran before the object and the index. Now the order is always the one written.
- `m[k] = c ? a : b` did not add a key that the map did not have, and `items[f()].x = c ? g() : 0` could write to another item, because the call of `g` overwrote the index.

Compile cost. On a generated file (`--stages operators`: 10,016 lines, 261 KiB; per group, a struct with five operators, one with two conversions, and functions that use them), and on the same program with static functions instead (`--stages operators-off`, 305 KiB), CoreCLR, with `DOTNET_gcConcurrent=0`, one run of each after the last change:

| Stage | Operators | Functions |
|---|---|---|
| Parse | 5.1 ms, 2,200 bytes per line | 5.8 ms, 2,559 |
| Bind | 6.0 ms, 1,426 | 6.0 ms, 1,331 |
| Lower | 1.0 ms, 310 | 1.1 ms, 306 |
| Flow analysis | 1.7 ms, 243 | 1.9 ms, 243 |
| Emit | 5.2 ms, 918 | 5.4 ms, 909 |

A module that declares no operators does not look for them. The first version allocated 37 bytes more per line when binding the file of phase 2, because of lambdas created on every operation; without them it is 467, as before this pull request. Of the 29 generated files of earlier parts, 27 give the same module, byte for byte. Those of lists and maps have as many bytes as before, in another order: `table[i] = list.first ?? 0` now checks the index first.

**Fourth pull request, done (22 Dec 2026):** `equals(other: T)` and `hash()` of every type, automatic and replaced, `==` and `!=` that use them, and keys of any type in maps and sets.

- **In place or in a function.** Values of up to 8 registers compare in place, one opcode per part, fused with the jump that follows; larger ones in a function that the compiler makes once for each type (`<equals T>`). Hashes of structs, tuples and enums with data always come from a function (`<hash T>`). A module has only those that its code uses.
- **Classes.** With an `equals` in the class or above, `==` calls it, directly when nothing overrides it. With none, not even below, it is `RefEq`, as before. When only a class below has one, or the static type is an interface or a shared `T`, the class of the object decides.
- **When the class of the object decides**, a function (`<equals>`, `<hash>`) asks the object for a hidden interface with the two methods, and otherwise uses the runtime's `object.equals` or `object.hash`. The compiler gives that interface to the classes with their own equality and to the boxes of structs, so that a struct stored as an interface compares by value. If no class of the module has it, lowering calls the intrinsic instead and the functions do not exist: a program without its own `equals` compiles to what it did.
- **Maps and sets.** Numbers, `bool`, `char`, enums without data, strings and objects without their own equality keep the native table. For other keys the compiler makes the functions of the table that the code uses (`<find Map<K, V>>` and the like), with the hash and the comparison in place.
- **A replaced `equals` or `hash()` is `readonly`** (decided 22 Dec 2026), and `other` a `readonly T`: otherwise values seen through `readonly T` could not be compared.
- **Diagnostics:** TH2169 for an `equals` or a `hash()` that is not declared as it must, TH2170 for an `equals` without `hash()`, and the warning TH9010 for an `equals` of a subclass that `==` between two values of the parent does not use.
- **Not built yet:** `equals(other: any)`, which came with the type `any` in the seventh pull request; `contentEquals` and keys of a struct without fields, which came with the eighth; and `==` on spans and stack structs (TH2001).

Finishing the review of the third pull request found two errors in the order of evaluation, now fixed: in `f()[c ? g() : 0] += 1`, and in any other place whose index has a `?:` or a `match`, the index ran before what gives the array; and in `node.x += c ? h() : 1`, when `h` puts another object in `node`, the result went to the new one.

Speed, for each turn of a loop of 100,000, on CoreCLR, median of 1.2 seconds of runs:

| Case | Interpreter | IL |
|---|---|---|
| `==` on a struct of two `int` | 4.0 ns | 0.2 ns |
| The same, comparing the fields by hand | 5.1 ns | 0.4 ns |
| `==` on a struct of two `float` | 5.7 ns | 0.4 ns |
| The same by hand, where NaN is not equal to itself | 5.1 ns | 0.4 ns |
| `==` on a class with its own `equals` | 14.7 ns | 0.7 ns |
| The same in shared code, `a == b` on a `T` | 37.4 ns | 11.0 ns |
| Reading a map with a struct of two `int` as the key | 50.6 ns | 14.0 ns |
| The same with the two packed by hand in an `i64` | 20.6 ns | 5.1 ns |
| Reading a map with a class with its own `equals` as the key | 56.0 ns | 13.4 ns |

A map whose key is a small struct is 2.5 times slower than one with the same bits in an `i64`. Packing such keys in the compiler, when their equality is that of their bits, is possible and not done.

Compile cost. On a generated file (`--stages equality`: 10,048 lines, 180 KiB; per group a struct, an enum with data and a class with its own `equals`, compared, hashed and used as keys), CoreCLR, with `DOTNET_gcConcurrent=0`, two runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 5.0 to 5.2 ms | 1,488 bytes |
| Bind | 7.8 to 8.2 ms | 1,706 bytes |
| Lower | 4.6 to 5.0 ms | 863 bytes |
| Flow analysis | 5.5 to 6.8 ms | 275 bytes |
| Emit | 64 to 68 ms | 1,279 bytes |

Emit includes a collection of gen2 in half of its runs, for the large arrays of the module. On the files of earlier parts binding allocates 1 byte more per line, 11 on that of contracts and 34 on that of generic types (0.7%), for the new fields of the functions and types; the times do not change beyond the noise. The 31 generated files compared give the same module, byte for byte.

**Fifth pull request, done (22 Dec 2026):** `toString()` of every type, automatic and replaced, in calls, `print` and interpolation; and `Comparable<T>`, with the operators `<`, `<=`, `>` and `>=` that come from it.

- **Texts** follow the design of hashes. Numbers, `bool` and `char` use their intrinsics and a string is itself. Structs, tuples, fixed arrays and enums get a function made once for each type that the code uses (`<text T>`), which joins the parts. An object of a class uses the `toString()` of its class or of a parent, called directly when nothing overrides it; with none anywhere, the intrinsic `object.to_string` gives the name of its class. When only the object knows, a function (`<text>`) asks it for a hidden interface, and does not exist in a module where no class has its own `toString()`.
- **Names** are without the module, which the host still sees in the names of types. A generic struct is written without its type arguments, `Pair(a: 1, b: 2)`, because shared code does not know them; an object of a generic class with them, `Pool<int>`, because the object does.
- **A replaced `toString()` or `compareTo` is `readonly`** (decided 22 Dec 2026), as `equals` is, so that values seen through `readonly T` have a text and an order.
- **`Comparable<T>`** is declared in a module that names it, as `Closeable` is. `a < b` is bound as `a.compareTo(b) < 0`, a normal call. Numbers, `char` and `string` meet `T: Comparable<T>`, and in the copies of generic code for them `<` is the opcode of the language. A `string` gets its own copy of generic code with that constraint, since code shared with objects would have to call an interface that strings do not have.
- **Diagnostics:** TH2169 also for a `toString()` that is not declared as it must. A type without an order gives TH2010 with `<` and TH2152 as an argument of `T: Comparable<T>`.
- **Not built yet:** the text of spans and stack structs (TH2001); storing a number or a string in a variable of type `Comparable<int>` or `Comparable<string>`, which needs a box for them: a generic function that does it with its `T` gives TH2159 for those arguments.

An insertion sort written to test this found an old error, from phase 5: **operands that ran too early**. The index of an item of a list was checked before the whole expression, so `k > 0 && list[k - 1] > 0` threw when `k` was 0, and `f() + list[0]` checked the index before calling `f`. Arguments written by name in another order than the parameters did the same. Now the emitter computes the index of an item and then reads the array of the list, without a temporary, and a call whose arguments need temporaries counts as an expression with statements, which lowering puts in their place. The generated files of lists and maps are 1% and 3% smaller.

The review of this pull request found more errors of the same family, in methods and setters that **change a struct inside an array, a list or a map**, which are stored back after the call. All were corrected:

- With an index that a call gives, `items[f()].move(3, 4)` lost the change in an array: the index was in a register that the method's own call writes. It is now copied out first.
- When an argument made the list or the map grow, `list[0].move(list.addMore(), 4)` stored the change in the old array. The item is now found before the arguments, so that a wrong index throws first, and again after them. If they removed it, the call throws `IndexOutOfRangeException` or `KeyNotFoundException` before the method runs. Compound assignments already worked so.
- With a struct that holds references, such as a string, the call on an item of an array made a module that the loader rejects. The references that the method returns now go to owned registers before the item is reached again.
- `items[f()].size++`, with `size` a property of a struct, called `f` twice. The parts of the place now run once.
- `z = grid[i] = i++`, with an indexer, read `i` after the value had changed it. It is now read in its turn.

Speed, for each turn of a loop of 100,000, on CoreCLR, median of 0.7 seconds of runs:

| Case | Interpreter | IL |
|---|---|---|
| `<` on two structs with `compareTo` | 6.0 ns | 0.4 ns |
| The same, comparing the field by hand | 3.3 ns | 0.2 ns |
| `<` on two objects | 7.1 ns | 0.4 ns |
| `a < b` in a function with `T: Comparable<T>`, on `int` | 5.1 ns | 0.4 ns |
| The same on objects, in shared code | 12.8 ns | 2.5 ns |
| The same on strings | 13.2 ns | 6.1 ns |
| `toString()` of a struct of two `int` | 86.3 ns | 64.8 ns |
| The same text interpolated by hand | 74.5 ns | 60.1 ns |
| Comparing two items of a list, before the correction | 10.4 ns | 1.1 ns |
| The same after it | 9.7 ns | 1.2 ns |

Compile cost. On a generated file (`--stages text`: 10,035 lines, 179 KiB; per group a struct with an order, an enum with data and two classes, interpolated and compared), CoreCLR, with `DOTNET_gcConcurrent=0`, two runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 3.7 to 3.9 ms | 1,462 bytes |
| Bind | 7.0 to 7.2 ms | 1,713 bytes |
| Lower | 2.3 to 2.4 ms | 632 bytes |
| Flow analysis | 4.2 to 4.6 ms | 293 bytes |
| Emit | 17 to 20 ms | 1,146 bytes |

On the file of phase 2 every stage allocates what it did. On those of lists and maps lowering allocates 5% and 10% less, and flow analysis 3% and 2% more. Of the 31 generated files compared, 26 give the same module, byte for byte; the others read items of lists or maps.

**Sixth pull request, done (22 Dec 2026):** extensions, `extend T { … }`: methods, computed properties, indexers, static functions and properties, and explicit conversions, on the types of a program, those of host modules and those of the language, generic ones included.

- **An extension is a type that no program can name**, with its members, whose `this` is a value of the extended type. Its functions are functions of the module like any other, so nothing after the binder knows about extensions: the lowerer, the flow analysis, the emitter and the VM did not change. In the module file its functions are named `extend Creature.heal`, so that they cannot clash with those of the type.
- **Values and references:** in an extension of a struct, an enum, a number, a tuple or a fixed array, a method that is not `readonly` gets `this` and gives it back, as in a struct. In one of a class, an interface, a string, a collection, a function value or a span it only gets it.
- **Generic extensions** are generic types: `extend Pool<T>` is instantiated with the arguments that make the extended type that of the value, found as those of a call are. Their functions get the type handles as parameters and never read them from the object, since the object does not know its extensions.
- **Generic code** keeps the extension that its definition chose, as it does with overloads: an instance does not change to a member that the actual type has, nor to a nearer extension.
- **Blocks of the same type** without type parameters are one extension, which gives the check of repeated members (TH2057, TH2005). Tuples whose elements have other names are extended apart, since each block uses its own names. Two generic blocks with the same member give an error where it is used (TH2022).
- **Finding a member:** extensions are indexed by the name of the member and the definition of the extended type. A member that the type does not have is looked for in its own extensions, those of its parents and those of its interfaces, so the cost does not grow with the extensions of other types. A module without extensions pays one comparison with null.
- **Members of the language that are not built yet**, such as `List.sum`, count as members of the type (decided 22 Dec 2026): an extension with that name gets the warning today, and does not change meaning when the member arrives.
- **Diagnostics:** TH2171, a type that cannot be extended; TH2172, a member that an extension cannot have; and the warning TH9011, a member that the type already has.
- **Not built yet:** using the extensions that another Thrud module declares, which came with [phase 11](#phase-11-modules), and `co fn`, which came with coroutines (phase 10).

Speed, for each turn of a loop of 100,000, on CoreCLR, median of 0.7 seconds of runs. The same member in the type and in an extension:

| Case | Interpreter, type | Interpreter, extension | IL, both |
|---|---|---|---|
| `readonly` method of a struct | 5.0 ns | 5.0 ns | 0.4 ns |
| Method that changes a struct | 6.4 ns | 6.4 ns | 0.4 ns |
| Method of a class | 4.5 ns | 4.6 ns | 0.4 ns |
| Method of a generic class | 4.6 ns | 4.6 ns | 0.4 ns |

Compile cost. On a generated file (`--stages extensions`: 10,035 lines, 163 KiB; per group a struct, a class and a generic class, each with an extension), and on the same program with the members in the types (`--stages extensions-off`: 10,023 lines), CoreCLR, with `DOTNET_gcConcurrent=0`, three runs:

| Stage | Extensions | Allocated per line | In the types | Allocated per line |
|---|---|---|---|---|
| Parse | 3.5 to 4.1 ms | 1,386 bytes | 4.0 to 4.4 ms | 1,445 bytes |
| Bind | 7.2 to 9.3 ms | 1,788 bytes | 8.0 to 10.5 ms | 1,645 bytes |
| Lower | 0.9 to 1.2 ms | 319 bytes | 1.4 to 1.7 ms | 351 bytes |
| Flow analysis | 1.5 to 1.7 ms | 197 bytes | 2.0 to 2.6 ms | 217 bytes |
| Emit | 5.8 to 6.8 ms | 769 bytes | 6.9 to 7.9 ms | 832 bytes |

The first version looked at every extension with the name of the member, and binding allocated 3,969 bytes per line in this file; the index by type came from this measurement. The 31 generated files without extensions give the same module, byte for byte, and binding allocates in them what it did.

**Seventh pull request, done (22 Dec 2026):** the type `any`, and equality between values of different types with `equals(other: any)`.

- **To the compiler, `any` is an interface without members that every type has.** Views, collections of `any`, variance, equality, hashes and text work as they did for interfaces, and the VM and the module format did not change.
- **References** (classes, collections, strings, arrays, interfaces) become `any` as they are: nothing runs. An unconstrained `T` only converts to `any?`, since its argument may be nullable.
- **Values** are copied to an object of a class made for the type, with a field, `value`: the one that structs and enums already had for interfaces, and one for each other type that the module stores (`int.<box>`, `(int, string).<box>`). It gives the warning TH9007, except with `as! any`.
- **`is`, `as`, `as!` and `match`** test the class of the object, which for a value is the one made for its type, and read the value from it. `is any` only asks whether it is not null.
- **`==` between a value and an `any` makes no object** while no type of the module replaces `equals(other: any)`: it is `x is T t && t == value`. When one does, the value is copied, with the warning, because the object decides.
- **When only `equals(other: any)` is replaced** (decided 22 Dec 2026), a class uses it also between two values of the class; a struct or an enum keeps comparing its fields, which makes no objects.
- **Unrelated types:** calling the left side's `equals(other: any)` when it has one, or when a class below may have it; otherwise the result is false, with the warning TH9012. Two integer types without a common one (`i64 == u64`) and two tuples with other elements are still errors.
- **`a.equals(b)`** chooses as `==` does, also when the type declares only one of the two.
- **Not built yet (TH2001):** testing or casting an `any` to an array, a list, a map or a set of references (`x is string[]`, `x is List<Orc>`), since code that references share makes them with one class and the object does not know of what it is; those of plain values (`List<int>`) work, and so do generic classes of the program. Also `x is T` when `T` may be a value, which came with the eighth pull request, constant patterns on an `any`, and numbers stored as an interface such as `Comparable<int>`.

Speed, for each turn of a loop of 100,000, on CoreCLR. An empty loop takes 1.8 ns in the interpreter and 0.2 ns in IL:

| Case | Interpreter | IL |
|---|---|---|
| Copy an `int` to a new object, and release it | 11.1 ns | 10.3 ns |
| Copy a struct of two `int`s, and release it | 12.1 ns | 6.1 ns |
| `x is int v` | 3.9 ns | 0.8 ns |
| `x is Orc o` | 4.7 ns | 0.9 ns |
| `x == i`, with no `equals(other: any)` in the module | 4.0 ns | 0.6 ns |
| The same, with one in the module | 22.0 ns | 8.8 ns |
| `x == y`, two `any` with an `int` | 15.8 ns | 4.0 ns |
| `x == y`, two `any` with a `string` | 21.0 ns | 5.2 ns |
| `x == y`, with the `equals(other: any)` of a struct | 20.1 ns | 3.7 ns |

Compile cost, on a generated file (`--stages any`: 10,013 lines, 216 KiB; per group a struct with its own `equals(other: any)`, a class with fields of type `any`, a `match` over an `any` and a function that uses them), CoreCLR, with `DOTNET_gcConcurrent=0`, three runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 4.0 to 4.3 ms | 1,623 bytes |
| Bind | 5.3 to 5.7 ms | 1,317 bytes |
| Lower | 2.6 to 2.9 ms | 697 bytes |
| Flow analysis | 3.7 to 3.8 ms | 303 bytes |
| Emit | 8.6 to 10.8 ms | 830 bytes |

The 35 generated files without `any` give the same module, byte for byte.


**Eighth pull request, done (22 Dec 2026), the last of the phase:** `contentEquals`, tests of an `any` against a type parameter, and keys without fields.

- **`a.contentEquals(b)`** takes arrays, lists, fixed arrays and spans in any combination, with elements of the same type in the same order; two maps, with the same keys and equal values; or two sets. The order in which keys were added does not matter. Elements are compared as `equals` does: `NaN` equals itself, and a list inside a list is compared by identity.
- **Integers, `bool`, `char` and enums without data**, in arrays and lists, are compared at once by an intrinsic of the runtime, `array.equals`, since equal values have the same bytes. For the rest the compiler writes one function per element type, which takes two spans, and one per map or set type.
- **The argument runs first:** if it changes the list on the left, the comparison sees the change.
- **`x is T`, `x as T`, `x as! T` and `case is T`** work on an `any` when `T` may be a value. A generic function that uses them has one copy per type, since only then it knows the class of what it looks for. When `T` is nullable, null is never of it. A `T` that cannot be tested, such as `List<string>`, gives TH2159 where the function is used. Out of an interface, `T` still needs a class constraint.
- **`a?.f(…)`** also calls the methods of collections, spans and strings, and those that every type has, such as `list?.add(x)` or `s?.toString()`, which gave TH2042 before.
- **A struct without fields** can be a key. It has one value, so the map keeps at most one entry.
- **Error corrected:** the hidden local that keeps the array of a span alive was lost when its block ended with a `return`, because code that is not reached is not emitted since phase 6. The register could be used again while the span was in use, which could read freed memory: `return f(list, [x])`, with a span parameter first, was enough. Flow analysis now keeps those marks.
- **What stays out of the phase (TH2001):** constraints such as `T: readonly Damageable` (built in phase 12), explicit conversions to a `List`, `Map` or `Set`, `==` and text of spans and stack structs, numbers and strings stored as `Comparable<int>` or `Comparable<string>`, and constant patterns on an `any`.

Speed for each element, with collections of 1,000 that are equal:

| Case | Interpreter | IL |
|---|---|---|
| `List<int>`, with a loop written by hand | 9.0 ns | 0.5 ns |
| `List<int>` | 0.2 ns | under 0.1 ns |
| `List<float>` | 5.2 ns | 0.5 ns |
| List of a struct of two `int`s | 6.6 ns | 0.8 ns |
| `Map<int, int>`, keys in opposite order | 26.7 ns | 4.9 ns |

Of the 35 generated files, 33 give the same module, byte for byte; the other two, those of spans and stack structs, change because of the correction, and take the same time to compile.

### Phase 10: coroutines

Three pull requests (decided 22 Dec 2026):

1. `co fn` and calls between them, `yields`, `yield` and generators, with the cancellation in the VM that leaving a `for` needs.
2. The scheduler, `start` of any `co fn`, the waits and `Coroutine<R>`, with events as something to wait for.
3. Cancelling a coroutine, coroutine lambdas and function types, and events as values, with their types `event(…)` and their covariance.

**First pull request, done (22 Dec 2026):** `co fn`, and generators.

- **A `co fn` is a function with the `Coroutine` flag,** and a call from another one is an ordinary call. What it `yields` is part of its symbol: overriding it or implementing it needs the same (TH2175), and in an interface with variance it counts as a result.
- **`start f(…)` of a generator** evaluates the receiver and the arguments as a call does, and then `CoCreate` takes them in place of `Call`. A virtual or interface method is started through a hidden `co fn` that makes the dispatched call, one per method, since `CoCreate` takes a function.
- **`Generator<T>`** is a reference type of the compiler, covariant in `T`. At run time all of them are of one class, so testing an `any` against one gives TH2001.
- **`for x in g`** is a loop around `CoResume` in a `try` whose `finally` calls `coroutine.cancel`, so every way out ends the generator. When the generator comes from somewhere else, its state is read before each resume, since resuming one that has ended is an error; right after `start` it is not needed. `next()` does the same once and gives `T?`, and `T` itself when it was nullable already, where null can also be a value.
- **References that are yielded** travel with a count. If a `Yield` cannot suspend, because the game or an ordinary function is in between, the VM has to release them: a third operand says which of the first 16 values they are, and the verifier checks it against the registers. A larger value with references cannot be yielded (TH2001).
- **Cancelling** (`coroutine.cancel`) goes to where the generator is suspended and unwinds its calls, running only the handlers of `finally`, which are those without a type: a `catch` of everything names the root class inside a `co fn`. One that has no such handler around, or never started, is freed without running anything. An exception out of a `finally` ends the cancellation and reaches whoever cancelled.
- **A generator that is dropped without ending it** is freed, and its pending `finally` blocks do not run: that would run code of the script wherever the last reference disappears.
- **Spans, stack structs and references** cannot be used after a `yield` or a call to a `co fn` (TH2181). It is checked with liveness on the flow graph, so one that is no longer used does not matter, and only in a `co fn` that has such locals: the rest pay nothing. For the same reason a `co fn` cannot be a method of a stack struct or of an extension of a span (TH2173).
- **A call of a method of the language whose result is not used**, such as `g.next()` or `set.add(x)`, no longer gives TH9003, as calls of the program's own functions never did.
- **In IL,** a `co fn` and a function that resumes one stay in the interpreter, as their stacks cannot be saved; one that only creates generators is translated.
- **Not built yet (TH2001):** the function of a generator as a value, for which there is no type to write, and the operations of collections on a generator, such as `map`, with those of the other collections.

Speed: the program `generators` ([benchmarks.md](benchmarks.md#the-programs-of-phases-5-to-7)) goes through 1,000 generators of 100 values each. Three runs with the machine quiet, µs, CoreCLR:

| C# | Lua | Bytecode | Compiled | Compiled ÷ bytecode |
|---|---|---|---|---|
| 115 to 141 | 168,000 to 181,000 | 1,799 to 1,980 | 1,959 to 2,289 | 1.05 to 1.16 |

About 20 ns for each value, with the loop that uses it. LuaJIT, measured later with other programs running, took 2,290 to 2,726 when the compiled program took 2,381 to 2,979. The difference with the bytecode by hand is the constants, which the compiler loads in each turn, and the copy of each value to the variable of the loop.

Compile cost. On a generated file (`--stages generators`: 10,012 lines, 202 KiB; per group a generator with a `defer` that calls the one before, a class with another as a method, and a function that goes through both), CoreCLR, with `DOTNET_gcConcurrent=0`. The times are of one run with the machine quiet:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 3.9 ms | 1,539 bytes |
| Bind | 3.9 ms | 913 bytes |
| Lower | 2.3 ms | 685 bytes |
| Flow analysis | 4.1 ms | 480 bytes |
| Emit | 8.2 ms | 673 bytes |

The 35 generated files without coroutines give the same module, byte for byte. In the three whose stages were compared (phase 2, classes and lambdas), binding allocates at most 0.5% more, and the other stages what they did.

**Second pull request, done (22 Dec 2026):** the scheduler, whose design is in [vm.md](vm.md#the-scheduler), and the waits.

- **`Coroutine<R>`** is a class of the compiler, as `Generator<T>` is, and at run time the same one. It is covariant in `R`, and `Coroutine<void>` is that of a `co fn` without a result.
- **`start f(…)`** creates the coroutine as for a generator, keeps it in a local and calls `coroutine.start`.
- **The names of the waits** are found only when nothing in the module has them, as `print`. A wait is written where it is used, as intrinsics and a `Yield`; there is no library function to call. Outside a `co fn` it is TH2182, in a generator TH2177, in a cleanup block TH2179.
- **`waitUntil(f)`** is a loop with a `Yield`, so its function runs as part of the coroutine and with its budget.
- **`waitFor(event)`** subscribes a hidden function, one per type of event, waits in a `try` whose `finally` unsubscribes it, and then copies the data from the coroutine. Each wait makes two arrays of subscribers, as any `+=` and `-=`.
- **With a limit and nothing to give,** `waitFor` gives a `bool`: null would say nothing (decided 22 Dec 2026).
- **`waitAll` and `waitAny`** take coroutines as separate arguments; one list of them is left for later.
- **Not built yet (TH2001):** `bindTo` of a `Coroutine<R>`, which moves to phase 13 (22 Dec 2026): it takes an object of the host, and `extern class` and the validity of its handles come then.

Speed: the program `waits` runs 1,000 coroutines for 100 frames, and each adds a number and calls `waitFrame()`. In Lua and C# the list of coroutines and the loop over it are part of the program. Three runs with the machine in normal use, µs, CoreCLR:

| C# | Lua | LuaJIT | Bytecode | Compiled | Compiled ÷ bytecode |
|---|---|---|---|---|---|
| 89 to 93 | 197,000 to 216,000 | 2,366 to 2,989 | 4,327 to 4,946 | 4,132 to 4,637 | 0.85 to 0.96 |

About 45 ns for each wait, twice what a value of a generator costs: the scheduler enters the interpreter again for each coroutine. A thousand of them waiting take 45 µs of each frame. LuaJIT takes about 0.6 times as long, with a simpler scheduler that only knows about frames. Staying in the interpreter from one coroutine to the next is what could be gained, if a game needs it.

Compile cost. On a generated file (`--stages waits`: 10,025 lines, 228 KiB; per group a class with two events and a `co fn` that waits for them, one that waits for frames, time and a condition, and one that starts the others and waits for them), CoreCLR, with `DOTNET_gcConcurrent=0`, one run:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 5.3 ms | 1,676 bytes |
| Bind | 8.8 ms | 2,014 bytes |
| Lower | 8.9 ms | 1,825 bytes |
| Flow analysis | 15.9 ms | 718 bytes |
| Emit | 30.9 ms | 1,497 bytes |

It is in the order of the file of events, since every wait for one is a subscription, a `try` and its cleanup. The 35 generated files without coroutines, and that of generators, give the same module, byte for byte.

**Third pull request, done (22 Dec 2026):** cancelling, `co fn` as values, coroutine lambdas, and events as values. With it, phase 10 is done.

- **`cancel()`** is `coroutine.cancel`, as for a generator. What the scheduler does with one that waits, and with one that is running, is in [vm.md](vm.md#the-scheduler).
- **`co fn(…)` is a function type of another sort,** with the representation of any function value. The sort is part of the signature, so it does not convert to `fn(…)`. `start` of a value gives its two registers to `CoCreate` in place of the function's own; a call from another `co fn` is a `CallFunc`.
- **`start co () => { … }`** (decided 22 Dec 2026) launches a lambda where it is written. `start (…)` could not be used for it: it is a call of a function named `start`, which is an ordinary name.
- **An event as a value is a function value too,** of the third sort: its function takes a subscriber and whether it leaves, and calls `<add e>` or `<remove e>` on its environment, the object. There is one such function for each event used as a value. So a value of an event has no new representation in the VM or in the back ends, can be null, compared, stored and passed as any function value, and allocates nothing.
- **Covariance is free:** an `event(Orc)` used as an `event(Creature)` gets subscribers that take a `Creature`, which are already valid for an `Orc`. It holds for the conversions that change nothing in the registers, as in function types.
- **`+=` on a value** is found when the module uses some event type and the target is a variable, a field, a property or an element of one. `waitFor` of a value subscribes through it, and takes the names of its result from the type.

Compile cost. On a generated file (`--stages coroutinevalues`: 10,015 lines, 238 KiB; per group a class with an event and a `co fn`, a function that subscribes through a value, a `co fn` that waits for one, and others that start, cancel and pass functions and lambdas), CoreCLR, with `DOTNET_gcConcurrent=0`, one run:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 4.8 ms | 1,916 bytes |
| Bind | 5.9 ms | 1,560 bytes |
| Lower | 4.1 ms | 1,099 bytes |
| Flow analysis | 5.4 ms | 447 bytes |
| Emit | 16.2 ms | 1,415 bytes |

The 35 generated files of earlier phases, and those of generators and waits, give the same module, byte for byte. In the three whose stages were compared (waits, events and lambdas), binding allocates at most 0.5% more and lowering at most 0.8%. The program `waits` takes what it took.

### Phase 11: modules

**Decided (22 Dec 2026):** it is built in nine pull requests:

1. Imports of functions, global variables and constants between scripts.
2. Types of other modules.
3. Generic types and functions of other modules, and the extensions that they declare: code that is compiled in the module that uses it.
4. The order of the initial values, by what each one reads.
5. Metadata, and modules compiled apart.
6. Variance between modules compiled apart, and packages.
7. Attributes.
8. Reflection: `typeof`, `nameof` and `Type`.
9. Host modules with Thrud code.

**First pull request, done (22 Dec 2026):** the scripts of a compilation see each other.

- **Groups.** The modules that import each other are the strongly connected components of the graph of imports, which is known from the syntax. Groups are compiled after those they import, and among those that could be next goes the first by name; the result has the modules in that order, so loading them in it initializes each one after those it needs. A compilation of one file skips all of it.
- **A group is bound in stages.** Declarations, imports, bases, types of fields, signatures, constants, initial values and bodies: each stage ends in every module of the group before the next begins. So what a module needs of another is as far as what it needs of itself, and no stage has a special case for cycles. A module alone goes through the same stages. A constant that depends on one of another module of the group asks the binder of that module; a cycle between them is TH4002, as inside a module.
- **Names.** `import a.b` and `import a.b as c` declare the name of a module, which is not a value (TH2189). `c.f` is bound as `f` is, with what the other module offers instead of what the scope has, so calls, assignments, `ref`, events and function values need no code of their own. `module.f` looks in the own module, for what a local hides; `module` is an ordinary name anywhere else.
- **What a module offers** is what it declares, unless it is `private` (TH2185), and what it takes with `public import`, through any number of modules.
- **In the bytecode** a function of another module is an import, made once per module, and its call is an ordinary `Call`: it costs what a call inside the module costs. A global of another module takes one instruction more, `ExtGlobPtr`, which gives its address.
- **Counting.** A call to another module counts as one that writes references, so nothing borrowed stays borrowed across it: the other module can change without this one being compiled again.
- **Names of modules** made from the path must be valid names (TH2188), two that differ only in case are an error (TH2187), and an import that nothing uses is a warning (TH9013), except if its name starts with `_`.
- **Not built yet:** more than one module of a cycle with initial values that are not constants, which came with the fourth pull request, and types of other modules, with the second.
- **Packages.** All the modules of a compilation are of one package: that another cannot import what is `internal` came when modules knew theirs, with the sixth.

Compile cost. On a program of many files (`--stages modules`: 78 files that import each other, some in cycles, 10,146 lines and 219 KiB in all; each uses functions, variables and constants of two others), CoreCLR, with `DOTNET_gcConcurrent=0`, one run:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 4.8 ms | 2,180 bytes |
| Bind, with the order of the modules | 4.2 ms | 767 bytes |
| Lower | 1.1 ms | 410 bytes |
| Flow analysis | 1.8 ms | 169 bytes |
| Emit | 4.9 ms | 747 bytes |

The 38 generated files of one module of earlier phases give the same module, byte for byte. In the three whose stages were compared (phase 2, events and generic types), no stage allocates more than 0.3% more than before.

**Second pull request, done (22 Dec 2026):** the types of a script are used from others: structs, classes, enums and interfaces, also to inherit and to implement, and with them arrays, collections, tuples, `any`, function types and exceptions between modules.

- **A type that a script declares is defined in its module file only.** The others import it by name with a hash of its layout, which covers all that they compile into their code: fields with their offsets, the virtual methods, the constructors that they call, and for a struct without a written constructor its initial values. If any of it changes, the module that was compiled before does not load.
- **A type that the compiler makes** (`List<Sword>`, a tuple, a box, a contract) has no module, and each file that uses it defines it. It is marked `Shared`, with a name that says the module of every type in it, `List<shop.items::Sword>`, and the first module that is loaded with it makes the type of the instance; the others take that one, after checking that it is the same. So a type test in one module knows the objects of another. The class of a closure and the shared `var` of a lambda are only of the module they are in.
- **`std`, `Closeable` and `Comparable<T>`** are one symbol for the whole compilation, made by the first module that names each.
- **What other modules do is read from the syntax, before binding.** The compiler leaves out what nothing needs: the comparison through `any` when no type has its own `equals`, a virtual call when no class overrides the method. With several scripts that depends on modules that are not bound yet, so one pass over the declarations notes the names of the classes from which one with its own `equals`, `hash()` or `toString()` may derive, and a class that others see is open to them. A script alone skips it and gives the same file as before.
- **Boxes.** With several scripts, every box has the methods to compare its value and to turn it into text, since another module can be the one that asks.
- **Counting.** A virtual call whose method another module could override counts as one that writes references, as a call to another module does.
- **Visibility.** What a declaration mentions must be seen by all who see the declaration (TH2190). An `override`, and a member that implements one of an interface, takes the visibility of the other when it writes none, and cannot write a narrower one, or for an `override` a different one (TH2191).
- **Extensions** of a type of another module work in the module that declares them; in others, since the third pull request.
- **A load that fails** takes its shared types out of the instance, and gives back to the others the methods that they had. The host can load the modules again once they are right.
- **Not built yet:** the extensions that another module declares, which are not seen; and, with TH2001, generic types and functions of other modules, types that have one in a member that others see, and a default method of an interface of another module called on a struct or an enum. They came with the third pull request, since most of that code has to be compiled in the module that uses it.

Compile cost. On a program of many files that use each other's types (`--stages moduletypes`: 10,194 lines and 361 KiB in all, some files in cycles; each declares a struct, an enum, an interface and a class that derives from that of another file, and makes, compares, matches and keeps in lists those of two others), CoreCLR, with `DOTNET_gcConcurrent=0`, one run on a machine in use, so only the memory is exact:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 11.1 ms | 3,407 bytes |
| Bind, with the order of the modules | 26.1 ms | 2,404 bytes |
| Lower | 9.9 ms | 1,190 bytes |
| Flow analysis | 12.9 ms | 436 bytes |
| Emit | 27.6 ms | 1,269 bytes |

What each line costs in memory does not grow with the program: it is the same, within 2%, for 2,500 and for 40,000 lines. The generated files of one module give the same bytes as before, 38 of 38, and allocate the same. In the program of many files of the first pull request, Bind goes from 770 to 799 bytes per line and the rest stays.

**Third pull request, done (22 Dec 2026):** generic functions and types of other modules, the default methods of their interfaces on structs and enums, and the extensions that they declare.

- **Each module file has the code of the generics that it uses.** Two that use `first<int>` have it twice, and neither depends on what the other has. The alternative, one copy in the module that declares it, would change that file with each new use, and a package cannot change the files of another. The symbols are the same for the whole compilation, and each module maps them to its own copies when it writes the code (`ModuleSymbol.Own`).
- **Generic code is bound with the names of the module that declares it**: its imports, its private functions and its extensions, not those of the module that uses it. What the code needs of the first module is published for its package as `Internal`. Its errors point at that file, and an error that only some type arguments give points at the place that asked for them (TH2159).
- **The types are one for the instance**, as the lists and tuples of the second pull request, by a name with the module: `other::Pool<int>`. A module that only names a class defines it without methods, and the first that makes objects gives them.
- **Static fields of generic types are one for the instance too**, in a shared global. Values that are not constants, and the static constructor, run once: a module that uses the type of another one calls first in its `<init>` a function that gives them, unless a hidden `<ready>` says that it is done. With several scripts, reaching one of these fields takes one instruction more, `ExtGlobPtr`, also in the module of the type.
- **Variance.** An object that one module makes as a `Source<Orc>` is a `Source<Creature>` in another that it does not know. The linker gives the interface to the class. At first the compiler listed in each file which types convert; since the sixth pull request the linker decides it. A call or a test costs what it did.
- **Groups.** Definitions of modules that import each other are checked together, before any copy is made: which need the class of their arguments, and which would grow without end (TH2157), can depend on all of them.
- **Extensions** come with any import of their module, so an import used only for them is used (no TH9013). Two of different modules for the same type and name are ambiguous (TH2022), unless one is nearer; private members of others are not seen.
- **`other.Pool<int>.made`, `other.Result<int>.Ok(1)` and `other.first<int>`** as a value work as they do without the module.
- **Traces** name the module of the code: a failure inside `first<int>` of `other` is `other.first<int>`, with the line of that file, whichever file has the copy.
- **Not built yet:** with modules compiled apart, a change in the body of a generic did not make the files that copied it old, which came with the fifth pull request; and conversions by variance were only known between modules compiled together, until the sixth.

Compile cost. On a program of many files that use each other's generic code (`--stages modulegenerics`: 10,198 lines and 306 KiB in all, some files in cycles; each declares a generic class with a static field, a generic struct and function, an interface with a default method and an extension, and uses those of two others with several types), CoreCLR, with `DOTNET_gcConcurrent=0`, one run:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 7.5 ms | 3,079 bytes |
| Bind, with the order of the modules | 16.3 ms | 2,551 bytes |
| Lower | 5.2 ms | 916 bytes |
| Flow analysis | 5.1 ms | 289 bytes |
| Emit | 14.6 ms | 1,359 bytes |

The 39 generated files of earlier phases give the same modules, byte for byte. Binding allocates 1.3% more in the one of extensions, 1.2% more in the one of generic types and 8% less in the program of the second pull request; emitting allocates 1% more in that last one.

**Fourth pull request, done (22 Dec 2026):** the order of the initial values, by what each one uses, inside a module and among those that import each other.

- **What is ordered:** the values of globals and static fields that are not constants, and the static constructors. `InitialValues` starts from the order of the file, globals first, and moves forward only what something before needs. A file where nothing needs what comes later gives the same module as before.
- **What a value needs** is read from the lowered code that it reaches: the globals that it reads or assigns, itself and in the functions it calls, also of other modules. Assigning counts because the initial value, given later, would overwrite it; a value may assign its own global while it is made, as a constructor that notes the last object does.
- **A static field needs the static constructor of its type too**, for whoever is not of that type: `let a: int = Table.size` sees what the constructor of `Table` left. The values of the type itself go before its constructor.
- **The order is made as it will run.** When a value is looked at, all that goes before it is known. So a call of a function value counts only the functions, of a signature that fits, of values made by then or by the value itself, and a virtual call only the overrides of classes that have had an object. `let list = [start, stop]` does not need what `start` reads; the first value that calls through a function of that type does. Counting every function and every override of the program would be simpler, and would reject correct programs with cycles that never happen. A generator runs where it is resumed.
- **A value that needs itself is TH4005**, with the whole chain, `a → load() → b → a`, and the place of each use; the middle of a very long one is left out. The order is made without recursion, so a file with a chain of thousands of values cannot exhaust the stack.
- **Modules that import each other** are ordered together. The first with something to run has the `<init>` of the group, which calls parts of the others, `<init 1>` and on, published as `Internal`. So the order does not depend on the one in which the host gives the modules.
- **Static fields of a generic type** of another module get their values together, in an order of their own. When that module is in the same cycle, it gives them, and the others only use them.
- **What is not followed:** a function of the host can call the function values that it receives, and that counts; if it calls a method of an object, it does not.
- A crash is gone: a value that used a static field of a generic type of the same module, `let a: int = Conf<int>.m`, stopped the compiler.

Compile cost. Nothing where every value is a constant. Code is gone through when a value first reaches it, and not again once all that it can reach has its value. On a program made only of this (`--stages initial`: 10,920 lines and 248 KiB, 40 files in groups of four that import each other, with 2,800 values and static constructors, most of which need others written later or in another file), CoreCLR, with `DOTNET_gcConcurrent=0`, one run on a machine in use, so only the memory is exact:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 7.7 ms | 2,132 bytes |
| Bind, with the order of the modules | 9.0 ms | 1,167 bytes |
| Lower | 1.8 ms | 372 bytes |
| Flow analysis | 2.8 ms | 233 bytes |
| Order, with the lowering of the values | 4.1 ms | 614 bytes |
| Emit | 11.9 ms | 1,153 bytes |

The 41 generated files of earlier phases give the same modules, byte for byte.

**Fifth pull request, done (23 Dec 2026):** the metadata section, modules compiled against the files of others, and files that know when they are out of date.

- **How to use it.** `Compilation.Create(sources, hostModules, references, options)`. With `CompilationOptions.Metadata`, each file says what others need to be compiled against it; `ModuleReference.From(file)` reads that. A reference can be given to many compilations and is parsed once. Those that nothing imports cost nothing, and a source takes the place of a reference with its name. Without the option the files are the same as before, byte for byte.
- **What is written is the outline of the source**: its declarations as Thrud code, without comments and without the bodies that no other module needs. Generic code, default methods of interfaces, constants and the initial values of fields stay, because they are compiled into whoever uses them. Lines keep their numbers, for errors and traces. The alternatives were a format of its own for symbols and typed trees, which would need a writer and a reader for every kind of node, and the whole source, which is larger, gives away the code of the game and makes every change visible. An outline is bound by the binder that exists, and a test checks that the outline of an outline is itself.
- **What the outline cannot say** goes beside it: which constructors are open, and why, and which functions can run code that they receive (function values, overrides, coroutines). The first is for definite assignment in derived classes; the second, for the order of initial values.
- **Imports that only bodies used are left out**, so the files of those modules are not needed to compile, only to run.
- **Out of date.** Each declaration has a hash of all that others can have of it in their code: the signature with its default values and whether it is open or can run code it receives, the layout and virtual methods of a type and which of its properties are used without a call, the text of what is copied. A file keeps the hashes that it was compiled with, and loading compares them with those that the modules have now. So a change in a constant, an enum value, a default argument, the order of fields or the body of a generic is an error that names it, and a change in an ordinary body, a comment or a new declaration is not. Files of one compilation are compared too, since each can be compiled again alone.
- **What a file depends on is found by names** (`Dependencies`), from those in its source through the modules that each one imports. It can find a declaration that only shares its name with one used: that costs compiling again without need, and never the opposite.
- **Compiling is open** when there are references or metadata: classes that are not sealed or private can have children not seen, so `==` and the text of an object always ask it. Together, the compiler knows when none overrides them.
- **All that is not private to a function gets a name others can import**, since what later modules use is not known. In code of generic types, a mark after `#` tells apart those that would share a name; traces leave it out.
- **Initial values of a type of a reference** are compiled again in each module that uses them, as those of generic types are.
- **Errors in a reference** mean that it was compiled with versions of others that have changed: one error, TH2192, says which file to compile again. A source and a reference that import each other is TH2193.
- Two mistakes of before are fixed: in a cycle of modules, a static field of a generic type did not count what functions of later modules needed; and an instance of a generic class derived from one of `std` called the constructor of another module instead of its own.
- **Not built yet:** conversions by variance between modules compiled apart, and `internal` between packages, which came with the sixth pull request.

The tests of modules, and all the others, also run with each group of modules compiled apart (`THRUD_APART=1`), and give the same results.

Compile cost, on programs of many files that use each other (CoreCLR, one run on a machine in use, so memory is more exact than time):

| | Types of others (80 files, 10,194 lines) | Generic code of others (76 files, 10,198 lines) |
|---|---|---|
| Together, without metadata | 127 ms, 8,541 bytes per line | 139 ms, 8,216 bytes per line |
| Together, with metadata | 144 ms, 10,876 bytes per line | 142 ms, 10,375 bytes per line |
| Only the last group, reading the files it needs | 8.7 ms | 10.1 ms |
| The same again, with the references already read | 4.7 ms | 7.4 ms |
| Size of the files | 940 KB, with metadata 1,331 KB | 928 KB, with metadata 1,434 KB |

These are the worst case, small files where everything uses the others. A single file of 10,014 lines goes from 222 to 266 KB and from 2,450 to 2,629 bytes per line. A third to a half of the growth is the hashes that each file keeps of what it uses. A game that ships its scripts compiled does not need the option.

**Sixth pull request, done (23 Dec 2026):** conversions by variance between modules that no compilation saw together, and packages.

- **Shapes instead of lists.** A file listed, for each interface with `in T` or `out T`, the names of the types that convert to it, which only works if the compiler sees them all. Now it describes what each of those types is (`TypeShapes`): the generic type, each argument with its rule and whether it is nullable or `readonly`, and the classes and interfaces above. The linker (`VariantTypes`) compares the new ones with the known ones, in either order of loading, and forgets them if the load fails. A module without such types has the same file as before.
- **The rules are written twice**, in the compiler (`Binder.KeepsRepresentation`) and in the linker. A test compares them on every pair of 103 types inside seven others, 74,263 pairs, with the modules compiled apart and loaded in both orders. Since phase 12 types that differ in a `readonly` or a `const` inside are types apart here too; before, they were one.
- **Types that ask about themselves**, as `class C: Sink<Sink<C>>`, end at the same depth as in the compiler, and one comparison looks at 20,000 arguments at most.
- **Packages.** `CompilationOptions.Package` says of which one the sources are, and the metadata keeps it. If a reference is of another, what is not `public` there is hidden (TH2194): names in imports and after a module, members, constructors, overloads, extensions, and what a class could override or use to implement an interface. `protected` still reaches the subclasses of any package. When all are of the same one nothing is looked at.
- **A member without a word that implements a `public` interface is public**, as the language says, also a field or an event that does.
- **The linker does not check it**, because the public generic code of a package, compiled into another, uses what is internal in its own.

Compile cost, on a program made of this (`--stages modulevariance`: 10,183 lines in files where each converts objects of the one before), CoreCLR, one run on a machine in use, so memory is more exact than time:

| | Lists of names | Shapes |
|---|---|---|
| Emit | 58 to 62 ms, 5,524 bytes per line | 12 to 13 ms, 1,910 bytes per line |
| Size of the files | 3,205 KB | 845 KB |
| Loading them all, the best of 40 | 9 to 13 ms | 8 to 10 ms |

The lists grew with the square of the program. Comparing still does, in the linker: a program where a thousand classes convert to a thousand interfaces each loads in 155 ms, and took 130 with the lists. The other 42 generated programs give the same modules, byte for byte.

**Seventh pull request, done (23 Dec 2026):** attributes, those of the language and those of a program, and `[module: …]`.

- **`Attribute` is an interface of the library without members**, made only in a file that names it, as `Closeable`. A class of attributes costs nothing in the VM and can have another parent.
- **Those of the language are a table in the compiler** (`LanguageAttributes`), read with the declaration and without the binder, since `[Flags]`, `[Usage]`, `[Obsolete]` and `[MustUse]` matter as soon as something uses it. The ones of parts that do not exist yet, such as `[Inline]` or `[Capability]`, are TH2001.
- **Those of a program are bound in a stage of their own**, after the initial values, when every type and constant is complete. The arguments are bound as a call of the constructor, so names, defaults, conversions and errors are the same, and then turned into data. The call is never emitted.
- **Generic types** declare their attributes once, in the definition: instances skip them. A warning of an obsolete or `[MustUse]` declaration is found by the place of its name, which the instances share.
- **Warnings have names**, which `[Suppress]` takes. They are removed at the end, by their place, so nothing is asked while binding. Without `[Suppress]` or `[Obsolete]` nothing is looked at.
- **Diagnostics:** TH1016, `[module: …]` in another place; TH2195 to TH2201, attributes that are not one, not there, repeated or with other arguments; and the warnings TH9014, `obsolete`, and TH9015, `must-use`.
- **Not built yet (TH2001):** `params` in the constructor of an attribute. Classes of attributes in host modules came with the ninth pull request.

Compile cost, on a generated file (`--stages attributes`: 10,018 lines, 214 KiB; per group a class, an enum and three functions with 11 attributes, 6 of them with arguments) and on the same without them (`--stages attributes-off`, 146 KiB), CoreCLR, with `DOTNET_gcConcurrent=0`, three runs:

| Stage | Attributes | Allocated per line | Without | Allocated per line |
|---|---|---|---|---|
| Parse | 3.9 ms | 1,788 bytes | 2.4 ms | 1,069 bytes |
| Bind | 3.7 to 3.8 ms | 1,050 bytes | 2.3 to 2.4 ms | 750 bytes |
| Lower | 0.5 ms | 206 bytes | 0.5 ms | 206 bytes |
| Flow analysis | 1.0 ms | 161 bytes | 1.0 ms | 161 bytes |
| Emit | 3.9 to 4.0 ms | 674 bytes | 2.9 ms | 490 bytes |

The module goes from 277 to 448 KB, and loads in the same 3.4 ms, since the attributes are only read when asked for. The 42 generated programs without attributes give the same modules, byte for byte, and compile at the same cost.

**Eighth pull request, done (23 Dec 2026):** reflection, with `typeof`, `nameof`, `sizeof`, `alignof` and `Type`.

- **Who pays.** Whether a program reflects is known before binding: some file has the token `typeof` (only those with the word in their text are lexed again), a reference has reflection data, or `CompilationOptions.Reflection`. Otherwise nothing of this runs.
- **`typeof(T)`** reads a hidden global of the module, null until the first time, so after it costs a read and a comparison. For a value of a class that is not sealed, an interface or `any`, an intrinsic asks the object.
- **A generic function with `typeof(T)`** has a copy for each type, as those that test `is T`.
- **`nameof`** binds its path as names, without making code, and `sizeof` and `alignof` are literals, or a value of each instance for a type parameter.
- **`typeof(items[0])`** is read by the parser as a fixed array: the binder turns it into an element when `items` is a value.
- **Attributes as objects.** Each one kept gets a function that makes it, from the call that the binder already had. `attribute<A>()` finds the function and calls it as a function value; `attributes` is a loop that the compiler adds to the module that uses it.
- **The records** are written after the code, when the types that the file has are known. Fields of value types bring the class that holds them as `any`, for `f.read`.
- **Diagnostics:** none new. `Type()` and `HostException()` are TH2091, whose text changed.
- **Literals** were looked for one by one when added to a file, so many cost their square. Now there is a dictionary: the file of texts (`--stages text`) is emitted in 12.5 ms instead of 14.2.
- **Limits:** the `Type` of a generator or a coroutine held in an `any` is `coroutine`; a static field of a generic type that no code uses has no value to read, and `read` throws `InvalidOperationException`; the fields of `Exception` are not listed; attributes do not see type parameters, so `typeof(T)` is not an argument of one.

Speed for each turn of a loop, on CoreCLR. An empty loop takes 2.1 ns in the interpreter and 0.2 ns in IL:

| Case | Interpreter | IL |
|---|---|---|
| `typeof(A)` | 5.0 ns | 0.5 ns |
| `typeof(a) == typeof(B)`, of a class that is not sealed | 15.5 ns | 8.2 ns |
| `typeof(A).fields.length` | 23.9 ns | 11.1 ns |
| `f.read(a)`, a `string` | 11.3 ns | 7.3 ns |
| `f.read(a)`, an `int`, which makes an object | 20.1 ns | 16.2 ns |
| `f.attribute<Range>()`, with its constructor | 42.3 ns | 18.1 ns |

Compile cost, on a generated file (`--stages reflection`: 10,003 lines, 207 KiB; the groups of `--stages attributes` with one more function each, which looks for an attribute in the fields of its class), CoreCLR, with `DOTNET_gcConcurrent=0`, three runs:

| Stage | Time | Allocated per line |
|---|---|---|
| Parse | 3.8 to 3.9 ms | 1,693 bytes |
| Bind | 4.5 ms | 1,127 bytes |
| Lower | 1.4 ms | 496 bytes |
| Flow analysis | 2.3 ms | 262 bytes |
| Emit | 8.0 to 8.7 ms | 1,116 bytes |

The module has 670 KB and loads in 4.8 ms, against 448 KB and 3.5 ms for `--stages attributes`. The first version wrote numbers with a fixed size, and its larger arrays made the GC run a full collection in almost every compilation: emitting took 39 ms. The 45 generated programs that do not reflect give the same modules, byte for byte.

**Ninth pull request, done (23 Dec 2026), the last of the phase:** host modules with Thrud code: functions with bodies, classes, interfaces, globals, events, extensions, generic code and classes of attributes, next to the `extern fn` of the host.

- **Two kinds, told apart by what they have.** A host module with only `extern fn`, constants, and structs and enums of fields and cases is a list of declarations, and works as before: it emits no file, and each script has the types it uses. With anything else it is a module as any other, in which `extern` is allowed: it emits a file, its types are imported from it, and it goes through the same stages as a script. The compiler decides it by looking at the syntax, before binding.
- **Its file** is among the results of the compilation, before those of the scripts that import it, and the host loads it like the others. The host's functions are still registered under the name of the module.
- **Compiled once.** `Compilation.Create([], hostModules)` with `Metadata` gives the files of the host's modules, and the packages are compiled against them ([modules.md](modules.md#compiling-against-a-file)). A file remembers how each `extern fn` that it calls was declared, so a script does not load with a version of the module where it changed.
- **A package of their own.** Host modules see what is internal in each other, and scripts only what is `public` (TH2194), whether compiled together or apart. Their files say it with a name that no other package can have, `<host>`, and `ModuleReference.IsHost` tells it.
- **An `extern fn` is `public` if it says nothing.** `internal extern` and `private extern` keep one for the host's own Thrud code.
- **What a module of declarations keeps:** the other host modules can import what is not `private` in it, and scripts what is `public`, with an error otherwise (TH2185). The fields of its public structs are for all, as in a declaration file.
- **A type in an `extern fn` that scripts see must be `public`** (TH2190), since the function is.
- **A host module only imports host modules** (TH2202), since it is the same for every package.
- **`extern fn`s are not functions of the file**, so they have a list of their own in the symbols of the module, and the attributes kept of one have no function index.
- **Left for phase 13:** `extern` on anything other than a function; a module made of a `.d.thrud` and `.thrud` files, which today are two modules with one name (TH2139); and granting host modules to each package. Until then, `InstanceOptions.AllowedHostModules` is about host functions alone, those that the code of a host module calls included.

Compile cost, on a generated host module of 1,000 classes and 1,000 functions and a script that uses them all (9,000 and 4,000 lines), CoreCLR, with `DOTNET_gcConcurrent=0`, two runs:

| Case | Fastest runs | Allocated |
|---|---|---|
| Both as scripts | 28.1 to 29.2 ms | 43.6 MiB |
| The first as a host module | 29.3 to 29.5 ms | 44.2 MiB |
| The host module compiled before | 17.7 to 18.6 ms | 27.6 MiB |

The times are the sixth fastest of 100: the median moves too much with the collections of the GC. The 45 generated programs without host code give the same modules, byte for byte.

### Phase 12: compile time and immutable values

**Decided 23 Dec 2026:** the phase is built in nine pull requests, each with its tests on the VM and as IL:

1. The type `const T`.
2. `freeze`, and the constraints `T: const I` and `T: readonly I`.
3. `const struct`, `const class`, `const enum` and `const interface`.
4. `const fn` and `const(…)`: the evaluator with its limits, the places that need a constant, and `const assert`.
5. Constants of arrays, lists, maps and sets, in the constant data of the module.
6. `const if` and `const match` inside functions.
7. Constant parameters, also of generic types and functions, and `const for`.
8. Conditional compilation outside functions, `Build`, and the `extern const` of the host.
9. Reflection when compiling.

**First pull request, done (23 Dec 2026):** the type `const T`: its conversions, what is read through it, variance, inference, new collection literals, and tests and casts.

- **A third kind of view**, after `readonly` in strictness, but not in conversions: a `const` converts to `readonly`, and nothing converts to `const` except what holds nothing that can change (`TypeSymbol.Lends` and `CanLendTo`). Types that are always constant have no such view, so `const int` is the symbol `int`.
- **A `readonly class` has a `const` view**, though it has no `readonly` one: it can hold an array that others change.
- **What the code of a program gives is only `readonly`** (decided 23 Dec 2026). `language.md` said that the results of getters were `const`, but a getter or a `readonly fn` can return something that is not part of the object, such as a parameter or a global. What the compiler knows to come from the object keeps the `const`: fields, elements, properties with storage that no subclass can replace, and the library (`FunctionSymbol.SeenThrough`).
- **An object does not know that it is constant**, so a cast or a test cannot say it (TH2203). A generic function that tests for its `T` gives the error where it is used with a `const` type. An instance that needs no test shares its code as before.
- **A literal is made as always and then seen as `const`**: no copy and no instruction. The result of a constructor, which needs to know that it does not keep its arguments elsewhere, comes with `freeze`.
- **The names of types between modules are exact.** `Box<Item>`, `Box<readonly Item>` and `Box<const Item>` were already types apart in one module, but modules compiled apart called them the same, and the linker took one for the other. With `const` that would let a test give as constant something that others change, so the names now say the views of the types inside, and the linker follows the compiler in every pair.
- **The hash of a declaration has the views of its types** ([modules.md](modules.md)), so a module compiled when a parameter was `T` does not load with one that asks for `const T`.
- **Left out:** a constant `Span` of a local fixed array, which the function can still change; and keeping in registers what is read from a constant across calls, which is an optimization for later.

Compile cost. On a generated file (`--stages const`: 10,004 lines, 242 KiB; per group, a class with a list and an array, functions that take it, a list of them and an array as `const`, and one with three constant literals), CoreCLR, with `DOTNET_gcConcurrent=0`, three runs, next to the same file without the word (`--stages const-off`). **Measured 23 Dec 2026:**

| Stage | With `const` | Without | Allocated per line, with and without |
|---|---|---|---|
| Parse | 4.7 to 5.4 ms | 4.5 to 4.7 ms | 1,890 and 1,856 bytes |
| Bind | 4.7 to 5.3 ms | 4.5 to 4.9 ms | 1,246 and 1,178 bytes |
| Lower | 2.3 to 2.5 ms | 2.2 to 2.4 ms | 871 and 847 bytes |
| Flow analysis | 3.7 to 3.9 ms | 3.7 to 3.8 ms | 246 bytes both |
| Emit | 9.0 to 9.4 ms | 8.9 to 9.3 ms | 731 and 723 bytes |

Both files give the same module, byte for byte, and so do the 47 generated programs of earlier parts before and after this one. In files without `const`, binding allocates the same (classes), 11 bytes more per line (generic types) or 37 more (`--stages readonly`, 2.7%).

**Second pull request, done (23 Dec 2026):** `freeze(x)`, and the constraints `T: readonly I` and `T: const I`.

- **A type parameter has the view of its constraints** (`TypeParameterSymbol.View`), so `T` is itself a view, and everything that asks a type for its view works with it. It is the only type that is a view and has no writable form, so what drops views asks for that form instead of whether the type is a view. All the constraints of a parameter have the same view (TH2161).
- **In an instance for a struct**, what a `T` gives keeps the type of the definition: the struct itself could be changed, and a `T` is not.
- **`T: constructor()` does not accept a `const` type**, which it did: a constructor can keep its object.
- **`freeze` is an intrinsic of the runtime** ([vm.md](vm.md#freezing)), which decides with the counts of the objects whether they can be frozen where they are. The compiler only says whether the function gives up its reference: when the argument is a value just made, or a local that nothing reads later on any path, exceptions included. A wrong *no* only costs a copy.
- **Dead references are released before the call.** A register keeps its count until something else uses it, so an object put in a list from a temporary seemed to have another holder. The register allocator writes those releases, since it knows which registers are dead; only functions that call `freeze` this way have them.
- **A struct, a tuple or a nullable value with references** is frozen inside an array of one item, so that what its references share is still shared. A value of a type that is always constant is itself, with no call.
- **Two flags of the type of a map** say whether its hashes, made by the script, are the same for a copy of its keys. They are the only change in modules that do not use `freeze`: of the 48 generated programs, 47 are the same byte for byte, and `equality`, which has such maps, differs only in them.
- **TH2204** is for what cannot be frozen.
- **Left out:** copying a map whose keys are values with objects compared by identity, which needs their hash from the script; and freezing nothing at all, without the call, when the compiler can prove it.

What it costs when running (`--freeze`), CoreCLR, medians in microseconds. **Measured 23 Dec 2026:**

| | VM | IL |
|---|---|---|
| Making a list of 1,000 objects | 16.6 | 6.1 |
| Making it and freezing it where it is | 21.4 | 11.0 |
| Freezing with a copy a list of 1,000 objects | 12.5 | 12.5 |
| The same copy written in Thrud | 21.7 | 7.3 |
| Freezing with a copy an array of 100,000 `int` | 4.2 | 4.2 |
| The same copy written in Thrud, with a lambda | 573.6 | 49.1 |
| 1,000 times, making one object | 12.9 | 6.1 |
| 1,000 times, making one object and freezing it | 27.7 | 18.4 |

Compile cost. On a generated file (`--stages freeze`: 10,018 lines, 208 KiB; per group, a class, a function that fills one and freezes it, one that freezes its parameter and one with `T: const Weighed`), CoreCLR, with `DOTNET_gcConcurrent=0`, three runs, next to the same file with a call of a function instead and without `const` (`--stages freeze-off`). **Measured 23 Dec 2026:**

| Stage | With `freeze` | Without | Allocated per line, with and without |
|---|---|---|---|
| Parse | 3.9 to 4.2 ms | 3.9 to 4.1 ms | 1,620 and 1,606 bytes |
| Bind | 6.4 to 8.8 ms | 6.6 to 8.0 ms | 1,452 and 1,507 bytes |
| Lower | 1.5 to 1.8 ms | 1.6 to 2.0 ms | 524 and 521 bytes |
| Flow analysis | 2.3 to 2.7 ms | 2.5 to 3.1 ms | 209 bytes both |
| Emit | 7.5 to 8.4 ms | 6.6 to 9.1 ms | 743 and 681 bytes |

The 62 bytes more when emitting are mostly the control-flow graph, made again for each function that freezes a local. In the files of earlier parts the stages allocate the same, up to 3 bytes per line more.

### Where the rest of the roadmap fits

The phases replace step 3 of the [roadmap](architecture.md#roadmap) and the language parts of steps 7 and 8. The other steps go between them:

- **Prototype host** (step 4) after phase 5, when structs, arrays and spans exist, with the minimum of phase 13 brought forward: `extern fn` in a host module, without `.d.thrud` files. That is when the cost of crossing to the host is measured, before most of the language is built on it.
- **IL backend and comparison between backends** (step 5) after phase 7, when exceptions exist, since a large part of what can differ between backends is errors. From then on every end-to-end case runs on the VM and on IL.
- **Bindings generator** (step 6) together with phase 13.
