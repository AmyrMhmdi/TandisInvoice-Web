# Stage 9.5C.2 — complete SQLite correction recovery boundary

The unchanged TEST launcher explicitly targets `src/TandisInvoice.App/bin/Release/net10.0-windows/TandisInvoice.App.exe` and its existing pilot environment. Read-only inspection confirmed the companion Release DLLs contained Stage 9.5C.1's UI timing and workbook-validation-scope implementation. Their build time preceded the latest operator checkpoint. No TandisInvoice process was running; no process/window was launched or controlled.

## Actual workload and confirmed remaining cost

Read-only inspection of the latest existing TEST checkpoint manifest found **29 Excel payloads, 415,068,243 bytes, 15 distinct contents**, alongside a **262,144-byte SQLite database**. Counts from that sealed backup, opened read-only/immutable, were 20 invoices, 69 item rows, two corrections and 17 legacy sync jobs. No live database or company records were imported into tests.

The representative fixture uses the same invoice/item/history/job/file/content counts, with synthetic records and distinct versions of read-only Reference copies. Its external files total **495,332,218 bytes** (a conservative larger workload); the database is approximately 200 KiB. Stage 9.5C.1 still backed up the entire external legacy artifact history even though a correction does not mutate any of it. Its per-save hash cache cannot eliminate parsing each of 15 unique contents or copying/hashing all 29 files.

Measured before/after using the same representative service workload and Debug configuration, excluding fixture preparation and post-save assertions:

| Step | Before | After |
| --- | ---: | ---: |
| Eligibility/history/gate | 0.052 s | 0.017 s |
| Backup setup/writer barrier | 0.108 s | 0.037 s |
| Online SQLite copy | 0.054 s | 0.021 s |
| Initial database integrity/foreign-key/schema checks | 0.013 s | 0.008 s |
| Initial database SHA-256 | 0.004 s | 0.002 s |
| Workbook source hashes | 5.949 s | **0** |
| Workbook copying and destination hashes | 8.871 s | **0** |
| Workbook XML validation | 30.655 s | **0** |
| Seal/staged-package verification | 5.789 s | 0.084 s |
| Published-package verification | 7.086 s | 0.043 s |
| Writer recheck, persistence, revision/audit and commit | 0.044 s | 0.029 s |
| Complete service save, wall | **59.299 s** | **0.257 s** |

The initial after run was 0.263 s, consistent with the second 0.257 s run. The same representative environment's complete final-confirmation-to-UI-model completion took **0.263 s**: worker await **0.236 s**, current/history refresh **0.015 s**. This is an offscreen dispatcher/model measurement, not desktop interaction or a claim about rendered live-window timing. No timing thresholds are asserted in tests. Nested probes are not additive subtotals.

## Minimal complete correction recovery point

Only the SQLite transaction is changed by a correction. The entire online SQLite snapshot therefore contains its complete pre-save recovery state: all current invoices/items, number state, immutable prior revisions and hashes, buyer/seller/bank snapshots, financial values, cancellation links/history, reporting states/audits, master data, imports, and original Excel connection/job metadata. It also includes committed WAL data. No correction state must be recovered from Excel.

`CreateCorrectionDatabaseCheckpoint` reuses the existing online backup, safe destination/host policy, writer barrier, standalone destination database, integrity/foreign-key/schema/identity checks, payload/manifest hashes, flushed seals, staged verification and published-package verification. Its explicit `SqliteCorrectionCheckpoint` purpose permits exactly one Database payload. It does not enumerate/stat/open/hash/copy/parse external Excel paths. Atomic revision/audit persistence and eligibility/stale/number checks are unchanged.

This transaction recovery point is distinct from a combined database/Excel backup. **Full backups continue including and validating Excel artifacts**, and remain separately scheduled and subject to their existing retention. Existing workbook files/backups and historical Full/CorrectionCheckpoint packages are untouched and remain verifiable/restorable. Checkpoints do not suppress scheduled full backups or get pruned by their retention. The isolated restore report explains the SQLite-only scope; restored data cannot issue, revise or synchronize to any original workbook. This scope follows the explicit Stage 9.5C.2 authorization to exclude transaction-unrelated Excel work, while keeping full-system recovery separate.

What remains: required database backup/verification and durable destination I/O, approximately 0.21 s of the representative service save. Full Excel backup/export and validation of old mixed-artifact packages retain their heavier workbook processing; this stage does not optimize those independent operations. Slow backup destinations or much larger databases can still increase correction time.

## Validation

Model/service tests preserve repeated-submit guards, responsive dispatch, safe retry, rollback on interruption/audit failure, tax/cancellation/number rules and latest-revision summaries/pricing/print sources. Additional recovery checks compare every authoritative table after isolated restore, including committed WAL, previous revisions and legacy metadata; test locked external workbooks, unchanged full-backup strictness, old-package XML validation, corruption/resealed-database rejection and explicit scope enforcement. No existing TEST/production invoice is edited or launched.

- Final focused Release run: **97 passed, 0 failed**, VSTest **47.48 s**, measured wall **51.91 s**, with `--no-build`. Development validation passed the same 97 checks; the representative service and complete UI-model measurements passed separately.
- One final Release solution build passed with **zero warnings/errors**, **95.34 s** MSBuild, **96.87 s** measured wall. After building, the launcher's actual target directory was rechecked for `CreateCorrectionDatabaseCheckpoint` in the deployed Infrastructure DLL; the launcher itself was unchanged.
- All **796 protected files** (existing workbooks, SQLite databases, manifests/seals, TEST helpers/launchers and support JSON) remained byte-identical to the new initial preservation manifest. Reference SHA-256 remains `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`. No production/TEST database was written, seeded, migrated, restored in place or launched. No Computer Use, desktop interaction, screenshots, full unrelated suite, publish or packaging.

## Historical Stage 9.5C.1 measurements

Scope starts after the operator's final confirmation and ends after persistence and current/history refresh. Editor opening, other invoice workflows and backup scheduling/retention are unchanged. No existing invoice, including 2145, is used as a writable fixture.

## Confirmed bottleneck

An isolated fixture corrects one item to two, using one full-sized copy of the unchanged Reference workbook plus three identical legacy backup artifacts. Stage 9.5C validates copied workbook XML, validates the sealed staged package, then verifies the published package before writing the revision. Repeated decompression/parsing of the same bytes dominates the save. These are backup reads/copies, not legacy Excel synchronization or automation.

Measured with the same diagnostic test and Debug configuration on this host, excluding fixture setup and independent post-save assertions:

| Phase | Before | After |
| --- | ---: | ---: |
| Checkpoint creation, including staged validation | 19.127 s | 8.650 s |
| Final published-package verification | 12.059 s | 0.785 s |
| Eligibility/history/gate | 0.031 s | 0.037 s |
| Writer recheck, persistence, snapshots/audit, commit | 0.157 s | 0.197 s |
| Complete service save, measured wall | **31.383 s** | **9.676 s** |

This reproduction improves by approximately 69% (3.24 times faster). It is not a measurement of the operator's live database. File-copy/storage speed and the number of distinct workbook contents still affect duration. Every distinct content must still be fully parsed once per save, and verified checkpoint I/O remains mandatory. No timing threshold is asserted in tests.

## Verification reuse and safeguards

`WorkbookValidationScope` in `BackupPackage.cs` holds only hashes whose entire workbook XML/relationships were successfully validated during this save. Each source and copied destination is freshly hashed before reuse; each staged/final package verification still hashes every payload against the sealed manifest. Only XML parsing for byte-identical, already validated content is reused. A changed hash requires fresh XML validation even if a manifest was rewritten/resealed. A failed validation never produces a proof. The scope is discarded after the save, and public Verify/restore/full backup paths retain complete uncached validation.

Online SQLite backup, database integrity/schema/foreign-key/identity checks, safe paths, all artifact payloads, explicit missing-artifact records and final published-package verification remain. The output gate, number/eligibility recheck under the immediate writer transaction, immutable before/after snapshots, reason/confirmation, tax history, atomic audit and stale-revision guards are unchanged. Failed/interrupted saves cannot partially write a revision. No schema changes or stored data rewrites are introduced.

The existing `Task.Run` save and synchronous busy/command guards already prevent UI-thread backup work and duplicate submissions. Model tests pause the real native backup on its worker, exercise repeated command/direct submissions, and run a dispatcher heartbeat without creating any windows or controls. Failed-save tests retain edits and allow one explicit retry. Short progress messages distinguish verification/saving from current/history refresh.

## Diagnostics and validation

`OperationTiming` writes redacted phase durations to the existing .NET Trace listeners only, with internal observers for isolated tests. `InvoiceCorrection.Save` covers eligibility/history, checkpoint creation/final verification, writer/recheck, persistence, archive/audit and commit. Correction backup timings distinguish online database copy/integrity, artifact inventory/copy/XML, sealed-package verification and publication. `InvoiceCorrection.UI.SaveAwait` and `.Refresh` distinguish worker completion from UI/history refresh. No always-on log files, invoice fields, filenames or paths are added.

Use the unchanged existing TEST launcher only for an operator's own checks. No Computer Use, desktop/GUI automation, screenshots, live database launch, seeding, publish or packaging is performed by this task.

- Final focused Release validation: **93 passed, 0 failed**, VSTest **47.46 s**, measured wall **52.01 s**, using `--no-build`. Coverage includes native checkpoint/restore, full backup safeguards, current-only summaries/pricing/print-source reloads, same-number revisions, cancellation/tax/snapshot preservation, stale/concurrent writers, new tamper tests and duplicate-click/dispatcher/interruption/retry model tests.
- One final Release solution build passed with **zero warnings/errors**, **97.19 s** MSBuild, **98.55 s** measured wall. Development focused validation also passed 93 checks; the separate reproducible before/after performance test passed in both versions.
- All **582 existing Reference/TestOutput workbook/SQLite files** remained byte-identical to this stage's initial manifest. Reference SHA-256 remains `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`. The unchanged `D:\TandisInvoice\TestOutput\Stage91-Print-TEST-cd9e83f478\Start-DEMO.cmd` still targets the updated Release executable. No existing database was launched or edited by validation.
