namespace BudgetApp.Core.Models;

public class CreditCardStatement
{
    public int Id { get; set; }
    public int AccountId { get; set; }
    public Account? Account { get; set; }
    public int StatementYear { get; set; }
    public int StatementMonth { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal StatementBalance { get; set; }
    public string? Notes { get; set; }

    public List<CreditCardPayment> Payments { get; set; } = [];
}

public class CreditCardPayment
{
    public int Id { get; set; }
    public int StatementId { get; set; }
    public CreditCardStatement? Statement { get; set; }
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public string Description { get; set; } = string.Empty;
    public bool IsReimbursementOffset { get; set; }
    public bool IsCleared { get; set; }
}
