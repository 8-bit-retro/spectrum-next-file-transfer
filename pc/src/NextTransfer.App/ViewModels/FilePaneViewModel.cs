using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NextTransfer.App.Services;
using NextTransfer.Core;
using NextTransfer.Protocol;

namespace NextTransfer.App.ViewModels;

public enum SortColumn { Name, Size, Type, Modified }

/// <summary>One side of the dual-pane browser, bound to an <see cref="IFileSystem"/> and a current path ("" = drive list).</summary>
public sealed partial class FilePaneViewModel : ObservableObject
{
    private readonly Func<bool> _showHidden;
    private List<FileItemViewModel> _all = [];
    private CancellationTokenSource? _loadCts;
    private bool _suppressDriveNavigation;
    private long? _freeBytes;

    public FilePaneViewModel(string title, string rootLabel, string placeholder, Func<bool> showHidden)
    {
        Title = title;
        RootLabel = rootLabel;
        _showHidden = showHidden;
        Placeholder = placeholder;
    }

    public string Title { get; }
    public string RootLabel { get; }

    public ObservableCollection<FileItemViewModel> Items { get; } = [];
    public ObservableCollection<CrumbViewModel> Breadcrumbs { get; } = [];
    public ObservableCollection<DriveOption> Drives { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable))]
    public partial IFileSystem? FileSystem { get; private set; }

    public bool IsAvailable => FileSystem is not null;

    [ObservableProperty]
    public partial string Placeholder { get; set; }

    [ObservableProperty]
    public partial string Path { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial bool IsEditingPath { get; set; }

    [ObservableProperty]
    public partial string EditablePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial DriveOption? SelectedDrive { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? ErrorText { get; private set; }

    public SortColumn SortColumn { get; private set; } = SortColumn.Name;
    public bool SortDescending { get; private set; }

    public IReadOnlyList<FileItemViewModel> Selection { get; private set; } = [];

    public bool IsDriveList => Path.Length == 0;

    /// <summary>Raised after Items is repopulated; the argument is the name to focus, if any.</summary>
    public event EventHandler<string?>? ItemsReloaded;

    public async Task AttachAsync(IFileSystem? fileSystem, string path = "")
    {
        _loadCts?.Cancel();
        FileSystem = fileSystem;
        Items.Clear();
        Drives.Clear();
        _all = [];
        Selection = [];
        Path = string.Empty;
        UpdateBreadcrumbs();
        ErrorText = null;
        StatusText = string.Empty;
        if (fileSystem is null)
            return;
        await LoadDrivesAsync();
        if (!await NavigateCoreAsync(path, null) && path.Length > 0)
            await NavigateCoreAsync(string.Empty, null);
    }

    [RelayCommand]
    public Task NavigateAsync(string? path) => NavigateCoreAsync(path ?? string.Empty, null);

    public async Task OpenAsync(FileItemViewModel item)
    {
        if (item.IsContainer)
            await NavigateCoreAsync(item.FullPath, null);
    }

    [RelayCommand]
    public async Task UpAsync()
    {
        if (FileSystem is null)
            return;
        var parent = PathUtil.GetParent(Path, FileSystem.Separator);
        if (parent is null)
            return;
        var from = PathUtil.IsRoot(Path) ? Path : PathUtil.GetName(Path, FileSystem.Separator);
        await NavigateCoreAsync(parent, from);
    }

    /// <summary>Reloads the current folder, keeping the focused name; climbs to the nearest existing ancestor if it vanished.</summary>
    [RelayCommand]
    public async Task RefreshAsync(string? focusName = null)
    {
        if (FileSystem is null)
            return;
        await LoadDrivesAsync();
        var path = Path;
        focusName ??= Selection.FirstOrDefault()?.Name;
        while (!await NavigateCoreAsync(path, focusName, reportErrors: false))
        {
            var parent = PathUtil.GetParent(path, FileSystem.Separator);
            if (parent is null)
                return;
            path = parent;
            focusName = null;
        }
    }

    public void BeginEditPath()
    {
        if (FileSystem is null)
            return;
        EditablePath = Path;
        IsEditingPath = true;
    }

    public void CancelEditPath() => IsEditingPath = false;

    public async Task CommitEditPathAsync()
    {
        IsEditingPath = false;
        if (FileSystem is null)
            return;
        var text = EditablePath.Trim().Trim('"');
        if (text.Length == 1 && char.IsAsciiLetter(text[0]))
            text += ":";
        await NavigateCoreAsync(PathUtil.Normalise(text, FileSystem.Separator), null);
    }

    public void SetSelection(IReadOnlyList<FileItemViewModel> selection)
    {
        Selection = selection;
        UpdateStatus();
    }

    public void SortBy(SortColumn column)
    {
        SortDescending = column == SortColumn && !SortDescending;
        SortColumn = column;
        var focus = Selection.FirstOrDefault()?.Name;
        Populate(focus);
    }

    partial void OnSelectedDriveChanged(DriveOption? value)
    {
        if (_suppressDriveNavigation || value is null || FileSystem is null)
            return;
        if (!PathUtil.SameDrive(Path, value.Root) || IsDriveList)
            _ = NavigateCoreAsync(value.Root, null);
    }

    private async Task LoadDrivesAsync()
    {
        if (FileSystem is null)
            return;
        try
        {
            var drives = await FileSystem.GetDrivesAsync();
            _suppressDriveNavigation = true;
            Drives.Clear();
            foreach (var d in drives.OrderBy(d => d.Letter))
            {
                var label = string.IsNullOrWhiteSpace(d.Label) ? $"{d.Letter}:" : $"{d.Letter}: {d.Label}";
                Drives.Add(new DriveOption(d.Letter, label, PathUtil.Root(d.Letter, FileSystem.Separator), d.FreeKiB * 1024L));
            }
            SyncSelectedDrive();
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            ErrorText = ex.Message;
        }
        finally
        {
            _suppressDriveNavigation = false;
        }
    }

    private async Task<bool> NavigateCoreAsync(string path, string? focusName, bool reportErrors = true)
    {
        var fs = FileSystem;
        if (fs is null)
            return false;
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            List<FileItemViewModel> items;
            if (path.Length == 0)
            {
                var drives = await fs.GetDrivesAsync(cts.Token);
                items = [.. drives.Select(d => FileItemViewModel.FromDrive(d, fs.Separator))];
            }
            else
            {
                var entries = await fs.ListAsync(path, cts.Token);
                var showHidden = _showHidden();
                items = [.. entries
                    .Where(e => showHidden || (e.Attributes & (FatAttributes.Hidden | FatAttributes.System)) == 0)
                    .Select(e => FileItemViewModel.FromEntry(e, path, fs.Separator))];
            }
            if (cts.IsCancellationRequested || fs != FileSystem)
                return true;
            _all = items;
            Path = path;
            ErrorText = null;
            UpdateBreadcrumbs();
            SyncSelectedDrive();
            Populate(focusName);
            return true;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            if (reportErrors && !cts.IsCancellationRequested)
                ErrorText = ex.Message;
            return false;
        }
        finally
        {
            if (_loadCts == cts)
                IsBusy = false;
        }
    }

    private void Populate(string? focusName)
    {
        IEnumerable<FileItemViewModel> sorted = SortColumn switch
        {
            SortColumn.Size => Order(i => i.Size),
            SortColumn.Type => Order(i => i.TypeText, StringComparer.CurrentCultureIgnoreCase),
            SortColumn.Modified => Order(i => i.Modified ?? DateTime.MinValue),
            _ => Order(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        Items.Clear();
        foreach (var item in sorted)
            Items.Add(item);
        Selection = [];
        UpdateStatus();
        ItemsReloaded?.Invoke(this, focusName);
    }

    /// <summary>Folders (and drives) always precede files, whatever the direction; ties break on name.</summary>
    private IEnumerable<FileItemViewModel> Order<TKey>(Func<FileItemViewModel, TKey> key, IComparer<TKey>? comparer = null)
    {
        var groups = _all.OrderBy(i => i.IsContainer ? 0 : 1);
        var ordered = SortDescending ? groups.ThenByDescending(key, comparer) : groups.ThenBy(key, comparer);
        return ordered.ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase);
    }

    private void UpdateBreadcrumbs()
    {
        Breadcrumbs.Clear();
        if (FileSystem is null)
            return;
        var first = true;
        foreach (var crumb in PathUtil.Breadcrumbs(Path, RootLabel, FileSystem.Separator))
        {
            Breadcrumbs.Add(new CrumbViewModel(crumb.Label, crumb.Path, first));
            first = false;
        }
    }

    private void SyncSelectedDrive()
    {
        var wasSuppressed = _suppressDriveNavigation;
        _suppressDriveNavigation = true;
        SelectedDrive = Path.Length == 0 ? null : Drives.FirstOrDefault(d => PathUtil.SameDrive(d.Root, Path));
        _freeBytes = SelectedDrive?.FreeBytes;
        _suppressDriveNavigation = wasSuppressed;
    }

    private void UpdateStatus()
    {
        var folders = _all.Count(i => i.IsContainer);
        var files = _all.Count - folders;
        var parts = new List<string>
        {
            IsDriveList ? Plural(_all.Count, "drive") : $"{Plural(folders, "folder")}, {Plural(files, "file")}",
        };
        if (Selection.Count > 0)
        {
            var bytes = Selection.Where(i => i.Kind == ItemKind.File).Sum(i => i.Size);
            parts.Add($"{Selection.Count} selected" + (bytes > 0 ? $" ({Format.Size(bytes)})" : string.Empty));
        }
        if (!IsDriveList && _freeBytes is { } free)
            parts.Add($"{Format.Size(free)} free");
        StatusText = string.Join("  ·  ", parts);
    }

    private static string Plural(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    public static bool IsFileSystemError(Exception ex) =>
        ex is ProtocolException or LinkException or IOException or UnauthorizedAccessException or ObjectDisposedException;
}
