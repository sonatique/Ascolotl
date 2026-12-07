using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using static Ascolotl.Tests.Unit.Ui.FormattingTests;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>The toolbar beyond formatting: its menus, its view toggles, and » in a narrow window.</summary>
public sealed class ToolbarTests
{
    private static string Plain(string menuText) => menuText.Replace("_", "").TrimEnd('.', '…');

    private static List<string?> Headers(ItemCollection items) =>
        items.Select(i => (i as MenuItem)?.Header as string).ToList();

    [AvaloniaFact]
    public void NarrowWindow_FoldsTheLastTools_BehindMore_WhichStillRunsThem()
    {
        var (window, vm) = Open("Some words here.", EditorMode.Split); // 1000 px: too narrow for every tool
        var bar = window.GetVisualDescendants().OfType<Toolbar>().Single();
        var quote = ToolbarButton(window, Strings.FormatQuote);
        Assert.Contains(bar.Folded, group => group.IsVisualAncestorOf(quote));
        Assert.DoesNotContain(bar.Folded, group => group.IsVisualAncestorOf(ToolbarButton(window, Strings.CommandSave)));

        var editor = SourceEditor(window);
        editor.TextArea.Focus();
        editor.Select(5, 5);
        var more = ToolbarButton(window, Strings.ToolbarMore);
        more.Flyout!.ShowAt(more);
        Pump(window);
        var items = ((MenuFlyout)more.Flyout).Items.OfType<MenuItem>().ToList();
        Assert.DoesNotContain(items, i => i.Header as string == Strings.CommandSave); // only what folded
        items.Single(i => i.Header as string == Strings.FormatQuote).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump(window);
        Assert.Equal("____\nSome words here.\n____", vm.SelectedDocument!.SourceText);

        window.Width = 1600;
        Pump(window);
        Assert.Empty(bar.Folded);
        var strip = window.GetVisualDescendants().OfType<ToolbarStrip>().Single();
        Assert.True(more.Bounds.X >= strip.Bounds.Width, "» goes when nothing is folded");
    }

    [AvaloniaFact]
    public void ViewToggles_ShowWhereTheyApply_AndWhichAreOn()
    {
        var (window, vm) = Open("= Doc\n\nWords.\n", EditorMode.Split);
        var bar = window.GetVisualDescendants().OfType<Toolbar>().Single();
        string[] Shown() => bar.GetVisualDescendants().OfType<ToggleButton>().Where(b => b.IsEffectivelyVisible)
            .Select(b => AutomationProperties.GetName(b)!).ToArray();
        ToggleButton Toggle(string name) => bar.GetVisualDescendants().OfType<ToggleButton>().Single(b => AutomationProperties.GetName(b) == name);
        string titleToc = Plain(Strings.ShowTitleTOC), pages = Plain(Strings.PagePreview), fit = Plain(Strings.FitWidth),
            sync = Plain(Strings.SyncScrolling), outline = Plain(Strings.ToggleOutline);

        vm.PagePreview = false;
        Pump(window);
        Assert.Equal([titleToc, pages, sync, outline], Shown());
        vm.PagePreview = true;
        Pump(window);
        Assert.Equal([titleToc, pages, fit, sync, outline], Shown()); // Fit Width fits pages
        Assert.True(Toggle(pages).IsChecked);
        vm.EditorMode = EditorMode.Read;
        Pump(window);
        Assert.Equal([titleToc, pages, fit, outline], Shown()); // nothing to scroll along with
        vm.EditorMode = EditorMode.Source;
        Pump(window);
        Assert.Equal([outline], Shown()); // no preview

        var shown = vm.ShowOutlinePane;
        Assert.Equal(shown, Toggle(outline).IsChecked);
        Click(window, Toggle(outline));
        Assert.Equal(!shown, vm.ShowOutlinePane);
        Assert.Equal(!shown, Toggle(outline).IsChecked);
    }

    [AvaloniaFact]
    public void MenuButtons_OpenTheMenusOwnItems_WorkingBeforeTheyOpen()
    {
        var (window, vm) = Open("Words.", EditorMode.Split);
        var menus = window.FindControl<AppMenus>("HamburgerMenuItem")!;
        MenuFlyout Flyout(string name) => (MenuFlyout)ToolbarButton(window, name).Flyout!;

        Assert.Equal(Headers(menus.StyleMenu.Items), Headers(Flyout(Plain(Strings.Style)).Items));
        Assert.Equal(Headers(menus.ImportMenu.Items), Headers(Flyout(Plain(Strings.Import)).Items));
        Assert.Equal(Headers(menus.ExportMenu.Items), Headers(Flyout(Plain(Strings.Export)).Items));
        // Bound to the window's data while closed, so » can copy them.
        Assert.Same(vm.ExportCommand, Flyout(Plain(Strings.Export)).Items.OfType<MenuItem>().First(i => i.Header as string == Strings.HTML).Command);
        Assert.Same(vm.ExportCommand, ToolbarButton(window, Strings.CommandExportAsPDF).Command);
    }

    [AvaloniaFact]
    public void RecentFilesArrow_OpensTheRecentFiles_OnlyOnceThereAreSome()
    {
        var (window, vm) = Open("Words.", EditorMode.Split);
        var recent = ToolbarButton(window, Plain(Strings.RecentFiles));
        vm.LoadRecentFiles([]);
        Pump(window);
        Assert.False(recent.IsEnabled);

        var path = Path.Combine(Path.GetTempPath(), "my_notes.adoc");
        vm.LoadRecentFiles([path]);
        Pump(window);
        Assert.True(recent.IsEnabled);
        Assert.Equal([path.Replace("_", "__")], Headers(((MenuFlyout)recent.Flyout!).Items));
    }
}
