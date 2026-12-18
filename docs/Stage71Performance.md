# Stage 7.1 issuance measurements

Measurements used fresh, isolated copies of the full Reference workbook on this laptop. `--pilot-demo --profile --output <new-name.xlsx>` enables optional operation timers; it never changes the original workbook. These are individual observations, not a controlled benchmark or a guaranteed response time.

Before optimization, Excel duplicate-number scanning inside issuance took 4,466 ms on the first call and 2,627 / 2,586 ms on subsequent calls. The complete Excel synchronization took 12,665 / 11,520 ms. Verified backup took 252 / 210 ms, workbook generation 6,442 / 6,355 ms, and output validation 1,597 / 1,575 ms. The fixture's final attempt intentionally tests a locked workbook.

The reader now caches immutable used-number sets by the SHA-256 of the workbook bytes, bounded to eight entries. Every lookup still exclusively opens the current workbook, computes its SHA-256 and checks the durable expected hash. Changes invalidate reuse; SQLite duplicate checks remain transactional. No time-based or path-only cache is used. Backups, staged generation, output validation and crash recovery remain intact.

After optimization, the desktop-shaped preview then confirmation sequence measured:

| Operation | Observed time |
| --- | ---: |
| Cold preview duplicate scan | 2,857 ms |
| Complete preview | 2,904 ms |
| Confirmed issue duplicate guard | 158 ms |
| Complete confirmed database issuance | 326 ms |
| Verified Excel backup | 229 ms |
| Workbook generation | 6,500 ms |
| Output validation | 1,773 ms |
| Complete Excel synchronization | 8,901 ms |

A second direct issue with no preceding preview still required a cold scan (2,819 ms); its Excel synchronization took 9,200 ms. The optimization removes repeated parsing of identical workbook content between preview and confirmation. It does not remove the initial scan or the substantial generation/validation work. UI progress describes the current phase, explains that the issued invoice is safely stored while Excel finishes, and prevents repeated submission.

Artifacts remain in ignored TestOutput: `Stage71-Performance-Baseline.xlsx` and `Stage71-Performance-After.xlsx`, with their separate pilot databases/recovery artifacts. They are diagnostic fixtures, not the presentation workbook. The portable package is created separately from a fresh reference copy.

Validation: 23 focused tests and all 318 regression tests passed. Coverage includes cache invalidation, locked workbook rejection, busy/double-submission behavior, wheel routing, navigation, row opening, embedded branding, moving a portable package, interrupted synchronization recovery after moving, and isolated backup/restore. No financial calculations, invoice numbering rules, Excel layout, cancellation semantics or historical snapshots were changed.
