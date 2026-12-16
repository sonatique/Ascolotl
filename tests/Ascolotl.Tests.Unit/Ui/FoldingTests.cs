using AdocNet.Layout;
using AdocNet.Layout.Builders;
using AdocNet.Parser;
using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>Sections folded under their heading on the page.</summary>
public sealed class FoldingTests
{
    private const string Doc = "Before.\n\n== One\n\nIn one.\n\n=== Deep\n\nIn deep.\n\n== Two\n\nIn two.\n\n== Three\n\nIn three.\n";

    private static (MainWindow Window, MainWindowViewModel Vm) OpenPage(string text = Doc, EditorMode mode = EditorMode.Wysiwyg)
    {
        var (window, vm) = Open(text, mode);
        PumpRender(window);
        return (window, vm);
    }

    private static IEnumerable<TextBlock> Texts(Window window) => Preview(window).GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.IsEffectivelyVisible && PageSpelling.ShownText(t).Length > 0 && t.FindAncestorOfType<StackPanel>() is not null && t.FindAncestorOfType<Button>() is null);

    /// <summary>What the page shows, block after block.</summary>
    private static string Shown(Window window) => string.Join(" | ", Texts(window).Select(t => PageSpelling.ShownText(t).Trim())
        .Where(t => t is "Before." or "One" or "Deep" or "Two" or "Three" || t.StartsWith("In ", StringComparison.Ordinal)));

    private static Point Middle(Window window, string shown)
    {
        var text = Texts(window).First(t => PageSpelling.ShownText(t).Trim() == shown);
        return text.TranslatePoint(new Point(4, text.Bounds.Height / 2), window)!.Value;
    }

    private static List<Border> Arrows(Window window) => [.. Preview(window).GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("fold-mark"))];

    /// <summary>The arrow after a heading, pressed.</summary>
    private static void PressArrow(Window window, string heading)
    {
        var at = Middle(window, heading);
        window.MouseMove(at);
        Pump(window);
        var arrow = Arrows(window).Single(a => Math.Abs(a.TranslatePoint(new Point(0, a.Bounds.Height / 2), window)!.Value.Y - at.Y) < 8);
        var p = arrow.TranslatePoint(new Point(8, 10), window)!.Value;
        window.MouseMove(p);
        Pump(window);
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Pump(window);
    }

    private static void Key(Window window, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        window.KeyPress(key, mods, PhysicalKey.None, null);
        PumpRender(window);
    }

    /// <summary>The keyboard on a block, without opening it.</summary>
    private static void GoTo(Window window, int downs)
    {
        Preview(window).FocusPage();
        Pump(window);
        Key(window, Avalonia.Input.Key.Home);
        for (var i = 0; i < downs; i++) Key(window, Avalonia.Input.Key.Down);
    }

    [AvaloniaTheory]
    [InlineData(EditorMode.Wysiwyg)]
    [InlineData(EditorMode.Read)]
    public void Arrow_FoldsTheSection_AndUnfoldsIt(EditorMode mode)
    {
        var (window, vm) = OpenPage(mode: mode);
        Assert.Empty(Arrows(window)); // none until the pointer is on a heading
        PressArrow(window, "One");
        Assert.Equal("Before. | One | Two | In two. | Three | In three.", Shown(window));
        Assert.Equal(Strings.StatusSectionFolded, vm.StatusText);
        window.MouseMove(Middle(window, "Before."));
        Pump(window);
        Assert.Single(Arrows(window)); // it stays, to say so
        PressArrow(window, "One");
        Assert.Equal("Before. | One | In one. | Deep | In deep. | Two | In two. | Three | In three.", Shown(window));
        Assert.Equal(Doc, vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void FoldInAFold_IsKept()
    {
        var (window, _) = OpenPage();
        PressArrow(window, "Deep");
        PressArrow(window, "One");
        PressArrow(window, "One");
        Assert.Equal("Before. | One | In one. | Deep | Two | In two. | Three | In three.", Shown(window));
    }

    [AvaloniaFact]
    public void Keys_FoldUnfoldAndGoPast()
    {
        var (window, vm) = OpenPage();
        GoTo(window, 1);
        Key(window, Avalonia.Input.Key.Left);
        Assert.Equal("Before. | One | Two | In two. | Three | In three.", Shown(window));
        Key(window, Avalonia.Input.Key.Down);
        Key(window, Avalonia.Input.Key.Left); // on Two: past what is hidden
        Assert.Equal("Before. | One | Two | Three | In three.", Shown(window));
        Key(window, Avalonia.Input.Key.Up);
        Key(window, Avalonia.Input.Key.Right);
        Assert.Equal("Before. | One | In one. | Deep | In deep. | Two | Three | In three.", Shown(window));
        Assert.Equal(Doc, vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Menu_FoldsThemAll_AndUnfoldsThem()
    {
        var (window, _) = OpenPage();
        ContextMenu? open = null;
        using var opened = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((m, _) => open = m);
        void Choose(string block, string header)
        {
            window.MouseDown(Middle(window, block), MouseButton.Right);
            window.MouseUp(Middle(window, block), MouseButton.Right);
            Pump(window);
            open!.Items.OfType<MenuItem>().Single(i => i.Header as string == header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            open.Close();
            Pump(window);
        }
        Choose("Deep", Strings.MenuFoldAll);
        Assert.Equal("Before. | One | Two | Three", Shown(window));
        Choose("Two", Strings.MenuUnfold);
        Assert.Equal("Before. | One | Two | In two. | Three", Shown(window));
        Choose("Two", Strings.MenuUnfoldAll);
        Assert.Equal("Before. | One | In one. | Deep | In deep. | Two | In two. | Three | In three.", Shown(window));
    }

    [AvaloniaTheory]
    [InlineData(Avalonia.Input.Key.Down, RawInputModifiers.Control | RawInputModifiers.Shift, "Before.\n\n== Two\n\nIn two.\n\n== One\n\nIn one.\n\n=== Deep\n\nIn deep.\n\n== Three\n\nIn three.\n", "Before. | Two | One | Three | In three.")]
    [InlineData(Avalonia.Input.Key.Up, RawInputModifiers.Control | RawInputModifiers.Shift, Doc, "Before. | One | Two | Three | In three.")] // the text above would become a part of it
    [InlineData(Avalonia.Input.Key.Delete, RawInputModifiers.None, "Before.\n\n== Two\n\nIn two.\n\n== Three\n\nIn three.\n", "Before. | Two | Three | In three.")]
    public void FoldedSection_GoesAsOneBlock(Key key, RawInputModifiers mods, string source, string shown)
    {
        var (window, vm) = OpenPage();
        PressArrow(window, "Two");
        PressArrow(window, "One");
        GoTo(window, 1);
        Key(window, key, mods);
        Assert.Equal(source, vm.SelectedDocument!.SourceText);
        Assert.Equal(shown, Shown(window)); // both still folded
    }

    [AvaloniaTheory]
    [InlineData("Two", 5, true, "Before.\n\n== Two\n\nIn two.\n\n== One\n\nIn one.\n\n=== Deep\n\nIn deep.\n\n== Three\n\nIn three.\n")]
    [InlineData("Two", 5, false, "Before.\n\n== One\n\nIn one.\n\n=== Deep\n\nIn deep.\n\n== Three\n\nIn three.\n\n== Two\n\nIn two.\n")]
    [InlineData("Deep", 3, false, "Before.\n\n== One\n\nIn one.\n\n== Two\n\nIn two.\n\n=== Deep\n\nIn deep.\n\n== Three\n\nIn three.\n")]
    public void FoldedSection_GoesPastWholeSections(string folded, int downs, bool up, string expected)
    {
        var (window, vm) = OpenPage();
        PressArrow(window, folded);
        GoTo(window, downs);
        Key(window, up ? Avalonia.Input.Key.Up : Avalonia.Input.Key.Down, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(expected, vm.SelectedDocument!.SourceText);
        Assert.DoesNotContain("In " + folded.ToLowerInvariant(), Shown(window));
    }

    [AvaloniaFact]
    public void FoldedSection_IsDraggedBetweenSections()
    {
        var (window, vm) = OpenPage();
        PressArrow(window, "One");
        window.MouseMove(Middle(window, "One"));
        Pump(window);
        var handle = Preview(window).GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("drag-handle") && b.IsVisible);
        var from = handle.TranslatePoint(new Point(6, 11), window)!.Value;
        var to = Middle(window, "In two.") - new Point(0, 8); // under the heading Two: not there, but past its text
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from + (to - from) / 2);
        window.MouseMove(to + new Point(0, 12));
        Pump(window);
        window.MouseUp(to + new Point(0, 12), MouseButton.Left);
        PumpRender(window);
        Assert.Equal("Before.\n\n== Two\n\nIn two.\n\n== One\n\nIn one.\n\n=== Deep\n\nIn deep.\n\n== Three\n\nIn three.\n", vm.SelectedDocument!.SourceText);
        Assert.Equal("Before. | Two | In two. | One | Three | In three.", Shown(window));
    }

    [AvaloniaFact]
    public void Folds_Stay_WhileTheDocumentChanges()
    {
        var (window, vm) = OpenPage();
        PressArrow(window, "One");
        vm.SelectedDocument!.SourceText = "== New\n\nMore.\n\n" + Doc.Replace("In one.", "In one, changed.");
        PumpRender(window);
        Assert.Equal("One | Two | In two. | Three | In three.", Shown(window).Replace("Before. | ", ""));
        vm.SelectedDocument!.SourceText = vm.SelectedDocument!.SourceText.Replace("== One", "== Anew"); // the heading itself
        PumpRender(window);
        Assert.Equal("Two | In two. | Three | In three.", Shown(window).Replace("Before. | ", ""));
    }

    [AvaloniaFact]
    public void Find_AndTheOutline_UnfoldWhatTheyGoTo()
    {
        var (window, vm) = OpenPage();
        PressArrow(window, "One");
        PressArrow(window, "Three");
        Preview(window).ScrollToSourceLine(8, Doc.Count(c => c == '\n') + 1); // in One
        Pump(window);
        Assert.Equal("Before. | One | In one. | Deep | In deep. | Two | In two. | Three", Shown(window));

        GoTo(window, 0);
        window.KeyPress(Avalonia.Input.Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
        Pump(window);
        window.KeyTextInput("In three");
        PumpRender(window);
        Assert.Equal("Before. | One | In one. | Deep | In deep. | Two | In two. | Three | In three.", Shown(window));
    }

    [AvaloniaFact]
    public void DownFromAnOpenHeading_GoesPastItsFoldedSection()
    {
        var (window, vm) = OpenPage();
        PressArrow(window, "One");
        var at = Middle(window, "One");
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Pump(window);
        Assert.Empty(Arrows(window)); // not over what is typed
        Key(window, Avalonia.Input.Key.Down);
        window.KeyTextInput("X");
        Key(window, Avalonia.Input.Key.Escape);
        PumpRender(window);
        Assert.Contains("== XTwo", vm.SelectedDocument!.SourceText.Replace("TwoX", "XTwo").Replace("TXwo", "XTwo").Replace("TwXo", "XTwo"));
        Assert.DoesNotContain("In one.", Shown(window));
    }

    [AvaloniaFact]
    public void ParagraphAddedBelowAFoldedHeading_IsShown()
    {
        var (window, vm) = OpenPage();
        PressArrow(window, "One");
        GoTo(window, 1);
        Key(window, Avalonia.Input.Key.N, RawInputModifiers.Control | RawInputModifiers.Shift);
        window.KeyTextInput("In new.");
        PumpRender(window);
        Assert.Contains("In deep.\n\nIn new.\n\n== Two", vm.SelectedDocument!.SourceText); // after all of the section
        Assert.Contains("In deep.", Shown(window));
    }

    /// <summary>Blocks and folded sections moved, copied, deleted and undone at random: what is under each heading stays under it,
    /// and unfolded, the page is the one a document opened anew has.</summary>
    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RandomKeys_KeepThePageOfTheText(int seed)
    {
        const string doc = "Top.\n\n== A\n\nIn A.\n\n=== A1\n\nIn A1.\n\n== B\n\nIn B.\n\n* item\n\n=== B1\n\nIn B1.\n\n==== B2\n\nIn B2.\n\n== C\n\nIn C.\n";
        const RawInputModifiers command = RawInputModifiers.Control;
        (Key Key, RawInputModifiers Mods)[] keys = [(Avalonia.Input.Key.Left, 0), (Avalonia.Input.Key.Left, 0), (Avalonia.Input.Key.Right, 0), (Avalonia.Input.Key.Up, 0), (Avalonia.Input.Key.Up, 0),
            (Avalonia.Input.Key.Home, 0), (Avalonia.Input.Key.End, 0), (Avalonia.Input.Key.Up, RawInputModifiers.Shift), (Avalonia.Input.Key.Down, RawInputModifiers.Shift),
            (Avalonia.Input.Key.Up, command | RawInputModifiers.Shift), (Avalonia.Input.Key.Down, command | RawInputModifiers.Shift), (Avalonia.Input.Key.D, command | RawInputModifiers.Alt),
            (Avalonia.Input.Key.Delete, 0), (Avalonia.Input.Key.Z, command), (Avalonia.Input.Key.Z, command), (Avalonia.Input.Key.Y, command)];
        static List<string> All(Window window) => [.. Texts(window).Select(t => PageSpelling.ShownText(t).Trim())];
        var random = new Random(seed);
        var (window, vm) = OpenPage(doc);
        GoTo(window, 1);
        var log = new List<string>();
        for (var i = 0; i < 120; i++)
        {
            var (key, mods) = keys[random.Next(keys.Length)];
            log.Add($"{mods}+{key}");
            var (before, shown) = (vm.SelectedDocument!.SourceText, All(window));
            Key(window, key, mods);
            var after = vm.SelectedDocument!.SourceText;
            if (after.Length == before.Length && after != before) // moved: nothing that was shown is hidden
            {
                foreach (var text in All(window)) shown.Remove(text);
                Assert.True(shown.Count == 0, $"hidden: {string.Join('|', shown)} after {string.Join(' ', log)}:\n{before}\n— now —\n{after}");
            }
            if (after.Length < 40) vm.SelectedDocument!.SourceText = doc;
            if (i % 10 != 9) continue;
            PumpRender(window);
            Key(window, Avalonia.Input.Key.Escape);
            Key(window, Avalonia.Input.Key.Home);
            for (var k = 0; k < 60 && Arrows(window).Any(a => a.Bounds.Width > 30); k++)
            {
                Key(window, Avalonia.Input.Key.Right);
                Key(window, Avalonia.Input.Key.Down);
            }
            var (fresh, other) = OpenPage(vm.SelectedDocument!.SourceText);
            Assert.True(All(fresh).SequenceEqual(All(window)),
                $"after {string.Join(' ', log)}:\n{vm.SelectedDocument!.SourceText}\n— shown —\n{string.Join('|', All(window))}\n— expected —\n{string.Join('|', All(fresh))}");
            other.SelectedDocument!.MarkClean();
            fresh.Close();
        }
    }

    [AvaloniaFact]
    public void FoldedSection_IsCopiedWhole_AndPastedAfterAFoldedOne()
    {
        var (window, vm) = OpenPage();
        PressArrow(window, "Two");
        PressArrow(window, "Three");
        GoTo(window, 5); // Two
        Key(window, Avalonia.Input.Key.C, RawInputModifiers.Control);
        Key(window, Avalonia.Input.Key.Down);
        Key(window, Avalonia.Input.Key.V, RawInputModifiers.Control);
        for (var i = 0; i < 50 && vm.SelectedDocument!.SourceText == Doc; i++) // converted on another thread
        {
            Thread.Sleep(20);
            PumpRender(window);
        }
        Assert.Equal(Doc + "\n== Two\n\nIn two.", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Folds_AreEachDocuments()
    {
        var (window, vm) = OpenPage();
        PressArrow(window, "One");
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = Doc;
        PumpRender(window);
        Assert.Contains("In one.", Shown(window));
        vm.SelectedDocument = vm.Documents[0];
        PumpRender(window);
        Assert.Equal("Before. | One | Two | In two. | Three | In three.", Shown(window));
    }

    [AvaloniaFact]
    public void HeadingDeletedBelowAFoldedSection_LeavesItsTextShown()
    {
        var (window, vm) = OpenPage();
        PressArrow(window, "Two");
        GoTo(window, 6); // Three
        Key(window, Avalonia.Input.Key.Delete);
        Assert.EndsWith("In two.\n\nIn three.\n", vm.SelectedDocument!.SourceText);
        Assert.EndsWith("Two | In two. | In three.", Shown(window)); // it is a part of Two now: not gone with it
    }

    private static List<HeadingLayout> Headings(string names) => [.. new LayoutBuilder().Build(AdocParser.Parse(
        string.Concat(names.Split(' ').Select(n => $"== {n.TrimEnd('*')}\n\ntext\n\n"))).Document).Children.OfType<HeadingLayout>()];

    [Theory]
    [InlineData("a b* c", "a b c", "a b* c")]
    [InlineData("a b* c", "b c", "b* c")]
    [InlineData("a b* c", "a new b c", "a new b* c")]
    [InlineData("a* b c", "b a c", "b a* c")]       // moved
    [InlineData("a b* c", "a other c", "a other* c")] // written anew
    [InlineData("a b* c", "a c", "a c")]
    [InlineData("x x* x", "x x x", "x x* x")]        // the same words
    [InlineData("x x* x b", "x x b", "x x* b")]
    [InlineData("a x b x*", "a b x x", "a b x x*")]
    [InlineData("a* b*", "c", "c")]
    public void Folds_FollowTheirHeadings(string was, string now, string expected)
    {
        var before = Headings(was).Zip(was.Split(' '), (h, n) => (h, n.EndsWith('*'))).ToList();
        var folded = PreviewView.Follow(before, Headings(now));
        Assert.Equal(expected, string.Join(" ", now.Split(' ').Zip(folded, (n, f) => f ? n + "*" : n)));
    }
}
