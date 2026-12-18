# 013 invoice sale-price reads — INSTALLED / FINAL PASS; NEVER RERUN

Latest checkpoint supersedes preparation notes below: executed exactly once, SQLCMD exit 0. Corrected read-only postcheck FINAL PASS: 17 original table counts/fingerprints and all prior metadata/security unchanged; exactly one owner-executed procedure and one object EXECUTE grant to TandisSandboxDraftApplication by dbo, no grant option. Totals: 155 objects, 409 permissions, 15 role EXEC grants. Initial guard mismatch was SQL char(4) padding (`EX  `, hex 45582020), not an actual permission defect. Only the helper comparison was corrected; no SQL repair or rerun. 004 and 014 remain absent. Evidence: `C:\Users\Amyr\AppData\Local\Temp\Tandis013014-Preflight-Prepared\Post013Evidence.json`, SHA-256 `D414BE555AD65A04A986991C114274D8310B91F6C3ACF4C867D1C1C6ABEEC241`. Original migration hash/file unchanged. Commands below are historical, NOT instructions to rerun installation.

Source: final `SqliteInvoiceStore.LastSalePrices`; `ICustomerSalePriceReader` reused. This migration adds ONE read procedure and ONE narrow EXECUTE grant, no data/table changes. 004 stays deferred. No runtime SQL validity or live history lookup PASS is claimed from source/offline tests.

File SHA-256: `906AD2B5D95A9232BB55EFE98F7875300B1C070C8BCFF7E2DE4B0C2450C0824E`.

Focused read-only preflight PASS on 2026-11-16; installation NOT executed. Exact local target, dependencies, column/key compatibility, 013/004 absence and accepted metadata/permissions verified. Retained fresh 17-table baseline: `C:\Users\Amyr\AppData\Local\Temp\Tandis013-Preflight-Prepared\Pre013Baseline.json`, SHA-256 `4FBED2DFE06C94CFAC501DD95483971CC39C909D60E4138E010979C32B3ABE74`. Observed objects 154, permissions 408, role EXECUTE grants 14. Immediate installation guards must compare this retained evidence strictly, including DateKind String; do not rebaseline changes silently.

Before separate installation approval, run one targeted read-only preflight: exact local shared-memory TANDIS_TEST/TandisWeb_Sandbox, ONLINE/SQL Server 2022+, file hash, procedure absence, installed 001/002/003/005 and sandbox role, InvoiceItems PK(InvoiceId,LineNumber), exact Date/ProductId/UnitPriceRials/CustomerId/CurrencyCode/status/replacement and AuditLogs text columns. Verify the existing shared gate and application role. Retain all 17 table counts/fingerprints and per-object metadata/permissions. Do not assume baseline counts from old reports; if still at the accepted checkpoint, expected 154->155 objects, 408->409 permissions, 14->15 role EXEC grants, 17 tables unchanged.

One-time command, NOT authorized/executed by this document:

```powershell
& 'C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE' -S 'lpc:.\TANDIS_TEST' -d 'TandisWeb_Sandbox' -E -C -b -V 16 -r 1 -f 65001 -l 5 -t 60 -i 'D:\TandisInvoice-Web\src\TandisInvoice.SqlServer\Migrations\013_InvoiceSalePriceReads.sql'
```

On error STOP; fresh read-only inspection, no retry/repair/drop/reset. Postcheck through one fresh read-only connection: exactly dbo.ReadSandboxCustomerSalePrices, owner/parameters/SET settings/definition match; one application-role EXECUTE grant, no direct SELECT/DML grants or membership changes; ALL prior data and object/column/index/constraint metadata unchanged; 004 absent. No application POSTs in installation verification.

WPF equivalence: exact buyer/product IDs; only current Issued IRR rows with InvoiceIssued audit identity evidence; exclude an original with an Issued replacement; Date DESC, invoice ID DESC, line DESC. Unit price is authoritative stored bigint, including zero, not a recalculated discounted/net value. Legacy imports without audit evidence intentionally do not provide suggestions. SQL's unique invoice/line PK removes V1's final SQLite item.Id tie case; imports with duplicate original line positions remain a separate preservation review, never silently renumbered here. No arbitrary text limits/collation equality shortcuts. Audit lookup may scan unbounded-text data; timeout returns an explicit error, never fictitious no-history or a silent default-price fallback.

After installation/read checks PASS, use ONE separately approved grouped browser session from docs/InvoiceManagementAcceptance.md. No migration 004, no existing invoice mutation, no automated issuance or automatic write retry.
