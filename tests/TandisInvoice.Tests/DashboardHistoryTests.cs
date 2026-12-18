using System.Text.Json;
using System.Windows.Controls;
using TandisInvoice.App;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class DashboardHistoryTests
{
    private static DashboardViewModel Dashboard(ImportFixture f)=>new(new SqliteInvoiceStore(f.Factory),()=>{},_=>{},false,new SqliteInvoiceSummaryReader(f.Factory));
    private static InvoiceDocument Issue(ImportFixture f,string number)
    {
        var masters=new SqliteMasterDataStore(f.Factory);var buyer=masters.SaveCustomer(new() {Name="خریدار آزمایشی"});
        var product=masters.SaveProduct(new() {Name="کالای آزمایشی",Unit="عدد",DefaultUnitPriceMinor=2000});
        return new SqliteInvoiceStore(f.Factory).Issue(new() {ProposedInvoiceNumber=long.Parse(number),Customer=CustomerSnapshot.From(buyer),TaxBasisPoints=1000,
            Items=[new() {ProductId=product.Id,ProductName=product.Name,Unit="عدد",QuantityMicros=1000000,UnitPriceRials=2000,DiscountRials=300}]},number);
    }
    private static void Import(ImportFixture f)
    {
        var store=new SqliteLegacyHistoryImportStore(f.Factory,f.Files);
        var result=store.Import(store.Prepare(f.Source.PathName));Assert.Equal(2,result.Imported);Assert.Equal(0,result.Errors);
    }
    [Theory]
    [InlineData(true,false)][InlineData(false,true)][InlineData(true,true)]
    public void PersistedHistoryAndApplicationInvoicesCountOnceWithOnlyValidSales(bool history,bool application)=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture(false);
        if(history)Import(f);
        var invoices=new SqliteInvoiceStore(f.Factory);invoices.SaveDraft(new());
        if(application){Issue(f,"4001");var cancelled=Issue(f,"4002");invoices.Cancel(cancelled.Id,cancelled.Revision,"ابطال آزمایشی");}
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);var model=Dashboard(f);await model.InitializeAsync();
        Assert.False(model.IsError,model.Message);Assert.Equal((history?2:0)+(application?2:0),model.RecordedCount);
        Assert.Equal((history?1100m:0)+(application?1870m:0),model.ValidSalesRials);
        Assert.Equal(application?1:0,model.IssuedCount);Assert.Equal(application?1:0,model.CancelledCount);Assert.Equal(1,model.DraftCount);
        Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
        var reopened=Dashboard(f);await reopened.InitializeAsync();Assert.Equal(model.RecordedCount,reopened.RecordedCount);Assert.Equal(model.ValidSalesRials,reopened.ValidSalesRials);
    });
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void OverlappingGlobalNumbersCountOnceAndConflictingSalesStayQuarantined(bool cancel)=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();f.Source.Edit(d=>ExcelXml.Value(d,"C2","۰۰۳۰۰۱"));Import(f);LegacySummaryConflict.Seed(f,"3001",cancel);
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);var model=Dashboard(f);await model.InitializeAsync();
        Assert.False(model.IsError,model.Message);Assert.Equal(2,model.RecordedCount);Assert.Equal(0m,model.ValidSalesRials);
        Assert.Equal(cancel?0:1,model.IssuedCount);Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    });
    [Fact]
    public void PreviewNeverAffectsDashboardAndConfirmedImportAndIssueRefreshOnNavigationAndRestart()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture(false);var window=new MainWindow(f.Paths,pilotFiles:f.Files);
        DashboardViewModel Current()=>Assert.IsType<DashboardViewModel>(((StackPanel)window.FindName("DashboardPanel")).DataContext);
        try
        {
            await window.CurrentPageLoad;Assert.Equal(0,Current().RecordedCount);
            var preview=new HistoricalSummaryViewModel(new HistoricalSummaryReader());await preview.OpenAsync(f.Source.PathName);
            Assert.False(preview.IsError,preview.Message);Assert.Equal(2,preview.Preview!.Rows.Count);
            await Current().InitializeAsync();Assert.Equal(0,Current().RecordedCount);Assert.Equal(0m,Current().ValidSalesRials);
            var navigation=(ListBox)window.FindName("Navigation");navigation.SelectedIndex=8;await window.CurrentPageLoad;
            Assert.IsType<HistoricalSummaryViewModel>(window.ActiveEditor);
            // The same explicit persistent service used by this page; no production confirmation dialog in tests.
            var import=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),summaries:new SqliteInvoiceSummaryReader(f.Factory),legacyImports:new SqliteLegacyHistoryImportStore(f.Factory,f.Files),confirmLegacy:_=>true);
            await import.ImportLegacyAsync(f.Source.PathName);Assert.False(import.IsError,import.Message);
            navigation.SelectedIndex=0;await window.CurrentPageLoad;Assert.Equal(2,Current().RecordedCount);Assert.Equal(1100m,Current().ValidSalesRials);
            navigation.SelectedIndex=1;await window.CurrentPageLoad;
            var issued=Issue(f,"4001");navigation.SelectedIndex=0;await window.CurrentPageLoad;
            Assert.Equal(3,Current().RecordedCount);Assert.Equal(1,Current().IssuedCount);Assert.Equal(2970m,Current().ValidSalesRials);
            Assert.Contains(Current().RecentInvoices,r=>r.Invoice.Id==issued.Id);
        }
        finally {await window.CurrentPageLoad;window.Close();}
        var reopened=new MainWindow(f.Paths,pilotFiles:f.Files);
        try {await reopened.CurrentPageLoad;var model=Assert.IsType<DashboardViewModel>(((StackPanel)reopened.FindName("DashboardPanel")).DataContext);Assert.Equal(3,model.RecordedCount);Assert.Equal(2970m,model.ValidSalesRials);}
        finally {await reopened.CurrentPageLoad;reopened.Close();}
    });
    [Fact]
    public void RevisionsUseOnlyCurrentPersistedAmounts()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var result=f.Corrections.Correct(f.Change(),"اصلاح آزمایشی",true);
        var history=JsonSerializer.Serialize(f.Corrections.History(result.Id));var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);
        var model=new DashboardViewModel(f.Invoices,()=>{},_=>{},false,new SqliteInvoiceSummaryReader(f.Factory));await model.InitializeAsync();
        Assert.False(model.IsError,model.Message);Assert.Equal(1,model.RecordedCount);Assert.Equal(1,model.IssuedCount);Assert.Equal(138m,model.ValidSalesRials);
        Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Equal(history,JsonSerializer.Serialize(f.Corrections.History(result.Id)));
    });
    private sealed class FixedSummary(HistoricalSummaryPreview data) : IInvoiceSummaryReader {public HistoricalSummaryPreview List()=>data;}
    [Fact]
    public void UnreliableAmountsStatusesAndPreviewRowsCannotInflateSales()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();Import(f);var rows=new SqliteInvoiceSummaryReader(f.Factory).List().Rows.ToList();
        HistoricalSummaryRow Row(long number,SummaryRecordSource source=SummaryRecordSource.Historical,string status="اعلام شده",long? net=1000,long? tax=100,long? total=1100)=>
            new() {ExcelRow=0,Cells=new string[12],Number=number,Source=source,Status=status,Net=net,Tax=tax,Total=total};
        rows.AddRange([Row(5001,status:""),Row(5002,status:"نامعلوم"),Row(5003,total:999),Row(5004,total:null),Row(5005,net:-1),Row(5006,source:SummaryRecordSource.WorkbookPreview)]);
        var invalid=Row(5007);invalid.Issues.Add(new(0,"K","خطای مبلغ"));rows.Add(invalid);
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);
        var model=new DashboardViewModel(new SqliteInvoiceStore(f.Factory),()=>{},_=>{},false,new FixedSummary(new(HistoricalSummaryReader.ExpectedHeaders,rows,[],0,0)));
        await model.InitializeAsync();Assert.False(model.IsError,model.Message);Assert.Equal(1100m,model.ValidSalesRials);Assert.Equal(8,model.RecordedCount);
        Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    });
}
