using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NextTransfer.Bench;
using NextTransfer.Core;
using NextTransfer.Protocol;

// Headless hardware bench: hosts the PC side (as the app does) and copies one Next file to the PC
// repeatedly for each setting in a matrix, checking the hash and logging where failed runs stopped.
//
// Usage: NextTransfer.Bench --src D:/NXFT/rand1m.bin --dst <PC folder> --expect <local copy>
//                           --set "<maxBaud>:<readDelayMs>:<chunk> [txpace=N,us] [flow=N]" [--set ...]
//                           [--runs N] [--settle S] [--log FILE] [--port N] [--no-discovery]
//                           [--upload <local file> <Next path>] [--require-version <text>]
// Options after the rates are written into the Next's NXFT.CFG (NXFT 0.9.4 re-reads it on upload); the original
// file is put back at the end.

var inv = CultureInfo.InvariantCulture;
string? src = null, dst = null, expectPath = null, logPath = null, uploadFrom = null, uploadTo = null, requireVersion = null;
var runs = 3;
var settle = 0;
var port = ProtocolConstants.TcpPort;
var discovery = ProtocolConstants.DiscoveryPort;
var sets = new List<(int MaxBaud, byte Delay, int Chunk, string Options)>();

for (var i = 0; i < args.Length; i++)
{
    string Next() => args[++i];
    switch (args[i])
    {
        case "--src": src = Next(); break;
        case "--dst": dst = Next(); break;
        case "--expect": expectPath = Next(); break;
        case "--log": logPath = Next(); break;
        case "--runs": runs = int.Parse(Next(), inv); break;
        case "--settle": settle = int.Parse(Next(), inv); break;
        case "--port": port = int.Parse(Next(), inv); break;
        case "--no-discovery": discovery = -1; break;
        case "--upload": uploadFrom = Next(); uploadTo = Next(); break;
        case "--require-version": requireVersion = Next(); break;
        case "--set":
            var words = Next().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var p = words[0].Split(':');
            sets.Add((int.Parse(p[0], inv), byte.Parse(p[1], inv), int.Parse(p[2], inv), string.Join(' ', words.Skip(1))));
            break;
        default:
            Console.Error.WriteLine($"Unknown argument {args[i]}");
            return 2;
    }
}
if (src is null || dst is null || expectPath is null || sets.Count == 0)
{
    Console.Error.WriteLine("Need --src, --dst, --expect and at least one --set.");
    return 2;
}

Directory.CreateDirectory(dst);
var expected = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(expectPath)));
var outFile = Path.Combine(dst, src[(src.LastIndexOf('/') + 1)..]);
var logLock = new object();

void Log(string line)
{
    var stamped = $"{DateTime.Now:HH:mm:ss.fff}  {line}";
    lock (logLock)
    {
        Console.WriteLine(stamped);
        if (logPath is not null)
            File.AppendAllText(logPath, stamped + Environment.NewLine);
    }
}

var local = new LocalFileSystem();
await using var engine = new TransferEngine
{
    ConflictResolver = _ => Task.FromResult(new ConflictResolution(ConflictChoice.Overwrite, true)),
};
await using var server = new NextServer(port, discovery) { ChunkSize = sets[0].Chunk, MaxBaud = sets[0].MaxBaud, ReadReplyDelay = sets[0].Delay };
server.Log += (_, line) => Log(line);

var connectedSignal = new SemaphoreSlim(0);
NextConnection? ready = null;   // set once negotiation is done (Connected), cleared on disconnect
server.Disconnected += (_, c) => Interlocked.CompareExchange(ref ready, null, c);
server.Connected += (_, c) =>
{
    ready = c;
    new UpcallDispatcher(local, engine, c).Attach();
    engine.StatusSink = async (_, s) =>
    {
        try { await InFlight.Track($"Status {s.State}", () => c.SendStatusAsync(s)); }
        catch (Exception ex) when (ex is LinkException or ObjectDisposedException or IOException) { }
    };
    connectedSignal.Release();
};

var jobStart = 0L;
engine.JobStarting = async job =>
{
    jobStart = Stopwatch.GetTimestamp();
    if (server.Current is not { } c)
        return;
    c.JobRunning = true;
    c.Link.Profile.Reset();
    await InFlight.Track("Stats reset", () => c.GetStatsAsync(reset: true));
};
engine.JobEnded = async job =>
{
    if (server.Current is not { } c)
        return;
    c.JobRunning = false;
    if (c.Link.IsFaulted || job.State != TransferState.Completed)
        return;
    var stats = await InFlight.Track("Stats", () => c.GetStatsAsync(reset: false));
    foreach (var line in PerfReport.Format($"job {job.Id}", job.BytesDone, Stopwatch.GetElapsedTime(jobStart),
                 c.Link.Baud, c.Link.ChunkSize, c.Link.Profile.Snapshot(), stats))
        Log(line);
};

server.Start();
Log($"Bench: {sets.Count} set(s) x {runs} run(s), {src} -> {dst}, expect {expected[..8]}…");

async Task<NextConnection> WaitConnectedAsync(TimeSpan timeout)
{
    var deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
    while (true)
    {
        if (Volatile.Read(ref ready) is { Link.IsFaulted: false } c
            && (requireVersion is null || c.Info.AppVersion.Contains(requireVersion, StringComparison.Ordinal)))
            return c;
        var left = TimeSpan.FromSeconds((double)(deadline - Stopwatch.GetTimestamp()) / Stopwatch.Frequency);
        if (left <= TimeSpan.Zero)
            throw new TimeoutException("No Next connected.");
        await connectedSignal.WaitAsync(left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1));
    }
}

string? cfgPath = null, cfgOriginal = null;
var appliedOptions = "";

// Options the Next only applies in ESP command mode (flow=, sleep=): changing them needs a baud re-switch.
static string FlowOf(string options) => string.Join(' ', options.Split(' ')
    .Where(o => o.StartsWith("flow=", StringComparison.Ordinal) || o.StartsWith("sleep=", StringComparison.Ordinal)));

async Task<string> ReadNextTextAsync(NextFileSystem fs, string path)
{
    await using var r = await fs.OpenReadAsync(path);
    var buf = new byte[r.Size];
    var n = 0;
    while (n < buf.Length && await r.ReadAsync(buf.AsMemory(n)) is var k && k > 0)
        n += k;
    return Encoding.Latin1.GetString(buf, 0, n);
}

async Task WriteNextTextAsync(NextFileSystem fs, string path, string text)
{
    var bytes = Encoding.Latin1.GetBytes(text);
    await using var w = await fs.OpenWriteAsync(path, bytes.Length, null);
    await w.WriteAsync(bytes);
    await w.CommitAsync();
}

async Task WriteOptionsAsync(NextConnection c, string options)
{
    var fs = c.FileSystem;
    cfgPath ??= await fs.StatAsync("D:/SYS/NXFT.CFG") is not null ? "D:/SYS/NXFT.CFG"
        : await fs.StatAsync("C:/SYS/NXFT.CFG") is not null ? "C:/SYS/NXFT.CFG"
        : throw new IOException("No NXFT.CFG found on the Next.");
    var text = await ReadNextTextAsync(fs, cfgPath);
    var kept = text.Split('\n').Select(l => l.TrimEnd('\r'))
        .Where(l => l.Length > 0 && !l.StartsWith("txpace=", StringComparison.Ordinal) && !l.StartsWith("flow=", StringComparison.Ordinal)
            && !l.StartsWith("sleep=", StringComparison.Ordinal))
        .ToList();
    // Restore without experiment options: a killed bench run leaves its last set's options behind.
    cfgOriginal ??= string.Join("\r\n", kept) + "\r\n";
    var lines = kept.Concat(options.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList();
    await WriteNextTextAsync(fs, cfgPath, string.Join("\r\n", lines) + "\r\n");
    Log($"{cfgPath} <- {string.Join(" | ", lines)}");
}

async Task ApplyAsync(NextConnection c, (int MaxBaud, byte Delay, int Chunk, string Options) set)
{
    if (set.Options != appliedOptions)
    {
        await WriteOptionsAsync(c, set.Options);
        var flowChanged = FlowOf(set.Options) != FlowOf(appliedOptions);
        appliedOptions = set.Options;
        if (flowChanged && c.Link.Baud > ProtocolConstants.BaudLadder[0])
        {
            Log("Flow/sleep option changed: re-switching the link speed.");
            await c.NegotiateBaudAsync(ProtocolConstants.BaudLadder[0], Log);
        }
    }
    server.ChunkSize = set.Chunk;
    server.MaxBaud = set.MaxBaud;
    server.ReadReplyDelay = set.Delay;
    c.SetChunkSize(set.Chunk);
    c.Link.ReadReplyDelay = set.Delay;
    if (c.Link.Baud != set.MaxBaud)
    {
        var rate = await c.NegotiateBaudAsync(set.MaxBaud, Log);
        Log($"Link speed: {rate:N0} baud.");
    }
}

if (uploadFrom is not null && uploadTo is not null)
{
    var required = requireVersion;
    requireVersion = null;                        // the upload goes to whatever is running now
    var bytes = File.ReadAllBytes(uploadFrom);
    // Write beside the target and swap it in only once complete: an aborted write deletes the file it was writing,
    // and the link is fragile right after a baud switch.
    var temp = uploadTo[..(uploadTo.LastIndexOf('/') + 1)] + "NXFTUPLD.TMP";
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            var c = await WaitConnectedAsync(TimeSpan.FromMinutes(5));
            if (settle > 0)
            {
                Log($"Upload attempt {attempt}: settling {settle} s…");
                await Task.Delay(TimeSpan.FromSeconds(settle));
                c = await WaitConnectedAsync(TimeSpan.FromMinutes(5));
            }
            var fs = c.FileSystem;
            await using (var w = await fs.OpenWriteAsync(temp, bytes.Length, null))
            {
                await w.WriteAsync(bytes);
                await w.CommitAsync();
            }
            if ((await fs.StatAsync(temp))?.Size != bytes.Length)
                throw new IOException($"{temp} has the wrong size after upload.");
            if (await fs.StatAsync(uploadTo) is not null)
                await fs.DeleteFileAsync(uploadTo);
            await fs.RenameAsync(temp, uploadTo);
            break;
        }
        catch (Exception ex) when (attempt < 5 && ex is TimeoutException or LinkException or ProtocolException or ObjectDisposedException or IOException)
        {
            Log($"Upload attempt {attempt} failed: {ex.Message}");
            await Task.Delay(2000);
        }
    }
    requireVersion = required;
    Log($"Uploaded {uploadFrom} -> {uploadTo} ({bytes.Length} B). Waiting for {requireVersion ?? "any version"}…");
}

var results = new List<string>();
foreach (var set in sets)
{
    var name = $"{set.MaxBaud}/d{set.Delay}/c{set.Chunk}{(set.Options.Length > 0 ? " " + set.Options : "")}";
    for (var run = 1; run <= runs; run++)
    {
        string result;
        try
        {
            var c = await WaitConnectedAsync(TimeSpan.FromSeconds(120));
            await ApplyAsync(c, set);
            if (settle > 0)
            {
                Log($"Settling {settle} s…");
                await Task.Delay(TimeSpan.FromSeconds(settle));
                c = await WaitConnectedAsync(TimeSpan.FromSeconds(120));
            }
            if (File.Exists(outFile))
                File.Delete(outFile);
            Log($"=== {name} run {run}: baud {c.Link.Baud}, chunk {c.Link.ChunkSize}, delay {c.Link.ReadReplyDelay}");
            var sw = Stopwatch.StartNew();
            var job = engine.Enqueue(JobOperation.Copy, new TracingFileSystem(c.FileSystem, "next"), [src], new TracingFileSystem(local, "pc"), dst);
            // Watchdog: a job once hung after a link loss (2026-11-24); cancel it after 30 s without progress.
            long lastBytes = -1;
            var lastProgress = Stopwatch.StartNew();
            var cancelled = false;
            while (job.State is TransferState.Queued or TransferState.Planning or TransferState.Running)
            {
                await Task.Delay(100);
                if (job.BytesDone != lastBytes)
                {
                    lastBytes = job.BytesDone;
                    lastProgress.Restart();
                }
                else if (lastProgress.Elapsed > TimeSpan.FromSeconds(cancelled ? 60 : 30))
                {
                    if (cancelled)
                    {
                        // The engine is wedged (later jobs would only queue behind it): dump the stacks and stop.
                        foreach (var line in InFlight.Report())
                            Log(line);
                        Log($"Job hung at {job.BytesDone} B and did not cancel; writing a dump (analyse with dotnet-dump analyze: dumpasync) and exiting.");
                        try
                        {
                            var psi = new ProcessStartInfo("dotnet-dump", $"collect -p {Environment.ProcessId} -o \"{Path.Combine(dst, $"hang-{DateTime.Now:HHmmss}.dmp")}\"")
                            { RedirectStandardOutput = true, RedirectStandardError = true };
                            using var dump = Process.Start(psi)!;
                            var text = await dump.StandardOutput.ReadToEndAsync() + await dump.StandardError.ReadToEndAsync();
                            await dump.WaitForExitAsync();
                            Log(text.Trim());
                        }
                        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                        {
                            Log($"dotnet-dump failed: {ex.Message}");
                        }
                        Environment.Exit(3);
                    }
                    Log($"Watchdog: no progress for 30 s at {job.BytesDone} B ({job.State}); cancelling the job.");
                    foreach (var line in InFlight.Report())
                        Log(line);
                    job.Cancel();
                    cancelled = true;
                    lastProgress.Restart();
                }
            }
            var secs = sw.Elapsed.TotalSeconds;
            var hash = job.State == TransferState.Completed && File.Exists(outFile)
                ? (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(outFile))) == expected ? "hash OK" : "hash BAD")
                : "-";
            result = string.Create(inv,
                $"{name} run {run}: {job.State} {job.BytesDone}/{job.BytesTotal} B in {secs:F1} s = {job.BytesDone / 1024.0 / secs:F2} KB/s, {hash}{(job.Error is null ? "" : ", " + job.Error)}");
        }
        catch (Exception ex) when (ex is TimeoutException or LinkException or ProtocolException or ObjectDisposedException or IOException)
        {
            result = $"{name} run {run}: ERROR {ex.Message}";
        }
        Log("=== " + result);
        results.Add(result);
        await Task.Delay(1000);   // let a dropped link be noticed before the next wait
    }
}

if (cfgOriginal is not null && cfgPath is not null)
{
    try
    {
        var c = await WaitConnectedAsync(TimeSpan.FromSeconds(120));
        await WriteNextTextAsync(c.FileSystem, cfgPath, cfgOriginal);
        Log($"{cfgPath} restored.");
    }
    catch (Exception ex) when (ex is TimeoutException or LinkException or ProtocolException or ObjectDisposedException or IOException)
    {
        Log($"Could not restore {cfgPath}: {ex.Message}");
    }
}

Log("=== Summary");
foreach (var r in results)
    Log("    " + r);
return 0;
