# Thrud language reference

The detailed rules of every construct: what each one accepts, gives and rejects. [language.md](language.md) has the design, its reasons and the grammar.

## Contents

1. [Files and program](#files-and-program)
2. [Lexical details](#lexical-details)
3. [Keywords](#keywords)
4. [Types](#types)
5. [Conversions](#conversions)
6. [Variables and scope](#variables-and-scope)
7. [Operators](#operators)
8. [Null](#null)
9. [Control flow](#control-flow)
10. [Patterns](#patterns)
11. [Functions](#functions)
12. [Function values](#function-values)
13. [Structs](#structs)
14. [Classes](#classes)
15. [Properties and indexers](#properties-and-indexers)
16. [Interfaces](#interfaces)
17. [Enums](#enums)
18. [Operators of a type and extensions](#operators-of-a-type-and-extensions)
19. [Generics](#generics)
20. [Collections](#collections)
21. [Strings](#strings)
22. [Errors](#errors)
23. [Events](#events)
24. [Coroutines](#coroutines)
25. [Memory](#memory)
26. [Modules](#modules)
27. [Attributes, reflection and saving](#attributes-reflection-and-saving)
28. [Host interoperability](#host-interoperability)
29. [Basic library](#basic-library)
30. [Warnings](#warnings)

## Files and program

A file has, in this order: module attributes, an optional `module` line, the imports and the declarations. Declarations can use others written below. Statements outside a function are an error.

When things run:

1. Compiling: constants are computed and types checked.
2. Loading: globals and `static` members are initialized in order of dependency, then static constructors run, each one before anything outside its type that uses its static fields. Imported modules go first.
3. Running: the host raises events that `on` answers, calls functions, and coroutines continue.
4. Closing: all memory is freed at once, without running script code.

## Lexical details

- UTF-8, with or without BOM; line ends LF or CRLF. Indentation has no meaning. Names are case-sensitive.
- An unclosed `/* */` is an error reported where it opens. `///` not followed by a declaration is a warning.
- `_` alone is not a name. `_` inside a number separates digits, but not at its start or end, nor next to a prefix, point or exponent; one `_` may go before a suffix (`255_u8`). Prefixes are lowercase: `0x`, `0b`, `0o`. A number that starts with `0` followed by a digit, such as `012`, is an error. Suffixes are the sized names (`u8`, `i64`, `f32`, `f64`…), never `int` or `float`; C's `u`, `L`, `f` and `d` are errors with a suggested fix. `.5` and `5.` are not numbers.
- An integer literal without suffix or context is `int`. If it does not fit, a decimal one is `i64` (never unsigned); a hexadecimal, binary or octal one is the first of `int`, `u32`, `i64` and `u64` that holds it. In a floating-point context, it takes that type. `-2147483648` and `-128i8` are accepted.
- Floating-point literals need digits on both sides of the point and are rounded to the nearest value. Infinity and NaN are `float.Infinity` and `float.NaN`.
- A `char` literal has exactly one Unicode scalar value.
- Escapes other than `\n \r \t \0 \\ \" \' \x…` (two hexadecimal digits, up to `\x7F` outside byte literals) and `\u{…}` (1 to 6 hexadecimal digits) are errors. `b'…'` and `b"…"` only accept ASCII characters and escapes. Equal literals are stored once.
- In an interpolation, an expression with a `:` outside parentheses must be parenthesized, because `:` starts the format. `$"""` interpolates over several lines.
- In `"""`, the first and last line breaks do not count; a line with less indentation than the closing quotes is an error.
- `null` does not determine a type: `let x = null` is an error.
- Collection literals accept a trailing comma. Empty ones are `[]` and `[:]` and need a known type. `{ … }` in an expression is a literal with names.
- A block `{ … }` on its own is a statement and creates a scope.

## Keywords

The lists are in [language.md](language.md#keywords). Words with more than one use:

| Word | Uses |
|---|---|
| `in` | Read-only parameter; separator of `for` |
| `ref` | Parameter by reference; `for ref` |
| `if` | Statement, expression, and extra condition of `case` and `catch` |
| `else` | `if`, and `let … else` |
| `const` | Constant; immutable type, `const T`; `const struct`, `const class`, `const enum`, `const interface`; `const fn` and other constant members (`constonly fn` only when compiling); `const` parameter; constant generic parameter; `const(…)` expression; `const if`, `const match`, `const for`; `const assert`; `extern const` of the host |
| `as` | Conversion to a subclass; new name in an `import` |
| `class`, `struct`, `enum` | Declaration; generic constraint |
| `constructor` | Declaration; `static constructor`; generic constraint |
| `this` | Current object; call to another constructor, in the header; name of an indexer; name of the caller, `fn this(…)` |
| `super` | Call to the parent's constructor; the parent's version of a member |
| `try` | Statement; `try?` expression |
| `extern` | Contextual. Implemented by the host; only in host modules |
| `on` | Contextual. Answers an event: `on entered(who) { … }`, `co on …` |
| `typeof`, `nameof`, `sizeof`, `alignof` | Operators: the `Type` of a type or value, a name as text, size and alignment in bytes. Only `typeof` of a value runs when playing. `typeof(type X)` when a value is also called `X` |
| `throw` | With a value, throws it, also as an expression; alone, rethrows inside a `catch` |
| `checked` | Expression `checked(…)`; block `checked { … }` |
| `readonly` | Type modifier; `readonly fn`; `readonly struct`, `readonly class`, `readonly enum` |

Names of types such as `int`, `string` or `List` are predefined names, not keywords.

## Types

### Value and reference types

| | Value | Reference |
|---|---|---|
| Which | Numbers, `bool`, `char`, structs, enums, tuples, ranges, `T[N]`, `Span`, `extern class` handles, function values | Classes, `T[]`, `List`, `Map`, `Set`, `string`, interfaces, `any` |
| Assigning | Copies the value | Copies the reference |
| `==` | Contents | Identity, unless the type replaces `equals` (as `string` does) |

### Members of numbers

- **Integers:** `Min`, `Max`, `abs()`, `sign()`, `min`, `max`, `clamp(a, b)`, `pow(n)`, `mod(n)` (never negative for a positive `n`), `countOnes()`, `leadingZeros()`, `trailingZeros()`, `rotateLeft(n)`, `rotateRight(n)`, `reverseBytes()`, `isPowerOfTwo`, `toString()`, `parse`, `tryParse`. Between integers of the same size, `u32(x)` and `int(x)` keep the bits, since they wrap. `abs()` of the minimum throws `OverflowException`; `clamp` with `a > b` throws `ArgumentException`.
- **Floating point:** `Min`, `Max`, `Epsilon`, `Infinity`, `NaN`, `isNaN`, `isFinite`, `isNear(y, tolerance)`, `abs`, `sign`, `min`, `max`, `clamp`, `floor`, `ceil`, `round` (halves to even), `truncate`, `sqrt`, `pow`, `exp`, `log`, `sin`, `cos`, `tan`, `asin`, `acos`, `atan`, `atan2`, `lerp`, `toRadians`, `toDegrees`, `toBits()`, `fromBits`. IEEE 754: division by zero gives an infinity or NaN.
- **Bits of a floating-point number:** `x.toBits()` gives the IEEE 754 bits, `u32` for `float` and `u64` for `f64`; `float.fromBits(u32)` and `f64.fromBits(u64)` do the opposite. They keep every bit, NaN payloads included, so `float.fromBits(x.toBits())` is always `x` bit for bit. In the VM they emit nothing: a `float` already lives as its bits in the low 4 bytes of a register, as a `u32` does.
- **`char`:** `isLetter`, `isDigit`, `isWhitespace`, `isUpper`, `isLower`, `toUpper()`, `toLower()`, `digitValue` (`int?`). It is compared by code and has no arithmetic.
- Arithmetic between two `i8`, `i16`, `u8` or `u16` gives that same type, not `int` as in C#.
- `bool` does not convert to or from numbers.

### Other types

- `void` cannot be the type of a variable; it appears in `Coroutine<void>`. `never` is the type of `throw`, `return` inside an expression, `panic()` and `unreachable()`; a function `-> never` that can end normally is an error.
- Every type has `==`, `hash()` and `toString()`; there is no root class ([equality, hashing and text](language.md#equality-hashing-and-text)). `any` holds any value. Storing a value type in it boxes a copy, with a warning. Null needs `any?`.
- **Tuples** have two or more elements (one, only if it has a name and comes from `{ name: v }`), reached by name or `.0`, `.1`. Types must match in order; names do not count, though contradictory ones are a warning. Elements of a `var` can be assigned. `==` compares element by element.
- **`T[N]`:** `N` is a positive constant. A constant index out of range is a compile error. Copying it copies all the elements. It converts to `Span<T>`.
- **Function types:** `ref`, `in` and `out` belong to the type; names and default values do not. A function type fits where another is expected if its parameters accept more and its result gives less, through the conversions of [variance](language.md#variance); `ref` and `out` parameters must be identical. `co fn(A)` is the type of a coroutine function.
- **`extern class` objects** are 8-byte handles with `isValid`. `==` compares whether they are the same object of the host. Scripts create them only through a constructor that the host declares, cannot inherit from them, but can extend them. All inherit from `HostObject`.
- An alias creates no new type and can be generic: `type Filter<T> = fn(T) -> bool`.

### Zero value

Only types for which all zeros is valid have one: numbers, `bool`, `char`, any `T?`, enums with a case 0 without data, and structs, tuples and `T[N]` made of those and without private fields. It is used by `Array<T>(n)` and by a `T[N]` without initial value. Ordinary variables never take it on their own.

## Conversions

Implicit ones, besides numbers: `T` to `T?`; subclass to parent; type to an interface it implements and to `any` (boxing value types); `T[]`, `List<T>` and `T[N]` to `Span<T>`; a literal to the type of its context if it fits.

| Form | Behavior |
|---|---|
| `int(3.99)`, `int(-3.99)` | 3, -3: truncates |
| `u8(300)`, `u32(-1)` | Wraps |
| `int(1.0e20)`, `int(float.NaN)` | Saturates; NaN gives 0 |
| `checked(u8(x))` | `OverflowException` if out of range or NaN. Losing decimals is not a failure |
| `int.parse(s)`, `int.tryParse(s)` | `FormatException`, or null. Accepts spaces around and a sign; the decimal point is always `.` |
| `char(n)` | `InvalidCharException` if it is not a scalar value |
| `x as T`, `x as! T` | Null, or `InvalidCastException`. An impossible conversion is a compile error; one to a parent, a warning. They also unbox from `any` and interfaces |

Users can define implicit (`implicit operator T(x: S)`) and explicit (`operator T(x: S)`) conversions; rules in [language.md](language.md#conversions-of-a-type).

## Variables and scope

- A `let` local without initial value needs a type, and is assigned exactly once on each path, never inside a loop that started after its declaration.
- `let` with a struct forbids changing its fields and calling its methods that are not `readonly`; with an object, the object can change. `readonly` in a type forbids changing anything reached through the value: rules in [language.md](language.md#read-only-readonly).
- `const T` is immutable: no one can change it. `const T` converts to `readonly T`; the reverse needs `freeze(x)`, which copies deeply unless no one else holds the value. A new collection literal is `const` where one is expected. Deep, like `readonly`, but the methods and computed getters called on it give `readonly` results unless their type says `const`. Rules in [language.md](language.md#immutable-const).
- `const`: numbers, `bool`, `char`, `string`, enums, structs and tuples of those, `T[N]` and `const` collections. Its value uses literals, other constants, operators and `const fn` ([compile-time evaluation](language.md#compile-time-evaluation): `const fn`, `const` parameters, constant generic parameters `<const N: int>`, `const(…)`, `const if`, `const match`, `const for`, reflection with `std.meta`, `Build` and `extern const`). `const assert(cond, "message")` checks a condition when compiling. It can be global, local or a member (implicitly static). Overflow or division by zero in it is a compile error, and so are constants that depend on each other. Changing one recompiles the modules that use it.
- Destructuring works with tuples only, nested or not: `let (name, (w, h)) = f()`. Structs use patterns.
- A variable lives from its declaration to the end of the block. Names can be repeated in blocks that do not contain each other. A local can hide a field (reached with `this.`) or a global (reached with `module.`).
- Globals always have an initial value. An exception while initializing them prevents the module from loading. Accessors can restrict writing: `public prop score: int { get; private set } = 0`, where `private` means this module, or `internal set` to let the whole package write.
- `_ = f()` discards a result on purpose. Ignoring one without it is allowed, except for functions with `[MustUse]`.

## Operators

Precedence is in [language.md](language.md#expressions-and-operators). Operands, arguments (also named ones), and the parts of `a[i()] = f()` are evaluated left to right; the assignment is last.

| Operator | Rules |
|---|---|
| `a + b` | Numbers, `string + string`, user types. Integers wrap |
| `a - b`, `a * b` | Numbers and user types |
| `a / b` | Integers truncate toward zero; by zero `DivideByZeroException`; minimum by -1 `OverflowException`. A constant zero divisor is a compile error |
| `a % b` | Sign of the first operand. Integers: by zero, `DivideByZeroException` |
| `-a` | Not on unsigned types. There is no unary `+` |
| `++a`, `--a` | Add or subtract 1 and give the new value |
| `a++`, `a--` | Add or subtract 1 and give the value before. Rules for both forms, and how to define them, in [language.md](language.md#expressions-and-operators) |
| `a == b` | Operands of comparable types. `NaN` equals nothing with `==`, though `equals` makes it equal to itself. Arrays, lists and maps compare identity; `contentEquals` compares contents. A type changes `==` by replacing `equals(other: T)` and, for other types, `equals(other: any)`; `==` and `!=` cannot be defined as operators. Built-in types and unreplaced `equals` compile to opcodes, not calls. Function values: same function and environment. `T?`: null equals only null |
| `a === b` | Identity; references only |
| `< <= > >=` | Numbers, `char`, `string` (by code), `Comparable<T>`. False with NaN. Not on nullable values |
| `&&`, `\|\|`, `!` | `bool` only; the second operand only if needed |
| `& \| ^ ~` | Integers, `[Flags]` enums, and `bool` except `~`, always evaluating both |
| `<<`, `>>` | Only the low bits of the count are used, as in C#. Never fail |
| `a = b` | Target: `var`, field, element, property with `set`, tuple of those, `_`. An expression: gives the value stored; rules in [language.md](language.md#expressions-and-operators) |
| `a += b`, etc. | `a` is evaluated once |
| `a ??= b` | `b` is evaluated only if `a` is null |
| `.Name` | Looks the name up in the expected type: enum cases and static members of that same type |
| `a?.b` | If `a` is null, the whole rest of the chain is skipped, arguments included. Also as a target: `a?.b = x` |
| `a[i]` | `IndexOutOfRangeException`. No negative indexes. With a range gives a `Span`; either end can be omitted |
| `a!` | `NullReferenceException` if null; a warning on a non-nullable value |
| `a ?? b` | `b` only if `a` is null; `b` can be `throw` |
| `c ? a : b` | `c` is `bool`; only the chosen side is evaluated; both sides need a common type, as the branches of an `if` expression. Right to left. A side starting with `.` or `[` is written after a space |
| `a..b`, `a..=b` | `Range<T>` and `ClosedRange<T>` of integers or `char`, with `contains`, `step(n)` and `reversed()`. Floating-point ranges only for `contains` and patterns. Start after end means empty. A `step` below 1 throws `ArgumentException` |
| `a is …` | Type or pattern. Its variables exist only where the pattern surely matched. False for null. No `is not` |
| `a with { f: x }` | Struct, or tuple with names |
| `checked(…)` | Affects `+ - * /`, negation, `++`, `--`, compound assignments and conversions between integers or to them, written inside |

## Null

- `void?` and `T??` do not exist. With `T = int?`, `T?` is `int?`, so `map.get(k)` cannot tell "missing" from "null": use `containsKey`.
- `if let`, `while let` and `let … else` can be combined with `&&`, not with `||`. `if var x = y` gives a copy that can change.
- **Narrowing** covers `!= null`, `== null` followed by leaving, and `&&`. Only locals and parameters; it ends when the variable is assigned, and does not apply to a `var` whose name a lambda of the function uses.
- Interpolating a null writes `null`.

## Control flow

- Conditions are `bool`. Braces are mandatory.
- `if` as an expression needs `else`, and both sides a common type; so do the two sides of `c ? a : b`. `null` on one side makes it nullable; a side that never ends does not count. Only in `if` and `match` is the last expression of a block its value.
- `while true` without `break` is known not to end. The condition of `do … while` can use variables of the block.
- `for` over a range: the ends are computed once; the variable is new on each iteration and cannot be assigned; `1..=int.Max` ends correctly.
- `for` over a collection gives copies of values. Adding or removing elements throws `InvalidOperationException` on the next iteration; replacing one is allowed.
- `for ref`: arrays, lists, `T[N]`, `Span`. Not maps, sets or ranges. The variable cannot be stored, captured or alive across a wait.
- `iterator()` can return a concrete type that implements `Iterator<T>`, and `for` uses it without boxing.
- `break` and `continue` accept a label. `match` is not a loop, so `break` inside it leaves the surrounding loop. An unused label is a warning.
- A function with a result must end every path with `return`, `throw` or something that does not end. Unreachable code is a warning, unless it depends on a constant.

## Patterns

Besides the table in [language.md](language.md#pattern-matching):

- The ends of a range pattern are literals or constants.
- `.Damage` without parentheses ignores the data. Inside there can be any pattern: `.Damage(> 50, _)`.
- `is Boss { phase: 2 }` combines type and fields.
- Both sides of `|` must give the same names with the same types.
- A case with `if` does not count as covering its values. `[Flags]` enums always need `case _`.
- Outside `match`, patterns work in `is`. `let`, `var` and `for` accept tuples only.

## Functions

- Order: attributes, modifiers, `fn`, name, type parameters, parameters, `yields`, result, `where`, body.
- Parameters behave as `let`.
- Default values: constants, `null`, enum cases without data, or structs made of them. They go last, before `params`. An `override` cannot change them. The name of a parameter of a public function is part of its interface.
- `params`: one, the last, of type `Span<T>`.
- `ref` accepts `var` variables and fields, elements of arrays and lists, and other `ref`s; not properties, map elements, `let` or results. Two `ref` can point to the same place.
- `in` is read-only: it does not allow calling methods that are not `readonly`. Worth it from about 8 fields.
- `out` accepts `out let x`, an existing variable or `out _`.
- **Overload resolution:** discard those that do not accept the arguments; prefer no conversion, then the closest ones; then non-generic, and those that use neither default values nor `params`; otherwise, an error. Functions cannot differ only in the result, in parameter names, or in `ref` against `out`.
- A nested function can be called before its declaration if the variables it uses already have a value.
- Tail calls are not guaranteed to reuse the frame.

| Modifier | Global | Struct | Class | Interface | Extension |
|---|---|---|---|---|---|
| `public` | Yes | Yes | Yes | Implicit | Yes |
| `internal` | Yes | Yes | Yes | No | Yes |
| `private` | Yes (the module) | Yes | Yes | No | Yes |
| `protected` | No | No | Yes | No | No |
| `static` | No | Yes | Yes | No | Yes |
| `readonly` | No | Yes | Yes | Yes | Yes |
| `virtual` `abstract` `override` `sealed` | No | No | Yes | No | No |
| `co` | Yes | Yes, if `readonly` | Yes | Yes | Yes |
| `const` | Yes | Yes | Only `static` | No | Yes |

## Function values

- A function name is a value. With overloads, the expected type chooses; without one, it is an error.
- A function value is called like a function, with its arguments in order: a function type has no parameter names or defaults, so a call of a value takes no named arguments. A nullable one is called after checking it, with a narrowing test, `if let`, `let … else`, `??` or `!`; there is no `?.(…)`. A method of the receiver's type wins over a field of the same name; otherwise `x.f(…)` calls the value of the field or property `f`.
- `enemy.attack` keeps `enemy` alive; on a struct it keeps a copy. A struct method that is not `readonly` cannot be taken as a value.
- Lambda parameter types come from the context or are written. The result type is the one of the expected function type; without one, it is deduced from the expression, or from the first `return` of a block, and is `void` if there is none. `return` leaves the lambda only.
- `Array(n, i => …)` makes an array of `n` elements, each the result of the function for its index. The function's result gives the element type when nothing else does.
- A closure cannot capture `ref`, `in`, `out`, `Span`, or the `this` of a struct inside a method that is not `readonly` or a constructor. A captured `let` cannot be assigned inside the lambda.
- A name captured with `[weak x]` is nullable inside.
- `co () => { … }` is a coroutine lambda, of type `co fn()`. `start co () => { … }` launches one without parameters where it is written; from a variable, `start f(x)`.
- A `co fn(…)` and a `fn(…)` do not convert to each other. Like a `co fn`, it takes no `ref`, `in`, `out` or `Span`. The function of a generator is not a value.
- Allocates: a lambda that captures, each time it is evaluated, unless all it captures is one object (`this` of a class, an object, or one shared `var`); a struct method with its copy; and a `var` that a lambda uses, once where it is declared. Does not: plain functions and static functions, lambdas that capture nothing or one object, and a class or interface method with its object.

## Structs

- Can contain: fields, constants, static members (also static events), constructors, properties, indexers, methods, operators and aliases. Types cannot be declared inside other types. The order of the fields is their order in memory.
- Fields can be of any type but `Span` and the struct itself.
- **Automatic constructor:** as visible as the struct, and usable from wherever all the fields that appear in it are visible. A private field without an initial value forces writing one.
- **Written constructors** replace it. All fields must have a value at the end. `this` as a whole, and its methods, cannot be used before that. Another constructor is called in the header, `: this(…)`; fields can also be assigned there, and a constructor without a body ends with `;`.
- Copying is shallow: a list inside is shared by both copies.
- Changing a field works through a path that can be modified: `points[2].y = 0`. On a temporary it is an error. Through a property with `get` and `set`, `enemy.position.x += 1` reads, changes and assigns it: with a property of the host, two crossings.
- A method that is not `readonly` can replace the whole value: `this = …`.
- **`with`** evaluates in the order written, on visible fields. It can change `let` fields only if the struct uses the automatic constructor, so as not to skip the checks of a written one.
- `equals(other: T)`, `equals(other: any)` (both used by `==`), `hash()` and `toString()` (`Vector2(x: 3, y: 4)`) are automatic. Replacing an `equals` requires replacing `hash()`; these and a replaced `toString()` are `readonly` without saying so, and `other` is read-only. Replacing only `equals(other: any)` does not change how two values of the type compare.

## Classes

- Can contain the same as a struct, plus events, virtual members, and `protected` ones.
- Initial values of fields are computed for each object and cannot use `this` or other fields.
- A constructor can be `public`, `internal`, `protected` or `private`; not `co`, `virtual` or generic. `return` without a value is allowed once every field has one. If it throws, the object is discarded.
- **Default constructor:** without parameters, if every field has an initial value and the parent has one without parameters. As visible as the class; `protected` if it is abstract. A class never gets an automatic one with its fields.
- `: this(…)` goes alone in the header. Constructors that call each other in a circle are an error.
- `super(…)` goes in the header, once, first unless the parent's constructor is open: rules in [language.md](language.md#order-of-construction). If omitted, the parent's constructor without parameters is called. Constructors are not inherited.
- **Static** members have one value per instance of the script, and one per combination of type arguments in a generic class. They are reached through the type, not through an object. `static constructor { }` is single, without parameters, and runs after the initial values of the static fields.
- **Inheritance:** the parent goes first after `:`. Classes visible from the module can be inherited, also `public` ones of other packages; an `extern class` cannot.
- `override` needs the same parameters, result and visibility. Redeclaring a visible member of the parent without `override` is an error. `private` and `static` members cannot be `virtual`.
- `abstract` members have no body and need an `abstract` class, which cannot be created. `sealed` on a class forbids inheriting; `sealed override` forbids overriding further.
- `private` is per type, not per object.
- `this` cannot be assigned in a class. `super` is not a value.
- By default `equals`, and so `==`, is identity, `hash()` agrees with it and `toString()` gives the class name; the three are `virtual`, as if an invisible root declared them, and are replaced with `override`. The parameter of the typed `equals` has the type of the class that first declares it; `equals(other: any)` is also virtual, and when it is the only one replaced it also compares two values of the class. A replaced `equals`, `hash()` or `toString()` is `readonly`, as in structs. `equals` never receives null: `==` handles it before.

## Properties and indexers

- Always declared with `prop` and a written type; `var` and `let` declare fields. Computed ones (`=>`) run on every read.
- `{ get }` is assigned only while constructing. One accessor can be less visible than the property, never more. There are no write-only properties.
- `value` is read-only. `x.hp -= 5` calls `get` and then `set`. If no accessor mentions `field`, there is no hidden storage.
- The initial value does not call `set`. In a constructor, assigning a property with a written `set` does, so it is only allowed in the body once the object is complete.
- `virtual`, `abstract`, `override` and `sealed` go only on the declaration of the property or indexer, never on `get` or `set`: the property is overridden as a whole. Accessors only take a visibility, and only one more restricted than the property's.
- An `abstract` property lists the accessors it requires without bodies: `abstract prop icon: string { get }`. A `virtual` one has bodies, or is automatic.
- An `override` writes only the accessors it changes; the others are inherited from the parent. It cannot remove an accessor or change its visibility. It can **add a `set`** to a property that only has `get`: through the parent's type it stays read-only, through the subclass it can be written. Then it must also write the `get`, or be automatic (`{ get; set }`), because the parent's `get` does not know where the new value is stored. The new `set` is a new virtual method of the subclass.
- **Interfaces** ask for a minimum: a class or struct can implement `prop hp: int { get }` with a property that also has `set`, or with a `var` field. No `override` is written. `super.cost` reads the parent's version; `super.cost = x` calls the parent's `set`.
- `sealed override` stops further overriding. The same rules hold for indexers (`override prop this[i: int]: Item { get => … }`) and callers.
- Indexers take one or more parameters of any type, can be overloaded, and cannot be `static` or automatic.
- Callers, `fn this(…)`, are methods without a name: rules in [language.md](language.md#callers-fn-this).

## Interfaces

- No fields, constructors, operators, constants or static members. Everything is public.
- Implementing members must be as visible as the interface. A field can implement a property; `{ get set }` needs a `var`. The result can be more specific than the interface asks, and so can the type of a property that is only read, through the conversions of [variance](language.md#variance).
- Default implementations only use the interface itself. A type replaces them by declaring the member, without `override`. In a struct, `this` as a value inside one is a boxed copy; its members are used on the struct itself.
- A `readonly fn` can implement an ordinary method, not the opposite. A struct cannot implement an interface with events.
- One member can serve two interfaces. If both bring a default implementation, the type must write its own. If they differ in the result, a type implements both only with a result that fits the two.

| Interface of the language | Members |
|---|---|
| `Closeable` | `close()`, called by `using` |
| `Comparable<in T>` | `compareTo(other: T) -> int`: negative, 0 or positive. Gives the type `<`, `<=`, `>` and `>=`. `readonly` without saying so. Numbers, `char` and `string` meet it as a constraint; in theirs `NaN` equals itself and comes first |
| `Iterable<out T>` | `iterator()` |
| `Iterator<out T>` | `moveNext()`, `current` |
| `ReadOnlyList<out T>` | `length`, `[i]`, `first`, `last`, iteration and the common operations that change nothing. Implemented by arrays and lists |
| `ReadOnlyMap<K, out V>` | `length`, `[k]`, `get`, `containsKey`, `keys`, `values`. Implemented by maps |

## Enums

- Numbered from 0; a case without a number is the previous one plus 1. Repeated numbers and numbers that do not fit the base type are errors.
- Without data: `name`, `toString()`, `int(r)`, `Rarity.from(n)`, `Rarity.parse(s)`, `Rarity.tryParse(s)`, `Rarity.all`.
- With data: by position or name, with default values allowed. Data cannot be changed in place. They have `name`, but no numbers or conversion to an integer.
- After the cases: methods (those that are not `readonly` can replace `this`), computed properties, operators, static members and constants. They can implement interfaces, named after the base type. No fields or constructors.
- `[Flags]`: without numbers, cases are 1, 2, 4… `|`, `&`, `~` and `has` work; `.None` (0) always exists; `toString()` gives `"Up | Jump"`, or the case with exactly that value. Without `[Flags]`, `|` does not compile.
- They can be generic. A case cannot contain the enum directly.

## Operators of a type and extensions

- Operators have no `this`; the order of operands counts, so `a * 2` and `2 * a` are two operators. They are inherited, and picked as a call with overloads.
- `++` and `--`: the step `operator ++(a: T) -> T`, and the forms `operator prefix ++(ref x: T)` and `operator postfix ++(ref x: T)`, each optional. A `readonly` type cannot have them, except the step.
- Extensions can have methods, `co fn`, computed properties, and static members without storage. They see what any code of their module sees: `public` members, and `internal` ones if the type is of the same package; never `private` or `protected` ones.
- They can extend structs (with methods that change them) and generic types, complete (`extend List<T>`) or with given arguments (`extend List<int>`).
- They can also extend the types of the language, interfaces, enums, tuples and function types; not a type that can be null, a view, or a type parameter alone. The names in the extended type that name no type are the type parameters of the extension.
- They exist where their module is imported. A member of the type wins over an extension, with a warning. Among extensions wins that of the nearest type: a class before its parents and interfaces, and given arguments before a type parameter. If two imported extensions offer the same and none is nearer, using it is an error.

## Generics

- Type arguments are all deduced or all written. The name of a generic type alone always asks to deduce them, also inside the type; a static field, a static property or a case without data has nothing to deduce from, so there they are written.
- A generic type can have generic methods. Their type parameters cannot repeat the name of one of the type.
- Each combination of type arguments is a type of its own: with its static fields, its static constructor, and no conversion to another, except by [variance](language.md#variance).
- Overloads are chosen once, in the definition: in `Pool<T>` with `f(x: T)` and `f(x: int)`, a call with a `T` is the first one, also in `Pool<int>`.
- A type can implement the same generic interface with several arguments, such as `Source<int>` and `Source<string>`, if it can declare the members of all.
- A generic method cannot be `virtual` or belong to an interface: it would need versions that no one has compiled.
- `T` without constraints: store, pass, return, `is`, `==`, `hash()`, `toString()`.
- `T: class` allows `===` and `weak`. `T: struct` means a non-nullable value type. `T: enum` means one without data.
- `T()` takes no arguments. For others, receive a function that creates it.
- A type that expands without end through recursion is an error.
- **Variance** (`in T`, `out T`) has its rules in [language.md](language.md#variance). A position is checked through every nesting: inside `Source<out T>`, returning `Iterable<T>` is valid and returning `List<T>` is not. Conversions through variance rank like reference conversions in overload resolution.

## Collections

`T[]`, `List`, `Map` and `Set` are references. The element type of a literal is the closest common type; if there is none, it must be written. A repeated constant key in a map literal is an error; among computed ones, the last wins. The three literals, spreading with `..`, indexed arrays and the literal constructors are in [language.md](language.md#collection-literals).

| Type | `[a, b]` | `[k: v]` | `{ n: v }` |
|---|---|---|---|
| `T[]`, `T[N]`, `List<T>`, `Span<T>` | Yes | By position | No |
| `Set<T>` | Yes | No | No |
| `Map<K, V>` | No | Yes | If `K` is `string` |
| `ReadOnlyList<T>`, `Iterable<T>` | Builds a `List` | Builds a `List` | No |
| `ReadOnlyMap<K, V>` | No | Builds a `Map` | If `K` is `string` |
| User struct or class | With `constructor[]` | With `constructor[:]` | `constructor[:]` with `string` keys, or else its constructor with named arguments |

| Type | Members |
|---|---|
| `T[]` | `length`, `[i]`, `[a..b]`, `fill`, `copyTo(b, at:)`, `toList`, `clone` |
| `List<T>` | `length`, `isEmpty`, `add`, `addAll`, `insert`, `pop` (`T?`), `removeAt`, `remove` (`bool`), `removeSwap`, `removeWhere` (count), `clear` (keeps the capacity), `reserve`, `toArray` |
| `Map<K, V>` | `[k]` (throws `KeyNotFoundException`), `[k] = v`, `get` (`V?`), `getOrAdd(k, fn)`, `add` (`false` if present), `containsKey`, `remove` (`V?`), `length`, `clear`, `keys`, `values` |
| `Set<T>` | `add` (`false` if present), `contains`, `remove`, `length`, `clear`, `union`, `intersect`, `except`, `isSubsetOf` |
| `Span<T>` | A library `stack struct`. `length`, `[i]`, `[a..b]`, `toArray`, `toList` |
| All but `Map` | `first`, `last`, `contains`, `indexOf`, `find`, `findIndex`, `filter`, `map`, `any`, `all`, `count`, `sum`, `min`, `max`, `minBy`, `maxBy`, `reduce`, `sort`, `sortBy`, `sorted`, `reversed`, `distinct`, `indexed`, `join`, `equals` |

- What may not exist gives null: `first`, `find`, `indexOf`, `min` of an empty collection.
- `sort` is stable. `filter` and `map` create a list at once.
- Replacing a value in a map keeps its position.
- `Array(n, fill: x)` shares the same object in every position; `Array(n, i => …)` creates one for each. A negative length throws `ArgumentException`.
- The literal of a `T[N]` must have exactly `N` elements.
- A slice outside the limits throws `IndexOutOfRangeException`.
- There are no multidimensional arrays: `int[][]`, or one array with an indexer.

## Strings

- No Unicode normalization. `<` compares code by code.
- **Formats**, after `:` or in `x.format("…")`: `.2` decimals; `,` thousands; `04` leading zeros; `x`, `X`, `b` bases; `%`, `.1%` percentage; `>8`, `<8`, `^8` alignment, which can be followed by another (`>8.2`). They never depend on the system's language. A format that does not fit the type is a compile error.
- `byteLength` is immediate; `charCount()` walks the text. There is no `length`.
- Positions are in bytes. `slice` throws `IndexOutOfRangeException` outside the text and `ArgumentException` in the middle of a character.
- Members: `contains`, `startsWith`, `endsWith`, `indexOf(s, from:)`, `lastIndexOf`, `slice`, `take`, `drop`, `split(s, limit:)`, `replace`, `trim`, `trimStart`, `trimEnd`, `toUpper`, `toLower`, `padStart`, `padEnd`, `repeat`, `equalsIgnoreCase`, `compareTo`, `hash`, `chars`, `bytes`, `lines`, `isEmpty`, `string.fromChars`, `string.fromBytes`.

## Errors

### Standard exceptions

Every exception has `message`, `inner` (`Exception?`) and `trace`, a text prepared when asked for.

| Class | Thrown by |
|---|---|
| `Exception` | Base of all |
| `ArithmeticException` | Base of the next two |
| `DivideByZeroException` | Integer `/` and `%` by zero |
| `OverflowException` | `checked`, minimum by -1 |
| `IndexOutOfRangeException` | Indexes and slices |
| `NullReferenceException` | `x!` |
| `InvalidCastException` | `as!` |
| `InvalidCharException` | `char(n)` |
| `InvalidHandleException` | An object of the host that no longer exists |
| `InvalidCoroutineException` | Resuming a coroutine that cannot continue |
| `HostException` | The host's code failed; `hostType` is the name of its error |
| `ArgumentException` | Invalid argument |
| `KeyNotFoundException` | `map[k]` |
| `FormatException` | `parse`, `deserialize`, `string.fromBytes` |
| `InvalidOperationException` | Something that cannot be done now |
| `CancelledException` | Waiting for a coroutine that was cancelled |

### Rules

- Only `Exception` and its subclasses can be thrown.
- `try` needs a `catch` or a `finally`. Variables of the `try` do not exist in the `catch`; one from outside assigned in the `try` counts as possibly unassigned in the `catch`.
- Only one `catch` runs. An exception thrown in a `catch` is not caught by the others of the same `try`. If an `if` condition throws, the new exception replaces the original.
- `throw` alone keeps the original trace; `throw e` starts a new one.
- The value of `return` is computed before `finally`, which cannot change it. An exception thrown in `finally` replaces the one in progress.
- `defer` belongs to the **block**: inside a loop, it runs at the end of each iteration. If execution does not reach it, it does not run. It sees the values that variables have when leaving. If one throws, the rest still run and the last exception goes on.
- `using x = e` is `let x = e` plus a `defer` that calls `x.close()`, skipped if `x` is null; the type implements `Closeable`. It shares the reverse order of `defer`.
- Neither `finally`, `defer` nor `close()` can wait, or be left with `return`, `break` or `continue`.
- `try?` covers the expression attached to it, with its calls and accesses.
- The message of an `assert` is computed only if it fails.
- An exception that no one catches reaches the host; changes already made are not undone, and the script stays loaded.

## Events

- Parameters without `ref`, `out`, default values or result. In a class, an interface or a module; static ones, also in structs.
- Only the declaring type can raise one, not even its subclasses: offer a `protected` method. Arguments are evaluated even without subscribers.
- A subscriber must accept exactly the parameters. Subscribing twice runs it twice; `-=` removes the last one, and does nothing if there is none.
- An event can be raised while it is being raised.
- A subscriber is kept alive, with its objects, by the event.
- An event's type is written `event(amount: int, source: Creature?)`, names optional. A value of it only allows subscribing, unsubscribing and waiting. Covariant in its parameters. Two values are equal if they are the same event of the same object. It keeps the object alive.
- Closing a script removes its subscriptions to the host's events.

## Coroutines

- A `co fn` can be global, nested, a method, `virtual`, `static` or in an interface. Constructors, operators, properties, struct methods that are not `readonly`, and methods of a `stack struct` cannot be `co`.
- `start f(x)` evaluates the arguments, creates the coroutine and runs it at once until its first wait; then the scheduler owns it.

| Wait | Continues |
|---|---|
| `waitFrame()`, `waitFrames(n)` | On the next frame, or after `n` |
| `wait(s)` | After that time of the host, which stops during a pause. `wait(0)` is `waitFrame()` |
| `waitReal(s)` | After that real time |
| `waitUntil(f)`, `waitWhile(f)` | Checked once per frame; does not wait if already fulfilled |
| `waitFor(event)` | When raised after starting to wait, in the same frame, once all subscribers have run. Gives its data |
| `waitFor(coroutine)` | When it ends. Gives its result, throws its exception, or `CancelledException` |
| `waitFor(x, timeout: s)` | The same, or null if the time passes. If there is nothing to give, a `bool`: whether it happened in time |
| `waitAll(…)` | When all the coroutines given end; then throws the exception of the first one, in the order written, that ended with one |
| `waitAny(…)` | When the first ends; gives its position, from 0. The rest go on |

- They can be used in a `co fn` that yields nothing, outside `defer` and `finally`. They are ordinary names: a declaration of the module with the same name hides them.
- Each frame runs first those that waited for the next frame, in the order they asked, then those whose frames, time or real time have passed, by when they were due, and then those woken by an event or by the end of another. A wait of a time that has already passed ends in the next frame.
- Waiting for an event whose object is destroyed throws `InvalidHandleException`, since it would never end.
- `Coroutine<R>`: `isRunning`, `isFinished`, `isCancelled`, `result` (`R?`), `exception` (`Exception?`), `cancel()`, and `bindTo(object)`, which cancels it when that object of the host disappears.
- **Cancelling** runs the pending `defer` and `finally` blocks before `cancel()` returns. It includes the `co fn`s called without `start`, and not those launched with it. A coroutine that cancels itself, or that is cancelled by one it is starting, goes on until its next wait; if it returns before, it ends normally. `catch` cannot catch a cancellation.
- An exception from those blocks comes out of `cancel()`, and the coroutine is still a cancelled one. If it was cancelled while it ran, the coroutine ends with that exception.
- An exception never leaves through `start`, not even in the first stretch: it stays in `exception` for whoever waits, or is reported to the host at the end of the frame or call if by then nobody has waited for it or read it.
- `isFinished` is true once it has ended in any way, `isCancelled` only if it was cancelled or stopped by a limit, and `result` is null unless it returned. `Coroutine<void>` has no `result`.
- A coroutine that a limit stops is always reported to the host, and to whoever waits for it is a cancelled one. In its first stretch, the limit stops whoever wrote `start` too.
- If the event of a `co on` is raised again before it ends, there are two at once.
- **Generators:** `start` does not run them until the first value is requested. `next()` gives `T?`, and null always once it has ended. Leaving a `for` with `break`, `return` or an exception cancels it, and so does `cancel()`, which runs its pending `defer` and `finally` blocks; dropping it without cancelling does not. `Generator<out T>` is a type like any other: it can be a field, an argument or an element. Resuming one from inside itself throws `InvalidCoroutineException`. They end with `return` without a value, cannot have `->`, and have the common operations of collections that do not need the length.
- The instruction limit applies to each stretch. The first one shares that of whoever wrote `start`, and those woken by events or by the end of others share one limit per frame: the ones that do not fit go on in the next frame.
- A `start` inside the first stretch of another counts as a call from the host, with their limit of 100 nested ones.

## Memory

- `weak` applies to classes, arrays and interfaces, always as a nullable `var`. Not to elements of collections: store a struct with a `weak` field. Handles of `extern class` objects do not need it, as a script never keeps them alive.
- Allocates: objects, arrays and collections (and their growth), joining text, closures with captures other than one object, boxing, `start`, `filter`, `map`, `toList`, throwing. Does not: structs, enums, tuples, spans, iteration, text literals, generics, waiting, `any`, `all`, `sum`, `find`, a `try` that does not fail.
- `[NoAlloc]` on a function makes allocating directly in it a compile error.

## Modules

- Folder and file names must be valid identifiers. Two that differ only in case are an error.
- `import a.b as c` and `import a.b.{X as Y}` rename. Imports go at the top, and cannot be conditional. Repeated imported names are an error, also against the module's own. Own names win over `std`. An unused import is a warning.
- Modules can import each other; only global variables that need each other's first value are an error.
- State belongs to the instance: two packages that import the same library in instances of their own have separate variables.
- If any module fails to load or link, none is loaded. Independent modules are initialized in order of name.

## Attributes, reflection and saving

- An attribute is a class that implements `Attribute`, neither abstract nor generic.
- Arguments: constants, strings, types, enum cases and lists of them, for one of its constructors.
- `[Usage(.Field | .Property, many: true, keep: false)]` on the class: where it goes, whether it can repeat (no by default) and whether the module keeps it (yes by default).
- On types, fields, properties, functions, parameters, enum cases, events, globals and the module. Without `[Usage]`, an attribute can go anywhere.

| Attribute | Effect |
|---|---|
| `[MustUse]` | Ignoring the result is a warning |
| `[NoAlloc]` | Allocating is an error |
| `[Pure]`, `[Flatten]`, `[Specialize]`, `[NoEscape]`, `[Hot]`, `[Cold]` | Optimizations checked by the compiler; `[NoBoundsCheck]` and `[NoBudget]` only in trusted code. Rules in [language.md](language.md#attributes-and-reflection) |
| `[Unroll(n)]` | Raises the limit of copies of a `const for` |
| `[Inline]`, `[ForceInline]`, `[NoInline]` | Inlining: a hint, forced (error if impossible), or never. Rules in [language.md](language.md#attributes-and-reflection) |
| `[Test]` | Marks a test; `assert` decides whether it passes |
| `[Suppress("name")]` | Silences a warning in a declaration, a local variable or, with `[module: …]`, a file. Names in [diagnostics.md](diagnostics.md#warnings) |

The others are in [language.md](language.md#attributes-and-reflection). A value that the host sets in a field, such as one edited in its tools, replaces the initial one before the first `on` runs.

- **`Type`:** `name`, `fullName`, `module`, `parent`, `interfaces`, `fields`, `properties`, `methods`, `cases`, `attributes`, `attribute<A>()`, `isSubtypeOf(t)`. `f.read(object)` gives a field's value as `readonly any?`. The lists have what is inherited and only what the code that asks could use. The members of what they give are in [language.md](language.md#attributes-and-reflection). Reflection cannot write, call or create.
- **Saving:** `serialize(x)` gives `u8[]` and `deserialize<T>(bytes)` the object. A type that cannot be saved is a compile error, or an exception if it is only known when running. Loading runs no constructor. Damaged data throws `FormatException`. See [serialization.md](serialization.md).

## Host interoperability

- `extern` only in host modules, registered by the host; `.d.thrud` files hold only declarations, with `extern` implied, and only the host provides them.
- Host modules can have ordinary Thrud code too. They form a package of their own: scripts see only what is `public` in them, and they can only import other host modules.
- Kinds: `extern fn`, `extern co fn`, `extern class` (handles, no fields, scripts cannot inherit), `extern struct` (same layout, checked at registration), `extern enum`, `extern interface` (scripts implement, the host calls), module-level `extern prop` and `extern event`, `extern const`. No `extern` variables.
- `on event(params) { … }` answers a module-level or `static` event; `co on` starts a coroutine each time. Several are allowed; they run in declaration order. Parameter types can be omitted.
- Each host call costs `[Cost(n)]` instructions (1 by default). Up to 100 nested entries from the host.
- Other .NET exceptions arrive as `HostException`, with a generic message.
- Permissions: granted modules, and `[Capability("name")]` inside them. `[module: Requires(…)]` and `[module: Api("game.api", "1.2")]` in scripts; `Host.has("path")` and `Host.version` are constants.
- Snippets cannot declare types or globals, or import.
- Batches: the host gives a `Span` of `extern struct`s with the same layout on both sides, and the script changes them in place.
- A script cannot know whether it runs in the VM, as IL or as generated C#.

## Basic library

| Group | Members |
|---|---|
| Messages | `print`, `log`, `logWarning`, `logError`. The host decides whether they are shown, and limits their amount |
| `math` | `Pi`, `Tau`, `E` (`float`; `Pi64`… in `f64`), `lerp`, `inverseLerp`, `remap`, `moveTowards`, `smoothStep` |
| Geometry | `Vector2`, `Vector3`, `Vector4`, `Vector2i`, `Vector3i`, `Quaternion`, `Matrix4x4`, `Color`, `Color32`, `Rect`: structs with a fixed compact layout of numbers ([layouts](language.md#standard-library)). `length`, `lengthSquared`, `normalized()` (zero stays zero), `dot`, `cross`, `distance`, `lerp` |
| `random`, `Random(seed:)` | `next(range)`, `float()`, `float(a, b)`, `chance(p)`, `pick(list)` (`T?`), `shuffle(list)`. Not for cryptography |
| `time` | `now`, `real`, `delta`, `frame`, given by the host. No access to the date |

The last bit of trigonometric functions can differ between platforms.

## Warnings

Unused variable, parameter, label or import (a name starting with `_` is exempt); a `var` that never changes; unreachable code; boxing; joining text in a loop; likely reference cycle; `x!` on a non-nullable value; ignored `[MustUse]` result; use of something `[Obsolete]`; name against the convention; unnecessary conversion to a parent. The host can treat warnings as errors.
