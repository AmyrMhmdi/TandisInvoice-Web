using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
namespace TandisInvoice.Tests;

public sealed class Stage32NumberingTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private SqliteInvoiceStore Store => new(new SqliteConnectionFactory(_database.Paths));
    private InvoiceDocument Document(long? number)
    {
        if (_database.Store.GetCompanySettings().NextInvoiceNumber is null)
            _database.Store.SaveCompanySettings(new CompanySettings { CompanyName = "Company", NextInvoiceNumber = 2129 });
        var customer = _database.Store.SearchCustomers().FirstOrDefault() ?? _database.Store.SaveCustomer(new Customer { Name = "Buyer" });
        var product = _database.Store.SearchProducts().FirstOrDefault() ?? _database.Store.SaveProduct(new Product { Name = "Product", Unit = "عدد", DefaultUnitPriceMinor = 101 });
        return new() { ProposedInvoiceNumber = number, Customer = CustomerSnapshot.From(customer), Items = [new InvoiceLine
            { ProductId = product.Id, ProductName = product.Name, Unit = product.Unit, UnitPriceRials = 101 }] };
    }
    [Theory]
    [InlineData(2000L,2129L)] [InlineData(2129L,2130L)] [InlineData(5000L,5001L)]
    public void ManualNumberUsesChosenValueAndCounterNeverMovesBackwards(long number, long next)
    {
        var value = Document(number);
        var preview = Store.PreviewIssue(value); Assert.Equal(number.ToString(), preview.InvoiceNumber);
        var issued = Store.Issue(value, preview.InvoiceNumber);
        Assert.Equal(number.ToString(), issued.InvoiceNumber);
        Assert.Equal(next, _database.Store.GetCompanySettings().NextInvoiceNumber);
        Assert.Equal(101L, Store.Get(issued.Id).Totals.Final);
    }
    [Fact]
    public void DraftPersistsProposalWithoutReservingItOrConsumingCounter()
    {
        var first = Store.SaveDraft(Document(2000));
        var second = Store.SaveDraft(Document(2000));
        Assert.Null(first.InvoiceNumber); Assert.Null(second.InvoiceNumber);
        Assert.Equal(2000L, Store.Get(first.Id).ProposedInvoiceNumber);
        Assert.Equal(2129L, _database.Store.GetCompanySettings().NextInvoiceNumber);
        Store.Issue(second, "2000");
        Assert.Throws<DataValidationException>(() => Store.Issue(first, "2000"));
        Assert.Equal(InvoiceStatus.Draft, Store.Get(first.Id).Status);
        Assert.Equal(2129L, _database.Store.GetCompanySettings().NextInvoiceNumber);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void IssuedAndCancelledNumbersCannotBeReused(bool cancel)
    {
        var issued = Store.Issue(Document(2000), "2000");
        if (cancel) _database.Scalar($"UPDATE Invoices SET Status='Cancelled',CancelledAt='2026-10-17',CancellationReason='Test',CancelledBy='Tester' WHERE Id={issued.Id}");
        Assert.Throws<DataValidationException>(() => Store.PreviewIssue(Document(2000)));
        Assert.Throws<DataValidationException>(() => Store.Issue(Document(2000), "2000"));
        Assert.Single(Store.List()); Assert.Equal(2129L, _database.Store.GetCompanySettings().NextInvoiceNumber);
    }
    [Fact]
    public void LegacyDigitVariantsAlsoBlockManualDuplicates()
    {
        Document(null);
        _database.Scalar("INSERT INTO Invoices (InvoiceNumber,CustomerNameSnapshot,InvoiceDate) VALUES ('۰۰۰۲۰۰۰','Legacy','2026-10-17')");
        Assert.Throws<DataValidationException>(() => Store.PreviewIssue(Document(2000)));
    }
    [Theory]
    [InlineData(0L)] [InlineData(-1L)]
    public void NonPositiveProposalsCannotBeSavedOrIssued(long number)
    {
        Assert.Throws<DataValidationException>(() => Store.SaveDraft(Document(number)));
        Assert.Throws<DataValidationException>(() => Store.PreviewIssue(Document(number)));
        Assert.Empty(Store.List());
    }
    [Fact]
    public void LateCounterFailureRollsBackManualIssuanceAndKeepsDraftProposal()
    {
        var draft = Store.SaveDraft(Document(5000));
        _database.Scalar("CREATE TRIGGER RejectAdvance BEFORE UPDATE OF NextInvoiceNumber ON CompanySettings BEGIN SELECT RAISE(ABORT,'Failure'); END");
        Assert.Throws<SqliteException>(() => Store.Issue(draft, "5000"));
        var reopened = Store.Get(draft.Id);
        Assert.Equal(InvoiceStatus.Draft, reopened.Status); Assert.Null(reopened.InvoiceNumber);
        Assert.Equal(5000L, reopened.ProposedInvoiceNumber); Assert.Equal(draft.Revision, reopened.Revision);
        Assert.Equal(2129L, _database.Store.GetCompanySettings().NextInvoiceNumber);
        Assert.Equal(0L, _database.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceIssued'"));
        Assert.Equal(0L, _database.Scalar("SELECT count(*) FROM InvoiceStatusHistory WHERE NewStatus='Issued'"));
        _database.Scalar("DROP TRIGGER RejectAdvance"); Assert.Equal("5000", Store.Issue(draft, "5000").InvoiceNumber);
    }
    [Fact]
    public async Task ConcurrentManualNumberAttemptsHaveOnlyOneWinner()
    {
        var value = Document(2000);
        Task<bool> Attempt() => Task.Run(() => { try { Store.Issue(value, "2000"); return true; } catch (DataValidationException) { return false; } });
        var results = await Task.WhenAll(Attempt(), Attempt());
        Assert.Single(results, success => success); Assert.Single(Store.List());
        Assert.Equal(2129L, _database.Store.GetCompanySettings().NextInvoiceNumber);
    }
    [Fact]
    public async Task SameSavedDraftWithDifferentManualNumbersHasOnlyOneIssuance()
    {
        var draft = Store.SaveDraft(Document(2000));
        var first = Store.Get(draft.Id) with { ProposedInvoiceNumber = 2000 };
        var second = Store.Get(draft.Id) with { ProposedInvoiceNumber = 2001 };
        Assert.Equal("2000", Store.PreviewIssue(first).InvoiceNumber);
        Assert.Equal("2001", Store.PreviewIssue(second).InvoiceNumber);
        Assert.Equal(2129L, _database.Store.GetCompanySettings().NextInvoiceNumber);
        using var start = new Barrier(2);

        Task<(InvoiceDocument? Issued, DataValidationException? Error)> Attempt(
            InvoiceDocument proposal, string confirmedNumber) =>
            Task.Run<(InvoiceDocument? Issued, DataValidationException? Error)>(() =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(10)), "Both issuance attempts must reach the start barrier.");
                try { return (Store.Issue(proposal, confirmedNumber), null); }
                catch (DataValidationException error) { return (null, error); }
            });

        var results = await Task.WhenAll(Attempt(first, "2000"), Attempt(second, "2001"));
        var winner = Assert.Single(results, result => result.Issued is not null);
        var loser = Assert.Single(results, result => result.Error is not null);
        Assert.Null(winner.Error);
        Assert.Null(loser.Issued);
        Assert.IsType<DataValidationException>(loser.Error);
        var issued = Assert.IsType<InvoiceDocument>(winner.Issued);
        Assert.Equal(draft.Id, issued.Id);
        Assert.Contains(issued.InvoiceNumber, new[] { "2000", "2001" });
        var stored = Assert.Single(Store.List());
        Assert.Equal(draft.Id, stored.Id);
        Assert.Equal(InvoiceStatus.Issued, stored.Status);
        Assert.Equal(issued.InvoiceNumber, stored.InvoiceNumber);
        Assert.Equal(1L, _database.Scalar("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceIssued'"));
        Assert.Equal(1L, _database.Scalar("SELECT count(*) FROM InvoiceStatusHistory WHERE NewStatus='Issued'"));
        Assert.Equal(2129L, _database.Store.GetCompanySettings().NextInvoiceNumber);
    }
    [Fact]
    public void MaximumChosenNumberFailsWithoutConsumingAnything()
    {
        Assert.Throws<DataValidationException>(() => Store.Issue(Document(long.MaxValue), long.MaxValue.ToString()));
        Assert.Empty(Store.List()); Assert.Equal(2129L, _database.Store.GetCompanySettings().NextInvoiceNumber);
    }
    public void Dispose() => _database.Dispose();
}
