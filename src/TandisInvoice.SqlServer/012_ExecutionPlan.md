# 012 bank writes — unexecuted installation plan

Target: local `.\TANDIS_TEST / TandisWeb_Sandbox` only. Deferred 004 is not installed or required. No approval to execute SQL or create/edit a bank is implied.

- File: `Migrations/012_BankAccountWrites.sql`
- SHA-256: `10C5710A2447219AE4D7C3218BBA4230A6BB22DE11383CAB0B456EC248F76C6A`
- Source: final SqliteBusinessWorkflowStore.SaveBankAccount and BusinessWorkflowMigration. BankAccountNoDelete actively forbids deletion; no delete procedure/UI is added.
- Existing API targets dbo.SaveSandboxBankAccount with bound RequestKey/Actor/Payload. Actor is authenticated server identity; normalized bank fields use existing Core. Writes stay disabled by default.

## One focused preflight, then separate installation approval

Verify exact machine/local shared-memory instance/database, ONLINE, SQL Server >=2022/compatibility >=130 and source hash. Confirm installed 001/003/005/011 dependencies, compatible bank/audit PK/column types/defaults, OneDefaultBank unique filtered index and enabled no-delete/append-only triggers. Confirm 004 absent and ALL SIX 012 objects absent; never replace or rerun.

Retain current 16-table deterministic PK-ordered JSON fingerprints/counts (empty -> N'[]'), object/module hashes and raw create/modify strings, columns/indexes/constraints, principals/memberships and permissions. Retain baseline SHA-256. When reading JSON evidence use ConvertFrom-Json -Depth 12 -DateKind String; preserve strict timestamp/field comparisons. RoleExec baseline field must compare explicitly with current $role.

## Exact proposed command — approval required, run once

```powershell
& 'C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE' -S 'lpc:.\TANDIS_TEST' -d 'TandisWeb_Sandbox' -E -C -b -V 16 -r 1 -f 65001 -l 5 -t 60 -i 'D:\TandisInvoice-Web\src\TandisInvoice.SqlServer\Migrations\012_BankAccountWrites.sql'
```

SQLCMD :ON ERROR EXIT and XACT_ABORT cover one DDL transaction across GO batches. Installation acquires the existing shared Exclusive transaction lock; negative lock returns throw in the installed helper. On any error STOP; inspect rollback through a fresh read-only connection, with no retry/repair/reset/drop.

## One fresh read-only postcheck

- Exactly six new objects: SandboxBankRequests, PK_SandboxBankRequests, FK_SandboxBankRequests_Bank, FK_SandboxBankRequests_Audit, AllocateSandboxBankWriteId, SaveSandboxBankAccount.
- Request table: GUID PK, unbounded Unicode Actor/Payload/Response, bigint BankId/AuditId, trusted non-cascade FKs; empty, no defaults/seeds. Private allocator accepts only BankAccounts/AuditLogs, requires the common transaction lock and is DENY EXECUTE to the application role.
- Save procedure matches file, EXECUTE AS OWNER, three parameters and six required SET options ON/NUMERIC_ROUNDABORT OFF. Exactly seven request-table DENYs, one allocator EXECUTE DENY and ONE save EXECUTE GRANT; no removed permissions/memberships or direct table grants.
- Expected deltas: tables 16->17, objects 148->154, permission entries 399->408, role EXECUTE grants 13->14, provided the captured baseline still matches that checkpoint. Do not guess if baseline differs.
- All 16 original data fingerprints/counts unchanged. Existing modules/columns/indexes/constraints unchanged. Only explicitly attributable BankAccounts and AuditLogs FK-parent modify_date changes allowed, tied to the respective new FK creation timestamps. No existing data/index/trigger rewrites; 004 remains absent. Bank writes remain OFF.

## Separate synthetic-write approval afterward

One new named DEMO account (Core-valid independently of empty company name): create with IsDefault=false -> first/default true, edit, exact-key replay, changed-key-payload rejection, stale revision and validation failures. A separately approved second new DEMO account is necessary to exercise switching the default; use both known IDs, fresh revisions and exact approved operations. Confirm demoted default revision increment, selected-bank revision increment, exactly one BankAccountSaved audit + one request per successful NEW key, none for replay/rejected requests, unchanged invoice snapshots/history/numbering/company rows and unrelated records. No deletes or unapproved restoration writes.

Runtime SQL/concurrent connections/rollback/default-switch/replay acceptance remains unverified until approved execution. Legacy bank ID 0 creation ambiguity and non-positive new ID ranges stop for policy review rather than remap records. Bank deletion is intentionally unsupported because V1 forbids it.
