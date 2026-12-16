using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Avalonia;
using Avalonia.Automation;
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

/// <summary>The formatting toolbar and the editors' right-click menu.</summary>
public sealed class FormattingTests
{
    // Wide enough that no tool folds behind » (ToolbarTests tries a narrow window).
    private static (MainWindow Window, MainWindowViewModel Vm) Open(string text, EditorMode mode)
    {
        var (window, vm) = PreviewEditingTests.Open(text, mode);
        window.Width = 1600;
        Pump(window);
        return (window, vm);
    }

    internal static TextEditor SourceEditor(Window window) =>
        window.GetVisualDescendants().OfType<SourceEditorView>().Single()
            .GetVisualDescendants().OfType<TextEditor>().First();

    internal static Button ToolbarButton(Window window, string name) =>
        window.GetVisualDescendants().OfType<Toolbar>().Single()
            .GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == name);

    internal static void Click(Window window, Control control)
    {
        var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Pump(window);
    }

    private static List<string?> Headers(ContextMenu menu) =>
        menu.Items.OfType<MenuItem>().Select(i => i.Header as string).ToList();

    private static void Choose(ContextMenu menu, string header) =>
        menu.Items.OfType<MenuItem>().Single(i => i.Header as string == header)
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    [AvaloniaFact]
    public void Toolbar_InSplitView_FormatsTheSourceSelection()
    {
        var (window, vm) = Open("Some words here.", EditorMode.Split);
        var editor = SourceEditor(window);
        editor.TextArea.Focus();
        editor.Select(5, 5);

        Click(window, ToolbarButton(window, Strings.FormatBold));

        Assert.Equal("Some *words* here.", vm.SelectedDocument!.SourceText);
        Assert.Equal("words", editor.SelectedText);
    }

    [AvaloniaFact]
    public void Toolbar_FollowsTheDocumentFormat()
    {
        var (window, vm) = Open("Some words here.", EditorMode.Split);
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), "notes.md");
        Pump(window);
        var editor = SourceEditor(window);
        editor.TextArea.Focus();
        editor.Select(5, 5);

        Click(window, ToolbarButton(window, Strings.FormatBold));

        Assert.Equal("Some **words** here.", vm.SelectedDocument.SourceText);

        Click(window, ToolbarButton(window, Strings.InsertNote));

        Assert.Equal("> [!NOTE]\n> Some **words** here.", vm.SelectedDocument.SourceText);
    }

    [AvaloniaFact]
    public void Toolbar_InWysiwyg_FormatsTheOpenBlockEditor_AndKeepsItOpen()
    {
        var (window, _) = Open("Hello world", EditorMode.Wysiwyg);
        var editor = OpenInlineEditor(window);
        editor.Select(6, 5);

        Click(window, ToolbarButton(window, Strings.FormatItalic));

        Assert.Same(editor, Preview(window).GetVisualDescendants().OfType<TextEditor>().Single());
        Assert.Equal("Hello _world_", editor.Text.TrimEnd());
    }

    [AvaloniaFact]
    public void Toolbar_InWysiwyg_WithNoBlockOpen_SaysWhereToClick()
    {
        var (window, vm) = Open("Hello world", EditorMode.Wysiwyg);

        Click(window, ToolbarButton(window, Strings.FormatBold));

        Assert.Equal(Strings.StatusClickTextToFormat, vm.StatusText);
        Assert.Equal("Hello world", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Toolbar_AppliesTheInPlaceEdit_AndOffersItOnlyWhileOpen()
    {
        var (window, vm) = Open("----\nHello world\n----", EditorMode.Wysiwyg);
        Assert.False(ToolbarButton(window, CommandKey.Text(Strings.InlineApplyTip)!).IsEffectivelyVisible);

        var editor = OpenInlineEditor(window);
        Assert.Equal(2, Preview(window).FindControl<ScrollViewer>("PreviewScroll")!.GetVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible)); // the block's Apply and Cancel chip
        editor.Document.Insert("----\nHello world".Length, " again");
        Click(window, ToolbarButton(window, CommandKey.Text(Strings.InlineApplyTip)!));

        Assert.Equal("----\nHello world again\n----", vm.SelectedDocument!.SourceText.TrimEnd());
        Assert.Empty(Preview(window).GetVisualDescendants().OfType<TextEditor>());
        Assert.False(ToolbarButton(window, CommandKey.Text(Strings.InlineApplyTip)!).IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Toolbar_CancelsTheInPlaceEdit()
    {
        var (window, vm) = Open("----\nHello world\n----", EditorMode.Wysiwyg);
        var editor = OpenInlineEditor(window);
        editor.Document.Insert("----\nHello world".Length, " again");

        Click(window, ToolbarButton(window, Strings.InlineCancelTip));

        Assert.Equal("----\nHello world\n----", vm.SelectedDocument!.SourceText);
        Assert.Empty(Preview(window).GetVisualDescendants().OfType<TextEditor>());
        Assert.False(vm.SelectedDocument.IsDirty);
    }

    [AvaloniaFact]
    public void Toolbar_OffersNoApplyAndCancel_ForLiveText()
    {
        var (window, _) = Open("Hello world", EditorMode.Wysiwyg);
        OpenInlineEditor(window);
        Assert.False(ToolbarButton(window, CommandKey.Text(Strings.InlineApplyTip)!).IsEffectivelyVisible);
        Assert.DoesNotContain(Preview(window).FindControl<ScrollViewer>("PreviewScroll")!.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible);
    }

    private const string Table = "Intro.\n\n|===\n| a | b\n| c | d\n|===\n";

    [AvaloniaFact]
    public void TableTools_ShowInATable_AndInsertARow()
    {
        var (window, vm) = Open(Table, EditorMode.Split);
        var editor = SourceEditor(window);
        editor.TextArea.Focus();
        editor.CaretOffset = 2; // in "Intro."
        Pump(window);
        Assert.False(ToolbarButton(window, Strings.TableRowBelow).IsEffectivelyVisible);

        editor.CaretOffset = Table.IndexOf("| a", StringComparison.Ordinal) + 2;
        Pump(window);
        Click(window, ToolbarButton(window, Strings.TableRowBelow));

        Assert.Equal("Intro.\n\n|===\n| a | b\n| |\n| c | d\n|===\n", vm.SelectedDocument!.SourceText);
        Assert.True(ToolbarButton(window, Strings.TableRowBelow).IsEffectivelyVisible); // the caret is in the new row
    }

    /// <summary>The table's button asks for its size; the text being written stays open meanwhile.</summary>
    [AvaloniaTheory]
    [InlineData("Intro.", "Intro.\n\n[cols=\"1,1,1\"]\n|===\n| Cell | Cell | Cell\n\n| Cell | Cell | Cell\n| Cell | Cell | Cell\n| Cell | Cell | Cell\n|===", "4 × 3")]
    [InlineData("Intro.", "Intro.\n\n[cols=\"1\"]\n|===\n| Cell\n|===", "1 × 1")]
    [InlineData("* item", "* item\n+\n[cols=\"1,1\"]\n|===\n| Cell | Cell\n\n| Cell | Cell\n|===", "2 × 2")]
    public void TableButton_AsksForTheSize(string source, string expected, string size)
    {
        var (window, vm) = Open(source, EditorMode.Wysiwyg);
        OpenInlineEditor(window);
        var button = ToolbarButton(window, Strings.InsertTable);
        Click(window, button);
        Assert.Single(Preview(window).GetVisualDescendants().OfType<TextEditor>());

        var squares = window.GetVisualDescendants().Concat(OverlayLayer.GetOverlayLayer(window)!.GetVisualDescendants()).OfType<Button>()
            .Where(b => b.Classes.Contains("table-size")).Distinct().ToList();
        Assert.Equal(64, squares.Count);
        Click(window, squares.Single(b => AutomationProperties.GetName(b) == size));
        Assert.Equal(expected, vm.SelectedDocument!.SourceText.TrimEnd());
    }

    [AvaloniaFact]
    public void Tab_AfterALinksFieldsAreUndone_IsTheEditorsOwn()
    {
        var (window, vm) = Open("See ", EditorMode.Split);
        var editor = SourceEditor(window);
        var assist = CompletionController.For(editor)!;
        editor.TextArea.Focus();
        editor.CaretOffset = 4;
        assist.Format(FormatCommand.Link); // link:url[text], Tab from url to text
        Pump(window);
        Assert.True(assist.IsActive);

        editor.Undo();
        Pump(window);
        Assert.False(assist.IsActive);
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Pump(window);
        Assert.StartsWith("See", vm.SelectedDocument!.SourceText);
        Assert.DoesNotContain("link:", vm.SelectedDocument.SourceText);

        assist.Format(FormatCommand.Link);
        Pump(window);
        editor.CaretOffset = 0; // the caret left the link: Tab no longer moves through it
        Assert.False(assist.IsActive);
    }

    [AvaloniaFact]
    public void TableRightClick_OffersRowsAndColumns_AndMergeOnlyInAsciiDoc()
    {
        var (window, vm) = Open(Table, EditorMode.Split);
        var editor = SourceEditor(window);
        var assist = CompletionController.For(editor)!;
        editor.CaretOffset = Table.IndexOf("| a", StringComparison.Ordinal) + 2;

        editor.TextArea.RaiseEvent(new ContextRequestedEventArgs());
        Assert.Contains(Strings.MenuMerge, Headers(assist.Menu!));
        var column = assist.Menu!.Items.OfType<MenuItem>().Single(i => i.Header as string == Strings.MenuColumn);
        column.Items.OfType<MenuItem>().Single(i => i.Header as string == Strings.MenuInsertRight)
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("Intro.\n\n|===\n| a | | b\n| c | | d\n|===\n", vm.SelectedDocument!.SourceText);
        assist.Menu.Close();

        vm.SelectedDocument.FilePath = Path.Combine(Path.GetTempPath(), "t.md");
        editor.Document.Text = "| a | b |\n| --- | --- |\n| c | d |\n";
        editor.CaretOffset = 2;
        editor.TextArea.RaiseEvent(new ContextRequestedEventArgs());
        Assert.Contains(Strings.MenuRow, Headers(assist.Menu!));
        Assert.DoesNotContain(Strings.MenuMerge, Headers(assist.Menu!));
        assist.Menu.Close();
    }

    [AvaloniaFact]
    public void TableTools_InACellEditor_EditTheWholeTable()
    {
        var (window, vm) = Open("|===\n| Rev | Data\n\n| 1.0 | First\n|===\n", EditorMode.Wysiwyg);
        var cell = Preview(window).GetVisualDescendants().OfType<TextBlock>()
            .First(t => (t.Inlines is { Count: > 0 } i ? i.Text : t.Text) == "1.0");
        Click(window, cell);
        var editor = Preview(window).GetVisualDescendants().OfType<TextEditor>().Single();
        editor.Document.Insert(editor.Document.TextLength, "1"); // typed text is kept

        Click(window, ToolbarButton(window, Strings.TableColumnRight));

        Assert.Equal("|===\n| Rev | | Data\n\n| 1.01 | | First\n|===\n", vm.SelectedDocument!.SourceText);
        Assert.Empty(Preview(window).GetVisualDescendants().OfType<TextEditor>());
    }

    [AvaloniaFact]
    public void FormattingTools_AreHiddenInTheSourceView_TheRestOfTheToolbarStays()
    {
        var (window, vm) = Open("text", EditorMode.Split);
        Assert.True(ToolbarButton(window, Strings.FormatBold).IsEffectivelyVisible);

        vm.EditorMode = EditorMode.Source;
        Pump(window);
        Assert.False(ToolbarButton(window, Strings.FormatBold).IsEffectivelyVisible);
        Assert.True(ToolbarButton(window, Strings.CommandSave).IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void RightClick_OffersTheSelectionsFormatting_OrWhatToInsert()
    {
        var (window, _) = Open("Some words here.", EditorMode.Split);
        var editor = SourceEditor(window);
        var assist = CompletionController.For(editor)!;

        editor.Select(5, 5);
        editor.TextArea.RaiseEvent(new ContextRequestedEventArgs());
        var withSelection = Headers(assist.Menu!);
        Assert.Contains(Strings.MenuCut, withSelection);
        Assert.DoesNotContain(Strings.FormatInsertMenu, withSelection);
        assist.Menu!.Close();

        editor.Select(0, 0);
        editor.TextArea.RaiseEvent(new ContextRequestedEventArgs());
        var atCaret = Headers(assist.Menu!);
        Assert.DoesNotContain(Strings.MenuCut, atCaret);
        Assert.Contains(Strings.FormatInsertMenu, atCaret);
        assist.Menu!.Close();
    }

    [AvaloniaFact]
    public void RightClick_MovesTheCaretToTheClick_AndFormatsThere()
    {
        var (window, vm) = Open("Some words here.", EditorMode.Split);
        var editor = SourceEditor(window);
        var assist = CompletionController.For(editor)!;
        editor.TextArea.Focus();
        editor.CaretOffset = 0;
        Pump(window);

        var view = editor.TextArea.TextView;
        var visual = view.GetVisualPosition(new TextViewPosition(1, 17), AvaloniaEdit.Rendering.VisualYPosition.LineMiddle);
        var p = view.TranslatePoint(visual - view.ScrollOffset + new Vector(2, 0), window)!.Value;
        window.MouseDown(p, MouseButton.Right);
        window.MouseUp(p, MouseButton.Right);
        Pump(window);

        Assert.NotNull(assist.Menu);
        Assert.Equal(16, editor.CaretOffset);
        Choose(assist.Menu!, Strings.FormatCode);
        Pump(window);
        Assert.Equal("Some words here.``", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void RightClickMenu_InTheBlockEditor_KeepsTheEditOpen()
    {
        var (window, _) = Open("Hello world", EditorMode.Wysiwyg);
        var editor = OpenInlineEditor(window);
        var assist = CompletionController.For(editor)!;
        editor.Select(6, 5);

        editor.TextArea.RaiseEvent(new ContextRequestedEventArgs());
        assist.Menu!.Focus(); // the keyboard moves to the menu while it is open
        Pump(window);
        Assert.Single(Preview(window).GetVisualDescendants().OfType<TextEditor>());

        Choose(assist.Menu, Strings.FormatBold);
        Pump(window);
        Assert.Same(editor, Preview(window).GetVisualDescendants().OfType<TextEditor>().Single());
        Assert.Equal("Hello *world*", editor.Text.TrimEnd());
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", "* a\n* b\n* c\n\nText", "* a\n** b\n** c\n\nText")]
    [InlineData("doc.md", "1. a\n2. b\n3. c\n\nText", "1. a\n   1. b\n   2. c\n\nText")]
    public void Tab_MovesTheSelectedItems_InOneStep(string file, string before, string after)
    {
        var (window, vm) = Open(before, EditorMode.Split);
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), file);
        Pump(window);
        var editor = SourceEditor(window);
        editor.TextArea.Focus();
        editor.Select(before.IndexOf('b'), 3 + before.IndexOf('c') - before.IndexOf('b') - 2); // b to c

        void Tab(RawInputModifiers mods)
        {
            window.KeyPress(Key.Tab, mods, PhysicalKey.Tab, null);
            Pump(window);
        }
        Tab(RawInputModifiers.None);
        Assert.Equal(after, editor.Text);
        Assert.StartsWith("b", editor.SelectedText); // the same words, to move on
        Assert.EndsWith("c", editor.SelectedText);
        editor.Undo();
        Assert.Equal(before, editor.Text);

        Tab(RawInputModifiers.None);
        Tab(RawInputModifiers.Shift);
        Assert.Equal(before, editor.Text);

        editor.CaretOffset = editor.Text.Length; // off a list, the editor's own tab
        editor.TextArea.ClearSelection();
        Tab(RawInputModifiers.None);
        Assert.StartsWith(before, editor.Text);
    }
}
