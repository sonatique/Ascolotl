using System.Reflection;
using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Ascolotl.Core.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using AvaloniaEdit;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>Image files dropped on the source or on the page.</summary>
public sealed class ImageDropTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ascolotl-drop").FullName;
    private readonly string _elsewhere = Directory.CreateTempSubdirectory("ascolotl-from").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        Directory.Delete(_elsewhere, recursive: true);
    }

    public class LocalFile : DispatchProxy
    {
        public string File = "";

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_Path" => new Uri(File),
            "get_Name" => Path.GetFileName(File),
            _ => null,
        };
    }

    private string Image(string name)
    {
        var path = Path.Combine(_elsewhere, name);
        File.WriteAllBytes(path, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        return path;
    }

    private (MainWindow Window, MainWindowViewModel Vm) OpenSaved(string text, EditorMode mode, int debounceMs = 0)
    {
        var (window, vm) = Open(text, mode, debounceMs);
        vm.SelectedDocument!.FilePath = Path.Combine(_folder, "doc.adoc");
        vm.RequestRender(immediate: true);
        PumpRender(window);
        return (window, vm);
    }

    private static DragDropEffects Drop(MainWindow window, Point at, params string[] paths) => Drop(window, at, null, paths);

    /// <param name="afterCopy">What happens once the file is copied, while the page is still waited for.</param>
    private static DragDropEffects Drop(MainWindow window, Point at, Action? afterCopy, params string[] paths)
    {
        var data = new DataTransfer();
        foreach (var path in paths)
        {
            var file = DispatchProxy.Create<IStorageFile, LocalFile>();
            ((LocalFile)(object)file).File = path;
            var item = new DataTransferItem();
            item.Set(DataFormat.File, file);
            data.Add(item);
        }
        var effect = DragDropEffects.None;
        void Seen(object? sender, DragEventArgs e) => effect = e.DragEffects;
        window.AddHandler(DragDrop.DragOverEvent, Seen, handledEventsToo: true);
        window.DragDrop(at, RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        window.DragDrop(at, RawDragEventType.DragOver, data, DragDropEffects.Copy);
        window.RemoveHandler(DragDrop.DragOverEvent, Seen);
        window.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Copy);
        if (afterCopy is not null)
        {
            Thread.Sleep(200);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            afterCopy();
        }
        for (var i = 0; i < 30; i++)
        {
            Thread.Sleep(10); // the file is copied off the UI thread
            Pump(window);
        }
        PumpRender(window);
        return effect;
    }

    private static Point OfText(Window window, string text) =>
        Preview(window).GetVisualDescendants().OfType<TextBlock>().First(t => (t.Inlines?.Text ?? t.Text) == text) is var block
            ? block.TranslatePoint(new Point(3, block.Bounds.Height / 2), window)!.Value : default;

    [AvaloniaFact]
    public void OnTheSource_GoesWhereItWasDropped_NotAtTheCaret()
    {
        var (window, vm) = OpenSaved("First.\n\n\n\nLast.", EditorMode.Source);
        var editor = window.GetVisualDescendants().OfType<SourceEditorView>().Single().Editor;
        var line = editor.TextArea.TextView.GetVisualPosition(new TextViewPosition(3, 1), AvaloniaEdit.Rendering.VisualYPosition.LineMiddle)
                   - editor.TextArea.TextView.ScrollOffset;

        var effect = Drop(window, editor.TextArea.TextView.TranslatePoint(line, window)!.Value + new Point(2, 0), Image("my photo.PNG"));

        Assert.Equal(DragDropEffects.Copy, effect); // the editor itself refuses files
        Assert.Equal("First.\n\nimage::images/my-photo.PNG[]\n\nLast.", vm.SelectedDocument!.SourceText);
        Assert.True(File.Exists(Path.Combine(_folder, "images", "my-photo.PNG")));
    }

    [AvaloniaFact]
    public void OnThePage_GoesAfterTheBlockAbove_OneUndoStep()
    {
        var (window, vm) = OpenSaved("First.\n\nLast.", EditorMode.Wysiwyg);

        Drop(window, OfText(window, "First."), Image("a.png"), Image("b.png"));

        Assert.Equal("First.\n\nimage::images/a.png[]\n\nimage::images/b.png[]\n\nLast.", vm.SelectedDocument!.SourceText);
        vm.UndoCommand.Execute(null);
        Assert.Equal("First.\n\nLast.", vm.SelectedDocument.SourceText);
    }

    [AvaloniaTheory]
    [InlineData("First.")]
    [InlineData("----\nFirst.\n----")] // a box of source
    public void OnThePage_WithATextOpen_KeepsWhatWasTyped(string first)
    {
        var (window, vm) = OpenSaved(first + "\n\nLast.", EditorMode.Wysiwyg);
        var editor = OpenInlineEditor(window);
        editor.Document.Insert(editor.Text.IndexOf("First.", StringComparison.Ordinal), "Typed. ");

        Drop(window, OfText(window, "Last."), Image("a.png"));

        Assert.Equal(first.Replace("First.", "Typed. First.") + "\n\nLast.\n\nimage::images/a.png[]", vm.SelectedDocument!.SourceText.TrimEnd());
    }

    [AvaloniaFact]
    public void OnThePage_ThenAnotherTab_LeavesThatOneAlone()
    {
        var (window, vm) = OpenSaved("First.\n\nLast.", EditorMode.Wysiwyg, debounceMs: 5000);
        var dropped = vm.SelectedDocument!;
        var at = OfText(window, "Last.");
        dropped.SourceText = "First, changed.\n\nLast."; // its page is not drawn again yet
        Drop(window, at, () =>
        {
            vm.NewDocumentCommand.Execute(null);
            vm.SelectedDocument!.SourceText = "Other.";
            vm.RequestRender(immediate: true);
        }, Image("a.png"));

        Assert.NotSame(dropped, vm.SelectedDocument);
        Assert.Equal("Other.", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaTheory]
    [InlineData(EditorMode.Read)]
    [InlineData(EditorMode.Wysiwyg)] // in Page Preview
    public void OnAPageOnlyToRead_ChangesNothing(EditorMode mode)
    {
        var (window, vm) = OpenSaved("First.\n\nLast.", mode);
        if (mode == EditorMode.Wysiwyg) vm.PagePreview = true;
        PumpRender(window);

        Drop(window, new Point(500, 300), Image("a.png"));

        Assert.Equal("First.\n\nLast.", vm.SelectedDocument!.SourceText);
        Assert.False(Directory.Exists(Path.Combine(_folder, "images")));
    }

    [AvaloniaFact]
    public void InATableCell_IsInline()
    {
        var (window, vm) = OpenSaved("|===\n|One |\n|===", EditorMode.Wysiwyg);
        var cell = OfText(window, "One") + new Point(400, 0); // the empty cell
        window.MouseDown(cell, MouseButton.Left);
        window.MouseUp(cell, MouseButton.Left);
        Pump(window);
        var editor = Preview(window).GetVisualDescendants().OfType<TextEditor>().Single();

        Drop(window, editor.TranslatePoint(new Point(3, 5), window)!.Value, Image("a.png"));
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        PumpRender(window);

        Assert.Contains("image:images/a.png[]", vm.SelectedDocument!.SourceText);
        Assert.DoesNotContain("image::", vm.SelectedDocument.SourceText);
    }
}
