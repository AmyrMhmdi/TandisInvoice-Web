# Production bank accounts and manual taxpayer status

The existing approved `BusinessWorkflowSchema` version **1** is now supported in
Active production environments as well as Pilot. The base `PRAGMA user_version`
remains **7**. This is not a V2/proforma schema or a change to financial/number rules.

## Fresh and existing installations

- A genuinely fresh `--setup-production` creates the extension transactionally in
  its private, empty attempt before publishing the production root. No TEST data,
  starting number or fabricated tax status is seeded.
- Normal startup of an existing production database remains read-only validation;
  it never enables the extension automatically. Close other app instances, use the
  designated ordinary account, and run the **updated executable** explicitly:

  ```powershell
  & 'C:\Program Files\TandisInvoice\TandisInvoice.App.exe' --enable-production-workflow
  ```

  Read the Persian confirmation. The current older installer is not rebuilt by this
  change; the executable must actually include this implementation before use.
- For an already authorized recovered Active installation, use the same command with
  `--recovered-data-root '<existing-activated-root>'`. Only the existing recovery
  validation can select that root; no arbitrary root/adoption switch is added.

## Upgrade safety and compatibility

The explicit upgrade requires a local Active database bound to this host/root,
compatible schema 7 and supported existing optional schemas. Pilot, portable DEMO,
TestOutput paths, Unconfigured, moved copies and RestoreReview are rejected.
The separate Pilot migration command and its TEST guards are retained.

Before changing an existing database, the service creates a **full online backup**
without pruning existing backups. It verifies payload hashes, integrity and source
identity/root/purpose, records the manifest hash, and rechecks SQLite `data_version`
inside the IMMEDIATE write transaction. A concurrent write or any backup failure
aborts before schema changes. DDL, legacy-account copy and audit are one transaction;
failed steps roll back. Retry after commit is a no-op, not a duplicate migration.

The extension copies only the current company's bank fields into its first default
account, retaining non-empty legacy fields even if other bank fields are NULL.
CompanySettings, issued invoice bank/party/price/tax snapshots, numbers, history and
existing taxpayer metadata are never rewritten. Old unknown tax statuses remain
unknown; the upgrade does not infer that an old invoice was not reported.

Both pre-extension and post-extension full backups remain schema-7 backups accepted
by existing verification, isolated read-only restore and explicit recovery. Full
SQLite backup retains account/default/selection/reporting/audit tables. Restored
review copies cannot enable the workflow or change accounts/status. No restore or
downgrade to the live source is performed. On any error preserve files and the
verified backup; do not delete journals or attempt a reset to force activation.

## Approved user workflow

Settings shows the existing multi-account editor. Draft bank selection is captured
at issuance; later account edits do not rewrite issued snapshots or PDF/Excel data.
On an issued application invoice, the existing taxpayer-status button changes the
manual reported/unreported state with confirmation and audit. Ever-reported history
remains permanent and continues to block unsafe corrections. Draft/cancelled,
duplicate, historical/file-preview and read-only viewers retain their restrictions.
This does not send anything to a tax portal or Excel or enable production Excel sync.

Focused verification uses only temporary synthetic production/Pilot roots: existing
issued invoice, fresh setup, account selection/snapshot preservation, manual status,
production view models without Excel/Pilot services, pre/post backup restore,
retention, failed/corrupt/foreign backup, concurrent writes/upgrades, rollback/retry,
newer versions, cancellation and restart. No real/VM database or existing TestOutput
is opened or modified.
