using System.Net;
using System.Text;
using System.Text.Json;
using BudgetApp.Core.Services;

namespace BudgetApp.Core.Tests;

public sealed class GitHubAppUpdateServiceTests : IDisposable
{
    private readonly string _tempDir;

    public GitHubAppUpdateServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"budget_update_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CheckAndDownload_NewerVersion_DownloadsAndApplies()
    {
        var installer = new FakeInstaller("1.0.0", _tempDir);
        var payload = Encoding.UTF8.GetBytes("fake-zip-bytes");
        var handler = new FakeGitHubHandler(
            HttpStatusCode.OK,
            new
            {
                tag_name = "v1.2.0",
                body = "Bug fixes",
                html_url = "https://github.com/coreytowne/BudgetApp/releases/tag/v1.2.0",
                assets = new[]
                {
                    new
                    {
                        name = "BudgetApp-v1.2.0-win-x64.zip",
                        browser_download_url = "https://example.com/BudgetApp-v1.2.0-win-x64.zip"
                    },
                    new
                    {
                        name = "BudgetApp-v1.2.0-android.apk",
                        browser_download_url = "https://example.com/BudgetApp-v1.2.0-android.apk"
                    }
                }
            },
            payload);

        var service = new GitHubAppUpdateService("coreytowne", "BudgetApp", installer, new HttpClient(handler));

        await service.CheckAndDownloadAsync(userInitiated: false);

        Assert.Equal(UpdateState.ReadyToInstall, service.Status.State);
        Assert.Equal("1.2.0", service.Status.AvailableUpdate?.LatestVersion);
        Assert.Equal(1.0, service.Status.DownloadProgress);

        await service.ApplyUpdateAsync();

        Assert.Equal("1.2.0", installer.AppliedVersion);
        Assert.NotNull(installer.AppliedPath);
        Assert.True(File.Exists(installer.AppliedPath));
    }

    [Fact]
    public async Task CheckAndDownload_SameVersion_ReportsUpToDateWithoutDownloading()
    {
        var installer = new FakeInstaller("1.2.0", _tempDir);
        var handler = new FakeGitHubHandler(
            HttpStatusCode.OK,
            new
            {
                tag_name = "v1.2.0",
                assets = new[]
                {
                    new
                    {
                        name = "BudgetApp-v1.2.0-win-x64.zip",
                        browser_download_url = "https://example.com/BudgetApp-v1.2.0-win-x64.zip"
                    }
                }
            },
            []);

        var service = new GitHubAppUpdateService("coreytowne", "BudgetApp", installer, new HttpClient(handler));

        await service.CheckAndDownloadAsync(userInitiated: true);

        Assert.Equal(UpdateState.UpToDate, service.Status.State);
        Assert.False(handler.DownloadCalled);
    }

    [Fact]
    public async Task CheckAndDownload_NoReleases404_SilentOnBackgroundFriendlyOnManual()
    {
        var installer = new FakeInstaller("1.0.0", _tempDir);
        var handler = new FakeGitHubHandler(HttpStatusCode.NotFound, new { }, []);
        var service = new GitHubAppUpdateService("coreytowne", "BudgetApp", installer, new HttpClient(handler));

        await service.CheckAndDownloadAsync(userInitiated: false);
        Assert.Equal(UpdateState.Idle, service.Status.State);

        await service.CheckAndDownloadAsync(userInitiated: true);
        Assert.Equal(UpdateState.UpToDate, service.Status.State);
        Assert.Contains("No published releases", service.Status.Message, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeInstaller(string currentVersion, string stagingDir) : IPlatformUpdateInstaller
    {
        public string CurrentVersion => currentVersion;
        public string StagingDirectory => stagingDir;
        public string ApplyActionLabel => "Restart to update";
        public string? AppliedPath { get; private set; }
        public string? AppliedVersion { get; private set; }

        public bool MatchesAsset(string assetName) =>
            assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            && assetName.Contains("win-x64", StringComparison.OrdinalIgnoreCase);

        public Task ApplyDownloadedPackageAsync(string downloadedFilePath, string targetVersion, CancellationToken ct = default)
        {
            AppliedPath = downloadedFilePath;
            AppliedVersion = targetVersion;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGitHubHandler(HttpStatusCode apiStatus, object releasePayload, byte[] assetBytes) : HttpMessageHandler
    {
        public bool DownloadCalled { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            if (url.Contains("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(apiStatus)
                {
                    Content = new StringContent(JsonSerializer.Serialize(releasePayload), Encoding.UTF8, "application/json")
                });
            }

            DownloadCalled = true;
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(assetBytes)
            };
            resp.Content.Headers.ContentLength = assetBytes.Length;
            return Task.FromResult(resp);
        }
    }
}
