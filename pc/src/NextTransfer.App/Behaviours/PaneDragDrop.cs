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
/// </summary>
public sealed class PaneDragDrop
{
    private const string PaneFormat = "NextTransfer.PaneItems";

    private sealed record Payload(IFileSystem FileSystem, string[] Paths);

    private readonly ListView _list;
    private readonly Func<FilePaneViewModel?> _pane;
    private readonly Func<MainViewModel?> _main;
    private Point? _dragStart;
    private ListViewItem? _deferredClick;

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
        DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move);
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
