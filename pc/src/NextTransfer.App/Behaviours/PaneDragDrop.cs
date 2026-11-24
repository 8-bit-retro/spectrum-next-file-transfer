using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NextTransfer.App.ViewModels;
using NextTransfer.App.Views;
using NextTransfer.Core;
using NextTransfer.Protocol;

namespace NextTransfer.App.Behaviours;

/// <summary>
/// Drag and drop for a file pane: between panes, within a pane (onto a folder row) and from Windows Explorer.
/// Default effect is Move on the same drive of the same machine, otherwise Copy; Ctrl forces Copy, Shift forces Move.
/// Dragging out of the app (phase 7c): PC items carry their own paths; Next items carry paths in a staging folder, and
/// are copied there when the button is released over another application, before the drop goes ahead.
/// </summary>
public sealed class PaneDragDrop
{
    private const string PaneFormat = "NextTransfer.PaneItems";

    private sealed record Payload(IFileSystem FileSystem, string[] Paths);

    /// <summary>A Next drag that may leave the app: where its items will be staged, and whether they were.</summary>
    private sealed class DragOut(IFileSystem source, string[] paths, string folder)
    {
        public IFileSystem Source => source;
        public string[] Paths => paths;
        public string Folder => folder;
        public bool Staged { get; set; }
    }

    private static readonly StagingArea Staging = new(StagingArea.DefaultRoot);

    private readonly ListView _list;
    private readonly Func<FilePaneViewModel?> _pane;
    private readonly Func<MainViewModel?> _main;
    private Point? _dragStart;
    private ListViewItem? _deferredClick;
    private DragOut? _out;
    private DragDropEffects _lastEffect;

    public PaneDragDrop(ListView list, Func<FilePaneViewModel?> pane, Func<MainViewModel?> main)
    {
        _list = list;
        _pane = pane;
        _main = main;
        list.AllowDrop = true;
        list.PreviewMouseLeftButtonDown += OnDown;
        list.PreviewMouseMove += OnMove;
        list.PreviewMouseLeftButtonUp += OnUp;
        list.DragEnter += OnDragOver;
        list.DragOver += OnDragOver;
        list.Drop += OnDrop;
        list.GiveFeedback += (_, e) => _lastEffect = e.Effects;
        list.QueryContinueDrag += OnQueryContinueDrag;
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _deferredClick = null;
        if (ItemsControl.ContainerFromElement(_list, (DependencyObject)e.OriginalSource) is not ListViewItem item || e.ClickCount > 1)
            return;
        _dragStart = e.GetPosition(_list);
        // Keep a multi-selection intact when the drag starts on one of its rows; apply the click on mouse-up instead.
        if (item.IsSelected && _list.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            _deferredClick = item;
            item.Focus();
            e.Handled = true;
        }
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed)
            return;
        var pos = e.GetPosition(_list);
        if (Math.Abs(pos.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _dragStart = null;
        _deferredClick = null;
        if (_pane()?.FileSystem is not { } fs || _list.SelectedItems.Count == 0)
            return;
        var paths = _list.SelectedItems.Cast<FileItemViewModel>().Select(i => i.FullPath).ToArray();
        var data = new DataObject(PaneFormat, new Payload(fs, paths));
        _out = null;
        _lastEffect = DragDropEffects.None;
        if (_main() is { } main && !paths.Any(PathUtil.IsRoot))
        {
            if (fs.Side == Side.Next)
            {
                var folder = Staging.CreateFolder();
                _out = new DragOut(fs, paths, folder);
                data.SetData(DataFormats.FileDrop, StagingArea.StagedPaths(fs, paths, main.LocalFileSystem, folder));
                // Explorer would default to Move (staging and target usually share a drive); the Next keeps its files either way.
                data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Copy)));
            }
            else
                data.SetData(DataFormats.FileDrop, paths);
        }
        DragDropEffects result;
        try
        {
            result = DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            if (_out is { Staged: false } unused)
                TryDelete(unused.Folder);
            _out = null;
        }
        // Explorer may have moved PC items away.
        if (fs.Side == Side.Pc && result == DragDropEffects.Move && _pane() is { } pane)
            _ = pane.RefreshAsync();
    }

    /// <summary>
    /// On release over another application, copy the dragged Next items into the staging folder first (with a progress
    /// dialog); the drop then goes ahead and the target copies them from there. Drops inside the app take the pane path.
    /// </summary>
    private void OnQueryContinueDrag(object sender, QueryContinueDragEventArgs e)
    {
        if (_out is not { } drag || e.EscapePressed || e.KeyStates.HasFlag(DragDropKeyStates.LeftMouseButton))
            return;
        if (_lastEffect == DragDropEffects.None || IsOwnWindowUnderCursor() || _main() is not { } main)
            return;
        e.Handled = true;
        var job = main.Engine.Enqueue(JobOperation.Copy, drag.Source, drag.Paths, main.LocalFileSystem, drag.Folder);
        new StagingDialog(main.Engine, job) { Owner = Window.GetWindow(_list) }.ShowDialog();
        drag.Staged = job.State == TransferState.Completed;
        e.Action = drag.Staged ? DragAction.Drop : DragAction.Cancel;
        if (job.State == TransferState.Failed)
            MessageBox.Show(Window.GetWindow(_list)!, $"Could not copy from the Next: {job.Error}", "Drag to another application",
                MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static void TryDelete(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // purged at the next start-up
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    private static bool IsOwnWindowUnderCursor()
    {
        if (!GetCursorPos(out var p))
            return true;   // unknown: behave as an in-app drop (no staging)
        var hwnd = WindowFromPoint(p);
        if (hwnd == IntPtr.Zero)
            return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_deferredClick is { } item)
        {
            _list.SelectedItems.Clear();
            item.IsSelected = true;
            item.Focus();
        }
        _dragStart = null;
        _deferredClick = null;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = Evaluate(e) is { } plan ? (plan.Op == JobOperation.Move ? DragDropEffects.Move : DragDropEffects.Copy) : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Evaluate(e) is not { } plan || _main() is not { } main || _pane()?.FileSystem is not { } destination)
            return;
        main.Transfer(plan.Op, plan.Source, plan.Paths, destination, plan.TargetDir);
        e.Effects = plan.Op == JobOperation.Move ? DragDropEffects.Move : DragDropEffects.Copy;
    }

    private sealed record Plan(JobOperation Op, IFileSystem Source, string[] Paths, string TargetDir);

    private Plan? Evaluate(DragEventArgs e)
    {
        if (_pane() is not { FileSystem: { } destination } pane || _main() is not { } main)
            return null;

        IFileSystem source;
        string[] paths;
        if (e.Data.GetData(PaneFormat) is Payload payload)
        {
            source = payload.FileSystem;
            paths = payload.Paths;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            source = main.LocalFileSystem;
            paths = [.. files.Select(f => PathUtil.Normalise(f, source.Separator))];
        }
        else
        {
            return null;
        }
        if (paths.Length == 0)
            return null;

        // Target: a folder/drive row under the cursor (not one being dragged), else the pane's current folder.
        var target = pane.Path;
        if (ItemsControl.ContainerFromElement(_list, (DependencyObject)e.OriginalSource) is ListViewItem { DataContext: FileItemViewModel { IsContainer: true } row }
            && !(source == destination && paths.Contains(row.FullPath, StringComparer.OrdinalIgnoreCase)))
            target = row.FullPath;
        if (target.Length == 0)
            return null;

        var sameMachine = source.Side == destination.Side;
        if (sameMachine)
        {
            var sep = destination.Separator;
            foreach (var p in paths)
            {
                if (PathUtil.IsSameOrBeneath(target, p, sep) ||
                    string.Equals(PathUtil.GetParent(p, sep), target, StringComparison.OrdinalIgnoreCase))
                    return null;
            }
        }

        var keys = e.KeyStates;
        JobOperation op;
        if (keys.HasFlag(DragDropKeyStates.ControlKey))
            op = JobOperation.Copy;
        else if (keys.HasFlag(DragDropKeyStates.ShiftKey))
            op = JobOperation.Move;
        else
            op = sameMachine && PathUtil.SameDrive(paths[0], target) ? JobOperation.Move : JobOperation.Copy;

        var allowed = op == JobOperation.Move ? DragDropEffects.Move : DragDropEffects.Copy;
        if ((e.AllowedEffects & allowed) == 0)
            op = op == JobOperation.Move ? JobOperation.Copy : JobOperation.Move;
        if ((e.AllowedEffects & (op == JobOperation.Move ? DragDropEffects.Move : DragDropEffects.Copy)) == 0)
            return null;

        return new Plan(op, source, paths, target);
    }
}
