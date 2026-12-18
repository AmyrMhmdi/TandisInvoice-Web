using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Tests;

public sealed class UnifiedInvoiceViewerTests
{
    [Fact]
    public void ApplicationViewerUsesOnlySnapshotsStoredAmountsAndRialWords()
    {
        var document=new InvoiceDocument
        {
            InvoiceNumber="2129",Status=InvoiceStatus.Issued,
            CompanySnapshotJson=JsonSerializer.Serialize(new CompanySettings {CompanyName="فروشندهٔ زمان صدور",IBAN="IR000123",BankInformation="حساب اصلی"}),
            Customer=new() {Name="خریدار زمان صدور",NationalIdentifier="0000012345",County="شهرستان ثبت‌شده"},
            Items=[new() {ProductName="جدول بتنی",ProductCode="TB-50/01",Unit="عدد",QuantityMicros=1250000,UnitPriceRials=800,StoredAmounts=new(1000,0,1000,100,1100)}],
            Totals=new(1000,0,1000,100,1100),Notes="یادداشت اصلی"
        };
        var before=JsonSerializer.Serialize(document);var model=InvoiceDetailPresentation.FromDocument(document);
        Assert.Equal("1",model.Items[0].RowNumber);Assert.Equal("1.25",model.Items[0].Quantity);Assert.Equal("1,100 ریال",model.Items[0].Final);
        Assert.Equal("TB-50/01",model.Items[0].Code);Assert.Contains(model.BuyerFields,f=>f.Value=="0000012345" && f.IsLtr);
        Assert.Contains(model.BuyerFields,f=>f.Value=="شهرستان ثبت‌شده");Assert.Contains("IR000123",model.Banking);
        Assert.Contains("ریال",model.AmountWords);Assert.DoesNotContain("تومان",model.AmountWords);Assert.Equal(5,model.Totals.Count);
        Assert.Equal(before,JsonSerializer.Serialize(document));
    }

    [Fact]
    public void HistoricalViewerKeepsOriginalValuesAndSeparatesDiagnosticsAndBanking()
    {
        using var f=new DetailFixture();f.Edit(d=> {Value(d,"B16","TB-0001/A");Value(d,"P16","");Value(d,"K16","");});
        var before=ExcelPilotFixture.Hash(f.PathName);var summary=f.Source.Read();var parsed=f.Read();
        var model=InvoiceDetailPresentation.FromExtraction(summary.Rows[0],summary.Headers,parsed.Sheets.Single(),parsed);
        Assert.Equal("1",model.Items[0].RowNumber);Assert.Equal("TB-0001/A",model.Items[0].Code);Assert.Equal("1.25",model.Items[0].Quantity);
        Assert.Equal("1000",model.Items[0].Gross);Assert.Contains("ثبت نشده",model.Items[0].Discount);
        Assert.Contains(model.HeaderFields,f=>f.Label=="نرخ مالیات داخل برگه" && f.Value.Contains("ثبت نشده"));
        Assert.Contains("ناقص",model.Availability);Assert.Contains("P16",model.ItemsNotice);Assert.DoesNotContain("P16",model.Availability);
        Assert.Equal("یادداشت واقعی",model.Notes);Assert.Contains("بانک نمونه",model.Banking);Assert.Equal("مبلغ اصلی به حروف",model.AmountWords);
        Assert.Equal("1100",model.FinalAmount);Assert.Equal(4,model.Breakdown.Count);Assert.Equal(model.Totals.Take(4),model.Breakdown);
        Assert.Contains(model.SourceFields,f=>f.Label=="SHA-256" && f.IsLtr && f.Value==parsed.SourceSha256);
        Assert.Equal(before,ExcelPilotFixture.Hash(f.PathName));
    }

    [Fact]
    public void MissingHistoricalDetailsRemainExplicitWithoutInventingItemsOrSeller()
    {
        using var f=new SummaryFixture();var summary=f.Read();var row=summary.Rows[0];var model=InvoiceDetailPresentation.FromSummary(row,summary.Headers);
        Assert.Empty(model.Items);Assert.Contains("ثبت نشده",Assert.Single(model.SellerFields).Value);
        Assert.Contains("ثبت نشده",model.Banking);Assert.Contains("ثبت نشده",model.AmountWords);
        Assert.Contains(model.HeaderFields,f=>f.Label=="تاریخ" && f.Value==row.Cells[7]);
        Assert.Contains(row.Cells[4],model.StatusLabel);Assert.DoesNotContain("صادرشده",model.StatusLabel);
    }

    [Fact]
    public void ViewerKeepsElevenOriginalColumnsReadOnlyAndDiagnosticsCollapsed()=>WpfTest.Run(()=>
    {
        var view=new InvoiceDetailView(InvoiceDetailPresentation.FromDocument(new()));
        var grid=(DataGrid)view.FindName("DetailItems");
        var fields=grid.Columns.Cast<DataGridTextColumn>().Select(c=>Assert.IsType<Binding>(c.Binding).Path.Path).ToArray();
        Assert.Equal(new[]{"RowNumber","Code","Product","Quantity","Unit","Price","Gross","Discount","Net","Tax","Final"},fields);
        Assert.True(grid.IsReadOnly);Assert.False(grid.CanUserAddRows);Assert.False(grid.CanUserDeleteRows);Assert.False(grid.CanUserReorderColumns);
        Assert.Equal(FlowDirection.RightToLeft,grid.FlowDirection);Assert.False(((Expander)view.FindName("TechnicalDetails")).IsExpanded);
        Assert.Equal(FlowDirection.LeftToRight,grid.Columns.Cast<DataGridTextColumn>().Single(c=>((Binding)c.Binding).Path.Path=="Code").ElementStyle.Setters.OfType<Setter>().Single(s=>s.Property==FrameworkElement.FlowDirectionProperty).Value);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(InvoiceStatus.Draft)]
    [InlineData(InvoiceStatus.Issued)]
    [InlineData(InvoiceStatus.Cancelled)]
    public void FinalizedViewerReplacesDisabledEditorButDraftEditingStaysSeparate(InvoiceStatus status)=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();var store=new SqliteInvoiceStore(f.Factory);
        var document=NumberSafetyTests.Document(f,4001);
        document=status==InvoiceStatus.Draft ? store.SaveDraft(document) : store.Issue(document,"4001");
        if(status==InvoiceStatus.Cancelled)document=store.Cancel(document.Id,document.Revision,"آزمایش نمایش");
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);
        var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),store,document.Id);
        var view=new InvoiceEditorView(model);await model.InitializeAsync();
        Assert.False(model.IsError,model.Message);
        Assert.Equal(status==InvoiceStatus.Draft ? Visibility.Collapsed : Visibility.Visible,((InvoiceDetailView)view.FindName("FinalizedViewer")).Visibility);
        Assert.Equal(status==InvoiceStatus.Draft ? Visibility.Visible : Visibility.Collapsed,((StackPanel)view.FindName("DraftEditor")).Visibility);
        Assert.Equal(status==InvoiceStatus.Draft,model.SaveDraftCommand.CanExecute(null));
        Assert.Equal(status==InvoiceStatus.Issued,model.CancelInvoiceCommand.CanExecute(null));
        Assert.Equal(status==InvoiceStatus.Cancelled,model.CreateReplacementCommand.CanExecute(null));
        Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    });

    [Fact]
    public void LongDescriptionsAndLargeInvoicesHaveWrappingAndPixelScrolling()=>WpfTest.Run(async()=>
    {
        var text=string.Join(" ",Enumerable.Repeat("توضیحات بلند کالای بتنی",200));
        var model=InvoiceDetailPresentation.FromDocument(new() {Items=Enumerable.Range(0,100).Select(_=>new InvoiceLine {ProductName=text,ProductCode="TB-00001234/AB-56"}).ToArray()});
        var view=new InvoiceDetailView(model);view.Measure(new Size(1050,700));view.Arrange(new Rect(0,0,1050,700));view.UpdateLayout();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);view.UpdateLayout();
        var grid=(DataGrid)view.FindName("DetailItems");Assert.Equal(100,grid.Items.Count);Assert.True(double.IsNaN(grid.RowHeight));Assert.Equal(ScrollUnit.Pixel,VirtualizingPanel.GetScrollUnit(grid));
        var description=(DataGridTextColumn)grid.Columns[2];Assert.Equal(TextWrapping.Wrap,description.ElementStyle.Setters.OfType<Setter>().Single(s=>s.Property==TextBlock.TextWrappingProperty).Value);
        var firstRow=Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));var cellText=Assert.IsType<TextBlock>(description.GetCellContent(firstRow));Assert.Equal(text,cellText.Text);Assert.True(firstRow.ActualHeight>grid.MaxHeight,$"Row {firstRow.ActualHeight}; text {cellText.ActualWidth} x {cellText.ActualHeight}; column {description.ActualWidth}; grid {grid.ActualWidth}");
        var inner=Descendants(grid).OfType<ScrollViewer>().First();Assert.True(inner.ScrollableHeight>grid.MaxHeight);inner.ScrollToVerticalOffset(200);view.UpdateLayout();Assert.True(inner.VerticalOffset>0);
        Assert.True(((ScrollViewer)view.FindName("DetailScroll")).ScrollableHeight>0);
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for(var i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=System.Windows.Media.VisualTreeHelper.GetChild(parent,i);yield return child;
            foreach(var descendant in Descendants(child))yield return descendant;
        }
    }
}
