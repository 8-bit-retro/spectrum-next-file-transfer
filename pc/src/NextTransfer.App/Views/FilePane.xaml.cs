using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NextTransfer.App.Behaviours;
using NextTransfer.App.ViewModels;

namespace NextTransfer.App.Views;

public partial class FilePane : UserControl
{
    private FilePaneViewModel? _vm;
    private readonly Dictionary<GridViewColumn, (SortColumn Column, string Label)> _columns;

    public FilePane()
    {
        InitializeComponent();
        _columns = new()
        {
            [NameColumn] = (SortColumn.Name, "Name"),
            [SizeColumn] = (SortColumn.Size, "Size"),
            [TypeColumn] = (SortColumn.Type, "Type"),
            [ModifiedColumn] = (SortColumn.Modified, "Modified"),
        };
        _ = new RubberBandSelection(List);
        _ = new PaneDragDrop(List, () => _vm, () => Main);
        DataContextChanged += OnDataContextChanged;
    }

    private MainViewModel? Main => Window.GetWindow(this)?.DataContext as MainViewModel;

    /// <summary>Moves keyboard focus into the list, onto the focused/selected row if there is one.</summary>
    public void FocusList()
    {
        if (_vm is null || !_vm.IsAvailable)
        {
            Focus();
            return;
        }
        var item = List.SelectedItem ?? (List.Items.Count > 0 ? List.Items[0] : null);
        if (item is null || !FocusItem(item, select: List.SelectedItem is null))
            List.Focus();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.ItemsReloaded -= OnItemsReloaded;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
        }
        _vm = e.NewValue as FilePaneViewModel;
        if (_vm is not null)
        {
            _vm.ItemsReloaded += OnItemsReloaded;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
        }
        UpdateHeaders();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilePaneViewModel.IsEditingPath) && _vm!.IsEditingPath)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                PathBox.Focus();
                PathBox.SelectAll();
            });
        }
    }

    private void OnItemsReloaded(object? sender, string? focusName)
    {
        if (_vm is null)
            return;
        UpdateHeaders();
        CrumbScroller.ScrollToRightEnd();
        var target = focusName is null ? null : _vm.Items.FirstOrDefault(i => string.Equals(i.Name, focusName, StringComparison.OrdinalIgnoreCase));
        if (IsKeyboardFocusWithin || (_vm.IsActive && Keyboard.FocusedElement is null))
        {
            target ??= _vm.Items.FirstOrDefault();
            if (target is not null)
                FocusItem(target, select: true);
            else
                List.Focus();
        }
        else if (target is not null)
        {
            List.SelectedItem = target;
            List.ScrollIntoView(target);
        }
        else if (List.Items.Count > 0)
        {
            List.ScrollIntoView(List.Items[0]);
        }
    }

    private bool FocusItem(object item, bool select)
    {
        if (select)
            List.SelectedItem = item;
        List.ScrollIntoView(item);
        List.UpdateLayout();
        if (List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem container)
        {
            container.Focus();
            return true;
        }
        return false;
    }

    private void UpdateHeaders()
    {
        foreach (var (column, (sort, label)) in _columns)
        {
            var arrow = _vm is not null && _vm.SortColumn == sort ? (_vm.SortDescending ? "  ▼" : "  ▲") : string.Empty;
            column.Header = label + arrow;
        }
    }

    // ---- Activation -----------------------------------------------------------------------------

    private void OnFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue && _vm is not null && !_vm.IsActive)
            Main?.SetActive(_vm);
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not null && !_vm.IsActive)
            Main?.SetActive(_vm);
    }

    // ---- List interaction -----------------------------------------------------------------------

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _vm?.SetSelection([.. List.SelectedItems.Cast<FileItemViewModel>()]);
        Main?.NotifyCommands();
    }

    private async void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift or ModifierKeys.Control))
            return;
        switch (e.Key)
        {
            case Key.Enter when Keyboard.Modifiers == ModifierKeys.None:
                e.Handled = true;
                if (FocusedOrSelected() is { IsContainer: true } item)
                    await _vm.OpenAsync(item);
                break;
            case Key.Back when Keyboard.Modifiers == ModifierKeys.None:
                e.Handled = true;
                await _vm.UpAsync();
                break;
            case Key.Space when Keyboard.Modifiers == ModifierKeys.None:
                if (Keyboard.FocusedElement is ListViewItem focused)
                {
                    e.Handled = true;
                    focused.IsSelected = !focused.IsSelected;
                }
                break;
            case Key.Delete when Keyboard.Modifiers == ModifierKeys.None:
                e.Handled = true;
                Execute(Main?.DeleteCommand);
                break;
            case Key.F2 when Keyboard.Modifiers == ModifierKeys.None:
                e.Handled = true;
                Execute(Main?.RenameCommand);
                break;
        }
    }

    private static void Execute(ICommand? command)
    {
        if (command?.CanExecute(null) == true)
            command.Execute(null);
    }

    private FileItemViewModel? FocusedOrSelected() =>
        (Keyboard.FocusedElement as ListViewItem)?.DataContext as FileItemViewModel ?? List.SelectedItem as FileItemViewModel;

    private async void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || e.ChangedButton != MouseButton.Left)
            return;
        if (ItemsControl.ContainerFromElement(List, (DependencyObject)e.OriginalSource) is ListViewItem { DataContext: FileItemViewModel item })
        {
            e.Handled = true;
            await _vm.OpenAsync(item);
        }
    }

    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (_vm is not null && e.OriginalSource is GridViewColumnHeader { Column: { } column } && _columns.TryGetValue(column, out var info))
        {
            _vm.SortBy(info.Column);
            UpdateHeaders();
        }
    }

    // ---- Breadcrumb editing ---------------------------------------------------------------------

    private void OnCrumbBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not null && !_vm.IsEditingPath && FindAncestor<Button>(e.OriginalSource as DependencyObject) is null)
        {
            _vm.BeginEditPath();
            e.Handled = true;
        }
    }

    private async void OnPathBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null)
            return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await _vm.CommitEditPathAsync();
            FocusList();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _vm.CancelEditPath();
            FocusList();
        }
    }

    private void OnPathBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e) => _vm?.CancelEditPath();

    internal static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null and not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }
}
