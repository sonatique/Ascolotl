using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using AdocNet.Layout;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Path = Avalonia.Controls.Shapes.Path;

namespace Ascolotl.App.Views;

/// <summary>The handles beside the pointer: they drag a block, or a row or column of a table, to another place. The keyboard
/// has Ctrl+Shift+Up and Down for a block, and the menus for rows and columns.</summary>
public partial class PreviewView
{
    private enum Dragged { Block, Row, Column }

    /// <param name="First">The first block, row or column taken along, and <paramref name="Last"/> the last.</param>
    /// <param name="From">Where the button went down, on <see cref="_pages"/>.</param>
    private sealed record Drag(Dragged What, DocumentViewModel Doc, int Block, int First, int Last, Point From)
    {
        /// <summary>Where it can go: how far along the page, and what would follow it there. None yet: a click so far.</summary>
        public List<(double At, int Before)> Places { get; } = [];
        public int Before { get; set; }
    }

    private Drag? _drag;

    // Where the mouse is in the view, with no button down; null when it is elsewhere.
    private Point? _pointer;

    // The block, row and column the handles in view are for; -1 for none.
    private (int Block, int Row, int Column) _handled = (-1, -1, -1);

    private readonly Border _blockHandle = Handle(12, 22, "M3 5 h2 v2 h-2 Z M7 5 h2 v2 h-2 Z M3 10 h2 v2 h-2 Z M7 10 h2 v2 h-2 Z M3 15 h2 v2 h-2 Z M7 15 h2 v2 h-2 Z");
    private readonly Border _rowHandle = Handle(10, 22, "M5 2 a2 2 0 0 1 2 2 V18 a2 2 0 0 1 -4 0 V4 a2 2 0 0 1 2 -2 Z");
    private readonly Border _columnHandle = Handle(22, 10, "M2 5 a2 2 0 0 1 2 -2 H18 a2 2 0 0 1 0 4 H4 a2 2 0 0 1 -2 -2 Z");
    private readonly Border _dropLine = new() { CornerRadius = new CornerRadius(1), IsVisible = false };
    private readonly Border _draggedBox = new() { CornerRadius = new CornerRadius(4), Opacity = 0.15, IsVisible = false };

    private static Border Handle(double width, double height, string shape)
    {
        var handle = new Border
        {
            Classes = { "drag-handle" }, Width = width, Height = height, IsVisible = false,
            Child = new Path { Data = Geometry.Parse(shape) },
        };
        ToolTip.SetTip(handle, Strings.DragHandleTip);
        AutomationProperties.SetAccessibilityView(handle, AccessibilityView.Raw); // for the mouse only
        return handle;
    }

    private void InitHandles()
    {
        foreach (var mark in new[] { _dropLine, _draggedBox })
            mark.Bind(Border.BackgroundProperty, this.GetResourceObservable("ForgeAccentBrush"));
        _pages.Children.Add(new Canvas { IsHitTestVisible = false, ZIndex = 1, Children = { _draggedBox, _dropLine } });
        _pages.Children.Add(new Canvas { ZIndex = 2, Children = { _blockHandle, _rowHandle, _columnHandle } });
        PreviewScroll.PointerExited += (_, _) =>
        {
            _pointer = null;
            PlaceHandles();
            PlaceFolds();
        };
        PreviewScroll.PointerCaptureLost += (_, _) =>
        {
            EndDrag();
            EndSizing();
        };
    }

    private Rect? OnPages(Visual v) => v.TranslatePoint(default, _pages) is { } a
        && v.TranslatePoint(new Point(v.Bounds.Width, v.Bounds.Height), _pages) is { } b ? new Rect(a, b) : null;

    /// <summary>What of block <paramref name="i"/> is on the page: while a text of it is open, the block around that.</summary>
    private Control SlotAt(int i) => _activeEdit is { } open && i == _current && SlotOf(open) is { } slot ? slot : _blockMap[i].Vis;

    /// <summary>The grid of a table whose every cell is one row and one column, as dragging them needs.</summary>
    private static Grid? PlainGrid(Control slot, TableLayout table) =>
        (slot as Grid ?? FindDescendantGrid(slot)) is { } grid && table.Rows.Count > 0 && grid.Children.Count == table.Rows.Count * table.Rows[0].Cells.Count
            && table.Rows.All(r => r.Cells.Count == table.Rows[0].Cells.Count && r.Cells.All(c => c is { ColSpan: 1, RowSpan: 1 })) ? grid : null;

    /// <summary>The block the pointer is level with; -1 for none.</summary>
    private int PointedBlock() => _pointer is { } at && _mainVm?.PagePreview != true && _renderedRoot is { } root && PreviewScroll.TranslatePoint(at, root) is { } on
        ? Enumerable.Range(0, _blockMap.Count).FirstOrDefault(i => SlotAt(i) is { IsVisible: true } v && v.Bounds.Bottom + 6 >= on.Y, -1) : -1;

    /// <summary>The height of <paramref name="slot"/>'s first line, whatever its size, on the pages.</summary>
    private double FirstLineMiddle(Control slot, Rect box)
    {
        var text = slot.GetSelfAndVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.IsEffectivelyVisible);
        return text?.TextLayout.TextLines is [{ } line, ..] && text.TranslatePoint(new Point(0, text.Padding.Top + line.Height / 2), _pages) is { } p
            ? p.Y : box.Top + Math.Min(box.Height, 24) / 2;
    }

    private void PlaceHandles()
    {
        if (_drag is not null || _sizing is not null || _blockHandle.IsPointerOver || _rowHandle.IsPointerOver || _columnHandle.IsPointerOver) return;
        Point? block = null, row = null, column = null;
        _handled = (-1, -1, -1);
        if (_pointer is { } at && !Reading && _renderedRoot is { } root && PointedBlock() is >= 0 and var i
            && SlotAt(i) is var slot && OnPages(slot) is { } box && root.TranslatePoint(default, _pages) is { } edge)
        {
            _handled = (i, -1, -1);
            if (!StaysOnTop(i))
            {
                block = new Point(edge.X - 19, FirstLineMiddle(slot, box) - _blockHandle.Height / 2);
            }
            if (_blockMap[i].Block is TableLayout table && PlainGrid(slot, table) is { } grid && PreviewScroll.TranslatePoint(at, grid) is { } inGrid)
            {
                var inside = new Point(Math.Clamp(inGrid.X, 1, Math.Max(1, grid.Bounds.Width - 1)), Math.Clamp(inGrid.Y, 1, Math.Max(1, grid.Bounds.Height - 1)));
                if (grid.Children.FirstOrDefault(c => c.Bounds.Contains(inside)) is { } cell && OnPages(cell) is { } cellBox && OnPages(grid) is { } gridBox)
                {
                    var (r, c) = Math.DivRem(grid.Children.IndexOf(cell), table.Rows[0].Cells.Count);
                    _handled = (i, r, c);
                    if (table.Rows.Count > (table.HasHeader ? 2 : 1) && (r > 0 || !table.HasHeader))
                        row = new Point(gridBox.X - _rowHandle.Width / 2, cellBox.Center.Y - _rowHandle.Height / 2);
                    if (table.Rows[0].Cells.Count > 1)
                        column = new Point(cellBox.Center.X - _columnHandle.Width / 2, gridBox.Y - _columnHandle.Height / 2);
                }
            }
        }
        Show(_blockHandle, block);
        Show(_rowHandle, row);
        Show(_columnHandle, column);
    }

    /// <summary>A press on a handle: what it is for goes with the mouse from here. False for a press elsewhere.</summary>
    private bool PressHandle(Visual? src, PointerPressedEventArgs e)
    {
        Dragged? pressed = IsAncestorOrSelf(_blockHandle, src) ? Dragged.Block : IsAncestorOrSelf(_rowHandle, src) ? Dragged.Row
            : IsAncestorOrSelf(_columnHandle, src) ? Dragged.Column : null;
        if (pressed is not { } what) return false;
        e.Handled = true;
        var (block, row, column) = _handled;
        if (_doc is null || block < 0 || block >= _blockMap.Count) return true;
        CommitBlockEdit();
        if (Selection is not var (from, to) || block < from || block > to) // else the selected blocks go together
        {
            ClearSelection();
            FocusBlock(block, bringIntoView: false);
        }
        var (first, last) = what switch { Dragged.Block => BlocksAt(block), Dragged.Row => (row, row), _ => (column, column) };
        _drag = new Drag(what, _doc, block, first, last, e.GetPosition(_pages));
        e.Pointer.Capture(PreviewScroll);
        return true;
    }

    /// <summary>The mouse moved with a handle held: a line shows where it would go. False when none is held.</summary>
    private bool DragOn(PointerEventArgs e)
    {
        if (_drag is not { } drag) return false;
        var at = e.GetPosition(_pages);
        if (drag.Places.Count == 0 && Math.Abs(at.X - drag.From.X) + Math.Abs(at.Y - drag.From.Y) < 5) return true; // a click, held a little unsteadily
        if (PlacesOf(drag) is not { } within) return true; // the page is being drawn
        var across = drag.What == Dragged.Column;
        var (place, before) = drag.Places.MinBy(p => Math.Abs(p.At - (across ? at.X : at.Y)));
        drag.Before = before;
        Canvas.SetLeft(_dropLine, across ? place - 1 : within.X);
        Canvas.SetTop(_dropLine, across ? within.Y : place - 1);
        (_dropLine.Width, _dropLine.Height) = across ? (2d, within.Height) : (within.Width, 2d);
        _dropLine.IsVisible = _draggedBox.IsVisible = true;
        ScrollAtEdge(e);
        return true;
    }

    /// <summary>Finds where <paramref name="drag"/> can go, on the page as it is now, and marks what is dragged. The room they are in, or null for none.</summary>
    private Rect? PlacesOf(Drag drag)
    {
        drag.Places.Clear();
        if (drag.Block >= _blockMap.Count || _renderedRoot is not { } root) return null;
        List<(int Index, Rect? Box)> items;
        Rect? room;
        if (drag.What == Dragged.Block)
        {
            items = [.. Enumerable.Range(0, _blockMap.Count).Where(i => !StaysOnTop(i) && _blockMap[i].Vis.IsVisible).Select(i => (i, OnPages(_blockMap[i].Vis)))];
            room = OnPages(root);
        }
        else
        {
            if (_blockMap[drag.Block] is not (var vis, TableLayout table) || PlainGrid(vis, table) is not { } grid) return null;
            var columns = table.Rows[0].Cells.Count;
            items = drag.What == Dragged.Column ? [.. Enumerable.Range(0, columns).Select(c => (c, OnPages(grid.Children[c])))]
                : [.. Enumerable.Range(0, table.Rows.Count).Skip(table.HasHeader ? 1 : 0).Select(r => (r, OnPages(grid.Children[r * columns])))];
            room = OnPages(grid);
        }
        if (room is not { } within || items.Count == 0 || items.Any(i => i.Box is null)) return null;
        Rect? taken = null;
        double? end = null;
        foreach (var (index, box) in items)
        {
            var (from, to) = drag.What == Dragged.Column ? (box!.Value.Left, box.Value.Right) : (box!.Value.Top, box.Value.Bottom);
            if (drag.What != Dragged.Block || index == drag.First || EndsFold(drag.Last, index)) drag.Places.Add(((end + from) / 2 ?? from, index));
            end = to;
            if (index >= drag.First && index <= drag.Last) taken = taken?.Union(box.Value) ?? box;
        }
        drag.Places.Add((end!.Value, drag.What == Dragged.Block ? _blockMap.Count : items[^1].Index + 1)); // below all that is folded too
        if (taken is { } t)
        {
            if (drag.What == Dragged.Column) t = t.WithHeight(within.Height);
            else t = t.WithX(within.X).WithWidth(within.Width);
            Canvas.SetLeft(_draggedBox, t.X);
            Canvas.SetTop(_draggedBox, t.Y);
            (_draggedBox.Width, _draggedBox.Height) = (t.Width, t.Height);
        }
        return within;
    }

    /// <summary>The button let go: what was dragged goes to the line, or, for a click, its menu opens. False when no handle was held.</summary>
    private bool DropDrag(PointerReleasedEventArgs e)
    {
        if (_drag is not { } drag) return false;
        DragOn(e); // the page may have been drawn anew since the mouse last moved
        EndDrag();
        e.Pointer.Capture(null);
        if (drag.Doc != _doc || drag.Block >= _blockMap.Count || !PanelIsCurrent()) return true;
        var (vis, block) = _blockMap[drag.Block];
        var table = block as TableLayout;
        var (row, column) = drag.What switch { Dragged.Row => (drag.First, 0), Dragged.Column => (0, drag.First), _ => (-1, -1) };
        if (drag.Places.Count == 0)
        {
            var on = table is not null && row >= 0 ? CellControl(vis, table, row, column) ?? vis : vis;
            ShowBlockContextMenu(vis, block, on, on.TranslatePoint(new Point(1, 1), PreviewScroll) ?? default);
            return true;
        }
        var step = drag.Before > drag.Last ? drag.Before - drag.Last - 1 : Math.Min(0, drag.Before - drag.First);
        if (step == 0) return true;
        if (drag.What == Dragged.Block) _refocusCurrent = MoveBlock(drag.Block, step);
        else if (table is not null && row < table.Rows.Count && CellSlice(table, row, column) is (var start, _))
            _refocusCurrent = TableEditAt(start, (drag.What, step < 0) switch
            {
                (Dragged.Row, true) => TableOp.MoveRowUp,
                (Dragged.Row, false) => TableOp.MoveRowDown,
                (_, true) => TableOp.MoveColumnLeft,
                _ => TableOp.MoveColumnRight,
            }, Math.Abs(step));
        else if (_mainVm is not null) _mainVm.StatusText = Strings.StatusBlockFromIncludeCannotModify;
        return true;
    }

    private void EndDrag()
    {
        _drag = null;
        _pointer = null; // the page is drawn anew: the handles show again once the mouse moves
        _dropLine.IsVisible = _draggedBox.IsVisible = false;
        _blockHandle.IsVisible = _rowHandle.IsVisible = _columnHandle.IsVisible = false;
    }
}
