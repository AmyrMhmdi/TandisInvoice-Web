using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using System.Windows.Controls;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class SummaryExcelExportTests
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public void UnifiedMemoryExportMatchesExistingWorkbookPartsForCustomAndAllColumns(bool all)
    {
        var values=new object?[]{"1405","سوم","۰۰۲۱۳۱","خریدار فارسی","ارسال شده","0000123","شرح بلند\nسطر دوم","1405/09/01",999999999999999L,0L,999999999999999L,.0925m};
        var cancelled=(object?[])values.Clone();cancelled[2]="2130";cancelled[3]="باطل‌شده";
        var snapshot=new SummaryExportSnapshot(HistoricalSummaryReader.ExpectedHeaders,
            [new(values,false,true),new(cancelled,true,false)]);
        int[] columns=all?Enumerable.Range(0,12).ToArray():[2,3,5,8,9,10,11];
        var before=JsonSerializer.Serialize(snapshot);
        using var output=new Output();new InvoiceSummaryExcelExport().Save(output.PathName,snapshot,columns);
        var download=WebExcelWorkflows.ExportSnapshotInMemory(snapshot,columns);
        using var memory=new MemoryStream(download.Bytes,false);using var actual=new ZipArchive(memory,ZipArchiveMode.Read);
        using var expected=ZipFile.OpenRead(output.PathName);
        Assert.Equal(expected.Entries.Select(e=>e.FullName).Order(),actual.Entries.Select(e=>e.FullName).Order());
        foreach(var entry in expected.Entries)
            Assert.True(XNode.DeepEquals(ExcelXml.Load(expected,entry.FullName),ExcelXml.Load(actual,entry.FullName)),entry.FullName);
        var sheet=ExcelXml.Load(actual,"xl/worksheets/sheet1.xml");
        Assert.Equal(columns.Length,sheet.Descendants(S+"row").Single(r=>(string?)r.Attribute("r")=="4").Elements(S+"c").Count());
        Assert.Contains("999999999999999",sheet.ToString());Assert.Contains("خریدار فارسی",sheet.ToString());
        Assert.Contains("0000123",sheet.ToString());Assert.Contains("B Nazanin",ExcelXml.Load(actual,"xl/styles.xml").ToString());
        Assert.Equal(before,JsonSerializer.Serialize(snapshot));
    }
    [Theory] [InlineData("empty")] [InlineData("duplicate")] [InlineData("outside")] [InlineData("malformed")] [InlineData("precision")]
    public void UnifiedMemoryExportRetainsColumnAndRowValidation(string failure)
    {
        var snapshot=new SummaryExportSnapshot(HistoricalSummaryReader.ExpectedHeaders,
            [new(new object?[failure=="malformed"?11:12],false,true)]);
        if(failure=="precision")snapshot.Rows[0].Values[8]=long.MaxValue;
        int[] columns=failure switch{"empty"=>[],"duplicate"=>[2,2],"outside"=>[12],"precision"=>[8],_=>[2]};
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.ExportSnapshotInMemory(snapshot,columns));
    }
    private static readonly XNamespace S=ExcelXml.S;
    private static HistoricalSummaryRow Row(long number,string buyer="خریدار",bool cancelled=false,bool rejected=false)
    {
        var row=new HistoricalSummaryRow {ExcelRow=(int)number,Cells=["1404","دوم",number.ToString(),buyer,"اعلام نشده","0000123","شرح","1404/04/02","1000","100","1100","0.1"],Year=1404,Period=2,Number=number,Net=1000,Tax=100,Total=1100,Rate=.1m,Status=cancelled ? "باطل شده" : "اعلام نشده",Source=SummaryRecordSource.Historical};
        if(rejected)row.Issues.Add(new((int)number,"D","ردشده"));return row;
    }
    private sealed class Reader(params HistoricalSummaryRow[] rows) : IInvoiceSummaryReader
    {public HistoricalSummaryPreview List()=>new(HistoricalSummaryReader.ExpectedHeaders,rows,[],0,0);}
    private sealed class UnusedReader : IHistoricalSummaryReader
    {public HistoricalSummaryPreview Read(string path,SummaryExpectation? expectation=null)=>throw new InvalidOperationException("Export must not reread Excel.");}
    private sealed class Output : IDisposable
    {
        public string Root {get;}=Path.Combine(Path.GetTempPath(),"TandisExport-"+Guid.NewGuid().ToString("N"));
        public string PathName=>Path.Combine(Root,"report.xlsx");
        public Output()=>Directory.CreateDirectory(Root);
        public void Dispose()=>Directory.Delete(Root,true);
    }
    private static XDocument Sheet(string path)
    {using var zip=ZipFile.OpenRead(path);return ExcelXml.Load(zip,"xl/worksheets/sheet1.xml");}
    private static XElement Cell(XDocument sheet,string address)=>sheet.Descendants(S+"c").Single(c=>(string?)c.Attribute("r")==address);
    private static string Text(XDocument sheet,string address)=>ExcelXml.Text(Cell(sheet,address),[]);

    [Fact]
    public void SelectedColumnsFitHeadersPersianLatinAndFormattedNumbersWithBoundedWrapping()
    {
        using var output=new Output();var headers=Enumerable.Range(0,12).Select(_=>"کد").ToArray();
        headers[1]="عنوان بلند فارسی برای ستون";headers[2]="Long English header";
        var values=new object?[12];values[0]="1";values[3]="شرکت تولید قطعات بتنی تندیس";values[5]="Contract-WWW-2026";values[6]=new string('م',200);values[8]=123456789012345L;values[11]=.125m;
        var snapshot=new SummaryExportSnapshot(headers,[new(values,false,true)]);
        new InvoiceSummaryExcelExport().Save(output.PathName,snapshot,[0,1,2,3,5,6,8,11]);var sheet=Sheet(output.PathName);
        var widths=sheet.Descendants(S+"col").Select(c=>(double)c.Attribute("width")!).ToArray();
        Assert.Equal(8,widths.Length);Assert.All(widths,w=>Assert.InRange(w,4,64));
        Assert.True(widths[1]>widths[0]);Assert.True(widths[2]>widths[0]);Assert.True(widths[3]>widths[0]);Assert.True(widths[4]>widths[0]);Assert.Equal(64,widths[5]);
        Assert.InRange(widths[0],4,8);Assert.InRange(widths[6],16,24);Assert.Equal("123456789012345",Text(sheet,"G5"));Assert.Null(Cell(sheet,"G5").Attribute("t"));
        Assert.Equal("0.125",Text(sheet,"H5"));Assert.Equal(values[3],Text(sheet,"D5"));Assert.Equal(values[6],Text(sheet,"F5"));
        using var zip=ZipFile.OpenRead(output.PathName);var styles=ExcelXml.Load(zip,"xl/styles.xml");
        var format=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)Cell(sheet,"F5").Attribute("s")!);
        Assert.Equal("1",(string?)format.Element(S+"alignment")!.Attribute("wrapText"));Assert.Equal("1",(string?)sheet.Descendants(S+"sheetView").Single().Attribute("rightToLeft"));
        var shortPath=Path.Combine(output.Root,"short.xlsx");values[3]="الف";new InvoiceSummaryExcelExport().Save(shortPath,snapshot,[3,8]);
        Assert.True((double)Sheet(shortPath).Descendants(S+"col").First().Attribute("width")!<widths[3]);
    }

    [Fact]
    public void DisplayedRatePrecisionDoesNotInflateWidthAndAllStylesAreCentered()
    {
        using var output=new Output();var headers=Enumerable.Repeat("%",12).ToArray();var values=new object?[12];values[11]=.125m;
        var snapshot=new SummaryExportSnapshot(headers,[new(values,false,true)]);var export=new InvoiceSummaryExcelExport();export.Save(output.PathName,snapshot,[11]);
        var width=(double)Sheet(output.PathName).Descendants(S+"col").Single().Attribute("width")!;Assert.InRange(width,4,10);
        values[11]=.1250000000001m;var next=Path.Combine(output.Root,"precision.xlsx");export.Save(next,snapshot,[11]);
        Assert.Equal(width,(double)Sheet(next).Descendants(S+"col").Single().Attribute("width")!);Assert.Equal("0.1250000000001",Text(Sheet(next),"A5"));
        using var zip=ZipFile.OpenRead(next);var styles=ExcelXml.Load(zip,"xl/styles.xml");
        Assert.All(styles.Root!.Element(S+"cellXfs")!.Elements(),xf=>
        {
            var alignment=xf.Element(S+"alignment")!;Assert.Equal("center",(string?)alignment.Attribute("horizontal"));Assert.Equal("center",(string?)alignment.Attribute("vertical"));Assert.Equal("1",(string?)alignment.Attribute("wrapText"));
        });
    }

    [Fact]
    public void SummaryCaptionUsesItsOwnEmptyRowWithoutMergingFinancialTotalCells()
    {
        using var output=new Output();var snapshot=SummaryExportSnapshot.Capture(Enumerable.Repeat("کد",12).ToArray(),[Row(1)]);
        int[][] selections=[[8],[8,9,10],[3,8],[3,5,8,9,10,11],[2,3]];
        foreach(var columns in selections)
        {
            var path=Path.Combine(output.Root,$"selection-{string.Join('-',columns)}.xlsx");new InvoiceSummaryExcelExport().Save(path,snapshot,columns);var sheet=Sheet(path);
            var merges=sheet.Descendants(S+"mergeCell").Select(m=>(string)m.Attribute("ref")!).ToArray();
            if(!columns.Any(c=>c is >=8 and <=10)) {Assert.DoesNotContain(sheet.Descendants(S+"c"),c=>ExcelXml.Text(c,[])=="جمع فروش معتبر (ریال)");continue;}
            Assert.Equal("جمع فروش معتبر (ریال)",Text(sheet,"A6"));Assert.DoesNotContain(merges,m=>m.Split(':').Any(cell=>cell.EndsWith("7",StringComparison.Ordinal)));
            if(columns.Length>1)Assert.Contains($"A6:{(char)('A'+columns.Length-1)}6",merges);
            else {Assert.Empty(merges);Assert.True((int)sheet.Descendants(S+"row").Single(r=>(string?)r.Attribute("r")=="6").Attribute("ht")!>28);}
            for(var i=0;i<columns.Length;i++)
                if(columns[i] is >=8 and <=10)
                {
                    var cell=Cell(sheet,$"{(char)('A'+i)}7");Assert.Equal(snapshot.Rows[0].Values[columns[i]]!.ToString(),ExcelXml.Text(cell,[]));Assert.Null(cell.Attribute("t"));Assert.Equal("10",(string?)cell.Attribute("s"));
                }
        }
    }

    [Fact]
    public void SnapshotUsesExistingFiltersAndSortOrderAndRemainsDetached()=>WpfTest.Run(async()=>
    {
        var a=Row(10,"خریدار الف");var b=Row(20,"خریدار الف");var c=Row(30,"خریدار ب");c.Year=1403;
        var vm=new HistoricalSummaryViewModel(new UnusedReader(),summaries:new Reader(a,b,c));await vm.InitializeAsync();
        var view=new HistoricalSummaryView(vm);Assert.Equal(12,((DataGrid)view.FindName("SummaryGrid")).Columns.Count);
        vm.Year="1404";vm.Period="دوم";vm.Search="خریدار";vm.ApplyColumnFilter(3,text:"الف");vm.ApplyColumnFilter(10,from:"1100",to:"1100");
        vm.Rows.SortDescriptions.Add(new("Number",ListSortDirection.Descending));
        var snapshot=vm.CaptureCustomExport();Assert.Equal(new object?[]{20L,10L},snapshot.Rows.Select(r=>r.Values[2]));
        Assert.Equal(vm.Preview!.Headers,snapshot.Headers);Assert.Equal(12,snapshot.Headers.Count);
        var before=JsonSerializer.Serialize(snapshot);a.Cells[3]="تغییر بعدی";vm.ResetFilters();Assert.Equal(before,JsonSerializer.Serialize(snapshot));
        using var output=new Output();new InvoiceSummaryExcelExport().Save(output.PathName,snapshot,[2,3,10]);
        var sheet=Sheet(output.PathName);Assert.Equal("20",Text(sheet,"A5"));Assert.Equal("10",Text(sheet,"A6"));Assert.Equal("2200",Text(sheet,"C8"));
    });

    [Fact]
    public void SelectedColumnsNumericValuesTotalsAndCancellationAreValidAndFormulaSafe()
    {
        using var output=new Output();var valid=Row(1,"=HYPERLINK(\"evil\")");var cancelled=Row(2,cancelled:true);var rejected=Row(3,rejected:true);
        var missing=Row(4,rejected:true);missing.Net=null;missing.Cells[8]="";
        var snapshot=SummaryExportSnapshot.Capture(HistoricalSummaryReader.ExpectedHeaders,[valid,cancelled,rejected,missing]);
        var original=JsonSerializer.Serialize(snapshot);new InvoiceSummaryExcelExport().Save(output.PathName,snapshot,[3,5,8,9,10,11]);
        using(var zip=ZipFile.OpenRead(output.PathName))
        {
            Assert.Equal("xl/worksheets/sheet1.xml",ExcelXml.Sheets(zip)["فاکتور کل"]);
            Assert.All(zip.Entries,entry=> {using var stream=entry.Open();using var reader=ExcelXml.Reader(stream);while(reader.Read()) { }});
            var styles=ExcelXml.Load(zip,"xl/styles.xml");var styleCount=styles.Descendants(S+"cellXfs").Single().Elements().Count();
            Assert.True(styleCount>=11); // Accepted formatting may add styles; every emitted reference must resolve.
            Assert.All(ExcelXml.Load(zip,"xl/worksheets/sheet1.xml").Descendants(S+"c"),cell=>Assert.InRange((int?)cell.Attribute("s")??0,0,styleCount-1));
            Assert.NotEmpty(styles.Descendants(S+"strike"));
        }
        var sheet=Sheet(output.PathName);Assert.Empty(sheet.Descendants(S+"f"));
        Assert.Equal("1",(string?)sheet.Descendants(S+"sheetView").Single().Attribute("rightToLeft"));
        Assert.Equal("A4:F8",(string?)sheet.Root!.Element(S+"autoFilter")!.Attribute("ref"));
        Assert.Equal("inlineStr",(string?)Cell(sheet,"A5").Attribute("t"));Assert.Equal(valid.Cells[3],Text(sheet,"A5"));
        Assert.Equal("0000123",Text(sheet,"B5"));Assert.Equal("inlineStr",(string?)Cell(sheet,"B5").Attribute("t"));
        Assert.Null(Cell(sheet,"C5").Attribute("t"));Assert.Equal("1000",Text(sheet,"C5"));Assert.Equal("0.1",Text(sheet,"F5"));
        Assert.Equal("5",(string?)Cell(sheet,"C6").Attribute("s"));Assert.Equal("8",(string?)Cell(sheet,"C7").Attribute("s"));
        Assert.Equal("",Text(sheet,"C8"));Assert.Equal("inlineStr",(string?)Cell(sheet,"C8").Attribute("t"));
        Assert.Equal("1000",Text(sheet,"C10"));Assert.Equal("100",Text(sheet,"D10"));Assert.Equal("1100",Text(sheet,"E10"));Assert.Equal("",Text(sheet,"F10"));
        Assert.Equal(original,JsonSerializer.Serialize(snapshot));
        var qa=Environment.GetEnvironmentVariable("TANDIS_SUMMARY_EXPORT_QA");
        if(qa is not null) {Directory.CreateDirectory(qa);File.Copy(output.PathName,Path.Combine(qa,"selected-columns.xlsx"),true);}
    }

    [Fact]
    public void CurrentRevisionAndCancelledInvoicesNeverDuplicateSalesOrChangeDatabase()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var revised=f.Corrections.Correct(f.Change(),"آزمون خروجی",true);
        var second=f.Invoices.Issue(f.Original with {Id=0,Revision=0,InvoiceNumber=null,ProposedInvoiceNumber=101,Status=InvoiceStatus.Draft,ExcelSync=null},"101");
        f.Invoices.Cancel(second.Id,second.Revision,"آزمون خروجی");
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);
        var vm=new HistoricalSummaryViewModel(new UnusedReader(),summaries:new SqliteInvoiceSummaryReader(f.Factory));await vm.InitializeAsync();
        var snapshot=vm.CaptureCustomExport();Assert.Equal(2,snapshot.Rows.Count);Assert.Single(snapshot.Rows,r=>r.IncludedInSales);
        using var output=new Output();new InvoiceSummaryExcelExport().Save(output.PathName,snapshot,Enumerable.Range(0,12).ToArray());
        var sheet=Sheet(output.PathName);Assert.Equal(revised.Totals.Final.ToString(CultureInfo.InvariantCulture),Text(sheet,"K8"));
        Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Single(f.Corrections.History(revised.Id));
    });

    [Fact]
    public void MergedHistoricalSourcesAndConflictsRemainExactlyAsShown()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));LegacySummaryConflict.Seed(f,"3001");
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);var source=ExcelPilotFixture.Hash(f.Source.PathName);
        var vm=new HistoricalSummaryViewModel(new UnusedReader(),summaries:new SqliteInvoiceSummaryReader(f.Factory));await vm.InitializeAsync();
        vm.ApplyColumnFilter(2,from:"3001",to:"3001");var snapshot=vm.CaptureCustomExport();
        Assert.Equal(2,snapshot.Rows.Count);Assert.All(snapshot.Rows,r=>Assert.False(r.IncludedInSales));
        using var output=new Output();new InvoiceSummaryExcelExport().Save(output.PathName,snapshot,[2,10]);
        Assert.Equal("0",Text(Sheet(output.PathName),"B8"));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Equal(source,ExcelPilotFixture.Hash(f.Source.PathName));
    });

    [Fact]
    public void DialogModelDefaultsToAllRequiresAColumnAndBlocksDuplicateSubmissions()=>WpfTest.Run(async()=>
    {
        var exporter=new BlockingExport();var model=new SummaryExcelExportViewModel(SummaryExportSnapshot.Capture(HistoricalSummaryReader.ExpectedHeaders,[Row(1)]),exporter);
        var dialog=new SummaryExcelExportDialog(model);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.DataBind);
        var panel=(StackPanel)((ScrollViewer)dialog.Content).Content;
        Assert.Equal(12,panel.Children.OfType<ItemsControl>().Single().Items.Count);
        Assert.Equal(12,model.SelectedCount);Assert.Equal(1,model.InvoiceCount);Assert.True(model.CanExport);
        foreach(var column in model.Columns)column.Selected=false;Assert.False(model.CanExport);await model.ExportAsync("unused.xlsx");Assert.True(model.IsError);Assert.Equal(0,exporter.Calls);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.DataBind);
        Assert.False(panel.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().First().IsEnabled);
        model.Columns[10].Selected=true;Assert.Contains("1 ستون",model.CountLabel);
        var first=model.ExportAsync("unused.xlsx");await exporter.Started.Task;Assert.False(model.CanExport);await model.ExportAsync("unused.xlsx");
        exporter.Release.Set();await first;Assert.Equal(1,exporter.Calls);Assert.False(model.IsError,model.Message);Assert.Equal(new[]{10},exporter.Columns);dialog.Close();
    });
    private sealed class BlockingExport : IInvoiceSummaryExport
    {
        public int Calls;public int[] Columns=[];public TaskCompletionSource Started {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public ManualResetEventSlim Release {get;}=new(false);
        public void Save(string path,SummaryExportSnapshot snapshot,IReadOnlyList<int> columns)
        {Calls++;Columns=columns.ToArray();Started.SetResult();if(!Release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();}
    }

    [Theory]
    [InlineData("existing")][InlineData("precision")][InlineData("invalid-text")][InlineData("empty-columns")][InlineData("reference")]
    public void InvalidExportsNeverOverwriteOrLeavePartialWorkbooks(string kind)
    {
        using var output=new Output();var row=Row(1);var path=output.PathName;
        if(kind=="existing")File.WriteAllText(path,"original workbook bytes");
        if(kind=="precision")row.Total=1000000000000000;
        if(kind=="invalid-text")row.Cells[3]="bad\u0001text";
        if(kind=="reference") {Directory.CreateDirectory(Path.Combine(output.Root,"Reference"));path=Path.Combine(output.Root,"Reference","report.xlsx");}
        var snapshot=SummaryExportSnapshot.Capture(HistoricalSummaryReader.ExpectedHeaders,[row]);
        Assert.Throws<DataValidationException>(()=>new InvoiceSummaryExcelExport().Save(path,snapshot,kind=="empty-columns" ? [] : [3,10]));
        if(kind=="existing")Assert.Equal("original workbook bytes",File.ReadAllText(path));else Assert.False(File.Exists(path));
        Assert.Empty(Directory.EnumerateFiles(output.Root,".TandisReport-*",SearchOption.AllDirectories));
    }

    [Fact]
    public void SingleMoneyColumnAndEmptyResultsStillProduceValidEditableReports()
    {
        using var output=new Output();new InvoiceSummaryExcelExport().Save(output.PathName,SummaryExportSnapshot.Capture(HistoricalSummaryReader.ExpectedHeaders,[]),[10]);
        var sheet=Sheet(output.PathName);Assert.Equal("A4:A4",(string?)sheet.Root!.Element(S+"autoFilter")!.Attribute("ref"));
        Assert.Empty(sheet.Descendants(S+"mergeCell"));Assert.Equal("0",Text(sheet,"A6"));Assert.Null(Cell(sheet,"A6").Attribute("t"));
    }
}
