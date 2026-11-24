using System.Net;
using System.Net.Sockets;
using NextTransfer.Protocol;
using NextTransfer.Simulator;

// Usage: NextTransfer.Simulator [--root DIR] [--host HOST | --discover] [--port N] [--baud N]
//                               [--corrupt P] [--drop P] [--chunk N] [--max-baud N] [--stored-baud N]
//                               [--refuse-above N]
var root = Path.Combine(Path.GetTempPath(), "nxft-sim");
string? host = "127.0.0.1";
var port = ProtocolConstants.TcpPort;
var options = new SimulatorOptions { Baud = 115200 };

for (var i = 0; i < args.Length; i++)
{
    string Next() => args[++i];
    switch (args[i])
    {
        case "--root": root = Next(); break;
        case "--host": host = Next(); break;
        case "--discover": host = null; break;
        case "--port": port = int.Parse(Next()); break;
        case "--baud": options.Baud = int.Parse(Next()); break;
        case "--max-baud": options.MaxBaud = int.Parse(Next()); break;
        case "--stored-baud": options.StoredBaud = int.Parse(Next()); break;
        case "--refuse-above": options.RefuseSwitchAbove = int.Parse(Next()); break;
        case "--corrupt": options.CorruptInbound = options.CorruptOutbound = double.Parse(Next()); break;
        case "--drop": options.DropReply = double.Parse(Next()); break;
        case "--chunk": options.ChunkSize = ushort.Parse(Next()); break;
        case "--hold-tail": options.HoldReadReplyTail = [.. Next().Split(',').Select(int.Parse)]; break;
        case "--lose-tail": options.ReleaseHeldTail = false; break;
        case "--corrupt-write": options.CorruptWrites = [.. Next().Split(',').Select(int.Parse)]; break;
        default:
            Console.Error.WriteLine($"Unknown argument {args[i]}");
            return 2;
    }
}

SeedRoot(root);

if (host is null)
{
    Console.WriteLine("Broadcasting discovery request...");
    using var udp = new UdpClient { EnableBroadcast = true };
    await udp.SendAsync(Messages.EncodeDiscoveryQuery(), new IPEndPoint(IPAddress.Broadcast, ProtocolConstants.DiscoveryPort));
    using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    var datagram = await udp.ReceiveAsync(wait.Token);
    var reply = Messages.DecodeDiscoveryReply(datagram.Buffer) ?? throw new InvalidOperationException("Bad discovery reply.");
    Console.WriteLine($"Found {reply.HostName} at {reply.Address}:{reply.Port}");
    host = reply.Address.ToString();
    port = reply.Port;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

while (!cts.IsCancellationRequested)
{
    await using var next = new SimulatedNext(root, options);
    next.Log += (_, m) => Console.WriteLine(m);
    next.StatusReceived += (_, s) => Console.WriteLine($"[job {s.JobId}] {s.FilesDone}/{s.FilesTotal} files, {s.BytesDone}/{s.BytesTotal} bytes — {s.Name}");
    try
    {
        await next.ConnectAsync(host, port, cts.Token);
        Console.WriteLine($"Simulated Next serving {root} at {(options.Baud == 0 ? "unthrottled" : options.Baud + " baud")}. Ctrl+C to quit.");
        await next.RunAsync(cts.Token);
        Console.WriteLine("Disconnected.");
    }
    catch (SocketException ex)
    {
        Console.WriteLine($"Connect failed ({ex.SocketErrorCode}); retrying in 2 s.");
    }
    try { await Task.Delay(2000, cts.Token); } catch (OperationCanceledException) { }
}
return 0;

static void SeedRoot(string root)
{
    foreach (var drive in new[] { "C", "D", "M" })
        Directory.CreateDirectory(Path.Combine(root, drive));
    var games = Path.Combine(root, "C", "GAMES");
    if (Directory.Exists(games))
        return;
    Directory.CreateDirectory(Path.Combine(games, "Puzzle"));
    Directory.CreateDirectory(Path.Combine(root, "C", "DOT"));
    var rng = new Random(7);
    void Make(string rel, int size)
    {
        var data = new byte[size];
        rng.NextBytes(data);
        File.WriteAllBytes(Path.Combine(root, rel), data);
    }
    Make(@"C\GAMES\demo.nex", 48_000);
    Make(@"C\GAMES\Puzzle\blocks.tap", 17_000);
    Make(@"C\GAMES\Puzzle\readme.txt", 900);
    Make(@"C\DOT\nxft", 8_192);
    Make(@"D\backup.bin", 120_000);
    File.WriteAllText(Path.Combine(root, "C", "autoexec.bas"), "10 PRINT \"HELLO\"\n");
}
