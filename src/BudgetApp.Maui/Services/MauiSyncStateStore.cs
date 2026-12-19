using System.Text.Json;
using BudgetApp.Core.Services;

namespace BudgetApp.Maui.Services;

/// <summary>
/// Persists Google Drive sync metadata under FileSystem.AppDataDirectory so it works
/// identically on unpackaged Windows (no MSIX SecureStorage identity) and Android.
/// </summary>
public sealed class MauiSyncStateStore : ISyncStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _filePath;

    public MauiSyncStateStore()
    {
        _filePath = Path.Combine(FileSystem.AppDataDirectory, "sync_state.json");
    }

    public async Task<SyncState> LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_filePath))
        {
            return new SyncState();
        }

        try
        {
            var json = await File.ReadAllTextAsync(_filePath, ct);
            return JsonSerializer.Deserialize<SyncState>(json) ?? new SyncState();
        }
        catch
        {
            return new SyncState();
        }
    }

    public async Task SaveAsync(SyncState state, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(state, JsonOptions);
        await File.WriteAllTextAsync(_filePath, json, ct);
    }

    public Task ClearAsync(CancellationToken ct = default)
    {
        if (File.Exists(_filePath))
        {
            File.Delete(_filePath);
        }

        return Task.CompletedTask;
    }
}
