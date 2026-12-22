using System.Reflection;
using System.Text;
using Ascolotl.App.Services;
using Ascolotl.Core.Resources;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Platform.Storage;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>The file service on real files, its pickers answering for the user: the code the
/// window's tests leave to a stand-in.</summary>
public sealed class AvaloniaFileServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ascolotl-files-{Guid.NewGuid():N}");
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    public AvaloniaFileServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>What the user picks: a path, a place that is no file on this computer, or null for Cancel.</summary>
    private sealed record Picks(string? Saved = null, string? Opened = null, string? Folder = null, Uri? Elsewhere = null)
    {
        public FilePickerSaveOptions? SaveOptions { get; set; }
        public FilePickerOpenOptions? OpenOptions { get; set; }
    }

    private static AvaloniaFileService Service(Picks picks) => new(() => Proxy<IStorageProvider>((name, args) => name switch
    {
        nameof(IStorageProvider.SaveFilePickerAsync) => Task.FromResult(Picked((FilePickerSaveOptions)args![0]!, picks)),
        nameof(IStorageProvider.OpenFilePickerAsync) => Task.FromResult<IReadOnlyList<IStorageFile>>(
            (picks.OpenOptions = (FilePickerOpenOptions)args![0]!) is var _ && picks.Elsewhere is { } far ? [Item<IStorageFile>(far)] : picks.Opened is { } open ? [Item<IStorageFile>(new Uri(open))] : []),
        nameof(IStorageProvider.OpenFolderPickerAsync) => Task.FromResult<IReadOnlyList<IStorageFolder>>(
            picks.Elsewhere is { } far ? [Item<IStorageFolder>(far)] : picks.Folder is { } folder ? [Item<IStorageFolder>(new Uri(folder))] : []),
        _ => throw new NotSupportedException(name),
    }));

    private static IStorageFile? Picked(FilePickerSaveOptions options, Picks picks)
    {
        picks.SaveOptions = options;
        return picks.Elsewhere is { } far ? Item<IStorageFile>(far) : picks.Saved is { } path ? Item<IStorageFile>(new Uri(path)) : null;
    }

    private static T Item<T>(Uri at) where T : class, IStorageItem => Proxy<T>((name, _) => name switch
    {
        "get_Path" => at,
        "get_Name" => at.Segments[^1],
        "Dispose" => null,
        _ => throw new NotSupportedException(name),
    });

    private static T Proxy<T>(Func<string, object?[]?, object?> answer) where T : class
    {
        var proxy = DispatchProxy.Create<T, Answering>();
        ((Answering)(object)proxy).Answer = answer;
        return proxy;
    }

    public class Answering : DispatchProxy
    {
        public Func<string, object?[]?, object?> Answer { get; set; } = (name, _) => throw new NotSupportedException(name);
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Answer(method!.Name, args);
    }

    [Fact]
    public async Task SaveAs_ToANewFile_WritesIt_AndGivesItsPath()
    {
        var path = Path.Combine(_dir, "new.adoc");

        var saved = await Service(new Picks(Saved: path)).SaveFileAsAsync("Untitled.adoc", "= Title\n", Utf8);

        Assert.Equal(path, saved);
        Assert.Equal("= Title\n", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task SaveAs_OverAFileTheUserChose_ReplacesIt()
    {
        var path = Path.Combine(_dir, "old.adoc");
        File.WriteAllText(path, "old");

        await Service(new Picks(Saved: path)).SaveFileAsAsync("doc.adoc", "new", Utf8);

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task SaveAs_Cancelled_WritesNothing()
    {
        Assert.Null(await Service(new Picks()).SaveFileAsAsync("doc.adoc", "text", Utf8));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task SaveAs_IntoAFolderThatIsGone_Throws_AndLeavesNothing()
    {
        // The window reports a throw as "could not save"; a quiet null would read as Cancel.
        var path = Path.Combine(_dir, "gone", "doc.adoc");

        await Assert.ThrowsAnyAsync<IOException>(() => Service(new Picks(Saved: path)).SaveFileAsAsync("doc.adoc", "text", Utf8));
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task SaveAs_ToAPlaceThatIsNoFileHere_Throws_SoTheUserIsTold()
    {
        // A quiet null would read as Cancel: the user would believe it saved.
        var error = await Assert.ThrowsAnyAsync<IOException>(() =>
            Service(new Picks(Elsewhere: new Uri("sftp://server/share/doc.adoc"))).SaveFileAsAsync("doc.adoc", "text", Utf8));

        Assert.Equal(Strings.SaveNotOnThisComputer, error.Message);
    }

    [Fact]
    public async Task ThePickers_ThrowForAPlaceThatIsNoFileHere()
    {
        var service = Service(new Picks(Elsewhere: new Uri("sftp://server/share/out.pdf")));

        await Assert.ThrowsAnyAsync<IOException>(() => service.PickSavePathAsync("out", "pdf", "PDF"));
        await Assert.ThrowsAnyAsync<IOException>(() => service.PickOpenFilePathAsync("Import", "Word", ["*.docx"]));
        await Assert.ThrowsAnyAsync<IOException>(() => service.PickFolderAsync());
    }

    [Fact]
    public async Task Open_APlaceThatIsNoFileHere_ComesWithoutText_SoTheUserIsTold()
    {
        var opened = await Service(new Picks(Elsewhere: new Uri("sftp://server/share/doc.adoc"))).OpenFileAsync();

        Assert.Equal(("doc.adoc", null), (opened!.Value.Path, opened.Value.Content)); // the window says it could not open doc.adoc
    }

    [Theory]
    [InlineData("notes.md", "md")]
    [InlineData("notes.markdown", "md")]
    [InlineData("notes.adoc", "adoc")]
    [InlineData("Untitled", "adoc")]
    public async Task SaveAs_OffersTheDocumentsOwnKindFirst(string name, string extension)
    {
        var picks = new Picks();

        await Service(picks).SaveFileAsAsync(name, "text", Utf8);

        Assert.Equal(name, picks.SaveOptions!.SuggestedFileName);
        Assert.Equal(extension, picks.SaveOptions.DefaultExtension);
        Assert.Contains($"*.{extension}", picks.SaveOptions.FileTypeChoices![0].Patterns!);
    }

    [Fact]
    public async Task Save_AfterTheFileWasDeleted_WritesItAgain()
    {
        var path = Path.Combine(_dir, "doc.adoc");
        File.WriteAllText(path, "old");
        File.Delete(path);

        await Service(new Picks()).SaveFileAsync(path, "kept", Utf8);

        Assert.Equal("kept", File.ReadAllText(path));
    }

    [Fact]
    public async Task Save_AHiddenFile_WritesIt_AndItStaysHidden()
    {
        if (!OperatingSystem.IsWindows()) return; // hidden is a name, not an attribute, elsewhere
        var path = Path.Combine(_dir, "doc.adoc");
        File.WriteAllText(path, "old");
        File.SetAttributes(path, FileAttributes.Hidden);

        await Service(new Picks()).SaveFileAsync(path, "new", Utf8);

        Assert.Equal("new", File.ReadAllText(path));
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
    }

    [Fact]
    public async Task Save_AReadOnlyFile_IsRefused_AndKeepsIt()
    {
        var path = Path.Combine(_dir, "doc.adoc");
        File.WriteAllText(path, "old");
        File.SetAttributes(path, FileAttributes.ReadOnly);

        await Assert.ThrowsAnyAsync<Exception>(() => Service(new Picks()).SaveFileAsync(path, "new", Utf8));

        Assert.Equal("old", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Open_ReadsTheChosenFile_AndAMissingOneComesWithoutText()
    {
        var path = Path.Combine(_dir, "doc.adoc");
        File.WriteAllText(path, "= Doc\n");

        var opened = await Service(new Picks(Opened: path)).OpenFileAsync();
        var missing = await Service(new Picks(Opened: Path.Combine(_dir, "gone.adoc"))).OpenFileAsync();

        Assert.Equal((path, "= Doc\n"), (opened!.Value.Path, opened.Value.Content!.Text));
        Assert.Null(missing!.Value.Content); // the window says it could not be read
        Assert.Null(await Service(new Picks()).OpenFileAsync());
    }

    [Fact]
    public async Task Open_ShowsTheFilesItConverts_AndLeavesThemUnread()
    {
        var path = Path.Combine(_dir, "doc.pdf");
        File.WriteAllBytes(path, [0x25, 0x50, 0x44, 0x46]);
        var picks = new Picks(Opened: path);

        var opened = await Service(picks).OpenFileAsync();

        Assert.Equal((path, null), (opened!.Value.Path, opened.Value.Content)); // the window converts it
        var shown = picks.OpenOptions!.FileTypeFilter![0].Patterns!;
        foreach (var pattern in new[] { "*.adoc", "*.md", "*.docx", "*.pdf", "*.html", "*.htm" })
            Assert.Contains(pattern, shown);
    }

    [Fact]
    public async Task ThePickers_GiveTheChosenPath_OrNullForCancel()
    {
        var file = Path.Combine(_dir, "out.pdf");
        var service = Service(new Picks(Saved: file, Opened: file, Folder: _dir));

        Assert.Equal(file, await service.PickSavePathAsync("out", "pdf", "PDF"));
        Assert.Equal(file, await service.PickOpenFilePathAsync("Import", "Word", ["*.docx"]));
        Assert.Equal(Path.TrimEndingDirectorySeparator(_dir), Path.TrimEndingDirectorySeparator((await service.PickFolderAsync())!));
        var cancelled = Service(new Picks());
        Assert.Null(await cancelled.PickSavePathAsync("out", "pdf", "PDF"));
        Assert.Null(await cancelled.PickOpenFilePathAsync("Import", "Word", ["*.docx"]));
        Assert.Null(await cancelled.PickFolderAsync());
    }

    [AvaloniaFact]
    public async Task ReadFile_LockedByAnotherProgram_ReturnsNullInsteadOfThrowing()
    {
        var path = Path.Combine(_dir, "locked.adoc");
        File.WriteAllText(path, "= Locked");
        var service = new AvaloniaFileService(new Window());
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Null(await service.ReadFileAsync(path));
        Assert.Null(await service.ReadFileAsync(Path.Combine(_dir, "missing.adoc")));
    }
}
