using BudgetApp.Core.Data;
using BudgetApp.Core.Models;
using BudgetApp.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Core.Tests;

public sealed class CashFlowDataServiceTests : IDisposable
{
    private readonly string _tempDbPath;
    private readonly CashFlowDataService _service;

    public CashFlowDataServiceTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"budget_data_test_{Guid.NewGuid():N}.db");
        var factory = new TempSqliteDbContextFactory(_tempDbPath);

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();

        _service = new CashFlowDataService(factory, new CashFlowProjectionService());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_tempDbPath))
        {
            File.Delete(_tempDbPath);
        }
    }

    [Fact]
    public async Task EnsureDefaultCheckingAccount_CreatesOnceAndReuses()
    {
        var first = await _service.EnsureDefaultCheckingAccountAsync();
        var second = await _service.EnsureDefaultCheckingAccountAsync();

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(AccountType.Checking, first.Type);
        Assert.Equal("Checking", first.Name);
    }

    [Fact]
    public async Task ToggleCleared_CreatesOverrideAndTogglesWithoutDuplicating()
    {
        var account = await _service.EnsureDefaultCheckingAccountAsync();
        var start = DateOnly.FromDateTime(DateTime.Today);
        await _service.UpdateStartingBalanceAsync(account.Id, 1000m, start);

        await _service.UpsertRecurringItemAsync(new RecurringItem
        {
            AccountId = account.Id,
            Description = "Mortgage",
            Amount = -1200m,
            Frequency = RecurrenceFrequency.Monthly,
            DayOfMonth = start.AddDays(5).Day,
            IsActive = true
        });

        var forecast1 = await _service.GetForecastAsync(account.Id, 20);
        var mortgage = Assert.Single(forecast1.Transactions);
        Assert.Equal(LedgerEntryStatus.Projected, mortgage.Status);

        await _service.ToggleClearedAsync(account.Id, mortgage);
        var forecast2 = await _service.GetForecastAsync(account.Id, 20);
        var cleared = Assert.Single(forecast2.Transactions);
        Assert.Equal(LedgerEntryStatus.Cleared, cleared.Status);
        Assert.True(cleared.IsOverride);

        await _service.ToggleClearedAsync(account.Id, cleared);
        var forecast3 = await _service.GetForecastAsync(account.Id, 20);
        var reverted = Assert.Single(forecast3.Transactions);
        Assert.Equal(LedgerEntryStatus.Projected, reverted.Status);
    }

    [Fact]
    public async Task SaveTransactionEdit_PersistsOverrideAcrossReload()
    {
        var account = await _service.EnsureDefaultCheckingAccountAsync();
        var start = DateOnly.FromDateTime(DateTime.Today);
        await _service.UpdateStartingBalanceAsync(account.Id, 500m, start);

        await _service.UpsertRecurringItemAsync(new RecurringItem
        {
            AccountId = account.Id,
            Description = "Utilities",
            Amount = -150m,
            Frequency = RecurrenceFrequency.Monthly,
            DayOfMonth = start.AddDays(3).Day,
            IsActive = true
        });

        var before = await _service.GetForecastAsync(account.Id, 20);
        var original = Assert.Single(before.Transactions);

        var newDate = original.Date.AddDays(1);
        await _service.SaveTransactionEditAsync(
            account.Id,
            original,
            newDate,
            -175.50m,
            "Utilities (actual)",
            LedgerEntryStatus.Cleared);

        var after = await _service.GetForecastAsync(account.Id, 20);
        var updated = Assert.Single(after.Transactions);
        Assert.Equal(newDate, updated.Date);
        Assert.Equal(-175.50m, updated.Amount);
        Assert.Equal("Utilities (actual)", updated.Description);
        Assert.Equal(LedgerEntryStatus.Cleared, updated.Status);
        Assert.Equal(324.50m, after.EndingBalance);
    }

    [Fact]
    public async Task SkipOrDelete_SkipsRecurringAndDeletesAdHoc()
    {
        var account = await _service.EnsureDefaultCheckingAccountAsync();
        var start = DateOnly.FromDateTime(DateTime.Today);
        await _service.UpdateStartingBalanceAsync(account.Id, 500m, start);

        await _service.UpsertRecurringItemAsync(new RecurringItem
        {
            AccountId = account.Id,
            Description = "Gym",
            Amount = -35m,
            Frequency = RecurrenceFrequency.Monthly,
            DayOfMonth = start.AddDays(2).Day,
            IsActive = true
        });

        await _service.AddAdHocTransactionAsync(account.Id, start.AddDays(4), -50m, "One-off");

        var forecast1 = await _service.GetForecastAsync(account.Id, 20);
        Assert.Equal(2, forecast1.Transactions.Count);

        var gym = forecast1.Transactions.Single(t => t.Description == "Gym");
        var oneOff = forecast1.Transactions.Single(t => t.Description == "One-off");

        await _service.SkipOrDeleteTransactionAsync(account.Id, gym);
        await _service.SkipOrDeleteTransactionAsync(account.Id, oneOff);

        var forecast2 = await _service.GetForecastAsync(account.Id, 20);
        Assert.Empty(forecast2.Transactions);
        Assert.Equal(500m, forecast2.EndingBalance);
    }

    [Fact]
    public async Task UpsertAndDeleteRecurringItem_PersistsChanges()
    {
        var account = await _service.EnsureDefaultCheckingAccountAsync();

        var created = await _service.UpsertRecurringItemAsync(new RecurringItem
        {
            AccountId = account.Id,
            Description = "Phone",
            Category = "Bills",
            Amount = -80m,
            Frequency = RecurrenceFrequency.Monthly,
            DayOfMonth = 15,
            IsActive = true
        });

        Assert.True(created.Id > 0);

        created.Amount = -95m;
        created.Description = "Phone Plan";
        await _service.UpsertRecurringItemAsync(created);

        var loaded = await _service.GetRecurringItemsAsync(account.Id);
        var item = Assert.Single(loaded);
        Assert.Equal("Phone Plan", item.Description);
        Assert.Equal(-95m, item.Amount);

        await _service.DeleteRecurringItemAsync(item.Id);
        Assert.Empty(await _service.GetRecurringItemsAsync(account.Id));
    }

    [Fact]
    public async Task SeedSampleData_PopulatesForecastOnce()
    {
        var account = await _service.EnsureDefaultCheckingAccountAsync();

        await _service.SeedSampleDataAsync(account.Id);
        var itemsAfterFirst = await _service.GetRecurringItemsAsync(account.Id);
        Assert.Equal(8, itemsAfterFirst.Count);

        await _service.SeedSampleDataAsync(account.Id);
        var itemsAfterSecond = await _service.GetRecurringItemsAsync(account.Id);
        Assert.Equal(8, itemsAfterSecond.Count);

        var forecast = await _service.GetForecastAsync(account.Id, 60);
        Assert.Equal(450m, forecast.StartingBalance);
        Assert.NotEmpty(forecast.Transactions);
    }

    private sealed class TempSqliteDbContextFactory(string dbPath) : IDbContextFactory<BudgetDbContext>
    {
        private readonly DbContextOptions<BudgetDbContext> _options =
            new DbContextOptionsBuilder<BudgetDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .AddInterceptors(new SqlitePragmaInterceptor())
                .Options;

        public BudgetDbContext CreateDbContext() => new(_options);
    }
}
