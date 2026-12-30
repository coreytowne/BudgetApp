using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace BudgetApp.Core.Services;

public class GoogleDriveSyncService(
    string databasePath,
    ISyncStateStore stateStore,
    IOAuthBrowserLauncher oauthLauncher,
    HttpClient httpClient) : IDatabaseSyncService
{
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string DriveFilesEndpoint = "https://www.googleapis.com/drive/v3/files";
    private const string DriveUploadEndpoint = "https://www.googleapis.com/upload/drive/v3/files";
    private const string DriveScope = "https://www.googleapis.com/auth/drive.file";
    private const string FolderName = "BudgetApp";
    private const string RemoteDbFileName = "budget.db";
    private const string RemoteDisplayName = "BudgetApp/budget.db";

    private static readonly byte[] SqliteHeader = Encoding.ASCII.GetBytes("SQLite format 3\0");

    public string DatabasePath { get; } = databasePath;

    public async Task<DatabaseSyncStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var state = await stateStore.LoadAsync(ct);
        var isConfigured = !string.IsNullOrWhiteSpace(state.ClientId);
        var isConnected = isConfigured && !string.IsNullOrWhiteSpace(state.RefreshToken);

        var message = isConnected
            ? state.LastSyncedUtc.HasValue
                ? $"Connected · Last synced {state.LastSyncedUtc.Value.ToLocalTime():g}"
                : "Connected to Google Drive · Ready to sync"
            : isConfigured
                ? "OAuth Client ID saved · Click Connect to sign in"
                : "Local SQLite only · Configure Google Drive OAuth to sync across devices";

        return new DatabaseSyncStatus(
            IsConfigured: isConfigured,
            IsConnected: isConnected,
            ProviderName: isConnected ? "Google Drive" : "Local SQLite",
            LastSyncedUtc: state.LastSyncedUtc,
            RemoteFileName: RemoteDisplayName,
            Message: message);
    }

    public async Task<bool> PullAsync(CancellationToken ct = default) =>
        (await PullWithResultAsync(forceOverwrite: false, ct)).Success;

    public async Task<bool> PushAsync(CancellationToken ct = default) =>
        (await PushWithResultAsync(forceOverwrite: false, ct)).Success;

    public async Task<SyncOperationResult> ConnectAsync(
        string clientId,
        string? clientSecret,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return new SyncOperationResult(false, false, "Google OAuth Client ID is required.");
        }

        var trimmedClientId = clientId.Trim();
        var trimmedSecret = string.IsNullOrWhiteSpace(clientSecret) ? null : clientSecret.Trim();

        var codeVerifier = GenerateCodeVerifier();
        var codeChallenge = ComputeS256Challenge(codeVerifier);
        var oauthState = GenerateRandomToken(16);

        var query = new Dictionary<string, string>
        {
            ["client_id"] = trimmedClientId,
            ["response_type"] = "code",
            ["scope"] = DriveScope,
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["state"] = oauthState
        };

        var placeholderRedirect = "http://127.0.0.1/callback/";
        var authUrl = $"{AuthEndpoint}?{BuildQueryString(query)}";

        OAuthAuthResult authResult;
        try
        {
            authResult = await oauthLauncher.AuthenticateAsync(authUrl, placeholderRedirect, ct);
        }
        catch (Exception ex)
        {
            return new SyncOperationResult(false, false, $"Sign-in cancelled or failed: {ex.Message}");
        }

        var tokenRequest = new Dictionary<string, string>
        {
            ["code"] = authResult.Code,
            ["client_id"] = trimmedClientId,
            ["redirect_uri"] = authResult.RedirectUri,
            ["grant_type"] = "authorization_code",
            ["code_verifier"] = codeVerifier
        };
        if (!string.IsNullOrEmpty(trimmedSecret))
        {
            tokenRequest["client_secret"] = trimmedSecret;
        }

        using var response = await httpClient.PostAsync(TokenEndpoint, new FormUrlEncodedContent(tokenRequest), ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            return new SyncOperationResult(false, false, $"Token exchange failed ({(int)response.StatusCode}): {body}");
        }

        var token = JsonSerializer.Deserialize<TokenResponse>(body);
        if (token is null || string.IsNullOrWhiteSpace(token.AccessToken))
        {
            return new SyncOperationResult(false, false, "Google returned an empty access token.");
        }

        var state = await stateStore.LoadAsync(ct);
        state.ClientId = trimmedClientId;
        state.ClientSecret = trimmedSecret;
        state.AccessToken = token.AccessToken;
        if (!string.IsNullOrWhiteSpace(token.RefreshToken))
        {
            state.RefreshToken = token.RefreshToken;
        }
        state.AccessTokenExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn - 60));

        await stateStore.SaveAsync(state, ct);
        return new SyncOperationResult(true, false, "Connected to Google Drive successfully.");
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        await stateStore.ClearAsync(ct);
    }

    public async Task<SyncOperationResult> PullWithResultAsync(
        bool forceOverwrite = false,
        CancellationToken ct = default)
    {
        var state = await stateStore.LoadAsync(ct);
        var (accessToken, authError) = await EnsureValidAccessTokenAsync(state, ct);
        if (string.IsNullOrEmpty(accessToken))
        {
            return new SyncOperationResult(false, false, authError ?? "Not connected to Google Drive. Connect in Settings first.");
        }

        var folderId = await FindFolderAsync(accessToken, ct);
        if (string.IsNullOrEmpty(folderId))
        {
            return new SyncOperationResult(false, false, $"No '{FolderName}' folder found in Google Drive yet. Push first.");
        }

        var remoteFile = await FindRemoteDbFileAsync(accessToken, folderId, ct);
        if (remoteFile is null)
        {
            return new SyncOperationResult(false, false, $"No '{RemoteDisplayName}' file found in Google Drive yet. Push first.");
        }

        var localExists = File.Exists(DatabasePath);
        var localMd5 = localExists ? await ComputeMd5HexAsync(DatabasePath, ct) : null;

        if (!forceOverwrite && !string.IsNullOrEmpty(remoteFile.Md5Checksum) &&
            string.Equals(remoteFile.Md5Checksum, localMd5, StringComparison.OrdinalIgnoreCase))
        {
            state.RemoteFileId = remoteFile.Id;
            state.LastKnownRemoteMd5 = remoteFile.Md5Checksum;
            state.LastSyncedUtc = DateTimeOffset.UtcNow;
            await stateStore.SaveAsync(state, ct);
            return new SyncOperationResult(true, false, "Already up to date with Google Drive.");
        }

        var downloadUrl = $"{DriveFilesEndpoint}/{Uri.EscapeDataString(remoteFile.Id)}?alt=media";
        using var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await httpClient.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return new SyncOperationResult(false, false, $"Download failed ({(int)resp.StatusCode}).");
        }

        var tempPath = DatabasePath + ".download.tmp";
        var dir = Path.GetDirectoryName(Path.GetFullPath(DatabasePath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        try
        {
            await using (var fs = File.Create(tempPath))
            {
                await resp.Content.CopyToAsync(fs, ct);
            }

            if (!await HasValidSqliteHeaderAsync(tempPath, ct))
            {
                return new SyncOperationResult(false, false, "Downloaded file is not a valid SQLite database. Local DB was not modified.");
            }

            if (localExists)
            {
                await CreateLocalBackupAsync(ct);
            }

            SqliteConnection.ClearAllPools();
            File.Move(tempPath, DatabasePath, overwrite: true);

            state.RemoteFileId = remoteFile.Id;
            state.LastKnownRemoteMd5 = remoteFile.Md5Checksum ?? await ComputeMd5HexAsync(DatabasePath, ct);
            state.LastSyncedUtc = DateTimeOffset.UtcNow;
            await stateStore.SaveAsync(state, ct);

            return new SyncOperationResult(true, false, $"Pulled latest database from {RemoteDisplayName}.");
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    public async Task<SyncOperationResult> PushWithResultAsync(
        bool forceOverwrite = false,
        CancellationToken ct = default)
    {
        if (!File.Exists(DatabasePath))
        {
            return new SyncOperationResult(false, false, "Local budget.db does not exist yet.");
        }

        var state = await stateStore.LoadAsync(ct);
        var (accessToken, authError) = await EnsureValidAccessTokenAsync(state, ct);
        if (string.IsNullOrEmpty(accessToken))
        {
            return new SyncOperationResult(false, false, authError ?? "Not connected to Google Drive. Connect in Settings first.");
        }

        SqliteConnection.ClearAllPools();
        var localMd5 = await ComputeMd5HexAsync(DatabasePath, ct);

        var folderId = await FindOrCreateFolderAsync(accessToken, ct);
        var remoteFile = await FindRemoteDbFileAsync(accessToken, folderId, ct);

        if (!forceOverwrite && remoteFile is not null &&
            !string.IsNullOrEmpty(state.LastKnownRemoteMd5) &&
            !string.IsNullOrEmpty(remoteFile.Md5Checksum) &&
            !string.Equals(remoteFile.Md5Checksum, state.LastKnownRemoteMd5, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(remoteFile.Md5Checksum, localMd5, StringComparison.OrdinalIgnoreCase))
        {
            return new SyncOperationResult(
                false,
                HasConflict: true,
                "Remote budget.db was updated on another device since your last sync.");
        }

        var fileBytes = await File.ReadAllBytesAsync(DatabasePath, ct);
        DriveFileMeta? uploaded;

        if (remoteFile is null)
        {
            var metadataJson = JsonSerializer.Serialize(new
            {
                name = RemoteDbFileName,
                parents = new[] { folderId }
            });

            using var multipart = new MultipartContent("related");
            var metaContent = new StringContent(metadataJson, Encoding.UTF8, "application/json");
            var mediaContent = new ByteArrayContent(fileBytes);
            mediaContent.Headers.ContentType = new MediaTypeHeaderValue("application/x-sqlite3");
            multipart.Add(metaContent);
            multipart.Add(mediaContent);

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{DriveUploadEndpoint}?uploadType=multipart&fields=id,md5Checksum");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            req.Content = multipart;

            using var resp = await httpClient.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new SyncOperationResult(false, false, $"Upload failed ({(int)resp.StatusCode}): {body}");
            }

            uploaded = JsonSerializer.Deserialize<DriveFileMeta>(body);
        }
        else
        {
            var mediaContent = new ByteArrayContent(fileBytes);
            mediaContent.Headers.ContentType = new MediaTypeHeaderValue("application/x-sqlite3");

            using var req = new HttpRequestMessage(
                new HttpMethod("PATCH"),
                $"{DriveUploadEndpoint}/{Uri.EscapeDataString(remoteFile.Id)}?uploadType=media&fields=id,md5Checksum");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            req.Content = mediaContent;

            using var resp = await httpClient.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new SyncOperationResult(false, false, $"Update failed ({(int)resp.StatusCode}): {body}");
            }

            uploaded = JsonSerializer.Deserialize<DriveFileMeta>(body);
        }

        state.RemoteFileId = uploaded?.Id ?? remoteFile?.Id;
        state.LastKnownRemoteMd5 = uploaded?.Md5Checksum ?? localMd5;
        state.LastSyncedUtc = DateTimeOffset.UtcNow;
        await stateStore.SaveAsync(state, ct);

        return new SyncOperationResult(true, false, $"Pushed local database to {RemoteDisplayName}.");
    }

    public Task<BackupFileInfo> CreateLocalBackupAsync(CancellationToken ct = default)
    {
        var backupDir = GetBackupDirectory();
        Directory.CreateDirectory(backupDir);

        SqliteConnection.ClearAllPools();
        var fileName = $"budget_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.db";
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

        if (!await HasValidSqliteHeaderAsync(backupFilePath, ct))
        {
            throw new InvalidDataException("Selected backup file is not a valid SQLite database.");
        }

        if (File.Exists(DatabasePath))
        {
            await CreateLocalBackupAsync(ct);
        }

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

    private async Task<(string? AccessToken, string? ErrorMessage)> EnsureValidAccessTokenAsync(SyncState state, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(state.ClientId) || string.IsNullOrWhiteSpace(state.RefreshToken))
        {
            return (null, "Not connected to Google Drive. Connect in Settings first.");
        }

        if (!string.IsNullOrWhiteSpace(state.AccessToken) &&
            state.AccessTokenExpiresUtc.HasValue &&
            state.AccessTokenExpiresUtc.Value > DateTimeOffset.UtcNow.AddMinutes(1))
        {
            return (state.AccessToken, null);
        }

        var form = new Dictionary<string, string>
        {
            ["client_id"] = state.ClientId,
            ["refresh_token"] = state.RefreshToken,
            ["grant_type"] = "refresh_token"
        };
        if (!string.IsNullOrWhiteSpace(state.ClientSecret))
        {
            form["client_secret"] = state.ClientSecret;
        }

        using var resp = await httpClient.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            OAuthErrorResponse? oauthErr = null;
            try
            {
                oauthErr = JsonSerializer.Deserialize<OAuthErrorResponse>(body);
            }
            catch
            {
                // Keep raw body fallback when response is not JSON.
            }

            if (string.Equals(oauthErr?.Error, "invalid_grant", StringComparison.OrdinalIgnoreCase))
            {
                state.AccessToken = null;
                state.RefreshToken = null;
                state.AccessTokenExpiresUtc = null;
                await stateStore.SaveAsync(state, ct);
                return (null, "Google Drive session expired or was revoked (invalid_grant). Click 'Connect Google Drive' to sign in again.");
            }

            var detail = oauthErr is not null && !string.IsNullOrWhiteSpace(oauthErr.Error)
                ? string.IsNullOrWhiteSpace(oauthErr.ErrorDescription)
                    ? oauthErr.Error
                    : $"{oauthErr.Error}: {oauthErr.ErrorDescription}"
                : body;

            return (null, $"Failed to refresh Google Drive token ({(int)resp.StatusCode}): {detail}");
        }

        var token = JsonSerializer.Deserialize<TokenResponse>(body);
        if (token is null || string.IsNullOrWhiteSpace(token.AccessToken))
        {
            return (null, "Google returned an empty access token while refreshing.");
        }

        state.AccessToken = token.AccessToken;
        state.AccessTokenExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn - 60));
        await stateStore.SaveAsync(state, ct);
        return (state.AccessToken, null);
    }

    private async Task<string?> FindFolderAsync(string accessToken, CancellationToken ct)
    {
        var q = $"name = '{FolderName}' and mimeType = 'application/vnd.google-apps.folder' and trashed = false";
        var url = $"{DriveFilesEndpoint}?q={Uri.EscapeDataString(q)}&fields=files(id,name)&pageSize=1";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await httpClient.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        var list = JsonSerializer.Deserialize<DriveFileListResponse>(body);
        return list?.Files?.FirstOrDefault()?.Id;
    }

    private async Task<string> FindOrCreateFolderAsync(string accessToken, CancellationToken ct)
    {
        var existing = await FindFolderAsync(accessToken, ct);
        if (!string.IsNullOrEmpty(existing))
        {
            return existing;
        }

        var metadata = JsonSerializer.Serialize(new
        {
            name = FolderName,
            mimeType = "application/vnd.google-apps.folder"
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{DriveFilesEndpoint}?fields=id");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Content = new StringContent(metadata, Encoding.UTF8, "application/json");

        using var resp = await httpClient.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct);
        var created = JsonSerializer.Deserialize<DriveFileMeta>(body);
        return created?.Id ?? throw new InvalidOperationException("Failed to create BudgetApp folder on Google Drive.");
    }

    private async Task<DriveFileMeta?> FindRemoteDbFileAsync(string accessToken, string folderId, CancellationToken ct)
    {
        var q = $"name = '{RemoteDbFileName}' and '{folderId}' in parents and trashed = false";
        var url = $"{DriveFilesEndpoint}?q={Uri.EscapeDataString(q)}&fields=files(id,name,md5Checksum,modifiedTime)&pageSize=1";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await httpClient.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        var list = JsonSerializer.Deserialize<DriveFileListResponse>(body);
        return list?.Files?.FirstOrDefault();
    }

    private static async Task<bool> HasValidSqliteHeaderAsync(string filePath, CancellationToken ct)
    {
        await using var fs = File.OpenRead(filePath);
        if (fs.Length < SqliteHeader.Length)
        {
            return false;
        }

        var buffer = new byte[SqliteHeader.Length];
        var read = await fs.ReadAsync(buffer, ct);
        return read == SqliteHeader.Length && buffer.AsSpan().SequenceEqual(SqliteHeader);
    }

    private static async Task<string> ComputeMd5HexAsync(string filePath, CancellationToken ct)
    {
        await using var fs = File.OpenRead(filePath);
        var hash = await MD5.HashDataAsync(fs, ct);
        return Convert.ToHexStringLower(hash);
    }

    private static string GenerateCodeVerifier() => GenerateRandomToken(32);

    private static string GenerateRandomToken(int byteCount)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Base64UrlEncode(bytes);
    }

    private static string ComputeS256Challenge(string verifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return Base64UrlEncode(hash);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string BuildQueryString(Dictionary<string, string> parameters) =>
        string.Join("&", parameters.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }
    }

    private sealed class OAuthErrorResponse
    {
        [JsonPropertyName("error")]
        public string? Error { get; set; }

        [JsonPropertyName("error_description")]
        public string? ErrorDescription { get; set; }
    }

    private sealed class DriveFileListResponse
    {
        [JsonPropertyName("files")]
        public List<DriveFileMeta>? Files { get; set; }
    }

    private sealed class DriveFileMeta
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("md5Checksum")]
        public string? Md5Checksum { get; set; }

        [JsonPropertyName("modifiedTime")]
        public string? ModifiedTime { get; set; }
    }
}
