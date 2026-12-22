# Thrud serialization

Draft, last updated 16 December 2026. Everything is a **proposal** unless marked **decided**. Part of the VM design in [vm.md](vm.md).

**Decided 16 December 2026** (Marc): Thrud needs a system to serialize and deserialize data, mainly for saved games. Hot reload in the editor will be built on it later.

## Goals

1. Save and restore the state of scripts: objects, globals and, if possible, suspended coroutines.
2. Survive changes between versions of a program or package: added, removed and renamed fields.
3. Never trust the input: a save file can be edited by the player.
4. No reflection over .NET objects and no allocation in the frame: saving is an explicit, occasional operation.

## What can be serialized

| Value | How |
|---|---|
| Primitives, enums, structs | Field by field |
| Strings | UTF-8 bytes |
| Objects (classes, arrays) | Once each, with an id; references are written as ids, so shared references and cycles are preserved |
| Weak references | As an id if the object is also saved strongly, otherwise as null |
| Host handles | Through the host: the integration maps each handle to a stable id of its own (node path, asset id) and back |
| Function values | Function by module and name, plus the environment as an object |
| Coroutines | Their frames: function, instruction offset and registers, using each register's kind from the function descriptor |

What is saved is chosen with attributes: types marked `[Serializable]`, fields excluded with `[NonSerialized]`, as in C#. Unmarked types are rejected with a clear error instead of being saved silently.

## Format

- Binary, versioned, little-endian. A header, a **schema** section with every type that appears (module, name and fields with their names and types), then the values.
- Values refer to fields by their position in the schema, so the data stays compact, while the schema keeps the names, so the data can be read by a different version.
- A text format (JSON-like) for debugging can be produced from the same schema.

## Versioning

When loading, each saved type is matched by module and name, and each field by name:

- Fields that no longer exist are skipped.
- New fields keep their default value.
- Renamed fields are found through an attribute (`[FormerlyNamed("hp")]`).
- A type whose field changed type can provide a conversion function marked with an attribute.
- **Coroutines** are only restored if the function's code is identical (a hash of the function is saved with each frame). Otherwise the coroutine is dropped and the game is told, so it can restart that behavior. This is the one part that cannot survive arbitrary changes.

## Safety

- The reader checks every id, length and type against the schema and the instance's limits before creating anything, and allocates from the instance's heap, so a malicious save file can at most fail to load or hit the memory limit.
- Restored frames are checked like bytecode from outside: every register kind must match the function's descriptor.

## Implementation

Serialization lives in the runtime (`Thrud.Runtime`), driven by the metadata section of each module (see [modules.md](modules.md)). It needs no opcodes: scripts call it through intrinsics, and the host through the runtime API.
