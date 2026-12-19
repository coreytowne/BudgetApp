namespace BudgetApp.Core.Models;

public class ReimbursementGroup
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;

    public List<ReimbursementItem> Items { get; set; } = [];
}

public class ReimbursementItem
{
    public int Id { get; set; }
    public int GroupId { get; set; }
    public ReimbursementGroup? Group { get; set; }
    public int? ParentItemId { get; set; }
    public ReimbursementItem? ParentItem { get; set; }
    public List<ReimbursementItem> Children { get; set; } = [];
    public string? PersonName { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int? DueDayOfMonth { get; set; }
    public int? TargetAccountId { get; set; }
    public Account? TargetAccount { get; set; }
    public bool IsActive { get; set; } = true;

    public List<ReimbursementRecord> Records { get; set; } = [];
}

public class ReimbursementRecord
{
    public int Id { get; set; }
    public int ReimbursementItemId { get; set; }
    public ReimbursementItem? ReimbursementItem { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public decimal ExpectedAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public DateOnly? PaidDate { get; set; }
    public bool IsPaid { get; set; }
}
