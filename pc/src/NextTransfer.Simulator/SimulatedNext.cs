using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using NextTransfer.Protocol;

namespace NextTransfer.Simulator;

public sealed class SimulatorOptions
{
    /// <summary>Simulated UART rate; 0 = unthrottled.</summary>
    public int Baud { get; set; }

    /// <summary>Probability that an inbound frame is treated as corrupted (Next replies NAK).</summary>
    public double CorruptInbound { get; set; }

    /// <summary>Probability that a reply has one byte flipped on the wire.</summary>
    public double CorruptOutbound { get; set; }

    /// <summary>Probability that a reply is silently lost.</summary>
    public double DropReply { get; set; }

    public int Seed { get; set; } = 1234;
    public ushort ChunkSize { get; set; } = ProtocolConstants.DefaultChunkSize;
    public int MaxHandles { get; set; } = 4;

    /// <summary>Time the simulated ESP needs to come back after SET_BAUD (real hardware: ~2.5 s).</summary>
    public TimeSpan BaudSwitchDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Highest rate the simulated link survives; above it every inbound frame is dropped until <see cref="RevertAfter"/>. 0 = no limit.</summary>
    public int MaxBaud { get; set; }

    /// <summary>The Next's own revert timer: with no valid frame this long after a switch it returns to the previous rate (real: 6 s).</summary>
    public TimeSpan RevertAfter { get; set; } = TimeSpan.FromSeconds(6);

    /// <summary>The rate the simulated Next reports as stored in NXFT.CFG (HELLO trailer); 0 = none.</summary>
    public int StoredBaud { get; set; }

    /// <summary>Probability that an inbound frame is dropped when the link is above <see cref="DegradeAbove"/> (simulates marginal rates).</summary>
    public double DegradedDrop { get; set; }

    /// <summary>Rate above which <see cref="DegradedDrop"/> applies; 0 = never.</summary>
    public int DegradeAbove { get; set; }

    /// <summary>Rate above which the simulated Next cannot switch: it answers SET_BAUD OK, stays put, and fails the next ECHO with Io (NXFT 0.8). 0 = off.</summary>
    public int RefuseSwitchAbove { get; set; }

    /// <summary>Omit the HELLO baud trailer, like a Next build older than 0.7.</summary>
    public bool NoBaudSupport { get; set; }

    /// <summary>Omit the HELLO caps byte (no resume), like a Next build older than 0.9.6.</summary>
    public bool NoResumeSupport { get; set; }

    /// <summary>File bytes (READ replies + WRITE payloads) after which the link drops, once each; empty = never.
    /// After a drop the simulated Next reconnects after <see cref="ReconnectDelay"/>, as NXFT does after an ESP reset.</summary>
    public IReadOnlyList<long> DropLinkAfterBytes { get; set; } = [];

    /// <summary>Time before reconnecting after a simulated drop; null = never reconnect.</summary>
    public TimeSpan? ReconnectDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>READ replies (1-based, counted per connection, retries not counted) whose last <see cref="HeldTailBytes"/>
    /// bytes are withheld, as the ESP does at a Next→PC stall (status.md 6f).</summary>
    public IReadOnlyList<int> HoldReadReplyTail { get; set; } = [];

    public int HeldTailBytes { get; set; } = 12;

    /// <summary>True: the held tail goes out when the next data from the PC arrives (the ESP flushes on new traffic);
    /// false: it is lost.</summary>
    public bool ReleaseHeldTail { get; set; } = true;

    /// <summary>Files written (1-based, counted over the simulator's lifetime) whose first byte is flipped when they are
    /// closed, as an SD write error would; exercises the CRC-32 verify option.</summary>
    public IReadOnlyList<int> CorruptWrites { get; set; } = [];
}

/// <summary>
/// Behaves like NXFT.NEX on a Next: connects to the PC as a TCP client and executes requests against a folder
/// whose single-letter subfolders are the drives (root/C, root/D, root/M...).
/// </summary>
public sealed class SimulatedNext(string root, SimulatorOptions? options = null) : IAsyncDisposable
{
    private readonly SimulatorOptions _options = options ?? new SimulatorOptions();
    private int _filesWritten;
    private readonly Random _random = new((options ?? new SimulatorOptions()).Seed);
    private readonly Dictionary<byte, OpenFile> _handles = [];
    private readonly ConcurrentQueue<PendingUpcall> _upcalls = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private byte? _lastSeq;
    private byte[]? _lastReply;
    private PendingUpcall? _inFlight;
    private double _wireDebtMs;
    private long _wireClockMs;
    private int _previousBaud;
    private long _revertAtMs = -1;
    private string? _host;
    private int _port;
    private long _fileBytes;
    private int _dropsDone;
    private bool _dropNow;
    private int _readReplies;
    private byte[]? _heldTail;
    private bool _baudFailed;        // the last switch failed: the next ECHO answers ERROR Io; any request clears it   // _clock time at which a broken link reverts; -1 = link healthy

    public string Root { get; } = Path.GetFullPath(root);
    public int Baud { get; private set; } = (options ?? new SimulatorOptions()).Baud;
    public StatusNotice? LastStatus { get; private set; }
    public int RequestsHandled { get; private set; }
    public int NaksSent { get; private set; }
    public int Connections { get; private set; }

    public event EventHandler<StatusNotice>? StatusReceived;
    public event EventHandler<string>? Log;

    public async Task ConnectAsync(string host, int port, CancellationToken ct = default)
    {
        _host = host;
        _port = port;
        _client = new TcpClient { NoDelay = true };
        await _client.ConnectAsync(host, port, ct);
        _stream = _client.GetStream();
        Connections++;
        Log?.Invoke(this, $"Connected to {host}:{port}.");
    }

    /// <summary>Queues an upcall (PC_LIST, JOB, ...) to be delivered on the next PING; completes with the PC's reply.</summary>
    public Task<Frame> UpcallAsync(MessageType type, byte[] payload)
    {
        var pending = new PendingUpcall(type, payload);
        _upcalls.Enqueue(pending);
        return pending.Completion.Task;
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        try
        {
            while (await RunConnectionAsync(ct) && _options.ReconnectDelay is { } delay && !ct.IsCancellationRequested)
            {
                // Simulated ESP freeze: the Next resets the ESP and dials back in, as NXFT does.
                await Task.Delay(delay, ct);
                await ConnectAsync(_host!, _port, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }   // disposed while running
        finally
        {
            CloseAllHandles();
            foreach (var pending in _upcalls)
                pending.Completion.TrySetCanceled();
        }
    }

    /// <returns>True when the connection ended by a simulated drop.</returns>
    private async Task<bool> RunConnectionAsync(CancellationToken ct)
    {
        var stream = _stream ?? throw new InvalidOperationException("Not connected.");
        var decoder = new FrameDecoder();
        var buffer = new byte[16384];
        _lastSeq = null;
        _lastReply = null;
        _readReplies = 0;
        _heldTail = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read == 0)
                    return false;
                // Any data from the PC (a frame or a lone nudge byte) makes the ESP flush what it held.
                if (_heldTail is { } tail)
                {
                    _heldTail = null;
                    if (_options.ReleaseHeldTail)
                        await SendAsync(tail, ct, faults: false);
                    Log?.Invoke(this, $"Held READ reply tail {(_options.ReleaseHeldTail ? "released" : "lost")} ({tail.Length} B).");
                }
                foreach (var frame in decoder.Push(buffer.AsSpan(0, read)))
                {
                    await ThrottleAsync(frame.WireLength, ct);
                    if (!await HandleFrameAsync(frame, ct))
                        return false;
                    if (_dropNow)
                    {
                        _dropNow = false;
                        Log?.Invoke(this, $"Simulated link drop at {_fileBytes} file bytes.");
                        CloseAllHandles();
                        _client?.Client.Close(0);   // abortive: the PC sees the connection reset
                        _client?.Dispose();
                        return true;
                    }
                }
            }
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Counts file bytes and arms a drop (the request is executed but its reply never sent).</summary>
    private static void CorruptFirstByte(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        var b = stream.ReadByte();
        if (b < 0)
            return;
        stream.Position = 0;
        stream.WriteByte((byte)(b ^ 0xFF));
    }

    private void CountFileBytes(int n)
    {
        _fileBytes += n;
        if (_dropsDone < _options.DropLinkAfterBytes.Count && _fileBytes >= _options.DropLinkAfterBytes[_dropsDone])
        {
            _dropsDone++;
            _dropNow = true;
        }
    }

    private async Task<bool> HandleFrameAsync(Frame frame, CancellationToken ct)
    {
        if (_revertAtMs >= 0)
        {
            if (_clock.ElapsedMilliseconds < _revertAtMs)
                return true; // the rate is beyond what the line carries: nothing arrives intact
            Baud = _previousBaud;
            _revertAtMs = -1;
            Log?.Invoke(this, $"No valid frame; reverted to {Baud}.");
        }
        else if (_options.DegradeAbove > 0 && Baud > _options.DegradeAbove && _random.NextDouble() < _options.DegradedDrop)
        {
            await SendAsync(FrameEncoder.Encode(MessageType.Nak, 0, []), ct, faults: false);
            NaksSent++;
            return true;
        }

        // Reply from the PC to an upcall we delivered.
        if (_inFlight is { } inFlight && (frame.Type == inFlight.Type.ResponseOf() || frame.Type == MessageType.Error))
        {
            _inFlight = null;
            if (_upcalls.TryPeek(out var head) && head == inFlight)
                _upcalls.TryDequeue(out _);
            inFlight.Completion.TrySetResult(frame);
            return true;
        }

        if (_random.NextDouble() < _options.CorruptInbound)
        {
            NaksSent++;
            await SendAsync(FrameEncoder.Encode(MessageType.Nak, 0, []), ct, faults: false);
            return true;
        }

        byte[] reply;
        if (frame.Seq == _lastSeq && _lastReply is not null && frame.Type != MessageType.Hello)
        {
            reply = _lastReply; // idempotent retry
        }
        else
        {
            reply = Execute(frame);
            _lastSeq = frame.Seq;
            _lastReply = reply;
            RequestsHandled++;
            if (frame.Type == MessageType.Read && reply[1] == (byte)MessageType.Read.ResponseOf()
                && _options.HoldReadReplyTail.Contains(++_readReplies) && reply.Length > _options.HeldTailBytes)
            {
                if (_dropNow)
                    return true;
                _heldTail = reply[^_options.HeldTailBytes..];
                Log?.Invoke(this, $"Holding the last {_heldTail.Length} B of READ reply {_readReplies}.");
                await SendAsync(reply[..^_options.HeldTailBytes], ct, faults: false);
                return true;
            }
        }

        if (_dropNow)
            return true;   // the reply is lost with the link
        await SendAsync(reply, ct, faults: true);

        switch (frame.Type)
        {
            case MessageType.SetBaud when reply[1] != (byte)MessageType.Error:
                await Task.Delay(_options.BaudSwitchDelay, ct);
                var target = (int)Messages.DecodeU32(frame.Payload.Span);
                if (_options.RefuseSwitchAbove > 0 && target > _options.RefuseSwitchAbove)
                    _baudFailed = true;
                else if (target != Baud) // a retried SET_BAUD must not overwrite the rate to revert to
                {
                    _previousBaud = Baud;
                    Baud = target;
                    if (_options.MaxBaud > 0 && Baud > _options.MaxBaud)
                        _revertAtMs = _clock.ElapsedMilliseconds + (long)_options.RevertAfter.TotalMilliseconds;
                }
                Log?.Invoke(this, $"Baud now {Baud}.");
                break;
            case MessageType.Bye:
                return false;
        }
        return true;
    }

    private byte[] Execute(Frame frame)
    {
        var type = frame.Type;
        try
        {
            var payload = Handle(type, frame.Payload.Span, out var responseType);
            return FrameEncoder.Encode(responseType, frame.Seq, payload);
        }
        catch (ProtocolException ex)
        {
            return FrameEncoder.Encode(MessageType.Error, frame.Seq, Messages.EncodeError(ex.Code, ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var code = ex is UnauthorizedAccessException ? ErrorCode.AccessDenied : ErrorCode.Io;
            return FrameEncoder.Encode(MessageType.Error, frame.Seq, Messages.EncodeError(code, ex.Message));
        }
        finally
        {
            _baudFailed = false;   // reported by this request (if ECHO) or not at all
        }
    }

    private byte[] Handle(MessageType type, ReadOnlySpan<byte> p, out MessageType responseType)
    {
        responseType = type.ResponseOf();
        switch (type)
        {
            case MessageType.Hello:
            {
                var hello = Messages.DecodeHello(p);
                CloseAllHandles();
                var chunk = (ushort)Math.Min(hello.ChunkSize, _options.ChunkSize);
                var hello0 = new HelloResponse(ProtocolConstants.Version, chunk, ProtocolConstants.MaxPayload, "NXFT-SIM 0.1", "3.02.00", 0xFA);
                return Messages.EncodeHelloResponse(_options.NoBaudSupport
                    ? hello0
                    : hello0 with
                    {
                        CurrentBaud = (uint)(Baud > 0 ? Baud : 115200),
                        StoredBaud = (uint)_options.StoredBaud,
                        Caps = _options.NoResumeSupport ? NextCaps.None : NextCaps.Resume,
                    });
            }

            case MessageType.Ping:
                if (_upcalls.TryPeek(out var upcall))
                {
                    _inFlight = upcall;
                    responseType = upcall.Type;
                    return upcall.Payload;
                }
                return [];

            case MessageType.Drives:
                return Messages.EncodeDrives(Directory.GetDirectories(Root)
                    .Select(Path.GetFileName)
                    .Where(n => n is { Length: 1 } && char.IsAsciiLetter(n[0]))
                    .Select(n => new DriveRecord(char.ToUpperInvariant(n![0]), n[0] is 'M' or 'm' ? DriveFlags.RamDrive : DriveFlags.Removable, 4 * 1024 * 1024, 2 * 1024 * 1024, $"SIM-{n}"))
                    .OrderBy(d => d.Letter)
                    .ToList());

            case MessageType.List:
            {
                var (offset, path) = Messages.DecodeListRequest(p);
                var dir = Resolve(path);
                if (!Directory.Exists(dir))
                    throw new ProtocolException(ErrorCode.NotFound, "No such folder");
                var entries = new DirectoryInfo(dir).EnumerateFileSystemInfos()
                    .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(ToEntry)
                    .ToList();
                return Messages.EncodeListPage(entries, offset, out _);
            }

            case MessageType.Stat:
            {
                var full = Resolve(Messages.DecodePath(p));
                FileSystemInfo info = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
                if (!info.Exists)
                    throw new ProtocolException(ErrorCode.NotFound, "Not found");
                return Messages.EncodeEntry(ToEntry(info));
            }

            case MessageType.MkDir:
            {
                var full = Resolve(Messages.DecodePath(p));
                if (Directory.Exists(full) || File.Exists(full))
                    throw new ProtocolException(ErrorCode.Exists, "Exists");
                if (!Directory.Exists(Path.GetDirectoryName(full)))
                    throw new ProtocolException(ErrorCode.NotFound, "Parent missing");
                Directory.CreateDirectory(full);
                return [];
            }

            case MessageType.Delete:
            {
                var full = Resolve(Messages.DecodePath(p));
                if (!File.Exists(full))
                    throw new ProtocolException(ErrorCode.NotFound, "Not found");
                if (_handles.Values.Any(h => h.Path == full))
                    throw new ProtocolException(ErrorCode.Busy, "File is open");
                File.Delete(full);
                return [];
            }

            case MessageType.RmDir:
            {
                var full = Resolve(Messages.DecodePath(p));
                if (!Directory.Exists(full))
                    throw new ProtocolException(ErrorCode.NotFound, "Not found");
                if (Directory.EnumerateFileSystemEntries(full).Any())
                    throw new ProtocolException(ErrorCode.NotEmpty, "Not empty");
                Directory.Delete(full);
                return [];
            }

            case MessageType.Rename:
            {
                var (from, to) = Messages.DecodeRename(p);
                if (char.ToUpperInvariant(from[0]) != char.ToUpperInvariant(to[0]))
                    throw new ProtocolException(ErrorCode.Unsupported, "Cross-drive rename");
                string src = Resolve(from), dst = Resolve(to);
                if (File.Exists(dst) || Directory.Exists(dst))
                    throw new ProtocolException(ErrorCode.Exists, "Exists");
                if (Directory.Exists(src)) Directory.Move(src, dst);
                else if (File.Exists(src)) File.Move(src, dst);
                else throw new ProtocolException(ErrorCode.NotFound, "Not found");
                return [];
            }

            case MessageType.OpenRead:
            {
                var (path, offset) = Messages.DecodeOpenRead(p);
                var full = Resolve(path);
                if (!File.Exists(full))
                    throw new ProtocolException(ErrorCode.NotFound, "Not found");
                var stream = File.OpenRead(full);
                if (!_options.NoResumeSupport)   // an old Next ignores the offset
                    stream.Position = Math.Min(offset, stream.Length);
                var handle = AllocateHandle(new OpenFile(full, stream, Writing: false, null));
                return Messages.EncodeOpenReadResponse(handle, (uint)new FileInfo(full).Length);
            }

            case MessageType.Read:
            {
                var (handle, length) = Messages.DecodeRead(p);
                var file = GetHandle(handle, writing: false);
                var data = new byte[Math.Min((int)length, ProtocolConstants.MaxPayload)];
                var n = file.Stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
                CountFileBytes(n);
                return data.AsSpan(0, n).ToArray();
            }

            case MessageType.OpenWrite:
            {
                var request = Messages.DecodeOpenWrite(p);
                var full = Resolve(request.Path);
                if (Directory.Exists(full))
                    throw new ProtocolException(ErrorCode.Exists, "A folder has that name");
                if (!Directory.Exists(Path.GetDirectoryName(full)))
                    throw new ProtocolException(ErrorCode.NotFound, "Parent missing");
                var flags = _options.NoResumeSupport ? OpenWriteFlags.None : request.Flags;
                FileStream stream;
                if (flags.HasFlag(OpenWriteFlags.Resume))
                {
                    if (!File.Exists(full) || new FileInfo(full).Length < request.Offset)
                        throw new ProtocolException(ErrorCode.BadPath, "Nothing to resume");
                    stream = new FileStream(full, FileMode.Open, FileAccess.Write) { Position = request.Offset };
                }
                else
                    stream = new FileStream(full, FileMode.Create, FileAccess.Write);
                return Messages.EncodeU8(AllocateHandle(new OpenFile(full, stream, Writing: true, request.Modified,
                    Keep: flags.HasFlag(OpenWriteFlags.Resumable))));
            }

            case MessageType.Write:
            {
                var (handle, data) = Messages.DecodeWrite(p);
                GetHandle(handle, writing: true).Stream.Write(data);
                CountFileBytes(data.Length);
                return Messages.EncodeU16((ushort)data.Length);
            }

            case MessageType.Close:
            {
                var (handle, mode) = Messages.DecodeClose(p);
                var file = GetHandle(handle, writing: null);
                _handles.Remove(handle);
                file.Stream.Dispose();
                if (file.Writing)
                {
                    if (mode == CloseMode.Abort)
                        File.Delete(file.Path);
                    else
                    {
                        if (_options.CorruptWrites.Contains(++_filesWritten))
                            CorruptFirstByte(file.Path);
                        if (file.Modified is { } m)
                            File.SetLastWriteTime(file.Path, m);
                    }
                }
                return [];
            }

            case MessageType.Crc32:
            {
                var full = Resolve(Messages.DecodePath(p));
                if (!File.Exists(full))
                    throw new ProtocolException(ErrorCode.NotFound, "Not found");
                return Messages.EncodeU32(Protocol.Crc32.Compute(File.ReadAllBytes(full)));
            }

            case MessageType.SetBaud:
            {
                if (_options.NoBaudSupport)
                    throw new ProtocolException(ErrorCode.Unsupported, "SET_BAUD not supported");
                var baud = Messages.DecodeU32(p);
                if (!ProtocolConstants.BaudLadder.Contains((int)baud))
                    throw new ProtocolException(ErrorCode.Unsupported, $"Unsupported rate {baud}");
                return [];
            }

            case MessageType.Echo:
                if (_baudFailed)
                    throw new ProtocolException(ErrorCode.Io, "Baud change failed");
                return p.ToArray();

            case MessageType.Status:
            {
                var status = Messages.DecodeStatus(p);
                LastStatus = status;
                StatusReceived?.Invoke(this, status);
                return [];
            }

            case MessageType.Bye:
                return [];

            case MessageType.Stats:
                return Messages.EncodeStats(new NextStats(50, 312, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

            default:
                throw new ProtocolException(ErrorCode.Unsupported, $"Unknown request 0x{(byte)type:X2}");
        }
    }

    private string Resolve(string nextPath)
    {
        if (nextPath.Length < 3 || nextPath[1] != ':' || nextPath[2] != '/' || !char.IsAsciiLetter(nextPath[0]))
            throw new ProtocolException(ErrorCode.BadPath, $"Bad path '{nextPath}'");
        var parts = nextPath[3..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(s => s is "." or ".." || s.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) >= 0))
            throw new ProtocolException(ErrorCode.BadPath, $"Bad path '{nextPath}'");
        var driveDir = Path.Combine(Root, char.ToUpperInvariant(nextPath[0]).ToString());
        if (!Directory.Exists(driveDir))
            throw new ProtocolException(ErrorCode.NotFound, $"No drive {nextPath[0]}:");
        return Path.Combine([driveDir, .. parts]);
    }

    private static DirEntry ToEntry(FileSystemInfo info)
    {
        var attr = info is DirectoryInfo ? FatAttributes.Directory : FatAttributes.Archive;
        if (info.Attributes.HasFlag(FileAttributes.ReadOnly)) attr |= FatAttributes.ReadOnly;
        if (info.Attributes.HasFlag(FileAttributes.Hidden)) attr |= FatAttributes.Hidden;
        return new DirEntry(info.Name, attr, info is FileInfo f ? f.Length : 0, info.LastWriteTime);
    }

    private byte AllocateHandle(OpenFile file)
    {
        if (_handles.Count >= _options.MaxHandles)
        {
            file.Stream.Dispose();
            throw new ProtocolException(ErrorCode.Busy, "Too many open files");
        }
        byte handle = 1;
        while (_handles.ContainsKey(handle))
            handle++;
        _handles[handle] = file;
        return handle;
    }

    private OpenFile GetHandle(byte handle, bool? writing)
    {
        if (!_handles.TryGetValue(handle, out var file) || (writing is { } w && file.Writing != w))
            throw new ProtocolException(ErrorCode.BadHandle, $"Bad handle {handle}");
        return file;
    }

    private void CloseAllHandles()
    {
        foreach (var file in _handles.Values)
        {
            file.Stream.Dispose();
            if (file.Writing && !file.Keep)   // a resumable write survives the link loss (NXFT 0.9.6)
                File.Delete(file.Path);
        }
        _handles.Clear();
    }

    private async Task SendAsync(byte[] wire, CancellationToken ct, bool faults)
    {
        if (faults && _random.NextDouble() < _options.DropReply)
            return;
        if (faults && _random.NextDouble() < _options.CorruptOutbound)
        {
            wire = (byte[])wire.Clone();
            wire[_random.Next(1, wire.Length)] ^= (byte)(1 << _random.Next(8));
        }
        await ThrottleAsync(wire.Length, ct);
        await _stream!.WriteAsync(wire, ct);
    }

    /// <summary>Accumulates simulated wire time and sleeps only in ≥20 ms slices (Windows timer granularity).</summary>
    private async Task ThrottleAsync(int bytes, CancellationToken ct)
    {
        if (Baud <= 0)
            return;
        var now = _clock.ElapsedMilliseconds;
        _wireDebtMs = Math.Max(0, _wireDebtMs - (now - _wireClockMs)) + bytes * 10_000.0 / Baud;
        _wireClockMs = now;
        if (_wireDebtMs >= 20)
        {
            var wait = (int)_wireDebtMs;
            await Task.Delay(wait, ct);
            _wireDebtMs -= _clock.ElapsedMilliseconds - _wireClockMs;
            _wireClockMs = _clock.ElapsedMilliseconds;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_stream is not null)
            await _stream.DisposeAsync();
        _client?.Dispose();
        CloseAllHandles();
    }

    private sealed record OpenFile(string Path, FileStream Stream, bool Writing, DateTime? Modified, bool Keep = false);

    private sealed class PendingUpcall(MessageType type, byte[] payload)
    {
        public MessageType Type { get; } = type;
        public byte[] Payload { get; } = payload;
        public TaskCompletionSource<Frame> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
