using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NextTransfer.App.Services;
using NextTransfer.Core;
using NextTransfer.Protocol;

namespace NextTransfer.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ConnectionService _service;
    private readonly AppSettings _settings;

    public MainViewModel(ConnectionService service, AppSettings settings)
    {
        _service = service;
        _settings = settings;
        Pc = new FilePaneViewModel("PC", "This PC", string.Empty, () => _settings.ShowHiddenFiles);
        Next = new FilePaneViewModel("Next", "Next", service.ListenerStatus, () => _settings.ShowHiddenFiles);
        Queue = new TransferQueueViewModel(service.Engine, System.Windows.Threading.Dispatcher.CurrentDispatcher);
        Connection = new ConnectionViewModel(service);

        Pc.PropertyChanged += OnPanePropertyChanged;
        Next.PropertyChanged += OnPanePropertyChanged;
        Pc.IsActive = true;
        Queue.JobFinished += OnJobFinished;
        service.PropertyChanged += OnServicePropertyChanged;
        service.Engine.ConflictResolver = DialogService.ResolveConflictAsync;
    }

    public FilePaneViewModel Pc { get; }
    public FilePaneViewModel Next { get; }
    public TransferQueueViewModel Queue { get; }
    public ConnectionViewModel Connection { get; }
    public IReadOnlyList<string> Log => _service.Log;
    public IFileSystem LocalFileSystem => _service.Local;
    public TransferEngine Engine => _service.Engine;

    public FilePaneViewModel ActivePane => Pc.IsActive ? Pc : Next;
    public FilePaneViewModel OtherPane => Pc.IsActive ? Next : Pc;

    public Task InitialiseAsync() => Pc.AttachAsync(_service.Local, _settings.PcPath);

    public void SetActive(FilePaneViewModel pane)
    {
        Pc.IsActive = pane == Pc;
        Next.IsActive = pane == Next;
        OnPropertyChanged(nameof(ActivePane));
        NotifyCommands();
    }

    public FilePaneViewModel Other(FilePaneViewModel pane) => pane == Pc ? Next : Pc;

    // ---- Transfers ----------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanTransfer))]
    private void Copy() => TransferSelection(JobOperation.Copy);

    [RelayCommand(CanExecute = nameof(CanTransfer))]
    private void Move() => TransferSelection(JobOperation.Move);

    private bool CanTransfer() =>
        ActivePane.FileSystem is not null && OtherPane.FileSystem is not null && !OtherPane.IsDriveList && ActivePane.Selection.Count > 0;

    private void TransferSelection(JobOperation op)
    {
        var src = ActivePane;
        var dst = OtherPane;
        if (!CanTransfer())
            return;
        var paths = src.Selection.Select(i => i.FullPath).ToList();
        var verb = op == JobOperation.Move ? "Move" : "Copy";
        var what = paths.Count == 1 ? $"'{src.Selection[0].Name}'" : $"{paths.Count} items";
        if (!DialogService.Confirm($"{verb}", $"{verb} {what} to {dst.Title} {dst.Path}?"))
            return;
        Transfer(op, src.FileSystem!, paths, dst.FileSystem!, dst.Path);
    }

    /// <summary>Queues a job; shared by the F5/F6 commands and drag and drop.</summary>
    public void Transfer(JobOperation op, IFileSystem source, IReadOnlyList<string> paths, IFileSystem destination, string destinationDir)
    {
        if (paths.Count == 0 || destinationDir.Length == 0)
            return;
        _service.Engine.Enqueue(op, source, paths, destination, destinationDir);
    }

    private void OnJobFinished(object? sender, TransferJob job)
    {
        foreach (var pane in new[] { Pc, Next })
        {
            if (pane.FileSystem is null || pane.IsDriveList)
            {
                if (pane.FileSystem is not null)
                    _ = pane.RefreshAsync();
                continue;
            }
            var sep = pane.FileSystem.Separator;
            var touched =
                (pane.FileSystem == job.Destination && PathUtil.IsSameOrBeneath(pane.Path, job.DestinationDir, sep)) ||
                (pane.FileSystem == job.Source && job.Operation == JobOperation.Move && job.SourcePaths.Any(p =>
                    string.Equals(pane.Path, PathUtil.GetParent(p, sep), StringComparison.OrdinalIgnoreCase) ||
                    PathUtil.IsSameOrBeneath(pane.Path, p, sep)));
            if (touched)
                _ = pane.RefreshAsync();
        }
    }

    // ---- File operations on the active pane ---------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanMakeDirectory))]
    private async Task MakeDirectoryAsync()
    {
        var pane = ActivePane;
        var fs = pane.FileSystem!;
        var name = DialogService.Prompt("New folder", $"Create a folder in {pane.Path}:", "New folder");
        if (string.IsNullOrWhiteSpace(name))
            return;
        name = fs.SanitiseName(name.Trim());
        await RunAsync("New folder", () => fs.CreateDirectoryAsync(PathUtil.Combine(pane.Path, name, fs.Separator)));
        await pane.RefreshAsync(name);
    }

    private bool CanMakeDirectory() => ActivePane.FileSystem is not null && !ActivePane.IsDriveList;

    [RelayCommand(CanExecute = nameof(CanRename))]
    private async Task RenameAsync()
    {
        var pane = ActivePane;
        var fs = pane.FileSystem!;
        var item = pane.Selection[0];
        var name = DialogService.Prompt("Rename", $"New name for '{item.Name}':", item.Name, selectStem: item.Kind == ItemKind.File);
        if (string.IsNullOrWhiteSpace(name) || name == item.Name)
            return;
        name = fs.SanitiseName(name.Trim());
        var target = PathUtil.Combine(pane.Path, name, fs.Separator);
        await RunAsync("Rename", () => fs.RenameAsync(item.FullPath, target));
        await pane.RefreshAsync(name);
    }

    private bool CanRename() =>
        ActivePane.FileSystem is not null && !ActivePane.IsDriveList && ActivePane.Selection.Count == 1;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        var pane = ActivePane;
        var fs = pane.FileSystem!;
        var items = pane.Selection.ToList();
        var what = items.Count == 1 ? $"'{items[0].Name}'" : $"these {items.Count} items";

        if (fs.Side == Side.Pc)
        {
            // PC: Recycle Bin, so mistakes can be undone from Explorer.
            if (!DialogService.Confirm("Delete", $"Move {what} to the Recycle Bin?"))
                return;
            try
            {
                RecycleBin.Send([.. items.Select(i => i.FullPath)], System.Windows.Application.Current.MainWindow);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                DialogService.Error("Delete", ex.Message);
            }
            await pane.RefreshAsync();
            return;
        }

        // Next: FAT on SD has no Recycle Bin, so this is permanent.
        if (!DialogService.Confirm("Delete", $"Permanently delete {what} from the Next?\n\nFolders are deleted with everything in them. The Next has no Recycle Bin, so this cannot be undone.", destructive: true))
            return;
        await RunAsync("Delete", async () =>
        {
            foreach (var item in items)
                await DeleteTreeAsync(fs, item.FullPath, item.Kind == ItemKind.Folder);
        });
        await pane.RefreshAsync();
    }

    private bool CanDelete() =>
        ActivePane.FileSystem is not null && !ActivePane.IsDriveList && ActivePane.Selection.Count > 0;

    private static async Task DeleteTreeAsync(IFileSystem fs, string path, bool isDirectory)
    {
        if (!isDirectory)
        {
            await fs.DeleteFileAsync(path);
            return;
        }
        foreach (var child in await fs.ListAsync(path))
            await DeleteTreeAsync(fs, PathUtil.Combine(path, child.Name, fs.Separator), child.IsDirectory);
        await fs.DeleteDirectoryAsync(path);
    }

    [RelayCommand]
    private Task RefreshAsync() => ActivePane.RefreshAsync();

    private static async Task RunAsync(string title, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (FilePaneViewModel.IsFileSystemError(ex))
        {
            DialogService.Error(title, ex.Message);
        }
    }

    // ---- Settings -----------------------------------------------------------------------------

    /// <summary>Applies an edited settings snapshot (called by the settings window on OK).</summary>
    public async Task ApplySettingsAsync(SettingsViewModel edited)
    {
        var hiddenChanged = edited.ShowHiddenFiles != _settings.ShowHiddenFiles;
        var restart = edited.ApplyTo(_settings);
        _settings.Save();
        ThemeService.Apply(_settings.Theme);
        _service.ApplyLinkSettings();
        if (restart)
            await _service.RestartAsync();
        if (hiddenChanged)
        {
            await Pc.RefreshAsync();
            await Next.RefreshAsync();
        }
    }

    public SettingsViewModel CreateSettings() => new(_settings);

    // ---- Update check -------------------------------------------------------------------------

    /// <summary>"NXFT x.y.z is available" once a newer release is found; null hides the link.</summary>
    [ObservableProperty]
    public partial string? UpdateText { get; set; }

    [ObservableProperty]
    public partial string? UpdateUrl { get; set; }

    /// <summary>Runs once after the window has loaded; awaited continuations return to the UI thread.</summary>
    public async Task CheckForUpdatesAsync()
    {
        if (!_settings.CheckForUpdates)
            return;
        if (await UpdateChecker.CheckAsync() is not { } update)
            return;
        UpdateUrl = update.Url;
        UpdateText = $"NXFT {update.Version} is available";
    }

    [RelayCommand]
    private void OpenUpdate()
    {
        if (UpdateUrl is null)
            return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UpdateUrl) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { /* no browser registered */ }
    }

    public void SaveState()
    {
        _settings.PcPath = Pc.Path;
        _settings.Save();
    }

    // ---- Plumbing -----------------------------------------------------------------------------

    private void OnServicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionService.ListenerStatus))
            Next.Placeholder = _service.ListenerStatus;
        if (e.PropertyName == nameof(ConnectionService.Connection))
        {
            _ = Next.AttachAsync(_service.Connection?.FileSystem);
            NotifyCommands();
        }
    }

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FilePaneViewModel.Path) or nameof(FilePaneViewModel.FileSystem))
            NotifyCommands();
    }

    /// <summary>Called by the view after selection changes, and internally after state changes.</summary>
    public void NotifyCommands()
    {
        CopyCommand.NotifyCanExecuteChanged();
        MoveCommand.NotifyCanExecuteChanged();
        MakeDirectoryCommand.NotifyCanExecuteChanged();
        RenameCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }
}
