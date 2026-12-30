using BudgetApp.Core.Models;

namespace BudgetApp.Core.Services;

public record ProjectedTransaction(
    DateOnly Date,
    decimal Amount,
    decimal RunningBalance,
    string Description,
    LedgerEntryStatus Status,
    int? RecurringItemId,
    DateOnly? OccurrenceDate,
    int? LedgerEntryId,
    bool IsOverride)
{
    public ProjectedTransaction()
        : this(default, 0m, 0m, string.Empty, LedgerEntryStatus.Projected, null, null, null, false)
    {
    }
}

public record CashFlowForecast(
    int AccountId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal StartingBalance,
    decimal EndingBalance,
    decimal LowestBalance,
    DateOnly LowestBalanceDate,
    decimal EstimatedMonthlyIncome,
    decimal EstimatedMonthlyExpenses,
    IReadOnlyList<ProjectedTransaction> Transactions);

public class CashFlowProjectionService
{
    public CashFlowForecast Project(
        Account account,
        IEnumerable<RecurringItem> recurringItems,
        IEnumerable<LedgerEntry> ledgerEntries,
        DateOnly forecastEndDate)
    {
        ArgumentNullException.ThrowIfNull(account);

        var startDate = account.StartingBalanceDate;
        if (forecastEndDate < startDate)
        {
            return new CashFlowForecast(
                account.Id,
                startDate,
                forecastEndDate,
                account.StartingBalance,
                account.StartingBalance,
                account.StartingBalance,
                startDate,
                0m,
                0m,
                []);
        }

        var accountRecurring = recurringItems
            .Where(r => r.AccountId == account.Id && r.IsActive)
            .ToList();

        var accountEntries = ledgerEntries
            .Where(l => l.AccountId == account.Id)
            .ToList();

        var overrides = accountEntries
            .Where(l => l.RecurringItemId.HasValue && l.OccurrenceDate.HasValue)
            .GroupBy(l => (l.RecurringItemId!.Value, l.OccurrenceDate!.Value))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.Id).First());

        var rawItems = new List<(DateOnly Date, decimal Amount, string Description, LedgerEntryStatus Status, int? RecurringItemId, DateOnly? OccurrenceDate, int? LedgerEntryId, bool IsOverride)>();
        var activeRecurringIds = accountRecurring.Select(r => r.Id).ToHashSet();
        var includedOverrideIds = new HashSet<int>();

        foreach (var rule in accountRecurring)
        {
            foreach (var occDate in ExpandOccurrences(rule, startDate, forecastEndDate))
            {
                if (overrides.TryGetValue((rule.Id, occDate), out var overrideEntry))
                {
                    if (overrideEntry.Status == LedgerEntryStatus.Skipped)
                    {
                        continue;
                    }

                    includedOverrideIds.Add(overrideEntry.Id);
                    if (overrideEntry.Date >= startDate && overrideEntry.Date <= forecastEndDate)
                    {
                        rawItems.Add((
                            overrideEntry.Date,
                            overrideEntry.Amount,
                            overrideEntry.Description,
                            overrideEntry.Status,
                            rule.Id,
                            occDate,
                            overrideEntry.Id,
                            true));
                    }
                }
                else
                {
                    rawItems.Add((
                        occDate,
                        rule.Amount,
                        rule.Description,
                        LedgerEntryStatus.Projected,
                        rule.Id,
                        occDate,
                        null,
                        false));
                }
            }
        }

        // Include active-rule override entries whose overridden Date falls inside [startDate, forecastEndDate]
        // even when their original OccurrenceDate was before startDate (e.g., after archiving cleared items).
        foreach (var entry in accountEntries.Where(l =>
            l.RecurringItemId.HasValue
            && activeRecurringIds.Contains(l.RecurringItemId.Value)
            && l.Status != LedgerEntryStatus.Skipped
            && !includedOverrideIds.Contains(l.Id)))
        {
            if (entry.Date >= startDate && entry.Date <= forecastEndDate)
            {
                rawItems.Add((
                    entry.Date,
                    entry.Amount,
                    entry.Description,
                    entry.Status,
                    entry.RecurringItemId,
                    entry.OccurrenceDate,
                    entry.Id,
                    true));
            }
        }

        // Add ad-hoc ledger entries (not tied to a recurring rule)
        foreach (var entry in accountEntries.Where(l => !l.RecurringItemId.HasValue && l.Status != LedgerEntryStatus.Skipped))
        {
            if (entry.Date >= startDate && entry.Date <= forecastEndDate)
            {
                rawItems.Add((
                    entry.Date,
                    entry.Amount,
                    entry.Description,
                    entry.Status,
                    null,
                    null,
                    entry.Id,
                    false));
            }
        }

        // Order chronologically; on the same day, deposits (> 0) before withdrawals (<= 0)
        var ordered = rawItems
            .OrderBy(i => i.Date)
            .ThenBy(i => i.Amount > 0m ? 0 : 1)
            .ThenByDescending(i => i.Amount)
            .ThenBy(i => i.Description, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var balance = account.StartingBalance;
        var lowestBalance = balance;
        var lowestBalanceDate = startDate;
        var transactions = new List<ProjectedTransaction>(ordered.Count);

        foreach (var item in ordered)
        {
            balance += item.Amount;
            if (balance < lowestBalance)
            {
                lowestBalance = balance;
                lowestBalanceDate = item.Date;
            }

            transactions.Add(new ProjectedTransaction(
                item.Date,
                item.Amount,
                balance,
                item.Description,
                item.Status,
                item.RecurringItemId,
                item.OccurrenceDate,
                item.LedgerEntryId,
                item.IsOverride));
        }

        var (monthlyIncome, monthlyExpenses) = EstimateMonthlyTotals(accountRecurring);

        return new CashFlowForecast(
            account.Id,
            startDate,
            forecastEndDate,
            account.StartingBalance,
            balance,
            lowestBalance,
            lowestBalanceDate,
            monthlyIncome,
            monthlyExpenses,
            transactions);
    }

    private static IEnumerable<DateOnly> ExpandOccurrences(RecurringItem rule, DateOnly startDate, DateOnly endDate)
    {
        switch (rule.Frequency)
        {
            case RecurrenceFrequency.BiWeekly:
            {
                if (!rule.AnchorDate.HasValue)
                {
                    yield break;
                }

                var current = rule.AnchorDate.Value;
                if (current < startDate)
                {
                    var daysDiff = startDate.DayNumber - current.DayNumber;
                    var steps = (daysDiff + 13) / 14;
                    current = current.AddDays(steps * 14);
                }
                else
                {
                    while (current.AddDays(-14) >= startDate)
                    {
                        current = current.AddDays(-14);
                    }
                }

                while (current <= endDate)
                {
                    if (current >= startDate)
                    {
                        yield return current;
                    }
                    current = current.AddDays(14);
                }
                break;
            }

            case RecurrenceFrequency.Monthly:
            {
                var targetDay = Math.Clamp(rule.DayOfMonth ?? rule.AnchorDate?.Day ?? 1, 1, 31);
                var year = startDate.Year;
                var month = startDate.Month;

                while (year < endDate.Year || (year == endDate.Year && month <= endDate.Month))
                {
                    var day = Math.Min(targetDay, DateTime.DaysInMonth(year, month));
                    var occ = new DateOnly(year, month, day);
                    if (occ >= startDate && occ <= endDate)
                    {
                        yield return occ;
                    }

                    month++;
                    if (month > 12)
                    {
                        month = 1;
                        year++;
                    }
                }
                break;
            }

            case RecurrenceFrequency.Annual:
            {
                var targetMonth = Math.Clamp(rule.MonthOfYear ?? rule.AnchorDate?.Month ?? 1, 1, 12);
                var targetDay = Math.Clamp(rule.DayOfMonth ?? rule.AnchorDate?.Day ?? 1, 1, 31);

                for (var year = startDate.Year; year <= endDate.Year; year++)
                {
                    var day = Math.Min(targetDay, DateTime.DaysInMonth(year, targetMonth));
                    var occ = new DateOnly(year, targetMonth, day);
                    if (occ >= startDate && occ <= endDate)
                    {
                        yield return occ;
                    }
                }
                break;
            }
        }
    }

    private static (decimal MonthlyIncome, decimal MonthlyExpenses) EstimateMonthlyTotals(IEnumerable<RecurringItem> rules)
    {
        decimal income = 0m;
        decimal expenses = 0m;

        foreach (var rule in rules)
        {
            var monthlyEquivalent = rule.Frequency switch
            {
                RecurrenceFrequency.BiWeekly => rule.Amount * 26m / 12m,
                RecurrenceFrequency.Monthly => rule.Amount,
                RecurrenceFrequency.Annual => rule.Amount / 12m,
                _ => 0m
            };

            if (monthlyEquivalent >= 0m)
            {
                income += monthlyEquivalent;
            }
            else
            {
                expenses += monthlyEquivalent;
            }
        }

        return (Math.Round(income, 2), Math.Round(expenses, 2));
    }
}
