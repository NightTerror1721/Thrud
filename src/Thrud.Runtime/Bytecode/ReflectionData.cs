namespace Thrud.Runtime.Bytecode;

/// <summary>Which code sees a member, or the type it is in when that is seen from less places.</summary>
internal enum ReflectedVisibility : byte
{
    Public,

    /// <summary>Its type and those that derive from it.</summary>
    Protected,

    /// <summary>Its package.</summary>
    Internal,

    /// <summary>Its module: that of a member of a private type.</summary>
    Module,

    /// <summary>Its type.</summary>
    Private,
}

[Flags]
internal enum ReflectedFlags : ushort
{
    None = 0,
    Readonly = 1,
    Static = 2,

    /// <summary>For a field: its value is a reference, or <see cref="Weak"/> one.</summary>
    Reference = 4,
    Weak = 8,

    /// <summary>For a field of a value type with <c>?</c>: a <c>bool</c> says whether there is a value, which is <see cref="ReflectedMember.ValueOffset"/> bytes after it.</summary>
    Nullable = 16,

    /// <summary>For a field with a function or null, which is a zero.</summary>
    NullIsZero = 32,

    /// <summary>For a method: it takes the place of the one of the parent with its name and its parameters.</summary>
    Overrides = 64,
}

/// <summary>What a type says of itself to scripts: names, and indexes of other types of the same section.</summary>
/// <param name="Key">The name that no other type of the program has, such as <c>List&lt;shop.items::Sword&gt;</c>.</param>
/// <param name="Name">As a script writes it, without its module.</param>
/// <param name="Module">The one that declares it; empty for a type of the language.</param>
/// <param name="Members">Null when another module has them, or none.</param>
/// <param name="Type">The index of its objects, or of its values, in the types of the module; -1 for none.</param>
/// <param name="Box">The same of the objects that hold its values as <c>any</c>.</param>
/// <param name="Parent">Its parent, or -1.</param>
/// <param name="Definition">For a generic type with its arguments, the type as declared, which has the attributes; or -1.</param>
/// <param name="Interfaces">All of them, those of its parents too.</param>
internal sealed record ReflectedType(string Key, string Name, string Module, ReflectedMembers? Members, int Type, int Box, int Parent, int Definition, int[] Interfaces);

/// <summary>The members that a type declares, in the order of the source.</summary>
internal sealed record ReflectedMembers(
    ReflectedAttribute[] Attributes, ReflectedMember[] Fields, ReflectedMember[] Properties, ReflectedMember[] Methods, ReflectedMember[] Cases)
{
    /// <summary>Whether they are of an interface, whose lists have those of the ones it extends too.</summary>
    public bool IsInterface { get; init; }
}

/// <param name="Type">Of the field, the property, the parameter or the result; -1 for none.</param>
/// <param name="Value">For a case, its value; for a field, its offset in the object or the value; for a static one, the index of its global, or -1.</param>
/// <param name="Box">For a field of a value type, the type of the objects that hold it as <c>any</c>, or -1.</param>
/// <param name="Parts">The parameters of a method, or the data of a case.</param>
internal sealed record ReflectedMember(
    string Name, int Type, ReflectedVisibility Visibility, ReflectedFlags Flags, long Value, int ValueOffset, int Box, ReflectedMember[] Parts, ReflectedAttribute[] Attributes);

/// <param name="Type">The class of the attribute.</param>
/// <param name="Function">The function without parameters that makes it.</param>
internal readonly record struct ReflectedAttribute(int Type, int Function);

/// <summary>The section of a module file that reflection reads. Only modules of programs that use it have one.</summary>
internal sealed record ReflectionData(string Package, IReadOnlyList<ReflectedType> Types)
{
    /// <summary>How deep parts can be inside others: the parameters of a method.</summary>
    private const int MaxDepth = 1;

    /// <param name="typeIndex">The final index of a type in the module.</param>
    public byte[] Write(Func<int, int> typeIndex)
    {
        var texts = new Dictionary<string, int>(StringComparer.Ordinal);
        var body = new ByteWriter();
        body.Packed(Text(Package));
        body.Packed(Types.Count);
        foreach (ReflectedType type in Types)
        {
            body.Packed(Text(type.Key));
            body.Packed(Text(type.Name));
            body.Packed(Text(type.Module));
            body.Packed(typeIndex(type.Type));
            body.Packed(typeIndex(type.Box));
            body.Packed(type.Parent);
            body.Packed(type.Definition);
            body.Packed(type.Interfaces.Length);
            foreach (int contract in type.Interfaces)
            {
                body.Packed(contract);
            }

            body.Byte(type.Members is null ? (byte)0 : type.Members.IsInterface ? (byte)2 : (byte)1);
            if (type.Members is { } members)
            {
                WriteAttributes(members.Attributes);
                WriteMembers(members.Fields);
                WriteMembers(members.Properties);
                WriteMembers(members.Methods);
                WriteMembers(members.Cases);
            }
        }

        var w = new ByteWriter();
        w.Int32(texts.Count);
        foreach (string text in texts.Keys)
        {
            w.String(text);
        }

        w.Bytes(body.ToArray());
        return w.ToArray();

        int Text(string text)
        {
            if (!texts.TryGetValue(text, out int index))
            {
                texts.Add(text, index = texts.Count);
            }

            return index;
        }

        void WriteMembers(ReflectedMember[] members)
        {
            body.Packed(members.Length);
            foreach (ReflectedMember member in members)
            {
                body.Packed(Text(member.Name));
                body.Packed(member.Type);
                body.Byte((byte)member.Visibility);
                body.Packed((ushort)member.Flags);
                body.Packed(member.Value);
                body.Packed(member.ValueOffset);
                body.Packed(typeIndex(member.Box));
                WriteMembers(member.Parts);
                WriteAttributes(member.Attributes);
            }
        }

        void WriteAttributes(ReflectedAttribute[] attributes)
        {
            body.Packed(attributes.Length);
            foreach (ReflectedAttribute attribute in attributes)
            {
                body.Packed(attribute.Type);
                body.Packed(attribute.Function);
            }
        }
    }

    /// <summary>Reads what <see cref="Write"/> gives from a file that may come from anywhere: every index is of something that exists.</summary>
    /// <param name="moduleTypes">How many types the module has, those it imports too.</param>
    /// <param name="functions">Its own functions.</param>
    /// <param name="globals">How many globals it has.</param>
    public static ReflectionData Read(ReadOnlySpan<byte> section, int moduleTypes, IReadOnlyList<FunctionDefinition> functions, int globals)
    {
        var r = new ByteReader(section);
        var texts = new string[r.Count(4)];
        for (int i = 0; i < texts.Length; i++)
        {
            texts[i] = r.String();
        }

        string package = Text(ref r);
        var types = new ReflectedType[r.PackedCount(9)];
        for (int i = 0; i < types.Length; i++)
        {
            string key = Text(ref r), name = Text(ref r), module = Text(ref r);
            int type = Index(ref r, moduleTypes), box = Index(ref r, moduleTypes), parent = Index(ref r, types.Length), definition = Index(ref r, types.Length);
            var interfaces = new int[r.PackedCount(1)];
            for (int n = 0; n < interfaces.Length; n++)
            {
                interfaces[n] = Known(ref r, types.Length);
            }

            byte kind = r.Byte();
            ReflectedMembers? members = kind switch
            {
                0 => null,
                1 or 2 => new ReflectedMembers(Attributes(ref r), Members(ref r, 0), Members(ref r, 0), Members(ref r, 0), Members(ref r, 0)) { IsInterface = kind == 2 },
                _ => throw Invalid(),
            };
            types[i] = new ReflectedType(key, name, module, members, type, box, parent, definition, interfaces);
        }

        return r.IsAtEnd ? new ReflectionData(package, types) : throw Invalid();

        string Text(ref ByteReader r) => texts[Known(ref r, texts.Length)];

        static int Known(ref ByteReader r, int count) => r.Packed() is var index && index >= 0 && index < count ? (int)index : throw Invalid();

        static int Index(ref ByteReader r, int count) => r.Packed() is var index && index >= -1 && index < count ? (int)index : throw Invalid();

        ReflectedMember[] Members(ref ByteReader r, int depth)
        {
            var members = new ReflectedMember[r.PackedCount(9)];
            if (members.Length > 0 && depth > MaxDepth)
            {
                throw Invalid();
            }

            for (int i = 0; i < members.Length; i++)
            {
                string name = Text(ref r);
                int type = Index(ref r, types.Length);
                var visibility = (ReflectedVisibility)r.Byte();
                var flags = (ReflectedFlags)Known(ref r, ushort.MaxValue + 1);
                long value = r.Packed();
                int valueOffset = Known(ref r, int.MaxValue), box = Index(ref r, moduleTypes);
                if (visibility > ReflectedVisibility.Private || ((flags & ReflectedFlags.Static) != 0 && value >= globals))
                {
                    throw Invalid();
                }

                members[i] = new ReflectedMember(name, type, visibility, flags, value, valueOffset, box, Members(ref r, depth + 1), Attributes(ref r));
            }

            return members;
        }

        ReflectedAttribute[] Attributes(ref ByteReader r)
        {
            var attributes = new ReflectedAttribute[r.PackedCount(2)];
            for (int i = 0; i < attributes.Length; i++)
            {
                attributes[i] = new ReflectedAttribute(Known(ref r, types.Length), Known(ref r, functions.Count));

                // Scripts call it without knowing which one it is.
                FunctionDefinition function = functions[attributes[i].Function];
                if (function.Signature.Text != "() -> (ref)" || (function.Flags & FunctionFlags.Coroutine) != 0)
                {
                    throw Invalid();
                }
            }

            return attributes;
        }

        static InvalidModuleException Invalid() => new("The reflection data of the module is not valid.");
    }
}
