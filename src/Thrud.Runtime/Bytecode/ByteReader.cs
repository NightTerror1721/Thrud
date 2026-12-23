using System.Buffers.Binary;
using System.Text;

namespace Thrud.Runtime.Bytecode;

/// <summary>A module file is malformed, truncated or of another version.</summary>
public sealed class InvalidModuleException(string message) : Exception(message);

/// <summary>Reads a module section. Every read is bounds-checked, because the file may come from anywhere.</summary>
internal ref struct ByteReader(ReadOnlySpan<byte> data)
{
    private static readonly UTF8Encoding s_strictUtf8 = new(false, throwOnInvalidBytes: true);

    private ReadOnlySpan<byte> _data = data;

    public readonly bool IsAtEnd => _data.IsEmpty;

    public ReadOnlySpan<byte> Bytes(int count)
    {
        if ((uint)count > (uint)_data.Length)
        {
            throw new InvalidModuleException("The module is truncated.");
        }

        ReadOnlySpan<byte> result = _data[..count];
        _data = _data[count..];
        return result;
    }

    public byte Byte() => Bytes(1)[0];

    public ushort UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));

    public int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Bytes(4));

    public ulong UInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Bytes(8));

    /// <summary>Reads an element count, rejecting those that cannot fit in what is left.</summary>
    public int Count(int minimumElementSize)
    {
        int count = Int32();
        if (count < 0 || (long)count * minimumElementSize > _data.Length)
        {
            throw new InvalidModuleException("The module contains an invalid element count.");
        }

        return count;
    }

    /// <summary>Reads what <see cref="ByteWriter.Packed"/> writes.</summary>
    public long Packed()
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            byte next = Byte();
            value |= (ulong)(next & 127) << shift;
            if (next < 128)
            {
                return (long)value - 1;
            }
        }

        throw new InvalidModuleException("The module contains an invalid number.");
    }

    /// <summary><see cref="Count"/> for one written with <see cref="ByteWriter.Packed"/>.</summary>
    public int PackedCount(int minimumElementSize) =>
        Packed() is var count && count >= 0 && count <= _data.Length / minimumElementSize ? (int)count
            : throw new InvalidModuleException("The module contains an invalid element count.");

    public byte[] ByteArray() => Bytes(Count(1)).ToArray();

    public string String()
    {
        try
        {
            return s_strictUtf8.GetString(Bytes(Count(1)));
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidModuleException("The module contains text that is not valid UTF-8.");
        }
    }

    /// <param name="known">The signatures already read from the module, by their text: most functions repeat one.</param>
    public Signature Signature(Dictionary<string, Signature> known)
    {
        string text = String();
        if (known.TryGetValue(text, out Signature? signature))
        {
            return signature;
        }

        try
        {
            signature = Bytecode.Signature.Parse(text);
            known.Add(text, signature);
            return signature;
        }
        catch (FormatException e)
        {
            throw new InvalidModuleException(e.Message);
        }
    }

    public int[] Int32Array()
    {
        int count = Count(4);
        int[] result = count == 0 ? [] : new int[count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = Int32();
        }

        return result;
    }

    public T Enum<T>(T last) where T : unmanaged, Enum
    {
        byte value = Byte();
        return value <= System.Runtime.CompilerServices.Unsafe.BitCast<T, byte>(last)
            ? System.Runtime.CompilerServices.Unsafe.BitCast<byte, T>(value)
            : throw new InvalidModuleException($"The module contains an unknown {typeof(T).Name}.");
    }
}

internal sealed class ByteWriter
{
    private readonly MemoryStream _stream = new();
    private readonly BinaryWriter _writer;

    public ByteWriter() => _writer = new BinaryWriter(_stream);

    public int Length => (int)_stream.Length;

    public void Byte(byte value) => _writer.Write(value);

    public void UInt16(ushort value) => _writer.Write(value);

    public void Int32(int value) => _writer.Write(value);

    public void UInt64(ulong value) => _writer.Write(value);

    /// <summary>A number in as few bytes as it needs: one from -1 to 126.</summary>
    public void Packed(long value)
    {
        ulong left = (ulong)(value + 1);
        for (; left > 127; left >>= 7)
        {
            Byte((byte)(left | 128));
        }

        Byte((byte)left);
    }

    public void Bytes(ReadOnlySpan<byte> value) => _writer.Write(value);

    public void ByteArray(ReadOnlySpan<byte> value)
    {
        Int32(value.Length);
        Bytes(value);
    }

    public void String(string value) => ByteArray(Encoding.UTF8.GetBytes(value));

    public void Int32Array(ReadOnlySpan<int> values)
    {
        Int32(values.Length);
        foreach (int value in values)
        {
            Int32(value);
        }
    }

    public void Align(int alignment)
    {
        while (_stream.Length % alignment != 0)
        {
            Byte(0);
        }
    }

    public byte[] ToArray() => _stream.ToArray();
}
