using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Tests;

public sealed class ExcelPrototypeTests : IDisposable
{
    private readonly TestDatabase _db=new();
    private readonly string _root=Path.Combine(Path.GetTempPath(),"TandisInvoice.ExcelTests",Guid.NewGuid().ToString("N"));
    private ExcelPrototypeExporter Exporter=>new(_root);
    private SqliteInvoiceStore Invoices=>new(new SqliteConnectionFactory(_db.Paths));
    public ExcelPrototypeTests()
    {
        Directory.CreateDirectory(Path.Combine(_root,"Reference"));
        using var source=ZipFile.OpenRead(FindReference()); using var fixture=ZipFile.Open(Exporter.ReferencePath,ZipArchiveMode.Create);
        foreach(var entry in source.Entries)
        {
            using var destination=fixture.CreateEntry(entry.FullName).Open();
            if(entry.FullName=="xl/worksheets/sheet4.xml")
            {
                using var input=new StreamReader(entry.Open()); var buffer=new char[32768]; var count=input.ReadBlock(buffer,0,buffer.Length); var head=new string(buffer,0,count);
                var end=head.IndexOf("</row>",head.IndexOf("<row r=\"6\"",StringComparison.Ordinal),StringComparison.Ordinal)+6;
                using var writer=new StreamWriter(destination,new UTF8Encoding(false),leaveOpen:true);
                writer.Write(head[..end]);
                writer.Write("<row r=\"100\"><c r=\"C100\"><v>9999</v></c></row><row r=\"1046571\" s=\"106\" customFormat=\"1\"/>");
                writer.Write("</sheetData><pageMargins left=\"0.7\" right=\"0.7\" top=\"0.75\" bottom=\"0.75\" header=\"0.3\" footer=\"0.3\"/><tableParts count=\"1\"><tablePart xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" r:id=\"rId1\"/></tableParts></worksheet>");
            }
            else {using var input=entry.Open(); input.CopyTo(destination);}
        }
    }
    private static string FindReference()
    {
        for(var directory=new DirectoryInfo(AppContext.BaseDirectory);directory is not null;directory=directory.Parent)
        { var path=Path.Combine(directory.FullName,"Reference","فاکتور ها.xlsx"); if(File.Exists(path)) return path; }
        throw new FileNotFoundException("Reference fixture not found.");
    }
    private InvoiceDocument Issued(int count=2,long unitPrice=101)
    {
        _db.Store.SaveCompanySettings(new CompanySettings {CompanyName="Snapshot seller",Address="Seller address",BankName="Snapshot bank",BankInformation="Account info",IBAN="IR000000000000000000000000",NextInvoiceNumber=2129,DefaultTaxBasisPoints=1000});
        var buyer=_db.Store.SaveCustomer(new Customer {Name="Snapshot buyer",Address="Buyer address",NationalIdentifier="00123"});
        var product=_db.Store.SaveProduct(new Product {Name="Snapshot product",ProductCode="001",Unit="عدد",DefaultUnitPriceMinor=unitPrice});
        var draft=new InvoiceDocument {Customer=CustomerSnapshot.From(buyer),TaxBasisPoints=1000,ContractNumber="Contract",Description="Description",Notes="Notes",SaleType=SaleType.Credit,
            Items=Enumerable.Range(0,count).Select(_=>new InvoiceLine {ProductId=product.Id,ProductName=product.Name,ProductCode=product.ProductCode,Unit=product.Unit,UnitPriceRials=unitPrice,QuantityMicros=2500000,DiscountRials=1}).ToArray()};
        return Invoices.Get(Invoices.Issue(draft,"2129").Id);
    }
    private ExcelPrototypeResult Export(InvoiceDocument invoice,string name="output.xlsx")=>Exporter.Export(invoice,Invoices.List(),name);
    private static string Hash(string path) {using var stream=File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream));}
    private void Mutate(string part,Action<XDocument> action)
    {
        using var zip=ZipFile.Open(Exporter.ReferencePath,ZipArchiveMode.Update); var document=Load(zip,part); action(document); zip.GetEntry(part)!.Delete(); Write(zip,part,document);
    }
    [Fact]
    public void DetectsNumericSheetsSummaryAndNumbersOutsideTableWithoutOpeningForWrite()
    {
        File.SetAttributes(Exporter.ReferencePath,FileAttributes.ReadOnly); var before=Hash(Exporter.ReferencePath);
        var numbers=new ExcelInvoiceNumberReader().ReadUsedNumbers(Exporter.ReferencePath);
        Assert.Equal(new long[]{2126,2127,2128,9999},numbers.Order().ToArray()); Assert.Equal(before,Hash(Exporter.ReferencePath));
    }
    [Fact]
    public void DetectsPersianLeadingZeroSheetAndInlineSummaryNumbers()
    {
        Mutate("xl/workbook.xml",doc=>doc.Descendants(S+"sheet").First().SetAttributeValue("name","۰۰۲۱۲۶"));
        Mutate("xl/worksheets/sheet4.xml",doc=>Value(doc,"C4","۰۰۲۱۳۸"));
        var numbers=new ExcelInvoiceNumberReader().ReadUsedNumbers(Exporter.ReferencePath);
        Assert.Contains(2126L,numbers); Assert.Contains(2138L,numbers); Assert.Contains(2128L,numbers);
    }
    [Theory]
    [InlineData("2.150E3")][InlineData("2150.0")]
    public void IntegralExcelNumericRepresentationsCannotHideUsedNumbers(string value)
    {
        Mutate("xl/worksheets/sheet4.xml",doc=> {var cell=Cell(doc,"C4"); cell.Attribute("t")?.Remove(); cell.Element(S+"v")!.Value=value;});
        var reader=new ExcelInvoiceNumberReader(); Assert.Contains(2150L,reader.ReadUsedNumbers(Exporter.ReferencePath));
        Assert.Throws<DataValidationException>(()=>reader.EnsureAvailable("2150",Exporter.ReferencePath,[]));
    }
    [Theory]
    [InlineData("2128")][InlineData("۰۰۲۱۲۸")][InlineData("9999")]
    public void ExcelOnlyNumberIsRejectedEvenWithoutDatabaseRows(string number)
    {
        Assert.Empty(Invoices.List()); Assert.Throws<DataValidationException>(()=>new ExcelInvoiceNumberReader().EnsureAvailable(number,Exporter.ReferencePath,Invoices.List()));
    }
    [Fact]
    public void DuplicateCheckCombinesAllDatabaseStatusesAndAllowsOnlyOwnIssuedRecord()
    {
        var issued=Issued(); var reader=new ExcelInvoiceNumberReader();
        Assert.Throws<DataValidationException>(()=>reader.EnsureAvailable("2129",Exporter.ReferencePath,Invoices.List()));
        reader.EnsureAvailable("2129",Exporter.ReferencePath,Invoices.List(),issued.Id);
        Invoices.Cancel(issued.Id,issued.Revision,"reason");
        Assert.Throws<DataValidationException>(()=>reader.EnsureAvailable("2129",Exporter.ReferencePath,Invoices.List()));
        reader.EnsureAvailable("2130",Exporter.ReferencePath,Invoices.List());
    }
    [Theory]
    [InlineData(1)][InlineData(2)][InlineData(5)][InlineData(7)]
    public void GeneratedInvoiceSupportsVariableRowsAndKeepsMergesFooterAndDrawings(int count)
    {
        var issued=Issued(count); var result=Export(issued); using var zip=ZipFile.OpenRead(result.WorkbookPath);
        var sheet=Load(zip,Sheets(zip)["2129"]); var strings=Strings(zip); var total=16+count;
        Assert.Equal("2129",Text(Cell(sheet,"N2"),strings)); Assert.Equal("Snapshot buyer",Text(Cell(sheet,"C9"),strings));
        Assert.Equal("Snapshot seller",Text(Cell(sheet,"C5"),strings)); Assert.Equal("Buyer address",Text(Cell(sheet,"C11"),strings));
        Assert.Equal("001",Text(Cell(sheet,"B16"),strings)); Assert.Equal("2.5",Text(Cell(sheet,"F16"),strings));
        Assert.Equal(issued.Totals.Final.ToString(CultureInfo.InvariantCulture),Cell(sheet,$"N{total}").Element(S+"v")!.Value);
        Assert.Equal($"SUM(N16:N{total-1})",Cell(sheet,$"N{total}").Element(S+"f")!.Value);
        Assert.Equal(PersianNumberWords.ToRials(issued.Totals.Final),Text(Cell(sheet,$"C{total}"),strings));
        Assert.Contains("Notes",Text(Cell(sheet,$"J{total+1}"),strings)); Assert.Contains("Snapshot bank",Text(Cell(sheet,$"A{total+3}"),strings));
        Assert.Contains(sheet.Descendants(S+"mergeCell"),x=>(string?)x.Attribute("ref")==$"C{total-1}:E{total-1}");
        Assert.DoesNotContain(sheet.Descendants(S+"f"),f=>(string?)f.Attribute("t")=="shared");
        var drawing=Load(zip,RelTarget(zip,Sheets(zip)["2129"],"rId1"));
        Assert.All(drawing.Descendants().Where(x=>x.Name.LocalName=="row"),x=>Assert.Equal(total,int.Parse(x.Value,CultureInfo.InvariantCulture)));
        var styles=Load(zip,"xl/styles.xml"); var xf=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)Cell(sheet,"F16").Attribute("s")!);
        Assert.Contains(styles.Descendants(S+"numFmt"),x=>x.Attribute("numFmtId")!.Value==xf.Attribute("numFmtId")!.Value && (string?)x.Attribute("formatCode")=="#,##0.######");
    }
    [Fact]
    public void SummaryRowExpandsExistingTableAndLinksRoundedNetVatAndFinal()
    {
        var issued=Issued(2,5); var result=Export(issued); using var zip=ZipFile.OpenRead(result.WorkbookPath);
        var summary=Load(zip,Sheets(zip)["فاکتور کل"]); var strings=Strings(zip);
        Assert.Equal("2129",Text(Cell(summary,"C5"),strings)); Assert.Equal("Contract",Text(Cell(summary,"F5"),strings));
        Assert.Equal("Description",Text(Cell(summary,"G5"),strings));
        var style=Load(zip,"xl/styles.xml").Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)Cell(summary,"G5").Attribute("s")!);
        Assert.Equal("1",(string?)style.Element(S+"alignment")!.Attribute("wrapText")); Assert.Equal("0.1",Text(Cell(summary,"L5"),strings));
        Assert.Equal("'2129'!L18",Cell(summary,"I5").Element(S+"f")!.Value); Assert.Equal("'2129'!M18",Cell(summary,"J5").Element(S+"f")!.Value);
        Assert.Equal(issued.Totals.Tax.ToString(CultureInfo.InvariantCulture),Cell(summary,"J5").Element(S+"v")!.Value);
        Assert.StartsWith("SUBTOTAL(109,Table1",Cell(summary,"I6").Element(S+"f")!.Value);
        Assert.Equal("A1:L6",(string?)Load(zip,"xl/tables/table1.xml").Root!.Attribute("ref"));
        Assert.Equal("A1:L5",(string?)Load(zip,"xl/tables/table1.xml").Root!.Element(S+"autoFilter")!.Attribute("ref"));
        Assert.Equal("9999",Text(Cell(summary,"C100"),strings)); // Unrelated tail data retained.
    }
    [Fact]
    public void ExportRetainsRecoverableSourceAndUnrelatedPartsAndDoesNotWriteDatabase()
    {
        var issued=Issued(); var before=Hash(Exporter.ReferencePath); var dbHash=Hash(_db.Paths.DatabasePath);
        File.SetAttributes(Exporter.ReferencePath,FileAttributes.ReadOnly); var result=Export(issued);
        Assert.Equal(before,Hash(Exporter.ReferencePath)); Assert.Equal(before,Hash(result.RecoveryCopyPath)); Assert.Equal(before,result.SourceSha256);
        Assert.Equal(dbHash,Hash(_db.Paths.DatabasePath)); Assert.Empty(Directory.GetFiles(Exporter.TestOutputDirectory,"*.tmp"));
        using var source=ZipFile.OpenRead(Exporter.ReferencePath); using var output=ZipFile.OpenRead(result.WorkbookPath);
        var changed=new[]{"xl/workbook.xml","xl/_rels/workbook.xml.rels","[Content_Types].xml","xl/styles.xml","xl/tables/table1.xml","xl/worksheets/sheet4.xml","xl/calcChain.xml","docProps/app.xml"};
        foreach(var entry in source.Entries.Where(x=>!changed.Contains(x.FullName)))
        {using var a=entry.Open(); using var b=output.GetEntry(entry.FullName)!.Open(); Assert.Equal(SHA256.HashData(a),SHA256.HashData(b));}
        Assert.Null(output.GetEntry("xl/calcChain.xml"));
    }
    [Theory]
    [InlineData("../Reference/فاکتور ها.xlsx")][InlineData("D:\\production.xlsx")][InlineData("wrong.xls")]
    public void UnsafeOutputPathsAreRejected(string name)
    {
        var issued=Issued(); var before=Hash(Exporter.ReferencePath); Assert.Throws<DataValidationException>(()=>Export(issued,name)); Assert.Equal(before,Hash(Exporter.ReferencePath));
    }
    [Theory]
    [InlineData(true)][InlineData(false)]
    public void ExportRejectsExcelOnlyDuplicatesFromEitherSource(bool sheetName)
    {
        var issued=Issued();
        if(sheetName) Mutate("xl/workbook.xml",doc=>doc.Descendants(S+"sheet").First().SetAttributeValue("name","2129"));
        else Mutate("xl/worksheets/sheet4.xml",doc=>Value(doc,"C4","۰۰۲۱۲۹"));
        Assert.Throws<DataValidationException>(()=>Export(issued));
        Assert.False(File.Exists(Path.Combine(Exporter.TestOutputDirectory,"output.xlsx")));
    }
    [Fact]
    public void ExportRejectsOtherDatabaseRecordsWithSameNumber()
    {
        var issued=Issued(); var other=new InvoiceListEntry(999,InvoiceStatus.Cancelled,"۲۱۲۹",issued.Date,"Other",0);
        Assert.Throws<DataValidationException>(()=>Exporter.Export(issued,[..Invoices.List(),other],"output.xlsx"));
    }
    [Fact]
    public void UserTextIsLiteralAndSellerSnapshotIsIndependentOfCurrentSettings()
    {
        var issued=Issued(); _db.Store.SaveCompanySettings(_db.Store.GetCompanySettings() with {CompanyName="Changed seller",BankName="Changed bank"});
        var result=Export(issued with {Customer=issued.Customer with {Name="=2+3"}}); using var zip=ZipFile.OpenRead(result.WorkbookPath);
        var sheet=Load(zip,Sheets(zip)["2129"]); Assert.Equal("inlineStr",(string?)Cell(sheet,"C9").Attribute("t")); Assert.Null(Cell(sheet,"C9").Element(S+"f"));
        Assert.Equal("=2+3",Text(Cell(sheet,"C9"),Strings(zip))); Assert.Equal("Snapshot seller",Text(Cell(sheet,"C5"),Strings(zip)));
    }
    [Fact]
    public void ExistingOutputIsNeverOverwritten()
    {
        var issued=Issued(); var result=Export(issued); var hash=Hash(result.WorkbookPath);
        Assert.Throws<DataValidationException>(()=>Export(issued)); Assert.Equal(hash,Hash(result.WorkbookPath));
    }
    [Fact]
    public void OccupiedSummaryDestinationFailsSafely()
    {
        var issued=Issued(); Mutate("xl/worksheets/sheet4.xml",doc=>Value(doc,"A6","Keep this")); var hash=Hash(Exporter.ReferencePath);
        Assert.Throws<DataValidationException>(()=>Export(issued)); Assert.Equal(hash,Hash(Exporter.ReferencePath));
        Assert.False(File.Exists(Path.Combine(Exporter.TestOutputDirectory,"output.xlsx"))); Assert.Empty(Directory.GetFiles(Exporter.TestOutputDirectory,"*.tmp"));
        Assert.Single(Directory.GetFiles(Exporter.TestOutputDirectory,"*.source-*.xlsx"));
    }
    [Fact]
    public void LatePackageValidationFailureDoesNotPublishPartialWorkbook()
    {
        var issued=Issued(); Mutate("xl/worksheets/_rels/sheet1.xml.rels",doc=>doc.Root!.Elements().First().SetAttributeValue("Target","../drawings/missing.xml"));
        Assert.Throws<DataValidationException>(()=>Export(issued)); Assert.False(File.Exists(Path.Combine(Exporter.TestOutputDirectory,"output.xlsx")));
        Assert.Empty(Directory.GetFiles(Exporter.TestOutputDirectory,"*.tmp")); Assert.Equal(InvoiceStatus.Issued,Invoices.Get(issued.Id).Status);
    }
    [Fact]
    public void LockedSourceAndMalformedWorkbookFailWithClearErrors()
    {
        var issued=Issued(); using(var locked=new FileStream(Exporter.ReferencePath,FileMode.Open,FileAccess.Read,FileShare.None)) Assert.Throws<DataValidationException>(()=>Export(issued));
        File.WriteAllText(Exporter.ReferencePath,"not a workbook");
        Assert.Throws<DataValidationException>(()=>new ExcelInvoiceNumberReader().ReadUsedNumbers(Exporter.ReferencePath));
        Assert.Throws<DataValidationException>(()=>Export(issued));
    }
    [Fact]
    public void DraftCancelledAndUnsupportedPrecisionAreRejected()
    {
        var issued=Issued(); Assert.Throws<DataValidationException>(()=>Export(issued with {Status=InvoiceStatus.Draft}));
        Assert.Throws<DataValidationException>(()=>Export(issued with {Status=InvoiceStatus.Cancelled}));
        Assert.Throws<DataValidationException>(()=>Export(issued with {Items=[issued.Items[0] with {UnitPriceRials=long.MaxValue}]}));
        Assert.False(Directory.Exists(Exporter.TestOutputDirectory));
    }
    [Fact]
    public void LegacyNullSellerFieldsAndAccountNumberAreHandledWithoutTemplateDataLeakage()
    {
        var issued=Issued() with {CompanySnapshotJson="""{"CompanyName":"Legacy seller","EconomicNumber":null,"NationalIdentifier":null,"Province":null,"Phone":null,"BankName":null,"BankInformation":null,"IBAN":null,"CardNumber":null,"BankAccountNumber":"Legacy account"}"""};
        var result=Export(issued); using var zip=ZipFile.OpenRead(result.WorkbookPath); var sheet=Load(zip,Sheets(zip)["2129"]); var strings=Strings(zip);
        Assert.Equal("",Text(Cell(sheet,"J5"),strings)); Assert.Equal("",Text(Cell(sheet,"L7"),strings));
        Assert.Contains("Legacy account",Text(Cell(sheet,"A21"),strings));
    }
    [Fact]
    public void MultilineNotesReceiveEnoughHeightAndAreNotTruncated()
    {
        var issued=Issued() with {Notes="a\nb\nc\nd\ne\nf"}; var result=Export(issued);
        using var zip=ZipFile.OpenRead(result.WorkbookPath); var sheet=Load(zip,Sheets(zip)["2129"]);
        Assert.Contains(issued.Notes,Text(Cell(sheet,"J19"),Strings(zip)));
        Assert.True((decimal)Row(sheet,19).Attribute("ht")!>=6*18);
    }
    [Fact]
    public void GrossTotalsBeyondExcelPrecisionAreRejectedEvenWhenNetIsSmall()
    {
        var issued=Issued(); var line=issued.Items[0] with {QuantityMicros=1000000,UnitPriceRials=600000000000000,DiscountRials=599000000000000};
        line.StoredAmounts=InvoiceCalculator.Calculate(line,1000);
        var items=new[]{line,line with {}}; var totals=InvoiceCalculator.Sum(items.Select(x=>x.StoredAmounts!));
        Assert.Throws<DataValidationException>(()=>Export(issued with {Items=items,Totals=totals}));
        Assert.False(Directory.Exists(Exporter.TestOutputDirectory));
    }
    [Theory]
    [InlineData(40)][InlineData(200)]
    public void OversizedOnePageInvoiceIsRejectedWithoutShrinkingOrChangingSource(int count)
    {
        var issued=Issued(count); var before=Hash(Exporter.ReferencePath);
        var error=Assert.Throws<DataValidationException>(()=>Export(issued)); Assert.Contains("خوانایی",error.Message);
        Assert.Equal(before,Hash(Exporter.ReferencePath)); Assert.False(File.Exists(Path.Combine(Exporter.TestOutputDirectory,"output.xlsx")));
        Assert.Empty(Directory.GetFiles(Exporter.TestOutputDirectory,"*.tmp")); Assert.Equal(InvoiceStatus.Issued,Invoices.Get(issued.Id).Status);
    }
    [Theory]
    [InlineData(1)][InlineData(2)][InlineData(5)][InlineData(7)]
    public void OneLandscapePageHasDynamicPrintAreaAndNoCompetingScale(int count)
    {
        var issued=Issued(count); var result=Export(issued); using var zip=ZipFile.OpenRead(result.WorkbookPath);
        var sheet=Load(zip,Sheets(zip)["2129"]); var setup=sheet.Root!.Element(S+"pageSetup")!;
        Assert.Equal("landscape",(string?)setup.Attribute("orientation")); Assert.Equal("9",(string?)setup.Attribute("paperSize"));
        Assert.Equal("1",(string?)setup.Attribute("usePrinterDefaults"));
        Assert.Equal("600",(string?)setup.Attribute("horizontalDpi")); Assert.Equal("600",(string?)setup.Attribute("verticalDpi"));
        Assert.Equal("1",(string?)setup.Attribute("fitToWidth")); Assert.Equal("1",(string?)setup.Attribute("fitToHeight")); Assert.Null(setup.Attribute("scale"));
        Assert.Equal("1",(string?)sheet.Root.Element(S+"sheetPr")!.Element(S+"pageSetUpPr")!.Attribute("fitToPage"));
        Assert.Empty(sheet.Descendants(S+"rowBreaks")); Assert.Empty(sheet.Descendants(S+"colBreaks"));
        var area=Assert.Single(Load(zip,"xl/workbook.xml").Descendants(S+"definedName"),n=>(string?)n.Attribute("name")=="_xlnm.Print_Area");
        Assert.Equal("4",(string?)area.Attribute("localSheetId")); Assert.Equal($"'2129'!$A$1:$N${19+count}",area.Value);
        Assert.Equal(issued.Totals.Final.ToString(CultureInfo.InvariantCulture),Cell(sheet,$"N{16+count}").Element(S+"v")!.Value);
    }
    [Fact]
    public void DiscountColumnFitsWholeNumbersAndCodesWrapWithoutShrinking()
    {
        var issued=Issued(1); var code="PROD-ABCDEFGHIJKLMNO-001";
        var line=issued.Items[0] with {ProductCode=code,UnitPriceRials=10000000000,DiscountRials=9876543210};
        line.StoredAmounts=InvoiceCalculator.Calculate(line,1000); issued=issued with {Items=[line],Totals=InvoiceCalculator.Sum([line.StoredAmounts])};
        var result=Export(issued); using var zip=ZipFile.OpenRead(result.WorkbookPath); var sheet=Load(zip,Sheets(zip)["2129"]); var styles=Load(zip,"xl/styles.xml");
        var width=(decimal)sheet.Root!.Element(S+"cols")!.Elements().Single(c=>(string?)c.Attribute("min")=="11").Attribute("width")!;
        Assert.True(width>=19); Assert.Equal("9876543210",Cell(sheet,"K16").Element(S+"v")!.Value);
        Assert.Equal(code,Text(Cell(sheet,"B16"),Strings(zip))); Assert.True((decimal)Row(sheet,16).Attribute("ht")!>=54);
        var xf=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)Cell(sheet,"B16").Attribute("s")!);
        Assert.Equal("1",(string?)xf.Element(S+"alignment")!.Attribute("wrapText")); Assert.Equal("0",(string?)xf.Element(S+"alignment")!.Attribute("shrinkToFit"));
    }
    [Fact]
    public void ActualReferenceReopensAndRetainsMillionRowTail()
    {
        var originalHash=Hash(FindReference()); File.Copy(FindReference(),Exporter.ReferencePath,overwrite:true);
        var issued=Issued(7); var result=Export(issued); using var zip=ZipFile.OpenRead(result.WorkbookPath);
        Assert.True(zip.GetEntry("xl/worksheets/sheet4.xml")!.Length>200_000_000);
        Assert.Equal(originalHash,Hash(FindReference())); Assert.Equal(originalHash,Hash(result.RecoveryCopyPath));
        ExcelPrototypeExporter.ValidatePackage(result.WorkbookPath,issued);
    }
    public void Dispose()
    {
        _db.Dispose(); var expected=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"TandisInvoice.ExcelTests"))+Path.DirectorySeparatorChar;
        if(!Path.GetFullPath(_root).StartsWith(expected,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe test cleanup.");
        File.SetAttributes(Exporter.ReferencePath,FileAttributes.Normal); Directory.Delete(_root,recursive:true);
    }
}
