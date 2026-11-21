using System.Buffers.Binary;

namespace NextTransfer.Protocol;

public readonly record struct Frame(MessageType Type, byte Seq, ReadOnlyMemory<byte> Payload)
{
    public int WireLength => ProtocolConstants.HeaderSize + Payload.Length + ProtocolConstants.TrailerSize;
}

public static class FrameEncoder
{
    public static byte[] Encode(Frame frame) => Encode(frame.Type, frame.Seq, frame.Payload.Span);

    public static byte[] Encode(MessageType type, byte seq, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > ProtocolConstants.MaxPayload)
            throw new ArgumentException($"Payload of {payload.Length} bytes exceeds {ProtocolConstants.MaxPayload}.");

        var buffer = new byte[ProtocolConstants.HeaderSize + payload.Length + ProtocolConstants.TrailerSize];
        buffer[0] = ProtocolConstants.StartOfFrame;
        buffer[1] = (byte)type;
        buffer[2] = seq;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(3), (ushort)payload.Length);
        payload.CopyTo(buffer.AsSpan(ProtocolConstants.HeaderSize));
        var crc = Crc16.Compute(buffer.AsSpan(1, 4 + payload.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(ProtocolConstants.HeaderSize + payload.Length), crc);
        return buffer;
    }
}

/// <summary>
/// Incremental, resynchronising frame decoder. Feed arbitrary byte slices; complete, CRC-valid frames are
/// returned in order. Corrupt data is skipped by hunting for the next start-of-frame byte.
/// </summary>
public sealed class FrameDecoder
{
    private byte[] _buffer = new byte[ProtocolConstants.MaxPayload * 2 + 16];
    private int _count;

    public long CrcErrors { get; private set; }
    public long DiscardedBytes { get; private set; }

    public void Reset() => _count = 0;

    public IReadOnlyList<Frame> Push(ReadOnlySpan<byte> data)
    {
        var frames = new List<Frame>();
        while (!data.IsEmpty)
        {
            EnsureCapacity(_count + data.Length);
            var take = Math.Min(data.Length, _buffer.Length - _count);
            data[..take].CopyTo(_buffer.AsSpan(_count));
            _count += take;
            data = data[take..];
            Drain(frames);
        }
        return frames;
    }

    private void EnsureCapacity(int needed)
    {
        if (needed <= _buffer.Length || _buffer.Length >= 1 << 20)
            return;
        Array.Resize(ref _buffer, Math.Min(Math.Max(needed, _buffer.Length * 2), 1 << 20));
    }

    private void Drain(List<Frame> frames)
    {
        var pos = 0;
        while (true)
        {
            // Hunt for SOF.
            var sof = Array.IndexOf(_buffer, ProtocolConstants.StartOfFrame, pos, _count - pos);
            if (sof < 0)
            {
                DiscardedBytes += _count - pos;
                pos = _count;
                break;
            }
            DiscardedBytes += sof - pos;
            pos = sof;

            if (_count - pos < ProtocolConstants.HeaderSize)
                break;

            var length = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.AsSpan(pos + 3));
            if (length > ProtocolConstants.MaxPayload)
            {
                pos++;
                DiscardedBytes++;
                continue;
            }

            var total = ProtocolConstants.HeaderSize + length + ProtocolConstants.TrailerSize;
            if (_count - pos < total)
                break;

            var expected = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.AsSpan(pos + ProtocolConstants.HeaderSize + length));
            var actual = Crc16.Compute(_buffer.AsSpan(pos + 1, 4 + length));
            if (expected != actual)
            {
                CrcErrors++;
                pos++;
                DiscardedBytes++;
                continue;
            }

            var payload = _buffer.AsSpan(pos + ProtocolConstants.HeaderSize, length).ToArray();
            frames.Add(new Frame((MessageType)_buffer[pos + 1], _buffer[pos + 2], payload));
            pos += total;
        }

        if (pos > 0)
        {
            Buffer.BlockCopy(_buffer, pos, _buffer, 0, _count - pos);
            _count -= pos;
        }
    }
}
