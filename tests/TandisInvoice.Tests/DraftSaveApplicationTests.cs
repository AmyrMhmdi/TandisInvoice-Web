using System.Text.Json;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Tests;

public sealed class DraftSaveApplicationTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);
    private static InvoiceDocument Empty() => new() { Date = new(2026, 10, 16), TaxBasisPoints = 1000 };
    private static string Json(InvoiceDocument value) => JsonSerializer.Serialize(value);

    [Fact]
    public void IncompleteDraftDoesNotReserveNumbersAndAuditsOncePerSave()
    {
        var repo = new MemoryRepository();
        var app = new DraftSaveApplication(repo);
        var proposal = Empty() with { ProposedInvoiceNumber = 2129, CompanySnapshotJson = "" };
        var saved = app.SaveDraft(proposal, "DEMO", At);
        Assert.Equal(1, saved.Id);
        Assert.Equal(0, saved.Revision);
        Assert.Null(saved.InvoiceNumber);
        Assert.Equal(2129, saved.ProposedInvoiceNumber);
        Assert.Equal("{}", saved.CompanySnapshotJson);
        Assert.Equal(InvoiceTotals.Zero, saved.Totals);
        var audit = Assert.Single(repo.Audits);
        Assert.Equal("DraftSaved", audit.Action);
        Assert.Equal("DEMO", audit.Actor);
        Assert.Equal(At, audit.At);
        Assert.Equal(Json(saved), Json(audit.Document));
        var second = app.SaveDraft(proposal, "DEMO", At);
        Assert.Equal(2, second.Id);
        Assert.Null(second.InvoiceNumber);
        Assert.Equal(2129, second.ProposedInvoiceNumber);
    }

    [Fact]
    public void FullSnapshotsAndZeroNullSurviveWithoutAliasing()
    {
        var repo = new MemoryRepository();
        var app = new DraftSaveApplication(repo);
        var input = Empty() with
        {
            BankAccountId = 0, SaleType = SaleType.Credit, ContractNumber = " C ",
            Description = " D ", Notes = " N ",
            CompanySnapshotJson = """{"DEMO":true,"County":"legacy seller","zero":0,"missing":null}""",
            Customer = new()
            {
                CustomerId = null, Name = " DEMO ", PersonType = "Natural",
                NationalIdentifier = "0012345678", EconomicNumber = "123",
                PostalCode = "1234567890", Province = "استان", County = "legacy buyer",
                City = "شهر", Address = "نشانی", Phone = "021"
            },
            Items = [new()
            {
                ProductId = null, ProductName = "DEMO", ProductCode = "001",
                Sstid = "1234567890123", Unit = "عدد", QuantityMicros = 1234567,
                UnitPriceRials = 1000000, DiscountRials = 34567
            }]
        };
        var saved = app.SaveDraft(input, "DEMO", At);
        var expected = new InvoiceTotals(1234567, 34567, 1200000, 120000, 1320000);
        Assert.Equal(expected, saved.Totals);
        Assert.Equal(Json(input with { Id = 1, Totals = expected }), Json(saved));
        var updated = app.SaveDraft(saved with { Notes = "updated" }, "DEMO", At);
        Assert.Equal(1, updated.Revision);
        var baseline = Json(updated);
        input.Customer.Name = "changed input";
        saved.Customer.County = "changed return";
        updated.Items[0].UnitPriceRials = 99;
        repo.Get(1).Customer.Name = "changed read";
        repo.Audits[0].Document.Customer.County = "changed audit copy";
        Assert.Equal(baseline, Json(repo.Get(1)));
        Assert.Equal("legacy buyer", repo.Audits[0].Document.Customer.County);
        Assert.Equal(1, repo.Count);
    }

    [Theory]
    [InlineData("write")]
    [InlineData("audit")]
    [InlineData("commit")]
    public void FailureRollsBackDocumentAuditAndDraftIdentity(string failure)
    {
        var repo = new MemoryRepository { FailAt = failure };
        var app = new DraftSaveApplication(repo);
        Assert.Throws<InvalidOperationException>(() => app.SaveDraft(Empty(), "DEMO", At));
        Assert.Equal(0, repo.Count);
        Assert.Empty(repo.Audits);
        repo.FailAt = null;
        Assert.Equal(1, app.SaveDraft(Empty(), "DEMO", At).Id);
    }

    [Fact]
    public void FailedUpdatePreservesPreviousRevisionAndAudit()
    {
        var repo = new MemoryRepository();
        var app = new DraftSaveApplication(repo);
        var saved = app.SaveDraft(Empty(), "DEMO", At);
        repo.FailAt = "audit";
        Assert.Throws<InvalidOperationException>(() => app.SaveDraft(saved with { Notes = "lost" }, "DEMO", At));
        Assert.Equal(Json(saved), Json(repo.Get(saved.Id)));
        Assert.Single(repo.Audits);
    }

    [Fact]
    public async Task ConcurrentSameRevisionSavesHaveExactlyOneWinner()
    {
        var repo = new MemoryRepository();
        var app = new DraftSaveApplication(repo);
        var saved = app.SaveDraft(Empty(), "DEMO", At);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Attempt(string notes)
        {
            await start.Task;
            try { app.SaveDraft(saved with { Notes = notes }, "DEMO", At); return true; }
            catch (DataValidationException) { return false; }
        }
        var first = Task.Run(() => Attempt("first"));
        var second = Task.Run(() => Attempt("second"));
        start.SetResult();
        var results = await Task.WhenAll(first, second);
        Assert.Single(results, value => value);
        Assert.Single(results, value => !value);
        var current = repo.Get(saved.Id);
        Assert.Equal(1, current.Revision);
        Assert.Contains(current.Notes, new[] { "first", "second" });
        Assert.Equal(2, repo.Audits.Count);
        Assert.Equal(Json(current), Json(repo.Audits[1].Document));
    }

    [Theory]
    [InlineData(-1, 0, InvoiceStatus.Draft)]
    [InlineData(0, -1, InvoiceStatus.Draft)]
    [InlineData(0, 0, InvoiceStatus.Issued)]
    [InlineData(0, 0, InvoiceStatus.Cancelled)]
    [InlineData(99, 0, InvoiceStatus.Draft)]
    public void InvalidIdentityRevisionOrStatusCannotWrite(long id, long revision, InvoiceStatus status)
    {
        var repo = new MemoryRepository();
        Assert.Throws<DataValidationException>(() => new DraftSaveApplication(repo).SaveDraft(
            Empty() with { Id = id, Revision = revision, Status = status }, "DEMO", At));
        Assert.Equal(0, repo.Count);
        Assert.Empty(repo.Audits);
    }

    [Fact]
    public void StoredStateAndRevisionAreCheckedAndLegacyNumberIsPreserved()
    {
        var repo = new MemoryRepository();
        var app = new DraftSaveApplication(repo);
        foreach (var status in new[] { InvoiceStatus.Issued, InvoiceStatus.Cancelled })
        {
            repo.Seed(Empty() with { Id = 5, Status = status });
            Assert.Throws<DataValidationException>(() => app.SaveDraft(Empty() with { Id = 5 }, "DEMO", At));
            Assert.Equal(status, repo.Get(5).Status);
        }
        repo.Seed(Empty() with { Id = 5, Revision = 2, InvoiceNumber = "۲۰۰" });
        Assert.Throws<DataValidationException>(() => app.SaveDraft(Empty() with { Id = 5, Revision = 1 }, "DEMO", At));
        Assert.Empty(repo.Audits);
        var saved = app.SaveDraft(Empty() with { Id = 5, Revision = 2, InvoiceNumber = "999" }, "DEMO", At);
        Assert.Equal("۲۰۰", saved.InvoiceNumber);
        Assert.Equal(3, saved.Revision);
    }

    [Fact]
    public void ReplacementRequiresCancelledParentAndCannotChangeAfterSave()
    {
        var repo = new MemoryRepository();
        var app = new DraftSaveApplication(repo);
        var input = Empty() with { ReplacesInvoiceId = 10 };
        Assert.Throws<DataValidationException>(() => app.SaveDraft(input, "DEMO", At));
        repo.Seed(Empty() with { Id = 10, Status = InvoiceStatus.Issued });
        Assert.Throws<DataValidationException>(() => app.SaveDraft(input, "DEMO", At));
        repo.Seed(Empty() with { Id = 10, Status = InvoiceStatus.Cancelled });
        var saved = app.SaveDraft(input, "DEMO", At);
        Assert.Equal(10, saved.ReplacesInvoiceId);
        Assert.Throws<DataValidationException>(() => app.SaveDraft(saved with { ReplacesInvoiceId = null }, "DEMO", At));
        Assert.Single(repo.Audits);
    }

    [Theory]
    [InlineData("buyer")]
    [InlineData("seller")]
    [InlineData("number")]
    [InlineData("line")]
    [InlineData("sstid")]
    public void CoreOrDraftValidationFailureDoesNotWrite(string field)
    {
        var repo = new MemoryRepository();
        var input = Empty();
        if (field == "buyer") input.Customer = new() { PersonType = "Natural", NationalIdentifier = "123" };
        if (field == "seller") input.CompanySnapshotJson = "{";
        if (field == "number") input.ProposedInvoiceNumber = 0;
        if (field == "line") input.Items = [new() { ProductName = "DEMO", Unit = "عدد", QuantityMicros = 0 }];
        if (field == "sstid") input.Items = [new() { ProductName = "DEMO", Unit = "عدد", Sstid = "bad" }];
        Assert.Throws<DataValidationException>(() => new DraftSaveApplication(repo).SaveDraft(input, "DEMO", At));
        Assert.Equal(0, repo.Count);
        Assert.Empty(repo.Audits);
    }

    // Test-only copy-on-write transaction: no DB, filesystem or invoice sequence.
    private sealed class MemoryRepository : IDraftSaveRepository
    {
        private readonly object gate = new();
        private Dictionary<long, InvoiceDocument> documents = [];
        private List<DraftSavedAudit> audits = [];
        public string? FailAt { get; set; }
        public int Count { get { lock (gate) return documents.Count; } }
        public IReadOnlyList<DraftSavedAudit> Audits
        {
            get { lock (gate) return audits.Select(a => a with { Document = DraftSaveApplication.Detach(a.Document) }).ToArray(); }
        }
        public InvoiceDocument Get(long id) { lock (gate) return DraftSaveApplication.Detach(documents[id]); }
        public void Seed(InvoiceDocument value) { lock (gate) documents[value.Id] = DraftSaveApplication.Detach(value); }
        public T Atomic<T>(Func<IDraftSaveTransaction, T> operation)
        {
            lock (gate)
            {
                var staged = documents.ToDictionary(pair => pair.Key, pair => DraftSaveApplication.Detach(pair.Value));
                var events = new List<DraftSavedAudit>(audits);
                var result = operation(new Transaction(this, staged, events));
                if (FailAt == "commit") throw new InvalidOperationException("DEMO commit failure");
                documents = staged;
                audits = events;
                return result;
            }
        }
        private sealed class Transaction(MemoryRepository owner, Dictionary<long, InvoiceDocument> staged,
            List<DraftSavedAudit> events) : IDraftSaveTransaction
        {
            public InvoiceDocument? Read(long id) => staged.TryGetValue(id, out var value) ? DraftSaveApplication.Detach(value) : null;
            public long AllocateDraftId() => staged.Count == 0 ? 1 : checked(staged.Keys.Max() + 1);
            public void Write(InvoiceDocument document)
            {
                staged[document.Id] = DraftSaveApplication.Detach(document);
                if (owner.FailAt == "write") throw new InvalidOperationException("DEMO write failure");
            }
            public void AppendAudit(DraftSavedAudit audit)
            {
                events.Add(audit with { Document = DraftSaveApplication.Detach(audit.Document) });
                if (owner.FailAt == "audit") throw new InvalidOperationException("DEMO audit failure");
            }
        }
    }
}
