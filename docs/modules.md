# Thrud modules, imports and attributes

Draft, last updated 16 December 2026. Everything is a **proposal** unless marked **decided**. Part of the VM design in [vm.md](vm.md).

## Decisions

**Decided 16 December 2026** (Marc):

- A module can use **everything public** in another module: global functions, global variables and constants, and types (classes, structs, enums, interfaces).
- Access is only through an **import system**. There is no textual inclusion.
- There is a system of **attributes** like C#'s, readable at run time.

## Modules

- A module is the unit of compilation and loading: one script, a mod's library, a game library. It has a name made of dotted parts (`game.items`, `mymod.ai`).
- Everything is private to its module unless marked `public` (syntax to be settled).
- The game's API is also a set of modules (`godot`, `unity`, `game.api`…), provided by the host. A script imports them the same way; their functions are the module's imports resolved to host functions.

## Imports

- `import game.items` makes the public names of `game.items` available, qualified (`items.Sword`) or individually (`import game.items.{Sword, Rarity}`). The exact syntax is part of the language design.
- A module can only import modules the game allows for that instance: a mod cannot reach the game's internal modules or another mod's private code.
- **Import cycles are not allowed** in the first version (decided 16 December 2026). This gives every module a well-defined initialization order: a module's static constructors run after those of every module it imports. Cycles between types can still be expressed within one module.

## What a module publishes

The module file (see vm.md, *Module format*) gets an **exports** section listing, for every public symbol:

| Symbol | Published data |
|---|---|
| Function | Name, signature, function index |
| Global variable | Name, type, offset in the module's global area |
| Constant | Name, type, value (constants are copied into the importing module's code, as in C#) |
| Type | Name, kind (class, struct, enum, interface), fields with offsets, methods, vtable layout, interfaces, attributes |
| Generic definition | Its typed intermediate representation, so other modules can instantiate it |

And an **imports** section listing, for every symbol it uses from another module: module name, symbol name, kind and a hash of its signature or layout.

## Linking

Linking happens once per instance, when a module is loaded, after the modules it imports:

1. Each import is looked up by module and name, and its hash compared with the export. A mismatch, or a missing symbol, fails the load: the importing module was compiled against a different version and must be recompiled. Since mods are compiled from source at load time, this means recompiling, not failing for the player.
2. **Functions:** each module has its own function table; entries for imported functions point to the other module's descriptors. `Call` indexes that table, so a call to another module costs exactly the same as a local call and needs no special opcode.
3. **Globals:** the module's imported-globals table receives the address of each imported global; `ExtGlobPtr` loads it, and the `Ind` family reads and writes through it.
4. **Types:** each module's type indexes map to entries of the instance's type table. A class can inherit from a class of another module: its fields go after the parent's (known from the parent's published layout) and its vtable is built at link time from the parent's.
5. Static constructors run in import order.

Field offsets and vtable slots of imported types are compiled into the importing module's code. If the defining module changes its public layout, the hash changes and dependent modules are recompiled.

## Attributes and metadata

- An attribute is an instance of a class that inherits from `Attribute`, attached to a module, type, field, property, method or parameter: `[Export]`, `[Range(0, 100)]`, `[Tooltip("Speed in m/s")]`, `[Serializable]`, `[NonSerialized]`.
- Arguments must be constants (numbers, strings, enums, types, arrays of them), as in C#. They are stored in a **metadata** section of the module as constant data, not as code.
- Each attribute class declares where it may be used and whether it is kept at run time. Compile-time attributes (conditional compilation, warnings) are dropped from the module.
- **Reading attributes:** scripts use reflection intrinsics (`typeOf(x).attributes<Range>()`); the host reads the same metadata from C# through the runtime API, which is how an engine integration shows `[Export]` fields in Godot's or Unity's inspector.
- The metadata section also holds the reflection data the serializer needs: names and types of fields (see [serialization.md](serialization.md)).
- Engine integrations define their own attribute classes in their host modules (`godot.Export`, `unity.SerializeField`).
