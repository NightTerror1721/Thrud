# Thrud assembly text

Last updated 16 December 2026. The assembler (`Thrud.Compiler/Assembly`) turns text into a module file. It exists to write the VM's tests and benchmarks before there is a compiler; it is not the language, and its syntax can change at any time. What each instruction does is in [opcodes.md](opcodes.md).

```text
module test
import host game.heal(handle, i32) -> (bool)

class Node {
  next: ref
  value: i32
}

public fn sum(count: i32) -> (i32) {
  strong head, node          ; owned references: zeroed on entry, released on exit
  var i, total               ; other locals
  LoadK32 i, 0
build:
  New node, Node
  StFld32 i, node, Node.value
  StFldRef head, node, Node.next
  RefMove head, node
  AddK32 i, i, 1
  JmpLtS32 i, count, build
  Mov w0, head               ; w0, w1... are the call window
  Call w0, add_up
  Mov total, w0
  Ret1 total
}
```

One statement or instruction per line; `;` starts a comment. The first line names the module.

## Declarations

| Text | Meaning |
|---|---|
| `import host game.heal(handle, i32) -> (bool)` | Game function, used as `heal`; `as name` at the end gives it another name |
| `import fn lib.add(i32) -> (i32)`, `import type lib.Animal`, `import global lib.score: i32` | Symbols of another module. Pass that module to `Assemble` to use the fields and methods of its types by name |
| `const table = i64 1, 2, 3` | Registers for `LoadConstN`, all of one type |
| `global count: i32 = 7` | Global variable |
| `struct Point { … }`, `class Dog : Animal { … }`, `abstract class`, `interface Pet { … }` | Types. Fields are `name: type`, in lines of their own |
| `array Points = Point` | Array type |
| `init setup` | Function that runs when the module is loaded |
| `fn name(a: i32) -> (ref) { … }`, `co fn` | Function; `co fn` can yield |
| `public` before any of them | Other modules and the game can find it |

Field types are `bool`, `char`, `i8` to `i64`, `u8` to `u64`, `f32`, `f64`, `handle`, `ref`, `weak`, `fn`, or the name of a struct. Inside a class, `virtual name = function` adds a virtual method (without `= function`, an abstract one), `override name = function` replaces it and `impl Interface = f, g` lists the functions of an interface in order. Modules do not store the names of virtual methods, so a class overrides those of another module by slot number: `override 0 = bark`.

## Functions

Before the instructions, a function declares its registers: `strong` and `weak` for the owned areas, `var` for locals, `memory name: type` for locals with an address, and `window n` when the assembler cannot work out the size of the call window (it counts the `wN` in the text and the signatures of direct calls).

Operands are written in the order of opcodes.md:

- Registers by name; `w0`, `w1`… for the window.
- Fields and virtual methods as `Type.member`, or a number.
- `name:` places a label, and jumps use it.
- `Switch r, default, case0, case1…`
- `ElemPtr p, array, i, stride, offset` (the offset is optional).
- `LoadK64 r, 2.5`: with a decimal point it is an `f64`. `LoadK32 r, 2.5` is an `f32`.
- `LoadConstN r, name`
- `try start..end catch Type -> handler, e`: exception handler over the instructions between two labels, with the owned register that receives the exception. `catch any` catches everything. The first one that matches wins.

`Disassembler.Disassemble(module)` prints any module with register numbers instead of names.
