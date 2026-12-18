# FunctionalBatch3 — unified invoice / Excel reporting

2026-11-19. Offline implementation checkpoint; **not deployed or live/browser verified**. Full application WPF parity is not claimed. Existing SQL, history, numbering, safe CRUD, uncommitted work and running host are preserved.

## Completed

| Workflow | Implementation |
|---|---|
| Unified invoice summary | `Infrastructure/UnifiedInvoiceReport.cs`, `Api/UnifiedInvoiceReportApi.cs`, `Frontend/src/UnifiedInvoiceReport.tsx`. Application Issued/Cancelled documents and immutable historical summaries share one 12-column grid. Drafts remain in the ordinary invoice list, not sales totals. Source-qualified keys prevent internal-ID collisions across sources. Saved buyer/contract/description/date/amounts are used; no master-data refresh or historical rewrite. |
| Consistent SQL reads | Existing `OpenSandboxDraftTransaction` with allocation **false**, 007 keyset pages, `ReadSandboxInvoice` and 016 `ReadSandboxExcelContext`, on one connection/serializable transaction. The existing shared transaction gate remains held through projection or complete workbook generation. No new SQL/procedure/grant. No direct table access, number allocation or write method is called. |
| WPF filters | Exact year/quarter/tax-status (including exact empty distinct from no criterion), literal contains text, inclusive integer/amount/percentage ranges and Core-parsed Jalali dates. All 12 predicates compared with actual final WPF `SummaryColumnFilter`. Search uses `PersianInput.SearchKey`; global year/quarter/status/source/problem filters, clear/reset and per-column indicators provided. Invalid column edits are validated before replacing the applied filter. |
| Sort, columns, totals | Whole filtered data is sorted before pagination; deterministic source-key tie-breaks. Show/export columns share one selection, retained as a browser UI preference. Counts and decimal valid-sales totals cover **all** matching rows, never the current page only. Cancelled and conflicting records remain visible/exportable as summary evidence but excluded from valid totals. Canonical-number duplicates are quarantined across both sources **before** filtering, so hiding one source never re-includes the other duplicate. Invalid stored financials are shown with a problem, not repaired or silently replaced. |
| Ordinary summary Excel | Export all filtered results or explicit selections across pages, preserving current sort/columns. No workbook upload, template, backup receipt or write gate required. A content/revision token is checked against a fresh consistent read; changed data gives HTTP 409, with no automatic retry or unannounced new export. Reuses original `InvoiceSummaryExcelExport`, its precision safeguards, cancelled-row semantics and worksheet capacity checks. |
| Open / details | Application records reopen fresh through the existing invoice workflow; final versions remain read-only. Historical stored details use the existing hash-verified GET. A summary without stored details stays explicitly summary-only; missing items are never fabricated. Stored original cells/items are displayed read-only. |
| Tax Excel | Existing WPF engines and identifier controls retained; snapshot/default/product override behavior and latest-issued checks preserved. Selection can span all search pages, with validated descending Int64 cursors and no partial success on failure. Capacity is explicitly bounded at **2,000 invoices / 2 MiB request**; larger selections must be split by filters. Ordinary summary's all-filtered export is independent of that selection cap. A corrupt unselected document no longer blanks its entire tax-list page; it is flagged and unselectable. Final export still performs Core validation and revision checks. |
| Default identifier race | Automatic item preparation waits for the saved default read or an explicit operator value. It does not silently prepare with the provisional hardcoded default while the SQL preference is still loading. Export choices do not persist identifiers or tax state unless the separate existing Save action is explicitly used. |
| Normal UI | The ordinary summary page is now the unified grid. Previous file preview/import/synchronization tools remain available under “ابزارهای تکمیلی فایل و سوابق”, not removed. Normal report/settings labels are concise; the global “محیط آزمایشی” badge remains truthful. Actual saved DEMO names are **not** rewritten or concealed. Invoice-list columns follow final WPF status/number/date/buyer/amount order; internal IDs/revisions are optional under additional information. Existing fonts/RTL preserved; only functional table spacing, scrolling, sort/filter indicators and problem states improved. |

Read-only HTTP additions (POST encodes criteria; no storage mutations):

- `/api/sandbox/reports/summary/query`
- `/api/sandbox/reports/summary/filter` — validates criteria without accessing storage
- `/api/sandbox/reports/summary/export`

All require authenticated Windows policy/same-origin checks. SQL access still requires explicitly enabled local sandbox storage. Existing report/export routes remain compatible.

## Verification

- **26 new C# cases PASS**: all 12 WPF column predicates, four invalid-bound cases, source/number collisions, cancellation, exact NULL/empty filtering, numbers beyond JavaScript precision, decimal aggregate beyond Int64, all 135 rows exported from a paged view, sort/order, selected-key scope, changed revision/tax-status tokens, HTTP 409/auth denial, no storage access for invalid criteria, capacity/identity checks, and a corrupt unselected tax row.
- **7 distinct focused UI cases PASS** (new cases plus only affected existing checks). Includes exact IDs/string values, column visibility/formatting, concise sandbox-labelled UI, protected controls, all keyset tax pages beyond 200, and malformed cursor/order rejection. The table case was rerun only after adding sort/filter indicators.
- Initial C# compilation stopped before tests because a test helper namespace was missing; corrected that import. No earlier completed suites were rerun.
- Final API Debug `--no-restore`: **PASS, 0 warnings/errors**. Frontend TypeScript/Vite: **PASS, exit 0**. Staged at `TestOutput/FunctionalBatch3/api` and `frontend`; Vite's nonempty external-output notice is intentional (no deletion). Deploy **both together**, only when requested.
- No live SQL, browser automation, migration, permission change, package installation, reset, historical modification, automatic issuance or commit in this batch. Real SQL composition/performance and browser interaction remain acceptance items; unit tests are not claimed as live proof.

## Remaining gaps / protected operations

| Status | Exact remaining condition |
|---|---|
| Browser/integration pending | New unified SQL query/export, cross-source data where actually present, filter/column preferences, selection/default race, stale-export feedback and large-data performance. The serializable shared gate can hold writers while a large report is built; no first-page truncation or fabricated totals is used as a shortcut. |
| Capacity, explicit | Tax selection/export remains bounded (2,000 invoices / 2 MiB request). Summary output uses the original writer's Excel row and precision limits. Splitting very large tax batches is manual; no automatic retry/split or silent omission. |
| Secondary UI gap | The retained temporary uploaded-workbook preview still has its earlier basic grid/export controls, not the new SQL unified filter panel. Stored historical details display original cell/item content, not a fully reconstructed WPF invoice/print form. These do not block ordinary SQL report exports. |
| Original invoice template | Single-invoice original-template XLSX still needs an approved, SHA-verified template copy explicitly provisioned under the dedicated TestOutput path and its independent gate. No company workbook was opened or fabricated. This is separate from normal summary/tax files. |
| Historical import / restore | Real current-state SQL backup, isolated restore/DBCC evidence and a protected matching-state receipt are required. Preserve immutable originals, cancelled claims and conflicts. No simulated proof or historical overwrite. |
| TEST workbook sync/recovery | Approved compatible TEST workbook, dedicated TestOutput, verified backup/staged output hashes and durable recovery prerequisites remain necessary. Production synchronization is not enabled. |
| Correction / tax status | Same-number correction stays disabled without a real restore-verified backup/output-lock checkpoint. Irreversible manual tax-status/EverReported remains independently gated; an Excel download never marks reported or sends to the tax service. Migration 004 remains deferred; installed migrations are never rerun. |

## Next grouped acceptance (not started)

Deploy latest API/frontend together only when requested. Check unified source rows/cancelled/problems, year/period/status/search and every column-filter kind; invalid edits must retain the previous filter. Sort and hide columns, reload, export from page 2 and confirm **all filtered** rows/order/columns; select across pages for selected-only export. Verify stale data returns a reload conflict. Open current invoices and any genuinely stored historical details without writes. In سامانه, select all search results, inspect saved/default identifiers, download both original formats without uploading a workbook, and confirm no tax/reporting write occurs. No fixture creation, migration or setup repetition is needed. Preserve the separate print/backup/product/bank/numbering gaps in `RemainingWpfParity.md`.
