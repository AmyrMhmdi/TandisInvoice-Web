# Excel — ONE grouped acceptance plan (NOT STARTED)

Available settings/identifier SQL/API acceptance FINAL PASS (2026-11-18): two approved saves + exact replay, validation/conflicts and protected integrity verified; no tax-status POST or irreversible metadata change. Initial UpdatedAt helper assumption resolved from retained captured evidence and existing Products_Touch; NO SQL/HTTP retry. Evidence/hash/post-write baseline in ExcelSafeAcceptance.md. Independent default-OFF server TaxStatusWritesEnabled + separate UI flow now implemented; 3 new C# +1 UI checks and relevant builds PASS. Next is ONE separately approved grouped browser session for settings/identifiers/read exports, tax/import/sync/backup/template writes OFF. Older pending notes below are historical and must not trigger another technical acceptance/migration.

Safety revision: ID3 is protected, NEVER an Excel write target. ExcelSafeAcceptance.md now permits only TWO technical saves (Excel default + DEMO product2 Sstid); ALL invoice/reporting/EverReported records unchanged. No new invoice/number is necessary for these independent tests. Tax metadata acceptance deferred; future new issued fixture needs its own validated lifecycle/number/expected permanent-delta plan and approval. Browser writes also require resolution of the shared server Excel/tax-status gate. Older broader proposals below are historical, not executable approval.

Current checkpoint: **016 installation/postcheck FINAL PASS; closed, never rerun.** Original data/history/numbering intact; 27 tables/253 objects/495 permissions/28 EXEC. Exact evidence in 016_ExecutionPlan.md. Next technical acceptance is the restricted settings/identifiers/tax-status plan in **ExcelSafeAcceptance.md**; its scope supersedes the older new-product/new-invoice/import/sync proposal below. Script prepared only, no host/SQL writes performed. Blocked external-prerequisite operations stay OFF. ONE available-feature browser session follows technical PASS and separate approval.

## Readiness and hard prerequisites

Offline implementation is available; full live acceptance is blocked, not simulated. Focused 016 read-only preflight PASS on 2026-11-18; installation NOT executed. Baseline/hash retained in 016_ExecutionPlan.md. No passed tests/builds repeated.

- 016 is unexecuted. First separately approve its read-only preflight, one-time install and postcheck in `016_ExecutionPlan.md`.
- Provision a compatible, clearly synthetic working workbook under a dedicated WEB `TestOutput` subtree. Never connect a company/reference workbook or live SQLite. No arbitrary client path, UNC or reparse target. Runner may modify only this dedicated working/artifact directory; preserve staged/retired/backup files.
- Single-invoice template export requires an explicitly approved copy of the original template with fixed SHA-256 `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`. Original asset FOUND in this worktree's Reference and its byte hash matches; WPF project explicitly includes it. Contents were not opened. No TestOutput/web copy is provisioned, and company content may not be exposed merely because its hash matches. No fabricated substitute, hash override or silent fallback exists. Other exports do not require this asset.
- Historical import requires a REAL backup of this exact SQL state, isolated non-issuing restore/DBCC and data comparison, an independent trusted verifier and immutable admin-provisioned SQL receipt/protected manifest. The application has no backup/restore/receipt-write grant. Privileged operator/provisioner implementation and authorization remain outstanding. Never manufacture a PASS receipt.
- Any operator backup/restore needs separate approval: unique copy-only backup path; restore ONLY a new `TandisWeb_RestoreCheck_<unique>` database using distinct files, never overwrite/reset/drop an existing DB. Validate DBCC, deterministic data/state hash, backup bytes and identity/time evidence. Protect proof/backup files and ancestor ACLs from the app (including delete/ownership); grant it read only. No production credentials/data.
- Every NEW import must match the current protected state hash. Other writes can invalidate a receipt; take a new verified checkpoint rather than weakening freshness. Exact successful request replay can return its recorded response without a new checkpoint.

## Available versus blocked scope

| Feature | After separately approved 016 installation/postcheck |
|---|---|
| Authenticated read/export of saved SQL invoices, summary/tax/detail writers, bounded synthetic upload preview | No external template/restore proof required; preserve completed checks, verify only newly affected SQL integration. Downloads/preview do not grant import/write permission. |
| Persistent tax default, targeted identifiers, explicit manual tax status, exact replay/stale/NULL behavior | No external workbook/backup required by these operations. Focused acceptance needs separate SQL-write approval and explicitly isolated DEMO targets; keep other gates OFF. |
| SQL historical import / details persistence | BLOCKED: no approved independent current-state SQL backup/restore/DBCC receipt/protected artifacts. Zero lifecycle checkpoint rows do not prove that no backup exists anywhere; no suitable approved proof was established in scope. Never substitute an in-memory test receipt. |
| Original-template invoice export | BLOCKED: original hash is verified, but explicit safe provision/access approval is missing. Do not copy/read company workbook contents automatically. |
| Connect/issue queue/TEST synchronization and recovery | BLOCKED: no dedicated TestOutput directory or approved compatible synthetic working workbook. A reference workbook with real company contents is not a synthetic fixture. Do not enable Sync or connect an arbitrary workbook. |

All blocked flags stay OFF. Prepare ONE grouped browser acceptance for the available subset after necessary SQL acceptance; list blocked controls explicitly rather than delaying every independent feature indefinitely. Do not start a host now. If external provisioning remains unavailable, next independent functional candidate is the real SQL dashboard/read-only financial summary and recent-invoice navigation from WPF DashboardViewModel, replacing the web DEMO dashboard without assets or database writes. Backup/restore management remains a separate privileged safety module, not an excuse to fabricate receipts.

## Focused technical acceptance before browser

Separate explicit write approval is required. Retain baseline and all artifacts; no deletion/reset. Existing invoices 1–6 and all pre-existing master/history rows are protected/view-only.

Use approved new DEMO scope: one new product for identifier persistence; a new DEMO issued invoice only if explicitly authorized (free manual number 1009 is a candidate ONLY after a fresh availability check; stop if occupied, never silently choose another). Preserve current counter 2131 and all cancelled/issued claims. New historical synthetic rows may include a cancelled number which must remain permanently reserved. Derive exact expected rows/requests/audits/claims before writes; no blanket count allowance.

Verify actual SQL replay, changed-key payload rejection, stale revision/NULL original values, all-or-nothing batch identifiers/import, identical import skips/conflicts, permanent cancelled reservations, manual tax status and ever-reported preservation. Verify connected workbook queue during issue, durable prepare BEFORE publication, explicit recovery after interrupted publication, exclusive-file/changed-file rejection, and cancelled unprepared/prepared jobs. Never simulate a real backup attestation or claim fake-artifact tests prove Windows file behavior. Do not automatically retry uncertain writes or create replacement request keys.

## One grouped manual browser session

Only after prerequisites/technical acceptance PASS, request one bounded 15-minute standard-account authenticated loopback host at `http://127.0.0.1:5190/`. Use the existing secure runner, free-port guard, retained logs and owned-process-only automatic cleanup. No browser automation. Enable only approved Excel gates; draft/customer/product/company/numbering/issue/lifecycle/bank writes stay OFF during browser testing. No artificial operation counts; real checkpoint and immutable-history safeguards still apply.

In **فاکتور کل / سامانه**, test:

1. Saved-invoice selection/revision refresh, summary columns, summary/item/tax-detail downloads; cancelled rows remain visible and excluded from valid sales. Exact amounts come from Core; Excel >15-significant-digit values reject, never round silently.
2. Persistent 13-digit default and targeted product identifier edit, Cancel, validation, reload/fresh GET, two-tab stale feedback and pending exact-key replay. Existing snapshots unchanged.
3. Synthetic upload preview, summary-only versus strict combined/detail import, confirmation digest, raw evidence/conflicts, stored-history search/year/period/status/details and combined export. No silent overwrite, master creation, source-number alias or released cancelled number.
4. Explicit manual reported/unreported status; no external tax submission. Cancelled originals cannot be reclassified as valid sales.
5. Approved-template export if the real asset is provisioned; otherwise visibly unavailable, not claimed PASS.
6. TEST connection/check, durable sync and explicit recovery for the approved new invoice; repeated export/reload, long/error states, held/changed file errors. Do not edit/delete recovery files or touch the original workbook.

After user feedback, stop edits, run ONE read-only integrity postcheck against the retained original rows/security/counter and exact approved new ledger deltas; verify artifact hashes and fresh GET persistence. Save evidence and clean up only the owned host. Record browser/PDF/layout gaps separately; do not infer acceptance from builds.
