using BudgetApp.Core.Data;
using BudgetApp.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Core.Services;

public class CashFlowDataService(
    IDbContextFactory<BudgetDbContext> dbFactory,
    CashFlowProjectionService projectionService)
{
    public async Task<Account> EnsureDefaultCheckingAccountAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var account = await db.Accounts
            .FirstOrDefaultAsync(a => a.Type == AccountType.Checking && a.IsActive, cancellationToken);

        if (account is not null)
        {
            return account;
        }

        account = new Account
        {
            Name = "Checking",
            Type = AccountType.Checking,
            StartingBalance = 0m,
            StartingBalanceDate = DateOnly.FromDateTime(DateTime.Today),
            IsActive = true
        };

        db.Accounts.Add(account);
        await db.SaveChangesAsync(cancellationToken);
        return account;
    }

    public async Task UpdateStartingBalanceAsync(
        int accountId,
        decimal startingBalance,
        DateOnly startingBalanceDate,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var account = await db.Accounts.FindAsync([accountId], cancellationToken)
            ?? throw new InvalidOperationException($"Account {accountId} was not found.");

        account.StartingBalance = startingBalance;
        account.StartingBalanceDate = startingBalanceDate;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<CashFlowForecast> GetForecastAsync(
        int accountId,
        int horizonDays = 60,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var account = await db.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken)
            ?? throw new InvalidOperationException($"Account {accountId} was not found.");

        var recurringItems = await db.RecurringItems
            .AsNoTracking()
            .Where(r => r.AccountId == accountId && r.IsActive)
            .ToListAsync(cancellationToken);

        var ledgerEntries = await db.LedgerEntries
            .AsNoTracking()
            .Where(l => l.AccountId == accountId)
            .ToListAsync(cancellationToken);

        var today = DateOnly.FromDateTime(DateTime.Today);
        var baseEnd = account.StartingBalanceDate > today ? account.StartingBalanceDate : today;
        var forecastEndDate = baseEnd.AddDays(Math.Max(1, horizonDays));

        return projectionService.Project(account, recurringItems, ledgerEntries, forecastEndDate);
    }

    public async Task ToggleClearedAsync(
        int accountId,
        ProjectedTransaction tx,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tx);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        if (tx.LedgerEntryId.HasValue)
        {
            var existing = await db.LedgerEntries.FindAsync([tx.LedgerEntryId.Value], cancellationToken);
            if (existing is not null)
            {
                existing.Status = existing.Status == LedgerEntryStatus.Cleared
                    ? LedgerEntryStatus.Projected
                    : LedgerEntryStatus.Cleared;
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
        }

        db.LedgerEntries.Add(new LedgerEntry
        {
            AccountId = accountId,
            RecurringItemId = tx.RecurringItemId,
            OccurrenceDate = tx.OccurrenceDate,
            Date = tx.Date,
            Amount = tx.Amount,
            Description = tx.Description,
            Status = tx.Status == LedgerEntryStatus.Cleared
                ? LedgerEntryStatus.Projected
                : LedgerEntryStatus.Cleared
        });

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveTransactionEditAsync(
        int accountId,
        ProjectedTransaction original,
        DateOnly newDate,
        decimal newAmount,
        string newDescription,
        LedgerEntryStatus newStatus,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(original);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var trimmedDescription = string.IsNullOrWhiteSpace(newDescription)
            ? original.Description
            : newDescription.Trim();

        if (original.LedgerEntryId.HasValue)
        {
            var existing = await db.LedgerEntries.FindAsync([original.LedgerEntryId.Value], cancellationToken);
            if (existing is not null)
            {
                existing.Date = newDate;
                existing.Amount = newAmount;
                existing.Description = trimmedDescription;
                existing.Status = newStatus;
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
        }

        db.LedgerEntries.Add(new LedgerEntry
        {
            AccountId = accountId,
            RecurringItemId = original.RecurringItemId,
            OccurrenceDate = original.OccurrenceDate,
            Date = newDate,
            Amount = newAmount,
            Description = trimmedDescription,
            Status = newStatus
        });

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SkipOrDeleteTransactionAsync(
        int accountId,
        ProjectedTransaction tx,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tx);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        if (tx.RecurringItemId.HasValue)
        {
            if (tx.LedgerEntryId.HasValue)
            {
                var existing = await db.LedgerEntries.FindAsync([tx.LedgerEntryId.Value], cancellationToken);
                if (existing is not null)
                {
                    existing.Status = LedgerEntryStatus.Skipped;
                    await db.SaveChangesAsync(cancellationToken);
                    return;
                }
            }

            db.LedgerEntries.Add(new LedgerEntry
            {
                AccountId = accountId,
                RecurringItemId = tx.RecurringItemId,
                OccurrenceDate = tx.OccurrenceDate,
                Date = tx.Date,
                Amount = tx.Amount,
                Description = tx.Description,
                Status = LedgerEntryStatus.Skipped
            });

            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        if (tx.LedgerEntryId.HasValue)
        {
            var adHoc = await db.LedgerEntries.FindAsync([tx.LedgerEntryId.Value], cancellationToken);
            if (adHoc is not null)
            {
                db.LedgerEntries.Remove(adHoc);
                await db.SaveChangesAsync(cancellationToken);
            }
        }
    }

    public async Task AddAdHocTransactionAsync(
        int accountId,
        DateOnly date,
        decimal amount,
        string description,
        LedgerEntryStatus status = LedgerEntryStatus.Projected,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        db.LedgerEntries.Add(new LedgerEntry
        {
            AccountId = accountId,
            Date = date,
            Amount = amount,
            Description = description.Trim(),
            Status = status
        });

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<RecurringItem>> GetRecurringItemsAsync(
        int accountId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        return await db.RecurringItems
            .AsNoTracking()
            .Where(r => r.AccountId == accountId)
            .OrderBy(r => r.Frequency)
            .ThenBy(r => r.MonthOfYear ?? 0)
            .ThenBy(r => r.DayOfMonth ?? 0)
            .ThenBy(r => r.Description)
            .ToListAsync(cancellationToken);
    }

    public async Task<RecurringItem> UpsertRecurringItemAsync(
        RecurringItem item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        if (item.Id == 0)
        {
            var entity = new RecurringItem
            {
                AccountId = item.AccountId,
                Description = item.Description.Trim(),
                Amount = item.Amount,
                Frequency = item.Frequency,
                DayOfMonth = item.DayOfMonth,
                MonthOfYear = item.MonthOfYear,
                AnchorDate = item.AnchorDate,
                Category = string.IsNullOrWhiteSpace(item.Category) ? null : item.Category.Trim(),
                IsActive = item.IsActive,
                Notes = string.IsNullOrWhiteSpace(item.Notes) ? null : item.Notes.Trim()
            };

            db.RecurringItems.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            return entity;
        }

        var existing = await db.RecurringItems.FindAsync([item.Id], cancellationToken)
            ?? throw new InvalidOperationException($"RecurringItem {item.Id} was not found.");

        existing.Description = item.Description.Trim();
        existing.Amount = item.Amount;
        existing.Frequency = item.Frequency;
        existing.DayOfMonth = item.DayOfMonth;
        existing.MonthOfYear = item.MonthOfYear;
        existing.AnchorDate = item.AnchorDate;
        existing.Category = string.IsNullOrWhiteSpace(item.Category) ? null : item.Category.Trim();
        existing.IsActive = item.IsActive;
        existing.Notes = string.IsNullOrWhiteSpace(item.Notes) ? null : item.Notes.Trim();

        await db.SaveChangesAsync(cancellationToken);
        return existing;
    }

    public async Task DeleteRecurringItemAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var existing = await db.RecurringItems.FindAsync([id], cancellationToken);
        if (existing is null)
        {
            return;
        }

        db.RecurringItems.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SeedSampleDataAsync(int checkingAccountId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var hasAny = await db.RecurringItems
            .AnyAsync(r => r.AccountId == checkingAccountId, cancellationToken);
        if (hasAny)
        {
            return;
        }

        var account = await db.Accounts.FindAsync([checkingAccountId], cancellationToken);
        if (account is null)
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        account.StartingBalance = 450m;
        account.StartingBalanceDate = today;

        var samples = new List<RecurringItem>
        {
            new()
            {
                AccountId = checkingAccountId,
                Description = "Paycheck",
                Category = "Income",
                Amount = 2000m,
                Frequency = RecurrenceFrequency.BiWeekly,
                AnchorDate = today.AddDays(3),
                IsActive = true
            },
            new()
            {
                AccountId = checkingAccountId,
                Description = "Mortgage",
                Category = "Housing",
                Amount = -1350m,
                Frequency = RecurrenceFrequency.Monthly,
                DayOfMonth = 1,
                IsActive = true
            },
            new()
            {
                AccountId = checkingAccountId,
                Description = "Auto Payment",
                Category = "Transport",
                Amount = -425m,
                Frequency = RecurrenceFrequency.Monthly,
                DayOfMonth = 10,
                IsActive = true
            },
            new()
            {
                AccountId = checkingAccountId,
                Description = "Utilities",
                Category = "Bills",
                Amount = -185m,
                Frequency = RecurrenceFrequency.Monthly,
                DayOfMonth = 15,
                IsActive = true
            },
            new()
            {
                AccountId = checkingAccountId,
                Description = "Phone Plan",
                Category = "Bills",
                Amount = -120m,
                Frequency = RecurrenceFrequency.Monthly,
                DayOfMonth = 18,
                IsActive = true
            },
            new()
            {
                AccountId = checkingAccountId,
                Description = "Gym Membership",
                Category = "Subscriptions",
                Amount = -35m,
                Frequency = RecurrenceFrequency.Monthly,
                DayOfMonth = 20,
                IsActive = true
            },
            new()
            {
                AccountId = checkingAccountId,
                Description = "Auto Insurance",
                Category = "Insurance",
                Amount = -210m,
                Frequency = RecurrenceFrequency.Monthly,
                DayOfMonth = 24,
                IsActive = true
            },
            new()
            {
                AccountId = checkingAccountId,
                Description = "Vehicle Registration",
                Category = "Annual",
                Amount = -140m,
                Frequency = RecurrenceFrequency.Annual,
                MonthOfYear = today.AddMonths(1).Month,
                DayOfMonth = 15,
                IsActive = true
            }
        };

        db.RecurringItems.AddRange(samples);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ArchiveClearedResult> ArchiveClearedBeforeAsync(
        int accountId,
        DateOnly cutoffDate,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var account = await db.Accounts.FindAsync([accountId], cancellationToken);
        if (account is null)
        {
            return new ArchiveClearedResult(false, 0, 0m, cutoffDate, "Account not found.");
        }

        if (cutoffDate <= account.StartingBalanceDate)
        {
            return new ArchiveClearedResult(
                false,
                0,
                account.StartingBalance,
                account.StartingBalanceDate,
                "Cutoff date must be after the current starting balance date.");
        }

        var recurringItems = await db.RecurringItems
            .AsNoTracking()
            .Where(r => r.AccountId == accountId)
            .ToListAsync(cancellationToken);

        var ledgerEntries = await db.LedgerEntries
            .AsNoTracking()
            .Where(l => l.AccountId == accountId)
            .ToListAsync(cancellationToken);

        var forecast = projectionService.Project(account, recurringItems, ledgerEntries, cutoffDate);
        var beforeCutoff = forecast.Transactions
            .Where(t => t.Date < cutoffDate)
            .ToList();

        if (beforeCutoff.Count == 0)
        {
            return new ArchiveClearedResult(
                false,
                0,
                account.StartingBalance,
                account.StartingBalanceDate,
                $"No transactions found before {cutoffDate:MM/dd/yyyy}.");
        }

        var uncleared = beforeCutoff.Count(t => t.Status != LedgerEntryStatus.Cleared);
        if (uncleared > 0)
        {
            return new ArchiveClearedResult(
                false,
                0,
                account.StartingBalance,
                account.StartingBalanceDate,
                $"Cannot archive: {uncleared} uncleared transaction(s) exist before {cutoffDate:MM/dd/yyyy}. Clear or skip them first, or choose an earlier date.");
        }

        var newStartingBalance = account.StartingBalance + beforeCutoff.Sum(t => t.Amount);
        account.StartingBalance = newStartingBalance;
        account.StartingBalanceDate = cutoffDate;

        await db.SaveChangesAsync(cancellationToken);

        return new ArchiveClearedResult(true, beforeCutoff.Count, newStartingBalance, cutoffDate, null);
    }

    public async Task<List<ArchivedTransaction>> GetArchivedHistoryAsync(
        int accountId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var account = await db.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);

        if (account is null)
        {
            return [];
        }

        var entries = await db.LedgerEntries
            .AsNoTracking()
            .Where(l => l.AccountId == accountId
                        && l.Status != LedgerEntryStatus.Skipped
                        && l.Date < account.StartingBalanceDate)
            .Select(l => new ArchivedTransaction(
                l.Id,
                l.Date,
                l.Description,
                l.Amount,
                l.Status,
                l.RecurringItemId.HasValue))
            .ToListAsync(cancellationToken);

        return entries
            .OrderByDescending(l => l.Date)
            .ThenBy(l => l.Amount > 0m ? 0 : 1)
            .ThenByDescending(l => l.Amount)
            .ThenBy(l => l.Description, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

public record ArchiveClearedResult(
    bool Success,
    int ArchivedCount,
    decimal NewStartingBalance,
    DateOnly NewStartingBalanceDate,
    string? ErrorMessage);

public record ArchivedTransaction(
    int Id,
    DateOnly Date,
    string Description,
    decimal Amount,
    LedgerEntryStatus Status,
    bool IsRecurring);
