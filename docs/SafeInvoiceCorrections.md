# Stage 9.5B — normal same-number corrections

Historical stage record. Stage 9.5C supersedes the tax/Excel eligibility restrictions below; see [Independent invoice corrections](IndependentInvoiceCorrections.md) for current policies and recovery boundaries.

This stage reuses Stage 8.9's current invoice row, guarded replacement of its item rows, immutable correction archive, verified online backup and one immediate SQLite transaction. It creates no duplicate issuing invoice or new revision system. The original invoice number never changes and the number sequence does not advance. Before/after JSON, hashes, reason, actor, time and verified backup identity remain in the existing archive.

Normal startup upgrades `InvoiceRevisionSchema` to version 2 inside the existing schema transaction, with foreign-key validation before commit. Existing version-1 archive and tax-review tables retain their rows; only the extension marker and controlled trigger definitions change. The base database/backup schema remains 7. Fresh installation adds empty archive/tax-review tables without assigning reporting facts to invoices. Restricted review/moved environments return before migration. The old TEST marker and fictional tax helper remain isolated test-fixture helpers and are not normal correction authorization.

## Eligibility and limits

- The database must be writable on its authorized local host, in Active or Pilot mode. Restored, moved and unconfigured issuing environments remain protected.
- The current invoice must be Issued and have application issuance audit evidence. Cancelled, draft and imported/unverified records are ineligible.
- Tax evidence must explicitly say not reported. Unknown status remains blocked. Any recorded reported history, including an earlier reported status later changed back, blocks corrections. Existing reporting safeguards and data are retained; this stage does not enable a new reporting workflow for installations without one.
- Original invoice number identity must be valid and conflict-free, including historical records and numeric/leading-zero variants. Corrections preserve its exact stored text.
- A legacy Excel connection or any sync job for this invoice blocks correction before backup/write. The existing writer can publish an original invoice but cannot atomically revise a published workbook and its recovery journal. Marking SQLite revised while leaving an exported original would create unsafe divergence, so that path stays blocked. No settings, job, workbook or history should be deleted to bypass this restriction. Existing sync/recovery code remains intact and rejects already revised invoices even after a later connection.

The existing editor permits buyer, item selection/quantity/unit-price/discount, invoice date, sale type, contract, description and notes. Seller identity, bank selection/snapshot, tax rate, replacement relationship and invoice number stay fixed. Manual prices and existing row values survive editing; category selection for new/replacement products uses Stage 9.4. Price suggestions do not reprice correction rows. A reason and explicit confirmation are required before the verified backup and atomic save. Eligibility is rechecked after the backup under the write lock, preventing cancellation/tax/sync races from bypassing the checks. Previous revisions remain immutable and read-only.

Current summaries, pricing and detail/print reloads read the same updated invoice row and item snapshots. Archived history remains separate and visibly non-current. Existing native print/PDF layout and Windows export behavior are unchanged.

## Manual verification checklist

Use the unchanged `D:\TandisInvoice\TestOutput\Stage91-Print-TEST-cd9e83f478\Start-DEMO.cmd`, which targets the updated Release executable. No seed/provision command is required. No existing TEST or production database was launched or migrated during this task; its next authorized startup applies the additive extension upgrade.

1. Inspect an eligible issued invoice's correction action and reason field. Confirm the number, bank and tax rate remain locked; Cancel should discard all pending edits.
2. When an intended correction is authorized, edit buyer/items or details, enter a reason and confirm. Verify one invoice retains the same number, latest totals/details are current, and both earlier and revised snapshots appear in history.
3. Preview/print the current invoice and verify revised values and safeguards. Check its summary and customer-specific last-sale price afterward.
4. Verify cancelled, ever-reported, unknown-tax, imported and Excel-linked records show clear restrictions. Keep existing sync/backup records intact. The current TEST environment may remain ineligible because of its legacy Excel connection; that is an explicit safety limit.

No Computer Use, screenshots, GUI automation or manual desktop testing is performed. Automated checks use isolated disposable databases, existing service fault injection and presentation models without desktop interaction.

## Validation results

- Final focused Release run: **176 passed, 0 failed, 0 skipped**, test duration **60 s**, measured wall **68.14 s**. Coverage includes normal Active-mode authorization without a TEST marker, eligibility/ever-reported history, immutable bank snapshots after account edits, reported/cancelled races during backup, reason/confirmation, stale/concurrent requests, rollback after archive/audit failures, duplicate-number protection, v1 migration preservation/late rollback, backup/isolated restore, current summaries/pricing/detail and print-source reloads, manual prices/categories, and legacy Excel blocking/unchanged workbooks. Relevant existing financial, numbering and data-integrity regressions were included; the full unrelated suite was skipped.
- One final Release solution build passed with **zero warnings/errors**, **83.69 s** MSBuild and **84.81 s** measured wall. No publish or packaging.
- Development validation initially passed 174/175; one new fixture compared an immediate issue response (without stored row amounts) against the persisted archive. Reloading the fixture's issued document fixed the comparison without weakening snapshot assertions. All 45 focused revision checks then passed before the final build/run, which also included the final bank and tax-race checks.
- All **522 existing Reference/TestOutput workbook/SQLite files remained byte-identical** to this task's initial preservation manifest. Reference SHA-256 remains `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`. No existing environment was launched, seeded or migrated during validation. The existing TEST launcher was read without execution and still points at the updated Release executable.
