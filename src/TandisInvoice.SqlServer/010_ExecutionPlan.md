# 010 company/tax writes — UNEXECUTED installation plan

Scope: local `.\TANDIS_TEST / TandisWeb_Sandbox` only. Migration 004 stays deferred. No execution or first-save approval is implied by this document.

File: `Migrations/010_CompanySettingsWrites.sql`
SHA-256: `8AA9B79D77E601E837D8E2E2744A6DECF88DAC631784DC994E2711C1791AA11B`

## Before requesting one installation approval

- Read-only preflight: exact local machine/instance/database, ONLINE, SQL Server >=2022, compatibility >=130; verify installed CompanySettings column types/PK, AcquireBaseTextWriteLock, ReadSandboxIssueContext and sandbox role. 004 is not a dependency.
- Verify the four 010 objects are absent: SandboxCompanySettingsRequests (table), PK_SandboxCompanySettingsRequests, FK_SandboxCompanySettingsRequests_Company, SaveSandboxCompanySettings (procedure). Never overwrite or rerun.
- Retain all 15 current table counts and deterministic PK-ordered full-row JSON fingerprints, including accepted product/customer requests. Empty JSON must hash as N'[]'. Capture per-object definitions/create/modify timestamps, columns, indexes, FKs, permissions, role memberships and EXEC grants. Retain original evidence, not just a single aggregate digest.
- Confirm source hash above immediately before execution; record existing 001–009 state without rerunning anything. Source review and offline tests do not prove T-SQL execution validity.

## Exact proposed one-time command (DO NOT RUN before separate approval)

```powershell
& 'C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE' -S 'lpc:.\TANDIS_TEST' -d 'TandisWeb_Sandbox' -E -C -b -V 16 -r 1 -f 65001 -l 5 -t 60 -i 'D:\TandisInvoice-Web\src\TandisInvoice.SqlServer\Migrations\010_CompanySettingsWrites.sql'
```

SQLCMD :ON ERROR EXIT, XACT_ABORT and one transaction across GO batches preserve rollback on failure; closing the failed connection rolls back any open DDL transaction. AcquireBaseTextWriteLock checks negative lock return codes. On error: STOP, fresh read-only inspection only; no retry/repair/drop/reset.

## Fresh-connection postchecks

- Exactly the four named objects; RequestKey uniqueidentifier PK, unbounded Unicode actor/payload/response, CompanyId bigint non-null FK -> CompanySettings.Id, trusted/enabled with NO ACTION both directions; empty request table.
- Procedure definition/three parameters match file, EXECUTE AS OWNER; seven request-table DENYs and only one new EXECUTE grant (SaveSandboxCompanySettings) to TandisSandboxDraftApplication. No removed permissions, memberships or direct table grants. Expected permission deltas +8; role EXEC grants +1. If the retained baseline is still 390/11, expected totals 398/12; stop if actual baseline differs rather than assume.
- All 15 original table counts/fingerprints unchanged. Existing object/module/column/index metadata unchanged except an explicitly attributable CompanySettings.modify_date change from creating the non-cascade FK. Compare individual metadata and explain exact timestamps; do not relax other checks. Request table count=0; 004 remains absent.
- Keep SandboxCompanySettings:WritesEnabled=false after installation. Do not call the save procedure, enable writes, or change the singleton during installation acceptance.

## Separate first-write acceptance (approval required later)

Use only the bounded authenticated standard-runner loopback host; enable company writes alone. Capture a new baseline, original raw nullable fields and counter. Approve an exact small sequence against the existing synthetic sandbox singleton, never production: save editable values, fresh GET, exact-key replay, changed-payload-key rejection, stale-edit rejection. Account only for approved editable changes and durable request rows. Confirm no changes to banks/legacy NULLs, next number, invoices/items/snapshots/audit/history or unrelated data; do not issue invoices. No automatic failed-write retry or unapproved restoration save.

Current offline coverage checks Core normalization, strict DTOs, authorization/write gates, request key/origin, conflict mapping, protected-field exclusion, unchanged-NULL SQL update shape and UI transport/recovery. SQL runtime rollback, competing connections, exact replay and NULL transitions still require the separately approved sandbox run. Original-value concurrency cannot detect change-and-revert (ABA); no revision/rowversion is added to existing schema.
