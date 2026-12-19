using BudgetApp.Core.Models;
using BudgetApp.Core.Services;

namespace BudgetApp.Core.Tests;

public class ReimbursementAndCreditCardTests
{
    [Fact]
    public void ReimbursementCalculator_RollsUpVehiclesAndFiltersByTargetAccount()
    {
        var calc = new ReimbursementCalculator();
        var vzCardId = 2;

        var insurance = new ReimbursementItem
        {
            Id = 10, GroupId = 1, Description = "insurance", TargetAccountId = vzCardId, Amount = 0m,
            Children =
            [
                new ReimbursementItem { Id = 11, GroupId = 1, ParentItemId = 10, Description = "silverado", Amount = 69.95m },
                new ReimbursementItem { Id = 12, GroupId = 1, ParentItemId = 10, Description = "srx", Amount = 119.88m },
                new ReimbursementItem { Id = 13, GroupId = 1, ParentItemId = 10, Description = "nissan", Amount = 139.37m }
            ]
        };

        var items = new List<ReimbursementItem>
        {
            new() { Id = 1, GroupId = 1, Description = "xcel", Amount = 123.39m, TargetAccountId = 1 },
            new() { Id = 2, GroupId = 1, Description = "centerpoint", Amount = 75.35m, TargetAccountId = 1 },
            new() { Id = 3, GroupId = 1, Description = "hulu", Amount = 37.74m, TargetAccountId = vzCardId },
            new() { Id = 4, GroupId = 1, Description = "fidium", Amount = 53.15m, TargetAccountId = vzCardId },
            new() { Id = 5, GroupId = 1, Description = "netflix", Amount = 21.56m, TargetAccountId = vzCardId },
            new() { Id = 6, GroupId = 1, Description = "city", Amount = 86.20m, TargetAccountId = vzCardId },
            new() { Id = 7, GroupId = 1, Description = "verizon", Amount = 88.15m, TargetAccountId = vzCardId },
            new() { Id = 8, GroupId = 1, Description = "peacock", Amount = 21.56m, TargetAccountId = vzCardId },
            insurance
        };

        var group = new ReimbursementGroup { Id = 1, Name = "Wife", Items = items };

        Assert.Equal(329.20m, calc.GetEffectiveAmount(insurance));
        Assert.Equal(637.56m, calc.GetTotalForTargetAccount(items, vzCardId));
        Assert.Equal(836.30m, calc.GetGroupTotal(group));
    }

    [Fact]
    public void CreditCardStatementCalculator_ComputesOverpaymentRemainingBalance()
    {
        var calc = new CreditCardStatementCalculator();
        var statement = new CreditCardStatement
        {
            Id = 1,
            AccountId = 2,
            StatementYear = 2026,
            StatementMonth = 12,
            DueDate = new DateOnly(2026, 12, 15),
            StatementBalance = 1325.29m,
            Payments =
            [
                new CreditCardPayment { Id = 1, StatementId = 1, Date = new DateOnly(2026, 12, 2), Amount = -90.00m, Description = "Payment 1", IsCleared = true },
                new CreditCardPayment { Id = 2, StatementId = 1, Date = new DateOnly(2026, 12, 8), Amount = -237.68m, Description = "Payment 2", IsCleared = true },
                new CreditCardPayment { Id = 3, StatementId = 1, Date = new DateOnly(2026, 12, 11), Amount = -500.00m, Description = "Payment 3", IsCleared = false }
            ]
        };

        var summary = calc.Calculate(statement, autoReimbursementOffset: 637.56m);

        Assert.Equal(637.56m, summary.ReimbursementOffset);
        Assert.Equal(327.68m, summary.ClearedPayments);
        Assert.Equal(500.00m, summary.ScheduledPayments);
        Assert.Equal(-139.95m, summary.RemainingBalance);
    }
}
