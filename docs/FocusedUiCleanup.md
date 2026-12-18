# Stage 9.2.1 — Focused UI cleanup and input validation

The existing Stage 9.1 isolated TEST launcher still targets the current Release executable:

`D:\TandisInvoice\TestOutput\Stage91-Print-TEST-cd9e83f478\Start-DEMO.cmd`

Its existing `Environment/Data/company.db` contains 12 invoices at this stage's start. No seed, migration, import, account edit, status edit, issue or cancellation was performed against this environment. Automated write tests use disposable isolated fixtures.

## Current workflow

- فاکتور کل retains its 12 columns and all filtering, sorting, totals and import actions. Long reports, source paths and repeated warnings remain accessible under گزارش و جزئیات.
- Open an issued application invoice and use تغییر وضعیت مؤدیان beside ابطال فاکتور. The menu offers اعلام شده and اعلام نشده; each selection requires a descriptive confirmation. The existing transactional service preserves actor/audit history, rejects stale states, cancelled invoices and conflicting identities, and never clears the ever-reported correction restriction. No transmission to tax services or Excel occurs.
- Historical summary/detail, file preview and archived revision viewers remain read-only. Existing historical manual-status metadata is retained. Cancelled application invoices display باطل شده automatically without replacing stored tax metadata.
- Buyers show name, person type, identifier and phone. Activity controls are hidden; legacy inactive values and invoice references are retained. Legal identifiers accept at most 11 digits, individual codes at most 10. Non-empty values must have the exact type-specific length at save. Empty optional values remain allowed, and old invalid values are preserved until explicitly corrected. Changing person type never truncates an existing identifier.
- Bank accounts accept 24 digits beside a fixed IR prefix and 16-digit cards. Typing/paste rejects excess digits as a whole; save rejects incomplete non-empty values. Persian/Arabic digits normalize with leading zeroes intact. No new bank fields were introduced.
- Account information is legacy free text used in the bank snapshot and invoice display, rather than a structured required input. Its form inputs are hidden because bank name, IBAN and card cover the normal workflow. Existing stored information still loads and saves with the account and remains in historical issued snapshots. Account edits never rewrite issued invoices.

## Validation and execution times

- Initial parallel MSBuild attempt stopped after 29.21 seconds with no diagnostics. The single successful Release solution build used `dotnet build TandisInvoice.sln -c Release --no-restore -m:1 -nr:false -v:minimal`: 101.61 seconds, zero warnings and errors. No application rebuild, publish or portable packaging followed.
- Focused scope: `FocusedUiCleanupTests`, `BusinessWorkflowTests`, `InputControlTests`, `SummaryColumnFilterTests`, `UnifiedSummaryTests`, `UnifiedInvoiceViewerTests` — 88 cases.
- First run: 87 passed, one new offscreen snapshot test checked before its binding settled (32 seconds). Added a dispatcher-idle yield to that test only and recompiled only the test project with `BuildProjectReferences=false`.
- Second run: 87 passed; the pre-existing long-invoice WPF rendering test hit its 40-second timeout (66 seconds overall). That test passed in an isolated no-build rerun (25 seconds). Every case in the focused scope passed after the test-only timing fix; the full suite was intentionally skipped under this task's instructions.
- Live read-only UI review: opened the current Release executable using the exact executable and isolated database arguments in the existing launcher; verified compact summary, issued-invoice status button placement and both menu choices, four-column buyer list without activation controls, and fixed IR bank input with legacy information absent. Dismissed the status menu and closed the application without saving.
- Reference workbook SHA-256 matches `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`. Protected-file verification compares SHA-256 for 510 existing SQLite/workbook files under Reference and TestOutput. Local manifests, TRX files and temporary helpers remain ignored under `.local`.

## Optional office acceptance checks

Use disposable test records for save operations: switch buyer type, paste 10/11/overlong digit values, verify incomplete saves fail, switch/reopen bank accounts and confirm one IR prefix, and report/unreport an eligible invoice before verifying the permanent correction restriction. Do not change the existing office TEST records just to repeat these automated assertions.
