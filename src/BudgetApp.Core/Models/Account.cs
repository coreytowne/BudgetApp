namespace BudgetApp.Core.Models;

public class Account
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public AccountType Type { get; set; }
    public decimal StartingBalance { get; set; }
    public DateOnly StartingBalanceDate { get; set; }
    public decimal? Apr { get; set; }
    public int? DueDayOfMonth { get; set; }
    public bool IsActive { get; set; } = true;

    public List<RecurringItem> RecurringItems { get; set; } = [];
    public List<LedgerEntry> LedgerEntries { get; set; } = [];
    public List<CreditCardStatement> Statements { get; set; } = [];
}
