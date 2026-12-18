# First real synthetic draft check — prepared, NOT RUN

Target is local `lpc:.\TANDIS_TEST` / `TandisWeb_Sandbox` only. Migrations 001–003 and 005 are installed; 004 is unnecessary and must remain unexecuted. API persistence settings stay disabled. No passwords are stored or accepted by this runner.

## Required approvals and order

1. A dedicated standard local Windows account `AMYR\TandisSandboxRunner` must be supplied/created separately. It was absent during preparation. Do not reuse Guest, a service identity, a Windows administrator or the existing SQL administrator. If creation is approved, enter its password through a secure local Windows prompt, never source/chat/command arguments. Confirm it has only normal-user membership and read/execute access to this runner's existing build outputs; approve any account/ACL changes separately.
2. Obtain separate approval for `GrantRunner.sql`: one Windows SQL login, matching user in this sandbox and membership in the existing `TandisSandboxDraftApplication` role. No server role membership or direct table permissions. Verify the effective token under the actual dedicated Windows account before data writes. Do not execute this script during preparation.
3. A trusted observer uses a read-only Windows-authenticated connection to this sandbox to record the complete CompanySettings SHA-256 and nullable NextInvoiceNumber before the test. Verify invoices/items/replacements/audits/status history/request tables are initially empty. Application writes must not use this observer/admin identity.
4. Obtain separate approval for ONE synthetic runner invocation under the dedicated Windows account. Launch normally as that user (not `runas /netonly`), using the built DLL and `--execute-synthetic`. Do not enable the API host or production configuration.
5. The runner checks Windows identity, exact local SQL target, Windows SQL authentication, non-sysadmin/non-owner context, required procedure EXEC and denied table permissions BEFORE saving. It calls the existing Core application/SQL adapter to save one fixed DEMO invoice, reopen it, repeat the same request key and reopen again. It expects revision 0, no invoice number, final amount 1320000 rials and identical complete content/metadata after retry. No UPDATE/issue action is included in this first test.
6. After success, one fresh read-only observer connection must verify unchanged CompanySettings fingerprint/nullable NextInvoiceNumber, exactly one invoice/item/DraftSaved audit/initial Draft history/request record, invoice revision 0, NULL invoice number, expected request key/actor and original file hashes. This observer check is required for overall PASS: the application identity deliberately cannot SELECT settings/audit tables directly.

Expected request UUID: `3207183c-8ef4-4708-bcdd-1550a34c0051`. Actor comes only from WindowsIdentity. Master CustomerId/ProductId/BankAccountId remain NULL; no seed/master-data/bank write is needed. All snapshots, including historical County and bank text, are explicitly DEMO. Fixed date and payload make intentional same-key retry deterministic.

Stop on any failure, including uncertain commit outcome. Do not automatically rerun, delete the test evidence, grant extra privileges, reset the database, or execute migrations. Retain the resulting synthetic rows and append-only evidence for review.

After separately approved setup and write authorization, run from an interactive terminal as the dedicated user:

~~~powershell
dotnet D:\TandisInvoice-Web\tools\TandisInvoice.SandboxDraftCheck\bin\Debug\net10.0\TandisInvoice.SandboxDraftCheck.dll --execute-synthetic
~~~

Without the flag the program exits before any SQL connection. Build/restore of this tool is offline preparation only; it does not run the data test.
