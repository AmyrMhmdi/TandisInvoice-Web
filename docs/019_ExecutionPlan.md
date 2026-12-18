# 019 historical summary compatibility — SOURCE ONLY / NOT INSTALLED

Draft: `src/TandisInvoice.SqlServer/PendingMigrations/019_HistoricalSummaryImport.sql`.
SHA-256: `1A5AFBA4C93A3BEC625F3ACF9B8207C3060395708E66CDF04E6B50265CC4F90E`.

## Scope and compatibility

- Company-approved scope is summary-only: Book1.xlsx has Sheet1, 12 matching headers,
  50 rows, 49 known statuses with surrounding whitespace and one blank E37.
- Header discovery accepts exactly one validated candidate if the original named
  `فاکتور کل` sheet is absent. The original named-sheet validation remains strict.
- Blank status stays empty/unspecified; nonempty unsupported statuses still fail.
  RawCellsJson retains original text. No items, buyer details or tax status are invented.
- SQL keeps Status NOT NULL and adds only empty-string compatibility to the trusted
  historical status CHECK. No new table, grant or direct table permission is needed.
- A static ALTER of CommitSandboxExcel preserves its complete existing business body
  except an optional @ImportSourceSheet parameter, evidence validation, and use of
  that actual name in new batch evidence. Existing procedure grants/owner remain.
- All replay, revision, backup receipt, cancellation/number reservation, audit and
  immutable-history guards remain. Existing records and the invoice counter are not updated.
- Original 016 and the protected 17-entry source baseline remain untouched. 004 and
  archived 018 are NOT dependencies; never run them for this feature.
- Existing SQL 2022 requirements inherited from 016 are unchanged; this is not a
  SQL 2019 compatibility migration.

## Disabled until separately authorized

Offline verification: five new synthetic parsing/mapping/gate/source-contract cases
PASS; focused test compilation and frontend TypeScript check PASS. Installed SQL
syntax/metadata, live preview/import, permissions and actual persistence are NOT
VERIFIED by those checks. No real company workbook was imported.

`SandboxExcel:HistoricalSummaryCompatibilityEnabled` defaults false. New-contract
imports fail before storage in the application and are disabled in the preview UI.
Old named-sheet/known-status plans retain their original digest/payload and workflow.
The new optional SQL argument also makes an old installed procedure reject a
mistakenly enabled new-contract call before it can write incorrect evidence.
No launcher/configuration flag was enabled by this source batch.

## Separately approved installation sequence

1. Read-only preflight: exact local lpc:.\TANDIS_TEST / TandisWeb_Sandbox, draft hash,
   installed 016 module/owner/settings and original trusted status CHECK definition,
   absence of @ImportSourceSheet, unchanged source baseline. Retain table fingerprints,
   existing numbering/reservations/history, metadata and permissions. Verify an adequate
   current independent recovery checkpoint; do not assume an older receipt is current.
2. Request explicit approval for ONE installation, fail on error, no retries:

```powershell
& 'C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE' -S 'lpc:.\TANDIS_TEST' -d 'TandisWeb_Sandbox' -E -C -b -V 16 -r 1 -f 65001 -l 5 -t 60 -i 'D:\TandisInvoice-Web\src\TandisInvoice.SqlServer\PendingMigrations\019_HistoricalSummaryImport.sql'
```

3. Fresh read-only postcheck: all prior rows/fingerprints, counters, reservations and
   permissions unchanged; no new tables/procedures/grants. Verify the added optional
   parameter, exact permitted module delta, owner/settings and trusted CHECK accepting
   only the original three statuses or empty text. Expect replacement CHECK object ID
   and attributable procedure/table timestamps. No automatic repair/downgrade.
4. Only after PASS, separately authorize registering 019 in the protected source
   inventory and moving the verified draft into active migrations. Never regenerate
   the baseline to bypass a failed check. Keep 018 archived/deferred.
5. Separately approve sandbox activation of the default-off compatibility flag plus
   existing authenticated import/write/real verified-backup controls. Preview first;
   approve the exact synthetic import scope and expected deltas before any writes.
   Real company import is a later explicit approval, never an offline test side effect.

Rollback is transactional for an installation failure. After commit, stop on any
discrepancy; do not erase imported history or force the old CHECK over blank statuses.
