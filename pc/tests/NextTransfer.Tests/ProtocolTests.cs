using System.Net;
using System.Text;
using NextTransfer.Protocol;

namespace NextTransfer.Tests;

public class ChecksumTests
{
    private static readonly byte[] Check = Encoding.ASCII.GetBytes("123456789");

    [Fact]
    public void Crc16_CcittFalse_CheckValue() => Assert.Equal(0x29B1, Crc16.Compute(Check));

    [Fact]
    public void Crc32_IsoHdlc_CheckValue() => Assert.Equal(0xCBF43926u, Crc32.Compute(Check));

    [Fact]
    public void Crc32_Incremental_MatchesOneShot()
    {
        var crc = new Crc32();
        crc.Append(Check.AsSpan(0, 4));
        crc.Append(Check.AsSpan(4));
        Assert.Equal(Crc32.Compute(Check), crc.Value);
    }
}

public class FramingTests
{
    private static Frame Sample(int payloadLength, byte seq = 7)
    {
        var payload = new byte[payloadLength];
        new Random(payloadLength).NextBytes(payload);
        return new Frame(MessageType.Write, seq, payload);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2049)]
    [InlineData(ProtocolConstants.MaxPayload)]
    public void RoundTrip(int length)
    {
        var frame = Sample(length);
        var decoded = new FrameDecoder().Push(FrameEncoder.Encode(frame));
        var single = Assert.Single(decoded);
        Assert.Equal(frame.Type, single.Type);
        Assert.Equal(frame.Seq, single.Seq);
        Assert.Equal(frame.Payload.ToArray(), single.Payload.ToArray());
    }

    [Fact]
    public void OversizePayload_Throws() =>
        Assert.Throws<ArgumentException>(() => FrameEncoder.Encode(MessageType.Write, 0, new byte[ProtocolConstants.MaxPayload + 1]));

    [Fact]
    public void ByteAtATime_DecodesAllFrames()
    {
        var decoder = new FrameDecoder();
        var wire = FrameEncoder.Encode(Sample(100, 1)).Concat(FrameEncoder.Encode(Sample(3000, 2))).ToArray();
        var frames = new List<Frame>();
        foreach (var b in wire)
            frames.AddRange(decoder.Push([b]));
        Assert.Equal([1, 2], frames.Select(f => (int)f.Seq));
    }

    [Fact]
    public void Garbage_And_CorruptFrame_AreSkipped()
    {
        var good1 = FrameEncoder.Encode(Sample(50, 1));
        var bad = FrameEncoder.Encode(Sample(60, 2));
        bad[20] ^= 0xFF;
        var good2 = FrameEncoder.Encode(Sample(70, 3));
        byte[] noise = [0x00, 0xA5, 0xFF, 0xFF, 0x13, 0xA5];

        var decoder = new FrameDecoder();
        var frames = decoder.Push([.. noise, .. good1, .. bad, .. noise, .. good2]);

        Assert.Equal([1, 3], frames.Select(f => (int)f.Seq));
        Assert.True(decoder.CrcErrors >= 1);
    }

    [Fact]
    public void FuzzedStream_NeverThrows_AndRecovers()
    {
        var rng = new Random(42);
        var decoder = new FrameDecoder();
        var junk = new byte[20000];
        rng.NextBytes(junk);
        decoder.Push(junk);
        var tail = decoder.Push(FrameEncoder.Encode(Sample(10, 99)));
        // Junk may leave a partial "frame" pending; flushing a valid frame afterwards must eventually surface it.
        var more = decoder.Push(FrameEncoder.Encode(Sample(10, 100)));
        Assert.Contains(tail.Concat(more), f => f.Seq == 100);
    }

    [Fact]
    public void ResponseOf_SetsHighBit() => Assert.Equal((MessageType)0x84, MessageType.List.ResponseOf());
}

public class MessageTests
{
    [Fact]
    public void FatTime_RoundTrip_TruncatesToTwoSeconds()
    {
        var dt = new DateTime(2026, 11, 21, 16, 33, 45);
        var (d, t) = FatTime.Encode(dt);
        Assert.Equal(new DateTime(2026, 11, 21, 16, 33, 44), FatTime.Decode(d, t));
    }

    [Fact]
    public void FatTime_PreEpoch_IsZero() => Assert.Equal(((ushort)0, (ushort)0), FatTime.Encode(new DateTime(1970, 1, 1)));

    [Fact]
    public void Drives_RoundTrip()
    {
        DriveRecord[] drives = [new('C', DriveFlags.Removable, 31_000_000, 12_345, "NEXT"), new('M', DriveFlags.RamDrive, 64, 60, "")];
        Assert.Equal(drives, Messages.DecodeDrives(Messages.EncodeDrives(drives)));
    }

    [Fact]
    public void ListPage_PacksWithinPayload_AndPaginates()
    {
        var entries = Enumerable.Range(0, 400)
            .Select(i => new DirEntry($"a fairly long file name number {i:D4}.nex", FatAttributes.Archive, (uint)i, new DateTime(2025, 1, 2, 3, 4, 6)))
            .ToList();

        var collected = new List<DirEntry>();
        var offset = 0;
        while (true)
        {
            var payload = Messages.EncodeListPage(entries, offset, out var packed);
            Assert.True(payload.Length <= ProtocolConstants.MaxPayload);
            var page = Messages.DecodeListPage(payload);
            collected.AddRange(page.Entries);
            offset += packed;
            if (!page.More)
                break;
        }
        Assert.Equal(entries, collected);
    }

    [Fact]
    public void NonLatin1_IsReplaced() =>
        Assert.Equal("caf_ ☃".Replace("☃", "_"), Messages.DecodePath(Messages.EncodePath("caf\u0101 ☃")));

    [Fact]
    public void OverlongPath_Throws() =>
        Assert.Throws<ProtocolException>(() => Messages.EncodePath(new string('x', 256)));

    [Fact]
    public void Job_RoundTrip()
    {
        var job = new JobRequest(JobOperation.Move, Side.Next, Side.Pc, @"C:\Next", ["C:/GAMES", "C:/x.nex"]);
        var decoded = Messages.DecodeJob(Messages.EncodeJob(job));
        Assert.Equal(job.Paths, decoded.Paths);
        Assert.Equal(job with { Paths = decoded.Paths }, decoded);
    }

    [Fact]
    public void OpenWrite_RoundTrip()
    {
        var m = new OpenWriteRequest(123456, new DateTime(2024, 2, 29, 23, 59, 58), "D:/demo/file.tap");
        Assert.Equal(m, Messages.DecodeOpenWrite(Messages.EncodeOpenWrite(m)));
    }

    [Fact]
    public void Discovery_RoundTrip()
    {
        Assert.True(Messages.IsDiscoveryQuery(Messages.EncodeDiscoveryQuery(), out var v));
        Assert.Equal(ProtocolConstants.Version, v);

        var reply = new DiscoveryReply(1, IPAddress.Parse("192.168.1.50"), 2350, "DESKTOP");
        Assert.Equal(reply, Messages.DecodeDiscoveryReply(Messages.EncodeDiscoveryReply(reply)));
    }

    [Fact]
    public void Stats_RoundTrip_AndTickConversion()
    {
        var stats = new NextStats(50, 312, 10, 1, 2, 3, 4, 5, 6, 7, 8, 9, 11);
        Assert.Equal(stats, Messages.DecodeStats(Messages.EncodeStats(stats)));
        Assert.Equal(1.0, stats.ToTime(15600).TotalSeconds, 6);
        Assert.True(Messages.DecodeStatsRequest(Messages.EncodeStatsRequest(true)));
        Assert.False(Messages.DecodeStatsRequest([]));
    }

    [Fact]
    public void TruncatedPayload_ThrowsBadFrame()
    {
        var ex = Assert.Throws<ProtocolException>(() => Messages.DecodeOpenReadResponse([1, 2]));
        Assert.Equal(ErrorCode.BadFrame, ex.Code);
    }

    [Fact]
    public void OptionalTrailingBytes_DefaultWhenAbsent()
    {
        // Phase 4 Nexts send JOB without the conflict byte; phase 4 PCs send STATUS without the state byte.
        var job = new JobRequest(JobOperation.Move, Side.Next, Side.Pc, @"C:\x", ["C:/a", "C:/b"], JobConflictPolicy.KeepBoth);
        var wire = Messages.EncodeJob(job);
        Assert.Equal(job.Conflict, Messages.DecodeJob(wire).Conflict);
        Assert.Equal(job.Paths, Messages.DecodeJob(wire).Paths);
        Assert.Equal(JobConflictPolicy.Ask, Messages.DecodeJob(wire.AsSpan(0, wire.Length - 1)).Conflict);

        var status = new StatusNotice(3, 1, 2, 10, 20, "f", JobStatusState.Failed);
        var sw = Messages.EncodeStatus(status);
        Assert.Equal(status, Messages.DecodeStatus(sw));
        Assert.Equal(JobStatusState.Running, Messages.DecodeStatus(sw.AsSpan(0, sw.Length - 1)).State);
    }

    [Fact]
    public void HelloResponse_BaudTrailer_IsOptional()
    {
        var plain = new HelloResponse(1, 2048, 4352, "NXFT 0.6", "3.03.03", 10);
        var decoded = Messages.DecodeHelloResponse(Messages.EncodeHelloResponse(plain));
        Assert.Equal(plain, decoded);
        Assert.False(decoded.SupportsBaud);

        var withBaud = plain with { CurrentBaud = 115200, StoredBaud = 921600 };
        var wire = Messages.EncodeHelloResponse(withBaud);
        Assert.Equal(Messages.EncodeHelloResponse(plain).Length + 8, wire.Length);
        decoded = Messages.DecodeHelloResponse(wire);
        Assert.Equal(withBaud, decoded);
        Assert.True(decoded.SupportsBaud);
    }

    [Fact]
    public void Read_ReplyDelayIsAnOptionalTrailingByte()
    {
        Assert.Equal(new byte[] { 3, 0x00, 0x10 }, Messages.EncodeRead(3, 4096));
        Assert.Equal(new byte[] { 3, 0x00, 0x10, 20 }, Messages.EncodeRead(3, 4096, 20));
        Assert.Equal(((byte)3, (ushort)4096), Messages.DecodeRead(Messages.EncodeRead(3, 4096, 20)));
    }

    [Fact]
    public void HelloResponse_Caps_FollowTheBaudPair_AndAreOptional()
    {
        var withBaud = new HelloResponse(1, 4096, 4352, "NXFT 0.9.5", "3.03.03", 10, 115200, 2000000);
        Assert.False(Messages.DecodeHelloResponse(Messages.EncodeHelloResponse(withBaud)).SupportsResume);

        var withCaps = withBaud with { Caps = NextCaps.Resume };
        var wire = Messages.EncodeHelloResponse(withCaps);
        Assert.Equal(Messages.EncodeHelloResponse(withBaud).Length + 1, wire.Length);
        var decoded = Messages.DecodeHelloResponse(wire);
        Assert.Equal(withCaps, decoded);
        Assert.True(decoded.SupportsResume);
    }

    [Fact]
    public void OpenRead_Offset_IsOptional()
    {
        Assert.Equal(("D:/a.bin", 0u), Messages.DecodeOpenRead(Messages.EncodePath("D:/a.bin")));
        Assert.Equal(Messages.EncodePath("D:/a.bin"), Messages.EncodeOpenRead("D:/a.bin"));
        Assert.Equal(("D:/a.bin", 413696u), Messages.DecodeOpenRead(Messages.EncodeOpenRead("D:/a.bin", 413696)));
    }

    [Fact]
    public void OpenWrite_FlagsAndOffset_AreOptional()
    {
        var plain = new OpenWriteRequest(1000, null, "C:/x.bin");
        var plainWire = Messages.EncodeOpenWrite(plain);
        Assert.Equal(plain, Messages.DecodeOpenWrite(plainWire));

        var resume = plain with { Flags = OpenWriteFlags.Resumable | OpenWriteFlags.Resume, Offset = 65536 };
        var wire = Messages.EncodeOpenWrite(resume);
        Assert.Equal(plainWire.Length + 5, wire.Length);
        Assert.Equal(resume, Messages.DecodeOpenWrite(wire));
    }
}
