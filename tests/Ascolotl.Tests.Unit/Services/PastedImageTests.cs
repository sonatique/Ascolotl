namespace Ascolotl.Tests.Unit.Services;

using Ascolotl.App.Services;

public class PastedImageTests
{
    private static readonly string Doc = Path.Combine(Path.GetTempPath(), "doc-folder");

    [Theory]
    [InlineData("= Doc\n", false, "images", "images/")]
    [InlineData("= Doc\n:imagesdir: img\n", false, "img", "")]
    [InlineData("= Doc\r\n:imagesdir: pics/2026 \r\n", false, "pics/2026", "")]
    [InlineData(":imagesdir: .\n", false, ".", "")]
    [InlineData(":imagesdir: img\n", true, "images", "images/")] // Markdown has no imagesdir
    public void Place_IsTheImagesDirInsideTheDocumentsFolder(string text, bool markdown, string folder, string prefix)
    {
        var place = PastedImage.Place(Doc, text, markdown);
        Assert.NotNull(place);
        Assert.Equal(Path.GetFullPath(Path.Combine(Doc, folder)), place.Value.Folder);
        Assert.Equal(prefix, place.Value.Prefix);
    }

    [Fact]
    public void Place_ForADocumentAtTheDrivesRoot_IsInsideIt()
    {
        var drive = Path.GetPathRoot(Path.GetTempPath())!; // C:\ or /
        var place = PastedImage.Place(drive, "= Doc\n", markdown: false);
        Assert.NotNull(place);
        Assert.Equal(Path.Combine(drive, "images"), place.Value.Folder);
    }

    [Theory]
    [InlineData(":imagesdir: ../elsewhere\n")]
    [InlineData(":imagesdir: ../doc-folder-other\n")] // a name that only starts like the folder
    public void Place_OutsideTheDocumentsFolder_IsNone(string text)
        => Assert.Null(PastedImage.Place(Doc, text, markdown: false));

    [Fact]
    public void Place_AbsoluteImagesDir_IsNone()
        => Assert.Null(PastedImage.Place(Doc, $":imagesdir: {Path.GetTempPath()}\n", markdown: false));

    [Theory]
    [InlineData(false, true, "image::images/a.png[]")]
    [InlineData(false, false, "image:images/a.png[]")]
    [InlineData(true, true, "![](images/a.png)")]
    public void Reference_IsABlockOnItsOwnLine_ElseInline(bool markdown, bool ownLine, string expected)
        => Assert.Equal(expected, PastedImage.Reference("images/a.png", markdown, ownLine));

    [Theory]
    // Already where the document can name it: stays there.
    [InlineData("", false, "doc/pics/a.png", "image::pics/a.png[]", null)]
    [InlineData("", true, "doc/a.png", "![](a.png)", null)]
    [InlineData(":imagesdir: img\n", false, "doc/img/sub/a.png", "image::sub/a.png[]", null)]
    // Elsewhere, or with a name no macro holds: copied.
    [InlineData(":imagesdir: img\n", false, "doc/pics/a.png", "image::a.png[]", "doc/img/a.png")]
    [InlineData("", false, "other/a.png", "image::images/a.png[]", "doc/images/a.png")]
    [InlineData("", false, "other/Été [2026], 1.jpg", "image::images/Été-2026-1.jpg[]", "doc/images/Été-2026-1.jpg")]
    [InlineData("", true, "doc/my pics/a b.png", "![](images/a-b.png)", "doc/images/a-b.png")]
    [InlineData("", false, "docs/a.png", "image::images/a.png[]", "doc/images/a.png")] // a folder whose name only starts the same
    public async Task References_CopyOnlyWhatTheDocumentCannotName(string text, bool markdown, string file, string expected, string? copy)
    {
        var root = Directory.CreateTempSubdirectory("ascolotl-images").FullName;
        try
        {
            string At(string path) => Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(At("doc"));
            Directory.CreateDirectory(Path.GetDirectoryName(At(file))!);
            File.WriteAllText(At(file), "an image");

            Assert.Equal(expected, await PastedImage.ReferencesAsync([At(file)], At("doc"), text, markdown, ownLine: true, _ => { }));
            if (copy is not null) Assert.Equal("an image", File.ReadAllText(At(copy)));
            Assert.Equal(copy is null ? 1 : 2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task References_NeverPointAtANetworkShare()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("ascolotl-images").FullName;
        try
        {
            // Copied like any file from elsewhere; with no such share, there is nothing to show.
            Assert.Null(await PastedImage.ReferencesAsync([@"\\localhost\no-such-share\a.png"], root, "", false, true, _ => { }));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task References_NeverReplaceAFile_AndSayWhatFailed()
    {
        var root = Directory.CreateTempSubdirectory("ascolotl-images").FullName;
        try
        {
            var (doc, image) = (Path.Combine(root, "doc"), Path.Combine(root, "a.png"));
            Directory.CreateDirectory(Path.Combine(doc, "images"));
            File.WriteAllText(Path.Combine(doc, "images", "a.png"), "the first");
            File.WriteAllText(image, "the second");
            var said = new List<string>();

            var references = await PastedImage.ReferencesAsync([image, Path.Combine(root, "missing.png")], doc, "", false, ownLine: false, said.Add);

            Assert.Equal("image:images/a-2.png[]", references);
            Assert.Equal("the first", File.ReadAllText(Path.Combine(doc, "images", "a.png")));
            Assert.Contains("missing.png", said[^1]);
            Assert.Null(await PastedImage.ReferencesAsync([image], null, "", false, true, said.Add)); // a document not saved yet
            Assert.Equal(Ascolotl.Core.Resources.Strings.StatusSaveBeforePastingImage, said[^1]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
