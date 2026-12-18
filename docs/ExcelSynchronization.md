# Stage 5B — test-only Excel synchronization

Production synchronization is disabled. Settings accepts an existing compatible `.xlsx` directly inside this project's `TestOutput` folder. Reference, paths outside that folder, recovery copies, alternate data streams and reparse-point paths are rejected. The app finds the project from its executable's ancestors; when that test environment is unavailable the ordinary app can still open, without enabling an unrestricted Excel connection.

## Office workflow

1. Close the working workbook in Excel. In Settings, use **اتصال Excel — فقط حالت آزمایشی (TEST)** to select the test copy. Its path and readiness are shown. Company settings and the Excel connection are saved separately.
2. Choose an unused proposed invoice number. Preview and the issuance transaction both check numeric sheet names and all invoice numbers in summary column C, including numbers outside Table1, alongside existing SQLite numbering checks. A locked, changed or unreadable connected workbook blocks issuance without consuming a number. An unconnected app continues to issue only in SQLite.
3. After confirmation, issuance and a Pending synchronization job commit together. The desktop then attempts Excel synchronization. The invoice is already issued and read-only even if Excel fails. The invoice list/details show Pending/Completed/Failed, the destination, and a Persian error where applicable. Use **ارسال به Excel / تلاش مجدد** after closing Excel or resolving the reported problem. Do not issue the same invoice again.
4. Existing Issued invoices can also be synchronized manually. Completed jobs are not appended again. Their status records the last validated synchronization to their stored destination. The list's connection banner separately reports an externally changed or unavailable current workbook.
5. Keep the working copy closed while the app checks/issues/synchronizes. Open it afterwards for office work. This stage detects external changes and stops; it does not merge or silently accept them. Restore/check the verified backup with support when needed. Selecting the same changed file does not reset the expected hash. A different workbook cannot strand unresolved issued/prepared jobs.

Cancellation, replacement and numbering remain database workflows. Cancelled numbers remain reserved. A cancellation before export prevents writing its invoice; an already prepared publication can be recovered without reverting Cancelled status. Existing Excel invoices are retained as historical issuance snapshots; this stage does not rewrite them with cancellation annotations. A replacement keeps its own number and synchronization job.

## Durability and file publication

Schema version **6** adds STRICT `ExcelConnection` and `ExcelSyncJobs` tables and guards. Existing tables/snapshots/numbers/history/audit are not rebuilt or rewritten. Migration is transactional, with preservation and rollback tests. Each job keeps its immutable destination, status, timestamp, error and, once prepared, base/output hashes plus staging/backup/recovery paths.

- Synchronization takes a test-directory exclusive gate. It opens the working file with a Windows handle denying read/write/delete sharing, verifies its configured SHA-256, and creates a flushed backup whose SHA-256 is independently verified in `TestOutput/ExcelBackups`.
- The Stage 5A package engine appends to the existing workbook. Table1's current total row is discovered rather than fixed at row 5. Existing rows, filters, styles, formulas, print areas and invoice parts are preserved; only the new row and moved total are changed. Sparse/self-closing blank rows from Excel saves are supported. Generated invoices retain the accepted A4 landscape one-page settings and readability guard.
- Output is generated in `TestOutput/ExcelStaging`, flushed, reopened, and checked for XML/relationship validity, sheet number/final total and exactly one matching summary row with correct cached amounts and formulas. The output hash and paths are committed as a durable prepared record before publication.
- Publication renames the held old handle to a unique recovery path, then renames the held validated staged handle to the working path **without replacement**. Both handles stay exclusive through the completion transaction. This uses Microsoft's [SetFileInformationByHandle](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle) and [FILE_RENAME_INFO](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_rename_info) with `ReplaceIfExists=false`. An unexpected file created in the short naming gap is retained, never overwritten.
- SQLite and Excel are not claimed to be one atomic transaction. If interrupted in the naming gap, the prepared journal, validated staged file, retired original and verified backup allow recovery. If publication finished but SQLite completion did not, recovery recognizes the exact durable output hash, validates it and completes the job without appending again. Only then are connection hash and Completed state committed together. Startup resumes Pending jobs; Failed jobs remain visible for manual retry. Unknown or changed files stop recovery safely.

Backups and recovery files are retained. Do not edit `ExcelStaging` or remove its recovery files while a job is unresolved. Office printer selection and readability still need the final manual check on the actual printer.

## Isolated pilot acceptance

Generate a fresh test workbook and a separate sample database without touching the normal user database:

```powershell
dotnet tools/TandisInvoice.ExcelPrototype/bin/Release/net10.0/TandisInvoice.ExcelPrototype.dll --project-root D:\TandisInvoice --pilot-demo --output "فاکتور ها - آزمایش اتصال Stage5B.xlsx"
```

The command prints the isolated `TestOutput/PilotDemo-<id>` database root. It creates and validates sheets **2129 (7 items)** and **2130 (2 items)**. Invoice **2131 (1 item)** is issued in that sample database and deliberately left Failed by a real exclusive-file lock, so the retry UI is ready to test. The next proposed number is **2132**. This deliberate demo failure does not change the working workbook or lose the issued sample invoice.

Open the desktop against that printed sample root:

```powershell
& .\src\TandisInvoice.App\bin\Release\net10.0-windows\TandisInvoice.App.exe --pilot-data-root 'D:\TandisInvoice\TestOutput\PilotDemo-<printed-id>'
```

This optional developer launch flag accepts only an existing database below TestOutput. The native caption identifies the isolated TEST database. Ordinary launches retain the existing per-user database location.

Acceptance checks:

1. Settings shows TEST, the generated file path and readiness. Try selecting Reference or a file outside TestOutput: connection must be rejected.
2. Invoice list shows 2129/2130 Completed and 2131 Issued with Failed Excel status. Open 2131: snapshots are read-only and the error explains retry. Keep Excel closed and retry once; status becomes Completed. Repeat via reload/reopen: there must be one sheet 2131 and one summary row for it.
3. Open the workbook and inspect 2129/2130/2131: 7/2/1 items; original 2126–2128 unchanged; summary rows 5/6/7 and total row 8; amounts reconcile; filters and formulas work. Each generated invoice's Ctrl+P preview should be A4 landscape, fit 1 × 1, 1 of 1, complete notes/signatures/bank information, readable codes and no `###`.
4. Close Excel, create a sample draft and try number 2128 (Excel-only in the isolated SQLite database): issuance must be blocked before confirmation. Use 2132 or another unused number and issue; verify one new sheet/summary row and Completed status. A second click/retry must not duplicate it.
5. With the workbook open in Excel, try issuing another sample draft: the check should fail without allocating a number. Close Excel and retry. Verify timestamped verified backups exist in ExcelBackups.
6. For external-change testing, use a separate disposable pilot run: modify/save its connected workbook in Excel, close Excel, then check the app connection or synchronize. The app must stop with a Persian external-change message and preserve that file. Startup/crash boundaries, locked-file failures, publication collisions and concurrent retries are also covered by automated tests; no production workbook is used.

Reference SHA-256 must remain `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`.

## Validation result

All 273 automated cases pass, including the previous 233 cases. Release build: zero warnings/errors. New coverage includes transactional queue/issuance rollback, Excel-only duplicates, locks, verified backup/copy creation, concurrent retries, every durable crash boundary, sparse summary rows, preserved earlier print settings, unexpected external changes/publication collisions, cancellation during export/recovery, migration rollback/preservation, and desktop view-model connection/retry behavior. The fresh full-size pilot package passed CRC/XML/relationship validation and independent checks of historical sheets/drawings/styles, the entire untouched summary tail, exact stored totals, print areas/settings, backups and durable job states. Reference SHA-256 remained unchanged. Native Stage 5B office acceptance is left to the manual steps above.
