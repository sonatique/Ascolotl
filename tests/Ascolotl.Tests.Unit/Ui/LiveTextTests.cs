using AdocNet.Layout;
using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Models;
using Ascolotl.Core.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>A text open on the page looks as on the page: its marks hidden but at the caret, its lines flowing.</summary>
public sealed class LiveTextTests
{
    // ── The marks, as the parser finds them ──

    /// <summary>The text with each mark in ‹›, and · for a line break shown as a space.</summary>
    private static string Marked(string text, bool markdown, bool keepLines = false, IReadOnlyDictionary<string, string>? attributes = null)
    {
        var found = LiveMarks.Find(text, markdown, attributes, keepLines);
        var pieces = found.Runs.SelectMany(r => new[] { (r.Start, End: r.TextStart), (Start: r.TextEnd, r.End) }).Where(m => m.End > m.Start)
            .Select(m => (m.Start, m.End, Shown: $"‹{text[m.Start..m.End]}›"))
            .Concat(found.Joined.Select(j => (Start: j, End: text.IndexOf('\n', j) + 1, Shown: "·")));
        foreach (var (start, end, shown) in pieces.OrderByDescending(p => p.Start).ToList())
            text = text[..start] + shown + text[end..];
        return text;
    }

    [Theory]
    [InlineData("A *bold* and _slanted_ `code` #mark# H~2~O x^2^", "A ‹*›bold‹*› and ‹_›slanted‹_› ‹`›code‹`› ‹#›mark‹#› H‹~›2‹~›O x‹^›2‹^›")]
    [InlineData("un**believ**able *bold _both_* `*c*`", "un‹**›believ‹**›able ‹*›bold ‹_›both‹_›‹*› ‹`›‹*›c‹*›‹`›")]
    [InlineData("`+{x}+` [.red]#hi# [#id]*x* [.line-through]#gone#", "‹`+›{x}‹+`› ‹[.red]#›hi‹#› ‹[#id]*›x‹*› ‹[.line-through]#›gone‹#›")]
    [InlineData("[.underline]#a *b*# [.underline.line-through]#both#", "‹[.underline]#›a ‹*›b‹*›‹#› ‹[.underline.line-through]#›both‹#›")]
    [InlineData("https://a.org[site] link:b[B] https://c.org https://d.org[out^] https://e.org[]", "‹https://a.org[›site‹]› ‹link:b[›B‹]› https://c.org ‹https://d.org[›out‹^]› https://e.org‹[]›")]
    [InlineData("<<id,here>> <<id>> xref:id[there] xref:o.adoc[other]", "‹<<id,›here‹>>› <<id>> ‹xref:id[›there‹]› ‹xref:o.adoc[›other‹]›")]
    [InlineData("{nbsp}x *b* it's -- _i_ \\*no* 2 * 3 * 4 snake_case_name *a", "{nbsp}x ‹*›b‹*› it's -- ‹_›i‹_› \\*no* 2 * 3 * 4 snake_case_name *a")]
    [InlineData("a footnote:[n *b*] image:x.png[*a*] *c*", "a footnote:[n *b*] image:x.png[*a*] ‹*›c‹*›")]
    [InlineData("One *a*.\nTwo _b\nc_ d.", "One ‹*›a‹*›.·Two ‹_›b·c‹_› d.")]
    [InlineData("One +\ntwo\nthree", "One +\ntwo·three")]
    [InlineData("a *b*\r\nc\r\nd", "a ‹*›b‹*›·c·d")]
    [InlineData("a *b*\n// a comment\nc *d*\ne", "a ‹*›b‹*›\n// a comment\nc ‹*›d‹*›·e")]
    [InlineData("a\ninclude::other.adoc[]\n*b*", "a\ninclude::other.adoc[]\n‹*›b‹*›")]
    [InlineData("a\n\nb\nc", "a\n\nb·c")]
    [InlineData("== A *bold* head", "== A ‹*›bold‹*› head")]
    [InlineData("= My *doc*", "= My ‹*›doc‹*›")]
    [InlineData(":not: *an attribute*\nhere", ":not: *an attribute*\nhere")]
    [InlineData("* a *b*\n** c _d_\n+\nmore *e*\n\n. f `g`", "* a ‹*›b‹*›\n** c ‹_›d‹_›\n+\nmore ‹*›e‹*›\n\n. f ‹`›g‹`›")]
    [InlineData("NOTE: a *b* c\nd _e_", "NOTE: a ‹*›b‹*› c\nd ‹_›e‹_›")]
    [InlineData("a:: b *c*\n*d*:: e", "a:: b ‹*›c‹*›\n‹*›d‹*›:: e")]
    [InlineData("====\na *b*\nc\n====", "====\na ‹*›b‹*›\nc\n====")]
    [InlineData("a *b*\n\n----\nint *p*;\n// *c*\n----", "a ‹*›b‹*›\n\n----\nint *p*;\n// *c*\n----")]
    [InlineData("== See link:b[the\nend]", "== See link:b[the\nend]")]
    [InlineData("", "")]
    public void AsciiDoc(string text, string expected) => Assert.Equal(expected, Marked(text, markdown: false));

    [Theory]
    [InlineData("A **bold** and *slanted* __b__ _i_ `code` ~~gone~~", "A ‹**›bold‹**› and ‹*›slanted‹*› ‹__›b‹__› ‹_›i‹_› ‹`›code‹`› ‹~~›gone‹~~›")]
    [InlineData("a <u>b *c*</u> <mark>d</mark> H<sub>2</sub>O x<sup>2</sup>", "a ‹<u>›b ‹*›c‹*›‹</u>› ‹<mark>›d‹</mark>› H‹<sub>›2‹</sub>›O x‹<sup>›2‹</sup>›")]
    [InlineData("***both*** **a *b*** `` a`b ``", "‹*›‹**›both‹**›‹*› ‹**›a ‹*›b‹*›‹**› ‹`` ›a`b‹ ``›")]
    [InlineData("[plain](b.md \"title\") [the *site*](a) <https://d.org> https://e.org [ref][r]", "‹[›plain‹](b.md \"title\")› ‹[›the *site*‹](a)› ‹<›https://d.org‹>› https://e.org [ref][r]")]
    [InlineData("[![i](x.png)](y) ![i](x.png) **c**", "[![i](x.png)](y) ![i](x.png) ‹**›c‹**›")]
    [InlineData("One **a**.\nTwo *b\nc* d.", "One ‹**›a‹**›.·Two ‹*›b·c‹*› d.")]
    [InlineData("One  \ntwo\\\nthree\nfour", "One  \ntwo\\\nthree·four")]
    [InlineData("## A *b* ##", "## A ‹*›b‹*› ##")]
    [InlineData("Title *x*\n=======", "Title ‹*›x‹*›\n=======")]
    [InlineData("- a **b**\n  c *d*\n\n> e **f**\n> g", "- a ‹**›b‹**›\n  c ‹*›d‹*›\n\n> e ‹**›f‹**›\n> g")]
    [InlineData("a{x} \\*no* snake_case_name *a*", "a{x} \\*no* snake_case_name ‹*›a‹*›")]
    public void Markdown(string text, string expected) => Assert.Equal(expected, Marked(text, markdown: true));

    /// <summary>The text as the page has it, › ‹ around what stands for something else and ▣ for a picture or a formula.</summary>
    private static string Shown(string text, bool markdown, string definitions = "", IReadOnlyDictionary<string, InlineLayout>? page = null)
    {
        var found = LiveMarks.Find(text, markdown, new Dictionary<string, string> { ["app"] = "Ascolotl", ["bold"] = "*b* and", ["url"] = "https://a.org", ["no"] = "", ["experimental"] = "", ["half"] = "x *y" },
            definitions: definitions, page: page);
        var pieces = found.Runs.SelectMany(r => new[] { (r.Start, End: r.TextStart), (Start: r.TextEnd, r.End) }).Where(m => m.End > m.Start).Select(m => (m.Start, m.End, Text: ""))
            .Concat(found.Swaps.Select(s => (s.Start, s.End, Text: $"›{string.Concat(s.Pieces.Select(p => p.Object is null ? p.Text : "▣"))}‹")))
            .Concat(found.Joined.Select(j => (Start: j, End: text.IndexOf('\n', j) + 1, Text: " ")));
        foreach (var (start, end, shown) in pieces.OrderByDescending(p => p.Start).ToList())
            text = text[..start] + shown + text[end..];
        return text.Replace("\u2009", "_").Replace("\u200B", "").Replace("\u00A0", " ");
    }

    [Theory]
    [InlineData("It's -- well... (C) -> *end*", "It›’‹s›_—_‹well›…‹ ›©‹ ›→‹ end")]
    [InlineData("a \"`quoted`\" '`so`' or \\*no*", "a ›“‹quoted›”‹ ›‘‹so›’‹ or ›‹*no*")]
    [InlineData("{app} is *{app}* `{app}` {unknown} {app", "›Ascolotl‹ is ›Ascolotl‹ ›Ascolotl‹ {unknown} {app")]
    [InlineData("x {no}y \\{app} {bold} c", "x ›‹y ›{‹app} ›b and‹ c")]
    [InlineData("{url}[the *site*] and link:{url}/x[it] z", "the *site* and it z")] // as the page has a link's words
    [InlineData("[[here]]There (((hidden)))and indexterm:[a]((shown)).", "›‹There ›‹and ›‹›‹shown›‹.")]
    [InlineData("kbd:[Ctrl+S] btn:[OK] menu:File[Save] z", "›_Ctrl_+_S_‹ ›[OK]‹ ›File › Save‹ z")]
    [InlineData("image:x.png[A] b stem:[x^2] c", "›▣‹ b ›▣‹ c")]
    [InlineData("a footnote:[n *b*] <<id>> c", "a footnote:[n *b*] <<id>> c")] // only the page knows these
    [InlineData("a &amp; b &#167; c", "a &›‹ b ›§‹ c")]
    [InlineData("One +\ntwo -- it\nthree", "One›‹\ntwo›_—_‹it three")]
    [InlineData("a {half} b* c", "a ›x *y‹ b* c")] // bold from within the value to past it
    public void AsciiDoc_InPlaceOfWhatIsWritten(string text, string expected) => Assert.Equal(expected, Shown(text, markdown: false));

    [Theory]
    [InlineData("It's -- well... (C) -> **end**", "It's -- well... (C) -> end")]
    [InlineData("a \\*no* &amp; b", "a ›‹*no* &›‹ b")]
    [InlineData("![A](x.png) b [![i](x.png)](y) c", "›▣‹ b ›i‹ c")]
    [InlineData("One\\\ntwo  \nthree", "One›‹\ntwo  \nthree")]
    [InlineData("[the *site*][r] [r] [R][] n[^1].", "the ›‹site›‹ r R n[^1].")]
    public void Markdown_InPlaceOfWhatIsWritten(string text, string expected) =>
        Assert.Equal(expected, Shown(text, markdown: true, definitions: "[r]: https://a.org\n[^1]: A note."));

    [Fact]
    public void LinesThatBreakOnThePage_StayApart()
    {
        Assert.Equal("a ‹*›b‹*›\nc", Marked("a *b*\nc", markdown: false, keepLines: true));
        Assert.Equal("a ‹*›b‹*›\nc", Marked("a *b*\nc", markdown: false, attributes: new Dictionary<string, string> { ["hardbreaks-option"] = "" }));
    }

    // ── The open text ──

    private static (MainWindow Window, MainWindowViewModel Vm) OpenPage(string text, string file = "doc.adoc", double width = 900)
    {
        var (window, vm) = Open(text, EditorMode.Wysiwyg);
        (window.MinWidth, window.Width) = (0, width);
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), file);
        vm.RequestRender(immediate: true);
        PumpRender(window);
        return (window, vm);
    }

    private static TextEditor? Editor(Window window) =>
        Preview(window).GetVisualDescendants().OfType<TextEditor>().SingleOrDefault(e => !e.IsReadOnly);

    private static TextBlock Text(Window window, string words) =>
        Preview(window).GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && PageSpelling.ShownText(t).Contains(words));

    private static void Click(Window window, Visual on, Point at)
    {
        var p = on.TranslatePoint(at, window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        PumpRender(window);
    }

    /// <summary>A click before character <paramref name="at"/> of the text holding <paramref name="words"/>.</summary>
    private static TextEditor OpenAt(Window window, string words, int at = 0)
    {
        var text = Text(window, words);
        var r = text.TextLayout.HitTestTextPosition(at);
        Click(window, text, new Point(r.X + 1, r.Center.Y));
        return Editor(window)!;
    }

    private static void Press(Window window, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        window.KeyPress(key, mods, PhysicalKey.None, null);
        PumpRender(window);
    }

    /// <summary>The lines of an open text as they are seen.</summary>
    private static List<string> Lines(TextEditor editor)
    {
        var lines = new List<string>();
        foreach (var line in editor.TextArea.TextView.VisualLines)
            lines.AddRange(line.TextLines.Select(part => string.Concat(part.TextRuns.Select(run => run switch
            {
                InlineObjectRun => " ", // as in PageSpelling.ShownText
                DrawableTextRun and not ShapedTextRun => "", // a hidden mark
                _ => run.Text.ToString(),
            })).TrimEnd()));
        return lines;
    }

    private static List<string> Lines(TextBlock text)
    {
        var shown = PageSpelling.ShownText(text);
        return [.. text.TextLayout.TextLines.Select(l => shown.Substring(l.FirstTextSourceIndex, Math.Min(l.Length, shown.Length - l.FirstTextSourceIndex)).TrimEnd())];
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "Plain words first, then *bold ones* and _slanted ones_, some `code here`, a (https://example.org/a/long/address[link to a page]), #marked words#, H~2~O, the un**believ**able end; and *more*, _more_, until it wraps *for good*.")]
    [InlineData("doc.adoc", "Plain words first, with a *bold* one.\nA second sentence, a bit longer than it, has `code` and _slanted\nwords_ over two lines.\nShort.\nAnd the last one goes on for long enough to wrap once more.")]
    [InlineData("doc.md", "Plain words first, then **bold ones** and *slanted ones*, a ([link to a page](https://example.org/a/long/address)), ~~gone words~~.\nA second sentence **here** goes\non and on and on.")]
    public void OpenParagraph_BreaksItsLinesAsThePage_AndMovesNothing(string file, string source)
    {
        for (var width = 330; width < 560; width += 10) // as wide as a letter here: some words fill their line to the edge
        {
            var (window, _) = OpenPage($"Top.\n\n{source}\n\nEnd.\n", file, width);
            double Y(string words) => Text(window, words).TranslatePoint(default, window)!.Value.Y;
            var (page, end) = (Lines(Text(window, "Plain")), Y("End."));
            var editor = OpenAt(window, "Plain");

            Assert.Equal(page, Lines(editor));
            Assert.Equal(end, Y("End."));
            window.Close();
        }
    }

    /// <summary>A theme's text is as wide as its paper leaves it, not a whole number of pixels: the page rounds that up.</summary>
    [AvaloniaFact]
    public void OpenItem_BreaksItsLinesAsThePage_WhateverTheMarginsOfTheTheme()
    {
        var dir = Directory.CreateTempSubdirectory("ascolotl-margins-").FullName;
        try
        {
            for (var margin = 60; margin < 90; margin++)
            {
                var theme = Path.Combine(dir, margin + ".yml");
                File.WriteAllText(theme, $"extends: default\npage:\n  margin: [40, {margin}.3, 40, {margin}]\n");
                var (window, vm) = OpenPage("* Plain words first, then *bold ones* and some more of them, until\nthe line is full, and on to the next one, which is as long as that, so that it has three.\n");
                vm.StylePath = theme;
                PumpRender(window);
                var page = Lines(Text(window, "Plain"));
                Assert.Equal(page, Lines(OpenAt(window, "Plain")));
                window.Close();
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>A centred cell, or one set to the right, stays so while it is edited, on each of its lines; a click lands on the character under it.</summary>
    [AvaloniaTheory]
    [InlineData("doc.adoc", "[cols=\"<,^,>\"]\n|===\n|Left |Centred |Right\n|a |Some *words* in the middle that go on for three lines or so in here |Other _words_ at the end that go on for three lines or so in here\n|===\n")]
    [InlineData("doc.md", "| Left | Centred | Right |\n|:--|:-:|--:|\n| a | Some **words** in the middle that go on for three lines or so in here | Other *words* at the end that go on for three lines or so in here |\n")]
    public void OpenCell_KeepsItsAlignment(string file, string source)
    {
        foreach (var words in new[] { "Left", "Centred", "Right", "Some ", "Other " })
        {
            var (window, _) = OpenPage(source, file, 600);
            var text = Text(window, words);
            var left = text.TranslatePoint(default, window)!.Value.X;
            var page = text.TextLayout.TextLines.Select(l => left + l.Start).ToList();
            var lines = Lines(text);
            if (words.EndsWith(' ')) Assert.True(page.Count > 1);
            var second = text.TextLayout.HitTestTextPosition(2);
            var next = text.TextLayout.HitTestTextPosition(3); // maybe on the next line
            var third = text.TranslatePoint(new Point(next.X + 1, next.Center.Y), window)!.Value;

            Click(window, text, new Point(second.X + 1, second.Center.Y));
            var editor = Editor(window)!;
            var view = editor.TextArea.TextView;
            double X(int offset) => view.TranslatePoint(view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(offset)), VisualYPosition.LineMiddle), window)!.Value.X;

            Assert.Equal(lines, Lines(editor));
            Assert.Equal(2, editor.CaretOffset);
            Assert.Equal(left + second.X, X(2), 0.5);
            var open = view.VisualLines.SelectMany(l => l.TextLines).Select(l => view.TranslatePoint(new Point(l.Start, 0), window)!.Value.X).ToList();
            Assert.Equal(page.Count, open.Count);
            for (var i = 0; i < page.Count; i++) Assert.Equal(page[i], open[i], 0.5);
            editor.CaretOffset = editor.Document.TextLength; // at the very edge, to the right: seen all the same
            PumpRender(window);
            Assert.InRange(editor.TextArea.Caret.CalculateCaretRectangle().Right, 0, view.Bounds.Width);
            editor.CaretOffset = 2;

            // What is under a place of the page is what is under it now, and what is typed moves the line.
            Assert.Equal(3, editor.Document.GetOffset(view.GetPosition(window.TranslatePoint(third, view)!.Value)!.Value.Location));
            if (words == "Centred")
            {
                var before = X(0);
                window.KeyTextInput("mmmm");
                PumpRender(window);
                Assert.True(X(0) < before - 4, $"{before} to {X(0)}");
            }
            window.Close();
        }
    }

    /// <summary>As the parser and the page have it, whatever stands for something else.</summary>
    [AvaloniaTheory]
    [InlineData("doc.adoc", "It's {app} -- *well*... (C) -> \"`quoted`\" '`so`' \\*no*, *{app}* `{app}` {unknown} a &amp; b &#167;, {shout} {none}and.")]
    [InlineData("doc.adoc", "[[here]]There (((hidden)))and ((shown)) kbd:[Ctrl+S] btn:[OK] menu:File[Save], {url}[the site] link:{url}/x[it].")]
    [InlineData("doc.adoc", "A notefootnote:[One *note*.] and morefootnote:[Two.], see <<head>> or <<head,it>> and xref:head[], well\nstem:[x^2] -- *end*.")]
    [InlineData("doc.adoc", "* An {app} item -- well, a notefootnote:[One.] there\n* two")]
    [InlineData("doc.adoc", "|===\n|An {app} cell -- a notefootnote:[One.] there |two\n|===")]
    [InlineData("doc.md", "A \\*star* &amp; [the *site*][r], [r] a note[^1] and[^2] ![pic](none.png) end.")]
    public void ReplacedText_ShowsAsOnThePage_UntilTheCaretIsThere(string file, string source)
    {
        for (var width = 330; width < 560; width += 23)
        {
            var (window, vm) = OpenPage((file.EndsWith(".md") ? "# Head\n\n" : ":app: Ascolotl\n:shout: *so* loud\n:none:\n:url: https://a.org\n:experimental:\n:stem:\n\n[[head]]\n== The head\n\n")
                + $"Topfootnote:[Zero.].\n\n{source}\n\nLast.\n\n" + (file.EndsWith(".md") ? "[r]: https://a.org\n[^1]: One.\n[^2]: Two." : ""), file, width);
            var first = source.TrimStart('*', ' ', '|', '=', '\n', '[', 'h', 'e', 'r', ']')[..2].Trim('\'');
            var words = Preview(window).GetVisualDescendants().OfType<TextBlock>().First(t => t.TemplatedParent is null && PageSpelling.ShownText(t).Contains(first + (first == "It" ? "’s" : "")));
            double Y(string text) => Text(window, text).TranslatePoint(default, window)!.Value.Y;
            var (page, last) = (Lines(words), Y("Last."));
            if (page[0].StartsWith("• ")) page[0] = page[0][2..];
            var r = words.TextLayout.HitTestTextPosition(PageSpelling.ShownText(words).StartsWith("• ") ? 2 : 0);
            Click(window, words, new Point(r.X + 1, r.Center.Y));
            var editor = Editor(window)!;
            editor.CaretOffset = 0;
            PumpRender(window);

            if (!source.StartsWith("[[")) // there the caret is at the anchor
            {
                Assert.Equal(page, Lines(editor));
                Assert.Equal(last, Y("Last."));
            }
            editor.SelectAll();
            PumpRender(window);
            string Letters(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c))).Replace("'", "’"); // one for one, as on the page here too
            Assert.Equal(Letters(editor.Text), Letters(string.Concat(Lines(editor))));
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "Ab *bold* _it_ `co` a (https://a.org/x[link]), H~2~O un**beli**ev [.red]#hi# <<id,lab>>.\nSecond *line*\nthird.")]
    [InlineData("doc.md", "Ab **bold** `co` a ([link](https://a.org/x)), ***both***.\nSecond **line**\nthird.")]
    [InlineData("doc.adoc", "== Ab *bold* and https://a.org[link] end")]
    [InlineData("doc.adoc", "* Ab *bold* and https://a.org[link] end")]
    [InlineData("doc.adoc", "|===\n|one |Ab *bold* and https://a.org[link] end\nand _more_ here\n|===")]
    [InlineData("doc.md", "| one | x |\n|---|---|\n| y | Ab **bold** and [link](https://a.org) end |")]
    [InlineData("doc.adoc", "Ab *bold*\r\nnext _line_ here\r\nlast.")]
    public void ClickOnACharacter_PutsTheCaretBeforeIt(string file, string source)
    {
        var (window, _) = OpenPage($"Top.\n\n{source}\n", file);
        var shown = PageSpelling.ShownText(Text(window, "Ab"));
        for (var i = shown.IndexOf("Ab", StringComparison.Ordinal); i < shown.Length; i++)
        {
            var editor = OpenAt(window, "Ab", i);
            var rest = editor.Text[editor.CaretOffset..].ReplaceLineEndings(" ");
            Assert.True(rest.StartsWith(shown[i]), $"character {i} of \"{shown}\" opened before \"{rest}\"");
            Press(window, Key.Escape);
        }
    }

    /// <summary>What comes before a word is longer or shorter in the source than on the page, or drawn.</summary>
    [AvaloniaTheory]
    [InlineData("doc.adoc", "Ab {app} {app}, *here* on")]
    [InlineData("doc.adoc", "* Ab {app} {app}, *here* on")]
    [InlineData("doc.adoc", "* [ ] Ab {app} {app}, *here* on")]
    [InlineData("doc.adoc", "1. x\n2. Ab {app} {app}, *here* on")]
    [InlineData("doc.adoc", "|===\n|one |Ab {app} {app}, *here* on\n|===")]
    [InlineData("doc.adoc", "Ab -- c... (C)footnote:[A long note.] [[x]]stem:[x^2] kbd:[A] +\nand {app} *here* on")]
    [InlineData("doc.adoc", "Ab {counter:n} {app} *here* on")] // the count is in no attribute: there the run says where
    [InlineData("doc.md", "> Ab \\* &amp; n[^1]\n> ![p](none.png) [*l*](u) *here* on\n\n[^1]: A long note.")]
    public void ClickPastReplacedText_PutsTheCaretWhereClicked(string file, string source)
    {
        var (window, _) = OpenPage($"{(file == "doc.md" ? "" : ":app: Ascolotl\n:experimental:\n\n")}Top.\n\n{source}\n", file);
        foreach (var (word, at) in new[] { ("here", 0), ("here", 2), ("on", 1), ("Ab", 1) })
        {
            if (source.Contains("counter") && word != "Ab") continue;
            var editor = OpenAt(window, "Ab", PageSpelling.ShownText(Text(window, "Ab")).LastIndexOf(word, StringComparison.Ordinal) + at);
            Assert.Equal(editor.Text.LastIndexOf(word, StringComparison.Ordinal) + at, editor.CaretOffset);
            Press(window, Key.Escape);
        }
    }

    /// <summary>An empty value before a line break: the join is where the line ends in the source.</summary>
    [Fact]
    public void AValue_LeavesTheLinesJoinedWhereTheyEnd() =>
        Assert.Equal("a›‹ ›‹b ›Ascolotl‹ c", Shown("a{no}\n{no}b\r\n{app}\nc", markdown: false));

    /// <summary>The words before an escaped mark are words, though the parser places them a column late.</summary>
    [Fact]
    public void AnEscapedMark_LeavesTheWordsBeforeItAlone() =>
        Assert.Equal("Some words ›‹*not bold* here", Shown("Some words \\*not bold* here", markdown: false));

    [AvaloniaFact]
    public void ReplacedText_ShowsAsWritten_AtTheCaret_AndInTheSelection()
    {
        var (window, _) = OpenPage(":app: Ascolotl\n\nIt's {app} -- {app}footnote:[A *note*.] end.\n");
        var editor = OpenAt(window, "It’s");
        string Shown(string before, int past = 0)
        {
            editor.CaretOffset = editor.Text.IndexOf(before, StringComparison.Ordinal) + past;
            PumpRender(window);
            return Lines(editor).Single().Replace("\u2009", " ").Replace("\u200B", "");
        }
        Assert.Equal("It’s Ascolotl — Ascolotl[1] end.", Shown("It's"));
        Assert.Equal("It’s Ascolotl — Ascolotl[1] end.", Shown("s {", 0)); // one character for one: the words stay still
        Assert.Equal("It’s {app} — Ascolotl[1] end.", Shown("{app}"));
        Assert.Equal("It’s {app} — Ascolotl[1] end.", Shown("{app}", 2));
        Assert.Equal("It’s Ascolotl -- Ascolotl[1] end.", Shown("-- ", 1));
        Assert.Equal("It’s Ascolotl — {app}footnote:[A *note*.] end.", Shown("footnote"));
        Assert.Equal("It’s Ascolotl — Ascolotlfootnote:[A *note*.] end.", Shown("note*", 2));
        Assert.Equal("It’s Ascolotl — Ascolotl[1] end.", Shown("end"));
        editor.SelectAll();
        PumpRender(window);
        Assert.Equal(editor.Text, Lines(editor).Single().Replace("’", "'"));
    }

    [AvaloniaFact]
    public void Arrows_StopOnBothSidesOfReplacedText()
    {
        var (window, _) = OpenPage(":app: Ascolotl\n\na {app} -- it's [[x]]b (C).\n");
        var editor = OpenAt(window, "Ascolotl");
        editor.CaretOffset = 0;
        PumpRender(window);
        for (var i = 0; i < editor.Text.Length; i++)
        {
            Assert.Equal(i, editor.CaretOffset);
            Press(window, Key.Right);
        }
        for (var i = editor.Text.Length; i > 0; i--)
        {
            Assert.Equal(i, editor.CaretOffset);
            Press(window, Key.Left);
        }
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "Firstfootnote:[One.].\n\nSecondfootnote:[Two.] text.\n", "footnote:[New.]", "Second[2] text.", "xSecond[2][3] text.")]
    [InlineData("doc.md", "First[^a].\n\nSecond[^b] text.\n\n[^a]: One.\n[^b]: Two.\n", ", [^a]", "Second[2] text.", "xSecond[2], [1] text.")]
    public void AFootnoteTyped_GetsItsNumber_WhenThePageIsDrawnAgain(string file, string source, string note, string before, string after)
    {
        var (window, _) = OpenPage(source, file);
        var editor = OpenAt(window, "Second");
        Assert.Equal(before, Lines(editor).Single());
        editor.Document.Insert(editor.Text.IndexOf(" text", StringComparison.Ordinal), note);
        editor.Document.Insert(0, "x");
        editor.CaretOffset = 0;
        PumpRender(window);
        Assert.Same(editor, Editor(window));
        Assert.Equal(after, Lines(editor).Single());
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "A stem:[\\frac{a}{b}] and image:pic.png[Pic,60] end.")]
    [InlineData("doc.md", "A ![Pic](pic.png) end.")]
    public void PicturesAndFormulas_AreDrawnInTheOpenText_AndMoveNothing(string file, string source)
    {
        var folder = Directory.CreateTempSubdirectory("ascolotl-live-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "pic.png"), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
            var (window, vm) = OpenPage($"Top.\n\n{source}\n\nLast.\n", Path.Combine(folder, file));
            List<Control> On(Visual text) => [.. text.GetVisualDescendants().OfType<Control>().Where(c => c is Image || c.GetType().Name == "StemControl")];
            for (var i = 0; i < 100 && !On(Text(window, "A ")).Any(c => c is Image); i++) // read on another thread
            {
                Thread.Sleep(20);
                PumpRender(window);
            }
            var shown = On(Text(window, "A ")).Count;
            Assert.Equal(file == "doc.md" ? 1 : 2, shown);
            double Y(string text) => Text(window, text).TranslatePoint(default, window)!.Value.Y;
            var last = Y("Last.");
            var editor = OpenAt(window, "A ");
            List<Control> Drawn() => On(editor.TextArea.TextView);
            var pictures = Drawn();
            Assert.Equal(shown, pictures.Count);
            Assert.Equal(last, Y("Last."), 1.0);

            // The same ones after typing beside them; as written at the caret, and back.
            window.KeyTextInput("x");
            PumpRender(window);
            Assert.Equal(pictures, Drawn());
            editor.CaretOffset = editor.Text.IndexOf("pic.png", StringComparison.Ordinal);
            PumpRender(window);
            Assert.Equal(shown - 1, Drawn().Count);
            Assert.Contains("pic.png", Lines(editor).Single());
            editor.CaretOffset = 0;
            PumpRender(window);
            Assert.Equal(pictures, Drawn());
            Press(window, Key.Escape);
            Assert.Equal(shown, On(Text(window, "A ")).Count);
            window.Close();
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [AvaloniaFact]
    public void ClickPastTheEndOfALine_PutsTheCaretThere()
    {
        var (window, _) = OpenPage("Ab words that are *enough* to wrap onto a second line of it, or a third.\n", width: 400);
        var lines = Lines(Text(window, "Ab"));
        Assert.True(lines.Count > 1);
        for (var i = 0; i < lines.Count; i++)
        {
            var text = Text(window, "Ab");
            Click(window, text, new Point(text.Bounds.Width - 1, text.TextLayout.TextLines.Take(i).Sum(l => l.Height) + 4));
            var editor = Editor(window)!;
            Assert.EndsWith(lines[i], editor.Text[..editor.CaretOffset].Replace("*", ""));
            Press(window, Key.Escape);
        }
    }

    [AvaloniaFact]
    public void Marks_ShowAtTheCaret_AndInTheSelection()
    {
        var (window, _) = OpenPage("A *bold _both_* and `code`.\n");
        var editor = OpenAt(window, "A bold");
        string Shown(int caret)
        {
            editor.CaretOffset = caret;
            PumpRender(window);
            return Lines(editor).Single();
        }
        Assert.Equal("A bold both and code.", Shown(0));
        Assert.Equal("A bold both and code.", Shown(1));
        Assert.Equal("A *bold both* and code.", Shown(2));
        Assert.Equal("A *bold both* and code.", Shown(5));
        Assert.Equal("A *bold _both_* and code.", Shown(10));
        Assert.Equal("A *bold _both_* and code.", Shown(editor.Text.IndexOf(" and", StringComparison.Ordinal) - 1));
        Assert.Equal("A bold both and code.", Shown(editor.Text.IndexOf("and", StringComparison.Ordinal)));
        Assert.Equal("A bold both and `code`.", Shown(editor.Text.Length - 1));

        editor.SelectAll(); // the caret stays where it is
        PumpRender(window);
        Assert.Equal("A *bold _both_* and `code`.", Lines(editor).Single());
        editor.Select(0, 4);
        PumpRender(window);
        Assert.Equal("A *bold both* and code.", Lines(editor).Single());
        Assert.Equal("A *b", editor.SelectedText);
    }

    [AvaloniaFact]
    public void Marks_StayAsTheyAre_UnderAPressedButton()
    {
        var (window, _) = OpenPage("A *bold* word.\n");
        var editor = OpenAt(window, "A bold");
        Point At(int offset) => editor.TextArea.TextView.TranslatePoint(
            editor.TextArea.TextView.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(offset)), VisualYPosition.LineMiddle), window)!.Value;
        var (from, to) = (At(5) + new Point(1, 0), At(11) + new Point(1, 0));

        window.MouseDown(from, MouseButton.Left);
        PumpRender(window);
        Assert.Equal(5, editor.CaretOffset);
        Assert.Equal("A bold word.", Lines(editor).Single());
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        PumpRender(window);
        Assert.Equal("A bold word.", Lines(editor).Single());
        window.MouseUp(to, MouseButton.Left);
        PumpRender(window);

        Assert.Equal("ld* wo", editor.SelectedText);
        Assert.Equal("A *bold* word.", Lines(editor).Single());
    }

    [AvaloniaFact]
    public void Arrows_StopOnBothSidesOfEveryMark()
    {
        var (window, _) = OpenPage("A *b* c\nd `e`.\n");
        var editor = OpenAt(window, "A b");
        for (var i = 0; i < editor.Text.Length; i++)
        {
            Assert.Equal(i, editor.CaretOffset);
            Press(window, Key.Right);
        }
        for (var i = editor.Text.Length; i > 0; i--)
        {
            Assert.Equal(i, editor.CaretOffset);
            Press(window, Key.Left);
        }
        Assert.Equal(0, editor.CaretOffset);
    }

    [AvaloniaFact]
    public void TypedMarks_TakeTheirLook_AndHideBehindTheCaret()
    {
        var (window, vm) = OpenPage("Some text\nhere.\n");
        var editor = OpenAt(window, "Some");
        foreach (var c in "*New* ")
        {
            window.KeyTextInput(c.ToString());
            PumpRender(window);
        }
        Assert.Equal("New Some text here.", Lines(editor).Single());
        Press(window, Key.Enter, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        Assert.Equal("*New* Some text\nhere.\n", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaTheory]
    [InlineData("[subs=none]\nA *star* here\nand there.\n", "A *star* here and there.")]
    [InlineData("[%hardbreaks]\nA *star* here\nand there.\n", "A star here|and there.")]
    public void Text_ThatThePageShowsAnotherWay_OpensThatWay(string source, string expected)
    {
        var (window, _) = OpenPage("Top.\n\n" + source);
        Assert.Equal(expected, string.Join('|', Lines(OpenAt(window, "here"))));
    }

    // Past some length the editor asks no generator: the next line can't be joined.
    [AvaloniaFact]
    public void ALineAfterAVeryLongOne_StaysApart()
    {
        var source = string.Concat(Enumerable.Repeat("word ", VisualLine.LENGTH_LIMIT / 5 + 1)) + "end.\nThe next *line*. <<id,\nhere>> it ends.";
        var (window, _) = OpenPage(source + "\n");
        var lines = Lines(OpenAt(window, "The next line."));
        Assert.EndsWith("word end.", lines[^2]);
        Assert.Equal("The next line. here it ends.", lines[^1]);
    }

    [AvaloniaFact]
    public void AVeryLongLine_GoesOnFromTheOneAbove()
    {
        var (window, _) = OpenPage("A *short* line.\n" + string.Concat(Enumerable.Repeat("word ", VisualLine.LENGTH_LIMIT / 5 + 1)) + "*end*\nand more.\n");
        var lines = Lines(OpenAt(window, "A short"));
        Assert.StartsWith("A short line. word word", lines[0]);
        Assert.EndsWith("word end and more.", lines[^1]);
    }

    [AvaloniaTheory]
    [InlineData("a <<id,\nhere>> b", "a here b")]
    [InlineData("a <<id,\r\nhere>> b", "a here b")]
    [InlineData("* a\n* *c* <<id,\n  here>> b\n* d", "c here b")]
    [InlineData("____\n*c* <<id,\nhere>> b\n____", "c here b")]
    public void AMarkOverTwoLines_IsHiddenWhereTheyAreOne(string source, string expected)
    {
        var (window, _) = OpenPage($"Top.\n\n{source}\n");
        var editor = OpenAt(window, "here");
        editor.CaretOffset = editor.Document.TextLength;
        window.UpdateLayout();
        Assert.Equal(expected, string.Join('|', Lines(editor)));
    }

    [AvaloniaTheory]
    [InlineData("[%hardbreaks]\nhere\nand there", "x <<id,\ny>> ", "x <<id,|y>> here|and there")]
    [InlineData("here\nand there", "x <<id,\ry>> ", "x <<id,|y>> here and there")]
    public void AMarkTypedOverTwoLines_ThatStayApart_Shows(string source, string typed, string expected)
    {
        var (window, _) = OpenPage($"Top.\n\n{source}\n");
        var editor = OpenAt(window, "here");
        editor.Document.Insert(0, typed);
        editor.CaretOffset = editor.Document.TextLength;
        PumpRender(window);
        Assert.Equal(expected, string.Join('|', Lines(editor)));
    }

    // ── Typing is the edit ──

    private static RawInputModifiers Command => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static string Source(MainWindowViewModel vm) => vm.SelectedDocument!.SourceText;

    private static void Type(Window window, string text)
    {
        foreach (var c in text) window.KeyTextInput(c.ToString());
        PumpRender(window);
    }

    /// <summary>The words of every block on the page, the open one's as its editor has them.</summary>
    private static List<string> Page(Window window) =>
        [.. Preview(window).GetVisualDescendants().OfType<Control>().Where(c => c is TextBlock or TextEditor && c.IsEffectivelyVisible
                && c.FindAncestorOfType<TextEditor>() is null && c.FindAncestorOfType<ScrollViewer>() is { Name: "PreviewScroll" })
            .Select(c => c is TextEditor e ? e.Text.Trim() : PageSpelling.ShownText((TextBlock)c).Trim()).Where(t => t != "")];

    [AvaloniaTheory]
    [InlineData("doc.adoc", "\n")]
    [InlineData("doc.adoc", "\r\n")]
    [InlineData("doc.md", "\n")]
    public void Typing_GoesIntoTheDocument_AndTheTextStaysOpen(string file, string newLine)
    {
        var (window, vm) = OpenPage(string.Join(newLine, "One.", "", "Two.", "", "Three.", ""), file);
        var (above, below) = (Text(window, "One"), Text(window, "Three"));
        var editor = OpenAt(window, "Two", 3);
        Type(window, " and more");
        Assert.Equal(string.Join(newLine, "One.", "", "Two and more.", "", "Three.", ""), Source(vm));
        Assert.Same(editor, Editor(window));
        Assert.True(editor.TextArea.IsKeyboardFocusWithin);
        Assert.Equal("Two and more".Length, editor.CaretOffset);
        Assert.Equal((above, below), (Text(window, "One"), Text(window, "Three"))); // the blocks around it are not drawn again
        Assert.Equal(CommandKey.Text(Ascolotl.Core.Resources.Strings.StatusEditingText), vm.StatusText);
        Assert.True(vm.SelectedDocument!.IsDirty);

        Press(window, Key.Escape);
        Assert.Null(Editor(window));
        Assert.Equal(["One.", "Two and more.", "Three."], Page(window));
    }

    [AvaloniaFact]
    public void AnOpenText_HasNoFrame_AndABlockOfSourceHas()
    {
        var (window, vm) = OpenPage("One.\n\n----\ncode\n----\n\n====\nAn example.\n\n....\nliteral\n....\n====\n");
        Assert.Equal(Text(window, "One").TranslatePoint(default, window)!.Value.X, OpenAt(window, "One").TextArea.TextView.TranslatePoint(default, window)!.Value.X);
        Assert.Equal((true, false), (vm.InPlaceEditOpen, vm.SourceBoxOpen));
        OpenAt(window, "An example");
        Assert.False(vm.SourceBoxOpen);
        foreach (var words in new[] { "code", "literal" })
        {
            var editor = OpenAt(window, words);
            Assert.True(vm.SourceBoxOpen);
            var before = Source(vm);
            editor.Document.Insert(editor.Text.IndexOf(words, StringComparison.Ordinal), "x");
            PumpRender(window);
            Assert.Equal(before, Source(vm)); // not before it is applied
            Press(window, Key.Escape);
            Assert.Equal(before, Source(vm));
        }
    }

    [AvaloniaFact]
    public void Undo_TakesBackWhatWasTyped_InTheOpenText_AndWhatWasBefore()
    {
        var (window, vm) = OpenPage("One.\n\nTwo.\n\nThree.\n");
        var editor = OpenAt(window, "One", 3);
        Type(window, "x");
        editor = OpenAt(window, "Three", 5);
        Type(window, "y");
        Assert.Equal("Onex.\n\nTwo.\n\nThreey.\n", Source(vm));

        Press(window, Key.Z, Command);
        Assert.Equal("Onex.\n\nTwo.\n\nThree.\n", Source(vm));
        Assert.Equal(("Three.", 5), (Editor(window)!.Text.Trim(), Editor(window)!.CaretOffset));
        Press(window, Key.Z, Command); // in another block: the open one stays
        Assert.Equal("One.\n\nTwo.\n\nThree.\n", Source(vm));
        Assert.Equal("Three.", Editor(window)!.Text.Trim());
        Assert.Equal(["One.", "Two.", "Three."], Page(window));
        Assert.False(vm.SelectedDocument!.IsDirty);

        Press(window, Key.Y, Command);
        Press(window, Key.Z, Command | RawInputModifiers.Shift);
        Assert.Equal("Onex.\n\nTwo.\n\nThreey.\n", Source(vm));
        Assert.Equal(("Threey.", 6), (Editor(window)!.Text.Trim(), Editor(window)!.CaretOffset));
        Type(window, "z"); // and typing goes on where it was
        Assert.Equal("Onex.\n\nTwo.\n\nThreeyz.\n", Source(vm));
    }

    [AvaloniaFact]
    public void Undo_OfASplitAndOfANewParagraph_GoesBackToTheTextBefore()
    {
        var (window, vm) = OpenPage("One two.\n\nEnd.\n");
        OpenAt(window, "One", 4);
        Press(window, Key.Enter);
        Assert.Equal("One\n\ntwo.\n\nEnd.\n", Source(vm));
        Press(window, Key.Z, Command);
        Assert.Equal("One two.\n\nEnd.\n", Source(vm));
        Assert.Equal("One two.", Editor(window)!.Text.Trim());

        Press(window, Key.End);
        Press(window, Key.Enter);
        Type(window, "N");
        Assert.Equal("One two.\n\nN\n\nEnd.\n", Source(vm));
        Press(window, Key.Z, Command);
        Assert.Equal("One two.\n\nEnd.\n", Source(vm));
        Assert.Equal(("One two.", 8), (Editor(window)!.Text.Trim(), Editor(window)!.CaretOffset));
        Assert.Equal(["One two.", "End."], Page(window));
    }

    // ── The caret's place, for the outline and the status bar ──

    private const string Sections = "= Doc\n\n== One\n\nFirst *words*.\n\n== Two\n\nMore.\nAnd more.\n\n|===\n| a | b\n|===\n\n== Three\n\n----\ncode\n----\n\nEnd.\n";

    private static TextEditor SourceOf(Window window) =>
        window.GetVisualDescendants().OfType<SourceEditorView>().Single().FindControl<TextEditor>("Editor")!;

    /// <summary>The line the document says the caret is in, its text left of the caret, and the section the outline marks.</summary>
    private static (int Line, string Left, string? Section) CaretPlace(Window window)
    {
        var vm = (MainWindowViewModel)window.DataContext!;
        var doc = vm.SelectedDocument!;
        Assert.Same(vm.ActiveOutlineItem, window.FindControl<ListBox>("OutlineList")!.SelectedItem);
        return (doc.CursorLine, doc.SourceText.Split('\n')[doc.CursorLine - 1][..(doc.CursorColumn - 1)], vm.ActiveOutlineItem?.Title);
    }

    [AvaloniaTheory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void TheCaretsPlace_IsWhereOneTypesOnThePage(string newLine)
    {
        var (window, _) = OpenPage(Sections.Replace("\n", newLine));
        OpenAt(window, "More", 2);
        Assert.Equal((9, "Mo", "Two"), CaretPlace(window));
        window.KeyTextInput("x"); // before the pause that writes it
        Assert.Equal(4, ((MainWindowViewModel)window.DataContext!).SelectedDocument!.CursorColumn);
        Press(window, Key.End);
        Assert.Equal((10, "And more.", "Two"), CaretPlace(window));
        OpenAt(window, "First", 8);
        Assert.Equal((5, "First *wo", "One"), CaretPlace(window));
        OpenAt(window, "b");
        Assert.Equal((13, "| a | ", "Two"), CaretPlace(window));
        OpenAt(window, "code", 2);
        Assert.Equal("Three", CaretPlace(window).Section);
    }

    /// <summary>The source's caret moves along with what is written above it: that is not where one types.</summary>
    [AvaloniaFact]
    public void TheCaretsPlace_StaysOnThePage_WhenTheSourcesCaretMovesAlong()
    {
        var plain = Sections.Replace("*words*", "words");
        var (window, vm) = OpenPage(plain);
        SourceOf(window).CaretOffset = plain.Length;
        PumpRender(window);
        Assert.Equal("Three", CaretPlace(window).Section);

        OpenAt(window, "First", 5);
        Press(window, Key.Enter);
        Assert.Equal((7, "", "One"), CaretPlace(window));
        Type(window, "y");
        Assert.Equal((7, "y", "One"), CaretPlace(window));
        Press(window, Key.Z, Command);
        Assert.Equal((7, "", "One"), CaretPlace(window));
        Press(window, Key.Z, Command);
        Assert.Equal(plain, Source(vm));
        Assert.Equal((5, "First ", "One"), CaretPlace(window));

        Press(window, Key.Enter, RawInputModifiers.Shift); // a line more, the text still open
        Assert.Equal((6, "", "One"), CaretPlace(window));
        Press(window, Key.Escape);
        Assert.Null(Editor(window));
        Press(window, Key.Z, Command);
        Assert.Equal(plain, Source(vm));
        Assert.Equal("One", CaretPlace(window).Section);
    }

    [AvaloniaFact]
    public void TheCaretsPlace_IsTheSourcesAgain_InATabShownAnew()
    {
        var (window, vm) = OpenPage(Sections);
        var first = vm.SelectedDocument!;
        OpenAt(window, "More", 2);
        vm.NewDocumentCommand.Execute(null);
        PumpRender(window);
        vm.SelectedDocument = first;
        PumpRender(window);
        Assert.Equal(SourceOf(window).TextArea.Caret.Line, CaretPlace(window).Line);
    }

    [AvaloniaFact]
    public void TheCaretsPlace_InSplit_IsThatOfTheSideWithTheKeyboard()
    {
        var (window, vm) = OpenPage(Sections);
        OpenAt(window, "First", 5);
        vm.EditorMode = EditorMode.Split; // the text stays open
        PumpRender(window);
        Assert.Equal((5, "First", "One"), CaretPlace(window));
        Type(window, "y");
        Assert.Equal((5, "Firsty", "One"), CaretPlace(window));

        var source = SourceOf(window);
        source.CaretOffset = Source(vm).IndexOf("End.", StringComparison.Ordinal);
        source.TextArea.Focus();
        PumpRender(window);
        Assert.Equal((22, "", "Three"), CaretPlace(window));
        OpenAt(window, "More", 1);
        Assert.Equal((9, "M", "Two"), CaretPlace(window));
        source.TextArea.Focus();
        PumpRender(window);
        Assert.Equal((22, "", "Three"), CaretPlace(window));

        OpenAt(window, "More", 1);
        vm.EditorMode = EditorMode.Source;
        PumpRender(window);
        Assert.Equal(source.TextArea.Caret.Line, CaretPlace(window).Line);
    }

    [AvaloniaFact]
    public void TheCaretsPlace_GoesDown_WithLinesAddedAboveTheOpenText()
    {
        var (window, vm) = OpenPage(Sections);
        OpenAt(window, "More", 2);
        vm.SelectedDocument!.SourceText = Sections.Replace("First", "New.\n\nFirst");
        PumpRender(window);
        Assert.Equal((11, "Mo", "Two"), CaretPlace(window));

        vm.GoToLineCommand.Execute(null); // +10 counts from there
        PumpRender(window);
        var dialog = Assert.Single(window.OwnedWindows.OfType<GoToLineDialog>());
        Assert.Equal("11", dialog.FindControl<TextBox>("LineBox")!.Text);
        dialog.Close();
    }

    /// <summary>In Split a click that opens nothing takes the source there, and the document's cursor with it.</summary>
    [AvaloniaFact]
    public void TheCaretsPlace_FollowsAClickBesideTheTexts_InSplit()
    {
        var (window, vm) = OpenPage(Sections + string.Concat(Enumerable.Repeat("\nSome words.\n", 60)));
        vm.EditorMode = EditorMode.Split;
        PumpRender(window);
        var source = SourceOf(window);
        var scroll = source.GetVisualDescendants().OfType<ScrollViewer>().First();
        foreach (var y in new[] { 100, 0 }) // the page goes along, and knows the source's lines from then on
        {
            scroll.Offset = new(0, y);
            PumpRender(window);
        }
        OpenAt(window, "First", 5);
        Press(window, Key.Escape);
        Assert.Equal((5, "First", "One"), CaretPlace(window));

        Click(window, Text(window, "Three"), new Point(5, -4));
        Assert.Null(Editor(window));
        Assert.Equal(source.TextArea.Caret.Line, vm.SelectedDocument!.CursorLine);
        Assert.NotEqual("One", CaretPlace(window).Section);
    }

    [AvaloniaFact]
    public void TheCaretsPlace_GoesWithTheOutline_AndComesBackWithAClick()
    {
        var (window, vm) = OpenPage(Sections);
        OpenAt(window, "First", 5);
        vm.NavigateToOutlineItemCommand.Execute(vm.OutlineItems.Single(i => i.Title == "Three"));
        PumpRender(window);
        Assert.Equal((16, "", "Three"), CaretPlace(window));
        OpenAt(window, "First", 5);
        Assert.Equal((5, "First", "One"), CaretPlace(window));
    }

    /// <summary>What is typed makes the text another kind of block: it looks so at the next pause, the caret where it was.</summary>
    [AvaloniaTheory]
    [InlineData("doc.adoc", "== ")]
    [InlineData("doc.adoc", "* ")]
    [InlineData("doc.adoc", "NOTE: ")]
    [InlineData("doc.md", "## ")]
    [InlineData("doc.md", "- ")]
    [InlineData("doc.md", "> ")]
    public void TypingAMarkerThatChangesTheBlock_GoesOnInTheNewOne(string file, string marker)
    {
        var (window, vm) = OpenPage("Top.\n\nWords.\n\nEnd.\n", file);
        var size = OpenAt(window, "Words").FontSize;
        Type(window, marker);
        Assert.Equal($"Top.\n\n{marker}Words.\n\nEnd.\n", Source(vm));
        var editor = Editor(window)!;
        Assert.Equal(("Words.", 0), (editor.Text, editor.CaretOffset)); // the marker is on the page, not in the text
        Assert.Equal(marker.StartsWith('=') || marker.StartsWith('#'), editor.FontSize > size);
        Type(window, "a ");
        Assert.Equal($"Top.\n\n{marker}a Words.\n\nEnd.\n", Source(vm));
        Assert.Equal("a Words.", Editor(window)!.Text);
        Press(window, Key.Escape);
        var (fresh, _) = OpenPage(Source(vm), file);
        Assert.Equal(Page(fresh), Page(window));
    }

    // ── One text at a time ──

    /// <summary>A click in the text holding <paramref name="words"/>, <paramref name="at"/> characters into them.</summary>
    private static TextEditor OpenWords(Window window, string words, int at = 0) =>
        OpenAt(window, words, PageSpelling.ShownText(Text(window, words)).IndexOf(words, StringComparison.Ordinal) + at);

    /// <summary>Opens the text holding <paramref name="words"/> with the caret before its character <paramref name="at"/>, then strikes
    /// <paramref name="keys"/>: a key's name, S- before it with Shift, or a ' and what is typed. The caret is | in the open text after.</summary>
    private static (string Source, string? Open) Strike(string file, string source, string words, int at, string keys)
    {
        var (window, vm) = OpenPage(source, file);
        OpenWords(window, words, at);
        foreach (var key in keys.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (key[0] == '\'') Type(window, key[1..].Replace('_', ' '));
            else Press(window, Enum.Parse<Key>(key.Replace("S-", "")), key.StartsWith("S-") ? RawInputModifiers.Shift : RawInputModifiers.None);
        var open = Editor(window) is { } editor ? editor.Text.Insert(editor.CaretOffset, "|") : null;
        // Typed in or not, the page is the one the document opened anew has.
        Press(window, Key.Escape);
        var (fresh, _) = OpenPage(Source(vm), file);
        Assert.Equal(Page(fresh), Page(window));
        return (Source(vm), open);
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "* one two\n* b\n", "one two", "one two")]
    [InlineData("doc.adoc", "* a\n** [x] one two\n* b\n", "one two", "one two")]
    [InlineData("doc.adoc", "* a\n+\none two\n", "one two", "one two")]
    [InlineData("doc.adoc", "NOTE: one two\n", "one two", "one two")]
    [InlineData("doc.adoc", "[NOTE]\n====\nAbove.\n\none two\n====\n", "one two", "one two")]
    [InlineData("doc.adoc", "[quote, Someone]\n____\none two\n\nMore.\n____\n", "one two", "one two")]
    [InlineData("doc.adoc", ".Title\n====\none two\n\n* b\n====\n", "one two", "one two")]
    [InlineData("doc.adoc", "****\n.Title\none two\n****\n", "one two", "one two")]
    [InlineData("doc.adoc", "== one two\n\nText.\n", "one two", "one two")]
    [InlineData("doc.md", "1. a\n2. one two\n   - [ ] b\n", "one two", "one two")]
    [InlineData("doc.md", "> Above.\n>\n> one two\n", "one two", "one two")]
    [InlineData("doc.md", "> - a\n> - one two\n>   more\n", "one two", "one two\n>   more")]
    [InlineData("doc.md", "one two\n===\n\nText.\n", "one two", "one two")]
    public void OneText_OpensAlone_WithoutItsMarker(string file, string source, string words, string text)
    {
        var (window, vm) = OpenPage("Top.\n\n" + source, file);
        var before = Page(window);
        var place = Text(window, words).TextLayout.HitTestTextPosition(Text(window, words).TextLayout.TextLines[0].FirstTextSourceIndex);
        var lines = Lines(Text(window, words));
        var y = Text(window, words).TranslatePoint(place.Position, window)!.Value.Y;
        var editor = OpenWords(window, words);
        Assert.Equal((text, 0), (editor.Text, editor.CaretOffset));
        Assert.Equal(y, editor.TextArea.TextView.TranslatePoint(default, window)!.Value.Y, 1.0);
        Assert.Equal(lines.Count, Lines(editor).Count);
        Type(window, "x");
        Assert.Equal("Top.\n\n" + source.Replace("one two", "xone two"), Source(vm));
        Press(window, Key.Escape);
        Assert.Equal(before.Select(b => b.Replace("one two", "xone two")), Page(window));
    }

    [AvaloniaTheory]
    // Enter in an item: two of them; after it a new one; in a new one it leaves the list.
    [InlineData("doc.adoc", "* one two\n* b\n", "one two", 4, "Enter", "* one\n* two\n* b\n", "|two")]
    [InlineData("doc.adoc", "* one\n* b\n", "one", 0, "End Enter 'x_y Enter 'z", "* one\n* x y\n* z\n* b\n", "z|")]
    [InlineData("doc.adoc", "* one\n** two\n", "two", 0, "End Enter Enter 'x", "* one\n** two\n* x\n", "x|")]
    [InlineData("doc.adoc", "* one\n* b\n", "one", 0, "End Enter Enter 'x", "* one\n\nx\n\n* b\n", "x|")]
    [InlineData("doc.adoc", "* [x] one\n", "one", 0, "End Enter 'x", "* [x] one\n* [ ] x\n", "x|")]
    [InlineData("doc.md", "1. one\n2. b\n", "one", 0, "End Enter 'x", "1. one\n2. x\n2. b\n", "x|")]
    [InlineData("doc.md", "- one\n  - two\n", "two", 0, "End Enter Enter Enter 'x", "- one\n  - two\n\nx\n", "x|")]
    // Tab and Shift+Tab, the caret where it was.
    [InlineData("doc.adoc", "* a\n* one\n* b\n", "one", 1, "Tab", "* a\n** one\n* b\n", "o|ne")]
    [InlineData("doc.adoc", "* a\n** one\n* b\n", "one", 1, "S-Tab 'x", "* a\n* oxne\n* b\n", "ox|ne")]
    [InlineData("doc.md", "- a\n- one\n", "one", 2, "Tab", "- a\n  - one\n", "on|e")]
    [InlineData("doc.adoc", "* one\n* b\n", "one", 1, "Tab", "* one\n* b\n", "o|ne")] // nothing to go under
    [InlineData("doc.adoc", "* one\n", "one", 0, "End Enter Tab 'x Enter S-Tab 'y", "* one\n** x\n* y\n", "y|")]
    // Backspace at the start: back a level, then out of the list, then onto the text above.
    [InlineData("doc.adoc", "* a\n** one\n", "one", 0, "Home Back", "* a\n* one\n", "|one")]
    [InlineData("doc.adoc", "* a\n* one\n* b\n", "one", 0, "Home Back", "* a\n\none\n\n* b\n", "|one")]
    [InlineData("doc.adoc", "* a\n* one\n* b\n", "one", 0, "Home Back Back", "* aone\n\n* b\n", "a|one")]
    [InlineData("doc.md", "- a\n- one\n", "one", 0, "Home Back", "- a\n\none\n", "|one")]
    [InlineData("doc.adoc", "== one\n\nText.\n", "one", 0, "Home Back", "one\n\nText.\n", "|one")]
    [InlineData("doc.md", "one\n---\n\nText.\n", "one", 0, "Home Back", "one\n\nText.\n", "|one")]
    // A quote and a note.
    [InlineData("doc.md", "> a\n>\n> one two\n", "one two", 4, "Enter", "> a\n>\n> one\n>\n> two\n", "|two")]
    [InlineData("doc.md", "> a\n>\n> one\n", "one", 0, "Home Back", "> aone\n", "a|one")]
    [InlineData("doc.md", "> one\n", "one", 0, "Home Back", "one\n", "|one")]
    [InlineData("doc.md", "> one\n\nEnd.\n", "one", 0, "End Enter Enter 'x", "> one\n\nx\n\nEnd.\n", "x|")]
    [InlineData("doc.adoc", "[NOTE]\n====\none\n====\n\nEnd.\n", "one", 0, "End Enter 'x Enter Enter 'y", "[NOTE]\n====\none\n\nx\n====\n\ny\n\nEnd.\n", "y|")]
    [InlineData("doc.adoc", "NOTE: one\n", "one", 0, "Home Back", "one\n", "|one")]
    [InlineData("doc.adoc", "[quote, Someone]\n____\none\n____\n", "one", 0, "Home Back", "one\n", "|one")]
    [InlineData("doc.adoc", "* a\n+\none two\n", "one two", 4, "Enter", "* a\n+\none\n+\ntwo\n", "|two")]
    // The arrows go from text to text.
    [InlineData("doc.adoc", "* one\n** two\n\nEnd.\n", "one", 0, "Down 'x Down 'y", "* one\n** xtwo\n\nyEnd.\n", "y|End.")]
    [InlineData("doc.md", "> one\n>\n> two\n", "two", 0, "Home Left 'x", "> onex\n>\n> two\n", "onex|")]
    // Escape after Enter: no item, no paragraph.
    [InlineData("doc.adoc", "* one\n* b\n", "one", 0, "End Enter Escape", "* one\n* b\n", null)]
    [InlineData("doc.md", "> one\n", "one", 0, "End Enter Escape", "> one\n", null)]
    // A heading split, and a closed one.
    [InlineData("doc.adoc", "== one two\n", "one two", 4, "Enter", "== one\n\ntwo\n", "|two")]
    [InlineData("doc.md", "## one ##\n\nText.\n", "one", 0, "End Enter 'x", "## one ##\n\nx\n\nText.\n", "x|")]
    [InlineData("doc.md", "one\n---\n\nText.\n", "one", 0, "End Enter 'x", "one\n---\n\nx\n\nText.\n", "x|")]
    // An item emptied goes once left.
    [InlineData("doc.adoc", "* a\n* one\n* b\n", "one", 0, "Home S-End Delete Escape", "* a\n* b\n", null)]
    public void Keys_InOneText(string file, string source, string words, int at, string keys, string expected, string? open)
    {
        foreach (var newLine in new[] { "\n", "\r\n" })
            Assert.Equal((expected, open), Strike(file, source.Replace("\n", newLine), words, at, keys) is var (made, text) ? (made.Replace("\r\n", "\n"), text) : default);
    }

    [AvaloniaTheory]
    [InlineData("doc.md", "> one\n", "> onea\n> b\n")]
    [InlineData("doc.md", "> - one\n", "> - onea\n>   b\n")]
    [InlineData("doc.adoc", "* one\n", "* onea\nb\n")]
    public void PastedLines_StayInTheText(string file, string source, string expected)
    {
        foreach (var mods in new[] { Command, Command | RawInputModifiers.Shift })
        {
            var (window, vm) = OpenPage(source, file);
            OpenWords(window, "one");
            Press(window, Key.End);
            window.Clipboard!.SetTextAsync("a\r\nb").GetAwaiter().GetResult();
            Press(window, Key.V, mods);
            Press(window, Key.Escape);
            Assert.Equal(expected, Source(vm));
        }
    }

    [AvaloniaFact]
    public void Undo_OfEnterAndTabInAList_GoesBackStepByStep()
    {
        var (window, vm) = OpenPage("* one\n* two\n");
        OpenWords(window, "two");
        Press(window, Key.End);
        Press(window, Key.Enter);
        Type(window, "x");
        Press(window, Key.Tab);
        Assert.Equal("* one\n* two\n** x\n", Source(vm));
        Press(window, Key.Z, Command);
        Assert.Equal("* one\n* two\n* x\n", Source(vm));
        Press(window, Key.Z, Command);
        Assert.Equal("* one\n* two\n", Source(vm));
        Assert.Equal(["one", "two"], Page(window).Select(t => t.TrimStart('•', ' ')).Where(t => t != ""));
    }

    [AvaloniaFact]
    public void TypingInAnItem_LeavesTheOthersToEdit()
    {
        var (window, vm) = OpenPage("* one\n** [ ] two\n+\nthree\n* four\n");
        var editor = OpenWords(window, "one");
        Type(window, "some more words, ");
        Assert.Same(editor, Editor(window));
        foreach (var (words, x) in new[] { ("two", "a"), ("three", "b"), ("four", "c") }) // their places in the source moved
        {
            OpenWords(window, words);
            Type(window, x);
        }
        Assert.Equal("* some more words, one\n** [ ] atwo\n+\nbthree\n* cfour\n", Source(vm));
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "* a\n* one\n* b\n", FormatCommand.NumberedList, ". a\n. one\n. b\n")]
    [InlineData("doc.md", "- a\n- one\n  more\n- b\n", FormatCommand.NumberedList, "1. a\n2. one\n   more\n3. b\n")]
    [InlineData("doc.adoc", "* a\n* one\n* b\n", FormatCommand.BulletedList, "* a\n\none\n\n* b\n")]
    [InlineData("doc.adoc", "* a\n* [ ] one\n", FormatCommand.Tick, "* a\n* [x] one\n")]
    [InlineData("doc.md", "> one\n", FormatCommand.Quote, "one\n")]
    [InlineData("doc.adoc", "NOTE: one\n", FormatCommand.Note, "one\n")]
    [InlineData("doc.adoc", "== one\n", FormatCommand.Heading2, "one\n")]
    [InlineData("doc.adoc", "== one\n", FormatCommand.Heading3, "=== one\n")]
    [InlineData("doc.adoc", "== one\n", FormatCommand.BulletedList, "* one\n")]
    [InlineData("doc.md", "> a\n>\n> one\n", FormatCommand.BulletedList, "> a\n>\n> - one\n")]
    [InlineData("doc.adoc", "* one\n", FormatCommand.Bold, "* *one*\n")]
    public void AFormat_ChangesTheMarkerOnThePage(string file, string source, FormatCommand command, string expected)
    {
        var (window, vm) = OpenPage(source, file);
        var editor = OpenWords(window, "one", 1);
        if (command == FormatCommand.Bold) editor.Select(0, 3);
        CompletionController.For(editor)!.Format(command);
        PumpRender(window);
        Assert.Equal(expected, Source(vm));
        Assert.StartsWith("one", Editor(window)!.Text.Trim('*'));
        Press(window, Key.Escape);
        var (fresh, _) = OpenPage(Source(vm), file);
        Assert.Equal(Page(fresh), Page(window));
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "----")]
    [InlineData("doc.adoc", "====")]
    [InlineData("doc.adoc", "|===")]
    [InlineData("doc.adoc", "////")]
    [InlineData("doc.md", "```")]
    public void AFenceNotClosedYet_LeavesTheRestOfThePage(string file, string fence)
    {
        var (window, vm) = OpenPage("Top.\n\nWords.\n\nEnd.\n", file);
        var editor = OpenAt(window, "Words");
        editor.Document.Insert(0, fence + "\n");
        PumpRender(window);
        Assert.Same(editor, Editor(window));
        Assert.Equal(["Top.", fence + "\nWords.", "End."], Page(window));
        editor.Document.Insert(editor.Document.TextLength, "\n" + fence);
        PumpRender(window);
        Press(window, Key.Escape);
        Assert.Equal($"Top.\n\n{fence}\nWords.\n{fence}\n\nEnd.\n", Source(vm));
        Assert.Equal(("Top.", "End."), (Page(window)[0], Page(window)[^1]));
    }

    [AvaloniaFact]
    public void TextEmptied_StaysOpen_AndIsGoneOnceLeft()
    {
        var (window, vm) = OpenPage("Top.\n\nWords.\n\nEnd.\n");
        var editor = OpenAt(window, "Words");
        editor.SelectAll();
        Press(window, Key.Delete);
        Assert.Same(editor, Editor(window));
        Type(window, "New");
        Assert.Equal("Top.\n\nNew\n\nEnd.\n", Source(vm));
        Assert.Equal(["Top.", "New", "End."], Page(window));
        Editor(window)!.SelectAll();
        Press(window, Key.Delete);
        Press(window, Key.Escape);
        Assert.Equal(["Top.", "End."], Page(window));
        Assert.Equal("Top. End.", string.Join(' ', Source(vm).Split('\n', StringSplitOptions.RemoveEmptyEntries)));
    }

    /// <summary>All the text undone or deleted: Enter or a click on the empty page starts it again.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEmptiedPage_CanBeTypedInAgain(bool byKey)
    {
        var (window, vm) = OpenPage("Words.\n");
        OpenAt(window, "Words").SelectAll();
        Press(window, Key.Delete);
        Press(window, Key.Escape);
        Assert.Empty(Page(window));
        if (byKey) Press(window, Key.Enter);
        else Click(window, Preview(window), new Point(300, 200));
        Type(window, "New");
        Assert.Equal("New", Source(vm).Trim());
        Assert.Equal(["New"], Page(window));
    }

    [AvaloniaFact]
    public void TwoBlocksTyped_AreTwoBlocksOnThePage()
    {
        var (window, vm) = OpenPage("Top.\n\nWords.\n\nEnd.\n");
        var editor = OpenAt(window, "Words", 6);
        editor.Document.Insert(6, "\n\nMore.");
        editor.CaretOffset = editor.Document.TextLength;
        PumpRender(window);
        Assert.Equal("More.", Editor(window)!.Text.Trim());
        Assert.Equal(["Top.", "Words.", "More.", "End."], Page(window));
        Type(window, "x");
        Assert.Equal("Top.\n\nWords.\n\nMore.x\n\nEnd.\n", Source(vm));
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "One +\nx two.", 4)] // the space there already
    [InlineData("doc.md", "One \\\nx two.", 4)]
    public void ShiftEnter_BreaksTheLine_OnThePageToo(string file, string expected, int at)
    {
        var (window, vm) = OpenPage("One two.\n", file);
        OpenAt(window, "One", at);
        Press(window, Key.Enter, RawInputModifiers.Shift);
        Type(window, "x ");
        Assert.Equal(expected + "\n", Source(vm));
        Press(window, Key.Escape);
        Assert.Equal(2, Text(window, "One").TextLayout.TextLines.Count);
    }

    [AvaloniaFact]
    public void ShiftEnter_InAHeading_DoesNothing()
    {
        var (window, vm) = OpenPage("== One two\n");
        OpenAt(window, "One", 3);
        Press(window, Key.Enter, RawInputModifiers.Shift);
        Assert.Equal("== One two\n", Source(vm));
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "= My {app} -- *it's* here\n:app: Ascolotl\n\nOne.\n")]
    [InlineData("doc.md", "# My &amp; **it's** here\n\nOne.\n")]
    public void TheTitle_OpensAsThePageShowsIt(string file, string source)
    {
        var (window, vm) = OpenPage(source, file);
        vm.ShowTitleAndToc = true;
        PumpRender(window);
        var page = Lines(Text(window, "My "));
        Assert.Equal(page, Lines(OpenAt(window, "My ")));
    }

    [AvaloniaFact]
    public void TheTitle_IsTypedIn_AndTheBlocksBelowStay()
    {
        var (window, vm) = OpenPage("= My title\n:toc:\n\nOne.\n\nTwo.\n");
        vm.ShowTitleAndToc = true;
        PumpRender(window);
        var one = Text(window, "One");
        var editor = OpenAt(window, "My title", 2);
        Type(window, " new");
        Assert.Equal("= My new title\n:toc:\n\nOne.\n\nTwo.\n", Source(vm));
        Assert.Same(editor, Editor(window));
        Assert.Same(one, Text(window, "One"));
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "|===\n| one | two\n| three | four\n|===\n")]
    [InlineData("doc.md", "| one | two |\n|---|---|\n| three | four |\n")]
    public void ACell_IsTypedIn_AndTheCellsAroundStayToEdit(string file, string table)
    {
        var (window, vm) = OpenPage($"Top.\n\n{table}\nEnd.\n", file);
        var editor = OpenAt(window, "one", 3);
        Type(window, " more words");
        Assert.Same(editor, Editor(window));
        Assert.Contains("| one more words | two", Source(vm));
        OpenAt(window, "two", 3); // its place in the source moved
        Type(window, "x");
        Press(window, Key.Tab);
        Assert.Equal("three", Editor(window)!.Text.Trim());
        Type(window, "y");
        Press(window, Key.Escape);
        Assert.Equal($"Top.\n\n{table}\nEnd.\n".Replace("one", "one more words").Replace("two", "twox").Replace("three", "y"), Source(vm).Replace("threey", "y").Replace("ythree", "y"));
        Assert.Contains("one more words", Page(window));
        Assert.Contains("twox", Page(window));
    }

    /// <summary>A bar ends a cell: one typed or pasted in it is written \|, and the cell stays one.</summary>
    [AvaloniaTheory]
    [InlineData("doc.adoc", "|===\n|one |two\n\n|three |four\n|===\n")]
    [InlineData("doc.md", "| one | two |\n|---|---|\n| three | four |\n")]
    public void ABarTypedInACell_StaysInIt(string file, string table)
    {
        var (window, vm) = OpenPage(table, file);
        var editor = OpenAt(window, "one", 3);
        foreach (var c in "a|b\\|") Type(window, c.ToString());
        Assert.Same(editor, Editor(window));
        editor.SelectedText = "c|d|e"; // as a paste
        PumpRender(window);
        Type(window, "f");
        Assert.Equal(table.Replace("one", "onea\\|b\\|c\\|d\\|ef"), Source(vm));
        Press(window, Key.Escape);
        Assert.Contains("onea|b|c|d|ef", Page(window));
        Assert.Contains("four", Page(window));

        while (vm.SelectedDocument!.SourceText != table)
        {
            var before = Source(vm);
            vm.UndoCommand.Execute(null);
            PumpRender(window);
            Assert.NotEqual(before, Source(vm));
        }
    }

    /// <summary>The \ that keeps a bar in its cell shows at the caret only, as any mark.</summary>
    [AvaloniaTheory]
    [InlineData("doc.adoc", "|===\n|one a\\|b *c\\|d* `e\\|f` |two\n|===\n")]
    [InlineData("doc.md", "| one a\\|b **c\\|d** e\\|f | two |\n|---|---|\n| three | four |\n")]
    public void TheMarkOfABar_ShowsAtTheCaretOnly(string file, string table)
    {
        var (window, vm) = OpenPage(table, file);
        var page = Lines(Text(window, "one"));
        Assert.Contains("a|b c|d e|f", string.Concat(page));
        var editor = OpenAt(window, "one", 1);
        Assert.Equal(page, Lines(editor));
        editor.CaretOffset = editor.Text.IndexOf('|');
        PumpRender(window);
        Assert.Contains("a\\|b c|d e|f", string.Concat(Lines(editor)));
        Press(window, Key.Escape);
        Assert.Equal("one a\\|b", OpenAt(window, "one", "one a|b".Length).Text.Trim()[..Editor(window)!.CaretOffset].Trim()); // a click past it
        Assert.Equal(table, Source(vm));
    }

    [AvaloniaFact]
    public void ABar_IsWrittenAsItIs_WhereCommasEndTheCells()
    {
        var (window, vm) = OpenPage("[format=csv]\n|===\none,two\n|===\n");
        OpenAt(window, "one", 3);
        Type(window, "|b");
        Assert.Equal("[format=csv]\n|===\none|b,two\n|===\n", Source(vm));

        (window, _) = OpenPage("[format=csv]\n|===\none\\|b,two\n|===\n");
        var page = Lines(Text(window, "one"));
        Assert.Equal(["one\\|b"], page);
        Assert.Equal(page, Lines(OpenAt(window, "one", 1)));
    }

    /// <summary>An undo that brings two cells together shows both in the open text: their bar is the table's.</summary>
    [AvaloniaFact]
    public void ABarOfTheTable_StaysAsItIs_WhenAnUndoBringsItIntoTheOpenText()
    {
        var (window, vm) = OpenPage("| a | b |\n|---|---|\n| c | d |\n", "doc.md");
        OpenAt(window, "c", 1);
        vm.SelectedDocument!.SourceText = "| a | b |\n|---|---|\n| x | y |\n";
        PumpRender(window);
        Assert.Equal("| a | b |\n|---|---|\n| x | y |\n", Source(vm));
    }

    [AvaloniaFact]
    public void ClickFromOneTextToAnother_PutsTheCaretWhereClicked()
    {
        var (window, vm) = OpenPage("One *bold* words.\n\nTwo _slanted_ words.\n");
        var editor = OpenAt(window, "One", 3);
        editor.Document.Insert(3, " typed *more*"); // not written yet when the click comes
        editor = OpenAt(window, "Two", 6);
        Assert.Equal("Two _slanted_ words.", editor.Text.Trim());
        Assert.Equal("Two _sl".Length, editor.CaretOffset);
        Type(window, "x");
        Assert.Equal("One typed *more* *bold* words.\n\nTwo _slxanted_ words.\n", Source(vm));
    }

    /// <summary>A key struck after Enter, before the new paragraph is on the page, goes into it.</summary>
    [AvaloniaFact]
    public void TypedAhead_GoesIntoTheBlockThatOpens()
    {
        foreach (var pause in new[] { false, true })
        {
            var (window, vm) = OpenPage("One two.\n\nEnd.\n");
            OpenAt(window, "One", 3);
            Type(window, "x");
            var editor = Editor(window)!;
            if (!pause) editor.Document.Insert(0, "y");
            editor.CaretOffset = editor.Text.TrimEnd().Length;
            editor.TextArea.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            foreach (var c in "New")
                ((InputElement)(window.FocusManager!.GetFocusedElement() ?? window)).RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = c.ToString() });
            PumpRender(window);
            Assert.Equal((pause ? "" : "y") + "Onex two.\n\nNew\n\nEnd.\n", Source(vm));
            Assert.Equal("New", Editor(window)!.Text.Trim());
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ChangesFromElsewhere_LeaveTheOpenTextInPlace()
    {
        var (window, vm) = OpenPage("One.\n\nTwo.\n\nThree.\n");
        var editor = OpenAt(window, "Two", 3);
        vm.SelectedDocument!.SourceText = "Zero.\n\nOne more.\n\nTwo.\n\nThree.\n";
        PumpRender(window);
        Assert.Same(editor, Editor(window));
        Assert.Equal(["Zero.", "One more.", "Two.", "Three."], Page(window));
        Type(window, "x");
        vm.SelectedDocument!.SourceText += "\nFour.\n";
        PumpRender(window);
        Type(window, "y");
        Assert.Equal("Zero.\n\nOne more.\n\nTwoxy.\n\nThree.\n\nFour.\n", Source(vm));
        Assert.Equal(["Zero.", "One more.", "Twoxy.", "Three.", "Four."], Page(window));
    }

    /// <summary>Typed at random, with the keys that change the blocks: the page is always the one a document opened anew has.</summary>
    [AvaloniaTheory]
    [InlineData("doc.adoc", "\n", 1)]
    [InlineData("doc.adoc", "\r\n", 2)]
    [InlineData("doc.md", "\n", 3)]
    public void RandomTyping_LeavesThePageOfTheText(string file, string newLine, int seed)
    {
        var markdown = file.EndsWith(".md");
        var table = markdown ? "| a | b |\n|---|---|\n| c | d |" : "|===\n| a | b\n| c | d\n|===";
        var lists = markdown ? "1. a\n2. b\n   - [ ] c\n     d\n\n   e\n\n> q\n> r\n>\n> - s" : "* a\n* b\n.. [ ] c\nd\n+\ne\n\n[NOTE]\n====\nq\n\n* s\n====\n\nTIP: t";
        var (window, vm) = OpenPage($"{(markdown ? "#" : "=")} Title\n{(markdown ? "" : ":app: Ascolotl\n")}\nOne *two* three -- {(markdown ? "n[^1] &amp; [r]" : "{app}'s footnote:[n]")}.\n\n{lists}\n\n{table}\n\nLast words.\n{(markdown ? "\n[r]: u\n[^1]: N.\n" : "")}".Replace("\n", newLine), file);
        var random = new Random(seed);
        string[] pieces = ["a", "b ", "*", "_", "* ", "== ", "# ", " ", ".", "x y", "`", "NOTE: ", "{", "+", "{app}", "--", "'", "footnote:[x]", "[^1]", "stem:[x]", "]"];
        (Key, RawInputModifiers)[] keys = [(Key.Enter, 0), (Key.Enter, RawInputModifiers.Shift), (Key.Back, 0), (Key.Delete, 0), (Key.Home, 0), (Key.End, 0),
            (Key.Left, 0), (Key.Right, 0), (Key.Up, 0), (Key.Down, 0), (Key.Tab, 0), (Key.Escape, 0), (Key.Z, Command), (Key.Y, Command), (Key.Enter, 0),
            (Key.Tab, RawInputModifiers.Shift), (Key.Back, 0), (Key.Home, 0), (Key.Enter, 0)];
        OpenAt(window, "One");
        var log = new List<string>();
        for (var i = 0; i < 250; i++)
        {
            if (Editor(window) is null && random.Next(3) > 0)
            {
                log.Add("open");
                Press(window, Key.Enter);
            }
            if (random.Next(12) == 0 && Editor(window) is { } formatted)
            {
                var format = (FormatCommand)random.Next(Enum.GetValues<FormatCommand>().Length);
                log.Add(format.ToString());
                CompletionController.For(formatted)!.Format(format);
            }
            else if (random.Next(3) == 0)
            {
                var (key, mods) = keys[random.Next(keys.Length)];
                if (Editor(window) is null && key is Key.Tab or Key.Left) continue; // out of the page, or a section folded
                log.Add($"{mods}+{key}");
                if (random.Next(2) == 0) Press(window, key, mods);
                else window.KeyPress(key, mods, PhysicalKey.None, null);
            }
            else
            {
                var piece = pieces[random.Next(pieces.Length)];
                log.Add(piece);
                if (random.Next(2) == 0) Type(window, piece);
                else foreach (var c in piece) window.KeyTextInput(c.ToString());
            }
            if (i % 5 != 4) continue;
            PumpRender(window);
            if (!vm.SourceBoxOpen && Editor(window) is { } open) Assert.Contains(open.Text.Trim().ReplaceLineEndings("\n"), Source(vm).ReplaceLineEndings("\n")); // nothing typed is lost
            if (newLine == "\r\n" && Source(vm).Contains(newLine))
                Assert.False(Source(vm).Replace(newLine, "").Contains('\n'), $"after {string.Join(' ', log.TakeLast(12))}:\n{Source(vm).Replace("\r\n", "¶")}");
            Press(window, Key.Escape); // a list of completions first
            Press(window, Key.Escape);
            Press(window, Key.Escape);
            Assert.Null(Editor(window));
            if (string.IsNullOrWhiteSpace(Source(vm))) continue; // opened anew, it starts a paragraph
            var (fresh, other) = OpenPage(Source(vm), file);
            Assert.True(Page(fresh).SequenceEqual(Page(window)),
                $"after {string.Join(' ', log)}:\n{Source(vm)}\n— shown —\n{string.Join('|', Page(window))}\n— expected —\n{string.Join('|', Page(fresh))}");
            other.SelectedDocument!.MarkClean();
            fresh.Close();
        }
    }

    // A line joined to the one above and not collapsed, or a mark past the end, would throw in the layout and close the app.
    [AvaloniaTheory]
    [InlineData("doc.adoc", "One *a*.\nTwo _b\nc_ d +\nand link:x[la\nbel] {e}.")]
    [InlineData("doc.adoc", "One *a*.\r\nTwo _b\r\nc_ d.\r\nThree.")]
    [InlineData("doc.md", "One **a**.\nTwo *b\nc* d  \nand [la\nbel](x) `e`.")]
    public void RandomEdits_KeepTheTextAndTheLayout(string file, string source)
    {
        var random = new Random(7);
        string[] pieces = ["*", "_", "`", "**", "\n", "\r\n", "\n\n", " ", "x", "[", "](u)", "link:y[", "]", " +\n", "* ", "== ", "----\n", "|===\n", "// c\n", "include::z[]\n", "<<a,\n", "<<a,\r", ">>", "{", "}", "NOTE: ", "\r", "é😀", "{app}", "{app}\n", "{no}", "{no}\n", "--", "'", "...", "(C)", "footnote:[", "[[x]]", "image:y.png[", "stem:[", "&amp;", "\\", "![", "[^1]"];
        var (window, _) = OpenPage($":app: -x *y\n:no:\n\nTop.\n\n{source}\n\nEnd.\n\n[^1]: Note.\n", file);
        var editor = OpenAt(window, "One");
        var view = editor.TextArea.TextView;
        for (var i = 0; i < 400; i++)
        {
            var text = editor.Document;
            var at = random.Next(text.TextLength + 1);
            switch (random.Next(5))
            {
                case 0: text.Remove(at, Math.Min(random.Next(12), text.TextLength - at)); break;
                case 1: text.UndoStack.Undo(); break;
                case 2: editor.Select(at, Math.Min(random.Next(20), text.TextLength - at)); break;
                case 3 when i % 40 == 3: editor.Text = source; break;
                default: text.Insert(at, pieces[random.Next(pieces.Length)]); break;
            }
            if (random.Next(3) == 0) editor.CaretOffset = random.Next(text.TextLength + 1);
            window.UpdateLayout();
            view.EnsureVisualLines();
            // Every line of the text is in one of the lines drawn.
            Assert.Equal(text.LineCount, view.VisualLines.Sum(l => l.LastDocumentLine.LineNumber - l.FirstDocumentLine.LineNumber + 1));
            Assert.All(view.VisualLines, l => Assert.Equal(l.LastDocumentLine.EndOffset - l.StartOffset, l.Elements.Sum(e => e.DocumentLength)));
        }
    }


    [AvaloniaTheory]
    [InlineData("Some word here.", "doc.md", false)] // no marks: the text stays where it is
    [InlineData("Some ***word*** here.", "doc.md", false)]
    [InlineData("Some ***word*** here.", "doc.md", true)]
    [InlineData("Some *_word_* here.", "doc.adoc", false)]
    public void ADoubleClickOnAWord_TakesTheWord_ThoughItsMarksCameToShow(string source, string file, bool alreadyOpen)
    {
        var (window, _) = OpenPage(source, file);
        var text = Text(window, "word");
        var r = text.TextLayout.HitTestTextPosition(7); // the r of word
        var p = text.TranslatePoint(new Point(r.X + 1, r.Center.Y), window)!.Value;
        if (alreadyOpen) OpenAt(window, "Some", 1);

        for (var click = 0; click < 2; click++)
        {
            window.MouseDown(p, MouseButton.Left);
            window.MouseUp(p, MouseButton.Left);
            PumpRender(window);
        }

        Assert.Equal("word", Editor(window)!.SelectedText);
    }


    [Theory]
    [InlineData("Some ***word*** here.", 10, "word")]
    [InlineData("Some ***word*** here.", 8, "word")] // before its first letter
    [InlineData("Some ***word*** here.", 12, "word")] // after its last
    [InlineData("a _word_ b", 5, "word")] // the marks of italic are no part of it
    [InlineData("a snake_case b", 4, "snake_case")]
    [InlineData("a  b", 2, null)]
    [InlineData("", 0, null)]
    public void WordAt_IsTheWordTheCaretIsInOrBeside(string text, int caret, string? expected) =>
        Assert.Equal(expected, LiveText.WordAt(text, caret) is var (start, length) ? text.Substring(start, length) : null);
}
