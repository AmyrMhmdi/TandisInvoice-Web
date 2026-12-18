# Company Settings — browser/persistence acceptance FINAL PASS

Operator browser feedback PASS. Final read-only integrity check PASS: exactly one new successful company request; changed editable fields CompanyName/Province/City/DefaultTaxBasisPoints. All 15 unrelated table fingerprints, protected company fields (including banks, counter, CreatedAt and NULLs), prior requests and permissions unchanged. The existing unchanged/enabled CompanySettings_Touch trigger legitimately advanced UpdatedAt within the owned 15-minute session; its hash matches retained accepted evidence. No SQL object/permission repair or company restoration was performed. Owned host stopped/already exited; port 5190 free. Evidence: `C:\Users\Amyr\AppData\Local\Temp\TandisCompanySettingsAcceptance-Completion\Before.json`, `Postcheck.json`, `FinalCleanup.txt`. Do not repeat this completed acceptance. Live replay/stale/concurrent-connection scenarios were not separately exercised; focused offline contracts cover their behavior.

Final WPF reference: `SettingsView.xaml`, `SettingsViewModel.SaveAsync/Reset`, `MasterDataValidation.Normalize(CompanySettings)`. Existing shared DEMO-style fields/layout are reused by the real SQL view. The DEMO source remains explicitly separate; it never substitutes for failed SQL reads.

## Delivered

- Real singleton GET, detached editing, Cancel, reload/discard confirmation, Core validation per field, raw Persian input, real guarded save and fresh GET confirmation. Field errors focus the first invalid control; Edit cannot submit. A synchronous submission lock blocks rapid double Save before React rerenders. No automatic write retry.
- Full company identity/contact/address/default-tax fields: CompanyName, EconomicNumber, NationalIdentifier, PostalCode, Province, City, Address, Phone, DefaultTaxBasisPoints. Core remains authoritative; no JS validation/calculation formulas. Int64-safe wire strings remain unchanged.
- Existing 010 provides atomic original-value conflict protection, actor/key/payload-bound replay and NULL-preserving update behavior. No migration or permissions change required. Lost/ambiguous results retain the exact request for explicit same-key retry; stale results preserve local input and require reload. Actor changes fail closed.
- Empty legacy CompanyName is displayed unchanged with an explanation. Only an explicit user Save with a Core-valid chosen name can initialize the current singleton, with confirmation. No automatic name/backfill/seed, historical snapshot update or restoration to the invalid blank name. Original raw values/NULLs are retained in acceptance evidence.
- Real bank management remains independently wired; legacy company bank text stays read-only. This slice does not resolve the separate bank-browser integrity discrepancy or repeat bank checks/writes.

## Intentional parity boundaries

Final WPF exposes advanced NextInvoiceNumber editing; 010 deliberately excludes numbering. Web counter remains read-only until a separate numbering workflow is approved and regression-tested. Excel TEST connection remains deferred by project rules. Legacy bank fallback fields are preserved, not rewritten by company Save; final WPF uses the separate account workflow when available. No claim of complete advanced-settings/Excel parity.

Changing default tax/company values must never reprice open/saved invoices or replace historical seller snapshots. Applying current settings to a genuinely NEW invoice remains a separate integration gap on WpfParity.md. 010 uses original-value concurrency and does not detect ABA; no revision/rowversion or new SQL design is introduced here.

## One grouped browser acceptance — separate approval required

Static startup command (prepared only):

```powershell
& 'C:\Users\Amyr\AppData\Local\Temp\TandisCompanySettingsAcceptance-Completion\Start-CompanySettingsAcceptance.ps1'
```

One 15-minute Windows-authenticated standard-runner session at `http://127.0.0.1:5190/`, ONLY `SandboxCompanySettings:WritesEnabled=true`. Draft/customer/product/issue/bank writes OFF. Existing local TANDIS_TEST/TandisWeb_Sandbox only. Baseline of all 17 current tables, raw singleton/NULLs, prior request records and permissions captured before host startup. No fixed bank-count assumption, new fixtures, automatic POSTs, migrations, credentials changes or security setup. Existing bank records (including the unexpected third DEMO bank) remain untouched.

Within the company/tax form the user may freely test the allowed fields; no artificial two-save limit. Test Edit/Cancel/reload, invalid name/postcode/economic ID/phone/tax and Core field feedback, Persian digits, zero/fractional tax, multiline address, successful Save/reload/refresh persistence, and repeat editing. A valid chosen company name is an intentional retained sandbox setting; do not call it a temporary edit requiring restoration to the invalid blank. If another tab changes company settings, stale Save must preserve edits and offer reload; uncertain response retry must reuse its original key/body. Do not intentionally interrupt a successful response or create extra SQL test requests without agreeing on that operation first.

User reports number of successful saves and final chosen editable values (or captured final GET), plus any actual error. Only approved company fields may change; all other controls/data remain protected. No browser automation or scripted writes. Startup performs GET/SELECT readiness only; watchdog automatically stops only the recorded executable/PID/start-time after 15 minutes.

## After the user finishes (read-only)

Stop only the owned host, verify port free. Retain original `Before.json`; compare all tables except CompanySettings/SandboxCompanySettingsRequests with exact original fingerprints. Compare every NON-editable singleton column, including NULLs, bank fields, NextInvoiceNumber, IDs and CreatedAt exactly, except the lifecycle UpdatedAt owned by installed 001 CompanySettings_Touch. For that exception require the accepted trigger-definition hash, enabled state and UTC timestamp within the exact owned session; do not permit general metadata differences. For editable columns that remain unchanged semantically, verify their original stored NULLs survived. Confirm row count still one and final editable values match the user's choices/Core-normalized response. Compare every original request record exactly by GUID value; only N successful fresh-key saves may add N request records. Replay/validation/conflict outcomes must not add records. No AuditLogs/history/numbering changes are expected from 010. Retain actor/payload/response evidence privately; do not print full settings or credentials. On discrepancy, STOP without repair, deletion, restoration or more writes. Mark live acceptance PASS only after both manual UI and integrity checks pass.

## Verification checkpoint

Five new focused C# completion tests PASS; four targeted UI checks PASS; frontend build PASS. The subsequently requested final API Debug build with --no-restore PASS, exit 0, zero warnings/errors; passed tests were not repeated. Authenticated host/browser and fresh SQL persistence/integrity now PASS as recorded above. Advanced numbering/Excel and current-settings initialization of genuinely new invoices remain separate roadmap items; historical invoice snapshots were not changed.
