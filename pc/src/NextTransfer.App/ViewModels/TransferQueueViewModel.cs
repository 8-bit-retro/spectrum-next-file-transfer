using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NextTransfer.App.Services;
using NextTransfer.Core;

namespace NextTransfer.App.ViewModels;

/// <summary>Mirrors <see cref="TransferEngine"/> jobs onto the UI thread, coalescing bursts of progress events.</summary>
public sealed partial class TransferQueueViewModel : ObservableObject
{
    private readonly Dispatcher _dispatcher;
    private readonly ConcurrentDictionary<int, JobViewModel> _byId = new();

    public TransferQueueViewModel(TransferEngine engine, Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        engine.JobAdded += (_, job) =>
        {
            var vm = new JobViewModel(job);
            _byId[job.Id] = vm;
            dispatcher.BeginInvoke(() =>
            {
                Jobs.Insert(0, vm);
                Refresh(vm);
            });
        };
        engine.JobChanged += (_, job) =>
        {
            if (!_byId.TryGetValue(job.Id, out var vm) || !vm.MarkDirty())
                return;
            _dispatcher.BeginInvoke(DispatcherPriority.Background, () => Refresh(vm));
        };
    }

    private void Refresh(JobViewModel vm)
    {
        vm.Update();
        if (!vm.IsActive && !vm.FinishReported)
        {
            vm.FinishReported = true;
            JobFinished?.Invoke(this, vm.Job);
        }
        OnPropertyChanged(nameof(Summary));
    }

    public ObservableCollection<JobViewModel> Jobs { get; } = [];

    /// <summary>Raised on the UI thread once per job, when it reaches a terminal state.</summary>
    public event EventHandler<TransferJob>? JobFinished;

    public string Summary
    {
        get
        {
            var active = Jobs.Count(j => j.IsActive);
            return active == 0 ? $"Transfers ({Jobs.Count})" : $"Transfers ({active} active of {Jobs.Count})";
        }
    }

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var job in Jobs.Where(j => !j.IsActive).ToList())
        {
            Jobs.Remove(job);
            _byId.TryRemove(job.Job.Id, out _);
        }
        OnPropertyChanged(nameof(Summary));
    }
}

public sealed partial class JobViewModel(TransferJob job) : ObservableObject
{
    private int _dirty;

    public TransferJob Job => job;
    public string Title => job.Title;

    [ObservableProperty]
    public partial TransferState State { get; private set; } = TransferState.Queued;

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; private set; } = true;

    [ObservableProperty]
    public partial string Detail { get; private set; } = "Queued";

    [ObservableProperty]
    public partial string CurrentItem { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? Error { get; private set; }

    public ObservableCollection<string> Warnings { get; } = [];

    public bool IsActive => State is TransferState.Queued or TransferState.Planning or TransferState.Running;
    public bool HasWarnings => Warnings.Count > 0;
    internal bool FinishReported { get; set; }

    /// <summary>Returns true if no UI update is pending yet (so the caller should schedule one).</summary>
    internal bool MarkDirty() => Interlocked.Exchange(ref _dirty, 1) == 0;

    internal void Update()
    {
        Interlocked.Exchange(ref _dirty, 0);
        State = job.State;
        CurrentItem = job.CurrentItem;
        Error = job.Error;
        IsIndeterminate = job.State is TransferState.Queued or TransferState.Planning;
        Progress = job.BytesTotal > 0 ? 100.0 * job.BytesDone / job.BytesTotal
            : job.FilesTotal > 0 ? 100.0 * job.FilesDone / job.FilesTotal
            : job.State == TransferState.Completed ? 100 : 0;

        var warnings = job.Warnings;
        for (var i = Warnings.Count; i < warnings.Count; i++)
            Warnings.Add(warnings[i]);

        Detail = job.State switch
        {
            TransferState.Queued => "Queued",
            TransferState.Planning => "Scanning…",
            TransferState.Running => RunningDetail(),
            TransferState.Completed => CompletedDetail(),
            TransferState.Failed => $"Failed: {job.Error}",
            _ => "Cancelled",
        };
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(HasWarnings));
        CancelCommand.NotifyCanExecuteChanged();
    }

    private string RunningDetail()
    {
        var parts = new List<string> { $"{job.FilesDone} of {job.FilesTotal} files" };
        if (job.BytesTotal > 0)
            parts.Add($"{Format.Size(job.BytesDone)} of {Format.Size(job.BytesTotal)}");
        if (job.BytesPerSecond > 0)
            parts.Add(Format.Rate(job.BytesPerSecond));
        if (job.Remaining is { } left)
            parts.Add($"{Format.Duration(left)} left");
        return string.Join("  ·  ", parts);
    }

    private string CompletedDetail()
    {
        var text = $"Done: {job.FilesDone} file{(job.FilesDone == 1 ? "" : "s")}";
        if (job.BytesDone > 0)
            text += $", {Format.Size(job.BytesDone)}";
        if (job.FilesSkipped > 0)
            text += $", {job.FilesSkipped} skipped";
        if (job.FilesVerified > 0)
            text += $", {job.FilesVerified} verified";
        return text;
    }

    [RelayCommand(CanExecute = nameof(IsActive))]
    private void Cancel() => job.Cancel();
}
