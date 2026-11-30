using System.Windows;
using NextTransfer.App.Services;
using NextTransfer.Core;

namespace NextTransfer.App.Views;

/// <summary>
/// Progress for a drag out to Explorer (phase 7c): shown while the dragged Next items are copied into the staging
/// folder, and closed when that job ends. Shown from inside the OLE drag loop, which keeps the mouse captured, so Esc
/// (keyboard) is the reliable way to cancel; the button works where the capture allows it.
/// </summary>
public partial class StagingDialog : Window
{
    private readonly TransferEngine _engine;
    private readonly TransferJob _job;

    public StagingDialog(TransferEngine engine, TransferJob job)
    {
        InitializeComponent();
        _engine = engine;
        _job = job;
        engine.JobChanged += OnJobChanged;
        Closed += (_, _) =>
        {
            engine.JobChanged -= OnJobChanged;
            // Esc, Cancel and the title bar all end up here; a drop that did not finish must not leave the job running.
            if (_job.State is TransferState.Queued or TransferState.Planning or TransferState.Running)
                _job.Cancel();
        };
        Loaded += (_, _) => Update();
    }

    private void OnJobChanged(object? sender, TransferJob job)
    {
        if (ReferenceEquals(job, _job))
            Dispatcher.BeginInvoke(Update);
    }

    private void Update()
    {
        if (!IsLoaded)
            return;
        if (_job.State is TransferState.Completed or TransferState.Failed or TransferState.Cancelled)
        {
            Close();
            return;
        }
        if (_job.State == TransferState.Queued)
        {
            var ahead = _engine.Jobs.Count(j => j.State is TransferState.Planning or TransferState.Running);
            Item.Text = ahead > 0 ? "Waiting for the transfer in progress to finish…" : "Starting…";
            return;
        }
        Item.Text = _job.CurrentItem;
        Bar.Value = _job.BytesTotal > 0 ? (double)_job.BytesDone / _job.BytesTotal : 0;
        Detail.Text = _job.State == TransferState.Planning
            ? "Listing folders…"
            : $"{Format.Size(_job.BytesDone)} of {Format.Size(_job.BytesTotal)}" +
              (_job.BytesPerSecond > 0 ? $"  ·  {Format.Rate(_job.BytesPerSecond)}" : "");
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
