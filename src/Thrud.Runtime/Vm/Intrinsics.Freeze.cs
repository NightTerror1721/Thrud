using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

// freeze(x): an object that no one can change, with everything that is reached from it. It walks the objects through
// their strong references, counting those that come from inside, and marks each with its place in the list, in the
// field of its type, so that shared references and cycles are found without a table. Nothing of the script runs
// meanwhile, and every way out puts the types back.
//
// If the caller gives up its reference and every count of every object is explained by the ones found, no one else can
// reach them: they are frozen where they are. Otherwise all of them are copied. Either way the result is the same:
// strings and the objects of reflection, which never change, are shared; so are function values, with what they
// captured, since a function type has no view; and a weak reference to an object outside becomes null, since others
// could change that object.
public static unsafe partial class Intrinsics
{
    /// <summary>An object reached from the one that is frozen.</summary>
    private struct FrozenObject
    {
        public ObjectHeader* Original;
        public ObjectHeader* Copy;
        public TypeDescriptor* Type;

        /// <summary>The references to it from the others, or from itself.</summary>
        public uint Strong;
        public uint Weak;
    }

    /// <summary>The objects reached, in memory of the instance once they are many.</summary>
    private ref struct FrozenGraph
    {
        public FrozenObject* Objects;
        public int Count;
        public int Capacity;

        /// <summary>The bytes of the list, or 0 while it is the one on the stack.</summary>
        public long Bytes;
        public bool HasWeak;
        public bool HasMaps;
    }

    private const int FrozenOnStack = 16;

    /// <summary>
    /// The object that a map asks for its hash has this interface when its class, or the struct in its box, says it.
    /// The compiler gives it that name.
    /// </summary>
    private const string EqualityInterface = "<equality>";

    /// <summary>The second argument says whether the caller gives up its count of the object.</summary>
    private static Status Freeze(ExecState* s, ulong* w)
    {
        var root = (ObjectHeader*)w[0];
        bool isGiven = (byte)w[1] != 0;
        if (root == null)
        {
            return Status.Ok;
        }

        if (NeverChanges(root->Type))
        {
            root->Strong++;
            return Status.Ok;
        }

        FrozenObject* first = stackalloc FrozenObject[FrozenOnStack];
        var graph = new FrozenGraph { Objects = first, Capacity = FrozenOnStack };
        Add(s, ref graph, root);
        Status status = Walk(s, ref graph);
        ObjectHeader* result = root;
        if (status == Status.Ok)
        {
            if (graph.HasWeak)
            {
                CountWeak(ref graph);
            }

            if (isGiven && IsAlone(graph))
            {
                if (graph.HasWeak)
                {
                    ClearWeak(s, graph);
                }

                root->Strong++;
            }
            else
            {
                status = CopyAll(s, graph);
                result = graph.Objects[0].Copy;
            }
        }

        for (int i = 0; i < graph.Count; i++)
        {
            graph.Objects[i].Original->Type = graph.Objects[i].Type->Id;
        }

        if (status == Status.Ok && graph.HasMaps && result != root)
        {
            RestoreMaps(s, graph);
        }

        if (graph.Bytes > 0)
        {
            Heap.Free(s, graph.Objects, graph.Bytes);
        }

        if (status == Status.Ok)
        {
            w[0] = (ulong)result;
        }

        return status;
    }

    /// <summary>A string, or an object of reflection.</summary>
    private static bool NeverChanges(int type) =>
        type is (int)StandardType.String or (int)StandardType.AsciiString or (>= (int)StandardType.Type and < (int)StandardType.Count);

    /// <summary>Adds an object at the end of the list and marks it with its place.</summary>
    private static bool Add(ExecState* s, ref FrozenGraph graph, ObjectHeader* o)
    {
        if (graph.Count == graph.Capacity)
        {
            long bytes = (long)graph.Capacity * 4 * sizeof(FrozenObject);
            if (graph.Capacity > int.MaxValue / 4)
            {
                return false;
            }

            var larger = (FrozenObject*)Heap.Allocate(s, bytes);
            if (larger == null)
            {
                return false;
            }

            long used = (long)graph.Count * sizeof(FrozenObject);
            Buffer.MemoryCopy(graph.Objects, larger, bytes, used);
            if (graph.Bytes > 0)
            {
                Heap.Free(s, graph.Objects, graph.Bytes);
            }

            graph.Objects = larger;
            graph.Capacity *= 4;
            graph.Bytes = bytes;
        }

        TypeDescriptor* type = s->Types[o->Type];
        graph.Objects[graph.Count] = new FrozenObject { Original = o, Type = type };
        graph.HasWeak |= type->WeakCount > 0;
        graph.HasMaps |= type->MapShape == MapShape.Map;
        o->Type = ~graph.Count++;
        return true;
    }

    /// <summary>Finds every object, and counts the strong references between them.</summary>
    private static Status Walk(ExecState* s, ref FrozenGraph graph)
    {
        for (int i = 0; i < graph.Count; i++)
        {
            ObjectHeader* o = graph.Objects[i].Original;
            TypeDescriptor* type = graph.Objects[i].Type;
            if (type->Kind == TypeKind.Coroutine)
            {
                return s->Host.Instance.Fail(Status.InvalidOperation, "A coroutine or a generator cannot be frozen.");
            }

            int count = type->Kind == TypeKind.Array ? o->Length : 1;
            Charge(s, 64 + ((long)type->Size * count));
            if (type->RefCount == 0)
            {
                continue;
            }

            byte* data = (byte*)(o + 1);
            for (int e = 0; e < count; e++, data += type->Size)
            {
                for (int r = 0; r < type->RefCount; r++)
                {
                    var child = *(ObjectHeader**)(data + type->Refs[r]);
                    if (child == null || (type->HasFunctions && IsEnvironment(type, type->Refs[r])))
                    {
                        continue;
                    }

                    if (child->Type >= 0)
                    {
                        if (NeverChanges(child->Type))
                        {
                            continue;
                        }

                        if (!Add(s, ref graph, child))
                        {
                            return Status.OutOfMemory;
                        }
                    }

                    graph.Objects[~child->Type].Strong++;
                }
            }
        }

        return Status.Ok;
    }

    /// <summary>Whether a reference is the second part of a function value.</summary>
    private static bool IsEnvironment(TypeDescriptor* type, int offset)
    {
        TypeDescriptor* owner = type->Kind == TypeKind.Array ? type->Element : type;
        for (int i = 0; i < owner->FieldCount; i++)
        {
            if (owner->Fields[i].Kind == FieldKind.Function && owner->Fields[i].Offset == offset - sizeof(ulong))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Counts the weak references between the objects.</summary>
    private static void CountWeak(ref FrozenGraph graph)
    {
        for (int i = 0; i < graph.Count; i++)
        {
            FrozenObject* at = graph.Objects + i;
            int count = at->Type->Kind == TypeKind.Array ? at->Original->Length : 1;
            byte* data = (byte*)(at->Original + 1);
            for (int e = 0; e < count; e++, data += at->Type->Size)
            {
                for (int r = 0; r < at->Type->WeakCount; r++)
                {
                    var target = *(ObjectHeader**)(data + at->Type->WeakRefs[r]);
                    if (target != null && target->Type < 0)
                    {
                        graph.Objects[~target->Type].Weak++;
                    }
                }
            }
        }
    }

    /// <summary>Whether only the reference of the caller reaches the objects from outside.</summary>
    private static bool IsAlone(in FrozenGraph graph)
    {
        for (int i = 0; i < graph.Count; i++)
        {
            FrozenObject* at = graph.Objects + i;
            if (at->Original->Strong != at->Strong + (i == 0 ? 1u : 0u) || at->Original->Weak != at->Weak + 1)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Sets to null the weak references to objects outside.</summary>
    private static void ClearWeak(ExecState* s, in FrozenGraph graph)
    {
        for (int i = 0; i < graph.Count; i++)
        {
            FrozenObject* at = graph.Objects + i;
            int count = at->Type->Kind == TypeKind.Array ? at->Original->Length : 1;
            byte* data = (byte*)(at->Original + 1);
            for (int e = 0; e < count; e++, data += at->Type->Size)
            {
                for (int r = 0; r < at->Type->WeakCount; r++)
                {
                    ulong* place = (ulong*)(data + at->Type->WeakRefs[r]);
                    if (*place != 0 && ((ObjectHeader*)*place)->Type >= 0)
                    {
                        Heap.WeakRelease(s, *place);
                        *place = 0;
                    }
                }
            }
        }
    }

    /// <summary>Makes every copy, and then fills them, when nothing can fail any more.</summary>
    private static Status CopyAll(ExecState* s, in FrozenGraph graph)
    {
        if (graph.HasMaps)
        {
            for (int i = 0; i < graph.Count; i++)
            {
                if (graph.Objects[i].Type->MapShape == MapShape.Map && !CanCopyKeys(s, graph, graph.Objects + i))
                {
                    return s->Host.Instance.Fail(Status.InvalidOperation, "A map whose keys are values with objects inside, told apart by which objects they are, cannot be copied to freeze it.");
                }
            }
        }

        for (int i = 0; i < graph.Count; i++)
        {
            FrozenObject* at = graph.Objects + i;
            at->Copy = at->Type->Kind == TypeKind.Array ? Heap.NewArray(s, at->Type, at->Original->Length) : Heap.New(s, at->Type);
            if (at->Copy == null)
            {
                // The others are still empty.
                while (--i >= 0)
                {
                    Heap.Release(s, (ulong)graph.Objects[i].Copy);
                }

                return Status.OutOfMemory;
            }
        }

        for (int i = 0; i < graph.Count; i++)
        {
            FrozenObject* at = graph.Objects + i;
            at->Copy->Strong = at->Strong + (i == 0 ? 1u : 0u);
            at->Copy->Weak = at->Weak + 1;
            int count = at->Type->Kind == TypeKind.Array ? at->Original->Length : 1;
            long bytes = (long)at->Type->Size * count;
            byte* data = (byte*)(at->Copy + 1);
            Buffer.MemoryCopy(at->Original + 1, data, bytes, bytes);
            if (at->Type->RefCount + at->Type->WeakCount == 0)
            {
                continue;
            }

            for (int e = 0; e < count; e++, data += at->Type->Size)
            {
                for (int r = 0; r < at->Type->RefCount; r++)
                {
                    var place = (ObjectHeader**)(data + at->Type->Refs[r]);
                    if (*place == null)
                    {
                        continue;
                    }

                    if ((*place)->Type < 0 && !(at->Type->HasFunctions && IsEnvironment(at->Type, at->Type->Refs[r])))
                    {
                        *place = graph.Objects[~(*place)->Type].Copy;
                    }
                    else
                    {
                        (*place)->Strong++;
                    }
                }

                for (int r = 0; r < at->Type->WeakCount; r++)
                {
                    var place = (ObjectHeader**)(data + at->Type->WeakRefs[r]);
                    if (*place != null)
                    {
                        *place = (*place)->Type < 0 ? graph.Objects[~(*place)->Type].Copy : null;
                    }
                }
            }
        }

        return Status.Ok;
    }

    // Maps whose keys are objects: the hash of a key that is told apart by which object it is changes with the copy.

    /// <summary>Whether the hashes of a map can be made again without the script, or do not change.</summary>
    private static bool CanCopyKeys(ExecState* s, in FrozenGraph graph, FrozenObject* map)
    {
        if (map->Type->KeepsHashes)
        {
            return true;
        }

        byte* data = (byte*)(map->Original + 1);
        if (map->Type->HashesObjects)
        {
            return *(int*)(data + 16) == 0;
        }

        var entries = *(ObjectHeader**)data;
        if (entries == null)
        {
            return true;
        }

        TypeDescriptor* type = entries->Type < 0 ? graph.Objects[~entries->Type].Type : s->Types[entries->Type];
        if (type->MapShape != MapShape.KeyRef)
        {
            return true;
        }

        int used = Math.Min(*(int*)(data + 20), entries->Length);
        byte* entry = (byte*)(entries + 1);
        for (int i = 0; i < used; i++, entry += type->Size)
        {
            // The value of a struct in a box, with objects that are told apart by which they are, or may be.
            var key = *(ObjectHeader**)(entry + 8);
            if (key == null || key->Type >= 0)
            {
                continue;
            }

            TypeDescriptor* held = graph.Objects[~key->Type].Type;
            if (held->RefCount > 0 && SaysItsHash(s, held) && s->Host.Instance.NamesOf(held->Id).Simple.EndsWith(".<box>", StringComparison.Ordinal))
            {
                for (int r = 0; r < held->RefCount; r++)
                {
                    var inside = *(ObjectHeader**)((byte*)(key + 1) + held->Refs[r]);
                    if (inside != null && !(inside->Type >= 0 && NeverChanges(inside->Type)))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    /// <summary>Whether the class of a key has its own hash, which comes from what the object holds.</summary>
    private static bool SaysItsHash(ExecState* s, TypeDescriptor* type)
    {
        for (int i = 0; i < type->InterfaceCount; i++)
        {
            if (s->Host.Instance.NamesOf(type->Interfaces[i].Interface->Id).Simple == EqualityInterface)
            {
                return true;
            }
        }

        return false;
    }

    private static void RestoreMaps(ExecState* s, in FrozenGraph graph)
    {
        for (int i = 0; i < graph.Count; i++)
        {
            TypeDescriptor* type = graph.Objects[i].Type;
            if (type->MapShape != MapShape.Map || type->KeepsHashes
                || OpenMap(s, (ulong)graph.Objects[i].Copy, out MapParts map) != Status.Ok || map.Keys != MapShape.KeyRef || map.Buckets == null)
            {
                continue;
            }

            bool isChanged = false;
            TypeDescriptor* last = null;
            bool lastSays = false;
            for (int e = 0; e < map.Used; e++)
            {
                byte* entry = map.At(e);
                var key = *(ObjectHeader**)(entry + 8);
                if (*(int*)entry == Removed || key == null || NeverChanges(key->Type))
                {
                    continue;
                }

                TypeDescriptor* of = s->Types[key->Type];
                if (of != last)
                {
                    last = of;
                    lastSays = SaysItsHash(s, of);
                }

                if (!lastSays)
                {
                    *(int*)(entry + 4) = Mix((ulong)key);
                    isChanged = true;
                }
            }

            if (isChanged)
            {
                LinkEntries(s, map);
            }
        }
    }

    /// <summary>Puts every entry in the chain of its hash.</summary>
    private static void LinkEntries(ExecState* s, in MapParts map)
    {
        new Span<int>(map.Buckets, map.Mask + 1).Clear();
        Charge(s, ((long)map.Mask << 2) + (map.Used * 16L));
        for (int i = 0; i < map.Used; i++)
        {
            byte* entry = map.At(i);
            if (*(int*)entry != Removed)
            {
                ref int bucket = ref map.Buckets[*(int*)(entry + 4) & map.Mask];
                *(int*)entry = bucket;
                bucket = i + 1;
            }
        }
    }
}
