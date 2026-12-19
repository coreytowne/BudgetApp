# BudgetApp

A fast, high-density, cash-flow-first personal budget tracker built with **.NET 11 MAUI Blazor Hybrid**, **EF Core + SQLite**, and **Telerik UI for Blazor (`16.1.0`)**.

## Features
- **Cash Flow Forecast:** Rolling 30/60/90/180-day running balance ledger, Telerik balance curve chart, one-click Clear/Un-clear, inline overrides without duplicating recurring rules, Skip/Delete, and ad-hoc entries.
- **Recurring Bills & Income:** Bi-weekly paychecks, monthly bills (day-of-month clamping), and annual expenses.
- **Reimbursements:** Configurable groups (e.g., Spouse, Family Cell & Insurance), hierarchical sub-items (e.g., vehicles under insurance), per-month Paid tracking, per-person summaries, and target-account subtotals.
- **Credit Cards:** Monthly statement tracking, APR/due dates, auto-linked reimbursement offsets, planned/cleared payments, and optional posting directly into the Checking cash-flow ledger.
- **Google Drive Sync & Local Backups:** OAuth 2.0 + PKCE sync to `BudgetApp/budget.db` with MD5 conflict detection, SQLite header validation, and automatic pre-pull/pre-restore local backups.

## Solution Layout
- `src/BudgetApp.Core` — Domain models, EF Core SQLite `DbContext` (`journal_mode=DELETE`), projection & calculator services, and Google Drive sync service.
- `src/BudgetApp.UI` — Shared Razor Class Library using Telerik UI for Blazor (`16.1.0`).
- `src/BudgetApp.Maui` — Windows & Android MAUI Blazor Hybrid host.
- `tests/BudgetApp.Core.Tests` — xUnit tests for projection, calculators, data services, and Drive sync.

## Build & Test
```powershell
# Run unit tests
dotnet test tests/BudgetApp.Core.Tests/BudgetApp.Core.Tests.csproj

# Build Windows target
dotnet build src/BudgetApp.Maui/BudgetApp.Maui.csproj -f net11.0-windows10.0.19041.0

# Build Android target
dotnet build src/BudgetApp.Maui/BudgetApp.Maui.csproj -f net11.0-android `
  -p:AndroidSdkDirectory="C:\Program Files (x86)\Android\android-sdk" `
  -p:JavaSdkDirectory="C:\Program Files\Microsoft\jdk-17.0.21.103-hotspot"
```

## Google Drive Sync Setup
1. In Google Cloud Console, enable the **Google Drive API**.
2. Create an OAuth 2.0 Client ID:
   - **Windows:** *Desktop app*
   - **Android:** *Android* (`com.companyname.budgetapp.maui`)
3. Add the `https://www.googleapis.com/auth/drive.file` scope to your OAuth consent screen.
4. Open **Settings & Sync** in BudgetApp, paste your Client ID (and optional Client Secret), and click **Connect Google Drive**.
