using BudgetApp.Core.Models;
using BudgetApp.Core.Services;

namespace BudgetApp.Core.Tests;

public class CashFlowProjectionServiceTests
{
    private readonly CashFlowProjectionService _service = new();

    private static Account CreateChecking(decimal balance, DateOnly startDate) => new()
    {
        Id = 1,
        Name = "Checking",
        Type = AccountType.Checking,
        StartingBalance = balance,
        StartingBalanceDate = startDate
    };

    [Fact]
    public void BiWeekly_AnchorBeforeStartDate_ExpandsCorrectly()
    {
        var account = CreateChecking(100m, new DateOnly(2026, 12, 10));
        var rule = new RecurringItem
        {
            Id = 1,
            AccountId = 1,
            Description = "Paycheck",
            Amount = 2175m,
            Frequency = RecurrenceFrequency.BiWeekly,
            AnchorDate = new DateOnly(2026, 11, 27) // +14 = Dec 11, Dec 25, Jan 8
        };

        var forecast = _service.Project(account, [rule], [], new DateOnly(2027, 1, 10));

        Assert.Equal(
            [new DateOnly(2026, 12, 11), new DateOnly(2026, 12, 25), new DateOnly(2027, 1, 8)],
            forecast.Transactions.Select(t => t.Date));
        Assert.Equal(100m + 3 * 2175m, forecast.EndingBalance);
    }

    [Fact]
    public void BiWeekly_AnchorAfterStartDate_StepsBackWithinRange()
    {
        var account = CreateChecking(0m, new DateOnly(2026, 12, 1));
        var rule = new RecurringItem
        {
            Id = 1,
            AccountId = 1,
            Description = "Paycheck",
            Amount = 2000m,
            Frequency = RecurrenceFrequency.BiWeekly,
            AnchorDate = new DateOnly(2026, 12, 25) // -14 = Dec 11
        };

        var forecast = _service.Project(account, [rule], [], new DateOnly(2026, 12, 31));

        Assert.Equal(
            [new DateOnly(2026, 12, 11), new DateOnly(2026, 12, 25)],
            forecast.Transactions.Select(t => t.Date));
    }

    [Fact]
    public void Monthly_Day31_ClampsToEndOfMonth()
    {
        var account = CreateChecking(1000m, new DateOnly(2024, 1, 1)); // leap year
        var rule = new RecurringItem
        {
            Id = 2,
            AccountId = 1,
            Description = "Month End Bill",
            Amount = -100m,
            Frequency = RecurrenceFrequency.Monthly,
            DayOfMonth = 31
        };

        var forecast = _service.Project(account, [rule], [], new DateOnly(2025, 3, 1));

        Assert.Contains(forecast.Transactions, t => t.Date == new DateOnly(2024, 2, 29));
        Assert.Contains(forecast.Transactions, t => t.Date == new DateOnly(2025, 2, 28));
    }

    [Fact]
    public void Annual_ExpandsAcrossYearBoundary()
    {
        var account = CreateChecking(500m, new DateOnly(2026, 12, 1));
        var rule = new RecurringItem
        {
            Id = 3,
            AccountId = 1,
            Description = "SXS Ins",
            Amount = -69.58m,
            Frequency = RecurrenceFrequency.Annual,
            MonthOfYear = 2,
            DayOfMonth = 21
        };

        var forecast = _service.Project(account, [rule], [], new DateOnly(2028, 3, 1));

        Assert.Equal(
            [new DateOnly(2027, 2, 21), new DateOnly(2028, 2, 21)],
            forecast.Transactions.Select(t => t.Date));
    }

    [Fact]
    public void SameDay_IncomeProcessedBeforeExpense_TracksLowestBalance()
    {
        var account = CreateChecking(100m, new DateOnly(2026, 12, 20));
        var rules = new[]
        {
            new RecurringItem
            {
                Id = 1, AccountId = 1, Description = "Paycheck", Amount = 2175m,
                Frequency = RecurrenceFrequency.BiWeekly, AnchorDate = new DateOnly(2026, 12, 25)
            },
            new RecurringItem
            {
                Id = 2, AccountId = 1, Description = "Mortgage", Amount = -1407m,
                Frequency = RecurrenceFrequency.Monthly, DayOfMonth = 25
            }
        };

        var forecast = _service.Project(account, rules, [], new DateOnly(2026, 12, 31));

        Assert.Equal(2, forecast.Transactions.Count);
        Assert.Equal("Paycheck", forecast.Transactions[0].Description);
        Assert.Equal(2275m, forecast.Transactions[0].RunningBalance);
        Assert.Equal("Mortgage", forecast.Transactions[1].Description);
        Assert.Equal(868m, forecast.Transactions[1].RunningBalance);
        Assert.Equal(100m, forecast.LowestBalance);
        Assert.Equal(new DateOnly(2026, 12, 20), forecast.LowestBalanceDate);
    }

    [Fact]
    public void LedgerOverrides_ClearedReplacesWithoutDuplicate_SkippedOmits()
    {
        var account = CreateChecking(500m, new DateOnly(2026, 12, 1));
        var rules = new[]
        {
            new RecurringItem
            {
                Id = 10, AccountId = 1, Description = "Sams Club", Amount = -400m,
                Frequency = RecurrenceFrequency.Monthly, DayOfMonth = 12
            },
            new RecurringItem
            {
                Id = 11, AccountId = 1, Description = "Kwik Trip", Amount = -25m,
                Frequency = RecurrenceFrequency.Monthly, DayOfMonth = 15
            }
        };

        var entries = new[]
        {
            new LedgerEntry
            {
                Id = 1, AccountId = 1, RecurringItemId = 10,
                OccurrenceDate = new DateOnly(2026, 12, 12),
                Date = new DateOnly(2026, 12, 11),
                Amount = -336m,
                Description = "samsclub",
                Status = LedgerEntryStatus.Cleared
            },
            new LedgerEntry
            {
                Id = 2, AccountId = 1, RecurringItemId = 11,
                OccurrenceDate = new DateOnly(2026, 12, 15),
                Date = new DateOnly(2026, 12, 15),
                Amount = -25m,
                Description = "Kwik Trip",
                Status = LedgerEntryStatus.Skipped
            },
            new LedgerEntry
            {
                Id = 3, AccountId = 1,
                Date = new DateOnly(2026, 12, 21),
                Amount = -350m,
                Description = "cash",
                Status = LedgerEntryStatus.Projected
            }
        };

        var forecast = _service.Project(account, rules, entries, new DateOnly(2026, 12, 31));

        Assert.Equal(2, forecast.Transactions.Count);
        Assert.Equal("samsclub", forecast.Transactions[0].Description);
        Assert.Equal(-336m, forecast.Transactions[0].Amount);
        Assert.Equal(LedgerEntryStatus.Cleared, forecast.Transactions[0].Status);
        Assert.True(forecast.Transactions[0].IsOverride);
        Assert.Equal("cash", forecast.Transactions[1].Description);
        Assert.Equal(500m - 336m - 350m, forecast.EndingBalance);
    }
}
