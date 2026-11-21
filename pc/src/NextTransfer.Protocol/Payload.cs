using System.Buffers.Binary;
using System.Text;

namespace NextTransfer.Protocol;

public sealed class PayloadWriter
{
    private static readonly Encoding Latin1 = Encoding.Latin1;
    private readonly MemoryStream _stream = new();

    public int Length => (int)_stream.Length;

    public PayloadWriter U8(byte value)
    {
        _stream.WriteByte(value);
        return this;
    }

    public PayloadWriter U16(ushort value)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buf, value);
        _stream.Write(buf);
        return this;
    }

    public PayloadWriter U32(uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        _stream.Write(buf);
        return this;
    }

    public PayloadWriter Bytes(ReadOnlySpan<byte> data)
    {
        _stream.Write(data);
        return this;
    }

    public PayloadWriter Str(string value)
    {
        var bytes = ToWireString(value);
        if (bytes.Length > ProtocolConstants.MaxStringLength)
            throw new ProtocolException(ErrorCode.BadPath, $"String longer than {ProtocolConstants.MaxStringLength} bytes: {value}");
        _stream.WriteByte((byte)bytes.Length);
        _stream.Write(bytes);
        return this;
    }

    public byte[] ToArray() => _stream.ToArray();

    /// <summary>Byte length of a string once encoded on the wire (excluding its length prefix).</summary>
    public static int WireLength(string value) => ToWireString(value).Length;

    /// <summary>Encodes as ISO-8859-1, replacing anything outside it with '_'.</summary>
    public static byte[] ToWireString(string value)
    {
        var bytes = new byte[value.Length];
        for (var i = 0; i < value.Length; i++)
            bytes[i] = value[i] <= 0xFF ? (byte)value[i] : (byte)'_';
        return bytes;
    }

    public static string FromWireString(ReadOnlySpan<byte> bytes) => Latin1.GetString(bytes);
}

public ref struct PayloadReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _pos;

    public readonly int Remaining => _data.Length - _pos;

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count > Remaining)
            throw new ProtocolException(ErrorCode.BadFrame, $"Payload truncated: needed {count}, had {Remaining}.");
        var slice = _data.Slice(_pos, count);
        _pos += count;
        return slice;
    }

    public byte U8() => Take(1)[0];
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public ReadOnlySpan<byte> Bytes(int count) => Take(count);
    public ReadOnlySpan<byte> Rest() => Take(Remaining);

    public string Str()
    {
        var length = U8();
        return PayloadWriter.FromWireString(Take(length));
    }
}
