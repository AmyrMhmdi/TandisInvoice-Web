# 016 Excel Management — FINAL PASS; NEVER RERUN

Milestone CLOSED: corrected read-only postcheck FINAL PASS. All 20 original table fingerprints/history/numbering unchanged; seven new tables empty, 253 objects, 495 permissions, 28 role EXEC grants, 004 absent. Post016Evidence.json retained at `C:\Users\Amyr\AppData\Local\Temp\Tandis016-Prepared`, SHA-256 `951EFC797EBBE2917C195CE7284820804C435A5FF5E222359B4011727E4FB7E4`. Earlier failures below were helper assumptions: FK referenced-parent attribution and bracketed [RowCount] extraction (83 columns). No installed SQL repair, migration rerun or application write. Do not repeat installation/postchecks. Next is separately approved narrowly scoped Excel SQL/API acceptance; see docs/ExcelSafeAcceptance.md. All external-asset/backup-dependent operations remain OFF.

2026-11-18: separately approved exact SQLCMD command executed ONCE, exit code 0. NEVER rerun 016. Migration file hash still matches the value below. Fresh read-only Postcheck016.ps1 stopped with `No attributable DDL AuditLogs`: its timestamp attribution uses sys.objects.parent_object_id, which identifies the referencing table for an FK, not its referenced table. Correct attribution must additionally use sys.foreign_keys.referenced_object_id. No repair/write/retry occurred and no PASS evidence was saved. All 53 expected new object names/total 253 passed before this stop; full data/schema/permission postcheck remains UNVERIFIED. Preserve Pre016Baseline.json and original helper/failure evidence. Next requires a corrected, narrowly scoped read-only continuation; installation must never be repeated.

SHA-256: `2E5DB5FB3AC48287E7BC92957BB247AE14A2880D2700B8DCBABA93DD299F1C75`.
Source/static checks and offline contracts passed; this is NOT evidence of SQL execution, real file recovery or browser acceptance. 004 stays deferred. No existing migration may be rerun.

## Focused preflight PASS — 2026-11-18

Executed ONCE using static `C:\Users\Amyr\AppData\Local\Temp\Tandis016-Prepared\Preflight016.ps1` (script SHA-256 `679C8011B9AD1993B60DB4967899526C4071265941412C27DDB1E712C5B53137`). SQL SELECTs only, Windows authentication/shared memory, bounded connection/command timeouts, no stored-procedure call or migration. Exact local machine/instance/database/ONLINE/version/identity verified. Complete existing schema/modules/parameters/columns/indexes/constraints/triggers/principals/memberships/permissions matched accepted Post015Evidence; all 20 table fingerprints and company/number claims matched accepted NumberingBrowserPASS evidence. Counter 2131 and Cancelled invoice 6/#1010 claim preserved. All 53 new object names absent; 004 absent. SQL runtime validity remains unproven until separately approved execution.

Retained `C:\Users\Amyr\AppData\Local\Temp\Tandis016-Prepared\Pre016Baseline.json`, SHA-256 `8AA78A701E574D9CB6D2668CAD47E150296CC6A1A8EDBBA377B50E7712E36D1D`. No baseline overwritten. Installed state remains 20/200/441/24. Installation still requires separate explicit approval for the command below; immediate checks should use this saved baseline rather than repeat the whole investigation. Preserve this evidence for the fresh postcheck.

Asset inspection: WPF csproj includes `Reference/فاکتور ها.xlsx`; this worktree's original file exists and matches approved SHA-256 `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E` (byte hash only, no workbook content opened). No TestOutput directory/provisioned web template/compatible working copy exists. The accepted current baseline has ZERO SandboxLifecycleCheckpoints; 016 Excel checkpoint storage is absent. No approved current-state SQL restore/DBCC proof was established. Original template existence is NOT authorization to copy/expose company content or proof of a compatible synthetic working workbook.

## One guarded installation

1. Separate approval for a read-only preflight against shared-memory local `TANDIS_TEST / TandisWeb_Sandbox` only. Verify ONLINE, Windows identity, SQL Server 2022+, installed 006/014/015 and base locks/audit/role, 004 absence, exact file hash and absence of every new 016 object. No host or writes.
2. Retain deterministic per-table rows/counts/hashes for all 20 original tables, exact object/module/column/key/index/trigger/FK metadata, principals/memberships/permissions, counter/revision and all issued/cancelled/legacy number claims. Use ISO timestamp strings and `ConvertFrom-Json -Depth 12 -DateKind String`; do not normalize away real differences. Last accepted counts: 20 tables, 200 objects, 441 permissions, 24 role EXEC grants; fresh evidence must match its retained checkpoint or STOP.
3. Request separate approval for ONLY this one-time command (not authorized by this document):

```powershell
& 'C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE' -S 'lpc:.\TANDIS_TEST' -d 'TandisWeb_Sandbox' -E -C -b -V 16 -r 1 -f 65001 -l 5 -t 60 -i 'D:\TandisInvoice-Web\src\TandisInvoice.SqlServer\Migrations\016_ExcelManagement.sql'
```

The complete file uses SQLCMD error exit, required SET options, one transaction across GO, XACT_ABORT and the shared write lock. No USE, external include, shell command, seeds, import, backup/restore or data conversion. Existing data is untouched at installation. Any error: STOP, fresh read-only rollback inspection; never retry, repair, drop or recreate.

## One fresh-connection postcheck

- SQLCMD exit 0 AND actual schema verification; exit alone is insufficient. File hash unchanged.
- All 20 original table fingerprints/counts, numbering, snapshots, audit/history, principals and existing permissions unchanged.
- Exactly seven EMPTY new tables: SandboxExcelState, SandboxExcelCheckpoints, HistoricalImportBatches, HistoricalInvoiceSummaries, HistoricalInvoiceDetails, SandboxExcelSyncJobs, SandboxExcelRequests. No singleton/receipt/seed inserted.
- Exactly 53 new sys.objects (including constraints), total 253; 27 tables. Verify columns, nullability, immutable triggers, checked/trusted non-cascade FKs, module definitions/owner execution and session settings against source. Existing definitions unchanged; only attributable Invoices/AuditLogs parent modify_date changes are allowed with matching new trigger/FK evidence, not a blanket timestamp exclusion.
- Permissions +54 to 495: seven tables × seven DENYs, allocator EXEC DENY, four narrow EXEC grants; role EXEC +4 to 28. No table SELECT/DML or checkpoint provision permission for the app. No new login/role/member. 004 absent.
- Issue wrapper and invoice trigger prevent bypassing a connected TEST workbook by disabling application flags. Existing issue procedure unchanged. Prepared output blocks new issue/correction until recovery; cancelled unprepared jobs retain history and are marked Failed.
- Save compact evidence only after every guard passes. No procedure invocation or application data write in the installation/postcheck.

## Runtime prerequisites / separate approvals

All new flags default OFF. See `docs/ExcelAcceptance.md` before enabling anything. Real SQL/file/concurrency behavior is still unverified. A verified SQL backup/isolated restore receipt and protected files are mandatory for historical import; the application cannot create/attest them. Approved template and compatible TEST workbook provision are separate unresolved prerequisites. No production synchronization is authorized.
