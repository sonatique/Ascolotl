using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Resources;

namespace Ascolotl.App.Views;

/// <summary>The link the caret is in: a small bar opens it, takes it off its words, and says where it leads when the text doesn't. The right-click menu does both too.</summary>
public partial class PreviewView
{
    private readonly Border _linkBar = Bar();
    private readonly TextBlock _linkTo = new()
    {
        MaxWidth = 260, Margin = new Thickness(8, 0, 4, 0), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private Button _openLink = null!, _removeLink = null!;

    private void InitLink()
    {
        Dress(_linkBar);
        _linkTo.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("ForgeTextMutedBrush"));
        _openLink = BarButton(Strings.LinkOpen, () => LinkTools(_activeEdit)?.Open?.Invoke());
        _removeLink = BarButton(Strings.LinkRemove, () => LinkTools(_activeEdit)?.Remove?.Invoke());
        _linkBar.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _linkTo, _openLink, _removeLink } };
        _pages.Children.Add(new Canvas { ZIndex = 2, Children = { _linkBar } });
    }

    private void PlaceLinkBar()
    {
        Point? at = null;
        if (_activeEdit is { Assist.IsActive: false, Text.Link: var (start, end, _, href) } edit && LinkTools(edit) is var (open, remove))
        {
            _linkTo.Text = href;
            _linkTo.IsVisible = !edit.Editor.Document.GetText(start, end - start).Contains(href.TrimStart('#'), StringComparison.Ordinal); // else it shows at the caret
            (_openLink.IsVisible, _removeLink.IsVisible) = (open is not null, remove is not null);
            at = AtText(_linkBar, edit.Editor, start, end);
        }
        Show(_linkBar, at);
    }

    /// <summary>What can be done with the link at the caret of <paramref name="edit"/>, each null when it can't: a file
    /// stays shut, and an address is a link by itself. Null away from a link.</summary>
    private (Action? Open, Action? Remove)? LinkTools(BlockEditState? edit)
    {
        if (edit?.Text?.Link is not var (start, end, label, href)) return null;
        Action? open = href.StartsWith('#') || WebLink(href) is not null ? () => OpenLink(href) : null;
        if (label is not var (from, to) || edit.Editor.Document.GetText(from, to - from) is var words && TextFormatting.IsAddress(words)) return (open, null);
        return (open, () =>
        {
            var caret = Math.Clamp(edit.Editor.CaretOffset - from, 0, words.Length);
            edit.Editor.Document.Replace(start, end - start, words);
            edit.Editor.CaretOffset = start + caret;
        });
    }
}
