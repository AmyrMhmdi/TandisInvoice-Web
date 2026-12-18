using System.ComponentModel;
using System.Text.Json;
using System.Windows.Controls;
using TandisInvoice.App;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class UnifiedSummaryTests
{
    private static InvoiceDocument Issue(ImportFixture f,string number="4001",bool cancel=false)
    {
        var masters=new SqliteMasterDataStore(f.Factory);var customer=masters.SaveCustomer(new() {Name="خریدار زمان صدور"});
        var product=masters.SaveProduct(new() {Name="جدول بتنی",Unit="عدد",DefaultUnitPriceMinor=2000});
        var invoice=new SqliteInvoiceStore(f.Factory).Issue(new() {ProposedInvoiceNumber=long.Parse(number,System.Globalization.CultureInfo.InvariantCulture),Customer=CustomerSnapshot.From(customer),Date=InvoiceDates.ParsePersian("1404/04/02"),ContractNumber="DEMO-84",Description="خلاصهٔ سفارش بتن",TaxBasisPoints=1000,
            Items=[new() {ProductId=product.Id,ProductName=product.Name,Unit="عدد",QuantityMicros=1000000,UnitPriceRials=2000,DiscountRials=300}]},number);
        return cancel ? new SqliteInvoiceStore(f.Factory).Cancel(invoice.Id,invoice.Revision,"آزمایش ابطال") : invoice;
    }
    [Fact]
    public void MixedProjectionMapsStoredSnapshotsAndAmountsWithNoInventedTaxStatusOrDrafts()
    {
        using var f=new ImportFixture();Assert.Equal(2,f.Store.Import(f.Store.Prepare(f.Source.PathName)).Imported);
        var invoice=Issue(f);var cancelled=Issue(f,"4002",true);var invoices=new SqliteInvoiceStore(f.Factory);invoices.SaveDraft(invoices.CreateReplacement(cancelled.Id));
        var result=new SqliteInvoiceSummaryReader(f.Factory).List();Assert.Equal(4,result.Rows.Count);Assert.Equal(2,result.Cancelled);Assert.Equal(2970m,result.ValidTotal);Assert.Equal(0,result.Duplicates);
        var row=result.Rows.Single(r=>r.ApplicationInvoiceId==invoice.Id);
        Assert.Equal(new[]{"1404","دوم","4001","خریدار زمان صدور","","DEMO-84","خلاصهٔ سفارش بتن","1404/04/02","1700","170","1870","0.1"},row.Cells);
        Assert.Equal(invoice.Totals.Net,row.Net);Assert.Equal(invoice.Totals.Tax,row.Tax);Assert.Equal(invoice.Totals.Final,row.Total);Assert.Equal(InvoiceStatus.Issued,row.LifecycleStatus);Assert.False(row.Cancelled);Assert.Equal("",row.Status);
        var original=result.Rows.Single(r=>r.Number==3001);Assert.Equal(SummaryRecordSource.Historical,original.Source);Assert.Null(original.ApplicationInvoiceId);Assert.Null(original.LifecycleStatus);Assert.Contains("بدون اقلام",original.SourceLabel);
        Assert.Equal("باطل شده",result.Rows.Single(r=>r.Number==3002).Status);
        var cancelledRow=result.Rows.Single(r=>r.Number==4002);Assert.True(cancelledRow.Cancelled);Assert.Empty(cancelledRow.Status);Assert.Contains("باطل‌شده",cancelledRow.RecordLabel);
        Assert.Equal(HistoricalSummaryReader.ExpectedHeaders,result.Headers);
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void SameNumberAfterHistoricalImportRetainsBothSourcesAndQuarantinesBothEvenIfCancelled(bool cancel)
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));LegacySummaryConflict.Seed(f,"3001",cancel);
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);var original=JsonSerializer.Serialize(f.Store.List().Rows.Select(r=>r.Cells));
        var result=new SqliteInvoiceSummaryReader(f.Factory).List();Assert.Equal(3,result.Rows.Count);Assert.Equal(2,result.Duplicates);Assert.Equal(0m,result.ValidTotal);
        var conflicts=result.Rows.Where(r=>r.Number==3001).ToArray();Assert.Equal(2,conflicts.Length);Assert.All(conflicts,r=> {Assert.False(r.Accepted);Assert.True(r.IsDuplicate);Assert.Contains("تعارض",r.Problem);});
        Assert.Contains(result.Issues,i=>i.Message.Contains("3001") && i.Message.Contains("برنامه") && i.Message.Contains("تاریخی"));
        Assert.Equal(original,JsonSerializer.Serialize(f.Store.List().Rows.Select(r=>r.Cells)));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
        Assert.Equal(2,f.Store.List().Accepted); // projection issues never leak back into persisted history
    }
    [Fact]
    public void ReadingDoesNotChangeInvoicesSyncJobsAuditCountersOrSourceAndSurvivesReopening()
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));Issue(f);
        var store=new SqliteInvoiceStore(f.Factory);var documents=JsonSerializer.Serialize(store.List().Select(i=>store.Get(i.Id)));var next=f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings");
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);var source=ExcelPilotFixture.Hash(f.Source.PathName);
        var first=new SqliteInvoiceSummaryReader(f.Factory).List();var reopened=new SqliteInvoiceSummaryReader(new(f.Paths)).List();
        Assert.Equal(3,reopened.Rows.Count);Assert.Equal(first.ValidTotal,reopened.ValidTotal);Assert.Equal(first.Rows.Select(r=>r.Cells),reopened.Rows.Select(r=>r.Cells));
        Assert.Equal(documents,JsonSerializer.Serialize(store.List().Select(i=>store.Get(i.Id))));Assert.Equal(next,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Equal(source,ExcelPilotFixture.Hash(f.Source.PathName));
    }
    [Fact]
    public void NoHistoricalExtensionOrSelectedWorkbookIsRequiredForCurrentInvoices()
    {
        using var f=new ImportFixture(false);var invoice=Issue(f);var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);
        var result=new SqliteInvoiceSummaryReader(f.Factory).List();var row=Assert.Single(result.Rows);Assert.Equal(invoice.Id,row.ApplicationInvoiceId);Assert.Equal(1870m,result.ValidTotal);
        Assert.False(HistoricalImportDemo.HasSchema(f.Factory));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    }
    [Fact]
    public void BlankApplicationFieldsStayBlankAndMasterChangesDoNotRewriteSummary()
    {
        using var f=new ImportFixture();var issued=Issue(f);var masters=new SqliteMasterDataStore(f.Factory);var customer=masters.SearchCustomers().Single();
        masters.SaveCustomer(customer with {Name="نام جدید"});
        var row=new SqliteInvoiceSummaryReader(f.Factory).List().Rows.Single();Assert.Equal(issued.Customer.Name,row.Cells[3]);
        var blank=new SqliteInvoiceStore(f.Factory).Issue(issued with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=4002,ContractNumber="",Description=""},"4002");
        row=new SqliteInvoiceSummaryReader(f.Factory).List().Rows.Single(r=>r.ApplicationInvoiceId==blank.Id);Assert.Equal("",row.Cells[4]);Assert.Equal("",row.Cells[5]);Assert.Equal("",row.Cells[6]);
    }
    [Fact]
    public void FiltersTotalsSortingAndTaxStatusStayIndependentFromLifecycle()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));Issue(f);Issue(f,"4002",true);
        var vm=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),f.Store,summaries:new SqliteInvoiceSummaryReader(f.Factory));await vm.InitializeAsync();
        var view=new HistoricalSummaryView(vm);var grid=(DataGrid)view.FindName("SummaryGrid");Assert.True(grid.IsReadOnly);Assert.Equal(12,grid.Columns.Count);Assert.False(vm.CanImport);Assert.Empty(vm.SourcePath);
        vm.Rows.SortDescriptions.Add(new("Number",ListSortDirection.Descending));Assert.Equal(4002,vm.Rows.Cast<HistoricalSummaryRow>().First().Number);Assert.Contains("2,970 ریال",vm.FilteredTotals);
        vm.Year="1404";vm.Period="دوم";vm.Search="خریدار";vm.ApplyColumnFilter(10,from:"1870",to:"1870");Assert.Equal(2,vm.Rows.Cast<HistoricalSummaryRow>().Count());Assert.Contains("1,870 ریال",vm.FilteredTotals);
        vm.ApplyColumnFilter(2,from:"4002",to:"4002");Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("0 ریال",vm.FilteredTotals);
        vm.ResetFilters();vm.Status="باطل شده";Assert.Equal(new long?[]{3002,4002},vm.Rows.Cast<HistoricalSummaryRow>().Select(r=>r.Number).Order().ToArray());Assert.Contains("0 ریال",vm.FilteredTotals);
        vm.ResetFilters();vm.ApplyColumnFilter(4,exact:"");Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("1,870 ریال",vm.FilteredTotals);
    });
    [Fact]
    public void ConflictWarningAndExclusionRemainEvenWhenOnlyOneSourceIsVisible()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));LegacySummaryConflict.Seed(f,"3001");
        var vm=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),f.Store,summaries:new SqliteInvoiceSummaryReader(f.Factory));await vm.InitializeAsync();Assert.Contains("2 رکورد",vm.ConflictNotice);
        vm.ApplyColumnFilter(8,from:"1700",to:"1700");Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("0 ریال",vm.FilteredTotals);Assert.NotEmpty(vm.ConflictNotice);
        vm.ResetFilters();vm.OnlyProblems=true;Assert.Equal(2,vm.Rows.Cast<HistoricalSummaryRow>().Count());Assert.Contains("0 ریال",vm.FilteredTotals);
    });
    [Fact]
    public void SidebarAutomaticallyLoadsBothSourcesWithoutChangingSqlite()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));Issue(f);var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);
        var window=new MainWindow(f.Paths);
        try {((ListBox)window.FindName("Navigation")).SelectedIndex=8;await window.CurrentPageLoad;var vm=Assert.IsType<HistoricalSummaryViewModel>(window.ActiveEditor);Assert.Equal(3,vm.Rows.Cast<HistoricalSummaryRow>().Count());Assert.Empty(vm.SourcePath);Assert.Contains("یکپارچه",vm.DataMode,StringComparison.Ordinal);Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));}
        finally {window.Close();}
    });
    [Fact]
    public void PendingAndCompletedExcelSynchronizationRemainActiveAndCancellationDoesNotRewriteExcel()
    {
        using var f=new ExcelPilotFixture();var invoice=f.Issue();var reader=new SqliteInvoiceSummaryReader(f.Connections);
        var database=ExcelPilotFixture.Hash(f.Db.Paths.DatabasePath);var workbook=ExcelPilotFixture.Hash(f.Working);var pending=JsonSerializer.Serialize(f.Sync.Get(invoice.Id));
        Assert.Equal(invoice.Totals.Final,Assert.Single(reader.List().Rows).Total);Assert.Equal(pending,JsonSerializer.Serialize(f.Sync.Get(invoice.Id)));
        Assert.Equal(database,ExcelPilotFixture.Hash(f.Db.Paths.DatabasePath));Assert.Equal(workbook,ExcelPilotFixture.Hash(f.Working));
        Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(invoice.Id).State);
        var completed=JsonSerializer.Serialize(f.Sync.Get(invoice.Id));workbook=ExcelPilotFixture.Hash(f.Working);
        f.Invoices.Cancel(invoice.Id,invoice.Revision,"آزمایش ابطال گزارش");var summary=reader.List();Assert.True(Assert.Single(summary.Rows).Cancelled);Assert.Equal(0m,summary.ValidTotal);
        Assert.Equal(completed,JsonSerializer.Serialize(f.Sync.Get(invoice.Id)));Assert.Equal(workbook,ExcelPilotFixture.Hash(f.Working));
    }
    [Fact]
    public void MixedSummaryCanBeReadInAnIsolatedNonIssuingRestore()
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));Issue(f);var expected=new SqliteInvoiceSummaryReader(f.Factory).List();
        var backup=f.Backups.Create();var restored=f.Backups.RestoreIsolated(backup.Directory);var paths=RestoreReview.OpenPaths(restored.RootDirectory);
        var before=ExcelPilotFixture.Hash(paths.DatabasePath);var actual=new SqliteInvoiceSummaryReader(new(paths)).List();
        Assert.Equal(expected.Rows.Count,actual.Rows.Count);Assert.Equal(expected.ValidTotal,actual.ValidTotal);Assert.Equal(expected.Cancelled,actual.Cancelled);Assert.Equal(before,ExcelPilotFixture.Hash(paths.DatabasePath));
        Assert.False(new SqliteHistoricalSummaryStore(new(paths)).CanImport);
    }
    [Fact]
    public void CanonicalDuplicateDetectionPreservesTheOriginalPersianNumber()
    {
        using var f=new ImportFixture();f.Source.Edit(d=>ExcelXml.Value(d,"C2","۰۰۳۰۰۱"));f.Store.Import(f.Store.Prepare(f.Source.PathName));LegacySummaryConflict.Seed(f,"3001");
        var result=new SqliteInvoiceSummaryReader(f.Factory).List();Assert.Equal(2,result.Duplicates);Assert.Equal(0m,result.ValidTotal);Assert.Equal("۰۰۳۰۰۱",result.Rows.Single(r=>r.Source==SummaryRecordSource.Historical && r.Number==3001).Cells[2]);
    }
}
