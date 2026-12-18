using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class CancellationCorrectionSafetyTests
{
    [Fact]
    public void DisplayedCancellationNeverOverwritesManualTaxStatusOrHistoricalCells()
    {
        var cells=Enumerable.Repeat("",12).ToArray();cells[4]="اعلام شده";
        var app=new HistoricalSummaryRow {ExcelRow=0,Cells=cells,Status="اعلام شده",Source=SummaryRecordSource.Application,LifecycleStatus=InvoiceStatus.Cancelled};
        Assert.Equal("باطل شده",app.Values[4]);Assert.Equal("باطل شده",app.TaxStatusDisplay);Assert.Equal("اعلام شده",app.Status);Assert.Equal("اعلام شده",app.Cells[4]);Assert.Contains("وضعیت مودیان: اعلام شده",app.RecordLabel);
        var historical=new HistoricalSummaryRow {ExcelRow=2,Cells=cells,Status="اعلام شده",Source=SummaryRecordSource.Historical,LifecycleStatus=InvoiceStatus.Cancelled};
        Assert.False(historical.Cancelled);Assert.Equal("اعلام شده",historical.Values[4]);
    }

    [Theory]
    [InlineData(null,false)]
    [InlineData("   ",false)]
    [InlineData("اصلاح سفارش خیالی",true)]
    public void DetailPageCancellationUsesExistingConfirmationAndReasonValidation(string? reason,bool cancelled)=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();var store=new SqliteInvoiceStore(f.Factory);var issued=store.Issue(NumberSafetyTests.Document(f,4001),"4001");var calls=0;
        var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),store,issued.Id,requestCancellation:document=> {calls++;Assert.Equal(issued.Id,document.Id);return reason;});
        var view=new InvoiceEditorView(model);await model.InitializeAsync();Assert.Same(model.CancelInvoiceCommand,((Button)view.FindName("CancelInvoiceButton")).Command);Assert.True(model.CancelInvoiceCommand.CanExecute(null));
        await model.CancelInvoiceAsync();Assert.Equal(1,calls);Assert.Equal(cancelled ? InvoiceStatus.Cancelled : InvoiceStatus.Issued,store.Get(issued.Id).Status);Assert.True(model.IsReadOnly);Assert.False(model.SaveDraftCommand.CanExecute(null));Assert.Equal(4002,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
        Assert.Equal(cancelled ? 1 : 0,f.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceCancelled'"));Assert.Equal(cancelled ? 1 : 0,f.Scalar("SELECT count(*) FROM InvoiceStatusHistory WHERE NewStatus='Cancelled'"));
        if(cancelled) {Assert.False(model.CancelInvoiceCommand.CanExecute(null));Assert.Throws<DataValidationException>(()=>store.Issue(NumberSafetyTests.Document(f,4001),"4001"));}
    });

    [Fact]
    public void CustomCancellationDialogRequiresReasonAndKeepsPrimaryActionOnRight()=>WpfTest.Run(()=>
    {
        var dialog=new ConfirmationDialog("ابطال داخلی", "تأیید ابطال",requireReason:true);
        try
        {
            var confirm=(Button)dialog.FindName("ConfirmButton");var cancel=(Button)dialog.FindName("CancelButton");Assert.Equal(1,Grid.GetColumn(confirm));Assert.Equal(0,Grid.GetColumn(cancel));
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.False(dialog.Confirmed);
            ((TextBox)dialog.FindName("ReasonInput")).Text=" علت آزمایشی ";confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.True(dialog.Confirmed);Assert.Equal("علت آزمایشی",dialog.Reason);
        }
        finally {dialog.Close();}
        return Task.CompletedTask;
    });

    [Fact]
    public void ReplacementActionOnlyPreparesNewLinkedUnnumberedDraftAndReservesOriginalNumber()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();var store=new SqliteInvoiceStore(f.Factory);var issued=store.Issue(NumberSafetyTests.Document(f,4001) with {Notes="یادداشت اصلی"},"4001");var original=store.Cancel(issued.Id,issued.Revision,"اصلاح سفارش");long? opened=null;
        var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),store,original.Id,openInvoice:id=>opened=id);var view=new InvoiceEditorView(model);await model.InitializeAsync();
        var button=(Button)view.FindName("PrepareReplacementButton");Assert.Contains("پیش‌نویس",(string)button.Content);Assert.Same(model.CreateReplacementCommand,button.Command);Assert.True(model.CanCreateReplacement);
        await model.CreateReplacementAsync();Assert.False(model.IsError,model.Message);Assert.NotNull(opened);var draft=store.Get(opened.Value);
        Assert.NotEqual(original.Id,draft.Id);Assert.Equal(InvoiceStatus.Draft,draft.Status);Assert.Null(draft.InvoiceNumber);Assert.Null(draft.ProposedInvoiceNumber);Assert.Null(draft.ExcelSync);Assert.Equal(original.Id,draft.ReplacesInvoiceId);Assert.Equal(original.Customer,draft.Customer);Assert.Equal(original.Notes,draft.Notes);Assert.Equal(original.CompanySnapshotJson,draft.CompanySnapshotJson);
        Assert.Equal(4002,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));Assert.Throws<DataValidationException>(()=>store.SaveDraft(original with {Notes="ویرایش مستقیم ممنوع"}));Assert.Throws<DataValidationException>(()=>store.Issue(draft with {ProposedInvoiceNumber=4001},"4001"));
        Assert.Equal(InvoiceStatus.Draft,store.Get(draft.Id).Status);Assert.Equal(InvoiceStatus.Cancelled,store.Get(original.Id).Status);Assert.Single(store.Get(original.Id).Replacements);Assert.Equal(0,f.Scalar("SELECT count(*) FROM ExcelSyncJobs"));
    });

    [Fact]
    public void ReloadedSummaryCancellationWorksWithQuickColumnAndSearchFiltersWithoutChangingHistory()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));var history=JsonSerializer.Serialize(f.Store.List().Rows);var store=new SqliteInvoiceStore(f.Factory);var issued=store.Issue(NumberSafetyTests.Document(f,4001),"4001");
        var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),f.Store,summaries:new SqliteInvoiceSummaryReader(f.Factory));await model.InitializeAsync();var before=model.Preview!.ValidTotal;model.Status="باطل شده";model.ApplyColumnFilter(2,from:"4001",to:"4001");model.Rows.SortDescriptions.Add(new("TaxStatusDisplay",ListSortDirection.Descending));Assert.Empty(model.Rows.Cast<HistoricalSummaryRow>());
        store.Cancel(issued.Id,issued.Revision,"آزمایش ابطال");await model.ReloadStoredKeepingFiltersAsync();model.Search="باطل شده";model.ApplyColumnFilter(4,exact:"باطل شده");
        var row=Assert.Single(model.Rows.Cast<HistoricalSummaryRow>());Assert.Equal(issued.Id,row.ApplicationInvoiceId);Assert.Equal("باطل شده",row.Values[4]);Assert.Empty(row.Status);Assert.Empty(row.Cells[4]);Assert.Contains("0 ریال",model.FilteredTotals);Assert.Single(model.Rows.SortDescriptions);Assert.Equal("باطل شده",model.Status);
        var view=new HistoricalSummaryView(model);Assert.Equal("TaxStatusDisplay",((DataGrid)view.FindName("SummaryGrid")).Columns[4].SortMemberPath);
        Assert.Equal(before-issued.Totals.Final,model.Preview!.ValidTotal);Assert.Equal(history,JsonSerializer.Serialize(f.Store.List().Rows));
    });

    [Fact]
    public void CancelAndPrepareReplacementNeverRewritePreviouslyExportedWorkbook()
    {
        using var f=new ExcelPilotFixture();var invoice=f.Issue();Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(invoice.Id).State);var excel=ExcelPilotFixture.Hash(f.Working);var sync=JsonSerializer.Serialize(f.Sync.Get(invoice.Id));
        var original=f.Invoices.Cancel(invoice.Id,invoice.Revision,"اصلاح آزمایشی");var draft=f.Invoices.CreateReplacement(original.Id);
        Assert.Equal(excel,ExcelPilotFixture.Hash(f.Working));Assert.Equal(sync,JsonSerializer.Serialize(f.Sync.Get(original.Id)));Assert.Null(draft.ExcelSync);Assert.Null(draft.InvoiceNumber);Assert.Throws<DataValidationException>(()=>f.Invoices.CheckNumber(draft with {ProposedInvoiceNumber=2129}));
    }
}
