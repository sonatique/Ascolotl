using Ascolotl.Core.Models;

namespace Ascolotl.Core.Services;

public readonly record struct RecoverySnapshot(
    string DocumentId, string SourceText, string? FilePath, string DisplayName, DateTime? FileWriteTime);

public interface IRecoveryStore
{
    /// <param name="fileWriteTime">Write time of the file the edits are based on, for conflict detection after recovery.</param>
    void SaveSnapshot(string documentId, string sourceText, string? filePath, string displayName, DateTime? fileWriteTime = null);

    void SaveSnapshots(IReadOnlyList<RecoverySnapshot> snapshots)
    {
        foreach (var snapshot in snapshots)
            SaveSnapshot(snapshot.DocumentId, snapshot.SourceText, snapshot.FilePath, snapshot.DisplayName, snapshot.FileWriteTime);
    }

    string? LoadSnapshot(string documentId);
    void RemoveSnapshot(string documentId);
    List<RecoveryEntry> GetRecoveryEntries();
    void ClearAll();
}
