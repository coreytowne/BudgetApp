namespace BudgetApp.Core.Models;

public class LedgerEntry
{
    public int Id { get; set; }
    public int AccountId { get; set; }
    public Account? Account { get; set; }
    public int? RecurringItemId { get; set; }
    public RecurringItem? RecurringItem { get; set; }
    public DateOnly? OccurrenceDate { get; set; }
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public string Description { get; set; } = string.Empty;
    public LedgerEntryStatus Status { get; set; } = LedgerEntryStatus.Projected;
    public int? CreditCardPaymentId { get; set; }
}
