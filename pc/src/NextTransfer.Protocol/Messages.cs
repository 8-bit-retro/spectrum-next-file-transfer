using System.Net;

namespace NextTransfer.Protocol;

public static class FatTime
{
    public static (ushort Date, ushort Time) Encode(DateTime? value)
    {
        if (value is not { } dt || dt.Year < 1980)
            return (0, 0);
        if (dt.Year > 2107)
            dt = new DateTime(2107, 12, 31, 23, 59, 58);
        var date = (ushort)(((dt.Year - 1980) << 9) | (dt.Month << 5) | dt.Day);
        var time = (ushort)((dt.Hour << 11) | (dt.Minute << 5) | (dt.Second / 2));
        return (date, time);
    }

    public static DateTime? Decode(ushort date, ushort time)
    {
        if (date == 0)
            return null;
        int year = 1980 + (date >> 9), month = (date >> 5) & 0x0F, day = date & 0x1F;
        int hour = time >> 11, minute = (time >> 5) & 0x3F, second = (time & 0x1F) * 2;
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59)
            return null;
        return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local);
    }
}

public sealed record DirEntry(string Name, FatAttributes Attributes, long Size, DateTime? Modified)
{
    public bool IsDirectory => Attributes.HasFlag(FatAttributes.Directory);

    public void Write(PayloadWriter w)
    {
        var (date, time) = FatTime.Encode(Modified);
        w.U8((byte)Attributes).U32((uint)Math.Clamp(Size, 0, uint.MaxValue)).U16(date).U16(time).Str(Name);
    }

    public int WireLength => 9 + 1 + PayloadWriter.WireLength(Name);

    public static DirEntry Read(ref PayloadReader r)
    {
        var attr = (FatAttributes)r.U8();
        var size = r.U32();
        var date = r.U16();
        var time = r.U16();
        return new DirEntry(r.Str(), attr, size, FatTime.Decode(date, time));
    }
}

public sealed record DriveRecord(char Letter, DriveFlags Flags, uint TotalKiB, uint FreeKiB, string Label)
{
    public string Root => $"{Letter}:/";
}

public sealed record HelloRequest(byte Version, ushort ChunkSize);

/// <summary>HELLO reply. <paramref name="CurrentBaud"/> / <paramref name="StoredBaud"/> are the optional phase 6 trailer (0 = absent, i.e. no baud support);
/// <paramref name="Caps"/> follows them (phase 6f; absent = none).</summary>
public sealed record HelloResponse(byte Version, ushort ChunkSize, ushort MaxPayload, string AppVersion, string CoreVersion, byte MachineId,
    uint CurrentBaud = 0, uint StoredBaud = 0, NextCaps Caps = NextCaps.None)
{
    public bool SupportsBaud => CurrentBaud != 0;
    public bool SupportsResume => (Caps & NextCaps.Resume) != 0;
}

public sealed record ListPage(bool More, IReadOnlyList<DirEntry> Entries);

/// <param name="Flags">Optional trailer (phase 6f): sent with <paramref name="Offset"/> only when not <see cref="OpenWriteFlags.None"/>.</param>
public sealed record OpenWriteRequest(uint Size, DateTime? Modified, string Path, OpenWriteFlags Flags = OpenWriteFlags.None, uint Offset = 0);

public sealed record StatusNotice(ushort JobId, ushort FilesDone, ushort FilesTotal, uint BytesDone, uint BytesTotal, string Name,
    JobStatusState State = JobStatusState.Running);

public sealed record JobRequest(JobOperation Operation, Side Source, Side Destination, string DestinationDir, IReadOnlyList<string> Paths,
    JobConflictPolicy Conflict = JobConflictPolicy.Ask);

public sealed record ErrorPayload(ErrorCode Code, string Message);

/// <summary>
/// STATS reply (phase 6): the Next's request timing in raster-line ticks (<see cref="TicksPerSecond"/>), see protocol.md §3.
/// </summary>
public sealed record NextStats(byte Fps, ushort LinesPerFrame, uint Requests, uint Rx, uint Gap, uint Work, uint Sd, uint Tx, uint Ui,
    uint BytesIn, uint BytesOut, ushort CrcErrors, ushort Retries)
{
    public double TicksPerSecond => (double)Fps * LinesPerFrame;
    public TimeSpan ToTime(uint ticks) => TimeSpan.FromSeconds(TicksPerSecond > 0 ? ticks / TicksPerSecond : 0);
}

public sealed record DiscoveryReply(byte Version, IPAddress Address, ushort Port, string HostName);

/// <summary>Encoders and decoders for every payload defined in docs/protocol.md.</summary>
public static class Messages
{
    // --- HELLO ---
    public static byte[] EncodeHello(HelloRequest m) => new PayloadWriter().U8(m.Version).U16(m.ChunkSize).ToArray();

    public static HelloRequest DecodeHello(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        return new HelloRequest(r.U8(), r.U16());
    }

    public static byte[] EncodeHelloResponse(HelloResponse m) =>
        EncodeHelloTrailer(new PayloadWriter().U8(m.Version).U16(m.ChunkSize).U16(m.MaxPayload).Str(m.AppVersion).Str(m.CoreVersion).U8(m.MachineId), m);

    // The caps byte can only follow the baud pair: a Next with caps always sends both.
    private static byte[] EncodeHelloTrailer(PayloadWriter w, HelloResponse m) =>
        (m.CurrentBaud != 0 ? (m.Caps != NextCaps.None ? w.U32(m.CurrentBaud).U32(m.StoredBaud).U8((byte)m.Caps) : w.U32(m.CurrentBaud).U32(m.StoredBaud)) : w).ToArray();

    public static HelloResponse DecodeHelloResponse(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        var response = new HelloResponse(r.U8(), r.U16(), r.U16(), r.Str(), r.Str(), r.U8());
        if (r.Remaining < 8)
            return response;
        response = response with { CurrentBaud = r.U32(), StoredBaud = r.U32() };
        return r.Remaining >= 1 ? response with { Caps = (NextCaps)r.U8() } : response;
    }

    // --- DRIVES / PC_DRIVES ---
    public static byte[] EncodeDrives(IReadOnlyList<DriveRecord> drives)
    {
        var w = new PayloadWriter().U8((byte)drives.Count);
        foreach (var d in drives)
            w.U8((byte)d.Letter).U8((byte)d.Flags).U32(d.TotalKiB).U32(d.FreeKiB).Str(d.Label);
        return w.ToArray();
    }

    public static IReadOnlyList<DriveRecord> DecodeDrives(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        var count = r.U8();
        var list = new List<DriveRecord>(count);
        for (var i = 0; i < count; i++)
            list.Add(new DriveRecord((char)r.U8(), (DriveFlags)r.U8(), r.U32(), r.U32(), r.Str()));
        return list;
    }

    // --- LIST / PC_LIST ---
    public static byte[] EncodeListRequest(ushort offset, string path) => new PayloadWriter().U16(offset).Str(path).ToArray();

    public static (ushort Offset, string Path) DecodeListRequest(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        return (r.U16(), r.Str());
    }

    /// <summary>Packs entries starting at <paramref name="offset"/> into one page that fits MaxPayload.</summary>
    public static byte[] EncodeListPage(IReadOnlyList<DirEntry> all, int offset, out int packed)
    {
        var budget = ProtocolConstants.MaxPayload - 2;
        var entries = new List<DirEntry>();
        for (var i = offset; i < all.Count && entries.Count < 255; i++)
        {
            var size = all[i].WireLength;
            if (size > budget)
                break;
            budget -= size;
            entries.Add(all[i]);
        }
        packed = entries.Count;
        var more = offset + packed < all.Count;
        var w = new PayloadWriter().U8(more ? (byte)1 : (byte)0).U8((byte)entries.Count);
        foreach (var e in entries)
            e.Write(w);
        return w.ToArray();
    }

    public static ListPage DecodeListPage(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        var more = r.U8() != 0;
        var count = r.U8();
        var list = new List<DirEntry>(count);
        for (var i = 0; i < count; i++)
            list.Add(DirEntry.Read(ref r));
        return new ListPage(more, list);
    }

    // --- STAT ---
    public static byte[] EncodeEntry(DirEntry entry)
    {
        var w = new PayloadWriter();
        entry.Write(w);
        return w.ToArray();
    }

    public static DirEntry DecodeEntry(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        return DirEntry.Read(ref r);
    }

    // --- Single-path requests (STAT, MKDIR, DELETE, RMDIR, OPEN_READ, CRC32) ---
    public static byte[] EncodePath(string path) => new PayloadWriter().Str(path).ToArray();

    public static string DecodePath(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        return r.Str();
    }

    // --- RENAME ---
    public static byte[] EncodeRename(string from, string to) => new PayloadWriter().Str(from).Str(to).ToArray();

    public static (string From, string To) DecodeRename(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        return (r.Str(), r.Str());
    }

    // --- OPEN_READ ---
    /// <param name="offset">Optional (phase 6f, only to a Next with <see cref="NextCaps.Resume"/>): start reading here.</param>
    public static byte[] EncodeOpenRead(string path, uint? offset = null)
    {
        var w = new PayloadWriter().Str(path);
        if (offset is { } o)
            w.U32(o);
        return w.ToArray();
    }

    public static (string Path, uint Offset) DecodeOpenRead(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        var path = r.Str();
        return (path, r.Remaining >= 4 ? r.U32() : 0);
    }

    // --- OPEN_READ response ---
    public static byte[] EncodeOpenReadResponse(byte handle, uint size) => new PayloadWriter().U8(handle).U32(size).ToArray();

    public static (byte Handle, uint Size) DecodeOpenReadResponse(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        return (r.U8(), r.U32());
    }

    // --- READ ---
    /// <param name="replyDelayMs">Optional trailing byte (6d): the Next waits this long before sending the reply; null omits it
    /// (the Next then uses its default, 0). Works around ESP passthrough wedging when replies follow requests too closely.</param>
    public static byte[] EncodeRead(byte handle, ushort length, byte? replyDelayMs = null)
    {
        var w = new PayloadWriter().U8(handle).U16(length);
        if (replyDelayMs is { } d)
            w.U8(d);
        return w.ToArray();
    }

    public static (byte Handle, ushort Length) DecodeRead(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        return (r.U8(), r.U16());
    }

    // --- OPEN_WRITE ---
    public static byte[] EncodeOpenWrite(OpenWriteRequest m)
    {
        var (date, time) = FatTime.Encode(m.Modified);
        var w = new PayloadWriter().U32(m.Size).U16(date).U16(time).Str(m.Path);
        if (m.Flags != OpenWriteFlags.None)
            w.U8((byte)m.Flags).U32(m.Offset);
        return w.ToArray();
    }

    public static OpenWriteRequest DecodeOpenWrite(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        var size = r.U32();
        var date = r.U16();
        var time = r.U16();
        var request = new OpenWriteRequest(size, FatTime.Decode(date, time), r.Str());
        return r.Remaining >= 5 ? request with { Flags = (OpenWriteFlags)r.U8(), Offset = r.U32() } : request;
    }

    // --- WRITE ---
    public static byte[] EncodeWrite(byte handle, ReadOnlySpan<byte> data) => new PayloadWriter().U8(handle).Bytes(data).ToArray();

    public static (byte Handle, byte[] Data) DecodeWrite(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        return (r.U8(), r.Rest().ToArray());
    }

    // --- CLOSE ---
    public static byte[] EncodeClose(byte handle, CloseMode mode) => [handle, (byte)mode];

    public static (byte Handle, CloseMode Mode) DecodeClose(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        return (r.U8(), (CloseMode)r.U8());
    }

    // --- Scalars ---
    public static byte[] EncodeU8(byte value) => [value];
    public static byte[] EncodeU16(ushort value) => new PayloadWriter().U16(value).ToArray();
    public static byte[] EncodeU32(uint value) => new PayloadWriter().U32(value).ToArray();

    public static byte DecodeU8(ReadOnlySpan<byte> p) => new PayloadReader(p).U8();
    public static ushort DecodeU16(ReadOnlySpan<byte> p) => new PayloadReader(p).U16();
    public static uint DecodeU32(ReadOnlySpan<byte> p) => new PayloadReader(p).U32();

    // --- STATS ---
    public const byte StatsVersion = 1;

    public static byte[] EncodeStatsRequest(bool reset) => [(byte)(reset ? 1 : 0)];

    public static bool DecodeStatsRequest(ReadOnlySpan<byte> p) => p.Length > 0 && (p[0] & 1) != 0;

    public static byte[] EncodeStats(NextStats m) =>
        new PayloadWriter().U8(StatsVersion).U8(m.Fps).U16(m.LinesPerFrame).U32(m.Requests).U32(m.Rx).U32(m.Gap).U32(m.Work)
            .U32(m.Sd).U32(m.Tx).U32(m.Ui).U32(m.BytesIn).U32(m.BytesOut).U16(m.CrcErrors).U16(m.Retries).ToArray();

    public static NextStats DecodeStats(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        var version = r.U8();
        if (version != StatsVersion)
            throw new ProtocolException(ErrorCode.Unsupported, $"STATS version {version} not understood.");
        return new NextStats(r.U8(), r.U16(), r.U32(), r.U32(), r.U32(), r.U32(), r.U32(), r.U32(), r.U32(), r.U32(), r.U32(), r.U16(), r.U16());
    }

    // --- STATUS ---
    public static byte[] EncodeStatus(StatusNotice m) =>
        new PayloadWriter().U16(m.JobId).U16(m.FilesDone).U16(m.FilesTotal).U32(m.BytesDone).U32(m.BytesTotal).Str(Truncate(m.Name)).U8((byte)m.State).ToArray();

    public static StatusNotice DecodeStatus(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        var notice = new StatusNotice(r.U16(), r.U16(), r.U16(), r.U32(), r.U32(), r.Str());
        return r.Remaining > 0 ? notice with { State = (JobStatusState)r.U8() } : notice;
    }

    // --- JOB upcall ---
    public static byte[] EncodeJob(JobRequest m)
    {
        var w = new PayloadWriter().U8((byte)m.Operation).U8((byte)m.Source).U8((byte)m.Destination).Str(m.DestinationDir).U8((byte)m.Paths.Count);
        foreach (var path in m.Paths)
            w.Str(path);
        return w.U8((byte)m.Conflict).ToArray();
    }

    public static JobRequest DecodeJob(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        var op = (JobOperation)r.U8();
        var src = (Side)r.U8();
        var dst = (Side)r.U8();
        var dir = r.Str();
        var count = r.U8();
        var paths = new List<string>(count);
        for (var i = 0; i < count; i++)
            paths.Add(r.Str());
        var conflict = r.Remaining > 0 ? (JobConflictPolicy)r.U8() : JobConflictPolicy.Ask;
        return new JobRequest(op, src, dst, dir, paths, conflict);
    }

    // --- ERROR ---
    public static byte[] EncodeError(ErrorCode code, string message) => new PayloadWriter().U8((byte)code).Str(Truncate(message)).ToArray();

    public static ErrorPayload DecodeError(ReadOnlySpan<byte> p)
    {
        var r = new PayloadReader(p);
        var code = (ErrorCode)r.U8();
        return new ErrorPayload(code, r.Remaining > 0 ? r.Str() : string.Empty);
    }

    // --- Discovery (UDP) ---
    private static readonly byte[] DiscoveryQueryMagic = "NXFT?"u8.ToArray();
    private static readonly byte[] DiscoveryReplyMagic = "NXFT!"u8.ToArray();

    public static byte[] EncodeDiscoveryQuery() => [.. DiscoveryQueryMagic, ProtocolConstants.Version];

    public static bool IsDiscoveryQuery(ReadOnlySpan<byte> datagram, out byte version)
    {
        version = 0;
        if (datagram.Length < 6 || !datagram[..5].SequenceEqual(DiscoveryQueryMagic))
            return false;
        version = datagram[5];
        return true;
    }

    public static byte[] EncodeDiscoveryReply(DiscoveryReply m)
    {
        var ip = m.Address.MapToIPv4().GetAddressBytes();
        return new PayloadWriter().Bytes(DiscoveryReplyMagic).U8(m.Version).Bytes(ip).U16(m.Port).Str(Truncate(m.HostName)).ToArray();
    }

    public static DiscoveryReply? DecodeDiscoveryReply(ReadOnlySpan<byte> datagram)
    {
        if (datagram.Length < 13 || !datagram[..5].SequenceEqual(DiscoveryReplyMagic))
            return null;
        var r = new PayloadReader(datagram[5..]);
        var version = r.U8();
        var ip = new IPAddress(r.Bytes(4));
        return new DiscoveryReply(version, ip, r.U16(), r.Str());
    }

    private static string Truncate(string value) =>
        value.Length > ProtocolConstants.MaxStringLength ? value[..ProtocolConstants.MaxStringLength] : value;
}
