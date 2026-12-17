using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Ascolotl.Tests.Unit.Mocks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>Editing on the page itself: how an open block looks, the title, checkboxes, the format bar and the / menu.</summary>
public sealed class PageEditingTests
{
    private static readonly RawInputModifiers Command =
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static (MainWindow Window, MainWindowViewModel Vm) OpenPage(string text, string file = "doc.adoc", bool title = true)
    {
        var (window, vm) = Open(text, EditorMode.Wysiwyg);
        vm.ShowTitleAndToc = title;
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), file);
        vm.RequestRender(immediate: true);
        PumpRender(window);
        return (window, vm);
    }

    private static TextEditor? Editor(Window window) =>
        Preview(window).GetVisualDescendants().OfType<TextEditor>().SingleOrDefault(e => !e.IsReadOnly);

    private static TextBlock Text(Window window, string shown) =>
        Preview(window).GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && PageSpelling.ShownText(t).Trim() == shown);

    private static void ClickAt(Window window, Point p)
    {
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        PumpRender(window);
    }

    /// <summary>A click before character <paramref name="at"/> of the text shown.</summary>
    private static TextEditor OpenAt(Window window, string shown, int at = 0)
    {
        var text = Text(window, shown);
        var r = text.TextLayout.HitTestTextPosition(at);
        ClickAt(window, text.TranslatePoint(new Point(r.X + 1, r.Center.Y), window)!.Value);
        return Editor(window)!;
    }

    private static void Press(Window window, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        window.KeyPress(key, mods, PhysicalKey.None, null);
        PumpRender(window);
    }

    private static void Type(Window window, string text)
    {
        foreach (var c in text)
        {
            window.KeyTextInput(c.ToString());
            Pump(window);
        }
    }

    // ── The open block ──

    [AvaloniaTheory]
    [InlineData("Some words here.", "Some words here.")]
    [InlineData("== A heading", "A heading")]
    public void OpenBlock_HasTheLookOfThePage_AndItsPlace(string source, string shown)
    {
        var (window, _) = OpenPage($"Above.\n\n{source}\n\nBelow.\n");
        var text = Text(window, shown);
        Point Place(Visual v) => v.TranslatePoint(default, window)!.Value;
        var place = Place(text);
        var look = (text.FontFamily, text.FontSize, text.FontWeight, text.Foreground);
        var editor = OpenAt(window, shown);

        Assert.Equal(look, (editor.FontFamily, editor.FontSize, editor.FontWeight, editor.Foreground));
        Assert.Equal(place, Place(editor.TextArea.TextView));
    }

    [AvaloniaTheory]
    [InlineData(50)]
    [InlineData(100)]
    [InlineData(150)]
    public void Page_IsCentred_AndAsWideForAShortText(int zoom)
    {
        var (window, vm) = OpenPage("Short.\n");
        window.Width = 1900;
        vm.SelectedDocument!.ZoomLevel = zoom;
        vm.RequestRender(immediate: true);
        PumpRender(window);

        var scroll = Preview(window).FindControl<ScrollViewer>("PreviewScroll")!;
        var page = Text(window, "Short.").GetVisualParent<StackPanel>()!;
        var (left, right) = (page.TranslatePoint(default, scroll)!.Value.X, page.TranslatePoint(new Point(page.Bounds.Width, 0), scroll)!.Value.X);
        Assert.Equal(860 * zoom / 100.0, right - left, 1.0);
        Assert.Equal(scroll.Viewport.Width / 2, (left + right) / 2, 1.0);
    }

    [AvaloniaFact]
    public void OpenCode_KeepsTheCodeFont()
    {
        var (window, _) = OpenPage("----\nint x;\n----\n");
        var code = Text(window, "int x;").FontFamily;
        Assert.Equal(code, OpenAt(window, "int x;").FontFamily);
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "A *bold* and _slanted_ `code` word.")]
    [InlineData("doc.md", "A **bold** and *slanted* `code` word.")]
    public void OpenBlock_ShowsItsFormats(string file, string source)
    {
        var (window, _) = OpenPage(source + "\n", file);
        var editor = OpenAt(window, "A bold and slanted code word.");
        Typeface Face(string word)
        {
            var line = editor.TextArea.TextView.VisualLines[0];
            var at = source.IndexOf(word, StringComparison.Ordinal);
            return line.Elements.Last(e => e.RelativeTextOffset <= at).TextRunProperties.Typeface;
        }
        Assert.Equal(FontWeight.Bold, Face("bold").Weight);
        Assert.Equal(FontStyle.Italic, Face("slanted").Style);
        Assert.Equal((FontWeight.Normal, FontStyle.Normal), (Face("word").Weight, Face("word").Style));
        Assert.NotEqual(editor.FontFamily, Face("code").FontFamily);
    }

    [AvaloniaFact]
    public void CancelPressedWithTheMouse_DropsTheTypedText()
    {
        var (window, vm) = OpenPage("----\nHello world\n----");
        OpenAt(window, "Hello world");
        Type(window, "typed ");

        FormattingTests.Click(window, Preview(window).GetVisualDescendants().OfType<Button>()
            .Single(b => AutomationProperties.GetName(b) == Strings.InlineCancel));

        Assert.Null(Editor(window));
        Assert.Equal("----\nHello world\n----", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void ScrollBarPressed_KeepsTheEdit_AndThePlace()
    {
        var (window, _) = OpenPage(string.Concat(Enumerable.Range(1, 100).Select(i => $"Paragraph {i}.\n\n")));
        OpenAt(window, "Paragraph 1.");
        Type(window, "typed ");
        var scroll = Preview(window).FindControl<ScrollViewer>("PreviewScroll")!;
        scroll.Offset = new Vector(0, 1000);
        Pump(window);
        var bar = scroll.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.TemplatedParent == scroll && b.Orientation == Avalonia.Layout.Orientation.Vertical);
        var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        var p = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        Pump(window);
        Assert.Equal(1000, scroll.Offset.Y);
        window.MouseUp(p, MouseButton.Left);
        Pump(window);
        Assert.StartsWith("typed ", Editor(window)!.Text);
    }

    /// <summary>A scroll not laid out yet when the page is drawn again counts: the page doesn't go back.</summary>
    [AvaloniaFact]
    public void ScrolledAsThePageIsDrawnAgain_StaysWhereItWent()
    {
        var (window, vm) = OpenPage(string.Concat(Enumerable.Range(1, 100).Select(i => $"Paragraph {i}.\n\n")));
        OpenAt(window, "Paragraph 1.");
        Type(window, "typed");
        var scroll = Preview(window).FindControl<ScrollViewer>("PreviewScroll")!;
        Assert.Equal(0, scroll.Offset.Y);
        vm.SelectedDocument!.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DocumentViewModel.WordCountText)) scroll.Offset = new Vector(0, 1000); // told just before the page is drawn
        };
        Type(window, " "); // closes the suggestions, which the page waits for
        PumpRender(window);
        Assert.Equal(1000, scroll.Offset.Y);

        scroll.Offset = new Vector(0, 500);
        Press(window, Key.Escape); // the paragraph is drawn again
        Assert.Equal(500, scroll.Offset.Y);
    }

    // ── The border of the block the keyboard is on ──

    private static Border Outline(Window window) => Preview(window).GetVisualDescendants().OfType<Border>()
        .Single(b => b is { BorderThickness: { Left: 2, Top: 2 }, CornerRadius.TopLeft: 4, Parent: Canvas });

    /// <summary>The window goes to the back, as the system tells it.</summary>
    private static void Leave(Window window)
    {
        var system = window.PlatformImpl!;
        foreach (var tells in new[] { "LostFocus", "Deactivated" })
            ((Action?)system.GetType().GetProperty(tells)!.GetValue(system))?.Invoke();
        PumpRender(window);
    }

    private static void ClickBelow(Window window)
    {
        var p = new Point(window.Width / 2, window.Height - 120);
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        PumpRender(window);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)] // the page takes the keyboard before it has a block
    public void DocumentOpened_HasTheKeyboard_ButNoBorder_UntilAKeyIsPressed(bool drawnLater)
    {
        var drawn = new TaskCompletionSource();
        if (!drawnLater) drawn.SetResult();
        var (window, _) = Open("---\nname: x\n---\n\nOne.\n\nTwo.\n", EditorMode.Wysiwyg, render: new MockRenderService { Held = drawn.Task });
        drawn.TrySetResult();
        PumpRender(window);
        Assert.Contains("focus-block", ((Control)window.FocusManager!.GetFocusedElement()!).Classes);
        Assert.False(Outline(window).IsVisible);

        Press(window, Key.Down);
        Assert.True(Outline(window).IsVisible);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)] // with a text open: it closes
    public void WindowLeft_PutsNoBorderOnThePage_UntilAKeyIsPressed(bool editing)
    {
        var (window, _) = OpenPage("One.\n\nTwo.\n\nThree.\n");
        OpenAt(window, "Two.");
        if (editing) Type(window, "x ");
        else ClickBelow(window);
        Leave(window);
        Assert.Null(Editor(window));
        Assert.False(Outline(window).IsVisible);

        Press(window, Key.LeftAlt, RawInputModifiers.Alt); // on the way to another window
        Assert.False(Outline(window).IsVisible);
        Press(window, Key.Down);
        Assert.True(Outline(window).IsVisible);
        Leave(window); // the keyboard's block keeps it
        Assert.True(Outline(window).IsVisible);
    }

    [AvaloniaTheory]
    [InlineData("One.\n\nTwo.\n", "")]
    [InlineData("One.\n\nTwo.\n", "x ")]
    [InlineData("* One.\n* Two.\n", "")]
    [InlineData("* One.\n* Two.\n", "x ")]
    public void ClickFromOneTextToAnother_ShowsNoBorderInBetween(string source, string typed)
    {
        var render = new MockRenderService();
        var (window, _) = Open(source, EditorMode.Wysiwyg, render: render);
        foreach (var each in new[] { "Two.", "One." }) // a block the keyboard was on once
        {
            OpenAt(window, each);
            Press(window, Key.Escape);
        }
        OpenAt(window, "One.");
        var drawn = new TaskCompletionSource();
        render.Held = drawn.Task; // a page takes a moment to draw
        Type(window, typed);
        var shown = 0;
        Outline(window).PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty && e.NewValue is true) shown++; };
        var two = Text(window, "Two.");
        var p = two.TranslatePoint(new Point(3, two.Bounds.Height / 2), window)!.Value;
        // On the text itself, as on the screen: without one, the test's press finds only what is behind it.
        two.RaiseEvent(new PointerPressedEventArgs(two, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), window, p, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        Pump(window);
        drawn.SetResult();
        PumpRender(window);
        Assert.Equal("Two.", Editor(window)!.Text.Trim());
        Assert.Equal(0, shown);
        Press(window, Key.Escape); // the keyboard is on the block: there it shows
        Assert.True(Outline(window).IsVisible);
    }

    // ── The title ──

    [AvaloniaTheory]
    [InlineData("doc.adoc", "= My doc\nJane Doe <jane@example.org>\n:toc:\n\nText.\n")]
    [InlineData("doc.adoc", "// note\n\n////\n= Not this\n////\n:x: 1\n= My doc\n\nText.\n")]
    [InlineData("doc.adoc", "ifdef::none[]\n= Other\nendif::[]\n= My doc\n\nText.\n")]
    [InlineData("doc.adoc", "= My doc\r\n:toc:\r\n\r\nText.\r\n")]
    [InlineData("doc.md", "# My doc\n\nText.\n")]
    [InlineData("doc.md", "---\nname: demo\n---\n\n<!-- note -->\n\n# My doc\n\nText.\n")]
    [InlineData("doc.md", "My doc\n======\n\nText.\n")]
    public void Title_OpensWhereClicked_AndChanges(string file, string source)
    {
        var (window, vm) = OpenPage(source, file);
        var editor = OpenAt(window, "My doc", 3);
        Assert.Equal(("My doc", 3), (editor.Text, editor.CaretOffset));

        Type(window, "new ");
        Press(window, Key.Enter, Command);
        Assert.Equal(source.Replace("My doc", "My new doc"), vm.SelectedDocument!.SourceText);
        Text(window, "My new doc");
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "= My doc\nJane Doe <jane@example.org>\n:toc:\n\nText.\n", "= My doc!\nJane Doe <jane@example.org>\n:toc:\n\nNew paragraph.\n\nText.\n")]
    [InlineData("doc.adoc", "= My doc\n:toc:\n", "= My doc!\n:toc:\n\nNew paragraph.\n")]
    [InlineData("doc.adoc", "= My doc\n:toc:\n== Part\n\nText.\n", "= My doc!\n:toc:\n\nNew paragraph.\n\n== Part\n\nText.\n")]
    [InlineData("doc.md", "# My doc\n\nText.\n", "# My doc!\n\nNew paragraph.\n\nText.\n")]
    public void EnterInTheTitle_OpensAParagraphBelowTheHeader(string file, string source, string expected)
    {
        var (window, vm) = OpenPage(source, file);
        OpenAt(window, "My doc");
        Press(window, Key.End);
        Type(window, "!");
        Press(window, Key.Enter);
        Assert.Equal(expected.TrimEnd(), vm.SelectedDocument!.SourceText.TrimEnd());
        Assert.Equal("New paragraph.", Editor(window)!.SelectedText.TrimEnd());
    }

    [AvaloniaFact]
    public void TitleSetInTheFrontMatter_OpensTheFrontMatter()
    {
        var (window, _) = OpenPage("---\nname: demo\ntitle: My doc\n---\n\nText.\n", "doc.md");
        var editor = OpenAt(window, "My doc");
        Assert.Equal("---\nname: demo\ntitle: ".Length, editor.CaretOffset);
    }

    [AvaloniaFact]
    public void TitleFromAnotherFile_IsShown_ButNoBlock()
    {
        var part = Path.Combine(Path.GetTempPath(), $"title-{Guid.NewGuid():N}.adoc");
        File.WriteAllText(part, "= My doc\n");
        try
        {
            var source = $"include::{Path.GetFileName(part)}[]\n\nText.\n\n----\n= Code\n----\n";
            var (window, vm) = OpenPage(source);
            var text = Text(window, "My doc");
            ClickAt(window, text.TranslatePoint(new Point(4, text.Bounds.Height / 2), window)!.Value);
            Assert.Null(Editor(window));

            // The same title moved into the document, then back into the other file: shown once each time.
            foreach (var moved in new[] { source.Replace($"include::{Path.GetFileName(part)}[]", "= My doc"), source })
            {
                vm.SelectedDocument!.SourceText = moved;
                vm.RequestRender(immediate: true);
                PumpRender(window);
                Assert.Single(Preview(window).GetVisualDescendants().OfType<TextBlock>(), t => PageSpelling.ShownText(t).Trim() == "My doc");
            }
        }
        finally
        {
            File.Delete(part);
        }
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "= My doc\n\nFirst.\n\nSecond.\n")]
    [InlineData("doc.md", "# My doc\n\nFirst.\n\nSecond.\n")]
    public void NothingMovesAboveTheTitle(string file, string source)
    {
        var (window, vm) = OpenPage(source, file);
        Preview(window).FocusPage();
        Pump(window);
        Press(window, Key.Down, Command | RawInputModifiers.Shift); // the title down
        Press(window, Key.Down);
        Press(window, Key.Up, Command | RawInputModifiers.Shift); // the first paragraph up
        Assert.Equal(source, vm.SelectedDocument!.SourceText);
    }

    // ── Checkboxes ──

    /// <summary>The middle of the box of the checklist item shown as <paramref name="words"/>.</summary>
    private static Point Box(Window window, string words)
    {
        var item = Preview(window).GetVisualDescendants().OfType<TextBlock>()
            .Last(t => t.IsEffectivelyVisible && PageSpelling.ShownText(t).EndsWith(words, StringComparison.Ordinal));
        var box = item.GetVisualParent()!.GetVisualDescendants().OfType<Viewbox>().First();
        return box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "Text.\n\n* [ ] one\n* [x] two\n** [*] three\n")]
    [InlineData("doc.md", "Text.\n\n- [ ] one\n- [x] two\n  - [X] three\n")]
    [InlineData("doc.md", "Text.\r\n\r\n1. [ ] one\r\n2. [x] two\r\n\r\n> - [x] three\r\n")]
    public void ClickOnABox_TicksIt_OrClearsIt(string file, string source)
    {
        var (window, vm) = OpenPage(source, file);
        ClickAt(window, Box(window, "one"));
        ClickAt(window, Box(window, "two"));
        ClickAt(window, Box(window, "three"));
        Assert.Equal(source.Replace("] one", "#] one").Replace("[ #]", "[x]").Replace("[x] two", "[ ] two")
            .Replace("[*] three", "[ ] three").Replace("[X] three", "[ ] three").Replace("[x] three", "[ ] three"), vm.SelectedDocument!.SourceText);
        Assert.Null(Editor(window));

        ClickAt(window, Box(window, "two"));
        Assert.Contains("[x] two", vm.SelectedDocument.SourceText);
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "* [ ] one\n* [ ] two\n\nEnd.\n")]
    [InlineData("doc.md", "- [ ] one\n- [ ] two\n\nEnd.\n")]
    public void ABox_IsTickedFromTheKeyboardAlone(string file, string source)
    {
        var (window, vm) = OpenPage(source, file);
        Preview(window).FocusPage();
        Pump(window);
        Press(window, Key.Enter); // opens the list
        var editor = Editor(window)!;
        editor.CaretOffset = 0;
        Press(window, Key.Down);
        var caret = editor.CaretOffset;
        Press(window, Key.X, Command | RawInputModifiers.Shift);
        Assert.Equal(caret, editor.CaretOffset);
        Press(window, Key.Escape);
        PumpRender(window);
        Assert.Equal(source.Replace("[ ] two", "[x] two"), vm.SelectedDocument!.SourceText);

        vm.UndoCommand.Execute(null);
        Assert.Equal(source, vm.SelectedDocument.SourceText);
    }

    [AvaloniaFact]
    public void ClickOnABox_AppliesTheOpenBlockFirst()
    {
        var (window, vm) = OpenPage("Text.\n\n* [ ] one\n\nEnd.\n");
        OpenAt(window, "Text.");
        Type(window, "More ");
        ClickAt(window, Box(window, "one"));
        Assert.Equal("More Text.\n\n* [x] one\n\nEnd.\n", vm.SelectedDocument!.SourceText);

        OpenAt(window, "End.");
        Type(window, "The ");
        ClickAt(window, Box(window, "one"));
        Assert.Equal("More Text.\n\n* [ ] one\n\nThe End.\n", vm.SelectedDocument.SourceText);
    }

    /// <summary>What was typed is in the text at a pause, and on the page only once that is drawn: a click in between counts.</summary>
    [AvaloniaTheory]
    [InlineData("Text.")]
    [InlineData("two")]
    [InlineData("End.")]
    public void ClickOnABox_TicksIt_WhileThePageIsBehindWhatWasTyped(string typedIn)
    {
        const string source = "Text.\n\n* [ ] two\n* [ ] one\n\nEnd.\n";
        var (window, vm) = Open(source, EditorMode.Wysiwyg, debounceMs: 60_000);
        OpenAt(window, typedIn);
        Type(window, "More ");
        vm.WritePageTyping!(); // the pause
        ClickAt(window, Box(window, "one"));
        var typed = source.Replace(typedIn, "More " + typedIn);
        Assert.Equal(typed.Replace("[ ] one", "[x] one"), vm.SelectedDocument!.SourceText);

        vm.UndoCommand.Execute(null);
        Assert.Equal(typed, vm.SelectedDocument.SourceText);
    }

    [AvaloniaTheory]
    [InlineData("New.\n\n* [ ] one\n* [ ] two\n", "New.\n\n* [x] one\n* [ ] two\n")]
    [InlineData("* [ ] one\n* [ ] two\n\nNew.\n", "* [x] one\n* [ ] two\n\nNew.\n")]
    [InlineData("* [ ] new\n* [ ] one\n* [ ] two\n", null)] // the page can't tell which of the two it was
    [InlineData("New.\n", null)]
    public void ClickOnABox_WhileThePageIsBehindTheSource_NeverTicksAnother(string now, string? ticked)
    {
        var (window, vm) = Open("* [ ] one\n* [ ] two\n", EditorMode.Wysiwyg, debounceMs: 60_000);
        vm.SelectedDocument!.SourceText = now;
        Pump(window);
        var box = Box(window, "one");
        window.MouseDown(box, MouseButton.Left);
        window.MouseUp(box, MouseButton.Left);
        Assert.Equal(ticked ?? now, vm.SelectedDocument.SourceText);
        if (ticked is null) Assert.Equal("The preview is updating — try again", vm.StatusText);
    }

    [AvaloniaFact]
    public void ClickOnTheBoxOfTheOpenItem_LeavesItOpen()
    {
        var (window, vm) = OpenPage("* [ ] one\n* [ ] two\n");
        OpenAt(window, "one", 3);
        Type(window, "x");
        var box = Preview(window).GetVisualDescendants().OfType<Viewbox>().First(b => b.IsEffectivelyVisible);
        ClickAt(window, box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value);
        Type(window, "y");
        Press(window, Key.Escape);
        Assert.Contains("[x] ", vm.SelectedDocument!.SourceText.Split('\n')[0]);
        Assert.Contains("xy", vm.SelectedDocument.SourceText.Split('\n')[0]);
        Assert.Equal("* [ ] two", vm.SelectedDocument.SourceText.Split('\n')[1]);
    }

    [AvaloniaFact]
    public void ClickOnABox_LeavesItWhileReading()
    {
        var (window, vm) = OpenPage("* [ ] one\n");
        vm.EditorMode = EditorMode.Read;
        PumpRender(window);
        ClickAt(window, Box(window, "one"));
        Assert.Equal("* [ ] one\n", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void ClickOnABox_FromAnotherFile_ChangesNothing()
    {
        var part = Path.Combine(Path.GetTempPath(), $"tasks-{Guid.NewGuid():N}.adoc");
        File.WriteAllText(part, "* [ ] theirs\n");
        try
        {
            var source = $"* [ ] ours\n\nText.\n\ninclude::{Path.GetFileName(part)}[]\n";
            var (window, vm) = OpenPage(source);
            ClickAt(window, Box(window, "theirs"));
            Assert.Equal(source, vm.SelectedDocument!.SourceText);
            Assert.Equal(Strings.StatusBlockFromIncludeCannotModify, vm.StatusText);
        }
        finally
        {
            File.Delete(part);
        }
    }

    [AvaloniaFact]
    public void ClickBesideABox_OpensTheItem()
    {
        var (window, vm) = OpenPage("* [ ] one\n");
        ClickAt(window, Box(window, "one") + new Vector(25, 0));
        Assert.Equal("one", Editor(window)!.Text);
        Assert.Equal("* [ ] one\n", vm.SelectedDocument!.SourceText);
    }

    // ── The format bar ──

    private static List<Button> FormatBar(Window window) =>
        [.. Preview(window).GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("format") && b.IsEffectivelyVisible)];

    [AvaloniaTheory]
    [InlineData("doc.adoc", "A *long* word.")]
    [InlineData("doc.md", "A **long** word.")]
    public void FormatBar_FormatsTheSelection(string file, string expected)
    {
        var (window, vm) = OpenPage("Above.\n\nAbove too.\n\nA long word.\n", file);
        var editor = OpenAt(window, "A long word.");
        Assert.Empty(FormatBar(window));

        editor.Select(2, 4);
        Pump(window);
        var bar = FormatBar(window);
        Assert.Equal([Strings.FormatBold, Strings.FormatItalic], bar.Take(2).Select(AutomationProperties.GetName));
        var line = editor.TextArea.TextView.TranslatePoint(default, window)!.Value.Y;
        Assert.True(bar[0].TranslatePoint(new Point(0, bar[0].Bounds.Height), window)!.Value.Y <= line); // clear of the text
        FormattingTests.Click(window, bar[0]);
        Assert.Equal(expected, editor.Text.TrimEnd());
        Assert.Equal("long", editor.SelectedText);

        Press(window, Key.Enter, Command);
        Assert.Empty(FormatBar(window));
        Assert.Equal($"Above.\n\nAbove too.\n\n{expected}\n", vm.SelectedDocument!.SourceText);
    }

    /// <summary>The menu at the bar's end: the text stays open while it is, closed without a choice too.</summary>
    [AvaloniaTheory]
    [InlineData("doc.adoc", "A [.line-through]#long# word.", 7)]
    [InlineData("doc.md", "A ~~long~~ word.", 7)]
    public void FormatBar_OffersMoreLooks(string file, string expected, int looks)
    {
        var (window, vm) = OpenPage("Above.\n\nAbove too.\n\nA long word.\n", file);
        var editor = OpenAt(window, "A long word.");
        editor.Select(2, 4);
        Pump(window);
        var more = FormatBar(window)[^1];
        Assert.Equal(Strings.FormatMore, AutomationProperties.GetName(more));
        FormattingTests.Click(window, more);
        Pump(window);
        var menu = (MenuFlyout)more.Flyout!;
        Assert.True(menu.IsOpen);
        var items = menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToList();
        Assert.Equal(looks, items.Count);
        Assert.True(editor.IsEffectivelyVisible);
        items[0].Focus(); // where the menu puts the keyboard
        Pump(window);
        menu.Hide();
        Pump(window);
        Assert.True(editor.IsEffectivelyVisible);
        Assert.Equal("long", editor.SelectedText);

        FormattingTests.Click(window, FormatBar(window)[^1]);
        Pump(window);
        items[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        Pump(window);
        Assert.Equal(expected, editor.Text.TrimEnd());
        Assert.Equal("long", editor.SelectedText);
        Press(window, Key.R, Command | RawInputModifiers.Shift);
        Assert.Equal("A long word.", editor.Text.TrimEnd());
        Press(window, Key.D, Command | RawInputModifiers.Shift);
        Press(window, Key.Enter, Command);
        Assert.Equal($"Above.\n\nAbove too.\n\n{expected}\n", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void FormatBar_StaysInView()
    {
        var (window, _) = OpenPage("A long word at the very top.\n", title: false);
        OpenAt(window, "A long word at the very top.").Select(0, 6);
        Pump(window);
        var scroll = Preview(window).FindControl<ScrollViewer>("PreviewScroll")!;
        Assert.All(FormatBar(window), b => Assert.True(b.TranslatePoint(default, scroll) is { X: >= 0, Y: >= 0 }));
    }

    [AvaloniaTheory]
    [InlineData("----\nlong\n----\n", "long")]
    [InlineData("= long\n\nText.\n", "long")]
    public void FormatBar_IsNotForCodeOrTheTitle(string source, string shown)
    {
        var (window, _) = OpenPage(source);
        OpenAt(window, shown).SelectAll();
        Pump(window);
        Assert.Empty(FormatBar(window));
    }

    [AvaloniaFact]
    public void FormatBar_WorksInATableCell()
    {
        var (window, vm) = OpenPage("Above.\n\n|===\n| one | two\n|===\n");
        OpenAt(window, "two").SelectAll();
        Pump(window);
        FormattingTests.Click(window, FormatBar(window)[1]);
        Press(window, Key.Enter, Command);
        Assert.Contains("| _two_", vm.SelectedDocument!.SourceText);
    }

    // ── The / menu ──

    private static void NewParagraph(Window window)
    {
        Preview(window).FocusPage();
        Pump(window);
        Press(window, Key.N, Command | RawInputModifiers.Shift);
        Assert.Empty(FormatBar(window)); // its words are there to be typed over
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "/h3", "=== ")]
    [InlineData("doc.adoc", "/", "== ")]
    [InlineData("doc.md", "/h3", "### ")]
    [InlineData("doc.md", "/rule", "---")]
    [InlineData("doc.adoc", "/bullet", "* ")]
    [InlineData("doc.adoc", "/code", "[source,")]
    [InlineData("doc.md", "/table", "| ")]
    public void Slash_InsertsABlock(string file, string typed, string starts)
    {
        var (window, vm) = OpenPage("Text.\n", file);
        NewParagraph(window);
        Type(window, typed);
        Press(window, Key.Enter);
        Assert.StartsWith(starts, Editor(window)!.Text);
        Assert.Empty(FormatBar(window)); // the first field is selected to be typed over
        Press(window, Key.Enter, Command);
        Assert.StartsWith($"Text.\n\n{starts}", vm.SelectedDocument!.SourceText);
        Assert.DoesNotContain("/", vm.SelectedDocument.SourceText);
    }

    [AvaloniaFact]
    public void Slash_PutsInACodeBlock_AndEnterStaysInIt()
    {
        var (window, vm) = OpenPage("Text.\n", "doc.md");
        NewParagraph(window);
        Type(window, "/code");
        Press(window, Key.Enter);
        var editor = Editor(window)!;
        var lines = editor.Text.Split('\n').Length;
        editor.CaretOffset = editor.Document.GetLineByNumber(2).EndOffset;
        Press(window, Key.Escape); // done with the fields
        Press(window, Key.Enter);
        Assert.Equal(lines + 1, Editor(window)!.Text.Split('\n').Length);
        Press(window, Key.Enter, Command);
        Assert.Equal(2, vm.SelectedDocument!.SourceText.Split("```").Length - 1);
    }

    [AvaloniaFact]
    public void Slash_InText_IsASlash()
    {
        var (window, vm) = OpenPage("Text.\n");
        NewParagraph(window);
        Type(window, "and/or");
        Press(window, Key.Enter, Command);
        Assert.Equal("Text.\n\nand/or", vm.SelectedDocument!.SourceText.TrimEnd());
    }

    [AvaloniaFact]
    public void Slash_UnderALineOfText_IsASlash()
    {
        var (window, vm) = OpenPage("Text.\n");
        NewParagraph(window);
        Type(window, "word");
        Press(window, Key.Enter, RawInputModifiers.Shift);
        Type(window, "/h3");
        Press(window, Key.Enter);
        Assert.StartsWith("Text.\n\nword +\n/h3", vm.SelectedDocument!.SourceText);
    }

    /// <summary>The page drawn at a pause after a line break doesn't count that in its paragraph: Enter, before the next pause, does.</summary>
    [AvaloniaTheory]
    [InlineData("doc.adoc", "\n", " +")]
    [InlineData("doc.adoc", "\r\n", " +")]
    [InlineData("doc.md", "\n", "\\")]
    public void Enter_RightAfterWordsOnANewLine_GoesBelowAllOfThem(string file, string newLine, string mark)
    {
        var (window, vm) = Open(string.Join(newLine, "word", "", "End.", ""), EditorMode.Wysiwyg, debounceMs: 60_000);
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), file);
        vm.RequestRender(immediate: true);
        PumpRender(window);
        OpenAt(window, "word").CaretOffset = 4;
        window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.None, null);
        vm.RequestRender(immediate: true); // the pause
        PumpRender(window);
        Type(window, "more words");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
        Pump(window);
        Assert.Equal(string.Join(newLine, "word" + mark, "more words", "", "New paragraph.", "", "End.", ""), vm.SelectedDocument.SourceText);
    }

    [AvaloniaFact]
    public void Slash_InATableCell_IsASlash()
    {
        var (window, vm) = OpenPage("|===\n| one | two\n|===\n");
        OpenAt(window, "one").SelectAll();
        Type(window, "/h3");
        Press(window, Key.Tab); // the next cell, or the suggestion if there were one
        Assert.Contains("| /h3 ", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Tab_InAnOpenList_MovesTheItemIn_AndShiftTabBack()
    {
        var (window, vm) = OpenPage("Text.\n\n* one\n* two\n");
        Preview(window).FocusPage();
        Press(window, Key.Down);
        Press(window, Key.Enter);
        Assert.Equal("one", Editor(window)!.Text);
        Press(window, Key.Down);
        Press(window, Key.End);
        Assert.Equal(("two", 3), (Editor(window)!.Text, Editor(window)!.CaretOffset));
        Press(window, Key.Enter);
        Press(window, Key.Tab);
        Type(window, "three");
        Press(window, Key.Enter);
        Press(window, Key.Tab, RawInputModifiers.Shift);
        Type(window, "four");
        Press(window, Key.Enter, Command);
        Assert.Equal("Text.\n\n* one\n* two\n** three\n* four", vm.SelectedDocument!.SourceText.ReplaceLineEndings("\n").TrimEnd());
    }
}
