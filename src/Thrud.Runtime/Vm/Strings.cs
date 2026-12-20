using System.Text;

namespace Thrud.Runtime;

/// <summary>Strings are immutable objects whose data is valid UTF-8.</summary>
internal static unsafe class Strings
{
    public static ReadOnlySpan<byte> Bytes(ulong reference)
    {
        var o = (ObjectHeader*)reference;
        return new ReadOnlySpan<byte>(o + 1, o->Length);
    }

    /// <summary>FNV-1a over 4-byte blocks. The same on every platform, because saved data may depend on it.</summary>
    public static uint Hash(ReadOnlySpan<byte> bytes)
    {
        uint hash = 2166136261u ^ (uint)bytes.Length;
        while (bytes.Length >= 4)
        {
            hash = (hash ^ System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes)) * 16777619u;
            hash ^= hash >> 15;
            bytes = bytes[4..];
        }

        foreach (byte b in bytes)
        {
            hash = (hash ^ b) * 16777619u;
        }

        return hash ^ (hash >> 16);
    }

    /// <summary>Creates a string from valid UTF-8, or returns null if there is no memory.</summary>
    public static ObjectHeader* Create(ExecState* s, ReadOnlySpan<byte> utf8)
    {
        ObjectHeader* o = CreateUninitialized(s, utf8.Length, Ascii.IsValid(utf8));
        if (o != null)
        {
            utf8.CopyTo(new Span<byte>(o + 1, utf8.Length));
        }

        return o;
    }

    public static ObjectHeader* CreateUninitialized(ExecState* s, int length, bool isAscii) =>
        Heap.NewArray(s, s->Types[(int)(isAscii ? StandardType.AsciiString : StandardType.String)], length);

    public static bool IsAscii(ulong reference) => ((ObjectHeader*)reference)->Type == (int)StandardType.AsciiString;

    /// <summary>Decodes the character that starts at <paramref name="p"/>, which must be valid UTF-8.</summary>
    public static uint Decode(byte* p, int* length)
    {
        uint first = *p;
        if (first < 0x80)
        {
            *length = 1;
            return first;
        }

        if (first < 0xE0)
        {
            *length = 2;
            return ((first & 0x1F) << 6) | (p[1] & 0x3Fu);
        }

        if (first < 0xF0)
        {
            *length = 3;
            return ((first & 0x0F) << 12) | ((p[1] & 0x3Fu) << 6) | (p[2] & 0x3Fu);
        }

        *length = 4;
        return ((first & 0x07) << 18) | ((p[1] & 0x3Fu) << 12) | ((p[2] & 0x3Fu) << 6) | (p[3] & 0x3Fu);
    }
}
