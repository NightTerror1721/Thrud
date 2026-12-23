using System.Runtime.InteropServices;
using System.Text;
using Thrud.Runtime.Bytecode;

namespace Thrud.Runtime;

/// <summary>Data of a <c>Type</c> object. The layouts here are those of <see cref="StandardTypes"/>.</summary>
[StructLayout(LayoutKind.Explicit)]
internal struct TypeObjectData
{
    [FieldOffset(0)] public ulong Name;
    [FieldOffset(8)] public ulong FullName;
    [FieldOffset(16)] public ulong Module;
    [FieldOffset(24)] public ulong Parent;
    [FieldOffset(32)] public int Id;
}

/// <summary>Data of a <c>FieldInfo</c> or a <c>PropertyInfo</c>.</summary>
[StructLayout(LayoutKind.Explicit)]
internal struct FieldObjectData
{
    [FieldOffset(0)] public ulong Name;
    [FieldOffset(8)] public ulong Type;
    [FieldOffset(16)] public ulong Owner;
    [FieldOffset(24)] public int Id;
    [FieldOffset(28)] public byte IsReadonly;
    [FieldOffset(29)] public byte IsStatic;
}

/// <summary>Data of a <c>MethodInfo</c>.</summary>
[StructLayout(LayoutKind.Explicit)]
internal struct MethodObjectData
{
    [FieldOffset(0)] public ulong Name;
    [FieldOffset(8)] public ulong ReturnType;
    [FieldOffset(16)] public ulong Owner;
    [FieldOffset(24)] public ulong Parameters;
    [FieldOffset(32)] public int Id;
    [FieldOffset(36)] public byte IsStatic;
}

/// <summary>Data of a <c>ParamInfo</c>.</summary>
[StructLayout(LayoutKind.Explicit)]
internal struct ParamObjectData
{
    [FieldOffset(0)] public ulong Name;
    [FieldOffset(8)] public ulong Type;
    [FieldOffset(16)] public int Id;
}

/// <summary>Data of a <c>CaseInfo</c>.</summary>
[StructLayout(LayoutKind.Explicit)]
internal struct CaseObjectData
{
    [FieldOffset(0)] public ulong Name;
    [FieldOffset(8)] public ulong Owner;
    [FieldOffset(16)] public ulong Fields;
    [FieldOffset(24)] public long Value;
    [FieldOffset(32)] public int Id;
}

/// <summary>What <c>type.members</c> gives; the compiler has the same numbers.</summary>
internal enum ReflectedList
{
    Fields,
    Properties,
    Methods,
    Cases,
    Interfaces,
}

/// <summary>
/// The types of an instance as scripts see them. It is made when the first script asks, from what the modules say of
/// their types, and keeps one object for each type and each member, so that they compare by identity.
/// </summary>
/// <remarks>
/// The data comes from files that may be wrong: names and lists can lie, but what is read of an object is first
/// compared with the layout that the instance knows.
/// </remarks>
internal sealed unsafe class Reflection(Instance instance)
{
    private readonly List<TypeEntry> _types = [];
    private readonly List<MemberEntry> _members = [];
    private readonly Dictionary<string, TypeEntry> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<nint, TypeEntry> _byDescriptor = [];

    /// <summary>The arrays given, by type, kind of list and who asked, a literal that is kept alive.</summary>
    private readonly Dictionary<(int Type, int List, ulong Asker), ulong> _lists = [];

    /// <summary>The modules whose types are here: those of the instance only grow.</summary>
    private readonly HashSet<LinkedModule> _known = [];

    private sealed class TypeEntry(int id, string key)
    {
        public readonly int Id = id;
        public readonly string Key = key;
        public string Name = key;
        public string Module = "";
        public string Package = "";
        public ReflectedMembers? Members;

        /// <summary>The module of <see cref="Members"/>, and the types that its indexes mean.</summary>
        public LinkedModule? Home;
        public TypeEntry[] Types = [];
        public TypeDescriptor* Type;
        public TypeDescriptor* Box;
        public TypeEntry? Parent;
        public TypeEntry? Definition;
        public TypeEntry[] Interfaces = [];

        /// <summary>Whether a module said something of it.</summary>
        public bool IsDescribed;
        public ulong Object;

        /// <summary>One for each member, by list, made when first given.</summary>
        public readonly MemberEntry?[]?[] MemberEntries = new MemberEntry?[]?[4];
    }

    private sealed class MemberEntry(int id, TypeEntry owner, ReflectedList list, int index, ReflectedMember member)
    {
        public readonly int Id = id;
        public readonly TypeEntry Owner = owner;
        public readonly ReflectedList List = list;
        public readonly int Index = index;
        public readonly ReflectedMember Member = member;
        public ulong Object;

        /// <summary>For a part of a method or a case, which one has it; <see cref="Index"/> is then its place there.</summary>
        public MemberEntry? Whole;

        /// <summary>For a field, whether its layout was compared with that of the type.</summary>
        public bool IsChecked;
    }

    private ExecState* State => instance.State;

    /// <summary>The object of a type, by the name that the compiler gives it.</summary>
    public Status Named(string key, ulong* result)
    {
        ReadModules();
        return ObjectOf(EntryOf(key), result);
    }

    /// <summary>The type of an object: of the value in it, for one that holds a value.</summary>
    public Status OfObject(ObjectHeader* o, ulong* result)
    {
        ReadModules();
        return ObjectOf(EntryOf(State->Types[o->Type]), result);
    }

    public Status IsSubtype(ulong type, ulong of, bool* result)
    {
        ReadModules();
        if (EntryOf(type) is not { } from || EntryOf(of) is not { } to)
        {
            return Status.NullReference;
        }

        *result = to.Key == "any" || IsSubtype(from, to);
        return Status.Ok;
    }

    private static bool IsSubtype(TypeEntry from, TypeEntry to)
    {
        for (TypeEntry? type = from; type is not null; type = type.Parent)
        {
            if (type == to || Array.IndexOf(type.Interfaces, to) >= 0)
            {
                return true;
            }
        }

        if (from.Type == null || to.Type == null)
        {
            return false;
        }

        // Conversions by variance, which only the instance knows.
        return to.Type->Kind == TypeKind.Interface
            ? TypeSystem.FindItable(from.Type, to.Type) != null
            : from.Type->Depth >= to.Type->Depth && from.Type->Ancestors[to.Type->Depth] == to.Type;
    }

    /// <summary>
    /// A list of what a type has, as an array that nobody changes: with what it inherits, from the first parent to
    /// the type, and only what the code that asks could use.
    /// </summary>
    /// <param name="asker">A string with the package, the module and the type of the code, with <c>|</c> between them.</param>
    public Status Members(ulong type, int list, ulong asker, ulong* result)
    {
        ReadModules();
        if (EntryOf(type) is not { } entry)
        {
            return Status.NullReference;
        }

        if (_lists.TryGetValue((entry.Id, list, asker), out ulong known))
        {
            Heap.Retain(known);
            *result = known;
            return Status.Ok;
        }

        if (asker == 0 || (uint)list > (uint)ReflectedList.Interfaces)
        {
            return Status.NullReference;
        }

        var objects = new List<ulong>();
        Status status = list == (int)ReflectedList.Interfaces ? ListInterfaces(entry, objects) : ListMembers(entry, (ReflectedList)list, asker, objects);
        if (status != Status.Ok)
        {
            Drop(objects);
        }
        else
        {
            StandardType element = list switch
            {
                (int)ReflectedList.Fields => StandardType.FieldInfo,
                (int)ReflectedList.Properties => StandardType.PropertyInfo,
                (int)ReflectedList.Methods => StandardType.MethodInfo,
                (int)ReflectedList.Cases => StandardType.CaseInfo,
                _ => StandardType.Type,
            };
            status = ArrayOf(element, objects, result);
        }

        if (status == Status.Ok)
        {
            State->Budget -= objects.Count;
            Heap.Retain(*result);
            Heap.Retain(asker);
            _lists.Add((entry.Id, list, asker), *result);
        }

        return status;
    }

    private Status ListInterfaces(TypeEntry entry, List<ulong> objects)
    {
        var all = new List<TypeEntry>();
        for (TypeEntry? type = entry; type is not null; type = type.Parent)
        {
            all.AddRange(type.Interfaces.Where(i => !all.Contains(i)));
        }

        foreach (TypeEntry contract in all)
        {
            ulong o;
            Status status = ObjectOf(contract, &o);
            if (status != Status.Ok)
            {
                return status;
            }

            objects.Add(o);
        }

        return Status.Ok;
    }

    private Status ListMembers(TypeEntry entry, ReflectedList list, ulong askerText, List<ulong> objects)
    {
        string[] asker = Encoding.UTF8.GetString(Strings.Bytes(askerText)).Split('|', 3);
        if (asker.Length < 3)
        {
            return Status.InvalidOperation;
        }

        // Interfaces have those of the ones they extend; a class declares those of its interfaces itself.
        var line = new List<TypeEntry>();
        if (entry.Members is { IsInterface: true })
        {
            line.AddRange(entry.Interfaces);
        }

        for (TypeEntry? type = entry; type is not null; type = type.Parent)
        {
            line.Insert(entry == type ? line.Count : 0, type);
        }

        TypeEntry? around = asker[2].Length == 0 ? null : EntryOf(asker[2]);
        var members = new List<MemberEntry>();
        foreach (TypeEntry type in line)
        {
            if (type.Members is not { } all)
            {
                return instance.Fail(Status.InvalidOperation, $"The module of {type.Key} was compiled without data for reflection.");
            }

            ReflectedMember[] declared = ListOf(all, list);
            for (int i = 0; i < declared.Length; i++)
            {
                if (!IsSeen(declared[i], type, asker, around))
                {
                    continue;
                }

                MemberEntry member = EntryOf(type, list, i);
                int replaced = (declared[i].Flags & ReflectedFlags.Overrides) != 0 ? members.FindIndex(m => IsSame(m, member)) : -1;
                if (replaced >= 0)
                {
                    members[replaced] = member;
                }
                else
                {
                    members.Add(member);
                }
            }
        }

        foreach (MemberEntry member in members)
        {
            ulong o;
            Status status = ObjectOf(member, &o);
            if (status != Status.Ok)
            {
                return status;
            }

            objects.Add(o);
        }

        return Status.Ok;
    }

    private static ReflectedMember[] ListOf(ReflectedMembers members, ReflectedList list) => list switch
    {
        ReflectedList.Fields => members.Fields,
        ReflectedList.Properties => members.Properties,
        ReflectedList.Methods => members.Methods,
        _ => members.Cases,
    };

    /// <summary>Whether two methods have the same name and parameters.</summary>
    private static bool IsSame(MemberEntry a, MemberEntry b)
    {
        ReflectedMember[] left = a.Member.Parts, right = b.Member.Parts;
        if (a.Member.Name != b.Member.Name || left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (TypeOf(a, left[i]) != TypeOf(b, right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static TypeEntry? TypeOf(MemberEntry of, ReflectedMember part) => part.Type < 0 ? null : of.Owner.Types[part.Type];

    /// <summary>Whether the code that asks could name a member.</summary>
    private static bool IsSeen(ReflectedMember member, TypeEntry owner, string[] asker, TypeEntry? around)
    {
        switch (member.Visibility)
        {
            case ReflectedVisibility.Public:
                return true;
            case ReflectedVisibility.Internal:
                return asker[0] == owner.Package;
            case ReflectedVisibility.Module:
                return asker[1] == owner.Module;
            case ReflectedVisibility.Private:
                return around is not null && DefinitionOf(around) == DefinitionOf(owner);
            default:
                for (TypeEntry? type = around; type is not null; type = type.Parent)
                {
                    if (DefinitionOf(type) == DefinitionOf(owner))
                    {
                        return true;
                    }
                }

                return false;
        }

        static TypeEntry DefinitionOf(TypeEntry type) => type.Definition ?? type;
    }

    /// <summary>The value of a field: of an object, or of a type if it is static. Null for one without a value.</summary>
    public Status Read(ulong field, ulong target, ulong* result)
    {
        ExecState* s = State;
        *result = 0;
        if (field == 0)
        {
            return Status.NullReference;
        }

        if (s->Types[((ObjectHeader*)field)->Type]->Id != (int)StandardType.FieldInfo
            || MemberOf(((FieldObjectData*)((ObjectHeader*)field + 1))->Id) is not { List: ReflectedList.Fields } entry)
        {
            return Status.InvalidCast;
        }

        ReflectedMember member = entry.Member;
        byte* data;
        ReadOnlySpan<FieldSlot> slots;
        long offset = member.Value;
        if ((member.Flags & ReflectedFlags.Static) != 0)
        {
            if (entry.Owner.Home is not { } home || member.Value < 0)
            {
                return instance.Fail(Status.InvalidOperation, $"No module uses {entry.Owner.Key}.{member.Name}, so it has no value.");
            }

            GlobalDefinition global = home.Module.Globals[(int)member.Value];
            data = global.IsShared && instance.SharedGlobals.TryGetValue(global.Name, out var shared) ? (byte*)shared.Address : home.Context->Globals + global.Offset;
            offset = 0;
            if (global.Kind == FieldKind.Struct)
            {
                TypeDescriptor* type = home.Context->Types[global.TypeIndex];
                slots = new ReadOnlySpan<FieldSlot>(type->Fields, type->FieldCount);
            }
            else
            {
                slots = new FieldSlot[] { new() { Kind = global.Kind } };
            }
        }
        else
        {
            if (target == 0)
            {
                return Status.NullReference;
            }

            TypeDescriptor* type = s->Types[((ObjectHeader*)target)->Type];
            TypeDescriptor* owner = entry.Owner.Type != null && entry.Owner.Type->Kind == TypeKind.Class ? entry.Owner.Type : entry.Owner.Box;
            if (owner == null || owner->Kind != TypeKind.Class || type->Kind != TypeKind.Class || type->Depth < owner->Depth || type->Ancestors[owner->Depth] != owner)
            {
                return Status.InvalidCast;
            }

            data = (byte*)((ObjectHeader*)target + 1);
            slots = new ReadOnlySpan<FieldSlot>(owner->Fields, owner->FieldCount);
        }

        TypeDescriptor* box = member.Box < 0 || entry.Owner.Home is null ? null : entry.Owner.Home.Context->Types[member.Box];
        if (!entry.IsChecked)
        {
            if (!HasLayout(slots, member, offset, box))
            {
                return instance.Fail(Status.InvalidOperation, $"The value of {entry.Owner.Key}.{member.Name} cannot be read.");
            }

            entry.IsChecked = true;
        }

        data += offset;
        if ((member.Flags & (ReflectedFlags.Reference | ReflectedFlags.Weak)) != 0)
        {
            ulong value = *(ulong*)data;
            if (value != 0 && ((ObjectHeader*)value)->Strong != 0)
            {
                Heap.Retain(value);
                *result = value;
            }

            return Status.Ok;
        }

        if ((member.Flags & ReflectedFlags.Nullable) != 0)
        {
            if (*data == 0)
            {
                return Status.Ok;
            }

            data += member.ValueOffset;
        }
        else if ((member.Flags & ReflectedFlags.NullIsZero) != 0 && *(ulong*)data == 0)
        {
            return Status.Ok;
        }

        ObjectHeader* made = Heap.New(s, box);
        if (made == null)
        {
            return Status.OutOfMemory;
        }

        var target2 = (byte*)(made + 1);
        for (int i = 0; i < box->FieldCount; i++)
        {
            FieldSlot slot = box->Fields[i];
            new ReadOnlySpan<byte>(data + slot.Offset, FieldKinds.SizeOf(slot.Kind)).CopyTo(new Span<byte>(target2 + slot.Offset, sizeof(ulong)));
            if (slot.Kind == FieldKind.Ref)
            {
                Heap.Retain(*(ulong*)(target2 + slot.Offset));
            }
            else if (slot.Kind == FieldKind.Weak)
            {
                Heap.WeakRetain(*(ulong*)(target2 + slot.Offset));
            }
        }

        *result = (ulong)made;
        return Status.Ok;
    }

    /// <summary>Whether what a module says of a field agrees with the values that there are where it says.</summary>
    private static bool HasLayout(ReadOnlySpan<FieldSlot> slots, ReflectedMember member, long offset, TypeDescriptor* box)
    {
        if ((member.Flags & ReflectedFlags.Reference) != 0)
        {
            return Has(slots, offset, FieldKind.Ref);
        }

        if ((member.Flags & ReflectedFlags.Weak) != 0)
        {
            return Has(slots, offset, FieldKind.Weak);
        }

        if (box == null || box->Kind != TypeKind.Class || box->IsAbstract)
        {
            return false;
        }

        if ((member.Flags & ReflectedFlags.Nullable) != 0)
        {
            if (!Has(slots, offset, FieldKind.Bool))
            {
                return false;
            }

            offset += member.ValueOffset;
        }
        else if ((member.Flags & ReflectedFlags.NullIsZero) != 0 && !Has(slots, offset, FieldKind.Function))
        {
            return false;
        }

        for (int i = 0; i < box->FieldCount; i++)
        {
            if (!Has(slots, offset + box->Fields[i].Offset, box->Fields[i].Kind))
            {
                return false;
            }
        }

        return true;

        static bool Has(ReadOnlySpan<FieldSlot> slots, long offset, FieldKind kind)
        {
            foreach (FieldSlot slot in slots)
            {
                if (slot.Offset == offset && slot.Kind == kind)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// The function that makes an attribute of a type or a member, or null.
    /// </summary>
    /// <param name="of">Its class, or a parent of it; 0 to take it by its position.</param>
    /// <param name="index">The position, without <paramref name="of"/>.</param>
    /// <param name="count">How many there are.</param>
    public Status Attribute(ulong target, ulong of, int index, out RuntimeFunction* function, out int count)
    {
        function = null;
        count = 0;
        if (target == 0)
        {
            return Status.NullReference;
        }

        ReadModules();
        TypeEntry entry;
        ReflectedAttribute[] attributes;
        var o = (ObjectHeader*)target;
        if ((StandardType)State->Types[o->Type]->Id == StandardType.Type)
        {
            if (EntryOf(target) is not { } type)
            {
                return Status.InvalidCast;
            }

            entry = type.Definition ?? type;
            if (entry.Members is null)
            {
                return instance.Fail(Status.InvalidOperation, $"The module of {entry.Key} was compiled without data for reflection.");
            }

            attributes = entry.Members.Attributes;
        }
        else
        {
            int id = (StandardType)State->Types[o->Type]->Id switch
            {
                StandardType.FieldInfo or StandardType.PropertyInfo => ((FieldObjectData*)(o + 1))->Id,
                StandardType.MethodInfo => ((MethodObjectData*)(o + 1))->Id,
                StandardType.ParamInfo => ((ParamObjectData*)(o + 1))->Id,
                StandardType.CaseInfo => ((CaseObjectData*)(o + 1))->Id,
                _ => -1,
            };
            if (MemberOf(id) is not { } member)
            {
                return Status.InvalidCast;
            }

            entry = member.Owner;
            attributes = member.Member.Attributes;
            if (entry.Definition is { Members: { } declared } definition)
            {
                // Those of a generic type are of the type as declared, which has the same members in the same order.
                ReflectedMember[] list = ListOf(declared, member.List);
                if (member.Whole is { } whole)
                {
                    list = whole.Index < list.Length ? list[whole.Index].Parts : [];
                }

                if (member.Index < list.Length)
                {
                    entry = definition;
                    attributes = list[member.Index].Attributes;
                }
            }
        }

        count = attributes.Length;
        TypeEntry? wanted = null;
        if (of != 0 && (wanted = EntryOf(of)) is null)
        {
            return Status.InvalidCast;
        }

        for (int i = 0; i < attributes.Length; i++)
        {
            if (wanted is null ? i == index : IsSubtype(entry.Types[attributes[i].Type], wanted))
            {
                function = entry.Home!.Context->Functions[attributes[i].Function];
                break;
            }
        }

        return Status.Ok;
    }

    /// <summary>Takes what the modules loaded since the last time say.</summary>
    private void ReadModules()
    {
        if (_known.Count == instance.ModuleCount)
        {
            return;
        }

        foreach (LinkedModule module in instance.LoadedModules)
        {
            if (_known.Add(module) && DataOf(module) is { } data)
            {
                Read(module, data);
            }
        }

        static ReflectionData? DataOf(LinkedModule module)
        {
            try
            {
                return module.Module.Reflection;
            }
            catch (InvalidModuleException)
            {
                // As if it had none: scripts get the error of a module without data.
                return null;
            }
        }
    }

    private void Read(LinkedModule module, ReflectionData data)
    {
        var entries = new TypeEntry[data.Types.Count];
        for (int i = 0; i < entries.Length; i++)
        {
            entries[i] = EntryOf(data.Types[i].Key);
        }

        for (int i = 0; i < entries.Length; i++)
        {
            ReflectedType type = data.Types[i];
            TypeEntry entry = entries[i];
            bool isOwn = type.Module == module.Module.Name;
            if (!entry.IsDescribed || (isOwn && entry.Home != module && entry.Members is null))
            {
                entry.IsDescribed = true;
                entry.Name = type.Name;
                entry.Module = type.Module;
                entry.Parent = type.Parent < 0 || IsBelow(entries[type.Parent], entry) ? null : entries[type.Parent];
                entry.Interfaces = [.. type.Interfaces.Select(n => entries[n])];
            }

            entry.Definition ??= type.Definition < 0 || type.Definition == i ? null : entries[type.Definition];
            if (entry.Members is null && type.Members is not null)
            {
                entry.Members = type.Members;
                entry.Home = module;
                entry.Types = entries;
                entry.Package = data.Package;
            }

            Bind(ref entry.Type, type.Type, entry);
            Bind(ref entry.Box, type.Box, entry);
        }

        void Bind(ref TypeDescriptor* known, int index, TypeEntry entry)
        {
            if (index >= 0)
            {
                TypeDescriptor* type = module.Context->Types[index];
                known = known == null ? type : known;
                _byDescriptor.TryAdd((nint)type, entry);
            }
        }

        // Also when there are too many to be true, which would make each look at them slow.
        static bool IsBelow(TypeEntry? type, TypeEntry entry)
        {
            for (int count = 0; type is not null; type = type.Parent)
            {
                if (type == entry || ++count > 1000)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private TypeEntry EntryOf(string key)
    {
        if (!_byKey.TryGetValue(key, out TypeEntry? entry))
        {
            entry = new TypeEntry(_types.Count, key);
            _types.Add(entry);
            _byKey.Add(key, entry);
        }

        return entry;
    }

    /// <summary>For a type that no module describes, from what the instance knows of it.</summary>
    private TypeEntry EntryOf(TypeDescriptor* type)
    {
        if (_byDescriptor.TryGetValue((nint)type, out TypeEntry? entry))
        {
            return entry;
        }

        if ((StandardType)type->Id is StandardType.String or StandardType.AsciiString)
        {
            entry = EntryOf("string");
        }
        else if (type->Kind == TypeKind.Array)
        {
            TypeEntry element = EntryOf(type->Element);
            entry = EntryOf(element.Key + "[]");
            if (!entry.IsDescribed)
            {
                entry.Name = element.Name + "[]";
                entry.Members = new ReflectedMembers([], [], [], [], []);
            }
        }
        else
        {
            (string full, string simple) = instance.NamesOf(type->Id);
            int split = full.Length - simple.Length - 1;
            entry = EntryOf(split > 0 && full.EndsWith(simple, StringComparison.Ordinal) ? $"{full[..split]}::{simple}" : full);
            if (!entry.IsDescribed)
            {
                entry.Name = simple;
                entry.Module = split > 0 ? full[..split] : "";
                entry.Parent = type->Depth > 0 ? EntryOf(type->Ancestors[type->Depth - 1]) : null;
            }
        }

        entry.Type = entry.Type == null ? type : entry.Type;
        _byDescriptor.Add((nint)type, entry);
        return entry;
    }

    /// <summary>The type of a <c>Type</c> object; null for null or something else.</summary>
    private TypeEntry? EntryOf(ulong type)
    {
        var o = (ObjectHeader*)type;
        if (o == null || State->Types[o->Type]->Id != (int)StandardType.Type)
        {
            return null;
        }

        int id = ((TypeObjectData*)(o + 1))->Id;
        return (uint)id < (uint)_types.Count ? _types[id] : null;
    }

    private MemberEntry? MemberOf(int id) => (uint)id < (uint)_members.Count ? _members[id] : null;

    private MemberEntry EntryOf(TypeEntry owner, ReflectedList list, int index)
    {
        ReflectedMember[] declared = ListOf(owner.Members!, list);
        return (owner.MemberEntries[(int)list] ??= new MemberEntry?[declared.Length])[index] ??= Add(owner, list, index, declared[index]);
    }

    private MemberEntry Add(TypeEntry owner, ReflectedList list, int index, ReflectedMember member)
    {
        var entry = new MemberEntry(_members.Count, owner, list, index, member);
        _members.Add(entry);
        return entry;
    }

    private MemberEntry AddPart(MemberEntry whole, int index, ReflectedMember part)
    {
        MemberEntry entry = Add(whole.Owner, whole.List, index, part);
        entry.Whole = whole;
        return entry;
    }

    /// <summary>The object of a type, with a count for who asks.</summary>
    private Status ObjectOf(TypeEntry entry, ulong* result)
    {
        if (entry.Object == 0)
        {
            // Each one has its parent, so the parents go first. Not by recursion: the file says how many there are.
            var line = new Stack<TypeEntry>();
            for (TypeEntry? type = entry; type is { Object: 0 }; type = type.Parent)
            {
                line.Push(type);
            }

            while (line.TryPop(out TypeEntry? type))
            {
                var o = (TypeObjectData*)New(StandardType.Type, out ulong made);
                if (o == null)
                {
                    return Status.OutOfMemory;
                }

                o->Parent = type.Parent?.Object ?? 0;
                Heap.Retain(o->Parent);
                o->Id = type.Id;
                o->Name = instance.CreateString(type.Name);
                o->FullName = instance.CreateString(type.Key);
                o->Module = instance.CreateString(type.Module);
                if (o->Name == 0 || o->FullName == 0 || o->Module == 0)
                {
                    Heap.Release(State, made);
                    return Status.OutOfMemory;
                }

                type.Object = made;
            }
        }

        Heap.Retain(entry.Object);
        *result = entry.Object;
        return Status.Ok;
    }

    /// <summary>The object of a member. The instance keeps it, and the array that gets it takes another count.</summary>
    private Status ObjectOf(MemberEntry entry, ulong* result)
    {
        if (entry.Object == 0)
        {
            ReflectedMember member = entry.Member;
            ulong type = 0, owner = 0, parts = 0, made = 0;
            Status status = TypeOf(entry, member) is { } known ? ObjectOf(known, &type) : Status.Ok;
            if (status == Status.Ok)
            {
                status = ObjectOf(entry.Owner, &owner);
            }

            if (status == Status.Ok && entry.List is ReflectedList.Methods or ReflectedList.Cases)
            {
                status = PartsOf(entry, &parts);
            }

            ulong name = status == Status.Ok ? instance.CreateString(member.Name) : 0;
            bool isStatic = (member.Flags & ReflectedFlags.Static) != 0;
            void* data = null;
            if (name != 0)
            {
                data = New(entry.List switch
                {
                    ReflectedList.Fields => StandardType.FieldInfo,
                    ReflectedList.Properties => StandardType.PropertyInfo,
                    ReflectedList.Methods => StandardType.MethodInfo,
                    _ => StandardType.CaseInfo,
                }, out made);
            }

            if (data == null)
            {
                Heap.Release(State, type);
                Heap.Release(State, owner);
                Heap.Release(State, parts);
                Heap.Release(State, name);
                return status == Status.Ok ? Status.OutOfMemory : status;
            }

            switch (entry.List)
            {
                case ReflectedList.Methods:
                    *(MethodObjectData*)data = new MethodObjectData { Name = name, ReturnType = type, Owner = owner, Parameters = parts, Id = entry.Id, IsStatic = isStatic ? (byte)1 : (byte)0 };
                    break;
                case ReflectedList.Cases:
                    Heap.Release(State, type);
                    *(CaseObjectData*)data = new CaseObjectData { Name = name, Owner = owner, Fields = parts, Value = member.Value, Id = entry.Id };
                    break;
                default:
                    *(FieldObjectData*)data = new FieldObjectData
                    {
                        Name = name,
                        Type = type,
                        Owner = owner,
                        Id = entry.Id,
                        IsReadonly = (member.Flags & ReflectedFlags.Readonly) != 0 ? (byte)1 : (byte)0,
                        IsStatic = isStatic ? (byte)1 : (byte)0,
                    };
                    break;
            }

            entry.Object = made;
        }

        Heap.Retain(entry.Object);
        *result = entry.Object;
        return Status.Ok;
    }

    /// <summary>The array of the parameters of a method, or of the data of a case.</summary>
    private Status PartsOf(MemberEntry entry, ulong* result)
    {
        var objects = new List<ulong>();
        for (int i = 0; i < entry.Member.Parts.Length; i++)
        {
            ReflectedMember part = entry.Member.Parts[i];
            ulong type = 0;
            Status status = TypeOf(entry, part) is { } known ? ObjectOf(known, &type) : Status.Ok;
            if (status != Status.Ok)
            {
                Drop(objects);
                return status;
            }

            var data = (ParamObjectData*)New(StandardType.ParamInfo, out ulong made);
            ulong name = data == null ? 0 : instance.CreateString(part.Name);
            if (name == 0)
            {
                Heap.Release(State, type);
                Heap.Release(State, made);
                Drop(objects);
                return Status.OutOfMemory;
            }

            *data = new ParamObjectData { Name = name, Type = type, Id = AddPart(entry, i, part).Id };
            objects.Add(made);
        }

        return ArrayOf(StandardType.ParamInfo, objects, result);
    }

    private void* New(StandardType type, out ulong made)
    {
        ObjectHeader* o = Heap.New(State, State->Types[(int)type]);
        made = (ulong)o;
        return o == null ? null : o + 1;
    }

    /// <summary>An array with these objects, whose counts it takes.</summary>
    private Status ArrayOf(StandardType element, List<ulong> objects, ulong* result)
    {
        TypeDescriptor* type;
        lock (instance.CodeLock)
        {
            type = instance.ArrayTypeOf(State->Types[(int)element]);
        }

        ObjectHeader* array = Heap.NewArray(State, type, objects.Count);
        if (array == null)
        {
            Drop(objects);
            return Status.OutOfMemory;
        }

        CollectionsMarshal.AsSpan(objects).CopyTo(new Span<ulong>(array + 1, objects.Count));
        *result = (ulong)array;
        return Status.Ok;
    }

    private void Drop(List<ulong> objects)
    {
        foreach (ulong o in objects)
        {
            Heap.Release(State, o);
        }
    }
}
