using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AdocNet.Layout;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;
using Path = Avalonia.Controls.Shapes.Path;

namespace Ascolotl.App.Views;

/// <summary>The document's problems on the page: a mark beside each block that has one, which opens
/// it in the Problems list, and an outline round the cell, row or block of the open one.</summary>
public partial class PreviewView
{
    private readonly Canvas _problemLayer = new() { ZIndex = 2 };
    private readonly Border _problemOutline = new()
    {
        IsHitTestVisible = false, IsVisible = false, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(3),
    };

    // The problem whose outline a click on the page put away, until another one is opened.
    private DocumentDiagnostic? _outlineDismissed;

    private void InitProblems()
    {
        _problemOutline.Bind(Border.BorderBrushProperty, this.GetResourceObservable("ForgeWarningBrush"));
        _pages.Children.Add(_problemLayer);
        _pages.Children.Add(new Canvas { IsHitTestVisible = false, ZIndex = 1, Children = { _problemOutline } });
    }

    /// <summary>The block whose source holds <paramref name="line"/>: the innermost, the last that starts before it and ends after it; -1 for none.
    /// Not <see cref="BlockAtLine"/>: a block made for the page (one whose source is the document's first line) would take every problem after it.</summary>
    private int ProblemBlock(int line) => _blockMap.FindLastIndex(b =>
        IncludeExpansionMap.AstLineToEditor(_astToEditor, b.Block.Source.Start.Line - 1, fallback: -1) is >= 0 and var start && start <= line
        && IncludeExpansionMap.AstLineToEditor(_astToEditor, b.Block.Source.End.Line - 1, fallback: -1) >= line);

    /// <summary>The problems a mark shows: the document's own, on a line of the page.</summary>
    private IEnumerable<DocumentDiagnostic> PageProblems() =>
        _doc?.Diagnostics.Where(d => !d.IsSpelling && !d.IsUnanchored) ?? [];

    // Which blocks have problems, found again only when the problems or the blocks change: the marks move at every layout pass.
    private (object? Problems, object Blocks, int[] Lines, List<(int Block, string Tip)> Marked) _marked = (null, new(), [], []);

    private List<(int Block, string Tip)> MarkedBlocks()
    {
        if (!ReferenceEquals(_marked.Problems, _doc?.Diagnostics) || !ReferenceEquals(_marked.Blocks, _blockMap) || !ReferenceEquals(_marked.Lines, _astToEditor))
            _marked = (_doc?.Diagnostics, _blockMap, _astToEditor, [.. PageProblems().GroupBy(d => ProblemBlock(d.Line)).Where(g => g.Key >= 0)
                .Select(g => (g.Key, string.Join("\n", g.Select(d => d.Message))))]);
        return _marked.Marked;
    }

    /// <summary>The marks, reused and only moved, as the fold arrows are: one per block with a problem.</summary>
    private void PlaceProblemMarks()
    {
        var marks = new List<(int Block, Point At, string Tip)>();
        if (!Reading && _mainVm?.PagePreview != true && _renderedRoot is { } root && root.TranslatePoint(default, _pages) is { } edge)
            foreach (var (block, tip) in MarkedBlocks().Where(m => m.Block < _blockMap.Count && !IsHidden(m.Block)))
                if (SlotAt(block) is var slot && OnPages(slot) is { } box) // in the handle's column, under where it shows
                    marks.Add((block, new Point(edge.X - 21, FirstLineMiddle(slot, box) + 13), tip));
        while (_problemLayer.Children.Count > marks.Count) _problemLayer.Children.RemoveAt(_problemLayer.Children.Count - 1);
        while (_problemLayer.Children.Count < marks.Count)
        {
            var mark = new Border
            {
                Classes = { "problem-mark" }, Width = 16, Height = 16, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand),
                Child = new Path { Classes = { "icon", "warning" }, Data = (Geometry)this.FindResource("IconWarningGeometry")!, Width = 14, Height = 14, Stretch = Stretch.Uniform },
            };
            AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw); // the Problems list is the keyboard's way
            _problemLayer.Children.Add(mark);
        }
        for (var k = 0; k < marks.Count; k++)
        {
            var (block, at, tip) = marks[k];
            var mark = (Border)_problemLayer.Children[k];
            mark.Tag = block;
            if (!Equals(ToolTip.GetTip(mark), tip)) ToolTip.SetTip(mark, tip);
            Canvas.SetLeft(mark, at.X);
            Canvas.SetTop(mark, at.Y);
        }
    }

    /// <summary>A press on a mark: its block's first problem opens in the Problems list. False for a press elsewhere.</summary>
    private bool PressProblemMark(Visual? src, PointerPressedEventArgs e)
    {
        _outlineDismissed = _mainVm?.CurrentProblem; // a click anywhere on the page puts the outline away
        if (_problemLayer.Children.FirstOrDefault(m => IsAncestorOrSelf(m, src)) is not { Tag: int block }) return false;
        e.Handled = true;
        if (PageProblems().FirstOrDefault(d => ProblemBlock(d.Line) == block) is { } problem)
        {
            _outlineDismissed = null;
            _mainVm?.OpenProblemCommand.Execute(problem);
        }
        return true;
    }

    /// <summary>The outline round what the open problem is about: the cell its line and column fall in,
    /// the row of its line, or its block.</summary>
    private void PlaceProblemOutline()
    {
        Rect? box = null;
        if (_mainVm is { IsProblemOpen: true, CurrentProblem: { IsUnanchored: false } problem } && !Equals(problem, _outlineDismissed)
            && !Reading && _mainVm.PagePreview != true && ProblemBlock(problem.Line) is >= 0 and var i && i < _blockMap.Count && !IsHidden(i))
            box = _blockMap[i] is (var vis, TableLayout table) && ProblemCells(table, problem) is { Count: > 0 } cells
                ? cells.Select(c => CellControl(vis, table, c.Row, c.Cell)).OfType<Control>().Select(OnPages).OfType<Rect>()
                    .Aggregate((Rect?)null, (all, one) => all?.Union(one) ?? one)
                : OnPages(SlotAt(i));
        _problemOutline.IsVisible = box is not null;
        if (box is not { } b) return;
        var around = b.Inflate(2);
        Canvas.SetLeft(_problemOutline, around.X);
        Canvas.SetTop(_problemOutline, around.Y);
        (_problemOutline.Width, _problemOutline.Height) = (around.Width, around.Height);
    }

    /// <summary>The cells of <paramref name="problem"/>'s line: the one whose spec it points at (a row span
    /// before its separator, so the first cell after it), or, for a problem at the line's start, all of them.</summary>
    private List<(int Row, int Cell)> ProblemCells(TableLayout table, DocumentDiagnostic problem)
    {
        var onLine = new List<(int Row, int Cell, int Column)>();
        for (var r = 0; r < table.Rows.Count; r++)
            for (var c = 0; c < table.Rows[r].Cells.Count; c++)
                if (table.Rows[r].Cells[c].Source is { IsNone: false } s
                    && IncludeExpansionMap.AstLineToEditor(_astToEditor, s.Start.Line - 1, fallback: -1) == problem.Line)
                    onLine.Add((r, c, s.Start.Column));
        if (DocumentDiagnostic.SpanPastTheEnd.IsMatch(problem.Message)
            && onLine.Where(x => x.Column > problem.StartColumn).OrderBy(x => x.Column).FirstOrDefault() is { Column: > 0 } cell)
            return [(cell.Row, cell.Cell)];
        return [.. onLine.Select(x => (x.Row, x.Cell))];
    }
}
