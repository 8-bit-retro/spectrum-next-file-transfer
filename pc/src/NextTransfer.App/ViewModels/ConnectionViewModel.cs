using System.ComponentModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NextTransfer.App.Services;

namespace NextTransfer.App.ViewModels;

/// <summary>Connection indicator: who is connected, versions, link speed and error counters (polled once a second).</summary>
public sealed partial class ConnectionViewModel : ObservableObject
{
    private readonly ConnectionService _service;
    private readonly DispatcherTimer _timer;

    public ConnectionViewModel(ConnectionService service)
    {
        _service = service;
        service.PropertyChanged += OnServicePropertyChanged;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            UpdateStatistics();
            ReprobeCommand.NotifyCanExecuteChanged();
        }, Dispatcher.CurrentDispatcher);
        _timer.Start();
        Update();
    }

    [ObservableProperty]
    public partial bool IsConnected { get; private set; }

    [ObservableProperty]
    public partial string Headline { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Details { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Statistics { get; private set; } = string.Empty;

    /// <summary>Re-runs the baud ladder from the current rate; not while a job involving the Next runs.</summary>
    [RelayCommand(CanExecute = nameof(CanReprobe))]
    private Task ReprobeAsync() => _service.ReprobeAsync();

    private bool CanReprobe() => IsConnected && !_service.IsBusy;

    private void OnServicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConnectionService.Connection) or nameof(ConnectionService.ListenerStatus))
            Update();
    }

    private void Update()
    {
        var c = _service.Connection;
        IsConnected = c is not null;
        ReprobeCommand.NotifyCanExecuteChanged();
        if (c is null)
        {
            Headline = _service.ListenerStatus;
            Details = "Start NXFT on the Next, or run the simulator.";
            Statistics = string.Empty;
            return;
        }
        Headline = $"Next {c.RemoteEndPoint.Address}";
        Details = $"App {c.Info.AppVersion}  ·  core {c.Info.CoreVersion}  ·  machine {c.Info.MachineId}  ·  protocol v{c.Info.Version}";
        UpdateStatistics();
    }

    private void UpdateStatistics()
    {
        var link = _service.Connection?.Link;
        if (link is null)
            return;
        var s = link.Statistics;
        Statistics = $"{link.Baud:N0} baud  ·  chunk {link.ChunkSize}  ·  {s.FramesSent:N0} frames  ·  "
            + $"{s.Retries} retries, {s.Naks} NAKs, {s.Timeouts} timeouts, {link.CrcErrors} CRC errors  ·  "
            + $"sent {Format.Size(s.BytesSent)}, received {Format.Size(s.BytesReceived)}";
    }
}
