using BudgetApp.Core.Data;
using BudgetApp.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Core.Services;

public record ReimbursementItemView(
    ReimbursementItem Item,
    decimal EffectiveAmount,
    bool IsPaid,
    decimal PaidAmount,
    DateOnly? PaidDate,
    IReadOnlyList<ReimbursementItem> Children);

public record TargetAccountSubtotal(
    int AccountId,
    string AccountName,
    decimal Total);

public record PersonSubtotal(
    string PersonName,
    decimal Total,
    decimal PaidTotal,
    decimal UnpaidTotal);

public record ReimbursementGroupView(
    ReimbursementGroup Group,
    int Year,
    int Month,
    decimal GroupTotal,
    decimal PaidTotal,
    decimal UnpaidTotal,
    IReadOnlyList<ReimbursementItemView> Items,
    IReadOnlyList<TargetAccountSubtotal> TargetSubtotals,
    IReadOnlyList<PersonSubtotal> PersonSubtotals);

public record TargetAccountOffsetItem(
    int ItemId,
    string GroupName,
    string Description,
    decimal EffectiveAmount);

public record TargetAccountOffsetResult(
    int TargetAccountId,
    decimal Total,
    IReadOnlyList<TargetAccountOffsetItem> Items);

public class ReimbursementDataService(
    IDbContextFactory<BudgetDbContext> dbFactory,
    ReimbursementCalculator calculator)
{
    public async Task<List<ReimbursementGroup>> EnsureDefaultGroupsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        if (!await db.ReimbursementGroups.AnyAsync(ct))
        {
            db.ReimbursementGroups.AddRange(
                new ReimbursementGroup
                {
                    Name = "Spouse Reimbursements",
                    Description = "Recurring expenses reimbursed by spouse (bank or credit card).",
                    IsActive = true
                },
                new ReimbursementGroup
                {
                    Name = "Family Cell & Insurance",
                    Description = "Monthly cell phone and insurance reimbursements from family members.",
                    IsActive = true
                });
            await db.SaveChangesAsync(ct);
        }

        return await db.ReimbursementGroups
            .AsNoTracking()
            .Where(g => g.IsActive)
            .OrderBy(g => g.Id)
            .ToListAsync(ct);
    }

    public async Task<List<Account>> GetAvailableTargetAccountsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        return await db.Accounts
            .AsNoTracking()
            .Where(a => a.IsActive)
            .OrderBy(a => a.Type)
            .ThenBy(a => a.Name)
            .ToListAsync(ct);
    }

    public async Task<ReimbursementGroupView> GetGroupViewAsync(
        int groupId,
        int year,
        int month,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var group = await db.ReimbursementGroups
            .AsNoTracking()
            .FirstOrDefaultAsync(g => g.Id == groupId, ct)
            ?? throw new InvalidOperationException($"ReimbursementGroup {groupId} was not found.");

        var allItems = await db.ReimbursementItems
            .AsNoTracking()
            .Include(i => i.TargetAccount)
            .Where(i => i.GroupId == groupId)
            .OrderBy(i => i.DueDayOfMonth ?? 99)
            .ThenBy(i => i.PersonName ?? string.Empty)
            .ThenBy(i => i.Description)
            .ToListAsync(ct);

        var childrenByParent = allItems
            .Where(i => i.ParentItemId.HasValue)
            .GroupBy(i => i.ParentItemId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var topLevel = allItems.Where(i => !i.ParentItemId.HasValue).ToList();
        foreach (var item in topLevel)
        {
            item.Children = childrenByParent.TryGetValue(item.Id, out var kids) ? kids : [];
        }

        var topLevelIds = topLevel.Select(i => i.Id).ToList();
        var records = await db.ReimbursementRecords
            .AsNoTracking()
            .Where(r => r.Year == year && r.Month == month && topLevelIds.Contains(r.ReimbursementItemId))
            .ToListAsync(ct);

        var recordMap = records.ToDictionary(r => r.ReimbursementItemId);

        var itemViews = new List<ReimbursementItemView>(topLevel.Count);
        foreach (var item in topLevel)
        {
            var effective = calculator.GetEffectiveAmount(item);
            recordMap.TryGetValue(item.Id, out var rec);
            itemViews.Add(new ReimbursementItemView(
                item,
                effective,
                rec?.IsPaid ?? false,
                rec?.PaidAmount ?? 0m,
                rec?.PaidDate,
                item.Children));
        }

        var activeViews = itemViews.Where(v => v.Item.IsActive).ToList();
        var groupTotal = activeViews.Sum(v => v.EffectiveAmount);
        var paidTotal = activeViews.Where(v => v.IsPaid).Sum(v => v.EffectiveAmount);
        var unpaidTotal = groupTotal - paidTotal;

        var targetSubtotals = activeViews
            .Where(v => v.Item.TargetAccountId.HasValue && v.Item.TargetAccount is not null)
            .GroupBy(v => new { Id = v.Item.TargetAccountId!.Value, v.Item.TargetAccount!.Name })
            .Select(g => new TargetAccountSubtotal(g.Key.Id, g.Key.Name, g.Sum(v => v.EffectiveAmount)))
            .OrderBy(t => t.AccountName)
            .ToList();

        var personSubtotals = activeViews
            .Where(v => !string.IsNullOrWhiteSpace(v.Item.PersonName))
            .GroupBy(v => v.Item.PersonName!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var total = g.Sum(v => v.EffectiveAmount);
                var paid = g.Where(v => v.IsPaid).Sum(v => v.EffectiveAmount);
                return new PersonSubtotal(g.First().Item.PersonName!.Trim(), total, paid, total - paid);
            })
            .OrderBy(p => p.PersonName)
            .ToList();

        return new ReimbursementGroupView(
            group,
            year,
            month,
            groupTotal,
            paidTotal,
            unpaidTotal,
            itemViews,
            targetSubtotals,
            personSubtotals);
    }

    public async Task<ReimbursementGroup> UpsertGroupAsync(ReimbursementGroup group, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        if (group.Id == 0)
        {
            var entity = new ReimbursementGroup
            {
                Name = group.Name.Trim(),
                Description = string.IsNullOrWhiteSpace(group.Description) ? null : group.Description.Trim(),
                IsActive = group.IsActive
            };
            db.ReimbursementGroups.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        var existing = await db.ReimbursementGroups.FindAsync([group.Id], ct)
            ?? throw new InvalidOperationException($"ReimbursementGroup {group.Id} was not found.");

        existing.Name = group.Name.Trim();
        existing.Description = string.IsNullOrWhiteSpace(group.Description) ? null : group.Description.Trim();
        existing.IsActive = group.IsActive;
        await db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task<ReimbursementItem> UpsertItemAsync(ReimbursementItem item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        if (item.Id == 0)
        {
            var entity = new ReimbursementItem
            {
                GroupId = item.GroupId,
                ParentItemId = item.ParentItemId,
                PersonName = string.IsNullOrWhiteSpace(item.PersonName) ? null : item.PersonName.Trim(),
                Description = item.Description.Trim(),
                Amount = item.Amount,
                DueDayOfMonth = item.DueDayOfMonth,
                TargetAccountId = item.TargetAccountId,
                IsActive = item.IsActive
            };
            db.ReimbursementItems.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        var existing = await db.ReimbursementItems.FindAsync([item.Id], ct)
            ?? throw new InvalidOperationException($"ReimbursementItem {item.Id} was not found.");

        existing.PersonName = string.IsNullOrWhiteSpace(item.PersonName) ? null : item.PersonName.Trim();
        existing.Description = item.Description.Trim();
        existing.Amount = item.Amount;
        existing.DueDayOfMonth = item.DueDayOfMonth;
        existing.TargetAccountId = item.TargetAccountId;
        existing.IsActive = item.IsActive;
        await db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task DeleteItemAsync(int itemId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var children = await db.ReimbursementItems
            .Where(i => i.ParentItemId == itemId)
            .ToListAsync(ct);
        if (children.Count > 0)
        {
            db.ReimbursementItems.RemoveRange(children);
        }

        var item = await db.ReimbursementItems.FindAsync([itemId], ct);
        if (item is not null)
        {
            db.ReimbursementItems.Remove(item);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task ToggleMonthlyPaidAsync(
        int itemId,
        int year,
        int month,
        decimal expectedAmount,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var record = await db.ReimbursementRecords
            .FirstOrDefaultAsync(r => r.ReimbursementItemId == itemId && r.Year == year && r.Month == month, ct);

        if (record is null)
        {
            db.ReimbursementRecords.Add(new ReimbursementRecord
            {
                ReimbursementItemId = itemId,
                Year = year,
                Month = month,
                ExpectedAmount = expectedAmount,
                PaidAmount = expectedAmount,
                PaidDate = DateOnly.FromDateTime(DateTime.Today),
                IsPaid = true
            });
        }
        else
        {
            record.IsPaid = !record.IsPaid;
            record.ExpectedAmount = expectedAmount;
            record.PaidAmount = record.IsPaid ? expectedAmount : 0m;
            record.PaidDate = record.IsPaid ? DateOnly.FromDateTime(DateTime.Today) : null;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<TargetAccountOffsetResult> GetTargetAccountOffsetAsync(
        int targetAccountId,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var allActive = await db.ReimbursementItems
            .AsNoTracking()
            .Include(i => i.Group)
            .Where(i => i.IsActive)
            .ToListAsync(ct);

        var childrenByParent = allActive
            .Where(i => i.ParentItemId.HasValue)
            .GroupBy(i => i.ParentItemId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var matching = allActive
            .Where(i => !i.ParentItemId.HasValue && i.TargetAccountId == targetAccountId)
            .OrderBy(i => i.Group?.Name)
            .ThenBy(i => i.Description)
            .ToList();

        var offsetItems = new List<TargetAccountOffsetItem>(matching.Count);
        foreach (var item in matching)
        {
            item.Children = childrenByParent.TryGetValue(item.Id, out var kids) ? kids : [];
            var effective = calculator.GetEffectiveAmount(item);
            offsetItems.Add(new TargetAccountOffsetItem(
                item.Id,
                item.Group?.Name ?? "Reimbursements",
                item.Description,
                effective));
        }

        return new TargetAccountOffsetResult(
            targetAccountId,
            offsetItems.Sum(i => i.EffectiveAmount),
            offsetItems);
    }
}
