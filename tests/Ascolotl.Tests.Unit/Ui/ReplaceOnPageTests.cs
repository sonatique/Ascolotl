using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>Replace on the page: the words found in the rendered text are changed where they are written.</summary>
public sealed class ReplaceOnPageTests
{
    private static (MainWindow Window, MainWindowViewModel Vm) OpenPage(string text, string file = "doc.adoc", EditorMode mode = EditorMode.Wysiwyg)
    {
        var (window, vm) = Open(text, mode);
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), file);
        vm.ShowTitleAndToc = true;
        vm.RequestRender(immediate: true);
        PumpRender(window);
        return (window, vm);
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Press(Window window, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        window.KeyPress(key, mods, PhysicalKey.None, null);
        window.KeyRelease(key, mods, PhysicalKey.None, null);
        PumpRender(window);
    }

    /// <summary>Ctrl+H, and Cmd+Alt+F on a Mac, where Cmd+H hides the app.</summary>
    private static void PressReplace(Window window)
    {
        var keys = ApplicationCommands.Replace.Gesture;
        Press(window, keys.Key, (RawInputModifiers)keys.KeyModifiers);
    }

    private static void Find(Window window, string words, string replacement)
    {
        Preview(window).FocusPage();
        PressReplace(window);
        Named<TextBox>(window, "FindBox").Text = words;
        Named<TextBox>(window, "ReplaceBox").Text = replacement;
        PumpRender(window);
    }

    private static void Click(Window window, string button)
    {
        Named<Button>(window, button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpRender(window);
    }

    private static string Source(MainWindowViewModel vm) => vm.SelectedDocument!.SourceText;

    [AvaloniaTheory]
    [InlineData("doc.adoc", "A cat, *cat* and **c**at.\n\n== The cat\n\n* one cat\n* [ ] two\ncats\n\n____\nA cat.\n____\n", "cat", "dog",
        "A dog, *dog* and dog.\n\n== The dog\n\n* one dog\n* [ ] two\ndogs\n\n____\nA dog.\n____\n")]
    [InlineData("doc.md", "# A cat\n\nA **cat** [cat](u \"cat\") `cat`.\n\n> - a cat\n>   cat\n\n```\ncat = 1\n```\n\n| a | cat |\n|---|---|\n| cat | b |\n", "cat", "dog",
        "# A dog\n\nA **dog** [dog](u \"cat\") `dog`.\n\n> - a dog\n>   dog\n\n```\ndog = 1\n```\n\n| a | dog |\n|---|---|\n| dog | b |\n")]
    // Across a line break of the source, and marks: those left without words go too.
    [InlineData("doc.adoc", "One big\ncat, *big* cat, a *big cat*, _a big_ cat.\n", "big cat", "dog", "One dog, dog, a *dog*, _a big_ cat.\n")]
    [InlineData("doc.adoc", "One big\r\ncat.\r\n\r\nTwo.\r\n", "big cat", "dog", "One dog.\r\n\r\nTwo.\r\n")]
    [InlineData("doc.adoc", "Now *_big_* and big.\n", "big", "", "Now  and .\n")]
    [InlineData("doc.adoc", "Big one.\n", "big", "", "one.\n")]
    // Two matches end to end at the start of a line: the second is gone when the first looks for the space after it.
    [InlineData("doc.adoc", "----\n        x = 1\n  y\n----\n", "    ", "", "----\nx = 1\n  y\n----\n")]
    [InlineData("doc.adoc", "----\n  x = 1\n----\n", " ", "", "----\nx=1\n----\n")]
    [InlineData("doc.md", "A [cat], [a cat][cat].\n\n[cat]: u\n", "cat", "dog", "A [cat], [a dog][cat].\n\n[cat]: u\n")]
    // What stands for something else: quotes and dashes are written, an attribute's value is not.
    [InlineData("doc.adoc", ":app: cat\n\nIt's a {app} -- a catfootnote:[A cat.].\n", "it’s a", "this is a", ":app: cat\n\nthis is a {app} -- a catfootnote:[A cat.].\n")]
    [InlineData("doc.adoc", ":app: cat\n\nA {app} -- a cat, link:cat.html[a cat], [[cat]]cat.\n", "cat", "dog", ":app: cat\n\nA {app} -- a dog, link:cat.html[a dog], [[cat]]dog.\n")]
    // Where the page opens no text: a description list, code in a list, a table's cells.
    [InlineData("doc.adoc", "cat:: A cat, a *cat*.\ndog:: One.\n\n* item\n+\n----\nlet cat = cat\n----\n\n.A cat table\n|===\n|cat |b\n\n|*cat*\n|2+ cat\n|===\n", "cat", "cow",
        "cow:: A cow, a *cow*.\ndog:: One.\n\n* item\n+\n----\nlet cow = cow\n----\n\n.A cow table\n|===\n|cow |b\n\n|*cow*\n|2+ cow\n|===\n")]
    // A bar ends a cell: in one it is written \|, and as it is elsewhere.
    [InlineData("doc.adoc", "A cat.\n\n.A cat\n|===\n|a |cat\n|===\n", "cat", "x|y", "A x|y.\n\n.A x|y\n|===\n|a |x\\|y\n|===\n")]
    [InlineData("doc.md", "| a | cat |\n|---|---|\n| b | c |\n", "cat", "x|y\\|z", "| a | x\\|y\\|z |\n|---|---|\n| b | c |\n")]
    [InlineData("doc.adoc", "|===\n|a\\|b cat |c\n|===\n", "cat", "dog", "|===\n|a\\|b dog |c\n|===\n")]
    [InlineData("doc.adoc", "|===\n|a\\|b |c\n|===\n", "|", "/", "|===\n|a/b |c\n|===\n")]
    [InlineData("doc.md", "| a\\|b | c |\n|---|---|\n| b | c |\n", "|", "/", "| a/b | c |\n|---|---|\n| b | c |\n")]
    public void ReplaceAll_ChangesTheWordsWhereTheyAreWritten_InOneStep(string file, string source, string words, string replacement, string expected)
    {
        var (window, vm) = OpenPage(source, file);
        Find(window, words, replacement);
        Click(window, "ReplaceAllButton");
        Assert.Equal(expected, Source(vm));

        vm.UndoCommand.Execute(null);
        PumpRender(window);
        Assert.Equal(source, Source(vm));
    }

    [AvaloniaFact]
    public void Replace_GoesFromMatchToMatch_PastTheWordsJustPut()
    {
        var (window, vm) = OpenPage("A cat.\n\nA cat.\n\nA cat.\n");
        Find(window, "cat", "cat and cat");
        var box = Named<TextBox>(window, "ReplaceBox");
        box.Focus();
        Press(window, Key.Enter);
        Assert.Equal("A cat and cat.\n\nA cat.\n\nA cat.\n", Source(vm));
        Press(window, Key.Enter);
        Press(window, Key.Enter);
        Assert.Equal("A cat and cat.\n\nA cat and cat.\n\nA cat and cat.\n", Source(vm));
        Assert.Equal(string.Format(Strings.FindCount, 1, 6), Named<TextBlock>(window, "FindCount").Text); // round to the first
        Assert.True(box.IsFocused);
    }

    [AvaloniaFact]
    public void CaseAndWholeWords_CountForFindingAndReplacing()
    {
        var (window, vm) = OpenPage("Cat cat concat cat_a.\n");
        Find(window, "cat", "dog");
        string Count() => Named<TextBlock>(window, "FindCount").Text!;
        Assert.Equal(string.Format(Strings.FindCount, 1, 4), Count());
        Named<ToggleButton>(window, "FindCaseButton").IsChecked = true;
        Assert.Equal(string.Format(Strings.FindCount, 1, 3), Count());
        Named<ToggleButton>(window, "FindWordButton").IsChecked = true;
        Assert.Equal(string.Format(Strings.FindCount, 1, 1), Count());
        Click(window, "ReplaceAllButton");
        Assert.Equal("Cat dog concat cat_a.\n", Source(vm));
    }

    [AvaloniaFact]
    public void WhatIsNotWrittenHere_StaysAsItIs_AndIsTold()
    {
        var (window, vm) = OpenPage(":app: cat\n\nA {app}, a cat.\n");
        Find(window, "cat", "dog");
        Click(window, "ReplaceButton"); // the value: not changed, and on to the next one
        Assert.Equal(Strings.StatusNotReplaced, vm.StatusText);
        Assert.Equal(string.Format(Strings.FindCount, 2, 2), Named<TextBlock>(window, "FindCount").Text);
        Click(window, "ReplaceAllButton");
        Assert.Equal(":app: cat\n\nA {app}, a dog.\n", Source(vm));
        Assert.Equal(string.Format(Strings.StatusReplacedSome, 1, 1), vm.StatusText);
    }

    /// <summary>In Read view and on pages, nothing is edited: only Find opens.</summary>
    [AvaloniaTheory]
    [InlineData(EditorMode.Read)]
    [InlineData(EditorMode.Split)]
    public void Replace_IsOfferedWhereThePageIsEdited(EditorMode mode)
    {
        var (window, vm) = OpenPage("A cat.\n", mode: mode);
        vm.PagePreview = mode == EditorMode.Split;
        PumpRender(window);
        Preview(window).FindControl<ScrollViewer>("PreviewScroll")!.Focus();
        PressReplace(window);
        Assert.True(Named<Border>(window, "FindBar").IsVisible);
        Assert.False(Named<TextBox>(window, "ReplaceBox").IsEffectivelyVisible);
        Named<TextBox>(window, "FindBox").Text = "cat";
        Click(window, "ReplaceAllButton");
        Assert.Equal("A cat.\n", Source(vm));
    }
}
