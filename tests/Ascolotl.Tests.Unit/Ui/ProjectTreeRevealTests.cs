using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Ascolotl.Core.ViewModels;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>Switching tabs reveals the open document in the Files tree, folders
/// expanded, and does something sensible when the tree isn't laid out yet.</summary>
public sealed class ProjectTreeRevealTests
{
    /// <summary>A project tree made by hand: no disk folder, no refresh, just roots.</summary>
    private static (MainWindow Window, MainWindowViewModel Vm, ProjectNode Folder, ProjectNode Document)
        OpenWithSyntheticProject(bool showSidebar)
    {
        var (window, vm) = Open("One.\n", EditorMode.Split);

        var folderPath = Path.Combine(Path.GetTempPath(), "ascolotl-project", "docs");
        var filePath = Path.Combine(folderPath, "page.adoc");

        var root = new ProjectNode { Name = "ascolotl-project", FullPath = Path.GetDirectoryName(folderPath)!, IsDirectory = true };
        var folder = new ProjectNode { Name = "docs", FullPath = folderPath, IsDirectory = true };
        var document = new ProjectNode { Name = "page.adoc", FullPath = filePath };
        folder.Children.Add(document);
        root.Children.Add(folder);

        vm.ProjectFolderPath = Path.GetDirectoryName(folderPath);
        vm.ProjectRoots.Add(root);
        vm.SelectedDocument!.FilePath = filePath;
        vm.ShowOutlinePane = showSidebar;
        Pump(window);

        return (window, vm, folder, document);
    }

    [AvaloniaFact]
    public void RevealingTheOpenDocument_ExpandsItsFolders_AndSelectsIt()
    {
        var (window, vm, folder, document) = OpenWithSyntheticProject(showSidebar: true);

        vm.SidebarFilesActive = true; // the reveal runs now the Files section is in front
        Pump(window);

        var tree = window.FindControl<TreeView>("ProjectTree")!;
        Assert.Same(document, tree.SelectedItem);
        Assert.True(Assert.IsType<TreeViewItem>(tree.TreeContainerFromItem(folder)).IsExpanded);
        Assert.True(folder.IsExpanded); // the container and the model agree
    }

    [AvaloniaFact]
    public void RevealingTheOpenDocument_WhenTheTreeIsNotLaidOut_StillSelectsIt()
    {
        var (window, vm, folder, document) = OpenWithSyntheticProject(showSidebar: false);

        vm.SidebarFilesActive = true; // the sidebar is hidden: no tree containers exist
        Pump(window);

        var tree = window.FindControl<TreeView>("ProjectTree")!;
        Assert.Same(document, tree.SelectedItem);
        // No container can open in a hidden tree: the model carries the expansion.
        Assert.True(tree.TreeContainerFromItem(folder) is not TreeViewItem { IsExpanded: true });
        Assert.True(folder.IsExpanded);

        // Shown later, the selection is where it belongs, and a reveal expands the folders.
        vm.ShowOutlinePane = true;
        Pump(window);
        vm.SidebarFilesActive = false;
        vm.SidebarFilesActive = true;
        Pump(window);

        Assert.Same(document, tree.SelectedItem);
        Assert.True(Assert.IsType<TreeViewItem>(tree.TreeContainerFromItem(folder)).IsExpanded);
    }
}
