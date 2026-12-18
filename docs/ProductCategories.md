# Stage 9.4 — fixed product categories

The catalogue has exactly `قطعات بتنی` and `کالای موقت`, shared by both product and invoice item forms. There is no category-management screen. New product details remain disabled until a category is selected; existing products open with their stored category. Both categories use the same units, validation and default prices. Product IDs and the existing global unique product code retain their meaning; moving a product between categories neither duplicates it nor changes historical invoices.

Products defaults to Concrete. The filter offers `همه`, Concrete and Temporary, combined with the existing name/code search. Saving a product in a different category brings that category into view unless All was already selected. Category switching uses the existing collection view, preserving table sorting.

New invoice items start with a category choice and no product suggestions. The existing searchable suggestion control then offers only active products in that category. Changing category clears the detached choice and search, preventing a hidden choice from being submitted. Each invoice row chooses independently, so mixed invoices require no invoice-wide category. Opening an existing row infers today's catalogue category without reapplying catalogue prices, units or discounts, including inactive products. Its invoice snapshot remains authoritative until the user explicitly selects another product. Cancelling an item dialog leaves the invoice unchanged.

## Migration and compatibility

`ProductCategoryMigration` is an additive catalogue extension with `ProductCategorySchema.Version = 1`, following the existing independently versioned extension pattern. The base invoice/backup schema remains version 7. Normal `DatabaseInitializer` startup adds a constrained `Products.Category` column with the Concrete default and the extension marker inside the existing immediate transaction. There is no table rebuild, product deletion/duplication or update to existing product timestamps. All uncategorized legacy products become Concrete; users can explicitly reclassify them afterward. Foreign-key validation happens before commit; late failure rolls back the column and extension marker together.

Restricted restore/moved-database review returns before migration. Older review databases without the extension are read as Concrete without database writes. Existing online SQLite backup/isolated-restore code preserves the extension and categories without a new backup format. Production or existing TEST databases were not opened or migrated by this task; the user’s next normal TEST launch applies the migration to that environment. Original Excel files and historical invoice snapshots do not gain category fields.

## Manual checks for the user

Use the unchanged `TestOutput/Stage91-Print-TEST-cd9e83f478/Start-DEMO.cmd`, which points at the updated Release executable. No provisioning or seed command is needed.

1. Open Products: Concrete is selected, existing products remain accessible, and All/Temporary combine with name/code search.
2. Open Add Product, verify details are disabled until selecting a category, then cancel if no new record is desired. Edit an existing product and verify its category, unit and price load correctly; Cancel discards changes.
3. Open an existing draft and Add Item: choose category, search by name/code, then switch category and verify the previous choice/search clears. Cancel leaves the draft untouched.
4. When making an intended invoice, add one item from each category. Reopen an item and confirm its price/discount/unit remain unchanged until another product is selected. Verify the ordinary totals and draft/issue workflow.

No Computer Use, screenshots, desktop automation or GUI walkthrough was performed for this stage. Automated UI checks instantiate controls offscreen; manual interface verification belongs to the user.

## Validation results

- Final focused Release tests: **119 passed, 0 failed, 0 skipped**, test duration **36 s**, measured command wall **47.88 s**. Coverage includes category persistence/constraints, combined category/search filtering, required category bindings, search reset and switching, mixed-category invoice totals/issuance, cancellation of detached item edits, inactive/reclassified snapshot editing, legacy migration/idempotence/late rollback, restricted old recovery reads and category preservation through online backup/isolated restore. Relevant existing catalogue, invoice, migration and backup regression tests ran because the catalogue extension changes storage.
- One Release solution build: **zero warnings/errors**, MSBuild **97.84 s**, measured wall **100.11 s**. No publish, packaging or full regression suite.
- Development validation initially passed 118/119; one Persian substring assertion rejected the correct message because of combining-mark matching. The assertion now checks the exact message. The seven category tests then passed before Release validation; no production behavior change was needed for that assertion.
- **518 existing Reference/TestOutput workbook and SQLite files remained byte-identical** to this stage's initial preservation manifest. Reference SHA-256: `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`. No existing TEST environment was launched, seeded or migrated during validation. Test records exist only in disposable isolated fixtures.
- The existing TEST launcher was inspected without execution and still targets `D:\TandisInvoice\src\TandisInvoice.App\bin\Release\net10.0-windows\TandisInvoice.App.exe`, updated by the build. Manual UI checks above remain for the user.
