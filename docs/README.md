# Thrud documentation

This folder is the source of truth for the project. Read it before changing the design, and update it in the same commit as the change it describes.

| Document | Contents |
|---|---|
| [architecture.md](architecture.md) | Components, host requirements, memory, VM, security, decisions and roadmap |
| [language.md](language.md) | Language design: syntax, every construct and grammar |
| [language-reference.md](language-reference.md) | Detailed rules of every type, keyword, operator and construct, and the members of the basic types |
| [compiler.md](compiler.md) | Compiler design: pipeline, front end, semantic model, lowering, bytecode emitter, tests, and the plan in phases |
| [diagnostics.md](diagnostics.md) | Every error and warning of the compiler, by code; generated from the code |
| [vm.md](vm.md) | VM and bytecode design: cells, instruction set, frames, calls, objects, errors, limits, module format, IL translation |
| [opcodes.md](opcodes.md) | Every opcode: ID, name, format, operands, semantics and traps |
| [assembly.md](assembly.md) | Text syntax used to write bytecode in tests and benchmarks |
| [modules.md](modules.md) | Modules, imports, linking, attributes and metadata |
| [serialization.md](serialization.md) | Saving and loading script state |
| [benchmarks.md](benchmarks.md) | Benchmark harness, the languages Thrud is compared with (C#, Lua 5.4, LuaJIT) and the latest comparison |

## Rules

- Official documentation lives in this folder and is written in English.
- Artifacts in Spanish are made only when Marc asks for one, as a way to view the content. If an artifact and these documents disagree, these documents win.
- In language.md and language-reference.md every rule is written as final; git history keeps when and why it was decided. In the other documents, mark what is **decided** (with its date) and what is **measured**; everything else is a proposal.
- The documents describe the language and the runtime in neutral terms: no engine or product is named, and integrations with specific hosts are separate extensions.

## Branches

- `develop` is the main development branch. Every new branch starts from it.
- `main` received the initial setup on 16 December 2026.
