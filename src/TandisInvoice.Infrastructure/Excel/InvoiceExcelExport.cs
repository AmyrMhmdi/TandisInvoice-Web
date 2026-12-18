using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Infrastructure.Excel;

/// <summary>Creates a new one-invoice workbook from the read-only company invoice template.</summary>
public sealed class InvoiceExcelExport(string templatePath)
{
    private const string RequiredTemplateHash = "EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E";
    private readonly string _templatePath = Path.GetFullPath(templatePath);

    public static string FindApplicationTemplate()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "Reference", "فاکتور ها.xlsx");
            if (File.Exists(candidate)) return candidate;
        }
        throw new DataValidationException("قالب Excel فاکتور در کنار برنامه پیدا نشد.");
    }

    public string Save(string destination, InvoiceDocument invoice)
    {
        ExcelPrototypeExporter.ValidateInvoice(invoice);
        destination = Path.GetFullPath(destination);
        if (!destination.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new DataValidationException("پسوند فایل باید xlsx باشد.");
        if (destination.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Any(part => part.Equals("Reference", StringComparison.OrdinalIgnoreCase)))
            throw new DataValidationException("خروجی را خارج از پوشهٔ Reference ذخیره کنید.");
        if (string.Equals(destination, _templatePath, StringComparison.OrdinalIgnoreCase) || File.Exists(destination) || Directory.Exists(destination))
            throw new DataValidationException("فایل مقصد موجود است و بازنویسی نمی‌شود؛ نام تازه‌ای انتخاب کنید.");
        if (!File.Exists(_templatePath)) throw new DataValidationException("قالب Excel فاکتور پیدا نشد.");

        var staged = Path.Combine(Path.GetDirectoryName(destination)!, ".TandisInvoice-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            using (var template = new FileStream(_templatePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (Convert.ToHexString(SHA256.HashData(template)) != RequiredTemplateHash)
                    throw new DataValidationException("هش قالب مرجع با نسخهٔ تأییدشده یکسان نیست؛ خروجی ساخته نشد.");
                template.Position = 0;
                using var source = new ZipArchive(template, ZipArchiveMode.Read, leaveOpen: true);
                BuildStandalone(source, staged, invoice);
            }
            ValidateStandalone(staged, invoice);
            File.Move(staged, destination, overwrite: false);
            return destination;
        }
        catch (DataValidationException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or XmlException or InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or OverflowException)
        {
            throw new DataValidationException("خروجی Excel ساخته نشد؛ مسیر، دسترسی فایل و قالب فاکتور را بررسی کنید.");
        }
        finally { if (File.Exists(staged)) File.Delete(staged); }
    }

    private static void BuildStandalone(ZipArchive source, string target, InvoiceDocument invoice)
    {
        var sheets = Sheets(source);
        var templatePart = sheets["2128"];
        var workbook = Load(source, "xl/workbook.xml");
        var relationships = Load(source, "xl/_rels/workbook.xml.rels");
        var invoiceSheet = workbook.Descendants(S + "sheet").Single(sheet => (string?)sheet.Attribute("name") == "2128");
        var sheetRelationshipId = (string)invoiceSheet.Attribute(R + "id")!;
        var sheetRelationship = relationships.Root!.Elements(P + "Relationship").Single(rel => (string?)rel.Attribute("Id") == sheetRelationshipId);
        if ((string?)sheetRelationship.Attribute("TargetMode") == "External") throw new InvalidDataException("External invoice worksheet relationship.");
        var drawingId = (string)Load(source, templatePart).Root!.Element(S + "drawing")!.Attribute(R + "id")!;
        var drawingPart = RelTarget(source, templatePart, drawingId);
        var drawingRelationshipsPart = Relationships(drawingPart);
        if (source.GetEntry(drawingRelationshipsPart) is not null) throw new InvalidDataException("Unsupported related drawing parts.");
        var styles = Load(source, "xl/styles.xml");
        var (sheet, drawing, totalRow) = InvoiceSheetBuilder.Build(source, invoice, styles, drawingId, matchPrint: true);

        invoiceSheet.SetAttributeValue("name", invoice.InvoiceNumber);
        workbook.Descendants(S + "sheet").Where(node => !ReferenceEquals(node, invoiceSheet)).Remove();
        workbook.Descendants(S + "definedName").Remove();
        var view = workbook.Descendants(S + "workbookView").FirstOrDefault();
        view?.SetAttributeValue("activeTab", 0);
        view?.SetAttributeValue("firstSheet", 0);
        InvoicePrintLayout.SetPrintArea(workbook, invoice.InvoiceNumber!, 0, totalRow + 3);
        workbook.Root!.Element(S + "definedNames")!.Add(new XElement(S + "definedName",new XAttribute("name","_xlnm.Print_Titles"),new XAttribute("localSheetId",0),$"'{invoice.InvoiceNumber!.Replace("'","''",StringComparison.Ordinal)}'!$1:$15"));
        var calculation = workbook.Root!.Element(S + "calcPr");
        if (calculation is null)
        {
            calculation = new XElement(S + "calcPr");
            workbook.Root.Add(calculation);
        }
        calculation.SetAttributeValue("fullCalcOnLoad", 1);
        calculation.SetAttributeValue("forceFullCalc", 1);
        calculation.SetAttributeValue("calcMode", "auto");

        relationships.Root.Elements(P + "Relationship").Where(rel =>
            ((string?)rel.Attribute("Type"))?.EndsWith("/worksheet", StringComparison.Ordinal) == true && (string?)rel.Attribute("Id") != sheetRelationshipId ||
            ((string?)rel.Attribute("Type"))?.EndsWith("/calcChain", StringComparison.Ordinal) == true).Remove();

        var contentTypes = Load(source, "[Content_Types].xml");
        foreach (var part in contentTypes.Root!.Elements().Where(element => element.Name.LocalName == "Override").ToArray())
        {
            var name = (string?)part.Attribute("PartName") ?? "";
            if (name.StartsWith("/xl/worksheets/", StringComparison.OrdinalIgnoreCase) && name != "/" + templatePart ||
                name.StartsWith("/xl/drawings/", StringComparison.OrdinalIgnoreCase) && name != "/" + drawingPart ||
                name.StartsWith("/xl/tables/", StringComparison.OrdinalIgnoreCase) || name.Equals("/xl/calcChain.xml", StringComparison.OrdinalIgnoreCase))
                part.Remove();
        }

        var app = Load(source, "docProps/app.xml");
        XNamespace vectorTypes = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
        var worksheetCount = app.Descendants(vectorTypes + "i4").SingleOrDefault();
        if (worksheetCount is not null) worksheetCount.Value = "1";
        var titles = app.Descendants(vectorTypes + "vector").FirstOrDefault(vector => vector.Parent?.Name.LocalName == "TitlesOfParts");
        if (titles is not null)
        {
            titles.RemoveNodes();
            titles.Add(new XElement(vectorTypes + "lpstr", invoice.InvoiceNumber));
            titles.SetAttributeValue("size", 1);
        }

        var replacements = new Dictionary<string, XDocument>(StringComparer.Ordinal)
        {
            ["xl/workbook.xml"] = workbook,
            ["xl/_rels/workbook.xml.rels"] = relationships,
            ["[Content_Types].xml"] = contentTypes,
            ["xl/styles.xml"] = styles,
            ["docProps/app.xml"] = app,
            [templatePart] = sheet,
            [drawingPart] = drawing
        };
        var keptSheetRelationships = Relationships(templatePart);
        using var file = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using (var output = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                if (entry.FullName == "xl/calcChain.xml" || entry.FullName.StartsWith("xl/tables/", StringComparison.Ordinal) ||
                    entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal) && entry.FullName.EndsWith(".xml", StringComparison.Ordinal) && entry.FullName != templatePart ||
                    entry.FullName.StartsWith("xl/worksheets/_rels/", StringComparison.Ordinal) && entry.FullName != keptSheetRelationships ||
                    entry.FullName.StartsWith("xl/drawings/", StringComparison.Ordinal) && entry.FullName != drawingPart)
                    continue;
                if (replacements.ContainsKey(entry.FullName)) continue;
                using var destination = output.CreateEntry(entry.FullName, CompressionLevel.Optimal).Open();
                using var input = entry.Open();
                input.CopyTo(destination);
            }
            foreach (var (part, document) in replacements) Write(output, part, document);
        }
        file.Flush(true);
    }

    private static void ValidateStandalone(string path, InvoiceDocument invoice)
    {
        using var zip = ZipFile.OpenRead(path);
        var sheets = Sheets(zip);
        if (sheets.Count != 1 || !sheets.ContainsKey(invoice.InvoiceNumber!) || sheets.ContainsKey("فاکتور کل"))
            throw new InvalidDataException("Invoice export must contain exactly one individual invoice sheet.");
        if (zip.Entries.Any(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal) &&
            entry.FullName.EndsWith(".xml", StringComparison.Ordinal) && entry.FullName != sheets[invoice.InvoiceNumber!]))
            throw new InvalidDataException("Unexpected worksheet part in invoice export.");
        foreach (var entry in zip.Entries.Where(entry => entry.FullName.EndsWith(".xml", StringComparison.Ordinal) || entry.FullName.EndsWith(".rels", StringComparison.Ordinal)))
        {
            using var stream = entry.Open();
            using var reader = Reader(stream);
            while (reader.Read()) { }
            if (!entry.FullName.EndsWith(".rels", StringComparison.Ordinal)) continue;
            var owner = entry.FullName == "_rels/.rels" ? "" : entry.FullName.Replace("/_rels/", "/", StringComparison.Ordinal)[..^5];
            foreach (var relationship in Load(zip, entry.FullName).Root!.Elements(P + "Relationship"))
            {
                if ((string?)relationship.Attribute("TargetMode") == "External") continue;
                var target = Resolve(owner, (string)relationship.Attribute("Target")!);
                if (zip.GetEntry(target) is null) throw new InvalidDataException("Broken invoice workbook relationship.");
            }
        }
        var sheet = Load(zip, sheets[invoice.InvoiceNumber!]);
        if (Text(Cell(sheet, "N2"), Strings(zip)) != invoice.InvoiceNumber ||
            Cell(sheet, $"N{16 + invoice.Items.Count}").Element(S + "v")?.Value != invoice.Totals.Final.ToString(System.Globalization.CultureInfo.InvariantCulture))
            throw new InvalidDataException("Invoice number or final total failed workbook read-back.");
    }
}
