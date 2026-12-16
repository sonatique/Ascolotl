using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Ascolotl.App.Views;

/// <summary>Focus mode in the source: a veil of the page's colour over all but the caret's paragraph.</summary>
internal sealed class FocusRenderer(TextEditor editor, Func<bool> on) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Caret; // over the text

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!on() || textView.Document is not { } document || !textView.VisualLinesValid || textView.VisualLines.Count == 0
            || !editor.TryFindResource("ForgeBgBrush", editor.ActualThemeVariant, out var found) || found is not ISolidColorBrush page) return;

        var (first, last) = Paragraph(document, editor.TextArea.Caret.Line);
        var (width, height) = (textView.Bounds.Width, textView.Bounds.Height);
        var shown = textView.VisualLines.Where(l => l.LastDocumentLine.LineNumber >= first && l.FirstDocumentLine.LineNumber <= last).ToList();
        var top = shown.Count == 0 ? height : Math.Max(0, shown[0].VisualTop - textView.VerticalOffset);
        var bottom = shown.Count == 0 ? height : Math.Min(height, shown[^1].VisualTop + shown[^1].Height - textView.VerticalOffset);
        var veil = new SolidColorBrush(page.Color, 1 - PreviewView.Dimmed);
        if (top > 0) drawingContext.FillRectangle(veil, new Rect(0, 0, width, top));
        if (bottom < height) drawingContext.FillRectangle(veil, new Rect(0, bottom, width, height - bottom));
    }

    /// <summary>The lines around <paramref name="line"/> with no empty one between them.</summary>
    internal static (int First, int Last) Paragraph(TextDocument document, int line)
    {
        bool Blank(int n) => n < 1 || n > document.LineCount || string.IsNullOrWhiteSpace(document.GetText(document.GetLineByNumber(n)));
        var (first, last) = (line, line);
        while (!Blank(line) && !Blank(first - 1)) first--;
        while (!Blank(line) && !Blank(last + 1)) last++;
        return (first, last);
    }
}
