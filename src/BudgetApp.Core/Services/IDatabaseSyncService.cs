namespace BudgetApp.Core.Services;

public record DatabaseSyncStatus(
    bool IsConfigured,
    string ProviderName,
    DateTimeOffset? LastSyncedUtc,
    string? Message);

public interface IDatabaseSyncService
{
    Task<DatabaseSyncStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<bool> PullAsync(CancellationToken cancellationToken = default);
    Task<bool> PushAsync(CancellationToken cancellationToken = default);
}
