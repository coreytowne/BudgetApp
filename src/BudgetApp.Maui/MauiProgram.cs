using BudgetApp.Core.Data;
using BudgetApp.Core.Services;
using BudgetApp.Maui.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
#if WINDOWS
using BudgetApp.Maui.WinUI;
using Microsoft.Maui.LifecycleEvents;
#endif

namespace BudgetApp.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            });

#if WINDOWS
        builder.ConfigureLifecycleEvents(events =>
        {
            events.AddWindows(windows =>
            {
                windows.OnWindowCreated(WindowStatePersistence.Attach);
            });
        });
#endif

        builder.Services.AddMauiBlazorWebView();

        var dbPath = Path.Combine(FileSystem.AppDataDirectory, "budget.db");
        builder.Services.AddSingleton<SqlitePragmaInterceptor>();
        builder.Services.AddDbContextFactory<BudgetDbContext>((sp, options) =>
        {
            options.UseSqlite($"Data Source={dbPath}")
                .AddInterceptors(sp.GetRequiredService<SqlitePragmaInterceptor>());
        });

        builder.Services.AddSingleton<CashFlowProjectionService>();
        builder.Services.AddSingleton<CashFlowDataService>();
        builder.Services.AddSingleton<ReimbursementCalculator>();
        builder.Services.AddSingleton<ReimbursementDataService>();
        builder.Services.AddSingleton<CreditCardStatementCalculator>();
        builder.Services.AddSingleton<CreditCardDataService>();
        builder.Services.AddSingleton<HttpClient>();
        builder.Services.AddSingleton<ISyncStateStore, MauiSyncStateStore>();
        builder.Services.AddSingleton<ISetupDeepLinkService, SetupDeepLinkService>();
        builder.Services.AddSingleton<IOAuthBrowserLauncher, MauiOAuthBrowserLauncher>();
        builder.Services.AddSingleton<IDatabaseSyncService>(sp => new GoogleDriveSyncService(
            dbPath,
            sp.GetRequiredService<ISyncStateStore>(),
            sp.GetRequiredService<IOAuthBrowserLauncher>(),
            sp.GetRequiredService<HttpClient>()));

        builder.Services.AddSingleton<IPlatformUpdateInstaller, MauiPlatformUpdateInstaller>();
        builder.Services.AddSingleton<IAppUpdateService>(sp => new GitHubAppUpdateService(
            "coreytowne",
            "BudgetApp",
            sp.GetRequiredService<IPlatformUpdateInstaller>(),
            sp.GetRequiredService<HttpClient>()));

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        var app = builder.Build();

        using (var scope = app.Services.CreateScope())
        {
            var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BudgetDbContext>>();
            using var db = dbFactory.CreateDbContext();
            db.Database.EnsureCreated();
        }

        return app;
    }
}
