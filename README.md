# TandisInvoice — Stage 8.2 (DEMO-only historical summary import)

## Stage 8.2 safe historical summary import

Stage 8.1 was secured separately as `b84e4b9`. The fresh `TestOutput/TandisInvoice-HistoricalImport-DEMO-8.2/Start-DEMO.cmd` enables explicit-confirmation imports in **فاکتور کل**; old demos and normal databases retain preview-only behavior. The launch package starts with no imported history. Stored summaries load from SQLite on reopening, retain all 12 original fields and original invoice-number text, and remain separate from complete invoices/items. Cancellation statuses are preserved and excluded from valid sales totals.

Imports require an unchanged, validated preview, a verified online SQLite backup, and one immediate transaction. SHA-256 source identity and row fingerprints prevent duplicate imports; conflicts with assigned invoice numbers (including cancelled/legacy numbered drafts) or differing historical records stop the entire file without overwriting. File contents stay read-only leased through commit. A held connection's SQLite data version detects changes during backup, preventing an import against a changed pre-import snapshot. Batch metadata includes source hash/name/path/length/sheet, raw headings, validation results, UTC time, user/host, and verified backup identity. Immutable triggers protect imported rows and batch metadata.

The storage addition is a separately versioned **DEMO extension v1**, provisioned transactionally only while creating an empty new portable package, using `HistoricalImportSchema`, `HistoricalImportBatches`, and `HistoricalInvoiceSummaries`. Core schema 7 and the existing online backup/isolated restore contract stay unchanged; backups automatically include the whole SQLite extension. No normal startup migration modifies production or previous demo databases. Numbering, issuance, Excel synchronization, printing and backup engine code are unchanged. Synthetic numbers never advance the counter or become production reservations; the page reports current/future numbering overlap for later reconciliation.

See the [Persian import/acceptance guide](docs/HistoricalSummaryImport.md). Create-only preparation adds `--historical-import-demo` to the existing portable-package tool. Developer acceptance uses `--historical-import-check <source.xlsx> --confirm-demo-import`, always creating a new isolated validation database, checking real-file import/reimport, offline persistence and read-only recovery. It does not import into the runnable demo or accept an existing target database.

Validation: **49 focused checks and all 371 tests pass**, including persistence, original fields/metadata, idempotent file/renamed-copy reimport, conflicting issued/cancelled numbers, atomic rollback, failed/unverified backups, changed sources/confirmed previews, concurrent DB writes, read-only restoration, immutable history and DEMO-only migration guards. An existing UI cleanup race was corrected by awaiting its pending dashboard load in the test. Release build is warning-free. The real sample acceptance run imported 100, skipped 100 on reimport, retained 12 cancelled/88 non-cancelled with 12,559,606,972 IRR valid total, and restored the same history read-only. The issuing counter stayed 2129 and no complete invoice was created. All 1,950 pre-existing files retained their hashes, including input/Reference, normal DB and old demos.

The self-contained Windows x64 publish and packaged-runtime/backup checks passed with all dependencies hash-matched. The runnable DEMO has extension v1 provisioned, zero historical imports and its existing proposed next number 2132, ready for a first explicit manual import. Its Persian guide is also included as `IMPORT-GUIDE.md` inside the package. No extended GUI automation or production activation was performed.

## Stage 8.1 historical summary preview

The new **فاکتور کل** sidebar page reads worksheet cells directly, independently of Table1 metadata. Its 12 original A:L headings retain their exact spacing/order in a compact blue/white RTL grid with horizontal scrolling and typed sorting. Search, Jalali year/period, status and problem-row filters combine. Cancelled and rejected rows stay visible; only accepted, non-cancelled rows contribute to filtered sales totals. This adds no SQLite import, migration, issuance or synchronization behavior.

The reader checks required fields, positive/canonical invoice numbers, duplicates (rejecting all conflicting rows), Jalali dates/year/period, whole nonnegative rial amounts, net + VAT = final, Excel fraction rates, cached-formula errors and summary totals. Optional contract numbers may be empty. Unknown structure, malformed XML/ZIP, locked files and unsupported content yield Persian errors. Missing totals are reported; incomplete formula caches reject affected rows. Formula caches are used without executing formulas or refreshing external links, and their limitation is visible in the report. Template totals include all rows; `جمع معتبر`/cancellation-excluding SUMIFS totals exclude cancelled rows. Export, print, backup and cancellation-reporting code is unchanged.

Initial read-only inspection of the supplied sample found 100 invoices numbered 3001–3100: 31 declared, 57 undeclared and 12 cancelled. All row amount identities and the cached valid totals reconcile: net 11,417,824,520 + VAT 1,141,782,452 = **12,559,606,972 IRR**. Row 102 is the valid totals row and is excluded from invoice counts. The application reader independently verified 100 accepted, zero rejected/duplicates and the same total. The named sample's expectations are checked explicitly; other workbooks are not forced to contain these counts/numbers.

For isolated manual acceptance, launch `TestOutput/TandisInvoice-SummaryPreview-8.1/Start-DEMO.cmd`, choose **فاکتور کل**, then select `TestOutput/ImportSamples/Tandis_100_Invoices_Clean.xlsx`. The new demo's normal sample database is separate and contains no imported historical invoices. Earlier DEMO packages remain unchanged. See the [Persian preview guide](docs/HistoricalSummaryPreview.md). Developer read-only validation: `TandisInvoice.ExcelPrototype --project-root <repository> --summary-preview <xlsx>` (nonzero exit on validation errors).

Validation: **32 focused checks and all 354 regression tests pass** with no skips. Release build and self-contained Windows x64 publish succeed without warnings/errors. Coverage includes broken/missing Table1, worksheet rows beyond its range, totals-row exclusion, duplicate canonical numbers, invalid required/numeric/date/status fields, missing formula caches/Excel errors, expected-sample discrepancies, source read-only hashes, combined filters/numeric sorting, 12-column RTL presentation, failed-load clearing, and unchanged SQLite bytes after preview. All 1,517 pre-existing files retained their preservation hashes. Extended GUI automation was skipped; visual acceptance remains manual.

## Stage 7.2 final presentation polish

The new presentation release is `TestOutput/TandisInvoice-Presentation-7.2/Start-DEMO.cmd`. Its self-contained Windows x64 application, `TestOutput/Presentation-DEMO.xlsx`, `TestOutput/Demo/Environment/Data/company.db` and `Backups/` travel together as one local folder. The existing Stage 7 and 7.1 packages remain untouched. See the updated [Persian portable guide](PORTABLE-DEMO-GUIDE.md).

The Persian RTL dashboard reads actual stored invoice counts, shows the five most recently created records (including drafts), opens each record explicitly, and offers a new-invoice shortcut. Returning to the dashboard refreshes its values; recovered read-only environments cannot use the new-invoice action. The company logo remains integrated above the summary. No reporting or cancellation semantics change.

Windows paths and product codes use isolated LTR text with Latin formatting. Dashboard/Settings paths and restore locations are available in collapsed details; backup destination/selection fields remain visible for office workflows. New sample products are concrete curbs 30×50 and 50×50, gray 40×40 and red 20×20 pavers, and tactile pavers, with fictional DEMO codes, customers and prices. Preparation refuses existing destinations and only seeds a fresh database. There is no schema migration or change to calculations, issuance, synchronization, print layout, backup integrity or production restrictions.

Validation: 28 focused checks and all **325 tests** pass. Release builds without warnings/errors. Coverage includes stored dashboard counts, empty/recent states, quick actions, read-only recovery, code/path formatting, backup-message separation and the fictional catalogue; all earlier workflow tests remain. Manual acceptance should check the dashboard at actual display scaling, path/code readability, invoice creation/reopening, notifications and Excel one-page printing.

The Windows x64 self-contained publish and packaged executable validation passed before and after relocation, with runtime resolved inside `App/` and all 430 payload files unchanged. The fresh package has synchronized invoices 2129–2131, ready draft 2132 and a verified complete backup. All 643 pre-existing files (including the Stage 7.1 package, earlier artifacts, normal database and original Reference SHA-256) retained their hashes. Generated files stay ignored in TestOutput; no production synchronization or later-stage development is enabled.

## Stage 7.1 portable presentation release

The separate self-contained Windows x64 presentation package is prepared in `TestOutput/TandisInvoice-Presentation-7.1`. Double-click its `Start-DEMO.cmd` or `App/TandisInvoice-DEMO.exe`; neither an installed .NET runtime nor the SDK is required. Move the entire folder together to a writable local disk. The original Stage 7 demo and all previous workbooks/backups remain separate and unchanged.

The package contains fictional concrete curbs/pavers, its own `TestOutput/Presentation-DEMO.xlsx`, `TestOutput/Demo/Environment/Data/company.db`, and `Backups/`. Explicit marker/binding validation prevents fallback to the normal database. Only newly provisioned portable Pilot databases use relative paths, including durable Excel jobs and backup manifests. Production and existing host-bound database restrictions remain unchanged; there is no schema migration. Never run multiple copies as company issuers.

Stage 7.1 fixes nested mouse-wheel scrolling, selected-sidebar navigation and invoice-row double-click opening, embeds the supplied logo, simplifies Persian Excel statuses, and provides busy feedback during safe issuance/synchronization. Technical connection/errors remain available in expandable details. See the [Persian portable guide](PORTABLE-DEMO-GUIDE.md) and [issuance measurements and safety notes](docs/Stage71Performance.md).

Rebuild preparation: publish the App for `win-x64 --self-contained true`, then use `TandisInvoice.ExcelPrototype --project-root <repository> --portable-package <new-folder> --app-source <published-app>`. Existing destinations are refused. The package's `App/TandisInvoice-DEMO.exe --verify-demo` performs noninteractive release validation, including bundled-runtime use, binding, workbook, draft numbering and complete backup verification; it writes a uniquely named `portable-check-*.json`. It never issues an invoice or opens another database.

Validation: all **318 tests** pass, including 23 focused checks. Release build and self-contained Windows x64 publish completed without warnings/errors. The packaged executable passed validation before and after moving the entire folder; its runtime resolved to package `App/`, and all 430 payload files retained their hashes. Three finalized sample invoices have validated Excel synchronization, a fourth remains Draft, and the initial complete backup verifies after relocation. All 194 pre-existing TestOutput files, the normal company database and the Reference hash remain unchanged. UI layout, mouse behavior at actual display scaling and Excel Print Preview remain manual acceptance checks.

## Stage 7 demonstration release

Double-click `Start-TandisInvoice-DEMO.cmd` after the prepared release exists, or run `TestOutput/TandisInvoice-DEMO/App/TandisInvoice-DEMO.exe`. The dedicated apphost and adjacent binding open only the existing Pilot database and its pinned TestOutput workbook; missing/invalid binding fails closed instead of opening the ordinary LocalAppData database. The window title, dashboard and footer identify DEMO/TEST. No production sync or networking is enabled and no schema change is required.

The demo has fictional customers/products/company settings, synchronized issued/cancelled/replacement examples, a ready draft, and its own complete backup storage. Historical workbook sheets remain as template compatibility examples. The current TEST-only working-workbook path rules and all invoice/snapshot/numbering rules remain unchanged. `Create-Fresh-DEMO.cmd` in the prepared folder creates a uniquely named replacement environment alongside the old one; it never resets or overwrites an existing database/workbook/backup.

See [the Persian launch/demo/reset guide](DEMO-GUIDE.md), [the historical TestOutput audit](docs/TestOutput-Audit-Stage7.md) and [the 103-file preservation inventory](docs/TestOutput-Inventory-Stage7.csv). Binaries, databases and workbooks remain ignored local artifacts. The framework-dependent Windows release uses the .NET 10 Desktop Runtime already installed on this laptop; keep the application dependencies together.

The repeatable preparation command is `TandisInvoice.ExcelPrototype --project-root D:\TandisInvoice --single-pc-demo --app-source <published App folder> --tool-source <published prototype folder>`; it refuses any existing canonical demo destination. `--fresh-single-pc-demo` allocates new dated/GUID paths. The office user launches the prepared executable/launcher without a terminal.

Stage 7 validation: 7 focused demo/RTL tests and all **307 tests** pass; Release build and final publish succeed without warnings/errors. Product codes keep their original Latin order and wrap within the Persian RTL list. The existing demo remains on ready draft 2132, with sample invoice sheets 2129–2131 synchronized. All 103 pre-existing TestOutput files, the normal LocalAppData database and the Reference SHA-256 are unchanged. Interface acceptance, printer preview and the non-destructive fresh-demo workflow remain manual checks described in the guide.

A Persian, right-to-left Windows desktop invoicing foundation for a concrete-products manufacturer. Requires Windows and the .NET 10 SDK (10.0.402, latest patch permitted). No real company information is seeded.

## Architecture and structure

```text
TandisInvoice.sln
Directory.Build.props
global.json
NuGet.Config
.gitignore
README.md
Reference/
  فاکتور ها.xlsx                    # reference only; never modified by the application
src/
  TandisInvoice.App/                # WPF shell, pages, presentation state, startup composition
    App.xaml / App.xaml.cs
    AssemblyInfo.cs
    MainWindow.xaml / MainWindow.xaml.cs
    Styles.xaml
    ConfirmationDialogs.cs
    Controls/
      DigitTextBox.cs               # numeric typing/paste limits, no silent truncation
      RialTextBox.cs                # shared live price formatting and caret handling
      FormFeedback.cs               # compatibility marker; feedback now uses shared toasts
    ViewModels/
      EditorViewModel.cs            # async commands, busy/error state
      MasterListViewModel.cs        # shared list, view/edit, save/cancel behavior
      SettingsViewModel.cs
      CustomersViewModel.cs
      ProductsViewModel.cs
      InvoiceEditorViewModel.cs
      InvoiceLineViewModel.cs
      InvoiceListViewModel.cs
    Views/
      SettingsView.xaml / SettingsView.xaml.cs
      CustomersView.xaml / CustomersView.xaml.cs
      ProductsView.xaml / ProductsView.xaml.cs
      InvoiceEditorView.xaml / InvoiceEditorView.xaml.cs
      InvoiceListView.xaml / InvoiceListView.xaml.cs
    TandisInvoice.App.csproj
    packages.lock.json
  TandisInvoice.Core/               # models, contracts, validation, input normalization
    IDatabaseInitializer.cs
    InvoiceStatus.cs
    MasterData.cs
    MasterDataValidation.cs
    PersianInput.cs
    UnitNames.cs
    Invoicing/
      InvoiceDocument.cs           # snapshots, contracts, invoice/list DTOs
      InvoiceCalculator.cs         # exact quantities and deterministic rial calculations
      InvoiceDates.cs              # built-in PersianCalendar conversion and reporting periods
      PersianNumberWords.cs
    TandisInvoice.Core.csproj
    packages.lock.json
  TandisInvoice.Infrastructure/     # Microsoft.Data.Sqlite persistence
    ApplicationPaths.cs
    SqliteConnectionFactory.cs
    DatabaseInitializer.cs
    InitialSchema.cs
    SqliteMasterDataStore.cs
    UnitsMigration.cs
    InvoiceMigration.cs
    InvoiceNumbers.cs
    SqliteInvoiceStore.cs
    AssemblyInfo.cs                # older-schema fixtures accessible to tests
    TandisInvoice.Infrastructure.csproj
    packages.lock.json
tests/
  TandisInvoice.Tests/
    DatabaseTests.cs
    NavigationTests.cs
    MasterDataTests.cs
    PersianInputTests.cs
    ViewModelTests.cs
    InputControlTests.cs
    ValidationPolishTests.cs
    UnitTests.cs
    InvoiceCalculationTests.cs
    InvoiceWorkflowTests.cs
    InvoiceMigrationTests.cs
    InvoiceUiTests.cs
    TestDatabase.cs
    WpfTest.cs
    TandisInvoice.Tests.csproj
    packages.lock.json
```

App references Core and Infrastructure. Infrastructure references Core; Core has no UI or persistence dependency. The application composes these at startup. `IMasterDataStore` defines settings/customer/product/unit operations; `IInvoiceStore` defines draft, preview, issue, list, and read operations. SQLite repositories own SQL, parameter binding, and transactions. Core owns financial calculations, Persian dates, and amount-in-words conversion. View models handle presentation and consume these contracts. Database work runs off the UI thread, with busy states preventing overlapping actions and Persian non-modal operation notifications. No additional packages were needed for Stage 3.

## Build, test, and run

From PowerShell:

```powershell
Set-Location D:\TandisInvoice
dotnet restore TandisInvoice.sln --configfile NuGet.Config --locked-mode
dotnet build TandisInvoice.sln --configuration Release --no-restore
dotnet test TandisInvoice.sln --configuration Release --no-build --no-restore
dotnet run --project D:\TandisInvoice\src\TandisInvoice.App\TandisInvoice.App.csproj --configuration Release
```

The first restore requires access to nuget.org. Package versions and transitive dependencies are recorded in committed lock files. Build warnings are treated as errors. For restricted build environments only, SDK/package/profile caches can be redirected into the ignored workspace `.local` folder using `DOTNET_CLI_HOME`, `NUGET_PACKAGES`, and `APPDATA`; ordinary Windows use does not need these overrides. Do not override `LOCALAPPDATA` for production use.

## Runtime data and initialization

- Database: `%LocalAppData%\TandisInvoice\Data\company.db`
- Prepared backup directory: `%LocalAppData%\TandisInvoice\Backups`

Paths use Windows' per-user LocalApplicationData folder, independently of the executable location. Both directories are created on startup. No database is distributed with the program. Backup-directory preparation does **not** create backups.

Initialization runs inside an immediate SQLite transaction. `PRAGMA user_version` now tracks schema version **7**. Earlier databases upgrade sequentially on the next launch. Repeated launches preserve all data and do not reseed settings or duplicate schema/history/units. Failed migrations roll back, including the schema version. A database with a newer schema is rejected. Future schema changes must add sequential transactional migrations; never silently recreate an existing database. Each ordinary application connection enables foreign keys and uses a 15-second busy timeout. Initialization failure displays a Persian error with the underlying diagnostic and exits without opening the main window.

The Stage 2.1 migration adds only the `Units` table (`Id`, unique `Name`, `CreatedAt`). It seeds `عدد` and `متر مربع` and imports normalized names from existing products. Whitespace is trimmed/collapsed, and common Persian/Arabic letter variants are normalized to avoid accidental duplicate catalog entries. Existing `Products.Unit` values and invoice snapshots are not rewritten. A legacy unit is displayed using its normalized catalog label when editing; it changes in the product record only on an explicit save. `مترمربع` remains available for legacy products separately from the new default `متر مربع`.

The Stage 3 migration adds nullable positive `CompanySettings.NextInvoiceNumber`. It replaces the `Invoices` table transactionally to allow NULL draft numbers and adds contract number, description, sale type, applied tax rate, Jalali reporting year/period, revision, and issued-by fields. Existing IDs, numbers, original fields, items, relationships, history, and audit records are copied unchanged; indexes and retention/immutability triggers are restored. A uniform legacy item tax rate is copied into the new invoice tax-rate field. Issued views retain stored row amounts, including older records. SQLite foreign keys are disabled only on the initializer's private connection before this transaction, with `foreign_key_check` required before commit; ordinary connections always enable foreign keys. The database file is never discarded or recreated.

Existing settings, customers, products, invoices, and history are preserved. Settings saves update only row `Id=1`, including when Save is pressed repeatedly, and leave Stage 1 fields not exposed in the form untouched. Customer/product saves insert new records or update the selected record; activation updates only the active flag. Customer and Product stores expose no physical deletion operation; only unused units can be deleted safely. Optional product codes are stored as SQL NULL when blank, allowing multiple products without a code while preserving uniqueness of supplied codes. Product saves register their normalized unit atomically with the product write, supporting existing callers without leaving a partial unit behind on failure. The UI offers registered units through a selector and a separate unit manager; adding a unit commits that catalog entry independently of saving or cancelling the product.

## Database design

Tables: `CompanySettings`, `Customers`, `Products`, `Units`, `Invoices`, `InvoiceItems`, `InvoiceStatusHistory`, `AuditLogs`.

- Strict SQLite tables, restrictive foreign keys, checks, and indexes protect the foundation. Identifiers (national/economic/postal/account/card) are text to preserve leading zeroes. Settings use a single row with empty company information and a default currency of IRR. The tax default is zero and must be configured later; it is not a statement of the applicable tax rate.
- New drafts have NULL invoice numbers. Every assigned number is trimmed, nonempty, globally unique, and immutable, including cancelled numbers and previously numbered legacy drafts. A delete-blocking trigger retains every invoice. Statuses are Draft, Issued, and Cancelled; allowed changes are Draft to Issued/Cancelled and Issued to Cancelled. Cancellation requires a date, reason, and actor. Cancelled invoices cannot return to Draft. Replacement references use a self-referencing foreign key and prohibit self-reference; replacement workflows remain future work.
- Customer details are copied into explicit invoice snapshot columns; seller/bank details are captured in `CompanySnapshotJson`. Items preserve product name/code, unit, quantity, price, discount, tax, and totals. Snapshot values are stored independently of master records. Financial/customer snapshot fields and line items are protected after issue/cancellation. The issuing service copies snapshots and validates totals in one transaction before changing status.
- Monetary values use signed 64-bit **integer minor currency units** (IRR: rials), quantities use millionths (`QuantityMicros`: 1 unit = 1,000,000), and percentage rates use basis points (1% = 100). No floating-point money is stored. The Stage 3 service recalculates all rows and totals with checked decimal/integer arithmetic on every save/issue; UI totals are not trusted as persisted input. Legal requirements and future Excel mappings remain outside this stage.
- `CreatedAt`/`UpdatedAt` use UTC ISO 8601 text; update triggers maintain `UpdatedAt` when omitted by a caller. `InvoiceDate` is a Gregorian ISO date, presented and edited using the Persian calendar. Status history and audit logs use immutable event timestamps rather than editable update timestamps. Status history is recorded automatically; the invoice service also records draft saves and issuance audit events. Actor strings describe the local Windows user; authentication remains deferred.
- This is a schema foundation, not a security boundary against someone editing the database directly. No physical invoice deletion API or UI is provided.

## Stage 2.1 features and UI behavior

- The native Window stays left-to-right so Windows caption buttons remain on the right; the application content is Persian RTL. Branding uses separate auto-sized rows with explicit vertical spacing. Navigation hover/focus changes colors only, with a constant border width and no movement or animation.
- **Settings:** automatically loads company name, economic/national identifiers, postal code, province, city, address, phone, bank name/information, IBAN, card number, and default tax percentage. The Iranian IBAN input has a permanent `IR` prefix and accepts only the following 24 digits; a supplied valid stored prefix is removed once for editing and added once on save. An optional empty numeric portion saves as empty rather than `IR`. Save updates the singleton record. Cancel restores the last loaded/saved values. Reload is available when there are no pending edits. No real company data is seeded.
- **Customers:** search by name, national identifier, or economic number; add, select to view, edit, save/cancel, and activate/deactivate. Person type is optional (unspecified, natural, legal). Only the name is required. Inactive records remain visible with a status column and can be reactivated.
- **Products:** search by name/code; add, select to view, edit price/details, save/cancel, and activate/deactivate. Name and unit are required. The unit dropdown includes defaults, imported legacy units, and custom units. Use **افزودن واحد**, enter a name such as `تن` or `متر طول`, and choose **ثبت واحد**; the unit is saved and selected for the current product, and remains available after restarting. Duplicate normalized names receive a Persian validation message.
- **Prices:** `RialTextBox` handles live grouping, digit-based caret positioning, selection replacement, deletion, and clipboard input in one shared control. `6400000`, `6,400,000`, and equivalent Persian/Arabic digits parse to the same integer. Valid digit entry groups live (`1045000` → `1,045,000`); editing and re-saving an existing grouped price needs no manual separator removal. Core parsing is shared with the save path. Grouping is display-only; SQLite receives a signed 64-bit integer rial value. Invalid, negative, fractional, empty, and overflowing inputs are never silently converted to another price and are rejected on Save.
- **Form feedback:** Reusable non-modal toasts show success (green), warning (amber), and errors (red), then auto-dismiss. Master save success appears after the dialog closes; validation retains the editor. Operation messages do not reserve form space or move focus.
- Editors use detached copies: typing does not mutate the selected list record or saved data. Customer/Product dialogs disable parent interaction and discard edits on Cancel/X. Settings and invoice navigation/closing warn about unsaved changes. Failed validation retains the entered form. Save and navigation are guarded while database operations are running.
- Search uses literal, parameterized substring matching rather than SQL wildcard syntax. It normalizes Persian/Arabic digit variants and ي/ی and ك/ک, with case-insensitive Latin matching. Clear the search field and press Search to show all records.

## Stage 5B safe Excel integration — TEST only

Settings can connect a compatible working copy directly inside TestOutput. Invoice preview/issuance checks both SQLite and Excel numbers; issued invoices commit with durable Pending jobs, then the desktop attempts safe synchronization. The list/details show Persian synchronization status/errors and a manual retry action. Issued invoices survive Excel failures and retries are idempotent.

Verified backups, exclusive file handles, validated staging, expected hashes and a durable recovery journal protect the test workbook. Schema version 6 adds two tables without rewriting existing invoice data. Production synchronization remains disabled. See [workflow, safety protocol and isolated pilot acceptance](docs/ExcelSynchronization.md) for the `--pilot-demo` generator and `--pilot-data-root` desktop launch option. The demo includes two completed exports and one deliberately failed locked-file sample for retry acceptance; it does not seed or modify the normal user database.

Stage 5B validation: **273 tests pass** (including the previous 233 cases), Release build has zero warnings/errors, and the isolated pilot workbook was reopened and checked against stored totals, print settings, verified backups and the unchanged reference hash. Desktop presentation-model tests cover the connection, duplicate rejection, post-issue failure and retry workflow. Office-printer/manual acceptance steps remain in the guide.

## Stage 5A Excel compatibility prototype

The existing Reference workbook remains read-only. A manual developer console command exports a selected **Issued** SQLite invoice to a new workbook under `TestOutput`, using the original `2128` invoice form. It clones formatting, merges, the sale-type drawing markers, dimensions and margins, expands the item region, writes historical snapshots and banking details, and adds a row to the existing `فاکتور کل` / `Table1`. The desktop UI and issuance/cancellation/numbering transactions are unchanged. No production workbook is configurable or written.

See [the workbook structure and mapping](docs/ExcelWorkbookStructure.md) for exact fields, row heights, column widths, formulas, merges, summary relationships, known template differences and compatibility limits. The summary has more than one million formatted rows (216 MB XML), so the prototype streams its untouched tail instead of loading/reformatting it. Existing sheets remain unchanged. The generated row links authoritative net, rounded VAT and final totals to avoid changing Stage 1–4 financial rules. Excel-only numbers (including numeric sheet names and summary column C), SQLite assigned numbers and normalized Persian/Arabic digit variants all block duplicate export.

Build the solution in Release, then run one of these developer commands from the repository root:

```powershell
# Fresh isolated sample SQLite database, a seven-item issued invoice, and a new test output:
dotnet tools/TandisInvoice.ExcelPrototype/bin/Release/net10.0/TandisInvoice.ExcelPrototype.dll --project-root D:\TandisInvoice --demo

# Export an existing Issued invoice. Reads the database; does not initialize, migrate or change it:
dotnet tools/TandisInvoice.ExcelPrototype/bin/Release/net10.0/TandisInvoice.ExcelPrototype.dll --project-root D:\TandisInvoice --database-root "<existing application data root>" --invoice-id 123 --output "selected-invoice-test.xlsx"

# Read the Reference workbook's used numbers without generating output:
dotnet tools/TandisInvoice.ExcelPrototype/bin/Release/net10.0/TandisInvoice.ExcelPrototype.dll --project-root D:\TandisInvoice --numbers
```

`--database-root` is the folder containing `Data/company.db`, not the database filename. Use an explicitly chosen test database for acceptance checks. The default demo output is `TestOutput/فاکتور ها - تست نرم افزار.xlsx`. Existing outputs are refused: supply a new `--output` filename on a later run. Each export always starts fresh from Reference, first creates and verifies a uniquely named `.source-<id>.xlsx` recovery copy, builds a temporary file, reopens and validates XML/internal relationships/number/total, verifies the source hash again, then renames the temporary file into place without overwriting. Locked, malformed or unsupported workbooks fail with a Persian error. Failed export leaves the SQLite invoice and numbering unchanged; no final partial workbook is published. Test workbooks, sample databases, recovery files and previews are ignored by Git.

Stage 5A validation baseline: **233 tests passed**, including all 196 Stage 1–4 cases; the solution builds with zero warnings/errors. Saved packages are reopened and validated, the original reference hash is unchanged, and rendered invoice/summary previews plus independent spreadsheet recalculation reconcile the sample totals. Native Excel 2016 Print Preview was also checked: A4 landscape, Fit Sheet on One Page, 1 of 1, complete footer and numeric discounts. Office-printer acceptance remains manual.

The Stage 5A baseline suite covers number detection (including scientific-notation numeric cells), Excel-only/database duplicates, safe copy/publication, variable rows (1/2/5/7), print settings/areas, readable code/discount columns, safe rejection of oversized 40/200-row forms, the native summary Table, wrapping/multiline notes, historical snapshots, legacy null/account fields, exact precision, formula-safe text, unchanged package parts/reference/database, locked/malformed files and late validation failures. Stage 5A itself required no SQLite schema migration.

The underlying template mapping supports 1–200 items and exact money values up to 15 digits. Generated invoices must also pass a conservative single-page readability check: dense forms that would require less than two-thirds scale on A4 landscape are rejected with a clear Persian error; they are never silently truncated or reduced to illegible text. More items, excessive text, unsupported template changes or unsafe numeric precision are rejected clearly. This is a compatibility prototype, not an automatic Excel synchronization system. Native Excel recalculation, table filters and print preview still require the acceptance checks below; package reopening and rendered previews do not prove native Excel behavior.

Manual acceptance on **the generated test workbook only**:

1. Open the generated workbook in desktop Excel. It should open without a repair warning. Keep Reference closed and untouched.
2. Compare sheet `2129` with `2128`: header, colors, borders, merged areas, column widths, buyer/seller snapshots, fractional quantities, prices, discounts and VAT. Confirm all seven rows, words, notes, bank information and the credit marker are visible.
3. For the provided sample, check net **32,889,656**, VAT **3,288,966**, final **36,178,622 rials**. Check the same values in the added summary row. Verify original rows 2–4 are unchanged, row 5 is invoice 2129, row 6 is the total, Table1/filter includes row 5, and totals recalculate/filter correctly after Excel recalculation.
4. Select generated sheet 2129 and press Ctrl+P: verify A4, landscape, Fit Sheet on One Page, and 1 of 1 pages with your office printer. Check that all items, totals, words, signatures, notes and banking information are visible; discounts show numbers rather than ### and product codes wrap legibly. Original sheets retain their existing print defaults. Try different item counts and longer text; overly dense forms must fail safely rather than shrink unreadably.
5. Close/save only the test output if desired, reopen it, and repeat the total/filter/print checks. Re-run with an existing filename or an Excel-used invoice number: it must fail safely. Check Reference SHA-256 still matches the documented baseline.

## Stage 4 cancellation and replacement

New Invoice and the item dialog each use one searchable dropdown: click to see suggestions, type to filter, and select explicitly. There is no separate search field or automatic selection. The toast close button uses a quiet gray hover.

Open an Issued invoice and choose **ابطال فاکتور**. The existing Persian confirmation now requires **علت ابطال** and keeps **تأیید ابطال** physically on the right. Cancel, Escape, and X leave the invoice unchanged. A successful cancellation shows a green toast. The invoice becomes **باطل‌شده**, remains readable with a distinct list background, and shows its reason, local cancellation time, and Windows user. Its number, snapshots, items, and totals stay immutable. The immediate transaction writes status, UTC cancellation metadata, status history, and audit together; any failure rolls them back. Drafts and already cancelled invoices cannot be cancelled.

On a cancelled invoice, **صدور فاکتور جایگزین** creates and opens a separate editable Draft. It copies customer and seller snapshots, item snapshots, quantities, prices, discounts, tax rate, sale type, contract, description, and notes, with today's date. It has no final or proposed number stored initially and consumes no number. The editor offers the current next number under the existing draft/issuance rules. Issuance still captures current seller settings, preserves the copied customer/items/tax, and assigns a valid unused number transactionally. The cancelled number remains unavailable. Links to the original and all replacement records are visible and navigable from both sides, including after issuing a replacement. Repeating the explicit replacement action creates another separate draft; existing drafts are never overwritten.

Schema **5** reuses the existing cancellation fields and `ReplacesInvoiceId`. It adds only transactional triggers enforcing Issued-only cancellation and immutable cancellation metadata/replacement links. No tables or historical rows are rewritten. Migration preservation, idempotency, and rollback are tested. Audit details include the original invoice ID for replacements and cancellation reason/time/user.

## Stage 3.2 refinements

Permanent development rules are in `AGENTS.md`. Schema version 4 adds only nullable positive `Invoices.ProposedInvoiceNumber` and a trigger preventing changes after finalization. Existing invoice numbers, snapshots, items, history, and audit records remain unchanged; migrations are transactional and idempotent.

Normal operation results now use a reusable, non-modal toast: green Success (4 seconds), amber Warning (7 seconds), and red Error (10 seconds), with a close action. The toast never takes keyboard focus or form layout space. Save failures retain the editor; successful master saves close their dialog and notify on the list. Consequential confirmations remain modal. Enter inside single-line fields does not submit a form or invoke unrelated validation. Multiline Enter and Tab retain their normal behavior; Escape cancels dialogs. Customer and product selectors open available suggestions on focus and filter typed names/codes without automatically selecting a record. Selection remains explicit.

The proposed invoice number is prominent near the top of invoice entry. New invoices default to Company Settings' next number; a positive integer override is saved with the draft, without reserving/consuming it. Issuance rechecks uniqueness and the confirmed number under the same immediate transaction as snapshots, status/history/audit, and counter advancement. Choosing a number at or above the counter advances it to chosen + 1; a lower unused number is allowed and leaves the counter unchanged. Issued/cancelled numbers, normalized legacy digit variants, and legacy assigned draft numbers remain unavailable for reuse. Two drafts may propose the same number; only one can eventually issue with it. Previously assigned legacy draft numbers remain immutable. A configured counter is still required for issuance. Overflow or any failed step rolls back all changes.

Only the final invoice total also shows exact tomans and Persian words for both currencies. `FinalAmountDisplay` divides integer rials by decimal 10, never rounds, and renders a nonzero remainder as tenths (for example 101 rials = 10.1 tomans, `ده و یک دهم تومان`). Items, stored money, tax formulas, and snapshots remain in rials and unchanged. Product lists explain that deactivation removes a product from normal invoice selection while preserving it and its history; physical deletion remains unavailable.

## Stage 3.1 dialogs and workflow

Customers and Products now open on list pages with search, Add, Edit, and activation actions. Add/Edit opens an owned modal window with the same fields, formatting, and validation. Save commits and refreshes the list before closing; validation errors stay in the dialog. Cancel, Escape, and the window close button discard the detached edit. A committed save followed by a failed refresh still prevents duplicate insertion and reports the refresh problem on the list.

The Product dialog has a single **مدیریت واحدها** action beside its unit selector. That small dialog lists units and supports adding a normalized unit or deleting a selected unused unit. Unit changes commit through their explicit Add/Delete actions independently of the product editor. Closing it refreshes the product's unit choices while retaining the selection if it still exists.

Invoice entry follows four sections: **1. خریدار**, **2. کالاهای فاکتور**, **3. جمع فاکتور**, and **4. اطلاعات تکمیلی**. Selecting a customer shows a summary; **ویرایش اطلاعات این فاکتور** opens detached snapshot fields, applied only on Save. The item table shows product, quantity, unit, price, discount, final amount, Edit, and Remove. Add/Edit opens a product search and row editor with live gross/net/tax/final calculations. Cancel leaves both the row and invoice totals unchanged. Add appends one valid row; Save Changes replaces the selected row in place. Invoice date, sale type, contract, description, and notes are grouped under additional information. Back is at the top; only Save Draft and Issue occupy the bottom action area with feedback shown in non-modal toasts.

Custom Persian confirmation windows are used for issuance, unit deletion, activation changes, and discarding unsaved edits. Explicit left-to-right button columns place Cancel on the physical left and the descriptive primary action on the right; text remains RTL. Enter defaults to Cancel for these consequential confirmations; Escape or X cancels. Ordinary editor dialogs require explicit Save/Add. Dialogs are modal, centered on their owner, resizable where useful, and constrained to the available Windows work area. Busy operations cannot be interrupted by closing their dialog.

No Core/Infrastructure logic, schema version, migration, financial formula, rounding, numbering, or snapshot persistence changed in Stage 3.1. The portable `run-tandis.bat` uses its own directory to launch the Release project; it contains no secrets and is tracked in Git.

## Stage 3 invoice workflow

### Numbering and transactions

Set **شماره فاکتور بعدی** in Company Settings, for example `2129`; no starting number is guessed from the reference workbook. This setting is optional until issuance, and accepts positive Int64 integers. It supplies the default proposal, with manual issuance rules described above. Numbers at the end of the Int64 range fail safely if a required successor cannot be represented. Settings cannot move the counter to or below any existing positive numeric number; comparisons recognize Persian/Arabic digits and leading zeroes as well as canonical Latin numbers. No automatic skipping or silent reuse occurs.

New drafts do not allocate or reserve a final number. Issue first shows a confirmation containing customer name, final amount, and number. The write transaction rechecks the confirmed number and draft revision, saves final snapshots and items, changes status, creates status history and an audit entry, and advances the counter. Any failure rolls everything back. Concurrent issue attempts cannot allocate the same number; a stale confirmation must be reviewed again. Cancelling confirmation consumes nothing. Issued/cancelled records remain stored and their assigned numbers cannot be changed or freed.

Previously numbered Stage 1/2 drafts retain their already-reserved number rather than releasing or renumbering it. Issuing such a legacy draft uses that original number and does not consume the configured number again. Ordinary Stage 3 drafts always follow the new unnumbered workflow. Historical Excel numbers are not imported; the administrator must configure the continuation number explicitly.

### Editor, drafts, and snapshots

**فاکتور جدید** provides a Persian date, optional contract/description, cash/credit sale type, customer search and selection, invoice-only editable customer details, product search, multiple item rows, live totals, amount in words, notes, Save Draft, and Issue. Normal lookup results contain active master records. Choosing a product copies its name, code, unit, and default price into the row; overriding price changes only this invoice. Customer edits similarly change only invoice snapshots. The tax rate is copied from settings when creating the invoice and retained with the draft and issued invoice. Seller/company/bank information is captured from current settings during issuance.

An incomplete draft may have no customer and no items. Any added rows must have valid name/unit, positive quantity, valid prices/discounts, and a valid date/rate before saving. Saving the same draft updates its ID and increments its revision, replacing its draft items in one transaction. Concurrent edits to the same draft are rejected instead of overwriting a newer save. No draft deletion action is provided.

**فاکتورها** lists status, number (or پیش‌نویس), Persian date, customer, and final rials. Open a draft to edit or an issued/cancelled invoice to view. Finalized invoices are read-only in the UI, rejected by draft-save APIs, and protected by database triggers. Cancellation and replacement are available through the Stage 4 workflow above.

### Calculations, dates, and words

Quantities accept up to six decimal places using decimal arithmetic and exact integer millionths. Prices and fixed discounts are whole rials. For each row:

1. Multiply decimal quantity by integer unit price; round the gross amount to a whole rial.
2. Subtract the fixed rial discount; it must be nonnegative and no greater than the rounded gross amount. An empty optional discount means zero.
3. Apply the snapshotted tax rate to the amount after discount; round tax to a whole rial.
4. Add net and tax. Invoice totals sum these individually rounded rows.

Both rounding steps use `MidpointRounding.AwayFromZero`: a positive half-rial rounds up. Checked conversions/additions detect overflow rather than wrapping or storing imprecise values. Example: gross `4,000,665,000`, discount zero, and tax 10% yield tax `400,066,500` and final `4,400,731,500` rials. Invalid rows show a Persian error and unavailable totals rather than retaining misleading previous totals. No Calculate button is needed.

The date defaults to the computer's local day, shown and edited as Jalali `yyyy/MM/dd` using .NET `PersianCalendar`; it is stored as sortable Gregorian ISO `yyyy-MM-dd`. Jalali months 1–3/4–6/7–9/10–12 map to reporting periods 1/2/3/4 with the Jalali year. `PersianNumberWords` accepts the final nonnegative Int64 rial amount, supports zero and billion-scale amounts, and is reusable independently of WPF for future Excel generation.

### Safe unit deletion

The Product unit selector opens **مدیریت واحدها**, where Delete requires a custom Persian confirmation defaulting to Cancel. The repository checks all products, including inactive products and normalized legacy whitespace variants, inside an immediate transaction. A referenced unit is rejected with a Persian error notification. An unused unit can be removed without changing any product; invoice item unit snapshots are independent stored strings and are preserved. Removing a unit selected in an unsaved editor clears that editor selection only; it never silently moves an existing product to another unit.

### Validation

Persian, Arabic, and Latin digits are accepted and normalized to Latin digits before persistence. Identifiers remain strings so leading zeroes are retained. Optional national/economic identifiers accept up to 20 digits. Postal inputs in Settings and Customers allow at most 10 numeric digits; supplied postal codes still require 10 digits on Save. Card input allows at most 16 numeric digits; supplied card numbers still require 16 digits on Save. IBAN numeric input allows at most 24 digits and requires exactly 24 if supplied. Phone inputs in Settings and Customers are optional, numeric-only, and at most 11 digits; telephone punctuation is no longer accepted. These are format checks, not identity or bank-account verification.

Digit controls reject an entire over-limit/nonnumeric typing or paste operation, rather than clipping it to fit. The controls intentionally do not use WPF `MaxLength`, which can silently clip pasted text. Pre-existing invalid or oversized data loads intact; Save produces a Persian validation error and does not truncate or overwrite the stored value. The migration does not sanitize company/customer records. Tax input accepts 0–100 percent with at most two decimal places and stores exact basis points. Product prices accept whole rials within the nonnegative signed 64-bit integer range. Duplicate product codes receive a clear Persian validation message.

### Verification and manual checks

The Stage 4 baseline has **196 automated test cases**, with schema expectations updated for version 5. Stage 4 adds cancellation/replacement transactions, failure rollback, retained numbers, immutable history/snapshots/links, concurrent cancellation, migration preservation, and UI confirmation/hover tests. All previous cases remain. Stage 3.2 adds 29 cases for manual numbering/counter transactions, proposed draft numbers, migration preservation/rollback, exact rial/toman display, notification severity, explicit selector suggestions, and safe Enter/Escape behavior. Stage 3.1 adds coverage for confirmation button positions/action mapping, safe defaults, modal Save/Cancel/X behavior and list refresh, duplicate editor prevention, cancelled unit deletion/activation, unit-manager normalization/safety, detached item add/edit/remove with unchanged rounding, and invoice-only customer snapshot edits. Existing coverage includes positive/configured numbering, unnumbered drafts, repeated saves/reopen, revisions, concurrent issuance, stale confirmations, cancellation retention, duplicate numbers, failure rollback at the item/audit/counter stages, snapshot preservation, rounding/discount/tax/overflow, Jalali periods, Persian words, old-schema migration preservation/rollback, and safe unit deletion. Tests use unique temporary directories, close their connections, and never open the company workbook or the real per-user database.

Window placement, branding, and stationary navigation are unchanged. The desktop smoke harness uses the real pages and services with an ignored temporary test database, allowing draft/issue workflows without adding test records to company data. Suggested office-user acceptance checks:

1. Verify the permanent IR prefix, loading an existing IBAN, and 24-digit numeric input (including paste). Check that a 25th digit, letters, or an extra IR prefix cannot enter the numeric portion.
2. Verify numeric card/postal/phone input limits of 16/10/11 digits in all relevant forms. Check existing invalid legacy values stay visible and show an error on Save, rather than being shortened automatically.
3. Open Add/Edit for Customers and Products. Save should close the dialog and refresh the list; Cancel, Escape, or X should leave records unchanged. Try a missing required name or invalid value: the dialog should stay open with a red toast. Settings also reports through a toast; normal results should disappear without scrolling or stealing focus.
4. Select a product unit, add a custom unit, restart, and verify it remains selectable. Try adding the same unit with extra spaces; it should be rejected as a duplicate. Existing product unit values should still work.
5. Type/paste `6400000`, `6,400,000`, Persian/Arabic digit variants, and `4000000000`. Verify live grouping and editing in the middle of the number. Re-save a product showing `6,400,000` without altering its price. Negative/empty/overflowing prices must fail clearly.
6. Resize/maximize the window and check forms, scrollbars, keyboard navigation, native caption placement, branding spacing, and stationary navigation hover at your actual Windows display scaling.
7. Set the next number to the correct continuation value. Follow the four invoice sections. Select a customer and change the invoice-only address through its dialog. Add two products using the item dialog with decimal quantities, overridden prices, and discounts. Cancel one edit and verify no row/total changes; save another and verify exactly one row updates. Check live dialog totals, tax after discount, invoice totals, and amount in words.
8. Save the draft twice, reopen it from فاکتورها, and verify one draft with no final number and unchanged snapshots. Issue it after reviewing customer, number, and final amount. Verify the issued record is read-only and the counter advances according to the chosen number without moving backwards. Rejecting the confirmation must not allocate a number.
9. Try deleting an unused custom unit and a used/inactive-product unit. Confirm that the former is removed only after confirmation, and the latter is blocked without changing products or invoice history.
10. Override the proposed invoice number with an unused lower and higher value, save/reopen drafts, and check counter behavior after issuance. Check exact final rials/tomans (including a nonzero tenth) and both word forms.
11. Focus/type in customer and product selectors: suggestions should open, but choosing remains explicit. Check Enter in ordinary fields does not save or validate other fields, and success/warning/error toasts dismiss without taking focus.
12. Check confirmations for issue, unit deletion, activation, and discarding unsaved edits: descriptive primary action on the physical right, Cancel on the left, Enter/Escape/X cancelling safely. Check dialog sizing, scrolling, ownership, and keyboard focus at your normal display scaling.

13. On test data, open an Issued invoice, review the cancellation dialog and required reason, and verify Cancel/Escape/X leave it issued. Confirm an intentional cancellation, reopen it, and check its retained number, read-only fields, reason, timestamp, and actor. Create a replacement, check copied quantities/prices/discount/tax and both relationship links, then issue it with a new number. Verify the cancelled number cannot be reused. Repeat keyboard and layout checks at your normal Windows scaling.

## Intentionally deferred

Production Excel synchronization, PDF generation, complex reports, authentication, cloud services, inventory, unattended backup services and live recovery activation remain unimplemented. The reference workbook remains untouched; production Excel integration remains deferred.

## Stage 6A backup, recovery and deployment readiness

The Persian **پشتیبان‌گیری** page configures destination, retention (14 complete sets by default, minimum 2) and optional interval backups while the app is open. It uses SQLite's online backup API, locks a consistent database/Excel snapshot, includes durable synchronization metadata and recovery artifacts, verifies SHA-256 manifests and DB/Excel integrity, and publishes only complete sets. A separate drive or permitted network share can hold backups; live SQLite must stay local. A locked or unexpectedly changed workbook fails safely.

Restore first verifies the backup and asks for confirmation, then creates a unique local Review folder. The review can open in a separate read-only desktop window; live data and original Excel paths are never overwritten or synchronized. Historical snapshots, numbering, cancellation/replacement history and Pending/Completed/Failed sync rows remain preserved. Schema 7 adds only backup preferences and deployment identity/binding tables through the existing transactional migration. Copied/moved databases cannot issue. Fresh normal installations are Unconfigured and cannot issue production invoices; existing databases retain their sequence and bind to their current host/root. No production activation or network service is added.

For this company's sequential multi-PC use, recommend one central Windows host/account/local DB accessed through the same Remote Desktop session, with shared drives for backups. Inventory and retire independent legacy issuers before deployment. See the [Persian office backup/recovery procedure](docs/BackupRecovery.md) and [deployment comparison and readiness gates](docs/DeploymentReadiness.md). Disaster cutover to a live recovered authority remains a separate controlled deployment step.

Stage 6A validation: **300 tests pass**, including online WAL backup, manifest corruption, interrupted/locked Excel recovery, retention, migration rollback, damaged-live-DB recovery startup and read-only desktop behavior. Release builds without warnings/errors. A fresh full-size TestOutput demonstration verified six payloads and exact equality of all 11 business tables after restore, including cancelled 2129, a linked replacement draft, counter 2132 and historical Excel states. The reference SHA-256 remains unchanged.

## Reference workbook protection

`Reference\فاکتور ها.xlsx` is reference-only. Only the Excel test-copy helpers, compatibility prototype and inspection tests open it, always read-only. The Stage 5B desktop synchronization engine writes only its explicitly connected TestOutput copy. It is retained unchanged in Git as the initial reference baseline.

Initial SHA-256: `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`.
