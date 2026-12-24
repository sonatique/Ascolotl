using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.Services;
using Ascolotl.Core.ViewModels;
using Ascolotl.Tests.Unit.Mocks;

namespace Ascolotl.Tests.Unit.ViewModels;

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly MockFileService _fileService = new();
    private readonly MockDialogService _dialogService = new();
    private readonly MockRenderService _renderService = new();
    private readonly MockExportService _exportService = new();
    private readonly MockRecoveryStore _recoveryStore = new();
    private readonly MockSessionStore _sessionStore = new();
    private readonly MockAppLog _appLog = new();

    public MainWindowViewModelTests()
    {
        DocumentViewModel.ResetUntitledCounter();
    }

    private readonly List<string> _tempDirs = [];

    public void Dispose()
    {
        DocumentViewModel.ResetUntitledCounter();
        foreach (var dir in _tempDirs)
            try { Directory.Delete(dir, recursive: true); } catch { }
        foreach (var path in _tempFiles)
            File.Delete(path);
    }

    private MainWindowViewModel CreateViewModel()
        => new(_fileService, _dialogService, _renderService, _exportService,
               _recoveryStore, _sessionStore, _appLog, debounceMs: 0);

    // --- Constructor ---

    [Fact]
    public async Task ImportPlainText_OpensUnsavedTabNamedAfterTheSource()
    {
        var vm = CreateViewModel();
        _fileService.PickOpenFilePathResult = Path.Combine("in", "notes.txt");
        _fileService.ReadFileResult = "Hello\n- one\n";

        await vm.ImportCommand.ExecuteAsync(ImportFormat.PlainText);

        var doc = vm.SelectedDocument!;
        Assert.Equal("notes.adoc", doc.DisplayName);
        Assert.Null(doc.FilePath);
        Assert.True(doc.IsDirty);
        Assert.Equal("= notes\n\nHello\n\n* one\n", doc.SourceText);
        Assert.Equal(0, _fileService.SaveFileCalled + _fileService.SaveFileAsCalled);
    }

    [Fact]
    public async Task ImportPlainText_UnreadableFile_ShowsErrorDialog()
    {
        var vm = CreateViewModel();
        _fileService.PickOpenFilePathResult = "gone.txt";
        _fileService.ReadFileResult = null;

        await vm.ImportCommand.ExecuteAsync(ImportFormat.PlainText);

        Assert.Equal("Import Failed", Assert.Single(_dialogService.Errors).Title);
        Assert.Empty(vm.Documents);
    }

    private const string HtmlWithImage =
        "<html><body><h1>Page</h1><p>Hi</p><img src=\"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==\"></body></html>";

    private async Task<(MainWindowViewModel Vm, string Dir)> ImportHtmlWithImage()
    {
        var dir = Directory.CreateTempSubdirectory("ascolotl-import-").FullName;
        _tempDirs.Add(dir);
        var html = Path.Combine(dir, "page.html");
        File.WriteAllText(html, HtmlWithImage);
        var vm = new MainWindowViewModel(_fileService, _dialogService, _renderService, _exportService,
            _recoveryStore, _sessionStore, _appLog, debounceMs: 0, importService: new Ascolotl.Export.DocumentImportService());
        _fileService.PickOpenFilePathResult = html;
        await vm.ImportCommand.ExecuteAsync(ImportFormat.Html);
        return (vm, dir);
    }

    [Fact]
    public async Task OpenByPath_AWordHtmlOrPdfFile_OpensItConverted_AsAnUnsavedTab()
    {
        var dir = Directory.CreateTempSubdirectory("ascolotl-import-").FullName;
        _tempDirs.Add(dir);
        var html = Path.Combine(dir, "page.html");
        File.WriteAllText(html, HtmlWithImage);
        var vm = new MainWindowViewModel(_fileService, _dialogService, _renderService, _exportService,
            _recoveryStore, _sessionStore, _appLog, debounceMs: 0, importService: new Ascolotl.Export.DocumentImportService());

        Assert.True(await vm.OpenFileByPathAsync(html, EditorMode.Read));

        var doc = vm.SelectedDocument!;
        Assert.Equal(EditorMode.Read, doc.EditorMode); // as a file from the command line opens
        Assert.Equal("page.adoc", doc.DisplayName);
        Assert.Null(doc.FilePath); // the first save asks where: the HTML file stays as it is
        Assert.Contains("= Page", doc.SourceText);
        Assert.Equal(0, _fileService.ReadFileCalled);
    }

    [Fact]
    public async Task Open_APickedPdf_OpensItConverted_NotAsText()
    {
        var dir = Directory.CreateTempSubdirectory("ascolotl-import-").FullName;
        _tempDirs.Add(dir);
        var html = Path.Combine(dir, "page.htm");
        File.WriteAllText(html, HtmlWithImage);
        var vm = new MainWindowViewModel(_fileService, _dialogService, _renderService, _exportService,
            _recoveryStore, _sessionStore, _appLog, debounceMs: 0, importService: new Ascolotl.Export.DocumentImportService());
        _fileService.OpenFileResult = (html, HtmlWithImage);

        await vm.OpenDocumentCommand.ExecuteAsync(null);

        Assert.Equal("page.adoc", vm.SelectedDocument!.DisplayName);
        Assert.Contains("= Page", vm.SelectedDocument.SourceText);
        Assert.DoesNotContain("<html>", vm.SelectedDocument.SourceText);
    }

    [Theory]
    [InlineData("a.docx", ImportFormat.Word)]
    [InlineData("a.PDF", ImportFormat.Pdf)]
    [InlineData("a.html", ImportFormat.Html)]
    [InlineData("a.htm", ImportFormat.Html)]
    [InlineData("a.md", ImportFormat.Markdown)]
    [InlineData("a.markdown", ImportFormat.Markdown)]
    [InlineData("a.txt", ImportFormat.PlainText)]
    [InlineData("a.adoc", null)]
    [InlineData("a", null)]
    public void ImportFormat_OfAFile_IsTheOneItsExtensionNames(string path, ImportFormat? format)
    {
        Assert.Equal(format, ImportFormatExtensions.Of(path));
        Assert.Equal(format is ImportFormat.Word or ImportFormat.Pdf or ImportFormat.Html, ImportFormatExtensions.OpensConverted(path));
    }

    [Fact]
    public async Task ImportHtml_OpensUnsavedTab_ImagesWaitInPrivateFolder()
    {
        var (vm, dir) = await ImportHtmlWithImage();

        var doc = vm.SelectedDocument!;
        Assert.Equal("page.adoc", doc.DisplayName);
        Assert.Null(doc.FilePath);
        Assert.Contains("image::page-media/", doc.SourceText);
        Assert.Equal(doc.AssetDirectory, doc.BaseDirectory);
        Assert.Single(Directory.GetFiles(Path.Combine(doc.AssetDirectory!, "page-media")));
        Assert.Equal(["page.html"], Directory.GetFileSystemEntries(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ImportHtml_FirstSave_CopiesImagesBesideTheFile()
    {
        var (vm, dir) = await ImportHtmlWithImage();
        var doc = vm.SelectedDocument!;
        var assets = doc.AssetDirectory!;
        _fileService.SaveFileAsResult = Path.Combine(dir, "saved.adoc");

        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal(Path.Combine(dir, "saved.adoc"), doc.FilePath);
        Assert.Single(Directory.GetFiles(Path.Combine(dir, "page-media")));
        Assert.Null(doc.AssetDirectory);
        Assert.False(Directory.Exists(assets));
    }

    [Fact]
    public async Task ImportHtml_FirstSave_KeepsAnExistingImageOfTheSameName()
    {
        var (vm, dir) = await ImportHtmlWithImage();
        var image = Path.GetFileName(Directory.GetFiles(Path.Combine(vm.SelectedDocument!.AssetDirectory!, "page-media")).Single());
        Directory.CreateDirectory(Path.Combine(dir, "page-media"));
        File.WriteAllText(Path.Combine(dir, "page-media", image), "mine");
        _fileService.SaveFileAsResult = Path.Combine(dir, "page.adoc");

        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal("mine", File.ReadAllText(Path.Combine(dir, "page-media", image)));
        Assert.Equal("Images Not Replaced", Assert.Single(_dialogService.Errors).Title);
    }

    [Fact]
    public async Task ImportHtml_ClosedWithoutSaving_DeletesThePrivateFolder()
    {
        var (vm, _) = await ImportHtmlWithImage();
        var assets = vm.SelectedDocument!.AssetDirectory!;
        _dialogService.NextResult = SaveConfirmationResult.DontSave;

        await vm.CloseDocumentCommand.ExecuteAsync(vm.SelectedDocument);

        Assert.False(Directory.Exists(assets));
    }

    [Fact]
    public void EmptyState_HiddenWhileStartupOpensDocuments()
    {
        var vm = CreateViewModel();
        Assert.True(vm.HasNoDocuments);

        vm.OpeningDocuments = true;
        Assert.False(vm.HasNoDocuments);

        vm.OpeningDocuments = false;
        Assert.True(vm.HasNoDocuments);
    }

    [Fact]
    public void Constructor_InitializesEmptyDocuments()
    {
        var vm = CreateViewModel();

        Assert.Empty(vm.Documents);
        Assert.Null(vm.SelectedDocument);
    }

    // --- New Document ---

    [Fact]
    public void NewDocument_AddsDocumentToCollection()
    {
        var vm = CreateViewModel();

        vm.NewDocumentCommand.Execute(null);

        Assert.Single(vm.Documents);
    }

    [Fact]
    public void NewDocument_SetsSelectedDocument()
    {
        var vm = CreateViewModel();

        vm.NewDocumentCommand.Execute(null);

        Assert.NotNull(vm.SelectedDocument);
        Assert.Same(vm.Documents[0], vm.SelectedDocument);
    }

    // --- Close Document ---

    [Fact]
    public async Task CloseDocument_Clean_RemovesWithoutPrompt()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        var doc = vm.SelectedDocument!;

        await vm.CloseDocumentCommand.ExecuteAsync(doc);

        Assert.Empty(vm.Documents);
        Assert.Equal(0, _dialogService.ShowSaveConfirmationCalled);
    }

    [Fact]
    public async Task CloseDocument_SelectsNextDocument()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.NewDocumentCommand.Execute(null);
        var first = vm.Documents[0];
        var second = vm.Documents[1];
        vm.SelectedDocument = first;

        await vm.CloseDocumentCommand.ExecuteAsync(first);

        Assert.Same(second, vm.SelectedDocument);
    }

    [Fact]
    public async Task CloseDocument_LastDocument_SetsSelectedToNull()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        var doc = vm.SelectedDocument!;

        await vm.CloseDocumentCommand.ExecuteAsync(doc);

        Assert.Null(vm.SelectedDocument);
    }

    [Fact]
    public async Task CloseDocument_Dirty_Save_SavesAndCloses()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "original");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.SelectedDocument!.SourceText = "modified";
        _dialogService.NextResult = SaveConfirmationResult.Save;

        await vm.CloseDocumentCommand.ExecuteAsync(vm.SelectedDocument);

        Assert.Empty(vm.Documents);
        Assert.Equal(1, _fileService.SaveFileCalled);
        Assert.Equal(1, _dialogService.ShowSaveConfirmationCalled);
    }

    [Fact]
    public async Task CloseDocument_Dirty_DontSave_ClosesWithoutSaving()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "modified";
        _dialogService.NextResult = SaveConfirmationResult.DontSave;

        await vm.CloseDocumentCommand.ExecuteAsync(vm.SelectedDocument);

        Assert.Empty(vm.Documents);
        Assert.Equal(0, _fileService.SaveFileCalled);
        Assert.Equal(1, _dialogService.ShowSaveConfirmationCalled);
    }

    [Fact]
    public async Task CloseDocument_Dirty_Save_CancelledSaveAs_DoesNotClose()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "modified";
        _dialogService.NextResult = SaveConfirmationResult.Save;
        _fileService.SaveFileAsResult = null; // User cancels SaveAs picker

        await vm.CloseDocumentCommand.ExecuteAsync(vm.SelectedDocument);

        Assert.Single(vm.Documents);
        Assert.True(vm.SelectedDocument.IsDirty);
    }

    [Fact]
    public async Task CloseDocument_Dirty_Cancel_DoesNotClose()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "modified";
        _dialogService.NextResult = SaveConfirmationResult.Cancel;

        await vm.CloseDocumentCommand.ExecuteAsync(vm.SelectedDocument);

        Assert.Single(vm.Documents);
        Assert.Equal(1, _dialogService.ShowSaveConfirmationCalled);
    }

    // --- Close Tab ---

    [Fact]
    public async Task CloseTab_ClosesSelectedDocument()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);

        await vm.CloseTabCommand.ExecuteAsync(null);

        Assert.Empty(vm.Documents);
    }

    // --- Theme ---

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.System)]
    public void SetTheme_SetsCurrentTheme(AppTheme theme)
    {
        var vm = CreateViewModel();

        vm.SetThemeCommand.Execute(theme);

        Assert.Equal(theme, vm.CurrentTheme);
    }

    // --- Open Document ---

    [Fact]
    public async Task OpenDocument_AddsDocumentWithContent()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "= Hello\n\nWorld");

        await vm.OpenDocumentCommand.ExecuteAsync(null);

        Assert.Single(vm.Documents);
        Assert.Equal("test.adoc", vm.SelectedDocument!.DisplayName);
        Assert.Equal("= Hello\n\nWorld", vm.SelectedDocument.SourceText);
        Assert.False(vm.SelectedDocument.IsDirty);
        Assert.Equal(DocumentState.Clean, vm.SelectedDocument.State);
    }

    [Fact]
    public async Task OpenDocument_Cancelled_DoesNothing()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = null;

        await vm.OpenDocumentCommand.ExecuteAsync(null);

        Assert.Empty(vm.Documents);
    }

    [Fact]
    public async Task OpenDocument_AlreadyOpen_SelectsExisting()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "content");

        await vm.OpenDocumentCommand.ExecuteAsync(null);
        await vm.OpenDocumentCommand.ExecuteAsync(null);

        Assert.Single(vm.Documents);
    }

    [Fact]
    public async Task OpenDocument_AddsToRecentFiles()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "content");

        await vm.OpenDocumentCommand.ExecuteAsync(null);

        Assert.Single(vm.RecentFiles);
        Assert.Equal("/tmp/test.adoc", vm.RecentFiles[0]);
    }

    // --- Save Document ---

    [Fact]
    public async Task SaveDocument_WritesContent()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "original");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.SelectedDocument!.SourceText = "modified";

        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal(1, _fileService.SaveFileCalled);
        Assert.Equal("/tmp/test.adoc", _fileService.LastSavedPath);
        Assert.Equal("modified", _fileService.LastSavedContent);
        Assert.False(vm.SelectedDocument.IsDirty);
    }

    [Fact]
    public async Task SaveDocument_NewDocument_RedirectsToSaveAs()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "content";
        _fileService.SaveFileAsResult = "/tmp/saved.adoc";

        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal(1, _fileService.SaveFileAsCalled);
        Assert.Equal(0, _fileService.SaveFileCalled);
        Assert.Equal("saved.adoc", vm.SelectedDocument.DisplayName);
        Assert.False(vm.SelectedDocument.IsDirty);
    }

    // --- Save All ---

    [Fact]
    public async Task SaveAll_SavesDirtyDocumentsWithPaths()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/a.adoc", "aaa");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        _fileService.OpenFileResult = ("/tmp/b.adoc", "bbb");
        await vm.OpenDocumentCommand.ExecuteAsync(null);

        vm.Documents[0].SourceText = "modified-a";
        vm.Documents[1].SourceText = "modified-b";

        await vm.SaveAllCommand.ExecuteAsync(null);

        Assert.Equal(2, _fileService.SaveFileCalled);
        Assert.False(vm.Documents[0].IsDirty);
        Assert.False(vm.Documents[1].IsDirty);
    }

    [Fact]
    public async Task SaveAll_SkipsCleanDocuments()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/a.adoc", "aaa");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        _fileService.OpenFileResult = ("/tmp/b.adoc", "bbb");
        await vm.OpenDocumentCommand.ExecuteAsync(null);

        vm.Documents[0].SourceText = "modified-a";
        // Documents[1] stays clean

        await vm.SaveAllCommand.ExecuteAsync(null);

        Assert.Equal(1, _fileService.SaveFileCalled);
    }

    // --- Open Recent File ---

    [Fact]
    public async Task OpenRecentFile_OpensFileFromPath()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileResult = "content from recent";

        await vm.OpenRecentFileCommand.ExecuteAsync("/tmp/recent.adoc");

        Assert.Single(vm.Documents);
        Assert.Equal("recent.adoc", vm.SelectedDocument!.DisplayName);
        Assert.Equal("content from recent", vm.SelectedDocument.SourceText);
        Assert.False(vm.SelectedDocument.IsDirty);
    }

    [Fact]
    public async Task OpenedFromOutside_StartsInReadView_AndAnOpenDocumentKeepsItsView()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileResult = "Text";

        await vm.OpenFileByPathAsync("/tmp/a.adoc", EditorMode.Read); // as from Explorer
        Assert.Equal(EditorMode.Read, vm.SelectedDocument!.EditorMode);
        Assert.Equal(EditorMode.Read, vm.EditorMode);

        vm.EditorMode = EditorMode.Split; // chosen to edit
        await vm.OpenFileByPathAsync("/tmp/a.adoc", EditorMode.Read); // opened again: already open
        Assert.Equal(EditorMode.Split, vm.EditorMode);

        await vm.OpenFileByPathAsync("/tmp/b.adoc"); // from inside the app: as before
        Assert.Equal(EditorMode.Wysiwyg, vm.SelectedDocument!.EditorMode);
    }

    [Fact]
    public async Task OpenAtLine_DoesNotNavigate_WhenTheFileCannotBeOpened()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileResult = "Here.\n";
        await vm.OpenFileByPathAsync("/tmp/here.adoc");
        var navigations = 0;
        vm.NavigateToLineColumnRequested += (_, _) => navigations++;
        _fileService.ReadFileResult = null;

        var opened = await vm.OpenFileByPathAsync("/tmp/gone.adoc");
        await vm.OpenAtLineAsync("/tmp/gone.adoc", 3, 2);

        Assert.False(opened);
        Assert.Equal(0, navigations);
        Assert.Equal("/tmp/here.adoc", vm.SelectedDocument!.FilePath);

        _fileService.ReadFileResult = "Back.\n";
        await vm.OpenAtLineAsync("/tmp/back.adoc", 4, 1);
        Assert.Equal(1, navigations);
    }

    [Fact]
    public async Task ShowInSource_OfAProblemInAnIncludedFile_OpensThatFile_AtItsLine()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileResult = "include::chapter.adoc[]\n";
        await vm.OpenFileByPathAsync("/tmp/book.adoc");
        (int Line, int Column)? went = null;
        vm.NavigateToLineColumnRequested += (line, column) => went = (line, column);
        var problem = new DocumentDiagnostic(-1, 1, 1, DiagnosticSeverity.Warning, "Unknown block macro 'foo'", "chapter.adoc", 5)
            { SourcePath = "/tmp/chapter.adoc" };
        _fileService.ReadFileResult = "One.\n\nTwo.\n\nfoo::bar[]\n";

        await vm.ShowProblemInSourceCommand.ExecuteAsync(problem);

        Assert.Equal("/tmp/chapter.adoc", vm.SelectedDocument!.FilePath);
        Assert.Equal(EditorMode.Split, vm.EditorMode);
        Assert.Equal((4, 1), went);
    }

    [Fact]
    public async Task ShowInSource_OfAProblemInAnIncludedFileThatIsGone_StaysWhereItIs()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileResult = "include::chapter.adoc[]\n";
        await vm.OpenFileByPathAsync("/tmp/book.adoc");
        var navigations = 0;
        vm.NavigateToLineColumnRequested += (_, _) => navigations++;
        _fileService.ReadFileResult = null;

        await vm.ShowProblemInSourceCommand.ExecuteAsync(
            new DocumentDiagnostic(-1, 1, 1, DiagnosticSeverity.Warning, "x", "chapter.adoc", 5) { SourcePath = "/tmp/chapter.adoc" });

        Assert.Equal("/tmp/book.adoc", vm.SelectedDocument!.FilePath);
        Assert.Equal(0, navigations);
    }

    [Fact]
    public void AutoSaveInterval_StaysBetweenFiveSecondsAndAnHour()
    {
        var vm = CreateViewModel();

        vm.AutoSaveIntervalSeconds = 1;
        Assert.Equal(5, vm.AutoSaveIntervalSeconds);

        vm.AutoSaveIntervalSeconds = 100_000;
        Assert.Equal(3600, vm.AutoSaveIntervalSeconds);
    }

    [Fact]
    public async Task UserManual_OpensInRead_FromTheCopyTheAppCarries()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileResult = UserManual.Text;

        await vm.ShowUserManualCommand.ExecuteAsync(null);

        Assert.Equal(UserManual.FilePath, vm.SelectedDocument!.FilePath);
        Assert.Equal(EditorMode.Read, vm.SelectedDocument.EditorMode);
        Assert.Equal(UserManual.Text, File.ReadAllText(UserManual.FilePath));

        var manual = vm.SelectedDocument;
        vm.NewDocumentCommand.Execute(null);
        await vm.ShowUserManualCommand.ExecuteAsync(null);
        Assert.Same(manual, vm.SelectedDocument); // its tab comes back, not a second one
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyntaxExamples_OpenInSplit_WithTheirPicture(bool markdown)
    {
        var vm = CreateViewModel();
        _fileService.ReadFileResult = SyntaxExamples.Text(markdown);

        await (markdown ? vm.ShowMarkdownExamplesCommand : vm.ShowAsciiDocExamplesCommand).ExecuteAsync(null);

        Assert.Equal(SyntaxExamples.FilePath(markdown), vm.SelectedDocument!.FilePath);
        Assert.Equal(EditorMode.Split, vm.SelectedDocument.EditorMode);
        Assert.Equal(markdown, vm.SelectedDocument.IsMarkdown);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(SyntaxExamples.FilePath(markdown))!, "syntax-examples.png")));
    }

    [Fact]
    public async Task ShippedDocuments_ChangedFreely_AreNeverSavedNorAskedAbout()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileResult = UserManual.Text;
        await vm.ShowUserManualCommand.ExecuteAsync(null);
        var manual = vm.SelectedDocument!;

        manual.SourceText += "\nPlaying.";
        Assert.False(manual.IsDirty); // no star on the tab
        await vm.SaveDocumentCommand.ExecuteAsync(null);
        Assert.Equal(0, _fileService.SaveFileCalled);
        Assert.Equal(UserManual.Text, File.ReadAllText(UserManual.FilePath));

        Assert.True(await vm.HandleAppClosingAsync()); // quits without asking
        await vm.CloseTabCommand.ExecuteAsync(null);
        Assert.Equal(0, _dialogService.ShowSaveConfirmationCalled);
        Assert.DoesNotContain(manual, vm.Documents);

        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "Mine.";
        Assert.True(vm.SelectedDocument.IsDirty); // the user's own documents as before
    }

    [Fact]
    public async Task ShippedDocument_SavedAsACopyBesideIt_IsTheUsersOwn()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileResult = SyntaxExamples.Text(false);
        await vm.ShowAsciiDocExamplesCommand.ExecuteAsync(null);
        var examples = vm.SelectedDocument!;

        // Save As offers the document's own folder: a copy there must keep its changes.
        _fileService.SaveFileAsResult = Path.Combine(Path.GetDirectoryName(SyntaxExamples.FilePath(false))!, "My notes.adoc");
        await vm.SaveDocumentAsCommand.ExecuteAsync(null);
        Assert.False(examples.IsShipped);
        examples.SourceText += "\nMore.";
        Assert.True(examples.IsDirty);
    }

    [Fact]
    public async Task UserManual_KeepsItsTableOfContents_WithShowTitleAndTocOff()
    {
        var vm = CreateViewModel();
        vm.ShowTitleAndToc = false;
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "= Other";
        await vm.PendingRenderTask;
        Assert.False(_renderService.LastStandalone);

        _fileService.ReadFileResult = UserManual.Text;
        await vm.ShowUserManualCommand.ExecuteAsync(null);
        vm.RequestRender(immediate: true);
        await vm.PendingRenderTask;
        Assert.Equal(UserManual.Text, _renderService.LastSource);
        Assert.True(_renderService.LastStandalone);
    }

    [Fact]
    public async Task OpenRecentFile_FileNotFound_RemovesFromList()
    {
        var vm = CreateViewModel();
        vm.LoadRecentFiles(["/tmp/missing.adoc", "/tmp/other.adoc"]);
        _fileService.ReadFileResult = null;

        await vm.OpenRecentFileCommand.ExecuteAsync("/tmp/missing.adoc");

        Assert.Single(vm.RecentFiles);
        Assert.Equal("/tmp/other.adoc", vm.RecentFiles[0]);
        Assert.Empty(vm.Documents);
        var (title, message) = Assert.Single(_dialogService.Errors);
        Assert.Equal("Ascolotl — File Not Found", title);
        Assert.Contains("/tmp/missing.adoc", message);
        Assert.Contains("removed from Recent Files", message);
    }

    [Fact]
    public async Task OpenRecentFile_ExistingButUnreadable_StaysInList_AndSaysWhy()
    {
        var path = Path.GetTempFileName();
        try
        {
            var vm = CreateViewModel();
            vm.LoadRecentFiles([path]);
            _fileService.ReadFileResult = null;

            await vm.OpenRecentFileCommand.ExecuteAsync(path);

            Assert.Equal([path], vm.RecentFiles);
            var (title, message) = Assert.Single(_dialogService.Errors);
            Assert.Equal("Ascolotl — Could Not Open File", title);
            Assert.Contains(path, message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OpenRecentFile_AlreadyOpen_SelectsExisting()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileResult = "content";
        await vm.OpenRecentFileCommand.ExecuteAsync("/tmp/recent.adoc");

        await vm.OpenRecentFileCommand.ExecuteAsync("/tmp/recent.adoc");

        Assert.Single(vm.Documents);
        Assert.Equal(1, _fileService.ReadFileCalled);
    }

    // --- Zoom ---

    [Fact]
    public void Zoom_TurnsOffFitWidth()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.TogglePreviewFitWidthCommand.Execute(null);
        Assert.True(vm.PreviewFitWidth);

        vm.ZoomInCommand.Execute(null);

        Assert.False(vm.PreviewFitWidth);
        Assert.Equal(110, vm.SelectedDocument!.ZoomLevel);
    }

    [Fact]
    public void ZoomIn_IncrementsZoomLevel()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        Assert.Equal(100, vm.SelectedDocument!.ZoomLevel);

        vm.ZoomInCommand.Execute(null);

        Assert.Equal(110, vm.SelectedDocument.ZoomLevel);
    }

    [Fact]
    public void ZoomOut_DecrementsZoomLevel()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);

        vm.ZoomOutCommand.Execute(null);

        Assert.Equal(90, vm.SelectedDocument!.ZoomLevel);
    }

    [Theory]
    [InlineData(117, true, 120)]
    [InlineData(117, false, 110)]
    [InlineData(120, true, 130)]
    [InlineData(120, false, 110)]
    public void ZoomSteps_SnapToMultiplesOfTen(int start, bool zoomIn, int expected)
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.ZoomLevel = start;

        (zoomIn ? vm.ZoomInCommand : vm.ZoomOutCommand).Execute(null);

        Assert.Equal(expected, vm.SelectedDocument.ZoomLevel);
    }

    [Fact]
    public void ZoomBy_SmallStepsAddUp()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);

        // A touchpad pinch: many tiny factors, each below one percent.
        for (int i = 0; i < 20; i++)
            vm.ZoomBy(1.004);

        Assert.Equal(108, vm.SelectedDocument!.ZoomLevel); // 100 * 1.004^20 = 108.3
    }

    [Fact]
    public void ZoomBy_ClampsToRange_AndTurnsOffFitWidth()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.PreviewFitWidth = true;

        vm.ZoomBy(100);

        Assert.Equal(DocumentViewModel.ZoomMax, vm.SelectedDocument!.ZoomLevel);
        Assert.False(vm.PreviewFitWidth);
        vm.ZoomBy(0.001);
        Assert.Equal(DocumentViewModel.ZoomMin, vm.SelectedDocument.ZoomLevel);
    }

    [Fact]
    public void ZoomReset_SetsTo100()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.ZoomInCommand.Execute(null);
        vm.ZoomInCommand.Execute(null);
        Assert.Equal(120, vm.SelectedDocument!.ZoomLevel);

        vm.ZoomResetCommand.Execute(null);

        Assert.Equal(100, vm.SelectedDocument.ZoomLevel);
    }

    [Fact]
    public void ZoomIn_AtMax_DoesNotExceed()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.ZoomLevel = DocumentViewModel.ZoomMax;

        vm.ZoomInCommand.Execute(null);

        Assert.Equal(DocumentViewModel.ZoomMax, vm.SelectedDocument.ZoomLevel);
    }

    [Fact]
    public void ZoomOut_AtMin_DoesNotGoBelow()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.ZoomLevel = DocumentViewModel.ZoomMin;

        vm.ZoomOutCommand.Execute(null);

        Assert.Equal(DocumentViewModel.ZoomMin, vm.SelectedDocument.ZoomLevel);
    }

    [Fact]
    public void ZoomIn_NoDocument_DoesNothing()
    {
        var vm = CreateViewModel();

        vm.ZoomInCommand.Execute(null);

        Assert.Null(vm.SelectedDocument);
    }

    // --- Recent Files ---

    [Fact]
    public void AddRecentFile_PrependsToList()
    {
        var vm = CreateViewModel();

        vm.AddRecentFile("/tmp/a.adoc");
        vm.AddRecentFile("/tmp/b.adoc");

        Assert.Equal(2, vm.RecentFiles.Count);
        Assert.Equal("/tmp/b.adoc", vm.RecentFiles[0]);
        Assert.Equal("/tmp/a.adoc", vm.RecentFiles[1]);
    }

    [Fact]
    public void AddRecentFile_DuplicateMovesToTop()
    {
        var vm = CreateViewModel();

        vm.AddRecentFile("/tmp/a.adoc");
        vm.AddRecentFile("/tmp/b.adoc");
        vm.AddRecentFile("/tmp/a.adoc");

        Assert.Equal(2, vm.RecentFiles.Count);
        Assert.Equal("/tmp/a.adoc", vm.RecentFiles[0]);
        Assert.Equal("/tmp/b.adoc", vm.RecentFiles[1]);
    }

    [Fact]
    public void AddRecentFile_TrimsToMax20()
    {
        var vm = CreateViewModel();

        for (var i = 0; i < 25; i++)
            vm.AddRecentFile($"/tmp/file{i}.adoc");

        Assert.Equal(20, vm.RecentFiles.Count);
        Assert.Equal("/tmp/file24.adoc", vm.RecentFiles[0]);
    }

    [Fact]
    public void AddRecentFile_DedupsAsTheFileSystemComparesNames()
    {
        var vm = CreateViewModel();

        vm.AddRecentFile("/tmp/Test.adoc");
        vm.AddRecentFile("/tmp/test.adoc");

        Assert.Equal(OperatingSystem.IsLinux() ? 2 : 1, vm.RecentFiles.Count); // two files on Linux
        Assert.Equal("/tmp/test.adoc", vm.RecentFiles[0]);
    }

    [Fact]
    public void LoadRecentFiles_PopulatesCollection()
    {
        var vm = CreateViewModel();

        vm.LoadRecentFiles(["/tmp/a.adoc", "/tmp/b.adoc"]);

        Assert.Equal(2, vm.RecentFiles.Count);
        Assert.Equal("/tmp/a.adoc", vm.RecentFiles[0]);
        Assert.Equal("/tmp/b.adoc", vm.RecentFiles[1]);
    }

    [Fact]
    public void AddRecentFile_RaisesRecentFilesChangedEvent()
    {
        var vm = CreateViewModel();
        var raised = false;
        vm.RecentFilesChanged += () => raised = true;

        vm.AddRecentFile("/tmp/a.adoc");

        Assert.True(raised);
    }

    // --- HandleAppClosing ---

    [Fact]
    public async Task HandleAppClosing_NoDirtyDocs_ReturnsTrue()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);

        var result = await vm.HandleAppClosingAsync();

        Assert.True(result);
    }

    [Fact]
    public async Task HandleAppClosing_Cancel_ReturnsFalse()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "dirty";
        _dialogService.NextResult = SaveConfirmationResult.Cancel;

        var result = await vm.HandleAppClosingAsync();

        Assert.False(result);
    }

    [Fact]
    public async Task HandleAppClosing_SaveAll_ReturnsTrue()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "original");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.SelectedDocument!.SourceText = "dirty";
        _dialogService.NextResult = SaveConfirmationResult.Save;

        var result = await vm.HandleAppClosingAsync();

        Assert.True(result);
        Assert.Equal(1, _fileService.SaveFileCalled);
    }

    [Fact]
    public async Task HandleAppClosing_DontSave_ReturnsTrue()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "dirty";
        _dialogService.NextResult = SaveConfirmationResult.DontSave;

        var result = await vm.HandleAppClosingAsync();

        Assert.True(result);
        Assert.Equal(0, _fileService.SaveFileCalled);
    }

    // --- Editor Mode ---

    [Theory]
    [InlineData(EditorMode.Source)]
    [InlineData(EditorMode.Split)]
    public void SetEditorMode_SetsMode(EditorMode mode)
    {
        var vm = CreateViewModel();

        vm.SetEditorModeCommand.Execute(mode);

        Assert.Equal(mode, vm.EditorMode);
    }

    [Fact]
    public void EditorMode_IsPerTab_AndANewTabStartsInWysiwyg()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        var a = vm.SelectedDocument!;
        Assert.Equal(EditorMode.Wysiwyg, vm.EditorMode);
        vm.SetEditorModeCommand.Execute(EditorMode.Source);

        vm.NewDocumentCommand.Execute(null);
        Assert.Equal(EditorMode.Wysiwyg, vm.EditorMode);
        vm.SelectedDocument = a;
        Assert.Equal(EditorMode.Source, vm.EditorMode);
        Assert.True(vm.IsSourceMode);
    }

    // --- Render Pipeline ---

    [Fact]
    public async Task Render_SplitMode_SourceChange_TriggersRender()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        _renderService.RenderCalled = 0; // Reset from mode switch + new doc

        vm.SelectedDocument!.SourceText = "= Hello";
        await vm.PendingRenderTask;

        Assert.True(_renderService.RenderCalled > 0);
        Assert.Equal("= Hello", _renderService.LastSource);
    }

    // On the UI thread, as in the app: the coalescing relies on the dispatcher
    // running the render after the synchronous selection changes.
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task Render_SelectionChangedTwiceInOneStep_RendersOnlyTheLastDocument()
    {
        // Session restore: the tab strip selects the first tab, then the saved one.
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        vm.NewDocumentCommand.Execute(null);
        vm.Documents[0].SourceText = "= First";
        vm.Documents[1].SourceText = "= Second";
        await vm.PendingRenderTask;
        _renderService.RenderCalled = 0;

        vm.SelectedDocument = vm.Documents[0];
        vm.SelectedDocument = vm.Documents[1];
        await vm.PendingRenderTask;

        Assert.Equal(1, _renderService.RenderCalled);
        Assert.Equal("= Second", _renderService.LastSource);
    }

    [Fact]
    public async Task Render_SourceMode_UpdatesTheOutline_NotThePage()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Source);
        await vm.PendingRenderTask;
        var page = vm.SelectedDocument!.RenderedDocument;

        vm.SelectedDocument.SourceText = "= Hello\n\n== Part\n";
        await vm.PendingRenderTask;

        Assert.Equal(["Hello", "Part"], vm.OutlineItems.Select(i => i.Title));
        Assert.Same(page, vm.SelectedDocument.RenderedDocument); // the hidden page is built when shown
    }

    [Fact]
    public async Task Render_SwitchingSourceModeTabs_ShowsEachTabsOutline()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        var first = vm.SelectedDocument!;
        vm.SetEditorModeCommand.Execute(EditorMode.Source);
        first.SourceText = "= First\n";
        await vm.PendingRenderTask;
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Source);
        vm.SelectedDocument!.SourceText = "= Second\n";
        await vm.PendingRenderTask;
        Assert.Equal(["Second"], vm.OutlineItems.Select(i => i.Title));

        vm.SelectedDocument = first;
        await vm.PendingRenderTask;
        Assert.Equal(["First"], vm.OutlineItems.Select(i => i.Title));

        foreach (var doc in vm.Documents) doc.MarkClean(); // closed without a question
        await vm.CloseDocumentCommand.ExecuteAsync(first);
        await vm.CloseDocumentCommand.ExecuteAsync(vm.SelectedDocument);
        Assert.Empty(vm.Documents);
        Assert.Empty(vm.OutlineItems);
    }

    [Fact]
    public async Task Render_SwitchToSplit_TriggersRender()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Source);
        vm.SelectedDocument!.SourceText = "= Hello";
        _renderService.RenderCalled = 0; // Reset — Source mode, no render expected

        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        await vm.PendingRenderTask;

        Assert.True(_renderService.RenderCalled > 0);
    }

    [Fact]
    public async Task Render_Success_UpdatesDocumentProperties()
    {
        var vm = CreateViewModel();
        var parsed = AdocNet.Parser.AdocParser.Parse("= Rendered");
        _renderService.NextResult = RenderResult.Success(parsed);
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        await vm.PendingRenderTask;

        Assert.Same(parsed.Document, vm.SelectedDocument!.RenderedDocument);
        Assert.True(vm.SelectedDocument.LastRenderSucceeded);
        Assert.Null(vm.SelectedDocument.RenderError);
    }

    /// <summary>The UI thread, its steps run one at a time when the test says so.</summary>
    private sealed class Steps : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _steps = [];

        public override void Post(SendOrPostCallback d, object? state) => _steps.Add(() => d(state));

        public Action Next() => _steps.TryTake(out var step, TimeSpan.FromSeconds(30)) ? step : throw new TimeoutException();

        public void RunUntil(Task done)
        {
            while (!done.IsCompleted) Next()();
        }
    }

    /// <summary>Runs <paramref name="test"/> with the steps after each await in its hands.</summary>
    private static void InSteps(Action<Steps> test)
    {
        var (steps, before) = (new Steps(), SynchronizationContext.Current);
        SynchronizationContext.SetSynchronizationContext(steps);
        try { test(steps); }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    [Fact]
    public void Render_ThatEndsAfterANewerOne_IsDropped() => InSteps(steps =>
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        var doc = vm.SelectedDocument!;
        doc.FilePath = Path.Combine(Path.GetTempPath(), "doc.adoc"); // its checks run on another thread
        steps.RunUntil(vm.PendingRenderTask);

        doc.SourceText = "== Old\n\n<<nowhere>>";
        var old = vm.PendingRenderTask;
        steps.Next()(); // up to the checks
        var rest = steps.Next(); // they are done, and the UI thread has not gone on yet
        doc.SourceText = "== New";
        steps.RunUntil(vm.PendingRenderTask);
        rest();

        Assert.True(old.IsCompleted);
        Assert.Equal("== New", doc.RenderedSource);
        Assert.Empty(doc.Diagnostics);
        Assert.Equal("New", Assert.Single(vm.OutlineItems).Title);
    });

    [Fact]
    public void Render_ReplacedWhileItShowsItsProblems_GoesNoFurther() => InSteps(steps =>
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        var doc = vm.SelectedDocument!;
        steps.RunUntil(vm.PendingRenderTask);
        var shown = new List<string?>();
        doc.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(doc.RenderedDocument)) shown.Add(doc.RenderedSource);
            if (e.PropertyName == nameof(doc.Diagnostics) && doc.Diagnostics.Count > 0) doc.SourceText = "New.";
        };

        doc.SourceText = "<<nowhere>>";
        steps.RunUntil(vm.PendingRenderTask);
        steps.RunUntil(vm.PendingRenderTask);

        Assert.Equal(["New."], shown);
    });

    [Fact]
    public async Task Render_Failure_SetsErrorState()
    {
        var vm = CreateViewModel();
        _renderService.NextResult = RenderResult.Failure("asciidoctor not found");
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        await vm.PendingRenderTask;

        Assert.False(vm.SelectedDocument!.LastRenderSucceeded);
        Assert.Equal("asciidoctor not found", vm.SelectedDocument.RenderError);
        Assert.Null(vm.SelectedDocument.RenderedDocument);
    }

    [Fact]
    public async Task Render_Failure_DoesNotBreakEditing()
    {
        var vm = CreateViewModel();
        _renderService.NextResult = RenderResult.Failure("error");
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        await vm.PendingRenderTask;

        // Editing should still work after render failure
        vm.SelectedDocument!.SourceText = "new content";

        Assert.Equal("new content", vm.SelectedDocument.SourceText);
        Assert.True(vm.SelectedDocument.IsDirty);
    }

    [Fact]
    public async Task Render_PreservesSourceText()
    {
        var vm = CreateViewModel();
        _renderService.NextResult = RenderResult.Success();
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        vm.SelectedDocument!.SourceText = "= My Document";
        await vm.PendingRenderTask;

        // Source text must remain unchanged after rendering
        Assert.Equal("= My Document", vm.SelectedDocument.SourceText);
    }

    [Fact]
    public async Task Render_TabSwitch_TriggersRenderForNewDoc()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        vm.SelectedDocument!.SourceText = "doc1";
        await vm.PendingRenderTask;

        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "doc2";
        _renderService.RenderCalled = 0;

        // Switch back to first doc
        vm.SelectedDocument = vm.Documents[0];
        await vm.PendingRenderTask;

        Assert.True(_renderService.RenderCalled > 0);
    }

    [Fact]
    public async Task Render_StatusText_UpdatesOnSuccess()
    {
        var vm = CreateViewModel();
        _renderService.NextResult = RenderResult.Success();
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Source);
        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        await vm.PendingRenderTask;

        Assert.Equal("Render complete", vm.StatusText);
    }

    [Fact]
    public async Task Render_StatusText_UpdatesOnFailure()
    {
        var vm = CreateViewModel();
        _renderService.NextResult = RenderResult.Failure("parse error");
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Source);
        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        await vm.PendingRenderTask;

        Assert.Contains("parse error", vm.StatusText);
    }

    // --- Export as PDF ---

    [Fact]
    public async Task ExportAsPdf_NoDocument_DoesNothing()
    {
        var vm = CreateViewModel();

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Equal(0, _exportService.ExportCalled);
        Assert.Equal(0, _fileService.PickSavePathCalled);
    }

    [Fact]
    public async Task ExportAsPdf_UserCancelsPicker_DoesNotExport()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "= Hello";
        _fileService.PickSavePathResult = null;

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Equal(1, _fileService.PickSavePathCalled);
        Assert.Equal(0, _exportService.ExportCalled);
    }

    [Fact]
    public async Task Export_Import_OpenFolder_ToAPlaceNotOnThisComputer_SayIt_AndDoNothing()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "= Hello";
        _fileService.PickException = new IOException("not here");

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);
        Assert.Equal(Strings.StatusNotOnThisComputer, vm.StatusText);
        vm.StatusText = "";
        await vm.ImportCommand.ExecuteAsync(ImportFormat.PlainText);
        Assert.Equal(Strings.StatusNotOnThisComputer, vm.StatusText);
        vm.StatusText = "";
        await vm.OpenFolderCommand.ExecuteAsync(null);
        Assert.Equal(Strings.StatusNotOnThisComputer, vm.StatusText);

        Assert.Equal(0, _exportService.ExportCalled);
        Assert.Single(vm.Documents);
        Assert.Null(vm.ProjectFolderPath);
    }

    [Fact]
    public async Task ExportAsPdf_Success_UpdatesStatus()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/doc.adoc", "= Hello");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        await vm.PendingRenderTask; // Let debounce render finish first
        _fileService.PickSavePathResult = "/tmp/doc.pdf";
        _exportService.ExportResult = ExportResult.Success();

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Equal(1, _exportService.ExportCalled);
        Assert.Equal("= Hello", _exportService.LastSource);
        Assert.Equal("/tmp/doc.pdf", _exportService.LastOutputPath);
        Assert.Equal(ExportFormat.Pdf, _exportService.LastFormat);
        Assert.Contains("doc.pdf", vm.StatusText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportAsPdf_FollowsTheAccessibleSetting_AndReportsMissingAltText(bool accessible)
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "= Hello";
        if (accessible)
            vm.ToggleAccessiblePdfCommand.Execute(null);
        _fileService.PickSavePathResult = "/tmp/out.pdf";
        _exportService.ExportResult = ExportResult.Success(accessible ? ["pic.png: no alt text"] : null);

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Equal(accessible, _exportService.LastAccessiblePdf);
        Assert.Equal(accessible, vm.StatusText.Contains("1 image(s) without alt text"));
    }

    [Fact]
    public async Task ExportAsPdf_Failure_ShowsError()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "= Hello";
        await vm.PendingRenderTask; // or its "Render complete" can replace the error status
        _fileService.PickSavePathResult = "/tmp/out.pdf";
        _exportService.ExportResult = ExportResult.Failure("asciidoctor-pdf not found");

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Contains("asciidoctor-pdf not found", vm.StatusText);
    }

    [Fact]
    public async Task ExportAsPdf_PassesBasePath()
    {
        var vm = CreateViewModel();
        var docPath = Path.Combine("tmp", "docs", "guide.adoc");
        _fileService.OpenFileResult = (docPath, "= Guide");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        _fileService.PickSavePathResult = Path.Combine("tmp", "out.pdf");
        _exportService.ExportResult = ExportResult.Success();

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Equal(Path.Combine("tmp", "docs"), _exportService.LastBasePath);
    }

    [Fact]
    public async Task ExportAsPdf_UnsavedDoc_NullBasePath()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "= Hello";
        _fileService.PickSavePathResult = "/tmp/out.pdf";
        _exportService.ExportResult = ExportResult.Success();

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Null(_exportService.LastBasePath);
    }

    [Fact]
    public async Task LoadStyle_PassesThemeToExport()
    {
        var vm = CreateViewModel();
        var theme = Path.Combine("tmp", "corp-pdf-theme.yml");
        _fileService.PickOpenFilePathResult = theme;
        await vm.LoadStyleCommand.ExecuteAsync(null);
        vm.NewDocumentCommand.Execute(null);
        _fileService.PickSavePathResult = Path.Combine("tmp", "out.pdf");
        _exportService.ExportResult = ExportResult.Success();

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.True(vm.HasStyle);
        Assert.Equal(theme, _exportService.LastStylePath);
    }

    [Fact]
    public async Task LoadStyle_Cancelled_KeepsCurrentTheme()
    {
        var vm = CreateViewModel();
        vm.StylePath = "kept.yml";
        _fileService.PickOpenFilePathResult = null;

        await vm.LoadStyleCommand.ExecuteAsync(null);

        Assert.Equal("kept.yml", vm.StylePath);
    }

    [Fact]
    public void ResetStyle_ClearsTheme()
    {
        var vm = CreateViewModel();
        vm.StylePath = "corp.yml";

        vm.ResetStyleCommand.Execute(null);

        Assert.Null(vm.StylePath);
        Assert.False(vm.HasStyle);
    }

    [Fact]
    public void StyleMenuHeader_NamesActiveTheme()
    {
        var vm = CreateViewModel();
        Assert.Equal("Current: Built-in", vm.StyleMenuHeader);

        vm.StylePath = Path.Combine("themes", "corp_pdf-theme.yml");

        Assert.Equal("Current: corp__pdf-theme.yml", vm.StyleMenuHeader);
    }

    [Fact]
    public async Task ExportWithStyle_UsesPickedStyleOnce_KeepsDefault()
    {
        var vm = CreateViewModel();
        vm.StylePath = "default.yml";
        vm.NewDocumentCommand.Execute(null);
        _fileService.PickOpenFilePathResult = "one-off.yml";
        _fileService.PickSavePathResult = Path.Combine("tmp", "out.html");
        _exportService.ExportResult = ExportResult.Success();

        await vm.ExportWithStyleCommand.ExecuteAsync(ExportFormat.Html);

        Assert.Equal("one-off.yml", _exportService.LastStylePath);
        Assert.Equal(ExportFormat.Html, _exportService.LastFormat);
        Assert.Equal("default.yml", vm.StylePath);
    }

    [Fact]
    public async Task ExportWithStyle_StylePickerCancelled_DoesNotExport()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        _fileService.PickOpenFilePathResult = null;

        await vm.ExportWithStyleCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Equal(0, _exportService.ExportCalled);
    }

    [Fact]
    public async Task Render_Success_PutsTheDocumentChecksInTheProblems()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "= Doc\n\nSee <<missing>>.\n";
        await vm.PendingRenderTask;

        var finding = Assert.Single(vm.SelectedDocument.Diagnostics,
            d => d.Category == DiagnosticCategory.Lint);
        Assert.Contains("missing", finding.Message);
    }

    [Fact]
    public async Task Render_DuplicateAnchor_ShowsOneProblem()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        // The parser warns about the second [[a]]; the checks read its parse and stay
        // quiet about it, so one mistake keeps one row in the Problems list.
        vm.SelectedDocument!.SourceText = "[[a]]\nFirst.\n\n[[a]]\nSecond.\n";
        await vm.PendingRenderTask;

        var row = Assert.Single(vm.SelectedDocument.Diagnostics, d => d.Message.Contains("Duplicate"));
        Assert.Contains("a", row.Message);
    }

    [Fact]
    public async Task Render_Failure_LeavesNoDocumentChecks()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "= Doc\n\nSee <<missing>>.\n";
        await vm.PendingRenderTask;
        Assert.Contains(vm.SelectedDocument.Diagnostics, d => d.Category == DiagnosticCategory.Lint);

        // A render that fails has no parse: the checks have nothing to say, and the
        // rows of the render before it go too.
        _renderService.NextResult = RenderResult.Failure("boom");
        vm.RequestRender(immediate: true);
        await vm.PendingRenderTask;

        Assert.Empty(vm.SelectedDocument.Diagnostics);
    }

    // --- PDF title ---

    private async Task<MainWindowViewModel> VmWithTitledDocument(string title)
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        await vm.PendingRenderTask; // or the new document's render replaces the title set below
        vm.SelectedDocument!.RenderedDocument = new AdocNet.Ast.DocumentNode { Title = title };
        _fileService.PickSavePathResult = Path.Combine("tmp", "out.pdf");
        _exportService.ExportResult = ExportResult.Success();
        return vm;
    }

    [Fact]
    public async Task ExportPdf_DefaultRule_StopsAtFirstColon()
    {
        var vm = await VmWithTitledDocument("Manual: The long subtitle");
        Assert.True(vm.IsPdfTitleUpToColon);
        Assert.Equal(PdfTitleRule.UpToFirstColon, new AppSettings().PdfTitleRule);

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Equal("Manual", _exportService.LastPdfTitle);
        Assert.Equal(0, _dialogService.AskPdfTitleCalled);
    }

    [Fact]
    public async Task ExportPdf_FullTitleRule_KeepsSubtitle()
    {
        var vm = await VmWithTitledDocument("Manual: The long subtitle");
        vm.SetPdfTitleRuleCommand.Execute(PdfTitleRule.FullTitle);

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Equal("Manual: The long subtitle", _exportService.LastPdfTitle);
    }

    [Fact]
    public async Task ExportPdf_AskTitle_ShowsRuleResultAndUsesEdit()
    {
        var vm = await VmWithTitledDocument("Manual: The long subtitle");
        vm.ToggleAskPdfTitleCommand.Execute(null);
        _dialogService.PdfTitleAnswer = _ => "Edited";

        await vm.ExportCommand.ExecuteAsync(ExportFormat.PdfLandscape);

        Assert.Equal("Manual", _dialogService.LastPdfTitleShown);
        Assert.Equal("Edited", _exportService.LastPdfTitle);
    }

    [Fact]
    public async Task ExportPdf_AskTitleCancelled_DoesNotExport()
    {
        var vm = await VmWithTitledDocument("Manual");
        vm.AskPdfTitle = true;
        _dialogService.PdfTitleAnswer = _ => null;

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Equal(0, _exportService.ExportCalled);
    }

    [Fact]
    public async Task ExportPdf_AskTitleEmptied_KeepsDocumentTitle()
    {
        var vm = await VmWithTitledDocument("Manual: Sub");
        vm.AskPdfTitle = true;
        _dialogService.PdfTitleAnswer = _ => "  ";

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Equal(1, _exportService.ExportCalled);
        Assert.Null(_exportService.LastPdfTitle);
    }

    [Fact]
    public async Task Export_Failure_ShowsErrorDialog()
    {
        var vm = await VmWithTitledDocument("Manual");
        _exportService.ExportResult = ExportResult.Failure("out.pdf is open in another program.");

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        var (title, message) = Assert.Single(_dialogService.Errors);
        Assert.Equal("Export Failed", title);
        Assert.Equal("out.pdf is open in another program.", message);
        Assert.Equal("out.pdf is open in another program.", vm.StatusText);
    }

    [Fact]
    public async Task Export_Success_ShowsNoDialog()
    {
        var vm = await VmWithTitledDocument("Manual");

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Pdf);

        Assert.Empty(_dialogService.Errors);
    }

    [Fact]
    public async Task ExportHtml_NeverAsksPdfTitle()
    {
        var vm = await VmWithTitledDocument("Manual: Sub");
        vm.AskPdfTitle = true;
        _fileService.PickSavePathResult = Path.Combine("tmp", "out.html");

        await vm.ExportCommand.ExecuteAsync(ExportFormat.Html);

        Assert.Equal(0, _dialogService.AskPdfTitleCalled);
        Assert.Null(_exportService.LastPdfTitle);
    }

    // --- Reopen Closed Tab ---

    [Fact]
    public async Task ReopenClosedTab_ReopensLastClosed()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "content");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        await vm.CloseDocumentCommand.ExecuteAsync(vm.SelectedDocument!);
        Assert.Empty(vm.Documents);

        _fileService.ReadFileResult = "content";
        await vm.ReopenClosedTabCommand.ExecuteAsync(null);

        Assert.Single(vm.Documents);
        Assert.Equal("test.adoc", vm.SelectedDocument!.DisplayName);
    }

    [Fact]
    public async Task ReopenClosedTab_EmptyStack_DoesNothing()
    {
        var vm = CreateViewModel();

        await vm.ReopenClosedTabCommand.ExecuteAsync(null);

        Assert.Empty(vm.Documents);
    }

    [Fact]
    public async Task ReopenClosedTab_UntitledDoc_NotInStack()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        await vm.CloseDocumentCommand.ExecuteAsync(vm.SelectedDocument!);

        _fileService.ReadFileResult = "content";
        await vm.ReopenClosedTabCommand.ExecuteAsync(null);

        // Untitled (no FilePath) should not be in the closed tab stack
        Assert.Empty(vm.Documents);
    }

    // --- Tab Switching ---

    [Fact]
    public void NextTab_CyclesForward()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.NewDocumentCommand.Execute(null);
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument = vm.Documents[0];

        vm.NextTabCommand.Execute(null);

        Assert.Same(vm.Documents[1], vm.SelectedDocument);
    }

    [Fact]
    public void NextTab_WrapsAround()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument = vm.Documents[1]; // last

        vm.NextTabCommand.Execute(null);

        Assert.Same(vm.Documents[0], vm.SelectedDocument);
    }

    [Fact]
    public void PreviousTab_CyclesBackward()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.NewDocumentCommand.Execute(null);
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument = vm.Documents[1];

        vm.PreviousTabCommand.Execute(null);

        Assert.Same(vm.Documents[0], vm.SelectedDocument);
    }

    [Fact]
    public void PreviousTab_WrapsAround()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument = vm.Documents[0]; // first

        vm.PreviousTabCommand.Execute(null);

        Assert.Same(vm.Documents[1], vm.SelectedDocument);
    }

    [Fact]
    public void NextTab_SingleDoc_DoesNothing()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        var doc = vm.SelectedDocument!;

        vm.NextTabCommand.Execute(null);

        Assert.Same(doc, vm.SelectedDocument);
    }

    // --- Outline ---

    [Fact]
    public void ToggleOutlinePane_TogglesFlag()
    {
        var vm = CreateViewModel();
        Assert.False(vm.ShowOutlinePane);

        vm.ToggleOutlinePaneCommand.Execute(null);

        Assert.True(vm.ShowOutlinePane);

        vm.ToggleOutlinePaneCommand.Execute(null);

        Assert.False(vm.ShowOutlinePane);
    }

    [Fact]
    public async Task Render_PopulatesOutlineItems()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SetEditorModeCommand.Execute(EditorMode.Split);
        vm.SelectedDocument!.SourceText = "= Title\n\n== Chapter One\n\n== Chapter Two";
        await vm.PendingRenderTask;

        Assert.Equal(3, vm.OutlineItems.Count);
        Assert.Equal("Title", vm.OutlineItems[0].Title);
        Assert.Equal("Chapter One", vm.OutlineItems[1].Title);
        Assert.Equal("Chapter Two", vm.OutlineItems[2].Title);
    }

    [Fact]
    public void NavigateToOutlineItem_RaisesEvent()
    {
        var vm = CreateViewModel();
        int? navigatedLine = null;
        vm.NavigateToLineRequested += line => navigatedLine = line;

        var item = new Ascolotl.Core.Models.OutlineItem("Test", 2, 10);
        vm.NavigateToOutlineItemCommand.Execute(item);

        Assert.Equal(10, navigatedLine);
    }

    // --- Command Palette ---

    [Fact]
    public void CommandPalette_IsInitialized()
    {
        var vm = CreateViewModel();

        Assert.NotNull(vm.CommandPalette);
        Assert.True(vm.CommandPalette.AllCommands.Count > 0);
    }

    [Fact]
    public void ToggleCommandPalette_OpensAndCloses()
    {
        var vm = CreateViewModel();

        vm.ToggleCommandPaletteCommand.Execute(null);
        Assert.True(vm.CommandPalette.IsOpen);

        vm.ToggleCommandPaletteCommand.Execute(null);
        Assert.False(vm.CommandPalette.IsOpen);
    }

    // --- Autosave ---

    [Fact]
    public void RunAutosave_SavesSnapshotsForDirtyDocs()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "dirty content";

        vm.RunAutosave();

        Assert.Equal(1, _recoveryStore.SaveSnapshotCalled);
        Assert.Equal("dirty content", _recoveryStore.LastSavedSourceText);
    }

    [Fact]
    public void RunAutosave_SkipsCleanDocs()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/clean.adoc", "clean");
        _ = vm.OpenDocumentCommand.ExecuteAsync(null);

        vm.RunAutosave();

        Assert.Equal(0, _recoveryStore.SaveSnapshotCalled);
    }

    [Fact]
    public void EmergencyRecoverySave_SavesDirtyDocs()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "emergency content";

        vm.EmergencyRecoverySave();

        Assert.Equal(1, _recoveryStore.SaveSnapshotCalled);
    }

    // --- Recovery ---

    [Fact]
    public async Task CheckAndRecover_NoEntries_ReturnsFalse()
    {
        var vm = CreateViewModel();

        var result = await vm.CheckAndRecoverAsync();

        Assert.False(result);
        Assert.Equal(0, _dialogService.ShowRecoveryDialogCalled);
    }

    [Fact]
    public async Task CheckAndRecover_UserAccepts_RecoversDocs()
    {
        var vm = CreateViewModel();
        _recoveryStore.SetEntries([
            new() { DocumentId = "doc1", OriginalFilePath = "/tmp/test.adoc", DisplayName = "test.adoc", Timestamp = DateTime.UtcNow }
        ]);
        _recoveryStore.SetSnapshot("doc1", "recovered content");
        _dialogService.NextRecoveryResult = true;

        var result = await vm.CheckAndRecoverAsync();

        Assert.True(result);
        Assert.Single(vm.Documents);
        Assert.Equal("recovered content", vm.Documents[0].SourceText);
        Assert.True(vm.Documents[0].IsDirty);
        Assert.True(vm.Documents[0].IsRecovered);
        // Recovery data stays on disk as safety net — not cleared until
        // save or clean shutdown
        Assert.Equal(0, _recoveryStore.ClearAllCalled);
    }

    [Fact]
    public async Task CheckAndRecover_UserDeclines_ClearsRecovery()
    {
        var vm = CreateViewModel();
        _recoveryStore.SetEntries([
            new() { DocumentId = "doc1", DisplayName = "test.adoc", Timestamp = DateTime.UtcNow }
        ]);
        _dialogService.NextRecoveryResult = false;

        var result = await vm.CheckAndRecoverAsync();

        Assert.False(result);
        Assert.Empty(vm.Documents);
        Assert.Equal(1, _recoveryStore.ClearAllCalled);
    }

    // --- Session ---

    [Fact]
    public void SaveSession_PersistsOpenDocs()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/a.adoc", "content");
        _ = vm.OpenDocumentCommand.ExecuteAsync(null);

        vm.SaveSession();

        Assert.Equal(1, _sessionStore.SaveCalled);
        Assert.NotNull(_sessionStore.LastSavedState);
        Assert.Single(_sessionStore.LastSavedState!.OpenDocuments);
        Assert.Equal("/tmp/a.adoc", _sessionStore.LastSavedState.OpenDocuments[0].FilePath);
    }

    [Fact]
    public void ProjectFolder_ListsItsDocuments_PastFoldersItCannotRead()
    {
        var root = Directory.CreateTempSubdirectory("ascolotl-project-").FullName;
        _tempDirs.Add(root);
        File.WriteAllText(Path.Combine(root, "a.adoc"), "");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "b.md"), "");
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, ".git", "c.md"), "");
        var locked = Directory.CreateDirectory(Path.Combine(root, "locked")).FullName;
        File.WriteAllText(Path.Combine(locked, "d.adoc"), "");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            var vm = CreateViewModel();
            vm.LoadProjectFolder(root);

            Assert.Equal(string.Format(Ascolotl.Core.Resources.Strings.StatusFolderOpened, Path.GetFileName(root)), vm.StatusText);
            var names = vm.ProjectRoots.SelectMany(n => n.Children.Select(c => c.Name).Prepend(n.Name)).ToList();
            Assert.Contains("a.adoc", names);
            Assert.Contains("b.md", names);
            Assert.DoesNotContain("c.md", names);
        }
        finally
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task OpenDocument_PathsDifferingByCase_AreTwoTabsOnLinux()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/notes/Readme.adoc", "one");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        _fileService.OpenFileResult = ("/tmp/notes/README.adoc", "two");
        await vm.OpenDocumentCommand.ExecuteAsync(null);

        Assert.Equal(OperatingSystem.IsLinux() ? 2 : 1, vm.Documents.Count);
        Assert.Equal(OperatingSystem.IsLinux() ? "two" : "one", vm.SelectedDocument!.SourceText);
    }

    [Fact]
    public void SaveSession_WhileStartupIsOpeningTheTabs_KeepsTheSavedOne()
    {
        var vm = CreateViewModel();
        vm.OpeningDocuments = true; // the window closed before the session's files were read

        vm.SaveSession();

        Assert.Equal(0, _sessionStore.SaveCalled);
    }

    [Fact]
    public void SaveSession_SkipsUntitledDocs()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);

        vm.SaveSession();

        Assert.Equal(1, _sessionStore.SaveCalled);
        Assert.Empty(_sessionStore.LastSavedState!.OpenDocuments);
    }

    [Fact]
    public void SaveSession_IncludesSelectedIndex()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/a.adoc", "a");
        _ = vm.OpenDocumentCommand.ExecuteAsync(null);
        _fileService.OpenFileResult = ("/tmp/b.adoc", "b");
        _ = vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.SelectedDocument = vm.Documents[1];

        vm.SaveSession();

        Assert.Equal(1, _sessionStore.LastSavedState!.SelectedIndex);
    }

    // --- Cleanup ---

    [Fact]
    public async Task CleanupRecoveryOnShutdown_RemovesOwnEntriesIncludingOrphans_KeepsOtherInstances()
    {
        var vm = CreateViewModel();
        // Found at startup but unloadable: must not prompt for recovery forever.
        _recoveryStore.SetEntries([new() { DocumentId = "orphan", DisplayName = "gone.adoc" }]);
        _dialogService.NextRecoveryResult = true;
        await vm.CheckAndRecoverAsync();
        // Written later by a second instance sharing the recovery folder.
        _recoveryStore.GetRecoveryEntries().Add(new() { DocumentId = "other", DisplayName = "theirs.adoc" });

        vm.CleanupRecoveryOnShutdown();

        Assert.Equal(["other"], _recoveryStore.GetRecoveryEntries().Select(e => e.DocumentId));
    }

    [Fact]
    public async Task CleanupRecoveryOnShutdown_OneFailedRemoval_StillRemovesTheRest()
    {
        var vm = CreateViewModel();
        _recoveryStore.SetEntries([new() { DocumentId = "locked", DisplayName = "a.adoc" }, new() { DocumentId = "b", DisplayName = "b.adoc" }]);
        _dialogService.NextRecoveryResult = true;
        await vm.CheckAndRecoverAsync();
        _recoveryStore.FailRemovalOf = "locked";

        vm.CleanupRecoveryOnShutdown();

        Assert.Equal(["locked"], _recoveryStore.GetRecoveryEntries().Select(e => e.DocumentId));
    }

    // --- DocumentViewModel ---

    [Fact]
    public void DocumentViewModel_HasDocumentId()
    {
        var doc = DocumentViewModel.CreateNew();
        Assert.NotNull(doc.DocumentId);
        Assert.NotEmpty(doc.DocumentId);
    }

    [Fact]
    public void DocumentViewModel_RecoveredTabTitle()
    {
        var doc = new DocumentViewModel { DisplayName = "test.adoc", IsRecovered = true };
        doc.IsDirty = true;

        Assert.Contains("[Recovered]", doc.TabTitle);
        Assert.Contains("test.adoc", doc.TabTitle);
        Assert.Contains("*", doc.TabTitle);
    }

    // --- Save removes recovery ---

    [Fact]
    public async Task Save_RemovesRecoverySnapshot()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "original");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.SelectedDocument!.SourceText = "modified";

        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.True(_recoveryStore.RemoveSnapshotCalled > 0);
    }

    // --- Save failures, encoding, concurrent edits ---

    private readonly List<string> _tempFiles = [];

    private string CreateTempFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ascolotl-vm-{Guid.NewGuid():N}.adoc");
        File.WriteAllText(path, content);
        _tempFiles.Add(path);
        return path;
    }

    [Fact]
    public async Task Save_WriteFails_ShowsSaveFailedAndKeepsDocumentDirty()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "original");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.SelectedDocument!.SourceText = "modified";
        _fileService.SaveException = new UnauthorizedAccessException("Access denied");

        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal("Save Failed", Assert.Single(_dialogService.Errors).Title);
        Assert.True(vm.SelectedDocument.IsDirty);
    }

    [Fact]
    public async Task AppClosing_WriteFails_AbortsClose()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "original");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.SelectedDocument!.SourceText = "modified";
        _dialogService.NextResult = SaveConfirmationResult.Save;
        _fileService.SaveException = new IOException("Disk full");

        Assert.False(await vm.HandleAppClosingAsync());
        Assert.True(vm.SelectedDocument.IsDirty);
    }

    [Fact]
    public async Task Save_KeepsEncodingTheFileWasReadWith()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileEncoding = System.Text.Encoding.UTF8; // with BOM
        _fileService.OpenFileResult = ("/tmp/test.adoc", "original");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.SelectedDocument!.SourceText = "modified";

        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal(3, _fileService.LastSavedEncoding!.GetPreamble().Length);
    }

    [Fact]
    public async Task Save_TypingDuringSave_StaysDirty()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/test.adoc", "original");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "modified";
        _fileService.DuringSave = () => doc.SourceText += " and typed during save";

        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal("modified", _fileService.LastSavedContent);
        Assert.True(doc.IsDirty);
        doc.SourceText = "modified"; // the typing undone: as saved
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public void Document_EditedBackToItsSavedText_IsNotDirty_UnlessRecovered()
    {
        var doc = new DocumentViewModel();
        doc.BeginLoad();
        doc.SourceText = "saved";
        doc.EndLoad();
        doc.MarkClean();

        doc.SourceText = "saved and more";
        Assert.True(doc.IsDirty);
        doc.SourceText = "saved";
        Assert.False(doc.IsDirty);

        doc.MarkUnsaved(); // recovered: the file holds other text
        doc.SourceText = "saved!";
        doc.SourceText = "saved";
        Assert.True(doc.IsDirty);
    }

    [Fact]
    public async Task Save_FileReplacedByAnOlderCopy_IsAConflict()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("on disk");
        _fileService.OpenFileResult = (path, "on disk");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "my edits";
        File.SetLastWriteTimeUtc(path, doc.LastKnownWriteTime!.Value.AddHours(-1)); // a sync keeps the other machine's time

        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal(1, _dialogService.ShowFileConflictCalled);
        Assert.Equal(0, _fileService.SaveFileCalled);
    }

    [Fact]
    public async Task Save_WritesEveryLineEndAsTheFileHadThem()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/crlf.adoc", "= Title\r\n\r\nText.\r\n");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText += "\nNew paragraph.\n"; // as a block command adds lines

        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal("= Title\r\n\r\nText.\r\n\r\nNew paragraph.\r\n", _fileService.LastSavedContent);
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public async Task Save_ThroughASymlink_SeesTheTargetChange()
    {
        var vm = CreateViewModel();
        var target = CreateTempFile("on disk");
        var link = target + ".link.adoc";
        try { File.CreateSymbolicLink(link, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // Windows without Developer Mode
        try
        {
            _fileService.OpenFileResult = (link, "on disk");
            await vm.OpenDocumentCommand.ExecuteAsync(null);
            var doc = vm.SelectedDocument!;
            doc.SourceText = "my edits";
            File.SetLastWriteTimeUtc(target, doc.LastKnownWriteTime!.Value.AddHours(1)); // another program wrote the file

            await vm.SaveDocumentCommand.ExecuteAsync(null);

            Assert.Equal(1, _dialogService.ShowFileConflictCalled);
            Assert.Equal(0, _fileService.SaveFileCalled);
        }
        finally
        {
            File.Delete(link);
        }
    }

    [Fact]
    public async Task SaveAll_ConflictAnsweredCancel_DoesNotSayAllSaved()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("on disk");
        _fileService.OpenFileResult = (path, "on disk");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var conflicting = vm.SelectedDocument!;
        conflicting.SourceText = "my edits";
        conflicting.LastKnownWriteTime = File.GetLastWriteTimeUtc(path).AddMinutes(-1); // changed on disk since
        _dialogService.NextFileConflictResult = FileConflictResult.Cancel;

        await vm.SaveAllCommand.ExecuteAsync(null);

        Assert.True(conflicting.IsDirty);
        Assert.NotEqual(Ascolotl.Core.Resources.Strings.StatusAllSaved, vm.StatusText);
    }

    [Fact]
    public async Task SaveAll_ConflictAnsweredSaveAs_SavesTheConflictingDocument()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("on disk");
        _fileService.OpenFileResult = (path, "on disk");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var conflicting = vm.SelectedDocument!;
        conflicting.SourceText = "conflicting edits";
        conflicting.LastKnownWriteTime = File.GetLastWriteTimeUtc(path).AddMinutes(-1); // changed on disk since
        vm.NewDocumentCommand.Execute(null); // another tab is selected
        _dialogService.NextFileConflictResult = FileConflictResult.SaveAs;
        _fileService.SaveFileAsResult = "/tmp/copy.adoc";

        await vm.SaveAllCommand.ExecuteAsync(null);

        Assert.Equal("conflicting edits", _fileService.LastSavedContent);
        Assert.Equal("/tmp/copy.adoc", conflicting.FilePath);
        Assert.False(conflicting.IsDirty);
    }

    [Fact]
    public async Task CheckAndRecover_NoSnapshotLoads_ReturnsFalse()
    {
        var vm = CreateViewModel();
        _recoveryStore.SetEntries([new() { DocumentId = "lost", DisplayName = "lost.adoc" }]);
        _dialogService.NextRecoveryResult = true;

        Assert.False(await vm.CheckAndRecoverAsync());
    }

    [Fact]
    public async Task RestoreSession_AfterRecovery_AddsTheOtherTabsAndKeepsRecoveredInFront()
    {
        var vm = CreateViewModel();
        var recoveredPath = CreateTempFile("a");
        var otherPath = CreateTempFile("b");
        _recoveryStore.SetEntries([new() { DocumentId = "a", OriginalFilePath = recoveredPath, DisplayName = "a.adoc" }]);
        _recoveryStore.SetSnapshot("a", "a, edited");
        _dialogService.NextRecoveryResult = true;
        _sessionStore.NextLoadResult = new SessionState
        {
            SelectedIndex = 1,
            OpenDocuments =
            [
                new() { DocumentId = "a", FilePath = recoveredPath, DisplayName = "a.adoc" },
                new() { DocumentId = "b", FilePath = otherPath, DisplayName = "b.adoc" },
            ],
        };

        await vm.CheckAndRecoverAsync();
        await vm.RestoreSessionAsync();

        Assert.Equal(["a, edited", "b"], vm.Documents.Select(d => d.SourceText));
        Assert.Equal("a, edited", vm.SelectedDocument!.SourceText);
    }

    [Fact]
    public void F1_OnAMarkdownTab_ShowsTheMarkdownSyntax()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/notes.md", "# Notes");
        _ = vm.OpenDocumentCommand.ExecuteAsync(null);

        vm.ShowSyntaxReferenceCommand.Execute(null);

        Assert.True(vm.SyntaxReference.Markdown);
    }

    [Fact]
    public void SaveSession_FrontTabIndexCountsSavedTabsOnly_AndKeepsTopLines()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null); // untitled: not saved
        _fileService.OpenFileResult = ("/tmp/a.adoc", "a");
        _ = vm.OpenDocumentCommand.ExecuteAsync(null);
        _fileService.OpenFileResult = ("/tmp/b.adoc", "b");
        _ = vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.Documents[2].TopLine = 42;
        vm.Documents[2].PageScroll = 0.3;
        vm.SelectedDocument = vm.Documents[2];
        vm.SetEditorModeCommand.Execute(EditorMode.Split);

        vm.SaveSession();

        Assert.Equal(1, _sessionStore.LastSavedState!.SelectedIndex);
        Assert.Equal([0, 42], _sessionStore.LastSavedState.OpenDocuments.Select(d => d.TopLine));
        Assert.Equal([EditorMode.Wysiwyg, EditorMode.Split], _sessionStore.LastSavedState.OpenDocuments.Select(d => d.EditorMode));
        Assert.Equal([0, 0.3], _sessionStore.LastSavedState.OpenDocuments.Select(d => d.PageScroll));
    }

    [Fact]
    public async Task RestoreSession_FrontTabByPath_WhenAnEarlierFileIsGone()
    {
        var vm = CreateViewModel();
        var a = CreateTempFile("a");
        var b = CreateTempFile("b");
        _sessionStore.NextLoadResult = new SessionState
        {
            SelectedIndex = 2,
            OpenDocuments =
            [
                new() { DocumentId = "gone", FilePath = Path.Combine(Path.GetTempPath(), $"gone-{Guid.NewGuid():N}.adoc"), DisplayName = "gone.adoc" },
                new() { DocumentId = "a", FilePath = a, DisplayName = "a.adoc", EditorMode = (EditorMode)42 },
                new() { DocumentId = "b", FilePath = b, DisplayName = "b.adoc", TopLine = 7, EditorMode = EditorMode.Source },
            ],
        };

        await vm.RestoreSessionAsync();

        Assert.Equal("b", vm.SelectedDocument!.SourceText);
        Assert.Equal(7, vm.SelectedDocument.TopLine);
        Assert.Equal(EditorMode.Source, vm.EditorMode);
        Assert.Equal(EditorMode.Wysiwyg, vm.Documents[0].EditorMode); // an unknown mode in the file
    }

    [Fact]
    public async Task CheckAndRecover_UsesWriteTimeStoredWithSnapshot()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("changed while the app was down");
        var basedOn = File.GetLastWriteTimeUtc(path).AddMinutes(-5);
        _recoveryStore.SetEntries([new() { DocumentId = "d", OriginalFilePath = path, DisplayName = "d.adoc", FileWriteTime = basedOn }]);
        _recoveryStore.SetSnapshot("d", "recovered");
        _dialogService.NextRecoveryResult = true;

        await vm.CheckAndRecoverAsync();
        await vm.SaveDocumentCommand.ExecuteAsync(null);

        Assert.Equal(1, _dialogService.ShowFileConflictCalled);
        Assert.Equal(0, _fileService.SaveFileCalled); // conflict dialog cancelled
    }

    [Fact]
    public void Autosave_PassesBaseWriteTimeToRecoveryStore()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "dirty";
        doc.LastKnownWriteTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        vm.RunAutosave();

        Assert.Equal(doc.LastKnownWriteTime, _recoveryStore.LastSavedFileWriteTime);
    }

    [Fact]
    public async Task Autosave_WritesTheFileOffTheCallingThread()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/auto.adoc", "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.SelectedDocument!.SourceText = "New.";
        vm.AutoSave = true;
        var caller = Environment.CurrentManagedThreadId;
        var wrote = caller;
        _fileService.DuringSave = () => wrote = Environment.CurrentManagedThreadId;

        await vm.RunAutosaveInBackground();

        Assert.Equal("New.", _fileService.LastSavedContent);
        Assert.NotEqual(caller, wrote);
    }

    [Fact]
    public async Task Autosave_MarksTheFileSaved_AndSaysSo()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/auto.adoc", "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "New.";
        await Task.Delay(100);
        vm.AutoSave = true;

        await vm.RunAutosaveInBackground();

        Assert.False(doc.IsDirty);
        Assert.Null(_recoveryStore.LoadSnapshot(doc.DocumentId));
        Assert.Equal(string.Format(Ascolotl.Core.Resources.Strings.StatusAutoSaved, doc.DisplayName), vm.StatusText);
    }

    [Fact]
    public async Task Autosave_TypedDuringTheWrite_LeavesTheDocumentDirty()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/auto.adoc", "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "New.";
        vm.AutoSave = true;
        _fileService.DuringSave = () => doc.SourceText = "Typed during the write.";

        await vm.RunAutosaveInBackground();

        Assert.Equal("New.", _fileService.LastSavedContent);
        Assert.True(doc.IsDirty);
        Assert.NotNull(_recoveryStore.LoadSnapshot(doc.DocumentId));
    }

    [Fact]
    public async Task Autosave_Off_LeavesTheFileAlone()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/auto.adoc", "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        vm.SelectedDocument!.SourceText = "New.";

        await vm.RunAutosaveInBackground();

        Assert.Equal(0, _fileService.SaveFileCalled);
    }

    [Fact]
    public async Task Save_TakesItsTurnBehindAnAutosave_AndTheFileGetsTheNewestText()
    {
        var vm = CreateViewModel();
        _fileService.OpenFileResult = ("/tmp/turn.adoc", "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "Saved by autosave.";
        vm.AutoSave = true;
        var slowDisk = new TaskCompletionSource();
        _fileService.SaveWaitsFor = slowDisk.Task;

        var autosave = vm.RunAutosaveInBackground();
        await _fileService.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, _fileService.SaveFileCalled);

        doc.SourceText = "Saved by hand.";
        await Task.Delay(100); // its render settles first, so it cannot take the status back below
        var save = vm.SaveDocumentCommand.ExecuteAsync(null);
        await Task.Delay(100);
        Assert.Equal(1, _fileService.SaveFileCalled);
        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusLine);

        slowDisk.SetResult();
        await autosave;
        await save;

        Assert.Equal(2, _fileService.SaveFileCalled);
        Assert.Equal("Saved by hand.", _fileService.LastSavedContent);
        Assert.Equal(string.Format(Ascolotl.Core.Resources.Strings.StatusSaved, doc.DisplayName), vm.StatusLine);
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public async Task Save_ThatFailsWhileWaiting_LeavesNoSavingStateBehind()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("Old.");
        _fileService.OpenFileResult = (path, "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "Saved by autosave.";
        vm.AutoSave = true;
        var slowDisk = new TaskCompletionSource();
        _fileService.SaveWaitsFor = slowDisk.Task;
        _fileService.SaveException = new IOException("disk full");

        var autosave = vm.RunAutosaveInBackground();
        await _fileService.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        doc.SourceText = "Saved by hand.";
        await Task.Delay(100);
        var save = vm.SaveDocumentCommand.ExecuteAsync(null);
        await Task.Delay(100);
        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusLine);

        slowDisk.SetResult();
        await autosave;
        await save;

        Assert.NotEqual(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusLine);
        Assert.Equal(Ascolotl.Core.Resources.Strings.SaveFailedTitle, Assert.Single(_dialogService.Errors).Title);
        Assert.True(doc.IsDirty);
    }

    [Fact]
    public async Task Save_DoesNotMistakeAFinishedAutosaveForAnotherProgram()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("Old.");
        _fileService.OpenFileResult = (path, "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "Saved by autosave.";
        vm.AutoSave = true;
        var slowDisk = new TaskCompletionSource();
        _fileService.SaveWaitsFor = slowDisk.Task;

        var autosave = vm.RunAutosaveInBackground();
        await _fileService.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, _fileService.SaveFileCalled);
        File.SetLastWriteTimeUtc(path, doc.LastKnownWriteTime!.Value.AddMinutes(1)); // its write has landed, its turn is not given up yet

        doc.SourceText = "Saved by hand.";
        var save = vm.SaveDocumentCommand.ExecuteAsync(null);
        await Task.Delay(100);
        Assert.Equal(0, _dialogService.ShowFileConflictCalled);

        slowDisk.SetResult();
        await autosave;
        await save;

        Assert.Equal(0, _dialogService.ShowFileConflictCalled);
        Assert.Equal(2, _fileService.SaveFileCalled);
        Assert.Equal("Saved by hand.", _fileService.LastSavedContent);
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public async Task SaveAll_SaysSavingWhileItWaitsForAnAutosave()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("Old.");
        _fileService.OpenFileResult = (path, "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "Saved by autosave.";
        await Task.Delay(100);
        vm.AutoSave = true;
        var slowDisk = new TaskCompletionSource();
        _fileService.SaveWaitsFor = slowDisk.Task;

        var autosave = vm.RunAutosaveInBackground();
        await _fileService.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var saveAll = vm.SaveAllCommand.ExecuteAsync(null);
        await Task.Delay(100);
        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusLine);

        slowDisk.SetResult();
        await autosave;
        await saveAll;

        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusAllSaved, vm.StatusLine);
    }

    [Fact]
    public async Task Closing_SaysSavingWhileItWaitsForAnAutosave()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("Old.");
        _fileService.OpenFileResult = (path, "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "Saved by autosave.";
        await Task.Delay(100);
        vm.AutoSave = true;
        var slowDisk = new TaskCompletionSource();
        _fileService.SaveWaitsFor = slowDisk.Task;

        var autosave = vm.RunAutosaveInBackground();
        await _fileService.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _dialogService.NextResult = SaveConfirmationResult.Save;

        var closing = vm.HandleAppClosingAsync();
        await Task.Delay(100);
        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusLine);

        slowDisk.SetResult();
        await autosave;

        Assert.True(await closing);
        Assert.NotEqual(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusLine);
    }

    [Fact]
    public async Task OtherNewsWhileSaving_DoesNotHideTheSavingState()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("Old.");
        _fileService.OpenFileResult = (path, "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "Saved by autosave.";
        await Task.Delay(100);
        vm.AutoSave = true;
        var slowDisk = new TaskCompletionSource();
        _fileService.SaveWaitsFor = slowDisk.Task;

        var autosave = vm.RunAutosaveInBackground();
        await _fileService.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var save = vm.SaveDocumentCommand.ExecuteAsync(null);
        await Task.Delay(100);
        vm.StatusText = Ascolotl.Core.Resources.Strings.StatusRenderComplete;
        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusRenderComplete, vm.StatusText);
        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusLine);

        slowDisk.SetResult();
        await autosave;
        await save;

        Assert.Equal(string.Format(Ascolotl.Core.Resources.Strings.StatusSaved, doc.DisplayName), vm.StatusLine);
        Assert.Equal(string.Format(Ascolotl.Core.Resources.Strings.StatusSaved, doc.DisplayName), vm.StatusText);
    }

    [Fact]
    public async Task SaveCancelledAtTheConflictDialog_LeavesNoSavingTextBehind()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("Old.");
        _fileService.OpenFileResult = (path, "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "Saved by autosave.";
        await Task.Delay(100);
        vm.AutoSave = true;
        var slowDisk = new TaskCompletionSource();
        _fileService.SaveWaitsFor = slowDisk.Task;
        _fileService.SaveException = new IOException("disk full");

        var autosave = vm.RunAutosaveInBackground();
        await _fileService.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        _dialogService.NextFileConflictResult = FileConflictResult.Cancel;
        vm.StatusText = Ascolotl.Core.Resources.Strings.StatusRenderComplete;

        var save = vm.SaveDocumentCommand.ExecuteAsync(null);
        await Task.Delay(100);
        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusLine);
        vm.StatusText = Ascolotl.Core.Resources.Strings.SpellingOff;

        slowDisk.SetResult();
        await autosave;
        await save;

        Assert.Equal(Ascolotl.Core.Resources.Strings.SpellingOff, vm.StatusLine);
        Assert.Equal(1, _dialogService.ShowFileConflictCalled);
        Assert.Equal(1, _fileService.SaveFileCalled);
        Assert.True(doc.IsDirty);
        Assert.NotEqual(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusLine);
        Assert.NotEqual(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusText);
    }

    [Fact]
    public async Task NewsWhileTheErrorDialogIsOpen_DoesNotReplaceTheSaveResult()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("Old.");
        _fileService.OpenFileResult = (path, "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "Saved by hand.";
        await Task.Delay(100);
        _fileService.SaveException = new IOException("disk full");
        var dialog = new TaskCompletionSource();
        _dialogService.ErrorWaitsFor = dialog.Task;

        var save = vm.SaveDocumentCommand.ExecuteAsync(null);
        await _dialogService.ErrorShown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(_dialogService.Errors);
        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusSaving, vm.StatusLine);
        vm.StatusText = Ascolotl.Core.Resources.Strings.StatusRenderComplete;
        Assert.Equal(Ascolotl.Core.Resources.Strings.StatusRenderComplete, vm.StatusText);

        dialog.SetResult();
        await save;

        Assert.Contains("disk full", vm.StatusLine);
        Assert.Contains("disk full", vm.StatusText);
        Assert.True(doc.IsDirty);
    }

    [Fact]
    public void ProjectTree_LeavesOutBuildOutputFolders()
    {
        var root = Directory.CreateTempSubdirectory("tree-").FullName;
        var vm = CreateViewModel();
        try
        {
            File.WriteAllText(Path.Combine(root, "guide.adoc"), "= Guide\n");
            foreach (var folder in new[] { "bin", "obj", "node_modules" })
            {
                Directory.CreateDirectory(Path.Combine(root, folder));
                File.WriteAllText(Path.Combine(root, folder, "copy.adoc"), "= Copy\n");
            }

            vm.LoadProjectFolder(root);

            Assert.Equal(["guide.adoc"], vm.ProjectRoots.Select(n => n.Name));
        }
        finally
        {
            vm.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Change_WhileTheFilesTreeIsHidden_IsAppliedWhenItShows()
    {
        var root = Directory.CreateTempSubdirectory("tree-").FullName;
        var vm = CreateViewModel();
        try
        {
            File.WriteAllText(Path.Combine(root, "guide.adoc"), "= Guide\n");
            vm.LoadProjectFolder(root);
            vm.SidebarFilesActive = false;

            File.WriteAllText(Path.Combine(root, "chapter.adoc"), "= Chapter\n");
            vm.RefreshTreeAfterChange();

            Assert.DoesNotContain("chapter.adoc", vm.ProjectRoots.Select(n => n.Name));
            vm.SidebarFilesActive = true;
            Assert.Contains("chapter.adoc", vm.ProjectRoots.Select(n => n.Name));
        }
        finally
        {
            vm.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Dispose_StopsWatchingAndCanRunTwice()
    {
        var root = Directory.CreateTempSubdirectory("tree-").FullName;
        try
        {
            var vm = CreateViewModel();
            vm.LoadProjectFolder(root);

            vm.Dispose();
            vm.Dispose();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A UI thread stand-in: Post runs the callback where the timer called it.</summary>
    private sealed class InlineContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    [Fact]
    public async Task AChangeOnDisk_RefreshesTheFilesTree()
    {
        var root = Directory.CreateTempSubdirectory("tree-").FullName;
        SynchronizationContext.SetSynchronizationContext(new InlineContext()); // a window's UI thread
        var vm = CreateViewModel();
        try
        {
            vm.LoadProjectFolder(root);
            File.WriteAllText(Path.Combine(root, "added.adoc"), "= Added\n");

            vm.ScheduleTreeRefresh();

            // The debounce is half a second, then a build: the test waits for the file to show.
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !vm.ProjectRoots.Any(node => node.Name == "added.adoc"))
                await Task.Delay(25);
            await vm.PendingTreeRefresh.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Contains("added.adoc", vm.ProjectRoots.Select(node => node.Name));
        }
        finally
        {
            vm.Dispose();
            SynchronizationContext.SetSynchronizationContext(null);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WithoutAUIThread_AChangeOnDisk_BuildsNothing()
    {
        var root = Directory.CreateTempSubdirectory("tree-").FullName;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null); // a test: no window to post to
        var vm = CreateViewModel();
        try
        {
            vm.LoadProjectFolder(root);
            File.WriteAllText(Path.Combine(root, "late.adoc"), "= Late\n");

            vm.ScheduleTreeRefresh();
            await Task.Delay(900); // past the debounce: with no UI thread the post is dropped

            Assert.DoesNotContain("late.adoc", vm.ProjectRoots.Select(node => node.Name));
        }
        finally
        {
            vm.Dispose();
            SynchronizationContext.SetSynchronizationContext(previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Autosave_LeavesAFileAnotherProgramChangedAlone()
    {
        var vm = CreateViewModel();
        var path = CreateTempFile("Old.");
        _fileService.OpenFileResult = (path, "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "Mine.";
        vm.AutoSave = true;
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        await vm.RunAutosaveInBackground();

        Assert.Equal(0, _fileService.SaveFileCalled);
        Assert.True(doc.IsDirty);
    }

    [Fact]
    public async Task Autosave_WritesARecoveredDocumentBackToItsFile()
    {
        var path = CreateTempFile("Old.");
        _recoveryStore.SetEntries([
            new() { DocumentId = "doc1", OriginalFilePath = path, DisplayName = "auto.adoc", Timestamp = DateTime.UtcNow }
        ]);
        _recoveryStore.SetSnapshot("doc1", "Recovered.");
        _dialogService.NextRecoveryResult = true;
        var vm = CreateViewModel();
        await vm.CheckAndRecoverAsync();
        vm.AutoSave = true;

        await vm.RunAutosaveInBackground();

        Assert.Equal("Recovered.", _fileService.LastSavedContent);
        Assert.False(vm.SelectedDocument!.IsDirty);
    }
}
