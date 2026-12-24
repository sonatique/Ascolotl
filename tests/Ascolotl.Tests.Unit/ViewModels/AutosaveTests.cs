using System.Collections.Concurrent;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;
using Ascolotl.Core.ViewModels;
using Ascolotl.Tests.Unit.Mocks;

namespace Ascolotl.Tests.Unit.ViewModels;

public sealed class AutosaveTests : IDisposable
{
    private readonly MockFileService _fileService = new();
    private readonly MockDialogService _dialogService = new();
    private readonly SlowRecoveryStore _recoveryStore = new();

    public AutosaveTests() => DocumentViewModel.ResetUntitledCounter();

    public void Dispose()
    {
        _recoveryStore.Disk.Set(); // a test that failed must not leave a pass waiting
        DocumentViewModel.ResetUntitledCounter();
    }

    private MainWindowViewModel CreateViewModel()
        => new(_fileService, _dialogService, new MockRenderService(), new MockExportService(),
               _recoveryStore, new MockSessionStore(), new MockAppLog(), debounceMs: 0);

    private async Task<DocumentViewModel> OpenDirty(MainWindowViewModel vm, string path)
    {
        _fileService.OpenFileResult = (path, "Old.");
        await vm.OpenDocumentCommand.ExecuteAsync(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "New.";
        return doc;
    }

    [Fact]
    public async Task Save_WhileATimerSnapshotWaits_LeavesNothingToRecover()
    {
        var vm = CreateViewModel();
        var doc = await OpenDirty(vm, "/tmp/a.adoc");
        _ = vm.RunAutosaveInBackground();
        await _recoveryStore.FirstSaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await vm.SaveDocumentCommand.ExecuteAsync(null);
        _recoveryStore.Disk.Set();
        await vm.PendingAutosave;

        Assert.False(doc.IsDirty);
        Assert.Null(_recoveryStore.LoadSnapshot(doc.DocumentId));
    }

    [Fact]
    public async Task ATabClosedWithoutSavingDuringThePass_IsNotWritten()
    {
        var vm = CreateViewModel();
        await OpenDirty(vm, "/tmp/a.adoc");
        var b = await OpenDirty(vm, "/tmp/b.adoc");
        vm.AutoSave = true;
        var slowDisk = new TaskCompletionSource();
        _fileService.SaveWaitsFor = slowDisk.Task;
        _recoveryStore.Disk.Set();

        var autosave = vm.RunAutosaveInBackground();
        await _fileService.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _dialogService.NextResult = SaveConfirmationResult.DontSave;
        await vm.CloseDocumentCommand.ExecuteAsync(b);
        slowDisk.SetResult();
        await autosave;

        Assert.Equal(1, _fileService.SaveFileCalled);
        Assert.Equal("/tmp/a.adoc", _fileService.LastSavedPath);
    }

    [Fact]
    public async Task AnAutosavedFile_KeepsItsNewEncoding_AndIsNoLongerRecovered()
    {
        var vm = CreateViewModel();
        _fileService.ReadFileEncoding = System.Text.Encoding.Latin1;
        var doc = await OpenDirty(vm, "/tmp/a.adoc");
        doc.IsRecovered = true;
        doc.SourceText = "Next →"; // Latin-1 has no arrow: the file goes to UTF-8
        vm.AutoSave = true;
        _recoveryStore.Disk.Set();

        await vm.RunAutosaveInBackground();

        Assert.Equal(TextFile.Utf8NoBom, _fileService.LastSavedEncoding);
        Assert.Equal(TextFile.Utf8NoBom, doc.FileEncoding);
        Assert.False(doc.IsRecovered);
    }

    [Fact]
    public async Task EmergencySave_LandsAfterATimerSnapshotStillWaiting()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        var doc = vm.SelectedDocument!;
        doc.SourceText = "Older.";
        _ = vm.RunAutosaveInBackground();
        await _recoveryStore.FirstSaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        doc.SourceText = "Newer.";

        var crash = Task.Run(vm.EmergencyRecoverySave);
        await Task.Delay(200);
        _recoveryStore.Disk.Set();
        await crash;

        Assert.Equal("Newer.", _recoveryStore.LoadSnapshot(doc.DocumentId));
    }

    [Fact]
    public async Task EmergencySave_DoesNotHangOnAStuckDrive()
    {
        var vm = CreateViewModel();
        vm.NewDocumentCommand.Execute(null);
        vm.SelectedDocument!.SourceText = "Typed.";
        _ = vm.RunAutosaveInBackground();
        await _recoveryStore.FirstSaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await Task.Run(vm.EmergencyRecoverySave).WaitAsync(TimeSpan.FromSeconds(8)); // a dying app cannot wait for the drive
    }

    /// <summary>A recovery folder on a slow drive: the first snapshot waits for <see cref="Disk"/>.</summary>
    private sealed class SlowRecoveryStore : IRecoveryStore
    {
        private readonly ConcurrentDictionary<string, string> _snapshots = new();
        private int _saves;

        public ManualResetEventSlim Disk { get; } = new();
        public TaskCompletionSource FirstSaveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void SaveSnapshot(string documentId, string sourceText, string? filePath, string displayName, DateTime? fileWriteTime = null)
        {
            if (Interlocked.Increment(ref _saves) == 1)
            {
                FirstSaveStarted.TrySetResult();
                Disk.Wait(TimeSpan.FromSeconds(10));
            }
            _snapshots[documentId] = sourceText;
        }

        public string? LoadSnapshot(string documentId) => _snapshots.GetValueOrDefault(documentId);
        public void RemoveSnapshot(string documentId) => _snapshots.TryRemove(documentId, out _);
        public List<RecoveryEntry> GetRecoveryEntries() => [];
        public void ClearAll() => _snapshots.Clear();
    }
}
