using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using NextTransfer.Core;
using NextTransfer.Protocol;

namespace NextTransfer.App.Services;

/// <summary>Owns the TCP server, the transfer engine and the local file system; tracks the current Next connection.</summary>
public sealed partial class ConnectionService(Dispatcher dispatcher, AppSettings settings) : ObservableObject, IAsyncDisposable
{
    private const int MaxLogLines = 500;
    private NextServer? _server;
    private long _jobStartedAt;

    public LocalFileSystem Local { get; } = new();
    public TransferEngine Engine { get; } = new();
    public ObservableCollection<string> Log { get; } = [];

    /// <summary>Current connection; set on the UI thread.</summary>
    [ObservableProperty]
    public partial NextConnection? Connection { get; private set; }

    [ObservableProperty]
    public partial string ListenerStatus { get; private set; } = "Not listening";

    public int TcpPort => _server?.TcpPort ?? settings.TcpPort;

    /// <summary>Phase 6 timing report, one block per job involving the Next.</summary>
    public static string PerfLogPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NXFT", "perf.log");

    public void Start()
    {
        Engine.JobStarting = OnJobStartingAsync;
        Engine.JobEnded = OnJobEndedAsync;
        var server = new NextServer(settings.TcpPort) { ChunkSize = settings.ChunkSize, MaxBaud = settings.MaxBaud };
        server.Connected += OnConnected;
        server.Disconnected += OnDisconnected;
        server.Log += (_, line) => AppendLog(line);
        try
        {
            server.Start();
            _server = server;
            ListenerStatus = $"Waiting for a Next on TCP {server.TcpPort}";
        }
        catch (SocketException ex)
        {
            ListenerStatus = $"Cannot listen on TCP {settings.TcpPort}: {ex.SocketErrorCode}";
            AppendLog(ListenerStatus);
            _ = server.DisposeAsync().AsTask();
        }
    }

    /// <summary>Takes effect from the next connection.</summary>
    public void ApplyLinkSettings()
    {
        if (_server is not null)
        {
            _server.ChunkSize = settings.ChunkSize;
            _server.MaxBaud = settings.MaxBaud;
        }
    }

    /// <summary>Applies a changed port by restarting the listener (drops any current connection).</summary>
    public async Task RestartAsync()
    {
        if (_server is not null)
        {
            var old = _server;
            _server = null;
            await old.DisposeAsync();
        }
        Connection = null;
        Start();
    }

    private void OnConnected(object? sender, NextConnection c)
    {
        // Raised before polling starts, so the upcall handler must be wired here, synchronously.
        new UpcallDispatcher(Local, Engine, c, RecycleAsync).Attach();
        Engine.StatusSink = async (_, s) =>
        {
            try { await c.SendStatusAsync(s); }
            catch (Exception ex) when (ex is LinkException or ObjectDisposedException or IOException) { }
        };
        dispatcher.BeginInvoke(() =>
        {
            Connection = c;
            ListenerStatus = $"Connected to {c.RemoteEndPoint.Address}";
        });
    }

    private static bool InvolvesNext(TransferJob job) => job.Source.Side == Side.Next || job.Destination.Side == Side.Next;

    private async Task OnJobStartingAsync(TransferJob job)
    {
        _jobStartedAt = Stopwatch.GetTimestamp();
        if (_server?.Current is not { } c || !InvolvesNext(job))
            return;
        c.JobRunning = true;
        c.Link.Profile.Reset();
        await c.GetStatsAsync(reset: true);
    }

    private async Task OnJobEndedAsync(TransferJob job)
    {
        if (_server?.Current is not { } c || !InvolvesNext(job))
            return;
        c.JobRunning = false;
        if (c.Link.IsFaulted)
            return;
        var elapsed = Stopwatch.GetElapsedTime(_jobStartedAt);
        var rows = c.Link.Profile.Snapshot();
        var stats = await c.GetStatsAsync(reset: false);
        var lines = PerfReport.Format($"job {job.Id} {job.Title} [{job.State}]", job.BytesDone, elapsed, c.Link.Baud, c.Link.ChunkSize, rows, stats);
        foreach (var line in lines)
            AppendLog(line);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PerfLogPath)!);
            await File.AppendAllLinesAsync(PerfLogPath, [$"{DateTime.Now:yyyy-MM-dd HH:mm:ss}", .. lines, ""]);
        }
        catch (IOException) { }
    }

    /// <summary>PC_DELETE from the Next: to the Recycle Bin, like a delete in the app itself.</summary>
    private async Task RecycleAsync(string path)
    {
        var done = await dispatcher.InvokeAsync(() => RecycleBin.Send([path], Application.Current.MainWindow));
        if (!done)
            throw new ProtocolException(ErrorCode.Cancelled, "Delete cancelled on the PC.");
        AppendLog($"Next deleted {path} (Recycle Bin)");
    }

    private void OnDisconnected(object? sender, NextConnection c) => dispatcher.BeginInvoke(() =>
    {
        if (Connection != c)
            return;
        Connection = null;
        Engine.StatusSink = null;
        ListenerStatus = _server is null ? "Not listening" : $"Waiting for a Next on TCP {_server.TcpPort}";
    });

    private void AppendLog(string line) => dispatcher.BeginInvoke(() =>
    {
        Log.Add($"{DateTime.Now:HH:mm:ss}  {line}");
        while (Log.Count > MaxLogLines)
            Log.RemoveAt(0);
    });

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync();
        if (_server is not null)
            await _server.DisposeAsync();
    }
}
