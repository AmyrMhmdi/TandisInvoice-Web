# Stage 9.6D.1 — Full-backup performance investigation

The actual TEST manifest was inspected read-only. Its 30 payloads are one SQLite database, one connected workbook and 28 synchronization artifacts: 14 paths in ExcelBackups and 14 in ExcelStaging. Workbook payloads total 415,068,243 bytes (about 396 MiB), with 15 distinct SHA-256 contents. The numbered destination filenames are packaging names, not additional invoices. `CollectFiles` includes existing BackupPath/RetiredPath artifacts from completed as well as pending synchronization history. SQLite authority for issuance/corrections does not change this full-backup recovery scope.

The original code copies each source path once. It hashes the source, verifies the flushed destination hash, hashes package payloads during sealing, then freshly checks completed packages during retention. It also decompresses/parses every workbook at sealing and again during retention, including identical bytes at different paths and the newly sealed package. With the isolated fixture and one prior full backup, that means 87 workbook validation passes across only 15 distinct contents.

The change reuses the existing operation-local `WorkbookValidationScope` through full-backup sealing and retention. SHA-256 hashes and lengths are freshly checked before a content proof can be reused. Every distinct workbook content is structurally validated; no filename/mtime trust, persisted cache or omitted copy is introduced. Database integrity, foreign keys, identity, manifest sealing, inventory/path checks, writer barrier, atomic publication, retention rules and recovery prechecks are retained. Standalone Verify, automatic due-check inventory and Restore continue their existing fresh validation.

## Isolated measurements

Both runs used the same fixture shape: 29 workbooks, 15 distinct contents, one prior full backup and 30 output payloads. Sources were read-only copies in a disposable fixture; only those copies received synthetic version markers. Existing TEST, production and Reference files were not changed. Fixture workbook bytes are larger than the real TEST package; these are comparable local before/after measurements, not a promise of the operator's exact duration.

| Stage | Before (s) | After (s) |
|---|---:|---:|
| SQLite online copy | 0.024 | 0.020 |
| Database integrity | 0.010 | 0.009 |
| Workbook source SHA-256 | 5.783 | 5.060 |
| Workbook copy + flush | 3.274 | 3.158 |
| Destination SHA-256 | 6.146 | 5.764 |
| New package payload hashes | 5.201 | 5.657 |
| New package ZIP/XML validation | 79.087 | 30.450 |
| Retention payload hashes | 11.364 | 10.664 |
| Retention ZIP/XML validation | 121.542 | 0.187 |
| Full Create wall time | 233.733 | 62.213 |

Fixture: 495,332,566 workbook bytes (472.39 MiB), 159,744-byte database. Full Create improved by 73.4%. Fixture setup, creation of the prior backup, compilation and post-run source-preservation assertions are excluded from the measured Create interval. Minor manifest, inventory and publication time accounts for the remainder; grouped timings elsewhere in the diagnostics overlap and must not be added twice.

## Validation and remaining costs

- Both representative runs preserve all 29 workbook payloads, original paths/content hashes and the source database. The final output remains a normal complete backup with manifest.json and manifest.sha256.
- Focused tests check restoration of every repeated-content path, fresh-operation proof scope, damaged payload hashes, malformed XML with repaired seals, resealed invalid databases, corrupt-package retention, online WAL backup, interrupted synchronization recovery, locked Excel and partial-failure safeguards.
- Heading/reload spacing is checked offscreen at narrow and wider widths. The operator-supplied PNG is decoded from the packaged resource without showing a window.
- Every payload still incurs necessary copying/hashing, and every distinct content still needs ZIP/XML validation. More old backups or different historical contents increase retention time. Network destinations, antivirus and storage conditions were not simulated. Manual Verify/Restore and automatic due checks can still be slow; this focused change optimizes full Create without changing those safeguards. No GUI walkthrough or real TEST backup was run.
