using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BudgetApp.Core.Data;
using BudgetApp.Core.Models;
using BudgetApp.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Core.Tests;

public sealed class GoogleDriveSyncServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public GoogleDriveSyncServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"budget_sync_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "budget.db");
        SeedSqliteDb(_dbPath, "Checking", 100m);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CreateAndRestoreLocalBackup_ValidatesHeaderAndRestoresData()
    {
        var store = new InMemorySyncStateStore();
        var service = new GoogleDriveSyncService(_dbPath, store, new UnusedOAuthLauncher(), new HttpClient());

        var backup = await service.CreateLocalBackupAsync();
        Assert.True(File.Exists(backup.FullPath));
        Assert.Single(service.ListLocalBackups());

        // Modify live DB
        UpdateCheckingBalance(_dbPath, 999m);
        Assert.Equal(999m, ReadCheckingBalance(_dbPath));

        // Restore original backup
        await service.RestoreFromBackupAsync(backup.FullPath);
        Assert.Equal(100m, ReadCheckingBalance(_dbPath));
        Assert.Equal(2, service.ListLocalBackups().Count); // original + pre-restore safety backup
    }

    [Fact]
    public async Task Push_UploadsAndUpdatesSyncStateWhenNoConflict()
    {
        var store = new InMemorySyncStateStore(CreateConnectedState());
        var fakeHandler = new FakeDriveHandler(remoteMd5: null);
        var service = new GoogleDriveSyncService(_dbPath, store, new UnusedOAuthLauncher(), new HttpClient(fakeHandler));

        var result = await service.PushWithResultAsync();

        Assert.True(result.Success);
        Assert.False(result.HasConflict);
        var saved = await store.LoadAsync();
        Assert.Equal("file-123", saved.RemoteFileId);
        Assert.NotNull(saved.LastKnownRemoteMd5);
        Assert.NotNull(saved.LastSyncedUtc);
    }

    [Fact]
    public async Task Push_DetectsRemoteConflictWhenMd5Differs()
    {
        var state = CreateConnectedState();
        state.RemoteFileId = "file-123";
        state.LastKnownRemoteMd5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var store = new InMemorySyncStateStore(state);

        // Remote has a different checksum than both lastKnown and local
        var fakeHandler = new FakeDriveHandler(remoteMd5: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        var service = new GoogleDriveSyncService(_dbPath, store, new UnusedOAuthLauncher(), new HttpClient(fakeHandler));

        var result = await service.PushWithResultAsync();

        Assert.False(result.Success);
        Assert.True(result.HasConflict);
    }

    [Fact]
    public async Task Pull_DownloadsValidSqliteAndCreatesSafetyBackup()
    {
        var remoteDbPath = Path.Combine(_tempDir, "remote.db");
        SeedSqliteDb(remoteDbPath, "Checking", 777m);
        var remoteBytes = await File.ReadAllBytesAsync(remoteDbPath);
        var remoteMd5 = Convert.ToHexStringLower(MD5.HashData(remoteBytes));

        var store = new InMemorySyncStateStore(CreateConnectedState());
        var fakeHandler = new FakeDriveHandler(remoteMd5: remoteMd5, downloadBytes: remoteBytes);
        var service = new GoogleDriveSyncService(_dbPath, store, new UnusedOAuthLauncher(), new HttpClient(fakeHandler));

        var result = await service.PullWithResultAsync();

        Assert.True(result.Success);
        Assert.Equal(777m, ReadCheckingBalance(_dbPath));
        Assert.Single(service.ListLocalBackups()); // safety backup created before overwrite
        Assert.Equal(remoteMd5, (await store.LoadAsync()).LastKnownRemoteMd5);
    }

    [Fact]
    public async Task Pull_RejectsCorruptNonSqlitePayloadWithoutTouchingLocalDb()
    {
        var corruptBytes = Encoding.UTF8.GetBytes("<html>Not a SQLite database</html>");
        var corruptMd5 = Convert.ToHexStringLower(MD5.HashData(corruptBytes));

        var store = new InMemorySyncStateStore(CreateConnectedState());
        var fakeHandler = new FakeDriveHandler(remoteMd5: corruptMd5, downloadBytes: corruptBytes);
        var service = new GoogleDriveSyncService(_dbPath, store, new UnusedOAuthLauncher(), new HttpClient(fakeHandler));

        var result = await service.PullWithResultAsync();

        Assert.False(result.Success);
        Assert.Equal(100m, ReadCheckingBalance(_dbPath)); // original local DB untouched
        Assert.Empty(service.ListLocalBackups());
    }

    [Fact]
    public async Task Push_ClearsExpiredRefreshTokenAndReturnsHelpfulErrorOnInvalidGrant()
    {
        var state = new SyncState
        {
            ClientId = "test-client-id",
            ClientSecret = "secret",
            AccessToken = "old-access",
            RefreshToken = "expired-refresh",
            AccessTokenExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(-5)
        };
        var store = new InMemorySyncStateStore(state);
        var handler = new InvalidGrantTokenHandler();
        var service = new GoogleDriveSyncService(_dbPath, store, new UnusedOAuthLauncher(), new HttpClient(handler));

        var result = await service.PushWithResultAsync();

        Assert.False(result.Success);
        Assert.Contains("invalid_grant", result.Message, StringComparison.OrdinalIgnoreCase);

        var updatedState = await store.LoadAsync();
        Assert.Null(updatedState.RefreshToken);
        Assert.Null(updatedState.AccessToken);
        Assert.Equal("test-client-id", updatedState.ClientId);
        Assert.Equal("secret", updatedState.ClientSecret);

        var status = await service.GetStatusAsync();
        Assert.False(status.IsConnected);
        Assert.True(status.IsConfigured);
    }

    private sealed class InvalidGrantTokenHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""",
                    Encoding.UTF8,
                    "application/json")
            };
            return Task.FromResult(resp);
        }
    }

    private static SyncState CreateConnectedState() => new()
    {
        ClientId = "test-client-id",
        AccessToken = "valid-access-token",
        RefreshToken = "valid-refresh-token",
        AccessTokenExpiresUtc = DateTimeOffset.UtcNow.AddHours(1)
    };

    private static void SeedSqliteDb(string path, string accountName, decimal balance)
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseSqlite($"Data Source={path}")
            .AddInterceptors(new SqlitePragmaInterceptor())
            .Options;

        using var db = new BudgetDbContext(options);
        db.Database.EnsureCreated();
        db.Accounts.Add(new Account
        {
            Name = accountName,
            Type = AccountType.Checking,
            StartingBalance = balance,
            StartingBalanceDate = new DateOnly(2026, 12, 1),
            IsActive = true
        });
        db.SaveChanges();
        SqliteConnection.ClearAllPools();
    }

    private static void UpdateCheckingBalance(string path, decimal newBalance)
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseSqlite($"Data Source={path}")
            .Options;

        using var db = new BudgetDbContext(options);
        var account = db.Accounts.Single();
        account.StartingBalance = newBalance;
        db.SaveChanges();
        SqliteConnection.ClearAllPools();
    }

    private static decimal ReadCheckingBalance(string path)
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseSqlite($"Data Source={path}")
            .Options;

        using var db = new BudgetDbContext(options);
        var value = db.Accounts.AsNoTracking().Single().StartingBalance;
        SqliteConnection.ClearAllPools();
        return value;
    }

    private sealed class InMemorySyncStateStore(SyncState? initial = null) : ISyncStateStore
    {
        private SyncState _state = initial ?? new SyncState();
        public Task<SyncState> LoadAsync(CancellationToken ct = default) => Task.FromResult(_state);
        public Task SaveAsync(SyncState state, CancellationToken ct = default)
        {
            _state = state;
            return Task.CompletedTask;
        }
        public Task ClearAsync(CancellationToken ct = default)
        {
            _state = new SyncState();
            return Task.CompletedTask;
        }
    }

    private sealed class UnusedOAuthLauncher : IOAuthBrowserLauncher
    {
        public Task<OAuthAuthResult> AuthenticateAsync(string authorizationUrl, string redirectUri, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeDriveHandler(string? remoteMd5, byte[]? downloadBytes = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;

            // Folder lookup
            if (request.Method == HttpMethod.Get && url.Contains("mimeType", StringComparison.OrdinalIgnoreCase))
            {
                return JsonResponse(new { files = new[] { new { id = "folder-1", name = "BudgetApp" } } });
            }

            // File lookup
            if (request.Method == HttpMethod.Get && url.Contains("budget.db", StringComparison.OrdinalIgnoreCase))
            {
                var files = remoteMd5 is null
                    ? Array.Empty<object>()
                    : [new { id = "file-123", name = "budget.db", md5Checksum = remoteMd5 }];
                return JsonResponse(new { files });
            }

            // File download
            if (request.Method == HttpMethod.Get && url.Contains("alt=media", StringComparison.OrdinalIgnoreCase))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(downloadBytes ?? [])
                };
                return Task.FromResult(resp);
            }

            // Upload / Update
            if (request.Method == HttpMethod.Post || request.Method.Method == "PATCH")
            {
                return JsonResponse(new { id = "file-123", md5Checksum = remoteMd5 ?? "cccccccccccccccccccccccccccccccc" });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static Task<HttpResponseMessage> JsonResponse(object payload) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            });
    }
}
