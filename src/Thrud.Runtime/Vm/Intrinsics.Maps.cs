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
// key, and every NaN another; strings compare by their bytes; other references by identity. The work of a
// call is taken from the instruction budget, chains included, so keys chosen to collide only make a script
// slower to itself.
public static unsafe partial class Intrinsics
{
    private const int Removed = -1;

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
        public FieldKind KeyKind;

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
        map = default;
        if (reference == 0)
        {
            return Status.NullReference;
        }

        var o = (ObjectHeader*)reference;
        TypeDescriptor* type = s->Types[o->Type];
        if (type->Kind != TypeKind.Class || type->FieldCount != 5 || !IsField(type, 0, 0, FieldKind.Ref) || !IsField(type, 1, 8, FieldKind.Ref)
            || !IsField(type, 2, 16, FieldKind.I32) || !IsField(type, 3, 20, FieldKind.I32) || !IsField(type, 4, 24, FieldKind.I32))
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
        TypeDescriptor* entry = map.Array->Element;
        if (map.Array->Kind != TypeKind.Array || entry == null || entry->Kind != TypeKind.Struct || entry->FieldCount < 3
            || !IsField(entry, 0, 0, FieldKind.I32) || !IsField(entry, 1, 4, FieldKind.I32) || entry->Fields[2].Offset != 8
            || !IsKeyKind(entry->Fields[2].Kind))
        {
            return Status.InvalidCast;
        }

        map.KeyKind = entry->Fields[2].Kind;
        map.Count = *(int*)(map.Data + 16);
        map.Used = *(int*)(map.Data + 20);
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

    private static bool IsField(TypeDescriptor* type, int index, int offset, FieldKind kind) =>
        type->Fields[index].Offset == offset && type->Fields[index].Kind == kind;

    private static bool IsKeyKind(FieldKind kind) => kind is >= FieldKind.Bool and <= FieldKind.Handle or FieldKind.Ref;

    /// <summary>The key of a call, from its register: only the bytes of its kind count.</summary>
    private static MapKey KeyOf(ExecState* s, in MapParts map, ulong bits)
    {
        var key = default(MapKey);
        switch (FieldKinds.SizeOf(map.KeyKind))
        {
            case 1:
                bits = (byte)bits;
                break;
            case 2:
                bits = (ushort)bits;
                break;
            case 4:
                bits = (uint)bits;
                break;
        }

        if (map.KeyKind == FieldKind.F32)
        {
            float value = BitConverter.UInt32BitsToSingle((uint)bits);
            bits = value == 0 ? 0 : float.IsNaN(value) ? 0x7FC0_0000u : bits;
        }
        else if (map.KeyKind == FieldKind.F64)
        {
            double value = BitConverter.UInt64BitsToDouble(bits);
            bits = value == 0 ? 0 : double.IsNaN(value) ? 0x7FF8_0000_0000_0000ul : bits;
        }
        else if (map.KeyKind == FieldKind.Ref && bits != 0 && ((ObjectHeader*)bits)->Type is (int)StandardType.String or (int)StandardType.AsciiString)
        {
            ReadOnlySpan<byte> bytes = Strings.Bytes(bits);
            Charge(s, bytes.Length);
            key.IsString = true;
            key.Hash = (int)Strings.Hash(bytes);
            key.Bits = bits;
            return key;
        }

        key.Bits = bits;
        key.Hash = Mix(bits);
        return key;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Mix(ulong bits)
    {
        bits ^= bits >> 33;
        bits *= 0xFF51_AFD7_ED55_8CCDul;
        bits ^= bits >> 33;
        return (int)bits;
    }

    private static ulong ReadKey(byte* place, FieldKind kind) => FieldKinds.SizeOf(kind) switch
    {
        1 => *place,
        2 => *(ushort*)place,
        4 => *(uint*)place,
        _ => *(ulong*)place,
    };

    private static void WriteKey(byte* place, FieldKind kind, ulong bits)
    {
        switch (FieldKinds.SizeOf(kind))
        {
            case 1:
                *place = (byte)bits;
                break;
            case 2:
                *(ushort*)place = (ushort)bits;
                break;
            case 4:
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

    private static bool SameKey(ExecState* s, in MapParts map, byte* place, in MapKey key)
    {
        ulong stored = ReadKey(place, map.KeyKind);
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
        ref int bucket = ref map.Buckets[key.Hash & map.Mask];
        *(int*)entry = bucket;
        *(int*)(entry + 4) = key.Hash;
        WriteKey(entry + 8, map.KeyKind, key.Bits);
        if (map.KeyKind == FieldKind.Ref)
        {
            Heap.Retain(key.Bits);
        }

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
        key = status == Status.Ok ? KeyOf(s, map, w[1]) : default;
        return status;
    }

    /// <summary><c>containsKey</c>, <c>get</c> and <c>remove</c> of a map: the index of the key's entry, or -1.</summary>
    private static Status MapFind(ExecState* s, ulong* w)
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

        if (index < 0 && (status = Add(s, ref map, key, out index)) != Status.Ok)
        {
            return status;
        }

        return Return(w, index);
    }

    /// <summary><c>add</c>: the index of a new entry for the key, or -1 when the map already has it.</summary>
    private static Status MapAdd(ExecState* s, ulong* w)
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
