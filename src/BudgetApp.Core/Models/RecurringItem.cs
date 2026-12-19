namespace BudgetApp.Core.Models;

public class RecurringItem
{
    public int Id { get; set; }
    public int AccountId { get; set; }
    public Account? Account { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public RecurrenceFrequency Frequency { get; set; }
    public int? DayOfMonth { get; set; }
    public int? MonthOfYear { get; set; }
    public DateOnly? AnchorDate { get; set; }
    public string? Category { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }
}
