using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.App.ViewModels;

namespace TandisInvoice.Tests;

public sealed class CancellationTests : IDisposable
{
    private readonly TestDatabase _db = new();
    private SqliteInvoiceStore Store => new(new SqliteConnectionFactory(_db.Paths));
    private InvoiceDocument Draft()
    {
        _db.Store.SaveCompanySettings(_db.Store.GetCompanySettings() with { CompanyName="Seller", NextInvoiceNumber=100, DefaultTaxBasisPoints=1000 });
        var buyer=_db.Store.SaveCustomer(new Customer { Name="Historical buyer", Address="Historical address" });
        var product=_db.Store.SaveProduct(new Product { Name="Historical product", Unit="عدد", DefaultUnitPriceMinor=101 });
        return new InvoiceDocument { Customer=CustomerSnapshot.From(buyer), TaxBasisPoints=1000, ContractNumber="Contract", Description="Description", Notes="Notes", SaleType=SaleType.Credit,
            Items=[new InvoiceLine { ProductId=product.Id, ProductName=product.Name, ProductCode="Code", Unit=product.Unit, UnitPriceRials=101, QuantityMicros=2500000, DiscountRials=3 }] };
    }
    private InvoiceDocument Issued() => Store.Issue(Draft(),"100");
    private InvoiceDocument Cancelled() { var issued=Issued(); return Store.Cancel(issued.Id,issued.Revision," ثبت اشتباه "); }

    [Fact]
    public void CancellationRetainsSnapshotsNumberAndCreatesHistoryAndAudit()
    {
        var issued=Issued(); var cancelled=Store.Cancel(issued.Id,issued.Revision," ثبت اشتباه "); var read=Store.Get(issued.Id);
        Assert.Equal(InvoiceStatus.Cancelled,read.Status); Assert.Equal("ثبت اشتباه",read.CancellationReason);
        Assert.Equal(Environment.UserName,read.CancelledBy); Assert.EndsWith("Z",read.CancelledAt!);
        Assert.Equal(cancelled.CancelledAt,read.CancelledAt); Assert.Equal(issued.InvoiceNumber,read.InvoiceNumber);
        Assert.Equal(issued.Customer,read.Customer); Assert.Equal(issued.CompanySnapshotJson,read.CompanySnapshotJson);
        Assert.Equal(issued.Totals,read.Totals); Assert.Equal(issued.Items[0].UnitPriceRials,read.Items[0].UnitPriceRials);
        Assert.Equal(101L,_db.Store.GetCompanySettings().NextInvoiceNumber);
        Assert.Equal(1L,_db.Scalar("SELECT count(*) FROM InvoiceStatusHistory WHERE PreviousStatus='Issued' AND NewStatus='Cancelled' AND Reason='ثبت اشتباه'"));
        Assert.Equal(1L,_db.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceCancelled'"));
        using var audit=System.Text.Json.JsonDocument.Parse((string)_db.Scalar("SELECT DetailsJson FROM AuditLogs WHERE Action='InvoiceCancelled'")!);
        Assert.Equal("ثبت اشتباه",audit.RootElement.GetProperty("CancellationReason").GetString());
        Assert.Single(Store.List()); Assert.Equal("باطل‌شده",Store.List()[0].StatusLabel);
        Assert.Throws<DataValidationException>(()=>Store.SaveDraft(read));
        Assert.Throws<SqliteException>(()=>_db.Scalar("DELETE FROM Invoices"));
        Assert.Throws<SqliteException>(()=>_db.Scalar("UPDATE InvoiceItems SET ProductNameSnapshot='Changed'"));
        Assert.Throws<SqliteException>(()=>_db.Scalar("UPDATE Invoices SET CancellationReason='Changed'"));
        Assert.Throws<SqliteException>(()=>_db.Scalar("UPDATE Invoices SET Status='Issued'"));
    }
    [Theory]
    [InlineData("")][InlineData(" \t\r\n")]
    public void ReasonIsRequiredAndFailureLeavesIssued(string reason)
    {
        var issued=Issued(); Assert.Throws<DataValidationException>(()=>Store.Cancel(issued.Id,issued.Revision,reason));
        Assert.Equal(InvoiceStatus.Issued,Store.Get(issued.Id).Status);
        Assert.Equal(0L,_db.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceCancelled'"));
    }
    [Fact]
    public void DraftStaleAndRepeatedCancellationAreRejected()
    {
        var draft=Store.SaveDraft(Draft()); Assert.Throws<DataValidationException>(()=>Store.Cancel(draft.Id,draft.Revision,"reason"));
        Assert.Throws<SqliteException>(()=>_db.Scalar("UPDATE Invoices SET Status='Cancelled',CancelledAt='now',CancelledBy='test',CancellationReason='reason'"));
        var issued=Store.Issue(draft,"100");
        Assert.Throws<DataValidationException>(()=>Store.Cancel(issued.Id,issued.Revision-1,"reason"));
        Store.Cancel(issued.Id,issued.Revision,"reason");
        Assert.Throws<DataValidationException>(()=>Store.Cancel(issued.Id,issued.Revision,"reason"));
        Assert.Equal(1L,_db.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceCancelled'"));
    }
    [Theory]
    [InlineData("AuditLogs","NEW.Action='InvoiceCancelled'")]
    [InlineData("InvoiceStatusHistory","NEW.NewStatus='Cancelled'")]
    public void LateCancellationFailureRollsBackEverythingAndAllowsRetry(string table,string condition)
    {
        var issued=Issued();
        _db.Scalar($"CREATE TRIGGER FailOperation BEFORE INSERT ON {table} WHEN {condition} BEGIN SELECT RAISE(ABORT,'Test failure'); END");
        Assert.Throws<SqliteException>(()=>Store.Cancel(issued.Id,issued.Revision,"reason"));
        var read=Store.Get(issued.Id); Assert.Equal(InvoiceStatus.Issued,read.Status); Assert.Null(read.CancelledAt);
        Assert.Equal(0L,_db.Scalar("SELECT count(*) FROM InvoiceStatusHistory WHERE NewStatus='Cancelled'"));
        Assert.Equal(0L,_db.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceCancelled'"));
        Assert.Equal(101L,_db.Store.GetCompanySettings().NextInvoiceNumber);
        _db.Scalar("DROP TRIGGER FailOperation"); Assert.Equal(InvoiceStatus.Cancelled,Store.Cancel(issued.Id,issued.Revision,"reason").Status);
    }
    [Fact]
    public void ReplacementCopiesSnapshotsAndPersistsRelationshipThroughSaveAndIssue()
    {
        var original=Cancelled();
        _db.Scalar("UPDATE Customers SET Name='Changed',IsActive=0; UPDATE Products SET Name='Changed',DefaultUnitPriceMinor=9000,IsActive=0");
        var draft=Store.CreateReplacement(original.Id);
        Assert.NotEqual(original.Id,draft.Id); Assert.Equal(InvoiceStatus.Draft,draft.Status);
        Assert.Null(draft.InvoiceNumber); Assert.Null(draft.ProposedInvoiceNumber); Assert.Null(draft.CancelledAt);
        Assert.Equal(original.Customer,draft.Customer); Assert.Equal(original.CompanySnapshotJson,draft.CompanySnapshotJson);
        Assert.Equal(original.Totals,draft.Totals); Assert.Equal(original.TaxBasisPoints,draft.TaxBasisPoints);
        Assert.Equal(original.Notes,draft.Notes); Assert.Equal(original.ContractNumber,draft.ContractNumber);
        Assert.Equal(original.Description,draft.Description); Assert.Equal(original.SaleType,draft.SaleType);
        Assert.Equal(original.Items[0] with { StoredAmounts=null },draft.Items[0] with { StoredAmounts=null });
        Assert.Equal(original.Id,draft.ReplacesInvoiceId); Assert.Equal(original.Id,draft.ReplacesInvoice!.Id);
        Assert.Equal(draft.Id,Assert.Single(Store.Get(original.Id).Replacements).Id);
        draft=Store.SaveDraft(draft with { Notes="Replacement note" });
        var read=Store.Get(draft.Id); Assert.Equal(original.Id,read.ReplacesInvoiceId); Assert.Equal("Replacement note",read.Notes);
        Assert.Throws<DataValidationException>(()=>Store.SaveDraft(read with { ReplacesInvoiceId=null }));
        Assert.Throws<SqliteException>(()=>_db.Scalar($"UPDATE Invoices SET ReplacesInvoiceId=NULL WHERE Id={draft.Id}"));
        Assert.Throws<DataValidationException>(()=>Store.PreviewIssue(read with { ProposedInvoiceNumber=100 }));
        Assert.Equal(101L,_db.Store.GetCompanySettings().NextInvoiceNumber);
        var issued=Store.Issue(read,"101"); Assert.Equal("101",issued.InvoiceNumber);
        Assert.Equal(original.Id,Store.Get(issued.Id).ReplacesInvoiceId);
        Assert.Equal("101",Assert.Single(Store.Get(original.Id).Replacements).InvoiceNumber);
        Assert.Equal(InvoiceStatus.Cancelled,Store.Get(original.Id).Status);
        Assert.Equal(102L,_db.Store.GetCompanySettings().NextInvoiceNumber);
    }
    [Fact]
    public void ReplacementRequiresCancelledParent()
    {
        var draft=Store.SaveDraft(Draft()); Assert.Throws<DataValidationException>(()=>Store.CreateReplacement(draft.Id));
        var issued=Store.Issue(draft,"100"); Assert.Throws<DataValidationException>(()=>Store.CreateReplacement(issued.Id));
        Assert.Throws<DataValidationException>(()=>Store.SaveDraft(draft with { Id=0,Revision=0,ReplacesInvoiceId=issued.Id }));
        Assert.Single(Store.List());
    }
    [Theory]
    [InlineData("AuditLogs","NEW.Action='ReplacementDraftCreated'")]
    [InlineData("InvoiceItems","1=1")]
    public void ReplacementFailureLeavesNoPartialDraftLinkOrNumberChange(string table,string condition)
    {
        var original=Cancelled();
        _db.Scalar($"CREATE TRIGGER FailReplacement BEFORE INSERT ON {table} WHEN {condition} BEGIN SELECT RAISE(ABORT,'Test failure'); END");
        Assert.Throws<SqliteException>(()=>Store.CreateReplacement(original.Id));
        Assert.Single(Store.List()); Assert.Empty(Store.Get(original.Id).Replacements);
        Assert.Equal(3L,_db.Scalar("SELECT count(*) FROM InvoiceStatusHistory"));
        Assert.Equal(0L,_db.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='ReplacementDraftCreated'"));
        Assert.Equal(101L,_db.Store.GetCompanySettings().NextInvoiceNumber);
        _db.Scalar("DROP TRIGGER FailReplacement"); Assert.Null(Store.CreateReplacement(original.Id).InvoiceNumber);
    }
    [Fact]
    public void CancellationViewModelIsReadOnlyAndNavigatesToReplacementAfterBusyEnds() => WpfTest.Run(async()=>
    {
        var issued=Issued(); InvoiceEditorViewModel? model=null; long? opened=null;
        model=new(_db.Store,Store,issued.Id,requestCancellation:_=>"reason",openInvoice:id=> { Assert.False(model!.IsBusy); opened=id; });
        await model.InitializeAsync(); Assert.True(model.CanCancel); Assert.False(model.CanCreateReplacement);
        await model.CancelInvoiceAsync(); Assert.False(model.IsError,model.Message); Assert.True(model.IsCancelled);
        Assert.True(model.IsReadOnly); Assert.False(model.CanEdit); Assert.False(model.CancelInvoiceCommand.CanExecute(null));
        Assert.Contains("reason",model.CancellationSummary);
        await model.CreateReplacementAsync(); Assert.NotNull(opened); Assert.True(model.HasReplacements);
        var replacement=new InvoiceEditorViewModel(_db.Store,Store,opened); await replacement.InitializeAsync();
        Assert.True(replacement.CanEdit); Assert.True(replacement.HasParent); Assert.False(replacement.CanCancel);
    });
    [Fact]
    public void DecliningCancellationPreservesInvoice() => WpfTest.Run(async()=>
    {
        var issued=Issued(); var model=new InvoiceEditorViewModel(_db.Store,Store,issued.Id,requestCancellation:_=>null);
        await model.InitializeAsync(); await model.CancelInvoiceAsync(); Assert.True(model.IsIssued); Assert.True(model.CanCancel);
        Assert.Equal(InvoiceStatus.Issued,Store.Get(issued.Id).Status);
    });
    [Fact]
    public async Task ConcurrentCancellationHasOneWinner()
    {
        var issued=Issued();
        var results=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>
        { try { Store.Cancel(issued.Id,issued.Revision,"reason"); return true; } catch (DataValidationException) { return false; } })));
        Assert.Single(results,result=>result);
        Assert.Equal(1L,_db.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceCancelled'"));
    }
    public void Dispose()=>_db.Dispose();
}
