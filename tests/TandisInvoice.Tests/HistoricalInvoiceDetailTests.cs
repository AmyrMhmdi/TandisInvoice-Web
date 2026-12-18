using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using System.Windows;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure.Excel;
using TandisInvoice.Infrastructure;
using TandisInvoice.App;
using TandisInvoice.App.Views;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;
using TandisInvoice.App.Printing;

namespace TandisInvoice.Tests;

internal sealed class DetailFixture : IDisposable
{
    public SummaryFixture Source {get;}=new();
    public string PathName=>Source.PathName;
    public DetailFixture(int count=1)
    {
        using var zip=ZipFile.Open(PathName,ZipArchiveMode.Update);
        var wb=Load(zip,"xl/workbook.xml");wb.Root!.Element(S+"sheets")!.Add(new XElement(S+"sheet",new XAttribute("name","3001"),new XAttribute(R+"id","d1")));
        zip.GetEntry("xl/workbook.xml")!.Delete();Write(zip,"xl/workbook.xml",wb);
        var rels=Load(zip,"xl/_rels/workbook.xml.rels");rels.Root!.Add(new XElement(P+"Relationship",new XAttribute("Id","d1"),new XAttribute("Target","worksheets/detail.xml")));
        zip.GetEntry("xl/_rels/workbook.xml.rels")!.Delete();Write(zip,"xl/_rels/workbook.xml.rels",rels);
        var doc=new XDocument(new XElement(S+"worksheet",new XElement(S+"sheetData",Enumerable.Range(1,count+20).Select(n=>new XElement(S+"row",new XAttribute("r",n)))),new XElement(S+"mergeCells",new XElement(S+"mergeCell",new XAttribute("ref","C5:G5")))));
        foreach(var (cell,value) in new[]{("N2","3001"),("N3","1403/01/01"),("C5","فروشندهٔ خیالی"),("C7","نشانی فروشنده"),("C9","خریدار خیالی"),("C11","نشانی خریدار"),("J9","0000012345"),("C14","شرح کالا و خدمات"),("F14","تعداد / مقدار"),("I14","مبلغ واحد(ریال)"),("P16","0.1")})Value(doc,cell,value);
        for(var i=0;i<count;i++)foreach(var (col,value) in new[]{("A",(i+1).ToString()),("B","TB-01"),("C","جدول بتنی"),("F","1.25"),("H","عدد"),("I","800"),("J","1000"),("K","0"),("L","1000"),("M","100"),("N","1100")})Value(doc,col+(16+i),value);
        foreach(var (col,value) in new[]{("B","کد کالا"),("H","واحد"),("J","مبلغ کل"),("K","تخفیف"),("L","پس از تخفیف"),("M","مالیات"),("N","کل با مالیات")})Value(doc,col+14,value);
        var total=16+count;Value(doc,"A"+total,"جمع کل :");Value(doc,"C"+total,"مبلغ اصلی به حروف");
        foreach(var (col,value) in new[]{("J",1000L*count),("K",0L),("L",1000L*count),("M",100L*count),("N",1100L*count)})Value(doc,col+total,value);
        Value(doc,"J"+(total+1),"یادداشت واقعی");Value(doc,"A"+(total+3),"بانک نمونه / IR000");Write(zip,"xl/worksheets/detail.xml",doc);
    }
    public void Edit(Action<XDocument> action)=>Source.Edit(action,"xl/worksheets/detail.xml");
    public HistoricalDetailPreview Read()=>new HistoricalInvoiceDetailReader().Read(PathName,Source.Read());
    public void Dispose()=>Source.Dispose();
}

public sealed class HistoricalInvoiceDetailTests
{
    private static string PrintableText(InvoicePrintDocument document)=>string.Join("\n",document.Document.Pages.Select(page=>string.Join("\n",Descendants<TextBlock>(page.Child).Select(block=>new TextRange(block.ContentStart,block.ContentEnd).Text))));
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);if(child is T match)yield return match;
            foreach(var nested in Descendants<T>(child))yield return nested;
        }
    }

    [Fact]
    public void ExtractsRawPartyItemsFooterAndMatchesSummaryWithoutWriting()
    {
        using var f=new DetailFixture();var hash=ExcelPilotFixture.Hash(f.PathName);File.SetAttributes(f.PathName,FileAttributes.ReadOnly);
        var result=f.Read();var d=Assert.Single(result.Sheets);Assert.True(d.Parsed);Assert.False(d.Incomplete);Assert.False(d.Mismatched);Assert.Equal(2,d.SummaryRow);
        Assert.Equal("0000012345",d.Text("J9"));Assert.Equal("1.25",Assert.Single(d.Items).Cells["F"]);Assert.Equal("0",d.Items[0].Cells["K"]);
        Assert.Equal("بانک نمونه / IR000",d.Text("A20"));Assert.Equal(hash,result.SourceSha256);Assert.Equal(hash,ExcelPilotFixture.Hash(f.PathName));
        Assert.Contains(result.Issues,i=>i.Sheet=="فاکتور کل" && i.Message.Contains("3002"));
    }
    [Theory]
    [InlineData(1)][InlineData(5)][InlineData(25)]
    public void VariableRowsAreBoundedByActualTotalNotFixedCount(int count)
    {
        using var f=new DetailFixture(count);var result=f.Read();var d=Assert.Single(result.Sheets);Assert.True(d.Parsed);Assert.Equal(count,d.Items.Count);Assert.Equal(16+count,d.TotalRow);Assert.Equal("یادداشت واقعی",d.Text("J"+(d.TotalRow+1)));
        Assert.Equal(count>1,d.Mismatched);Assert.DoesNotContain(d.Issues,i=>i.Kind==DetailIssueKind.Mismatch && i.Message.Contains("جمع ستون"));
    }
    [Theory]
    [InlineData("C5","")][InlineData("B16","")][InlineData("K16","")][InlineData("I16","x")][InlineData("F16","-1")][InlineData("P16","")][InlineData("N3","1403/13/01")]
    public void MissingOrInvalidFieldsRemainRawAndReportIncomplete(string cell,string value)
    {
        using var f=new DetailFixture();f.Edit(d=>Value(d,cell,value));var detail=Assert.Single(f.Read().Sheets);Assert.True(detail.Incomplete);Assert.Equal(value,detail.Text(cell));Assert.Contains(detail.Issues,i=>i.Cell==cell && i.Kind==DetailIssueKind.Incomplete);
    }
    [Theory]
    [InlineData("J16","999")][InlineData("M16","101")][InlineData("N17","1101")][InlineData("N2","3009")][InlineData("C9","دیگر")][InlineData("N3","1403/01/02")][InlineData("P16","0.2")]
    public void CalculationAndSummaryMismatchesNeverRepairSource(string cell,string value)
    {
        using var f=new DetailFixture();f.Edit(d=>Value(d,cell,value));var hash=ExcelPilotFixture.Hash(f.PathName);var detail=Assert.Single(f.Read().Sheets);Assert.True(detail.Mismatched);Assert.Contains(detail.Issues,i=>i.Cell==cell && i.Kind==DetailIssueKind.Mismatch);Assert.Equal(value,detail.Text(cell));Assert.Equal(hash,ExcelPilotFixture.Hash(f.PathName));
    }
    [Fact]
    public void MissingFormulaCacheAndExcelErrorAreNotZero()
    {
        using var f=new DetailFixture();f.Edit(d=> {var c=Cell(d,"K16");c.RemoveNodes();c.Attribute("t")?.Remove();c.Add(new XElement(S+"f","UNKNOWN()"));var e=Cell(d,"M16");e.RemoveNodes();e.SetAttributeValue("t","e");e.Add(new XElement(S+"v","#VALUE!"));});
        var result=f.Read();Assert.True(result.Sheets[0].Incomplete);Assert.Contains(result.Issues,i=>i.Message.Contains("نتیجهٔ ذخیره"));Assert.Contains(result.Issues,i=>i.Message.Contains("#VALUE!"));
    }
    [Theory]
    [InlineData("layout")][InlineData("merge")][InlineData("total")]
    public void AmbiguousLayoutOrMergedDataNeverPretendsToBeComplete(string kind)
    {
        using var f=new DetailFixture();f.Edit(d=>Value(d,kind=="layout" ? "C14" : kind=="merge" ? "D5" : "A18",kind=="total" ? "جمع کل :" : "دیگر"));var result=f.Read();Assert.True(result.Sheets[0].Incomplete);if(kind!="merge")Assert.False(result.Sheets[0].Parsed);
    }
    [Fact]
    public void EmptyTemplateSlotsWithZeroFormulasAreNotInventedItems()
    {
        using var f=new DetailFixture(2);f.Edit(d=> {foreach(var col in new[]{"B","C"})Value(d,col+17,"");Value(d,"H17","عدد");foreach(var col in new[]{"F","I","K","J","L","M","N"})Value(d,col+17,0,"0");});Assert.Single(f.Read().Sheets[0].Items);
    }
    [Fact]
    public void ChangedSummaryCannotBeAttachedToOldPreview()
    {
        using var f=new DetailFixture();var old=f.Source.Read();f.Source.Edit(d=>Value(d,"D2","دیگر"));Assert.Throws<DataValidationException>(()=>new HistoricalInvoiceDetailReader().Read(f.PathName,old));
    }
    [Fact]
    public void DuplicateSummaryAndUnmatchedSheetAreExplicit()
    {
        using var f=new DetailFixture();f.Source.Edit(d=>Value(d,"C3","3001"));var result=f.Read();Assert.Null(result.Sheets[0].SummaryRow);Assert.True(result.Sheets[0].Mismatched);
        f.Source.Edit(d=> {Value(d,"C2","3009");Value(d,"C3","3002");});result=f.Read();Assert.Null(result.Sheets[0].SummaryRow);Assert.Contains(result.Issues,i=>i.Message.Contains("خلاصهٔ متناظر"));
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void LockedAndMalformedFilesFailWithPersianError(bool locked)
    {
        using var f=new DetailFixture();var summary=f.Source.Read();if(!locked)File.WriteAllText(f.PathName,"broken");
        using var lease=locked ? new FileStream(f.PathName,FileMode.Open,FileAccess.ReadWrite,FileShare.None) : null;
        var error=Assert.Throws<DataValidationException>(()=>new HistoricalInvoiceDetailReader().Read(f.PathName,summary));Assert.Contains("Excel",error.Message);Assert.Contains(error.Message,c=>c>='آ' && c<='ی');
    }
    [Fact]
    public void NavigationUsesOnlyCurrentWorkbookRowsAndClearsTransientExtraction()=>WpfTest.Run(async()=>
    {
        using var f=new DetailFixture();var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),details:new HistoricalInvoiceDetailReader());await model.OpenAsync(f.PathName);Assert.False(model.IsError,model.Message);
        var row=model.Preview!.Rows[0];var detail=model.DetailFor(row);Assert.NotNull(detail);var presentation=InvoiceDetailPresentation.FromExtraction(row,model.Preview.Headers,detail,model.DetailPreview!);
        Assert.Single(presentation.Items);Assert.Equal("1.25",presentation.Items[0].Quantity);Assert.Contains("نشانی فروشنده",presentation.Seller);Assert.Contains("بانک نمونه",presentation.Banking);Assert.Contains("فقط عنوان",presentation.Signatures);
        Assert.Null(model.DetailFor(new HistoricalSummaryRow {ExcelRow=row.ExcelRow,Cells=row.Cells,Number=row.Number,Source=SummaryRecordSource.Application}));
        await model.OpenAsync(Path.Combine(f.Source.Root,"missing.xlsx"));Assert.Null(model.DetailPreview);Assert.Null(model.DetailFor(row));
    });

    [Fact]
    public void HistoricalPrintUsesSelectedSummaryIdentityAndGeneratedWordsWithoutInternalDiagnostics()=>WpfTest.Run(() =>
    {
        using var f=new DetailFixture();f.Edit(doc=> {Value(doc,"N2","2001");Value(doc,"C17","متن قدیمی مبلغ به حروف");});
        var summary=f.Source.Read();var details=new HistoricalInvoiceDetailReader().Read(f.PathName,summary);var row=Assert.Single(summary.Rows,r=>r.Number==3001);
        var detail=Assert.Single(details.Sheets);Assert.Contains(detail.Issues,i=>i.Cell=="N2" && i.Kind==DetailIssueKind.Mismatch);
        var model=InvoiceDetailPresentation.FromExtraction(row,summary.Headers,detail,details);
        Assert.Equal("3001",model.HeaderFields.Single(field=>field.Label=="شماره").Value);
        Assert.Equal("1403/01/01",model.HeaderFields.Single(field=>field.Label=="تاریخ").Value);
        Assert.Equal(PersianNumberWords.ToRials(1100),model.AmountWords);
        Assert.Contains("N2",model.ItemsNotice);Assert.Contains("برابر نیست",model.ItemsNotice);
        var text=PrintableText(new InvoicePrintDocument(model));
        Assert.Contains("شماره: 3001",text);Assert.Contains("تاریخ: 1403/01/01",text);Assert.Contains(model.AmountWords,text);
        Assert.DoesNotContain("2001",text);Assert.DoesNotContain("فاکتور تاریخی",text);Assert.DoesNotContain("مغایرت",text);Assert.DoesNotContain("SHA-256",text);
        return Task.CompletedTask;
    });
    [Fact]
    public void HistoricalAmountWordsAreOmittedWhenDetailTotalConflictsWithSummary()=>WpfTest.Run(() =>
    {
        using var f=new DetailFixture();f.Edit(doc=>Value(doc,"N17","1200"));
        var summary=f.Source.Read();var details=new HistoricalInvoiceDetailReader().Read(f.PathName,summary);var row=Assert.Single(summary.Rows,r=>r.Number==3001);var detail=Assert.Single(details.Sheets);
        var model=InvoiceDetailPresentation.FromExtraction(row,summary.Headers,detail,details);
        Assert.Equal("در سابقهٔ موجود ثبت نشده است.",model.AmountWords);
        Assert.Contains(detail.Issues,i=>i.Kind==DetailIssueKind.Mismatch && i.Cell=="N17");
        return Task.CompletedTask;
    });
    [Fact]
    public void StoredNavigationVerifiesImportSourceAndNeverPersistsExtractedItems()=>WpfTest.Run(async()=>
    {
        using var db=new ImportFixture();using var f=new DetailFixture();Assert.Equal(2,db.Store.Import(db.Store.Prepare(f.PathName)).Imported);
        var before=ExcelPilotFixture.Hash(db.Paths.DatabasePath);
        var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),db.Store,details:new HistoricalInvoiceDetailReader());await model.InitializeAsync();
        var row=model.Preview!.Rows.Single(r=>r.Number==3001);Assert.Equal(f.PathName,row.SourceWorkbookPath);await model.LoadStoredDetailAsync(row);Assert.False(model.IsError,model.Message);Assert.Single(model.DetailFor(row)!.Items);Assert.Equal(before,ExcelPilotFixture.Hash(db.Paths.DatabasePath));
        await model.LoadStoredAsync();Assert.Null(model.DetailPreview);f.Edit(d=>Value(d,"C16","مقدار تغییر یافته"));row=model.Preview!.Rows.Single(r=>r.Number==3001);await model.LoadStoredDetailAsync(row);
        Assert.True(model.IsError);Assert.Contains("تغییر کرده",model.Message);Assert.Null(model.DetailFor(row));Assert.Equal(before,ExcelPilotFixture.Hash(db.Paths.DatabasePath));
    });
    [Fact]
    public void DuplicateNumericSheetNamesRemainAmbiguousRatherThanSelectingOne()
    {
        using var f=new DetailFixture();f.Source.Edit(d=>d.Root!.Element(S+"sheets")!.Add(new XElement(S+"sheet",new XAttribute("name","03001"),new XAttribute(R+"id","d1"))),"xl/workbook.xml");
        var result=f.Read();Assert.Equal(2,result.Sheets.Count);Assert.All(result.Sheets,d=>Assert.True(d.Mismatched));Assert.Contains(result.Issues,i=>i.Message.Contains("چند نام برگه"));
    }
    [Fact]
    public void ExistingStoredNavigationOpensExtractedDetailsAndReturnsWithoutWrites()=>WpfTest.Run(async()=>
    {
        using var db=new ImportFixture();using var f=new DetailFixture();db.Store.Import(db.Store.Prepare(f.PathName));var before=ExcelPilotFixture.Hash(db.Paths.DatabasePath);var window=new MainWindow(db.Paths);
        try
        {
            ((ListBox)window.FindName("Navigation")).SelectedIndex=8;await window.CurrentPageLoad;var model=Assert.IsType<HistoricalSummaryViewModel>(window.ActiveEditor);model.Search="خریدار";
            model.OpenRecordCommand.Execute(model.Rows.Cast<HistoricalSummaryRow>().Single());await window.CurrentPageLoad;
            var detail=Assert.IsType<InvoiceDetailPresentation>(Assert.IsType<InvoiceDetailView>(((ContentControl)window.FindName("ModuleContent")).Content).DataContext);Assert.Single(detail.Items);Assert.Contains("SHA-256",detail.SourceDescription);Assert.Equal("1000",detail.Items[0].Gross);
            detail.BackCommand!.Execute(null);await window.CurrentPageLoad;Assert.Same(model,window.ActiveEditor);Assert.Equal("خریدار",model.Search);Assert.Equal(before,ExcelPilotFixture.Hash(db.Paths.DatabasePath));
        }
        finally {window.Close();}
    });
}
