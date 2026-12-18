# Stage 9.5C — independent same-number corrections

SQLite is authoritative for issuance and internal corrections. Issuance no longer checks a workbook, queues a legacy job or exports automatically. Startup no longer automatically resumes old Excel writes. Existing connections, sync metadata, recovery artifacts and original workbooks remain untouched. The existing same-row revision persistence, immutable archive and immediate SQLite transaction remain in use; no schema migration or data rewrite is introduced.

## Policy and future management review

`src/TandisInvoice.Core/Invoicing/InvoiceCorrectionPolicy.cs` owns eligibility and editable fields. Infrastructure accepts an optional policy and rechecks access under its writer transaction before preparing allowed edits. No management tax/date rules are embedded in revision persistence.

- Defaults allow complete, issued application invoices with issuance audit evidence and a valid conflict-free original number. Cancelled, draft, incomplete and imported/unverified invoices remain protected. Authorized local Active/Pilot deployment and database integrity remain mandatory Infrastructure safeguards.
- Manual tax status, including unknown and previously reported, and old Excel connections/jobs do not restrict internal corrections. Corrections never alter tax status, ever-reported evidence, reporting audits or external tax services. Internal corrections do not submit formal tax corrections.
- `EditableFields` allows buyer, items/quantity/price/discount, date, sale type, contract, description and notes. Exact number/identity, seller and bank snapshots/selection, replacement relationship and tax rate remain fixed. Existing integer-Rial validation recalculates totals; proposed stored totals are not trusted.
- Future rules can change `RequireUnreported`, `MaximumAgeDays` and `EditableFields` without rewriting persistence. `AllowVerifiedImports` plus the explicit `VerifiedImported` input provide a future eligibility hook. Infrastructure always supplies false today. Verified historical correction will also require a verified adapter to the same invoice/snapshot representation; a flag alone cannot authorize imports.

Reason and explicit confirmation remain mandatory. The same invoice retains its exact number without advancing the sequence. Immutable before/after JSON, hashes, actor, time and checkpoint identity stay in the existing archive. Revision comparison, eligibility recheck, guarded row/item replacement and archive/audit insertion are atomic. Stale writes, concurrent cancellations, conflicts and failed writes cannot partially update the invoice.

Summaries, last-sale prices and detail/print reloads use the current revision. Earlier revisions remain visibly historical and read-only. Manual prices, both product categories, cancellation, native preview and direct PDF saving remain unchanged.

## Excel and recovery boundaries

Deliberate legacy TEST export/recovery remains available with existing verified staging/backup/recovery safeguards. It refuses to overwrite an old export with a revised invoice. A local gate serializes export and correction to prevent concurrent publication of obsolete snapshots. Old Excel output is historical, not a live mirror of revised SQLite data. Use current native print/PDF; revision-aware Excel export is future work, with old metadata preserved.

Since Stage 9.5C.2, correction uses an online **SqliteCorrectionCheckpoint** containing the entire database, including all snapshots, prior revisions, audit/tax records and sync metadata. Excel files are outside the SQLite-only correction transaction and are not enumerated, read, hashed or recopied. Their original files and verified backups remain intact. Database/manifest verification or backup destination failures still block saving. See [current recovery scope and measurements](CorrectionSavePerformance.md).

Full backups keep their strict artifact inclusion/verification and are required for combined database/Excel recovery. Checkpoints never substitute for scheduled full backups and are never pruned by full-backup retention. Checkpoint restore uses the existing isolated, non-issuing RestoreReview environment and explains its SQLite-only scope. Old Full/CorrectionCheckpoint packages remain readable with their original artifact verification. Restore never overwrites or activates live data.

## Manual operator checklist

Use the unchanged `D:\TandisInvoice\TestOutput\Stage91-Print-TEST-cd9e83f478\Start-DEMO.cmd`; no seed/provision command is needed.

1. Open an existing complete application-issued invoice, including a previously synced or reported one. Start correction and verify number, seller/bank and tax rate are locked.
2. Edit authorized buyer/items/details, verify manual prices, enter a reason and confirm. Check the same number, one current invoice, updated totals and read-only earlier history.
3. Check unchanged tax status/history, latest summary/last-sale price and current print/PDF. Original Excel must remain unchanged.
4. Verify cancelled/imported/conflicting/incomplete invoices stay protected. Discard an unsaved correction and confirm no invoice change.

Automated checks use disposable fixtures and model/service tests. No existing TEST/production environment is launched or seeded, and no desktop automation or manual GUI checks are performed.

## Validation

- Final focused Release run: **219 passed, 0 failed, 0 skipped**, test duration **95 s**, measured wall **105.97 s**. Coverage includes SQLite-only issuance with locked/changed workbooks and a failing legacy queue trigger, synced and reported/unknown-tax corrections, unchanged reporting/sync records, policy options, incomplete/imported/conflicting sources, immutable revisions, stale/concurrent saves, rollback, current summaries/prices/detail/print-source reloads, integer-Rial calculations, numbering, categories/manual prices, legacy export recovery and checkpoint/full-backup isolation.
- One final Release solution build passed with **zero warnings/errors**, **102.29 s** MSBuild and **103.52 s** measured wall. The final test command used `--no-build`; no publish or packaging.
- Development validation passed 92 existing focused checks, 217 relevant regression checks, then 22 checkpoint/policy/model checks after final safeguards. New checkpoint fixtures initially flagged absent optional staging files and compared recovery against a pre-sync document; both assertions/handling were corrected before final validation. Copy/destination failures still abort checkpoint creation, and unsafe paths do not discard other valid artifacts.
- All **522 existing Reference/TestOutput workbook/SQLite files remained byte-identical** to the initial preservation manifest. Reference SHA-256 remains `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`. The existing TEST launcher was read without execution and still points to the updated Release executable. The full unrelated suite was intentionally skipped.
