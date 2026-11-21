using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using NextTransfer.App.Views;

namespace NextTransfer.App.Behaviours;

/// <summary>
/// Explorer-style marquee selection: press on empty list space and drag. Ctrl adds to the existing selection.
/// Works in content coordinates (pixel scrolling), so the band survives scrolling; rows are hit-tested while realised.
/// </summary>
public sealed class RubberBandSelection
{
    private readonly ListView _list;
    private ScrollViewer? _scroller;
    private Point _startContent;
    private Point _startView;
    private bool _pending, _active;
    private HashSet<object> _initial = [];
    private BandAdorner? _adorner;

    public RubberBandSelection(ListView list)
    {
        _list = list;
        list.PreviewMouseLeftButtonDown += OnDown;
        list.PreviewMouseMove += OnMove;
        list.PreviewMouseLeftButtonUp += OnUp;
        list.LostMouseCapture += (_, _) => End();
    }

    private ScrollViewer? Scroller => _scroller ??= FindChild<ScrollViewer>(_list);

    private Point Offset => Scroller is { } s ? new Point(s.HorizontalOffset, s.VerticalOffset) : default;

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FilePane.FindAncestor<ListViewItem>(source) is not null ||
            FilePane.FindAncestor<GridViewColumnHeader>(source) is not null ||
            FilePane.FindAncestor<ScrollBar>(source) is not null ||
            FilePane.FindAncestor<Thumb>(source) is not null)
            return;

        _startView = e.GetPosition(_list);
        _startContent = _startView + (Vector)Offset;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        _initial = ctrl ? [.. _list.SelectedItems.Cast<object>()] : [];
        if (!ctrl)
            _list.SelectedItems.Clear();
        _pending = true;
        _list.Focus();
        _list.CaptureMouse();
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_pending || e.LeftButton != MouseButtonState.Pressed)
            return;
        var pos = e.GetPosition(_list);
        if (!_active)
        {
            if (Math.Abs(pos.X - _startView.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pos.Y - _startView.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _active = true;
            var layer = AdornerLayer.GetAdornerLayer(_list);
            if (layer is not null)
            {
                _adorner = new BandAdorner(_list);
                layer.Add(_adorner);
            }
        }

        AutoScroll(pos);
        var offset = Offset;
        var current = pos + (Vector)offset;
        var contentRect = new Rect(_startContent, current);
        var viewRect = new Rect(contentRect.TopLeft - (Vector)offset, contentRect.Size);
        _adorner?.Update(viewRect);

        foreach (var item in _list.Items)
        {
            if (_list.ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem c || !c.IsVisible)
                continue;
            var bounds = c.TransformToAncestor(_list).TransformBounds(new Rect(c.RenderSize));
            var hit = bounds.IntersectsWith(viewRect);
            var select = _initial.Contains(item) ^ hit;
            if (c.IsSelected != select)
                c.IsSelected = select;
        }
        e.Handled = true;
    }

    private void AutoScroll(Point pos)
    {
        if (Scroller is not { } s)
            return;
        const double edge = 24;
        if (pos.Y < edge)
            s.ScrollToVerticalOffset(s.VerticalOffset - 16);
        else if (pos.Y > _list.ActualHeight - edge)
            s.ScrollToVerticalOffset(s.VerticalOffset + 16);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pending)
            return;
        e.Handled = true;
        _list.ReleaseMouseCapture();
        End();
    }

    private void End()
    {
        if (_adorner is not null)
        {
            AdornerLayer.GetAdornerLayer(_list)?.Remove(_adorner);
            _adorner = null;
        }
        _pending = _active = false;
        _initial = [];
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;
            if (FindChild<T>(child) is { } deeper)
                return deeper;
        }
        return null;
    }

    private sealed class BandAdorner(UIElement adorned) : Adorner(adorned)
    {
        private Rect _rect;

        public void Update(Rect rect)
        {
            _rect = rect;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var accent = SystemColors.HighlightColor;
            var fill = new SolidColorBrush(Color.FromArgb(0x40, accent.R, accent.G, accent.B));
            var pen = new Pen(new SolidColorBrush(accent), 1);
            dc.PushClip(new RectangleGeometry(new Rect(AdornedElement.RenderSize)));
            dc.DrawRectangle(fill, pen, _rect);
            dc.Pop();
        }
    }
}
