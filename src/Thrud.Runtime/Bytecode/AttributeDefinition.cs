using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Thrud.Runtime.Bytecode;

/// <summary>What an attribute describes, or in <c>[Usage]</c>, all that it can.</summary>
[Flags]
public enum AttributeTarget : ushort
{
    None = 0,
    Module = 1,
    Class = 2,
    Struct = 4,
    Interface = 8,
    Enum = 16,

    /// <summary>A case of an enum.</summary>
    Case = 32,
    Field = 64,
    Property = 128,

    /// <summary>A function, a method, an operator or an accessor of a property.</summary>
    Function = 256,
    Constructor = 512,
    Event = 1024,
    Global = 2048,
    Constant = 4096,
    Parameter = 8192,
    Type = Class | Struct | Interface | Enum,
    All = 16383,
}

/// <summary>An enum value in the arguments of an attribute.</summary>
/// <param name="Type">The enum, as <c>module::Name</c>.</param>
/// <param name="Case">The case with the value; empty for several flags together.</param>
public readonly record struct AttributeEnumValue(string Type, string Case, long Value);

/// <summary>A type in the arguments of an attribute, <c>typeof(Sword)</c>.</summary>
/// <param name="Type">The type, as <c>module::Name</c>.</param>
public readonly record struct AttributeTypeValue(string Type);

/// <summary>
/// An attribute of a declaration, kept in the module as data: no code runs to read it, and no object of its class exists.
/// </summary>
/// <param name="Target">What it describes: one kind.</param>
/// <param name="Name">The declaration: <c>Player</c>, <c>Player.hp</c> or <c>Player.hp.get</c>; for an attribute of the module, empty.</param>
/// <param name="Parameter">For one of a parameter, its name in the function, the constructor or the case; otherwise empty.</param>
/// <param name="Function">The function that <see cref="Name"/> says, by its index in the module, since overloads share their name; -1 for what is none, or has no code of its own.</param>
/// <param name="Module">The module that declares the class of the attribute; empty for those of the language.</param>
/// <param name="Class">The class of the attribute.</param>
/// <param name="Arguments">
/// The arguments of its constructor by the names of the parameters, those left out too. A value is a <see cref="bool"/>,
/// a number of the C# type with its size, a <see cref="Rune"/>, a <see cref="string"/>, an
/// <see cref="AttributeEnumValue"/>, an <see cref="AttributeTypeValue"/>, null, or an <c>object?[]</c> of them for a list or an array.
/// </param>
public sealed record AttributeDefinition(
    AttributeTarget Target, string Name, string Parameter, int Function, string Module, string Class, IReadOnlyList<(string Name, object? Value)> Arguments)
{
    /// <summary>How deep lists can be inside others.</summary>
    public const int MaxDepth = 16;

    private enum Tag : byte
    {
        Null,
        False,
        True,
        I8,
        I16,
        I32,
        I64,
        U8,
        U16,
        U32,
        U64,
        F32,
        F64,
        Char,
        String,
        Enum,
        List,
        Type,
    }

    /// <summary>The value of the parameter with this name; null also when there is none.</summary>
    public object? this[string parameter]
    {
        get
        {
            foreach ((string name, object? value) in Arguments)
            {
                if (name == parameter)
                {
                    return value;
                }
            }

            return null;
        }
    }

    /// <summary>The section of a module file with its attributes. Texts, which repeat, are written once.</summary>
    internal static byte[] Write(IReadOnlyList<AttributeDefinition> attributes)
    {
        var texts = new Dictionary<string, int>(StringComparer.Ordinal);
        var body = new ByteWriter();
        body.Int32(attributes.Count);
        foreach (AttributeDefinition attribute in attributes)
        {
            body.UInt16((ushort)attribute.Target);
            body.Int32(Text(attribute.Name));
            body.Int32(Text(attribute.Parameter));
            body.Int32(attribute.Function);
            body.Int32(Text(attribute.Module));
            body.Int32(Text(attribute.Class));
            body.Int32(attribute.Arguments.Count);
            foreach ((string name, object? value) in attribute.Arguments)
            {
                body.Int32(Text(name));
                WriteValue(value);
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

        void Number(Tag tag, ulong bits, int size)
        {
            body.Byte((byte)tag);
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, bits);
            body.Bytes(bytes[..size]);
        }

        void WriteValue(object? value)
        {
            switch (value)
            {
                case null: body.Byte((byte)Tag.Null); break;
                case bool b: body.Byte((byte)(b ? Tag.True : Tag.False)); break;
                case sbyte n: Number(Tag.I8, (byte)n, 1); break;
                case short n: Number(Tag.I16, (ushort)n, 2); break;
                case int n: Number(Tag.I32, (uint)n, 4); break;
                case long n: Number(Tag.I64, (ulong)n, 8); break;
                case byte n: Number(Tag.U8, n, 1); break;
                case ushort n: Number(Tag.U16, n, 2); break;
                case uint n: Number(Tag.U32, n, 4); break;
                case ulong n: Number(Tag.U64, n, 8); break;
                case float n: Number(Tag.F32, BitConverter.SingleToUInt32Bits(n), 4); break;
                case double n: Number(Tag.F64, BitConverter.DoubleToUInt64Bits(n), 8); break;
                case Rune c: Number(Tag.Char, (uint)c.Value, 4); break;
                case string text:
                    body.Byte((byte)Tag.String);
                    body.Int32(Text(text));
                    break;
                case AttributeEnumValue e:
                    body.Byte((byte)Tag.Enum);
                    body.Int32(Text(e.Type));
                    body.Int32(Text(e.Case));
                    body.UInt64((ulong)e.Value);
                    break;
                case AttributeTypeValue t:
                    body.Byte((byte)Tag.Type);
                    body.Int32(Text(t.Type));
                    break;
                case object?[] items:
                    body.Byte((byte)Tag.List);
                    body.Int32(items.Length);
                    foreach (object? item in items)
                    {
                        WriteValue(item);
                    }

                    break;
                default:
                    throw new ArgumentException($"An attribute cannot have a {value.GetType().Name}.", nameof(attributes));
            }
        }
    }

    /// <param name="section">What <see cref="Write"/> gives, from a file that may come from anywhere.</param>
    /// <param name="functions">How many functions the module has.</param>
    internal static AttributeDefinition[] Read(ReadOnlySpan<byte> section, int functions)
    {
        var r = new ByteReader(section);
        var texts = new string[r.Count(4)];
        for (int i = 0; i < texts.Length; i++)
        {
            texts[i] = r.String();
        }

        var attributes = new AttributeDefinition[r.Count(26)];
        for (int i = 0; i < attributes.Length; i++)
        {
            var target = (AttributeTarget)r.UInt16();
            string name = Text(ref r), parameter = Text(ref r);
            int function = r.Int32();
            if (!BitOperations.IsPow2((uint)target) || (target & AttributeTarget.All) == 0 || function < -1 || function >= functions)
            {
                throw new InvalidModuleException("The module has an attribute of something that does not exist.");
            }

            string module = Text(ref r), type = Text(ref r);
            var arguments = new (string, object?)[r.Count(5)];
            for (int a = 0; a < arguments.Length; a++)
            {
                arguments[a] = (Text(ref r), Value(ref r, 0));
            }

            attributes[i] = new AttributeDefinition(target, name, parameter, function, module, type, arguments);
        }

        return r.IsAtEnd ? attributes : throw Invalid();

        string Text(ref ByteReader r)
        {
            int index = r.Int32();
            return (uint)index < (uint)texts.Length ? texts[index] : throw Invalid();
        }

        object? Value(ref ByteReader r, int depth)
        {
            switch ((Tag)r.Byte())
            {
                case Tag.Null: return null;
                case Tag.False: return false;
                case Tag.True: return true;
                case Tag.I8: return (sbyte)r.Byte();
                case Tag.I16: return (short)r.UInt16();
                case Tag.I32: return r.Int32();
                case Tag.I64: return (long)r.UInt64();
                case Tag.U8: return r.Byte();
                case Tag.U16: return r.UInt16();
                case Tag.U32: return (uint)r.Int32();
                case Tag.U64: return r.UInt64();
                case Tag.F32: return BitConverter.Int32BitsToSingle(r.Int32());
                case Tag.F64: return BitConverter.UInt64BitsToDouble(r.UInt64());
                case Tag.Char: return Rune.TryCreate(r.Int32(), out Rune c) ? c : throw Invalid();
                case Tag.String: return Text(ref r);
                case Tag.Enum: return new AttributeEnumValue(Text(ref r), Text(ref r), (long)r.UInt64());
                case Tag.Type: return new AttributeTypeValue(Text(ref r));
                case Tag.List when depth < MaxDepth:
                    var items = new object?[r.Count(1)];
                    for (int i = 0; i < items.Length; i++)
                    {
                        items[i] = Value(ref r, depth + 1);
                    }

                    return items;
                default: throw Invalid();
            }
        }

        static InvalidModuleException Invalid() => new("The attributes of the module are not valid.");
    }
}
