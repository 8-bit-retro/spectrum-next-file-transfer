using System.Net;
using System.Net.Sockets;
using NextTransfer.Protocol;

namespace NextTransfer.Core;

/// <summary>One connected Next: link, handshake info, file system and idle poller.</summary>
public sealed class NextConnection : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly CancellationTokenSource _cts = new();
    private Task? _poller;

    private NextConnection(TcpClient client, NextLink link, HelloResponse info)
    {
        _client = client;
        Link = link;
        Info = info;
        RemoteEndPoint = (IPEndPoint)client.Client.RemoteEndPoint!;
        FileSystem = new NextFileSystem(link, $"Next ({RemoteEndPoint.Address})", info.SupportsResume);
    }

    public NextLink Link { get; }
    public HelloResponse Info { get; }
    public IPEndPoint RemoteEndPoint { get; }
    public NextFileSystem FileSystem { get; }

    /// <summary>The chunk size the Next accepted in HELLO: a ceiling, below which the PC may use any size (protocol §3).</summary>
    public int MaxChunk => Math.Clamp((int)Info.ChunkSize, 256, ProtocolConstants.MaxChunkSize);

    /// <summary>Sets the data chunk size for subsequent READ/WRITE requests, capped at <see cref="MaxChunk"/>; returns the size used.</summary>
    public int SetChunkSize(int chunkSize) => Link.ChunkSize = Math.Clamp(chunkSize, 256, MaxChunk);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// PING interval while a job is running, on a fixed schedule rather than after idleness (a transfer is never idle). Not zero: the
    /// Next's X key (CANCEL) is an upcall and only travels as a PING reply.
    /// </summary>
    public TimeSpan BusyPollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Minimum gap between running-state STATUS notices; the final (non-running) one is always sent.</summary>
    public TimeSpan StatusInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Set by the app while a job involving the Next runs, to keep idle PINGs out of the transfer.</summary>
    public volatile bool JobRunning;

    private long _lastStatusAt;

    /// <summary>
    /// HELLO: proposes the largest chunk so the Next's answer is its ceiling, then uses <paramref name="chunkSize"/> below it, which
    /// <see cref="SetChunkSize"/> can change later without reconnecting.
    /// </summary>
    public static async Task<NextConnection> HandshakeAsync(TcpClient client, int chunkSize, CancellationToken ct)
    {
        client.NoDelay = true;
        var link = new NextLink(client.GetStream()) { ChunkSize = ProtocolConstants.DefaultChunkSize };
        try
        {
            var reply = await link.RequestAsync(MessageType.Hello, Messages.EncodeHello(new HelloRequest(ProtocolConstants.Version, (ushort)ProtocolConstants.MaxChunkSize)), ct);
            var info = Messages.DecodeHelloResponse(reply.Payload.Span);
            if (info.Version != ProtocolConstants.Version)
                throw new ProtocolException(ErrorCode.Unsupported, $"Next speaks protocol v{info.Version}; this app speaks v{ProtocolConstants.Version}.");
            if (info.SupportsBaud)
                link.Baud = (int)info.CurrentBaud;
            var connection = new NextConnection(client, link, info);
            connection.SetChunkSize(chunkSize);
            return connection;
        }
        catch
        {
            await link.DisposeAsync();
            client.Dispose();
            throw;
        }
    }

    internal void StartPolling()
    {
        _poller = Task.Run(async () =>
        {
            var lastPoll = Environment.TickCount64;
            while (!_cts.IsCancellationRequested && !Link.IsFaulted)
            {
                try
                {
                    await Task.Delay(PollInterval, _cts.Token);
                    var due = JobRunning
                        ? Environment.TickCount64 - lastPoll >= (long)BusyPollInterval.TotalMilliseconds
                        : Link.IdleTime >= PollInterval;
                    if (due)
                    {
                        lastPoll = Environment.TickCount64;
                        // Drain all queued upcalls back-to-back.
                        while (await Link.PollAsync(_cts.Token)) { }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (LinkException) { break; }
                catch (ProtocolException) { /* Next rejected PING: ignore */ }
            }
        });
    }

    /// <summary>Sends a progress notice; failures are ignored (purely cosmetic on the Next).</summary>
    public async Task SendStatusAsync(StatusNotice notice, CancellationToken ct = default)
    {
        if (notice.State == JobStatusState.Running)
        {
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref _lastStatusAt);
            if (last != 0 && now - last < (long)StatusInterval.TotalMilliseconds)
                return;
            Interlocked.Exchange(ref _lastStatusAt, now);
        }
        try { await Link.RequestAsync(MessageType.Status, Messages.EncodeStatus(notice), ct); }
        catch (ProtocolException) { }
    }

    /// <summary>Reads (and optionally resets) the Next's request timing; null if this NXFT build has no STATS.</summary>
    public async Task<NextStats?> GetStatsAsync(bool reset, CancellationToken ct = default)
    {
        try
        {
            var reply = await Link.RequestAsync(MessageType.Stats, Messages.EncodeStatsRequest(reset), ct);
            return Messages.DecodeStats(reply.Payload.Span);
        }
        catch (ProtocolException ex) when (ex.Code is ErrorCode.Unsupported or ErrorCode.BadFrame)
        {
            return null;
        }
    }

    /// <summary>
    /// Climbs the baud ladder (protocol §5): the Next's stored rate first, then upwards from the current rate until the first
    /// failure or <paramref name="maxBaud"/>. Returns the rate in use afterwards. Does nothing if the Next has no baud support.
    /// </summary>
    public async Task<int> NegotiateBaudAsync(int maxBaud, Action<string>? log = null, CancellationToken ct = default)
    {
        if (!Info.SupportsBaud)
            return Link.Baud;

        if (Link.Baud > maxBaud)
        {
            // The cap was lowered while connected (re-probe): drop to the highest rung within it.
            var target = ProtocolConstants.BaudLadder.Where(r => r <= maxBaud).DefaultIfEmpty(ProtocolConstants.BaudLadder[0]).Max();
            var down = await Link.ChangeBaudAsync(target, ct);
            log?.Invoke($"{target:N0} baud (cap): {down}.");
            return Link.Baud;
        }

        var stored = (int)Info.StoredBaud;
        if (stored > Link.Baud && stored <= maxBaud && ProtocolConstants.BaudLadder.Contains(stored))
        {
            var result = await Link.ChangeBaudAsync(stored, ct);
            log?.Invoke($"Stored link speed {stored:N0} baud: {result}.");
            if (result == BaudResult.Ok || result == BaudResult.Rejected)
                return Link.Baud;
            maxBaud = Math.Min(maxBaud, NextLink.RungBelow(stored));   // don't climb back to the rate that just failed
        }

        while (NextLink.RungAbove(Link.Baud) is var rung && rung != 0 && rung <= maxBaud)
        {
            var result = await Link.ChangeBaudAsync(rung, ct);
            log?.Invoke($"{rung:N0} baud: {result}.");
            if (result != BaudResult.Ok)
                break;
        }
        return Link.Baud;
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        if (!Link.IsFaulted)
        {
            try
            {
                using var bye = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await Link.RequestAsync(MessageType.Bye, ReadOnlyMemory<byte>.Empty, bye.Token);
            }
            catch (Exception ex) when (ex is LinkException or ProtocolException or OperationCanceledException) { }
        }
        if (_poller is not null)
            await _poller;
        await Link.DisposeAsync();
        _client.Dispose();
        _cts.Dispose();
    }
}

/// <summary>
/// Accepts Next connections on TCP and answers discovery broadcasts on UDP. Only one Next is active at a time;
/// a new connection replaces the previous one. Port 0 = ephemeral; discovery port -1 = disabled.
/// </summary>
public sealed class NextServer(int tcpPort = ProtocolConstants.TcpPort, int discoveryPort = ProtocolConstants.DiscoveryPort) : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private UdpClient? _udp;
    private Task? _acceptLoop, _discoveryLoop;
    private NextConnection? _current;
    private NextConnection? _ready;     // _current once negotiation is done and Connected has been raised

    public int ChunkSize { get; set; } = ProtocolConstants.DefaultChunkSize;

    /// <summary>Highest UART rate the ladder may climb to; 0 or less disables negotiation (stays at the Next's start-up rate).</summary>
    public int MaxBaud { get; set; } = ProtocolConstants.BaudLadder[^1];

    /// <summary>READ reply delay (ms) applied to each new link; null = the Next's default.</summary>
    public byte? ReadReplyDelay { get; set; }

    /// <summary>Applied to each new link after the handshake (tests shorten the baud settle and revert delays here).</summary>
    public Action<NextLink>? ConfigureLink { get; set; }
    public int TcpPort { get; private set; } = tcpPort;
    public int DiscoveryPort { get; private set; } = discoveryPort;
    public NextConnection? Current => _current;

    /// <summary>Invoked before polling starts, so the handler can wire upcalls.</summary>
    public event EventHandler<NextConnection>? Connected;
    public event EventHandler<NextConnection>? Disconnected;
    public event EventHandler<string>? Log;

    public void Start()
    {
        _listener = new TcpListener(IPAddress.Any, TcpPort);
        _listener.Start();
        TcpPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);

        if (DiscoveryPort >= 0)
        {
            try
            {
                _udp = new UdpClient();
                _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
                DiscoveryPort = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
                _discoveryLoop = Task.Run(DiscoveryLoopAsync);
            }
            catch (SocketException ex)
            {
                Log?.Invoke(this, $"Discovery disabled: UDP {DiscoveryPort} unavailable ({ex.SocketErrorCode}).");
            }
        }
        Log?.Invoke(this, $"Listening on TCP {TcpPort}.");
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(_cts.Token); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            Log?.Invoke(this, $"Connection from {client.Client.RemoteEndPoint}.");
            _ = Task.Run(async () =>
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    var connection = await NextConnection.HandshakeAsync(client, ChunkSize, timeout.Token);
                    connection.Link.ReadReplyDelay = ReadReplyDelay;
                    ConfigureLink?.Invoke(connection.Link);
                    await ReplaceCurrentAsync(connection);
                    connection.Link.Faulted += (_, ex) => _ = DropAsync(connection, ex.Message);
                    connection.Link.Log += (_, line) => Log?.Invoke(this, line);
                    if (MaxBaud > ProtocolConstants.BaudLadder[0] && connection.Info.SupportsBaud)
                    {
                        Log?.Invoke(this, "Negotiating link speed…");
                        var rate = await connection.NegotiateBaudAsync(MaxBaud, line => Log?.Invoke(this, line), _cts.Token);
                        Log?.Invoke(this, $"Link speed: {rate:N0} baud.");
                    }
                    Volatile.Write(ref _ready, connection);
                    Connected?.Invoke(this, connection);
                    connection.StartPolling();
                    Log?.Invoke(this, $"Next connected: {connection.Info.AppVersion}, core {connection.Info.CoreVersion}, chunk {connection.Link.ChunkSize}.");
                }
                catch (Exception ex)
                {
                    Log?.Invoke(this, $"Handshake failed: {ex.Message}");
                    client.Dispose();
                }
            });
        }
    }

    /// <summary>
    /// For <see cref="TransferEngine.ReconnectAsync"/>: waits until a Next connection other than the one behind
    /// <paramref name="dead"/> is fully set up (handshake and baud switch done) and returns its file system.
    /// Cancellation (the engine's resume wait) throws.
    /// </summary>
    public async Task<NextFileSystem> WaitForReconnectAsync(IFileSystem dead, CancellationToken ct)
    {
        while (true)
        {
            if (Volatile.Read(ref _ready) is { Link.IsFaulted: false } c && c == Volatile.Read(ref _current) && !ReferenceEquals(c.FileSystem, dead))
                return c.FileSystem;
            await Task.Delay(100, ct);
        }
    }

    private async Task ReplaceCurrentAsync(NextConnection connection)
    {
        var old = Interlocked.Exchange(ref _current, connection);
        if (old is not null)
        {
            Disconnected?.Invoke(this, old);
            await old.DisposeAsync();
        }
    }

    private async Task DropAsync(NextConnection connection, string reason)
    {
        if (Interlocked.CompareExchange(ref _current, null, connection) != connection)
            return;
        Log?.Invoke(this, $"Next disconnected: {reason}");
        Disconnected?.Invoke(this, connection);
        await connection.DisposeAsync();
    }

    private async Task DiscoveryLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            UdpReceiveResult datagram;
            try { datagram = await _udp!.ReceiveAsync(_cts.Token); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            if (!Messages.IsDiscoveryQuery(datagram.Buffer, out _))
                continue;
            var local = LocalAddressFacing(datagram.RemoteEndPoint.Address);
            var reply = Messages.EncodeDiscoveryReply(new DiscoveryReply(ProtocolConstants.Version, local, (ushort)TcpPort, Environment.MachineName));
            try { await _udp.SendAsync(reply, datagram.RemoteEndPoint, _cts.Token); }
            catch (SocketException) { }
            Log?.Invoke(this, $"Discovery request from {datagram.RemoteEndPoint.Address}; replied with {local}:{TcpPort}.");
        }
    }

    /// <summary>The local interface address the OS would use to reach <paramref name="remote"/>.</summary>
    public static IPAddress LocalAddressFacing(IPAddress remote)
    {
        try
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            probe.Connect(remote, 9);
            return ((IPEndPoint)probe.LocalEndPoint!).Address;
        }
        catch (SocketException)
        {
            return IPAddress.Loopback;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _listener?.Stop();
        _udp?.Dispose();
        if (_acceptLoop is not null) await _acceptLoop;
        if (_discoveryLoop is not null) await _discoveryLoop;
        var current = Interlocked.Exchange(ref _current, null);
        if (current is not null)
            await current.DisposeAsync();
        _cts.Dispose();
    }
}
