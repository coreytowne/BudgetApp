namespace BudgetApp.Core.Services;

/// <summary>
/// Local-only placeholder implementation used until Google Drive OAuth sync is wired in Phase 4.
/// </summary>
public class LocalOnlySyncService : IDatabaseSyncService
{
    public Task<DatabaseSyncStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new DatabaseSyncStatus(
            IsConfigured: false,
            ProviderName: "Local SQLite (Google Drive sync pending)",
            LastSyncedUtc: null,
            Message: "Running against local budget.db"));

    public Task<bool> PullAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task<bool> PushAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(false);
}
