# Thrud modules, imports and attributes

Draft, last updated 16 December 2026. Everything is a **proposal** unless marked **decided**. Part of the VM design in [vm.md](vm.md).

## Decisions

**Decided 16 December 2026** (Marc):

- A module can use **everything public** in another module: global functions, global variables and constants, and types (classes, structs, enums, interfaces).
- Access is only through an **import system**. There is no textual inclusion.
- There is a system of **attributes** like C#'s, readable at run time.

## Modules

- A module is the unit of compilation and loading: one script, a library, a module of the host. It has a name made of dotted parts (`shop.items`, `mylib.net`).
- A **package** is a set of modules that are distributed together: an application, a library, a plugin, a mod. Whoever compiles it says which one it is (`CompilationOptions.Package`), never the source, so a package cannot pass for another (**decided 23 December 2026**).
- Visibility uses `private`, `protected`, `internal` and `public`; without a word, a declaration is visible to its whole package ([language.md](language.md#visibility)).
- The host's API is also a set of modules (`game.api`…), provided by the host. A script imports them the same way; their functions are the module's imports resolved to host functions.
- **Host modules with Thrud code** have a file as any other module, which the host loads before those that import it. **Implemented 23 December 2026:** they form a package of their own, so scripts see only what is `public` in them, and they can only import other host modules. Those that only declare functions, constants, and structs and enums of data have no file ([compiler.md](compiler.md#phase-11-modules)).
- **Host modules** are registered by the host when it creates the runtime. Only they can contain `extern` declarations. Their declarations are distributed as `.d.thrud` files, generated from the host's C# code or written by hand, and checked against the registered metadata ([language.md](language.md#host-interoperability)).

## Imports

**State on 22 December 2026:** every form of import works, of scripts and of host modules, for functions, global variables, constants, events, types, generic code and extensions. Initial values are ordered by what each one uses, also among modules that import each other. Since 23 December, modules can also be compiled against the files of others, without their source ([compiler.md](compiler.md#phase-11-modules)).

- `import shop.items` makes the visible names of `shop.items` available, qualified (`items.Sword`) or individually (`import shop.items.{Sword, Rarity}`) ([language.md](language.md#modules-and-visibility)).
- An import also brings the [extensions](language.md#extensions) of its module, whichever names it asks for, and those of what that module takes with `public import`.
- A module can only import modules the host allows for that instance: an untrusted package cannot reach the host's internal modules or the private code of another.
- **Import cycles are allowed**. See *Cycles* below.

## Cycles

Modules that import each other, directly or through others, form a **cycle group** (a strongly connected component of the import graph). A group is handled as a unit:

- **Compiled together.** The compiler sees the source of every module in the group at once, so types can refer to each other freely. Each module still produces its own module file.
- **Linked together.** The loader first registers every export of every module in the group, then lays out types, then resolves imports and builds vtables. Class inheritance across modules must still be acyclic (`A : B` and `B : A` is an error), and layouts are computed parents first.
- **Initialized in dependency order.** Groups are initialized after the groups they import. Inside a group, the compiler orders the initializers of globals and the static constructors by what each one uses, following the functions it calls, and otherwise keeps the order of the file. The order is made as it will run: a virtual call counts the overrides of the classes that have had an object by then, and a function value the functions of a matching signature that were made values by then. If initializers depend on each other in a cycle, compilation fails with the chain of dependencies (TH4005). So reading a global before its initializer runs is impossible, and the VM needs no run-time check on global access.

## What a module publishes

**State on 22 December 2026:** the VM links functions, globals and types, with cycles. Public symbols carry a flag in their own section instead of a separate exports section, and the functions and globals that another module of the compilation uses without being public carry another, `Internal`: modules can import them, and the host does not see them. Types carry the same two flags. **Implemented 23 December 2026:** constants and generic definitions are in the [metadata](#compiling-against-a-file), as source text; a module with metadata publishes all its functions, globals and types, those that are not public as `Internal`; the attributes have a section of their own.

The module file (see vm.md, *Module format*) publishes, for every public symbol:

| Symbol | Published data |
|---|---|
| Function | Name, signature, function index |
| Global variable | Name, type, offset in the module's global area |
| Constant | Name, type, value (constants are copied into the importing module's code, as in C#) |
| Type | Name, kind (class, struct, enum, interface), fields with offsets, methods, vtable layout, interfaces, attributes |
| Generic definition | Its source, in the outline, so other modules can compile the instances they use |

And an **imports** section listing, for every symbol it uses from another module: module name, symbol name, kind and its signature (compared as text) or a hash of its layout.

## Compiling against a file

**Implemented 23 December 2026.** A module can be compiled against the files of those it imports, without their source, when these were compiled with metadata. The section has:

- the **outline**: the declarations of the module as Thrud code, with the bodies that others compile (generic code, default methods of interfaces) and without the rest;
- a **hash of each declaration**, of all that other modules can have of it in their code;
- the constructors that call something a derived class can override, and the functions that run what they are given.

A file remembers the hash of each declaration that it uses, and of those that these lead to. If one is not the same when it is loaded, the load fails and says which: `'shop.orders' was compiled with another version of 'store.units', where 'Unit' was not the same: compile it again.` A change that others cannot see, such as the body of a function, keeps their files.

The file also says the package it was compiled for. The compiler hides from any other package what is not `public`, with the error TH2194, and says nothing at run time: a package's public generic code is compiled into those that use it and can call what is internal in its own, so an import of something internal is not a mistake that the linker could tell apart (**decided and implemented 23 December 2026**). Compilations and files without a package are all of the same one.

The modules of a cycle are compiled together. A file compiled against one with metadata needs one with metadata to load too: to ship files without it, compile them all without it.

## Linking

Linking happens once per instance, when a module is loaded, after the modules it imports:

1. Each import is looked up by module and name, and its hash compared with the export. A mismatch, or a missing symbol, fails the load: the importing module was compiled against a different version and must be recompiled. Since untrusted packages are compiled from source at load time, for them this means recompiling, not failing.
2. **Functions:** each module has its own function table; entries for imported functions point to the other module's descriptors. `Call` indexes that table, so a call to another module costs exactly the same as a local call and needs no special opcode.
3. **Globals:** the module's imported-globals table receives the address of each imported global; `ExtGlobPtr` loads it, and the `Ind` family reads and writes through it.
4. **Types:** each module's type indexes map to entries of the instance's type table. A class can inherit from a class of another module: its fields go after the parent's (known from the parent's published layout) and its vtable is built at link time from the parent's. Each class also gets the interfaces of other modules to which its own convert by [variance](language.md#variance), with the same methods behind (**implemented 22 December 2026**). Which types convert is decided when linking (**implemented 23 December 2026**), so it does not matter whether the modules were compiled together: each file describes the shape of its types with `in T` or `out T`, and the linker compares those of the new modules with all the known ones, by the rules of the compiler. A class gets the interfaces of the modules loaded before it and after it. The cost is at load; calls and tests are the same.
5. **Shared types** (**implemented 22 December 2026**): a type that the compiler makes, such as `List<shop.items::Sword>`, a tuple or a box, belongs to no module. Each file that uses it defines it, with a name that says the module of every type in it. The first one makes the type of the instance and the others use it, if size, fields, parent and methods match; otherwise the load fails. Each can add interfaces that the ones before did not need, and the first that makes objects of a generic class gives it its virtual methods.
6. **Shared globals** (**implemented 22 December 2026**): the static fields of a generic type, such as `Pool<int>.made`, are one for the whole instance, although every module that uses the type defines them. The first one loaded gives the storage and the initial bytes. All of them, the first too, import it by a name that says the type, from no module.
7. Static constructors run in the order described under *Cycles*.

**A load that fails leaves nothing behind** (**implemented 22 December 2026**): the instance goes on as if the modules had never come, and can load others with the same names.

Field offsets and vtable slots of imported types are compiled into the importing module's code. If the defining module changes its layout, the hash changes and dependent modules are recompiled. Before anything is linked, the hashes of all the declarations that a file uses are compared, if it was compiled with those of others (see [above](#compiling-against-a-file)).

## Attributes and metadata

**Implemented 23 December 2026**, also for classes of attributes in host modules.

- An attribute is an instance of a class that implements `Attribute`, attached to a module or any declaration: `[Export]`, `[Range(0, 100)]`, `[Tooltip("Speed in m/s")]`, `[Serializable]`, `[NonSerialized]`.
- Arguments must be constants (numbers, strings, enums, types, arrays of them), as in C#. They are stored in a section of the module as constant data, not as code.
- Each attribute class declares where it may be used and whether it is kept at run time. Compile-time attributes (conditional compilation, warnings) are dropped from the module.
- **From C#:** `ThrudModule.Attributes` gives them in the order of the source, each with what it is on (`Target`, `Name` such as `SaveData.hp`, and `Parameter`), the index of its function if it is on one, the class and its module, and the arguments by the names of the constructor's parameters, defaults included: `attribute["min"]`. Numbers, `bool`, `char` (`Rune`) and strings are those of C#, a case of an enum is an `AttributeEnumValue`, a type an `AttributeTypeValue` and a list an `object?[]`. Generic code, an abstract method and an accessor that only is its storage have no function (-1).
- **Between modules compiled apart**, a file keeps for others only the attributes that change how its declarations are used: `Usage`, `Flags`, `Obsolete` and `MustUse`. A file that uses an attribute of another module depends on the constructor, whose defaults it copied; of those four only `Flags` counts for being out of date.
- **Reading attributes:** scripts use reflection (`typeof(x).attribute<Range>()`); the host reads the same metadata from C# through the runtime API, which is how a host or an integration extension can show `[Export]` fields in its own tools.
- **Reflection data** (**implemented 23 December 2026**) is another section, which a file has only when its program reflects: some script of the compilation has a `typeof`, a reference has the section, or `CompilationOptions.Reflection` asks for it. It is a must for a package compiled before those that will ask for its types. It says the members of each type that the module declares, and of each instance of a generic one that it uses, with names, types, visibility and places. The serializer will read it too (see [serialization.md](serialization.md)).
- Hosts and integration extensions define their own attribute classes in their host modules (`game.api.Export`).
