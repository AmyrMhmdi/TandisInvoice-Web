using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class NumberSafetyTests
{
    private sealed class DeferredNumberStore(IInvoiceStore inner) : IInvoiceStore,IDisposable
    {
        internal long? BlockRevision;internal ManualResetEventSlim Entered {get;}=new();internal ManualResetEventSlim Release {get;}=new();
        public string CheckNumber(InvoiceDocument value)
        {
            if(value.Id>0 && value.Revision==BlockRevision) {Entered.Set();if(!Release.Wait(TimeSpan.FromSeconds(8)))throw new InvalidOperationException("Number test gate timed out.");}
            return inner.CheckNumber(value);
        }
        public IReadOnlyList<InvoiceListEntry> List()=>inner.List();public InvoiceDocument Get(long id)=>inner.Get(id);
        public InvoiceDocument SaveDraft(InvoiceDocument value)=>inner.SaveDraft(value);public IssuePreview PreviewIssue(InvoiceDocument value)=>inner.PreviewIssue(value);
        public InvoiceDocument Issue(InvoiceDocument value,string number)=>inner.Issue(value,number);public InvoiceDocument Cancel(long id,long revision,string reason)=>inner.Cancel(id,revision,reason);
        public InvoiceDocument CreateReplacement(long id)=>inner.CreateReplacement(id);
        public void Dispose() {Release.Set();Entered.Dispose();Release.Dispose();}
    }
    internal static InvoiceDocument Document(ImportFixture f,long? number)
    {
        var masters=new SqliteMasterDataStore(f.Factory);
        var c=masters.SearchCustomers().FirstOrDefault() ?? masters.SaveCustomer(new() {Name="خریدار آزمون ایمنی"});
        var p=masters.SearchProducts().FirstOrDefault() ?? masters.SaveProduct(new() {Name="جدول بتنی آزمون",Unit="عدد",DefaultUnitPriceMinor=2000});
        return new() {ProposedInvoiceNumber=number,Customer=CustomerSnapshot.From(c),Items=[new() {ProductId=p.Id,ProductName=p.Name,Unit=p.Unit,QuantityMicros=1000000,UnitPriceRials=2000}]};
    }
    [Theory]
    [InlineData(3001)][InlineData(3002)][InlineData(3053)]
    public void HistoricalIssuedAndCancelledNumbersBlockFieldPreviewAndFinalTransactionWithoutChangingDraft(long number)
    {
        using var f=new ImportFixture();if(number==3053)f.Source.Edit(d=>ExcelXml.Value(d,"C2","3053"));f.Store.Import(f.Store.Prepare(f.Source.PathName));var store=new SqliteInvoiceStore(f.Factory);var draft=store.SaveDraft(Document(f,number));
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);var saved=JsonSerializer.Serialize(store.Get(draft.Id));
        Assert.Contains("تاریخی",Assert.Throws<DataValidationException>(()=>store.CheckNumber(draft)).Message);
        Assert.Throws<DataValidationException>(()=>store.PreviewIssue(draft));Assert.Throws<DataValidationException>(()=>store.Issue(draft,number.ToString()));
        Assert.Equal(saved,JsonSerializer.Serialize(store.Get(draft.Id)));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Equal(3000,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
        Assert.Equal(0,f.Scalar("SELECT count(*) FROM ExcelSyncJobs"));Assert.Equal(0,f.Scalar("SELECT count(*) FROM InvoiceStatusHistory WHERE NewStatus='Issued'"));
    }
    [Fact]
    public void ImportAfterSuccessfulPreviewIsRecheckedInsideFinalTransaction()
    {
        using var f=new ImportFixture();var invoices=new SqliteInvoiceStore(f.Factory);var draft=invoices.SaveDraft(Document(f,3001));Assert.Equal("3001",invoices.PreviewIssue(draft).InvoiceNumber);
        Assert.Equal(2,f.Store.Import(f.Store.Prepare(f.Source.PathName)).Imported);var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);
        Assert.Throws<DataValidationException>(()=>invoices.Issue(draft,"3001"));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Equal(InvoiceStatus.Draft,invoices.Get(draft.Id).Status);Assert.Equal(draft.Revision,invoices.Get(draft.Id).Revision);
        Assert.Equal(0,f.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceIssued'"));
    }
    [Fact]
    public void AutomaticAllocationUsesFirstFreeNumberRatherThanHighestHistoricalNumber()
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));var store=new SqliteInvoiceStore(f.Factory);var value=Document(f,null);
        Assert.Equal("3000",store.CheckNumber(value));Assert.Equal("3000",store.PreviewIssue(value).InvoiceNumber);Assert.Equal(3000,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
        store.Issue(value,"3000");Assert.Equal("3003",store.CheckNumber(value));Assert.Equal(3001,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
        store.Issue(value,"3003");Assert.Equal(3004,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));store.Issue(value with {ProposedInvoiceNumber=2999},"2999");Assert.Equal(3004,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
    }
    [Fact]
    public void HighSyntheticHistoryDoesNotMoveFreeConfiguredCounterOrReserveDraftProposals()
    {
        using var f=new ImportFixture();f.Source.Edit(d=>ExcelXml.Value(d,"C2","999000"));f.Store.Import(f.Store.Prepare(f.Source.PathName));var store=new SqliteInvoiceStore(f.Factory);var value=Document(f,null);
        store.SaveDraft(value with {ProposedInvoiceNumber=3000});Assert.Equal("3000",store.CheckNumber(value));Assert.Equal(3000,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void ImmediateChecksAlsoReserveExistingApplicationNumbersAfterCancellation(bool cancel)
    {
        using var f=new ImportFixture();var store=new SqliteInvoiceStore(f.Factory);var value=Document(f,2999);var issued=store.Issue(value,"2999");
        if(cancel)store.Cancel(issued.Id,issued.Revision,"آزمایش شمارهٔ مصرف‌شده");
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);Assert.Throws<DataValidationException>(()=>store.CheckNumber(value));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    }
    [Fact]
    public void AutomaticNumberChangedByALateImportRequiresFreshConfirmationWithoutConsumingCounter()
    {
        using var f=new ImportFixture();var store=new SqliteInvoiceStore(f.Factory);var draft=store.SaveDraft(Document(f,null));Assert.Equal("3000",store.PreviewIssue(draft).InvoiceNumber);
        f.Source.Edit(d=>ExcelXml.Value(d,"C2","3000"));f.Store.Import(f.Store.Prepare(f.Source.PathName));
        Assert.Throws<DataValidationException>(()=>store.Issue(draft,"3000"));Assert.Equal(InvoiceStatus.Draft,store.Get(draft.Id).Status);Assert.Equal(3000,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));Assert.Equal("3001",store.CheckNumber(draft));
    }
    [Fact]
    public void PersianHistoricalNumberCanonicalizationAlsoBlocksReuse()
    {
        using var f=new ImportFixture();f.Source.Edit(d=>ExcelXml.Value(d,"C2","۰۰۳۰۰۱"));f.Store.Import(f.Store.Prepare(f.Source.PathName));var store=new SqliteInvoiceStore(f.Factory);
        Assert.Throws<DataValidationException>(()=>store.CheckNumber(Document(f,3001)));Assert.Equal("۰۰۳۰۰۱",f.Store.List().Rows[0].Cells[2]);
    }
    [Fact]
    public void LegacyReservedDraftCannotBypassHistoricalCheck()
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));var store=new SqliteInvoiceStore(f.Factory);var draft=store.SaveDraft(Document(f,3001));
        using(var db=f.Factory.OpenConnection())using(var q=db.CreateCommand()) {q.CommandText="UPDATE CompanySettings SET NextInvoiceNumber=4000; UPDATE Invoices SET InvoiceNumber='3001' WHERE Id=$id";q.Parameters.AddWithValue("$id",draft.Id);q.ExecuteNonQuery();}
        draft=store.Get(draft.Id);Assert.Throws<DataValidationException>(()=>store.CheckNumber(draft));Assert.Throws<DataValidationException>(()=>store.Issue(draft,"3001"));Assert.Equal(InvoiceStatus.Draft,store.Get(draft.Id).Status);
    }
    [Fact]
    public void LateFailureRollsBackSafeAutomaticNumberAndAllHistory()
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));var store=new SqliteInvoiceStore(f.Factory);var draft=store.SaveDraft(Document(f,null));
        using(var db=f.Factory.OpenConnection())using(var q=db.CreateCommand()) {q.CommandText="CREATE TRIGGER RejectNumberAdvance BEFORE UPDATE OF NextInvoiceNumber ON CompanySettings BEGIN SELECT RAISE(ABORT,'test'); END";q.ExecuteNonQuery();}
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);Assert.Throws<SqliteException>(()=>store.Issue(draft,"3000"));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Equal(InvoiceStatus.Draft,store.Get(draft.Id).Status);Assert.Null(store.Get(draft.Id).InvoiceNumber);
    }
    [Fact]
    public void HistoricalConflictIsRejectedBeforeEvenAcquiringExcelLockOrCreatingSyncJob()
    {
        using var f=new ImportFixture();Directory.CreateDirectory(Path.Combine(f.Root,"Reference"));File.Copy(ExcelPilotFixture.Reference,Path.Combine(f.Root,"Reference","فاکتور ها.xlsx"));
        var working=f.Files.CreateWorkingCopy("number-safety.xlsx");var sync=new ExcelSynchronization(f.Factory,f.Files);sync.Connect(working);
        f.Store.Import(f.Store.Prepare(f.Source.PathName));var store=new SqliteInvoiceStore(f.Factory,f.Files);var draft=store.SaveDraft(Document(f,3001));var before=ExcelPilotFixture.Hash(working);
        using(var locked=new FileStream(working,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Assert.Contains("تاریخی",Assert.Throws<DataValidationException>(()=>store.Issue(draft,"3001")).Message);
        Assert.Equal(before,ExcelPilotFixture.Hash(working));Assert.Equal(0,f.Scalar("SELECT count(*) FROM ExcelSyncJobs"));Assert.Equal(InvoiceStatus.Draft,store.Get(draft.Id).Status);
    }
    [Fact]
    public void ManualFieldChecksDoNotValidateUnrelatedFieldsAndConflictingProposalCanRemainDraft()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));var store=new SqliteInvoiceStore(f.Factory);var vm=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),store,confirmIssue:_=>throw new Exception("Conflict must not reach confirmation"));await vm.InitializeAsync();
        Assert.Equal("3000",vm.ProposedNumberText);vm.ProposedNumberText="۳۰۰۲";await vm.NumberValidationTask;Assert.Contains("تاریخی",vm.NumberValidationError);Assert.False(vm.CanIssue);Assert.False(vm.IsError);Assert.Null(vm.SelectedCustomer);
        await vm.SaveDraftAsync();Assert.False(vm.IsError,vm.Message);Assert.Equal(3002,store.Get(vm.InvoiceId).ProposedInvoiceNumber);Assert.Equal(InvoiceStatus.Draft,store.Get(vm.InvoiceId).Status);
        vm.ProposedNumberText="2999";await vm.NumberValidationTask;Assert.Empty(vm.NumberValidationError);Assert.True(vm.CanIssue);
        vm.ProposedNumberText="0";await vm.NumberValidationTask;Assert.NotEmpty(vm.NumberValidationError);Assert.False(vm.CanIssue);
    });
    [Fact]
    public void NumberCheckFromBeforeDraftSaveCannotOverwriteValidationOfTheNewRevision()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();var store=new SqliteInvoiceStore(f.Factory);var draft=store.SaveDraft(Document(f,2999));using var deferred=new DeferredNumberStore(store);
        var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),deferred,draft.Id);await model.InitializeAsync();
        deferred.BlockRevision=draft.Revision;model.ProposedNumberText="2998";var oldCheck=model.NumberValidationTask;
        try
        {
            Assert.True(await Task.Run(()=>deferred.Entered.Wait(TimeSpan.FromSeconds(5))));
            await model.SaveDraftAsync();Assert.False(model.IsError,model.Message);
            deferred.Release.Set();await oldCheck;
            Assert.Empty(model.NumberValidationError);Assert.False(model.IsNumberChecking);Assert.True(model.CanIssue);Assert.Equal(2998,store.Get(draft.Id).ProposedInvoiceNumber);
        }
        finally {deferred.Release.Set();await oldCheck;}
    });
}
