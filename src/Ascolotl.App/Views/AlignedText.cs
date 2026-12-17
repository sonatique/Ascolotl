using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;

namespace Ascolotl.App.Views;

/// <summary>Lays out the lines of an editor centred or to the right, which AvaloniaEdit can't: it only sets them to the left.</summary>
internal sealed class AlignedText(TextFormatter lines, TextAlignment alignment) : TextFormatter
{
    private const double CaretRoom = 2; // past the end of a line at the right edge, where it would be cut off

    /// <summary>For the document <paramref name="editor"/> has: another one sets its lines to the left again.</summary>
    public static void Align(TextEditor editor, TextAlignment alignment)
    {
        ref var formatter = ref Formatter(editor.TextArea.TextView);
        formatter = new AlignedText(formatter, alignment);
        editor.Margin = new Thickness(0, 0, -CaretRoom, 0);
    }

    // Private in AvaloniaEdit: a version without it fails the tests of centred cells.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_formatter")]
    private static extern ref TextFormatter Formatter(TextView view);

    public override TextLine? FormatLine(ITextSource textSource, int firstTextSourceIndex, double paragraphWidth,
        TextParagraphProperties paragraphProperties, TextLineBreak? previousLineBreak = null) =>
        lines.FormatLine(textSource, firstTextSourceIndex, Math.Max(0, paragraphWidth - CaretRoom), new Paragraph(paragraphProperties, alignment), previousLineBreak);

    private sealed class Paragraph(TextParagraphProperties of, TextAlignment alignment) : TextParagraphProperties
    {
        public override TextAlignment TextAlignment => alignment;
        public override FlowDirection FlowDirection => of.FlowDirection;
        public override double LineHeight => of.LineHeight;
        public override bool FirstLineInParagraph => of.FirstLineInParagraph;
        public override TextRunProperties DefaultTextRunProperties => of.DefaultTextRunProperties;
        public override TextWrapping TextWrapping => of.TextWrapping;
        public override double Indent => of.Indent;
        public override double DefaultIncrementalTab => of.DefaultIncrementalTab;
    }
}
