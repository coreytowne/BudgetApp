using BudgetApp.Core.Data;
using BudgetApp.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Core.Tests;

public class BudgetDbContextTests
{
    [Fact]
    public async Task SqliteDb_RoundTripsEntities_AndUsesDeleteJournalMode()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"budget_test_{Guid.NewGuid():N}.db");
        try
        {
            var interceptor = new SqlitePragmaInterceptor();
            var options = new DbContextOptionsBuilder<BudgetDbContext>()
                .UseSqlite($"Data Source={tempDb}")
                .AddInterceptors(interceptor)
                .Options;

            await using (var db = new BudgetDbContext(options))
            {
                await db.Database.EnsureCreatedAsync();

                var checking = new Account
                {
                    Name = "Checking",
                    Type = AccountType.Checking,
                    StartingBalance = 147m,
                    StartingBalanceDate = new DateOnly(2026, 12, 10)
                };
                var vz = new Account
                {
                    Name = "Verizon CC",
                    Type = AccountType.CreditCard,
                    StartingBalance = 0m,
                    StartingBalanceDate = new DateOnly(2026, 12, 1),
                    Apr = 25.49m,
                    DueDayOfMonth = 15
                };
                db.Accounts.AddRange(checking, vz);
                await db.SaveChangesAsync();

                var group = new ReimbursementGroup { Name = "Wife" };
                db.ReimbursementGroups.Add(group);
                await db.SaveChangesAsync();

                var parent = new ReimbursementItem
                {
                    GroupId = group.Id,
                    Description = "insurance",
                    TargetAccountId = vz.Id
                };
                db.ReimbursementItems.Add(parent);
                await db.SaveChangesAsync();

                db.ReimbursementItems.Add(new ReimbursementItem
                {
                    GroupId = group.Id,
                    ParentItemId = parent.Id,
                    Description = "silverado",
                    Amount = 69.95m
                });
                await db.SaveChangesAsync();
            }

            await using (var verify = new BudgetDbContext(options))
            {
                var conn = verify.Database.GetDbConnection();
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode;";
                var journalMode = (await cmd.ExecuteScalarAsync())?.ToString();
                Assert.Equal("delete", journalMode, ignoreCase: true);

                var loadedParent = await verify.ReimbursementItems
                    .Include(i => i.Children)
                    .SingleAsync(i => i.Description == "insurance");
                Assert.Single(loadedParent.Children);
                Assert.Equal(69.95m, loadedParent.Children[0].Amount);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(tempDb))
            {
                File.Delete(tempDb);
            }
        }
    }
}
