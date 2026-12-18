# Routine issued-invoice correction — UNEXECUTED

## Decision and scope

Routine correction uses the existing full before/after immutable lifecycle archive,
hash chain, audit, request/replay and transaction rollback as its per-edit recovery
mechanism. This is recovery of an individual edit, NOT a disaster-recovery backup.
The operator must separately approve this recovery-policy change and retain a real
database backup/recovery policy. No new receipts or permissions framework.

WPF's supported ordinary fields remain buyer/date/items/sale type/contract/
description/notes. Seller, bank, tax rate, official number and relationships remain
protected by the original Core policy and SQL validator. Imported records remain
ineligible. SQL reporting state is never written by correction.

## Source changes, not activation

- New `017_RoutineInvoiceCorrection.sql` adds only
  `dbo.CommitSandboxRoutineInvoiceCorrection` and one EXECUTE grant to the existing
  `TandisSandboxDraftApplication` role. No tables, seeds or installation-time DML.
- The new procedure retains 014's complete validator and writer, except an added
  correction-only guard, SQL 2019-compatible OBJECT validation, and replacement of
  the revision-specific restore receipt check with the exclusive output lock and
  atomic immutable revision recovery. It rejects non-null backup attestations.
- Existing 001–016, their hashes, the protected baseline and original commit/
  checkpoint path are unchanged. 004 remains deferred.
- `SandboxInvoiceLifecycle:AtomicCorrectionEnabled` defaults false. Enable only
  AFTER separate installation, security/integrity postcheck and policy approval.
  Existing authenticated lifecycle storage AND writes must also be enabled.
- No frontend/API request format change: existing top correction action, Persian
  reason, Core totals, confirmation, recovery key and fresh reopen are reused.
- New SQL uses SQL Server 2019+ syntax, including untyped ISJSON plus an ASCII
  object-prefix check after the four JSON whitespace characters. It preserves SQL
  NULL through CASE. This does not remove unrelated 2022-only dependencies or
  certify the whole application for SQL Server 2019.

## Required separately approved installation

1. Capture SHA-256 of 017 and retained evidence for all original table contents,
   numbering, metadata and permissions. Compare the installed 014 validator with
   its reviewed source; stop on a discrepancy. Verify exact shared-memory local
   TANDIS_TEST / TandisWeb_Sandbox, expected dependencies, immutable evidence
   triggers, absence of the new procedure and 004 deferral. Review the complete
   validator diff, not only the change summary.
2. Obtain explicit approval for the recovery-policy change and ONE installation:

```powershell
& 'C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE' -S 'lpc:.\TANDIS_TEST' -d 'TandisWeb_Sandbox' -E -C -b -V 16 -r 1 -f 65001 -l 5 -t 60 -i 'D:\TandisInvoice-Web\src\TandisInvoice.SqlServer\Migrations\017_RoutineInvoiceCorrection.sql'
```

3. Fresh read-only postcheck: all original data/numbering/metadata unchanged;
   exactly one new procedure with EXECUTE AS OWNER and one intended EXECUTE grant;
   no table grants, original procedures unchanged, 004 absent. On failure stop;
   never rerun, repair or reset automatically.
4. The launcher intentionally blocks changed/new SQL source. Only after reviewed
   installation and retained evidence may an explicitly approved SQL source-
   baseline update recognize 017. DO NOT silently regenerate the baseline or
   disable its comparison. No launcher/deployment change is included here.
5. Separately approve activation of the default-off flag through existing host
   configuration, then ONE DEMO correction write. No host/SQL activation was
   performed in this batch.

## Acceptance still required

Offline fake-repository tests cannot prove installed SQL syntax, permissions,
transactions, cross-process output locking or durability. Independently verify
on an isolated SQL instance before live acceptance. SQL Server 2019 runtime
compatibility is NOT VERIFIED.

One browser test after approvals: open an eligible disposable application-issued
DEMO invoice, edit an item and notes, provide a Persian reason and confirm. Fresh
reopen must show same ID/official number, revision +1, Core totals, appended reason
and unchanged local Mo'adian state. Verify full previous-version archive/audit,
unchanged number counter, one request/event, stale edit rejection and exact-key
replay without duplicates. Never use imported or protected historical records.
