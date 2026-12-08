using Ascolotl.Core.Models;
using Ascolotl.Core.ViewModels;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>The Files tree's name filter and the folders it keeps expanded.</summary>
public sealed class ProjectTreeFilterTests
{
    [AvaloniaFact]
    public void TheFilter_HidesOtherNames_AndTheRememberedFolder_StaysExpanded()
    {
        var dir = Directory.CreateTempSubdirectory("ascolotl-filter-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "chapter-one.adoc"), "= One\n");
            var part = Directory.CreateDirectory(Path.Combine(dir.FullName, "part-two"));
            File.WriteAllText(Path.Combine(part.FullName, "intro.adoc"), "= Two\n");

            var (window, vm) = Open("One.\n", EditorMode.Split);
            vm.RestoreExpandedFolders([part.FullName]);
            vm.LoadProjectFolder(dir.FullName);
            vm.ShowOutlinePane = true;
            vm.SidebarFilesActive = true;
            Pump(window);
            var tree = window.FindControl<TreeView>("ProjectTree")!;

            var nodes = vm.ProjectRoots.SelectMany(r => r.Children.Prepend(r)).ToList();
            var two = nodes.Single(n => n.Name == "part-two");
            var one = nodes.Single(n => n.Name == "chapter-one.adoc");
            Assert.True(two.IsExpanded);
            Assert.Contains(part.FullName, vm.ExpandedProjectFolders);

            var box = window.FindControl<TextBox>("ProjectFilterBox")!;
            box.Text = "intro";
            Pump(window);
            Assert.Equal("intro", vm.ProjectFilter);
            Assert.True(two.IsVisible);
            Assert.True(Assert.Single(two.Children).IsVisible);
            Assert.False(one.IsVisible);
            Assert.False(Assert.IsType<TreeViewItem>(tree.TreeContainerFromItem(one)).IsVisible);

            // Collapsing a folder is a choice, so it is not brought back next run.
            two.IsExpanded = false;
            Assert.Empty(vm.ExpandedProjectFolders);

            box.Text = "";
            Pump(window);
            Assert.All(nodes, n => Assert.True(n.IsVisible));
            Assert.True(Assert.IsType<TreeViewItem>(tree.TreeContainerFromItem(one)).IsVisible);
        }
        finally
        {
            Directory.Delete(dir.FullName, recursive: true);
        }
    }
}
