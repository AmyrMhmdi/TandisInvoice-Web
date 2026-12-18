using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using TandisInvoice.App.Controls;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class TaxSystemExportTests
{
    private static readonly XNamespace S=ExcelXml.S;
    private static InvoiceDocument Invoice(long id=1,string number="0002145",long discount=0)
    {
        var line=new InvoiceLine {ProductName="=HYPERLINK(\"untrusted\")",ProductCode="DO-NOT-EXPORT",Unit="متر مربع",QuantityMicros=105500000,UnitPriceRials=1850000,DiscountRials=discount};
        line.StoredAmounts=InvoiceCalculator.Calculate(line,1000);
        return new() {Id=id,InvoiceNumber=number,Revision=3,Status=InvoiceStatus.Issued,TaxBasisPoints=1000,Items=[line],Totals=InvoiceCalculator.Sum([line.StoredAmounts])};
    }
    private static XDocument Sheet(string path) {using var zip=ZipFile.OpenRead(path);return ExcelXml.Load(zip,"xl/worksheets/sheet1.xml");}
    private static XElement Cell(XDocument sheet,string address)=>sheet.Descendants(S+"c").Single(c=>(string?)c.Attribute("r")==address);
    private static string Text(XDocument sheet,string address)=>ExcelXml.Text(Cell(sheet,address),[]);
    private sealed class Output : IDisposable
    {
        public string Root {get;}=Path.Combine(Path.GetTempPath(),"TandisTaxExport",Guid.NewGuid().ToString("N"));
        public string PathName=>Path.Combine(Root,"export.xlsx");
        public Output()=>Directory.CreateDirectory(Root);
        public void Dispose()=>Directory.Delete(Root,true);
    }

    [Fact]
    public void ExportButtonsKeepTheirActionsAndEqualDimensions()=>WpfTest.Run(()=>
    {
        var view=new TaxSystemView(new TaxSystemViewModel(new MemorySource([]),new CaptureExport(),new MemoryDefaults()));
        var general=(Button)view.FindName("GeneralExportButton");var details=(Button)view.FindName("DetailsExportButton");
        Assert.Equal("جزئیات مودیان",general.Content);Assert.Equal("اطلاعات کل مودیان",details.Content);
        Assert.Equal(general.Width,details.Width);Assert.Equal(general.Height,details.Height);Assert.True(general.Width>0);Assert.Same(general.Parent,details.Parent);
        // Inspect wiring without opening native Save dialogs.
        var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null && !File.Exists(Path.Combine(root.FullName,"AGENTS.md")))root=root.Parent;
        var xaml=XDocument.Load(Path.Combine(root!.FullName,"src/TandisInvoice.App/Views/TaxSystemView.xaml"));
        var buttons=xaml.Descendants().Where(e=>e.Name.LocalName=="Button").ToArray();
        Assert.Equal("Export_Click",(string?)buttons.Single(e=>(string?)e.Attribute("Content")=="جزئیات مودیان").Attribute("Click"));
        Assert.Equal("ExportDetails_Click",(string?)buttons.Single(e=>(string?)e.Attribute("Content")=="اطلاعات کل مودیان").Attribute("Click"));
        var code=File.ReadAllText(Path.Combine(root.FullName,"src/TandisInvoice.App/Views/TaxSystemView.xaml.cs"));
        Assert.Contains("FileName=$\"اطلاعات کل مودیان-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx\"",code.Split("private async void Export_Click")[0]);
        Assert.Contains("FileName=$\"جزئیات مودیان-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx\"",code.Split("private async void Export_Click")[1]);
        return Task.CompletedTask;
    });

    [Fact]
    public void DetailsExportUsesOnlyExplicitSelectionWithoutRequiringItemIdentifiers()=>WpfTest.Run(async()=>
    {
        var exporter=new CaptureDetails();var model=new TaxSystemViewModel(new MemorySource([Invoice(),Invoice(2,"2146")]),new CaptureExport(),new MemoryDefaults(),exporter,()=>"00123456789");
        await model.InitializeAsync();model.Invoices.Cast<TaxInvoiceChoice>().Last().Selected=true;model.Items[0].Identifier="";
        await model.ExportDetailsAsync("not-written.xlsx");Assert.False(model.IsError,model.Message);Assert.Equal(2,Assert.Single(exporter.Documents).Id);Assert.Equal("00123456789",exporter.Seller);
    });
    private sealed class CaptureDetails : ITaxInvoiceDetailsExport
    {
        public IReadOnlyList<InvoiceDocument> Documents=[];public string Seller="";
        public void Save(string path,IReadOnlyList<InvoiceDocument> invoices,string sellerNationalIdentifier) {Documents=invoices;Seller=sellerNationalIdentifier;}
    }

    [Fact]
    public void InvoiceDetailsHasSixteenColumnsBlanksSnapshotsAndInvoiceTotals()
    {
        var a=Invoice(discount:123);a.Customer.Name="=SUM(A1:A2)";a.Customer.PersonType="Natural";a.Customer.PostalCode="0012345678";a.Customer.NationalIdentifier="0012345678";
        var b=Invoice(2,"0002146");b.Customer.PersonType="Legal";
        var before=JsonSerializer.Serialize(new[]{a,b});using var output=new Output();new TaxInvoiceDetailsExcelExport().Save(output.PathName,[a,b],"00123456789");
        using var zip=ZipFile.OpenRead(output.PathName);Assert.Single(ExcelXml.Sheets(zip));var sheet=Sheet(output.PathName);
        Assert.Equal("0",(string?)sheet.Descendants(S+"sheetView").Single().Attribute("rightToLeft"));
        Assert.Equal("inlineStr",(string?)Cell(sheet,"D5").Attribute("t"));Assert.Null(Cell(sheet,"D5").Element(S+"f"));
        Assert.All(sheet.Descendants(S+"row"),row=>Assert.Equal(Enumerable.Range(0,16).Select(i=>$"{(char)('A'+i)}{(string?)row.Attribute("r")}"),row.Elements(S+"c").Select(c=>(string?)c.Attribute("r"))));
        Assert.Equal(6,sheet.Descendants(S+"row").Count());Assert.All(sheet.Descendants(S+"row"),row=>Assert.Equal(16,row.Elements(S+"c").Count()));
        Assert.Equal(new[]{"کد پستی خریدار","مبلغ پرداختی نقدی","مبلغ نسیه","روش تسویه","مجموع صورتحساب","مجموع مالیات بر ارزش افزوده","مجموع مبلغ پس از کسر تخفیف","مجموع تخفیفات","مجموع مبلغ قبل از کسر تخفیف","نام خریدار","کد اقتصادی خریدار","شناسه ملی خریدار","شماره اقتصادی فروشنده","نوع خریدار","تاریخ صورتحساب","شماره صورتحساب"}.Reverse(),sheet.Descendants(S+"row").First().Elements(S+"c").Select(c=>ExcelXml.Text(c,[])));
        foreach(var row in new[]{5,6})foreach(var col in "JKLMNO")Assert.Empty(Cell(sheet,$"{col}{row}").Elements());
        Assert.Equal("0012345678",Text(sheet,"P5"));Assert.Equal("0012345678",Text(sheet,"F5"));Assert.Equal(Text(sheet,"F5"),Text(sheet,"E5"));Assert.Empty(Cell(sheet,"F6").Elements());Assert.Empty(Cell(sheet,"E6").Elements());Assert.Equal("00123456789",Text(sheet,"D5"));
        Assert.Equal("1",Text(sheet,"C5"));Assert.Equal("2",Text(sheet,"C6"));Assert.Equal("123",Text(sheet,"I5"));Assert.Equal(a.Totals.Gross.ToString(CultureInfo.InvariantCulture),Text(sheet,"H5"));Assert.Equal(InvoiceDates.ToPersian(a.Date),Text(sheet,"B5"));Assert.Equal(a.InvoiceNumber,Text(sheet,"A5"));
        Assert.Equal(new[]{"bpc","cap","insp","setm","tbill","tvam","tadis","tdis","tprdis","","tinb","bid","tins","tob","indatim","inno"}.Reverse(),sheet.Descendants(S+"row").Skip(1).First().Elements(S+"c").Select(c=>ExcelXml.Text(c,[])));
        Assert.Equal(new[]{"","اجباری","","اجباری","اجباری","اجباری","اجباری","اجباری","اجباری","اختیاری","اجباری","اختیاری","اجباری","اجباری","اجباری","اجباری"}.Reverse(),sheet.Descendants(S+"row").Skip(2).First().Elements(S+"c").Select(c=>ExcelXml.Text(c,[])));
        Assert.Equal(new[]{
            "",
            "باید از جمع صورتحساب ارزش افزوده دربیاید.\nمبلغ پرداختی نقدی از فرمول زیر محاسبه می‌شود.\nجمع فاکتور - ارزش افزوده\nC - Xs - W - Cr\nCr: مبلغ نسیه\nW: مجموع مالیات بر ارزش افزوده\nXs: مجموع صورتحساب",
            "باید از جمع صورتحساب ارزش افزوده دربیاید.\nمبلغ نسیه از فرمول زیر محاسبه می‌شود.\nC - Xs - W - C\nCr: مبلغ نقدی\nW: مجموع مالیات بر ارزش افزوده\nXs: مجموع صورتحساب",
            "اگر صورتحساب مربوط به مصرف‌کننده نهایی باشد،\nروش تسویه فقط باید از نوع نقدی باشد.\nنقدی = 1\nنسیه = 2\nنقدی و نسیه = 3",
            "مجموع جمع ارزش کالا + ارزش افزوده در کل فاکتور",
            "در صورتی که خرید نقدی باشد برابر با ارزش خرید تمام کالاها × نرخ مالیات",
            "","باید برابر جمع هر یک از تخفیفات هر سطر فاکتور باشد.","مجموع مبلغ قبل از تخفیف صورتحساب.","",
            "در صورتی که خریدار فعال اقتصادی باشد و صورتحساب\nاز نوع اول باشد، تطابق اطلاعات مربوط به خریدار الزامی است.",
            "در صورتی که خریدار فعال اقتصادی باشد و صورتحساب\nاز نوع اول باشد، تطابق اطلاعات مربوط به خریدار الزامی است.",
            "شماره اقتصادی فروشنده اجباری است.",
            "نوع شخص باید مطابق اطلاعات ثبت‌نام الکترونیک باشد:\n1 - حقیقی\n2 - حقوقی\n3 - مشارکت مدنی\n4 - اتباع غیر ایرانی\n5 - مصرف‌کننده نهایی\nمقدار هر نوع با شماره مربوط به آن مشخص می‌شود.",
            "تاریخ فاکتور","شماره فاکتور"
        }.Reverse(),sheet.Descendants(S+"row").Skip(3).First().Elements(S+"c").Select(c=>ExcelXml.Text(c,[])));
        Assert.Equal("inno",Text(sheet,"A2"));Assert.Equal("bpc",Text(sheet,"P2"));Assert.Equal("tins",Text(sheet,"D2"));
        var nameWidth=sheet.Descendants(S+"col").Single(c=>(string?)c.Attribute("min")=="7");Assert.Equal("36",(string?)nameWidth.Attribute("width"));
        var styles=ExcelXml.Load(zip,"xl/styles.xml");
        Assert.Equal("240",(string?)sheet.Descendants(S+"row").Skip(3).First().Attribute("ht"));
        foreach(var cell in sheet.Descendants(S+"row").Take(4).SelectMany(r=>r.Elements(S+"c")))
        {
            var xf=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)cell.Attribute("s")!);var alignment=xf.Element(S+"alignment")!;
            Assert.Equal("center",(string?)alignment.Attribute("horizontal"));Assert.Equal("center",(string?)alignment.Attribute("vertical"));Assert.Equal("1",(string?)alignment.Attribute("wrapText"));Assert.Equal("1",(string?)xf.Attribute("borderId"));
            Assert.Equal((int.Parse(new string(((string)cell.Attribute("r")!).Where(char.IsDigit).ToArray()))<=2)?"2":"0",(string?)xf.Attribute("fillId"));
        }
        foreach(var font in styles.Descendants(S+"font")) {Assert.Equal("B Nazanin",(string?)font.Element(S+"name")!.Attribute("val"));Assert.Equal("11",(string?)font.Element(S+"sz")!.Attribute("val"));Assert.NotNull(font.Element(S+"b"));}
        foreach(var address in new[]{"I5","H5","C5"}) {Assert.Null(Cell(sheet,address).Attribute("t"));var xf=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)Cell(sheet,address).Attribute("s")!);Assert.Equal("1",(string?)xf.Attribute("numFmtId"));}
        Assert.Equal("inlineStr",(string?)Cell(sheet,"A5").Attribute("t"));Assert.Equal(a.Customer.Name,Text(sheet,"G5"));Assert.Empty(sheet.Descendants(S+"f"));Assert.Equal(before,JsonSerializer.Serialize(new[]{a,b}));
    }

    [Fact]
    public void TwelveOrderedColumnsOneRowPerItemAndExactNumericValuesAreFormulaSafe()
    {
        var a=Invoice();var b=Invoice(2,"0002146",1000);var before=JsonSerializer.Serialize(new[]{a,b});
        b.Items=[b.Items[0],b.Items[0] with {ProductName="@SUM(A1:A2)",QuantityMicros=1,UnitPriceRials=500000,DiscountRials=0,StoredAmounts=new(1,0,1,0,1)}];
        b.Totals=InvoiceCalculator.Sum(b.Items.Select(i=>i.StoredAmounts!));before=JsonSerializer.Serialize(new[]{a,b});
        var rows=TaxSystemExport.Build([a,b]).Select((r,i)=>r with {ItemIdentifier=i==0 ? "0000000000123" : "2720000057757"}).ToArray();
        using var output=new Output();new TaxSystemExcelExport().Save(output.PathName,rows);
        using(var zip=ZipFile.OpenRead(output.PathName))
        {
            Assert.Single(ExcelXml.Sheets(zip));Assert.Contains("سامانه",ExcelXml.Sheets(zip).Keys);
            Assert.All(zip.Entries,e=>{using var stream=e.Open();using var reader=ExcelXml.Reader(stream);while(reader.Read()) { }});
        }
        var sheet=Sheet(output.PathName);var sheetRows=sheet.Descendants(S+"row").ToArray();Assert.Equal(7,sheetRows.Length);
        Assert.All(sheetRows,r=>Assert.Equal(12,r.Elements(S+"c").Count()));
        Assert.Equal(new[]{"شماره صورتحساب","شرح کالا/خدمت","شناسه کالا / خدمت","مقدار / تعداد","واحد اندازه گیری و سنجش","مبلغ واحد (فی)","مبلغ قبل از تخفیف","مبلغ تخفیف","مبلغ بعد از تخفیف","درصد مالیات بر ارزش افزوده","مبلغ مالیات بر ارزش افزوده","مبلغ کل کالا/خدمت"},sheetRows[0].Elements(S+"c").Select(c=>ExcelXml.Text(c,[])));
        Assert.Equal(new[]{"","sstt","sstid","am","mu","fee","prdis","dis","adis","vra","vam","tsstam"},sheetRows[1].Elements(S+"c").Select(c=>ExcelXml.Text(c,[])));
        Assert.Equal(new[]{"اجباری","اجباری","اجباری","اجباری","اختیاری","اجباری","اجباری","اجباری","اجباری","اجباری","اجباری","اختیاری"},sheetRows[2].Elements(S+"c").Select(c=>ExcelXml.Text(c,[])));
        Assert.Equal("شماره فاکتور",Text(sheet,"A4"));Assert.Contains("۱۳ رقمی",Text(sheet,"C4"));Assert.Equal("مبلغ واحد * تعداد",Text(sheet,"G4"));
        Assert.Equal("Ks=Is*J\nJ : نرخ مالیات بر ارزش افزوده\nIs : مبلغ بعد از تخفیف",Text(sheet,"K4"));
        Assert.Equal("برابر با جمع ستون مبلغ بعد از تخفیف+ستون ارزش افزوده",Text(sheet,"L4"));
        Assert.Equal("0",(string?)sheet.Descendants(S+"sheetView").Single().Attribute("rightToLeft"));
        Assert.Empty(sheet.Descendants(S+"autoFilter"));Assert.Empty(sheet.Descendants(S+"pane"));
        Assert.Equal("0002145",Text(sheet,"A5"));Assert.Equal("0002146",Text(sheet,"A6"));Assert.Equal("0002146",Text(sheet,"A7"));
        Assert.Equal("0000000000123",Text(sheet,"C5"));Assert.Equal("inlineStr",(string?)Cell(sheet,"C5").Attribute("t"));
        Assert.Equal(a.Items[0].ProductName,Text(sheet,"B5"));Assert.Equal("inlineStr",(string?)Cell(sheet,"B5").Attribute("t"));
        Assert.Equal(12,sheet.Descendants(S+"f").Count());Assert.Null(Cell(sheet,"B5").Element(S+"f"));Assert.Null(Cell(sheet,"C5").Element(S+"f"));
        Assert.Equal("105.5",Text(sheet,"D5"));Assert.Equal("0.000001",Text(sheet,"D7"));
        Assert.Equal("متر مربع",Text(sheet,"E5"));Assert.Equal("1850000",Text(sheet,"F5"));Assert.Equal("195175000",Text(sheet,"G5"));Assert.Equal("0",Text(sheet,"H5"));
        Assert.Equal("195175000",Text(sheet,"I5"));Assert.Equal("10",Text(sheet,"J5"));Assert.Equal("19517500",Text(sheet,"K5"));Assert.Equal("214692500",Text(sheet,"L5"));
        Assert.Equal("1000",Text(sheet,"H6"));Assert.Equal("195174000",Text(sheet,"I6"));Assert.Equal("19517400",Text(sheet,"K6"));
        foreach(var column in "DFGHIJKL")Assert.Null(Cell(sheet,$"{column}5").Attribute("t"));
        Assert.DoesNotContain("DO-NOT-EXPORT",sheet.ToString());Assert.Equal(before,JsonSerializer.Serialize(new[]{a,b}));
    }

    [Theory]
    [InlineData("cancelled")][InlineData("draft")][InlineData("row-mismatch")][InlineData("missing-row")][InlineData("total-mismatch")][InlineData("duplicate-number")][InlineData("duplicate-id")][InlineData("replacement")][InlineData("empty")]
    public void InvalidOrInconsistentInvoicesAreRejectedWithoutChangingSnapshots(string kind)
    {
        var invoice=Invoice();IReadOnlyList<InvoiceDocument> documents=[invoice];
        if(kind=="cancelled")invoice.Status=InvoiceStatus.Cancelled;
        if(kind=="draft")invoice.Status=InvoiceStatus.Draft;
        if(kind=="row-mismatch")invoice.Items[0].StoredAmounts=invoice.Items[0].StoredAmounts! with {Tax=1};
        if(kind=="missing-row")invoice.Items[0].StoredAmounts=null;
        if(kind=="total-mismatch")invoice.Totals=invoice.Totals with {Final=1};
        if(kind=="duplicate-number")documents=[invoice,Invoice(2)];
        if(kind=="duplicate-id")documents=[invoice,Invoice(1,"2146")];
        if(kind=="replacement")invoice.Replacements=[new(2,"2146",InvoiceStatus.Issued)];
        if(kind=="empty")documents=[];
        var before=JsonSerializer.Serialize(documents);Assert.Throws<DataValidationException>(()=>TaxSystemExport.Build(documents));Assert.Equal(before,JsonSerializer.Serialize(documents));
    }

    [Theory]
    [InlineData("0000000000123","0000000000123")][InlineData("۲۷۲۰۰۰۰۰۵۷۷۵۷","2720000057757")]
    public void IdentifierPreservesThirteenDigitsAndLeadingZeros(string input,string expected)=>Assert.Equal(expected,TaxSystemExport.Identifier(input));
    [Theory]
    [InlineData("")][InlineData("272000005775")][InlineData("27200000577570")][InlineData("=2720000057757")][InlineData("272000005775x")]
    public void InvalidIdentifierIsRejected(string input)=>Assert.Throws<DataValidationException>(()=>TaxSystemExport.Identifier(input));

    [Fact]
    public void ReaderExportsLatestCorrectedSnapshotsExcludesCancelledAndRejectsStaleSelections()
    {
        using var f=new RevisionFixture("Reported");var source=new SqliteTaxExportSource(f.Factory);var original=source.ReadIssued().Single();
        var revised=f.Corrections.Correct(f.Change() with {Items=[f.Original.Items[0] with {QuantityMicros=105500000,UnitPriceRials=1850000,StoredAmounts=null},f.Original.Items[0] with {ProductName="ردیف دوم",StoredAmounts=null}]},"آزمون خروجی سامانه",true);
        var cancelled=f.Invoices.Issue(f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=101},"101");
        f.Invoices.Cancel(cancelled.Id,cancelled.Revision,"آزمون خروجی");
        var masters=new SqliteMasterDataStore(f.Factory);var product=masters.SearchProducts().Single();masters.SaveProduct(product with {Name="نام جدید در فهرست",Unit="متر",DefaultUnitPriceMinor=999});
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);var audit=f.Sql("SELECT count(*) FROM AuditLogs");
        var documents=source.ReadIssued();Assert.Single(documents);Assert.Equal(revised.Revision,documents[0].Revision);Assert.Equal(2,documents[0].Items.Count);
        Assert.Throws<DataValidationException>(()=>source.ReadSelected(new Dictionary<long,long>{{original.Id,original.Revision}}));
        Assert.Throws<DataValidationException>(()=>source.ReadSelected(new Dictionary<long,long>{{cancelled.Id,cancelled.Revision}}));
        var rows=TaxSystemExport.Build(source.ReadSelected(new Dictionary<long,long>{{revised.Id,revised.Revision}}));
        Assert.Equal(2,rows.Count);Assert.Equal(revised.Items[0].ProductName,rows[0].Description);Assert.Equal(revised.Items[0].Unit,rows[0].Unit);
        using var output=new Output();new TaxSystemExcelExport().Save(output.PathName,rows.Select(r=>r with {ItemIdentifier="2720000057757"}).ToArray());
        Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Equal(audit,f.Sql("SELECT count(*) FROM AuditLogs"));Assert.Single(f.Corrections.History(revised.Id));
    }

    [Fact]
    public void HistoricalImportsAreNeverInventedAsIssuedItemRows()
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);Assert.Empty(new SqliteTaxExportSource(f.Factory).ReadIssued());Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    }

    [Theory]
    [InlineData("existing")][InlineData("precision")][InlineData("quantity-precision")][InlineData("invalid-id")][InlineData("invalid-text")][InlineData("reference")]
    public void FailedWritesNeverOverwriteOrLeavePartialFiles(string kind)
    {
        using var output=new Output();var path=output.PathName;var row=TaxSystemExport.Build([Invoice()]).Single() with {ItemIdentifier="2720000057757"};
        if(kind=="existing")File.WriteAllText(path,"original");
        if(kind=="precision")row=row with {Fee=1000000000000001};
        if(kind=="quantity-precision")row=row with {Quantity=1234567890.123456m};
        if(kind=="invalid-id")row=row with {ItemIdentifier="123"};
        if(kind=="invalid-text")row=row with {Description="bad\u0001text"};
        if(kind=="reference") {Directory.CreateDirectory(Path.Combine(output.Root,"Reference"));path=Path.Combine(output.Root,"Reference","export.xlsx");}
        Assert.Throws<DataValidationException>(()=>new TaxSystemExcelExport().Save(path,[row]));
        if(kind=="existing")Assert.Equal("original",File.ReadAllText(path));else Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(output.Root,".TandisTax-*",SearchOption.AllDirectories));
    }

    [Fact]
    public void DefaultsAreEnvironmentLocalAndValidatedWithoutChangingCompanyData()
    {
        using var output=new Output();var paths=new ApplicationPaths(output.Root);var store=new TaxExportDefaults(paths);
        Assert.Equal("2720000057757",store.Read());Assert.False(File.Exists(Path.Combine(output.Root,"TaxExportDefaults.json")));
        store.Save("۰۰۰۰۰۰۰۰۰۰۱۲۳");Assert.Equal("0000000000123",new TaxExportDefaults(paths).Read());Assert.False(File.Exists(paths.DatabasePath));
        Assert.Throws<DataValidationException>(()=>store.Save("123"));Assert.Equal("0000000000123",store.Read());
    }

    [Theory]
    [InlineData(0,"0")][InlineData(900,"9")][InlineData(950,"9.5")][InlineData(1000,"10")]
    public void WorkbookUsesActualInvoiceVatRateRatherThanTemplateExample(int rate,string expected)
    {
        var invoice=Invoice();invoice.TaxBasisPoints=rate;invoice.Items[0].StoredAmounts=InvoiceCalculator.Calculate(invoice.Items[0],rate);invoice.Totals=InvoiceCalculator.Calculate(invoice);
        using var output=new Output();new TaxSystemExcelExport().Save(output.PathName,TaxSystemExport.Build([invoice]).Select(r=>r with {ItemIdentifier="2720000057757"}).ToArray());
        var sheet=Sheet(output.PathName);Assert.Equal(expected,Text(sheet,"J5"));Assert.Equal(invoice.Totals.Tax.ToString(CultureInfo.InvariantCulture),Text(sheet,"K5"));Assert.Equal(invoice.Totals.Final.ToString(CultureInfo.InvariantCulture),Text(sheet,"L5"));
    }

    [Fact]
    public void ExportRemainsBusyAndPreventsDuplicateRequests()=>WpfTest.Run(async()=>
    {
        var exporter=new BlockingExport();var model=new TaxSystemViewModel(new MemorySource([Invoice()]),exporter,new MemoryDefaults());await model.InitializeAsync();
        model.AllVisibleSelected=true;var save=model.ExportAsync("not-written.xlsx");await exporter.Started.Task;
        try {Assert.True(model.IsBusy);Assert.False(model.CanExport);await model.ExportAsync("not-written.xlsx");}
        finally {exporter.Release.Set();}
        await save;Assert.False(model.IsError,model.Message);Assert.Equal(1,exporter.Calls);
    });

    [Fact]
    public void PageFiltersAndSelectionKeepExplicitItemOverridesAndExportDoesNotSubmit()=>WpfTest.Run(async()=>
    {
        var source=new MemorySource([Invoice(),Invoice(2,"2146")]);var defaults=new MemoryDefaults();var exporter=new CaptureExport();
        var model=new TaxSystemViewModel(source,exporter,defaults);var view=new TaxSystemView(model);await model.InitializeAsync();
        Assert.Equal(AppTypography.Family,view.FontFamily);Assert.Equal(FlowDirection.RightToLeft,view.FlowDirection);
        Assert.Equal(5,((DataGrid)view.FindName("InvoiceGrid")).Columns.Count);
        Assert.Equal(13,((DigitTextBox)view.FindName("DefaultIdentifierInput")).DigitLimit);
        Assert.DoesNotContain(LogicalChildren(view).OfType<TextBlock>(),t=>t.Text.Contains("شناسه پیشنهادی ۲۷۲۰۰۰۰۰۵۷۷۵۷"));
        var saveDefault=Assert.Single(LogicalChildren(view).OfType<Button>(),b=>Equals(b.Content,"ذخیره شناسه پیش‌فرض"));Assert.Same(model.SaveDefaultCommand,saveDefault.Command);
        Assert.False(model.CanExport);var first=model.Invoices.Cast<TaxInvoiceChoice>().First();first.Selected=true;
        Assert.Equal(1,model.SelectedCount);Assert.Single(model.Items);model.Items[0].Identifier="0000000000123";
        model.DefaultIdentifier="1111111111111";Assert.Equal("0000000000123",model.Items[0].Identifier);
        model.Search="2146";Assert.Single(model.Invoices.Cast<TaxInvoiceChoice>());model.AllVisibleSelected=true;
        Assert.Equal(2,model.SelectedCount);Assert.Equal(2,model.Items.Count);Assert.Contains("2 ردیف",model.CountLabel);
        Assert.Equal("1111111111111",model.Items.Single(i=>i.InvoiceId==2).Identifier);
        await model.ExportAsync("not-written.xlsx");Assert.False(model.IsError,model.Message);Assert.Equal(2,exporter.Rows.Count);
        Assert.Equal("0000000000123",exporter.Rows.Single(r=>r.InvoiceId==1).ItemIdentifier);Assert.Contains("به معنی ارسال",model.Message);Assert.Equal(0,defaults.Writes);
        first.Selected=false;first.Selected=true;Assert.Equal("0000000000123",model.Items.Single(i=>i.InvoiceId==1).Identifier);
        model.Items[0].Identifier="123";await model.ExportAsync("not-written.xlsx");Assert.True(model.IsError);Assert.Equal(1,exporter.Calls);
    });
    private static IEnumerable<DependencyObject> LogicalChildren(DependencyObject root)
    {
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var descendant in LogicalChildren(child))yield return descendant;
    }
    private sealed class MemorySource(IReadOnlyList<InvoiceDocument> documents) : ITaxExportSource
    {
        public IReadOnlyList<InvoiceDocument> ReadIssued()=>documents;
        public IReadOnlyList<InvoiceDocument> ReadSelected(IReadOnlyDictionary<long,long> revisions)=>documents.Where(d=>revisions.ContainsKey(d.Id)).ToArray();
    }
    private sealed class MemoryDefaults : ITaxExportDefaults
    {
        public int Writes;public string Read()=>TaxSystemExport.ProvisionalDefaultIdentifier;public void Save(string identifier)=>Writes++;
    }
    private sealed class CaptureExport : ITaxExcelExport
    {
        public int Calls;public IReadOnlyList<TaxExportRow> Rows=[];
        public void Save(string path,IReadOnlyList<TaxExportRow> rows) {Calls++;Rows=rows;}
    }
    private sealed class BlockingExport : ITaxExcelExport
    {
        public int Calls;public TaskCompletionSource Started {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public ManualResetEventSlim Release {get;}=new(false);
        public void Save(string path,IReadOnlyList<TaxExportRow> rows) {Calls++;Started.SetResult();if(!Release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();}
    }
}
