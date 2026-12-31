using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using BudgetApp.Core.Services;

namespace BudgetApp.Maui;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter(
    [Intent.ActionView],
    Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = SetupDeepLinkService.SetupScheme,
    DataHost = SetupDeepLinkService.SetupHost)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        TryHandleSetupIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        TryHandleSetupIntent(intent);
    }

    private static void TryHandleSetupIntent(Intent? intent)
    {
        var data = intent?.DataString;
        if (string.IsNullOrWhiteSpace(data))
        {
            return;
        }

        IPlatformApplication.Current?.Services
            .GetService<ISetupDeepLinkService>()
            ?.HandleUri(data);
    }
}
