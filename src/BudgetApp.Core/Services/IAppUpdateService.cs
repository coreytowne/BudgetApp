namespace BudgetApp.Core.Services;

public enum UpdateState
{
    Idle,
    Checking,
    Downloading,
    ReadyToInstall,
    UpToDate,
    Error
}

public sealed record AppUpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    string? ReleaseNotes,
    string? AssetName,
    string? DownloadUrl,
    string? HtmlUrl);

public sealed record UpdateStatus(
    UpdateState State,
    string CurrentVersion,
    AppUpdateInfo? AvailableUpdate = null,
    double DownloadProgress = 0.0,
    string? Message = null);

public interface IPlatformUpdateInstaller
{
    string CurrentVersion { get; }
    string StagingDirectory { get; }
    string ApplyActionLabel { get; }
    bool IsManagedByStore => false;
    bool MatchesAsset(string assetName);
    Task ApplyDownloadedPackageAsync(string downloadedFilePath, string targetVersion, CancellationToken ct = default);
}

public interface IAppUpdateService
{
    UpdateStatus Status { get; }
    event Action? StatusChanged;
    string ApplyActionLabel { get; }
    Task CheckAndDownloadAsync(bool userInitiated = false, CancellationToken ct = default);
    Task ApplyUpdateAsync(CancellationToken ct = default);
}
