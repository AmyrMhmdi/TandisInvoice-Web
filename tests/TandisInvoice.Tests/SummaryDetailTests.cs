using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TandisInvoice.App;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class SummaryDetailTests
{
    [Fact]
    public void ReadOnlyDraftPresentationDoesNotClaimTheDraftWasIssued()
    {
        var detail=InvoiceDetailPresentation.FromDocument(new InvoiceDocument());Assert.Contains("پیش‌نویس",detail.SourceDescription);Assert.DoesNotContain("صادرشده",detail.SourceDescription);
    }
    [Fact]
    public void DoubleClickUsesExactRowIdentityAndIgnoresGridHeader()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));LegacySummaryConflict.Seed(f);HistoricalSummaryRow? opened=null;
        var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),f.Store,summaries:new SqliteInvoiceSummaryReader(f.Factory));model.RecordOpenRequested+=r=>opened=r;var view=new HistoricalSummaryView(model);await model.InitializeAsync();
        view.Measure(new Size(1000,700));view.Arrange(new Rect(0,0,1000,700));view.UpdateLayout();var grid=(DataGrid)view.FindName("SummaryGrid");
        foreach(var row in model.Rows.Cast<HistoricalSummaryRow>().Where(r=>r.Number==3001))
        {
            var source=grid.Columns[0].GetCellContent(row);Assert.NotNull(source);
            grid.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left) {RoutedEvent=Control.MouseDoubleClickEvent,Source=source});Assert.Same(row,opened);
        }
        opened=null;grid.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left) {RoutedEvent=Control.MouseDoubleClickEvent,Source=grid});Assert.Null(opened);
    });
    [Fact]
    public void HistoricalDetailsNeverInventItemsSellerNotesOrSignatures()
    {
        using var f=new SummaryFixture();var row=f.Read().Rows[0];var detail=InvoiceDetailPresentation.FromSummary(row,HistoricalSummaryReader.ExpectedHeaders);
        Assert.Equal(12,detail.SummaryFields.Count);Assert.Empty(detail.Items);Assert.Contains("فقط خلاصه",detail.ItemsNotice,StringComparison.Ordinal);Assert.Contains("ثبت نشده",detail.Seller);Assert.Contains("ثبت نشده",detail.Notes);Assert.Contains("ذخیره نشده",detail.Signatures);
        Assert.Equal(row.Cells[3],detail.Buyer);Assert.Contains(detail.Totals,t=>t.Value=="1,100 ریال");
        Assert.Equal("10%",detail.SummaryFields[11].Value);
    }
    [Fact]
    public void ApplicationDetailsUseFinalSnapshotsAndStoredLineAmounts()
    {
        using var f=new ImportFixture();var store=new SqliteInvoiceStore(f.Factory);var issued=store.Issue(NumberSafetyTests.Document(f,4001),"4001");var stored=store.Get(issued.Id);
        var detail=InvoiceDetailPresentation.FromDocument(stored,"selected application source");Assert.Single(detail.Items);Assert.Equal("2,000 ریال",detail.Items[0].Final);Assert.Contains("DEMO",detail.Seller);Assert.Contains(stored.Customer.Name,detail.Buyer);Assert.Contains("selected application source",detail.SourceDescription);
        stored.CompanySnapshotJson="{}";Assert.Contains("ثبت نشده",InvoiceDetailPresentation.FromDocument(stored).Seller);
    }
    [Fact]
    public void SourceSpecificNavigationAndBackPreserveFiltersAndReloadCurrentData()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));var current=LegacySummaryConflict.Seed(f);var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);var window=new MainWindow(f.Paths);
        try
        {
            ((ListBox)window.FindName("Navigation")).SelectedIndex=8;await window.CurrentPageLoad;
            var summary=Assert.IsType<HistoricalSummaryViewModel>(window.ActiveEditor);summary.ApplyColumnFilter(2,from:"3001",to:"3001");summary.Rows.SortDescriptions.Add(new("Number",ListSortDirection.Descending));
            var history=summary.Rows.Cast<HistoricalSummaryRow>().Single(r=>r.Source==SummaryRecordSource.Historical);summary.OpenRecordCommand.Execute(history);await window.CurrentPageLoad;
            var content=(ContentControl)window.FindName("ModuleContent");var detail=Assert.IsType<InvoiceDetailView>(content.Content);var presentation=Assert.IsType<InvoiceDetailPresentation>(detail.DataContext);Assert.Empty(presentation.Items);Assert.Contains("تعارض",presentation.SourceDescription);Assert.Contains("تعارض",presentation.Availability);Assert.Contains("تاریخی",presentation.Heading);
            presentation.BackCommand!.Execute(null);await window.CurrentPageLoad;Assert.Same(summary,window.ActiveEditor);Assert.True(summary.ColumnFilters[2].IsActive);Assert.Single(summary.Rows.SortDescriptions);
            var application=summary.Rows.Cast<HistoricalSummaryRow>().Single(r=>r.Source==SummaryRecordSource.Application);summary.OpenRecordCommand.Execute(application);await window.CurrentPageLoad;
            var editor=Assert.IsType<InvoiceEditorViewModel>(window.ActiveEditor);Assert.Equal(current.Id,editor.InvoiceId);Assert.True(editor.IsReadOnly);Assert.Single(editor.DetailPresentation.Items);Assert.Contains("تعارض",editor.DetailPresentation.SourceDescription);Assert.Contains("تعارض",editor.DetailPresentation.Availability);
            var applicationView=Assert.IsType<InvoiceEditorView>(content.Content);Assert.Equal(Visibility.Visible,((InvoiceDetailView)applicationView.FindName("FinalizedViewer")).Visibility);Assert.Equal(Visibility.Collapsed,((StackPanel)applicationView.FindName("DraftEditor")).Visibility);
            editor.BackCommand.Execute(null);await window.CurrentPageLoad;Assert.Same(summary,window.ActiveEditor);Assert.Equal(2,summary.Rows.Cast<HistoricalSummaryRow>().Count());Assert.Contains("0 ریال",summary.FilteredTotals);Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
        }
        finally {window.Close();}
    });
}
