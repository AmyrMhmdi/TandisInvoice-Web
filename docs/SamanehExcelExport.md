# سامانه — offline invoice-item export (Stages 9.8 / 9.8.1 / 9.8.2)

The sidebar page exports selected current application-issued invoices to one editable RTL worksheet. It does not contact a tax service, submit invoices, or update tax-reporting status. Cancellation and correction workflows are unchanged.

## Source and amounts

- `SqliteTaxExportSource` reads the current invoice rows in a single read transaction. Issuance audit evidence is required; cancelled invoices, correction archives, historical Excel imports and replaced documents are excluded. A selected invoice corrected or cancelled since page loading must be reloaded and selected again.
- `TaxSystemExport` projects saved item descriptions, units, quantities, fees, discounts and applied VAT rate. Product codes and the live catalogue are not tax-ID sources. Each line is recalculated with the existing `InvoiceCalculator`; every stored line amount and the complete invoice totals must agree, otherwise export fails.
- Each item becomes one data row with its invoice number repeated. Decimal quantities retain up to six places; money uses integer rials and the established rounding. VAT is the actual percentage (for example 9.5), not a fixed template example or a fraction such as 0.095.
- Identifiers and invoice numbers are explicit text cells, including leading zeros. Quantities/amounts are numeric. Numbers exceeding Excel's 15-significant-digit precision are rejected instead of rounded silently. Descriptions and instructions are inline text, never formulas. The exporter stages and reads the package before publishing; existing destination files and files under `Reference` cannot be overwritten.
- Calculated monetary cells now contain real formulas, with saved, reconciled amounts as their initial numeric caches. On row 5 these are `G5=ROUND(D5*F5,0)`, `I5=G5-H5`, `K5=ROUND(I5*J5/100,0)` and `L5=I5+K5`; every following row uses its own references. Gross and VAT round half-rial values away from zero, matching issuance. Export also checks formula inputs against each row's cached amounts before publishing. Workbook calculation is automatic, full precision, with recalculation requested on opening and saving. Editing numeric inputs in Excel updates dependent amounts; it never writes changes back to TandisInvoice. Enter quantities with at most six decimal places, whole-rial fees/discounts and valid percentage rates, as in the application.

## Reference and workbook structure

The two original, read-only company photographs are local inputs:

- `Reference/SamanehTemplate/samaneh_columns_1_to_5.jpg` — SHA-256 `E9A8DA052E06B1E6525BEA7CF8432F8584FF425299DDFFB6653289C3BE8B6911`
- `Reference/SamanehTemplate/samaneh_columns_6_to_12.jpg` — SHA-256 `1916564D553904C057EAADC2DFED0F2ACFAD05D68FB2A877B8E131921493F015`

They depict two portions of one table, not separate worksheets. The originals remain local, unmodified and ignored by Git; the application has no runtime dependency on them. No editable original template workbook was available.

The workbook has exactly 12 columns, in the requested logical order from invoice number through `tsstam`, with RTL sheet display. Row 1 contains Persian labels; row 2 the codes (the invoice-number code is blank); row 3 mandatory/optional flags; row 4 instructions. Unit (`mu`) and final item amount (`tsstam`) are marked optional as photographed; all other columns are mandatory. Data begins on row 5. The four header rows are frozen. Gray heading/code rows and header borders approximate the photographed appearance; widths, line breaks and spacing are adapted for an editable worksheet. There are no totals, buyer/date columns, sample invoice rows or extra explanations in the file.

The VAT instruction's Latin expression is corrected to exactly `Ks=Is*J` as explicitly requested in Stage 9.8.1; its remaining `J`/`Is` definitions and all other headings/codes/instructions are unchanged. This instruction is text; real VAT formulas divide the percentage by 100 and use established rial rounding. This reconstruction is not a claim of acceptance by any external submission system.

## Worksheet typography and localized display

All four header rows and data cells use the installed **B Nazanin**, 14 pt (bold where previously approved), horizontal/vertical centering and wrapping. Existing gray header fills and thin black header borders remain. Row heights allow additional font breathing room; the 12-column structure and frozen four-row header are unchanged. Excel substitutes a local font if B Nazanin is unavailable; no font files are embedded or installed by this export.

Stage 9.8.2 replaces the locale-prefixed custom formats with native Excel formats: **General (built-in 0)** for quantities/rates and **Number `#,##0` (built-in 3)** for whole-rial prices/amounts. The previous `0.######` pattern could leave a decimal separator on an integer; RTL display was consistent with the reported `.100`. General displays `100`, `0`, `105.5`, `0.5` and `108.25` without an empty decimal part or unnecessary trailing zeros, and continues to handle integer-to-fraction edits automatically. The whole-rial format shows large amounts in full with native grouping rather than scientific notation. No column, numeric value, formula, rounding rule or automatic-recalculation setting changes.

These native formats follow Excel/Windows regional conventions for decimal/group separators. Persian digit shapes depend on the Excel version, regional settings and font rendering; B Nazanin remains assigned, but no unsupported locale prefix or forced digit shaping is used. Values/caches/formula references remain invariant ASCII numeric XML, and sstid remains a 13-digit text identifier with its original leading zeros. No numeric values are replaced with localized strings, `TEXT` formulas or substitution tricks, preserving calculation and submission compatibility. Native Excel/locale appearance remains a manual check; automated validation uses isolated workbook read-back and a headless spreadsheet engine, not desktop Excel.

Microsoft documents that [number formats affect display without changing cell values](https://support.microsoft.com/en-us/excel/get-started/available-number-formats-in-excel?tp=1) and that [computer language/region settings affect custom formats](https://support.microsoft.com/en-us/excel/review-guidelines-for-customizing-a-number-format). The rounding sequence uses the standard [ROUND behavior](https://support.microsoft.com/en-us/excel/round-a-number).

## Identifier preference and overrides

`2720000057757` is the **provisional operator-supplied** default. It has not been verified against the original company source. The page keeps this warning visible. Confirm it before actual submission, including the correct identifier for every exported item.

The page's default field is editable; «ذخیره پیش‌فرض» stores it in the environment's `TaxExportDefaults.json`, separate from SQLite and financial snapshots. This reconstructible preference is not added to the existing backup scope; re-enter it when needed in another/restored environment. Per-item overrides apply only to the current export session and do not change the product, invoice or preference. Updating the default does not replace manual overrides. Both paths accept exactly 13 decimal digits, normalizing Persian/Arabic digits and retaining zeros.

Separate manual submission-status persistence is deferred: it needs a durable invoice-linked audit/recovery design and must not be conflated with the existing tax-reporting history. Export never marks an invoice submitted.

## Manual operator checks

1. Open «سامانه», search by number/buyer/Persian date, select one or several invoices and check invoice/item counts. The header checkbox selects or clears the visible search results; selections outside the search remain included in the displayed total.
2. Confirm the default identifier with the company. Override an item, change the default and confirm that the explicit override remains. Save the preference only when intended.
3. Export with a new filename, open the workbook and review all four header rows, 12 columns, B Nazanin/centering, numeric quantities/amounts and repeated invoice numbers. Compare a decimal-quantity invoice and a corrected invoice against current details. Change D/F in an isolated exported copy and confirm G/I/K/L recalculate; check Excel's application calculation mode if an existing session forces manual calculation. Check Persian digit display on the operator's Excel/Windows locale without changing identifier digits or source numeric types.
4. Reload after corrections/cancellations. A stale selection must fail clearly. Confirm that cancelled/history rows are absent and exporting has not changed reporting status. Actual submission is a separate operator action.
