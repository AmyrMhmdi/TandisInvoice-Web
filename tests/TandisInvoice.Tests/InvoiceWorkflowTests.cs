using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoiceWorkflowTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private SqliteInvoiceStore Invoices => new(new SqliteConnectionFactory(_database.Paths));
    private InvoiceDocument Document()
    {
        var settings=_database.Store.GetCompanySettings() with { CompanyName="Company",NextInvoiceNumber=2129,DefaultTaxBasisPoints=1000 };
        _database.Store.SaveCompanySettings(settings);
        var customer=_database.Store.SaveCustomer(new Customer {Name="Buyer",Address="Master address"});
        var product=_database.Store.SaveProduct(new Product {Name="Product",Unit="متر مربع",DefaultUnitPriceMinor=6400000});
        return new InvoiceDocument
        {
            Date=new DateOnly(2026,10,16),Customer=CustomerSnapshot.From(customer),TaxBasisPoints=1000,ContractNumber="C-01",Description="Description",Notes="Notes",SaleType=SaleType.Credit,
            Items=[new InvoiceLine {ProductId=product.Id,ProductName=product.Name,Unit=product.Unit,UnitPriceRials=product.DefaultUnitPriceMinor,QuantityMicros=25500000,DiscountRials=200000}]
        };
    }

    [Fact]
    public void DraftHasNoNumberAndRepeatedSavesUpdateOneRecordAndReopenItems()
    {
        var saved=Invoices.SaveDraft(Document());
        Assert.Null(saved.InvoiceNumber);
        Assert.Equal(2129L,_database.Store.GetCompanySettings().NextInvoiceNumber);
        saved=Invoices.SaveDraft(saved with {Notes="Changed"});
        var reopened=Invoices.Get(saved.Id);
        Assert.Equal(saved.Id,reopened.Id);
        Assert.Equal("Changed",reopened.Notes);
        Assert.Equal("C-01",reopened.ContractNumber);
        Assert.Equal(SaleType.Credit,reopened.SaleType);
        Assert.Equal(25500000L,Assert.Single(reopened.Items).QuantityMicros);
        Assert.Single(Invoices.List());
        Assert.Equal(1L,_database.Scalar("SELECT count(*) FROM InvoiceItems"));
        Assert.Equal(2129L,_database.Store.GetCompanySettings().NextInvoiceNumber);
    }

    [Fact]
    public void DraftToIssuedAllocatesConfiguredNumberAndCreatesHistoryAuditAndPeriod()
    {
        var draft=Invoices.SaveDraft(Document());
        var preview=Invoices.PreviewIssue(draft);
        Assert.Equal("2129",preview.InvoiceNumber);
        var issued=Invoices.Issue(draft,preview.InvoiceNumber);
        Assert.Equal(InvoiceStatus.Issued,issued.Status);
        Assert.Equal("2129",issued.InvoiceNumber);
        Assert.Equal(2130L,_database.Store.GetCompanySettings().NextInvoiceNumber);
        Assert.Equal(2L,_database.Scalar("SELECT count(*) FROM InvoiceStatusHistory"));
        Assert.Equal(1L,_database.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceIssued'"));
        Assert.Equal(1405L,_database.Scalar("SELECT ReportingYear FROM Invoices"));
        Assert.Equal(3L,_database.Scalar("SELECT ReportingPeriod FROM Invoices"));
        Assert.Equal(issued.Totals,Invoices.Get(issued.Id).Totals);
        Assert.Throws<DataValidationException>(()=>Invoices.Issue(draft,"2129"));
        Assert.Throws<DataValidationException>(()=>Invoices.SaveDraft(issued));
        Assert.Throws<SqliteException>(()=>_database.Scalar("UPDATE Invoices SET Notes='Tamper'"));
    }

    [Theory]
    [InlineData("audit")][InlineData("advance")]
    public void AnyLateIssueFailureRollsBackItemsStatusHistoryAuditAndCounter(string failure)
    {
        var draft=Invoices.SaveDraft(Document());
        _database.Scalar(failure=="audit" ? """
            CREATE TRIGGER FailIssue BEFORE INSERT ON AuditLogs WHEN NEW.Action='InvoiceIssued'
            BEGIN SELECT RAISE(ABORT,'Simulated audit failure'); END;
            """ : """
            CREATE TRIGGER FailIssue BEFORE UPDATE OF NextInvoiceNumber ON CompanySettings WHEN NEW.NextInvoiceNumber<>OLD.NextInvoiceNumber
            BEGIN SELECT RAISE(ABORT,'Simulated sequence failure'); END;
            """);
        Assert.Throws<SqliteException>(()=>Invoices.Issue(draft,"2129"));
        var reopened=Invoices.Get(draft.Id);
        Assert.Equal(InvoiceStatus.Draft,reopened.Status);
        Assert.Null(reopened.InvoiceNumber);
        Assert.Equal(draft.Revision,reopened.Revision);
        Assert.Equal(1L,_database.Scalar("SELECT count(*) FROM InvoiceStatusHistory"));
        Assert.Equal(0L,_database.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceIssued'"));
        Assert.Equal(2129L,_database.Store.GetCompanySettings().NextInvoiceNumber);
        _database.Scalar("DROP TRIGGER FailIssue");
        Assert.Equal("2129",Invoices.Issue(reopened,"2129").InvoiceNumber);
    }

    [Fact]
    public void FailedNewIssueLeavesNoPartialInvoiceOrConsumedNumber()
    {
        var value=Document();
        var invalid=value with {Items=[value.Items[0] with {ProductId=999999}]};
        Assert.Throws<SqliteException>(()=>Invoices.Issue(invalid,"2129"));
        Assert.Empty(Invoices.List());
        Assert.Equal(0L,_database.Scalar("SELECT count(*) FROM InvoiceStatusHistory"));
        Assert.Equal(2129L,_database.Store.GetCompanySettings().NextInvoiceNumber);
        Assert.Equal("2129",Invoices.Issue(value,"2129").InvoiceNumber);
    }

    [Fact]
    public void CancelledNumbersAndNumericVariantsRemainConsumedAndDuplicatesAreRejected()
    {
        var value=Document();
        Invoices.Issue(value,"2129");
        _database.Scalar("UPDATE Invoices SET Status='Cancelled',CancelledAt='2026-10-16T12:00:00Z',CancellationReason='Test',CancelledBy='Test'");
        Assert.Throws<DataValidationException>(()=>_database.Store.SaveCompanySettings(_database.Store.GetCompanySettings() with {NextInvoiceNumber=2129}));
        _database.Scalar("UPDATE CompanySettings SET NextInvoiceNumber=2129");
        Assert.Throws<DataValidationException>(()=>Invoices.PreviewIssue(value));
        Assert.Throws<SqliteException>(()=>_database.Scalar("INSERT INTO Invoices (InvoiceNumber,CustomerNameSnapshot,InvoiceDate) VALUES ('2129','Duplicate','2026-10-16')"));
        Assert.Throws<SqliteException>(()=>_database.Scalar("DELETE FROM Invoices"));
        _database.Scalar("UPDATE CompanySettings SET NextInvoiceNumber=2130");
        Assert.Equal("2130",Invoices.Issue(value,"2130").InvoiceNumber);
    }

    [Fact]
    public void SnapshotsRetainInvoiceOnlyAddressPriceAndTaxAfterMasterChanges()
    {
        var value=Document();
        value.Customer.Address="Invoice-only address";
        value.Items=[value.Items[0] with {UnitPriceRials=7000000}];
        var issued=Invoices.Issue(value,"2129");
        var buyer=Assert.Single(_database.Store.SearchCustomers());
        var product=Assert.Single(_database.Store.SearchProducts());
        Assert.Equal("Master address",buyer.Address);
        Assert.Equal(6400000L,product.DefaultUnitPriceMinor);
        _database.Store.SaveCustomer(buyer with {Name="Changed buyer",Address="Changed address"});
        _database.Store.SaveProduct(product with {Name="Changed product",Unit="تن",DefaultUnitPriceMinor=1});
        _database.Store.SaveCompanySettings(_database.Store.GetCompanySettings() with {DefaultTaxBasisPoints=2000,CompanyName="Changed company"});
        var reopened=Invoices.Get(issued.Id);
        Assert.Equal("Buyer",reopened.Customer.Name);
        Assert.Equal("Invoice-only address",reopened.Customer.Address);
        Assert.Equal("Product",reopened.Items[0].ProductName);
        Assert.Equal("متر مربع",reopened.Items[0].Unit);
        Assert.Equal(7000000L,reopened.Items[0].UnitPriceRials);
        Assert.Equal(1000,reopened.TaxBasisPoints);
        Assert.Equal(issued.Totals,reopened.Totals);
        Assert.Contains("Company",reopened.CompanySnapshotJson);
        Assert.DoesNotContain("Changed company",reopened.CompanySnapshotJson);
    }

    [Fact]
    public void StaleDraftSaveAndStaleNumberConfirmationAreRejected()
    {
        var value=Document();
        var first=Invoices.SaveDraft(value);
        Invoices.SaveDraft(first with {Notes="Newer"});
        Assert.Throws<DataValidationException>(()=>Invoices.SaveDraft(first with {Notes="Lost update"}));
        Assert.Equal("Newer",Invoices.Get(first.Id).Notes);
        var preview=Invoices.PreviewIssue(value);
        _database.Store.SaveCompanySettings(_database.Store.GetCompanySettings() with {NextInvoiceNumber=2135});
        Assert.Throws<DataValidationException>(()=>Invoices.Issue(value,preview.InvoiceNumber));
        Assert.Equal(2135L,_database.Store.GetCompanySettings().NextInvoiceNumber);
    }

    [Fact]
    public async Task SimultaneousIssueAttemptsCannotAllocateTheSameNumber()
    {
        var value=Document();
        async Task<bool> Attempt() => await Task.Run(()=>
        {
            try { Invoices.Issue(value,"2129"); return true; }
            catch (DataValidationException) { return false; }
        });
        var results=await Task.WhenAll(Attempt(),Attempt());
        Assert.Single(results,result=>result);
        Assert.Single(Invoices.List());
        Assert.Equal(2130L,_database.Store.GetCompanySettings().NextInvoiceNumber);
    }

    [Fact]
    public void IssuingRequiresCustomerItemsAndConfiguredNumberButIncompleteEmptyDraftCanSave()
    {
        var empty=new InvoiceDocument();
        Assert.Null(Invoices.SaveDraft(empty).InvoiceNumber);
        Assert.Throws<DataValidationException>(()=>Invoices.PreviewIssue(empty));
        var value=Document();
        Assert.Throws<DataValidationException>(()=>Invoices.PreviewIssue(value with {Items=[]}));
        _database.Store.SaveCompanySettings(_database.Store.GetCompanySettings() with {NextInvoiceNumber=null});
        Assert.Throws<DataValidationException>(()=>Invoices.Issue(value,"2129"));
        Assert.Null(_database.Store.GetCompanySettings().NextInvoiceNumber);
    }

    [Theory]
    [InlineData(0L)][InlineData(-1L)]
    public void NextNumberMustBePositive(long number) => Assert.Throws<DataValidationException>(()=>
        _database.Store.SaveCompanySettings(new CompanySettings {CompanyName="Company",NextInvoiceNumber=number}));

    [Fact]
    public void LegacyDigitVariantsAreConsumedAndNumberedLegacyDraftsKeepTheirReservedNumber()
    {
        var value=Document();
        _database.Scalar("""
            INSERT INTO Invoices (InvoiceNumber,CustomerNameSnapshot,InvoiceDate) VALUES ('۰۰۰۲۱۲۸','Legacy','2026-10-16');
            """);
        Assert.Throws<DataValidationException>(()=>_database.Store.SaveCompanySettings(_database.Store.GetCompanySettings() with {NextInvoiceNumber=2128}));
        var legacy=value with {Id=1,Revision=0};
        var preview=Invoices.PreviewIssue(legacy);
        Assert.Equal("۰۰۰۲۱۲۸",preview.InvoiceNumber);
        Assert.Equal("۰۰۰۲۱۲۸",Invoices.Issue(legacy,preview.InvoiceNumber).InvoiceNumber);
        Assert.Equal(2129L,_database.Store.GetCompanySettings().NextInvoiceNumber);
        Assert.Equal("2129",Invoices.Issue(value,"2129").InvoiceNumber);
    }

    public void Dispose()=>_database.Dispose();
}
