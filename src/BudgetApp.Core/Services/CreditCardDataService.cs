using BudgetApp.Core.Data;
using BudgetApp.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Core.Services;

public record CreditCardMonthView(
    Account Card,
    CreditCardStatement? Statement,
    CreditCardStatementSummary Summary,
    TargetAccountOffsetResult ReimbursementOffset,
    IReadOnlyList<CreditCardPayment> Payments);

public class CreditCardDataService(
    IDbContextFactory<BudgetDbContext> dbFactory,
    ReimbursementDataService reimbursementDataService,
    CreditCardStatementCalculator calculator)
{
    public async Task<List<Account>> GetCreditCardsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        return await db.Accounts
            .AsNoTracking()
            .Where(a => a.Type == AccountType.CreditCard && a.IsActive)
            .OrderBy(a => a.DueDayOfMonth ?? 99)
            .ThenBy(a => a.Name)
            .ToListAsync(ct);
    }

    public async Task<Account> UpsertCreditCardAsync(Account card, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        if (card.Id == 0)
        {
            var entity = new Account
            {
                Name = card.Name.Trim(),
                Type = AccountType.CreditCard,
                StartingBalance = 0m,
                StartingBalanceDate = DateOnly.FromDateTime(DateTime.Today),
                Apr = card.Apr,
                DueDayOfMonth = card.DueDayOfMonth,
                IsActive = card.IsActive
            };
            db.Accounts.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        var existing = await db.Accounts.FindAsync([card.Id], ct)
            ?? throw new InvalidOperationException($"Account {card.Id} was not found.");

        existing.Name = card.Name.Trim();
        existing.Apr = card.Apr;
        existing.DueDayOfMonth = card.DueDayOfMonth;
        existing.IsActive = card.IsActive;
        await db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task DeleteCreditCardAsync(int accountId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await db.Accounts.FindAsync([accountId], ct);
        if (existing is null)
        {
            return;
        }

        db.Accounts.Remove(existing);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<CreditCardMonthView>> GetMonthViewAsync(
        int year,
        int month,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var cards = await db.Accounts
            .AsNoTracking()
            .Where(a => a.Type == AccountType.CreditCard && a.IsActive)
            .OrderBy(a => a.DueDayOfMonth ?? 99)
            .ThenBy(a => a.Name)
            .ToListAsync(ct);

        var cardIds = cards.Select(c => c.Id).ToList();
        var statements = await db.CreditCardStatements
            .AsNoTracking()
            .Include(s => s.Payments)
            .Where(s => cardIds.Contains(s.AccountId) && s.StatementYear == year && s.StatementMonth == month)
            .ToListAsync(ct);

        var stmtMap = statements.ToDictionary(s => s.AccountId);

        var views = new List<CreditCardMonthView>(cards.Count);
        foreach (var card in cards)
        {
            var offset = await reimbursementDataService.GetTargetAccountOffsetAsync(card.Id, ct);
            stmtMap.TryGetValue(card.Id, out var statement);

            CreditCardStatementSummary summary;
            IReadOnlyList<CreditCardPayment> payments;

            if (statement is not null)
            {
                summary = calculator.Calculate(statement, offset.Total);
                payments = statement.Payments.OrderBy(p => p.Date).ThenBy(p => p.Id).ToList();
            }
            else
            {
                var defaultDay = Math.Min(card.DueDayOfMonth ?? 15, DateTime.DaysInMonth(year, month));
                var dueDate = new DateOnly(year, month, defaultDay);
                summary = new CreditCardStatementSummary(
                    StatementId: 0,
                    AccountId: card.Id,
                    Year: year,
                    Month: month,
                    DueDate: dueDate,
                    StatementBalance: 0m,
                    ReimbursementOffset: offset.Total,
                    ScheduledPayments: 0m,
                    ClearedPayments: 0m,
                    RemainingBalance: -offset.Total);
                payments = [];
            }

            views.Add(new CreditCardMonthView(card, statement, summary, offset, payments));
        }

        return views;
    }

    public async Task<CreditCardStatement> UpsertStatementAsync(
        int accountId,
        int year,
        int month,
        DateOnly dueDate,
        decimal statementBalance,
        string? notes,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var existing = await db.CreditCardStatements
            .FirstOrDefaultAsync(s => s.AccountId == accountId && s.StatementYear == year && s.StatementMonth == month, ct);

        if (existing is null)
        {
            existing = new CreditCardStatement
            {
                AccountId = accountId,
                StatementYear = year,
                StatementMonth = month,
                DueDate = dueDate,
                StatementBalance = statementBalance,
                Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()
            };
            db.CreditCardStatements.Add(existing);
        }
        else
        {
            existing.DueDate = dueDate;
            existing.StatementBalance = statementBalance;
            existing.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        }

        await db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task<CreditCardPayment> AddPaymentAsync(
        int statementId,
        DateOnly date,
        decimal amount,
        string description,
        bool isCleared,
        bool postToCheckingCashFlow = false,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var statement = await db.CreditCardStatements
            .Include(s => s.Account)
            .FirstOrDefaultAsync(s => s.Id == statementId, ct)
            ?? throw new InvalidOperationException($"CreditCardStatement {statementId} was not found.");

        var normalizedAmount = Math.Abs(amount);
        var trimmedDesc = string.IsNullOrWhiteSpace(description) ? "Card payment" : description.Trim();

        var payment = new CreditCardPayment
        {
            StatementId = statementId,
            Date = date,
            Amount = normalizedAmount,
            Description = trimmedDesc,
            IsReimbursementOffset = false,
            IsCleared = isCleared
        };

        db.CreditCardPayments.Add(payment);
        await db.SaveChangesAsync(ct);

        if (postToCheckingCashFlow)
        {
            var checking = await db.Accounts
                .FirstOrDefaultAsync(a => a.Type == AccountType.Checking && a.IsActive, ct);

            if (checking is not null)
            {
                var cardName = statement.Account?.Name ?? "Credit Card";
                db.LedgerEntries.Add(new LedgerEntry
                {
                    AccountId = checking.Id,
                    Date = date,
                    Amount = -normalizedAmount,
                    Description = $"{cardName} - {trimmedDesc}",
                    Status = isCleared ? LedgerEntryStatus.Cleared : LedgerEntryStatus.Projected,
                    CreditCardPaymentId = payment.Id
                });
                await db.SaveChangesAsync(ct);
            }
        }

        return payment;
    }

    public async Task TogglePaymentClearedAsync(int paymentId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var payment = await db.CreditCardPayments.FindAsync([paymentId], ct);
        if (payment is null)
        {
            return;
        }

        payment.IsCleared = !payment.IsCleared;

        var linkedEntries = await db.LedgerEntries
            .Where(l => l.CreditCardPaymentId == paymentId)
            .ToListAsync(ct);

        foreach (var entry in linkedEntries)
        {
            entry.Status = payment.IsCleared ? LedgerEntryStatus.Cleared : LedgerEntryStatus.Projected;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task DeletePaymentAsync(int paymentId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var linkedEntries = await db.LedgerEntries
            .Where(l => l.CreditCardPaymentId == paymentId)
            .ToListAsync(ct);
        if (linkedEntries.Count > 0)
        {
            db.LedgerEntries.RemoveRange(linkedEntries);
        }

        var payment = await db.CreditCardPayments.FindAsync([paymentId], ct);
        if (payment is not null)
        {
            db.CreditCardPayments.Remove(payment);
        }

        await db.SaveChangesAsync(ct);
    }
}
