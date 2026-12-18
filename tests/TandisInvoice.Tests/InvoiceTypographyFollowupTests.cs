using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Xps.Packaging;
using TandisInvoice.App.Controls;
using TandisInvoice.App.Printing;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using Xunit.Abstractions;

namespace TandisInvoice.Tests;

public sealed class InvoiceTypographyFollowupTests(ITestOutputHelper output)
{
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T value)yield return value;
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static void Layout(FrameworkElement value)
    {value.Measure(new Size(1050,740));value.Arrange(new Rect(0,0,1050,740));value.UpdateLayout();}
    // Inspect the actual serialized GlyphTypeface, including template and glyph fallback.
    // No window, screen capture, input injection or printer submission is involved.
    private void VerifyGlyphs(string name,Visual visual,bool print=false)
    {
        var path=Path.Combine(Path.GetTempPath(),"TandisGlyph-"+Guid.NewGuid().ToString("N")+".xps");
        try
        {
            using(var xps=new XpsDocument(path,FileAccess.ReadWrite))XpsDocument.CreateXpsDocumentWriter(xps).Write(visual);
            using var read=new XpsDocument(path,FileAccess.Read);
            var paginator=read.GetFixedDocumentSequence().DocumentPaginator;
            var page=paginator.GetPage(0);var root=(FrameworkElement)page.Visual;
            root.Measure(page.Size);root.Arrange(new Rect(page.Size));root.UpdateLayout();
            var runs=Descendants<Glyphs>(root).Select(g=>(Text:g.UnicodeString ?? "",Fonts:g.ToGlyphRun()!.GlyphTypeface.FamilyNames.Values.ToArray())).ToArray();
            Assert.True(runs.Length>0,name+": no rendered glyphs");
            var expected=print ? (AppTypography.HasNazanin ? "Nazanin" : "Tahoma") : "Vazirmatn";
            foreach(var run in runs.Where(r=>r.Text.Any(c=>char.IsLetter(c) && c is >= '\u0600' and <= '\u06ff') || r.Text.Any(char.IsDigit) && r.Text.All(c=>char.IsDigit(c) || char.IsPunctuation(c) || char.IsWhiteSpace(c))))
                Assert.True(run.Fonts.Any(f=>f.Contains(expected,StringComparison.OrdinalIgnoreCase)),name+": "+run.Text+" resolved to "+string.Join(",",run.Fonts));
            output.WriteLine(name+": "+string.Join(" / ",runs.SelectMany(r=>r.Fonts).Distinct()));
        }
        finally {File.Delete(path);}
    }
    private static InvoiceDocument Invoice(int count)
    {
        var value=new InvoiceDocument {InvoiceNumber="100",Status=InvoiceStatus.Issued,TaxBasisPoints=1000,
            CompanySnapshotJson=JsonSerializer.Serialize(new CompanySettings {CompanyName="فروشنده",Address="نشانی فروشنده",Phone="02112345678"}),
            Customer=new() {Name="خریدار",Address="نشانی خریدار",Phone="02112345679"},
            Items=Enumerable.Range(1,count).Select(i=>new InvoiceLine {ProductName="قطعه بتنی",ProductCode="TB-"+i,Unit="عدد",UnitPriceRials=1000000}).ToArray()};
        value.Totals=InvoiceCalculator.Calculate(value);return value;
    }

    [Fact]
    public void ActualInvoiceStylesTemplatesCellsAndTotalsResolvePersianAndNumbersToVazirmatn()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var store=new TandisInvoice.Infrastructure.SqliteInvoiceStore(new(db.Paths));
        var vm=new InvoiceEditorViewModel(db.Store,store);var editor=new InvoiceEditorView(vm);await vm.InitializeAsync();
        ((TextBox)editor.FindName("ProposedNumberInput")).SetCurrentValue(TextBox.TextProperty,"100");
        Layout(editor);await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        VerifyGlyphs("new invoice number",(Visual)editor.FindName("ProposedNumberInput"));
        VerifyGlyphs("new invoice totals",(Visual)editor.FindName("EditorTotalsSection"));
        var detail=InvoiceDetailPresentation.FromDocument(Invoice(1));var viewer=new InvoiceDetailView(detail);Layout(viewer);
        var grid=(DataGrid)viewer.FindName("DetailItems");
        VerifyGlyphs("detail table headers and cells",grid);
        VerifyGlyphs("detail totals and words",(Visual)viewer.FindName("TotalsSection"));
        foreach(var column in grid.Columns.OfType<DataGridTextColumn>().Skip(5))
        {
            var cell=(TextBlock)column.GetCellContent(grid.Items[0]);
            Assert.DoesNotContain("ریال",cell.Text);Assert.DoesNotContain("ثبت نشده",cell.Text);
        }
        Assert.Equal("1,000,000 ریال",detail.Items[0].Price); // Raw/shared/print values remain untouched.
        var listModel=new InvoiceListViewModel(store,_=>{});
        listModel.Items.Add(new(1,InvoiceStatus.Issued,"100",new(2026,1,1),"خریدار",1100000));
        var list=new InvoiceListView(listModel);Layout(list);
        VerifyGlyphs("invoice list headers and cells",(Visual)list.FindName("InvoiceGrid"));
    });

    [Theory]
    [InlineData(1,1)][InlineData(13,3)]
    public void ActualPrintGlyphsAndPdfKeepExistingPagination(int count,int expected)=>WpfTest.Run(async()=>
    {
        var invoice=Invoice(count);var before=JsonSerializer.Serialize(invoice);
        var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));
        Assert.Equal(expected,layout.Pages.Count);Assert.InRange(layout.Pages[0].Pieces.Count(p=>p.Kind=="item"),1,6);
        VerifyGlyphs("print first page "+count,layout.Document.Pages[0].Child,true);
        if(count>1)VerifyGlyphs("print last page "+count,layout.Document.Pages[^1].Child,true);
        var directory=Environment.GetEnvironmentVariable("TANDIS_TYPOGRAPHY_PDF_QA");
        if(directory is not null)
        {
            Directory.CreateDirectory(directory);var path=Path.Combine(directory,count+"-items.pdf");
            await InvoicePdfExporter.SaveAsync(layout,path);
            Assert.Equal("%PDF-",System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path),0,5));
        }
        Assert.Equal(before,JsonSerializer.Serialize(invoice));
    });

    [Theory]
    [InlineData("1,234 ریال","1,234")][InlineData("۱۲۳٬۴۵۶","۱۲۳٬۴۵۶")]
    [InlineData("در سابقهٔ موجود ثبت نشده است.","در سابقهٔ موجود ثبت نشده است.")]
    public void CurrencyProjectionPreservesNumbersAndMissingWarnings(string raw,string expected)
        =>Assert.Equal(expected,new InvoiceScreenTextConverter().Convert(raw,typeof(string),"Amount",System.Globalization.CultureInfo.InvariantCulture));
}
