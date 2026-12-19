using Microsoft.Data.Sqlite;

namespace BudgetApp.Core.Services;

/// <summary>
/// Local-only implementation supporting backup/restore without remote Drive connectivity.
/// </summary>
public class LocalOnlySyncService(string databasePath = "budget.db") : IDatabaseSyncService
{
    public string DatabasePath { get; } = databasePath;

    public Task<DatabaseSyncStatus> GetStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(new DatabaseSyncStatus(
            IsConfigured: false,
            IsConnected: false,
            ProviderName: "Local SQLite",
            LastSyncedUtc: null,
            RemoteFileName: null,
            Message: "Running against local budget.db"));

    public Task<bool> PullAsync(CancellationToken ct = default) => Task.FromResult(false);
    public Task<bool> PushAsync(CancellationToken ct = default) => Task.FromResult(false);

    public Task<SyncOperationResult> PullWithResultAsync(bool forceOverwrite = false, CancellationToken ct = default) =>
        Task.FromResult(new SyncOperationResult(false, false, "Google Drive sync is not configured."));

    public Task<SyncOperationResult> PushWithResultAsync(bool forceOverwrite = false, CancellationToken ct = default) =>
        Task.FromResult(new SyncOperationResult(false, false, "Google Drive sync is not configured."));

    public Task<SyncOperationResult> ConnectAsync(string clientId, string? clientSecret, CancellationToken ct = default) =>
        Task.FromResult(new SyncOperationResult(false, false, "Google Drive sync is not configured."));

    public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<BackupFileInfo> CreateLocalBackupAsync(CancellationToken ct = default)
    {
        var backupDir = GetBackupDirectory();
        Directory.CreateDirectory(backupDir);

        SqliteConnection.ClearAllPools();
        var fileName = $"budget_{DateTime.UtcNow:yyyyMMdd_HHmmss}.db";
        var destPath = Path.Combine(backupDir, fileName);
        File.Copy(DatabasePath, destPath, overwrite: true);

        var fi = new FileInfo(destPath);
        return Task.FromResult(new BackupFileInfo(fi.Name, fi.FullName, fi.CreationTimeUtc, fi.Length));
    }

    public async Task RestoreFromBackupAsync(string backupFilePath, CancellationToken ct = default)
    {
        if (!File.Exists(backupFilePath))
        {
            throw new FileNotFoundException("Backup file not found.", backupFilePath);
        }

        await CreateLocalBackupAsync(ct);
        SqliteConnection.ClearAllPools();
        File.Copy(backupFilePath, DatabasePath, overwrite: true);
    }

    public IReadOnlyList<BackupFileInfo> ListLocalBackups()
    {
        var backupDir = GetBackupDirectory();
        if (!Directory.Exists(backupDir))
        {
            return [];
        }

        return Directory.GetFiles(backupDir, "*.db")
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => new BackupFileInfo(f.Name, f.FullName, f.LastWriteTimeUtc, f.Length))
            .ToList();
    }

    private string GetBackupDirectory() =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(DatabasePath)) ?? ".", "backups");
}
