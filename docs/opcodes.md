# Thrud opcodes

Draft, last updated 21 December 2026. 311 opcodes; a test compares this document with the table of the VM. Part of the VM design in [vm.md](vm.md), which explains the reasons; this document is the exact reference.

**Approved 16 December 2026:** Marc accepted this set as the starting point for implementation. Opcodes can still be added or changed when implementation or benchmarks require it; every change is recorded here.

Changes since then: `RefTake`, `WeakMove`, `LdIndWeak` and `StIndWeak` added (there was no way out of the owned area, nor to return a weak reference or reach one in a global or an array); `NewArray` and `NewArrayDyn` charge the budget; `NewDyn` checks its type.

IDs are dense (0, 1, 2…) so that the interpreter's `switch` compiles to a single jump table. They are **not stable** until the module format is frozen at version 1: bytecode is always produced by the compiler of the same version.

## Conventions

**Formats** (see vm.md, *Instruction encoding*): `ABC` = op 16 · A 16 · B 16 · C 16. `ABx` = op 16 · A 16 · Bx 32 (unsigned). `AsBx` = same with signed sBx. `ABsC` = C read as a signed 16-bit value. `Ax` = op 16 · unused 16 · sAx 32 (signed). `+W` = followed by one 8-byte extension word; the instruction then advances `ip` by 2. `—` = no operands.

**Registers.** `r[X]` is the 8-byte register X of the current frame.

- 32-bit values (`i32`, `u32`, `f32`, `bool`, and `i8`/`u8`/`i16`/`u16` kept as valid 32-bit values) live in the low 4 bytes. `w32(A, v)` writes `v` to the low 4 bytes **and zeroes the high 4 bytes**, so a register's content is the same in every backend. Readers ignore the high bytes.
- `wf32(A, v)` is `w32` with the bits of a float. `bits(v)` is the bit pattern of an `f64`.
- `s32(x)`, `u32(x)`, `f32(x)` read the low 4 bytes as signed, unsigned or float; `s64`, `u64`, `f64` read all 8 bytes.
- A `bool` is 0 or 1. Anything else is invalid bytecode.
- Integer types: `i8` `i16` `i32` `i64` `u8` `u16` `u32` `u64`. The small ones are kept as valid 32-bit values (sign- or zero-extended) and use the 32-bit opcodes.
- `char` is a 32-bit Unicode scalar value (0–0x10FFFF, no surrogates) and uses the `u32` opcodes; only `CheckChar` is specific to it.
- `MIN` is the smallest value of the signed type. `>>>` is a logical (unsigned) shift.

**Jumps.** Offsets count instructions (8-byte units, extension words included) relative to the jumping instruction. `jump(off)` does:

```text
if off <= 0:
    budget -= 1 - off          // size of the loop body, including the jump
    if budget < 0: trap(BudgetExhausted)
ip += off
```

A jump with offset 0 therefore still charges 1, so it cannot loop forever. Forward jumps are free. Calls charge the runtime constant `CallCost` = 4, plus 1 for every 8 registers the frame zeroes, and every exception charges 100 (see vm.md, *Limits*).

**References.** Registers that hold references are of three kinds, fixed per register in the function descriptor: *owned strong* and *owned weak* (in the owned area, zeroed on entry, released by `Ret` and by unwinding) and *borrowed* (parameters, call windows, `…RefB` loads and pointers; never released).

- `retain(v)` / `release(v)`: strong count +1 / −1, nothing if `v` is null. At zero the object goes to the pending list.
- `weakRetain` / `weakRelease`: the same on the weak count.
- `own(A, v)`: `old = r[A]; r[A] = v; release(old)`. `ownWeak` uses `weakRelease`.
- `len(p)` is the length field of the object header (offset 12). Object data starts at `p + 16`.
- Field and element instructions do **not** check for null (decided 16 December 2026).

**Traps** stop the call chain, unwind it releasing every owned area, and return to the host. See vm.md, *Errors*.

## Summary

| Family | IDs | Count |
|---|---|---:|
| [Control flow and calls](#control-flow-and-calls) | 0–16 | 17 |
| [Moves and constants](#moves-and-constants) | 17–23 | 7 |
| [32-bit integers](#32-bit-integers) | 24–52 | 29 |
| [64-bit integers](#64-bit-integers) | 53–75 | 23 |
| [32-bit floating point](#32-bit-floating-point) | 76–90 | 15 |
| [64-bit floating point](#64-bit-floating-point) | 91–105 | 15 |
| [Comparisons](#comparisons) | 106–126 | 21 |
| [Compare and jump](#compare-and-jump) | 127–156 | 30 |
| [Conversions](#conversions) | 157–182 | 26 |
| [Globals](#globals) | 183–196 | 14 |
| [Object fields](#object-fields) | 197–212 | 16 |
| [Array elements](#array-elements) | 213–226 | 14 |
| [Through a pointer](#through-a-pointer) | 227–243 | 17 |
| [References and objects](#references-and-objects) | 244–260 | 17 |
| [Inheritance and interfaces](#inheritance-and-interfaces) | 261–266 | 6 |
| [Function values](#function-values) | 267–270 | 4 |
| [Coroutines](#coroutines) | 271–273 | 3 |
| [Modules and generics](#modules-and-generics) | 274–280 | 7 |
| [Views](#views) | 281–282 | 2 |
| [Checked arithmetic and conversions](#checked-arithmetic-and-conversions) | 283–310 | 28 |
| **Total** | 0–310 | **311** |

IDs 311–65535 are reserved. A future `Ext` opcode, a second-level `switch` for rare instructions, would take one of them if the measurements in vm.md ever require it.

## Control flow and calls

Jumps, calls and returns. Every jump with an offset ≤ 0 charges the budget (see conventions).

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 0 `0x0000` | `Nop` | — | — | `—` | — | Does nothing. Padding left by patching; never emitted by the compiler. |
| 1 `0x0001` | `Jmp` | Ax | sAx: offset | `jump(sAx)` | BudgetExhausted | Unconditional jump. |
| 2 `0x0002` | `JmpIf` | AsBx | A: bool · sBx: offset | `if u32(r[A]) != 0: jump(sBx)` | BudgetExhausted | Jumps if the bool in A is true. |
| 3 `0x0003` | `JmpIfNot` | AsBx | A: bool · sBx: offset | `if u32(r[A]) == 0: jump(sBx)` | BudgetExhausted | Jumps if the bool in A is false. |
| 4 `0x0004` | `JmpIfNull` | AsBx | A: reference · sBx: offset | `if r[A] == 0: jump(sBx)` | BudgetExhausted | Jumps if the reference in A is null. Works on strong and weak references, and on host handles (0 = no object). |
| 5 `0x0005` | `JmpIfNotNull` | AsBx | A: reference · sBx: offset | `if r[A] != 0: jump(sBx)` | BudgetExhausted | Jumps if the reference in A is not null. |
| 6 `0x0006` | `Switch` | ABx | A: index (u32) · Bx: jump table constant | `t = K[Bx]; i = u32(r[A]); ip += i < t.count ? t.offset[i] : t.default` | — | Jumps through a table. Out-of-range indexes go to the default target. Every offset in the table must be positive (forward), so Switch never charges the budget. The table lives in the constant section. |
| 7 `0x0007` | `Call` | ABx | A: window start · Bx: function index | `see Calls: push record; base += A; check stack and depth; zero owned area; charge CallCost; ip = entry` | StackOverflow, BudgetExhausted | Calls a Thrud function of the same module. Arguments are at r[A…], results come back at r[A…]. |
| 8 `0x0008` | `CallHost` | ABx | A: window start · Bx: import index | `charge CallCost; s = imports[Bx](ctx, &r[A]); if s != Ok: trap(s)` | HostError, InvalidHandle, BudgetExhausted, any trap the host returns | Calls a game function through the import table resolved at load time. The adapter reads arguments from r[A…] and writes results there. Called through a non-inlined helper that holds the try/catch. A host function may re-enter the VM. |
| 9 `0x0009` | `CallIntrinsic` | ABx | A: window start · Bx: intrinsic id | `s = intrinsics[Bx](inst, &r[A]); if s != Ok: trap(s)` | OutOfMemory, IndexOutOfRange, others listed per intrinsic | Calls a runtime-provided function (math, strings, collections) with the same convention as CallHost. Intrinsics are trusted and do not charge CallCost; long-running ones charge their own cost. |
| 10 `0x000A` | `Ret` | ABC | A: first result · B: result count | `copy r[A..A+B) to r[0..B); release owned area; pop record` | — | Returns B results. Result references must not be in the owned area (the compiler takes them out with RefTake first). |
| 11 `0x000B` | `Ret1` | A | A: result | `r[0] = r[A]; release owned area; pop record` | — | Returns one register. |
| 12 `0x000C` | `Ret0` | — | — | `release owned area; pop record` | — | Returns without results. |
| 13 `0x000D` | `Throw` | ABC | A: exception (owned reference) | `e = r[A]; r[A] = 0; unwind(e)` | the thrown exception | Throws an exception object: searches the handler tables from the current instruction outward and continues at the first handler whose type matches. Ownership of the exception moves to the unwinder. Frames left behind release their owned areas. If no handler matches, the host receives Status.Exception with the object. |
| 14 `0x000E` | `Rethrow` | ABC | A: exception (owned reference) | `e = r[A]; r[A] = 0; unwind(e), keeping its original stack trace` | the rethrown exception | Rethrows the exception being handled; used by catch-all handlers that implement finally and by throw; inside catch. |
| 15 `0x000F` | `Panic` | ABx | Bx: message constant or 0xFFFFFFFF | `abort(Panic, K[Bx])` | Panic (uncatchable) | Stops the script with an uncatchable error (failed assert, unreachable code). |
| 16 `0x0010` | `Break` | — | — | `notify debugger; then run the original instruction` | — | Breakpoint. Only exists in the debug copy of the code. Never in a module file; the debugger patches it in. |

## Moves and constants

Copies between registers and constant loads. None of them touch reference counts.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 17 `0x0011` | `Mov` | ABC | A: destination · B: source | `r[A] = r[B]` | — | Copies one register. Not for owned references: use RefCopy or RefMove. |
| 18 `0x0012` | `MovN` | ABC | A: destination · B: source · C: count | `copy r[B..B+C) to r[A..A+C) (as memmove)` | — | Copies C consecutive registers (flattened structs). Ranges may overlap. Not for owned references. |
| 19 `0x0013` | `ZeroN` | ABC | A: first · B: count | `r[A..A+B) = 0` | — | Sets B registers to zero. |
| 20 `0x0014` | `LoadK32` | ABx | A: destination · Bx: 32-bit pattern | `w32(A, Bx)` | — | Loads a 32-bit constant: i32, u32, f32 bits, bool or small integer. |
| 21 `0x0015` | `LoadKS64` | AsBx | A: destination · sBx: value | `r[A] = (i64)sBx` | — | Loads an i64/u64 constant that fits in 32 signed bits. |
| 22 `0x0016` | `LoadK64` | A+W | A: destination · W: 64-bit pattern | `r[A] = W` | — | Loads any 64-bit constant (i64, u64, f64) from the extension word. |
| 23 `0x0017` | `LoadConstN` | ABC | A: destination · B: constant index · C: count | `copy K[B] (C registers) to r[A..A+C)` | — | Loads a flattened struct constant. |

## 32-bit integers

Shared by signed and unsigned types except where the suffix S/U says otherwise. Overflow wraps. Results are written with w32. i8, u8, i16 and u16 use these opcodes on their 32-bit form, followed by a Wrap where the result can leave the range; shift counts on them are masked to their width by the compiler (constant counts at compile time, otherwise with AndK32).

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 24 `0x0018` | `Add32` | ABC | A · B · C | `w32(A, u32(r[B]) + u32(r[C]))` | — | Addition, wrapping. |
| 25 `0x0019` | `Sub32` | ABC | A · B · C | `w32(A, u32(r[B]) - u32(r[C]))` | — | Subtraction, wrapping. |
| 26 `0x001A` | `Mul32` | ABC | A · B · C | `w32(A, u32(r[B]) * u32(r[C]))` | — | Multiplication, wrapping. |
| 27 `0x001B` | `DivS32` | ABC | A · B: dividend · C: divisor | `if s32(r[C]) == 0: trap(DivideByZero); if s32(r[B]) == MIN && s32(r[C]) == -1: trap(Overflow); w32(A, s32(r[B]) / s32(r[C]))` | DivideByZero, Overflow | Signed division, rounding toward zero. |
| 28 `0x001C` | `DivU32` | ABC | A · B: dividend · C: divisor | `if u32(r[C]) == 0: trap(DivideByZero); w32(A, u32(r[B]) / u32(r[C]))` | DivideByZero | Unsigned division. |
| 29 `0x001D` | `DivS8` | ABC | A · B: dividend · C: divisor | `if s32(r[C]) == 0: trap(DivideByZero); if s32(r[B]) == -128 && s32(r[C]) == -1: trap(Overflow); w32(A, s32(r[B]) / s32(r[C]))` | DivideByZero, Overflow | Signed division of i8 values (kept as valid i32), with the i8 overflow check. Needed because -128 / -1 does not overflow in 32 bits. Unsigned small types use DivU32 directly. |
| 30 `0x001E` | `DivS16` | ABC | A · B: dividend · C: divisor | `if s32(r[C]) == 0: trap(DivideByZero); if s32(r[B]) == -32768 && s32(r[C]) == -1: trap(Overflow); w32(A, s32(r[B]) / s32(r[C]))` | DivideByZero, Overflow | Signed division of i16 values (kept as valid i32), with the i16 overflow check. Needed because -32768 / -1 does not overflow in 32 bits. Unsigned small types use DivU32 directly. |
| 31 `0x001F` | `RemS32` | ABC | A · B · C | `if s32(r[C]) == 0: trap(DivideByZero); w32(A, s32(r[C]) == -1 ? 0 : s32(r[B]) % s32(r[C]))` | DivideByZero | Signed remainder; the sign follows the dividend. MIN % -1 gives 0 instead of trapping (.NET would throw; the VM and IL check it explicitly). |
| 32 `0x0020` | `RemU32` | ABC | A · B · C | `if u32(r[C]) == 0: trap(DivideByZero); w32(A, u32(r[B]) % u32(r[C]))` | DivideByZero | Unsigned remainder. |
| 33 `0x0021` | `And32` | ABC | A · B · C | `w32(A, u32(r[B]) & u32(r[C]))` | — | Bitwise and. Also used on bools. |
| 34 `0x0022` | `Or32` | ABC | A · B · C | `w32(A, u32(r[B]) \| u32(r[C]))` | — | Bitwise or. Also used on bools. |
| 35 `0x0023` | `Xor32` | ABC | A · B · C | `w32(A, u32(r[B]) ^ u32(r[C]))` | — | Bitwise xor. Also used on bools. |
| 36 `0x0024` | `Shl32` | ABC | A · B: value · C: count | `w32(A, u32(r[B]) << (u32(r[C]) & 31))` | — | Shift left; count masked. |
| 37 `0x0025` | `ShrS32` | ABC | A · B: value · C: count | `w32(A, s32(r[B]) >> (u32(r[C]) & 31))` | — | Arithmetic shift right (keeps sign). |
| 38 `0x0026` | `ShrU32` | ABC | A · B: value · C: count | `w32(A, u32(r[B]) >>> (u32(r[C]) & 31))` | — | Logical shift right (fills with zeros). |
| 39 `0x0027` | `Neg32` | ABC | A · B | `w32(A, 0 - u32(r[B]))` | — | Negation, wrapping (−MIN = MIN). |
| 40 `0x0028` | `Not32` | ABC | A · B | `w32(A, ~u32(r[B]))` | — | Bitwise not. |
| 41 `0x0029` | `AddK32` | ABC | A · B · sC: constant | `w32(A, u32(r[B]) + (i32)sC)` | — | Adds a constant (also subtracts, with a negative one), from 16 signed bits. |
| 42 `0x002A` | `MulK32` | ABC | A · B · sC: constant | `w32(A, u32(r[B]) * (i32)sC)` | — | Multiplies by a constant, from 16 signed bits. |
| 43 `0x002B` | `AndK32` | ABC | A · B · sC: constant | `w32(A, u32(r[B]) & (i32)sC)` | — | And with a constant, from 16 signed bits. |
| 44 `0x002C` | `OrK32` | ABC | A · B · sC: constant | `w32(A, u32(r[B]) \| (i32)sC)` | — | Or with a constant, from 16 signed bits. |
| 45 `0x002D` | `XorK32` | ABC | A · B · sC: constant | `w32(A, u32(r[B]) ^ (i32)sC)` | — | Xor with a constant, from 16 signed bits. |
| 46 `0x002E` | `ShlK32` | ABC | A · B · C: count | `w32(A, u32(r[B]) << (C & 31))` | — | Shift left by a constant. |
| 47 `0x002F` | `ShrSK32` | ABC | A · B · C: count | `w32(A, s32(r[B]) >> (C & 31))` | — | Arithmetic shift right by a constant. |
| 48 `0x0030` | `ShrUK32` | ABC | A · B · C: count | `w32(A, u32(r[B]) >>> (C & 31))` | — | Logical shift right by a constant. |
| 49 `0x0031` | `Wrap8S` | ABC | A · B | `w32(A, (i8)u32(r[B]))` | — | Truncates to signed 8-bit and extends back to 32 bits. Emitted only where a small-integer result can leave its range. |
| 50 `0x0032` | `Wrap8U` | ABC | A · B | `w32(A, (u8)u32(r[B]))` | — | Truncates to unsigned 8-bit and extends back to 32 bits. Emitted only where a small-integer result can leave its range. |
| 51 `0x0033` | `Wrap16S` | ABC | A · B | `w32(A, (i16)u32(r[B]))` | — | Truncates to signed 16-bit and extends back to 32 bits. Emitted only where a small-integer result can leave its range. |
| 52 `0x0034` | `Wrap16U` | ABC | A · B | `w32(A, (u16)u32(r[B]))` | — | Truncates to unsigned 16-bit and extends back to 32 bits. Emitted only where a small-integer result can leave its range. |

## 64-bit integers

Shared by signed and unsigned types except where the suffix S/U says otherwise. Overflow wraps.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 53 `0x0035` | `Add64` | ABC | A · B · C | `r[A] = u64(r[B]) + u64(r[C])` | — | Addition, wrapping. |
| 54 `0x0036` | `Sub64` | ABC | A · B · C | `r[A] = u64(r[B]) - u64(r[C])` | — | Subtraction, wrapping. |
| 55 `0x0037` | `Mul64` | ABC | A · B · C | `r[A] = u64(r[B]) * u64(r[C])` | — | Multiplication, wrapping. |
| 56 `0x0038` | `DivS64` | ABC | A · B: dividend · C: divisor | `if s64(r[C]) == 0: trap(DivideByZero); if s64(r[B]) == MIN && s64(r[C]) == -1: trap(Overflow); r[A] = s64(r[B]) / s64(r[C])` | DivideByZero, Overflow | Signed division, rounding toward zero. |
| 57 `0x0039` | `DivU64` | ABC | A · B: dividend · C: divisor | `if u64(r[C]) == 0: trap(DivideByZero); r[A] = u64(r[B]) / u64(r[C])` | DivideByZero | Unsigned division. |
| 58 `0x003A` | `RemS64` | ABC | A · B · C | `if s64(r[C]) == 0: trap(DivideByZero); r[A] = s64(r[C]) == -1 ? 0 : s64(r[B]) % s64(r[C])` | DivideByZero | Signed remainder; the sign follows the dividend. MIN % -1 gives 0 instead of trapping (.NET would throw; the VM and IL check it explicitly). |
| 59 `0x003B` | `RemU64` | ABC | A · B · C | `if u64(r[C]) == 0: trap(DivideByZero); r[A] = u64(r[B]) % u64(r[C])` | DivideByZero | Unsigned remainder. |
| 60 `0x003C` | `And64` | ABC | A · B · C | `r[A] = u64(r[B]) & u64(r[C])` | — | Bitwise and. Also used on bools. |
| 61 `0x003D` | `Or64` | ABC | A · B · C | `r[A] = u64(r[B]) \| u64(r[C])` | — | Bitwise or. Also used on bools. |
| 62 `0x003E` | `Xor64` | ABC | A · B · C | `r[A] = u64(r[B]) ^ u64(r[C])` | — | Bitwise xor. Also used on bools. |
| 63 `0x003F` | `Shl64` | ABC | A · B: value · C: count | `r[A] = u64(r[B]) << (u64(r[C]) & 63)` | — | Shift left; count masked. |
| 64 `0x0040` | `ShrS64` | ABC | A · B: value · C: count | `r[A] = s64(r[B]) >> (u64(r[C]) & 63)` | — | Arithmetic shift right (keeps sign). |
| 65 `0x0041` | `ShrU64` | ABC | A · B: value · C: count | `r[A] = u64(r[B]) >>> (u64(r[C]) & 63)` | — | Logical shift right (fills with zeros). |
| 66 `0x0042` | `Neg64` | ABC | A · B | `r[A] = 0 - u64(r[B])` | — | Negation, wrapping (−MIN = MIN). |
| 67 `0x0043` | `Not64` | ABC | A · B | `r[A] = ~u64(r[B])` | — | Bitwise not. |
| 68 `0x0044` | `AddK64` | ABC | A · B · sC: constant | `r[A] = u64(r[B]) + (i64)sC` | — | Adds a constant (also subtracts, with a negative one), from 16 signed bits. |
| 69 `0x0045` | `MulK64` | ABC | A · B · sC: constant | `r[A] = u64(r[B]) * (i64)sC` | — | Multiplies by a constant, from 16 signed bits. |
| 70 `0x0046` | `AndK64` | ABC | A · B · sC: constant | `r[A] = u64(r[B]) & (i64)sC` | — | And with a constant, from 16 signed bits. |
| 71 `0x0047` | `OrK64` | ABC | A · B · sC: constant | `r[A] = u64(r[B]) \| (i64)sC` | — | Or with a constant, from 16 signed bits. |
| 72 `0x0048` | `XorK64` | ABC | A · B · sC: constant | `r[A] = u64(r[B]) ^ (i64)sC` | — | Xor with a constant, from 16 signed bits. |
| 73 `0x0049` | `ShlK64` | ABC | A · B · C: count | `r[A] = u64(r[B]) << (C & 63)` | — | Shift left by a constant. |
| 74 `0x004A` | `ShrSK64` | ABC | A · B · C: count | `r[A] = s64(r[B]) >> (C & 63)` | — | Arithmetic shift right by a constant. |
| 75 `0x004B` | `ShrUK64` | ABC | A · B · C: count | `r[A] = u64(r[B]) >>> (C & 63)` | — | Logical shift right by a constant. |

## 32-bit floating point

IEEE 754 binary32, round to nearest even, computed at exactly 32 bits. No traps: division by zero gives ±∞ or NaN.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 76 `0x004C` | `AddF32` | ABC | A · B · C | `wf32(A, f32(r[B]) + f32(r[C]))` | — | Addition. |
| 77 `0x004D` | `SubF32` | ABC | A · B · C | `wf32(A, f32(r[B]) - f32(r[C]))` | — | Subtraction. |
| 78 `0x004E` | `MulF32` | ABC | A · B · C | `wf32(A, f32(r[B]) * f32(r[C]))` | — | Multiplication. |
| 79 `0x004F` | `DivF32` | ABC | A · B · C | `wf32(A, f32(r[B]) / f32(r[C]))` | — | Division. |
| 80 `0x0050` | `RemF32` | ABC | A · B · C | `wf32(A, fmod(f32(r[B]), f32(r[C])))` | — | Remainder truncated toward zero (C# %). |
| 81 `0x0051` | `NegF32` | ABC | A · B | `wf32(A, -f32(r[B]))` | — | Negation (flips the sign bit, also for NaN and 0). |
| 82 `0x0052` | `AbsF32` | ABC | A · B | `wf32(A, abs(f32(r[B])))` | — | Absolute value. |
| 83 `0x0053` | `SqrtF32` | ABC | A · B | `wf32(A, sqrt(f32(r[B])))` | — | Square root (correctly rounded; NaN for negatives). |
| 84 `0x0054` | `MinF32` | ABC | A · B · C | `wf32(A, min(f32(r[B]), f32(r[C])))` | — | Minimum; NaN if either is NaN; −0 < +0. |
| 85 `0x0055` | `MaxF32` | ABC | A · B · C | `wf32(A, max(f32(r[B]), f32(r[C])))` | — | Maximum; NaN if either is NaN; −0 < +0. |
| 86 `0x0056` | `FloorF32` | ABC | A · B | `wf32(A, floor(f32(r[B])))` | — | Rounds toward −∞. |
| 87 `0x0057` | `CeilF32` | ABC | A · B | `wf32(A, ceil(f32(r[B])))` | — | Rounds toward +∞. |
| 88 `0x0058` | `RoundF32` | ABC | A · B | `wf32(A, roundEven(f32(r[B])))` | — | Rounds to nearest, ties to even. |
| 89 `0x0059` | `TruncF32` | ABC | A · B | `wf32(A, trunc(f32(r[B])))` | — | Rounds toward zero. |
| 90 `0x005A` | `FmaF32` | ABC | A: addend and destination · B · C | `wf32(A, fma(f32(r[B]), f32(r[C]), f32(r[A])))` | — | Fused multiply-add with a single rounding: A = B × C + A. Only when the script asks for it; a * b + c is never fused implicitly. |

## 64-bit floating point

IEEE 754 binary64, round to nearest even, computed at exactly 64 bits. No traps: division by zero gives ±∞ or NaN.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 91 `0x005B` | `AddF64` | ABC | A · B · C | `r[A] = bits(f64(r[B]) + f64(r[C]))` | — | Addition. |
| 92 `0x005C` | `SubF64` | ABC | A · B · C | `r[A] = bits(f64(r[B]) - f64(r[C]))` | — | Subtraction. |
| 93 `0x005D` | `MulF64` | ABC | A · B · C | `r[A] = bits(f64(r[B]) * f64(r[C]))` | — | Multiplication. |
| 94 `0x005E` | `DivF64` | ABC | A · B · C | `r[A] = bits(f64(r[B]) / f64(r[C]))` | — | Division. |
| 95 `0x005F` | `RemF64` | ABC | A · B · C | `r[A] = bits(fmod(f64(r[B]), f64(r[C])))` | — | Remainder truncated toward zero (C# %). |
| 96 `0x0060` | `NegF64` | ABC | A · B | `r[A] = bits(-f64(r[B]))` | — | Negation (flips the sign bit, also for NaN and 0). |
| 97 `0x0061` | `AbsF64` | ABC | A · B | `r[A] = bits(abs(f64(r[B])))` | — | Absolute value. |
| 98 `0x0062` | `SqrtF64` | ABC | A · B | `r[A] = bits(sqrt(f64(r[B])))` | — | Square root (correctly rounded; NaN for negatives). |
| 99 `0x0063` | `MinF64` | ABC | A · B · C | `r[A] = bits(min(f64(r[B]), f64(r[C])))` | — | Minimum; NaN if either is NaN; −0 < +0. |
| 100 `0x0064` | `MaxF64` | ABC | A · B · C | `r[A] = bits(max(f64(r[B]), f64(r[C])))` | — | Maximum; NaN if either is NaN; −0 < +0. |
| 101 `0x0065` | `FloorF64` | ABC | A · B | `r[A] = bits(floor(f64(r[B])))` | — | Rounds toward −∞. |
| 102 `0x0066` | `CeilF64` | ABC | A · B | `r[A] = bits(ceil(f64(r[B])))` | — | Rounds toward +∞. |
| 103 `0x0067` | `RoundF64` | ABC | A · B | `r[A] = bits(roundEven(f64(r[B])))` | — | Rounds to nearest, ties to even. |
| 104 `0x0068` | `TruncF64` | ABC | A · B | `r[A] = bits(trunc(f64(r[B])))` | — | Rounds toward zero. |
| 105 `0x0069` | `FmaF64` | ABC | A: addend and destination · B · C | `r[A] = bits(fma(f64(r[B]), f64(r[C]), f64(r[A])))` | — | Fused multiply-add with a single rounding: A = B × C + A. Only when the script asks for it; a * b + c is never fused implicitly. |

## Comparisons

Write a bool (0 or 1, with w32). Greater-than forms are emitted with swapped operands. Any float comparison with NaN is false except Ne.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 106 `0x006A` | `Eq32` | ABC | A: bool · B · C | `w32(A, u32(r[B]) == u32(r[C]) ? 1 : 0)` | — | Equal (signed or unsigned, also bools and handles for 64). |
| 107 `0x006B` | `Ne32` | ABC | A: bool · B · C | `w32(A, u32(r[B]) != u32(r[C]) ? 1 : 0)` | — | Not equal. |
| 108 `0x006C` | `LtS32` | ABC | A: bool · B · C | `w32(A, s32(r[B]) < s32(r[C]) ? 1 : 0)` | — | Signed less than. |
| 109 `0x006D` | `LeS32` | ABC | A: bool · B · C | `w32(A, s32(r[B]) <= s32(r[C]) ? 1 : 0)` | — | Signed less or equal. |
| 110 `0x006E` | `LtU32` | ABC | A: bool · B · C | `w32(A, u32(r[B]) < u32(r[C]) ? 1 : 0)` | — | Unsigned less than. |
| 111 `0x006F` | `LeU32` | ABC | A: bool · B · C | `w32(A, u32(r[B]) <= u32(r[C]) ? 1 : 0)` | — | Unsigned less or equal. |
| 112 `0x0070` | `Eq64` | ABC | A: bool · B · C | `w32(A, u64(r[B]) == u64(r[C]) ? 1 : 0)` | — | Equal (signed or unsigned, also bools and handles for 64). |
| 113 `0x0071` | `Ne64` | ABC | A: bool · B · C | `w32(A, u64(r[B]) != u64(r[C]) ? 1 : 0)` | — | Not equal. |
| 114 `0x0072` | `LtS64` | ABC | A: bool · B · C | `w32(A, s64(r[B]) < s64(r[C]) ? 1 : 0)` | — | Signed less than. |
| 115 `0x0073` | `LeS64` | ABC | A: bool · B · C | `w32(A, s64(r[B]) <= s64(r[C]) ? 1 : 0)` | — | Signed less or equal. |
| 116 `0x0074` | `LtU64` | ABC | A: bool · B · C | `w32(A, u64(r[B]) < u64(r[C]) ? 1 : 0)` | — | Unsigned less than. |
| 117 `0x0075` | `LeU64` | ABC | A: bool · B · C | `w32(A, u64(r[B]) <= u64(r[C]) ? 1 : 0)` | — | Unsigned less or equal. |
| 118 `0x0076` | `EqF32` | ABC | A: bool · B · C | `w32(A, f32(r[B]) == f32(r[C]) ? 1 : 0)` | — | Equal; false with NaN; −0 == +0. |
| 119 `0x0077` | `NeF32` | ABC | A: bool · B · C | `w32(A, !(f32(r[B]) == f32(r[C])) ? 1 : 0)` | — | Not equal; true with NaN. |
| 120 `0x0078` | `LtF32` | ABC | A: bool · B · C | `w32(A, f32(r[B]) < f32(r[C]) ? 1 : 0)` | — | Less than; false with NaN. |
| 121 `0x0079` | `LeF32` | ABC | A: bool · B · C | `w32(A, f32(r[B]) <= f32(r[C]) ? 1 : 0)` | — | Less or equal; false with NaN. |
| 122 `0x007A` | `EqF64` | ABC | A: bool · B · C | `w32(A, f64(r[B]) == f64(r[C]) ? 1 : 0)` | — | Equal; false with NaN; −0 == +0. |
| 123 `0x007B` | `NeF64` | ABC | A: bool · B · C | `w32(A, !(f64(r[B]) == f64(r[C])) ? 1 : 0)` | — | Not equal; true with NaN. |
| 124 `0x007C` | `LtF64` | ABC | A: bool · B · C | `w32(A, f64(r[B]) < f64(r[C]) ? 1 : 0)` | — | Less than; false with NaN. |
| 125 `0x007D` | `LeF64` | ABC | A: bool · B · C | `w32(A, f64(r[B]) <= f64(r[C]) ? 1 : 0)` | — | Less or equal; false with NaN. |
| 126 `0x007E` | `NotB` | ABC | A: bool · B: bool | `w32(A, u32(r[B]) ^ 1)` | — | Logical not of a bool. |

## Compare and jump

Fused comparison and jump; sC is a signed 16-bit offset. Longer jumps use a comparison plus JmpIf. Integer negations are emitted by swapping operands; floats have explicit NotLt/NotLe forms because !(a < b) is not b <= a when there is a NaN.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 127 `0x007F` | `JmpEq32` | ABsC | A · B · sC: offset | `if u32(r[A]) == u32(r[B]): jump(sC)` | BudgetExhausted | Jumps if A and B are equal. |
| 128 `0x0080` | `JmpNe32` | ABsC | A · B · sC: offset | `if u32(r[A]) != u32(r[B]): jump(sC)` | BudgetExhausted | Jumps if A and B are not equal. |
| 129 `0x0081` | `JmpLtS32` | ABsC | A · B · sC: offset | `if s32(r[A]) < s32(r[B]): jump(sC)` | BudgetExhausted | Jumps if A is less than (signed) B. |
| 130 `0x0082` | `JmpLeS32` | ABsC | A · B · sC: offset | `if s32(r[A]) <= s32(r[B]): jump(sC)` | BudgetExhausted | Jumps if A is less or equal (signed) B. |
| 131 `0x0083` | `JmpLtU32` | ABsC | A · B · sC: offset | `if u32(r[A]) < u32(r[B]): jump(sC)` | BudgetExhausted | Jumps if A is less than (unsigned) B. |
| 132 `0x0084` | `JmpLeU32` | ABsC | A · B · sC: offset | `if u32(r[A]) <= u32(r[B]): jump(sC)` | BudgetExhausted | Jumps if A is less or equal (unsigned) B. |
| 133 `0x0085` | `JmpEqK32` | ABsC | A · sB: constant · sC: offset | `if s32(r[A]) == sB: jump(sC)` | BudgetExhausted | Jumps if A is equal to the signed 16-bit constant sB. Gt and Ge exist here because a constant operand cannot be swapped. |
| 134 `0x0086` | `JmpNeK32` | ABsC | A · sB: constant · sC: offset | `if s32(r[A]) != sB: jump(sC)` | BudgetExhausted | Jumps if A is not equal to the signed 16-bit constant sB. Gt and Ge exist here because a constant operand cannot be swapped. |
| 135 `0x0087` | `JmpLtSK32` | ABsC | A · sB: constant · sC: offset | `if s32(r[A]) < sB: jump(sC)` | BudgetExhausted | Jumps if A is less than the signed 16-bit constant sB. Gt and Ge exist here because a constant operand cannot be swapped. |
| 136 `0x0088` | `JmpLeSK32` | ABsC | A · sB: constant · sC: offset | `if s32(r[A]) <= sB: jump(sC)` | BudgetExhausted | Jumps if A is less or equal to the signed 16-bit constant sB. Gt and Ge exist here because a constant operand cannot be swapped. |
| 137 `0x0089` | `JmpGtSK32` | ABsC | A · sB: constant · sC: offset | `if s32(r[A]) > sB: jump(sC)` | BudgetExhausted | Jumps if A is greater than the signed 16-bit constant sB. Gt and Ge exist here because a constant operand cannot be swapped. |
| 138 `0x008A` | `JmpGeSK32` | ABsC | A · sB: constant · sC: offset | `if s32(r[A]) >= sB: jump(sC)` | BudgetExhausted | Jumps if A is greater or equal to the signed 16-bit constant sB. Gt and Ge exist here because a constant operand cannot be swapped. |
| 139 `0x008B` | `JmpEq64` | ABsC | A · B · sC: offset | `if u64(r[A]) == u64(r[B]): jump(sC)` | BudgetExhausted | Jumps if A and B are equal. |
| 140 `0x008C` | `JmpNe64` | ABsC | A · B · sC: offset | `if u64(r[A]) != u64(r[B]): jump(sC)` | BudgetExhausted | Jumps if A and B are not equal. |
| 141 `0x008D` | `JmpLtS64` | ABsC | A · B · sC: offset | `if s64(r[A]) < s64(r[B]): jump(sC)` | BudgetExhausted | Jumps if A is less than (signed) B. |
| 142 `0x008E` | `JmpLeS64` | ABsC | A · B · sC: offset | `if s64(r[A]) <= s64(r[B]): jump(sC)` | BudgetExhausted | Jumps if A is less or equal (signed) B. |
| 143 `0x008F` | `JmpLtU64` | ABsC | A · B · sC: offset | `if u64(r[A]) < u64(r[B]): jump(sC)` | BudgetExhausted | Jumps if A is less than (unsigned) B. |
| 144 `0x0090` | `JmpLeU64` | ABsC | A · B · sC: offset | `if u64(r[A]) <= u64(r[B]): jump(sC)` | BudgetExhausted | Jumps if A is less or equal (unsigned) B. |
| 145 `0x0091` | `JmpEqF32` | ABsC | A · B · sC: offset | `if f32(r[A]) == f32(r[B]): jump(sC)` | BudgetExhausted | Jumps if A == B (false with NaN). |
| 146 `0x0092` | `JmpNeF32` | ABsC | A · B · sC: offset | `if !(f32(r[A]) == f32(r[B])): jump(sC)` | BudgetExhausted | Jumps if A != B (true with NaN). |
| 147 `0x0093` | `JmpLtF32` | ABsC | A · B · sC: offset | `if f32(r[A]) < f32(r[B]): jump(sC)` | BudgetExhausted | Jumps if A < B. |
| 148 `0x0094` | `JmpLeF32` | ABsC | A · B · sC: offset | `if f32(r[A]) <= f32(r[B]): jump(sC)` | BudgetExhausted | Jumps if A ≤ B. |
| 149 `0x0095` | `JmpNotLtF32` | ABsC | A · B · sC: offset | `if !(f32(r[A]) < f32(r[B])): jump(sC)` | BudgetExhausted | Jumps if not A < B (true with NaN). |
| 150 `0x0096` | `JmpNotLeF32` | ABsC | A · B · sC: offset | `if !(f32(r[A]) <= f32(r[B])): jump(sC)` | BudgetExhausted | Jumps if not A ≤ B (true with NaN). |
| 151 `0x0097` | `JmpEqF64` | ABsC | A · B · sC: offset | `if f64(r[A]) == f64(r[B]): jump(sC)` | BudgetExhausted | Jumps if A == B (false with NaN). |
| 152 `0x0098` | `JmpNeF64` | ABsC | A · B · sC: offset | `if !(f64(r[A]) == f64(r[B])): jump(sC)` | BudgetExhausted | Jumps if A != B (true with NaN). |
| 153 `0x0099` | `JmpLtF64` | ABsC | A · B · sC: offset | `if f64(r[A]) < f64(r[B]): jump(sC)` | BudgetExhausted | Jumps if A < B. |
| 154 `0x009A` | `JmpLeF64` | ABsC | A · B · sC: offset | `if f64(r[A]) <= f64(r[B]): jump(sC)` | BudgetExhausted | Jumps if A ≤ B. |
| 155 `0x009B` | `JmpNotLtF64` | ABsC | A · B · sC: offset | `if !(f64(r[A]) < f64(r[B])): jump(sC)` | BudgetExhausted | Jumps if not A < B (true with NaN). |
| 156 `0x009C` | `JmpNotLeF64` | ABsC | A · B · sC: offset | `if !(f64(r[A]) <= f64(r[B])): jump(sC)` | BudgetExhausted | Jumps if not A ≤ B (true with NaN). |

## Conversions

Change of representation between numeric types. Float to integer saturates and NaN gives 0. Conversions between types of the same width and kind (i32 ↔ u32, bit reinterpretation) need no instruction.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 157 `0x009D` | `ExtS32To64` | ABC | A · B | `r[A] = (i64)s32(r[B])` | — | Sign-extends a 32-bit integer to 64 bits. |
| 158 `0x009E` | `ExtU32To64` | ABC | A · B | `r[A] = (u64)u32(r[B])` | — | Zero-extends a 32-bit integer to 64 bits. |
| 159 `0x009F` | `Wrap64To32` | ABC | A · B | `w32(A, (u32)r[B])` | — | Keeps the low 32 bits of a 64-bit integer. |
| 160 `0x00A0` | `ConvS32ToF32` | ABC | A · B | `wf32(A, (f32)s32(r[B]))` | — | Signed 32-bit integer to f32, round to nearest even. |
| 161 `0x00A1` | `ConvS32ToF64` | ABC | A · B | `r[A] = bits((f64)s32(r[B]))` | — | Signed 32-bit integer to f64, round to nearest even. |
| 162 `0x00A2` | `ConvU32ToF32` | ABC | A · B | `wf32(A, (f32)u32(r[B]))` | — | Unsigned 32-bit integer to f32, round to nearest even. |
| 163 `0x00A3` | `ConvU32ToF64` | ABC | A · B | `r[A] = bits((f64)u32(r[B]))` | — | Unsigned 32-bit integer to f64, round to nearest even. |
| 164 `0x00A4` | `ConvS64ToF32` | ABC | A · B | `wf32(A, (f32)s64(r[B]))` | — | Signed 64-bit integer to f32, round to nearest even. |
| 165 `0x00A5` | `ConvS64ToF64` | ABC | A · B | `r[A] = bits((f64)s64(r[B]))` | — | Signed 64-bit integer to f64, round to nearest even. |
| 166 `0x00A6` | `ConvU64ToF32` | ABC | A · B | `wf32(A, (f32)u64(r[B]))` | — | Unsigned 64-bit integer to f32, round to nearest even. |
| 167 `0x00A7` | `ConvU64ToF64` | ABC | A · B | `r[A] = bits((f64)u64(r[B]))` | — | Unsigned 64-bit integer to f64, round to nearest even. |
| 168 `0x00A8` | `ConvF32ToS32` | ABC | A · B | `w32(A, sat_s32(f32(r[B])))` | — | f32 to signed 32-bit integer: truncates toward zero, saturates, NaN → 0. The IL and C# backends use an explicit helper: ahead-of-time toolchains that compile to C++ turn a plain cast into one whose out-of-range result is undefined. |
| 169 `0x00A9` | `ConvF32ToU32` | ABC | A · B | `w32(A, sat_u32(f32(r[B])))` | — | f32 to unsigned 32-bit integer: truncates toward zero, saturates, NaN → 0. The IL and C# backends use an explicit helper: ahead-of-time toolchains that compile to C++ turn a plain cast into one whose out-of-range result is undefined. |
| 170 `0x00AA` | `ConvF32ToS64` | ABC | A · B | `r[A] = sat_s64(f32(r[B]))` | — | f32 to signed 64-bit integer: truncates toward zero, saturates, NaN → 0. The IL and C# backends use an explicit helper: ahead-of-time toolchains that compile to C++ turn a plain cast into one whose out-of-range result is undefined. |
| 171 `0x00AB` | `ConvF32ToU64` | ABC | A · B | `r[A] = sat_u64(f32(r[B]))` | — | f32 to unsigned 64-bit integer: truncates toward zero, saturates, NaN → 0. The IL and C# backends use an explicit helper: ahead-of-time toolchains that compile to C++ turn a plain cast into one whose out-of-range result is undefined. |
| 172 `0x00AC` | `ConvF64ToS32` | ABC | A · B | `w32(A, sat_s32(f64(r[B])))` | — | f64 to signed 32-bit integer: truncates toward zero, saturates, NaN → 0. The IL and C# backends use an explicit helper: ahead-of-time toolchains that compile to C++ turn a plain cast into one whose out-of-range result is undefined. |
| 173 `0x00AD` | `ConvF64ToU32` | ABC | A · B | `w32(A, sat_u32(f64(r[B])))` | — | f64 to unsigned 32-bit integer: truncates toward zero, saturates, NaN → 0. The IL and C# backends use an explicit helper: ahead-of-time toolchains that compile to C++ turn a plain cast into one whose out-of-range result is undefined. |
| 174 `0x00AE` | `ConvF64ToS64` | ABC | A · B | `r[A] = sat_s64(f64(r[B]))` | — | f64 to signed 64-bit integer: truncates toward zero, saturates, NaN → 0. The IL and C# backends use an explicit helper: ahead-of-time toolchains that compile to C++ turn a plain cast into one whose out-of-range result is undefined. |
| 175 `0x00AF` | `ConvF64ToU64` | ABC | A · B | `r[A] = sat_u64(f64(r[B]))` | — | f64 to unsigned 64-bit integer: truncates toward zero, saturates, NaN → 0. The IL and C# backends use an explicit helper: ahead-of-time toolchains that compile to C++ turn a plain cast into one whose out-of-range result is undefined. |
| 176 `0x00B0` | `ConvF32ToF64` | ABC | A · B | `r[A] = bits((f64)f32(r[B]))` | — | f32 to f64 (exact). |
| 177 `0x00B1` | `ConvF64ToF32` | ABC | A · B | `wf32(A, (f32)f64(r[B]))` | — | f64 to f32, round to nearest even. |
| 178 `0x00B2` | `Sat8S` | ABC | A · B | `w32(A, clamp(s32(r[B]), -128, 127))` | — | Clamps a signed 32-bit value to the i8 range. Float to i8 is ConvF32ToS32 (or F64) followed by Sat8S, which saturates correctly. Also used for explicit saturating casts. |
| 179 `0x00B3` | `Sat8U` | ABC | A · B | `w32(A, clamp(s32(r[B]), 0, 255))` | — | Clamps a signed 32-bit value to the u8 range. Float to u8 is ConvF32ToS32 (or F64) followed by Sat8U, which saturates correctly. Also used for explicit saturating casts. |
| 180 `0x00B4` | `Sat16S` | ABC | A · B | `w32(A, clamp(s32(r[B]), -32768, 32767))` | — | Clamps a signed 32-bit value to the i16 range. Float to i16 is ConvF32ToS32 (or F64) followed by Sat16S, which saturates correctly. Also used for explicit saturating casts. |
| 181 `0x00B5` | `Sat16U` | ABC | A · B | `w32(A, clamp(s32(r[B]), 0, 65535))` | — | Clamps a signed 32-bit value to the u16 range. Float to u16 is ConvF32ToS32 (or F64) followed by Sat16U, which saturates correctly. Also used for explicit saturating casts. |
| 182 `0x00B6` | `CheckChar` | ABC | A · B | `c = u32(r[B]); if c > 0x10FFFF \|\| (c >= 0xD800 && c <= 0xDFFF): trap(InvalidChar); w32(A, c)` | InvalidChar | Converts an integer to char, checking that it is a Unicode scalar value. char is 32 bits; everything else on char uses the u32 opcodes (comparisons, memory, conversion back to an integer is free). |

## Globals

Access to the current module's global area G. Bx is a byte offset; globals are packed like any other memory.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 183 `0x00B7` | `LdGlob8S` | ABx | A: destination · Bx: byte offset | `p = G + Bx; w32(A, (i8)*p)` | — | Loads an 8-bit, sign-extended value. |
| 184 `0x00B8` | `LdGlob8U` | ABx | A: destination · Bx: byte offset | `p = G + Bx; w32(A, (u8)*p)` | — | Loads an 8-bit, zero-extended value. |
| 185 `0x00B9` | `LdGlob16S` | ABx | A: destination · Bx: byte offset | `p = G + Bx; w32(A, (i16)*p)` | — | Loads a 16-bit, sign-extended value. |
| 186 `0x00BA` | `LdGlob16U` | ABx | A: destination · Bx: byte offset | `p = G + Bx; w32(A, (u16)*p)` | — | Loads a 16-bit, zero-extended value. |
| 187 `0x00BB` | `LdGlob32` | ABx | A: destination · Bx: byte offset | `p = G + Bx; w32(A, (u32)*p)` | — | Loads a 32-bit (i32, u32, f32, bool) value. |
| 188 `0x00BC` | `LdGlob64` | ABx | A: destination · Bx: byte offset | `p = G + Bx; r[A] = (u64)*p` | — | Loads a 64-bit (i64, u64, f64, handle) value. |
| 189 `0x00BD` | `LdGlobRef` | ABx | A: owned reference · Bx: byte offset | `p = G + Bx; v = *p; retain(v); own(A, v)` | — | Loads a reference and takes a strong count on it. |
| 190 `0x00BE` | `LdGlobRefB` | ABx | A: borrowed reference · Bx: byte offset | `p = G + Bx; r[A] = *p` | — | Loads a reference without counting it (borrowed). Valid only while the compiler can prove that neither the slot nor its owner changes: no store to it and no call before the last use. |
| 191 `0x00BF` | `StGlob8` | ABx | A: source · Bx: byte offset | `p = G + Bx; *(u8*)p = (u8)r[A]` | — | Stores the low 8 bits of A. |
| 192 `0x00C0` | `StGlob16` | ABx | A: source · Bx: byte offset | `p = G + Bx; *(u16*)p = (u16)r[A]` | — | Stores the low 16 bits of A. |
| 193 `0x00C1` | `StGlob32` | ABx | A: source · Bx: byte offset | `p = G + Bx; *(u32*)p = (u32)r[A]` | — | Stores the low 32 bits of A. |
| 194 `0x00C2` | `StGlob64` | ABx | A: source · Bx: byte offset | `p = G + Bx; *(u64*)p = r[A]` | — | Stores the 64 bits of A. |
| 195 `0x00C3` | `StGlobRef` | ABx | A: reference · Bx: byte offset | `p = G + Bx; v = r[A]; retain(v); old = *p; *p = v; release(old)` | — | Stores a reference: counts the new one, releases the old one. Increment before release, so storing an object over itself is safe. |
| 196 `0x00C4` | `GlobPtr` | ABx | A: borrowed pointer · Bx: byte offset | `r[A] = G + Bx` | — | Address of a global, for large structs. |

## Object fields

Access to a field of a class instance. B holds a non-null reference (no null check, decided); C is the byte offset of the field after the 16-byte header.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 197 `0x00C5` | `LdFld8S` | ABC | A: destination · B: object · C: byte offset | `p = r[B] + 16 + C; w32(A, (i8)*p)` | — | Loads an 8-bit, sign-extended value. |
| 198 `0x00C6` | `LdFld8U` | ABC | A: destination · B: object · C: byte offset | `p = r[B] + 16 + C; w32(A, (u8)*p)` | — | Loads an 8-bit, zero-extended value. |
| 199 `0x00C7` | `LdFld16S` | ABC | A: destination · B: object · C: byte offset | `p = r[B] + 16 + C; w32(A, (i16)*p)` | — | Loads a 16-bit, sign-extended value. |
| 200 `0x00C8` | `LdFld16U` | ABC | A: destination · B: object · C: byte offset | `p = r[B] + 16 + C; w32(A, (u16)*p)` | — | Loads a 16-bit, zero-extended value. |
| 201 `0x00C9` | `LdFld32` | ABC | A: destination · B: object · C: byte offset | `p = r[B] + 16 + C; w32(A, (u32)*p)` | — | Loads a 32-bit (i32, u32, f32, bool) value. |
| 202 `0x00CA` | `LdFld64` | ABC | A: destination · B: object · C: byte offset | `p = r[B] + 16 + C; r[A] = (u64)*p` | — | Loads a 64-bit (i64, u64, f64, handle) value. |
| 203 `0x00CB` | `LdFldRef` | ABC | A: owned reference · B: object · C: byte offset | `p = r[B] + 16 + C; v = *p; retain(v); own(A, v)` | — | Loads a reference and takes a strong count on it. |
| 204 `0x00CC` | `LdFldRefB` | ABC | A: borrowed reference · B: object · C: byte offset | `p = r[B] + 16 + C; r[A] = *p` | — | Loads a reference without counting it (borrowed). Valid only while the compiler can prove that neither the slot nor its owner changes: no store to it and no call before the last use. |
| 205 `0x00CD` | `StFld8` | ABC | A: source · B: object · C: byte offset | `p = r[B] + 16 + C; *(u8*)p = (u8)r[A]` | — | Stores the low 8 bits of A. |
| 206 `0x00CE` | `StFld16` | ABC | A: source · B: object · C: byte offset | `p = r[B] + 16 + C; *(u16*)p = (u16)r[A]` | — | Stores the low 16 bits of A. |
| 207 `0x00CF` | `StFld32` | ABC | A: source · B: object · C: byte offset | `p = r[B] + 16 + C; *(u32*)p = (u32)r[A]` | — | Stores the low 32 bits of A. |
| 208 `0x00D0` | `StFld64` | ABC | A: source · B: object · C: byte offset | `p = r[B] + 16 + C; *(u64*)p = r[A]` | — | Stores the 64 bits of A. |
| 209 `0x00D1` | `StFldRef` | ABC | A: reference · B: object · C: byte offset | `p = r[B] + 16 + C; v = r[A]; retain(v); old = *p; *p = v; release(old)` | — | Stores a reference: counts the new one, releases the old one. Increment before release, so storing an object over itself is safe. |
| 210 `0x00D2` | `FldPtr` | ABC | A: borrowed pointer · B: object · C: byte offset | `r[A] = r[B] + 16 + C` | — | Address of a field, for nested structs. |
| 211 `0x00D3` | `LdFldWeak` | ABC | A: owned weak · B: object · C: byte offset | `v = *(r[B]+16+C); weakRetain(v); ownWeak(A, v)` | — | Loads a weak reference field into a weak register. |
| 212 `0x00D4` | `StFldWeak` | ABC | A: weak · B: object · C: byte offset | `p = r[B]+16+C; v = r[A]; weakRetain(v); old = *p; *p = v; weakRelease(old)` | — | Stores a weak reference into a field. |

## Array elements

Access to element C (a u32 register) of the array in B, always with a bounds check. The element type, and so its width, is fixed by the instruction. Structs inside arrays are reached with ElemPtr.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 213 `0x00D5` | `LdElem8S` | ABC | A: destination · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 1; w32(A, (i8)*p)` | IndexOutOfRange | Loads an 8-bit, sign-extended value. |
| 214 `0x00D6` | `LdElem8U` | ABC | A: destination · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 1; w32(A, (u8)*p)` | IndexOutOfRange | Loads an 8-bit, zero-extended value. |
| 215 `0x00D7` | `LdElem16S` | ABC | A: destination · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 2; w32(A, (i16)*p)` | IndexOutOfRange | Loads a 16-bit, sign-extended value. |
| 216 `0x00D8` | `LdElem16U` | ABC | A: destination · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 2; w32(A, (u16)*p)` | IndexOutOfRange | Loads a 16-bit, zero-extended value. |
| 217 `0x00D9` | `LdElem32` | ABC | A: destination · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 4; w32(A, (u32)*p)` | IndexOutOfRange | Loads a 32-bit (i32, u32, f32, bool) value. |
| 218 `0x00DA` | `LdElem64` | ABC | A: destination · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 8; r[A] = (u64)*p` | IndexOutOfRange | Loads a 64-bit (i64, u64, f64, handle) value. |
| 219 `0x00DB` | `LdElemRef` | ABC | A: owned reference · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 8; v = *p; retain(v); own(A, v)` | IndexOutOfRange | Loads a reference and takes a strong count on it. |
| 220 `0x00DC` | `LdElemRefB` | ABC | A: borrowed reference · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 8; r[A] = *p` | IndexOutOfRange | Loads a reference without counting it (borrowed). Valid only while the compiler can prove that neither the slot nor its owner changes: no store to it and no call before the last use. |
| 221 `0x00DD` | `StElem8` | ABC | A: source · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 1; *(u8*)p = (u8)r[A]` | IndexOutOfRange | Stores the low 8 bits of A. |
| 222 `0x00DE` | `StElem16` | ABC | A: source · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 2; *(u16*)p = (u16)r[A]` | IndexOutOfRange | Stores the low 16 bits of A. |
| 223 `0x00DF` | `StElem32` | ABC | A: source · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 4; *(u32*)p = (u32)r[A]` | IndexOutOfRange | Stores the low 32 bits of A. |
| 224 `0x00E0` | `StElem64` | ABC | A: source · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 8; *(u64*)p = r[A]` | IndexOutOfRange | Stores the 64 bits of A. |
| 225 `0x00E1` | `StElemRef` | ABC | A: reference · B: array · C: index | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); p = r[B] + 16 + i × 8; v = r[A]; retain(v); old = *p; *p = v; release(old)` | IndexOutOfRange | Stores a reference: counts the new one, releases the old one. Increment before release, so storing an object over itself is safe. |
| 226 `0x00E2` | `ElemPtr` | ABC+W | A: borrowed pointer · B: array · C: index · W: stride (low 32) and field offset (high 32) | `i = u32(r[C]); if i >= len(r[B]): trap(IndexOutOfRange); r[A] = r[B] + 16 + i × W.stride + W.offset` | IndexOutOfRange | Address of an element, or of a field inside a struct element, with a bounds check. |

## Through a pointer

Access through a borrowed pointer produced by GlobPtr, FldPtr, ElemPtr, FramePtr or ViewPtr: this is how ref, in and out parameters are read and written. C is an extra byte offset.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 227 `0x00E3` | `LdInd8S` | ABC | A: destination · B: pointer · C: byte offset | `p = r[B] + C; w32(A, (i8)*p)` | — | Loads an 8-bit, sign-extended value. |
| 228 `0x00E4` | `LdInd8U` | ABC | A: destination · B: pointer · C: byte offset | `p = r[B] + C; w32(A, (u8)*p)` | — | Loads an 8-bit, zero-extended value. |
| 229 `0x00E5` | `LdInd16S` | ABC | A: destination · B: pointer · C: byte offset | `p = r[B] + C; w32(A, (i16)*p)` | — | Loads a 16-bit, sign-extended value. |
| 230 `0x00E6` | `LdInd16U` | ABC | A: destination · B: pointer · C: byte offset | `p = r[B] + C; w32(A, (u16)*p)` | — | Loads a 16-bit, zero-extended value. |
| 231 `0x00E7` | `LdInd32` | ABC | A: destination · B: pointer · C: byte offset | `p = r[B] + C; w32(A, (u32)*p)` | — | Loads a 32-bit (i32, u32, f32, bool) value. |
| 232 `0x00E8` | `LdInd64` | ABC | A: destination · B: pointer · C: byte offset | `p = r[B] + C; r[A] = (u64)*p` | — | Loads a 64-bit (i64, u64, f64, handle) value. |
| 233 `0x00E9` | `LdIndRef` | ABC | A: owned reference · B: pointer · C: byte offset | `p = r[B] + C; v = *p; retain(v); own(A, v)` | — | Loads a reference and takes a strong count on it. |
| 234 `0x00EA` | `LdIndRefB` | ABC | A: borrowed reference · B: pointer · C: byte offset | `p = r[B] + C; r[A] = *p` | — | Loads a reference without counting it (borrowed). Valid only while the compiler can prove that neither the slot nor its owner changes: no store to it and no call before the last use. |
| 235 `0x00EB` | `StInd8` | ABC | A: source · B: pointer · C: byte offset | `p = r[B] + C; *(u8*)p = (u8)r[A]` | — | Stores the low 8 bits of A. |
| 236 `0x00EC` | `StInd16` | ABC | A: source · B: pointer · C: byte offset | `p = r[B] + C; *(u16*)p = (u16)r[A]` | — | Stores the low 16 bits of A. |
| 237 `0x00ED` | `StInd32` | ABC | A: source · B: pointer · C: byte offset | `p = r[B] + C; *(u32*)p = (u32)r[A]` | — | Stores the low 32 bits of A. |
| 238 `0x00EE` | `StInd64` | ABC | A: source · B: pointer · C: byte offset | `p = r[B] + C; *(u64*)p = r[A]` | — | Stores the 64 bits of A. |
| 239 `0x00EF` | `StIndRef` | ABC | A: reference · B: pointer · C: byte offset | `p = r[B] + C; v = r[A]; retain(v); old = *p; *p = v; release(old)` | — | Stores a reference: counts the new one, releases the old one. Increment before release, so storing an object over itself is safe. |
| 240 `0x00F0` | `FramePtr` | ABx | A: borrowed pointer · Bx: byte offset | `r[A] = frame.memory + Bx` | — | Address of a local in the frame's memory area, for ref, in and out. Locals whose address is taken live in this area, packed like heap memory, so every pointer has the same layout whatever it points to. The area is zeroed on entry and its reference fields are released by Ret and by unwinding. |
| 241 `0x00F1` | `ViewPtr` | ABC+W | A: borrowed pointer · B: view (pointer in B, length in B+1) · C: index · W: stride and offset | `i = u32(r[C]); if i >= u32(r[B+1]): trap(IndexOutOfRange); r[A] = r[B] + i × W.stride + W.offset` | IndexOutOfRange | Address of an element of a memory view (batches over host data), with a bounds check. |
| 242 `0x00F2` | `LdIndWeak` | ABC | A: owned weak · B: pointer · C: byte offset | `v = *(r[B]+C); weakRetain(v); ownWeak(A, v)` | — | Loads a weak reference into a weak register. With StIndWeak, the way to weak references in globals, arrays and the memory area. |
| 243 `0x00F3` | `StIndWeak` | ABC | A: weak · B: pointer · C: byte offset | `p = r[B]+C; v = r[A]; weakRetain(v); old = *p; *p = v; weakRelease(old)` | — | Stores a weak reference. |

## References and objects

Reference counting and allocation. own(A, v) releases the previous value of owned register A before storing v. Counts are not atomic (one thread per instance).

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 244 `0x00F4` | `RefCopy` | ABC | A: owned · B: reference (owned or borrowed) | `v = r[B]; retain(v); own(A, v)` | — | Copies a reference and counts it. |
| 245 `0x00F5` | `RefMove` | ABC | A: owned · B: owned or call result | `v = r[B]; r[B] = 0; own(A, v)` | — | Moves an owned reference without touching counts; B becomes null. A call that returns a reference is followed by this, by a RefRelease, or by a return that passes the reference on. |
| 246 `0x00F6` | `RefTake` | ABC | A: any register outside the owned area · B: owned, strong or weak | `r[A] = r[B]; r[B] = 0` | — | Takes a reference out of the owned area with its count, to return it; B becomes null. Unlike RefMove, it does not release what A held, because registers outside the owned area own nothing and can hold anything. |
| 247 `0x00F7` | `RefRelease` | ABC | A: owned | `release(r[A]); r[A] = 0` | — | Releases an owned reference and sets the register to null. Reaching zero queues the object on the pending list; freeing is iterative, never recursive. |
| 248 `0x00F8` | `CheckNotNull` | ABC | A: reference or presence flag | `if r[A] == 0: trap(NullReference)` | NullReference | Force-unwrap (x!): traps if the reference, or the presence flag of a nullable value, is null. Works on every nullable representation, because all of them use 0 for none: references, handles, function and interface values, and the bool flag of nullable value types. |
| 249 `0x00F9` | `RefEq` | ABC | A: bool · B · C | `w32(A, r[B] == r[C] ? 1 : 0)` | — | Identity comparison of two references. |
| 250 `0x00FA` | `IsNull` | ABC | A: bool · B: reference | `w32(A, r[B] == 0 ? 1 : 0)` | — | Tests a nullable or weak reference for null. |
| 251 `0x00FB` | `WeakFromRef` | ABC | A: owned weak · B: reference | `v = r[B]; weakRetain(v); ownWeak(A, v)` | — | Makes a weak reference from a strong one. |
| 252 `0x00FC` | `WeakUpgrade` | ABC | A: owned · B: weak | `v = r[B]; if v != 0 && strong(v) > 0: retain(v) else v = 0; own(A, v)` | — | Gets a strong reference from a weak one, or null if the object was destroyed. |
| 253 `0x00FD` | `WeakCopy` | ABC | A: owned weak · B: weak | `v = r[B]; weakRetain(v); ownWeak(A, v)` | — | Copies a weak reference. |
| 254 `0x00FE` | `WeakMove` | ABC | A: owned weak · B: owned weak or call result | `v = r[B]; r[B] = 0; ownWeak(A, v)` | — | Moves a weak reference without touching counts; B becomes null. Receives the weak references that a call returns. |
| 255 `0x00FF` | `WeakRelease` | ABC | A: owned weak | `weakRelease(r[A]); r[A] = 0` | — | Releases a weak reference. When the weak count also reaches zero after destruction, the memory is freed. |
| 256 `0x0100` | `New` | ABx | A: owned · Bx: class type index | `v = alloc(type Bx), zeroed, strong = 1; own(A, v)` | OutOfMemory | Creates a class instance with every field zero. |
| 257 `0x0101` | `NewArray` | ABC | A: owned · B: length (s32) · C: array type index | `n = s32(r[B]); if n < 0: trap(IndexOutOfRange); budget -= n × elemSize / 16; if budget < 0: trap(BudgetExhausted); v = alloc(16 + n × elemSize), zeroed; own(A, v)` | IndexOutOfRange, BudgetExhausted, OutOfMemory | Creates an array of n zeroed elements. Charges 1 for every 16 bytes of elements, because zeroing them takes time in proportion. |
| 258 `0x0102` | `ArrayLen` | ABC | A: i32 · B: array | `w32(A, len(r[B]))` | — | Length of an array or string. |
| 259 `0x0103` | `Utf8Next` | ABC | A: char · B: string · C: byte index (updated) | `i = u32(r[C]); if i >= len(r[B]): w32(A, 0xFFFFFFFF) else: (c, n) = decodeUtf8(r[B] + 16 + i); w32(A, c); w32(C, i + n)` | — | Decodes the char at a byte index of a UTF-8 string and advances the index; 0xFFFFFFFF at the end. Strings are always valid UTF-8, so decoding never fails. This is the loop of for c in s.chars(). |
| 260 `0x0104` | `LoadStr` | ABx | A: owned · Bx: string constant index | `v = instance.strings[Bx]; retain(v); own(A, v)` | — | Loads a string literal (created once per instance at load time). |

## Inheritance and interfaces

Dynamic dispatch (decided 16 December 2026: single inheritance plus interfaces). typeOf(p) reads the type index from the object header and gives its type descriptor: vtable, depth in the hierarchy, ancestors and implemented interfaces. An interface value is only the reference to the object (decided 17 December 2026), so converting an object to an interface emits nothing. Each module keeps, for each interface it calls, the last type seen and its itable.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 261 `0x0105` | `CallVirt` | ABC | A: window start (r[A] = receiver) · B: vtable slot · C: class of the receiver that the compiler knows | `f = typeOf(r[A]).vtable[B]; call f as Call does` | StackOverflow, BudgetExhausted | Calls a virtual method: the receiver's dynamic type chooses the function. Two loads more than Call. C is only for the IL backend, which looks at what its subclasses have in the slot. A non-overridden or sealed method is called with Call instead. |
| 262 `0x0106` | `CallIface` | ABC | A: window start (r[A] = object) · B: interface index · C: method slot | `t = typeOf(r[A]); c = cache[B]; if c.type != t: c = (t, find(t.interfaces, B)) or trap(InvalidCast); f = c.itable[C]; call f as Call does` | InvalidCast, StackOverflow, BudgetExhausted | Calls an interface method. The cache of interface B in this module holds the last type and its itable, so when the same type comes again the cost is one comparison more than CallVirt. On a miss it searches the type's short interface list (usually 1–4 entries) and keeps the result. The compiler guarantees the type implements B; wrong bytecode gets InvalidCast. |
| 263 `0x0107` | `IsType` | ABC | A: bool · B: reference · C: class type index | `p = r[B]; t = p ? typeOf(p) : null; w32(A, t && t.depth >= T[C].depth && t.ancestors[T[C].depth] == C ? 1 : 0)` | — | Tests whether an object is an instance of class C or of a subclass (is). Null gives false. Constant time: each type stores its ancestors indexed by depth. |
| 264 `0x0108` | `IsIface` | ABC | A: bool · B: reference · C: interface index | `p = r[B]; w32(A, p && find(typeOf(p).interfaces, C) ? 1 : 0)` | — | Tests whether an object implements interface C. Null gives false. |
| 265 `0x0109` | `Box` | ABC | A: owned · B: first register of the value · C: boxed type index | `v = alloc(type C), strong = 1; store r[B..] into v's fields with the packed layout, retaining reference fields; own(A, v)` | OutOfMemory | Boxes a value type: copies it into a new reference-counted object so it can be used as an interface value. The only implicit allocation in the type model, and the compiler reports it. Generic code with interface constraints is monomorphized and never boxes. Unboxing is CheckType followed by field loads. |
| 266 `0x010A` | `CheckType` | ABx | A: reference · Bx: class type index | `if r[A] != 0 && !isType(r[A], Bx): trap(InvalidCast)` | InvalidCast | Checked downcast: traps if the object is not an instance of class Bx. Null passes. The reference itself is copied with RefCopy or Mov as usual; this instruction only checks. The as operator (null on failure) uses IsType and a jump instead. |

## Function values

A function value is two registers: a pointer to the function's descriptor and its environment, a strong reference to the captured data, or null for a plain function. The environment travels in the call record, not in the arguments, so plain functions and closures have the same signature.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 267 `0x010B` | `LoadFunc` | ABx | A: function register · Bx: function index | `r[A] = &functions[Bx]` | — | Loads a pointer to a function of the module, the first half of a function value. The environment half is set separately: zero for a plain function, or the closure's captured data with RefCopy/RefMove. No allocation for plain functions. |
| 268 `0x010C` | `LoadHostFunc` | ABx | A: function register · Bx: import index | `r[A] = &imports[Bx].descriptor` | — | Loads a game function as a function value, so it can be stored or passed as a callback. The descriptor is marked as a host function. Scripts only reach descriptors of imports the game granted; the host can also return such values from its API. |
| 269 `0x010D` | `CallFunc` | ABC | A: window start · B: function value (function in B, environment in B+1) | `f = r[B]; env = r[B+1]; if f.isHost: call f as CallHost does (env passed to the adapter) else call f as Call does, with the new frame's environment = env` | StackOverflow, BudgetExhausted, HostError | Calls a function value: a Thrud function, a closure or a game function. One predictable branch on the descriptor's kind. The environment is borrowed for the duration of the call: the caller keeps the function value alive. Call sets the environment to null. |
| 270 `0x010E` | `LdEnv` | ABC | A: borrowed reference | `r[A] = frame.env` | — | Reads the current frame's environment, so a closure can reach its captured data with LdFld/StFld. Bound methods (obj.method used as a value) are closures whose environment is the object. |

## Coroutines

Stackful coroutines (decided 16 December 2026). A coroutine is a reference-type object that owns its own value stack and call stack, built from chunks. Switching to or from one swaps the interpreter's stack pointers; nothing is copied.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 271 `0x010F` | `CoCreate` | ABC | A: owned coroutine · B: function value (function in B, environment in B+1) · C: argument count | `v = new coroutine with a stack chunk from the instance pool; copy r[B+2..B+2+C) as the arguments of its first frame; own(A, v)` | OutOfMemory | Creates a suspended coroutine that will run the function value with the given arguments. Arguments follow the function value in registers B+2…. Reference arguments are retained, since the coroutine outlives the call. |
| 272 `0x0110` | `CoResume` | ABC | A: window start · B: coroutine · C: value count | `pass r[A..A+C) to the coroutine; switch to its stacks; on Yield or return, switch back: r[A] = state (0 suspended, 1 finished), results at r[A+1…]` | InvalidCoroutine, and any exception the coroutine does not catch | Resumes a coroutine until it yields or finishes. An exception escaping the coroutine finishes it and is rethrown in the resumer. Resuming a running or finished coroutine raises InvalidCoroutine. Charges CallCost. Values sent are borrowed; those of the first resume are ignored, because no Yield is waiting for them. References received carry a count, as from a call. |
| 273 `0x0111` | `Yield` | ABC | A: first value · B: value count · C: which of the first 16 values are references, one bit each | `pass r[A..A+B) to the resumer; switch back to the resumer's stacks; when resumed, the values passed to CoResume arrive at r[A…]` | InvalidCoroutine | Suspends the current coroutine and returns values to whoever resumed it. Only valid inside a co fn (checked by the compiler and the verifier), and every active call of the coroutine must be to a co fn too: an ordinary function in between, reached through a function value or a virtual call, raises InvalidCoroutine. Charges 1 for every 8 active calls. It is a safe point: the whole state is in the coroutine's stacks, which is what makes it serializable. A must be a local or a window register, and references yielded carry a count (RefTake), as those returned do. The verifier checks that C names exactly the counted references: if the coroutine cannot suspend, they are released before InvalidCoroutine is raised. |

## Modules and generics

Access to other modules' globals, and the type operations that generic code shared between reference types needs at run time. Calls to other modules use plain Call: the function table is per module and the linker fills imported entries.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 274 `0x0112` | `ExtGlobPtr` | ABx | A: borrowed pointer · Bx: imported global index | `r[A] = module.importedGlobals[Bx]` | — | Address of a public global of another module, resolved at link time. Read and written with the Ind family. |
| 275 `0x0113` | `LoadType` | ABx | A: type handle · Bx: type index | `r[A] = module.types[Bx]` | — | Loads a type handle (a pointer to a type descriptor): for typeof, and to pass type arguments to shared generic code. |
| 276 `0x0114` | `LdTypeArg` | ABC | A: type handle · B: object · C: type argument index | `r[A] = typeOf(r[B]).typeArgs[C]` | — | Gets a type argument from an instance of a generic class, inside its shared methods. |
| 277 `0x0115` | `NewDyn` | ABC | A: owned · B: type handle | `if r[B] is not a class that can be instantiated: trap(InvalidCast); v = alloc(r[B]), zeroed, strong = 1; own(A, v)` | InvalidCast, OutOfMemory | New with a type known only at run time. |
| 278 `0x0116` | `NewArrayDyn` | ABC | A: owned · B: length (s32) · C: element type handle | `as NewArray, with the array type built from r[C]` | IndexOutOfRange, BudgetExhausted, OutOfMemory | NewArray with an element type known only at run time. |
| 279 `0x0117` | `IsTypeDyn` | ABC | A: bool · B: reference · C: type handle | `as IsType or IsIface, with the type in r[C]` | — | Type test against a type known only at run time. |
| 280 `0x0118` | `CheckTypeDyn` | ABC | A: reference · B: type handle | `as CheckType, with the type in r[B]` | InvalidCast | Checked cast to a type known only at run time. |

## Views

Making views of arrays, and parts of views, for spans (decided 20 December 2026). A view is two registers, a borrowed pointer and a length; its elements are reached with ViewPtr. A view keeps nothing alive: the compiler keeps the array it points into.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 281 `0x0119` | `ArrayView` | ABC | A: view (pointer in A, length in A+1) · B: array | `r[A+1] = len(r[B]); r[A] = r[B] + 16` | — | A view of all the elements of an array, also of an empty one, where ElemPtr of element 0 would fail. As ArrayLen, it does not check for null. |
| 282 `0x011A` | `ViewSlice` | ABC+W | A: view · B: view · C: range (start in C, end in C+1) · W: stride (low 32) | `s = u32(r[C]); e = u32(r[C+1]); if s > e or e > u32(r[B+1]): trap(IndexOutOfRange); r[A] = r[B] + s × W.stride; r[A+1] = e − s` | IndexOutOfRange | The part of a view from start to end, not included. A and B may be the same registers. |

## Checked arithmetic and conversions

What `checked` compiles to (decided 21 December 2026). They trap instead of wrapping or saturating, and write A only when the value fits. The small integers use the 32-bit opcodes, where no operation on them loses anything, followed by a range check. Division already traps when its result does not fit.

| ID | Name | Format | Operands | Semantics | Traps | Description |
|---:|---|---|---|---|---|---|
| 283 `0x011B` | `AddChkS32` | ABC | A · B · C | `v = s32(r[B]) + s32(r[C]), exact; if v is out of i32: trap(Overflow); w32(A, v)` | Overflow | Addition that traps when the result does not fit. |
| 284 `0x011C` | `AddChkU32` | ABC | A · B · C | `v = u32(r[B]) + u32(r[C]), exact; if v is out of u32: trap(Overflow); w32(A, v)` | Overflow | Addition that traps when the result does not fit. |
| 285 `0x011D` | `SubChkS32` | ABC | A · B · C | `v = s32(r[B]) − s32(r[C]), exact; if v is out of i32: trap(Overflow); w32(A, v)` | Overflow | Subtraction that traps when the result does not fit. |
| 286 `0x011E` | `SubChkU32` | ABC | A · B · C | `v = u32(r[B]) − u32(r[C]), exact; if v is out of u32: trap(Overflow); w32(A, v)` | Overflow | Subtraction that traps when the result does not fit. |
| 287 `0x011F` | `MulChkS32` | ABC | A · B · C | `v = s32(r[B]) × s32(r[C]), exact; if v is out of i32: trap(Overflow); w32(A, v)` | Overflow | Multiplication that traps when the result does not fit. |
| 288 `0x0120` | `MulChkU32` | ABC | A · B · C | `v = u32(r[B]) × u32(r[C]), exact; if v is out of u32: trap(Overflow); w32(A, v)` | Overflow | Multiplication that traps when the result does not fit. |
| 289 `0x0121` | `AddChkS64` | ABC | A · B · C | `v = s64(r[B]) + s64(r[C]), exact; if v is out of i64: trap(Overflow); r[A] = v` | Overflow | Addition that traps when the result does not fit. |
| 290 `0x0122` | `AddChkU64` | ABC | A · B · C | `v = u64(r[B]) + u64(r[C]), exact; if v is out of u64: trap(Overflow); r[A] = v` | Overflow | Addition that traps when the result does not fit. |
| 291 `0x0123` | `SubChkS64` | ABC | A · B · C | `v = s64(r[B]) − s64(r[C]), exact; if v is out of i64: trap(Overflow); r[A] = v` | Overflow | Subtraction that traps when the result does not fit. |
| 292 `0x0124` | `SubChkU64` | ABC | A · B · C | `v = u64(r[B]) − u64(r[C]), exact; if v is out of u64: trap(Overflow); r[A] = v` | Overflow | Subtraction that traps when the result does not fit. |
| 293 `0x0125` | `MulChkS64` | ABC | A · B · C | `v = s64(r[B]) × s64(r[C]), exact; if v is out of i64: trap(Overflow); r[A] = v` | Overflow | Multiplication that traps when the result does not fit. |
| 294 `0x0126` | `MulChkU64` | ABC | A · B · C | `v = u64(r[B]) × u64(r[C]), exact; if v is out of u64: trap(Overflow); r[A] = v` | Overflow | Multiplication that traps when the result does not fit. |
| 295 `0x0127` | `AddKChkS32` | ABC | A · B · sC: constant | `v = s32(r[B]) + sC, exact; if v is out of i32: trap(Overflow); w32(A, v)` | Overflow | Adds a constant from 16 signed bits (also subtracts, with a negative one), and traps when the result does not fit. |
| 296 `0x0128` | `AddKChkU32` | ABC | A · B · sC: constant | `v = u32(r[B]) + sC, exact; if v is out of u32: trap(Overflow); w32(A, v)` | Overflow | Adds a constant from 16 signed bits (also subtracts, with a negative one), and traps when the result does not fit. |
| 297 `0x0129` | `AddKChkS64` | ABC | A · B · sC: constant | `v = s64(r[B]) + sC, exact; if v is out of i64: trap(Overflow); r[A] = v` | Overflow | Adds a constant from 16 signed bits (also subtracts, with a negative one), and traps when the result does not fit. |
| 298 `0x012A` | `AddKChkU64` | ABC | A · B · sC: constant | `v = u64(r[B]) + sC, exact; if v is out of u64: trap(Overflow); r[A] = v` | Overflow | Adds a constant from 16 signed bits (also subtracts, with a negative one), and traps when the result does not fit. |
| 299 `0x012B` | `Chk8S` | ABC | A · B | `if s32(r[B]) is out of i8: trap(Overflow); w32(A, u32(r[B]))` | Overflow | Range check of a signed 8-bit integer, after an operation or a conversion in 32 bits. |
| 300 `0x012C` | `Chk8U` | ABC | A · B | `if u32(r[B]) is out of u8: trap(Overflow); w32(A, u32(r[B]))` | Overflow | Range check of an unsigned 8-bit integer; a negative value is out of it too. |
| 301 `0x012D` | `Chk16S` | ABC | A · B | `if s32(r[B]) is out of i16: trap(Overflow); w32(A, u32(r[B]))` | Overflow | Range check of a signed 16-bit integer, after an operation or a conversion in 32 bits. |
| 302 `0x012E` | `Chk16U` | ABC | A · B | `if u32(r[B]) is out of u16: trap(Overflow); w32(A, u32(r[B]))` | Overflow | Range check of an unsigned 16-bit integer; a negative value is out of it too. |
| 303 `0x012F` | `ChkSign32` | ABC | A · B | `if s32(r[B]) < 0: trap(Overflow); w32(A, u32(r[B]))` | Overflow | Between i32 and u32, in both directions, and from a signed 32-bit value to u64. |
| 304 `0x0130` | `ChkSign64` | ABC | A · B | `if s64(r[B]) < 0: trap(Overflow); r[A] = r[B]` | Overflow | Between i64 and u64, in both directions. |
| 305 `0x0131` | `Chk64ToS32` | ABC | A · B | `if s64(r[B]) is out of i32: trap(Overflow); w32(A, u32(r[B]))` | Overflow | i64 to i32. |
| 306 `0x0132` | `Chk64ToU32` | ABC | A · B | `if u64(r[B]) is out of u32: trap(Overflow); w32(A, u32(r[B]))` | Overflow | i64 or u64 to u32. |
| 307 `0x0133` | `ConvChkF64ToS32` | ABC | A · B | `v = trunc(f64(r[B])); if v is NaN or out of i32: trap(Overflow); w32(A, v)` | Overflow | f64 to i32, truncating. An f32 is converted to f64 first, which is exact. |
| 308 `0x0134` | `ConvChkF64ToU32` | ABC | A · B | `v = trunc(f64(r[B])); if v is NaN or out of u32: trap(Overflow); w32(A, v)` | Overflow | f64 to u32, truncating. An f32 is converted to f64 first, which is exact. |
| 309 `0x0135` | `ConvChkF64ToS64` | ABC | A · B | `v = trunc(f64(r[B])); if v is NaN or out of i64: trap(Overflow); r[A] = v` | Overflow | f64 to i64, truncating. An f32 is converted to f64 first, which is exact. |
| 310 `0x0136` | `ConvChkF64ToU64` | ABC | A · B | `v = trunc(f64(r[B])); if v is NaN or out of u64: trap(Overflow); r[A] = v` | Overflow | f64 to u64, truncating. An f32 is converted to f64 first, which is exact. |
