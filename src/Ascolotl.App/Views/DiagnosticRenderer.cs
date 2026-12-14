using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Ascolotl.Core.Models;

namespace Ascolotl.App.Views;

/// <summary>
/// Draws wavy underlines (squiggles) under parser-diagnostic ranges in the
/// source editor, coloured by severity. Diagnostics are in editor coordinates
/// (0-based line, 1-based columns); unanchored ones (Line &lt; 0) are skipped.
/// </summary>
internal sealed class DiagnosticRenderer : IBackgroundRenderer
{
    public IReadOnlyList<DocumentDiagnostic> Diagnostics { get; set; } = Array.Empty<DocumentDiagnostic>();

    /// <summary>Whether the editor is on the dark theme, where the amber needs to be lighter to read.</summary>
    public bool DarkTheme { get; set; }

    public KnownLayer Layer => KnownLayer.Selection;

    private static readonly Pen ErrorPen = new(new SolidColorBrush(Color.Parse("#C0241F")), 1.4);
    private static readonly Pen WarningLightPen = new(new SolidColorBrush(Color.Parse("#9A5200")), 1.4);
    private static readonly Pen WarningDarkPen = new(new SolidColorBrush(Color.Parse("#C6943A")), 1.4);
    private static readonly Pen InfoPen = new(new SolidColorBrush(Color.Parse("#3B7FD6")), 1.4);

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Diagnostics.Count == 0) return;
        var doc = textView.Document;
        if (doc is null) return;
        textView.EnsureVisualLines();
        if (textView.VisualLines.Count == 0) return;

        var firstLine = textView.VisualLines[0].FirstDocumentLine.LineNumber;
        var lastLine = textView.VisualLines[^1].LastDocumentLine.LineNumber;
        var segment = new TextSegment();

        foreach (var d in Diagnostics)
        {
            if (d.Line < 0) continue;
            var lineNumber = d.Line + 1; // AvaloniaEdit lines are 1-based
            if (lineNumber < firstLine || lineNumber > lastLine || lineNumber > doc.LineCount) continue;

            var line = doc.GetLineByNumber(lineNumber);
            var startCol = Math.Clamp(d.StartColumn - 1, 0, line.Length);
            var endCol = Math.Clamp(d.EndColumn - 1, startCol, line.Length);
            var start = line.Offset + startCol;
            var end = line.Offset + endCol;
            // Point or near-empty range (e.g. a "85:1-85:1" table diagnostic):
            // underline the whole line so the marker is actually visible.
            if (end - start < 2)
            {
                start = line.Offset;
                end = line.EndOffset;
            }
            if (end <= start) continue; // genuinely empty line

            segment.StartOffset = start;
            segment.EndOffset = end;
            var pen = PenFor(d.Severity);
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                DrawSquiggle(drawingContext, pen, rect);
        }
    }

    internal static void DrawSquiggle(DrawingContext dc, Pen pen, Rect rect)
    {
        const double step = 3.0;
        var y = rect.Bottom - 1;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(rect.Left, y), false);
            var up = true;
            for (var x = rect.Left; x < rect.Right; x += step)
            {
                var nextX = Math.Min(x + step, rect.Right);
                ctx.LineTo(new Point(nextX, up ? y - 2 : y));
                up = !up;
            }
        }
        dc.DrawGeometry(null, pen, geometry);
    }

    // The warning amber is ForgeWarningBrush, the one the problems panel and the
    // status bar use: a lighter amber on the dark page, a deep one on the light page.
    private Pen PenFor(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => ErrorPen,
        DiagnosticSeverity.Warning => DarkTheme ? WarningDarkPen : WarningLightPen,
        _ => InfoPen,
    };
}
