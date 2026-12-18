# TestOutput audit before Stage 7

Snapshot: 2026-10-18; 103 existing files. Read-only inspection; no files were moved, renamed, removed, migrated or overwritten. The complete per-file size, SHA-256, purpose and known DB references are in [the inventory](TestOutput-Inventory-Stage7.csv). The inventory records the pre-Stage-7 state, not the new demo.

## Historical databases

| Existing database/root | Schema | Invoice states | Excel states | Purpose |
|---|---:|---|---|---|
| `TestOutput\Demo-6d0a3994fd42441d9c37e947cdc7dc47\Data\company.db` | 5 | Issued: 1 | No durable Excel integration at that schema | Stage 5A export demonstration |
| `TestOutput\PilotDemo-58dd77cc61484334a3c471815cac25de\Data\company.db` | 7 | Cancelled: 1, Draft: 1, Issued: 2 | Completed: 2, Failed: 1 | Stage 6A recovery demonstration |
| `TestOutput\PilotDemo-58dd77cc61484334a3c471815cac25de\RestoreTests\Review-2022631b6e7f41c9a6c09e3a0531686d\Data\company.db` | 7 | Cancelled: 1, Draft: 1, Issued: 2 | Completed: 2, Failed: 1 | Read-only restore review: not an issuing copy |
| `TestOutput\PilotDemo-a86fa40d2f6145599096ee60f9c43f04\Data\company.db` | 6 | Issued: 3 | Completed: 2, Failed: 1 | Stage 5B external-change/failure acceptance |
| `TestOutput\PilotDemo-c71a6710afa743f2967194fa1643b575\Data\company.db` | 6 | Issued: 5 | Completed: 5 | Stage 5B original pilot acceptance |
| `TestOutput\Stage6A-Backups\TandisBackup-20261018-084025-a7ed2785eeca4f868e8423b0f67499cc\database\company.db` | 7 | Cancelled: 1, Draft: 1, Issued: 2 | Completed: 2, Failed: 1 | Sealed backup DB: never launch or edit |

## Working workbooks and recovery artifacts

- `فاکتور ها - آزمایش اتصال Stage5B.xlsx`: linked to PilotDemo-c71a…, five completed synchronization jobs at inspection. Historical acceptance file, not the Stage 7 demo.
- `فاکتور ها - آزمایش تغییر خارجی Stage5B.xlsx`: linked to PilotDemo-a86f…, two Completed and one Failed job. It was deliberately used for external-change acceptance. Do not reconnect or repair automatically.
- `فاکتور ها - آزمایش بازیابی Stage6A.xlsx`: linked to PilotDemo-58dd…, two Completed and one Failed job. Cancellation/replacement history and a separate sealed backup/review exist. Failed state remains unresolved; no retry was performed during audit.
- Stage 5A Persian-named test/print outputs plus `print-compat-check.xlsx` and `print-dpi-check.xlsx`: export, layout and one-page printing experiments. All are historical artifacts.
- `*.source-<id>.xlsx`: original-source recovery copies from earlier export runs; not working workbooks.
- `ExcelBackups/invoice-*.xlsx`: verified original bytes before each synchronization; the inventory links known job IDs/statuses where present.
- `ExcelStaging/previous-*.xlsx`, `stage-*.xlsx`, and the gate `pilot.lock`: publication/recovery artifacts. A completed or unreferenced artifact is not automatically disposable. Some records keep paths to files already absent before this audit; no attempt was made to recreate or clean them.
- `BackupRestoreCheck/invoice-2-2c31b122ed4e48df84c03d10dd9a0f98.xlsx`: separate manual backup inspection copy, matching a historical Stage 5B backup filename.
- `Stage6A-Backups/TandisBackup-20261018-084025-a7ed2785eeca4f868e8423b0f67499cc`: complete manifest-sealed DB + Excel/artifact backup. Keep all payloads and seals together.
- `PilotDemo-58dd…/RestoreTests/Review-2022631b6e7f41c9a6c09e3a0531686d`: previously validated read-only recovery review, with original-to-copy mappings and report.
- `DeploymentStage6A`: prior Windows Release publish. Its executable is the ordinary app, so it is not the recommended demo entry point.
- `Stage5B-acceptance.md`: earlier pilot instructions/acceptance notes; retained.
- `~$print-dpi-check.xlsx` and `~$فاکتور ها - چاپ تک برگ.xlsx`: pre-existing Excel owner files. Their presence alone does not distinguish an active lock from a stale one. They were not removed.

## Stage 7 organization decision

Create new paths only: `TestOutput/TandisInvoice-DEMO/` for App, Tools, Environment and complete Backups; `TestOutput/TandisInvoice-DEMO.xlsx` is its single connected working workbook. The current security rule requires working workbooks directly in TestOutput; it is deliberately not relaxed to allow arbitrary paths. Existing technical Excel staging/backups remain where the engine expects them. The demo startup banner and dedicated launcher make the new environment explicit.

No legacy pilot was opened in the application or migrated during this stage. The reference workbook and normal LocalAppData database are fingerprinted separately for unchanged-byte verification. Reset creates another uniquely named environment; it never deletes or rewrites any historical artifact.
