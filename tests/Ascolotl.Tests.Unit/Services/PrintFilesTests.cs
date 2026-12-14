using Ascolotl.Core.Services;

namespace Ascolotl.Tests.Unit.Services;

public class PrintFilesTests
{
    [Fact]
    public void OldPrintFiles_AreRemoved_AndTheOthersStay()
    {
        var folder = Directory.CreateTempSubdirectory("print-").FullName;
        try
        {
            var old = Path.Combine(folder, "old.pdf");
            var fresh = Path.Combine(folder, "fresh.pdf");
            var notes = Path.Combine(folder, "notes.txt");
            File.WriteAllText(old, "old");
            File.WriteAllText(fresh, "fresh");
            File.WriteAllText(notes, "notes");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));

            PrintFiles.RemoveOlderThan(folder, TimeSpan.FromDays(1));

            Assert.False(File.Exists(old));
            Assert.True(File.Exists(fresh));
            Assert.True(File.Exists(notes));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AMissingFolder_IsNoError()
    {
        PrintFiles.RemoveOlderThan(Path.Combine(Path.GetTempPath(), "print-gone-" + Guid.NewGuid().ToString("N")), TimeSpan.FromDays(1));
    }
}
