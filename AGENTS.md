# TandisInvoice permanent project rules

- This is a real company application. Data integrity, predictable financial behavior, and clear office workflows come first.
- Preserve existing data and Git history. Never reset or recreate a user's database to implement a change. Use versioned, transactional, non-destructive migrations and verify preservation and rollback.
- Never modify `Reference/فاکتور ها.xlsx`. It is reference-only; verify its original SHA-256 before committing: `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`.
- Keep business UI Persian and RTL, with readable layouts, safe keyboard behavior, and descriptive confirmations. Native Windows captions may remain LTR.
- Preserve historical customer, seller, product, unit, price, discount, and tax snapshots. Master-data changes must not rewrite finalized invoices.
- Keep Core / Infrastructure / App boundaries. SQL and transactions belong in Infrastructure. Financial calculations use decimal/integer rials, never float/double. Do not change financial or numbering rules without explicit authorization and regression tests.
- Do not implement cancellation UI, Excel integration, or other later-stage work unless explicitly requested.
- Product removal from normal use means deactivation; do not add physical product deletion.
- Before each commit, run a Release build and all tests, fix warnings/errors, review the diff/status, and verify the reference workbook hash.
- Keep Git clean at completion: commit intentional source/tests/docs/helpers only. Do not commit local test databases, harnesses, build outputs, or secrets. Preserve unrelated user changes.

- Stage 5B Excel synchronization is TEST-only: working workbooks must remain in TestOutput, with verified backups, validated staged output, durable recovery, and no loss of issued SQLite invoices. Production synchronization requires a later explicit request.
- Live SQLite must stay on the designated host's local disk, never a UNC/mapped network drive. Never deploy independent local issuing databases against the same company sequence. Shared drives may hold verified backups only; networking/central services require explicit authorization.
- Backups must use SQLite's online backup API and include Excel synchronization metadata/artifacts. Restore tests always create an isolated, non-issuing environment; never overwrite live data or silently activate a restored/moved database.
