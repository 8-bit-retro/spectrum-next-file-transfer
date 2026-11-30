using System.Diagnostics;
using System.Threading.Channels;
using NextTransfer.Protocol;

namespace NextTransfer.Core;

/// <summary>Outcome of <see cref="NextLink.ChangeBaudAsync"/>.</summary>
public enum BaudResult
{
    /// <summary>Switched, and a 4 KiB ECHO verified the new rate.</summary>
    Ok,

    /// <summary>The Next refused (old build, or a rate it does not support). The rate is unchanged.</summary>
    Rejected,

    /// <summary>The new rate did not work. The link was returned to the previous rate (or faulted if that failed too).</summary>
    Failed,
}

public sealed class LinkException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class LinkStatistics
{
    private long _framesSent, _retries, _timeouts, _naks, _nudges, _bytesSent, _bytesReceived;

    public long FramesSent => Interlocked.Read(ref _framesSent);
    public long Retries => Interlocked.Read(ref _retries);
    public long Timeouts => Interlocked.Read(ref _timeouts);
    public long Naks => Interlocked.Read(ref _naks);
    public long Nudges => Interlocked.Read(ref _nudges);
    public long BytesSent => Interlocked.Read(ref _bytesSent);
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    internal void Sent(int bytes) { Interlocked.Increment(ref _framesSent); Interlocked.Add(ref _bytesSent, bytes); }
    internal void Received(int bytes) => Interlocked.Add(ref _bytesReceived, bytes);
    internal void Retry() => Interlocked.Increment(ref _retries);
    internal void Timeout() => Interlocked.Increment(ref _timeouts);
    internal void Nak() => Interlocked.Increment(ref _naks);
    internal void Nudge() => Interlocked.Increment(ref _nudges);
}

/// <summary>
/// Request/response transport to one Next over a byte stream (TCP in practice). The PC is master: one
/// request outstanding at a time, retried with the same sequence number on timeout/NAK. Upcalls from the
/// Next arrive only as the reply to <see cref="PollAsync"/>.
/// </summary>
public sealed class NextLink : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly FrameDecoder _decoder = new();
    private readonly Channel<(Frame Frame, long At)> _frames = Channel.CreateUnbounded<(Frame, long)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _readLoop;
    private byte _seq;
    private long _lastActivityTicks = Environment.TickCount64;
    private int _faulted;
    private long _firstReadAt;   // Stopwatch ticks of the first read after the last send; 0 = none yet
    private long _lastReadAt;    // Stopwatch ticks of the latest read from the stream
    private static readonly byte[] NudgeByte = [0x00];   // not SOF: the Next drops it while hunting for a frame
    private readonly bool[] _retryWindow = new bool[StepDownWindow];
    private int _retryIndex, _retryFilled, _retryCount;

    public NextLink(Stream stream)
    {
        _stream = stream;
        _readLoop = Task.Run(ReadLoopAsync);
    }

    /// <summary>Current Next↔ESP UART rate; drives timeout calculation.</summary>
    public int Baud { get; set; } = 115200;

    /// <summary>Requests examined for the automatic step-down, and how many may need a retry before the link drops a rung (&gt; 5 %).</summary>
    public const int StepDownWindow = 64;
    public const int StepDownRetryLimit = 3;

    /// <summary>Time to wait after SET_BAUD before probing: the Next needs ESP reset-free reconfiguration plus re-entering transparent mode.</summary>
    public TimeSpan BaudSettle { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Time to let the Next's own revert timer (6 s from re-entering transparent mode) run out after a failed switch.</summary>
    public TimeSpan BaudRevertWait { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>How long to keep probing with PING at the previous rate after a failed switch before giving up on the link.</summary>
    public TimeSpan BaudRecoveryWindow { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>Automatic step-down at &gt; 5 % retried requests while above 115200.</summary>
    public bool AutoStepDown { get; set; } = true;

    /// <summary>Link-speed messages (step-down, failed switches).</summary>
    public event EventHandler<string>? Log;

    /// <summary>
    /// Wire trace for diagnostics (null = off): every send and retry, each burst read from the socket, each decoded
    /// frame, timeouts, NAKs and the fault. Called on the request and read-loop threads; keep it cheap.
    /// </summary>
    public Action<string>? Trace { get; set; }

    public int ChunkSize { get; set; } = ProtocolConstants.DefaultChunkSize;

    /// <summary>Reply delay (ms) sent with each READ (protocol §3, optional byte); null = the Next's default (0).</summary>
    public byte? ReadReplyDelay { get; set; }
    public int MaxAttempts { get; init; } = 8;

    /// <summary>
    /// First-attempt timeout (plus wire time) for READ and WRITE; null = off. Without it a bulk request waits
    /// SlowOperation (~10.8 s) before its first retry, longer than the Next's 10 s silence limit, so a reply the ESP
    /// half-delivers is never retried before the Next resets the link (status.md 6f).
    /// </summary>
    public TimeSpan? QuickRetryTimeout { get; set; }

    /// <summary>How many attempts use <see cref="QuickRetryTimeout"/> before the normal timeout applies.</summary>
    public int QuickRetryAttempts { get; set; } = 3;

    /// <summary>
    /// When a reply is awaited and nothing has arrived for this long, send one non-SOF byte (null = off). In
    /// transparent mode the ESP AT 1.2 sometimes stops flushing UART data to TCP until data arrives from the PC
    /// (status.md 6f); the byte makes it send what it holds, and the Next discards it.
    /// </summary>
    public TimeSpan? NudgeAfter { get; set; }

    /// <summary>Most nudges per attempt; after that the attempt's timeout decides.</summary>
    public int MaxNudgesPerAttempt { get; set; } = 5;
    public TimeSpan BaseTimeout { get; init; } = TimeSpan.FromMilliseconds(750);
    public LinkStatistics Statistics { get; } = new();
    public LinkProfile Profile { get; } = new();
    public bool IsFaulted => Volatile.Read(ref _faulted) != 0;
    public TimeSpan IdleTime => TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastActivityTicks));
    public long CrcErrors => _decoder.CrcErrors;

    /// <summary>Handles an upcall frame and returns the response payload (or throws ProtocolException).</summary>
    public Func<Frame, CancellationToken, Task<byte[]>>? UpcallHandler { get; set; }

    public event EventHandler<Exception>? Faulted;

    public async Task<Frame> RequestAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct = default, TimeSpan? extraTimeout = null)
    {
        await EnterAsync(ct);
        try
        {
            await StepDownIfNeededAsync(ct);
            return await ExchangeAsync(type, payload, extraTimeout ?? TimeSpan.Zero, ct);
        }
        finally
        {
            Touch();
            Leave();
        }
    }

    /// <summary>Sends PING; if the Next answers with an upcall, dispatches it and replies. Returns true if an upcall ran.</summary>
    public async Task<bool> PollAsync(CancellationToken ct = default)
    {
        await EnterAsync(ct);
        try
        {
            var reply = await ExchangeAsync(MessageType.Ping, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, ct);
            if (!reply.Type.IsUpcall())
                return false;

            var responseType = reply.Type.ResponseOf();
            byte[] payload;
            try
            {
                payload = UpcallHandler is null
                    ? throw new ProtocolException(ErrorCode.Unsupported, "No upcall handler.")
                    : await UpcallHandler(reply, ct);
            }
            catch (ProtocolException ex)
            {
                responseType = MessageType.Error;
                payload = Messages.EncodeError(ex.Code, ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                responseType = MessageType.Error;
                payload = Messages.EncodeError(ErrorCode.Io, ex.Message);
            }
            await SendAsync(FrameEncoder.Encode(responseType, reply.Seq, payload), ct);
            return true;
        }
        finally
        {
            Touch();
            Leave();
        }
    }

    private async Task<Frame> ExchangeAsync(MessageType type, ReadOnlyMemory<byte> payload, TimeSpan extra, CancellationToken ct,
        bool fault = true, int? attempts = null)
    {
        if (IsFaulted)
            throw new LinkException("Link is down.");

        var seq = unchecked(++_seq);
        var wire = FrameEncoder.Encode(type, seq, payload.Span);
        var wireTime = WireTime(wire.Length + ChunkSize + 32) * 2;
        var timeout = wireTime + BaseTimeout + extra;
        var quick = QuickRetryTimeout is { } q && type is MessageType.Read or MessageType.Write ? wireTime + q : (TimeSpan?)null;
        var expected = type.ResponseOf();
        var firstSentAt = 0L;
        var quickTimedOut = false;

        var maxAttempts = attempts ?? MaxAttempts;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (attempt > 1)
                Statistics.Retry();
            var sentAt = Stopwatch.GetTimestamp();
            if (attempt == 1)
                firstSentAt = sentAt;
            var isQuick = quick is not null && attempt <= QuickRetryAttempts;
            var attemptTimeout = isQuick ? quick!.Value : timeout;
            Trace?.Invoke($"tx {type} seq {seq} try {attempt}/{maxAttempts} {wire.Length} B, timeout {attemptTimeout.TotalMilliseconds:F0} ms{(isQuick ? " (quick)" : "")}");
            await SendAsync(wire, ct);

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
            wait.CancelAfter(attemptTimeout);
            try
            {
                while (true)
                {
                    var (frame, at) = await NextFrameAsync(type, seq, sentAt, wait.Token);
                    if (frame.Type == MessageType.Nak)
                    {
                        Trace?.Invoke($"NAK for {type} seq {seq} try {attempt}");
                        Statistics.Nak();
                        break;
                    }
                    if (frame.Seq != seq)
                    {
                        Trace?.Invoke($"stale {frame.Type} seq {frame.Seq} while waiting for {type} seq {seq}");
                        continue; // stale reply to an earlier attempt
                    }
                    if (frame.Type == MessageType.Error)
                    {
                        var error = Messages.DecodeError(frame.Payload.Span);
                        throw new ProtocolException(error.Code, error.Message);
                    }
                    if (frame.Type == expected || (type == MessageType.Ping && frame.Type.IsUpcall()))
                    {
                        Profile.Record(type, attempt, wire.Length, frame.Payload.Length + ProtocolConstants.HeaderSize + ProtocolConstants.TrailerSize,
                            sentAt, Interlocked.Read(ref _firstReadAt), at);
                        if (fault)
                            NoteRetries(attempt > 1);
                        if (quickTimedOut)
                            Log?.Invoke(this, $"{type} seq {seq}: no reply in {quick!.Value.TotalMilliseconds:F0} ms; answered on try {attempt}, " +
                                $"{Stopwatch.GetElapsedTime(firstSentAt).TotalMilliseconds:F0} ms after the first send.");
                        return frame;
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && !_shutdown.IsCancellationRequested)
            {
                Trace?.Invoke($"timeout {type} seq {seq} try {attempt} after {Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds:F0} ms");
                quickTimedOut |= isQuick;
                Statistics.Timeout();
            }
            catch (ChannelClosedException ex)
            {
                throw Fault(new LinkException("Connection to the Next was lost.", ex.InnerException ?? ex));
            }
        }
        var failure = new LinkException($"No reply from the Next to {type} after {maxAttempts} attempt(s).");
        throw fault ? Fault(failure) : failure;
    }

    /// <summary>Records whether a request needed a retry; a retried request in a 64-request window beyond the limit arms the step-down.</summary>
    private void NoteRetries(bool retried)
    {
        lock (_retryWindow)
        {
            if (_retryFilled == StepDownWindow && _retryWindow[_retryIndex])
                _retryCount--;
            _retryWindow[_retryIndex] = retried;
            if (retried)
                _retryCount++;
            _retryIndex = (_retryIndex + 1) % StepDownWindow;
            _retryFilled = Math.Min(_retryFilled + 1, StepDownWindow);
        }
    }

    private void ClearRetryWindow()
    {
        lock (_retryWindow)
        {
            Array.Clear(_retryWindow);
            _retryIndex = _retryFilled = _retryCount = 0;
        }
    }

    private bool StepDownDue()
    {
        lock (_retryWindow)
            return AutoStepDown && Baud > ProtocolConstants.BaudLadder[0] && _retryCount > StepDownRetryLimit;
    }

    /// <summary>Next rung below <paramref name="baud"/>, or the lowest rung.</summary>
    public static int RungBelow(int baud) =>
        ProtocolConstants.BaudLadder.Where(r => r < baud).DefaultIfEmpty(ProtocolConstants.BaudLadder[0]).Max();

    /// <summary>Next rung above <paramref name="baud"/>, or 0 if already at the top.</summary>
    public static int RungAbove(int baud) =>
        ProtocolConstants.BaudLadder.Where(r => r > baud).DefaultIfEmpty(0).Min();

    private async Task StepDownIfNeededAsync(CancellationToken ct)
    {
        if (!StepDownDue())
            return;
        var from = Baud;
        var to = RungBelow(from);
        Log?.Invoke(this, $"Link is retrying too many requests at {from:N0} baud; stepping down to {to:N0}.");
        ClearRetryWindow();
        var result = await ChangeBaudCoreAsync(to, ct);
        Log?.Invoke(this, result == BaudResult.Ok ? $"Link speed now {Baud:N0} baud." : $"Step-down to {to:N0} baud {result}; staying at {Baud:N0}.");
    }

    /// <summary>
    /// Switches the Next↔ESP UART rate (protocol §5) and verifies it with a 4 KiB ECHO, holding the link exclusively throughout.
    /// A failed switch is rolled back to the previous rate; the link is faulted only if that fails as well.
    /// </summary>
    public async Task<BaudResult> ChangeBaudAsync(int baud, CancellationToken ct = default)
    {
        await EnterAsync(ct);
        try
        {
            return await ChangeBaudCoreAsync(baud, ct);
        }
        finally
        {
            Touch();
            Leave();
        }
    }

    private async Task<BaudResult> ChangeBaudCoreAsync(int baud, CancellationToken ct)
    {
        var previous = Baud;
        if (baud == previous)
            return BaudResult.Ok;

        try
        {
            await ExchangeAsync(MessageType.SetBaud, Messages.EncodeU32((uint)baud), TimeSpan.Zero, ct);
        }
        catch (ProtocolException ex) when (ex.Code is ErrorCode.Unsupported or ErrorCode.BadFrame)
        {
            return BaudResult.Rejected;
        }

        Baud = baud;
        await Task.Delay(BaudSettle, ct);
        var probe = new byte[4096];
        Random.Shared.NextBytes(probe);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                var echo = await ExchangeAsync(MessageType.Echo, probe, TimeSpan.Zero, ct, fault: false, attempts: 1);
                if (echo.Payload.Span.SequenceEqual(probe))
                {
                    ClearRetryWindow();
                    return BaudResult.Ok;
                }
            }
            catch (LinkException) when (!IsFaulted) { }
            catch (ProtocolException)
            {
                // The Next could not switch and is still at the old rate (protocol §5 step 2); TCP would have let the ECHO pass.
                Baud = previous;
                ClearRetryWindow();
                Log?.Invoke(this, $"{baud:N0} baud refused by the Next; staying at {previous:N0}.");
                return BaudResult.Failed;
            }
        }

        Log?.Invoke(this, $"{baud:N0} baud did not verify; returning to {previous:N0}.");
        await RecoverAsync(previous, ct);
        return BaudResult.Failed;
    }

    /// <summary>
    /// After a failed switch: ask the Next to go back, then wait for it (or its own revert timer) and probe at the old rate.
    /// The probe is a small ECHO, not PING: a PING may be answered with an upcall, which would be lost here.
    /// </summary>
    private async Task RecoverAsync(int previous, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                await ExchangeAsync(MessageType.SetBaud, Messages.EncodeU32((uint)previous), TimeSpan.Zero, ct, fault: false, attempts: 1);
                break;
            }
            catch (LinkException) when (!IsFaulted) { }
            catch (ProtocolException) { break; }
        }

        Baud = previous;
        await Task.Delay(BaudRevertWait, ct);
        var deadline = Stopwatch.GetTimestamp() + (long)(BaudRecoveryWindow.TotalSeconds * Stopwatch.Frequency);
        var probe = new byte[16];
        Random.Shared.NextBytes(probe);
        while (true)
        {
            try
            {
                var echo = await ExchangeAsync(MessageType.Echo, probe, TimeSpan.Zero, ct, fault: false, attempts: 1);
                if (!echo.Payload.Span.SequenceEqual(probe))
                    throw Fault(new LinkException($"The Next answered the recovery probe at {previous:N0} baud with the wrong data."));
                ClearRetryWindow();
                return;
            }
            catch (ProtocolException)
            {
                // An ERROR reply still proves the Next hears us at this rate.
                ClearRetryWindow();
                return;
            }
            catch (LinkException) when (!IsFaulted && Stopwatch.GetTimestamp() < deadline) { }
            catch (LinkException ex) when (!IsFaulted)
            {
                throw Fault(new LinkException($"The Next did not answer at {previous:N0} baud after a failed speed change.", ex));
            }
        }
    }

    /// <summary>Next received frame; with <see cref="NudgeAfter"/> set, nudges the ESP while the line stays quiet.</summary>
    private async Task<(Frame Frame, long At)> NextFrameAsync(MessageType type, byte seq, long sentAt, CancellationToken wait)
    {
        if (NudgeAfter is not { } nudge || type is MessageType.SetBaud or MessageType.Echo or MessageType.Hello)
            return await _frames.Reader.ReadAsync(wait);
        var nudges = 0;
        var lastNudge = 0L;
        while (true)
        {
            if (_frames.Reader.TryRead(out var item))
                return item;
            var quietSince = Math.Max(Math.Max(sentAt, lastNudge), Interlocked.Read(ref _lastReadAt));
            var due = nudge - Stopwatch.GetElapsedTime(quietSince);
            if (due <= TimeSpan.Zero && nudges < MaxNudgesPerAttempt)
            {
                nudges++;
                Statistics.Nudge();
                Trace?.Invoke($"nudge {nudges} for {type} seq {seq}, quiet {Stopwatch.GetElapsedTime(quietSince).TotalMilliseconds:F0} ms");
                try
                {
                    await _stream.WriteAsync(NudgeByte, wait);
                    await _stream.FlushAsync(wait);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    throw Fault(new LinkException("Connection to the Next was lost.", ex));
                }
                lastNudge = Stopwatch.GetTimestamp();
                due = nudge;
            }
            if (nudges >= MaxNudgesPerAttempt)
                return await _frames.Reader.ReadAsync(wait);
            using var step = CancellationTokenSource.CreateLinkedTokenSource(wait);
            step.CancelAfter(due > TimeSpan.Zero ? due : nudge);
            try
            {
                return await _frames.Reader.ReadAsync(step.Token);
            }
            catch (OperationCanceledException) when (!wait.IsCancellationRequested)
            {
            }
        }
    }

    private async Task SendAsync(byte[] wire, CancellationToken ct)
    {
        try
        {
            Interlocked.Exchange(ref _firstReadAt, 0);
            await _stream.WriteAsync(wire, ct);
            await _stream.FlushAsync(ct);
            Statistics.Sent(wire.Length);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw Fault(new LinkException("Connection to the Next was lost.", ex));
        }
    }

    /// <summary>Takes the link exclusively; a link already disposed (torn down by a reconnect) reads as "Link is down".</summary>
    private async Task EnterAsync(CancellationToken ct)
    {
        try { await _gate.WaitAsync(ct); }
        catch (ObjectDisposedException ex) { throw new LinkException("Link is down.", ex); }
    }

    private void Leave()
    {
        try { _gate.Release(); }
        catch (ObjectDisposedException) { }   // disposed while the request ran; the request's own error stands
    }

    private TimeSpan WireTime(int bytes) => TimeSpan.FromSeconds(bytes * 10.0 / Math.Max(Baud, 1200));

    private void Touch() => Interlocked.Exchange(ref _lastActivityTicks, Environment.TickCount64);

    private LinkException Fault(LinkException ex)
    {
        if (Interlocked.Exchange(ref _faulted, 1) == 0)
        {
            Trace?.Invoke($"fault: {ex.Message}{(ex.InnerException is { } inner ? $" ({inner.GetType().Name}: {inner.Message})" : "")}");
            Faulted?.Invoke(this, ex);
        }
        return ex;
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[16384];
        Exception? error = null;
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                var read = await _stream.ReadAsync(buffer, _shutdown.Token);
                if (read == 0)
                    break;
                var at = Stopwatch.GetTimestamp();
                Interlocked.CompareExchange(ref _firstReadAt, at, 0);
                Interlocked.Exchange(ref _lastReadAt, at);
                Statistics.Received(read);
                var crcErrorsBefore = _decoder.CrcErrors;
                var frames = _decoder.Push(buffer.AsSpan(0, read));
                if (Trace is { } trace)
                    trace($"rx {read} B -> " + (frames.Count == 0 ? "no frame" : string.Join(", ", frames.Select(f => $"{f.Type} seq {f.Seq} {f.WireLength} B"))));
                foreach (var frame in frames)
                    _frames.Writer.TryWrite((frame, at));
                // A corrupted reply will never be answered: treat it as a NAK so the request is retried at once.
                if (_decoder.CrcErrors != crcErrorsBefore)
                {
                    Trace?.Invoke($"rx CRC error ({_decoder.CrcErrors - crcErrorsBefore})");
                    _frames.Writer.TryWrite((new Frame(MessageType.Nak, 0, ReadOnlyMemory<byte>.Empty), at));
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex; }
        _frames.Writer.TryComplete(error);
        if (!_shutdown.IsCancellationRequested)
            Fault(new LinkException("Connection to the Next was closed.", error));
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync();
        await _stream.DisposeAsync();
        try { await _readLoop; } catch { /* already reported */ }
        _shutdown.Dispose();
        _gate.Dispose();
    }
}
