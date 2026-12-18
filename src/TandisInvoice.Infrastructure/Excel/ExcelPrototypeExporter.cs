using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Infrastructure.Excel;

public sealed record ExcelPrototypeResult(string WorkbookPath,string RecoveryCopyPath,string InvoiceSheet,int SummaryRow,string SourceSha256);

// This prototype always starts from Reference and publishes only a NEW file in TestOutput.
// It has no production-workbook or automatic-issuance integration.
public sealed class ExcelPrototypeExporter(string projectRoot)
{
    private readonly string _root=Path.GetFullPath(projectRoot);
    public string ReferencePath => Path.Combine(_root,"Reference","فاکتور ها.xlsx");
    public string TestOutputDirectory => Path.Combine(_root,"TestOutput");
    public ExcelPrototypeResult Export(InvoiceDocument invoice,IReadOnlyList<InvoiceListEntry> databaseInvoices,string outputName)
    {
        ValidateInvoice(invoice);
        if(Path.GetFileName(outputName)!=outputName || !outputName.EndsWith(".xlsx",StringComparison.OrdinalIgnoreCase) || outputName.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || outputName.Contains(':'))
            throw new DataValidationException("نام خروجی باید فقط نام یک فایل xlsx در پوشهٔ TestOutput باشد.");
        string? temporary=null, incompleteRecovery=null;
        try
        {
            RejectReparsePoints(_root); RejectReparsePoints(Path.GetDirectoryName(ReferencePath)!); RejectReparsePoints(ReferencePath);
            Directory.CreateDirectory(TestOutputDirectory); RejectReparsePoints(TestOutputDirectory);
            var output=Path.Combine(TestOutputDirectory,outputName);
            if(File.Exists(output) || Directory.Exists(output)) throw new DataValidationException("فایل خروجی از قبل وجود دارد؛ برای حفظ نسخهٔ قبلی نام دیگری انتخاب کنید.");
            // Holding this read-only handle denies writers while inspection and copying run.
            using var reference=new FileStream(ReferencePath,FileMode.Open,FileAccess.Read,FileShare.Read);
            var hash=Convert.ToHexString(SHA256.HashData(reference)); reference.Position=0;
            var run=Guid.NewGuid().ToString("N");
            var recovery=Path.Combine(TestOutputDirectory,$"{Path.GetFileNameWithoutExtension(outputName)}.source-{run}.xlsx");
            incompleteRecovery=recovery;
            using(var backup=new FileStream(recovery,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {reference.CopyTo(backup); backup.Flush(true);}
            using(var copied=File.OpenRead(recovery))
                if(Convert.ToHexString(SHA256.HashData(copied))!=hash) throw new InvalidDataException("Recovery copy validation failed.");
            incompleteRecovery=null;
            using var source=new ZipArchive(reference,ZipArchiveMode.Read,leaveOpen:true);
            var used=ExcelInvoiceNumberReader.Read(source);
            var number=Number(invoice.InvoiceNumber!)!.Value;
            if(used.Contains(number) || databaseInvoices.Any(x=>x.Id!=invoice.Id && Number(x.InvoiceNumber ?? "")==number))
                throw new DataValidationException("شمارهٔ فاکتور قبلاً در Excel یا پایگاه داده استفاده شده است.");
            temporary=Path.Combine(TestOutputDirectory,$".export-{run}.tmp");
            Build(source,temporary,invoice);
            ValidatePackage(temporary,invoice);
            reference.Position=0;
            if(Convert.ToHexString(SHA256.HashData(reference))!=hash) throw new InvalidDataException("Reference changed during export.");
            // Same-volume rename, no overwrite. A failed publish retains any prior output.
            File.Move(temporary,output,overwrite:false); temporary=null;
            return new(output,recovery,invoice.InvoiceNumber!,5,hash);
        }
        catch(DataValidationException) {throw;}
        catch(Exception error) when(error is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException or XmlException or InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or OverflowException)
        {throw new DataValidationException("ساخت خروجی آزمایشی Excel انجام نشد. فایل، دسترسی و ساختار الگو را بررسی کنید؛ فایل مبدأ و خروجی قبلی تغییر نکردند.");}
        finally
        {
            if(temporary is not null && File.Exists(temporary)) File.Delete(temporary);
            if(incompleteRecovery is not null && File.Exists(incompleteRecovery)) File.Delete(incompleteRecovery);
        }
    }
    private static void RejectReparsePoints(string path)
    {
        for(var current=new DirectoryInfo(Path.GetDirectoryName(path)!);current is not null;current=current.Parent)
            if((current.Attributes & FileAttributes.ReparsePoint)!=0) throw new DataValidationException("مسیر پیوندی برای خروجی آزمایشی مجاز نیست.");
        if((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new DataValidationException("فایل یا پوشهٔ پیوندی برای این آزمایش مجاز نیست.");
    }
    internal static void ValidateInvoice(InvoiceDocument invoice)
    {
        if(invoice.Id<=0 || invoice.Status!=InvoiceStatus.Issued || Number(invoice.InvoiceNumber ?? "") is not { } number || number.ToString(System.Globalization.CultureInfo.InvariantCulture)!=invoice.InvoiceNumber)
            throw new DataValidationException("فقط فاکتور صادرشده با شمارهٔ نهایی عددی معتبر قابل خروجی آزمایشی است.");
        if(invoice.Items.Count is <1 or >200) throw new DataValidationException("این نمونهٔ سازگاری از ۱ تا ۲۰۰ ردیف کالا پشتیبانی می‌کند.");
        var sum=InvoiceTotals.Zero;
        foreach(var line in invoice.Items)
        {
            var a=line.StoredAmounts ?? throw new DataValidationException("مبالغ تاریخی ردیف فاکتور موجود نیست.");
            if(a.Gross-a.Discount!=a.Net || a.Net+a.Tax!=a.Final || a.Discount!=line.DiscountRials) throw new DataValidationException("مبالغ تاریخی فاکتور سازگار نیستند.");
            foreach(var value in new[]{line.UnitPriceRials,line.QuantityMicros,a.Gross,a.Discount,a.Net,a.Tax,a.Final})
                if(value<0 || value>999999999999999L) throw new DataValidationException("مقدار فاکتور از دقت عددی امن Excel بیشتر است؛ خروجی ساخته نشد.");
            sum=new(checked(sum.Gross+a.Gross),checked(sum.Discount+a.Discount),checked(sum.Net+a.Net),checked(sum.Tax+a.Tax),checked(sum.Final+a.Final));
        }
        if(sum!=invoice.Totals || new[]{sum.Gross,sum.Discount,sum.Net,sum.Tax,sum.Final}.Any(value=>value>999999999999999L)) throw new DataValidationException("جمع یا دقت عددی فاکتور برای خروجی Excel معتبر نیست.");
    }
    internal static int Build(ZipArchive source,string target,InvoiceDocument invoice)
    {
        var sheets=Sheets(source); var summary=sheets["فاکتور کل"];
        var summaryDoc=ReadSummaryHeader(source,summary);
        var tableRel=(string)summaryDoc.Descendants(S+"tablePart").Single().Attribute(R+"id")!;
        var tablePart=RelTarget(source,summary,tableRel); var table=Load(source,tablePart);
        var summaryTotal=SummarySheetBuilder.TotalRow(table);
        table.Root!.SetAttributeValue("ref",$"A1:L{summaryTotal+1}"); table.Root.Element(S+"autoFilter")!.SetAttributeValue("ref",$"A1:L{summaryTotal}");
        var workbook=Load(source,"xl/workbook.xml"); var rels=Load(source,"xl/_rels/workbook.xml.rels"); var types=Load(source,"[Content_Types].xml"); var styles=Load(source,"xl/styles.xml");
        var id=workbook.Descendants(S+"sheet").Max(x=>(int)x.Attribute("sheetId")!)+1;
        var suffix=Guid.NewGuid().ToString("N"); var sheetPart=$"xl/worksheets/tandis-{suffix}.xml"; var drawingPart=$"xl/drawings/tandis-{suffix}.xml"; var relation="tandis"+suffix;
        var (sheet,drawing,total)=InvoiceSheetBuilder.Build(source,invoice,styles,"rId1");
        workbook.Root!.Element(S+"sheets")!.Add(new XElement(S+"sheet",new XAttribute("name",invoice.InvoiceNumber!),new XAttribute("sheetId",id),new XAttribute(R+"id",relation)));
        InvoicePrintLayout.SetPrintArea(workbook,invoice.InvoiceNumber!,sheets.Count,total+3);
        var calc=workbook.Root.Element(S+"calcPr"); if(calc is null) {calc=new XElement(S+"calcPr"); workbook.Root.Element(S+"definedNames")!.AddAfterSelf(calc);}
        calc.SetAttributeValue("fullCalcOnLoad",1); calc.SetAttributeValue("forceFullCalc",1);
        workbook.Descendants(S+"workbookView").FirstOrDefault()?.SetAttributeValue("activeTab",sheets.Count);
        sheet.Descendants(S+"sheetView").First().SetAttributeValue("tabSelected",1);
        rels.Root!.Elements().Where(x=>((string?)x.Attribute("Type"))?.EndsWith("/calcChain",StringComparison.Ordinal)==true).Remove();
        rels.Root.Add(new XElement(P+"Relationship",new XAttribute("Id",relation),new XAttribute("Type",R.NamespaceName+"/worksheet"),new XAttribute("Target",sheetPart[3..])));
        XNamespace ct="http://schemas.openxmlformats.org/package/2006/content-types";
        types.Root!.Elements().Where(x=>(string?)x.Attribute("PartName")=="/xl/calcChain.xml").Remove();
        foreach(var (part,type) in new[]{(sheetPart,"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"),(drawingPart,"application/vnd.openxmlformats-officedocument.drawing+xml")})
            types.Root.Add(new XElement(ct+"Override",new XAttribute("PartName","/"+part),new XAttribute("ContentType",type)));
        var app=Load(source,"docProps/app.xml");
        XNamespace vt="http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
        var titles=app.Root!.Elements().Single(x=>x.Name.LocalName=="TitlesOfParts").Element(vt+"vector")!;
        titles.Add(new XElement(vt+"lpstr",invoice.InvoiceNumber!)); titles.SetAttributeValue("size",titles.Elements().Count());
        var heading=app.Descendants(vt+"i4").Single(); heading.Value=(sheets.Count+1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var replacements=new Dictionary<string,XDocument> { ["xl/workbook.xml"]=workbook,["xl/_rels/workbook.xml.rels"]=rels,["[Content_Types].xml"]=types,["xl/styles.xml"]=styles,["docProps/app.xml"]=app,[tablePart]=table };
        using var file=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using(var output=new ZipArchive(file,ZipArchiveMode.Create,leaveOpen:true))
        {
            foreach(var entry in source.Entries)
            {
                if(entry.FullName=="xl/calcChain.xml") continue;
                if(replacements.ContainsKey(entry.FullName)) continue;
                else
                {
                    using var destination=output.CreateEntry(entry.FullName,CompressionLevel.Optimal).Open();
                    if(entry.FullName==summary) SummarySheetBuilder.Write(entry,destination,invoice,total,styles,summaryTotal);
                    else {using var input=entry.Open(); input.CopyTo(destination);}
                }
            }
            foreach(var (part,document) in replacements) Write(output,part,document);
            Write(output,sheetPart,sheet); Write(output,drawingPart,drawing);
            Write(output,Relationships(sheetPart),new XDocument(new XElement(P+"Relationships",new XElement(P+"Relationship",new XAttribute("Id","rId1"),new XAttribute("Type",R.NamespaceName+"/drawing"),new XAttribute("Target","../drawings/"+Path.GetFileName(drawingPart))))));
        }
        file.Flush(true);
        return summaryTotal;
    }
    // Stream header/tail metadata without materializing the huge sheetData element.
    private static XDocument ReadSummaryHeader(ZipArchive zip,string part)
    {
        using var stream=zip.GetEntry(part)!.Open(); using var reader=Reader(stream);
        var result=new XDocument(new XElement(S+"worksheet"));
        while(!reader.EOF)
        {
            if(reader.NodeType==XmlNodeType.Element && reader.LocalName=="tableParts") result.Root!.Add(XNode.ReadFrom(reader));
            else reader.Read();
        }
        return result;
    }
    internal static void ValidatePackage(string path,InvoiceDocument invoice)
    {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        ValidatePackage(file,invoice);
    }
    internal static void ValidatePackage(Stream file,InvoiceDocument invoice)
    {
        file.Position=0; using var zip=new ZipArchive(file,ZipArchiveMode.Read,leaveOpen:true);
        if(zip.Entries.Select(x=>x.FullName).Distinct(StringComparer.Ordinal).Count()!=zip.Entries.Count) throw new InvalidDataException("Duplicate package parts.");
        var sheets=Sheets(zip); var newSheet=Load(zip,sheets[invoice.InvoiceNumber!]);
        if(Text(Cell(newSheet,"N2"),Strings(zip))!=invoice.InvoiceNumber) throw new InvalidDataException("Invoice number mismatch.");
        if(Cell(newSheet,$"N{16+invoice.Items.Count}").Element(S+"v")!.Value!=invoice.Totals.Final.ToString(System.Globalization.CultureInfo.InvariantCulture)) throw new InvalidDataException("Total mismatch.");
        SummarySheetBuilder.ValidateInvoice(zip,invoice);
        foreach(var entry in zip.Entries.Where(e=>e.FullName.EndsWith(".xml",StringComparison.Ordinal) || e.FullName.EndsWith(".rels",StringComparison.Ordinal)))
        {
            using var stream=entry.Open(); using var reader=Reader(stream); while(reader.Read()) { }
            if(entry.FullName.EndsWith(".rels",StringComparison.Ordinal))
            {
                var owner=entry.FullName=="_rels/.rels" ? "" : entry.FullName.Replace("/_rels/","/")[..^5];
                foreach(var rel in Load(zip,entry.FullName).Root!.Elements())
                    if((string?)rel.Attribute("TargetMode")!="External" && zip.GetEntry(Resolve(owner,(string)rel.Attribute("Target")!)) is null) throw new InvalidDataException("Broken package relationship.");
            }
        }
    }
}
