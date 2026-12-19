using BudgetApp.Core.Models;

namespace BudgetApp.Core.Services;

public class ReimbursementCalculator
{
    public decimal GetEffectiveAmount(ReimbursementItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.Children is { Count: > 0 })
        {
            var activeChildren = item.Children.Where(c => c.IsActive).ToList();
            if (activeChildren.Count > 0)
            {
                return activeChildren.Sum(GetEffectiveAmount);
            }
        }

        return item.Amount;
    }

    public decimal GetGroupTotal(ReimbursementGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);

        return group.Items
            .Where(i => i.IsActive && !i.ParentItemId.HasValue)
            .Sum(GetEffectiveAmount);
    }

    public decimal GetTotalForTargetAccount(IEnumerable<ReimbursementItem> items, int targetAccountId)
    {
        ArgumentNullException.ThrowIfNull(items);

        return items
            .Where(i => i.IsActive && !i.ParentItemId.HasValue && i.TargetAccountId == targetAccountId)
            .Sum(GetEffectiveAmount);
    }
}
