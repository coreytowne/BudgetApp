using BudgetApp.Core.Data;
using BudgetApp.Core.Models;
using BudgetApp.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Core.Tests;

public sealed class ReimbursementAndCreditCardDataServiceTests : IDisposable
{
    private readonly string _tempDbPath;
    private readonly TempSqliteDbContextFactory _factory;
    private readonly CashFlowDataService _cashFlowService;
    private readonly ReimbursementDataService _reimbService;
    private readonly CreditCardDataService _cardService;

    public ReimbursementAndCreditCardDataServiceTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"budget_p3_test_{Guid.NewGuid():N}.db");
        _factory = new TempSqliteDbContextFactory(_tempDbPath);

        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();

        _cashFlowService = new CashFlowDataService(_factory, new CashFlowProjectionService());
        _reimbService = new ReimbursementDataService(_factory, new ReimbursementCalculator());
        _cardService = new CreditCardDataService(_factory, _reimbService, new CreditCardStatementCalculator());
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
    public async Task EnsureDefaultGroups_CreatesOnceAndReuses()
    {
        var first = await _reimbService.EnsureDefaultGroupsAsync();
        var second = await _reimbService.EnsureDefaultGroupsAsync();

        Assert.Equal(2, first.Count);
        Assert.Equal(first.Select(g => g.Id), second.Select(g => g.Id));
        Assert.Contains(first, g => g.Name == "Spouse Reimbursements");
        Assert.Contains(first, g => g.Name == "Family Cell & Insurance");
    }

    [Fact]
    public async Task UpsertItemAndChildren_RollsUpEffectiveAmountAndDeletesCleanly()
    {
        var groups = await _reimbService.EnsureDefaultGroupsAsync();
        var spouseGroup = groups[0];

        var parent = await _reimbService.UpsertItemAsync(new ReimbursementItem
        {
            GroupId = spouseGroup.Id,
            Description = "Auto Insurance",
            Amount = 0m,
            IsActive = true
        });

        await _reimbService.UpsertItemAsync(new ReimbursementItem
        {
            GroupId = spouseGroup.Id,
            ParentItemId = parent.Id,
            Description = "Truck",
            Amount = 100.25m,
            IsActive = true
        });

        await _reimbService.UpsertItemAsync(new ReimbursementItem
        {
            GroupId = spouseGroup.Id,
            ParentItemId = parent.Id,
            Description = "Sedan",
            Amount = 149.75m,
            IsActive = true
        });

        var view = await _reimbService.GetGroupViewAsync(spouseGroup.Id, 2026, 12);
        var itemView = Assert.Single(view.Items);
        Assert.Equal(250.00m, itemView.EffectiveAmount);
        Assert.Equal(250.00m, view.GroupTotal);
        Assert.Equal(2, itemView.Children.Count);

        await _reimbService.DeleteItemAsync(parent.Id);
        var afterDelete = await _reimbService.GetGroupViewAsync(spouseGroup.Id, 2026, 12);
        Assert.Empty(afterDelete.Items);
        Assert.Equal(0m, afterDelete.GroupTotal);
    }

    [Fact]
    public async Task ToggleMonthlyPaid_PersistsPerMonthStatus()
    {
        var groups = await _reimbService.EnsureDefaultGroupsAsync();
        var item = await _reimbService.UpsertItemAsync(new ReimbursementItem
        {
            GroupId = groups[1].Id,
            PersonName = "Alex",
            Description = "Cell Phone",
            Amount = 45.00m,
            IsActive = true
        });

        await _reimbService.ToggleMonthlyPaidAsync(item.Id, 2026, 12, 45.00m);

        var decView = await _reimbService.GetGroupViewAsync(groups[1].Id, 2026, 12);
        Assert.True(decView.Items[0].IsPaid);
        Assert.Equal(45.00m, decView.PaidTotal);
        Assert.Equal(0m, decView.UnpaidTotal);

        var janView = await _reimbService.GetGroupViewAsync(groups[1].Id, 2027, 1);
        Assert.False(janView.Items[0].IsPaid);
        Assert.Equal(0m, janView.PaidTotal);
        Assert.Equal(45.00m, janView.UnpaidTotal);
    }

    [Fact]
    public async Task CreditCardMonthView_AutoLinksReimbursementsTargetingCard()
    {
        var groups = await _reimbService.EnsureDefaultGroupsAsync();
        var card = await _cardService.UpsertCreditCardAsync(new Account
        {
            Name = "Rewards CC",
            Apr = 24.99m,
            DueDayOfMonth = 15,
            IsActive = true
        });

        await _reimbService.UpsertItemAsync(new ReimbursementItem
        {
            GroupId = groups[0].Id,
            Description = "Streaming",
            Amount = 50.00m,
            TargetAccountId = card.Id,
            IsActive = true
        });

        var ins = await _reimbService.UpsertItemAsync(new ReimbursementItem
        {
            GroupId = groups[0].Id,
            Description = "Insurance",
            Amount = 0m,
            TargetAccountId = card.Id,
            IsActive = true
        });
        await _reimbService.UpsertItemAsync(new ReimbursementItem
        {
            GroupId = groups[0].Id,
            ParentItemId = ins.Id,
            Description = "Car 1",
            Amount = 150.00m,
            IsActive = true
        });

        await _cardService.UpsertStatementAsync(card.Id, 2026, 12, new DateOnly(2026, 12, 15), 500.00m, "Dec statement");

        var monthViews = await _cardService.GetMonthViewAsync(2026, 12);
        var cardView = Assert.Single(monthViews);
        Assert.Equal(200.00m, cardView.ReimbursementOffset.Total);
        Assert.Equal(2, cardView.ReimbursementOffset.Items.Count);
        Assert.Equal(300.00m, cardView.Summary.RemainingBalance);
    }

    [Fact]
    public async Task AddPayment_PostToCheckingCashFlow_CreatesSyncsAndDeletesLedgerEntry()
    {
        var checking = await _cashFlowService.EnsureDefaultCheckingAccountAsync();
        var today = DateOnly.FromDateTime(DateTime.Today);
        await _cashFlowService.UpdateStartingBalanceAsync(checking.Id, 1000m, today);

        var card = await _cardService.UpsertCreditCardAsync(new Account
        {
            Name = "Store CC",
            DueDayOfMonth = 20,
            IsActive = true
        });

        var stmt = await _cardService.UpsertStatementAsync(
            card.Id, today.Year, today.Month, today.AddDays(5), 400m, null);

        var payment = await _cardService.AddPaymentAsync(
            stmt.Id,
            today.AddDays(3),
            250m,
            "Mid-month payment",
            isCleared: false,
            postToCheckingCashFlow: true);

        var forecast1 = await _cashFlowService.GetForecastAsync(checking.Id, 30);
        var tx1 = Assert.Single(forecast1.Transactions);
        Assert.Equal(-250m, tx1.Amount);
        Assert.Equal(LedgerEntryStatus.Projected, tx1.Status);
        Assert.Equal(750m, forecast1.EndingBalance);

        await _cardService.TogglePaymentClearedAsync(payment.Id);
        var forecast2 = await _cashFlowService.GetForecastAsync(checking.Id, 30);
        Assert.Equal(LedgerEntryStatus.Cleared, Assert.Single(forecast2.Transactions).Status);

        await _cardService.DeletePaymentAsync(payment.Id);
        var forecast3 = await _cashFlowService.GetForecastAsync(checking.Id, 30);
        Assert.Empty(forecast3.Transactions);
        Assert.Equal(1000m, forecast3.EndingBalance);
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
