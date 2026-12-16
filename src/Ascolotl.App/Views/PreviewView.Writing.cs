using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ascolotl.Core.Models;

namespace Ascolotl.App.Views;

/// <summary>On the page: focus mode, which dims every block but the one at work, and typewriter mode, which keeps the caret's line in
/// the middle of the view. The source editor has both too: see <see cref="SourceEditorView"/>.</summary>
public partial class PreviewView
{
    /// <summary>What is left of a block, or a line of source, that isn't the one at work.</summary>
    internal const double Dimmed = 0.35;

    // The last thing done was a key, not a click: a click doesn't move the text from under the mouse.
    private bool _byKey;

    private void InitWriting()
    {
        PreviewScroll.AddHandler(InputElement.KeyDownEvent, (_, _) => _byKey = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        PreviewScroll.AddHandler(InputElement.TextInputEvent, (_, _) => _byKey = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        PreviewScroll.AddHandler(InputElement.PointerPressedEvent, (_, _) => _byKey = false, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private bool Writing => !Reading && _mainVm?.PagePreview == false;

    private void PlaceWriting()
    {
        // Room below the last line, for it to come up to the middle.
        var room = Writing && _mainVm!.TypewriterMode ? Math.Floor(PreviewScroll.Viewport.Height / 2) : 0;
        if (PreviewHost.Margin.Bottom != room) PreviewHost.Margin = new(PreviewHost.Margin.Left, PreviewHost.Margin.Top, PreviewHost.Margin.Right, room);

        if (_renderedRoot is not Panel panel) return;
        // In Split the source may be where one writes; and what is found is looked for in all of the page.
        var dims = Writing && _mainVm!.FocusMode && !FindBar.IsVisible && _current >= 0 && _current < _blockMap.Count
            && (_mainVm.EditorMode == EditorMode.Wysiwyg || PreviewScroll.IsKeyboardFocusWithin);
        var (first, last) = Selection ?? (_current, _current);
        HashSet<Visual> atWork = dims ? [.. Enumerable.Range(first, last - first + 1).Select(SlotAt)] : [];
        foreach (var child in panel.Children)
        {
            var opacity = !dims || atWork.Contains(child) ? 1 : Dimmed;
            if (child.Opacity != opacity) child.Opacity = opacity;
        }
    }

    /// <summary>The caret moved, or a text opened: in typewriter mode its line goes to the middle of the view.</summary>
    private void CentreCaret()
    {
        if (_mainVm?.TypewriterMode != true || !_byKey) return;
        Dispatcher.UIThread.Post(() => // once the text is laid out, and the editor has brought its caret into view
        {
            if (_activeEdit is not { } edit) return;
            var view = edit.Editor.TextArea.TextView;
            if (view.TranslatePoint(edit.Editor.TextArea.Caret.CalculateCaretRectangle().Center - view.ScrollOffset, PreviewScroll) is { } at)
                PreviewScroll.Offset = PreviewScroll.Offset.WithY(PreviewScroll.Offset.Y + at.Y - PreviewScroll.Viewport.Height / 2);
        }, DispatcherPriority.Background);
    }
}
