using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Controls;

/// <summary>Reorder only within the originating list. A normal click is left to the button.</summary>
internal sealed class ToolReorder
{
    private readonly ItemsControl _list;
    private readonly Action<string, string> _move;
    private IPointer? _pointer;
    private Point _start;
    private Control? _source;
    private Control? _target;

    public ToolReorder(ItemsControl list, Action<string, string> move)
    {
        _list = list;
        _move = move;
        list.AddHandler(InputElement.PointerPressedEvent, Press, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, Move, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerReleasedEvent, Release, RoutingStrategies.Tunnel);
        list.PointerCaptureLost += (_, e) => { if (e.Source == list) Reset(); };
        list.DetachedFromVisualTree += (_, _) => Reset();
    }

    private Control? At(Point point) => _list.GetRealizedContainers().FirstOrDefault(c =>
        c.TranslatePoint(default, _list) is { } origin && new Rect(origin, c.Bounds.Size).Contains(point));

    private void Press(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed || e.Source is not Visual visual) return;
        _start = e.GetPosition(_list);
        var item = At(_start);
        if (item?.DataContext is not ToolCard { Home: true }) return;
        // Workspace action buttons must stay clickable and never initiate a drag.
        if (visual.GetSelfAndVisualAncestors().OfType<Button>().Any(b => !b.Classes.Contains("shortcut"))) return;
        _source = item;
        _pointer = e.Pointer;
    }

    private void Move(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _pointer || _source == null) return;
        if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed) { Reset(); return; }
        var point = e.GetPosition(_list);
        if (e.Pointer.Captured != _list)
        {
            if (((Vector)(point - _start)).Length < 5) return;
            e.Pointer.Capture(_list);
            _source.Classes.Add("drag-source");
        }
        var scroll = _list.FindAncestorOfType<ScrollViewer>();
        if (scroll != null)
        {
            var y = e.GetPosition(scroll).Y;
            var dy = y < 26 ? -18 : y > scroll.Bounds.Height - 26 ? 18 : 0;
            if (dy != 0) scroll.Offset += new Vector(0, dy);
        }
        _target?.Classes.Remove("drop-target");
        _target = At(point);
        if (_target != _source) _target?.Classes.Add("drop-target");
        e.Handled = true;
    }

    private void Release(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _pointer) return;
        var from = _source?.DataContext as ToolCard;
        var to = At(e.GetPosition(_list))?.DataContext as ToolCard;
        var dragged = e.Pointer.Captured == _list;
        Reset();
        if (!dragged) return;
        e.Handled = true;
        e.Pointer.Capture(null);
        if (from != null && to != null && from.Id != to.Id) _move(from.Id, to.Id);
    }

    private void Reset()
    {
        _source?.Classes.Remove("drag-source");
        _target?.Classes.Remove("drop-target");
        _source = _target = null;
        _pointer = null;
    }
}
