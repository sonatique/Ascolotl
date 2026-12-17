using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>A picture on the page: a click takes it, its corner drags its size, and its bar and menu have its tools.</summary>
public sealed class PictureToolsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ascolotl-picture").FullName;

    public PictureToolsTests() => File.WriteAllText(Path.Combine(_dir, "cat.svg"),
        """<svg xmlns="http://www.w3.org/2000/svg" width="400" height="200"><rect width="400" height="200" fill="red"/></svg>""");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private (MainWindow Window, MainWindowViewModel Vm) OpenPage(string text, string file = "doc.adoc")
    {
        var (window, vm) = Open(text, EditorMode.Wysiwyg);
        vm.SelectedDocument!.FilePath = Path.Combine(_dir, file);
        Render(window, vm);
        return (window, vm);
    }

    private static void Render(MainWindow window, MainWindowViewModel vm)
    {
        vm.RequestRender(immediate: true);
        PumpRender(window);
        for (var i = 0; i < 100 && !Preview(window).GetVisualDescendants().OfType<Image>().Any(p => p.Source is not null); i++)
        {
            Thread.Sleep(10); // the picture is read aside
            PumpRender(window);
        }
    }

    private static Rect Picture(Window window)
    {
        var picture = Preview(window).GetVisualDescendants().OfType<Image>().First(p => p.Source is not null);
        return new Rect(picture.TranslatePoint(default, window)!.Value, picture.Bounds.Size);
    }

    private static Border? Handle(Window window) => Preview(window).GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("size-handle")) is { IsVisible: true } handle ? handle : null;

    private static List<string?> Bar(Window window) => [.. Preview(window).GetVisualDescendants().OfType<Button>()
        .Where(b => b.Classes.Contains("format-action") && b.IsEffectivelyVisible).Select(b => b.Content as string)];

    private static void ClickAt(Window window, Point p)
    {
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        PumpRender(window);
    }

    private static void Drag(Window window, double by, bool drop = true)
    {
        var from = Handle(window)!.TranslatePoint(new Point(6, 6), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from + new Point(by / 2, 0));
        PumpRender(window);
        window.MouseMove(from + new Point(by, 3));
        PumpRender(window);
        if (!drop) return;
        window.MouseUp(from + new Point(by, 3), MouseButton.Left);
        PumpRender(window);
    }

    [AvaloniaFact]
    public void ClickTakesThePicture_AndItsCornerDragsItsSize()
    {
        var (window, vm) = OpenPage("Before.\n\nimage::cat.svg[A cat]\n\nAfter.\n");
        Assert.Equal(400, Picture(window).Width);
        Assert.Null(Handle(window));

        ClickAt(window, Picture(window).Center);
        Assert.DoesNotContain(Preview(window).GetVisualDescendants().OfType<TextEditor>(), e => !e.IsReadOnly);
        Assert.Equal([Strings.PictureChange, Strings.MenuEditSource], Bar(window));

        Drag(window, -150);
        Assert.Equal("Before.\n\nimage::cat.svg[A cat,width=250]\n\nAfter.\n", vm.SelectedDocument!.SourceText);
        Render(window, vm);
        Assert.Equal(250, Picture(window).Width);
        Assert.NotNull(Handle(window)); // the keyboard is still on it
        Assert.Equal([Strings.PictureChange, "100 %", Strings.MenuEditSource], Bar(window));

        Drag(window, 600); // no wider than the picture is
        Assert.Equal("Before.\n\nimage::cat.svg[A cat]\n\nAfter.\n", vm.SelectedDocument.SourceText);
        vm.UndoCommand.Execute(null);
        Assert.Contains("width=250", vm.SelectedDocument.SourceText);
    }

    [AvaloniaFact]
    public void Escape_LeavesTheSizeAsItWas()
    {
        const string text = "image::cat.svg[A cat,300,150]\n";
        var (window, vm) = OpenPage(text);
        ClickAt(window, Picture(window).Center);
        Drag(window, -100, drop: false);
        Assert.Equal(200, Picture(window).Width);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        PumpRender(window);
        Assert.Equal(300, Picture(window).Width);
        window.MouseUp(default, MouseButton.Left);
        Assert.Equal(text, vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Menu_SetsTheWidth_ForTheKeyboard()
    {
        var (window, vm) = OpenPage("image::cat.svg[A cat]\n");
        ClickAt(window, Picture(window).Center);
        ContextMenu? opened = null;
        using (ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => opened = menu))
        {
            window.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            Pump(window);
        }
        var width = opened!.Items.OfType<MenuItem>().Single(i => i.Header as string == Strings.PictureWidth);
        width.ItemsSource!.OfType<MenuItem>().Single(i => i.Header as string == "50 %").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("image::cat.svg[A cat,width=200]\n", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void SecondClick_OpensTheSource()
    {
        var (window, _) = OpenPage("image::cat.svg[A cat]\n");
        var p = Picture(window).Center;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        ClickAt(window, p);
        Assert.Equal("image::cat.svg[A cat]", Preview(window).GetVisualDescendants().OfType<TextEditor>().Single(e => !e.IsReadOnly).Text);
        Assert.DoesNotContain(Strings.PictureChange, Bar(window));
    }

    [AvaloniaTheory]
    [InlineData("image::cat.svg[A cat]\n", "doc.adoc")]
    [InlineData("Text.\n\n![A cat](cat.svg)\n", "doc.md")]
    public void UndoOfASize_AtTheEndOfTheDocument_GivesItBack(string text, string file)
    {
        var (window, vm) = OpenPage(text, file);
        ClickAt(window, Picture(window).Center);
        Drag(window, -100);
        Render(window, vm);
        Assert.Equal(300, Picture(window).Width, 1.0);

        window.KeyPress(Key.Z, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.None, null);
        PumpRender(window);
        Render(window, vm);
        Assert.Equal(text, vm.SelectedDocument!.SourceText);
        Assert.Equal(400, Picture(window).Width, 1.0);
        Assert.NotNull(Handle(window));
    }

    [AvaloniaFact]
    public void MarkdownPicture_HasItsSizeInATag()
    {
        var (window, vm) = OpenPage("![A cat](cat.svg)\n\n![A dog][dog]\n\n[dog]: cat.svg\n", "doc.md");
        ClickAt(window, Picture(window).Center);
        Assert.Equal([Strings.PictureChange, Strings.MenuEditSource], Bar(window));
        Drag(window, -100);
        Render(window, vm);
        Assert.StartsWith("<img src=\"cat.svg\" alt=\"A cat\" width=\"300\">\n", vm.SelectedDocument!.SourceText);
        Assert.Equal(300, Picture(window).Width, 1.0);
        Assert.Contains("100 %", Bar(window));

        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.None, null); // its file is written elsewhere
        Pump(window);
        Assert.Equal([Strings.PictureChange, Strings.MenuEditSource], Bar(window));
        Assert.Null(Handle(window));
    }
}
