namespace BudgetApp.Core.Services;

public record DatabaseSyncStatus(
    bool IsConfigured,
    bool IsConnected,
    string ProviderName,
    DateTimeOffset? LastSyncedUtc,
    string? RemoteFileName,
    string? Message);

public record SyncOperationResult(
    bool Success,
    bool HasConflict,
    string Message);

public record BackupFileInfo(
    string FileName,
    string FullPath,
    DateTimeOffset CreatedUtc,
    long SizeBytes);

public class SyncState
{
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public string? AndroidClientId { get; set; }
    public string? AccessToken { get; set; }
    public string? RefreshToken { get; set; }
    public DateTimeOffset? AccessTokenExpiresUtc { get; set; }
    public string? RemoteFileId { get; set; }
    public string? LastKnownRemoteMd5 { get; set; }
    public DateTimeOffset? LastSyncedUtc { get; set; }
}

public interface ISyncStateStore
{
    Task<SyncState> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(SyncState state, CancellationToken ct = default);
    Task ClearAsync(CancellationToken ct = default);
}

public record OAuthAuthResult(string Code, string RedirectUri);

public interface IOAuthBrowserLauncher
{
    Task<OAuthAuthResult> AuthenticateAsync(string authorizationUrl, string redirectUri, CancellationToken ct = default);
}

public interface IDatabaseSyncService
{
    string DatabasePath { get; }
    Task<DatabaseSyncStatus> GetStatusAsync(CancellationToken ct = default);
    Task<bool> PullAsync(CancellationToken ct = default);
    Task<bool> PushAsync(CancellationToken ct = default);
    Task<SyncOperationResult> PullWithResultAsync(bool forceOverwrite = false, CancellationToken ct = default);
    Task<SyncOperationResult> PushWithResultAsync(bool forceOverwrite = false, CancellationToken ct = default);
    Task<SyncOperationResult> ConnectAsync(string clientId, string? clientSecret, CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task<BackupFileInfo> CreateLocalBackupAsync(CancellationToken ct = default);
    Task RestoreFromBackupAsync(string backupFilePath, CancellationToken ct = default);
    IReadOnlyList<BackupFileInfo> ListLocalBackups();
}
