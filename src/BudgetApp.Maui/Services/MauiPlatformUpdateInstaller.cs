using System.Diagnostics;
using System.IO.Compression;
using BudgetApp.Core.Services;

namespace BudgetApp.Maui.Services;

public sealed class MauiPlatformUpdateInstaller : IPlatformUpdateInstaller
{
    public string CurrentVersion => AppInfo.Current.VersionString;

    public string StagingDirectory => Path.Combine(FileSystem.CacheDirectory, "updates");

#if WINDOWS
    public string ApplyActionLabel => "Restart to update";

    public bool IsManagedByStore => IsPackagedMsix();

    private static bool IsPackagedMsix()
    {
        try
        {
            _ = Windows.ApplicationModel.Package.Current.Id;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public bool MatchesAsset(string assetName) =>
        assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
        && assetName.Contains("win-x64", StringComparison.OrdinalIgnoreCase);

    public Task ApplyDownloadedPackageAsync(string downloadedFilePath, string targetVersion, CancellationToken ct = default)
    {
        var extractDir = Path.Combine(StagingDirectory, $"extracted_{targetVersion}");
        if (Directory.Exists(extractDir))
        {
            Directory.Delete(extractDir, recursive: true);
        }

        Directory.CreateDirectory(extractDir);
        ZipFile.ExtractToDirectory(downloadedFilePath, extractDir, overwriteFiles: true);

        var sourceDir = extractDir;
        var exeName = "BudgetApp.Maui.exe";
        if (!File.Exists(Path.Combine(sourceDir, exeName)))
        {
            var subDirs = Directory.GetDirectories(extractDir);
            if (subDirs.Length == 1 && File.Exists(Path.Combine(subDirs[0], exeName)))
            {
                sourceDir = subDirs[0];
            }
            else
            {
                throw new InvalidOperationException($"Update package does not contain {exeName}.");
            }
        }

        var installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var scriptPath = Path.Combine(StagingDirectory, "apply-update.ps1");
        var currentPid = Environment.ProcessId;
        var exePath = Path.Combine(installDir, exeName);

        static string EscapePs(string s) => s.Replace("'", "''");

        var script = $$"""
            $pidToWait = {{currentPid}}
            $sourceDir = '{{EscapePs(sourceDir)}}'
            $installDir = '{{EscapePs(installDir)}}'
            $exePath = '{{EscapePs(exePath)}}'
            $stagingDir = '{{EscapePs(StagingDirectory)}}'

            for ($i = 0; $i -lt 60; $i++) {
                if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }
                Start-Sleep -Milliseconds 250
            }

            Start-Sleep -Milliseconds 300
            Copy-Item -Path (Join-Path $sourceDir '*') -Destination $installDir -Recurse -Force
            Start-Process -FilePath $exePath -WorkingDirectory $installDir

            Start-Sleep -Seconds 2
            Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
            """;

        File.WriteAllText(scriptPath, script);

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        Process.Start(psi);

        Application.Current?.Quit();
        Environment.Exit(0);
        return Task.CompletedTask;
    }
#elif ANDROID
    public string ApplyActionLabel => "Install update";

    public bool MatchesAsset(string assetName) =>
        assetName.EndsWith(".apk", StringComparison.OrdinalIgnoreCase);

    public Task ApplyDownloadedPackageAsync(string downloadedFilePath, string targetVersion, CancellationToken ct = default)
    {
        var context = Android.App.Application.Context;
        var javaFile = new Java.IO.File(downloadedFilePath);
        var authority = $"{context.PackageName}.fileprovider";
        var contentUri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, authority, javaFile)
            ?? throw new InvalidOperationException("Failed to create content URI for update APK.");

        var intent = new Android.Content.Intent(Android.Content.Intent.ActionView);
        intent.SetDataAndType(contentUri, "application/vnd.android.package-archive");
        intent.AddFlags(Android.Content.ActivityFlags.NewTask | Android.Content.ActivityFlags.GrantReadUriPermission);

        context.StartActivity(intent);
        return Task.CompletedTask;
    }
#else
    public string ApplyActionLabel => "Update";

    public bool MatchesAsset(string assetName) => false;

    public Task ApplyDownloadedPackageAsync(string downloadedFilePath, string targetVersion, CancellationToken ct = default) =>
        throw new PlatformNotSupportedException("Self-update is supported on Windows and Android.");
#endif
}
