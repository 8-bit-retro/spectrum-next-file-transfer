using System.Diagnostics;
using System.Threading.Channels;
using NextTransfer.Protocol;

namespace NextTransfer.Core;

public sealed class LinkException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class LinkStatistics
{
    private long _framesSent, _retries, _timeouts, _naks, _bytesSent, _bytesReceived;

    public long FramesSent => Interlocked.Read(ref _framesSent);
    public long Retries => Interlocked.Read(ref _retries);
    public long Timeouts => Interlocked.Read(ref _timeouts);
    public long Naks => Interlocked.Read(ref _naks);
    public long BytesSent => Interlocked.Read(ref _bytesSent);
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    internal void Sent(int bytes) { Interlocked.Increment(ref _framesSent); Interlocked.Add(ref _bytesSent, bytes); }
    internal void Received(int bytes) => Interlocked.Add(ref _bytesReceived, bytes);
    internal void Retry() => Interlocked.Increment(ref _retries);
    internal void Timeout() => Interlocked.Increment(ref _timeouts);
    internal void Nak() => Interlocked.Increment(ref _naks);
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

    public NextLink(Stream stream)
    {
        _stream = stream;
        _readLoop = Task.Run(ReadLoopAsync);
    }

    /// <summary>Current Next↔ESP UART rate; drives timeout calculation.</summary>
    public int Baud { get; set; } = 115200;

    public int ChunkSize { get; set; } = ProtocolConstants.DefaultChunkSize;
    public int MaxAttempts { get; init; } = 8;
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
        await _gate.WaitAsync(ct);
        try
        {
            return await ExchangeAsync(type, payload, extraTimeout ?? TimeSpan.Zero, ct);
        }
        finally
        {
            Touch();
            _gate.Release();
        }
    }

    /// <summary>Sends PING; if the Next answers with an upcall, dispatches it and replies. Returns true if an upcall ran.</summary>
    public async Task<bool> PollAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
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
            _gate.Release();
        }
    }

    private async Task<Frame> ExchangeAsync(MessageType type, ReadOnlyMemory<byte> payload, TimeSpan extra, CancellationToken ct)
    {
        if (IsFaulted)
            throw new LinkException("Link is down.");

        var seq = unchecked(++_seq);
        var wire = FrameEncoder.Encode(type, seq, payload.Span);
        var timeout = WireTime(wire.Length + ChunkSize + 32) * 2 + BaseTimeout + extra;
        var expected = type.ResponseOf();

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (attempt > 1)
                Statistics.Retry();
            var sentAt = Stopwatch.GetTimestamp();
            await SendAsync(wire, ct);

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
            wait.CancelAfter(timeout);
            try
            {
                while (true)
                {
                    var (frame, at) = await _frames.Reader.ReadAsync(wait.Token);
                    if (frame.Type == MessageType.Nak)
                    {
                        Statistics.Nak();
                        break;
                    }
                    if (frame.Seq != seq)
                        continue; // stale reply to an earlier attempt
                    if (frame.Type == MessageType.Error)
                    {
                        var error = Messages.DecodeError(frame.Payload.Span);
                        throw new ProtocolException(error.Code, error.Message);
                    }
                    if (frame.Type == expected || (type == MessageType.Ping && frame.Type.IsUpcall()))
                    {
                        Profile.Record(type, attempt, wire.Length, frame.Payload.Length + ProtocolConstants.HeaderSize + ProtocolConstants.TrailerSize,
                            sentAt, Interlocked.Read(ref _firstReadAt), at);
                        return frame;
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && !_shutdown.IsCancellationRequested)
            {
                Statistics.Timeout();
            }
            catch (ChannelClosedException ex)
            {
                throw Fault(new LinkException("Connection to the Next was lost.", ex.InnerException ?? ex));
            }
        }
        throw Fault(new LinkException($"No reply from the Next to {type} after {MaxAttempts} attempts."));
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

    private TimeSpan WireTime(int bytes) => TimeSpan.FromSeconds(bytes * 10.0 / Math.Max(Baud, 1200));

    private void Touch() => Interlocked.Exchange(ref _lastActivityTicks, Environment.TickCount64);

    private LinkException Fault(LinkException ex)
    {
        if (Interlocked.Exchange(ref _faulted, 1) == 0)
            Faulted?.Invoke(this, ex);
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
                Statistics.Received(read);
                var crcErrorsBefore = _decoder.CrcErrors;
                foreach (var frame in _decoder.Push(buffer.AsSpan(0, read)))
                    _frames.Writer.TryWrite((frame, at));
                // A corrupted reply will never be answered: treat it as a NAK so the request is retried at once.
                if (_decoder.CrcErrors != crcErrorsBefore)
                    _frames.Writer.TryWrite((new Frame(MessageType.Nak, 0, ReadOnlyMemory<byte>.Empty), at));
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
