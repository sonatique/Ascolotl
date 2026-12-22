using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.Services;
using Ascolotl.Core.Spelling;

namespace Ascolotl.Core.ViewModels;

public partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IFileService _fileService;
    private readonly IDialogService _dialogService;
    private readonly IRenderService _renderService;
    private readonly IExportService? _exportService;
    private readonly IWebsiteExportService? _websiteExportService;
    private readonly IDocumentImportService? _importService;
    private readonly IRecoveryStore? _recoveryStore;
    // Recovery entries this instance wrote or took over; shutdown removes only these,
    // so a second instance sharing the folder keeps its own.
    private readonly HashSet<string> _ownSnapshots = [];
    private readonly ISessionStore? _sessionStore;
    private readonly IAppLog? _log;
    private readonly int _debounceMs;
    private Task _autosaveWrite = Task.CompletedTask;
    private readonly SemaphoreSlim _autosaveGate = new(1, 1);
    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;
    private FileSystemWatcher? _projectWatcher;
    private System.Threading.Timer? _watchDebounce;
    private readonly object _refreshLock = new();
    private bool _treeStale;
    private bool _refreshingTree;
    private bool _disposed;

    private const int MaxRecentFiles = 20;
    private const int DefaultAutoSaveIntervalSeconds = 30;
    private const int MinAutoSaveIntervalSeconds = 5;
    private const int MaxAutoSaveIntervalSeconds = 3600;

    private CancellationTokenSource? _renderCts;
    private readonly Stack<string> _closedTabPaths = new();
    private System.Threading.Timer? _autosaveTimer;

    [ObservableProperty]
    private DocumentViewModel? _selectedDocument;

    [ObservableProperty]
    private AppTheme _currentTheme;

    private string _statusText = Strings.Ready;
    private int _saves; // saves running: Save All and Ctrl+S can overlap
    private string? _saveResult; // a running save's own result, shown again when it ends

    /// <summary>The status bar's news. A save in progress does not hold it back: the bar shows
    /// "Saving" on its own line meanwhile, and the save's own result comes after it.</summary>
    public string StatusText
    {
        get => _statusText;
        set => SetStatus(value);
    }

    public string StatusLine => _saves > 0 ? Strings.StatusSaving : _statusText;

    /// <summary>Shows a save's own result. A save still running shows it again when it ends,
    /// so news that arrived during the wait cannot replace it.</summary>
    private void SaySaveResult(string message)
    {
        if (_saves > 0) _saveResult = message;
        SetStatus(message);
    }

    private void SetStatus(string value)
    {
        if (_statusText == value) return;
        _statusText = value;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusLine));
    }

    [ObservableProperty]
    private EditorMode _editorMode = EditorMode.Wysiwyg;

    [ObservableProperty]
    private bool _showTitleAndToc;

    [ObservableProperty]
    private bool _syncScrolling = true;

    [ObservableProperty]
    private bool _checkSpelling = true;

    /// <summary>Save dirty files to disk on each autosave tick, not only a recovery copy.</summary>
    [ObservableProperty]
    private bool _autoSave;

    /// <summary>How often autosave runs, in seconds: at least 5, at most an hour.</summary>
    [ObservableProperty]
    private int _autoSaveIntervalSeconds = DefaultAutoSaveIntervalSeconds;

    partial void OnAutoSaveIntervalSecondsChanged(int value)
    {
        var kept = Math.Clamp(value, MinAutoSaveIntervalSeconds, MaxAutoSaveIntervalSeconds);
        if (kept != value)
        {
            AutoSaveIntervalSeconds = kept; // set again, and this runs once more with the kept value
            return;
        }
        // Running: the next tick is at the new distance. Not running: the next start reads it.
        if (_autosaveTimer is not null)
        {
            StopAutosave();
            StartAutosave();
        }
    }

    partial void OnCheckSpellingChanged(bool value)
    {
        SpellCheck.Enabled = value;
        if (!value)
            foreach (var doc in Documents)
                doc.SpellingDiagnostics = []; // off: no rows to track
        OnPropertyChanged(nameof(SpellingEmptyText));
        if (value && SelectedDocument is not null)
            RequestRender(); // on: one check for the panel
    }

    [ObservableProperty]
    private bool _showOutlinePane;

    /// <summary>The problems list below the outline: the document in front's
    /// parse errors and warnings, each a click away from its line.</summary>
    [ObservableProperty]
    private bool _showProblemsPane = true;

    /// <summary>The spelling list below the problems: the document in front's
    /// misspellings, each a click away from its line.</summary>
    [ObservableProperty]
    private bool _showSpellingPane = true;

    [ObservableProperty]
    private bool _hamburgerMenu = true;

    [ObservableProperty]
    private bool _editorWordWrap = true;

    /// <summary>All but the paragraph at work is dimmed, on the page and in the source.</summary>
    [ObservableProperty]
    private bool _focusMode;

    /// <summary>The caret's line stays in the middle of the view while one types.</summary>
    [ObservableProperty]
    private bool _typewriterMode;

    /// <summary>Print-like page preview: the preview pane flows content into
    /// fixed A4 pages (matching the PDF export's geometry) instead of a
    /// continuous column.</summary>
    [ObservableProperty]
    private bool _pagePreview;

    [RelayCommand]
    private void TogglePagePreview() => PagePreview = !PagePreview;

    /// <summary>The Kroki server, read from the settings file; set it before <see cref="DiagramMode"/>.</summary>
    public string KrokiServer { get; set; } = Diagrams.DefaultKrokiServer;

    /// <summary>How diagram blocks are drawn in the preview and the exports: off unless chosen.</summary>
    [ObservableProperty]
    private DiagramMode _diagramMode;

    [RelayCommand]
    private void SetDiagramMode(DiagramMode mode) => DiagramMode = mode;

    /// <summary>False in a Flatpak: its sandbox can't run the diagram programs installed on the host.</summary>
    public static bool LocalDiagramToolsReachable => Environment.GetEnvironmentVariable("FLATPAK_ID") is null;

    partial void OnDiagramModeChanged(DiagramMode value)
    {
        // Off, not Kroki: nothing may start leaving the computer unless the user chooses it.
        if (value == DiagramMode.LocalTools && !LocalDiagramToolsReachable) { DiagramMode = DiagramMode.Off; return; }
        Diagrams.Configure(value, KrokiServer);
        OnPropertyChanged(nameof(IsDiagramsOff));
        OnPropertyChanged(nameof(IsDiagramsLocal));
        OnPropertyChanged(nameof(IsDiagramsKroki));
        if (SelectedDocument is not null)
            RequestRender(immediate: true);
    }

    public bool IsDiagramsOff => DiagramMode == DiagramMode.Off;
    public bool IsDiagramsLocal => DiagramMode == DiagramMode.LocalTools;
    public bool IsDiagramsKroki => DiagramMode == DiagramMode.Kroki;
    /// <summary>Scale the preview page to the pane's width; explicit zoom turns it off.</summary>
    [ObservableProperty]
    private bool _previewFitWidth;

    /// <summary>How PDF exports derive their Title metadata.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPdfTitleFull), nameof(IsPdfTitleUpToColon))]
    private PdfTitleRule _pdfTitleRule = PdfTitleRule.UpToFirstColon;

    public bool IsPdfTitleFull => PdfTitleRule == PdfTitleRule.FullTitle;
    public bool IsPdfTitleUpToColon => PdfTitleRule == PdfTitleRule.UpToFirstColon;

    /// <summary>Show the PDF title for editing before each PDF export.</summary>
    [ObservableProperty]
    private bool _askPdfTitle;

    /// <summary>
    /// The user's default style: an asciidoctor-pdf YAML theme applied to
    /// PDF/HTML/EPUB export and the live preview; null = built-in look.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStyle))]
    [NotifyPropertyChangedFor(nameof(StyleMenuHeader))]
    private string? _stylePath;

    public bool HasStyle => StylePath is not null;

    /// <summary>Style-menu line naming the active style ("_" doubled: it marks access keys).</summary>
    public string StyleMenuHeader =>
        string.Format(Strings.StyleCurrent, StylePath is null ? Strings.StyleBuiltIn : Path.GetFileName(StylePath).Replace("_", "__"));

    public ObservableCollection<OutlineItem> OutlineItems { get; } = [];

    // --- Project workspace (folder sidebar) ---

    /// <summary>Root folder of the open project workspace, or null.</summary>
    [ObservableProperty]
    private string? _projectFolderPath;

    /// <summary>True when the sidebar shows the file tree instead of the outline.</summary>
    [ObservableProperty]
    private bool _sidebarFilesActive;

    public bool HasProject => ProjectFolderPath is not null;

    public ObservableCollection<ProjectNode> ProjectRoots { get; } = [];

    partial void OnSidebarFilesActiveChanged(bool value)
    {
        if (!value || !_treeStale || ProjectFolderPath is null) return;
        _treeStale = false;
        RefreshProjectTree();
    }

    partial void OnProjectFolderPathChanged(string? value)
    {
        OnPropertyChanged(nameof(HasProject));
        if (value is null) SidebarFilesActive = false;
        WatchProject(value);
    }

    private void WatchProject(string? folder)
    {
        _projectWatcher?.Dispose();
        _projectWatcher = null;
        if (folder is null || !Directory.Exists(folder)) return;
        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
            };
            watcher.Created += (_, _) => ScheduleTreeRefresh();
            watcher.Changed += (_, _) => ScheduleTreeRefresh(); // an editor writes the file in place
            watcher.Deleted += (_, _) => ScheduleTreeRefresh();
            watcher.Renamed += (_, _) => ScheduleTreeRefresh();
            // A buffer overflow hides changes: one full refresh puts the tree right again.
            watcher.Error += (_, _) => ScheduleTreeRefresh();
            watcher.EnableRaisingEvents = true;
            _projectWatcher = watcher;
        }
        catch (Exception ex)
        {
            _log?.Warn($"Could not watch {folder}: {ex.Message}");
        }
    }

    /// <summary>Asks for a refresh a moment after the last change. Watcher events arrive on pool threads: the one timer is changed under a lock, so no event loses it or disposes the one another event just made.</summary>
    internal void ScheduleTreeRefresh()
    {
        lock (_refreshLock)
        {
            if (_disposed) return;
            _watchDebounce ??= new System.Threading.Timer(
                _ => PostTreeRefresh(), null, Timeout.Infinite, Timeout.Infinite);
            _watchDebounce.Change(500, Timeout.Infinite);
        }
    }

    /// <summary>Moves the refresh to the UI thread: the tree is a bound collection.
    /// With no UI thread (a test) there is no tree to update.</summary>
    private void PostTreeRefresh()
    {
        if (_uiContext is not { } ui) return;
        ui.Post(_ => RefreshTreeAfterChange(), null);
    }

    /// <summary>The build the last change started: a test waits on it, the window does not.</summary>
    internal Task PendingTreeRefresh { get; private set; } = Task.CompletedTask;

    internal void RefreshTreeAfterChange()
    {
        if (_disposed) return;
        if (!SidebarFilesActive || ProjectFolderPath is null)
        {
            _treeStale = true;
            return;
        }
        PendingTreeRefresh = RefreshProjectTreeAsync();
    }

    // Computed properties for menu checkmarks
    public bool IsSourceMode => EditorMode == EditorMode.Source;
    public bool IsSplitMode => EditorMode == EditorMode.Split;
    public bool IsWysiwygMode => EditorMode == EditorMode.Wysiwyg;
    public bool IsReadMode => EditorMode == EditorMode.Read;
    /// <summary>The source pane is shown: Source and Split.</summary>
    public bool IsSourceShown => EditorMode is EditorMode.Source or EditorMode.Split;
    /// <summary>Formatting applies: Split and WYSIWYG, not Source (its own keys) nor Read.</summary>
    public bool IsFormattingShown => EditorMode is EditorMode.Split or EditorMode.Wysiwyg;
    public bool IsThemeLight => CurrentTheme == AppTheme.Light;
    public bool IsThemeDark => CurrentTheme == AppTheme.Dark;
    public bool IsThemeSystem => CurrentTheme == AppTheme.System;
    public bool IsLanguageSystem => UiLanguageCode == "";
    public bool IsLanguageEnglish => UiLanguageCode == "en";
    public bool IsLanguageFrench => UiLanguageCode == "fr";
    public bool IsLanguageGerman => UiLanguageCode == "de";
    public bool IsLanguageItalian => UiLanguageCode == "it";
    public bool IsLanguageSpanish => UiLanguageCode == "es";

    /// <summary>Interface language code, or "" for the system's. Takes effect at the next start.</summary>
    [ObservableProperty]
    private string _uiLanguageCode = "";

    public ObservableCollection<DocumentViewModel> Documents { get; } = [];
    public ObservableCollection<string> RecentFiles { get; } = [];

    /// <summary>True when no document tabs are open — drives the empty-state view.</summary>
    public bool HasNoDocuments => Documents.Count == 0 && !OpeningDocuments;

    /// <summary>
    /// True while startup opens documents (restored tabs, files to open), so the
    /// empty-state screen doesn't flash before they arrive.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoDocuments))]
    private bool _openingDocuments;

    public CommandPaletteViewModel CommandPalette { get; }

    /// <summary>Searchable AsciiDoc syntax reference (F1) — Coach-style help.</summary>
    public SyntaxReferenceViewModel SyntaxReference { get; } = new();

    [RelayCommand]
    private Task ShowAboutAsync() => _dialogService.ShowAboutAsync();

    /// <summary>Opens the reference, in a window of its own, or brings it to the front.</summary>
    [RelayCommand]
    private void ShowSyntaxReference() => SyntaxReference.Open(SelectedDocument?.IsMarkdown == true);

    /// <summary>What every key does, in a window of its own.</summary>
    public IReadOnlyList<ShortcutGroup> KeyboardShortcuts => ShortcutGroup.For(CommandPalette.AllCommands);

    public event Action? KeyboardShortcutsRequested;

    /// <summary>Undo (false) or redo (true) asked from the menu or the palette, for the view's editor.</summary>
    public event Action<bool>? UndoRequested;

    [RelayCommand]
    private void Undo() => UndoRequested?.Invoke(false);

    [RelayCommand]
    private void Redo() => UndoRequested?.Invoke(true);

    [RelayCommand]
    private void ShowKeyboardShortcuts() => KeyboardShortcutsRequested?.Invoke();

    [RelayCommand]
    private void ShowPreferences() => PreferencesRequested?.Invoke();

    [RelayCommand]
    private void FindInFiles() => FindInFilesRequested?.Invoke();

    [RelayCommand]
    private void QuickOpen() => QuickOpenRequested?.Invoke();

    [RelayCommand]
    private void GoToLine() => GoToLineRequested?.Invoke();

    public ObservableCollection<string> IgnoredWords { get; } = [];

    [RelayCommand]
    private void LoadIgnoredWords()
    {
        IgnoredWords.Clear();
        foreach (var word in Speller.Personal.Ignored)
            IgnoredWords.Add(word);
    }

    [RelayCommand]
    private void RemoveIgnoredWord(string? word)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        if (!Speller.Personal.Unignore(word)) return;
        IgnoredWords.Remove(word);
        if (SelectedDocument is not null)
            RequestRender(immediate: true);
    }

    [RelayCommand]
    private void OpenDictionaryFolder()
    {
        // The user's own folder, made if need be: the app's built-in one is not theirs to change.
        if (Speller.Folders.FirstOrDefault() is not { } folder) return;
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) { _log?.Warn($"Could not open {folder}: {ex.Message}"); }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        if (SelectedDocument is not { } doc || _exportService is null) return;

        var name = doc.FilePath is not null
            ? Path.GetFileNameWithoutExtension(doc.FilePath)
            : doc.DisplayName.TrimEnd('*');
        StatusText = Strings.PrintPreparing;

        // The print folder is made and swept on the thread pool: a full or slow disk
        // must not hold the window, and a refusal is reported, not thrown.
        string path;
        try
        {
            path = await Task.Run(() =>
            {
                var file = Path.Combine(PrintFiles.Folder, $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}.pdf");
                Directory.CreateDirectory(PrintFiles.Folder);
                PrintFiles.RemoveOlderThan(PrintFiles.Folder, PrintFiles.Lifetime);
                return file;
            });
        }
        catch (Exception ex)
        {
            _log?.Error("Could not make the print folder", ex);
            await ReportFailureAsync(Strings.PrintFailedTitle, string.Format(Strings.PrintFailed, ex.Message));
            return;
        }

        var result = await _exportService.ExportAsync(
            doc.SourceText, doc.IsMarkdown, doc.BaseDirectory, path, ExportFormat.Pdf, ExportTheme.Asciidoctor, StylePath,
            new PdfExportOptions(PdfTitles.From(doc.RenderedDocument?.Title, PdfTitleRule), AccessiblePdf),
            CancellationToken.None, ProjectFolderPath);

        if (!result.IsSuccess)
        {
            _log?.Error($"Print export failed: {result.ErrorMessage}");
            await ReportExportFailureAsync(result.ErrorMessage ?? string.Format(Strings.ExportFailed, "PDF"));
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            StatusText = string.Format(Strings.StatusExportedTo, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            _log?.Error("Could not open the PDF to print", ex);
            await ReportFailureAsync(Strings.PrintFailedTitle, string.Format(Strings.PrintFailed, ex.Message));
        }
    }

    /// <summary>Opens the user manual in Read, or brings its tab to the front.</summary>
    [RelayCommand]
    private Task ShowUserManualAsync() => OpenShippedAsync(UserManual.FilePath, UserManual.Write, EditorMode.Read);

    /// <summary>Opens the AsciiDoc syntax examples in Split, the source beside its page.</summary>
    [RelayCommand]
    private Task ShowAsciiDocExamplesAsync() => OpenShippedAsync(SyntaxExamples.FilePath(false), () => SyntaxExamples.Write(false), EditorMode.Split);

    /// <summary>Opens the Markdown syntax examples in Split.</summary>
    [RelayCommand]
    private Task ShowMarkdownExamplesAsync() => OpenShippedAsync(SyntaxExamples.FilePath(true), () => SyntaxExamples.Write(true), EditorMode.Split);

    /// <summary>Writes one of the app's own documents afresh, unless its tab is open, then opens it.</summary>
    private async Task OpenShippedAsync(string path, Action write, EditorMode mode)
    {
        if (!Documents.Any(d => FilePaths.Same(d.FilePath, path)))
        {
            try
            {
                write();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusText = string.Format(Strings.StatusCouldNotOpen, Path.GetFileName(path));
                return;
            }
        }
        await OpenFileByPathAsync(path, mode);
    }

    public event Action? RecentFilesChanged;
    public event Action<int>? NavigateToLineRequested;
    public event Action<int, int>? NavigateToLineColumnRequested;
    public event Action? PreferencesRequested;
    public event Action? FindInFilesRequested;
    public event Action? QuickOpenRequested;
    public event Action? GoToLineRequested;

    /// <summary>Raised after a new (empty) document is created and selected, so
    /// the view can give it focus for immediate typing.</summary>
    public event Action? NewDocumentCreated;

    /// <summary>
    /// Awaitable handle to the most recent render operation.
    /// Completes when the render (or its cancellation) finishes.
    /// </summary>
    public Task PendingRenderTask { get; private set; } = Task.CompletedTask;

    public MainWindowViewModel(
        IFileService fileService,
        IDialogService dialogService,
        IRenderService renderService,
        IExportService? exportService = null,
        IRecoveryStore? recoveryStore = null,
        ISessionStore? sessionStore = null,
        IAppLog? log = null,
        int debounceMs = 300,
        IWebsiteExportService? websiteExportService = null,
        IDocumentImportService? importService = null)
    {
        _fileService = fileService;
        _dialogService = dialogService;
        _renderService = renderService;
        _exportService = exportService;
        _websiteExportService = websiteExportService;
        _importService = importService;
        _recoveryStore = recoveryStore;
        _sessionStore = sessionStore;
        _log = log;
        _debounceMs = debounceMs;
        CommandPalette = new CommandPaletteViewModel(BuildCommandRegistry());
        Documents.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoDocuments));
    }

    public void LoadRecentFiles(IEnumerable<string> paths)
    {
        RecentFiles.Clear();
        foreach (var path in paths)
            RecentFiles.Add(path);
    }

    /// <summary>Record an error (with full stack) to the app log — used by views
    /// to report a caught failure rather than letting it crash the app.</summary>
    public void LogError(string message, Exception ex) => _log?.Error(message, ex);

    // --- Autosave ---

    public void StartAutosave()
    {
        if (_recoveryStore is null) return;
        // The timer fires on the thread pool; documents belong to the UI thread.
        var ui = SynchronizationContext.Current;
        _autosaveTimer = new System.Threading.Timer(
            _ =>
            {
                if (ui is null) RunAutosaveInBackground();
                else ui.Post(_ => { if (_autosaveTimer is not null) RunAutosaveInBackground(); }, null);
            }, null,
            TimeSpan.FromSeconds(AutoSaveIntervalSeconds),
            TimeSpan.FromSeconds(AutoSaveIntervalSeconds));
    }

    public void StopAutosave()
    {
        _autosaveTimer?.Dispose();
        _autosaveTimer = null;
    }

    public void Dispose()
    {
        _disposed = true;
        StopAutosave();
        _projectWatcher?.Dispose();
        _projectWatcher = null;
        lock (_refreshLock)
        {
            _watchDebounce?.Dispose();
            _watchDebounce = null;
        }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Snapshots every dirty document, then writes the ones autosave keeps on disk.
    /// The snapshots are on disk when this returns (a closing app cannot wait); the
    /// file writes run on the thread pool, so a slow disk never freezes the window.
    /// </summary>
    /// <param name="writeToDisk">false when the app is closing: the crash snapshots
    /// still go out, but a write must not outlive the window.</param>
    public void RunAutosave(bool writeToDisk = true) => RunAutosave(writeToDisk, Timeout.InfiniteTimeSpan);

    /// <param name="wait">How long an earlier pass may hold the snapshots back: a crash
    /// cannot wait for a stuck drive, and then saves nothing rather than hang.</param>
    private void RunAutosave(bool writeToDisk, TimeSpan wait)
    {
        if (_recoveryStore is null) return;

        // Let a pass already running finish, then take the same gate: an older capture
        // must not land after a newer one.
        try { _autosaveWrite.Wait(wait); }
        catch { /* logged by the pass */ }

        var snapshots = CaptureDirtySnapshots();
        if (snapshots.Count > 0 && _autosaveGate.Wait(wait))
        {
            try
            {
                _recoveryStore.SaveSnapshots(snapshots);
            }
            catch (Exception ex)
            {
                _log?.Error("Autosave failed", ex);
            }
            finally
            {
                _autosaveGate.Release();
            }
        }

        if (writeToDisk) _ = WriteAutosavedFilesAsync();
    }

    internal void RunAutosaveInBackground()
    {
        if (_recoveryStore is null) return;

        var snapshots = CaptureDirtySnapshots();
        if (snapshots.Count > 0)
        {
            // Serialise background snapshots: a slow disk must not let an older capture land last.
            _autosaveWrite = _autosaveWrite
                .ContinueWith(_ => SaveSnapshotsAsync(snapshots), TaskScheduler.Default)
                .Unwrap();
        }

        _ = WriteAutosavedFilesAsync();
    }

    public async Task RunAutosaveAsync(bool writeToDisk = true)
    {
        if (_recoveryStore is null) return;

        var snapshots = CaptureDirtySnapshots();
        if (snapshots.Count > 0) await SaveSnapshotsAsync(snapshots);
        if (writeToDisk) await WriteAutosavedFilesAsync();
    }

    private async Task WriteAutosavedFilesAsync()
    {
        if (!AutoSave) return;

        var toWrite = new List<(DocumentViewModel Doc, string Path)>();
        foreach (var doc in Documents.ToList())
        {
            if (!doc.IsDirty || doc.IsShipped || doc.FilePath is not { } path) continue;
            toWrite.Add((doc, path));
        }

        foreach (var (doc, path) in toWrite)
            await WriteForAutosaveAsync(doc, path);
    }

    private async Task SaveSnapshotsAsync(IReadOnlyList<RecoverySnapshot> snapshots)
    {
        await _autosaveGate.WaitAsync();
        try
        {
            _recoveryStore?.SaveSnapshots(snapshots);
        }
        catch (Exception ex)
        {
            _log?.Error("Autosave failed", ex);
        }
        finally
        {
            _autosaveGate.Release();
        }
    }

    public Task PendingAutosave => _autosaveWrite;

    private List<RecoverySnapshot> CaptureDirtySnapshots()
    {
        var snapshots = new List<RecoverySnapshot>();
        foreach (var doc in Documents.ToList())
        {
            if (!doc.IsDirty) continue;
            try
            {
                _ownSnapshots.Add(doc.DocumentId);
                snapshots.Add(new RecoverySnapshot(
                    doc.DocumentId, doc.RecoveryText, doc.FilePath, doc.DisplayName, doc.LastKnownWriteTime));
            }
            catch (Exception ex)
            {
                _log?.Error($"Could not capture a recovery snapshot for {doc.DisplayName}", ex);
            }
        }
        return snapshots;
    }

    /// <summary>Writes one document off the UI thread, taking its turn behind any save of
    /// the same file: the file never ends up with the older text.</summary>
    private async Task WriteForAutosaveAsync(DocumentViewModel doc, string path)
    {
        await doc.WriteTurn.WaitAsync();
        try
        {
            await WriteFileAsync(doc, path);
        }
        finally
        {
            doc.WriteTurn.Release();
        }
    }

    /// <summary>Writes the file with the text the document holds now, so a save that went
    /// first is kept. Typing during the write leaves it unsaved, as does a failure.</summary>
    private async Task WriteFileAsync(DocumentViewModel doc, string path)
    {
        // Closed without saving, saved or saved elsewhere while the pass waited: nothing to write.
        if (!doc.IsDirty || !Documents.Contains(doc) || !FilePaths.Same(doc.FilePath, path)) return;
        var text = doc.SourceText;
        try
        {
            // Do not overwrite a file another program changed since the edit began.
            if (doc.LastKnownWriteTime is { } known && File.Exists(path) && TextFile.WriteTime(path) != known)
            {
                _log?.Warn($"Autosave skipped {doc.DisplayName}: the file changed on disk");
                return;
            }

            var written = WithDocumentLineEnds(doc, text);
            var encoding = TextFile.EncodingFor(written, doc.FileEncoding);
            await Task.Run(() => _fileService.SaveFileAsync(path, written, encoding));
            MarkWritten(doc, text, encoding);
            StatusText = string.Format(Strings.StatusAutoSaved, doc.DisplayName);
        }
        catch (Exception ex)
        {
            _log?.Error($"Autosave to disk failed for {doc.DisplayName}", ex);
        }
    }

    /// <summary>
    /// Emergency save for all dirty documents. Called on unhandled exceptions.
    /// </summary>
    public void EmergencyRecoverySave()
    {
        try { RunAutosave(writeToDisk: false, TimeSpan.FromSeconds(1)); }
        catch { /* Best effort - cannot log if we're already crashing */ }
    }

    // --- Recovery ---

    public async Task<bool> CheckAndRecoverAsync()
    {
        if (_recoveryStore is null) return false;

        var entries = await Task.Run(() => _recoveryStore.GetRecoveryEntries());
        if (entries.Count == 0) return false;

        _log?.Info($"Found {entries.Count} recoverable document(s)");
        foreach (var entry in entries)
            _ownSnapshots.Add(entry.DocumentId);

        var shouldRecover = await _dialogService.ShowRecoveryDialogAsync(entries.Count);
        if (!shouldRecover)
        {
            _recoveryStore.ClearAll();
            _log?.Info("User discarded recovery data");
            return false;
        }

        var recovered = 0;
        foreach (var entry in entries)
        {
            var sourceText = _recoveryStore.LoadSnapshot(entry.DocumentId);
            if (sourceText is null) continue;

            var doc = new DocumentViewModel
            {
                DocumentId = entry.DocumentId,
                IsRecovered = true,
            };
            doc.BeginLoad();
            doc.FilePath = entry.OriginalFilePath;
            doc.DisplayName = entry.DisplayName;
            doc.SourceText = sourceText;
            doc.EndLoad();
            doc.MarkUnsaved(); // Recovered docs are dirty

            // The write time the edits were based on, so the first save flags
            // changes made to the file while the app was down. Older manifests
            // lack it: fall back to the file's current time.
            doc.LastKnownWriteTime = entry.FileWriteTime;
            if (doc.LastKnownWriteTime is null && entry.OriginalFilePath is not null)
            {
                try { doc.LastKnownWriteTime = TextFile.WriteTime(entry.OriginalFilePath); }
                catch { /* file may be gone — conflict check will be skipped */ }
            }
            // Save back in the file's own encoding (BOM, UTF-16, 1252), not plain UTF-8.
            if (entry.OriginalFilePath is not null)
            {
                try
                {
                    var original = TextFile.Read(entry.OriginalFilePath);
                    doc.FileEncoding = original.Encoding;
                    doc.FileNewLine = TextFile.NewLineOf(original.Text);
                }
                catch { /* gone or unreadable: UTF-8 */ }
            }

            Documents.Add(doc);
            recovered++;
        }

        if (recovered == 0)
            return false;

        SelectedDocument = Documents[0];

        // Do NOT ClearAll here — recovery data stays on disk as a safety net
        // until each document is explicitly saved (RemoveRecoverySnapshot) or
        // the app shuts down cleanly (CleanupRecoveryOnShutdown).
        _log?.Info(string.Format(Strings.StatusRecovered, recovered));
        StatusText = string.Format(Strings.StatusRecovered, recovered);
        return true;
    }

    // --- Session ---

    public async Task RestoreSessionAsync()
    {
        if (_sessionStore is null) return;

        var session = _sessionStore.Load();
        if (session is null) return;

        // Read all session files off the UI thread
        var loaded = await Task.Run(() =>
        {
            var results = new List<(SessionDocument Session, FileText Content, DateTime WriteTime)>();
            foreach (var sessionDoc in session.OpenDocuments)
            {
                if (sessionDoc.FilePath is null) continue;
                try
                {
                    var content = TextFile.Read(sessionDoc.FilePath);
                    var writeTime = TextFile.WriteTime(sessionDoc.FilePath);
                    results.Add((sessionDoc, content, writeTime));
                }
                catch (Exception ex)
                {
                    _log?.Warn($"Could not restore {sessionDoc.DisplayName}: {ex.Message}");
                }
            }
            return results;
        });

        var recovered = Documents.Count > 0; // recovered documents (opened first) keep the focus
        foreach (var (sessionDoc, content, writeTime) in loaded)
        {
            // Skip if already open (e.g. from recovery)
            if (Documents.Any(d => FilePaths.Same(d.FilePath, sessionDoc.FilePath)))
                continue;

            var doc = new DocumentViewModel { DocumentId = sessionDoc.DocumentId };
            doc.BeginLoad();
            doc.FilePath = sessionDoc.FilePath;
            doc.DisplayName = sessionDoc.DisplayName;
            doc.SourceText = content.Text;
            doc.EndLoad();
            doc.MarkClean();
            doc.LastKnownWriteTime = writeTime;
            doc.FileEncoding = content.Encoding;
            doc.FileNewLine = TextFile.NewLineOf(content.Text);
            doc.TopLine = sessionDoc.TopLine;
            if (Enum.IsDefined(sessionDoc.EditorMode)) doc.EditorMode = sessionDoc.EditorMode;
            if (sessionDoc.PageScroll is > 0 and <= 1) doc.PageScroll = sessionDoc.PageScroll;

            Documents.Add(doc);
        }

        // By path: a file that failed to load shifts the indexes. Set even when
        // a tab is already selected, as the tab strip selects the first one added.
        if (!recovered && Documents.Count > 0)
        {
            var front = session.SelectedIndex >= 0 && session.SelectedIndex < session.OpenDocuments.Count
                ? session.OpenDocuments[session.SelectedIndex].FilePath
                : null;
            SelectedDocument = Documents.FirstOrDefault(
                d => FilePaths.Same(d.FilePath, front)) ?? Documents[0];
        }

        if (Documents.Count > 0)
        {
            _log?.Info($"Restored session with {Documents.Count} document(s)");
            StatusText = string.Format(Strings.StatusSessionRestored, Documents.Count);
        }
    }

    /// <summary>Saves the open tabs for the next start; not while startup is still opening them,
    /// when the tabs shown are not yet the session.</summary>
    public void SaveSession()
    {
        if (_sessionStore is null || OpeningDocuments) return;

        var state = new SessionState();

        foreach (var doc in Documents)
        {
            // Only persist file-backed tabs in session
            if (doc.FilePath is null) continue;

            if (doc == SelectedDocument)
                state.SelectedIndex = state.OpenDocuments.Count;
            state.OpenDocuments.Add(new SessionDocument
            {
                DocumentId = doc.DocumentId,
                FilePath = doc.FilePath,
                DisplayName = doc.DisplayName,
                TopLine = doc.TopLine,
                EditorMode = doc.EditorMode,
                PageScroll = doc.PageScroll,
            });
        }

        _sessionStore.Save(state);
        _log?.Info("Session saved");
    }

    // --- Clean shutdown ---

    public void CleanupRecoveryOnShutdown()
    {
        // Every dirty document was saved or deliberately discarded in
        // HandleAppClosingAsync, so none of this instance's entries is still needed.
        foreach (var doc in Documents)
            DeleteAssets(doc.AssetDirectory);
        if (_recoveryStore is null) return;
        foreach (var id in _ownSnapshots)
        {
            // One locked file must not keep the rest for a false "recover" offer next launch.
            try { _recoveryStore.RemoveSnapshot(id); }
            catch (Exception ex) { _log?.Error($"Could not remove recovery entry {id}", ex); }
        }
    }

    // --- Document commands ---

    [RelayCommand]
    private void NewDocument()
    {
        var doc = DocumentViewModel.CreateNew();
        Documents.Add(doc);
        SelectedDocument = doc;
        StatusText = Strings.StatusNewDocument;
        NewDocumentCreated?.Invoke();
    }

    [RelayCommand]
    private async Task OpenDocumentAsync()
    {
        var result = await _fileService.OpenFileAsync();
        if (result is null)
            return;
        if (ImportFormatExtensions.OpensConverted(result.Value.Path))
        {
            await ImportFileAsync(ImportFormatExtensions.Of(result.Value.Path)!.Value, result.Value.Path);
            return;
        }

        if (result.Value.Content is not { } content)
        {
            StatusText = string.Format(Strings.StatusCouldNotOpen, Path.GetFileName(result.Value.Path));
            return;
        }

        OpenDocumentFromPath(result.Value.Path, content);
    }

    [RelayCommand]
    private async Task OpenRecentFileAsync(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;

        var existing = Documents.FirstOrDefault(
            d => FilePaths.Same(d.FilePath, path));
        if (existing is not null)
        {
            SelectedDocument = existing;
            StatusText = string.Format(Strings.StatusSwitchedTo, existing.DisplayName);
            return;
        }

        var content = await _fileService.ReadFileAsync(path);
        if (content is null)
        {
            // Only a vanished file leaves the list; a locked one stays.
            if (File.Exists(path))
            {
                StatusText = string.Format(Strings.StatusCouldNotOpen, Path.GetFileName(path));
                await _dialogService.ShowErrorAsync(Strings.CouldNotOpenTitle, string.Format(Strings.RecentFileUnreadable, path));
                return;
            }
            RecentFiles.Remove(path);
            RecentFilesChanged?.Invoke();
            StatusText = string.Format(Strings.StatusFileNotFound, Path.GetFileName(path));
            await _dialogService.ShowErrorAsync(Strings.FileNotFoundTitle, string.Format(Strings.RecentFileMissing, path));
            return;
        }

        OpenDocumentFromPath(path, content);
    }

    /// <summary>
    /// Opens a file by path (e.g. from drag-and-drop). Does not modify
    /// the recent files list on failure — unlike OpenRecentFileAsync.
    /// </summary>
    /// <param name="view">The view a newly opened document starts in; a document already open keeps its own.</param>
    /// <returns>True when the file's tab is in front; false when the file could not be opened.</returns>
    public async Task<bool> OpenFileByPathAsync(string path, EditorMode? view = null)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        var existing = Documents.FirstOrDefault(
            d => FilePaths.Same(d.FilePath, path));
        if (existing is not null)
        {
            SelectedDocument = existing;
            StatusText = string.Format(Strings.StatusSwitchedTo, existing.DisplayName);
            return true;
        }
        if (ImportFormatExtensions.OpensConverted(path))
            return await ImportFileAsync(ImportFormatExtensions.Of(path)!.Value, path, view); // a new tab each time: it has no file of its own yet

        var content = await _fileService.ReadFileAsync(path);
        if (content is null)
        {
            StatusText = string.Format(Strings.StatusCouldNotOpen, Path.GetFileName(path));
            return false;
        }

        OpenDocumentFromPath(path, content, view);
        return true;
    }

    public async Task OpenAtLineAsync(string path, int line, int column = 1)
    {
        if (!await OpenFileByPathAsync(path))
            return; // not opened: the tab in front is another file, and the line is not its line
        NavigateToLineColumnRequested?.Invoke(Math.Max(0, line), Math.Max(1, column));
    }

    private void OpenDocumentFromPath(string path, FileText content, EditorMode? view = null)
    {
        var existing = Documents.FirstOrDefault(
            d => FilePaths.Same(d.FilePath, path));
        if (existing is not null)
        {
            SelectedDocument = existing;
            StatusText = string.Format(Strings.StatusSwitchedTo, existing.DisplayName);
            return;
        }

        var doc = new DocumentViewModel();
        doc.BeginLoad();
        doc.FilePath = path;
        doc.DisplayName = Path.GetFileName(path);
        doc.SourceText = content.Text;
        doc.EndLoad();
        doc.MarkClean();
        doc.FileEncoding = content.Encoding;
        doc.FileNewLine = TextFile.NewLineOf(content.Text);
        if (view is { } v) doc.EditorMode = v;

        try { doc.LastKnownWriteTime = TextFile.WriteTime(path); }
        catch { /* non-critical */ }

        Documents.Add(doc);
        SelectedDocument = doc;
        AddRecentFile(path);
        StatusText = string.Format(Strings.StatusOpened, doc.DisplayName);
    }

    // --- Import ---

    /// <summary>
    /// Import: convert a file in another format into a new, unsaved AsciiDoc
    /// tab named after it. Extracted images wait in a private folder that the
    /// preview resolves against; the first save copies them beside the file.
    /// </summary>
    [RelayCommand]
    private async Task ImportAsync(ImportFormat format)
    {
        if (format != ImportFormat.PlainText && _importService is null)
            return;

        var sourcePath = await PickedAsync(_fileService.PickOpenFilePathAsync(
            string.Format(Strings.ImportDialogTitle, format.DisplayName()), format.DisplayName(), format.Patterns()));
        if (sourcePath is not null)
            await ImportFileAsync(format, sourcePath);
    }

    /// <returns>True when the converted document's tab is in front.</returns>
    private async Task<bool> ImportFileAsync(ImportFormat format, string sourcePath, EditorMode? view = null)
    {
        if (format != ImportFormat.PlainText && _importService is null)
            return false;

        var name = Path.GetFileNameWithoutExtension(sourcePath);
        StatusText = string.Format(Strings.StatusImporting, Path.GetFileName(sourcePath));

        if (format == ImportFormat.PlainText)
        {
            var text = await _fileService.ReadFileAsync(sourcePath);
            if (text is null)
            {
                await ReportFailureAsync(Strings.ImportFailedTitle, string.Format(Strings.ImportCouldNotRead, Path.GetFileName(sourcePath)));
                return false;
            }
            OpenImported(name, PlainTextImport.ToAsciiDoc(text.Text, name), assetDirectory: null, view);
            StatusText = string.Format(Strings.StatusImported, Path.GetFileName(sourcePath));
            return true;
        }

        var workDir = Path.Combine(PrintFiles.TempFolder, "imports", Guid.NewGuid().ToString("N"));
        var adocPath = Path.Combine(workDir, name + ".adoc");
        string source;
        ImportOutcome outcome;
        try
        {
            Directory.CreateDirectory(workDir);
            outcome = await _importService!.ImportAsync(format, sourcePath, adocPath, CancellationToken.None);
            source = outcome.IsSuccess ? (await TextFile.ReadAsync(adocPath)).Text : "";
            if (outcome.IsSuccess)
                File.Delete(adocPath);
        }
        catch (Exception ex)
        {
            outcome = ImportOutcome.Failure(string.Format(Strings.ImportCouldNotReadConverted, ex.Message), ex);
            source = "";
        }
        if (!outcome.IsSuccess)
        {
            DeleteAssets(workDir);
            _log?.Error($"Import of {sourcePath} failed: {outcome.ErrorMessage}", outcome.Exception);
            await ReportFailureAsync(Strings.ImportFailedTitle, ImportSummary.Describe(outcome));
            return false;
        }

        // Other formats carry plenty AsciiDoc can't model; log what was approximated
        // or lost so the summary line can stay short.
        foreach (var issue in outcome.Issues)
            _log?.Warn($"{format.DisplayName()} import: {issue}");

        var hasAssets = Directory.EnumerateFileSystemEntries(workDir).Any();
        if (!hasAssets)
            DeleteAssets(workDir);
        OpenImported(name, source, hasAssets ? workDir : null, view);
        StatusText = ImportSummary.Describe(outcome);
        return true;
    }

    private void OpenImported(string name, string source, string? assetDirectory, EditorMode? view)
    {
        var doc = new DocumentViewModel { DisplayName = name + ".adoc", AssetDirectory = assetDirectory };
        if (view is { } v) doc.EditorMode = v;
        doc.SourceText = source; // dirty: closing asks whether to save it
        Documents.Add(doc);
        SelectedDocument = doc;
    }

    /// <summary>
    /// First save of an import: copy its images beside the saved file, keeping
    /// their relative paths, then drop the private folder. An existing file of
    /// the same name is kept, never overwritten.
    /// </summary>
    /// <returns>The image files left as they were because one already existed.</returns>
    private List<string> MoveImportedAssets(DocumentViewModel doc, string targetDir)
    {
        var kept = new List<string>();
        if (doc.AssetDirectory is not { } assets)
            return kept;
        foreach (var file in Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(targetDir, Path.GetRelativePath(assets, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target))
            {
                kept.Add(Path.GetRelativePath(targetDir, target));
                _log?.Warn($"Import image not copied, {target} already exists");
                continue;
            }
            File.Copy(file, target);
        }
        doc.AssetDirectory = null;
        DeleteAssets(assets);
        if (SelectedDocument == doc)
            RequestRender(immediate: true); // the preview's images pointed into the deleted folder
        return kept;
    }

    private void DeleteAssets(string? directory)
    {
        if (directory is null)
            return;
        try { Directory.Delete(directory, recursive: true); }
        catch (Exception ex) { _log?.Warn($"Could not delete {directory}: {ex.Message}"); }
    }

    // --- Project workspace commands ---

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        var folder = await PickedAsync(_fileService.PickFolderAsync());
        if (folder is null)
            return;
        LoadProjectFolder(folder);
    }

    /// <summary>Open <paramref name="folder"/> as the project workspace —
    /// also the session-restore entry point, so it must not throw.</summary>
    public void LoadProjectFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            StatusText = string.Format(Strings.StatusFolderNotFound, folder);
            ProjectFolderPath = null;
            return;
        }

        ProjectFolderPath = folder;
        RefreshProjectTree();
        ShowOutlinePane = true;
        SidebarFilesActive = true;
        StatusText = string.Format(Strings.StatusFolderOpened, Path.GetFileName(folder));
        _log?.Info($"Project folder opened: {folder}");
    }

    [RelayCommand]
    private void CloseFolder()
    {
        ProjectFolderPath = null;
        ProjectRoots.Clear();
        StatusText = Strings.StatusFolderClosed;
    }

    [RelayCommand]
    private void RefreshProject() => RefreshProjectTree();

    /// <summary>The Files tree's name filter; empty shows everything.</summary>
    [ObservableProperty]
    private string _projectFilter = string.Empty;

    partial void OnProjectFilterChanged(string value) => ApplyProjectFilter();

    // Folders the user expanded, kept across refreshes and runs. Setting these while
    // the filter opens a match is not a choice, so it doesn't record.
    private readonly HashSet<string> _expandedFolders = new(StringComparer.OrdinalIgnoreCase);
    private bool _adjustingProjectNodes;

    /// <summary>The folders left expanded, for the next run.</summary>
    public IReadOnlyCollection<string> ExpandedProjectFolders => _expandedFolders;

    /// <summary>Brings back the folders expanded in a previous run, before the folder opens.</summary>
    public void RestoreExpandedFolders(IEnumerable<string>? paths)
    {
        if (paths is null) return;
        foreach (var path in paths)
            _expandedFolders.Add(path);
    }

    /// <summary>Applies the remembered expansions and starts following each folder's.</summary>
    private void PrepareProjectNode(ProjectNode node)
    {
        if (node.IsDirectory)
        {
            node.IsExpanded = _expandedFolders.Contains(node.FullPath);
            node.PropertyChanged += OnProjectNodeChanged;
        }
        foreach (var child in node.Children)
            PrepareProjectNode(child);
    }

    private void OnProjectNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_adjustingProjectNodes || e.PropertyName != nameof(ProjectNode.IsExpanded)) return;
        if (sender is not ProjectNode { IsDirectory: true } node) return;
        if (node.IsExpanded) _expandedFolders.Add(node.FullPath);
        else _expandedFolders.Remove(node.FullPath);
    }

    /// <summary>Hides the nodes whose names, and whose folders, don't match the filter.</summary>
    private void ApplyProjectFilter()
    {
        if (ProjectRoots.Count == 0) return;
        var filter = (ProjectFilter ?? "").Trim();
        _adjustingProjectNodes = true;
        try
        {
            foreach (var root in ProjectRoots)
                ApplyFilterTo(root, filter);
        }
        finally
        {
            _adjustingProjectNodes = false;
        }
    }

    /// <summary>Returns whether the node stays visible; a folder showing a match opens for it.</summary>
    private static bool ApplyFilterTo(ProjectNode node, string filter)
    {
        var descendant = false;
        foreach (var child in node.Children)
            descendant |= ApplyFilterTo(child, filter);

        var self = filter.Length == 0 || node.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);
        node.IsVisible = filter.Length == 0 || self || descendant;
        if (filter.Length > 0 && descendant)
            node.IsExpanded = true;
        return node.IsVisible;
    }

    // Bounds the tree so a folder accidentally opened at a drive root can't
    // hang the app; the status bar says when the cap was hit.
    private const int MaxProjectFiles = 5000;

    private void RefreshProjectTree() => ApplyProjectTree(BuildProjectTree(ProjectFolderPath));

    private async Task RefreshProjectTreeAsync()
    {
        if (_refreshingTree)
        {
            _treeStale = true; // the build in flight is followed by one that sees the newest state
            return;
        }
        _refreshingTree = true;
        var folder = ProjectFolderPath; // read here, on the UI thread: the build reads no property
        try
        {
            var tree = await Task.Run(() => BuildProjectTree(folder));
            // A save swaps a temp file in: the same files keep the same rows, so the open file's
            // highlight, the keyboard focus and the status bar stay as they are.
            if (string.Equals(folder, ProjectFolderPath, StringComparison.Ordinal) && !tree.SameFiles(_shownTree))
                ApplyProjectTree(tree);
        }
        finally
        {
            _refreshingTree = false;
        }
        if (_treeStale && SidebarFilesActive)
        {
            _treeStale = false;
            _ = RefreshProjectTreeAsync();
        }
    }

    /// <summary>The open folder's documents as a tree. Reads the disk: run it off the UI thread.</summary>
    private ProjectTree BuildProjectTree(string? folder)
    {
        if (folder is not { } root) return new ProjectTree(null, [], [], false, null);
        try
        {
            var docs = EnumerateProjectDocuments(root);
            var capped = docs.Count > MaxProjectFiles;
            if (capped) docs.RemoveAt(docs.Count - 1);
            return new ProjectTree(root, docs, ProjectTreeBuilder.Build(root, docs), capped, null);
        }
        catch (Exception ex)
        {
            _log?.Error("Project tree refresh failed", ex);
            return new ProjectTree(root, [], [], false, string.Format(Strings.StatusCouldNotReadFolder, ex.Message));
        }
    }

    /// <summary>Puts a built tree up: the nodes belong to the UI thread from here on.</summary>
    private void ApplyProjectTree(ProjectTree tree)
    {
        _shownTree = tree;
        ProjectRoots.Clear();
        foreach (var node in tree.Roots)
        {
            PrepareProjectNode(node);
            ProjectRoots.Add(node);
        }
        ApplyProjectFilter();

        if (tree.Error is { } error)
            StatusText = error;
        else if (tree.Capped)
            StatusText = string.Format(Strings.StatusFolderLarge, MaxProjectFiles);
    }

    private sealed record ProjectTree(
        string? Folder, IReadOnlyList<string> Documents, IReadOnlyList<ProjectNode> Roots, bool Capped, string? Error)
    {
        public bool SameFiles(ProjectTree? shown) =>
            shown is { Error: null } && Error is null && Folder == shown.Folder && Documents.SequenceEqual(shown.Documents);
    }

    private ProjectTree? _shownTree;

    /// <summary>The project's documents as relative paths (capped at
    /// <see cref="MaxProjectFiles"/> + 1 so callers can detect the cap), as
    /// <see cref="FolderSearch.Documents"/> walks them.</summary>
    private static List<string> EnumerateProjectDocuments(string root) =>
        FolderSearch.Documents(root)
            .Select(path => Path.GetRelativePath(root, path))
            // The same first ones on every walk, whatever order the disk lists them in.
            // ponytail: every document is listed before the cap; past ~100k documents opening the folder takes a moment. Upgrade: walk each folder sorted and stop at the cap.
            .Order(StringComparer.Ordinal)
            .Take(MaxProjectFiles + 1)
            .ToList();

    /// <summary>Export the whole project as a static HTML site.</summary>
    [RelayCommand]
    private async Task ExportWebsiteAsync()
    {
        if (ProjectFolderPath is null || _websiteExportService is null)
            return;

        List<string> docs;
        try
        {
            docs = EnumerateProjectDocuments(ProjectFolderPath);
        }
        catch (Exception ex)
        {
            StatusText = string.Format(Strings.StatusCouldNotReadFolder, ex.Message);
            return;
        }

        if (docs.Count == 0)
        {
            StatusText = Strings.StatusFolderHasNoDocuments;
            return;
        }

        var output = await PickedAsync(_fileService.PickFolderAsync());
        if (output is null)
            return;

        StatusText = Strings.StatusExportingWebsite;

        var result = await _websiteExportService.ExportAsync(
            ProjectFolderPath, docs, output, CancellationToken.None);

        if (result.IsSuccess)
        {
            StatusText = string.Format(Strings.StatusWebsiteExported, docs.Count, output);
        }
        else
        {
            _log?.Error($"Website export failed: {result.ErrorMessage}");
            await ReportExportFailureAsync(result.ErrorMessage ?? Strings.WebsiteExportFailed);
        }
    }

    [RelayCommand]
    private async Task SaveDocumentAsync()
    {
        if (SelectedDocument is not { } doc || doc.IsShipped)
            return; // the app's own documents are never saved: changes to them are play, Save As keeps a copy

        await SaveWithStatusAsync(async () =>
        {
            // Check for external file modification
            if (doc.FilePath is not null && await CheckFileConflictAsync(doc))
                return; // Conflict handled or save cancelled

            if (await WriteDocumentAsync(doc, saveAs: false))
                SaySaveResult(string.Format(Strings.StatusSaved, doc.DisplayName));
        });
    }

    /// <summary>Runs a save that may wait for an autosave. The status bar says "Saving…" for as
    /// long as it runs, over any other news, and shows what the save left behind after it.</summary>
    private async Task SaveWithStatusAsync(Func<Task> save)
    {
        _saves++;
        OnPropertyChanged(nameof(StatusLine));
        try
        {
            await save();
        }
        finally
        {
            _saves--;
            if (_saves == 0 && _saveResult is { } result)
            {
                _saveResult = null;
                SetStatus(result); // the save has the last word
            }
            OnPropertyChanged(nameof(StatusLine));
        }
    }

    [RelayCommand]
    private Task SaveDocumentAsAsync()
        => SelectedDocument is { } doc ? SaveAsAsync(doc) : Task.CompletedTask;

    private async Task SaveAsAsync(DocumentViewModel doc)
    {
        if (await WriteDocumentAsync(doc, saveAs: true))
            SaySaveResult(string.Format(Strings.StatusSaved, doc.DisplayName));
    }

    [RelayCommand]
    private async Task SaveAllAsync()
    {
        var conflict = false; // its answer's status (reloaded, still unsaved) stays
        var stopped = false;  // a failure or a cancelled Save As ended the run
        await SaveWithStatusAsync(async () =>
        {
            foreach (var doc in Documents.Where(d => d.IsDirty).ToList())
            {
                if (doc.FilePath is not null)
                {
                    if (await CheckFileConflictAsync(doc))
                    {
                        conflict = true;
                        continue; // Conflict handled (reload/saveas/cancel) — skip to next
                    }

                    if (!await WriteDocumentAsync(doc, saveAs: false))
                    {
                        stopped = true; // Failure reported — stop Save All
                        return;
                    }
                }
                else
                {
                    var prev = SelectedDocument;
                    SelectedDocument = doc;

                    if (!await WriteDocumentAsync(doc, saveAs: true))
                    {
                        SelectedDocument = prev;
                        stopped = true; // User cancelled or failure reported — stop Save All
                        return;
                    }
                }
            }
        });

        if (!stopped && !conflict) SaySaveResult(Strings.StatusAllSaved);
    }

    /// <summary>
    /// Set by the preview: puts an open in-place edit's text into its document,
    /// so saving and closing see it.
    /// </summary>
    public Action? FlushPendingEdits { get; set; }

    /// <summary>Set by the preview: drops an open in-place edit's changes.</summary>
    public Action? CancelPendingEdits { get; set; }

    /// <summary>Set by the preview: puts what was typed in the text open on the page into its document, the text staying open.</summary>
    public Action? WritePageTyping { get; set; }

    private bool _writingPageTyping;

    /// <summary>An in-place edit is open in the preview.</summary>
    [ObservableProperty]
    private bool _inPlaceEditOpen;

    /// <summary>The in-place edit is a box of source, not live text: the toolbar offers Apply and Cancel.</summary>
    [ObservableProperty]
    private bool _sourceBoxOpen;

    /// <summary>The page has the keyboard, no block open: the status bar lists its keys.</summary>
    [ObservableProperty]
    private bool _pageHasKeyboard;

    /// <summary>
    /// The one place documents reach the disk: writes <paramref name="doc"/>
    /// (to a picked path when <paramref name="saveAs"/> or untitled), keeping
    /// its encoding. A failure is reported and leaves the document dirty.
    /// </summary>
    /// <returns>true when written; false when cancelled or failed.</returns>
    private async Task<bool> WriteDocumentAsync(DocumentViewModel doc, bool saveAs)
    {
        FlushPendingEdits?.Invoke();
        // Typing continues during the await: only what was written counts as saved.
        var text = doc.SourceText;
        var written = WithDocumentLineEnds(doc, text);
        var encoding = TextFile.EncodingFor(written, doc.FileEncoding);
        var ownFile = !saveAs && doc.FilePath is not null;
        string? path;
        try
        {
            if (ownFile)
            {
                // An autosave may be writing the same file: take turns with it, then write
                // what the user sees now, as typing may have gone on while waiting.
                await doc.WriteTurn.WaitAsync();
                text = doc.SourceText;
                written = WithDocumentLineEnds(doc, text);
                encoding = TextFile.EncodingFor(written, doc.FileEncoding);
            }

            try
            {
                if (ownFile)
                {
                    path = doc.FilePath!;
                    await _fileService.SaveFileAsync(path, written, encoding);
                }
                else
                {
                    path = await _fileService.SaveFileAsAsync(doc.DisplayName, written, encoding);
                    if (path is null)
                        return false;
                }
            }
            finally
            {
                if (ownFile) doc.WriteTurn.Release();
            }
        }
        catch (Exception ex)
        {
            _log?.Error($"Save failed: {doc.DisplayName}", ex);
            await ReportFailureAsync(Strings.SaveFailedTitle, string.Format(Strings.SaveCouldNotSave, doc.DisplayName, ex.Message));
            return false;
        }

        if (doc.AssetDirectory is not null)
        {
            try
            {
                var kept = MoveImportedAssets(doc, Path.GetDirectoryName(path)!);
                if (kept.Count > 0)
                    await ReportFailureAsync(Strings.ImagesNotReplacedTitle,
                        string.Format(Strings.ImagesNotReplaced, doc.DisplayName, string.Join("\n", kept)));
            }
            catch (Exception ex)
            {
                // The text is saved; the images stay in the private folder for the next save.
                _log?.Error($"Copying imported images beside {path} failed", ex);
                await ReportFailureAsync(Strings.ImagesNotCopiedTitle, string.Format(Strings.ImagesNotCopied, doc.DisplayName, ex.Message));
            }
        }
        if (!string.Equals(path, doc.FilePath, StringComparison.Ordinal))
        {
            doc.FilePath = path;
            doc.DisplayName = Path.GetFileName(path);
            AddRecentFile(path);
        }
        MarkWritten(doc, text, encoding);
        return true;
    }

    private void MarkWritten(DocumentViewModel doc, string text, System.Text.Encoding encoding)
    {
        doc.FileEncoding = encoding;
        doc.IsRecovered = false;
        UpdateLastKnownWriteTime(doc);
        doc.MarkSaved(text); // typed during the write: still unsaved
        if (!doc.IsDirty)
            RemoveRecoverySnapshot(doc);
    }

    private static string WithDocumentLineEnds(DocumentViewModel doc, string text)
        => doc.FileNewLine is { } newLine ? TextFile.WithLineEnds(text, newLine) : text;

    // --- File conflict detection ---

    /// <returns>true if save should be aborted (conflict handled externally).</returns>
    private async Task<bool> CheckFileConflictAsync(DocumentViewModel doc)
    {
        if (doc.FilePath is null || doc.LastKnownWriteTime is null)
            return false;

        // An autosave that just wrote the file still holds its turn and has not yet recorded
        // the file's new time: wait for it, so its own write is not taken for a change by
        // another program. The turn is let go before the dialog, which may take a while.
        await doc.WriteTurn.WaitAsync();
        try
        {
            try
            {
                // Any other time is a change: sync tools, unzip and restores keep older times.
                if (!File.Exists(doc.FilePath) || TextFile.WriteTime(doc.FilePath) == doc.LastKnownWriteTime.Value)
                    return false;
            }
            catch
            {
                return false; // File gone or inaccessible — let save proceed
            }
        }
        finally
        {
            doc.WriteTurn.Release();
        }

        _log?.Warn($"External modification detected: {doc.DisplayName}");

        var result = await _dialogService.ShowFileConflictAsync(doc.DisplayName);
        switch (result)
        {
            case FileConflictResult.Overwrite:
                return false; // Let save proceed

            case FileConflictResult.Reload:
                var content = await _fileService.ReadFileAsync(doc.FilePath);
                if (content is not null)
                {
                    doc.BeginLoad();
                    doc.SourceText = content.Text;
                    doc.EndLoad();
                    doc.MarkClean();
                    doc.FileEncoding = content.Encoding;
                    doc.FileNewLine = TextFile.NewLineOf(content.Text);
                    UpdateLastKnownWriteTime(doc);
                    RemoveRecoverySnapshot(doc);
                    SaySaveResult(string.Format(Strings.StatusReloaded, doc.DisplayName));
                }
                return true;

            case FileConflictResult.SaveAs:
                await SaveAsAsync(doc);
                return true;

            case FileConflictResult.Cancel:
            default:
                return true;
        }
    }

    private static void UpdateLastKnownWriteTime(DocumentViewModel doc)
    {
        if (doc.FilePath is null) return;
        try { doc.LastKnownWriteTime = TextFile.WriteTime(doc.FilePath); }
        catch { /* non-critical */ }
    }

    private void RemoveRecoverySnapshot(DocumentViewModel doc)
    {
        var id = doc.DocumentId;
        // A timer snapshot still queued would land after the removal: remove behind it.
        if (!_autosaveWrite.IsCompleted)
            _autosaveWrite = _autosaveWrite.ContinueWith(_ => Remove(), TaskScheduler.Default);
        else
            Remove();

        void Remove()
        {
            try { _recoveryStore?.RemoveSnapshot(id); }
            catch { /* non-critical */ }
        }
    }

    // --- Export ---

    [RelayCommand]
    private Task ExportAsync(ExportFormat format) => ExportWithAsync(format, StylePath);

    /// <summary>Export once with another style; the default style is unchanged.</summary>
    [RelayCommand]
    private async Task ExportWithStyleAsync(ExportFormat format)
    {
        if (SelectedDocument is null || _exportService is null)
            return;

        var style = await PickStyleAsync();
        if (style is not null)
            await ExportWithAsync(format, style);
    }

    private Task<string?> PickStyleAsync()
        => PickedAsync(_fileService.PickOpenFilePathAsync(Strings.DialogChooseStyle, Strings.FilterPdfTheme, ["*.yml", "*.yaml"]));

    /// <summary>The path the user picked; null when cancelled, or when it is no folder on this computer, which the status line says.</summary>
    private async Task<string?> PickedAsync(Task<string?> picking)
    {
        try
        {
            return await picking;
        }
        catch (IOException)
        {
            StatusText = Strings.StatusNotOnThisComputer;
            return null;
        }
    }

    private async Task ExportWithAsync(ExportFormat format, string? stylePath)
    {
        if (SelectedDocument is null || _exportService is null)
            return;

        // The PDF's Title metadata: the document title per the user's rule,
        // optionally edited (cancelling the box cancels the export).
        string? pdfTitle = null;
        if (format is ExportFormat.Pdf or ExportFormat.PdfLandscape)
        {
            pdfTitle = PdfTitles.From(SelectedDocument.RenderedDocument?.Title, PdfTitleRule);
            if (AskPdfTitle)
            {
                var answer = await _dialogService.AskPdfTitleAsync(pdfTitle ?? "");
                if (answer is null)
                    return;
                // An emptied box means "no override": keep the document title.
                pdfTitle = string.IsNullOrWhiteSpace(answer) ? null : answer.Trim();
            }
        }

        var baseName = SelectedDocument.FilePath is not null
            ? Path.GetFileNameWithoutExtension(SelectedDocument.FilePath)
            : SelectedDocument.DisplayName.TrimEnd('*');

        var ext = format.Extension();
        var outputPath = await PickedAsync(_fileService.PickSavePathAsync(
            $"{baseName}.{ext}", ext, format.FilterName()));
        if (outputPath is null)
            return;

        StatusText = string.Format(Strings.StatusExporting, format.DisplayName());

        var basePath = SelectedDocument.BaseDirectory;

        // Renders straight from the AsciiDoc source via AdocNet's converters —
        // no HTML intermediate and no double-parse against the preview pipeline.
        var result = await _exportService.ExportAsync(
            SelectedDocument.SourceText, SelectedDocument.IsMarkdown, basePath, outputPath, format, ExportTheme.Asciidoctor, stylePath,
            new PdfExportOptions(pdfTitle, AccessiblePdf), CancellationToken.None, ProjectFolderPath);

        if (result.IsSuccess)
        {
            StatusText = ExportedStatus(Path.GetFileName(outputPath), result);
        }
        else
        {
            _log?.Error($"{format.DisplayName()} export failed: {result.ErrorMessage}");
            await ReportExportFailureAsync(result.ErrorMessage ?? string.Format(Strings.ExportFailed, format.DisplayName()));
        }
    }

    /// <summary>
    /// Export failures get a dialog: the status line alone is overwritten by
    /// the next render, so the failure would go unnoticed.
    /// </summary>
    private Task ReportExportFailureAsync(string message) => ReportFailureAsync(Strings.ExportFailedTitle, message);

    private async Task ReportFailureAsync(string title, string message)
    {
        SaySaveResult(message);
        await _dialogService.ShowErrorAsync(title, message);
    }

    // --- Export profiles (single-source publishing) ---

    public ObservableCollection<ExportProfile> ExportProfiles { get; } = [];

    /// <summary>Raised when the profile list changes — the host persists it
    /// and rebuilds the Export menu.</summary>
    public event Action? ExportProfilesChanged;

    public void LoadExportProfiles(IEnumerable<ExportProfile> profiles)
    {
        ExportProfiles.Clear();
        foreach (var p in profiles)
            ExportProfiles.Add(p);
    }

    public void NotifyExportProfilesChanged() => ExportProfilesChanged?.Invoke();

    /// <summary>One-click export through a named profile: resolved output path
    /// when possible, save-dialog fallback for unsaved documents.</summary>
    [RelayCommand]
    private async Task ExportWithProfileAsync(ExportProfile? profile)
    {
        if (profile is null || SelectedDocument is null || _exportService is null)
            return;

        var outputPath = profile.ResolveOutputPath(
            SelectedDocument.FilePath, SelectedDocument.DisplayName.TrimEnd('*'));
        if (outputPath is null)
        {
            var ext = profile.Format.Extension();
            outputPath = await PickedAsync(_fileService.PickSavePathAsync(
                $"document.{ext}", ext, profile.Format.FilterName()));
            if (outputPath is null)
                return;
        }

        StatusText = string.Format(Strings.StatusExporting, profile.Name);

        var basePath = SelectedDocument.BaseDirectory;

        var result = await _exportService.ExportAsync(
            SelectedDocument.SourceText, SelectedDocument.IsMarkdown, basePath, outputPath, profile.Format, profile.Theme, StylePath,
            new PdfExportOptions(
                profile.Format is ExportFormat.Pdf or ExportFormat.PdfLandscape
                    ? PdfTitles.From(SelectedDocument.RenderedDocument?.Title, PdfTitleRule)
                    : null,
                AccessiblePdf),
            CancellationToken.None, ProjectFolderPath);

        if (result.IsSuccess)
        {
            StatusText = ExportedStatus($"{profile.Name} → {Path.GetFileName(outputPath)}", result);
        }
        else
        {
            _log?.Error($"Profile '{profile.Name}' export failed: {result.ErrorMessage}");
            await ReportExportFailureAsync($"{profile.Name}: {result.ErrorMessage}");
        }
    }

    [RelayCommand]
    private void SetPdfTitleRule(PdfTitleRule rule) => PdfTitleRule = rule;

    [RelayCommand]
    private void ToggleAskPdfTitle() => AskPdfTitle = !AskPdfTitle;

    /// <summary>PDF exports are tagged PDF/UA-1: readable by screen readers, every font embedded.</summary>
    [ObservableProperty]
    private bool _accessiblePdf;

    [RelayCommand]
    private void ToggleAccessiblePdf() => AccessiblePdf = !AccessiblePdf;

    /// <summary>The export's status line, noting what an accessible PDF had to work around.</summary>
    private string ExportedStatus(string exported, ExportResult result)
    {
        foreach (var warning in result.Warnings)
            _log?.Warn($"Export: {warning}");
        return result.Warnings.Count == 0
            ? string.Format(Strings.StatusExportedTo, exported)
            : string.Format(Strings.StatusExportedWithWarnings, exported, result.Warnings.Count);
    }

    [RelayCommand]
    private async Task LoadStyleAsync()
    {
        var path = await PickStyleAsync();
        if (path is null)
            return;

        StylePath = path;
        StatusText = string.Format(Strings.StatusStyle, Path.GetFileName(path));
    }

    [RelayCommand]
    private void ResetStyle()
    {
        StylePath = null;
        StatusText = Strings.StatusStyleBuiltIn;
    }

    // --- Close commands ---

    [RelayCommand]
    private async Task CloseDocumentAsync(DocumentViewModel? doc)
    {
        if (doc is null)
            return;

        FlushPendingEdits?.Invoke();
        if (doc.IsDirty)
        {
            var result = await _dialogService.ShowSaveConfirmationAsync(doc.DisplayName);
            switch (result)
            {
                case SaveConfirmationResult.Save:
                    SelectedDocument = doc;
                    await SaveDocumentAsync();
                    if (doc.IsDirty)
                        return; // Save was cancelled (e.g. user dismissed SaveAs)
                    break;
                case SaveConfirmationResult.Cancel:
                    return;
            }
        }

        // Remember closed file-backed docs for reopen
        if (doc.FilePath is not null)
            _closedTabPaths.Push(doc.FilePath);

        RemoveRecoverySnapshot(doc);
        DeleteAssets(doc.AssetDirectory);

        var index = Documents.IndexOf(doc);
        Documents.Remove(doc);

        if (Documents.Count == 0)
        {
            SelectedDocument = null;
        }
        else if (SelectedDocument == doc)
        {
            SelectedDocument = Documents[Math.Min(index, Documents.Count - 1)];
        }

        StatusText = Strings.Ready;
    }

    [RelayCommand]
    private async Task CloseTabAsync()
    {
        if (SelectedDocument is not null)
            await CloseDocumentAsync(SelectedDocument);
    }

    public async Task<bool> HandleAppClosingAsync()
    {
        FlushPendingEdits?.Invoke();
        foreach (var doc in Documents.Where(d => d.IsDirty).ToList())
        {
            var result = await _dialogService.ShowSaveConfirmationAsync(doc.DisplayName);
            switch (result)
            {
                case SaveConfirmationResult.Save:
                    // A conflict answered with Reload/Save As is handled; otherwise write.
                    await SaveWithStatusAsync(async () =>
                    {
                        if (doc.FilePath is null || !await CheckFileConflictAsync(doc))
                            await WriteDocumentAsync(doc, saveAs: false);
                    });
                    // Still dirty (cancelled, failed, edited meanwhile): abort close so no work is lost.
                    if (doc.IsDirty)
                        return false;
                    break;
                case SaveConfirmationResult.Cancel:
                    return false;
            }
        }

        return true;
    }

    // --- Zoom commands ---

    [RelayCommand]
    private void ZoomIn()
    {
        // Steps land on multiples of 10 even after a smooth gesture left 117 %.
        if (SelectedDocument is { } doc)
            ZoomTo((doc.ZoomLevel / DocumentViewModel.ZoomStep + 1) * DocumentViewModel.ZoomStep);
    }

    [RelayCommand]
    private void ZoomOut()
    {
        if (SelectedDocument is { } doc)
            ZoomTo((doc.ZoomLevel - 1) / DocumentViewModel.ZoomStep * DocumentViewModel.ZoomStep);
    }

    // Exact zoom between whole percents, so a gesture's many small steps add up
    // instead of each rounding back to the same level.
    private double _zoomExact;

    /// <summary>Scales the zoom by <paramref name="factor"/> (smooth Ctrl+wheel or pinch zoom).</summary>
    public void ZoomBy(double factor)
    {
        if (SelectedDocument is not { } doc)
            return;
        if (Math.Abs(_zoomExact - doc.ZoomLevel) >= 1)
            _zoomExact = doc.ZoomLevel; // changed elsewhere (menu, another tab)
        _zoomExact = Math.Clamp(_zoomExact * factor, DocumentViewModel.ZoomMin, DocumentViewModel.ZoomMax);
        ZoomTo((int)Math.Round(_zoomExact));
    }

    /// <summary>Sets the zoom (clamped to its range), e.g. from a smooth gesture; turns Fit Width off.</summary>
    public void ZoomTo(int percent)
    {
        PreviewFitWidth = false;
        if (SelectedDocument is not null)
            SelectedDocument.ZoomLevel = Math.Clamp(percent, DocumentViewModel.ZoomMin, DocumentViewModel.ZoomMax);
    }

    [RelayCommand]
    private void ZoomReset()
    {
        PreviewFitWidth = false;
        if (SelectedDocument is not null)
            SelectedDocument.ZoomLevel = 100;
    }

    // --- Theme ---

    [RelayCommand]
    private void SetTheme(AppTheme theme) => CurrentTheme = theme;

    // --- Interface language ---

    [RelayCommand]
    private void SetUiLanguage(string code)
    {
        if (code == UiLanguageCode)
            return;
        UiLanguageCode = code;
        // Said in the chosen language: it is the one the user reads from now on.
        var culture = code == "" ? System.Globalization.CultureInfo.InstalledUICulture : System.Globalization.CultureInfo.GetCultureInfo(code);
        StatusText = Strings.ResourceManager.GetString(nameof(Strings.LanguageAppliesAfterRestart), culture) ?? Strings.LanguageAppliesAfterRestart;
    }

    partial void OnUiLanguageCodeChanged(string value)
    {
        OnPropertyChanged(nameof(IsLanguageSystem));
        OnPropertyChanged(nameof(IsLanguageEnglish));
        OnPropertyChanged(nameof(IsLanguageFrench));
        OnPropertyChanged(nameof(IsLanguageGerman));
        OnPropertyChanged(nameof(IsLanguageItalian));
        OnPropertyChanged(nameof(IsLanguageSpanish));
    }

    // --- Editor mode ---

    [RelayCommand]
    private void SetEditorMode(EditorMode mode) => EditorMode = mode;

    // --- Show Title & TOC toggle ---

    [RelayCommand]
    private void ToggleShowTitleAndToc() => ShowTitleAndToc = !ShowTitleAndToc;

    [RelayCommand]
    private void ToggleSyncScrolling() => SyncScrolling = !SyncScrolling;

    [RelayCommand]
    private void ToggleCheckSpelling() => CheckSpelling = !CheckSpelling;

    // --- Word wrap ---

    [RelayCommand]
    private void ToggleEditorWordWrap() => EditorWordWrap = !EditorWordWrap;

    [RelayCommand]
    private void ToggleFocusMode() => FocusMode = !FocusMode;

    [RelayCommand]
    private void ToggleTypewriterMode() => TypewriterMode = !TypewriterMode;

    [RelayCommand]
    private void TogglePreviewFitWidth() => PreviewFitWidth = !PreviewFitWidth;

    // --- Sidebar panes ---

    [RelayCommand]
    private void ToggleOutlinePane() => ShowOutlinePane = !ShowOutlinePane;

    /// <summary>From the palette or a menu: the outline section, where its tab shows.</summary>
    [RelayCommand]
    private void ShowOutlineSidebar()
    {
        ShowOutlinePane = true;
        SidebarFilesActive = false;
    }

    /// <summary>From the palette or a menu: the Files section of the sidebar.</summary>
    [RelayCommand]
    private void ShowFilesSidebar()
    {
        SidebarFilesActive = true;
        ShowOutlinePane = true;
    }

    /// <summary>Shows or hides the problems list; from a hidden sidebar, brings it in.</summary>
    [RelayCommand]
    private void ToggleProblemsPane()
    {
        if (!ShowOutlinePane)
        {
            ShowOutlinePane = true;
            ShowProblemsPane = true;
            return;
        }
        ShowProblemsPane = !ShowProblemsPane;
    }

    /// <summary>Shows or hides the spelling list; from a hidden sidebar, brings it in.</summary>
    [RelayCommand]
    private void ToggleSpellingPane()
    {
        if (!ShowOutlinePane)
        {
            ShowOutlinePane = true;
            ShowSpellingPane = true;
            return;
        }
        ShowSpellingPane = !ShowSpellingPane;
    }

    /// <summary>F6 from the menu or the palette: the view moves the keyboard between the source and the page.</summary>
    public event Action? SwitchPaneRequested;

    [RelayCommand]
    private void SwitchPane() => SwitchPaneRequested?.Invoke();

    // --- Menu presentation: hamburger (☰) vs. inline File/View bar ---

    [RelayCommand]
    private void ToggleHamburgerMenu() => HamburgerMenu = !HamburgerMenu;

    [RelayCommand]
    private void NavigateToOutlineItem(OutlineItem? item)
    {
        if (item is not null)
            NavigateToLineRequested?.Invoke(item.LineNumber);
    }

    /// <summary>Which problems the list shows; F8 and Shift+F8 keep to it too.</summary>
    [ObservableProperty]
    private DiagnosticFilter _problemsFilter;

    partial void OnProblemsFilterChanged(DiagnosticFilter value)
    {
        OnPropertyChanged(nameof(Problems));
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(ProblemsEmptyText));
        OnPropertyChanged(nameof(IsProblemsFilterAll));
        OnPropertyChanged(nameof(IsProblemsFilterErrors));
        OnPropertyChanged(nameof(IsProblemsFilterWarnings));
    }

    public bool IsProblemsFilterAll => ProblemsFilter == DiagnosticFilter.All;
    public bool IsProblemsFilterErrors => ProblemsFilter == DiagnosticFilter.Errors;
    public bool IsProblemsFilterWarnings => ProblemsFilter == DiagnosticFilter.Warnings;

    /// <summary>The problems list's rows: the document's parse errors and warnings,
    /// as the filter chooses. Misspellings have their own list.</summary>
    public IReadOnlyList<DocumentDiagnostic> Problems
    {
        get
        {
            if (SelectedDocument is not { } doc)
                return [];

            var diagnostics = doc.Diagnostics;
            if (ReferenceEquals(_problemsSource, diagnostics) && _problemsCachedFilter == ProblemsFilter)
                return _problemsCache ?? (IReadOnlyList<DocumentDiagnostic>)diagnostics;

            _problemsSource = diagnostics;
            _problemsCachedFilter = ProblemsFilter;
            _problemsCache = ProblemsFilter switch
            {
                DiagnosticFilter.Errors => [.. diagnostics.Where(d => d.IsError)],
                DiagnosticFilter.Warnings => [.. diagnostics.Where(d => d.IsWarning)],
                _ => diagnostics,
            };
            return _problemsCache;
        }
    }

    private IReadOnlyList<DocumentDiagnostic>? _problemsSource;
    private IReadOnlyList<DocumentDiagnostic>? _problemsCache;
    private DiagnosticFilter _problemsCachedFilter;

    public bool HasProblems => Problems.Count > 0;

    /// <summary>The spelling list's rows: the document in front's misspellings, in
    /// the order the check found them.</summary>
    public IReadOnlyList<DocumentDiagnostic> SpellingProblems => SelectedDocument?.SpellingDiagnostics ?? [];

    public bool HasSpellingProblems => SpellingProblems.Count > 0;

    /// <summary>The empty spelling list says whether the check is off, so a clean
    /// document never looks checked when it wasn't.</summary>
    public string SpellingEmptyText => CheckSpelling ? Strings.NoSpellingErrors : Strings.SpellingOff;

    /// <summary>The empty list says what the filter left out, so "No problems" never
    /// contradicts a warning the status bar counts.</summary>
    public string ProblemsEmptyText => ProblemsFilter switch
    {
        DiagnosticFilter.Errors => Strings.NoErrors,
        DiagnosticFilter.Warnings => Strings.NoWarnings,
        _ => Strings.NoProblems,
    };

    /// <summary>The problem F8 or a row click went to last, for the list's highlight.</summary>
    [ObservableProperty]
    private DocumentDiagnostic? _currentProblem;

    /// <summary>The current problem is open in its row: its advice and buttons show.</summary>
    [ObservableProperty]
    private bool _isProblemOpen;

    /// <summary>The fix the open problem offers; null when it has none.</summary>
    [ObservableProperty]
    private ProblemFix? _currentProblemFix;

    partial void OnCurrentProblemChanged(DocumentDiagnostic? value) => RefreshProblemFix();

    partial void OnIsProblemOpenChanged(bool value) => RefreshProblemFix();

    // Found by parsing the table again for each span tried: only for the problem open.
    private void RefreshProblemFix() => CurrentProblemFix = IsProblemOpen && CurrentProblem is { } problem && SelectedDocument is { } doc
        ? ProblemAdvice.Fix(problem, doc.SourceText) : null;

    /// <summary>A click on a problem row: opens it, and goes to its line; a click on the open one closes it.</summary>
    [RelayCommand]
    private void ToggleProblem(DocumentDiagnostic? problem)
    {
        if (problem is null) return;
        if (IsProblemOpen && CurrentProblem is { } open && (ReferenceEquals(open, problem) || open.Equals(problem)))
        {
            IsProblemOpen = false;
            return;
        }
        NavigateToProblem(problem);
        IsProblemOpen = CurrentProblem is not null;
    }

    [RelayCommand]
    private void CloseProblem() => IsProblemOpen = false;

    /// <summary>A click on a problem's mark on the page: the Problems list shows it, open.</summary>
    [RelayCommand]
    private void OpenProblem(DocumentDiagnostic? problem)
    {
        if (problem is null) return;
        ShowOutlinePane = ShowProblemsPane = true;
        NavigateToProblem(problem);
        IsProblemOpen = CurrentProblem is not null;
    }

    /// <summary>Makes the fix of <paramref name="problem"/>, by default the open one, found again on the text as it is now: one undo step.</summary>
    [RelayCommand]
    private void ApplyProblemFix(DocumentDiagnostic? problem)
    {
        if ((problem ?? CurrentProblem) is not { } chosen || SelectedDocument is not { } doc || ProblemAdvice.Fix(chosen, doc.SourceText) is not { } fix) return;
        IsProblemOpen = false;
        doc.ChangeSource(ProblemAdvice.Apply(doc.SourceText, fix), UndoJoin.NewStep);
        RequestRender();
    }

    /// <summary><paramref name="problem"/>, by default the open one, in the source: Split view when the source is hidden, the caret where it starts.
    /// A problem inside an included file opens that file, at its line.</summary>
    [RelayCommand]
    private async Task ShowProblemInSource(DocumentDiagnostic? problem)
    {
        if ((problem ?? CurrentProblem) is not { CanShow: true } shown) return;
        if (shown.IsUnanchored && !await OpenFileByPathAsync(shown.SourcePath!, EditorMode.Split)) return;
        if (!IsSourceShown) EditorMode = EditorMode.Split;
        if (shown.IsUnanchored)
            NavigateToLineColumnRequested?.Invoke(Math.Max(0, shown.SourceFileLine - 1), 1);
        else
            NavigateToLineColumnRequested?.Invoke(shown.Line, Math.Max(1, shown.StartColumn));
    }

    /// <summary>The misspelling F8 or a row click went to last, for its list's highlight.</summary>
    [ObservableProperty]
    private DocumentDiagnostic? _currentSpelling;

    /// <summary>The list F8 and Shift+F8 walk: the one the keyboard is in, so the
    /// misspellings step without keys of their own.</summary>
    [ObservableProperty]
    private bool _spellingInFront;

    partial void OnShowSpellingPaneChanged(bool value)
    {
        if (!value) SpellingInFront = false; // a hidden list has no rows to walk
    }

    /// <summary>The outline row of the section the caret is in.</summary>
    [ObservableProperty]
    private OutlineItem? _activeOutlineItem;

    private OutlineItem? ComputeActiveOutline()
    {
        if (SelectedDocument is not { } doc) return null;
        OutlineItem? active = null;
        foreach (var item in OutlineItems)
        {
            if (item.LineNumber > doc.CursorLine - 1) break;
            active = item;
        }
        return active;
    }

    [RelayCommand]
    private void SetProblemsFilter(DiagnosticFilter filter) => ProblemsFilter = filter;

    [RelayCommand]
    private void NextProblem() => StepProblem(1);

    [RelayCommand]
    private void PreviousProblem() => StepProblem(-1);

    /// <summary>A click on a problem row: go to its line; F8 then carries on from it.</summary>
    [RelayCommand]
    private void NavigateToProblem(DocumentDiagnostic? problem)
    {
        if (problem is null || SelectedDocument is not { } doc) return;
        if (!doc.Diagnostics.Contains(problem)) return;
        GoToProblem(problem);
    }

    /// <summary>A click on a spelling row: go to its line; F8 then carries on from it.</summary>
    [RelayCommand]
    private void NavigateToSpelling(DocumentDiagnostic? misspelling)
    {
        if (misspelling is null || SelectedDocument is not { } doc) return;
        if (!doc.SpellingDiagnostics.Contains(misspelling)) return;
        GoToSpelling(misspelling);
    }

    /// <summary>F8 and Shift+F8: the next or previous row of the list in front — the
    /// problems or the misspellings — its line, and its message in the status bar.
    /// The filter governs the problems, so the key never lands on a hidden row.</summary>
    private void StepProblem(int step)
    {
        if (SelectedDocument is not { } doc) return;
        var spelling = SpellingInFront; // hiding the pane clears it
        var shown = spelling ? SpellingProblems : Problems;
        var current = spelling ? CurrentSpelling : CurrentProblem;
        if (shown.Count == 0)
        {
            StatusText = spelling ? SpellingEmptyText : ProblemsEmptyText;
            return;
        }
        // Switching documents clears CurrentProblem and CurrentSpelling, so they always
        // belong to this one. No row yet starts the walk at either end; one an edit moved,
        // fixed or the filter hides carries on from the caret, which the edit took along.
        var from = current is { } last ? IndexOfProblem(shown, last) : -1;
        if (from < 0 && current is not null)
            from = FromCaret(shown, doc.CursorLine - 1, step);
        else if (from < 0 && step < 0)
            from = 0; // so Shift+F8 starts at the last one
        var next = shown[((from + step) % shown.Count + shown.Count) % shown.Count];
        if (spelling)
            GoToSpelling(next);
        else
            GoToProblem(next);
    }

    /// <summary>The index F8 steps from so it lands on the first problem below the
    /// 0-based <paramref name="caret"/> line, or Shift+F8 on the last one above it.</summary>
    private static int FromCaret(IReadOnlyList<DocumentDiagnostic> shown, int caret, int step)
    {
        if (step > 0)
        {
            for (var i = 0; i < shown.Count; i++)
                if (shown[i].Line > caret) return i - 1;
            return -1; // none below: round to the first
        }
        for (var i = shown.Count - 1; i >= 0; i--)
            if (shown[i].Line >= 0 && shown[i].Line < caret) return i + 1;
        return 0; // none above: round to the last
    }

    /// <summary>Where <paramref name="problem"/> is in <paramref name="problems"/>: the
    /// same record first, else the first equal one; -1 when absent.</summary>
    public static int IndexOfProblem(IReadOnlyList<DocumentDiagnostic> problems, DocumentDiagnostic problem)
    {
        // A render that changes one problem hands fresh records for all, so the
        // last problem is matched by value too; F8 then carries on where it was.
        var equal = -1;
        for (var i = 0; i < problems.Count; i++)
        {
            if (ReferenceEquals(problems[i], problem)) return i;
            if (equal < 0 && problems[i].Equals(problem)) equal = i;
        }
        return equal;
    }

    /// <summary>Shows <paramref name="problem"/>: its message in the status bar and, when it has a source line, that line in view.</summary>
    private void GoToProblem(DocumentDiagnostic problem)
    {
        CurrentProblem = problem;
        ShowDiagnostic(problem);
    }

    /// <summary>Shows <paramref name="misspelling"/>: its word in the status bar and its line in view.</summary>
    private void GoToSpelling(DocumentDiagnostic misspelling)
    {
        CurrentSpelling = misspelling;
        ShowDiagnostic(misspelling);
    }

    private void ShowDiagnostic(DocumentDiagnostic diagnostic)
    {
        StatusText = DocumentViewModel.Describe(diagnostic, " ");
        if (!diagnostic.IsUnanchored)
            NavigateToLineColumnRequested?.Invoke(diagnostic.Line, Math.Max(1, diagnostic.StartColumn));
    }

    // --- Command palette ---

    [RelayCommand]
    private void ToggleCommandPalette()
    {
        if (CommandPalette.IsOpen)
            CommandPalette.Close();
        else
            CommandPalette.Open();
    }

    // --- Reopen closed tab ---

    [RelayCommand]
    private async Task ReopenClosedTabAsync()
    {
        while (_closedTabPaths.Count > 0)
        {
            var path = _closedTabPaths.Pop();
            var content = await _fileService.ReadFileAsync(path);
            if (content is not null)
            {
                OpenDocumentFromPath(path, content);
                return;
            }
        }
    }

    // --- Tab switching ---

    [RelayCommand]
    private void NextTab()
    {
        if (Documents.Count < 2) return;
        var idx = SelectedDocument is not null ? Documents.IndexOf(SelectedDocument) : -1;
        SelectedDocument = Documents[(idx + 1) % Documents.Count];
    }

    [RelayCommand]
    private void PreviousTab()
    {
        if (Documents.Count < 2) return;
        var idx = SelectedDocument is not null ? Documents.IndexOf(SelectedDocument) : 0;
        SelectedDocument = Documents[(idx - 1 + Documents.Count) % Documents.Count];
    }

    // --- Render pipeline ---

    partial void OnSelectedDocumentChanged(DocumentViewModel? oldValue, DocumentViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= OnSelectedDocumentPropertyChanged;

        IsProblemOpen = false;
        CurrentProblem = null;
        CurrentSpelling = null;
        ActiveOutlineItem = null;
        OnPropertyChanged(nameof(Problems));
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(ProblemsEmptyText));
        OnPropertyChanged(nameof(SpellingProblems));
        OnPropertyChanged(nameof(HasSpellingProblems));
        OnPropertyChanged(nameof(SpellingEmptyText));

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnSelectedDocumentPropertyChanged;
            SyntaxReference.Follow(newValue.IsMarkdown); // an open reference shows the syntax of the document in front
            if (EditorMode != newValue.EditorMode)
                EditorMode = newValue.EditorMode; // renders the document
            else
                RequestRender(immediate: true);
        }
        else
        {
            _renderCts?.Cancel();
            OutlineItems.Clear();
        }
    }

    partial void OnEditorModeChanged(EditorMode value)
    {
        if (SelectedDocument is not null)
        {
            SelectedDocument.EditorMode = value;
            RequestRender(immediate: true);
        }

        OnPropertyChanged(nameof(IsSourceMode));
        OnPropertyChanged(nameof(IsSplitMode));
        OnPropertyChanged(nameof(IsWysiwygMode));
        OnPropertyChanged(nameof(IsReadMode));
        OnPropertyChanged(nameof(IsSourceShown));
        OnPropertyChanged(nameof(IsFormattingShown));
    }

    partial void OnCurrentThemeChanged(AppTheme value)
    {
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
        OnPropertyChanged(nameof(IsThemeSystem));
    }

    partial void OnShowTitleAndTocChanged(bool value)
    {
        if (EditorMode != EditorMode.Source && SelectedDocument is not null)
            RequestRender();
    }

    private void OnSelectedDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentViewModel.Diagnostics) or nameof(DocumentViewModel.SpellingDiagnostics))
        {
            OnPropertyChanged(nameof(Problems));
            OnPropertyChanged(nameof(HasProblems));
            OnPropertyChanged(nameof(SpellingProblems));
            OnPropertyChanged(nameof(HasSpellingProblems));
            // A problem an edit took away closes; one still there may have moved in the text.
            if (IsProblemOpen && CurrentProblem is { } open && sender is DocumentViewModel { Diagnostics: var now } && IndexOfProblem(now, open) < 0)
                IsProblemOpen = false;
            else
                RefreshProblemFix();
        }

        if (e.PropertyName == nameof(DocumentViewModel.CursorLine))
            ActiveOutlineItem = ComputeActiveOutline();

        // Saving as .md (or back) changes the parser, not the text.
        if (e.PropertyName is nameof(DocumentViewModel.SourceText) or nameof(DocumentViewModel.IsMarkdown) && !_writingPageTyping)
            RequestRender();
    }

    /// <summary>
    /// Renders the selected document. Typing waits out the debounce so each
    /// keystroke doesn't re-render; <paramref name="immediate"/> skips it for a
    /// document just shown (startup, tab switch, mode change). In Source mode only
    /// the outline and the problems follow: the page is built when it is shown.
    /// </summary>
    public void RequestRender(bool immediate = false)
    {
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = new CancellationTokenSource();
        PendingRenderTask = RenderAfterDelayAsync(immediate ? 0 : _debounceMs, _renderCts.Token);
    }

    private async Task RenderAfterDelayAsync(int delayMs, CancellationToken ct)
    {
        try
        {
            if (delayMs > 0)
                await Task.Delay(delayMs, ct);
            else
                // One dispatcher turn: a selection that changes again in the same
                // step (session restore: the tab strip selects the first tab, then
                // the saved one) cancels this render before it does any work.
                await Task.Yield();

            var doc = SelectedDocument;
            if (doc is null || ct.IsCancellationRequested)
                return;

            // What was typed on the page goes into the text after the same pause: this is its render.
            _writingPageTyping = true;
            try
            {
                WritePageTyping?.Invoke();
            }
            finally
            {
                _writingPageTyping = false;
            }

            var source = doc.SourceText;
            var language = SpellingDiagnostics.Language(source, doc.IsMarkdown);
            var spellingTask = SpellCheck.Enabled
                ? Task.Run(() => SpellingDiagnostics.Find(source, doc.IsMarkdown, language, ct), ct)
                : null;

            var basePath = doc.BaseDirectory;

            // The manual and the examples keep their table of contents: it is how the reader finds a chapter.
            var withToc = ShowTitleAndToc || doc.IsShipped;

            var result = await _renderService.RenderAsync(source, basePath, doc.IsMarkdown, withToc, ct, ProjectFolderPath);

            // Asked after each wait: a render may end after a newer one, and must not take its place.
            bool Replaced() => ct.IsCancellationRequested || doc != SelectedDocument;
            if (Replaced())
                return;

            // The checks read the parse the preview draws from, so they cannot disagree with it. They look at files, so they run off the UI thread.
            // A failed render has no parse: the checks have nothing to say, and the last render's rows go with it.
            IReadOnlyList<DocumentDiagnostic> lint = [];
            if (result.Parsed is { } parsed)
            {
                try
                {
                    lint = basePath is null
                        ? DocumentLinter.Lint(parsed, doc.IsMarkdown, null, source, ct)
                        : await Task.Run(() => DocumentLinter.Lint(parsed, doc.IsMarkdown, basePath, source, ct), ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception)
                {
                    lint = []; // a check that fails must not fail the render
                }
                if (Replaced())
                    return;
            }

            // Parser diagnostics: AdocNet 1.0.17 (Adoc.Net#67) reports these in
            // original source coordinates, so they map straight to editor lines.
            // A render that finds the same problems keeps the list, so the problems
            // panel keeps its rows, its selection and its scroll while you type.
            var diagnostics = DiagnosticMapper.Map(result.Diagnostics);
            diagnostics.AddRange(lint);
            if (!diagnostics.SequenceEqual(doc.Diagnostics))
                doc.Diagnostics = diagnostics;

            // The spell check runs alongside the render. A dictionary that can't be
            // read leaves no rows, never a failed render.
            IReadOnlyList<DocumentDiagnostic> spelling = [];
            if (spellingTask is not null)
            {
                try
                {
                    spelling = await spellingTask;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception)
                {
                }
            }
            if (Replaced())
                return;
            if (!SpellCheck.Enabled)
                spelling = []; // turned off while this render was on its way
            if (!spelling.SequenceEqual(doc.SpellingDiagnostics))
                doc.SpellingDiagnostics = spelling;
            // Outline from the same parsed AST (title + section tree), mapped
            // back to editor lines via the render's line origins.
            var outline = OutlineBuilder.Build(result.Document, result.LineOrigins).ToList();
            if (!outline.SequenceEqual(OutlineItems))
            {
                ActiveOutlineItem = null; // the list loses its mark with its rows: an equal one is marked anew
                OutlineItems.Clear();
                foreach (var item in outline)
                    OutlineItems.Add(item);
            }
            ActiveOutlineItem = ComputeActiveOutline();
            doc.NotifyStatsChanged();
            if (EditorMode == EditorMode.Source)
                return;

            // Set origins before the document so PreviewView (which reacts to
            // RenderedDocument) sees the matching line map for this render.
            doc.LineOrigins = result.LineOrigins;
            doc.RenderedSource = source;
            doc.RenderedDocument = result.Document;
            doc.LastRenderSucceeded = result.IsSuccess;
            doc.RenderError = result.ErrorSummary;

            if (!result.IsSuccess)
                StatusText = string.Format(Strings.StatusRenderFailed, result.ErrorSummary);
            else if (!InPlaceEditOpen) // the keys of the text one types in stay in view
                StatusText = Strings.StatusRenderComplete;

            if (result.PendingDiagrams > 0 && Diagrams.Pass is { } diagrams && result.Document is { } rendered)
                _ = DrawDiagramsAsync(diagrams, rendered, ct);
        }
        catch (OperationCanceledException)
        {
            // Debounce or cancellation — expected, not an error
        }
    }

    /// <summary>
    /// Has the diagrams the render left as code drawn on a worker thread, then renders again to show
    /// them. An edit meanwhile cancels this: its own render asks for the diagrams it still lacks.
    /// </summary>
    private async Task DrawDiagramsAsync(AdocNet.Extensions.DiagramPass diagrams, AdocNet.Ast.DocumentNode document, CancellationToken ct)
    {
        try
        {
            await diagrams.GenerateAsync(document, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!ct.IsCancellationRequested && diagrams == Diagrams.Pass)
            RequestRender(immediate: true);
    }

    // --- Recent files ---

    public void AddRecentFile(string path)
    {
        // Remove existing entry (case-insensitive)
        for (var i = RecentFiles.Count - 1; i >= 0; i--)
        {
            if (FilePaths.Same(RecentFiles[i], path))
                RecentFiles.RemoveAt(i);
        }

        RecentFiles.Insert(0, path);

        while (RecentFiles.Count > MaxRecentFiles)
            RecentFiles.RemoveAt(RecentFiles.Count - 1);

        RecentFilesChanged?.Invoke();
    }

    private List<CommandEntry> BuildCommandRegistry()
    {
        return
        [
            new(Strings.CommandNewDocument, "Ctrl+N", Strings.CommandCategoryFile, () => NewDocumentCommand.Execute(null)),
            new(Strings.CommandOpenDocument, "Ctrl+O", Strings.CommandCategoryFile, () => OpenDocumentCommand.Execute(null)),
            new(Strings.CommandOpenFolder, "Ctrl+Shift+O", Strings.CommandCategoryFile, () => OpenFolderCommand.Execute(null)),
            new(Strings.CommandImportWordDocument, null, Strings.CommandCategoryImport, () => ImportCommand.Execute(ImportFormat.Word)),
            new(Strings.CommandImportMarkdown, null, Strings.CommandCategoryImport, () => ImportCommand.Execute(ImportFormat.Markdown)),
            new(Strings.CommandImportHTML, null, Strings.CommandCategoryImport, () => ImportCommand.Execute(ImportFormat.Html)),
            new(Strings.CommandImportPDF, null, Strings.CommandCategoryImport, () => ImportCommand.Execute(ImportFormat.Pdf)),
            new(Strings.CommandImportPlainText, null, Strings.CommandCategoryImport, () => ImportCommand.Execute(ImportFormat.PlainText)),
            new(Strings.CommandCloseFolder, null, Strings.CommandCategoryFile, () => CloseFolderCommand.Execute(null), () => HasProject),
            new(Strings.CommandRefreshFolder, null, Strings.CommandCategoryFile, () => RefreshProjectCommand.Execute(null), () => HasProject),
            new(Strings.CommandSave, "Ctrl+S", Strings.CommandCategoryFile, () => SaveDocumentCommand.Execute(null)),
            new(Strings.CommandSaveAs, "Ctrl+Shift+S", Strings.CommandCategoryFile, () => SaveDocumentAsCommand.Execute(null)),
            new(Strings.CommandSaveAll, "Ctrl+Alt+S", Strings.CommandCategoryFile, () => SaveAllCommand.Execute(null)),
            new(Strings.CommandCloseTab, "Ctrl+W", Strings.CommandCategoryFile, () => CloseTabCommand.Execute(null)),
            new(Strings.CommandReopenClosedTab, "Ctrl+Shift+T", Strings.CommandCategoryFile, () => ReopenClosedTabCommand.Execute(null)),
            new(Strings.CommandExportAsPDF, "Ctrl+E", Strings.CommandCategoryFile, () => ExportCommand.Execute(ExportFormat.Pdf)),
            new(Strings.CommandExportAsPDFLandscape, null, Strings.CommandCategoryFile, () => ExportCommand.Execute(ExportFormat.PdfLandscape)),
            new(Strings.CommandExportAsHTML, null, Strings.CommandCategoryFile, () => ExportCommand.Execute(ExportFormat.Html)),
            new(Strings.CommandExportAsDocBook, null, Strings.CommandCategoryFile, () => ExportCommand.Execute(ExportFormat.DocBook)),
            new(Strings.CommandExportAsEPUB, null, Strings.CommandCategoryFile, () => ExportCommand.Execute(ExportFormat.Epub)),
            new(Strings.CommandExportAsWord, null, Strings.CommandCategoryFile, () => ExportCommand.Execute(ExportFormat.Docx)),
            new(Strings.CommandPrint, "Ctrl+Alt+P", Strings.CommandCategoryFile, () => PrintCommand.Execute(null)),
            new(Strings.CommandQuickOpen, "Ctrl+P", Strings.CommandCategoryFile, () => QuickOpenCommand.Execute(null), () => HasProject),
            new(Strings.CommandFindInFiles, "Ctrl+Shift+F", Strings.CommandCategoryEdit, () => FindInFilesCommand.Execute(null), () => HasProject),
            new(Strings.CommandGoToLine, "Ctrl+G", Strings.CommandCategoryEdit, () => GoToLineCommand.Execute(null), () => SelectedDocument is not null),
            new(Strings.CommandPreferences, "Ctrl+,", Strings.CommandCategoryFile, () => ShowPreferencesCommand.Execute(null)),
            new(Strings.CommandExportWebsite, null, Strings.CommandCategoryFile, () => ExportWebsiteCommand.Execute(null), () => HasProject),
            new(Strings.CommandLoadStyle, null, Strings.CommandCategoryStyle, () => LoadStyleCommand.Execute(null)),
            new(Strings.CommandUseBuiltInStyle, null, Strings.CommandCategoryStyle, () => ResetStyleCommand.Execute(null)),
            new(Strings.CommandExportAsPDFWithStyle, null, Strings.CommandCategoryFile, () => ExportWithStyleCommand.Execute(ExportFormat.Pdf)),
            new(Strings.CommandPDFTitleFullTitle, null, Strings.CommandCategoryFile, () => SetPdfTitleRuleCommand.Execute(PdfTitleRule.FullTitle)),
            new(Strings.CommandPDFTitleUpToFirstColon, null, Strings.CommandCategoryFile, () => SetPdfTitleRuleCommand.Execute(PdfTitleRule.UpToFirstColon)),
            new(Strings.CommandToggleEditPDFTitleBeforeExport, null, Strings.CommandCategoryFile, () => ToggleAskPdfTitleCommand.Execute(null)),
            new(Strings.CommandToggleAccessiblePdf, null, Strings.CommandCategoryFile, () => ToggleAccessiblePdfCommand.Execute(null)),
            new(Strings.CommandExportAsHTMLWithStyle, null, Strings.CommandCategoryFile, () => ExportWithStyleCommand.Execute(ExportFormat.Html)),
            new(Strings.CommandExportAsEPUBWithStyle, null, Strings.CommandCategoryFile, () => ExportWithStyleCommand.Execute(ExportFormat.Epub)),
            new(Strings.CommandUndo, "Ctrl+Z", Strings.CommandCategoryEdit, () => UndoCommand.Execute(null)),
            new(Strings.CommandRedo, "Ctrl+Y / Ctrl+Shift+Z", Strings.CommandCategoryEdit, () => RedoCommand.Execute(null)),
            new(Strings.CommandReadMode, "Ctrl+1", Strings.CommandCategoryView, () => SetEditorModeCommand.Execute(EditorMode.Read)),
            new(Strings.CommandWYSIWYGMode, "Ctrl+2", Strings.CommandCategoryView, () => SetEditorModeCommand.Execute(EditorMode.Wysiwyg)),
            new(Strings.CommandSplitMode, "Ctrl+3", Strings.CommandCategoryView, () => SetEditorModeCommand.Execute(EditorMode.Split)),
            new(Strings.CommandSourceMode, "Ctrl+4", Strings.CommandCategoryView, () => SetEditorModeCommand.Execute(EditorMode.Source)),
            new(Strings.CommandToggleTitleTOC, null, Strings.CommandCategoryView, () => ToggleShowTitleAndTocCommand.Execute(null)),
            new(Strings.CommandToggleSyncScrolling, null, Strings.CommandCategoryView, () => ToggleSyncScrollingCommand.Execute(null)),
            new(Strings.CommandToggleEditorWordWrap, null, Strings.CommandCategoryView, () => ToggleEditorWordWrapCommand.Execute(null)),
            new(Strings.FocusMode, "Ctrl+Shift+J", Strings.CommandCategoryView, () => ToggleFocusModeCommand.Execute(null)),
            new(Strings.TypewriterMode, "Ctrl+Shift+G", Strings.CommandCategoryView, () => ToggleTypewriterModeCommand.Execute(null)),
            new(Strings.CommandTogglePagePreview, null, Strings.CommandCategoryView, () => TogglePagePreviewCommand.Execute(null)),
            new(Strings.CommandToggleOutlinePane, "Ctrl+Shift+L", Strings.CommandCategoryView, () => ToggleOutlinePaneCommand.Execute(null)),
            new(Strings.CommandToggleProblemsPane, null, Strings.CommandCategoryView, () => ToggleProblemsPaneCommand.Execute(null)),
            new(Strings.CommandToggleSpellingPane, null, Strings.CommandCategoryView, () => ToggleSpellingPaneCommand.Execute(null)),
            new(Strings.CommandProblemsAll, null, Strings.CommandCategoryView, () => SetProblemsFilterCommand.Execute(DiagnosticFilter.All)),
            new(Strings.CommandProblemsErrors, null, Strings.CommandCategoryView, () => SetProblemsFilterCommand.Execute(DiagnosticFilter.Errors)),
            new(Strings.CommandProblemsWarnings, null, Strings.CommandCategoryView, () => SetProblemsFilterCommand.Execute(DiagnosticFilter.Warnings)),
            new(Strings.CommandShowOutline, null, Strings.CommandCategoryView, () => ShowOutlineSidebarCommand.Execute(null)),
            new(Strings.CommandShowFiles, null, Strings.CommandCategoryView, () => ShowFilesSidebarCommand.Execute(null), () => HasProject),
            new(Strings.CommandZoomIn, "Ctrl++", Strings.CommandCategoryView, () => ZoomInCommand.Execute(null)),
            new(Strings.CommandZoomOut, "Ctrl+-", Strings.CommandCategoryView, () => ZoomOutCommand.Execute(null)),
            new(Strings.CommandResetZoom, "Ctrl+0", Strings.CommandCategoryView, () => ZoomResetCommand.Execute(null)),
            new(Strings.CommandToggleFitWidth, null, Strings.CommandCategoryView, () => TogglePreviewFitWidthCommand.Execute(null)),
            new(Strings.CommandThemeLight, null, Strings.CommandCategoryTheme, () => SetThemeCommand.Execute(AppTheme.Light)),
            new(Strings.CommandThemeDark, null, Strings.CommandCategoryTheme, () => SetThemeCommand.Execute(AppTheme.Dark)),
            new(Strings.CommandThemeSystem, null, Strings.CommandCategoryTheme, () => SetThemeCommand.Execute(AppTheme.System)),
            new(Strings.CommandNextTab, "Ctrl+Tab", Strings.CommandCategoryNavigation, () => NextTabCommand.Execute(null)),
            new(Strings.CommandPreviousTab, "Ctrl+Shift+Tab", Strings.CommandCategoryNavigation, () => PreviousTabCommand.Execute(null)),
            new(Strings.CommandSwitchPane, "F6", Strings.CommandCategoryNavigation, () => SwitchPaneCommand.Execute(null)),
            new(Strings.NextProblem, "F8", Strings.CommandCategoryNavigation, () => NextProblemCommand.Execute(null)),
            new(Strings.PreviousProblem, "Shift+F8", Strings.CommandCategoryNavigation, () => PreviousProblemCommand.Execute(null)),
            new(Strings.UserManualTitle, null, Strings.CommandCategoryHelp, () => ShowUserManualCommand.Execute(null)),
            new(Strings.CommandAsciiDocSyntaxReference, "F1", Strings.CommandCategoryHelp, () => ShowSyntaxReferenceCommand.Execute(null)),
            new(Strings.AsciiDocSyntaxExamplesTitle, null, Strings.CommandCategoryHelp, () => ShowAsciiDocExamplesCommand.Execute(null)),
            new(Strings.MarkdownSyntaxExamplesTitle, null, Strings.CommandCategoryHelp, () => ShowMarkdownExamplesCommand.Execute(null)),
            new(Strings.KeyboardShortcutsTitle, null, Strings.CommandCategoryHelp, () => ShowKeyboardShortcutsCommand.Execute(null)),
            new(Strings.CommandAbout, null, Strings.CommandCategoryHelp, () => ShowAboutCommand.Execute(null)),
        ];
    }
}
