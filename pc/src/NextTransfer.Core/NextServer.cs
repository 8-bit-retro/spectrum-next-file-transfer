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
        FileSystem = new NextFileSystem(link, $"Next ({RemoteEndPoint.Address})");
    }

    public NextLink Link { get; }
    public HelloResponse Info { get; }
    public IPEndPoint RemoteEndPoint { get; }
    public NextFileSystem FileSystem { get; }
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    public static async Task<NextConnection> HandshakeAsync(TcpClient client, int chunkSize, CancellationToken ct)
    {
        client.NoDelay = true;
        var link = new NextLink(client.GetStream()) { ChunkSize = ProtocolConstants.DefaultChunkSize };
        try
        {
            var reply = await link.RequestAsync(MessageType.Hello, Messages.EncodeHello(new HelloRequest(ProtocolConstants.Version, (ushort)chunkSize)), ct);
            var info = Messages.DecodeHelloResponse(reply.Payload.Span);
            if (info.Version != ProtocolConstants.Version)
                throw new ProtocolException(ErrorCode.Unsupported, $"Next speaks protocol v{info.Version}; this app speaks v{ProtocolConstants.Version}.");
            link.ChunkSize = Math.Clamp((int)info.ChunkSize, 256, ProtocolConstants.MaxChunkSize);
            return new NextConnection(client, link, info);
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
            while (!_cts.IsCancellationRequested && !Link.IsFaulted)
            {
                try
                {
                    await Task.Delay(PollInterval, _cts.Token);
                    if (Link.IdleTime >= PollInterval)
                    {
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

    public async Task<bool> SetBaudAsync(int baud, CancellationToken ct = default)
    {
        await Link.RequestAsync(MessageType.SetBaud, Messages.EncodeU32((uint)baud), ct);
        Link.Baud = baud;
        await Task.Delay(TimeSpan.FromSeconds(3), ct);
        var probe = new byte[4096];
        Random.Shared.NextBytes(probe);
        try
        {
            var echo = await Link.RequestAsync(MessageType.Echo, probe, ct);
            return echo.Payload.Span.SequenceEqual(probe);
        }
        catch (LinkException)
        {
            return false;
        }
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

    public int ChunkSize { get; set; } = ProtocolConstants.DefaultChunkSize;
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
                    await ReplaceCurrentAsync(connection);
                    connection.Link.Faulted += (_, ex) => _ = DropAsync(connection, ex.Message);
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
