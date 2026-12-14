namespace Ascolotl.Core.Services;

public static class PrintFiles
{
    public static string Folder => Path.Combine(TempFolder, "print");

    /// <summary>
    /// The app's own folder for files of no lasting use. Per user: on Linux not the shared /tmp, where
    /// another user could put a link in its place and have Print delete or read the files it leads to.
    /// </summary>
    public static string TempFolder => Path.Combine(
        OperatingSystem.IsLinux()
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create)
            : Path.GetTempPath(),
        "Ascolotl");

    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    /// <summary>
    /// Deletes the print files in <paramref name="folder"/> older than <paramref name="lifetime"/>,
    /// so a folder print after print does not grow without limit. A file still open in a viewer
    /// stays (it goes on the next print), and a folder that is not there is not an error.
    /// </summary>
    public static void RemoveOlderThan(string folder, TimeSpan lifetime)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(folder, "*.pdf").ToList(); // list it before deleting from it
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            return;
        }

        var cutoff = DateTime.UtcNow - lifetime;
        foreach (var file in files)
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                    File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Open in a viewer, or not ours to remove: it goes on the next print.
            }
        }
    }
}
