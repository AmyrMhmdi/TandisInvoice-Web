using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using TandisInvoice.App;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Tests;

internal sealed class SummaryFixture : IDisposable
{
    public string Root {get;}=Path.Combine(Path.GetTempPath(),"TandisInvoice.SummaryTests",Guid.NewGuid().ToString("N"));
    public string PathName=>Path.Combine(Root,"summary.xlsx");
    public SummaryFixture()
    {
        Directory.CreateDirectory(Root);
        using var zip=ZipFile.Open(PathName,ZipArchiveMode.Create);
        Write(zip,"xl/workbook.xml",new(new XElement(S+"workbook",new XElement(S+"sheets",new XElement(S+"sheet",new XAttribute("name","فاکتور کل"),new XAttribute(R+"id","r1"))))));
        Write(zip,"xl/_rels/workbook.xml.rels",new(new XElement(P+"Relationships",new XElement(P+"Relationship",new XAttribute("Id","r1"),new XAttribute("Target","worksheets/summary.xml")))));
        Write(zip,"xl/worksheets/summary.xml",new(new XElement(S+"worksheet",new XElement(S+"sheetData",
            RowData(1,HistoricalSummaryReader.ExpectedHeaders.ToArray()),
            RowData(2,["1403","اول","3001","خریدار خیالی","اعلام شده","","جدول","1403/01/01","1000","100","1100","0.1"]),
            RowData(3,["1403","اول","3002","پروژهٔ خیالی","باطل شده","DEMO-02","کفپوش","1403/02/01","2000","200","2200","0.1"]),
            RowData(4,["جمع معتبر","","","","","","","","1000","100","1100",""]),new XElement(S+"row",new XAttribute("r",99))))));
    }
    public static XElement RowData(int row,string[] values)=>new(S+"row",new XAttribute("r",row),values.Select((v,i)=>new XElement(S+"c",new XAttribute("r",$"{(char)('A'+i)}{row}"),new XAttribute("t","inlineStr"),new XElement(S+"is",new XElement(S+"t",v)))));
    public void Edit(Action<XDocument> edit,string part="xl/worksheets/summary.xml")
    {
        using var zip=ZipFile.Open(PathName,ZipArchiveMode.Update); var doc=Load(zip,part); edit(doc); zip.GetEntry(part)!.Delete(); Write(zip,part,doc);
    }
    public HistoricalSummaryPreview Read(SummaryExpectation? expected=null)=>new HistoricalSummaryReader().Read(PathName,expected);
    public void Dispose() {File.SetAttributes(PathName,FileAttributes.Normal);Directory.Delete(Root,true);}
}

public sealed class HistoricalSummaryTests
{
    [Fact]
    public void ReadsTwelveColumnsAndTotalsWithoutTableMetadataAndNeverWritesSource()
    {
        using var f=new SummaryFixture(); var before=ExcelPilotFixture.Hash(f.PathName); File.SetAttributes(f.PathName,FileAttributes.ReadOnly);
        var result=f.Read(); Assert.Equal(HistoricalSummaryReader.ExpectedHeaders,result.Headers); Assert.Equal(2,result.Rows.Count); Assert.Equal(2,result.Accepted); Assert.Equal(0,result.Rejected);
        Assert.Equal(1,result.Cancelled); Assert.Equal(1100m,result.ValidTotal); Assert.Equal(1,result.TotalsRows); Assert.DoesNotContain(result.Issues,i=>i.IsError); Assert.Equal(before,ExcelPilotFixture.Hash(f.PathName));
    }
    [Fact]
    public void BrokenTableMetadataAndRowsBeyondItsRangeDoNotHideWorksheetData()
    {
        using var f=new SummaryFixture();
        using(var zip=ZipFile.Open(f.PathName,ZipArchiveMode.Update)) {using var w=new StreamWriter(zip.CreateEntry("xl/tables/table1.xml").Open());w.Write("<broken Table1");}
        f.Edit(d=>d.Root!.Element(S+"sheetData")!.Add(SummaryFixture.RowData(100,["1404","دوم","3003","مشتری","اعلام نشده","","جدول","1404/04/01","3000","300","3300","0.1"])));
        var result=f.Read(); Assert.Equal(3,result.Rows.Count); Assert.Equal(4400m,result.ValidTotal); Assert.Contains(result.Issues,i=>i.Row==4 && i.IsError);
    }
    [Theory]
    [InlineData("A2","سال نامعتبر")][InlineData("B2","پنجم")][InlineData("C2","")][InlineData("D2","")][InlineData("E2","نامعلوم")]
    [InlineData("G2","")][InlineData("H2","1403/13/01")][InlineData("I2","not-money")][InlineData("J2","-1")][InlineData("K2","1100.5")][InlineData("L2","10")]
    public void InvalidRowsStayVisibleWithCellAddressesAndAreExcludedFromAcceptedSales(string cell,string value)
    {
        using var f=new SummaryFixture(); f.Edit(d=>Value(d,cell,value)); var result=f.Read();
        Assert.Equal(2,result.Rows.Count); Assert.Equal(1,result.Rejected); Assert.Equal(0m,result.ValidTotal); Assert.Equal(value,result.Rows[0].Cells[cell[0]-'A']);
        Assert.Contains(result.Issues,i=>i.Row==2 && i.Column==cell[..1] && i.IsError);
    }
    [Fact]
    public void DuplicateCanonicalNumbersRejectEveryConflictingRow()
    {
        using var f=new SummaryFixture(); f.Edit(d=>Value(d,"C3","۰۰۳۰۰۱")); var result=f.Read();
        Assert.Equal(2,result.Duplicates); Assert.Equal(2,result.Rejected); Assert.All(result.Rows,r=>Assert.Contains("تکراری",r.Problem)); Assert.Equal(0m,result.ValidTotal);
    }
    [Fact]
    public void MissingCachesAndExcelErrorsAreReportedRatherThanTreatedAsZero()
    {
        using var f=new SummaryFixture(); f.Edit(d=> {var cell=Cell(d,"I2");cell.RemoveNodes();cell.Attribute("t")?.Remove();cell.Add(new XElement(S+"f","1/0"));var error=Cell(d,"K3");error.RemoveNodes();error.Add(new XElement(S+"v","#REF!"));error.SetAttributeValue("t","e");});
        var result=f.Read(); Assert.Equal(2,result.Rejected); Assert.Contains(result.Issues,i=>i.Row==2 && i.Message.Contains("نتیجهٔ ذخیره")); Assert.Contains(result.Issues,i=>i.Row==3 && i.Message.Contains("#REF!"));
    }
    [Fact]
    public void CachedFormulasAreReadWithoutRecalculationAndExplainedInReport()
    {
        using var f=new SummaryFixture(); f.Edit(d=>Value(d,"K2",1100,"UNKNOWN_EXTERNAL_FUNCTION()"));
        var result=f.Read(); Assert.Equal(2,result.Accepted); Assert.Equal(1,result.FormulaCells); Assert.Equal(1100m,result.ValidTotal); Assert.Contains(result.Issues,i=>!i.IsError && i.Message.Contains("محاسبه نمی‌کند"));
    }
    [Fact]
    public void AmountIdentityYearPeriodAndSummaryMismatchesAreExplicit()
    {
        using var f=new SummaryFixture(); f.Edit(d=> {Value(d,"A2","1404");Value(d,"B2","چهارم");Value(d,"K2","999");Value(d,"K4","9999");});
        var result=f.Read(); Assert.Contains(result.Issues,i=>i.Row==2 && i.Column=="H"); Assert.Contains(result.Issues,i=>i.Row==2 && i.Column=="K"); Assert.Contains(result.Issues,i=>i.Row==4 && i.IsError);
    }
    [Fact]
    public void ExpectedSampleDiscrepanciesAreReportedWithoutManufacturingRowsOrTotals()
    {
        using var f=new SummaryFixture(); var result=f.Read(SummaryExpectation.CleanSample);
        Assert.Equal(2,result.Rows.Count); Assert.Equal(1100m,result.ValidTotal); Assert.Contains(result.Issues,i=>i.IsError && i.Message.Contains("نمونه با انتظار"));
    }
    [Theory]
    [InlineData("header")][InlineData("sheet")][InlineData("extra-column")][InlineData("zip")][InlineData("lock")]
    public void StructuralAndFileFailuresGivePersianErrors(string kind)
    {
        using var f=new SummaryFixture();
        if(kind=="header") f.Edit(d=>Value(d,"A1","ستون دیگر"));
        if(kind=="sheet") f.Edit(d=>d.Descendants(S+"sheet").Single().Remove(),"xl/workbook.xml");
        if(kind=="extra-column") f.Edit(d=>Row(d,2).Add(new XElement(S+"c",new XAttribute("r","M2"),new XElement(S+"v",12))));
        if(kind=="zip") File.WriteAllText(f.PathName,"not a zip file");
        if(kind=="lock") {using var locked=new FileStream(f.PathName,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Assert.Throws<DataValidationException>(()=>f.Read());return;}
        var before=ExcelPilotFixture.Hash(f.PathName); var error=Assert.Throws<DataValidationException>(()=>f.Read()); Assert.Contains(error.Message,c=>c>='آ' && c<='ی'); Assert.Equal(before,ExcelPilotFixture.Hash(f.PathName));
    }
    [Fact]
    public void RenamedWorksheetStillRequiresMatchingHeadersAndPreservesOriginalFile()
    {
        using var f=new SummaryFixture();f.Edit(d=>d.Descendants(S+"sheet").Single().SetAttributeValue("name","دیگر"),"xl/workbook.xml");
        var before=ExcelPilotFixture.Hash(f.PathName);var result=f.Read();Assert.Equal("دیگر",result.SourceSheet);Assert.Equal(2,result.Rows.Count);Assert.Equal(before,ExcelPilotFixture.Hash(f.PathName));
    }
    [Fact]
    public void MissingTotalsWarnsAndDoesNotPretendReconciliationSucceeded()
    {
        using var f=new SummaryFixture(); f.Edit(d=>Row(d,4).Remove());var result=f.Read(); Assert.Equal(2,result.Rows.Count); Assert.Contains(result.Issues,i=>!i.IsError && i.Message.Contains("ردیف جمع وجود ندارد"));
    }
    [Theory]
    [InlineData("3.001E3")][InlineData("3001.0")][InlineData("۰۰۳۰۰۱")]
    public void EquivalentPositiveIntegerNumberRepresentationsAreRecognized(string number)
    {
        using var f=new SummaryFixture();f.Edit(d=>Value(d,"C2",number));var result=f.Read();Assert.Equal(3001,result.Rows[0].Number);Assert.Equal(2,result.Accepted);
    }
    [Fact]
    public void FiltersSortingAndGridRemainReadOnlyWithOriginalColumnOrder()=>WpfTest.Run(async()=>
    {
        using var f=new SummaryFixture();var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader());var view=new HistoricalSummaryView(model);await model.OpenAsync(f.PathName);
        Assert.False(model.IsError,model.Message); var grid=(DataGrid)view.FindName("SummaryGrid"); Assert.Equal(12,grid.Columns.Count); Assert.Equal(HistoricalSummaryReader.ExpectedHeaders,grid.Columns.Select(c=>c.Header.ToString()));
        Assert.True(grid.IsReadOnly);Assert.False(grid.CanUserAddRows);Assert.False(grid.CanUserReorderColumns);Assert.Equal(ScrollBarVisibility.Auto,ScrollViewer.GetHorizontalScrollBarVisibility(grid));Assert.Equal(FlowDirection.RightToLeft,view.FlowDirection);
        model.Status="باطل شده";Assert.Single(model.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("0 ریال",model.FilteredTotals);
        model.Status="همه"; model.Search="خریدار";Assert.Single(model.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("1,100 ریال",model.FilteredTotals);
        model.Search="";model.Year="1404";Assert.Empty(model.Rows.Cast<HistoricalSummaryRow>());model.Year="1403";model.Period="دوم";Assert.Empty(model.Rows.Cast<HistoricalSummaryRow>());model.Period="اول";
        model.Rows.SortDescriptions.Add(new SortDescription("Number",ListSortDirection.Descending));Assert.Equal(3002,model.Rows.Cast<HistoricalSummaryRow>().First().Number);
        f.Edit(d=>Value(d,"I2","bad"));await model.OpenAsync(f.PathName);model.OnlyProblems=true;Assert.Single(model.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("نیاز به بررسی",model.ValidationHeading);
        await model.OpenAsync(Path.Combine(f.Root,"missing.xlsx"));Assert.True(model.IsError);Assert.Null(model.Preview);Assert.Empty(model.Rows.Cast<HistoricalSummaryRow>());Assert.Empty(grid.Columns);
    });
    [Fact]
    public void SidebarPreviewDoesNotChangeTheIsolatedDatabase()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase(); using var f=new SummaryFixture();var before=ExcelPilotFixture.Hash(db.Paths.DatabasePath);var window=new MainWindow(db.Paths);
        try {((ListBox)window.FindName("Navigation")).SelectedIndex=8;await window.CurrentPageLoad;var model=Assert.IsType<HistoricalSummaryViewModel>(window.ActiveEditor);await model.OpenAsync(f.PathName);Assert.Equal(before,ExcelPilotFixture.Hash(db.Paths.DatabasePath));}
        finally {window.Close();}
    });
}
