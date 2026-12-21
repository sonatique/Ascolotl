using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.ViewModels;
using Ascolotl.Tests.Unit.Mocks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>In-place preview editing and external edits against the source editor.</summary>
public sealed class PreviewEditingTests
{
    internal static (MainWindow Window, MainWindowViewModel Vm) Open(string text, EditorMode mode, int debounceMs = 0,
        MockFileService? files = null, MockRecoveryStore? recovery = null, MockRenderService? render = null)
    {
        var vm = new MainWindowViewModel(files ?? new MockFileService(), new MockDialogService(), render ?? new MockRenderService(),
            new MockExportService(), recovery ?? new MockRecoveryStore(), new MockSessionStore(), new MockAppLog(), debounceMs);
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        vm.NewDocumentCommand.Execute(null);
        vm.EditorMode = mode;
        vm.SelectedDocument!.SourceText = text;
        vm.RequestRender(immediate: true);
        Pump(window);
        vm.SelectedDocument.MarkClean();
        return (window, vm);
    }

    /// <summary>The key the app's shortcuts are pressed with: Cmd on a Mac, Ctrl elsewhere.</summary>
    internal static readonly RawInputModifiers Command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    internal static void Pump(Window window)
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    /// <summary>Pumps until the render asked for is shown: a document with a file path is checked off the UI thread.</summary>
    internal static void PumpRender(Window window)
    {
        Pump(window);
        for (var i = 0; i < 500 && ((MainWindowViewModel)window.DataContext!).PendingRenderTask is { IsCompleted: false }; i++)
        {
            Thread.Sleep(10);
            Pump(window);
        }
        Pump(window);
    }

    internal static PreviewView Preview(Window window) =>
        window.GetVisualDescendants().OfType<PreviewView>().Single();

    /// <summary>Window point at the centre of the first rendered text in the preview.</summary>
    private static Point FirstTextPoint(Window window)
    {
        var tb = Preview(window).GetVisualDescendants().OfType<TextBlock>()
            .First(t => t.IsEffectivelyVisible && t.Bounds.Width > 0);
        return tb.TranslatePoint(new Point(4, tb.Bounds.Height / 2), window)!.Value;
    }

    internal static TextEditor OpenInlineEditor(Window window)
    {
        var p = FirstTextPoint(window);
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Pump(window);
        return Preview(window).GetVisualDescendants().OfType<TextEditor>().Single();
    }

    [AvaloniaFact]
    public async Task Save_WithOpenInlineEdit_WritesTheTypedText()
    {
        var files = new MockFileService { SaveFileAsResult = Path.Combine(Path.GetTempPath(), "a.adoc") };
        var (window, vm) = Open("Hello world", EditorMode.Wysiwyg, files: files);
        var editor = OpenInlineEditor(window);

        editor.Document.Insert(editor.Document.TextLength, " again");
        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal("Hello world again", files.LastSavedContent?.TrimEnd());
    }

    [AvaloniaFact]
    public void CrashSnapshot_HoldsTheTextTypedInAnOpenBlock()
    {
        var recovery = new MockRecoveryStore();
        var (window, vm) = Open("Hello world\n\nMore.\n", EditorMode.Wysiwyg, recovery: recovery);
        var editor = OpenInlineEditor(window);

        editor.Document.Insert(editor.Document.TextLength, " again"); // not in the document yet
        vm.RunAutosave();
        Assert.Equal("Hello world again\n\nMore.\n", recovery.LastSavedSourceText);
        vm.EmergencyRecoverySave();
        Assert.Equal(2, recovery.SaveSnapshotCalled);
        Assert.Equal("Hello world again\n\nMore.\n", recovery.LastSavedSourceText);

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(window);
        Assert.Equal("Hello world again\n\nMore.\n", vm.SelectedDocument!.RecoveryText); // kept
        Assert.Equal("Hello world again\n\nMore.\n", vm.SelectedDocument.SourceText);
    }

    /// <summary>Code opens in a box of source: applied or cancelled.</summary>
    private const string Code = "----\nHello world\n----\n";

    private static void PressChip(Window window, string name)
    {
        var button = Preview(window).GetVisualDescendants().OfType<Button>()
            .Single(b => AutomationProperties.GetName(b)?.EndsWith(name) == true);
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(window);
    }

    [AvaloniaFact]
    public void ApplyChipOnTheOpenBlock_CommitsTheTypedText()
    {
        var (window, vm) = Open(Code, EditorMode.Wysiwyg);
        var editor = OpenInlineEditor(window);

        editor.Document.Insert("----\nHello world".Length, " again");
        Pump(window);
        Assert.Equal(Code, vm.SelectedDocument!.SourceText); // a box waits
        PressChip(window, "Apply");

        Assert.Empty(Preview(window).GetVisualDescendants().OfType<TextEditor>());
        Assert.Contains("Hello world again", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void CancelChipOnTheOpenBlock_DropsTheTypedText()
    {
        var (window, vm) = Open(Code, EditorMode.Wysiwyg);
        var editor = OpenInlineEditor(window);

        editor.Document.Insert("----\nHello world".Length, " again");
        PressChip(window, "Cancel");

        Assert.Empty(Preview(window).GetVisualDescendants().OfType<TextEditor>());
        Assert.DoesNotContain("again", vm.SelectedDocument!.SourceText);
        Assert.False(vm.SelectedDocument.IsDirty);
    }

    [AvaloniaFact]
    public void SourceEditor_WrapsLongLinesFromTheFirstStart() =>
        Assert.True(Open("x", EditorMode.Source).Vm.EditorWordWrap);

    [AvaloniaFact]
    public void CancelledInlineEdit_LeavesDocumentClean()
    {
        var (window, vm) = Open(Code, EditorMode.Wysiwyg);
        var editor = OpenInlineEditor(window);

        editor.Document.Insert("----\nHello world".Length, " again");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(window);

        Assert.False(vm.SelectedDocument!.IsDirty);
    }

    [AvaloniaFact]
    public void OpenInlineEdit_SurvivesRerender_MarksDirty_AndCommitsOnTabSwitch()
    {
        var (window, vm) = Open("Hello world", EditorMode.Wysiwyg);
        var doc = vm.SelectedDocument!;

        var p = FirstTextPoint(window);
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Pump(window);
        var editor = Preview(window).GetVisualDescendants().OfType<TextEditor>().Single();

        editor.Document.Insert(editor.Document.TextLength, " again");
        Assert.True(doc.IsDirty, "typing in the inline editor must make closing prompt");

        // A re-render (fit width toggle) must not throw the open edit away.
        vm.PreviewFitWidth = !vm.PreviewFitWidth;
        Pump(window);
        Assert.Contains(Preview(window).GetVisualDescendants().OfType<TextEditor>(), e => e.Text.EndsWith(" again"));

        // Switching documents commits the edit into the outgoing document.
        vm.NewDocumentCommand.Execute(null);
        Pump(window);
        Assert.Equal("Hello world again", doc.SourceText.TrimEnd());
    }

    [AvaloniaFact]
    public void BlockCommands_RefuseWhileTheRenderIsBehindTheText()
    {
        var (window, vm) = Open("First paragraph.", EditorMode.Split, debounceMs: 60_000);
        vm.SelectedDocument!.SourceText = "Other text.\n\nFirst paragraph.";
        Pump(window); // the debounced render has not run: the block map is stale

        var p = FirstTextPoint(window);
        window.MouseDown(p, MouseButton.Right);
        window.MouseUp(p, MouseButton.Right);

        Assert.Equal("The preview is updating — try again", vm.StatusText);
    }

    [AvaloniaFact]
    public void ExternalEdit_KeepsSourceEditorUndoAndCaret()
    {
        var (window, vm) = Open("alpha beta gamma", EditorMode.Split);
        var editor = window.GetVisualDescendants().OfType<SourceEditorView>().Single()
            .GetVisualDescendants().OfType<TextEditor>().First();

        editor.Document.Insert(0, "x");          // a user edit to undo later
        editor.CaretOffset = 3;
        vm.SelectedDocument!.SourceText = "xalpha beta GAMMA"; // e.g. a preview commit
        Pump(window);

        Assert.Equal("xalpha beta GAMMA", editor.Text);
        Assert.Equal(3, editor.CaretOffset);
        Assert.True(editor.Document.UndoStack.CanUndo);
    }

    [AvaloniaFact]
    public void SavedAsMarkdown_TypingHelpFollowsMarkdown()
    {
        var (window, vm) = Open("== Section\n\n1. item", EditorMode.Split);
        var doc = vm.SelectedDocument!;
        var editor = window.GetVisualDescendants().OfType<SourceEditorView>().Single()
            .GetVisualDescendants().OfType<TextEditor>().First();
        editor.CaretOffset = 3;
        Assert.NotEmpty(doc.SyntaxHint);

        doc.FilePath = Path.Combine(Path.GetTempPath(), "notes.md");
        Assert.Empty(doc.SyntaxHint);

        // Enter continues the numbered list the Markdown way (AsciiDoc wouldn't).
        editor.CaretOffset = editor.Document.TextLength;
        editor.TextArea.Focus();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Pump(window);
        Assert.Equal("== Section\n\n1. item\n2. ", editor.Text.Replace("\r\n", "\n"));
        Assert.Empty(doc.SyntaxHint);
    }

    [AvaloniaFact]
    public void MarkdownEnter_ClosesACodeFence()
    {
        var (window, vm) = Open("```js", EditorMode.Split);
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), "notes.md");
        Pump(window);
        var editor = SourceEditor(window);
        editor.CaretOffset = editor.Document.TextLength;
        editor.TextArea.Focus();

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Pump(window);

        Assert.Equal("```js\n\n```", editor.Text.Replace("\r\n", "\n"));
        Assert.Equal(2, editor.TextArea.Caret.Line);
    }

    private static void ClickText(Window window, string text)
    {
        var tb = Preview(window).GetVisualDescendants().OfType<TextBlock>()
            .First(t => t.IsEffectivelyVisible && (t.Inlines is { Count: > 0 } i ? i.Text : t.Text) == text);
        var p = tb.TranslatePoint(new Point(4, tb.Bounds.Height / 2), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Pump(window);
    }

    private static TextEditor SourceEditor(Window window) =>
        window.GetVisualDescendants().OfType<SourceEditorView>().Single()
            .GetVisualDescendants().OfType<TextEditor>().First();

    [AvaloniaFact]
    public void SplitClick_OpensTheBlockInPlace_AndJumpsTheSource()
    {
        const string text = "First paragraph.\n\nSecond paragraph.";
        var (window, _) = Open(text, EditorMode.Split);

        ClickText(window, "Second paragraph.");

        Assert.Equal("Second paragraph.", Preview(window).GetVisualDescendants().OfType<TextEditor>().Single().Text.TrimEnd());
        Assert.Equal(3, SourceEditor(window).TextArea.Caret.Line);
    }

    [AvaloniaFact]
    public void SplitClickOnAnotherBlock_WhileEditing_MovesTheEditAndTheSource()
    {
        const string text = "First paragraph.\n\nSecond paragraph.";
        var (window, _) = Open(text, EditorMode.Split);
        ClickText(window, "First paragraph.");
        Assert.Equal(1, SourceEditor(window).TextArea.Caret.Line);

        ClickText(window, "Second paragraph.");
        Pump(window);

        Assert.Equal("Second paragraph.", Preview(window).GetVisualDescendants().OfType<TextEditor>().Single().Text.TrimEnd());
        Assert.Equal(3, SourceEditor(window).TextArea.Caret.Line);
    }

    /// <summary>The text block whose inlines start with <paramref name="start"/>.</summary>
    private static TextBlock BlockStarting(Window window, string start) =>
        Preview(window).GetVisualDescendants().OfType<TextBlock>()
            .First(t => t.Inlines is { Count: > 0 } inlines && (inlines.Text ?? "").StartsWith(start, StringComparison.Ordinal));

    [AvaloniaFact]
    public void ClickAfterAHardBreak_MapsToTheClickedSourceColumn()
    {
        var (window, _) = Open("First line +\nsecond line.", EditorMode.Split);
        var tb = BlockStarting(window, "First line");
        // The text layout puts a newline at the break: "s" is one line down.
        var target = "First line".Length + Environment.NewLine.Length;
        Assert.True(tb.TextLayout.HitTestTextPosition(target).Y > tb.TextLayout.HitTestTextPosition(0).Y);

        var pos = 0;
        Assert.True(PreviewView.TryFindInlineRange(tb.Inlines!, ref pos, target, AdocNet.SourceRange.None, out var range));
        Assert.Equal((2, 1), (range.Start.Line, range.Start.Column));
        Assert.Equal(target, pos); // the run starts at the click: no drift into the line
    }

    [AvaloniaFact]
    public void ClickOnLinkText_MapsToTheLinksSource()
    {
        var (window, _) = Open("See https://example.org[the docs] here.", EditorMode.Split);
        var tb = BlockStarting(window, "See");
        var target = (tb.Inlines!.Text ?? "").IndexOf("docs", StringComparison.Ordinal);

        var pos = 0;
        Assert.True(PreviewView.TryFindInlineRange(tb.Inlines, ref pos, target, AdocNet.SourceRange.None, out var range));
        Assert.False(range.IsNone);
        Assert.Equal(1, range.Start.Line);
        Assert.InRange(range.Start.Column, 5, 25); // within the link macro, not the paragraph's start
    }

    [AvaloniaFact]
    public void ParagraphWithALongUrl_StaysInsideThePreviewColumn()
    {
        var (window, _) = Open("A paragraph with a long address https://example.org/some/very/long/path/that/keeps/going/and/going/until/it/needs/to/wrap/index.html in the middle.", EditorMode.Split);
        var tb = BlockStarting(window, "A paragraph");
        var column = Preview(window).GetVisualDescendants().OfType<ContentControl>().First(c => c.Name == "PreviewHost");

        var left = tb.TranslatePoint(new Point(0, 0), column)!.Value.X;
        Assert.InRange(left, 0, column.Bounds.Width);
        Assert.InRange(left + tb.Bounds.Width, 0, column.Bounds.Width + 0.5);
    }

    private static (MainWindow Window, MainWindowViewModel Vm) OpenInPagePreview(string text, EditorMode mode = EditorMode.Wysiwyg)
    {
        var (window, vm) = Open(text, mode);
        vm.PagePreview = true;
        WaitForPages(window);
        return (window, vm);
    }

    [AvaloniaTheory]
    [InlineData(EditorMode.Split, 100)]
    [InlineData(EditorMode.Wysiwyg, 200)]
    [InlineData(EditorMode.Read, 200)]
    public void APageWiderThanThePane_ScrollsSideways(EditorMode mode, int zoom)
    {
        var (window, vm) = OpenInPagePreview("First paragraph.\n\nSecond paragraph.", mode);
        vm.SelectedDocument!.ZoomLevel = zoom;
        Pump(window);
        var scroll = Preview(window).FindControl<ScrollViewer>("PreviewScroll")!;
        Border Paper() => Preview(window).GetVisualDescendants().OfType<Border>()
            .First(b => b.Background is Avalonia.Media.ISolidColorBrush { Color: var c } && c == Avalonia.Media.Colors.White);
        double Edge(bool right) => Paper().TranslatePoint(new Point(right ? Paper().Bounds.Width : 0, 0), scroll)!.Value.X;
        var around = 20 + 24 * zoom / 100.0; // the space beside the sheet
        Assert.InRange(Edge(right: false), 0, around + 1); // its left side is there at once

        Preview(window).FocusPage();
        for (var i = 0; i < 200; i++) window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Pump(window);
        Assert.InRange(Edge(right: true), scroll.Viewport.Width - around - 1, scroll.Viewport.Width);
        for (var i = 0; i < 10; i++) window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        Pump(window);
        Assert.True(Edge(right: true) > scroll.Viewport.Width);

        var (was, place) = (Paper(), scroll.Offset.X);
        vm.SelectedDocument.SourceText += "\n\nThird paragraph.";
        vm.RequestRender(immediate: true);
        for (var i = 0; i < 250 && Paper() == was; i++)
        {
            Thread.Sleep(20);
            Pump(window);
        }
        Assert.NotSame(was, Paper());
        Assert.Equal(place, scroll.Offset.X); // drawn again, in the same place

        vm.PagePreview = false; // the page to write in wraps in the pane again
        PumpRender(window);
        Assert.Equal(0, scroll.Offset.X);
        Assert.Equal(scroll.Viewport.Width, scroll.Extent.Width);
    }

    [AvaloniaFact]
    public void APageFittedToTheWidth_DoesNotScrollSideways()
    {
        var (window, vm) = OpenInPagePreview("First paragraph.", EditorMode.Split);
        vm.PreviewFitWidth = true;
        for (var i = 0; i < 30; i++)
        {
            Thread.Sleep(10); // the pages are laid out again
            Pump(window);
        }
        var scroll = Preview(window).FindControl<ScrollViewer>("PreviewScroll")!;
        Assert.Equal(scroll.Viewport.Width, scroll.Extent.Width);
    }

    /// <summary>The pages are laid out off the UI thread: a click before they show would land on the page they replace.</summary>
    internal static void WaitForPages(Window window)
    {
        for (var i = 0; i < 250 && !PreviewThemeTests.Paper(window); i++)
        {
            Thread.Sleep(20);
            Pump(window);
        }
        Assert.True(PreviewThemeTests.Paper(window), "the pages show");
    }

    private static void Click(Window window, Point p)
    {
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Pump(window);
    }

    [AvaloniaFact]
    public void ClickInPagePreview_SaysItIsReadOnly_AndDoubleClickOpensTheBlockClicked()
    {
        var (window, vm) = OpenInPagePreview("First paragraph.\n\nSecond paragraph.");
        var p = FirstTextPoint(window);

        Click(window, p);
        Assert.True(vm.PagePreview);
        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusPagePreviewReadOnly, vm.StatusText);

        Click(window, p);
        Assert.False(vm.PagePreview);
        // As for the pages, wait for the block: a slow machine (macOS in CI) needed more than one pump once.
        TextEditor? editor = null;
        for (var i = 0; i < 100 && (editor = Preview(window).GetVisualDescendants().OfType<TextEditor>().SingleOrDefault()) is null; i++)
        {
            Thread.Sleep(20);
            Pump(window);
        }
        Assert.True(editor is not null, $"No block opened. Status: '{vm.StatusText}', focus: {window.FocusManager?.GetFocusedElement()?.GetType().Name ?? "none"}");
        Assert.Equal("First paragraph.", editor.Document.Text.Trim());
    }

    [AvaloniaFact]
    public void EnterAndTypingInPagePreview_LeaveItForTheEditingView()
    {
        var (window, vm) = OpenInPagePreview("Hello world", EditorMode.Split);
        Preview(window).GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "PreviewScroll").Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Pump(window);
        Assert.False(vm.PagePreview);
        Assert.Equal(EditorMode.Split, vm.EditorMode);

        vm.PagePreview = true;
        WaitForPages(window);
        Preview(window).GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "PreviewScroll").Focus();
        window.KeyTextInput("x");
        Pump(window);
        Assert.False(vm.PagePreview);
        Assert.Equal(EditorMode.Split, vm.EditorMode);
    }

    [AvaloniaFact]
    public async Task TurningOnPagePreview_WhileABlockIsOpen_AppliesItAndShowsThePagesAtOnce()
    {
        var (window, vm) = Open("Hello world", EditorMode.Wysiwyg, debounceMs: 400);
        var editor = OpenInlineEditor(window);
        editor.Document.Insert(editor.Document.TextLength, " again");

        vm.PagePreview = true;
        var oldTextOnThePages = false;
        for (var i = 0; i < 20; i++)
        {
            Pump(window);
            var pages = Preview(window).GetVisualDescendants().OfType<LayoutTransformControl>().Any();
            var texts = Preview(window).GetVisualDescendants().OfType<TextBlock>()
                .Select(t => string.Concat(t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? []));
            if (pages && texts.Any(t => t == "Hello world")) oldTextOnThePages = true;
            await Task.Delay(50);
        }
        Assert.False(oldTextOnThePages);

        Assert.Empty(Preview(window).GetVisualDescendants().OfType<TextEditor>());
        Assert.Equal("Hello world again", vm.SelectedDocument!.SourceText.TrimEnd());
    }

    [AvaloniaFact]
    public async Task PagePreview_OfAnEmptyDocument_ShowsThePages()
    {
        var (window, vm) = Open("", EditorMode.Wysiwyg);
        vm.PagePreview = true;
        var pages = false;
        for (var i = 0; i < 20 && !pages; i++)
        {
            await Task.Delay(50);
            Pump(window);
            pages = Preview(window).GetVisualDescendants().OfType<LayoutTransformControl>().Any();
        }
        Assert.True(pages);
    }

    [AvaloniaFact]
    public void LeavingPagePreviewWithoutADoubleClick_OpensNoBlock()
    {
        var (window, vm) = OpenInPagePreview("Hello world");
        vm.PagePreview = false;
        Pump(window);
        Assert.Empty(Preview(window).GetVisualDescendants().OfType<TextEditor>());
    }

    [AvaloniaFact]
    public void FitWidth_FitsThePageInsideTheColumn()
    {
        var (window, vm) = Open(string.Join(" ", Enumerable.Repeat("A sentence long enough to fill the page.", 12)), EditorMode.Split);
        vm.PreviewFitWidth = true;
        Pump(window);
        var column = Preview(window).GetVisualDescendants().OfType<ContentControl>().First(c => c.Name == "PreviewHost");
        var page = column.GetVisualDescendants().OfType<LayoutTransformControl>().First().GetVisualDescendants().OfType<StackPanel>().First();

        // Scaled to its full width, the page leaves Fit Width's 12px gap on each side of the column.
        Assert.Equal(12, page.TranslatePoint(default, column)!.Value.X, 0.5);
        Assert.Equal(column.Bounds.Width - 12, page.TranslatePoint(new Point(page.Bounds.Width, 0), column)!.Value.X, 0.5);
    }

    [AvaloniaFact]
    public void ClickInAChecklistItem_SkipsItsBox()
    {
        var (window, _) = Open("* [x] Done item", EditorMode.Split);
        var tb = Preview(window).GetVisualDescendants().OfType<TextBlock>().Single(t => PageSpelling.ShownText(t).EndsWith("Done item", StringComparison.Ordinal));
        var target = (tb.Inlines!.Text ?? "").IndexOf("Done", StringComparison.Ordinal) + tb.Inlines!.OfType<Avalonia.Controls.Documents.InlineUIContainer>().Count(); // the box counts as one

        var pos = 0;
        Assert.True(PreviewView.TryFindInlineRange(tb.Inlines, ref pos, target, AdocNet.SourceRange.None, out var range));
        Assert.Equal(7, range.Start.Column + (target - pos)); // 1-based column of "Done"
    }

    /// <summary>The rendered paragraph showing exactly <paramref name="text"/>.</summary>
    private static TextBlock Paragraph(Window window, string text) =>
        Preview(window).GetVisualDescendants().OfType<TextBlock>()
            .Single(t => (t.Inlines is { Count: > 0 } inlines ? inlines.Text : t.Text) == text);

    [AvaloniaFact]
    public void Rerender_KeepsTheVisualsOfUnchangedBlocks()
    {
        var (window, vm) = Open("First paragraph.\n\nSecond paragraph.\n\nThird paragraph.", EditorMode.Split);
        var first = Paragraph(window, "First paragraph.");
        var third = Paragraph(window, "Third paragraph.");

        vm.SelectedDocument!.SourceText = "First paragraph.\n\nSecond paragraph, edited.\n\nThird paragraph.";
        Pump(window);

        Assert.Same(first, Paragraph(window, "First paragraph."));
        Assert.Same(third, Paragraph(window, "Third paragraph."));
        Paragraph(window, "Second paragraph, edited.");
    }

    [AvaloniaFact]
    public void KeptBlockBelowAddedLines_MapsItsTextToTheNewSourceLine()
    {
        // Formatting gives the paragraph inline runs, which carry source lines
        // for click-to-source.
        var (window, vm) = Open("First paragraph.\n\nSecond *bold* paragraph.", EditorMode.Split);
        var second = Paragraph(window, "Second bold paragraph.");

        vm.SelectedDocument!.SourceText = "Added paragraph.\n\nFirst paragraph.\n\nSecond *bold* paragraph.";
        Pump(window);
        Assert.Same(second, Paragraph(window, "Second bold paragraph."));

        var bold = second.Inlines!.OfType<Avalonia.Controls.Documents.Bold>().Single();
        var range = Preview(window).CurrentRange(second, AdocNet.Avalonia.AvaloniaRenderer.GetSourceRange(bold));
        Assert.Equal(5, range.Start.Line); // 1-based, two lines lower than when it was rendered
        Assert.Equal(8, range.Start.Column);
    }

    [AvaloniaFact]
    public void CommittedBlockEdit_RebuildsItsBlockOnly()
    {
        var (window, vm) = Open("* one\n* two\n\nAfter the list.", EditorMode.Wysiwyg);
        var after = Paragraph(window, "After the list.");
        var editor = OpenInlineEditor(window);

        // A trailing space lays the list out exactly as before: the re-render
        // must still replace the frozen inline editor.
        editor.Document.Insert("one".Length, " ");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(window);

        Assert.Empty(Preview(window).GetVisualDescendants().OfType<TextEditor>());
        Assert.Same(after, Paragraph(window, "After the list."));
    }

    [AvaloniaFact]
    public void ShowingTheTitle_AddsItsLine()
    {
        var (window, vm) = Open("= Document Title\n\nBody text.", EditorMode.Split);
        bool TitleShown() => Preview(window).GetVisualDescendants().OfType<TextBlock>().Any(t => PageSpelling.ShownText(t) == "Document Title");
        Assert.False(TitleShown());

        vm.ShowTitleAndToc = true; // re-renders; the body block is unchanged
        Pump(window);

        Assert.True(TitleShown());
    }
}
