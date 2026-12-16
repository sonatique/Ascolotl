using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Ascolotl.Core.Editing.Assist;

namespace Ascolotl.App.Views.Assist;

/// <summary>
/// Wraps an <see cref="AssistItem"/> as an AvaloniaEdit completion entry. On
/// commit it expands the snippet and hands the caller the resulting tab-stops so
/// a <see cref="SnippetSession"/> can be started.
/// </summary>
internal sealed class AsciiDocCompletionData : ICompletionData
{
    private readonly AssistItem _item;
    private readonly Action<int, ParsedSnippet> _activate;
    private readonly int _before;

    /// <param name="before">How many characters before the typed word go with it: the / of the block menu, the : of an emoji.</param>
    public AsciiDocCompletionData(AssistItem item, Action<int, ParsedSnippet> activate, int before = 0)
    {
        _item = item;
        _activate = activate;
        _before = before;
    }

    public IImage? Image => null;

    /// <summary>The text AvaloniaEdit filters on as the user keeps typing. The block menu is read, not known by heart:
    /// the words shown find a block there too.</summary>
    public string Text => _before > 0 && _item.Kind != AssistItemKind.Emoji ? $"{_item.Label} {_item.Trigger}" : _item.Trigger;

    public object Content => _item.Label;

    public object Description => _item.Description;

    public double Priority => 0;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        var parsed = Snippet.Parse(_item.Snippet);
        // Capture the start offset BEFORE the replace: completionSegment tracks
        // the edit, so afterwards its Offset has moved to the END of the inserted
        // text. Using the post-replace value placed every tab-stop past the
        // snippet (wrong navigation on a populated doc; out-of-range crash on an
        // empty one).
        var baseOffset = completionSegment.Offset - _before;
        textArea.Document.Replace(baseOffset, completionSegment.Length + _before, parsed.Text);
        _activate(baseOffset, parsed);
    }
}
