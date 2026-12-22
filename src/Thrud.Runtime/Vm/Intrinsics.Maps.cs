using System.Numerics;
using System.Runtime.CompilerServices;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

// Maps and sets. The compiler makes Map<K, V> and Set<T> classes with five fields: the array of entries at
// offset 0, the array of buckets at 8, how many entries are alive (an i32 at 16), how many places of the array
// are used, removed ones included (an i32 at 20), and a version that changes each time a key is added or
// removed (an i32 at 24), which a for over the map checks. An entry is a struct: the next entry of its bucket
// plus one, 0 at the end and -1 once removed (an i32 at 0), the hash of its key (an i32 at 4), the key at 8,
// and in a map the value after it. Entries are added at the end of the array, so they keep the order in which
// keys were added; removing one leaves a hole of zeros that growing the array closes. Buckets hold the first
// entry of each chain plus one. Every function checks that shape and the indexes it follows, so a module that
// writes the fields itself can make a map wrong but never reach memory outside its arrays.
//
// Keys are numbers, bool, char, enums and references. Numbers compare by their bits, with 0.0 and -0.0 one
// key, and every NaN another; strings compare by their bytes; other references by identity. For any other key
// the script has the hash and the comparison, and uses first, next and append. The work of a
// call is taken from the instruction budget, chains included, so keys chosen to collide only make a script
// slower to itself.
public static unsafe partial class Intrinsics
{
    private const int Removed = -1;

    /// <summary>What <see cref="FindCommon"/> gives when the general code has to do it.</summary>
    private const int NotCommon = -2;

    /// <summary>The parts of a map or a set, once checked.</summary>
    private struct MapParts
    {
        public byte* Data;
        public ObjectHeader* Entries;
        public TypeDescriptor* Array;
        public int* Buckets;
        public int Mask;
        public int Count;
        public int Used;
        public MapShape Keys;

        public readonly int Capacity => Entries->Length;

        public readonly byte* At(int index) => (byte*)(Entries + 1) + ((long)index * Array->Size);

        public readonly bool HasReferences => Array->RefCount + Array->WeakCount > 0;
    }

    /// <summary>A key as the table compares it: its bits, its hash, and whether it is a string.</summary>
    private struct MapKey
    {
        public ulong Bits;
        public int Hash;
        public bool IsString;
    }

    private static Status OpenMap(ExecState* s, ulong reference, out MapParts map)
    {
        Unsafe.SkipInit(out map);
        if (reference == 0)
        {
            return Status.NullReference;
        }

        var o = (ObjectHeader*)reference;
        if (s->Types[o->Type]->MapShape != MapShape.Map)
        {
            return Status.InvalidCast;
        }

        map.Data = (byte*)(o + 1);
        map.Entries = *(ObjectHeader**)map.Data;
        if (map.Entries == null)
        {
            return Status.NullReference;
        }

        map.Array = s->Types[map.Entries->Type];
        map.Keys = map.Array->MapShape;
        if (map.Keys < MapShape.Key1)
        {
            return Status.InvalidCast;
        }

        map.Count = *(int*)(map.Data + 16);
        map.Used = *(int*)(map.Data + 20);
        map.Buckets = null;
        map.Mask = 0;
        var buckets = *(ObjectHeader**)(map.Data + 8);
        if (buckets != null)
        {
            if (buckets->Type != (int)StandardType.TraceArray || !BitOperations.IsPow2(buckets->Length))
            {
                return Status.InvalidCast;
            }

            map.Buckets = (int*)(buckets + 1);
            map.Mask = buckets->Length - 1;
        }

        return (uint)map.Used > (uint)map.Capacity || (uint)map.Count > (uint)map.Used || (buckets == null && map.Used != 0)
            ? Status.IndexOutOfRange
            : Status.Ok;
    }

    /// <summary>For the descriptor of a type, once it has its fields: whether it is a class with those of a map.</summary>
    internal static MapShape ShapeOfClass(TypeDescriptor* type) =>
        type->Kind == TypeKind.Class && type->FieldCount == 5 && IsField(type, 0, 0, FieldKind.Ref) && IsField(type, 1, 8, FieldKind.Ref)
            && IsField(type, 2, 16, FieldKind.I32) && IsField(type, 3, 20, FieldKind.I32) && IsField(type, 4, 24, FieldKind.I32)
            ? MapShape.Map
            : MapShape.None;

    /// <summary>For the descriptor of an array: what keys it has, if its elements are the entries of a map.</summary>
    internal static MapShape ShapeOfEntries(TypeDescriptor* entry)
    {
        if (entry->Kind != TypeKind.Struct || entry->FieldCount < 2 || !IsField(entry, 0, 0, FieldKind.I32)
            || !IsField(entry, 1, 4, FieldKind.I32) || (entry->FieldCount > 2 && entry->Fields[2].Offset != 8))
        {
            return MapShape.None;
        }

        if (entry->FieldCount == 2)
        {
            // A set of a type without fields: there is no key to read.
            return MapShape.KeyOther;
        }

        FieldKind key = entry->Fields[2].Kind;
        return key switch
        {
            FieldKind.F32 => MapShape.KeyF32,
            FieldKind.F64 => MapShape.KeyF64,
            FieldKind.Ref => MapShape.KeyRef,
            < FieldKind.Bool or > FieldKind.Handle => MapShape.KeyOther,
            _ => FieldKinds.SizeOf(key) switch
            {
                1 => MapShape.Key1,
                2 => MapShape.Key2,
                4 => MapShape.Key4,
                _ => MapShape.Key8,
            },
        };
    }

    private static bool IsField(TypeDescriptor* type, int index, int offset, FieldKind kind) =>
        type->Fields[index].Offset == offset && type->Fields[index].Kind == kind;

    /// <summary>The key of a call, from its register: only the bytes of its kind count.</summary>
    private static MapKey KeyOf(ExecState* s, in MapParts map, ulong bits)
    {
        if (map.Keys == MapShape.KeyRef)
        {
            return ReferenceKeyOf(s, bits);
        }

        if (map.Keys == MapShape.Key4)
        {
            bits = (uint)bits;
        }
        else if (map.Keys != MapShape.Key8)
        {
            bits = SmallOrFloatKey(map.Keys, bits);
        }

        return new MapKey { Bits = bits, Hash = Mix(bits) };
    }

    private static ulong SmallOrFloatKey(MapShape keys, ulong bits)
    {
        switch (keys)
        {
            case MapShape.Key1:
                return (byte)bits;
            case MapShape.Key2:
                return (ushort)bits;
            case MapShape.KeyF32:
                float single = BitConverter.UInt32BitsToSingle((uint)bits);
                return single == 0 ? 0 : float.IsNaN(single) ? 0x7FC0_0000u : (uint)bits;
            default:
                double value = BitConverter.UInt64BitsToDouble(bits);
                return value == 0 ? 0 : double.IsNaN(value) ? 0x7FF8_0000_0000_0000ul : bits;
        }
    }

    private static MapKey ReferenceKeyOf(ExecState* s, ulong bits)
    {
        if (bits == 0 || ((ObjectHeader*)bits)->Type is not ((int)StandardType.String or (int)StandardType.AsciiString))
        {
            return new MapKey { Bits = bits, Hash = Mix(bits) };
        }

        ReadOnlySpan<byte> bytes = Strings.Bytes(bits);
        Charge(s, bytes.Length);
        return new MapKey { Bits = bits, Hash = (int)Strings.Hash(bytes), IsString = true };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Mix(ulong bits)
    {
        bits ^= bits >> 33;
        bits *= 0xFF51_AFD7_ED55_8CCDul;
        bits ^= bits >> 33;
        return (int)bits;
    }

    private static ulong ReadKey(byte* place, MapShape keys) => keys switch
    {
        MapShape.Key1 => *place,
        MapShape.Key2 => *(ushort*)place,
        MapShape.Key4 or MapShape.KeyF32 => *(uint*)place,
        _ => *(ulong*)place,
    };

    private static void WriteKey(byte* place, MapShape keys, ulong bits)
    {
        switch (keys)
        {
            case MapShape.Key1:
                *place = (byte)bits;
                break;
            case MapShape.Key2:
                *(ushort*)place = (ushort)bits;
                break;
            case MapShape.Key4 or MapShape.KeyF32:
                *(uint*)place = (uint)bits;
                break;
            default:
                *(ulong*)place = bits;
                break;
        }
    }

    /// <summary>The index of the entry with the key, -1 without one, or -2 if a chain is wrong.</summary>
    private static int Find(ExecState* s, in MapParts map, in MapKey key)
    {
        if (map.Buckets == null)
        {
            return -1;
        }

        int index = map.Buckets[key.Hash & map.Mask] - 1;
        int steps = 0;
        while (index >= 0)
        {
            if ((uint)index >= (uint)map.Used || ++steps > map.Used)
            {
                Charge(s, (long)steps << 4);
                return -2;
            }

            byte* entry = map.At(index);
            if (*(int*)(entry + 4) == key.Hash && SameKey(s, map, entry + 8, key))
            {
                Charge(s, (long)steps << 4);
                return index;
            }

            index = *(int*)entry - 1;
        }

        Charge(s, (long)steps << 4);
        return -1;
    }

    /// <summary>
    /// <see cref="Find"/> for the common case: a right map that has entries, with integer keys of 4 or 8 bytes or with
    /// strings. It works in locals, which the JIT keeps in registers, and that makes it several times faster.
    /// </summary>
    /// <returns>The index, -1 without one, or <see cref="NotCommon"/>, without having charged anything.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FindCommon(ExecState* s, ulong reference, ulong key)
    {
        if (reference == 0 || s->Types[((ObjectHeader*)reference)->Type]->MapShape != MapShape.Map)
        {
            return NotCommon;
        }

        byte* data = (byte*)reference + sizeof(ObjectHeader);
        var entries = *(ObjectHeader**)data;
        var buckets = *(ObjectHeader**)(data + 8);
        int used = *(int*)(data + 20);
        if (entries == null || buckets == null || buckets->Type != (int)StandardType.TraceArray
            || !BitOperations.IsPow2(buckets->Length) || (uint)used > (uint)entries->Length || *(uint*)(data + 16) > (uint)used)
        {
            return NotCommon;
        }

        TypeDescriptor* array = s->Types[entries->Type];
        byte* first = (byte*)(entries + 1);
        int* table = (int*)(buckets + 1);
        int mask = buckets->Length - 1;
        return array->MapShape switch
        {
            MapShape.Key4 => FindNumber(s, first, array->Size, used, table[Mix((uint)key) & mask], (uint)key),
            MapShape.Key8 => FindNumber(s, first, array->Size, used, table[Mix(key) & mask], key),
            MapShape.KeyRef when key != 0 => FindString(s, first, array->Size, used, table, mask, key),
            _ => NotCommon,
        };
    }

    /// <param name="next">The first entry of the chain, plus one.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FindNumber<T>(ExecState* s, byte* entries, long size, int used, int next, T key)
        where T : unmanaged, IEqualityOperators<T, T, bool>
    {
        int steps = 0;
        while (next > 0)
        {
            if (next > used || steps == used)
            {
                return NotCommon;
            }

            // The key says it all, so there is no need to compare the hash.
            steps++;
            byte* entry = entries + ((next - 1) * size);
            if (*(T*)(entry + 8) == key)
            {
                s->Budget -= steps;
                return next - 1;
            }

            next = *(int*)entry;
        }

        s->Budget -= steps;
        return -1;
    }

    private static int FindString(ExecState* s, byte* entries, long size, int used, int* table, int mask, ulong key)
    {
        var text = (ObjectHeader*)key;
        if (text->Type is not ((int)StandardType.String or (int)StandardType.AsciiString))
        {
            return NotCommon;
        }

        int length = text->Length;
        int hash = (int)Strings.Hash(Strings.Bytes(key));
        long work = length >> 4;
        int next = table[hash & mask];
        for (int steps = 0; next > 0; steps++)
        {
            if (next > used || steps == used)
            {
                return NotCommon;
            }

            work++;
            byte* entry = entries + ((next - 1) * size);
            if (*(int*)(entry + 4) == hash)
            {
                ulong stored = *(ulong*)(entry + 8);
                if (stored == key)
                {
                    s->Budget -= work;
                    return next - 1;
                }

                if (stored != 0)
                {
                    ReadOnlySpan<byte> bytes = Strings.Bytes(stored);
                    work += bytes.Length >> 4;
                    if (bytes.SequenceEqual(Strings.Bytes(key)))
                    {
                        s->Budget -= work;
                        return next - 1;
                    }
                }
            }

            next = *(int*)entry;
        }

        s->Budget -= work;
        return -1;
    }

    private static bool SameKey(ExecState* s, in MapParts map, byte* place, in MapKey key)
    {
        ulong stored = ReadKey(place, map.Keys);
        if (stored == key.Bits)
        {
            return true;
        }

        if (!key.IsString || stored == 0)
        {
            return false;
        }

        ReadOnlySpan<byte> left = Strings.Bytes(stored);
        Charge(s, left.Length);
        return left.SequenceEqual(Strings.Bytes(key.Bits));
    }

    /// <summary>Adds an entry for a key that the map does not have, with a zero value, and gives its index.</summary>
    private static Status Add(ExecState* s, ref MapParts map, in MapKey key, out int index)
    {
        Status status = Append(s, ref map, key.Hash, out index);
        if (status == Status.Ok)
        {
            WriteKey(map.At(index) + 8, map.Keys, key.Bits);
            if (map.Keys == MapShape.KeyRef)
            {
                Heap.Retain(key.Bits);
            }
        }

        return status;
    }

    /// <summary>An entry with this hash at the end of the array, with its key and value zero.</summary>
    private static Status Append(ExecState* s, ref MapParts map, int hash, out int index)
    {
        index = -1;
        if (map.Buckets == null || map.Used == map.Capacity)
        {
            int capacity = map.Capacity;
            long wanted = map.Count + 1 > capacity * 3L / 4 ? Math.Max(4L, 2L * capacity) : capacity;
            Status status = wanted > int.MaxValue / 2 ? Status.OutOfMemory : Rebuild(s, ref map, (int)Math.Max(wanted, map.Count + 1L));
            if (status != Status.Ok)
            {
                return status;
            }
        }

        index = map.Used;
        byte* entry = map.At(index);
        ref int bucket = ref map.Buckets[hash & map.Mask];
        *(int*)entry = bucket;
        *(int*)(entry + 4) = hash;
        bucket = index + 1;
        SetSizes(ref map, map.Count + 1, map.Used + 1);
        return Status.Ok;
    }

    /// <summary>The counts of the map, written back, and a new version, since a key came or went.</summary>
    private static void SetSizes(ref MapParts map, int count, int used)
    {
        map.Count = count;
        map.Used = used;
        *(int*)(map.Data + 16) = count;
        *(int*)(map.Data + 20) = used;
        *(int*)(map.Data + 24) = unchecked(*(int*)(map.Data + 24) + 1);
    }

    /// <summary>
    /// Room for <paramref name="capacity"/> entries: the live ones move to a new array, in order, when the size
    /// changes or there are holes, and the buckets are made again.
    /// </summary>
    private static Status Rebuild(ExecState* s, ref MapParts map, int capacity)
    {
        long size = map.Array->Size;
        if (capacity != map.Capacity || map.Used != map.Count)
        {
            ObjectHeader* fresh = Heap.NewArray(s, map.Array, capacity);
            if (fresh == null)
            {
                return Status.OutOfMemory;
            }

            byte* to = (byte*)(fresh + 1);
            int live = 0;
            for (int i = 0; i < map.Used; i++)
            {
                byte* entry = map.At(i);
                if (*(int*)entry != Removed)
                {
                    Buffer.MemoryCopy(entry, to + (live * size), size, size);
                    live++;
                }
            }

            long bytes = map.Used * size;
            Charge(s, bytes);
            if (map.HasReferences)
            {
                // The references moved: the old array, released now, must not count them.
                new Span<byte>(map.Entries + 1, (int)bytes).Clear();
            }

            ObjectHeader* old = map.Entries;
            *(ObjectHeader**)map.Data = fresh;
            map.Entries = fresh;
            Heap.Release(s, (ulong)old);
            map.Used = live;
            *(int*)(map.Data + 20) = live;
        }

        int length = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(capacity, 1));
        var buckets = *(ObjectHeader**)(map.Data + 8);
        if (buckets == null || buckets->Length != length)
        {
            ObjectHeader* made = Heap.NewArray(s, s->Types[(int)StandardType.TraceArray], length);
            if (made == null)
            {
                return Status.OutOfMemory;
            }

            *(ObjectHeader**)(map.Data + 8) = made;
            Heap.Release(s, (ulong)buckets);
            buckets = made;
        }
        else
        {
            new Span<int>(buckets + 1, length).Clear();
        }

        map.Buckets = (int*)(buckets + 1);
        map.Mask = length - 1;
        Charge(s, (long)length << 2);
        for (int i = 0; i < map.Used; i++)
        {
            byte* entry = map.At(i);
            ref int bucket = ref map.Buckets[*(int*)(entry + 4) & map.Mask];
            *(int*)entry = bucket;
            bucket = i + 1;
        }

        return Status.Ok;
    }

    /// <summary>Takes an entry out of its chain, releases its key and value, and leaves zeros and the mark of a removed one.</summary>
    private static Status RemoveEntry(ExecState* s, ref MapParts map, int index)
    {
        byte* entry = map.At(index);
        int* link = &map.Buckets[*(int*)(entry + 4) & map.Mask];
        int steps = 0;
        while (*link != index + 1)
        {
            if ((uint)(*link - 1) >= (uint)map.Used || ++steps > map.Used)
            {
                return Status.IndexOutOfRange;
            }

            link = (int*)map.At(*link - 1);
        }

        Charge(s, (long)steps << 4);
        *link = *(int*)entry;
        if (map.HasReferences)
        {
            CountElement(s, map.Array, entry, retain: false);
        }

        long size = map.Array->Size;
        if (map.Count == 1)
        {
            // The last one: every place used is a hole, so the map starts again from the first.
            new Span<byte>(map.Entries + 1, (int)(map.Used * size)).Clear();
            Charge(s, map.Used * size);
            SetSizes(ref map, 0, 0);
            return Status.Ok;
        }

        new Span<byte>(entry, (int)size).Clear();
        *(int*)entry = Removed;
        SetSizes(ref map, map.Count - 1, map.Used);
        return Status.Ok;
    }

    /// <summary>The key of a call, with the map: Ok, or why there is none.</summary>
    private static Status OpenWithKey(ExecState* s, ulong* w, out MapParts map, out MapKey key)
    {
        Status status = OpenMap(s, w[0], out map);
        if (status == Status.Ok && map.Keys == MapShape.KeyOther)
        {
            status = Status.InvalidCast;
        }

        key = status == Status.Ok ? KeyOf(s, map, w[1]) : default;
        return status;
    }

    /// <summary><c>containsKey</c>, <c>get</c> and <c>remove</c> of a map: the index of the key's entry, or -1.</summary>
    private static Status MapFind(ExecState* s, ulong* w)
    {
        int index = FindCommon(s, w[0], w[1]);
        return index != NotCommon ? Return(w, index) : MapFindAny(s, w);
    }

    private static Status MapFindAny(ExecState* s, ulong* w)
    {
        Status status = OpenWithKey(s, w, out MapParts map, out MapKey key);
        if (status != Status.Ok)
        {
            return status;
        }

        int index = Find(s, map, key);
        return index == -2 ? Status.IndexOutOfRange : Return(w, index);
    }

    /// <summary><c>map[k]</c>: the index of the key's entry, or <c>KeyNotFoundException</c>.</summary>
    private static Status MapAt(ExecState* s, ulong* w)
    {
        int index = FindCommon(s, w[0], w[1]);
        return index >= 0 ? Return(w, index) : index == -1 ? Status.KeyNotFound : MapAtAny(s, w);
    }

    private static Status MapAtAny(ExecState* s, ulong* w)
    {
        Status status = OpenWithKey(s, w, out MapParts map, out MapKey key);
        if (status != Status.Ok)
        {
            return status;
        }

        int index = Find(s, map, key);
        return index switch
        {
            -2 => Status.IndexOutOfRange,
            -1 => Status.KeyNotFound,
            _ => Return(w, index),
        };
    }

    /// <summary><c>map[k] = v</c> before the store of v: the index of the key's entry, added with a zero value if it is new.</summary>
    private static Status MapInsert(ExecState* s, ulong* w)
    {
        int index = FindCommon(s, w[0], w[1]);
        return index >= 0 ? Return(w, index) : MapInsertAny(s, w, isNew: index == -1);
    }

    /// <param name="isNew">Whether it is already known that the map does not have the key.</param>
    private static Status MapInsertAny(ExecState* s, ulong* w, bool isNew)
    {
        Status status = OpenWithKey(s, w, out MapParts map, out MapKey key);
        if (status != Status.Ok)
        {
            return status;
        }

        int index = isNew ? -1 : Find(s, map, key);
        if (index == -2)
        {
            return Status.IndexOutOfRange;
        }

        if (index < 0 && (status = Add(s, ref map, key, out index)) != Status.Ok)
        {
            return status;
        }

        return Return(w, index);
    }

    /// <summary><c>add</c>: the index of a new entry for the key, or -1 when the map already has it.</summary>
    private static Status MapAdd(ExecState* s, ulong* w)
    {
        int index = FindCommon(s, w[0], w[1]);
        return index >= 0 ? Return(w, -1) : MapAddAny(s, w, isNew: index == -1);
    }

    /// <param name="isNew">Whether it is already known that the map does not have the key.</param>
    private static Status MapAddAny(ExecState* s, ulong* w, bool isNew)
    {
        Status status = OpenWithKey(s, w, out MapParts map, out MapKey key);
        if (status != Status.Ok)
        {
            return status;
        }

        int index = isNew ? -1 : Find(s, map, key);
        if (index == -2)
        {
            return Status.IndexOutOfRange;
        }

        if (index >= 0)
        {
            return Return(w, -1);
        }

        status = Add(s, ref map, key, out index);
        return status != Status.Ok ? status : Return(w, index);
    }

    /// <summary><c>remove</c> of a set, and of a map whose value is not used: whether the key was there.</summary>
    private static Status MapRemove(ExecState* s, ulong* w)
    {
        Status status = OpenWithKey(s, w, out MapParts map, out MapKey key);
        if (status != Status.Ok)
        {
            return status;
        }

        int index = Find(s, map, key);
        if (index == -2)
        {
            return Status.IndexOutOfRange;
        }

        if (index < 0)
        {
            return Return(w, false);
        }

        status = RemoveEntry(s, ref map, index);
        return status != Status.Ok ? status : Return(w, true);
    }

    /// <summary><c>remove</c> of a map once its value is copied out: the entry at an index that <c>map.find</c> gave.</summary>
    private static Status MapRemoveAt(ExecState* s, ulong* w)
    {
        Status status = OpenMap(s, w[0], out MapParts map);
        int index = (int)w[1];
        if (status != Status.Ok)
        {
            return status;
        }

        return (uint)index >= (uint)map.Used || *(int*)map.At(index) == Removed ? Status.IndexOutOfRange : RemoveEntry(s, ref map, index);
    }

    // Keys that the script compares: structs, tuples, and objects whose class says when two are equal. The script
    // computes the hash and walks the entries that have it, and what is kept in the map stays native.

    /// <summary>The first entry with this hash, or -1.</summary>
    private static Status MapFirst(ExecState* s, ulong* w)
    {
        Status status = OpenMap(s, w[0], out MapParts map);
        int hash = (int)w[1];
        return status != Status.Ok ? status
            : map.Buckets == null ? Return(w, -1)
            : WithHash(s, w, map, map.Buckets[hash & map.Mask], hash);
    }

    /// <summary>The next entry after this one with its same hash, or -1.</summary>
    private static Status MapNext(ExecState* s, ulong* w)
    {
        Status status = OpenMap(s, w[0], out MapParts map);
        int index = (int)w[1];
        if (status != Status.Ok)
        {
            return status;
        }

        if ((uint)index >= (uint)map.Used)
        {
            // The comparison of the keys changed the map.
            return Status.InvalidOperation;
        }

        byte* entry = map.At(index);
        return WithHash(s, w, map, *(int*)entry, *(int*)(entry + 4));
    }

    /// <param name="next">The entry to start from, plus one.</param>
    private static Status WithHash(ExecState* s, ulong* w, in MapParts map, int next, int hash)
    {
        int steps = 0;
        while (next > 0)
        {
            if (next > map.Used || ++steps > map.Used)
            {
                Charge(s, (long)steps << 4);
                return Status.IndexOutOfRange;
            }

            byte* entry = map.At(next - 1);
            if (*(int*)(entry + 4) == hash)
            {
                break;
            }

            next = *(int*)entry;
        }

        Charge(s, (long)steps << 4);
        return Return(w, next > 0 ? next - 1 : -1);
    }

    /// <summary>A new entry with this hash, whose key and value the script then stores: its index.</summary>
    private static Status MapAppend(ExecState* s, ulong* w)
    {
        Status status = OpenMap(s, w[0], out MapParts map);
        if (status != Status.Ok || (status = Append(s, ref map, (int)w[1], out int index)) != Status.Ok)
        {
            return status;
        }

        return Return(w, index);
    }

    /// <summary><c>clear</c>: releases every entry and keeps the arrays.</summary>
    private static Status MapClear(ExecState* s, ulong* w)
    {
        Status status = OpenMap(s, w[0], out MapParts map);
        if (status != Status.Ok)
        {
            return status;
        }

        if (map.HasReferences)
        {
            for (int i = 0; i < map.Used; i++)
            {
                byte* entry = map.At(i);
                if (*(int*)entry != Removed)
                {
                    CountElement(s, map.Array, entry, retain: false);
                }
            }
        }

        long bytes = map.Used * (long)map.Array->Size;
        Charge(s, bytes);
        new Span<byte>(map.Entries + 1, (int)bytes).Clear();
        if (map.Buckets != null)
        {
            new Span<int>(map.Buckets, map.Mask + 1).Clear();
        }

        SetSizes(ref map, 0, 0);
        return Status.Ok;
    }

    /// <summary>Room for at least as many entries as asked, so that adding them does not move the others.</summary>
    private static Status MapReserve(ExecState* s, ulong* w)
    {
        Status status = OpenMap(s, w[0], out MapParts map);
        int wanted = (int)w[1];
        if (status != Status.Ok || wanted <= map.Capacity && map.Buckets != null)
        {
            return status;
        }

        return wanted > int.MaxValue / 2 ? Status.OutOfMemory : Rebuild(s, ref map, Math.Max(wanted, map.Capacity));
    }
}
