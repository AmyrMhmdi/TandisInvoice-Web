# Excel settings / identifiers ONLY — TECHNICAL FINAL PASS; NEVER RERUN

## Completed checkpoint — 2026-11-18

Revised helper executed ONCE with separate Allow approval. Exactly TWO successful saves and identical replays: default `0000000000161`, DEMO product2 Sstid `0000000000162`; final Excel revision2. Three validation400 and three conflict409 responses verified. Actual delta +1 settings/+2 requests/+2 audits; no product/invoice/reporting row additions. All invoices, items, snapshots, amounts, statuses/revisions, ALL EverReported/reporting rows, archives/history, company/banks/counter/claims/security unchanged. NO tax-status POST, fixture creation, issue, migration, SQL repair or automatic retry.

Initial helper stopped after committed HTTP work at `Unexpected product change`. Captured before/after proved only Sstid plus `UpdatedAt` changed. Accepted existing `Products_Touch` module/hash sets UpdatedAt; its timestamp is 0.1554985 seconds after the successful product request. Remaining checks completed ONCE against SHA-pinned captured files with `Complete-ExcelSafeEvidence.ps1`, no SQL/HTTP/host rerun and no weakening of other field/history/security checks. Original failure/attempt/HTTP/session evidence retained. Final evidence `C:\Users\Amyr\AppData\Local\Temp\Tandis016-Prepared\ExcelSafeFinalPASS.json`, SHA-256 `8374A46268A786E5945132304C9D87A7F5D75DE5B81687174BC7CC9242FAF6E9`. Post-write baseline is `ExcelSafeAfterCaptured.json`, SHA-256 `F9F06FA0236DAAFC8392B28265741DE4BB0E2F9C64438333F73ADF11B56CE07E`; future sessions compare this, not the pre-write empty ledger. Owned host stopped; port5190 free. NEVER rerun Accept-ExcelSafe.ps1; attempt marker is permanent evidence.

Before browser acceptance, workflow separation implemented OFFLINE: independent default-OFF `SandboxExcel:TaxStatusWritesEnabled`, requires authenticated sandbox/storage; settings WritesEnabled no longer authorizes tax-status. UI has a separate labelled read-only tax section, independent capability checks and permanent-effect confirmation; pending tax keys are preserved but cannot replay while disabled. Three NEW C# cases + one NEW UI case PASS; API Debug/no-restore 0 warnings/errors and frontend build PASS. No passed SQL acceptance repeated. Live behavior of the new gate awaits the grouped browser/readiness session, not claimed verified here.

The original prepared plan below is retained history, NOT an execution instruction. ID3 remains protected forever; actual tax metadata acceptance is deferred.

Previous conditional approval is superseded. **Invoice ID3 is protected, never disposable and NEVER a write-acceptance target.** All existing invoice/reporting records are protected. No tax-status POST, including rejection tests. No new invoice/product/unit is necessary for this independent two-operation acceptance. Irreversible tax acceptance is deferred, not claimed PASS.

016 is FINAL PASS and closed; never rerun it or completed tests/builds. 004 stays deferred. This plan supersedes the broader technical write scope in ExcelAcceptance.md: **no new invoice, product or unit**, no issue/number consumption, import, connection, synchronization/recovery, backup, template provision or historical rewrite.

## One separately approved technical command

Static helper (syntax/field mappings reviewed; NOT runtime-tested):
`C:\Users\Amyr\AppData\Local\Temp\Tandis016-Prepared\Accept-ExcelSafe.ps1`

REVISED SHA-256: `4AA81C3FDD9673FC4E8C60D9870D2D6D549950456215033D29115DB5CEABE0F0`.

```powershell
& 'C:\Users\Amyr\AppData\Local\Temp\Tandis016-Prepared\Accept-ExcelSafe.ps1' -ExecuteApprovedWrites
```

Do not run before separate SQL-write/startup approval. Without the explicit switch it refuses. An attempt marker prevents repeat/automatic retry, and every failure stops without repair/restoration/delete. Retain all evidence and any successfully committed partial results.

### Boundaries / immediate guards

- Local shared-memory Windows-authenticated `TANDIS_TEST / TandisWeb_Sandbox` only. Compare all 27 data fingerprints/security to SHA-verified Post016Evidence, not a silent new baseline. Port 5190 free, existing binary not stale, existing standard account/credential helper and watchdog present. No setup, password output or permission change.
- API under existing `TandisSandboxRunner`, trusted authenticated caller actor, loopback 5190 only, 30-second bind readiness, explicit authenticated GET/status/gate checks, **5-minute maximum watchdog** and immediate owned-host cleanup in finally. Technical automation only: no browser session or manual edits. Never stop another process.
- Only SandboxExcel Storage/Writes ON. Imports, Sync, VerifiedBackups, TemplateExports OFF with empty asset/proof roots. Draft/customer/product/company/numbering/issue/lifecycle/bank writes OFF. No fake restore receipt or compatible workbook assumption.
- Fixed write scope: existing clearly DEMO product **ID2** Sstid ONLY (name must contain DEMO), and new Excel singleton's default. No invoice target or lifecycle action. No alternate product on failed guards. Negative batch ID Int64.MaxValue must be proven absent before any write. Every HTTP call is hard-allowlisted: GET /api/sandbox/excel/state; POST /api/sandbox/excel/default or /product-identifiers only.
- Capture original nullable Sstid; validate exact old fingerprints. Existing Excel state/request tables must be empty (fresh revision0). NEW request keys fixed before startup: `016bccee-0000-4000-8000-000000000001` through `...000000000007`; old keys never used.
- Boundary resolved after technical acceptance: server `SandboxExcel:TaxStatusWritesEnabled=false` independently denies tax-status BEFORE body/storage, even with Excel settings WritesEnabled=true. Explicitly keep it false in all settings/identifier browser hosts. No irreversible-tax acceptance or new fixture is implied.

### Exact successful writes (TWO; explicit replay of each)

| Key suffix | Endpoint / request | Expected |
|---|---|---|
| 001 | POST /api/sandbox/excel/default; revision "0", value "۰۰۰۰۰۰۰۰۰۰۱۶۱" | 200/revision "1"; normalized "0000000000161"; identical replay identical 200 |
| 002 | POST /api/sandbox/excel/product-identifiers; revision "1", items [{id:"2", original:captured exact NULL/text, value:"0000000000162"}] | 200/revision "2"; product2 Sstid only; identical replay identical 200 |

All IDs/revisions use string JSON; never client actor. Origin and Idempotency-Key headers supplied. GET /api/sandbox/excel/state between operations and fresh final GET verify committed values, nullable mapping, strings and unavailable feature flags.

**Intentional retained effects requiring NEW approval:** default remains `0000000000161`; DEMO product2 Sstid remains `0000000000162` even if originally NULL. This is NOT restoration of original NULL; no clear/reset is permitted. Product prices/other fields and all saved item Sstid snapshots stay unchanged. ALL invoice headers/items/amounts/revisions/statuses/snapshots/reporting statuses/EverReported and number claims remain byte-identical. No external tax submission.

### Rejections / persistence / integrity

Five unused-key rejection cases: invalid 13-digit default400 (003); stale default409/stale (004); duplicate product IDs400 (005); atomic product batch with a proven missing ID400 (006); stale product original409/stale (007). Changed payload on key001 must return409/idempotency_conflict. No rejection may create a request/audit or partial product change. Capture exact HTTP evidence and response errors; never auto-retry an uncertain save. NO tax-status rejection probe against any invoice.

Expected deltas: **+1 Excel singleton, +2 Excel requests, +2 audits**, global Excel revision2. No product/invoice/unit/reporting row additions. Audit MAX increases exactly2; no other allocator exists for this path. Two request keys/revisions/actor/payload raw normalization/original values and stored response fields must match HTTP; request/audit IDs, action, timestamp and payload link exactly. GUID values compared as GUIDs, not case-sensitive strings; SQL PascalCase numeric response and HTTP camelCase string response compared field-by-field without losing Int64 precision.

Read-only postcheck completed using the original fresh-connection capture: all tables except the FOUR explicitly touched tables (SandboxExcelState, SandboxExcelRequests, Products, AuditLogs) match their original fingerprints. ALL InvoiceReportingStates, all pre-existing audits, other products and every other field of product2 match exactly except the verified existing touch-trigger UpdatedAt side effect above. Company/bank/numbering/settings, invoice headers/items/revisions/snapshots, claims (including #1010), archives/history and unrelated request tables unchanged. Import/detail/job/checkpoint tables empty. Permissions/memberships unchanged. Original failure evidence preserved, no attempt/SQL repeated.

## Deferred tax fixture: no creation or numbering approval requested now

Core correction policy consumes EverReported permanently; its original value cannot be restored by changing display status. Protected existing IDs, especially ID3, are ineligible even when their original origin was synthetic. Tax acceptance is not required to validate these two independent operations.

If full tax-status live acceptance is later required: prepare a NEW labelled isolated DEMO document via normal Core draft validation → atomic issue → reporting workflow. Before requesting fixture-write approval, verify exact Core-valid snapshots/items/totals/date, fresh request keys, revision/status transitions, chosen unused manual number and absence from every issued/cancelled/historical reservation. A free positive manual number below the current counter can preserve the counter; no specific number is presumed available. Permanent expected additions must include the new draft/issued invoice/items, number claim, requests/audits/history and its later reporting row/EverReported=1, retained without deletion. Never use reserved #1010 or consume a new automatic source number silently. No fixture currently exists, none was simulated/verified, and no fixture or irreversible metadata write is part of the approval below.

## ONE grouped browser session — conditional on technical PASS

NOT started; technical PASS and offline gate separation now complete. Prepare ONE bounded standard-account authenticated session with separate browser-write approval and the post-write baseline above. User tests only persistent default, targeted identifiers on DEMO product2, validation, Cancel/reload, exact pending replay and stale tabs; selected-invoice summary/tax/detail downloads remain available. Verify authenticated readiness reports taxStatusWritesEnabled=false and imports/sync/backup/template gates false; one disabled-gate tax request with an empty body may confirm503 BEFORE storage, never a valid invoice/tax payload. All tax-status controls read-only/server-denied. Upload preview read-only if a separately approved synthetic file is provided. No artificial save count; protected target/history/prerequisite boundaries remain. Only new approved default/DEMO2 identifier requests/audits and attributable Products_Touch timestamps may differ in the later grouped integrity check.

Clearly disable import/detail persistence, TEST connection/sync/recovery, real backup operations and template export until actual prerequisites are verified. Do not reopen these blockers in repeated sessions. After grouped feedback, one integrity comparison and owned cleanup. Browser work is NOT claimed PASS from this plan or technical HTTP results. If assets remain unavailable, proceed independently to real read-only WPF dashboard/financial-summary parity.
