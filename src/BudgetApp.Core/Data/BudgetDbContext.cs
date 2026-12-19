using BudgetApp.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Core.Data;

public class BudgetDbContext(DbContextOptions<BudgetDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<RecurringItem> RecurringItems => Set<RecurringItem>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<ReimbursementGroup> ReimbursementGroups => Set<ReimbursementGroup>();
    public DbSet<ReimbursementItem> ReimbursementItems => Set<ReimbursementItem>();
    public DbSet<ReimbursementRecord> ReimbursementRecords => Set<ReimbursementRecord>();
    public DbSet<CreditCardStatement> CreditCardStatements => Set<CreditCardStatement>();
    public DbSet<CreditCardPayment> CreditCardPayments => Set<CreditCardPayment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Account>(entity =>
        {
            entity.Property(a => a.Name).HasMaxLength(100).IsRequired();
            entity.Property(a => a.StartingBalance).HasPrecision(18, 2);
            entity.Property(a => a.Apr).HasPrecision(18, 4);
        });

        modelBuilder.Entity<RecurringItem>(entity =>
        {
            entity.Property(r => r.Description).HasMaxLength(200).IsRequired();
            entity.Property(r => r.Category).HasMaxLength(100);
            entity.Property(r => r.Amount).HasPrecision(18, 2);
            entity.HasOne(r => r.Account)
                .WithMany(a => a.RecurringItems)
                .HasForeignKey(r => r.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LedgerEntry>(entity =>
        {
            entity.Property(l => l.Description).HasMaxLength(200).IsRequired();
            entity.Property(l => l.Amount).HasPrecision(18, 2);
            entity.HasIndex(l => new { l.AccountId, l.Date });
            entity.HasOne(l => l.Account)
                .WithMany(a => a.LedgerEntries)
                .HasForeignKey(l => l.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(l => l.RecurringItem)
                .WithMany()
                .HasForeignKey(l => l.RecurringItemId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ReimbursementGroup>(entity =>
        {
            entity.Property(g => g.Name).HasMaxLength(100).IsRequired();
        });

        modelBuilder.Entity<ReimbursementItem>(entity =>
        {
            entity.Property(i => i.Description).HasMaxLength(200).IsRequired();
            entity.Property(i => i.PersonName).HasMaxLength(100);
            entity.Property(i => i.Amount).HasPrecision(18, 2);
            entity.HasOne(i => i.Group)
                .WithMany(g => g.Items)
                .HasForeignKey(i => i.GroupId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(i => i.ParentItem)
                .WithMany(p => p.Children)
                .HasForeignKey(i => i.ParentItemId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(i => i.TargetAccount)
                .WithMany()
                .HasForeignKey(i => i.TargetAccountId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ReimbursementRecord>(entity =>
        {
            entity.Property(r => r.ExpectedAmount).HasPrecision(18, 2);
            entity.Property(r => r.PaidAmount).HasPrecision(18, 2);
            entity.HasIndex(r => new { r.ReimbursementItemId, r.Year, r.Month }).IsUnique();
            entity.HasOne(r => r.ReimbursementItem)
                .WithMany(i => i.Records)
                .HasForeignKey(r => r.ReimbursementItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CreditCardStatement>(entity =>
        {
            entity.Property(s => s.StatementBalance).HasPrecision(18, 2);
            entity.HasIndex(s => new { s.AccountId, s.StatementYear, s.StatementMonth }).IsUnique();
            entity.HasOne(s => s.Account)
                .WithMany(a => a.Statements)
                .HasForeignKey(s => s.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CreditCardPayment>(entity =>
        {
            entity.Property(p => p.Description).HasMaxLength(200).IsRequired();
            entity.Property(p => p.Amount).HasPrecision(18, 2);
            entity.HasOne(p => p.Statement)
                .WithMany(s => s.Payments)
                .HasForeignKey(p => p.StatementId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
