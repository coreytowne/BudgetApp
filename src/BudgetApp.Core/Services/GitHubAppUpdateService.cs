using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BudgetApp.Core.Services;

public sealed class GitHubAppUpdateService : IAppUpdateService
{
    private readonly string _repoOwner;
    private readonly string _repoName;
    private readonly IPlatformUpdateInstaller _installer;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string? _downloadedFilePath;

    public UpdateStatus Status { get; private set; }
    public event Action? StatusChanged;
    public string ApplyActionLabel => _installer.ApplyActionLabel;

    public GitHubAppUpdateService(
        string repoOwner,
        string repoName,
        IPlatformUpdateInstaller installer,
        HttpClient httpClient)
    {
        _repoOwner = repoOwner;
        _repoName = repoName;
        _installer = installer;
        _httpClient = httpClient;
        Status = new UpdateStatus(UpdateState.Idle, installer.CurrentVersion);
    }

    public async Task CheckAndDownloadAsync(bool userInitiated = false, CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct))
        {
            return;
        }

        try
        {
            if (_installer.IsManagedByStore)
            {
                SetStatus(userInitiated
                    ? new UpdateStatus(UpdateState.UpToDate, _installer.CurrentVersion, Message: "Updates are managed automatically by the Microsoft Store.")
                    : new UpdateStatus(UpdateState.Idle, _installer.CurrentVersion));
                return;
            }

            if (Status.State == UpdateState.ReadyToInstall && !userInitiated)
            {
                return;
            }

            SetStatus(new UpdateStatus(
                UpdateState.Checking,
                _installer.CurrentVersion,
                Message: "Checking for updates..."));

            var url = $"https://api.github.com/repos/{Uri.EscapeDataString(_repoOwner)}/{Uri.EscapeDataString(_repoName)}/releases/latest";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("BudgetApp", _installer.CurrentVersion));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await _httpClient.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                SetStatus(userInitiated
                    ? new UpdateStatus(UpdateState.UpToDate, _installer.CurrentVersion, Message: "No published releases found yet.")
                    : new UpdateStatus(UpdateState.Idle, _installer.CurrentVersion));
                return;
            }

            if (!resp.IsSuccessStatusCode)
            {
                SetStatus(userInitiated
                    ? new UpdateStatus(UpdateState.Error, _installer.CurrentVersion, Message: $"Update check failed ({(int)resp.StatusCode}).")
                    : new UpdateStatus(UpdateState.Idle, _installer.CurrentVersion));
                return;
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            var release = JsonSerializer.Deserialize<GitHubReleaseDto>(json);
            if (release is null || string.IsNullOrWhiteSpace(release.TagName))
            {
                SetStatus(userInitiated
                    ? new UpdateStatus(UpdateState.UpToDate, _installer.CurrentVersion, Message: "No published releases found yet.")
                    : new UpdateStatus(UpdateState.Idle, _installer.CurrentVersion));
                return;
            }

            var latestVersionStr = NormalizeVersionText(release.TagName);
            if (!TryParseSemVer(_installer.CurrentVersion, out var currentVer)
                || !TryParseSemVer(latestVersionStr, out var latestVer)
                || latestVer <= currentVer)
            {
                _downloadedFilePath = null;
                SetStatus(new UpdateStatus(
                    UpdateState.UpToDate,
                    _installer.CurrentVersion,
                    Message: $"You're up to date (v{_installer.CurrentVersion})."));
                return;
            }

            var asset = release.Assets?
                .FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Name)
                                     && !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl)
                                     && _installer.MatchesAsset(a.Name));

            var info = new AppUpdateInfo(
                CurrentVersion: _installer.CurrentVersion,
                LatestVersion: latestVersionStr,
                ReleaseNotes: release.Body,
                AssetName: asset?.Name,
                DownloadUrl: asset?.BrowserDownloadUrl,
                HtmlUrl: release.HtmlUrl);

            if (asset is null || string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl))
            {
                SetStatus(userInitiated
                    ? new UpdateStatus(
                        UpdateState.Error,
                        _installer.CurrentVersion,
                        info,
                        Message: $"Version v{latestVersionStr} is available, but no compatible installer asset was found.")
                    : new UpdateStatus(UpdateState.Idle, _installer.CurrentVersion));
                return;
            }

            var stagingDir = _installer.StagingDirectory;
            Directory.CreateDirectory(stagingDir);
            var targetPath = Path.Combine(stagingDir, asset.Name!);

            if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
            {
                _downloadedFilePath = targetPath;
                SetStatus(new UpdateStatus(
                    UpdateState.ReadyToInstall,
                    _installer.CurrentVersion,
                    info,
                    DownloadProgress: 1.0,
                    Message: $"Update v{latestVersionStr} is ready to install."));
                return;
            }

            SetStatus(new UpdateStatus(
                UpdateState.Downloading,
                _installer.CurrentVersion,
                info,
                DownloadProgress: 0.0,
                Message: $"Downloading v{latestVersionStr}..."));

            var tempPath = targetPath + ".tmp";
            try
            {
                using var dlReq = new HttpRequestMessage(HttpMethod.Get, asset.BrowserDownloadUrl);
                dlReq.Headers.UserAgent.Add(new ProductInfoHeaderValue("BudgetApp", _installer.CurrentVersion));

                using var dlResp = await _httpClient.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, ct);
                dlResp.EnsureSuccessStatusCode();

                var totalBytes = dlResp.Content.Headers.ContentLength;
                await using (var source = await dlResp.Content.ReadAsStreamAsync(ct))
                await using (var dest = File.Create(tempPath))
                {
                    var buffer = new byte[81920];
                    long downloaded = 0;
                    int read;
                    var lastReportedPct = -1;

                    while ((read = await source.ReadAsync(buffer, ct)) > 0)
                    {
                        await dest.WriteAsync(buffer.AsMemory(0, read), ct);
                        downloaded += read;

                        if (totalBytes.HasValue && totalBytes.Value > 0)
                        {
                            var progress = Math.Clamp((double)downloaded / totalBytes.Value, 0.0, 1.0);
                            var pct = (int)(progress * 100);
                            if (pct >= lastReportedPct + 5 || pct == 100)
                            {
                                lastReportedPct = pct;
                                SetStatus(new UpdateStatus(
                                    UpdateState.Downloading,
                                    _installer.CurrentVersion,
                                    info,
                                    DownloadProgress: progress,
                                    Message: $"Downloading v{latestVersionStr}... {pct}%"));
                            }
                        }
                    }
                }

                File.Move(tempPath, targetPath, overwrite: true);
                _downloadedFilePath = targetPath;

                SetStatus(new UpdateStatus(
                    UpdateState.ReadyToInstall,
                    _installer.CurrentVersion,
                    info,
                    DownloadProgress: 1.0,
                    Message: $"Update v{latestVersionStr} is ready to install."));
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            SetStatus(userInitiated
                ? new UpdateStatus(UpdateState.Error, _installer.CurrentVersion, Message: $"Update failed: {ex.Message}")
                : new UpdateStatus(UpdateState.Idle, _installer.CurrentVersion));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ApplyUpdateAsync(CancellationToken ct = default)
    {
        var update = Status.AvailableUpdate;
        if (Status.State != UpdateState.ReadyToInstall
            || update is null
            || string.IsNullOrWhiteSpace(_downloadedFilePath)
            || !File.Exists(_downloadedFilePath))
        {
            SetStatus(new UpdateStatus(
                UpdateState.Error,
                _installer.CurrentVersion,
                update,
                Message: "Downloaded update package is missing. Please check for updates again."));
            return;
        }

        try
        {
            await _installer.ApplyDownloadedPackageAsync(_downloadedFilePath, update.LatestVersion, ct);
        }
        catch (Exception ex)
        {
            SetStatus(new UpdateStatus(
                UpdateState.Error,
                _installer.CurrentVersion,
                update,
                Message: $"Could not launch updater: {ex.Message}"));
        }
    }

    private void SetStatus(UpdateStatus status)
    {
        Status = status;
        StatusChanged?.Invoke();
    }

    private static string NormalizeVersionText(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var dashIdx = trimmed.IndexOf('-');
        if (dashIdx >= 0)
        {
            trimmed = trimmed[..dashIdx];
        }

        var plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0)
        {
            trimmed = trimmed[..plusIdx];
        }

        return trimmed;
    }

    internal static bool TryParseSemVer(string raw, out Version version)
    {
        version = new Version(0, 0, 0);
        var normalized = NormalizeVersionText(raw);
        if (!Version.TryParse(normalized, out var parsed) || parsed is null)
        {
            return false;
        }

        version = parsed.Build < 0
            ? new Version(parsed.Major, parsed.Minor, 0)
            : new Version(parsed.Major, parsed.Minor, parsed.Build);
        return true;
    }

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAssetDto>? Assets { get; set; }
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string? BrowserDownloadUrl { get; set; }
    }
}
