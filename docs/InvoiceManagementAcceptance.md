# Invoice Management checkpoint and grouped acceptance

## Delivered in this batch (offline)

- Existing SQL list/search/date/status/cursor pagination, draft save/reopen, Core validation/calculation, atomic issue/replay and print components are reused, not rebuilt.
- List single-row/keyboard/double-click selection and explicit New action. Main-menu New always requests a fresh document, not the last loaded invoice.
- Authenticated read-only initialization from current company/tax, Core Jalali current date and real bank list/default through installed readers. No counter allocation. Only NEW documents get current settings; loaded snapshots/rates/IDs/revisions/rows retain their saved values.
- SQL bank selection and category selection now work in the draft editor. Inactive/legacy products already stored in rows keep their exact names/units/prices. Manual prices (including zero) and existing row prices remain preserved.
- Real WPF last-sale lookup adapter/API/UI prepared using existing Core interface and unexecuted 013. Exact buyer/product IDs, issued IRR + audit evidence, current revision, replacement exclusion and ordering match WPF. Lookup errors are distinguished from no history; manual price is explicit, never silently repriced. Late responses are aborted/version-checked.
- Draft writes reflect the independent server gate; rapid duplicate Save/Issue prevented synchronously. Pending key/body retained; no automatic retry. Issue POST rejects foreign Origin; confirmed/replayed issue always freshly reopens current data rather than showing an obsolete stored response.
- Unsaved/modal/pending invoice state blocks navigation and warns on browser unload; Save/Cancel resolves it. Opening a different document asks only when edits would be lost.
- Issued/Cancelled records display stored amounts and seller/bank snapshots, not current master prices/banks or recomputed historical totals. Cancelled reopen and parent/replacement links are read-only. Lifecycle controls are capability-gated and disabled until the safe SQL prerequisites below exist.
- Core supplies editable/saved rial words and percentage text. Saved metadata and original financial rules remain authoritative. Existing print layout/fixtures unchanged; known PDF/font/pagination cosmetic acceptance gaps stay deferred.

## Genuine remaining blockers — do not claim full WPF parity

1. 013 focused read-only preflight PASS, retained baseline/hash in 013_ExecutionPlan.md. Installation still needs separate approval; 013 has NOT executed. Installed 001–012 remain unchanged; 004 stays deferred.
2. SQL lifecycle adapter/014 migration and checkpoint verifier/output-session lock are now implemented offline, including full persistence archives/hash chain, actor/key/payload replay, revision/conflict and atomic audit/status/parent links. 014 is NOT installed or SQL-validated; correction needs a privileged real isolated-restore receipt plus matching protected files. Host flags default OFF. No automatic privileged backup service or unsafe draft/issue fallback. See InvoiceLifecycleSqlContract.md and 014_ExecutionPlan.md; this is NOT verified live WPF parity.
3. Legacy non-positive invoice IDs and historical import/number reconciliation remain protected/deferred. No importing, renumbering or source data edits were attempted. Multi-user runtime races and physical PDF fidelity are not proven by offline tests.

## ONE grouped browser acceptance — prepared, NOT STARTED

Latest continuation: 18 NEW offline lifecycle SQL/adapter/checkpoint/authentication cases PASS; API Debug/no-restore build PASS, zero warnings/errors. React source unchanged, so no redundant frontend build/test. No SQL connection/write, migration, security setup or server/browser session. The older helper below deliberately has lifecycle writes OFF: do NOT start it as complete lifecycle acceptance. Use the grouped scenario in 014_ExecutionPlan.md after 013/014 installation, checkpoint provisioning and explicit new-DEMO write approval; then prepare one bounded helper with the exact approved gates. Existing IDs 1/2/3 stay read-only.

Prepared static startup (syntax checked, NOT executed):

```powershell
& 'C:\Users\Amyr\AppData\Local\Temp\TandisInvoiceManagementAcceptance-Prepared\Start-InvoiceAcceptance.ps1'
```

It refuses startup while 013 is absent, captures a fresh 17-table baseline and existing invoice IDs, uses the existing secure runner/watchdog, and performs GET readiness only. Separate approval must explicitly cover manual saves/issues of NEW DEMO documents and corresponding numbering changes.

After 013 installation/postcheck PASS, request ONE explicit approval for a bounded 15-minute standard-runner Windows-authenticated host at `http://127.0.0.1:5190/`, existing local TandisWeb_Sandbox only. Enable only draft writes and issuing; customer/product/company/bank writes OFF. Existing secure runner/owned PID + executable + start-time watchdog, no security setup, credential changes, migrations or builds in startup. No automated POSTs.

Capture a fresh baseline of all existing rows, IDs/revisions, requests, audit/history, company/counter/settings and banks. Do not impose arbitrary Save counts in the user-driven session. User may freely create clearly named NEW DEMO drafts, edit/cancel/reload, validate bad values/overflow and six-decimal quantities, test manual zero price/history/default fallback, choose a bank, select/date/filter/open records, save/reopen, confirm auto/manual available-number issuance and print/PDF. Every issuance explicitly confirms number/amount and becomes read-only. Only newly created DEMO invoice IDs may be saved/issued; existing IDs 1/2/3 and any other pre-session records are view/print-only. No correction/cancellation/replacement controls are available until their safe backend exists. Do not invent data or silently enable other module writes. Runtime retry/conflict tests must preserve original request keys; never automatically replay uncertain writes.

Post-session: stop only the owned host, verify port free; fresh read-only checks compare ALL pre-existing invoice/item/snapshot/history/audit/request rows exactly. Only new DEMO documents, their expected request/audit/status/reporting/reservation additions and Core-authorized number-counter progression may differ. Company identity/default tax/bank metadata/master records stay unchanged; account for existing Touch UpdatedAt only when the approved counter update triggers it. Match each issue number/status/revision and audit/history to the actual successful new key. Preserve all evidence/records; no deleting DEMOs or restoring counters. On discrepancies stop without repair or more writes.

Browser readiness remains conditional on 013 and separate write-session approval. One read-only 013 preflight ran; no migration, data write, host or browser acceptance ran. Complete-module acceptance must wait for the SQL lifecycle/backup prerequisites; do not start another partial acceptance implicitly.

Latest lifecycle verification: 10 focused C# cases and 3 offline React/transport checks PASS. C# first compile stopped at two xUnit2031 analyzer findings, corrected before tests executed; Node's first sandbox launch was blocked by EPERM, then the approved offline run passed. API Debug --no-restore build: zero warnings/errors; frontend TypeScript/Vite build PASS. No older passed suites repeated. Grouped helper remains prepared, not started; lifecycle writes explicitly OFF.

Verification: 13 new focused C# tests PASS; 10 new UI/transport tests PASS (8 initial + 2 additional, no passed tests repeated). Initial test compilation required a missing System.IO import; zero tests ran on that attempt. The frontend's reported effect-variable shadowing was fixed. Final API Debug --no-restore and latest frontend builds PASS; API zero warnings/errors. Scoped diff check PASS. 013 was never executed or SQL-server-validated. User data, installed migrations, dependencies and original WPF source were not modified; no commit.
