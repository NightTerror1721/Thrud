# Thrud language

Draft, last updated 17 December 2026. Design of the syntax and of every construct of the language, written before the compiler (roadmap step 3). Everything is a **proposal** unless marked **decided**. The choices that most need Marc's opinion are the [open questions](#open-questions) `L1` to `L33`; the text and the examples use the recommended option of each one.

The detailed rules of each construct, member by member, are in [language-reference.md](language-reference.md). This document gives the design, its reasons, the open questions and the grammar.

Nothing here is implemented. The VM that will run it is described in [vm.md](vm.md), modules in [modules.md](modules.md) and saved games in [serialization.md](serialization.md).

## Contents

1. [Principles](#principles)
2. [A first look](#a-first-look)
3. [Lexical structure](#lexical-structure)
4. [Types](#types)
5. [Variables and constants](#variables-and-constants)
6. [Expressions and operators](#expressions-and-operators)
7. [Null safety](#null-safety)
8. [Control flow](#control-flow)
9. [Pattern matching](#pattern-matching)
10. [Functions](#functions)
11. [Function values and closures](#function-values-and-closures)
12. [Structs](#structs)
13. [Classes](#classes)
14. [Properties and indexers](#properties-and-indexers)
15. [Interfaces](#interfaces)
16. [Enums](#enums)
17. [Operators and extensions](#operators-and-extensions)
18. [Generics](#generics)
19. [Collections, spans and fixed arrays](#collections-spans-and-fixed-arrays)
20. [Strings](#strings)
21. [Errors and cleanup](#errors-and-cleanup)
22. [Events](#events)
23. [Coroutines](#coroutines)
24. [Memory](#memory)
25. [Modules and visibility](#modules-and-visibility)
26. [Attributes and reflection](#attributes-and-reflection)
27. [Compile-time evaluation](#compile-time-evaluation)
28. [Host interoperability](#host-interoperability)
29. [Standard library](#standard-library)
30. [What is left out](#what-is-left-out)
31. [What the VM still needs](#what-the-vm-still-needs)
32. [Open questions](#open-questions)
33. [Grammar](#grammar)

## Principles

1. **Readable by someone who has only written small scripts.** The audience is players and modders, as with NWScript, as well as the game's own programmers. A word that can be understood beats a symbol that must be learned.
2. **Costs are visible or reported.** Allocation, boxing and copies of large structs are either visible in the code or reported by the compiler.
3. **Mistakes are found when compiling.** Null, missing cases, unassigned variables and misspelled events are compile errors.
4. **One obvious way to do each thing.** When two forms would do the same, one is left out.
5. **Everything maps to the VM.** Each section says what a construct becomes. If it needs something that the VM lacks, it is listed in [What the VM still needs](#what-the-vm-still-needs).
6. **Same result in the three backends.** Nothing in the language depends on undefined or platform-dependent behavior, except the last bit of functions such as `sin`, which .NET takes from each platform.

Decided beforehand (16 December 2026, Marc): Rust/Swift style with `fn`, `let`/`var` and braces; value types and reference types; single inheritance plus interfaces; nullable types `T?` with `x!`, `?.`, `??` and `if let`; enums with data; properties, constructors, `ref`/`in`/`out`; catchable exceptions; function values and closures; .NET-style generics; functions that can wait are marked; imports with cycles allowed; C#-style attributes.

## A first look

A level script. It answers an event of the game with `on`; the compiler checks that the event exists and that its parameters fit.

```thrud
import game.api.{Creature, Door, entered, spawn, showText}

const RewardGold = 250

[Export] var door: Door? = null
[Export, Range(1, 10)] var waves = 3

var alive = 0

co on entered(who: Creature) {
    if !who.isPlayer || alive > 0 { return }

    showText(who, $"Survive {waves} waves, {who.name}!")
    door?.close()

    for wave in 1..=waves {
        spawnWave(wave * 2)
        waitUntil(() => alive == 0)
        wait(2.0)
    }

    door?.open()
    who.gold += RewardGold
}

fn spawnWave(size: int) {
    for _ in 0..size {
        let goblin = spawn("goblin")
        alive += 1
        goblin.died += () => alive -= 1
    }
}
```

## Lexical structure

- **Files** are UTF-8 with the extension `.thrud`.
- **Comments:** `// line`, `/* block, can be nested */` and `/// documentation`, which editors show and which accepts Markdown.
- **Identifiers** use letters (any alphabet), digits and `_`, and do not start with a digit. A keyword can be used as a name between backticks: `` `match` ``.
- **Naming convention** (a formatter and a warning, not a rule of the language; see L16): types, enum cases and constants in `PascalCase`; everything else in `camelCase`.
- **Lowercase type names** (**decided 17 December 2026**, Marc): only the types that the compiler knows by itself are lowercase: `bool`, `char`, `string`, the numbers (`int`, `float`, `i8`…`u64`, `f64`), `any`, `void` and `never`. Every type declared as Thrud code, in the library or in a script, is `PascalCase`, so a lowercase type is always part of the language. There is no `object`: `any` plays that role.

### End of statement

A statement ends at the end of the line. `;` ends a statement or a declaration (**decided 17 December 2026**, Marc): it is optional at the end of a line, and the formatter removes it there; it is needed to put two on one line and to end a constructor without a body (`constructor(name: string) : super(name, 80);`). It is also accepted after members without a body, such as `fn act(dt: float);` in an interface. A line continues on the next one when:

- a `(` or `[` is still open;
- it ends with something that cannot finish a statement: a binary operator, `,`, `=`, `=>`, `->`, `.`;
- the next line starts with `.`, `?.`, `??`, `&&`, `||`, `else`, `catch` or `finally`;
- the statement still needs its block, so `{` may go on its own line.

A line that starts with `-`, `(` or `[` is therefore always a new statement. An expression that does nothing is an error, so a `- penalty` left alone on its line does not go unnoticed.

```thrud
let wrong = base
    + bonus            // error: "+ bonus" would be a statement of its own

let total = base +
    bonus              // correct

let names = party
    .filter(m => m.isAlive)
    .map(m => m.name)  // correct: the line starts with "."
```

### Keywords

Reserved: `abstract alignof as break case catch class co const continue defer do else enum event extend false finally fn for if import in interface internal is let match nameof null operator out override private prop protected public readonly ref return sealed sizeof static struct super this throw true try typeof var virtual weak while yield`.

Only special in their position, and usable as names elsewhere: `checked constonly constructor extern field get module on params set start type value where with yields`.

### Literals

| Literal | Type |
|---|---|
| `42`, `1_000_000` | `int`, or the numeric type that the context expects. Without context, a value that does not fit in an `int` is an `i64`; never an unsigned type |
| `0xFF`, `0b1010`, `0o755` | The same, but without context the first of `int`, `u32`, `i64` and `u64` that holds it: `0xFF8800FF` is a `u32` |
| `10u8`, `255_u8`, `5i64`, `0xFFu32` | The type of the suffix. A value that does not fit is an error |
| `1.5`, `2.0e3`, `1e3`, `1.5e-3` | `float`, or `f64` if the context expects it. There must be digits on both sides of the point, so `1..5` and `1.max(2)` are not ambiguous |
| `1.5f64`, `1f64` | The type of the suffix. A floating-point suffix makes a whole number floating point |
| `true`, `false` | `bool` |
| `'a'`, `'ñ'`, `'\n'`, `'\x7F'`, `'\u{1F600}'` | `char` |
| `b'a'`, `b'\xFF'` | `u8`: an ASCII character or an escaped byte |
| `"text\n"` | `string`. Escapes: `\n \r \t \0 \\ \" \' \x7F \u{…}`; `\x` only up to `\x7F` |
| `b"GET\r\n"` | `const u8[]`: ASCII characters and escapes, `\x00` to `\xFF` |
| `$"HP: {hp}/{maxHp}"` | Interpolated `string` (L1). `{{` and `}}` are literal braces |
| `"""…"""` | Text over several lines, no escapes; the indentation of the closing quotes is removed from every line |
| `$"""…"""` | The same, interpolated |
| `null` | Any `T?` |
| `[1, 2, 3]`, `["a": 1]` | Collections ([below](#collections-spans-and-fixed-arrays)) |

**Rules of number literals** (**decided 17 December 2026**, Marc):

- **Prefixes** are lowercase: `0x` hexadecimal, `0b` binary, `0o` octal. Hexadecimal digits can be in either case; the formatter writes them in uppercase. A number that starts with `0` followed by another digit, such as `012`, is an error that suggests `12` or `0o12`, so C's octal trap does not exist.
- **`_`** separates digits: only between two digits, never at the start or end, after a prefix or next to the point or the exponent. One `_` may go before a suffix: `255_u8`.
- **Suffixes** are the names with a size: `i8` `i16` `i32` `i64` `u8` `u16` `u32` `u64` `f32` `f64`. `int` and `float` are not suffixes. An integer suffix on a number with a point or exponent is an error. C's `u`, `L`, `f` and `d` are errors with a suggested fix, such as "`1.5` is already a `float`".
- **`.5` and `5.`** are not numbers: `0.5` and `5.0`.
- **A `-` before a literal** belongs to it, so `-128i8` and `-2147483648` are valid even though `128i8` and `2147483648` alone would not fit.
- Infinity and NaN have no literal: `float.Infinity`, `float.NaN`.

## Types

| Type | Kind | Notes |
|---|---|---|
| `bool`, `char` | Value | `char` is a Unicode scalar value, 32 bits, as in Rust (**decided 17 December 2026**, Marc: `char`, not `rune`). The host sees it as `Rune` |
| `int`, `i8` `i16` `i64` `u8` `u16` `u32` `u64` | Value | `int` is `i32`. [Names](#names-of-the-numeric-types) |
| `float`, `f64` | Value | `float` is `f32` |
| `Range<T>`, `ClosedRange<T>` | Value | `a..b` and `a..=b`. [Ranges](#ranges) |
| `struct`, `enum` | Value | Copied |
| `(A, B)` tuple | Value | Structural: two tuples with the same element types are the same type |
| `T[N]` fixed array | Value | Stored inline |
| `Span<T>` | Value | View of memory; only in locals and parameters |
| `class` | Reference | |
| `T[]` array | Reference | Same as `Array<T>`. Fixed length (L9) |
| `string` | Reference | Immutable |
| `interface` | Reference | A value type is boxed to become one |
| `fn(A, B) -> R` | Two registers | Function plus environment; a plain function allocates nothing |
| `T?` | As `T` | Nullable version of any type |
| `any` | Reference | Holds a value of any type (L20) |
| Game objects (`Creature`, `Node`…) | Value (handle) | Declared by the game |

`void` is the result of a function that returns nothing, and need not be written. `never` is the type of an expression that does not finish (`throw`, `panic()`); it fits anywhere.

Type syntax combines from left to right: `int?[]` is an array of nullable integers, `int[]?` a nullable array. A nullable function type needs parentheses: `(fn() -> int)?`. `T??` does not exist: it collapses to `T?`, also when a generic type produces it.

```thrud
type ItemId = u32                        // alias: the same type with another name
type DamageFilter = fn(Creature, int) -> int
```

### Names of the numeric types

**Decided 17 December 2026** (Marc; L25, replacing the long C# names requested on 16 December). A script mostly needs one integer type and one floating-point type, so those two have plain names. The others are named by their size, because they only appear where the size matters: fields of structs, large arrays, data shared with the host and saved games.

| Type | Name | Same type | Bytes |
|---|---|---|---|
| Signed 32-bit integer | `int` | `i32` | 4 |
| 32-bit floating point | `float` | `f32` | 4 |
| Signed integers | `i8` `i16` `i64` | | 1, 2, 8 |
| Unsigned integers | `u8` `u16` `u32` `u64` | | 1, 2, 4, 8 |
| 64-bit floating point | `f64` | | 8 |

- **`int` is `i32` and `float` is `f32`**: exactly the same type, so `int[]` and `i32[]` are interchangeable and two overloads cannot differ only in that. `i32` and `f32` exist for code that mixes sizes and for suffixes. The formatter writes `int` and `float`, and error messages, the editor, documentation and generated declarations always use them.
- **No other aliases.** `sbyte`, `short`, `long`, `byte`, `ushort`, `uint`, `ulong` and `double` do not exist; the compiler suggests the Thrud name.
- **`int` stays at 32 bits** instead of 64, as in some scripting languages: 64 bits would double the memory of arrays and structs, and hosts mostly use 32-bit integers. It reaches about ±2,100 million; `i64` goes further.
- **Not included:** `isize` and `usize` (there are no pointers; lengths and indexes are `int`), `i128` and `u128`, and a 16-bit floating-point type. The library's `Half` stores one for data.
- They are predefined type names, not reserved words, so a member can be called `float()`.
- Their constants are `PascalCase`, like any constant: `int.Min`, `int.Max`, `float.Epsilon` (the distance from 1 to the next value), `float.Infinity`, `float.NaN`.

### Everything has members

To the writer, everything is an object: `(-5).abs()`, `'a'.isLetter`, `3.5.round()`, `"a,b".split(",")`. On value types these are direct calls, or a single opcode.

### Ranges

**Decided 17 December 2026** (Marc). `a..b` is a `Range<T>`, from `a` up to `b` without it, and `a..=b` a `ClosedRange<T>`, with `b`. Both are structs of the library with `start` and `end`. A `for` over a range written in place creates no value: it is a counter.

Open ranges (`..b`, `a..`, `..`) are not values. They are only written in slices, where the compiler fills the missing end with 0 or the length (`xs[2..]` is `xs[2..xs.length]`), and in patterns (`case ..0`). A slice also accepts a closed range, which it turns into a half-open one.

### Members of every type

**Decided 17 December 2026** (Marc). There is no root class like C#'s `object`, but every type has these members, built in by the compiler: numbers, `string`, structs, tuples, enums, classes, interfaces, function values and `extern` types.

| Member | Reference types | Value types |
|---|---|---|
| `equals(other: T) -> bool` | The same object | Field by field, in order, with `equals`; `string` by its contents |
| `equals(other: any) -> bool` | `other is T t && equals(t)` | The same |
| `hash() -> int` | From the object's identity | Combines the fields; numbers, from the value |
| `toString() -> string` | The type's name | `Vector2(x: 3, y: 4)`; an enum, its case; a number, its value |

- **Generic code** can use them on any `T` without a constraint.
- **Holding any value** is the job of `any`, not of a root class: a root class would box every struct to treat it as an object and would make every `hash()` a virtual call. The `Equatable` interface does not exist: every type would have it. `Map` and `Set` accept any key type.

#### Equality: `equals` and `==`

**Decided 17 December 2026** (Marc).

- **`==` and `!=` always come from `equals`.** They cannot be defined as operators: operators are static, and equality has to follow inheritance. `===` is still identity, only for reference types.
- **Two versions.** `equals(other: T)` is the fast one, with the type checked. `equals(other: any)` covers comparisons where the type is not known: interfaces, `any`, map keys of an interface type. By default it is `other is T t && equals(t)`, so replacing only the typed version, the usual case, is enough. It is replaced only for equality between different types, such as `Meters` and `Feet`, and should then be symmetric.
- **Replacing them:** in a class both are `virtual`, as if an invisible root declared them, and are replaced with `override`; a subclass can replace them again. In a struct or enum they are replaced without `override`. Replacing either `equals` requires replacing `hash()`.
- **`T` in a class** is the class that first declares the typed version. Its subclasses override it with that same parameter type (`override fn equals(other: Account)` inside `Savings`) and check `other is Savings s` to compare their own data. A subclass that adds `equals(other: Savings)` makes another overload, which `==` between two `Account` values would not see: the compiler warns about it.
- **Which one `==` uses:** `a == b` is resolved like the call `a.equals(b)`. If `b` is of `a`'s type or converts to it without boxing, the typed version; otherwise the one with `any`. Null is handled first: two nulls are equal, null and a value are not, so neither `equals` ever receives null. Comparing unrelated types whose left side does not replace `equals(any)` is a warning: it is always false.
- **Floating point:** `==` on `float` and `f64` is IEEE's: `NaN == NaN` is false and `0.0 == -0.0` is true. `equals` is reflexive, so maps and sets work: `NaN` equals `NaN`, `0.0` equals `-0.0`, and both give the same `hash()`. Structs compare their fields with `equals`, so `hash()` always agrees.
- **Numbers of different types:** `1 == 1i64` converts first, by the usual rules, and compares. Through `any`, an `int` and an `i64` are never equal: they are different types.
- **Function values** compare by identity: the same function with the same environment.
- **Collections** keep identity: `==` on two arrays, lists or maps tells whether they are the same object; `a.contentEquals(b)` compares their elements.
- **`extern` classes** get both versions from [`HostObject`](#hostobject-the-root-of-extern-classes): they compare handles, and scripts cannot replace them.

**How `==` compiles** (**decided 17 December 2026**, Marc: speed first). No method is called where the compiler can avoid it:

| Case | Code |
|---|---|
| Numbers, `bool`, `char`, enums without data | One comparison opcode, fused with the jump that follows |
| `string` | The `string.equals` intrinsic: the same pointer, then the length, then the bytes |
| Struct, tuple or enum with data whose `equals` is not replaced | The fields compared in place, one opcode each, stopping at the first difference; floating-point fields with the reflexive comparison |
| Class or reference whose `equals` is not replaced anywhere in its hierarchy | A comparison of references, one opcode |
| `extern class` | A comparison of handles, one opcode |
| Replaced `equals` on a struct, or on a sealed class or one without subclasses that replace it | A direct call, which can be inlined |
| Replaced `equals` on a class with subclasses that replace it | A virtual call |
| Interfaces, `any`, unrelated types | The virtual `equals(any)` |

Generic code is specialized per type argument, so it gets the same code as the concrete type. `hash()` follows the same rules.

### Conversions

| Conversion | Syntax |
|---|---|
| Integer to a wider integer that holds all its values; `float` to `f64`; integers of up to 32 bits to `float` or `f64` | Implicit (L5) |
| Any other between numbers | `int(x)`, `u8(x)`, `float(x)`: integers wrap; floating point to integer saturates and NaN gives 0 |
| Same, throwing if the value does not fit | `checked(u8(x))` |
| `char` and integers | `u32(c)`, `char(n)` (throws if it is not a valid character) |
| Enum and integer | `int(rarity)`, `Rarity.from(n)`, which gives `Rarity?` |
| Text to number | `int.parse(s)` throws, `int.tryParse(s)` gives `int?` |
| Class to its parent or to an interface; `T` to `T?`; array or `List` to `Span` | Implicit |
| Parent or interface to a concrete class | `x as Enemy` gives `Enemy?`; `x as! Enemy` throws `InvalidCastException` |

Mixing `int` and `u32` in an operation is an error: one of them must be converted. An integer is never a condition: `if count` does not compile.

**In the VM:** each conversion is one opcode of the Conversions family. `as` is `IsType` and a jump, `as!` is `CheckType`.

## Variables and constants

```thrud
let name = "Thrud"          // does not change
var hp = 100                // changes; the type is deduced (int)
var speed: float = 4          // explicit type
let target: Creature        // assigned later, exactly once on every path
const MaxLevel = 40         // known when compiling
```

- `let` prevents assigning the variable. If it holds a struct, its fields cannot change either. If it holds an object of a class, the object can. A `let` field is assigned only while constructing the object.
- Reading a variable before it has a value is a compile error, on any path.
- Parameters and `for` variables behave as `let`.
- The type of a **local** is always deduced if omitted. A **field or global** can omit it only when its initial value shows it: a literal, a constructor or an enum case. This keeps module interfaces readable and import cycles solvable.
- A local cannot have the same name as another local that is still visible, except to unwrap it: `if let target = target`. It can have the name of a field, which is then reached through `this.`.
- `const` takes a value known when compiling: operations between literals and other constants, and calls to `const fn`. Its type can be a number, `bool`, `char`, `string`, an enum, a struct or tuple of those, a `T[N]` or a `readonly` collection: rules in [Compile-time evaluation](#compile-time-evaluation). It is copied into the code that uses it.
- `_` discards a value: `let (x, _) = position()`.

**In the VM:** locals are registers; reference locals take one owned register. `const` is an immediate or a constant load.

### Read-only: readonly

**Decided 17 December 2026** (Marc): immutability is expressed with `readonly`, a type modifier: the idea of C++'s `const` with another name. It replaces `mut fn` (L3). `readonly X` is the same value as `X`, seen without permission to change it. It is checked only by the compiler and costs nothing at run time.

```thrud
fn show(e: readonly Enemy) {
    print(e.name)                         // reading: yes
    e.hp = 0                              // error: e is read-only
}

class Enemy {
    var hp = 100
    readonly fn isDead() -> bool => hp <= 0
    fn damage(amount: int) { hp -= amount }
}

let Costs: readonly int[] = [10, 20, 40]  // an array whose contents cannot change
let bag: List<readonly Item> = []         // items can be added, not changed
type Frozen<T> = readonly List<T>         // aliases work as usual
readonly struct Color { let r: u8; let g: u8; let b: u8 }
```

| Form | What it fixes |
|---|---|
| `let` | The name. On a struct, also its own fields, so only its `readonly fn` can be called |
| `readonly T` | Everything reached through that value |
| `readonly struct`, `readonly class`, `readonly enum` | Every value of the type: all fields `let`, all methods `readonly` without writing it, reference fields seen as `readonly`; `readonly X` is the same as `X` |

- `let` and `readonly` stay separate words (**decided 17 December 2026**, Marc): `readonly var` is not a synonym of `let`, because `let` fixes only the name and a reader would expect `readonly` to fix the object.
- **What a read-only value forbids:** assigning its fields, calling methods that are not `readonly fn`, the `set` of its properties and indexers, adding, removing or changing elements, passing it as `ref`, `out` or to a non-`readonly` parameter. Subscribing to its events is allowed: it does not change its data.
- **Deep** (L31): what is read through a read-only value is read-only too: fields, elements, getter results. A copy of a value type with no references inside (numbers, `Vector3`, enums without data) comes out as an ordinary value, since it is a copy; one with references stays read-only.
- **Scope of the modifier:** it applies to the whole type on its right. `readonly Item[]` cannot change at all; `(readonly Item)[]` and `List<readonly Item>` make only the elements read-only. `readonly Span<T>` is a read-only view. `string` is always read-only.
- **`readonly fn`:** `this` is read-only inside. In classes, structs, enums, interfaces and extensions. Getters and computed properties are always read-only, setters never. Two methods cannot differ only in `readonly`.
- **Struct methods** without `readonly` can change fields and replace `this`, and can only be called on modifiable places: a `var`, a `var` field, an element, a `ref`. Value parameters and temporaries count as `let`. The compiler warns about struct methods that change nothing and are not marked.
- **Conversions:** `T` to `readonly T`, implicit and free; never the reverse (copy with `toList()`, `toArray()` or `with`). `List<Item>` converts to `readonly List<Item>` but not to `List<readonly Item>`, which could receive read-only items others see as modifiable.
- **Interfaces and inheritance:** a `readonly fn` of an interface or a base class is implemented or overridden only by a `readonly fn`; an ordinary one can be implemented or overridden by a `readonly fn`.
- **Generics:** an unconstrained `T` accepts `readonly X`. With `T: Damageable`, a `readonly Orc` does not fit; with `T: readonly Damageable` both fit and only read-only members can be used. `readonly T` can be written inside generic code.
- **Parameters** are of the type written (L32): `fn heal(e: Enemy)` can change the enemy, `fn show(e: readonly Enemy)` cannot. `in` passes a large struct without copying, as read-only.
- **Read-only is not immutable:** whoever holds the same object without `readonly` can change it, and the read-only holder sees it. For a value no one can change, [`const`](#immutable-const).
- Read-only views make classes, structs and enums covariant: `readonly List<Orc>` is a `readonly List<Creature>` ([variance](#variance)). `ReadOnlyList` and `ReadOnlyMap` are kept to accept arrays and lists with one type (**decided 17 December 2026**, Marc, who also named them).

**In the VM:** nothing: no instruction and no check. Signatures in module metadata record `readonly`, so the compiler checks calls across modules. A struct method that is not `readonly` receives the fields in registers and returns them changed; a `readonly fn` does not return them. The VM does not check `readonly` again, so for mods the security boundary is still what the game's bindings expose: a view a mod must not change has no setters in its bindings.

### Immutable: const

**Decided 17 December 2026** (Marc): besides `readonly`, a type can be marked `const`: a value that **no one** can change, ever. `readonly T` says "I do not change it", and other code may change it while I look at it; `const T` says "nobody changes it". It is the difference between D's `const` and `immutable`.

```thrud
fn load(level: const LevelData) { … }          // nothing can change it while it is used

let table: const int[] = freeze(values)         // a frozen copy
let names: const List<string> = ["Ana", "Bob"]  // a new literal: frozen without copying
const Costs = [10, 20, 40]                      // constants are const int[]
```

| Form | Who can change the value |
|---|---|
| `T` | Anyone who holds it |
| `readonly T` | Not me; others who hold it as `T` can |
| `const T` | No one |

- **Conversions:** `const T` to `readonly T`, implicit and free. `T` or `readonly T` to `const T`, never implicit, because another holder could still change it.
- **`freeze(x)`** gives a `const T` from any value. For reference types it copies deeply what is reachable through `x`; the copy is no longer reachable as modifiable. It does not copy when the compiler sees that no one else can hold the value: a literal, the result of a constructor, `freeze` of a value that is not used again, and the result of a `const fn`.
- **Deep:** what is read through a `const` value is `const`: fields, elements, results of getters. Methods that can be called on it are the `readonly fn`.
- **Value types** gain nothing, since they are copied; `const` matters on classes, arrays, collections and structs that contain references. On a value type with no references, `const S` is the same as `S`. `string` is always `const`.
- **Types that are always `const`:** numbers, `bool`, `char`, enums without data, `string`, the values of reflection (`Type`, `FieldInfo`…), and structs, tuples and enums with data whose fields are all of `const` types (`Vector3`, `(int, string)`). For them `const T` is the same as `T`, and passing them to a `const` parameter copies nothing.
- **`const struct`, `const class`, `const enum` and `const interface`** (**decided 17 December 2026**, Marc) declare a type whose every value is immutable, more strictly than `readonly`:

```thrud
const class Recipe {
    let name: string
    let ingredients: const List<ItemId>   // must be const
    fn total() -> int => …                // readonly without writing it
}

const interface Shape {
    fn area() -> float
}
const struct Circle : Shape { let r: float; fn area() -> float => Pi * r * r }

const Bread = Recipe("Bread", [.Flour, .Water])   // an object of a const class can be a constant
```

  - Every field is `let` and of a `const` type, all the way down; every method is `readonly fn` without writing it. `readonly struct` only fixes its own fields, and sees what they point to as read-only while others may change it; `const struct` makes the whole value immutable.
  - `const X` is the same as `X`, so values of the type are shared freely and never need `freeze`.
  - **`const class`:** its objects keep their identity (`===`), but since nothing can change them, they can be constants of the module, built by a `const constructor`. A `const class` can only inherit from a `const class`, and its subclasses are `const` too.
  - **`const interface`:** only `const` types can implement it, so a `List<Shape>` holds only immutable values; a `const interface` can only extend `const` interfaces. An ordinary interface can be implemented by a `const` type.
  - **`const enum`:** an enum with data whose data are all `const`; on an enum without data it changes nothing.
- **Constants** of reference types are `const`: `const Costs = [10, 20, 40]` is a `const int[]`. They live in the module's constant data and are never freed.
- **Variance:** like `readonly`, `const` makes classes, structs and enums covariant: `const List<Orc>` is a `const List<Creature>`.
- **Generics:** `T: const I` accepts only `const` values that implement `I`. `const T` can be written inside generic code; on a value type argument it changes nothing.
- **Not to be confused** with a `const` parameter, `fn blur(const radius: int)`, which asks for a value known when compiling ([constant parameters](#constant-parameters)). In a parameter, `const` before the name is "known when compiling"; `const` in the type is "immutable".
- **What the compiler does with it:** values read from a `const` object can stay in registers across calls, since nothing can change them; `[Pure]` functions with `const` arguments can be computed once.
- **Between mods and the host:** a mod receives `const` data that another mod or the host validated, and no one can change it after the validation. Inside Thrud this is guaranteed by the compiler, since mods are compiled from source; on the host's side, a binding that gives a `const` value promises that the host will not change it.

**In the VM:** nothing new. `freeze` is a deep copy, or nothing when it is not needed. Objects are counted and freed as usual.

### Tuples and destructuring

```thrud
fn minMax(values: int[]) -> (min: int, max: int) { … }

let range = minMax(scores)
print(range.max)

let (low, high) = minMax(scores)
(a, b) = (b, a)                     // swap
```

Names of elements are optional; without them, `.0`, `.1`… are used. Tuples are the way to return several values.

**In the VM:** a tuple is just consecutive registers. Returning two values is `Ret A, 2`, with no allocation.

## Expressions and operators

From highest to lowest precedence:

| Level | Operators | Notes |
|---:|---|---|
| 1 | `a.b` `a?.b` `f(x)` `a[i]` `a?[i]` `a!` `x++` `x--` | |
| 2 | `-a` `!a` `~a` `++x` `--x` `start f()` `try? f()` | |
| 3 | `a as T` `a as! T` `a with { … }` | |
| 4 | `*` `/` `%` | |
| 5 | `+` `-` | |
| 6 | `<<` `>>` | `>>` keeps the sign on signed types and not on unsigned ones |
| 7, 8, 9 | `&`, then `^`, then `\|` | Above comparisons, so `flags & Mask == 0` does what it looks like |
| 10 | `??` | Right to left |
| 11 | `a..b` `a..=b` | |
| 12 | `<` `<=` `>` `>=` `==` `!=` `===` `!==` `is` | Cannot be chained: `a < b < c` is an error |
| 13 | `&&` | Stops early (L8) |
| 14 | `\|\|` | Stops early |
| 15 | `x => …`, `throw e`, `if` and `match` as expressions | |
| 16 | `=` `+=` `-=` `*=` `/=` `%=` `&=` `\|=` `^=` `<<=` `>>=` `??=` | Right to left: `a = b = 0` |

- **Assignment is an expression** (**decided 17 December 2026**, Marc), as in C#. Forms: `=`, `+= -= *= /= %= &= |= ^= <<= >>= ??=`. Its value is the value stored, of the target's type: for `=`, the right side after conversion (a property's `get` is not called again); for `+=` and the rest, the new value; for `??=`, the final value of the target, not nullable. `a?.b = x` gives `T?`, null if `a` was null. Right to left: `a = b = 0` assigns 0 to `b` and then to `a`.
  - **Protection:** an assignment that is the whole condition of `if`, `while`, `do … while` or a `case … if`, or an operand of `&&` or `||`, is an error unless it is in parentheses: `if a = b` does not compile, `while (line = read()) != null` does. This keeps `=` written for `==` from compiling.
  - A warning when the value of an assignment is used in an expression that also reads or writes the same variable: `a = (a = 1) + a`. The result is defined (left to right), but hard to read.
- **Increment and decrement** (**decided 17 December 2026**, Marc): prefix and postfix are different and both are expressions. `++x` adds 1 and gives the new value; `x++` adds 1 and gives the value before. The same with `--`. The operand is a modifiable place (a `var`, a `var` field, an element, a property or indexer with `get` and `set`, a `ref`), evaluated once; never a `let` or a `readonly` value. For integers, floating point, `char` and types that define them. Integers wrap, or throw inside `checked`. Evaluation stays left to right, so `items[i++] = next()` uses the old `i` and then calls `next()`; using the same variable twice in an expression that increments it is a warning.
- `==` compares values: numbers, strings, structs field by field, enums. Classes compare identity unless they replace `equals`. `===` always compares identity and only accepts references.
- Evaluation order is left to right, always.
- There is no power operator: `x.pow(2.0)`.

### Conditional expression

`if` and `match` can produce a value. Each branch is a single expression, or a block whose last expression is the value (L22):

```thrud
let label = if hp < 20 { "critical" } else { "fine" }
```

### Overflow

Integers wrap, as already fixed in architecture.md. Where overflow would be a bug (gold, experience), `checked` throws `OverflowException` (L13):

```thrud
gold = checked(gold + reward)

checked {
    total = price * count
    total += tax
}
```

`checked` affects the operators and conversions written inside it, not the functions called. Dividing an integer by zero always throws `DivideByZeroException`.

**In the VM:** one typed opcode per operation. `checked` has no opcodes yet: see [What the VM still needs](#what-the-vm-still-needs).

## Null safety

**Decided:** `T` is never null; `T?` can be. The compiler does not let a `T?` be used as a `T` without looking.

```thrud
var target: Creature? = null

target?.attack()                          // only if there is one
let name = target?.name ?? "nobody"       // value if there is none
target ??= findEnemy()                    // assign only if null
target!.attack()                          // NullReferenceException if null

if let enemy = target { enemy.attack() }  // unwrap with a name
if let enemy = target && enemy.hp > 0 { … }

let enemy = target else { return }        // unwrap or leave (L21)
enemy.attack()

while let next = queue.pop() { handle(next) }
```

- **Narrowing** (L7): after checking a **local or parameter**, the compiler treats it as non-null while nothing can have changed it. The same happens with types after `is`. It does not work on fields and properties, because any call could change them; use `if let`.
- **`if let` copies and checks** (**decided 17 December 2026**, Marc): `if let x = y` copies `y` into a new local and runs the block if it is not null. It exists for what narrowing cannot do: fields, properties, results of calls (evaluated once) and `while let`. With a local or parameter it adds nothing, so `if let x = y` where `y` is a local or parameter gives a warning: "use `if y != null`". The same for `while let` and `let … else`.

```thrud
fn heal(who: Creature?) {
    if who == null { return }
    who.hp += 10               // who is a Creature here
}
```

- The block of `let … else` must leave: `return`, `break`, `continue`, `throw` or `panic()`.
- `?.` gives the nullable version of the member's type: `target?.hp` is `int?`.

**In the VM:** `JmpIfNull` and `JmpIfNotNull` on references, `JmpIf` and `JmpIfNot` on the presence flag of value types. `!` is `CheckNotNull`. Narrowing costs nothing.

## Control flow

```thrud
if hp <= 0 { die() } else if hp < 20 { flee() } else { attack() }

while alive { … }

do { roll() } while result < 10

for enemy in enemies { … }
for i in 0..10 { … }                // 0 to 9
for i in 1..=10 { … }               // 1 to 10
for i in (0..100).step(10) { … }
for i in (0..10).reversed() { … }
for (i, enemy) in enemies.indexed() { … }
for (name, count) in inventory { … }
for ref p in particles { p.age += dt }   // changes the elements in place

outer: for row in rows {
    for cell in row {
        if cell.isExit { break outer }
    }
}
```

- Parentheses around the condition are not needed, so something must mark where the condition ends: a block, or `=>`.
- **Without braces** (**decided 17 December 2026**, Marc): `=>` followed by a single statement replaces a block, the same `=>` as in arrow bodies and `match` cases:

```thrud
if hp <= 0 => die()
else if hp < 20 => flee()
else => fight()

while i < n => i++
for e in enemies => e.act(dt)
let target = find(id) else => return
try => save() catch e: IOException => log(e) finally => close()
defer => file.close()
let label = if hp > 0 => "alive" else => "dead"
```

  - It goes after `if`, `else`, `while`, `for`, `try`, `catch`, `finally`, `defer` and the `else` of `let … else`, and in `if` expressions. Not in `do … while`, where the closing `while` would read as a new loop.
  - **One statement, starting on the same line** as `=>`. It may continue on the next lines by the usual rules, but a second statement is never part of it (and putting one after it with `;` on the same line is an error), so an indented second line that looks like part of the `if` is not (Apple's "goto fail").
  - **It cannot be `if`, `while`, `do`, `for`, `try`, `match`, `defer` or a declaration.** Nesting needs braces, so there is no dangling `else`: every `else` belongs to the chain it is in. `if a => if b => x() else => y()` does not compile.
  - Each link of an `if … else if … else` chain chooses its own form; they can be mixed.
  - In a condition, a lambda goes in parentheses, so that `if x => y` is never read as the lambda `x => y`.
- There is no C-style `for (;;)`: ranges cover it.
- `for ref` requires an array, a `Span`, a fixed array or a `List`. It avoids copying large structs.
- Changing the size of a `List` or `Map` while iterating over it throws `InvalidOperationException`.

### Iteration

Any type with these members can be used in `for`; the interface is `Iterable<T>`:

```thrud
interface Iterable<out T> { fn iterator() -> Iterator<T> }
interface Iterator<out T> { fn moveNext() -> bool; prop current: T { get } }
```

The standard collections return a struct as their iterator, and `for` uses that type directly, so nothing is boxed or allocated.

**In the VM:** a `for` over a range, with or without `step` and `reversed`, is a counter and one fused compare and jump. Over an array it is the same plus `LdElem…`. `for c in s.chars()` is `Utf8Next`.

## Pattern matching

```thrud
match effect {
    case .None => {}
    case .Damage(amount, kind) if kind == .Fire => burn(amount)
    case .Damage(amount, _) => hurt(amount)
    case .Teleport(to) => {
        position = to
        playSound("teleport")
    }
}

let grade = match score {
    case 100 => "perfect"
    case 80..100 => "great"
    case 50 | 60 | 70 => "round number"
    case >= 50 => "pass"
    case _ => "fail"
}
```

| Pattern | Matches |
|---|---|
| `5`, `"key"`, `'a'`, `true`, `null` | That value |
| `1..10`, `'a'..='z'` | A range |
| `< 10`, `>= MaxLevel`, `== limit` | A comparison. `==` is how a constant or variable is compared |
| `.Damage(amount, _)`, `.Damage(kind: .Fire)` | An enum case and its data, by position or by name. Data that is not mentioned is ignored |
| `name` | Anything, and gives it a name |
| `_` | Anything |
| `is Enemy`, `is Enemy e` | An object of that type |
| `(0, y)` | A tuple |
| `{ hp: 0, name }` | Fields or properties: `hp` is 0; `name` is given a name |
| `a \| b` | Either one; both must give the same names |

- `if` after a pattern adds a condition.
- A `match` must cover every value. On enums and `bool` the compiler lists the missing cases, so adding a case to an enum points to all the places to review. Other types need `case _`.
- The first case that matches wins. A case that can never be reached is an error.
- The compared value is evaluated once.
- Patterns also work in conditions: `if x is Enemy e && e.hp > 0`, `if effect is .Damage(amount, _) { … }`.
- A bare name always creates a new variable. It never compares with an existing one, which is a classic source of mistakes in other languages.

**In the VM:** `Switch` for enums and dense integers, fused comparisons for the rest, `IsType` for types, the `string.equals` intrinsic for text.

## Functions

```thrud
fn add(a: int, b: int) -> int {
    return a + b
}

fn double(x: int) -> int => x * 2        // a single expression

fn spawnWave(size: int, kind: string = "goblin", boss: bool = false) { … }

spawnWave(5)
spawnWave(5, boss: true)                 // named arguments
```

**Arrow bodies** (**decided 17 December 2026**, Marc): `=>` replaces a block that would hold a single expression or statement, at least everywhere C# allows it:

| Where | Example |
|---|---|
| Functions, methods, local functions, `co fn`, callers | `fn double(x: int) -> int => x * 2` |
| Computed properties and indexers | `prop isDead: bool => hp <= 0` |
| `get` and `set` | `set => field = value.clamp(0, maxHp)` |
| Operators | `operator -(a: Money) -> Money => Money(-a.amount)` |
| Constructors, also with a header | `constructor(n: string) : super(n) => World.register(this)` |
| `static constructor` | `static constructor => Table.fill()` |
| Lambdas | `λx => x * 2` |
| Cases of `match` | `case .Idle => wander()` |

- With a result, what follows `=>` is an expression whose value is returned, `throw` included.
- Without a result (`set`, constructors, functions without `->`), the value of the expression is discarded: `set => field = value`, `fn reset() => hp = 0`. A declaration (`let`, `var`) cannot be an arrow body.
- The body ends with the line, by the usual rules, or with `;`. For more than one statement, a block.

- Parameters need a type. The result type is written after `->`; without it, the function returns nothing.
- A block returns with `return` (L4). The short form is `=>`.
- **Default values** must be constants, `null` or structs made of constants. The caller's code supplies them.
- **Named arguments** go after the positional ones, in any order. They are evaluated in the order written.
- **Overloads** (L18): several functions can share a name if their parameter types differ. The result type does not count. If two fit equally well, it is an error, never a silent choice.
- **Variable number of arguments:** `params` receives a `Span`, so nothing is allocated.

```thrud
fn sum(params values: Span<int>) -> int { … }
sum(1, 2, 3)
sum(scores)                              // an array also fits
```

- **Nested functions** are allowed, can be recursive and can use the surrounding variables.

### `ref`, `in` and `out`

**Decided** that they exist. They are written both in the declaration and in the call:

```thrud
fn takeDamage(ref hp: int, amount: int) { hp -= amount }
fn determinant(in m: Matrix) -> float { … }     // read-only, avoids copying a large struct
fn find(id: ItemId, out item: Item) -> bool { … }

takeDamage(ref enemy.hp, 5)
if find(7, out let item) { use(item) }
```

- `in` can be omitted in the call, since it does not change anything.
- `out` must be assigned before returning normally. For new code, `T?` or a tuple is usually clearer.
- They cannot be stored, captured by a closure, or be parameters of a `co fn`, where they could outlive what they point to.
- A property is not a place in memory, so it cannot be passed by `ref`.

**In the VM:** a borrowed pointer (`FldPtr`, `ElemPtr`, `GlobPtr`, `FramePtr`) and the `Ind` family. Normal parameters go in registers; references are borrowed and not counted. `params` puts the values in the caller's memory area.

## Function values and closures

```thrud
let double = (x: int) => x * 2
let greet = () => print("hi")
enemies.sort((a, b) => a.hp - b.hp)
let living = enemies.filter(e => e.hp > 0)
button.clicked += () => {
    count += 1
    refresh()
}

let op: fn(int, int) -> int = add        // a function by its name
let act = enemy.attack                   // a method with its object
```

- Parameter types are deduced when the context gives them (L12).
- In a block, the result is given with `return`.
- A closure captures `let` variables by copy and shares `var` variables with the function that declares them, as in C#.
- It captures objects **strongly**. An object that keeps a closure that uses the object is a cycle that is never freed, so the compiler warns when a closure that uses `this` is stored in `this`. A capture list avoids it:

```thrud
timer.elapsed += [weak this] () => this?.refresh()
```

**In the VM:** `LoadFunc` plus an environment. A closure that captures nothing does not allocate; one that captures creates one object. Captured `var`s live in an object shared with the function.

## Structs

```thrud
struct Vector2 {
    var x: float = 0
    var y: float = 0

    static let Zero = Vector2(0, 0)

    prop length: float => (x * x + y * y).sqrt()

    readonly fn dot(other: Vector2) -> float => x * other.x + y * other.y

    fn normalize() {
        let l = length
        if l > 0 { x /= l; y /= l }
    }
}

var v = Vector2(3, 4)
let w = Vector2(y: 1)
v.normalize()
let up = v with { x: 0 }        // a copy with some fields changed
```

- A struct is a value: assigning or passing it copies it.
- Members use fields directly; `this.` is only needed when a local has the same name.
- **Constructor:** if none is written, a struct has one with its non-private fields in order; those with an initial value are optional. Writing a `constructor` replaces it.
- **Methods** can change the struct unless marked `readonly fn` ([readonly](#read-only-readonly)). Those that change it cannot be called on a `let`, a parameter or a temporary value, and cannot be `co fn`, because the changes are stored when they return. The `set` of a property counts as changing.
- Structs do not inherit (**decided**) but implement interfaces. They cannot contain themselves.
- `==`, `hash()` and `toString()` are created automatically from the fields ([members of every type](#members-of-every-type)).

**In the VM:** one register per field. A method that is not `readonly` receives the fields and returns them; the caller stores them back. `with` changes only the registers of those fields.

## Classes

```thrud
abstract class Creature {
    public let name: string
    public var hp: int

    constructor(name: string, hp: int) {
        this.name = name
        this.hp = hp
    }

    public virtual fn describe() -> string => $"{name} ({hp} HP)"
    public abstract fn act(dt: float)
}

class Orc : Creature, Damageable {
    var rage: float = 0
    weak var leader: Creature? = null

    constructor(name: string) : super(name, 80) {      // the parent first
        print(describe())                               // this is complete
    }

    public override fn describe() -> string => $"{super.describe()}, rage {rage}"
    public override fn act(dt: float) { rage += dt }
    public fn damage(amount: int) { hp -= amount }
}

let orc = Orc("Grom")
```

- **Decided 17 December 2026** (Marc), for classes and structs: constructors are written `constructor(…)` and the object refers to itself as `this`. `super(…)` calls the parent's constructor and `this(…)` another one of the same type.
- An object is created by calling the type, like a struct (L2).
- Methods are not virtual unless they say so: `virtual` to allow changing them, `override` to change them, `abstract` to require it, and `sealed` to stop it, on a method or a class.
- `static` members belong to the type. A `static constructor { }` block, or `static constructor => …`, runs once, when the module is loaded.
- **Several constructors** are allowed. One that calls another does it in its header, `: this(…)`, alone, and leaves the assignment of fields to it.
- A class that does not write one has a constructor without parameters, if every field has an initial value.
- There are no destructors (**decided**).

### Order of construction

**Decided 17 December 2026** (Marc): the parent's constructor and another constructor of the same type are called in the **header**, after `:` and before the body, as in C#. The header can also assign own fields, as C++'s initializer lists. A constructor whose header does everything has no body and ends with `;`.

```thrud
class Door : Entity {
    let key: ItemId
    var isOpen: bool

    constructor(key: ItemId) : super("door"), key = key, isOpen = false;
    constructor() : this(ItemId(0));
}

class Turret : Building {                   // Building's constructor calls a virtual method
    let weapon: Weapon
    constructor(w: Weapon) : weapon = w, super("turret") {
        aim()                                // the object is complete
    }
}
```

The VM does not check non-nullable references when it uses them, so the language guarantees that no one sees a field without a value. The order, checked by the compiler:

1. The initial values written in the fields' declarations, in order.
2. The header, left to right: own fields and `super(…)` or `this(…)`.
3. The body. Until the last own field without a value is assigned, `this` can only be used to assign own fields; from then on, freely.

- **The parent first, whenever possible.** `super(…)` goes first in the header, or is implicit if the parent has a constructor without parameters. It goes later only when it must: when the parent's constructor is **open**, that is, it calls a virtual method or uses `this` for anything other than its own fields (passing it, capturing it, subscribing it, calling its methods), directly or through its own parent. Then the own fields without an initial value are assigned in the header before `super(…)`, so that the virtual method finds them ready. The compiler requires each order and says why. An implicit `super()` goes last in that case.
- With a closed parent, fields can also be assigned in the body, as in a class without a parent.
- Header expressions cannot use `this`. For something complex, a `static` function. Each field is assigned once in the header; the body can change `var` fields afterwards.
- `: this(…)` goes alone in the header. `super(…)` appears only in the header, once.
- Whether a constructor is open is recorded in the module's metadata. If a new version of a parent becomes open, a child compiled with `super(…)` first is not loaded, with an error asking to recompile it, rather than running unsafely.
- Structs have no `super(…)`; their header can call `this(…)` or assign fields.

**In the VM:** `New`, then `Call` to the constructor. Non-virtual methods, and virtual ones that the compiler can resolve, use `Call`; others use `CallVirt`.

## Properties and indexers

**Decided** that they exist and that they are not fields. **Decided 17 December 2026** (Marc): they are declared with `prop`, so a field (`var`, `let`) and a property, which runs code, are told apart at a glance:

```thrud
class Player {
    var gold = 0                                       // field
    public prop level: int { get; private set } = 1     // automatic property
    public prop isRich: bool => gold > 1000             // computed, read-only

    public prop hp: int {
        get => field
        set {
            field = value.clamp(0, maxHp)
            hpChanged(field)
        }
    } = 100

    public prop this[slot: int]: Item? {                // indexer: player[3]
        get => items[slot]
        set { items[slot] = value }
    }
}
```

- Inside an accessor, `field` is the hidden storage and `value` the assigned value, as in C# 14.
- The initial value goes straight to the storage, without calling `set`.
- Properties can be `virtual`, `abstract`, `override` and part of an interface.

**In the VM:** functions. The compiler inlines simple ones, which then cost the same as a field.

### Callers: fn this

**Decided 17 December 2026** (Marc): a value can be called like a function. As the indexer is a property named `this`, the caller is a method named `this`:

```thrud
struct Curve {
    let keys: Key[]
    public prop this[i: int]: Key { get => keys[i] }          // indexer: curve[2]
    public readonly fn this(t: float) -> float { … }              // caller: curve(0.5)
    public readonly fn this(t: float, wrap: bool) -> float { … }
}

let y = curve(0.5)
let z = level.curves[2](0.5, wrap: true)
```

- It is an ordinary instance method without a name, so it has everything a method has: `readonly`, overloads, generics, default values, named arguments, `params`, `ref`, `in`, `out`, `virtual`, `abstract`, `override`, `co fn`. In classes, structs, enums, interfaces and extensions. It cannot be `static`: `Curve(…)` is a constructor.
- Any expression of that type can be called: a variable, a field, an element, a result. A nullable one is called as a nullable function value is.
- **Names:** in `x.f(1)`, a method `f` wins; otherwise `f` is a field or property and its value is called, whether it is a function value or has `fn this`.
- **Inside the type**, `this(…)` calls the caller, also inside a constructor's body: another constructor is called in the header.
- It cannot be taken as a value, since it has no name: `λt => curve(t)`. A type with `fn this` does not convert to a function type, because that would allocate without being seen.
- An interface can ask for it, so generic code can call a `T`: `interface Sampler { readonly fn this(t: float) -> float }` and `fn bake<T: Sampler>(s: T)` uses `s(0.5)`.

**In the VM:** a normal method call: `Call`, `CallVirt` if virtual, `CallIface` through an interface. Nothing new.

## Interfaces

```thrud
public interface Damageable {
    prop hp: int { get }
    fn damage(amount: int)
    readonly fn isDead() -> bool => hp <= 0        // default implementation
}

struct Barrel : Damageable {
    public var hp: int = 10
    public fn damage(amount: int) { hp -= amount }
}
```

- They can contain methods, properties, indexers and events, with or without a default implementation (events never have one), and extend other interfaces. They have no fields. A struct cannot implement an interface that asks for an event. A field of the class can implement a property of the interface.
- A `readonly fn` of an interface can be called on a read-only value, and only a `readonly fn` implements it.
- Two ways to use one, with different costs:

```thrud
fn blast<T: Damageable>(ref target: T) { target.damage(5) }   // no boxing: compiled for each struct
fn blastAny(target: Damageable) { target.damage(5) }          // a struct is boxed: warning
```

A boxed struct is a copy: changing it does not change the original. A value of interface type is a reference, so its methods that are not `readonly` can be called even from a `let` or a parameter, unless its type is `readonly`.

**In the VM:** object plus itable; `ToIface` once and `CallIface` per call. `Box` for value types.

## Enums

```thrud
enum Rarity { Common, Rare, Epic }

enum Layer: u8 { Ground = 1, Water = 2, Air = 4 }

enum Effect {
    None
    Damage(amount: int, kind: DamageType)
    Teleport(to: Vector3)

    fn isHarmful() -> bool => this is .Damage
}

let r: Rarity = .Epic                     // the type is known, so it can be omitted
let e = Effect.Damage(10, kind: .Fire)

[Flags]
enum Keys: u32 { Up = 1, Down = 2, Jump = 4 }
let keys = Keys.Up | .Jump
if keys.has(.Jump) { jump() }
```

- Cases are separated by commas or new lines.
- Without data, an enum is an integer (`int` by default). With data, it is a value with the case and its data (**decided**).
- `r.name` gives the case's name and `Rarity.all` the list of cases, for enums without data.
- A recursive enum needs a class, an array or a `List` in the recursive position.

**In the VM:** the tag plus the flattened fields of the cases. An enum with several large cases uses many registers; the compiler keeps large ones in memory.

## Operators and extensions

```thrud
struct Money {
    let amount: i64

    operator +(a: Money, b: Money) -> Money => Money(a.amount + b.amount)
    operator *(a: Money, n: i64) -> Money => Money(a.amount * n)
    operator -(a: Money) -> Money => Money(-a.amount)
}
```

- Can be defined: `+ - * / % & | ^ << >> ~`, unary `-`, `++` and `--`. At least one operand must be of the type itself.
- **`++` and `--`** can be defined together or each form apart:

```thrud
struct Version {
    var major: int
    var minor: int

    // The step: gives both forms, ++v and v++
    operator ++(v: Version) -> Version => Version(v.major, v.minor + 1)

    // Or each form with its own body, receiving the place by ref
    operator prefix --(ref v: Version) -> Version { v.minor -= 1; return v }
    operator postfix --(ref v: Version) -> Version { let old = v; v.minor -= 1; return old }
}
```

  - `operator ++(a: T) -> T` is the step. With it the compiler builds `++x` as `x = step(x)`, giving `x`, and `x++` as keeping the old value, `x = step(x)`, giving the old one.
  - `operator prefix ++(ref x: T) -> R` and `operator postfix ++(ref x: T) -> R` replace one form each, so a type can change itself in place without copying, or a class can avoid creating an object. `R` can be any type. A form that is not written comes from the step if there is one; otherwise it does not exist and using it is an error. One form is never built from the other, because for a class the old value would be the same object.
  - `prefix` and `postfix` are words only here. Defining `++` does not define `+=` or the other way round.
- `!=` comes from `==`, and `+=` from `+`. `< <= > >=` come from implementing `Comparable<T>`, with `compareTo`.
- `==` and `!=` are not defined as operators: they call `equals` ([equality](#equality-equals-and-)).
- `&&`, `||`, `??`, `=` and `===` cannot be defined.
- **Explicit conversions** (**decided 17 December 2026**, Marc): explicit ones are written `T(x)`, like `int(x)`, and come from a constructor of `T` or from a conversion operator, which lets a type that is not `T` define conversions in both directions:

```thrud
struct Vector4 {
    …
    operator Color(v: Vector4) => Color(v.x, v.y, v.z, v.w)       // Vector4 to Color
    operator Vector4(c: Color) => Vector4(c.r, c.g, c.b, c.a)      // Color to Vector4
}

extend physics.Point {                                            // between two types of others
    operator math.Vector2(p: physics.Point) => math.Vector2(p.x, p.y)
    operator physics.Point(v: math.Vector2) => physics.Point(v.x, v.y)
}

let c = Color(myVector)
```

  - `operator T(x: S)` converts `S` to `T`; its result is `T`, so it is not written. It is static, like every operator.
  - It can be declared in `S`, in `T`, or in an extension of either, which is the only operator an extension can add. An extension's conversion is seen where the extension is imported.
  - `T(x)` looks at the constructors of `T` with one parameter and the conversion operators from the type of `x` to `T` that are visible. The type of `x` must be exactly `S` (or a subclass, for classes); there are no chains `S` to `U` to `T`. Two candidates are an ambiguity error at the call; a constructor and a conversion with the same parameter type in the same module are an error at the declaration.
  - It cannot redefine a conversion the language already has: between numbers, to a parent or an interface, to `T?`, `any` or `Span`.
  - It can be generic, `operator List<T>(s: Set<T>)`, and can throw if the value does not fit.
  - `as` and `as!` never use them: they check, they do not convert.
- **Implicit conversions** (**decided 17 December 2026**, Marc): `implicit operator T(x: S)` also lets an `S` be used where a `T` is expected, without writing `T(x)`. They exist so that library and user types need no special rules: the conversions of `T[]`, `List<T>` and `T[N]` to `Span<T>` are declared this way in the library. Limits, so that overloads stay predictable and costs stay visible:
  - Declared only in `S` or `T`, never in an extension, so that what a line does does not depend on the imports.
  - At most one user conversion per value, never chained. Before it nothing; after it, only `T` to `T?`, to a parent or to an interface.
  - In overloads, a candidate that needs no user conversion beats one that does. Two that need one are an ambiguity error at the call.
  - Not applied to the object of a member access (`x.method()` does not look in `T`), to `ref` and `out` arguments, to the operands of `==`, `===`, `is`, `as` and `??`, or to deduce generic arguments.
  - It cannot redefine a conversion the language already has, nor convert to or from `any`, an interface, or a parent or child of the other type.
  - It should be cheap and should not fail. The compiler warns if its body can throw, and if it creates a class object (a cost hidden in a line that looks free).
  - Every implicit conversion can also be written explicitly, `T(x)`.

```thrud
public stack struct Span<out T> {
    implicit operator Span<T>(a: T[]) => …
    implicit operator Span<T>(l: List<T>) => …
}

struct Angle {
    let radians: float
    implicit operator float(a: Angle) => a.radians       // free and lossless
}
```


**Extensions** add methods and computed properties to types from other modules. They are used where they are imported:

```thrud
extend Creature {
    public prop isWounded: bool => hp < maxHp / 2
    public fn healFully() { hp = maxHp }
}
```

They cannot add fields, events, operators other than conversions, constructors, interfaces or virtual methods, and do not replace existing members. They are normal functions, with the cost of a direct call.

## Generics

**Decided:** as in .NET, specialized for value types and shared for references.

```thrud
fn max<T: Comparable<T>>(a: T, b: T) -> T => if a > b { a } else { b }

class Pool<T> where T: class, Resettable, constructor() {
    let free: List<T> = []

    public fn take() -> T => free.pop() ?? T()
    public fn give(item: T) { item.reset(); free.add(item) }
}

let biggest = max(3, 7)                 // T is deduced
let pool = Pool<Bullet>()
```

| Constraint | Requires |
|---|---|
| `T: Interface`, `T: BaseClass` | Implementing or inheriting it. Several are joined with `,` in `where` |
| `T: class`, `T: struct`, `T: enum` | That kind of type |
| `T: constructor()` | A public constructor without parameters, so that `T()` can be used |

- Without constraints, a `T` can only be stored, passed and tested with `is`.
- `List<Orc>` is not a `List<Creature>`: adding a goblin to it would be valid through the second type. Functions that only read take a read-only view, `readonly List<Creature>`, which is covariant, or `ReadOnlyList<Creature>` to accept arrays too.

### Variance

**Decided 17 December 2026** (Marc): generics have covariance and contravariance. Declared on the type parameter, as in C# and Kotlin:

```thrud
interface Source<out T> { fn next() -> T? }          // covariant: only gives T
interface Sink<in T> { fn put(item: T) }              // contravariant: only receives T
interface Converter<in A, out B> { fn convert(value: A) -> B }

let orcs: Source<Orc> = …
let creatures: Source<Creature> = orcs                // a Source<Orc> is a Source<Creature>
let log: Sink<Creature> = …
let orcLog: Sink<Orc> = log                           // a Sink<Creature> accepts orcs
```

- **Where `T` can appear.** `out T`: results, get-only properties, event data, `yields`. `in T`: parameters by value or `in`, set-only properties. Neither: `ref` and `out` parameters, properties with `get` and `set`, `var` fields. `T?` counts as `T`. As the argument of another generic, the position takes that parameter's variance, reversed for `in`; a parameter of function type reverses again, so `fn each(f: fn(T))` is an output position. The compiler checks every position.
- **Function types** are variant without declaring it: contravariant in their parameters, covariant in their result. `fn(Creature) -> Orc` fits where `fn(Orc) -> Creature` is expected. `ref` and `out` parameters are invariant. Event handlers follow the same rule.
- **Which types declare it** (**decided 17 December 2026**, Marc): interfaces, always; classes, structs and enums **through `readonly`**. A class, struct or enum can declare `out T` if `T` only goes out in all its read-only members (`readonly fn`, getters and reading fields); its other members can use `T` freely, since they cannot be called through a read-only view. Then `readonly C<Orc>` is a `readonly C<Creature>`, while `C<Orc>` stays invariant: `C<Creature>` would let a goblin in through a non-read-only method. `in T` is the opposite: `T` only goes in in the read-only members. For `readonly class`, `readonly struct` and `readonly enum`, whose values are always read-only, the conversion always applies: `Option<Orc>` is an `Option<Creature>`. Since `readonly` is deep, `readonly List<Orc>` and `readonly List<readonly Orc>` are the same type.

```thrud
public class Box<out T> {
    var item: T
    public readonly fn get() -> T => item        // T goes out: valid
    public fn put(x: T) { item = x }             // not read-only: anything goes
}
let view: readonly Box<Creature> = orcBox        // valid
let raw: Box<Creature> = orcBox                  // error: raw.put(goblin)
```

- **Which conversions count:** only those that keep the representation, so variance costs nothing: subclass to parent class; class, array or string to `any`; a reference to its nullable type; and between compatible function types. Not value types (`Source<int>` is not a `Source<i64>` or a `Source<any>`), and not a class to an interface (L27), because an interface value carries its itable next to the object.
- A type cannot implement the same variant interface twice with arguments that convert into each other.
- `is`, `as` and generic constraints take variance into account: `Orc` implementing `Comparable<Creature>` satisfies `T: Comparable<T>` with `T = Orc`.
- **Library:** interfaces `Iterable<out T>`, `Iterator<out T>`, `ReadOnlyList<out T>` (implemented by arrays and lists), `ReadOnlyMap<K, out V>` (by maps), `Comparable<in T>`, `Coroutine<out R>`, `Generator<out T>`; types `T[]`, `List<out T>`, `Set<out T>`, `Span<out T>` and `Map<K, out V>`, covariant through `readonly`. `contains` and `indexOf` of all of them are extensions, since a read-only member could not receive a `T`; an extension sees the elements as the view's type, so comparing an orc with a goblin is safe.
- There is no use-site variance (`List<out Creature>`): read-only views cover it.

**In the VM:** a conversion known when compiling emits nothing: references to orcs and to creatures are the same pointer, and the itable of `Source<Orc>` serves as that of `Source<Creature>`, since reference arguments share code. The same holds for a generic class seen through `readonly`. At run time, `IsIface`, `ToIface`, `IsTypeDyn` and `CheckTypeDyn` must accept an interface, and `IsType` and `CheckType` an instantiation of a generic class, that is compatible through variance: see [What the VM still needs](#what-the-vm-still-needs).
- `f<A>(x)` is read as a generic call only if what is between `<` and `>` can be types and the next character is one of `( ) ] } , . ; : ?` or an equality operator, as in C#. The `>>` of `List<List<int>>` closes two lists.

**In the VM:** specialized code for value types. Interfaces and function values take two registers, so as type arguments they are also specialized. Classes, arrays and strings share code, with the type as a hidden argument.

## Collections, spans and fixed arrays

```thrud
let scores = [10, 20, 30]                // List<int> (L10)
let ages = ["Ana": 30, "Leo": 25]        // Map<string, int>
let tags: Set<string> = ["fire", "boss"]
let fixed: int[] = [1, 2, 3]             // array, because the type says so
let empty: List<Item> = []

scores.add(40)
scores[0] = 11
let first = scores.first ?? 0

ages["Eva"] = 41
let a = ages["Ana"]                      // KeyNotFoundException if missing (L11)
let b = ages.get("Bob") ?? 0             // int?
```

| Type | Use |
|---|---|
| `T[]` | Fixed length, the fastest |
| `List<T>` | Grows |
| `Map<K, V>` | By key. `K` needs `==` and `hash()`. Iterates in insertion order, so results do not depend on hashes |
| `Set<T>` | Without duplicates, also in insertion order |
| `T[N]` | Inside a struct or local, without allocation |
| `Span<T>` | View of part of an array, list, fixed array or game memory |

### Collection literals

**Requested by Marc** (17 December 2026): literals work for every collection, including arrays and the user's own types, and there is an indexed literal, like JavaScript objects or Lua tables.

```thrud
let all = [..party, boss, ..reinforcements]     // sequence, with spread
let costs: int[] = [0: 10, 3: 40]               // indexed by position: [10, 0, 0, 40]
let byId: Map<ItemId, Item> = [sword.id: sword] // indexed by key
let cfg = { volume: 0.8, music: 0.5 }           // with names: (volume: f64, music: f64)
let pos: Vector2 = { x: 1, y: 2 }               // Vector2(x: 1, y: 2)
let ring: RingBuffer<float> = [0.5, 1.0]          // user type with constructor[]
```

| Literal | Built by |
|---|---|
| `[a, b, ..xs]` | The type's `constructor[]` |
| `[k: v, ..m]` | The type's `constructor[:]`. For arrays and lists, keys are positions |
| `{ name: v }` | Without an expected type, a tuple with names. A `Map` or `constructor[:]` whose key is `string`; for any other type, its constructor with named arguments |

- The expected type (variable, parameter, result) decides what is built. Without one, `[…]` is a `List` (L10, decided 17 December 2026, Marc), `[k: v]` a `Map` and `{…}` a tuple with names.
- **`{ name: v }` without an expected type** (**decided 17 December 2026**, Marc; L29): a tuple with those names and the types of the values, in written order, as C#'s anonymous types but a value: no allocation, no refcounting, fields in registers. `{ name: "Grom", hp: 80 }` is a `(name: string, hp: int)`; it can be read by name, destructured, changed with `with`, passed and returned, and compares, hashes and prints as any tuple. A single field makes a tuple of one element, `{ hp: 80 }` is `(hp: int)`, the only way to get one. A `Map` must be asked for: `let m: Map<string, int> = { a: 1 }` or `["a": 1]`. For `ReadOnlyList<T>` and `Iterable<T>` the literal builds a `List`; for `ReadOnlyMap<K, V>`, a `Map`.
- `..xs` spreads anything that `for` can iterate, ranges included: `[0, ..(1..=5)]`. In an indexed literal, `..m` copies another map's entries; a repeated key keeps the last value.
- **Indexed arrays and lists:** the length is the highest key plus one (`N` for a `T[N]`, where a key out of range is an error). Missing positions take the zero value, so a type without one needs every position. Constant keys that are negative or repeated are compile errors; a computed negative key throws `IndexOutOfRangeException`.
- **Names:** a name that is not an identifier goes between backticks. A `{` that would open a block does not start a literal: at the start of a statement, or right after `if`, `while`, `for`, `match`, `else`, `return` or `=>`; parentheses make it a literal there. Inside a sequence literal, a leading `..` always spreads; an open range goes in parentheses.
- **Literal constructors** (L28): a type accepts `[a, b]` with `constructor[](params items: Span<T>)` and `[k: v]` with `constructor[:](params entries: Span<(K, V)>)`. One of each per type, in classes and structs, with any visibility. They can also be called as normal constructors. Entries arrive in written order, repeated keys included; what to do with them is the type's decision.

```thrud
public class RingBuffer<T> {
    let items: T[]
    public constructor[](params items: Span<T>) { this.items = items.toArray() }
}
```

**In the VM:** for library types, one allocation with the exact size, then stores. For user types, the elements go to the frame's memory area and the constructor is called once, as with `params`. A spread whose length is unknown goes through a temporary list. No new opcodes.

### Creating arrays

```thrud
let grid = Array<int>(100)               // zeros
let names = Array(10, fill: "")          // every element the same
let squares = Array(10, i => i * i)      // computed from the index
```

`Array<T>(n)` requires a `T` for which zero is a valid value: numbers, `bool`, `char`, any `T?`, enums with a case 0 that has no data, and structs or tuples made of those whose fields are not private. An array of `Creature` or `string` needs one of the other two forms. This is necessary because the VM creates arrays full of zeros, and a zero in a non-nullable reference would be a null that no one checks. The elements of a `T[N]` follow the same rule.

### Fixed arrays and spans

```thrud
struct Inventory {
    var slots: ItemId[8]                 // 32 bytes inside the struct
}

let middle = scores[1..3]                // Span<int>, without copying
for ref s in middle { s *= 2 }           // changes the original list
let copy = middle.toArray()
```

**Stack-only types: `stack struct`** (**decided 17 December 2026**, Marc; L30): a value type that can only live on the stack, C#'s `ref struct` under a name that says where it lives. Anyone can declare one.

```thrud
stack struct Window<T> {
    let items: Span<T>
    var pos: int
    fn next() -> T? { … }
}
```

- It has every rule of a struct, plus those below: only in locals, parameters and results; never in the heap, a closure, a generic argument, `any`, an interface, or across a wait.
- It is the only kind of type whose fields can be other stack-only types, such as spans, or `ref` fields.
- It can implement no interface, since it could never be converted to one.

**`Span<T>` is an ordinary `stack struct`** of the core library, not a special type:

```thrud
public stack struct Span<out T> {        // covariant through readonly, like List
    private ref let first: T             // borrowed reference to the first element
    public let length: int
    public prop this[i: int]: ref T { … }
    public prop this[r: Range<int>]: Span<T> { … }
    …
}
```

- Its indexers move the `ref` field with an intrinsic of the core library, the same as C#'s `Unsafe.Add`; scripts cannot use it.
- Its conversions from `T[]` and `List<T>` are `implicit operator`s of the library, like any user conversion. What stays in the language is only what has no type to declare it in: `T[N]` (a built-in type), `params` and collection literals, which the compiler builds in the frame's memory area. Any other `stack struct` gets the same treatment from the compiler.

Rules of every `stack struct`, `Span` included:

- **Representation:** flattened, as every struct, one register per field. A `ref` field is a borrowed pointer, so `Span` is two registers, the pointer and the length. It owns nothing and costs no refcounting. It is what `ViewPtr` takes.
- **Where it can be:** locals, parameters, `params`, and results. It cannot be stored in fields (not even of structs), globals, arrays, collections or closures, be a generic argument, be converted to `any` or an interface, or be alive across a wait in a `co fn`.
- **Keeping the memory alive:** where a span, or a `ref` field, is made from a heap array or a list, the compiler keeps a strong reference to the backing array in a hidden register of that frame until the last use of the span. A span passed as an argument needs nothing more, because the caller holds it for the whole call. A list's span points to its buffer: if the list grows, the span keeps the old buffer alive and keeps seeing it.
- **Results:** a function can return a span or another `stack struct` with spans or `ref` fields only if it comes from one of its span or `ref` parameters, so it never outlives what it points to: `fn firstHalf(xs: Span<int>) -> Span<int> => xs[..xs.length / 2]` is valid; returning a span of a local `T[N]` or of a list made inside is an error. The compiler checks it as C# does with `scoped`.
- **Sources:** `T[]`, `List<T>`, a `T[N]` (in a struct or in the frame's memory area), `params`, a collection literal (in the frame's memory area), and host memory in batches, valid only during the call that gives it.

**In the VM:** elements use `LdElem…` with a bounds check. `T[N]` indexed with a variable lives in the frame's memory area and uses `ViewPtr`, as does `Span`. `Map` and `Set` must be native: measured, the one written in bytecode is slower than Lua's.

## Strings

```thrud
let text = $"{name} deals {damage:.1} damage"   // format after ":"
let path = folder + "/" + file
let help = """
    Use the lever.
    Then "run".
    """

for c in text.chars() { … }
if text.startsWith("Gr") && text.contains("om") { … }
```

- Immutable, UTF-8 (**decided**). `==` compares the contents.
- There is no `text[i]`: reaching the character at a position would require walking the text. Instead: `chars()`, `byteLength`, `charCount()`, `indexOf()`, `slice(from..to)` with byte positions, `split()`.
- `slice` throws if it would cut a character in half.
- `+` only joins strings with strings. For other values, interpolation.
- Any value can be interpolated: it uses `toString()`, or the format for numbers.
- To build a long text in a loop, `StringBuilder`.
- **Bytes** (**Decided 17 December 2026** (Marc)): `b'a'` is a `u8` and `b"GET\r\n"` a `const u8[]`, for binary data and protocols. They hold ASCII characters and escapes; `\x00` to `\xFF` give any byte. In normal text and `char` literals, `\x` only reaches `\x7F`, so it is always a whole character.

**In the VM:** `LoadStr` and intrinsics. An interpolation, or a chain of `+`, makes a single concatenation.

## Errors and cleanup

**Decided:** exceptions from the script, the VM and the game can be caught; limits and panics cannot.

```thrud
class QuestException : Exception {
    public let quest: string
    constructor(quest: string) : super($"Quest '{quest}' failed"), quest = quest;
}

try {
    startQuest("dragon")
} catch e: QuestException if e.quest == "dragon" {
    log(e.message)
} catch e: HostException {
    log($"The game failed: {e.message}")
} catch {
    throw                       // throws the same one again
} finally {
    closeJournal()
}

let level = try? int.parse(text) ?? 1     // 1 if it throws
let item = find(id) ?? throw QuestException("item")
```

- `catch e` catches any `Exception`. The order matters; an unreachable `catch` is an error.
- `try? expr` gives `null` if `expr` throws. It covers only the call that follows it, so the example reads `(try? int.parse(text)) ?? 1`.
- A function does not declare what it throws.
- `assert(condition, "message")`, `panic("message")` and `unreachable()` stop the script and cannot be caught. `assert` is always active.

**`defer`** runs its block when leaving the surrounding block, for any reason, in reverse order (L15):

```thrud
fn cutscene() {
    camera.lock()
    defer { camera.unlock() }
    …                           // even if there is a return or an exception here
}
```

A `defer` or `finally` block cannot leave itself with `return`, `break` or `continue`. If a limit or a panic stops the script, neither of them runs (**decided**); the game must clean up.

**In the VM:** `try` and `defer` emit nothing on the normal path except the cleanup itself. They are entries in the function's handler table.

## Events

```thrud
class Creature {
    public event damaged(amount: int, source: Creature?)
    public event died()

    public fn hit(amount: int, source: Creature?) {
        hp -= amount
        damaged(amount, source)           // raise it; only from inside the class
        if hp <= 0 { died() }
    }
}

orc.damaged += onOrcDamaged               // subscribe a function
orc.damaged += (amount, _) => print(amount)
orc.damaged -= onOrcDamaged
```

- An event is a list of functions that anyone can join and only its owner can raise (L14). They run in the order they joined. Joining or leaving while it is being raised takes effect the next time.
- If one throws, the rest do not run and the exception reaches whoever raised the event.
- To leave, use the same function value: a lambda must be kept in a variable.
- **The type of an event** (**decided 17 December 2026**, Marc) has its own signature, like a function type with `event` instead of `fn`: `event(amount: int, source: Creature?)`, or `event()` without parameters. Names are optional, as in function types: `event(int, Creature?)` is the same type. It is what is passed to `waitFor(orc.died)`, which gives the event's data: nothing, the single value, or a tuple with the parameters' names.
  - It is covariant in its parameters: an `event(Orc)` fits where an `event(Creature)` is expected, because it only offers subscribing, and every handler of a `Creature` accepts the `Orc` it will receive. The reverse does not fit.
  - A value of this type only allows `+=`, `-=` and waiting; raising stays with the declaring type.
- Events declared by the host in its modules look and work the same.

**In the VM:** a list of function values and a loop with `CallFunc`. Without subscribers there is no list. A tuple and separate parameters use the same registers, so no adapter is needed.

## Coroutines

**Decided:** functions that can wait are marked. Here, with `co fn`.

```thrud
co fn patrol(guard: Creature, points: List<Vector3>) {
    while guard.isValid {
        for p in points {
            moveTo(guard, p)              // another co fn: called normally, waits for it to finish
            wait(1.5)
        }
    }
}

co fn moveTo(who: Creature, target: Vector3) {
    while who.position.distance(target) > 0.1 {
        who.step(target)
        waitFrame()
    }
}

let task = start patrol(guard, points)    // runs on its own
…
task.cancel()
```

- Inside a `co fn`, calling another `co fn` is a normal call: no `await`. From any function, **`start`** launches one in parallel and returns a `Coroutine<R>`. Calling a `co fn` from a normal function without `start` is an error that suggests it.
- A started coroutine runs until its first wait and then depends on the game's scheduler, which keeps it alive. Its arguments are kept too.
- Waits: `wait(seconds)`, `waitFrame()`, `waitUntil(condition)`, `waitFor(event)`, which gives the event's data, `waitFor(coroutine)`, which gives its result, `waitAll(…)` and `waitAny(…)`.
- `task.isRunning`, `task.isFinished`, `task.cancel()`. An exception that it does not catch is reported to the game, or to whoever waits for it.
- `cancel()` runs the pending `finally` and `defer` blocks (L19). These blocks cannot wait.
- `co on` answers an event with a new coroutine each time ([answering events](#answering-events-on)).
- `ref`, `in`, `out` and `Span` cannot be alive across a wait.

### Generators

A `co fn` that says what it `yields` produces values one at a time:

```thrud
co fn countdown(from: int) yields int {
    for i in (1..=from).reversed() { yield i }
}

for n in start countdown(3) { print(n) }     // 3, 2, 1
```

The scheduler does not touch them: they advance when whoever iterates asks for the next one, so they cannot call `wait`. A generator can call another one normally if both yield the same type. `start` creates one object, a `Generator<int>`.

**In the VM:** `CoCreate`, `CoResume` and `Yield`. `wait(2.0)` yields a request to the scheduler. A wait costs about the same as a call.

## Memory

- Objects are freed when the last reference to them disappears. There are no GC pauses.
- Two objects that refer to each other are never freed while the script is loaded. The reference that goes "back" (to the parent, to the owner) is declared `weak`:

```thrud
class Node {
    var children: List<Node> = []
    weak var parent: Node? = null        // always nullable: becomes null when the parent is destroyed
}
```

- Reading a `weak` gives a normal `Node?`, which keeps the object alive while it is used.
- `weak` can be used on fields, globals, locals and capture lists.
- The compiler reports the likely cycles it can see. In development, closing a script lists the objects that were still alive.
- The editor can mark the lines that allocate: creating objects, closures with captures, boxing, strings and collections.

## Modules and visibility

**Decided:** access through imports to everything public, with cycles allowed.

```thrud
import game.items                        // items.Sword
import game.items as it                  // it.Sword
import game.items.{Sword, Rarity}        // Sword
public import mymod.core.{Config}        // also offers it to whoever imports this module
```

- A file is a module, named after its path from the mod's root: `ai/boss.thrud` in the mod `mymod` is `mymod.ai.boss` (L17).
- A file contains declarations only: there is no loose code. Globals are initialized when loading, in order of dependency.
- The `std` module is always imported.
- There is no `import game.items.*`: it hides where each name comes from, and a game update could cause conflicts.

### Visibility

**Decided 17 December 2026** (Marc): four levels, one word per declaration, and `internal` for the whole mod.

| Word | Inside a type | At top level |
|---|---|---|
| `private` | That type only (per type, not per object) | That file (module) only |
| `protected` | The type and its subclasses, wherever they are | Not allowed |
| `internal` | Every module of the same mod | Every module of the same mod |
| `public` | Any mod that imports it | The same |

A module still has to import another module of its own mod to use its `internal` names. There are no combinations such as C#'s `protected internal`.

**When nothing is written:**

| Declaration | Visibility |
|---|---|
| Types, functions, globals, constants, aliases, extensions' members | `internal` |
| Fields, methods, properties, indexers, callers, constructors, events, static members | `internal` |
| A member that implements an interface member, or an `override` | That of what it implements or overrides |
| Operators, `equals`, `hash()`, `toString()`, `compareTo`, automatic and default constructors | That of its type |
| Members of an interface; cases of an enum | That of the interface or enum; they cannot have their own |
| `get` and `set` | That of the property; they can only be restricted (`private set`) |
| Local functions, the `static constructor` | None |
| `import` | Private to the module; `public import` offers it to whoever imports the module |
| `extern` declarations of host modules | `public` |

So a small script needs no visibility word: inside its mod everything is visible; `public` offers something to other mods and `private` hides it.

- A member is never visible beyond its type, and a type never beyond what contains it.
- A `public` declaration cannot mention a type that is not `public`, and an `internal` one a type that is `private`.
- An abstract class's default constructor is `protected`.
- **In the VM:** visibility is checked by the compiler and, across mods, by the linker when it resolves imports: a module cannot import an `internal` or `private` name of another mod. Reflection sees what the asking code could use.

## Attributes and reflection

**Decided:** as in C#.

```thrud
[Serializable]
class SaveData {
    [Export, Range(0, 100), Tooltip("Initial health")]
    public var hp = 100

    [NonSerialized] var cache: Map<string, int> = [:]
}

[Usage(.Field | .Property)]
class Range : Attribute {
    public let min: float
    public let max: float
    constructor(min: float, max: float) { this.min = min; this.max = max }
}

let t = typeof(data)
print(t.name)
for f in t.fields {
    if let r = f.attribute<Range>() { print($"{f.name}: {r.min} to {r.max}") }
}
```

- They go before what they describe. `[module: …]` at the start of the file describes the module.
- Predefined ones: `Serializable`, `NonSerialized`, `FormerlyNamed`, `Flags`, `Usage`, `Obsolete("use X")`, `Test`.
- Hosts can declare their own attributes in their modules, such as `[Export]`, `[Range]` or `[Tooltip]` in the examples, which their tools read through the runtime API. They are not part of the language.
- Reflection only reads: names, types and attributes. A script cannot use it to reach something private or that the game has not exposed.
- **`typeof`, `nameof`, `sizeof` and `alignof` are operators** with reserved names, not functions (**decided 17 December 2026**, Marc). Their operand is not evaluated, except in `typeof` of a value:

| Operator | Operand | Gives | When |
|---|---|---|---|
| `typeof(T)` | A type | Its `Type` | When compiling: a constant |
| `typeof(x)` | An expression | The `Type` of the value it holds; on a class, its real class | When running, unless the static type is a value type or a sealed class |
| `nameof(x)` | A variable, parameter, member, type or case: `nameof(hp)`, `nameof(Creature.hp)`, `nameof(T)` | Its name as text, `"hp"`; checked, so renaming it leaves no stale text | When compiling |
| `sizeof(T)`, `alignof(T)` | A type | Bytes it takes in memory and its alignment; for a reference type, the size of the reference | When compiling |

  When the operand of `typeof` names both a type and a value, the value wins; `typeof(type X)` asks for the type.

**Inlining** (**decided 17 December 2026**, Marc): controlled with attributes, not keywords, because they change how code is compiled, not what it does. Without any, the compiler inlines small functions by itself.

```thrud
[Inline]      fn lerp(a: float, b: float, t: float) -> float => a + (b - a) * t
[ForceInline] fn idx(x: int, y: int) -> int => y * width + x
[NoInline]    fn logError(msg: string) { … }      // cold path: keeps the loop small
```

| Attribute | Effect |
|---|---|
| `[Inline]` | A hint: raises the size limit; the compiler may still not inline |
| `[ForceInline]` | Always inlined where called directly; if it cannot be, a compile error says why |
| `[NoInline]` | Never inlined |

- **Where:** Thrud's compiler inlines in the typed representation, before the three outputs, so the VM, IL and generated C# receive the same code and still give the same result. In IL and C# it also passes `AggressiveInlining` or `NoInlining` to .NET.
- **`[ForceInline]` is an error on:** recursive functions (direct or through others), `virtual`, `abstract` and interface methods, `co fn`, and functions that other mods call when they are `public`: inlining across mods would keep the old body after the other mod is updated. So only calls inside the same mod are inlined, by any of the three, and a public function is still inlined inside its own mod. Calls through a function value are not inlined.
- The instruction, memory and recursion limits of untrusted code count the same: inlined code is charged as if it were called, so the budget does not depend on the optimization.
- On functions, methods, operators, property accessors, indexers and local functions. Lambdas are inlined by the compiler only on its own judgment.

**Optimization attributes** (**decided 17 December 2026**, Marc). One rule for all: the compiler **checks** what each attribute promises. One whose promise cannot be checked is allowed only in **trusted code**, and is a compile error elsewhere. Trusted code is what the host compiles with the trusted option, normally its own scripts; mods and level scripts are never trusted. So no attribute can break isolation or make the three outputs differ.

| Attribute | On | Promise, and what the compiler does with it | Code |
|---|---|---|---|
| `[Pure]` | Functions, methods, operators, accessors | No side effects (below). Repeated calls with the same arguments are computed once, hoisted out of loops or removed if the result is unused; with constant arguments, evaluated when compiling | Any |
| `[NoAlloc]` | Functions | Allocating, directly or through what it calls, is an error | Any |
| `[Flatten]` | Functions | Inlines every direct call inside it, recursively, up to a size limit. Calls that cannot be inlined (`[NoInline]`, recursive, virtual, from another mod) stay calls; no error | Any |
| `[Specialize]` | Generic functions and types | Code of its own also for each reference type argument, instead of the shared code with a hidden type handle. More code size | Any |
| `[NoEscape]` | Parameters of reference types; on a method, its `this` | The value is not kept after the call (below). The caller skips reference counting for it, and an object created only for that argument lives in the frame's memory area instead of the heap | Any |
| `[Hot]`, `[Cold]` | Functions | How often it runs. `[Cold]` is never inlined, its code goes apart, and branches that lead to it are treated as unlikely. `[Hot]` raises the inlining limit for its calls. Results never change | Any |
| `[NoBoundsCheck]` | Functions | Accesses to arrays, lists, spans and `T[N]` inside it are not checked. An access out of range is undefined | Trusted |
| `[NoBudget]` | Functions | Its own instructions are not charged to the instruction limit. What it calls is charged as usual | Trusted |

- **`[Pure]` means:** it does not write anything that existed before the call (fields, globals, elements, what its parameters reach), does not raise events, wait, or call the host unless the host declared that function pure, and calls only pure functions. It can read anything, allocate and change new objects, and throw. Reads are why the compiler keeps the order with writes between two calls. A `virtual` or interface method marked `[Pure]` requires its overrides and implementations to be `[Pure]`.
- **`[NoEscape]` means:** the value is not stored in a field, a global, a collection or a closure, is not returned, is not passed to a parameter without `[NoEscape]`, and is not alive across a wait. The compiler checks it; a function value or interface call whose target is unknown counts as escaping.
- **In debug builds,** `[NoBoundsCheck]` keeps its checks, so errors are found while developing.
- Attributes that change performance never change results: a program gives the same output with all of them removed (except `[NoBoundsCheck]` on code that was already wrong).

## Compile-time evaluation

**Decided 17 December 2026** (Marc): Thrud can run code while compiling, with the same language and the same rules as at run time. It is used to compute tables, validate data, derive constants, choose code for each build or type, and generate code from the fields of a type, instead of writing it by hand, computing it at load time or using a separate tool. Everything below is part of one system: constant functions, constant contexts, constant parameters, constant generic parameters, `const(…)` expressions, `const if`, `const for` and compile-time reflection.

```thrud
const fn powersOfTwo(n: int) -> const int[] {
    var xs = Array<int>(n)
    for i in 0..n { xs[i] = 1 << i }
    return xs
}

const Powers = powersOfTwo(16)                  // computed once, stored in the module
const assert(Powers[15] == 32768, "wrong table")

fn damage(base: int) -> int {
    const if Build.debug => log($"base {base}")  // only in debug builds
    return base * const(powersOfTwo(4)[3])      // 8, folded when compiling
}
```

### Constant functions: `const fn`

`const fn` marks a function that can run when compiling. It is a keyword and not an attribute, because it changes what a function can be used for, not only how it is compiled. It replaces the `[ConstEval]` attribute.

```thrud
const fn xpForLevel(level: int) -> int {
    if level < 1 => throw ArgumentException("level starts at 1")
    return 100 * level * level
}

struct Rgb {
    let r: u8
    let g: u8
    let b: u8
    const constructor(hex: u32) : r = u8(hex >> 16), g = u8(hex >> 8), b = u8(hex);
    const fn luminance() -> float => 0.2126 * float(r) + 0.7152 * float(g) + 0.0722 * float(b)
    const operator +(a: Rgb, b: Rgb) -> Rgb => Rgb(…)
}
```

- `const` goes on functions, methods, local functions, constructors, operators, conversions, properties (on the whole property or on its `get`) and indexers. Not on `co fn`, `virtual`, `abstract` or interface methods, or `set`.
- A `const fn` is also an ordinary function: with arguments that are not constant it runs at run time. It implies `[Pure]`.
- The compiler checks its body when it is declared, against the table in [What can run when compiling](#what-can-run-when-compiling), so a `const fn` can always be evaluated.
- **`const fn` methods of structs** take `this` by value. In classes, only `static` methods can be `const`, since objects of classes are never constants.
- **Only when compiling:** `constonly fn` (**decided 17 December 2026**, Marc) can never run at run time, like C++'s `consteval`. Calling it outside a constant context is an error. It can use what would be too slow or too large at run time, and it is not compiled into the module's code at all. Compile-time reflection functions are of this kind.
- Generic `const fn` are allowed. Calls on a `T` are allowed only through constraints whose members are `const`: `fn sum<T: const fn Addable<T>>(…)`. A `const fn I` constraint asks that the implementation of each member of `I` is a `const fn`. (`T: const I`, without `fn`, asks for an [immutable](#immutable-const) value.)

### Constant contexts

A constant context is a place whose value must be known when compiling. Inside one, every expression is evaluated by the compiler, and an expression that cannot be is an error that says why.

| Where | Example |
|---|---|
| A `const`, global, local or member | `const Limit = MaxLevel * 2` |
| `const assert(condition, message)`, at any level | `const assert(Slots <= 64, "too many slots")` |
| A `const(…)` expression | `let mask = const(buildMask(Layers))` |
| The condition of `const if` and the collection of `const for` | `const if T is Numeric { … }` |
| An argument for a `const` parameter or a constant generic parameter | `Matrix<4, 4>`, `shuffle(v, const [3, 2, 1, 0])` |
| Size of a fixed array | `var slots: ItemId[Slots]` |
| Explicit values of enum cases | `case Rare = 1 << 2` |
| Constants in patterns | `case MaxLevel => …` |
| Default values of parameters | `fn spawn(count: int = BaseCount * 2)` |
| Arguments of attributes | `[Range(0, MaxHp)]` |

Outside them, a call to a `const fn` whose arguments are all constants is computed when compiling if it is cheap ([when a call is computed while compiling](#when-a-call-is-computed-while-compiling)); the result is the same either way.

### Compile-time expressions: `const(…)`

**Decided 17 December 2026** (Marc): `const(expression)` is evaluated when compiling, wherever it is. It turns any expression of a function into a constant without declaring a name for it.

```thrud
fn colorOf(r: Rarity) -> Rgb {
    let palette = const(buildPalette())     // computed once, when compiling
    return palette[int(r)]
}
```

- It holds one expression, not statements: code that needs several statements goes in a `const fn`, local if needed, so it can be tested and reused.
- The expression follows the rules of a `const fn` body and can only use constants, `const` parameters and constant generic parameters of the function it is in.
- At the start of a statement, `const (` is always a declaration, such as `const (low, high) = Range`; anywhere else it is a compile-time expression. A `const(f())` alone as a statement would discard its value, so nothing is lost.

### When a call is computed while compiling

**Decided 17 December 2026** (Marc):

| How it is written | When it is computed |
|---|---|
| `const Xp10 = xpForLevel(10)`, `const(xpForLevel(10))`, any constant context | Always when compiling. An exception or a limit reached is a compilation error |
| `let x = xpForLevel(10)`, a `const fn` with constant arguments outside a constant context | When compiling if it is cheap; otherwise, when running |

- **Cheap** means it finishes within a small budget of instructions (by default 10,000) and its result is not a collection larger than a small size (by default 256 elements). Past either, the call is left for run time, so a function that builds a large table only used once does not bloat the module.
- **If it throws** while the compiler tries it, the call is left for run time with a warning, since it may be in code that never runs: `if level > 99 { xpForLevel(0) }` must not stop the build.
- The result is the same either way. Write `const(…)` or a named constant when the guarantee matters: an error that must show when compiling, or a call that must cost nothing when running.

### Constant values

What can be the value of a constant:

- Numbers, `bool`, `char`, `string`.
- Enums, also with data, if the data are constant values.
- Structs and tuples whose fields are constant values, built with a `const constructor` or the automatic one.
- `T[N]`, and `const T[]`, `const List<T>`, `const Map<K, V>` and `const Set<T>` of constant values ([immutable](#immutable-const)). They are stored once in the module's constant data and shared: reading them allocates nothing and their reference count is never touched. A `List`, `Map` or `Set` returned by a `const fn` becomes `const` and is frozen.
- `null`, for a nullable constant; `Type` and the reflection values of the compile-time reflection, only in constant contexts.
- Not constants: objects of classes that are not `const class`, function values, `any`, interfaces, events, coroutines, spans and handles of the host.

### What can run when compiling

| Allowed | Not allowed |
|---|---|
| Locals with `let` and `var`, and assigning them | Reading or writing globals that are not `const` |
| All control flow: `if`, `match`, loops, `break`, `return`, `defer` | `co fn`, waits, `yield`, events |
| Arithmetic with the same rules as at run time: wrapping, `checked`, saturating conversions | Calling the host, files, time, random numbers |
| Calling `const` functions, also recursively, and `const` operators, constructors, conversions and properties | Calling functions that are not `const`, virtual methods, function values |
| Creating and changing arrays, lists, maps, sets, structs and strings that live only during the evaluation | Objects of classes that outlive it, `weak` |
| `throw`: when compiling, a compile error with its message at the place that asked for the value | `try` and `catch`: a constant has its value or does not compile |
| `nameof`, `sizeof(T)`, `alignof(T)`, reflection when compiling | Reflection on values at run time, `typeof(x)` of a value |
| `sqrt`, `abs`, `min`, `max`, `floor`, `ceil`, `round`, `pow` with integer exponent, and every library function that is `const` | `sin`, `cos`, `exp`, `log` and similar, whose last bits can differ between platforms |

`print` and `log` in a `const fn` evaluated when compiling write a compiler message instead, which helps to debug a table.

### Constant parameters

A parameter marked `const` must receive a constant. The function is compiled once for each distinct value, like a generic, so inside it the parameter is a constant: it can size a `T[N]`, drive `const if` and `const for`, and fold.

```thrud
fn blur(const radius: int, pixels: Span<float>) {
    var weights: float[radius * 2 + 1]
    const for i in 0..(radius * 2 + 1) { weights[i] = gauss(i - radius) }   // unrolled
    …
}

blur(2, row)            // one version for radius 2
blur(r, row)            // error: r is not constant
```

- They go before the other parameters, can have default values, and cannot be `ref`, `out` or `params`.
- A function with `const` parameters cannot be stored as a function value: there is no single function.
- Each distinct value creates a version; the compiler warns past 16 versions of one function.

### Constant generic parameters

A generic parameter can be a value instead of a type: `const N: int`. It is part of the type, so `Matrix<3, 3>` and `Matrix<4, 4>` are different types.

```thrud
struct Matrix<const R: int, const C: int> where R > 0 && C > 0 {
    var cells: float[R * C]
    fn get(r: int, c: int) -> float => cells[r * C + c]
    fn mul<const K: int>(other: Matrix<C, K>) -> Matrix<R, K> { … }
    fn transposed() -> Matrix<C, R> { … }
}

let m: Matrix<2, 3> = …
let t = m.transposed()                   // Matrix<3, 2>

fn sum<const N: int>(xs: int[N]) -> int { … }
sum([1, 2, 3])                           // N = 3, deduced from the array
```

- Types allowed: integers, `bool`, `char` and enums without data. Not floats (two equal-looking values could differ in their bits), strings or structs, for now.
- They can be used anywhere a constant can: array sizes, `const if`, `const for`, expressions.
- **Conditions:** `where` takes boolean constant expressions on them, `where R > 0 && C > 0`. An instantiation that does not meet them is a compile error at the place that names it.
- **Deduction:** from fixed arrays (`int[N]`) and from other generic types (`Matrix<R, C>`). Not from arithmetic: `xs: int[N + 1]` does not deduce `N`.
- Two instantiations are the same type when their values are equal; `Matrix<2 + 1, 3>` is `Matrix<3, 3>`.
- **In the VM:** every distinct value gets its own code, as value types do. There is no runtime cost and no hidden parameter.

### `const if`

**Decided 17 December 2026** (Marc): every compile-time form puts `const` first: `const if`, `const match`, `const for`, `const assert` and `const(…)`. A `const` at the start reads as "this is decided when compiling".

A branch chosen when compiling. The branch that is not taken is parsed but **not type-checked or compiled**, so it can use names that do not exist in this build or members that this `T` does not have.

```thrud
fn describe<T>(x: T) -> string {
    const if T is Numeric => return $"number {x}"
    else const if T is Named => return x.name     // only checked when T is Named
    else => return "something"
}

const if Build.debug {
    validateEverything()
}

const match Build.target {
    case .Desktop => useHighDetail()
    case .Mobile => useLowDetail()
}
```

- The condition is any boolean constant expression, including type tests: `T is I` (implements, inherits or is), `T is class`, `T is struct`, `T == U`, `sizeof(T) <= 16`.
- **Inside a branch taken because of `T is I`**, `T` is treated as satisfying `I`, so its members can be called.
- `const match` works the same with a constant subject; only the matching case is compiled.
- The compiler still warns about a discarded branch that does not parse, and the formatter formats it.
- Combined with constant parameters and generics it replaces specialization: one function with a fast path for each case, decided before running.

### Conditional compilation: `const if` and `const match` outside functions

**Decided 17 December 2026** (Marc): `const if` and `const match` also go at the level of the module and inside the body of a type, around declarations. A declaration in a discarded branch does not exist in that build.

```thrud
const if Build.debug {
    fn checkInvariants(w: World) { … }        // only exists in debug builds
}

const if Build.has("physics") {
    import host.physics.{Body}
    extend Creature { fn push(force: Vector3) { … } }
} else {
    extend Creature { fn push(force: Vector3) { } }
}

const match Build.target {
    case .Desktop => const DrawDistance = 500.0
    case .Mobile => const DrawDistance = 150.0
}

class Enemy {
    const if Edition == .Full {
        var lootTable: const LootTable
    }
}
```

- **What a branch can hold:** at module level, declarations of any kind, `import` and `extend`; inside a type, members. Branches can nest. A single declaration can use `=>`: `const if Build.debug => fn trace(msg: string) { … }`.
- **What the condition can use:** only constants that do not depend on anything declared inside a conditional branch: `Build`, the host's `extern const`, constants of imported modules imported outside conditional branches, and constants of the module declared outside them. The compiler decides every branch before resolving anything else, so there are no cycles. A condition that breaks this rule is an error that names the constant.
- **The discarded branch** is parsed but not type-checked, as inside functions, so it can name things that do not exist in this build.
- **Alternative implementations:** both branches can declare the same name, with the same or different bodies. A `public` declaration that exists in some branches and not in others gives a warning, because what other mods see would depend on the build; giving every branch the same public declarations avoids it.
- **`const match`** works the same way: only the matching case exists. Its cases must be exhaustive, or end with `case _`, so that every build has a defined set of declarations.
- **Serialization and the module's metadata** describe what was compiled. A saved game records the build constants that changed its types, and loading it in a build where they differ uses the usual rules for added and removed fields ([serialization.md](serialization.md)).

### Unrolled loops: `const for`

`const for` repeats its body once for each element of a constant collection or range, when compiling. In each copy the loop variable is a constant.

```thrud
const for i in 0..4 {
    acc[i] += a[i] * b[i]          // four statements, no loop
}
```

- The collection is a constant expression: a range, an array or list constant, or the result of a `const fn`.
- `break` and `continue` work on the copies, decided when compiling.
- Each copy is type-checked on its own, so the loop variable can be of a different type in each one: this is what makes compile-time reflection work.
- The compiler refuses more than 1,024 copies unless the loop has `[Unroll(n)]` with a larger limit.

### Compile-time reflection

The `std.meta` module describes types while compiling. Its functions are `constonly`, and its values (`Type`, `FieldInfo`, `PropertyInfo`, `MethodInfo`, `CaseInfo`, `ParamInfo`) only exist in constant contexts.

```thrud
import std.meta.{fieldsOf, Field}

fn toDebugString<T: struct>(x: T) -> string {
    var parts = List<string>()
    const for f in fieldsOf<T>() {
        parts.add($"{f.name} = {x.(f)}")
    }
    return $"{nameof(T)} {{ {parts.join(", ")} }}"
}

fn validate<T>(x: T) {
    const for f in fieldsOf<T>() {
        const if f.has<Range>() {
            const r = f.attribute<Range>()
            if x.(f) < r.min || x.(f) > r.max => throw ArgumentException(f.name)
        }
    }
}
```

| Function or member | Gives |
|---|---|
| `typeof(T)` (operator) | `Type` of `T`: `name`, `fullName`, `module`, `kind` (class, struct, enum…), `parent`, `interfaces`, `typeArgs` |
| `fieldsOf<T>()`, `propertiesOf<T>()`, `methodsOf<T>()`, `casesOf<T>()` | `readonly` arrays of descriptors, in declaration order |
| A descriptor | `name`, `type`, `visibility`, `isReadonly`, `isStatic`, `attributes`, `has<A>()`, `attribute<A>()` |
| `x.(f)` | The member that `f` describes, read or written, with its real type |
| `x.(m)(args)` | The method that `m` describes, called |
| `nameof(T)`, `nameof(x.hp)` (operator) | The name as text |
| `sizeof(T)`, `alignof(T)` (operators) | Bytes in memory |

- `x.(f)` is checked as if the member had been written by hand: same type, same visibility rules, same errors. A private member is only visible where it would be by name.
- Reflection when compiling sees what the code can see by name, no more: a script never reaches through it something private or not exposed.
- At run time, reflection stays as it was: read-only, through `typeof(x)`, described in [Attributes and reflection](#attributes-and-reflection).

### Constants of the build and of the host

Some constants come from outside the code:

- **`Build`**, in `std`: `Build.debug` (`bool`), `Build.trusted` (whether the module is compiled as trusted), `Build.backend` (`.Vm`, `.Il`, `.CSharp`; only for diagnostics: results never depend on it), `Build.version` of the compiler.
- **Constants of the host:** a host declares `extern const` in its modules, and gives their values when it compiles: `extern const MaxPlayers: int`, `extern const Edition: GameEdition`. They are constants like any other and can drive `const if`.
- **Feature checks:** `Build.has("name")` is true if the host enabled that name when compiling, for optional parts.

```thrud
// In a module of the host:
public extern const MaxPlayers: int
public extern const Edition: GameEdition

// In a script:
var slots: PlayerId[MaxPlayers]

fn startMatch() {
    const if Edition == .Demo => return
    …
}
```

### How it runs

- The compiler compiles what must be evaluated to bytecode and runs it in a VM instance of its own, with the same instructions as at run time. The value is therefore exactly what the program would compute, in all three outputs.
- That instance has **limits**: instructions (by default 10 million per constant and 100 million per module), memory (by default 64 MiB) and recursion depth. Exceeding one is a compile error. Mods are compiled when loaded, often on the player's machine, so a mod cannot hang or exhaust the loader with a constant. The host can lower the limits.
- The result is written into the module's constant data. At run time a constant is an immediate or a constant load, never a call.
- Constants of another module are copied into the module that uses them, as in C#. Mods are compiled from source when loaded, so they always see the current value; a module compiled ahead of time records the source of each copied constant, and the linker refuses it if that module has changed.
- Constants that depend on each other in a circle are a compile error.
- Instantiations for constant parameters and constant generic parameters are created by the module that uses them, like generic instantiations.

### Grammar

Besides the changes to `constant`, `modifier`, `parameter`, `typeParam`, `typeArgs`, `constraint`, `where`, `if` and `for` in the [grammar](#grammar):

```ebnf
constModifier = "const" | "constonly" ;                 (* before fn, constructor, operator, prop, get *)
constExpr     = "const" "(" expression ")" ;                  (* an expression; at the start of a statement, "const (" is a declaration *)
constMatch    = "const" "match" expression "{" { matchCase NL } "}" ;
memberByValue = postfix "." "(" expression ")" [ arguments ] ;  (* compile-time reflection *)
externConst   = "extern" "const" name ":" type ;              (* only in modules of the host *)
```

## Host interoperability

**Decided 17 December 2026** (Marc). Everything a script can reach outside Thrud comes from the **host**: the game, engine or program that embeds Thrud. The host describes it in **host modules**, which look like any other module and are imported the same way. Nothing in this section is specific to an engine.

### `extern`

`extern` marks a declaration whose implementation is in the host. It is used instead of `native` because the host is .NET code, not necessarily native code, and because `extern` already means "defined elsewhere" in C# and Rust and fits constants, types and events as well as functions.

- `extern` is only valid in **host modules**: modules that the host registers as its own when it creates the runtime. A mod or a script that contains `extern` does not compile, whatever its file is called.
- Host modules are trusted code: they can also use what is reserved for trusted code, such as unchecked attributes.
- A host module can mix `extern` declarations with ordinary Thrud code, which runs without crossing to the host:

```thrud
module game.api

public extern class Creature {
    prop hp: int { get set }
    prop maxHp: int { get }
}

extend Creature {
    public fn isHurt() -> bool => hp < maxHp      // Thrud code, no crossing
}
```

### What can be `extern`

| Declaration | What it is | Example |
|---|---|---|
| `extern fn` | A function of the host | `extern fn spawn(kind: string, at: Vector3) -> Creature` |
| `extern co fn` | An operation of the host that the script waits for | `extern co fn loadLevel(name: string)` |
| `extern class` | A type of object that lives in the host | `extern class Door { fn open() }` |
| `extern struct` | A value type with the same layout in memory on both sides | `extern struct Tile { let x: i16; let y: i16; let kind: u8 }` |
| `extern enum` | An enum whose values the host fixes | `extern enum Faction { Player, Enemy, Neutral }` |
| `extern interface` | An interface that scripts implement and the host calls | `extern interface Ability { fn cast(by: Creature) }` |
| `extern prop` | A value of the host at module level | `extern prop time: float { get }` |
| `extern event` | An event at module level, raised by the host | `extern event levelLoaded(name: string)` |
| `extern const` | A constant that the host gives when compiling | `extern const MaxPlayers: int` |

There are no `extern` variables: they would make the host expose its own memory. A module-level `extern prop` with `get` and `set` covers the same need through the host's code.

#### `extern fn`

```thrud
public extern fn spawn(kind: string, at: Vector3 = Vector3.zero) -> Creature
public extern fn spawn(kind: string, count: int) -> List<Creature>
public extern fn raycast(from: Vector3, dir: Vector3, out hit: Hit) -> bool
public extern fn damageAll(targets: Span<Creature>, amount: int)
public extern fn find<T: Component>(owner: Creature) -> T?
```

- Everything a Thrud function signature allows: overloads, default values, `params`, `ref`, `in`, `out`, tuples, nullable types, function values and `Span`.
- **Generic `extern fn`** are allowed only when every type parameter is constrained to `extern` types (an `extern class` or `extern interface`); the host receives the type as an identifier. The constraint keeps the host from having to handle Thrud types it does not know.
- `extern fn` cannot be `const fn`: the compiler cannot run the host. A host that wants a function usable when compiling writes it in Thrud in its module.

#### `extern co fn`

An operation that takes several frames: loading, an animation, a timer of the engine, a request to a server of the game.

```thrud
public extern co fn loadLevel(name: string)
public extern co fn playAnimation(who: Creature, clip: string) -> bool   // false if interrupted

co fn enterDungeon() {
    loadLevel("dungeon")                 // waits without blocking the frame
    if !playAnimation(hero, "kneel") => return
}
```

- The host starts the operation and returns a pending handle; the script waits like for any `co fn`. The host completes it later, from its own thread, with a result or an exception.
- **Cancelling** the coroutine tells the host, which may stop the operation.
- Called from a normal function, it needs `start`, as any `co fn`.

#### `extern class`

An object that lives in the host: a creature, a door, a sound. The script holds a **handle**.

```thrud
public extern class Creature {
    constructor(kind: string)                  // the host creates it
    prop name: string { get }
    prop hp: int { get set }
    prop position: Vector3 { get set }
    fn moveTo(target: Vector3)
    co fn walkTo(target: Vector3)
    event died()
    event damaged(amount: int, source: Creature?)
    static fn nearest(to: Vector3) -> Creature?
    static prop count: int { get }
    static event spawned(c: Creature)
}

public extern class Boss : Creature {          // extern classes can inherit from extern classes
    prop phase: int { get }
}

public extern class Chest : Interactable {     // and implement interfaces
    fn interact(who: Creature) -> bool
}
```

- Members: `constructor`, properties, indexers, methods, `co fn`, events, operators and `static` members. Members are not written `extern` again: everything inside an `extern class` is.
- **No fields:** an `extern class` has no memory on the Thrud side. Its data is read through properties.
- A `constructor` is the host's factory: `Creature("orc")` asks the host to create one. Without a declared constructor, only the host creates them.
- **Handles:** 8 bytes, an index and a generation. Using one whose object the host has destroyed throws `InvalidHandleException`; it never reads freed memory. `isValid` is a property that every `extern class` has, from [`HostObject`](#hostobject-the-root-of-extern-classes).
- **Identity:** `==` and `===` compare handles. Every `extern class` inherits from `HostObject`. `Creature?` is a handle that can be null.
- **Inheritance:** an `extern class` can inherit from another `extern class` and implement any interface, Thrud or `extern`. **Scripts cannot inherit from an `extern class`**; they keep one in a field or add methods with `extend`.
- **Lifetime:** the host decides it. A script holding a handle does not keep the object alive; it only detects that it is gone. There is no reference counting on handles, so `weak` is not needed with them.
- `is`, `as` and `match` work on handles, with the host's type hierarchy.
- An `extern class` can be `const class` when the host promises that its objects never change.

#### `HostObject`: the root of `extern` classes

**Decided 17 December 2026** (Marc). Handles need no common parent to manage memory, but every `extern class` inherits from a predefined `extern class HostObject` without writing it, so a script can treat any object of the host in the same way:

```thrud
let watched: List<HostObject> = [door, boss, chest]
for o in watched {
    if o is Creature c && c.hp < 10 { … }
}
```

| Member | Meaning |
|---|---|
| `isValid` | Whether the host's object still exists |
| `==`, `hash()` | The same object of the host: they compare and hash the handle |
| `toString()` | Given by the host; if it gives none, the type's name and the handle's index, such as `Creature#123` |

- Converting to `HostObject` costs nothing: it is the same handle. An interface would have needed boxing.
- It cannot be created, and scripts cannot inherit from it, as from any `extern class`.
- A host can still have its own roots below it, such as one for every object of its scene.

#### `extern struct`

A value type copied between both sides, for small data used often: a tile, a color, a hit result.

```thrud
public extern struct Hit {
    let point: Vector3
    let normal: Vector3
    let distance: float
    let target: Creature?
}
```

- Fields only of value types, handles and nullable handles; no references to Thrud objects or strings, so the host can copy it without counting references.
- It can have Thrud methods, properties and constructors in the same module, written in Thrud.
- **Layout:** fields in order, each aligned to its size, as every Thrud struct in memory. When the host registers the module, the runtime compares the size and the offset of each field with the C# struct, and refuses to start if they differ.
- Arrays and spans of an `extern struct` are passed by pointer, without copying each element: the way to process many at once.

#### `extern enum`

```thrud
public extern enum Faction : u8 { Player = 0, Enemy = 1, Neutral = 2 }
```

- The values are written in the declaration and checked against the host's enum when the module is registered.
- `[Flags]` works as in Thrud enums. Enums with data cannot be `extern`.

#### `extern interface`

The way for the host to call objects that the script creates: abilities, AI behaviors, dialogue conditions.

```thrud
// Host module
public extern interface Ability {
    prop name: string { get }
    fn canCast(by: Creature) -> bool
    co fn cast(by: Creature, target: Creature?)
}
public extern fn registerAbility(a: Ability)

// Script
class Fireball : Ability {
    prop name: string => "Fireball"
    fn canCast(by: Creature) -> bool => by.mana >= 10
    co fn cast(by: Creature, target: Creature?) { … }
}

registerAbility(Fireball())
```

- Scripts implement it like any interface; the host receives a counted reference and calls its members through generated C# code.
- While the host keeps the reference, the object stays alive. The host releases it explicitly, or when the instance is closed.
- The host's calls into it are entries into the VM: they count against the instruction limit and can throw. An exception reaches the host.
- An `extern class` can also implement an `extern interface`, so the host can treat its own objects and the scripts' objects the same way.

#### `extern prop` and `extern event` at module level

```thrud
public extern prop time: float { get }                  // seconds since the level started
public extern prop timeScale: float { get set }
public extern event levelLoaded(name: string)
public extern event entered(who: Creature)
```

- An `extern prop` is read and written as a global, through the host's code. It can have `get`, `set` or both.
- An `extern event` is an event of the module that only the host raises. Scripts subscribe with `+=` or with `on` (below).

### Answering events: `on`

**Decided 17 December 2026** (Marc): `on` subscribes a function to an event when the module starts. It replaces `[Handler]` and `extern handler`: the events of the host and of any module are answered the same way, and the compiler checks the event's name and parameters.

```thrud
import game.api.{entered, levelLoaded, Creature}

on levelLoaded(name: string) {
    log($"level {name}")
}

co on entered(who: Creature) {               // each time, a new coroutine
    if !who.isPlayer => return
    showText(who, "Welcome")
    wait(2.0)
}

on Creature.spawned(c) => c.hp = c.maxHp     // types of the parameters can be omitted
```

- **What can be answered:** module-level events (of the host or of any module) and `static` events of types. Events of objects are subscribed with `+=`, because the object must exist first.
- **Parameters:** one per parameter of the event, with any name. Types can be omitted; if written, they must be those of the event or wider (an `on` for `event(Orc)` can take a `Creature`).
- `co on` starts a new coroutine each time the event is raised. If one is still running when the event is raised again, both run.
- **When:** the module subscribes them after it is initialized, in declaration order, and unsubscribes them when the instance is closed. Several `on` for the same event are allowed and run in that order.
- A misspelled event, or parameters that do not fit, is a compile error, not a function that is never called.
- `on` can be inside `const if` and `const match`.
- `on` is a declaration at module level; it has no name and cannot be called directly. Code shared with other places goes in a function that the `on` calls.

**Results:** events do not return values. When the host needs an answer from the script (can this door open? what does this item cost?), it takes a function value or an object that implements an `extern interface`: `setDoorRule(door, (who) => who.hasKey("red"))`.

**In the VM:** each `on` is a hidden function, and the module's initializer adds it to the event's list. A host event is raised by the host with one entry into the VM for each subscriber.

### Declaration files: `.d.thrud`

A host module is distributed as a **declaration file** with the extension `.d.thrud`: only declarations, without bodies, where every declaration is `extern` without writing it. It is what the compiler, the editor and the documentation read.

```thrud
// game.api.d.thrud: generated, do not edit
module game.api

public class Creature { … }                  // extern implied
public fn spawn(kind: string) -> Creature
public event entered(who: Creature)
public const MaxPlayers: int
```

- Only the host provides `.d.thrud` files. One found inside a mod is refused.
- A host module can have both a `.d.thrud` with the `extern` part and `.thrud` files with its Thrud code; together they form one module.
- `.d.thrud` files can also describe a Thrud library compiled ahead of time, so the editor can show it without its source.
- What the compiler checks is the module's metadata, which the runtime registers with the host's code. The `.d.thrud` is its readable form, and the runtime checks at registration that both match.

### Writing the host's side

The **bindings generator** (a Roslyn source generator) produces both sides. Two directions are supported:

**From C# (the usual one).** The host marks its C# code with attributes, and the generator writes the adapters and the `.d.thrud`:

```csharp
[ThrudModule("game.api")]
public static partial class GameApi
{
    public static Creature Spawn(string kind, Vector3 at) { … }
    [ThrudCost(50)] public static bool Raycast(Vector3 from, Vector3 dir, out Hit hit) { … }
    public static event Action<Creature>? Entered;
}

[ThrudClass("game.api")]
public partial class Creature
{
    public int Hp { get; set; }
    public void MoveTo(Vector3 target) { … }
    [ThrudIgnore] public void InternalReset() { … }    // not visible to scripts
}
```

**From Thrud.** The host writes the `.d.thrud` by hand, and the generator writes the C# `partial` methods that the host must implement, as a compile error in C# until it does. Useful to design an API before writing it.

- **Names:** C# names become Thrud names automatically: `GetHealth` becomes `getHealth`, `MaxHp` becomes `maxHp`, types and enum cases keep their casing. `[ThrudName("name")]` chooses another.
- **Generated adapters** read the arguments straight from the VM's registers and write the result back: no reflection, no `object[]`, no allocation. Each import is resolved once when a script loads, and a call is then a jump through a function pointer ([architecture.md](architecture.md#host-boundary)).

**Types on both sides:**

| Thrud | C# | Crossing |
|---|---|---|
| `bool`, `int`, `float`, `i8`…`u64`, `f64` | `bool`, `int`, `float`, `sbyte`…`ulong`, `double` | Copied |
| `char` | `System.Text.Rune` | Copied |
| `string` | `string`, or `ReadOnlySpan<byte>` in UTF-8 | `string` converts from UTF-16 and copies; the UTF-8 span reads it without copying, valid during the call |
| `extern class` | The host's class, through its handle table | 8-byte handle |
| `extern struct`, `extern enum` | The C# struct or enum with the same layout | Copied, or by pointer in arrays and spans |
| `Span<T>`, `readonly Span<T>` | `Span<T>`, `ReadOnlySpan<T>` | A view, valid only during the call |
| `T[]`, `List<T>`, `Map<K, V>` | `ThrudArray<T>`, `ThrudList<T>`… views over Thrud memory | Received as a view; returned by the host, copied into a new Thrud collection |
| Function values | `ThrudFunc<…>` | A counted reference while the host keeps it |
| Thrud class objects and interfaces | `ThrudRef<T>` | A counted reference while the host keeps it |
| `T?` | `T?` | Same representation, null as 0 |
| Tuples | `ValueTuple` | Copied |

### Calls, costs and limits

- **Cost:** each call to the host counts against the instruction limit. The host gives each declaration its cost with `[Cost(n)]` (1 by default), so a mod cannot avoid the limit by calling expensive host functions in a loop.
- **Re-entrancy:** a host function can call back into the same instance (raising an event, calling an `extern interface`). Depth and budget keep counting; there is a limit of 100 nested entries.
- **Threads:** an instance belongs to one thread, and the host calls it only from there. Work in other threads is offered to scripts as `extern co fn`, completed from the owner thread.
- **Promises of the host:** attributes such as `[Pure]`, `[NoAlloc]`, `[Cost]` or `[Hot]` on `extern` declarations cannot be checked by the compiler; they are accepted because host modules are trusted. `[Pure]` on an `extern fn` lets the compiler remove or reuse its calls.

### Errors

- The host declares its exception classes in Thrud, in its modules (`public class DoorLockedException : Exception { }`), and throws them from C# through the generated code; scripts catch them as any exception.
- Any other .NET exception thrown in the host's code reaches the script as `HostException`, catchable, with a generic message: no stack trace or internal data of the host reaches a mod. The host receives the full exception through its log.
- A destroyed handle gives `InvalidHandleException`.
- An exception thrown by a script into the host (from an `extern interface` call or an event) reaches the host as `ThrudException`, with the script's stack.

### Permissions

- **By module:** a script can only `import` the host modules that the host grants it. Without the grant, `import` does not compile.
- **By capability:** inside a module, the host can group declarations with `[Capability("name")]`, such as `"network"`, `"saveFiles"` or `"debug"`, and grant capabilities to each mod. Using a declaration of a capability not granted is a compile error that names it, so a module can be shared by mods with different permissions.
- A mod can declare what it needs with `[module: Requires("network")]`. The host can then show it to the player before loading the mod, or refuse it.

### Versions of the host's API

- Declarations can carry `[Since("1.2")]` and `[Obsolete("use X")]`. A mod declares the version it was written for with `[module: Api("game.api", "1.2")]`; using something newer is a compile error, and something obsolete a warning.
- **Optional parts:** `Host.has("game.api.fly")` is a constant that is true if the host offers that declaration. With `const if`, a mod can use new parts of the API and still work with older versions of the game:

```thrud
const if Host.has("game.api.fly") {
    fn escape(c: Creature) => c.fly(10.0)
} else {
    fn escape(c: Creature) => c.moveTo(c.position + Vector3(0, 0, -10))
}
```

- `Host.version` gives the host's version of each module as a constant, for messages.

### Calling scripts from the host

- The generator also reads compiled script modules (for the game's own scripts) and writes typed C# wrappers: `level.Call.SpawnWave(3)`, `level.Globals.Waves = 5`, with no allocation.
- For scripts the host does not know beforehand (mods), the host looks up a function by name and signature, once, and gets a typed handle it calls many times: `instance.Find<Action<Creature>>("mymod.onBossDied")`.
- Values that the host sets in fields of a script, such as ones edited in its tools, replace their initial values before any `on` runs.

### Snippets

Many places in a game need one line, not a file: the condition of a dialogue, the price of an object. The host can compile a fragment with a given signature:

```thrud
player.gold >= 100 && !player.hasItem("key")
```

```csharp
var condition = compiler.CompileSnippet("fn(player: Creature) -> bool", source);
```

It is the body of a function: one expression, or several statements with `return`. Snippets cannot declare types or globals, or import; they see the modules the host lists when compiling them.

## Standard library

Only what the language itself refers to. The complete library will have its own document.

| Group | Contents |
|---|---|
| Basics | `print`, `log`, `assert`, `panic`, `unreachable` |
| Collections | `Array`, `List`, `Map`, `Set`, `Queue`, `Stack`, `Span`, `Range`, `ClosedRange`, with `filter`, `map`, `any`, `all`, `count`, `sum`, `sort`, `first`, `last`, `indexed` |
| Interfaces | `Comparable<in T>`, `Iterable<out T>`, `Iterator<out T>`, `ReadOnlyList<out T>`, `ReadOnlyMap<K, out V>` |
| Text | `string`, `char`, `StringBuilder` |
| Mathematics | Members of the numbers, `math.Pi`, `Vector2`, `Vector3`, `Vector4`, `Vector2i`, `Vector3i`, `Quaternion`, `Matrix4x4`, `Color`, `Color32`, `Rect`, `Half`, `Random(seed)` |
| Other | `Coroutine<R>`, `Generator<T>`, `Exception`, `StringBuilder` |
| Time and coroutines | `wait…`, `Coroutine<R>`, `Generator<T>` |
| Errors | `Exception` and the [standard subclasses](language-reference.md#standard-exceptions) |
| Saving | `serialize`, `deserialize` |

**Mathematical types** (**Decided 17 December 2026** (Marc)): their fields are consecutive numbers in a fixed, compact order, so a host can pass them without converting. `Vector2`, `Vector3` and `Vector4` hold `float`s (`x`, `y`, `z`, `w`); `Vector2i` and `Vector3i`, `int`s; `Quaternion`, four `float`s (`x`, `y`, `z`, `w`); `Matrix4x4`, sixteen `float`s by rows; `Color`, four `float`s (`r`, `g`, `b`, `a`); `Color32`, four `u8`; `Rect`, `x`, `y`, `width` and `height` in `float`. `Half` only stores a 16-bit floating-point number, for data; it converts to and from `float` and has no arithmetic.

`filter` and `map` create a new list at once; they are not lazy. This is simpler to understand and needs no iterator objects.

## What is left out

| Not included | Reason |
|---|---|
| Pointers, unsafe code, access to .NET, files or the network | Security |
| Destructors | **Decided.** The moment of freeing must not change results; `defer` covers cleanup |
| Inheritance of several classes, or of structs | **Decided.** Interfaces and composition |
| Threads, locks | One instance, one thread. For later |
| `async`/`await` | `co fn` covers waiting, without marking each call |
| Macros, textual preprocessor | They make code and errors hard to understand. Conditions on constants (`if Debug { … }`) are removed when compiling |
| Dynamic types | Static typing is what gives the speed. `any` covers the rare cases |
| `goto`, C-style `for`, `switch` with fall-through | Labels on loops, ranges and `match` |
| A `Result` type in the language | Exceptions and `T?` cover it; an enum can define one |
| C and C++ unions (fields sharing bytes, without a tag) | Reading the wrong field reinterprets bytes, and with references it breaks reference counting and memory safety, which untrusted mods cannot be allowed. Enums with data are tagged unions; `toBits` and `fromBits` give the bits of a number (**decided 17 December 2026**, Marc). Overlapping numeric fields only, as C#'s `FieldOffset`, could be added if a binary format needs it |
| Use-site variance (`List<out Creature>`) | Read-only views, `readonly List<Creature>`, cover it |
| Static members in interfaces | Same |
| Queries (LINQ syntax) | Methods with lambdas |

## What the VM still needs

Found while designing the language. Nothing invalidates the bytecode.

| Need | Reason | Proposal |
|---|---|---|
| Checked arithmetic | `checked` (L13) | In 32 bits it can be done in 64 and compared, a few instructions more. For 64 bits, and for speed, opcodes `AddChkS32`, `AddChkU32`… Add them when `checked` is implemented, and measure |
| Cancelling a coroutine | Running its `finally` blocks (L19) | Intrinsic that resumes it by throwing a special exception where it waits. `catch` does not catch it, only `finally` handlers do |
| Constructor of a type argument | `T()` in code shared between classes: `NewDyn` creates the object but does not call its constructor | Store the constructor without parameters in the type descriptor |
| Native `Map` and `Set` | Measured: the bytecode version runs at about half of Lua's speed | Intrinsics, already planned in vm.md |
| String format and builder | Interpolation with a format | Intrinsics |
| Metadata | Attributes, default values, constants, generics between modules | Section already planned in modules.md |
| Library exceptions | `ArgumentException`, `KeyNotFoundException`, `FormatException`, `InvalidOperationException` and `CancelledException` are not in the VM's `std` types | Add them to the standard types, or write them in Thrud in `std` |
| Scheduler | `waitFor` with a timeout, `bindTo`, and failing the wait when the event's object is destroyed | Part of the runtime's scheduler, which does not exist yet. No opcodes |
| Variance at run time | `is` and `as` with variant interfaces | `IsIface`, `ToIface`, `IsTypeDyn` and `CheckTypeDyn` accept an implemented interface of the same generic definition whose arguments convert through variance, and `IsType` and `CheckType` do the same for instantiations of a variant generic class, needed for `x is readonly List<Creature>`. A slower path only when the target is a variant interface; the result can be cached per type pair. No new opcodes |
| Answering events | `on`, `extern event` | A hidden function per `on`, subscribed by the module's initializer; the host raises a module event with one entry per subscriber. No opcodes |
| Waiting for the host | `extern co fn` | A pending operation that the host completes from the owner thread. Part of the runtime's scheduler; no opcodes |
| Cost of host calls | `[Cost(n)]` | The adapter subtracts `n` from the budget; or `CallHost` reads the cost from the import table |

vm.md used to say that a constructor calls its parent's first. The language assigns the class's own fields before, for the reason given in [Order of construction](#order-of-construction). The VM is not affected.

## Open questions

The first option is the recommended one and the one used in this document.

| ID | Question | Options | Reason for the recommendation |
|---|---|---|---|
| L1 | How is text with values written? | **A** `$"HP: {hp}"` · **B** `"HP: {hp}"` always · **C** `"HP: \(hp)"` | Known from C#, and a normal text can contain braces |
| L2 | How is an object created? | **A** `Orc()` · **B** `new Orc()` for classes, `Vector2()` for structs | Less text, and one form for everything. B makes each allocation visible |
| L3 | ~~Is a struct method that changes the struct marked?~~ | **Decided 17 December 2026** (Marc): no `mut fn`; read-only methods are marked `readonly fn`, see [readonly](#read-only-readonly) | |
| L4 | How does a function return its value? | **A** `return`, or `=>` for one expression · **B** the last expression, as in Rust | Clearer to beginners; no value returned by accident |
| L5 | Which number conversions are automatic? | **A** as in C#, also from integers of up to 32 bits to `float` · **B** only those without any loss · **C** none, as in Rust | `hp * 0.5` should work. Above 16.7 million an `float` loses units |
| L6 | ~~What type is `1.5`?~~ | **Decided 17 December 2026** (Marc): `float` | |
| L7 | Does `if x != null` make `x` non-null? | **A** yes, for locals and parameters · **B** no, only `if let` | It is what people expect, at no cost |
| L8 | Logical operators | **A** `&&` `\|\|` `!` · **B** `and` `or` `not` | Known from C#, Rust and Swift. B is easier to read for beginners and known from Lua and Python |
| L9 | Array type | **A** `int[]` · **B** `[int]` | Known from C#, already used in the VM documents |
| L10 | ~~What does `[1, 2, 3]` create?~~ | **Decided 17 December 2026** (Marc): a `List`, unless the expected type says otherwise | |
| L11 | `map[key]` without that key | **A** throws; `get(key)` gives `V?` · **B** gives `V?` | `counts[k] += 1` works, and the type read is the type written |
| L12 | Lambdas | **A** `x => x * 2` · **B** `\|x\| x * 2` | Known from C# and JavaScript |
| L13 | Integer overflow | **A** wraps; `checked` throws · **B** throws; `wrapping` wraps | The fastest. B finds more errors, at the cost of extra work in each operation |
| L14 | Events | **A** part of the language: `event died()` · **B** library class: `let died = Event<void>()` | Parameters with names, and only the owner can raise it |
| L15 | Cleanup | **A** only `defer` · **B** `defer` and `using` | One way. Scripts hardly handle resources that need closing |
| L16 | Names of functions and variables | **A** `camelCase` · **B** `snake_case` | The common style in Swift and C# variables. B is that of Python and Rust |
| L17 | What is a module? | **A** each file · **B** each folder | No hidden dependencies between files. Cycles are allowed, so splitting costs nothing |
| L18 | Overloads | **A** allowed · **B** a single function per name | Host APIs written in C# use them |
| L19 | Does `cancel()` run `finally` and `defer`? | **A** yes · **B** no, it only frees memory | Otherwise a cancelled scene would leave the camera locked. It needs a small addition to the VM |
| L20 | Type `any` | **A** yes, with a boxing warning · **B** no | For generic data, such as debugging or messages between mods |
| L21 | Unwrap or leave | **A** `let x = y else { return }` · **B** `guard let x = y else { return }` | No extra keyword |
| L22 | Choosing between two values | **A** `if c { a } else { b }` · **B** also `c ? a : b` | One way, and `?` already has several meanings |
| L23 | Cases of a `match` | **A** `case .Fire => …` · **B** `.Fire => …,` with commas | Without `case` or commas, a line starting with `.` would continue the previous one |
| L24 | Word that declares a value type (raised by Marc) | **A** `struct` · **B** `value class` | Whether it is copied is the most important fact about a type, and a word of its own shows it at once. A `class` suggests identity, sharing and inheritance, which it would not have. `struct` is also the name that C# uses. In favor of B: a single concept, "everything is an object", and it explains itself |
| L25 | ~~Main names of the numeric types~~ | **Decided 17 December 2026** (Marc): `int` and `float` for the 32-bit types, names with the size for the rest. See [names of the numeric types](#names-of-the-numeric-types) | |
| L26 | ~~Which types can declare variance?~~ | **Decided 17 December 2026** (Marc): interfaces always; classes, structs and enums through `readonly`. See [variance](#variance) | |
| L27 | Can variance convert a class argument to an interface? `Source<Orc>` as `Source<Damageable>` | **A** no · **B** yes | A keeps variance free. B needs interface values to be a single pointer, with a method search on each call, as in .NET: every interface call would be slower |
| L28 | How does a type accept collection literals? | **A** special constructors `constructor[]` and `constructor[:]` · **B** a normal constructor marked `[ListLiteral]` or `[MapLiteral]`, like C#'s `CollectionBuilder` | The form of the literal is visible in the declaration. B adds no syntax
| L29 | ~~Literal with names `{ name: value }`, as in JavaScript~~ | **Decided 17 December 2026** (Marc): yes; without an expected type it is a tuple with names | |
| L30 | ~~Name of the stack-only value types (C#'s `ref struct`)~~ | **Decided 17 December 2026** (Marc): `stack struct`; `Span<T>` is one of the library | |
| L31 | Is `readonly` deep? | **A** yes: what is read through a read-only value is read-only, as in D · **B** only the first level, as C++'s `const` | A leaves no way to change what arrived as read-only. With B, `party.leader.hp = 0` would change an object received as `readonly Party` |
| L32 | Are parameters of reference types read-only by default? | **A** no, they are of the type written · **B** yes, with `mut` to change them, as Rust's references | A is what C# and C++ programmers expect. B is safer for mods but forces marking most parameters that are game objects |
| L33 | ~~Keep the read-only collection interfaces?~~ | **Decided 17 December 2026** (Marc): kept, named `ReadOnlyList` and `ReadOnlyMap` | |

## Grammar

Summary in EBNF. `{ x }` is repetition, `[ x ]` optional, `NL` the end of a statement: a line end, according to the rules above, or `;`. The newlines between members are not shown everywhere.

```ebnf
file          = [ "module" path NL ] { import NL } { ( declaration | conditional ) NL } ;   (* a conditional can also hold imports *)
conditional   = "const" "if" expression ( "{" { ( import | declaration | conditional ) NL } "}" | "=>" declaration )
                [ "else" ( conditional | "{" { ( import | declaration | conditional ) NL } "}" ) ]
              | "const" "match" expression "{" { "case" pattern "=>" ( declaration | "{" { declaration NL } "}" ) NL } "}" ;
import        = [ "public" ] "import" path [ "as" name | "." "{" importName { "," importName } "}" ] ;
importName    = name [ "as" name ] ;
path          = name { "." name } ;

declaration   = { attributes } { modifier }
                ( function | variable | property | constant | alias | struct | class
                | interface | enum | extension | event | answer ) ;
answer        = [ "co" ] "on" path "(" [ name [ ":" type ] { "," name [ ":" type ] } ] ")" ( block | arrowBody ) ;
attributes    = "[" [ "module" ":" ] attribute { "," attribute } "]" ;
attribute     = path [ arguments ] ;
modifier      = "public" | "internal" | "protected" | "private" | "static" | "abstract" | "extern"
              | "virtual" | "override" | "sealed" | "weak" | "readonly" | "co" | constModifier ;

function      = "fn" ( name | "this" ) [ typeParams ] parameters [ "yields" type ] [ "->" type ]
                { where } [ block | arrowBody ] ;
arrowBody     = "=>" expression ;
parameters    = "(" [ parameter { "," parameter } ] ")" ;
parameter     = { attributes } [ "const" | "ref" | "in" | "out" | "params" ] name ":" type [ "=" expression ] ;
typeParams    = "<" typeParam { "," typeParam } ">" ;
typeParam     = [ "in" | "out" ] name [ ":" constraint ] | "const" name ":" type ;
where         = "where" ( name ":" constraint { "," constraint } | expression ) ;
constraint    = [ "const" [ "fn" ] ] type | "class" | "struct" | "enum" | "constructor" "(" ")" ;

constant      = "const" ( name [ ":" type ] "=" expression | "assert" "(" expression "," expression ")" ) ;
alias         = "type" name [ typeParams ] "=" type ;
variable      = ( "let" | "var" ) name [ ":" type ] [ "=" expression ] ;
property      = "prop" ( name | "this" "[" parameter { "," parameter } "]" ) ":" type
                ( accessors [ "=" expression ] | arrowBody ) ;
accessors     = "{" accessor { accessor } "}" ;
accessor      = [ modifier ] ( "get" | "set" ) [ block | arrowBody ] ;

struct        = "struct" name [ typeParams ] [ bases ] { where } "{" { member } "}" ;
class         = "class" name [ typeParams ] [ bases ] { where } "{" { member } "}" ;
interface     = "interface" name [ typeParams ] [ bases ] { where } "{" { member } "}" ;
extension     = "extend" type "{" { member } "}" ;
bases         = ":" type { "," type } ;
member        = declaration | constructor | operator | conditional ;
constructor   = { attributes } { modifier } "constructor" [ "[" [ ":" ] "]" ] [ parameters ]
                [ ":" initializer { "," initializer } ] ( block | arrowBody | ";" ) ;
initializer   = ( "super" | "this" ) arguments | name "=" expression ;
operator      = { modifier } "operator" ( [ "prefix" | "postfix" ] op parameters "->" type | [ "implicit" ] type parameters )
                ( block | arrowBody ) ;
event         = "event" name parameters ;
enum          = "enum" name [ typeParams ] [ bases ] "{" { enumCase [ "," ] } { member } "}" ;
enumCase      = { attributes } name [ parameters ] [ "=" expression ] ;

type          = [ "readonly" | "const" ] ( path [ typeArgs ] | tupleType | functionType | eventType | "(" type ")" )
                { "?" | "[" [ expression ] "]" } ;
typeArgs      = "<" typeArg { "," typeArg } ">" ;
typeArg       = type | expression ;                         (* a constant *)
tupleType     = "(" [ name ":" ] type "," [ name ":" ] type { "," [ name ":" ] type } ")" ;
functionType  = [ "co" ] "fn" "(" [ type { "," type } ] ")" [ "->" type ] ;
eventType     = "event" "(" [ [ name ":" ] type { "," [ name ":" ] type } ] ")" ;

block         = "{" { statement NL } "}" ;
statement     = local | constant | function | expression | block
              | if | while | doWhile | for | match | try | defer
              | "checked" block
              | "return" [ expression ] | "break" [ name ] | "continue" [ name ]
              | "throw" [ expression ] | "yield" expression ;
local         = [ "weak" ] ( "let" | "var" ) binding [ ":" type ] [ "=" expression [ "else" body ] ] ;
binding       = name | "_" | "(" binding { "," binding } ")" ;
assignment    = postfix assignOp expression ;

if            = [ "const" ] "if" condition body [ "else" ( if | body ) ] ;
body          = block | "=>" simpleStatement ;      (* starts on the same line *)
simpleStatement = expression | "return" [ expression ] | "break" [ name ] | "continue" [ name ]
              | "throw" [ expression ] | "yield" expression | "checked" block ;
condition     = conditionPart { "&&" conditionPart } ;
conditionPart = "let" binding "=" expression | expression ;
while         = [ name ":" ] "while" condition body ;
doWhile       = [ name ":" ] "do" block "while" expression ;
for           = [ name ":" ] [ "const" ] "for" [ "ref" ] binding "in" expression body ;
match         = "match" expression "{" { matchCase NL } "}" ;
matchCase     = "case" pattern [ "if" expression ] "=>" ( statement | block ) ;
try           = "try" body { "catch" [ name [ ":" type ] ] [ "if" expression ] body }
                [ "finally" body ] ;
defer         = "defer" body ;

pattern       = single { "|" single } ;
single        = "_" | name | literal | literal ( ".." | "..=" ) literal
              | ( "<" | "<=" | ">" | ">=" | "==" | "!=" ) expression
              | "is" type [ name ]
              | [ path ] "." name [ "(" [ subPattern { "," subPattern } ] ")" ]
              | "(" pattern "," pattern { "," pattern } ")"
              | "{" subPattern { "," subPattern } "}" ;
subPattern    = [ name ":" ] pattern ;

expression    = assignment | lambda | ifExpression | match | "throw" expression | binary ;
binary        = unary { binaryOp unary | ( "as" | "as!" ) type
                      | "is" ( type [ name ] | single )
                      | "with" "{" name ":" expression { "," name ":" expression } "}" } ;
unary         = ( "-" | "!" | "~" | "++" | "--" | "start" | "try?" ) unary | postfix ;
postfix       = primary { [ "?" ] "." ( name | integer ) [ typeArgs ]
                        | [ "?" ] "[" index { "," index } "]" | arguments | "!" | "++" | "--" } ;
index         = expression | [ expression ] ( ".." | "..=" ) [ expression ] ;
arguments     = "(" [ argument { "," argument } ] ")" ;
argument      = [ name ":" ] ( expression | ( "ref" | "in" ) expression
                             | "out" ( "let" name | "_" | expression ) ) ;
primary       = literal | type | name | "this" | "super" | "." name
              | "checked" "(" expression ")"
              | "typeof" "(" ( [ "type" ] type | expression ) ")" | "nameof" "(" path ")"
              | ( "sizeof" | "alignof" ) "(" type ")"
              | "(" [ name ":" ] expression { "," [ name ":" ] expression } ")"
              | "[" [ element { "," element } [ "," ] ] "]"
              | "[" ( ":" | entry { "," entry } [ "," ] ) "]"
              | "{" field { "," field } [ "," ] "}" ;
element       = expression | ".." expression ;
entry         = expression ":" expression | ".." expression ;
field         = name ":" expression ;
lambda        = [ "[" "weak" captured { "," "weak" captured } "]" ] [ "co" ]
                ( name | parameters | "(" [ name { "," name } ] ")" ) "=>" ( statement | block ) ;
captured      = name | "this" ;
ifExpression  = "if" condition ( block | "=>" expression ) "else" ( ifExpression | block | "=>" expression ) ;
```

Precedence of `binary` is that of the [operators table](#expressions-and-operators). `extern` declarations are only valid in host modules, where functions, constructors, properties and events have no body; a `.d.thrud` file contains only such declarations, with `extern` implied.
