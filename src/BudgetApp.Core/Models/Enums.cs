namespace BudgetApp.Core.Models;

public enum AccountType
{
    Checking = 0,
    CreditCard = 1
}

public enum RecurrenceFrequency
{
    BiWeekly = 0,
    Monthly = 1,
    Annual = 2
}

public enum LedgerEntryStatus
{
    Projected = 0,
    Cleared = 1,
    Skipped = 2
}
