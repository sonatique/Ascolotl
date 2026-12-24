using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using AdocNet.Layout;
using Ascolotl.App.Services;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;

namespace Ascolotl.App.Views;

/// <summary>The picture the keyboard is on: a corner drags its size, and a small bar over it has its tools. The block's menu has them too.</summary>
public partial class PreviewView
{
    private const double SmallestPicture = 16;

    /// <param name="From">Where the button went down, across the picture.</param>
    /// <param name="Limits">What the picture was kept to, for a drag given up.</param>
    private sealed record Sizing(DocumentViewModel Doc, int Block, Image Picture, double From, double Width, (double Width, double Height) Limits);

    private Sizing? _sizing;

    private readonly Border _sizeHandle = new() { Classes = { "size-handle" }, IsVisible = false };
    private readonly Border _pictureBar = Bar();
    private Button _ownSize = null!;

    private void InitPicture()
    {
        Dress(_pictureBar);
        ToolTip.SetTip(_sizeHandle, Strings.PictureSizeTip);
        _ownSize = BarButton("100 %", () => SetWidth(1));
        ToolTip.SetTip(_ownSize, Strings.PictureOwnSize);
        _pictureBar.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                BarButton(Strings.PictureChange, () => ChangePicture(_current)),
                _ownSize,
                BarButton(Strings.MenuEditSource, () => { if (ShownPicture(_current) is { } p) EnterBlockEdit(p.Vis, p.Layout); }),
            },
        };
        _pages.Children.Add(new Canvas { ZIndex = 2, Children = { _sizeHandle, _pictureBar } });

        void SetWidth(double part) => SetPictureWidth(_current, part);
    }

    /// <summary>The picture of block <paramref name="i"/>; null for another block, and for a picture that can't be shown.</summary>
    private (Control Vis, ImageLayout Layout, Image Picture)? ShownPicture(int i) =>
        i >= 0 && i < _blockMap.Count && _blockMap[i] is (var vis, ImageLayout layout)
            && vis.GetVisualDescendants().OfType<Image>().FirstOrDefault() is { Source: not null } picture ? (vis, layout, picture) : null;

    /// <summary>As wide as the picture shows when nothing is said of its size.</summary>
    private static double OwnWidth(Control vis, Image picture) => Math.Min(vis.Bounds.Width, picture.Source!.Size.Width);

    private void PlacePicture()
    {
        var shown = _outline.IsVisible && _activeEdit is null && Selection is null && _drag is null && ShownPicture(_current) is { } p
            && ReferenceEquals(FocusedElement, p.Vis) && SliceOf(p.Layout) is not null ? p : default((Control Vis, ImageLayout Layout, Image Picture)?);
        if (shown is var (vis, layout, picture) && OnPages(picture) is { } box && OnPages(vis) is { } block)
        {
            Canvas.SetLeft(_sizeHandle, box.Right - _sizeHandle.Width / 2);
            Canvas.SetTop(_sizeHandle, box.Bottom - _sizeHandle.Height / 2);
            // In the block's corner, over no text, and in view as long as the block is.
            Canvas.SetLeft(_pictureBar, block.Right - _pictureBar.Bounds.Width);
            Canvas.SetTop(_pictureBar, Math.Max(block.Y + 4, (PreviewScroll.TranslatePoint(default, _pages)?.Y ?? 0) + 4));
            _ownSize.IsVisible = layout.Width is not null || layout.Height is not null;
            _sizeHandle.IsVisible = Resizes(layout);
            _pictureBar.IsVisible = true;
        }
        else
            _sizeHandle.IsVisible = _pictureBar.IsVisible = false;
    }

    /// <summary>Not a Markdown <c>![picture][ref]</c>, whose file is written elsewhere.</summary>
    private bool Resizes(ImageLayout picture) =>
        (_panelSource ?? _doc!.SourceText) is var drawn // the text of now may be shorter, after an undo say
        && BlockSourceEditing.ResolveEditorSlice(drawn, picture.Source, _astToEditor) is (int start, int length)
        && PictureEditing.Target(drawn.Substring(start, length), _doc!.IsMarkdown) is not null;

    /// <summary>A press on a picture's corner: its size goes with the mouse from here. False for a press elsewhere.</summary>
    private bool PressPicture(Visual? src, PointerPressedEventArgs e)
    {
        if (IsAncestorOrSelf(_pictureBar, src)) return true; // its buttons do the rest
        if (!IsAncestorOrSelf(_sizeHandle, src)) return false;
        e.Handled = true;
        if (_doc is null || ShownPicture(_current) is not var (_, _, picture)) return true;
        _sizing = new Sizing(_doc, _current, picture, e.GetPosition(picture).X, picture.Bounds.Width, (picture.MaxWidth, picture.MaxHeight));
        e.Pointer.Capture(PreviewScroll);
        return true;
    }

    private bool SizeOn(PointerEventArgs e)
    {
        if (_sizing is not { } sizing) return false;
        if (ShownPicture(sizing.Block) is not var (vis, _, picture) || picture != sizing.Picture) return true; // the page was drawn anew
        var own = OwnWidth(vis, picture);
        picture.MaxHeight = double.PositiveInfinity;
        picture.MaxWidth = Math.Min(own, Math.Max(SmallestPicture, sizing.Width + e.GetPosition(picture).X - sizing.From));
        if (_mainVm is not null) _mainVm.StatusText = $"{picture.MaxWidth:0} px";
        return true;
    }

    private bool DropSize(PointerReleasedEventArgs e)
    {
        if (_sizing is not { } sizing) return false;
        var width = sizing.Picture.MaxWidth;
        EndSizing();
        e.Pointer.Capture(null);
        if (sizing.Doc == _doc && ShownPicture(sizing.Block) is var (vis, _, picture) && picture == sizing.Picture && Math.Abs(width - sizing.Width) >= 1)
            SetPictureWidth(sizing.Block, width / OwnWidth(vis, picture));
        return true;
    }

    private void EndSizing()
    {
        if (_sizing is not { } sizing) return;
        _sizing = null;
        (sizing.Picture.MaxWidth, sizing.Picture.MaxHeight) = sizing.Limits;
    }

    /// <summary>Writes how wide the picture of block <paramref name="i"/> shows: a <paramref name="part"/> of its own width, all of it when 1.</summary>
    private bool SetPictureWidth(int i, double part) => ShownPicture(i) is var (vis, _, picture) && OwnWidth(vis, picture) is var own
        && ChangePicture(i, block => PictureEditing.WithWidth(block, own * part > own - 1 ? null : (int)Math.Round(own * part), _doc!.IsMarkdown));

    private bool ChangePicture(int i, Func<string, string?> change)
    {
        if (_doc is null || ShownPicture(i) is not var (_, layout, _) || !PanelIsCurrent()) return false;
        if (SliceOf(layout) is not (int start, int length))
        {
            if (_mainVm is not null) _mainVm.StatusText = Strings.StatusBlockFromIncludeCannotModify;
            return false;
        }
        var text = _doc.SourceText;
        if (change(text.Substring(start, length)) is not { } changed || changed == text.Substring(start, length)) return false;
        _current = i;
        _refocusCurrent = true;
        _doc.SourceText = text.Remove(start, length).Insert(start, changed);
        return true;
    }

    /// <summary>Asks for another file to show in the place of the picture.</summary>
    private void ChangePicture(int i)
    {
        var markdown = _doc?.IsMarkdown == true;
        PickImages(files =>
        {
            if (PictureEditing.Target(files, markdown) is { } target) ChangePicture(i, block => PictureEditing.WithTarget(block, target, markdown));
        }, several: false);
    }

    /// <summary>What a picture's menu has beside every block's.</summary>
    private IEnumerable<Control> PictureItems(Func<int> index)
    {
        yield return Cmd(Strings.PictureChange, () => ChangePicture(index()));
        if (ShownPicture(index()) is not var (_, layout, _) || !Resizes(layout)) yield break;
        yield return new MenuItem
        {
            Header = Strings.PictureWidth,
            ItemsSource = new[] { 25, 50, 75, 100 }.Select(percent => Cmd($"{percent} %", () => SetPictureWidth(index(), percent / 100.0))).ToList(),
        };
        if (_doc!.IsMarkdown) yield break; // Markdown has no place for it
        yield return new MenuItem
        {
            Header = Strings.PictureAlignment,
            ItemsSource = new (string? Align, string Header)[] { (null, Strings.PictureLeft), ("center", Strings.PictureCenter), ("right", Strings.PictureRight) }
                .Select(a =>
                {
                    var item = Cmd(a.Header, () => ChangePicture(index(), block => PictureEditing.WithAlignment(block, a.Align)));
                    item.ToggleType = MenuItemToggleType.Radio;
                    item.IsChecked = layout.Alignment == a.Align;
                    return item;
                }).ToList(),
        };
    }
}
