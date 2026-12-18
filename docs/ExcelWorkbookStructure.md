# Reference workbook structure (Stage 5A)

Read-only inspection of `Reference/فاکتور ها.xlsx`. SHA-256 before inspection and export: `EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E`. No production workbook is configured.

## Package and layout

The workbook has four RTL sheets: `2126`, `2127`, `2128`, and `فاکتور کل`. They use shared strings, styles, a theme, three drawing parts, one native Excel Table, and a calculation chain. There are no embedded raster images, VBA, external workbook links, or printer binary parts. Each invoice drawing contains two rectangular sale-type markers (cash/credit), not pictures.

The invoice sheets share the same form. `2128` is the prototype template because its title is correct and it has the most item rows. `2127!A1` contains `2127` instead of the normal title; this existing difference is retained in that original sheet. The prototype does not alter the three historical invoice sheets.

| Field | Cell / columns |
|---|---|
| Title | A1:K3 merged |
| Final number / Jalali date | N2 / N3 |
| Seller name / economic identifier | C5:G5 / J5:L5 |
| Seller province / county / postal / city | C6:D6 / G6:H6 / J6:L6 / N6 |
| Seller address / telephone | C7:I7 / L7:N7 |
| Buyer name / economic identifier | C9:G9 / J9:L9 |
| Buyer province / county / postal / city | C10:D10 / G10:H10 / J10:L10 / N10 |
| Buyer address / telephone | C11:I11 / L11:N11 |
| Item group / column numbers / headers / calculation legend | Rows 12 / 13 / 14 / 15 |
| First item | Row 16 |
| Line / code / description | A / B / C:E merged |
| Quantity / unit / unit price | F:G merged / H / I |
| Gross / discount / net / VAT / final rials | J / K / L / M / N |
| Applied VAT fraction | P16, outside the printed form |
| Totals / Persian rial words | J:N / C:I merged on total row |
| Cash / credit / notes | D / H / J:L on total + 1; markers in drawing |
| Seller/buyer signature labels | Total + 2 |
| Banking information | A:N merged on total + 3 |

Original item regions: 2126 rows 16–17 (total 18, bank 21); 2127 rows 16–19 (total 20, bank 23); 2128 rows 16–20 (total 21, bank 24). Rows after the form are mostly formatted blanks.

Original item formulas use `Jr=Ir*Fr`, `Lr=Jr-Kr`, `Mr=Lr*$P$16`, `Nr=Lr+Mr`. Some formulas in 2127/2128 use shared-formula anchors and followers. Totals use SUM; final totals vary between ROUND and ROUNDUP. The existing formulas are preserved on historical sheets.

No explicit page setup, print area, print titles, header/footer, page breaks, or scaling are stored. Invoice margins are left/right 0.7 in, top/bottom 0.75 in, header/footer 0.3 in. Excel therefore uses its defaults/user print settings; native print preview remains an acceptance check.

## Summary and invoice links

`فاکتور کل` is not a plain range: `Table1` occupies **A1:L5** with header row 1, invoice rows 2–4, and totals row 5. AutoFilter is A1:L4 and the style is TableStyleMedium2 with row stripes. There are no summary drawings or merged cells. The worksheet dimension is **A1:L1046571**, and its XML is approximately **216 MB uncompressed** because of over one million formatted rows. This existing formatting is deliberately preserved, not compacted.

| Column | Meaning / convention |
|---|---|
| A | Persian reporting year |
| B | Period as Persian ordinal (اول/دوم/سوم/چهارم) |
| C | Invoice number |
| D | Buyer/project |
| E | Tax portal status, existing convention اعلام نشده; export does not submit anything |
| F | Contract number |
| G | Invoice description |
| H | Jalali date text |
| I | Before-VAT amount, existing links: 2126!J18, 2127!J20, 2128!J21 |
| J | VAT, existing structured formula: before-VAT × percentage |
| K | Final amount, existing structured formula: before-VAT + VAT |
| L | VAT fraction, percentage formatting |

The total row has SUBTOTAL(109,Table1[...]) formulas in I/J/K. Table calculated-column definitions exist in J/K. Original rows and these definitions remain unchanged. The new row explicitly links I/J/K to the generated invoice net/VAT/final totals. This is an intentional calculated-column exception: discounts and per-line rial rounding must reconcile with the issued SQLite snapshot, rather than silently recomputing invoice-level VAT.

## Prototype compatibility choices

- Package editing uses built-in .NET `System.IO.Compression` and LINQ to XML, plus streaming for the large summary. It does not round-trip the workbook through a general spreadsheet object model. [Microsoft documents the ZIP package/stream APIs used here](https://learn.microsoft.com/en-us/dotnet/api/system.io.compression.ziparchive?view=net-10.0). Unchanged package parts retain identical uncompressed bytes. Original invoice sheets/drawings, table definitions (apart from range extension), fonts and existing cell styles are retained. Generated-sheet print and readability overrides are described below.
- The template sheet and its drawing are cloned. The item region is replaced with 1–200 rows, merging C:E and F:G per row, moving the complete footer and sale markers together. New rows reuse the existing row styles. Footer/content row heights are increased only when text requires wrapping. Inputs too long for Excel’s row-height limit are rejected, not truncated. Quantity cells use up to six decimals instead of the template integer-only display.
- Names, addresses, banking, tax and prices come from the issued historical snapshots. Template customer/bank values are replaced or cleared. Both economic/national identifiers share the existing identifier slot with explicit labels. Seller settings have no separate county field, so that slot uses the stored city. No current company/customer/product lookups occur during export.
- Stored rounded gross and VAT per row are written as authoritative numeric values. Net/final and totals retain simple formulas with correct cached results. The calculation legend identifies the stored amounts. Export cannot change SQLite financial calculations, numbering, snapshots, cancellation, history or audit.
- Identifiers are literal text to preserve leading zeroes. Invoice numbers use the existing numeric convention up to 15 digits; longer numbers are literal text to preserve their exact value. Money is limited to 15 digits; unsupported precision fails visibly instead of changing values. All user text is literal inline text, so strings beginning with = cannot become formulas.
- Summary row 5 becomes the new invoice; the old total row moves into verified-empty row 6. Table1 grows to A1:L6 and its filter to A1:L5. The remaining summary XML tail is copied unchanged. If row 6 is occupied or the known table/template mapping has changed, export refuses the workbook.
- The derived calculation chain is removed and full recalculation requested, allowing Excel to rebuild it after adding the sheet and moving the total row. Existing formulas remain intact.
- Every export begins from the read-only Reference workbook, first saves a uniquely named recovery copy, builds a temporary package, reopens and checks XML, internal relationships, invoice number and final amount, then publishes a new output by same-directory rename. Existing output files are never overwritten. No production file can be selected in this prototype.
- Duplicate checks union positive normalized numeric sheet names and all numeric values in summary column C (including outside Table1) with all assigned SQLite numbers. Persian/Arabic digits and leading zeroes normalize to the same value. Export excludes only its own SQLite record; existing Excel numbers always block export. This compatibility check is advisory/manual and is not connected to issuance in Stage 5A.

## Exact layout inventory

### 2126

- Dimension: A1:Q45
- Column widths (Excel units): 1=8.85546875, 2=7.42578125, 3=8.140625, 4=8.42578125, 5=11.42578125, 6=4.7109375, 7=5.7109375, 8=11, 9=14.140625, 10=16.42578125, 11=7.7109375, 12=16.42578125, 13=15.42578125, 14=18.5703125, 15–16384=9.140625
- Row heights (points; unspecified = default 18): 2=25.5, 3=26.25, 4=24.75, 5=25.5, 6=22.5, 7=23.25, 8=26.25, 9=25.5, 10=22.5, 11=23.25, 12=24.75, 13=21, 14=36, 15=20.25, 16=26.25, 17=27, 18=24.75, 19=26.25, 20=21.75, 21=24, 22=21, 23=21, 24=21, 25=21, 26=21, 27=21, 28=21, 29=21, 30=21, 31=21, 32=21, 33=21, 34=21, 35=21, 36=24, 37=24, 38=24, 39=21, 40=21, 41=21, 42=21, 43=21, 44=21, 45=21
- Merged ranges: I36:K36, I37:K37, I38:K38, A18:B18, C18:I18, A19:C19, J19:L19, A20:E20, A21:N21, C14:E14, F14:G14, A15:I15, C16:E16, F16:G16, C17:E17, F17:G17, A11:B11, C11:I11, J11:K11, L11:N11, A12:N12, C13:E13, F13:G13, A8:N8, A9:B9, C9:G9, H9:I9, J9:L9, A10:B10, C10:D10, E10:F10, G10:H10, J10:L10, A6:B6, C6:D6, E6:F6, G6:H6, J6:L6, A7:B7, C7:I7, J7:K7, L7:N7, A1:K3, A4:N4, A5:B5, C5:G5, H5:I5, J5:L5

### 2127

- Dimension: A1:Q47
- Column widths (Excel units): 1=8.85546875, 2=7.42578125, 3=8.140625, 4=8.42578125, 5=11.42578125, 6=4.7109375, 7=5.7109375, 8=11, 9=14.85546875, 10=19.140625, 11=6.28515625, 12=18.5703125, 13=17.140625, 14=24, 15–16384=9.140625
- Row heights (points; unspecified = default 18): 2=22.5, 3=24.75, 4=24.75, 5=22.5, 6=22.5, 7=23.25, 8=26.25, 9=22.5, 10=22.5, 11=23.25, 12=24.75, 13=21, 14=36, 15=20.25, 16=24, 17=24, 18=24, 19=24.75, 20=24.75, 21=26.25, 22=21.75, 23=24, 24=21, 25=21, 26=21, 27=21, 28=21, 29=21, 30=21, 31=21, 32=21, 33=21, 34=21, 35=21, 36=21, 37=21, 38=21, 39=21, 40=21, 41=21, 42=21, 43=21, 44=21, 45=21, 46=21, 47=21
- Merged ranges: A21:C21, J21:L21, A22:E22, A23:N23, C18:E18, F18:G18, C19:E19, F19:G19, A20:B20, C20:I20, C14:E14, F14:G14, A15:I15, C16:E16, F16:G16, C17:E17, F17:G17, A11:B11, C11:I11, J11:K11, L11:N11, A12:N12, C13:E13, F13:G13, A8:N8, A9:B9, C9:G9, H9:I9, J9:L9, A10:B10, C10:D10, E10:F10, G10:H10, J10:L10, A6:B6, C6:D6, E6:F6, G6:H6, J6:L6, A7:B7, C7:I7, J7:K7, L7:N7, A1:K3, A4:N4, A5:B5, C5:G5, H5:I5, J5:L5

### 2128

- Dimension: A1:Q48
- Column widths (Excel units): 1=8.85546875, 2=7.42578125, 3=8.140625, 4=8.42578125, 5=11.42578125, 6=4.7109375, 7=5.7109375, 8=11, 9=14.85546875, 10=19.140625, 11=6.28515625, 12=18.5703125, 13=17.140625, 14=24, 15–16384=9.140625
- Row heights (points; unspecified = default 18): 2=22.5, 3=24.75, 4=24.75, 5=22.5, 6=22.5, 7=23.25, 8=26.25, 9=22.5, 10=22.5, 11=23.25, 12=24.75, 13=21, 14=36, 15=20.25, 16=24, 17=24, 18=24, 19=24, 20=24.75, 21=24.75, 22=26.25, 23=21.75, 24=24, 25=21, 26=21, 27=21, 28=21, 29=21, 30=21, 31=21, 32=21, 33=21, 34=21, 35=21, 36=21, 37=21, 38=21, 39=21, 40=21, 41=21, 42=21, 43=21, 44=21, 45=21, 46=21, 47=21, 48=21
- Merged ranges: A21:B21, C21:I21, A22:C22, J22:L22, A23:E23, A24:N24, C18:E18, F18:G18, C19:E19, F19:G19, C20:E20, F20:G20, C14:E14, F14:G14, A15:I15, C16:E16, F16:G16, C17:E17, F17:G17, A11:B11, C11:I11, J11:K11, L11:N11, A12:N12, C13:E13, F13:G13, A8:N8, A9:B9, C9:G9, H9:I9, J9:L9, A10:B10, C10:D10, E10:F10, G10:H10, J10:L10, A6:B6, C6:D6, E6:F6, G6:H6, J6:L6, A7:B7, C7:I7, J7:K7, L7:N7, A1:K3, A4:N4, A5:B5, C5:G5, H5:I5, J5:L5

Summary header height: 53.25 pt; invoice/total row height: 30.75 pt. Summary column widths: C 17.7109375, D 42, E 26.28515625, F 15.7109375, G 19.28515625, H 19.7109375, I 28.28515625, J 19.7109375, K 23, L 20.7109375. A/B use the sheet default. Summary view is RTL with D1 as top-left cell.

## Single-page print refinement

Comparison with original 2128 confirms that it has no stored orientation, paper size, fit mode or print area. Its used range extends to Q48, including formatted blanks and P16 (the tax helper). Historical sheets remain byte-identical.

Generated invoices explicitly use A4 landscape, 0.25-inch margins and fit-to-page enabled at 1 wide × 1 tall. Percentage scaling is omitted to avoid competing zoom settings. A sheet-local `_xlnm.Print_Area` spans A1:N(total row + 3), including the complete banking row and excluding helper cells and blank template tails. Generated manual page breaks are removed. See Microsoft's [PageSetup documentation](https://learn.microsoft.com/en-us/dotnet/api/documentformat.openxml.spreadsheet.pagesetup?view=openxml-3.0.1) and [fitToPage setting](https://learn.microsoft.com/en-us/dotnet/api/documentformat.openxml.spreadsheet.pagesetupproperties.fittopage?view=openxml-3.0.1).

B is widened to at least 10 units, with LTR, centered, wrapped product codes and content-driven row heights. K is widened to at least 12 units; numeric columns I:N expand further when grouped whole-rial values require it. Numeric wrapping and shrink-to-fit are disabled. Fonts, borders, merged ranges, stored amounts and formulas retain the company template conventions. Summary behavior is unchanged.

A conservative A4 printable-width/height estimate rejects output below two-thirds scale, preserving approximately 9.3-point body and 8-point product-code text from the original 14/12-point fonts. The data mapping still supports 200 rows, but a dense invoice cannot meet both one-page and readability requirements; such exports fail clearly and publish no partial workbook. Tests cover accepted 1/2/5/7-item layouts, exact print areas, settings, discount/code readability, and safe 40/200-row rejection. No database/schema changes are involved.

Native Excel 2016 verification found that `usePrinterDefaults=false` without a binary printer-settings part caused portrait/Letter fallback despite the explicit XML attributes. The exporter uses `usePrinterDefaults=true` with explicit 600-DPI values and A4/landscape settings. This combination was verified in native Excel Print Preview as A4, Landscape, Fit Sheet on One Page, 1 of 1, with the banking footer and numeric discounts visible. No machine-specific printer binary is embedded.
