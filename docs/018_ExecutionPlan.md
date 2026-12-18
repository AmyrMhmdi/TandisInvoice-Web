# Unit-management 018 — INSTALLED; source reconciled; browser acceptance pending

018 was installed exactly once; SQLCMD exit 0 and focused postchecks PASS, including
the 50 historical summaries, financial data, numbering and installed 019. Never rerun.
The unchanged source is now active and registered in the 19-entry protected baseline;
all 18 prior entries/hashes were preserved, including 019. The original full feature
archive and a unique pre-018 baseline backup remain retained.

`SandboxProducts:UnitManagementEnabled` remains default-off in API configuration.
The authorized local launcher now explicitly enables it in the child environment,
records the mode, rejects reuse of an old host and checks the product capability.
Product Save/SetActive still use 009. Browser acceptance requires a separately
authorized launcher run; no host or SQL write was performed during reconciliation.

Draft SHA-256: `482D53C98B3CF0D0788E4A2AEFDDDF410A3E59070EF49E2D86434EFF72C48BA2`.

Only `018_UnitManagement.sql` is new. Do not edit/rerun 009 or any installed
migration; 004 remains deferred. No existing baseline entry is changed.

## Behavior

- Two private scalar helpers and `dbo.SaveSandboxUnit`, with one EXECUTE grant
  to the existing application role. No new tables, schema/data updates, direct
  table grants or new application permission system at installation.
- Existing authenticated product endpoint/Windows actor/write gate/pending key
  are reused. Unit operations use the new procedure; product Save/SetActive and
  their canonical-unit reuse still use the original 009 procedure.
- Same-actor/exact-payload replay precedes duplicate/existence checks. Standalone
  AddUnit rejects Core-normalized duplicates. No rename or catalogue rewrite.
- Confirmed deletion requires positive exact unit ID/name and holds the existing
  shared exclusive transaction lock through every dependency check and commit.
  All current user-table text/JSON, nested JSON strings, historical/archive/request/
  replay/audit content, numeric UnitId fields and declared FKs are checked without
  active/status/category filters. Malformed/deep/oversized/ambiguous evidence or
  an unreviewed table count blocks deletion. Conservative matching can also
  block a same-named value whose role cannot be proved irrelevant.
- Existing request references are never removed. Consequently a unit created by
  web AddUnit normally CANNOT be deleted even if it has no current product: its
  retained creation request is a reference. Only an actually unreferenced seed/
  legacy positive-ID unit can qualify. Do not bypass this rule to create a test.
- The deletion request retains removed identity/name and replay response with a
  NULL relational UnitId, avoiding a dangling FK; no existing request is changed.
- Core-equivalent digit/Arabic-letter/whitespace constants are checked offline;
  actual T-SQL behavior must still be verified. New source uses SQL 2019+ syntax
  (untyped ISJSON/OPENJSON/TRANSLATE), not a full-stack SQL2019 support claim.
- Deletion scans may be costly on large archives. Timeout/unknown evidence must
  fail closed; never drop checks or delete history to meet a performance target.

## Original reviewed sequence (installation completed; do not rerun)

1. Focused read-only preflight: exact local shared-memory sandbox, draft hash,
   installed dependencies/27-table schema, absence of the three new objects,
   retained data/metadata/permission baseline and adequate recovery checkpoint.
2. Request ONE explicit installation approval; never auto-run this command:

```powershell
& 'C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE' -S 'lpc:.\TANDIS_TEST' -d 'TandisWeb_Sandbox' -E -C -b -V 16 -r 1 -f 65001 -l 5 -t 60 -i 'D:\TandisInvoice-Web\src\TandisInvoice.SqlServer\Migrations\018_UnitManagement.sql'
```

3. Postcheck: three new modules and exactly one EXECUTE grant, unchanged existing
   rows/metadata/security, no new tables, original product procedure unchanged,
   004 absent. On any failure STOP without retry/repair/reset.
4. Only after PASS may a separately authorized source-baseline update register
   018 and the usual coordinated deployment proceed. The unchanged launcher
   intentionally blocks new SQL source until this authorization; do not bypass it.
5. Separately approve synthetic SQL/browser writes: new unique unit, normalized
   duplicate rejection, exact replay/key conflict, product reuse unchanged;
   deletion rejection for product/invoice/archive/request references (including
   inactive products and cancelled/replacement/historical invoices). Only test
   successful deletion if an already-existing truly unreferenced seed unit is
   explicitly approved. Preserve all request/audit/financial history. Verify
   concurrent references, injected failure rollback and no automatic retry.

Offline results: nine focused C# cases and one UI case PASS. They do NOT prove
actual SQL compilation/permissions, atomic concurrency, deletion or browser
persistence. No live SQL or installation was executed during implementation.
