# Privacy Policy for BudgetApp

**Effective Date:** December 31, 2026

BudgetApp is a local-first personal budgeting application. Your privacy is important, and the app is designed so that your financial data remains under your control.

## 1. Data Storage (Local-First)
- All accounts, recurring items, ledger entries, reimbursements, and credit card records are stored **locally on your device** in a SQLite database (`budget.db`).
- BudgetApp does **not** operate any developer-hosted backend servers, cloud databases, analytics services, crash-reporting trackers, or advertising networks.

## 2. Optional Google Drive Sync
If you choose to connect your own Google Drive account in **Settings**:
- BudgetApp requests only the narrow Google Drive scope `https://www.googleapis.com/auth/drive.file`, which allows access solely to the app's own `BudgetApp/budget.db` file that it creates.
- OAuth tokens and your OAuth Client ID are stored locally on your device (`sync_state.json`) and are sent only directly to Google's official OAuth (`oauth2.googleapis.com`) and Drive (`www.googleapis.com`) APIs.
- BudgetApp does not read, collect, share, or sell any other files or information from your Google account.
- You can disconnect at any time from **Settings → Disconnect** (which clears your local tokens) or revoke access in your Google Account permissions.

## 3. App Updates
- **Unpackaged Windows / Android builds** periodically check the public GitHub Releases API (`https://api.github.com/repos/coreytowne/BudgetApp/releases/latest`) for newer versions. No personal or financial data is sent with this request.
- **Microsoft Store builds** receive updates exclusively through the Microsoft Store.

## 4. Children's Privacy
BudgetApp does not knowingly collect personal information from anyone, including children under 13.

## 5. Changes to This Policy
Updates to this privacy policy will be posted in this repository (`PRIVACY.md`) with an updated effective date.

## 6. Contact
If you have questions about this privacy policy, please open an issue at:
https://github.com/coreytowne/BudgetApp/issues
