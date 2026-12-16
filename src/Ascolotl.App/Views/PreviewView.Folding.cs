using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using AdocNet.Layout;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Path = Avalonia.Controls.Shapes.Path;

namespace Ascolotl.App.Views;

/// <summary>Sections folded under their heading, on the page only: the document doesn't change. An arrow after the heading folds
/// and unfolds it, as Left and Right do on a closed heading. What goes to a hidden block unfolds it.</summary>
public partial class PreviewView
{
    /// <summary>The headings of a document's page, as last shown, and whether each is folded. Kept while the document is open.</summary>
    private readonly ConditionalWeakTable<DocumentViewModel, List<(HeadingLayout Heading, bool Folded)>> _folds = [];

    private readonly Canvas _foldLayer = new() { ZIndex = 2 };

    private List<(HeadingLayout Heading, bool Folded)> Headings => _doc is null ? [] : _folds.GetOrCreateValue(_doc);

    /// <summary>Which of <see cref="Headings"/> block <paramref name="i"/> is; -1 for another block, or when nothing is under it.</summary>
    private int HeadingAt(int i) =>
        HasSection(i) && _blockMap.Take(i).Count(b => b.Block is HeadingLayout) is var at && at < Headings.Count ? at : -1;

    private bool HasSection(int i) => i >= 0 && i + 1 < _blockMap.Count && _blockMap[i].Block is HeadingLayout own
        && !(_blockMap[i + 1].Block is HeadingLayout next && next.Level <= own.Level);

    private bool IsFolded(int i) => HeadingAt(i) is >= 0 and var at && Headings[at].Folded;

    private bool IsHidden(int i) => i >= 0 && i < _blockMap.Count && !_blockMap[i].Vis.IsVisible;

    /// <summary>The last block that goes along with block <paramref name="i"/>: the end of its section when that is folded, else itself.</summary>
    private int LastWith(int i)
    {
        while (IsHidden(i + 1)) i++;
        return i;
    }

    /// <summary>The block shown above (-1) or below (1) block <paramref name="i"/>; past the first or the last when there is none.</summary>
    private int Beside(int i, int step)
    {
        do i += step;
        while (IsHidden(i));
        return i;
    }

    /// <summary>Whether the blocks up to <paramref name="last"/> can stand before block <paramref name="next"/>: when a folded section ends
    /// there, only a heading of its level or above, or the end, doesn't become a part of it.</summary>
    private bool EndsFold(int last, int next) => !IsHidden(last) || next >= _blockMap.Count
        || _blockMap[next].Block is HeadingLayout after && after.Level <= ((HeadingLayout)_blockMap[Beside(last, -1)].Block).Level;

    /// <summary>The page was drawn anew: its headings keep their folds, and the blocks under them are hidden again.</summary>
    private void ApplyFolds()
    {
        if (_doc is null || _blockMap.Count == 0) return;
        List<HeadingLayout> now = [.. _blockMap.Select(b => b.Block).OfType<HeadingLayout>()];
        var folded = Follow(Headings, now);
        Headings.Clear();
        Headings.AddRange(now.Zip(folded));
        if (_activeEdit is not null) UnfoldAround(_current); // typing made it a part of a folded section
        HideFolded();
    }

    /// <summary>Which of the headings <paramref name="now"/> are folded: those that were, found again by their words, or by their place
    /// when those are what changed.</summary>
    internal static bool[] Follow(IReadOnlyList<(HeadingLayout Heading, bool Folded)> was, IReadOnlyList<HeadingLayout> now)
    {
        var folded = new bool[now.Count];
        if (!was.Any(h => h.Folded)) return folded;
        bool Same(int i, int k) => LayoutEquality.Same(was[i].Heading, now[k]);
        var (top, end, shorter) = (0, 0, Math.Min(was.Count, now.Count));
        for (; top < shorter && Same(top, top); top++) folded[top] = was[top].Folded;
        for (; end < shorter - top && Same(was.Count - 1 - end, now.Count - 1 - end); end++) folded[^(end + 1)] = was[^(end + 1)].Folded;
        // Between them: moved elsewhere, or written anew.
        var taken = new HashSet<int>();
        var anew = new List<int>();
        for (var i = top; i < was.Count - end; i++)
        {
            var k = top;
            while (k < now.Count - end && (taken.Contains(k) || !Same(i, k))) k++;
            if (k == now.Count - end) anew.Add(i);
            else if (taken.Add(k)) folded[k] = was[i].Folded;
        }
        if (was.Count == now.Count)
            foreach (var i in anew.Where(i => !taken.Contains(i))) folded[i] = was[i].Folded;
        return folded;
    }

    private void HideFolded()
    {
        var (at, under) = (0, int.MaxValue); // under: the level of the folded heading above
        foreach (var (vis, block) in _blockMap)
        {
            var hidden = under != int.MaxValue;
            if (block is HeadingLayout heading)
            {
                if (heading.Level <= under) (hidden, under) = (false, Headings[at].Folded ? heading.Level : int.MaxValue);
                at++;
            }
            vis.IsVisible = !hidden;
        }
    }

    /// <summary>Unfolds the sections that hide block <paramref name="i"/>. False when none did.</summary>
    private bool UnfoldAround(int i)
    {
        if (i >= _blockMap.Count) return false;
        var level = (_blockMap[i].Block as HeadingLayout)?.Level ?? int.MaxValue;
        var at = Math.Min(_blockMap.Take(i).Count(b => b.Block is HeadingLayout), Headings.Count);
        var any = false;
        while (--at >= 0)
        {
            var (heading, folded) = Headings[at];
            if (heading.Level >= level) continue;
            level = heading.Level;
            any |= folded;
            Headings[at] = (heading, false);
        }
        return any;
    }

    /// <summary>Shows block <paramref name="i"/> when it is in a folded section.</summary>
    private void Reveal(int i)
    {
        if (!IsHidden(i) || !UnfoldAround(i)) return;
        ShowFolds(null);
        UpdateLayout(); // it is gone to next: it needs its place
    }

    /// <param name="keep">What stays where it is in the view; null for the page as a whole.</param>
    private void ShowFolds(Control? keep)
    {
        HideFolded();
        if (IsHidden(_current)) _current = Beside(_current, -1);
        if (_renderedRoot is Panel panel) panel.MinHeight = 0; // as tall as its blocks again
        keep ??= _pages;
        MapAfterNextLayout((keep, keep.TranslatePoint(default, PreviewScroll)?.Y ?? 0));
    }

    private bool Fold(int i, bool fold)
    {
        if (HeadingAt(i) is not (>= 0 and var at) || Headings[at].Folded == fold) return false;
        Headings[at] = (Headings[at].Heading, fold);
        ShowFolds(_blockMap[i].Vis);
        if (_mainVm is not null) _mainVm.StatusText = fold ? Strings.StatusSectionFolded : Strings.StatusSectionUnfolded;
        return true;
    }

    private void FoldAll(int i, bool fold)
    {
        for (var at = 0; at < Headings.Count; at++) Headings[at] = (Headings[at].Heading, fold);
        ShowFolds(null);
        UpdateLayout();
        var shown = IsHidden(i) ? Beside(i, -1) : i;
        if (shown >= 0 && shown < _blockMap.Count) _blockMap[shown].Vis.BringIntoView();
    }

    /// <summary>A heading's menu: its section folded or unfolded, and all of them.</summary>
    private List<Control> FoldItems(Func<int> index)
    {
        if (HeadingAt(index()) < 0) return [];
        var folded = IsFolded(index());
        List<Control> items =
        [
            Cmd(folded ? Strings.MenuUnfold : Strings.MenuFold, () => Fold(index(), !folded), Reading ? null : new KeyGesture(folded ? Key.Right : Key.Left)),
            Cmd(Strings.MenuFoldAll, () => FoldAll(index(), true)),
        ];
        if (Headings.Any(h => h.Folded)) items.Add(Cmd(Strings.MenuUnfoldAll, () => FoldAll(index(), false)));
        return items;
    }

    /// <summary>The arrows: after each folded heading, and after the one under the pointer. They are reused and only moved: adding or
    /// dropping one at each layout pass would lay the page out again without end.</summary>
    private void PlaceFolds()
    {
        var pointed = _drag is null && _sizing is null ? PointedBlock() : -1;
        var marks = new List<(int Block, bool Folded, Point At)>();
        if (_mainVm?.PagePreview != true && Headings is { Count: > 0 } headings)
            for (var (i, at) = (0, -1); i < _blockMap.Count; i++)
            {
                if (_blockMap[i].Block is not HeadingLayout || ++at >= headings.Count) continue;
                var folded = headings[at].Folded;
                if (!folded && i != pointed || !HasSection(i) || IsHidden(i) || _activeEdit is not null && i == _current) continue;
                if (_blockMap[i].Vis.GetSelfAndVisualDescendants().OfType<TextBlock>().FirstOrDefault() is not { TextLayout.TextLines: [.., { } line] } text
                    || OnPages(text) is not { } box || OnPages(_blockMap[i].Vis) is not { } room) continue;
                // Level with the last line, after its words, or over their end when they fill it.
                marks.Add((i, folded, new(Math.Min(box.X + text.Padding.Left + line.Start + line.Width + 8, room.Right - (folded ? 36 : 20)),
                    box.Bottom - text.Padding.Bottom - line.Height / 2 - 10)));
            }
        while (_foldLayer.Children.Count > marks.Count) _foldLayer.Children.RemoveAt(_foldLayer.Children.Count - 1);
        while (_foldLayer.Children.Count < marks.Count)
        {
            var mark = new Border { Classes = { "fold-mark" }, Height = 20, CornerRadius = new CornerRadius(4), Child = new Path() };
            AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw); // for the mouse only
            _foldLayer.Children.Add(mark);
        }
        for (var k = 0; k < marks.Count; k++)
        {
            var (block, folded, at) = marks[k];
            var mark = (Border)_foldLayer.Children[k];
            if (!Equals(mark.Tag, (block, folded)))
            {
                mark.Tag = (block, folded);
                mark.Width = folded ? 36 : 20;
                ((Path)mark.Child!).Data = folded ? FoldedShape : OpenShape;
                ToolTip.SetTip(mark, folded ? Strings.MenuUnfold : Strings.MenuFold);
            }
            Canvas.SetLeft(mark, at.X);
            Canvas.SetTop(mark, at.Y);
        }
    }

    private static readonly Geometry OpenShape = Geometry.Parse("M5 7.5 L10 12.5 L15 7.5");
    private static readonly Geometry FoldedShape = Geometry.Parse("M7.5 5 L12.5 10 L7.5 15 M19 10 h0.01 M24 10 h0.01 M29 10 h0.01"); // an arrow and three dots

    /// <summary>A press on an arrow. False for a press elsewhere.</summary>
    private bool PressFold(Visual? src, PointerPressedEventArgs e)
    {
        if (_foldLayer.Children.FirstOrDefault(m => IsAncestorOrSelf(m, src)) is not { Tag: (int block, bool folded) }) return false;
        e.Handled = true;
        CommitBlockEdit();
        if (!Reading)
        {
            ClearSelection();
            FocusBlock(block, bringIntoView: false);
        }
        Fold(block, !folded);
        return true;
    }
}
