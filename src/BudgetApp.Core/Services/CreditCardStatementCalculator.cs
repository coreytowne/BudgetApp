using BudgetApp.Core.Models;

namespace BudgetApp.Core.Services;

public record CreditCardStatementSummary(
    int StatementId,
    int AccountId,
    int Year,
    int Month,
    DateOnly DueDate,
    decimal StatementBalance,
    decimal ReimbursementOffset,
    decimal ScheduledPayments,
    decimal ClearedPayments,
    decimal RemainingBalance);

public class CreditCardStatementCalculator
{
    public CreditCardStatementSummary Calculate(CreditCardStatement statement, decimal autoReimbursementOffset = 0m)
    {
        ArgumentNullException.ThrowIfNull(statement);

        var payments = statement.Payments ?? [];
        var manualOffsets = payments
            .Where(p => p.IsReimbursementOffset)
            .Sum(p => Math.Abs(p.Amount));

        var totalOffset = autoReimbursementOffset + manualOffsets;

        var directPayments = payments.Where(p => !p.IsReimbursementOffset).ToList();
        var clearedPayments = directPayments.Where(p => p.IsCleared).Sum(p => Math.Abs(p.Amount));
        var scheduledPayments = directPayments.Where(p => !p.IsCleared).Sum(p => Math.Abs(p.Amount));

        var remaining = statement.StatementBalance - totalOffset - clearedPayments - scheduledPayments;

        return new CreditCardStatementSummary(
            statement.Id,
            statement.AccountId,
            statement.StatementYear,
            statement.StatementMonth,
            statement.DueDate,
            statement.StatementBalance,
            totalOffset,
            scheduledPayments,
            clearedPayments,
            remaining);
    }
}
