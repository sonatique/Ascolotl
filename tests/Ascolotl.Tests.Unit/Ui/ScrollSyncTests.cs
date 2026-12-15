using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using AvaloniaEdit;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>In Split, scrolling the source moves the preview along.</summary>
public sealed class ScrollSyncTests
{
    private static readonly string Text =
        "= Doc\n\n" + string.Concat(Enumerable.Range(1, 120).Select(i => $"== Section {i}\n\nSome words.\n\n"));

    [AvaloniaTheory]
    [InlineData(EditorMode.Split)]
    [InlineData(EditorMode.Wysiwyg)] // the source pane didn't exist yet when the window opened
    [InlineData(EditorMode.Source)]  // nor did the preview
    public void Split_ScrollingTheSource_ScrollsThePreview(EditorMode startMode)
    {
        var (window, vm) = Open(Text, startMode);
        vm.EditorMode = EditorMode.Split;
        Pump(window);
        Assert.True(vm.SyncScrolling);
        var editor = window.GetVisualDescendants().OfType<TextEditor>().First(e => e.IsEffectivelyVisible);
        var source = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
        var preview = Preview(window).FindControl<ScrollViewer>("PreviewScroll")!;

        source.Offset = new Vector(0, source.Extent.Height / 2);
        Pump(window);

        Assert.True(preview.Offset.Y > preview.Extent.Height / 4,
            $"preview offset {preview.Offset.Y} of {preview.Extent.Height} after source offset {source.Offset.Y} of {source.Extent.Height}");
    }

    [AvaloniaFact]
    public void Wysiwyg_ARender_KeepsThePageWhereItIs_NotWhereSplitLeftIt()
    {
        var (window, vm) = Open(Text, EditorMode.Split);
        var editor = window.GetVisualDescendants().OfType<TextEditor>().First(e => e.IsEffectivelyVisible);
        var source = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
        source.Offset = new Vector(0, source.Extent.Height / 2);
        Pump(window);

        vm.EditorMode = EditorMode.Wysiwyg;
        Pump(window);
        var preview = Preview(window).FindControl<ScrollViewer>("PreviewScroll")!;
        preview.Offset = new Vector(0, 0);
        Pump(window);
        vm.SelectedDocument!.SourceText += "\nMore.\n"; // a change from the page re-renders it
        vm.RequestRender(immediate: true);
        Pump(window);

        Assert.True(preview.Offset.Y < preview.Extent.Height / 10, $"page at {preview.Offset.Y} of {preview.Extent.Height}");
    }

    [AvaloniaFact]
    public void Split_SourceAndPreviewReachTheirEndsTogether()
    {
        // The source stops at its last line (no empty screen below it), never
        // jumps back on the way, and the preview arrives at its end with it.
        // Ends with one long source line that takes screens in the preview, so
        // the preview can only reach its end by easing there.
        var (window, vm) = Open(Text + string.Join(' ', Enumerable.Repeat("word", 4000)) + "\n", EditorMode.Split);
        vm.EditorWordWrap = false; // one source line stays one row, so the last row's bottom is measurable
        Pump(window);
        var editor = window.GetVisualDescendants().OfType<TextEditor>().First(e => e.IsEffectivelyVisible);
        var source = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
        var preview = Preview(window).FindControl<ScrollViewer>("PreviewScroll")!;
        var sourceMax = source.Extent.Height - source.Viewport.Height;
        var backward = false;
        source.ScrollChanged += (_, e) => backward |= e.OffsetDelta.Y < 0;

        for (var step = 1; step <= 4; step++)
        {
            source.Offset = new Vector(0, sourceMax * step / 4);
            Pump(window);
        }

        Assert.False(backward, "the source moved backward");
        Assert.Equal(sourceMax, source.Offset.Y, 1);
        var textView = editor.TextArea.TextView;
        var lastLineBottom = textView.GetVisualTopByDocumentLine(editor.Document.LineCount)
                             + textView.DefaultLineHeight - source.Offset.Y;
        Assert.InRange(lastLineBottom, source.Viewport.Height - textView.DefaultLineHeight, source.Viewport.Height + 1);
        Assert.Equal(preview.Extent.Height - preview.Viewport.Height, preview.Offset.Y, 1);
    }
}
