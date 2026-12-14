using Ascolotl.Core.ViewModels;
using Ascolotl.Tests.Unit.Mocks;

namespace Ascolotl.Tests.Unit.ViewModels;

public sealed class ProjectTreeTests
{
    private static MainWindowViewModel CreateViewModel() =>
        new(new MockFileService(), new MockDialogService(), new MockRenderService(), new MockExportService(),
            new MockRecoveryStore(), new MockSessionStore(), new MockAppLog(), debounceMs: 0);

    [Fact]
    public async Task ASave_KeepsTheTreesRows_AndANewFileStillShows()
    {
        var root = Directory.CreateTempSubdirectory("tree-").FullName;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null); // only the test's refreshes run, not the watcher's
        var vm = CreateViewModel();
        try
        {
            var guide = Path.Combine(root, "guide.adoc");
            File.WriteAllText(guide, "= Guide\n");
            vm.LoadProjectFolder(root);
            var rows = vm.ProjectRoots.ToList();

            File.WriteAllText(guide, "= Guide\n\nMore.\n");
            vm.RefreshTreeAfterChange();
            await vm.PendingTreeRefresh;

            Assert.Equal(rows, vm.ProjectRoots, ReferenceEqualityComparer.Instance);

            File.WriteAllText(Path.Combine(root, "added.adoc"), "= Added\n");
            vm.RefreshTreeAfterChange();
            await vm.PendingTreeRefresh;

            Assert.Equal(["added.adoc", "guide.adoc"], vm.ProjectRoots.Select(node => node.Name));
        }
        finally
        {
            vm.Dispose();
            SynchronizationContext.SetSynchronizationContext(previous);
            Directory.Delete(root, recursive: true);
        }
    }
}
