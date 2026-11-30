using System.Net;
using System.Net.Sockets;
using NextTransfer.Core;
using NextTransfer.Protocol;
using NextTransfer.Simulator;

namespace NextTransfer.Tests;

/// <summary>Real NextServer + TransferEngine against a SimulatedNext over loopback TCP.</summary>
public sealed class Rig : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private Task? _simTask;

    public string PcRoot { get; } = Directory.CreateTempSubdirectory("nxft-pc-").FullName;
    public string SimRoot { get; } = Directory.CreateTempSubdirectory("nxft-sim-").FullName;
    public NextServer Server { get; } = new(0, -1);
    public TransferEngine Engine { get; } = new();
    public LocalFileSystem Local { get; } = new();
    public SimulatedNext Sim { get; private set; } = null!;
    /// <summary>The latest connection (a simulated link drop is followed by a new one).</summary>
    public NextConnection Connection { get; private set; } = null!;
    public NextFileSystem Next => Connection.FileSystem;
    public UpcallDispatcher Dispatcher { get; private set; } = null!;

    /// <param name="maxBaud">Ladder cap for the connection; 0 (default) skips negotiation so ordinary tests stay at the start-up rate.</param>
    public static async Task<Rig> StartAsync(SimulatorOptions? options = null, int maxBaud = 0)
    {
        var rig = new Rig();
        rig.Server.MaxBaud = maxBaud;
        rig.Server.ConfigureLink = link =>
        {
            link.BaudSettle = TimeSpan.FromMilliseconds(300);
            link.BaudRevertWait = TimeSpan.FromMilliseconds(100);
            link.BaudRecoveryWindow = TimeSpan.FromSeconds(5);
        };
        foreach (var d in new[] { "C", "D" })
            Directory.CreateDirectory(Path.Combine(rig.SimRoot, d));

        var connected = new TaskCompletionSource<NextConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Server.Connected += (_, c) =>
        {
            rig.Dispatcher = new UpcallDispatcher(rig.Local, rig.Engine, c);
            rig.Dispatcher.Attach();
            rig.Engine.StatusSink = async (_, s) =>
            {
                try { await c.SendStatusAsync(s); }
                catch (Exception ex) when (ex is LinkException or ObjectDisposedException or IOException) { }
            };
            rig.Connection = c;
            connected.TrySetResult(c);
        };
        rig.Engine.ReconnectAsync = async (dead, ct) => await rig.Server.WaitForReconnectAsync(dead, ct);
        rig.Server.Start();

        rig.Sim = new SimulatedNext(rig.SimRoot, options);
        await rig.Sim.ConnectAsync("127.0.0.1", rig.Server.TcpPort);
        rig._simTask = rig.Sim.RunAsync(rig._cts.Token);
        rig.Connection = await connected.Task.WaitAsync(TimeSpan.FromSeconds(10));
        return rig;
    }

    public string SimPath(string nextPath) => Path.Combine(SimRoot, nextPath[0].ToString(), nextPath[3..].Replace('/', '\\'));

    public string PcPath(params string[] parts) => Path.Combine([PcRoot, .. parts]);

    public static byte[] RandomBytes(int size, int seed)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    public async Task<TransferJob> RunAsync(JobOperation op, IFileSystem src, string[] paths, IFileSystem dst, string dir)
    {
        var job = Engine.Enqueue(op, src, paths, dst, dir);
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (job.State is TransferState.Queued or TransferState.Planning or TransferState.Running)
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Job stuck in {job.State}");
            await Task.Delay(10);
        }
        return job;
    }

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync();
        await Server.DisposeAsync();
        await _cts.CancelAsync();
        if (_simTask is not null)
            await _simTask;
        await Sim.DisposeAsync();
        foreach (var dir in new[] { PcRoot, SimRoot })
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}

public class IntegrationTests
{
    internal static void AssertTreesEqual(string expected, string actual)
    {
        var e = Directory.EnumerateFileSystemEntries(expected, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(expected, p)).Order().ToList();
        var a = Directory.EnumerateFileSystemEntries(actual, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(actual, p)).Order().ToList();
        Assert.Equal(e, a);
        foreach (var rel in e.Where(r => File.Exists(Path.Combine(expected, r))))
            Assert.Equal(File.ReadAllBytes(Path.Combine(expected, rel)), File.ReadAllBytes(Path.Combine(actual, rel)));
    }

    internal static void SeedTree(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "sub", "deeper"));
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        File.WriteAllBytes(Path.Combine(root, "a.bin"), Rig.RandomBytes(70_000, 1));
        File.WriteAllBytes(Path.Combine(root, "zero.txt"), []);
        File.WriteAllBytes(Path.Combine(root, "sub", "b.tap"), Rig.RandomBytes(2048, 2)); // exactly one chunk
        File.WriteAllBytes(Path.Combine(root, "sub", "deeper", "c.nex"), Rig.RandomBytes(5000, 3));
    }

    [Fact]
    public async Task Handshake_Drives_And_List()
    {
        await using var rig = await Rig.StartAsync();
        Assert.Equal("NXFT-SIM 0.1", rig.Connection.Info.AppVersion);

        var drives = await rig.Next.GetDrivesAsync();
        Assert.Equal(['C', 'D'], drives.Select(d => d.Letter));

        File.WriteAllText(rig.SimPath("C:/hello.txt"), "hi");
        Directory.CreateDirectory(rig.SimPath("C:/GAMES"));
        var list = await rig.Next.ListAsync("C:/");
        Assert.Contains(list, e => e.Name == "GAMES" && e.IsDirectory);
        Assert.Contains(list, e => e.Name == "hello.txt" && e.Size == 2);
    }

    [Fact]
    public async Task List_LargeDirectory_Paginates()
    {
        await using var rig = await Rig.StartAsync();
        var dir = rig.SimPath("C:/MANY");
        Directory.CreateDirectory(dir);
        for (var i = 0; i < 600; i++)
            File.WriteAllText(Path.Combine(dir, $"file with a long name number {i:D4}.txt"), "x");
        Assert.Equal(600, (await rig.Next.ListAsync("C:/MANY")).Count);
    }

    [Fact]
    public async Task CopyFolder_PcToNext_And_Back_IsIdentical()
    {
        await using var rig = await Rig.StartAsync();
        var src = rig.PcPath("tree");
        SeedTree(src);

        var up = await rig.RunAsync(JobOperation.Copy, rig.Local, [src], rig.Next, "C:/");
        Assert.Equal(TransferState.Completed, up.State);
        Assert.Equal(4, up.FilesDone);
        AssertTreesEqual(src, rig.SimPath("C:/tree"));

        Directory.CreateDirectory(rig.PcPath("back"));
        var down = await rig.RunAsync(JobOperation.Copy, rig.Next, ["C:/tree"], rig.Local, rig.PcPath("back"));
        Assert.Equal(TransferState.Completed, down.State);
        AssertTreesEqual(src, rig.PcPath("back", "tree"));
        Assert.Empty(Directory.EnumerateFiles(rig.PcRoot, "*.nxft-part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Copy_PreservesTimestamps_ToTwoSeconds()
    {
        await using var rig = await Rig.StartAsync();
        var file = rig.PcPath("stamp.bin");
        File.WriteAllBytes(file, [1, 2, 3]);
        var when = new DateTime(2019, 6, 15, 10, 20, 31);
        File.SetLastWriteTime(file, when);

        await rig.RunAsync(JobOperation.Copy, rig.Local, [file], rig.Next, "D:/");
        Assert.Equal(when.AddSeconds(-1), File.GetLastWriteTime(rig.SimPath("D:/stamp.bin")));
    }

    [Fact]
    public async Task Copy_WithLineNoise_StillIdentical()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { CorruptInbound = 0.03, CorruptOutbound = 0.03, DropReply = 0.02, Seed = 99 });
        var src = rig.PcPath("noisy");
        SeedTree(src);
        File.WriteAllBytes(Path.Combine(src, "big.bin"), Rig.RandomBytes(300_000, 4));

        var up = await rig.RunAsync(JobOperation.Copy, rig.Local, [src], rig.Next, "C:/");
        Assert.Equal(TransferState.Completed, up.State);
        AssertTreesEqual(src, rig.SimPath("C:/noisy"));

        Directory.CreateDirectory(rig.PcPath("out"));
        var down = await rig.RunAsync(JobOperation.Copy, rig.Next, ["C:/noisy"], rig.Local, rig.PcPath("out"));
        Assert.Equal(TransferState.Completed, down.State);
        AssertTreesEqual(src, rig.PcPath("out", "noisy"));

        Assert.True(rig.Connection.Link.Statistics.Retries > 0, "fault injection should have forced retries");
    }

    [Fact]
    public async Task Move_NextToPc_RemovesSource()
    {
        await using var rig = await Rig.StartAsync();
        SeedTree(rig.SimPath("C:/mv"));
        var reference = rig.PcPath("ref");
        SeedTree(reference);

        var job = await rig.RunAsync(JobOperation.Move, rig.Next, ["C:/mv"], rig.Local, rig.PcRoot);
        Assert.Equal(TransferState.Completed, job.State);
        AssertTreesEqual(reference, rig.PcPath("mv"));
        Assert.False(Directory.Exists(rig.SimPath("C:/mv")));
    }

    [Fact]
    public async Task Move_WithinNextDrive_IsRename()
    {
        await using var rig = await Rig.StartAsync();
        SeedTree(rig.SimPath("C:/a"));
        Directory.CreateDirectory(rig.SimPath("C:/b"));

        var before = rig.Connection.Link.Statistics.FramesSent;
        var job = await rig.RunAsync(JobOperation.Move, rig.Next, ["C:/a"], rig.Next, "C:/b");
        Assert.Equal(TransferState.Completed, job.State);
        Assert.True(Directory.Exists(rig.SimPath("C:/b/a/sub/deeper")));
        Assert.True(rig.Connection.Link.Statistics.FramesSent - before < 10, "should be a rename, not a copy");
    }

    [Fact]
    public async Task Copy_WithinNext_AcrossDrives()
    {
        await using var rig = await Rig.StartAsync();
        SeedTree(rig.SimPath("C:/x"));
        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["C:/x"], rig.Next, "D:/");
        Assert.Equal(TransferState.Completed, job.State);
        AssertTreesEqual(rig.SimPath("C:/x"), rig.SimPath("D:/x"));
    }

    [Fact]
    public async Task CopyIntoItself_Fails()
    {
        await using var rig = await Rig.StartAsync();
        Directory.CreateDirectory(rig.SimPath("C:/a/b"));
        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["C:/a"], rig.Next, "C:/a/b");
        Assert.Equal(TransferState.Failed, job.State);
    }

    [Theory]
    [InlineData(ConflictChoice.Skip, "old")]
    [InlineData(ConflictChoice.Overwrite, "new")]
    public async Task Conflicts_Resolved(ConflictChoice choice, string expected)
    {
        await using var rig = await Rig.StartAsync();
        File.WriteAllText(rig.SimPath("C:/f.txt"), "old");
        File.WriteAllText(rig.PcPath("f.txt"), "new");
        var asked = 0;
        rig.Engine.ConflictResolver = _ => { asked++; return Task.FromResult(new ConflictResolution(choice)); };

        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("f.txt")], rig.Next, "C:/");
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(1, asked);
        Assert.Equal(expected, File.ReadAllText(rig.SimPath("C:/f.txt")));
    }

    [Fact]
    public async Task Conflict_KeepBoth_CreatesNumberedCopy()
    {
        await using var rig = await Rig.StartAsync();
        File.WriteAllText(rig.SimPath("C:/f.txt"), "old");
        File.WriteAllText(rig.PcPath("f.txt"), "new");
        rig.Engine.ConflictResolver = _ => Task.FromResult(new ConflictResolution(ConflictChoice.KeepBoth));

        await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("f.txt")], rig.Next, "C:/");
        Assert.Equal("new", File.ReadAllText(rig.SimPath("C:/f (2).txt")));
    }

    [Fact]
    public async Task NonLatin1Names_AreSanitisedForNext()
    {
        await using var rig = await Rig.StartAsync();
        File.WriteAllText(rig.PcPath("café ☃.txt"), "x");
        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("café ☃.txt")], rig.Next, "C:/");
        Assert.Equal(TransferState.Completed, job.State);
        Assert.True(File.Exists(rig.SimPath("C:/café _.txt")));
    }

    [Fact]
    public async Task WholeDrive_CopiesIntoNamedFolder()
    {
        await using var rig = await Rig.StartAsync();
        SeedTree(rig.SimPath("D:/"));
        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["D:/"], rig.Local, rig.PcRoot);
        Assert.Equal(TransferState.Completed, job.State);
        AssertTreesEqual(rig.SimPath("D:/"), rig.PcPath("Next_D"));
    }

    [Fact]
    public async Task Upcalls_BrowsePc_And_SubmitJob_WithStatus()
    {
        await using var rig = await Rig.StartAsync();
        File.WriteAllBytes(rig.PcPath("upload.bin"), Rig.RandomBytes(10_000, 5));

        var listing = await rig.Sim.UpcallAsync(MessageType.PcList, Messages.EncodeListRequest(0, rig.PcRoot)).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(MessageType.PcList.ResponseOf(), listing.Type);
        Assert.Contains(Messages.DecodeListPage(listing.Payload.Span).Entries, e => e.Name == "upload.bin");

        var statuses = new List<StatusNotice>();
        rig.Sim.StatusReceived += (_, s) => { lock (statuses) statuses.Add(s); };
        var reply = await rig.Sim.UpcallAsync(MessageType.Job,
            Messages.EncodeJob(new JobRequest(JobOperation.Copy, Side.Pc, Side.Next, "C:/", [rig.PcPath("upload.bin")]))).WaitAsync(TimeSpan.FromSeconds(10));
        var jobId = Messages.DecodeU16(reply.Payload.Span);

        await rig.Engine.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(TransferState.Completed, rig.Engine.Jobs.Single(j => j.Id == jobId).State);
        Assert.Equal(File.ReadAllBytes(rig.PcPath("upload.bin")), File.ReadAllBytes(rig.SimPath("C:/upload.bin")));
        lock (statuses) Assert.Contains(statuses, s => s.JobId == jobId);
    }

    [Fact]
    public async Task JobUpcall_ConflictPolicyAndFinalStatus()
    {
        await using var rig = await Rig.StartAsync();
        File.WriteAllBytes(rig.PcPath("a.bin"), Rig.RandomBytes(3000, 21));
        File.WriteAllBytes(rig.SimPath("C:/a.bin"), Rig.RandomBytes(10, 22));
        var statuses = new List<StatusNotice>();
        rig.Sim.StatusReceived += (_, s) => { lock (statuses) statuses.Add(s); };

        async Task<ushort> SubmitAsync(JobConflictPolicy policy)
        {
            var reply = await rig.Sim.UpcallAsync(MessageType.Job, Messages.EncodeJob(
                new JobRequest(JobOperation.Copy, Side.Pc, Side.Next, "C:/", [rig.PcPath("a.bin")], policy))).WaitAsync(TimeSpan.FromSeconds(10));
            var id = Messages.DecodeU16(reply.Payload.Span);
            await rig.Engine.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(20));
            return id;
        }

        // Skip leaves the existing file; Overwrite replaces it; KeepBoth adds "a (2).bin". The engine's default resolver
        // would skip, so Overwrite and KeepBoth prove the policy is applied.
        await SubmitAsync(JobConflictPolicy.Skip);
        Assert.Equal(10, new FileInfo(rig.SimPath("C:/a.bin")).Length);
        var overwriteId = await SubmitAsync(JobConflictPolicy.Overwrite);
        Assert.Equal(File.ReadAllBytes(rig.PcPath("a.bin")), File.ReadAllBytes(rig.SimPath("C:/a.bin")));
        await SubmitAsync(JobConflictPolicy.KeepBoth);
        Assert.True(File.Exists(rig.SimPath("C:/a (2).bin")));

        await Task.Delay(200);
        lock (statuses)
            Assert.Contains(statuses, s => s.JobId == overwriteId && s.State == JobStatusState.Done && s.FilesDone == s.FilesTotal);
    }

    [Fact]
    public async Task PcFileUpcalls_MkDirRenameDelete()
    {
        await using var rig = await Rig.StartAsync();
        async Task<Frame> CallAsync(MessageType type, byte[] payload) =>
            await rig.Sim.UpcallAsync(type, payload).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(MessageType.PcMkDir.ResponseOf(), (await CallAsync(MessageType.PcMkDir, Messages.EncodePath(rig.PcPath("new")))).Type);
        Assert.True(Directory.Exists(rig.PcPath("new")));
        File.WriteAllText(Path.Combine(rig.PcPath("new"), "f.txt"), "x");

        Assert.Equal(MessageType.PcRename.ResponseOf(),
            (await CallAsync(MessageType.PcRename, Messages.EncodeRename(rig.PcPath("new"), rig.PcPath("renamed")))).Type);
        Assert.True(Directory.Exists(rig.PcPath("renamed")));

        // No recycle delegate in the rig, so the delete is permanent and recursive.
        Assert.Equal(MessageType.PcDelete.ResponseOf(), (await CallAsync(MessageType.PcDelete, Messages.EncodePath(rig.PcPath("renamed")))).Type);
        Assert.False(Directory.Exists(rig.PcPath("renamed")));

        var missing = await CallAsync(MessageType.PcDelete, Messages.EncodePath(rig.PcPath("renamed")));
        Assert.Equal(ErrorCode.NotFound, Messages.DecodeError(missing.Payload.Span).Code);
    }

    [Fact]
    public async Task UpcallError_IsReturnedToNext()
    {
        await using var rig = await Rig.StartAsync();
        var reply = await rig.Sim.UpcallAsync(MessageType.PcList, Messages.EncodeListRequest(0, rig.PcPath("missing"))).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(MessageType.Error, reply.Type);
        Assert.Equal(ErrorCode.NotFound, Messages.DecodeError(reply.Payload.Span).Code);
    }

    [Fact]
    public async Task Cancel_AbortsAndLeavesNoPartialFile()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { Baud = 115200 });
        File.WriteAllBytes(rig.SimPath("C:/slow.bin"), Rig.RandomBytes(200_000, 6));
        var job = rig.Engine.Enqueue(JobOperation.Copy, rig.Next, ["C:/slow.bin"], rig.Local, rig.PcRoot);
        while (job.BytesDone == 0)
            await Task.Delay(10);
        job.Cancel();
        await rig.Engine.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(TransferState.Cancelled, job.State);
        Assert.Empty(Directory.EnumerateFiles(rig.PcRoot));
    }

    [Fact]
    public async Task Throttled_115200_IsRoughlyTenKBps()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { Baud = 115200 });
        File.WriteAllBytes(rig.SimPath("C:/t.bin"), Rig.RandomBytes(40_000, 7));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["C:/t.bin"], rig.Local, rig.PcRoot);
        sw.Stop();
        Assert.Equal(TransferState.Completed, job.State);
        var rate = 40_000 / sw.Elapsed.TotalSeconds;
        Assert.InRange(rate, 6_000, 11_520); // line rate is 11.52 KB/s; framing + stop-and-wait cost some
    }

    [Fact]
    public async Task ChangeBaud_SwitchesAndEchoVerifies()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { Baud = 115200 });
        var result = await rig.Connection.Link.ChangeBaudAsync(921600);
        Assert.Equal(BaudResult.Ok, result);
        Assert.Equal(921600, rig.Sim.Baud);
        Assert.Equal(921600, rig.Connection.Link.Baud);
    }

    [Fact]
    public async Task ChangeBaud_OldBuild_IsRejected_AndRateUnchanged()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { Baud = 115200, NoBaudSupport = true }, maxBaud: 2_000_000);
        Assert.False(rig.Connection.Info.SupportsBaud);
        Assert.Equal(115200, rig.Connection.Link.Baud);
        Assert.Equal(BaudResult.Rejected, await rig.Connection.Link.ChangeBaudAsync(230400));
        Assert.Equal(115200, rig.Connection.Link.Baud);
    }

    [Fact]
    public async Task Ladder_ClimbsToTheCap()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { Baud = 115200 }, maxBaud: 460800);
        Assert.Equal(460800, rig.Connection.Link.Baud);
        Assert.Equal(460800, rig.Sim.Baud);
    }

    [Fact]
    public async Task Ladder_StopsAtTheFirstFailingRate_AndLinkStaysUsable()
    {
        var options = new SimulatorOptions { Baud = 115200, MaxBaud = 460800, RevertAfter = TimeSpan.FromSeconds(4) };
        await using var rig = await Rig.StartAsync(options, maxBaud: 2_000_000);
        Assert.Equal(460800, rig.Connection.Link.Baud);
        Assert.Equal(460800, rig.Sim.Baud);
        Assert.False(rig.Connection.Link.IsFaulted);

        await File.WriteAllBytesAsync(rig.PcPath("after.bin"), Rig.RandomBytes(20_000, 11));
        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("after.bin")], rig.Next, "C:/");
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(File.ReadAllBytes(rig.PcPath("after.bin")), File.ReadAllBytes(rig.SimPath("C:/after.bin")));
    }

    [Fact]
    public async Task ChangeBaud_RefusedByNext_FailsWithoutRecovery()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { Baud = 115200, RefuseSwitchAbove = 230400 });
        var log = new List<string>();
        rig.Connection.Link.Log += (_, l) => { lock (log) log.Add(l); };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(BaudResult.Failed, await rig.Connection.Link.ChangeBaudAsync(460800));
        sw.Stop();
        Assert.Equal(115200, rig.Connection.Link.Baud);
        Assert.Equal(115200, rig.Sim.Baud);
        Assert.False(rig.Connection.Link.IsFaulted);
        lock (log) Assert.Contains(log, l => l.Contains("refused", StringComparison.Ordinal));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}: recovery should not have run");

        var echo = await rig.Connection.Link.RequestAsync(MessageType.Echo, new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, echo.Payload.ToArray());
    }

    [Fact]
    public async Task Ladder_StopsAtARefusedRate()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { Baud = 115200, RefuseSwitchAbove = 230400 }, maxBaud: 2_000_000);
        Assert.Equal(230400, rig.Connection.Link.Baud);
        Assert.Equal(230400, rig.Sim.Baud);
    }

    [Fact]
    public async Task Upcall_IsDeliveredWhileAJobKeepsTheLinkBusy()
    {
        await using var rig = await Rig.StartAsync();
        rig.Connection.JobRunning = true;
        var upcall = rig.Sim.UpcallAsync(MessageType.PcList, Messages.EncodeListRequest(0, rig.PcRoot));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!upcall.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(5))
            await rig.Connection.Link.RequestAsync(MessageType.Echo, new byte[64]);   // never idle, like a transfer
        Assert.True(upcall.IsCompleted, "the upcall was not polled while the link was busy");
        Assert.Equal(MessageType.PcList.ResponseOf(), (await upcall).Type);
    }

    [Fact]
    public async Task Ladder_TriesTheStoredRateFirst()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { Baud = 115200, StoredBaud = 921600 }, maxBaud: 921600);
        Assert.Equal(921600u, rig.Connection.Info.StoredBaud);
        Assert.Equal(921600, rig.Connection.Link.Baud);
    }

    [Fact]
    public async Task StepDown_DropsOneRung_WhenRetriesExceedFivePercent()
    {
        var options = new SimulatorOptions { Baud = 115200, DegradeAbove = 230400 };
        await using var rig = await Rig.StartAsync(options);
        var log = new List<string>();
        rig.Connection.Link.Log += (_, l) => { lock (log) log.Add(l); };
        Assert.Equal(BaudResult.Ok, await rig.Connection.Link.ChangeBaudAsync(460800));

        options.DegradedDrop = 0.4; // marginal at 460800 only
        await File.WriteAllBytesAsync(rig.PcPath("marginal.bin"), Rig.RandomBytes(120_000, 12));
        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("marginal.bin")], rig.Next, "C:/");

        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(File.ReadAllBytes(rig.PcPath("marginal.bin")), File.ReadAllBytes(rig.SimPath("C:/marginal.bin")));
        Assert.Equal(230400, rig.Connection.Link.Baud);
        Assert.Equal(230400, rig.Sim.Baud);
        lock (log) Assert.Contains(log, l => l.Contains("stepping down", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChunkSize_HelloIsACeiling_AndChangesLive()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { ChunkSize = 4096 });
        Assert.Equal(4096, rig.Connection.MaxChunk);
        Assert.Equal(2048, rig.Connection.Link.ChunkSize);   // the PC's setting, below the Next's ceiling
        Assert.Equal(4096, rig.Connection.SetChunkSize(8000));
        Assert.Equal(3072, rig.Connection.SetChunkSize(3072));

        rig.Connection.Link.Profile.Reset();
        await File.WriteAllBytesAsync(rig.PcPath("c.bin"), Rig.RandomBytes(10_000, 13));
        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("c.bin")], rig.Next, "C:/");
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(File.ReadAllBytes(rig.PcPath("c.bin")), File.ReadAllBytes(rig.SimPath("C:/c.bin")));
        Assert.Equal(4, Assert.Single(rig.Connection.Link.Profile.Snapshot(), r => r.Type == MessageType.Write).Count);   // 3 x 3072 + 784
    }

    [Fact]
    public async Task Reprobe_ClimbsBackFromALowerRate()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { Baud = 115200 });
        Assert.Equal(BaudResult.Ok, await rig.Connection.Link.ChangeBaudAsync(230400));   // as if stepped down
        Assert.Equal(921600, await rig.Connection.NegotiateBaudAsync(921600));
        Assert.Equal(921600, rig.Sim.Baud);
    }

    [Fact]
    public async Task Profile_RecordsRequests_AndStatsAnswer()
    {
        await using var rig = await Rig.StartAsync();
        rig.Connection.Link.Profile.Reset();
        await File.WriteAllBytesAsync(rig.PcPath("p.bin"), Rig.RandomBytes(10_000, 5));
        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("p.bin")], rig.Next, "C:/");
        Assert.Equal(TransferState.Completed, job.State);

        var rows = rig.Connection.Link.Profile.Snapshot();
        var write = Assert.Single(rows, r => r.Type == MessageType.Write);
        Assert.Equal(5, write.Count);   // 10 000 B in 2048-byte chunks
        Assert.True(write.RoundTrip >= write.FirstByte);

        var stats = await rig.Connection.GetStatsAsync(reset: true);
        Assert.NotNull(stats);
        var lines = PerfReport.Format("t", job.BytesDone, TimeSpan.FromSeconds(1), 115200, 2048, rows, stats);
        Assert.Contains(lines, l => l.Contains("Write", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Discovery_RepliesWithTcpPort()
    {
        await using var server = new NextServer(0, 0);
        server.Start();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await udp.SendAsync(Messages.EncodeDiscoveryQuery(), new IPEndPoint(IPAddress.Loopback, server.DiscoveryPort));
        var datagram = await udp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var reply = Messages.DecodeDiscoveryReply(datagram.Buffer);
        Assert.NotNull(reply);
        Assert.Equal(server.TcpPort, reply.Port);
    }

    [Fact]
    public async Task LinkLoss_FailsJob_AndCleansUp()
    {
        var rig = await Rig.StartAsync(new SimulatorOptions { Baud = 115200 });
        await using var _ = rig;
        rig.Engine.ResumeWait = TimeSpan.FromSeconds(1);   // the Next never comes back
        File.WriteAllBytes(rig.SimPath("C:/lost.bin"), Rig.RandomBytes(200_000, 8));
        var job = rig.Engine.Enqueue(JobOperation.Copy, rig.Next, ["C:/lost.bin"], rig.Local, rig.PcRoot);
        while (job.BytesDone == 0)
            await Task.Delay(10);
        await rig.Sim.DisposeAsync();
        await rig.Engine.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Empty(Directory.EnumerateFiles(rig.PcRoot));
    }
}

public class PathUtilTests
{
    [Theory]
    [InlineData("C:/GAMES/x.nex", '/', "C:/GAMES")]
    [InlineData("C:/GAMES", '/', "C:/")]
    [InlineData("C:/", '/', "")]
    [InlineData(@"D:\a\b", '\\', @"D:\a")]
    public void GetParent(string path, char sep, string expected) => Assert.Equal(expected, PathUtil.GetParent(path, sep));

    [Fact]
    public void Breadcrumbs_BuildCumulativePaths()
    {
        var crumbs = PathUtil.Breadcrumbs("C:/GAMES/Puzzle", "Next", '/');
        Assert.Equal(["Next", "C:", "GAMES", "Puzzle"], crumbs.Select(c => c.Label));
        Assert.Equal(["", "C:/", "C:/GAMES", "C:/GAMES/Puzzle"], crumbs.Select(c => c.Path));
    }

    [Fact]
    public void IsSameOrBeneath_RespectsSegmentBoundaries()
    {
        Assert.True(PathUtil.IsSameOrBeneath("C:/a/b", "C:/a", '/'));
        Assert.False(PathUtil.IsSameOrBeneath("C:/ab", "C:/a", '/'));
    }
}

/// <summary>Resume after link loss (phase 6f): the simulated Next drops the link mid-transfer and dials back in.</summary>
public class ResumeTests
{

    private const int Big = 1024 * 1024;

    [Fact]
    public async Task Resume_NextToPc_MidFile()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { DropLinkAfterBytes = [300_000] });
        var data = Rig.RandomBytes(Big, 11);
        File.WriteAllBytes(rig.SimPath("D:/big.bin"), data);

        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["D:/big.bin"], rig.Local, rig.PcRoot);

        Assert.True(job.State == TransferState.Completed, job.Error);
        Assert.Equal(1, job.Resumes);
        Assert.Equal(2, rig.Sim.Connections);
        Assert.Equal(data, File.ReadAllBytes(rig.PcPath("big.bin")));
        Assert.Equal(Big, job.BytesDone);
        Assert.Contains(job.Warnings, w => w.StartsWith("Link lost", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Resume_PcToNext_MidFile_KeepsThePartialFile()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { DropLinkAfterBytes = [300_000] });
        var data = Rig.RandomBytes(Big, 12);
        File.WriteAllBytes(rig.PcPath("big.bin"), data);

        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("big.bin")], rig.Next, "C:/");

        Assert.True(job.State == TransferState.Completed, job.Error);
        Assert.Equal(1, job.Resumes);
        Assert.Equal(data, File.ReadAllBytes(rig.SimPath("C:/big.bin")));
        Assert.Equal(Big, job.BytesDone);
    }

    [Fact]
    public async Task Resume_FolderCopy_SurvivesTwoDrops_BothWays()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { DropLinkAfterBytes = [40_000, 600_000, 1_300_000, 1_900_000] });
        var src = rig.PcPath("tree");
        IntegrationTests.SeedTree(src);
        File.WriteAllBytes(Path.Combine(src, "sub", "big.bin"), Rig.RandomBytes(Big, 13));

        var up = await rig.RunAsync(JobOperation.Copy, rig.Local, [src], rig.Next, "C:/");
        Assert.True(up.State == TransferState.Completed, up.Error);
        Assert.Equal(2, up.Resumes);
        IntegrationTests.AssertTreesEqual(src, rig.SimPath("C:/tree"));

        Directory.CreateDirectory(rig.PcPath("back"));
        var down = await rig.RunAsync(JobOperation.Copy, rig.Next, ["C:/tree"], rig.Local, rig.PcPath("back"));
        Assert.True(down.State == TransferState.Completed, down.Error);
        Assert.Equal(2, down.Resumes);
        IntegrationTests.AssertTreesEqual(src, rig.PcPath("back", "tree"));
        Assert.Empty(Directory.EnumerateFiles(rig.PcRoot, "*.nxft-part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Resume_NotOffered_ByAnOlderNext_FailsAsBefore()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { DropLinkAfterBytes = [300_000], NoResumeSupport = true });
        File.WriteAllBytes(rig.SimPath("D:/big.bin"), Rig.RandomBytes(Big, 14));

        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["D:/big.bin"], rig.Local, rig.PcRoot);

        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal(0, job.Resumes);
        Assert.False(File.Exists(rig.PcPath("big.bin")));
    }

    [Fact]
    public async Task Resume_GivesUp_WhenTheNextDoesNotComeBack()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { DropLinkAfterBytes = [300_000], ReconnectDelay = null });
        rig.Engine.ResumeWait = TimeSpan.FromSeconds(1);
        File.WriteAllBytes(rig.PcPath("big.bin"), Rig.RandomBytes(Big, 15));

        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("big.bin")], rig.Next, "C:/");

        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal(0, job.Resumes);
        Assert.Contains(job.Warnings, w => w.Contains("partial copy", StringComparison.Ordinal));
        Assert.True(File.Exists(rig.SimPath("C:/big.bin")));   // kept for a later resume
    }

    [Fact]
    public async Task Resume_StopsAfterMaxResumes_WithoutProgress()
    {
        // Each threshold after the first is crossed by the first READ after the reconnect, whose reply is never sent:
        // the PC confirms no bytes between the drops.
        await using var rig = await Rig.StartAsync(new SimulatorOptions { DropLinkAfterBytes = [100_000, 100_001, 100_002] });
        rig.Engine.MaxResumes = 2;
        File.WriteAllBytes(rig.SimPath("D:/big.bin"), Rig.RandomBytes(Big, 16));

        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["D:/big.bin"], rig.Local, rig.PcRoot);

        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal(2, job.Resumes);
    }

    [Fact]
    public async Task Resume_ManySpacedDrops_ExceedingMaxResumes_Complete()
    {
        // Twelve drops with progress between each: more than the default MaxResumes (10) in total, none in a row.
        long[] drops = [.. Enumerable.Range(1, 12).Select(i => i * 80_000L)];
        await using var rig = await Rig.StartAsync(new SimulatorOptions { DropLinkAfterBytes = drops });
        var data = Rig.RandomBytes(Big, 17);
        File.WriteAllBytes(rig.SimPath("D:/big.bin"), data);

        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["D:/big.bin"], rig.Local, rig.PcRoot);

        Assert.True(job.State == TransferState.Completed, job.Error);
        Assert.Equal(12, job.Resumes);
        Assert.Equal(data, File.ReadAllBytes(rig.PcPath("big.bin")));
    }
}

/// <summary>Quick retry (status.md 6f): the ESP sometimes withholds the tail of a READ reply; a prompt retry must recover
/// it well inside the Next's 10 s silence limit, without a link loss.</summary>
public class QuickRetryTests
{
    private const int Size = 64 * 1024;

    private static async Task<(Rig Rig, List<string> Log)> StartAsync(SimulatorOptions options)
    {
        var rig = await Rig.StartAsync(options);
        rig.Connection.Link.QuickRetryTimeout = TimeSpan.FromMilliseconds(300);
        var log = new List<string>();
        rig.Server.Log += (_, line) => { lock (log) log.Add(line); };
        return (rig, log);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HeldReadTail_IsRecoveredWithoutLinkLoss(bool released)
    {
        var (rig, log) = await StartAsync(new SimulatorOptions { HoldReadReplyTail = [5], ReleaseHeldTail = released });
        await using var _ = rig;
        var data = Rig.RandomBytes(Size, 21);
        File.WriteAllBytes(rig.SimPath("D:/held.bin"), data);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["D:/held.bin"], rig.Local, rig.PcRoot);

        Assert.True(job.State == TransferState.Completed, job.Error);
        Assert.Equal(data, File.ReadAllBytes(rig.PcPath("held.bin")));
        Assert.Equal(0, job.Resumes);
        Assert.Equal(1, rig.Sim.Connections);
        Assert.False(rig.Connection.Link.IsFaulted);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
        lock (log)
            Assert.Contains(log, l => l.StartsWith("Read seq", StringComparison.Ordinal) && l.Contains("answered on try", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HeldReadTail_IsFlushedByANudge()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { HoldReadReplyTail = [5] });
        rig.Connection.Link.NudgeAfter = TimeSpan.FromMilliseconds(100);
        var data = Rig.RandomBytes(Size, 23);
        File.WriteAllBytes(rig.SimPath("D:/nudge.bin"), data);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["D:/nudge.bin"], rig.Local, rig.PcRoot);

        Assert.True(job.State == TransferState.Completed, job.Error);
        Assert.Equal(data, File.ReadAllBytes(rig.PcPath("nudge.bin")));
        Assert.Equal(0, job.Resumes);
        Assert.True(rig.Connection.Link.Statistics.Nudges >= 1);
        Assert.Equal(0, rig.Connection.Link.Statistics.Retries);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task DroppedWriteAcks_UploadIsIdentical()
    {
        var (rig, _) = await StartAsync(new SimulatorOptions { DropReply = 0.05, Seed = 7 });
        await using var __ = rig;
        var data = Rig.RandomBytes(Size, 22);
        File.WriteAllBytes(rig.PcPath("up.bin"), data);

        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("up.bin")], rig.Next, "C:/");

        Assert.True(job.State == TransferState.Completed, job.Error);
        Assert.Equal(data, File.ReadAllBytes(rig.SimPath("C:/up.bin")));
        Assert.Equal(0, job.Resumes);
    }
}
