# 020 unused-unit deactivation — INSTALLED / reconciled; browser acceptance pending

Active source: `src/TandisInvoice.SqlServer/Migrations/020_UnitDeactivation.sql`.
Installed exactly once, SQLCMD exit 0; focused SQL postcheck PASS. Never rerun.
SHA-256: `8B61B551E651E8C4DF878224F1468E1395F81EBD0A12BE7B47026CADBEC94064`.
Separately approved atomic baseline reconciliation preserved all 19 prior entries;
there are now 20 verified sources. Original baseline backup retained.
Launcher opt-in: `-EnableUnitDeactivation`, default OFF; requires the approved 020
source entry, records the mode and checks API capabilities before declaring READY.
No restart/business write was performed during reconciliation.

## Small, additive contract

- Add `Units.IsActive bit NOT NULL DEFAULT(1)`: all existing IDs, names and dates stay.
  No new persistent table; the reviewed user-table count remains 27.
- ALTER only `ListBaseUnits` to return active IDs/names in its unchanged two-column
  result. Existing products/invoice snapshots retain their stored unit text.
- New `DeactivateSandboxUnit`, EXECUTE AS OWNER, one narrow role EXECUTE grant.
  The API retains auth/origin/actor/Int64/pending-key rules. The default-off deployment
  gate is `SandboxProducts:UnitDeactivationEnabled`; it also requires existing unit
  management/product writes. No launcher/configuration flag is enabled by this work.
- Replay checks actor and exact payload before checking current active state. A new
  request requires matching positive ID/normalized name and active state, under the
  existing shared exclusive transaction lock. Unknown/ambiguous/deep evidence fails
  closed through the unchanged 018 scanner and helper. All current products (including
  inactive), invoices, archives, audit, retained requests and declared FKs are scanned.
- Only exact standalone AddUnit requests for this unit are exempt: UnitId FK matches,
  ProductId NULL, nine unique canonical payload keys, NULL product/price fields,
  empty product text, exact normalized name, and three unique response keys with
  Product NULL/name/Int64 text ID matching. Unknown/duplicate/nested extra fields,
  other operations, product snapshots, or mismatched responses are NOT exempt.
  Requests/responses/FKs are never updated or deleted. Physical deletion remains 018.
- Transactionally set only this unit inactive and append its request plus audit event.
  No renaming, physical deletion, reactivation or rewriting existing financial rows.
- Two new triggers reject NEW inactive-unit assignments in Products and InvoiceItems,
  including stale clients/older write procedures. Unchanged stored unit text remains
  readable and unrelated edits preserve it. Existing supported writers share the same
  exclusive lock as deactivation. Normalized-name ambiguity blocks deactivation.
- Existing AddUnit uniqueness includes inactive units: their names cannot silently
  create replacements. Product-save guards prevent silently reusing a dormant name.

## Reviewed installation sequence (completed; do not rerun) and acceptance

1. Focused read-only preflight: exact sandbox, 27 tables, absent 020 column/objects,
   installed 018 helpers and original ListBaseUnits definition/settings/grants; retain
   original unit/financial/history/request/numbering and per-object evidence. Check a
   current recoverable checkpoint; an older unrelated receipt is not assumed current.
2. Explicit one-time SQL installation approval for the reviewed draft/hash. Expected
   changes: one column/default constraint, one procedure, two triggers, one ALTER of
   ListBaseUnits and one EXECUTE grant. No direct table grants/new tables/018 rerun.
3. Read-only postcheck: original values unchanged; all original units active; references
   and financial history intact; correct module/grant/trigger definitions and trust.
   Expect attributable Units/Products/InvoiceItems/ListBaseUnits metadata changes.
4. Source reconciliation is complete. Enable the default-off deployment gate only by
   explicitly passing `-EnableUnitDeactivation` through the secure launcher.
5. Separately approved synthetic SQL/browser acceptance: creation-request-only unit can
   deactivate, retains FK/request/audit, disappears from choices; exact replay/key
   conflict/stale inactive request; genuine product/draft/issued/cancelled/archive and
   noncanonical request references block; new product/item assignment is rejected;
   rollback leaves both active state and evidence unchanged on failure. No deletion.

Source-only/offline checks cannot establish SQL compilation, actual locks/permissions
or live persistence. Stop on a failed guard; never relax history checks or clean data.
