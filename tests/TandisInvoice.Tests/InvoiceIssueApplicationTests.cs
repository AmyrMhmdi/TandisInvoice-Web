using System.Text.Json;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Tests;

public sealed class InvoiceIssueApplicationTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);
    private static string Json(InvoiceDocument document) => JsonSerializer.Serialize(document);
    private static InvoiceDocument Valid() => new()
    {
        Date = new(2026, 10, 16), TaxBasisPoints = 1000, SaleType = SaleType.Credit,
        ContractNumber = " DEMO contract ", Description = " DEMO description ", Notes = "DEMO notes",
        CompanySnapshotJson = """{"CompanyName":"outdated DEMO draft seller"}""",
        Customer = new()
        {
            CustomerId = 1, Name = "DEMO buyer snapshot", PersonType = "Natural",
            NationalIdentifier = "0012345678", EconomicNumber = "old economic",
            Province = "استان", County = "legacy county", City = "شهر",
            Address = "DEMO address", PostalCode = "0012345678", Phone = "021"
        },
        Items = [new()
        {
            ProductId = 7, ProductName = "DEMO item", ProductCode = "001", Sstid = "1234567890123",
            Unit = "عدد", QuantityMicros = 1234567, UnitPriceRials = 1000000, DiscountRials = 34567
        }]
    };

    [Fact]
    public void AutoIssueCapturesSellerBankAndPreservesFullBuyerDocumentAndAudit()
    {
        var repo = new MemoryRepository();
        var input = Valid();
        var original = Json(input);
        var issued = new InvoiceIssueApplication(repo).Issue(input, "2129", "DEMO actor", At);
        var expected = input with
        {
            Id = 1, Revision = 1, Status = InvoiceStatus.Issued, InvoiceNumber = "2129",
            BankAccountId = 8, CompanySnapshotJson = repo.Sellers[8].CompanySnapshotJson,
            Totals = new(1234567, 34567, 1200000, 120000, 1320000)
        };
        Assert.Equal(Json(expected), Json(issued));
        Assert.Equal(original, Json(input));
        Assert.Equal(2130, repo.Counter);
        var audit = Assert.Single(repo.Audits);
        Assert.Equal("InvoiceIssued", audit.Action);
        Assert.Equal("DEMO actor", audit.Actor);
        Assert.Equal(At, audit.At);
        Assert.Equal(Json(issued), Json(audit.Document));
        var baseline = Json(repo.Get(1));
        input.Customer.County = "changed caller";
        issued.Items[0].UnitPriceRials = 0;
        repo.Audits[0].Document.Customer.Name = "changed returned audit";
        Assert.Equal(baseline, Json(repo.Get(1)));
        Assert.Equal("legacy county", repo.Get(1).Customer.County);
        Assert.Equal("DEMO buyer snapshot", repo.Audits[0].Document.Customer.Name);
    }

    [Theory]
    [InlineData(2000L, 2129L)]
    [InlineData(2129L, 2130L)]
    [InlineData(5000L, 5001L)]
    public void ManualNumberUsesChosenValueWithoutMovingCounterBackwards(long number, long next)
    {
        var repo = new MemoryRepository();
        var issued = new InvoiceIssueApplication(repo).Issue(
            Valid() with { ProposedInvoiceNumber = number }, number.ToString(System.Globalization.CultureInfo.InvariantCulture), "DEMO", At);
        Assert.Equal(number.ToString(System.Globalization.CultureInfo.InvariantCulture), issued.InvoiceNumber);
        Assert.Equal(next, repo.Counter);
        Assert.Single(repo.Audits);
    }

    [Fact]
    public void AutoSkipsOnlyContiguousHistoricalNumbers()
    {
        var repo = new MemoryRepository();
        repo.Historical.UnionWith([2129, 2130, 5000]);
        var issued = new InvoiceIssueApplication(repo).Issue(Valid(), "2131", "DEMO", At);
        Assert.Equal("2131", issued.InvoiceNumber);
        Assert.Equal(2132, repo.Counter);
    }

    [Theory]
    [InlineData(InvoiceStatus.Draft)]
    [InlineData(InvoiceStatus.Issued)]
    [InlineData(InvoiceStatus.Cancelled)]
    public void AllApplicationStatusesReserveNormalizedLegacyNumbers(InvoiceStatus status)
    {
        var repo = new MemoryRepository();
        repo.Seed(Valid() with { Id = 9, Status = status, InvoiceNumber = "۰۰۰۲۰۰۰" });
        var previous = Json(repo.Get(9));
        Assert.Throws<DataValidationException>(() => new InvoiceIssueApplication(repo).Issue(
            Valid() with { ProposedInvoiceNumber = 2000 }, "2000", "DEMO", At));
        Assert.Equal(previous, Json(repo.Get(9)));
        Assert.Equal(1, repo.Count);
        Assert.Equal(2129, repo.Counter);
        Assert.Empty(repo.Audits);
    }

    [Fact]
    public void HistoricalNumberCannotBeReusedEvenByItsOwnLegacyDraft()
    {
        var repo = new MemoryRepository();
        repo.Historical.Add(2000);
        var app = new InvoiceIssueApplication(repo);
        Assert.Throws<DataValidationException>(() => app.Issue(Valid() with { ProposedInvoiceNumber = 2000 }, "2000", "DEMO", At));
        var legacy = Valid() with { Id = 4, InvoiceNumber = "۲۰۰۰" };
        repo.Seed(legacy);
        Assert.Throws<DataValidationException>(() => app.Issue(legacy, "۲۰۰۰", "DEMO", At));
        Assert.Equal(Json(legacy), Json(repo.Get(4)));
        Assert.Equal(2129, repo.Counter);
        Assert.Empty(repo.Audits);
    }

    [Fact]
    public void LegacyDraftKeepsOriginalNumberAndExistingDraftRevisionAdvancesTwice()
    {
        var repo = new MemoryRepository();
        var draft = Valid() with { Id = 4, Revision = 3, InvoiceNumber = "۰۰۲۰۰۰", ProposedInvoiceNumber = 5000 };
        repo.Seed(draft);
        var issued = new InvoiceIssueApplication(repo).Issue(draft, "۰۰۲۰۰۰", "DEMO", At);
        Assert.Equal(4, issued.Id);
        Assert.Equal(5, issued.Revision);
        Assert.Equal("۰۰۲۰۰۰", issued.InvoiceNumber);
        Assert.Equal(5000, issued.ProposedInvoiceNumber);
        Assert.Equal(2129, repo.Counter);
        Assert.Single(repo.Audits);
    }

    [Theory]
    [InlineData("buyer")]
    [InlineData("buyerName")]
    [InlineData("buyerIdentifier")]
    [InlineData("missingBuyer")]
    [InlineData("items")]
    [InlineData("product")]
    [InlineData("quantity")]
    [InlineData("discount")]
    [InlineData("overflow")]
    [InlineData("tax")]
    [InlineData("date")]
    [InlineData("sstid")]
    [InlineData("sellerJson")]
    [InlineData("id")]
    [InlineData("revision")]
    [InlineData("status")]
    [InlineData("unknownId")]
    [InlineData("zeroNumber")]
    [InlineData("maximumNumber")]
    [InlineData("authorization")]
    [InlineData("missingSeller")]
    [InlineData("missingBank")]
    [InlineData("confirmation")]
    public void InvalidIssueNeverChangesDocumentCounterOrAudit(string failure)
    {
        var repo = new MemoryRepository();
        var input = Valid();
        if (failure == "buyer") input.Customer.CustomerId = null;
        if (failure == "buyerName") input.Customer.Name = "";
        if (failure == "buyerIdentifier") input.Customer.NationalIdentifier = "123";
        if (failure == "missingBuyer") repo.CustomerIds.Clear();
        if (failure == "items") input.Items = [];
        if (failure == "product") input.Items[0].ProductId = null;
        if (failure == "quantity") input.Items[0].QuantityMicros = 0;
        if (failure == "discount") input.Items[0].DiscountRials = 2000000;
        if (failure == "overflow") input.Items[0].UnitPriceRials = long.MaxValue;
        if (failure == "tax") input.TaxBasisPoints = 10001;
        if (failure == "date") input.Date = DateOnly.MinValue;
        if (failure == "sstid") input.Items[0].Sstid = "bad";
        if (failure == "sellerJson") input.CompanySnapshotJson = "{";
        if (failure == "id") input.Id = -1;
        if (failure == "revision") input.Revision = -1;
        if (failure == "status") input.Status = InvoiceStatus.Issued;
        if (failure == "unknownId") input.Id = 99;
        if (failure == "zeroNumber") input.ProposedInvoiceNumber = 0;
        if (failure == "maximumNumber") input.ProposedInvoiceNumber = long.MaxValue;
        if (failure == "authorization") repo.Authorized = false;
        if (failure == "missingSeller") repo.CompanyAvailable = false;
        if (failure == "missingBank") input.BankAccountId = 999;
        var confirmed = failure == "confirmation" ? "2130" : "2129";
        Assert.Throws<DataValidationException>(() => new InvoiceIssueApplication(repo).Issue(input, confirmed, "DEMO", At));
        Assert.Equal(0, repo.Count);
        Assert.Equal(2129, repo.Counter);
        Assert.Empty(repo.Audits);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(2000L)]
    public void InvalidOrNonMonotonicCounterCannotIssue(long? counter)
    {
        var repo = new MemoryRepository { Counter = counter };
        repo.Seed(Valid() with { Id = 7, Status = InvoiceStatus.Cancelled, InvoiceNumber = "۲۰۰۰" });
        Assert.Throws<DataValidationException>(() => new InvoiceIssueApplication(repo).Issue(
            Valid() with { ProposedInvoiceNumber = 1000 }, "1000", "DEMO", At));
        Assert.Equal(counter, repo.Counter);
        Assert.Equal(1, repo.Count);
        Assert.Empty(repo.Audits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExhaustedAutomaticSequenceRollsBackWithoutOverflow(bool historical)
    {
        var repo = new MemoryRepository { Counter = long.MaxValue };
        if (historical) repo.Historical.Add(long.MaxValue);
        Assert.Throws<DataValidationException>(() => new InvoiceIssueApplication(repo).Issue(
            Valid(), long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture), "DEMO", At));
        Assert.Equal(long.MaxValue, repo.Counter);
        Assert.Equal(0, repo.Count);
        Assert.Empty(repo.Audits);
    }

    [Theory]
    [InlineData(InvoiceStatus.Draft, 2L)]
    [InlineData(InvoiceStatus.Issued, 3L)]
    [InlineData(InvoiceStatus.Cancelled, 3L)]
    public void StoredStatusAndRevisionAreAuthoritative(InvoiceStatus status, long revision)
    {
        var repo = new MemoryRepository();
        var stored = Valid() with { Id = 5, Revision = revision, Status = status };
        repo.Seed(stored);
        Assert.Throws<DataValidationException>(() => new InvoiceIssueApplication(repo).Issue(
            Valid() with { Id = 5, Revision = 3 }, "2129", "DEMO", At));
        Assert.Equal(Json(stored), Json(repo.Get(5)));
        Assert.Equal(2129, repo.Counter);
        Assert.Empty(repo.Audits);
    }

    [Theory]
    [InlineData("write")]
    [InlineData("audit")]
    [InlineData("counter")]
    [InlineData("commit")]
    public void AnyFailureRollsBackIssueCounterAuditAndIdentity(string point)
    {
        var repo = new MemoryRepository { FailAt = point };
        var app = new InvoiceIssueApplication(repo);
        Assert.Throws<InvalidOperationException>(() => app.Issue(Valid(), "2129", "DEMO", At));
        Assert.Equal(0, repo.Count);
        Assert.Equal(2129, repo.Counter);
        Assert.Empty(repo.Audits);
        repo.FailAt = null;
        var issued = app.Issue(Valid(), "2129", "DEMO", At);
        Assert.Equal(1, issued.Id);
        Assert.Equal("2129", issued.InvoiceNumber);
        Assert.Single(repo.Audits);
    }

    [Fact]
    public void FailedExistingDraftIssueKeepsFullDraftAndReplacementLink()
    {
        var repo = new MemoryRepository();
        var parent = Valid() with { Id = 8, Status = InvoiceStatus.Cancelled, InvoiceNumber = "2000" };
        repo.Seed(parent);
        var input = Valid() with { ReplacesInvoiceId = 8 };
        var app = new InvoiceIssueApplication(repo);
        repo.FailAt = "audit";
        Assert.Throws<InvalidOperationException>(() => app.Issue(input, "2129", "DEMO", At));
        Assert.Equal(1, repo.Count);
        Assert.Equal(Json(parent), Json(repo.Get(8)));
        var draft = input with { Id = 9, Revision = 4 };
        repo.Seed(draft);
        Assert.Throws<InvalidOperationException>(() => app.Issue(draft, "2129", "DEMO", At));
        Assert.Equal(Json(draft), Json(repo.Get(9)));
        repo.FailAt = null;
        Assert.Throws<DataValidationException>(() => app.Issue(draft with { ReplacesInvoiceId = null }, "2129", "DEMO", At));
        var issued = app.Issue(draft, "2129", "DEMO", At);
        Assert.Equal(6, issued.Revision);
        Assert.Equal(8, issued.ReplacesInvoiceId);
        Assert.Equal(Json(parent), Json(repo.Get(8)));
    }

    [Theory]
    [InlineData("sameDraft")]
    [InlineData("sameManual")]
    [InlineData("auto")]
    [InlineData("differentManual")]
    public async Task ConcurrentIssuanceIsSerializedWithAtomicAudits(string scenario)
    {
        var repo = new MemoryRepository();
        var app = new InvoiceIssueApplication(repo);
        var first = Valid() with { ProposedInvoiceNumber = 2000 };
        var second = Valid() with { ProposedInvoiceNumber = scenario == "sameManual" ? 2000 : 2001 };
        if (scenario == "auto") { first.ProposedInvoiceNumber = null; second.ProposedInvoiceNumber = null; }
        if (scenario == "sameDraft")
        {
            first.Id = 10; first.Revision = 4;
            second.Id = 10; second.Revision = 4;
            repo.Seed(first);
        }
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Attempt(InvoiceDocument value, string confirmed)
        {
            await start.Task;
            try { app.Issue(value, confirmed, "DEMO", At); return true; }
            catch (DataValidationException) { return false; }
        }
        var one = Task.Run(() => Attempt(first, scenario == "auto" ? "2129" : "2000"));
        var two = Task.Run(() => Attempt(second, scenario == "auto" ? "2129" : scenario == "sameManual" ? "2000" : "2001"));
        start.SetResult();
        var results = await Task.WhenAll(one, two);
        var winners = scenario == "differentManual" ? 2 : 1;
        Assert.Equal(winners, results.Count(success => success));
        Assert.Equal(winners, repo.Audits.Count);
        Assert.Equal(winners, repo.Count);
        Assert.Equal(scenario == "auto" ? 2130 : 2129, repo.Counter);
        Assert.Equal(winners, repo.Audits.Select(a => a.Document.InvoiceNumber).Distinct().Count());
        foreach (var audit in repo.Audits)
            Assert.Equal(Json(audit.Document), Json(repo.Get(audit.Document.Id)));
        if (scenario == "sameDraft") Assert.Equal(6, repo.Get(10).Revision);
    }

    [Fact]
    public void ZeroPriceIsValidAndExplicitBankOverridesDefaultWithoutRewritingPastSnapshots()
    {
        var repo = new MemoryRepository();
        var old = Valid() with { Id = 4, Status = InvoiceStatus.Issued, InvoiceNumber = "2000" };
        repo.Seed(old);
        var input = Valid() with { BankAccountId = 9 };
        input.Customer.NationalIdentifier = ""; // V1 does not require a nonempty identifier.
        input.Items[0].UnitPriceRials = 0;
        input.Items[0].DiscountRials = 0;
        var issued = new InvoiceIssueApplication(repo).Issue(input, "2129", "DEMO", At);
        Assert.Equal(InvoiceTotals.Zero, issued.Totals);
        Assert.Equal(9, issued.BankAccountId);
        Assert.Equal(repo.Sellers[9].CompanySnapshotJson, issued.CompanySnapshotJson);
        Assert.Equal(Json(old), Json(repo.Get(4)));
    }

    // All state below is synthetic and test-only. Copy-on-write commit is guarded by
    // one lock, including number reads, revision checks and seller/bank capture.
    private sealed class MemoryRepository : IInvoiceIssueRepository
    {
        private readonly object gate = new();
        private Dictionary<long, InvoiceDocument> documents = [];
        private List<InvoiceIssuedAudit> audits = [];
        public long? Counter { get; set; } = 2129;
        public HashSet<long> Historical { get; } = [];
        public HashSet<long> CustomerIds { get; } = [1];
        public bool Authorized { get; set; } = true;
        public bool CompanyAvailable { get; set; } = true;
        public string? FailAt { get; set; }
        public Dictionary<long, IssueSellerSnapshot> Sellers { get; } = new()
        {
            [8] = new(8, """{"CompanyName":"DEMO current seller","County":"legacy seller","BankName":"DEMO default bank","IBAN":"DEMO-8","CardNumber":"DEMO-08","BankInformation":"default snapshot"}"""),
            [9] = new(9, """{"CompanyName":"DEMO current seller","County":"legacy seller","BankName":"DEMO selected bank","IBAN":"DEMO-9","CardNumber":"DEMO-09","BankInformation":"selected snapshot"}""")
        };
        public int Count { get { lock (gate) return documents.Count; } }
        public InvoiceDocument Get(long id) { lock (gate) return DraftSaveApplication.Detach(documents[id]); }
        public void Seed(InvoiceDocument document) { lock (gate) documents[document.Id] = DraftSaveApplication.Detach(document); }
        public IReadOnlyList<InvoiceIssuedAudit> Audits
        {
            get { lock (gate) return audits.Select(a => a with { Document = DraftSaveApplication.Detach(a.Document) }).ToArray(); }
        }
        public T Atomic<T>(Func<IInvoiceIssueTransaction, T> operation)
        {
            lock (gate)
            {
                var staged = documents.ToDictionary(p => p.Key, p => DraftSaveApplication.Detach(p.Value));
                var stagedAudits = new List<InvoiceIssuedAudit>(audits);
                var tx = new Transaction(this, staged, stagedAudits, Counter);
                var result = operation(tx);
                if (FailAt == "commit") throw new InvalidOperationException("DEMO commit failure");
                documents = staged; audits = stagedAudits; Counter = tx.NextInvoiceNumber;
                return result;
            }
        }
        private sealed class Transaction(MemoryRepository owner, Dictionary<long, InvoiceDocument> staged,
            List<InvoiceIssuedAudit> stagedAudits, long? counter) : IInvoiceIssueTransaction
        {
            private long? next = counter;
            public long? NextInvoiceNumber
            {
                get => next;
                set { next = value; Fail("counter"); }
            }
            private void Fail(string point)
            {
                if (owner.FailAt == point) throw new InvalidOperationException("DEMO " + point + " failure");
            }
            public void EnsureIssuingAuthorized()
            {
                if (!owner.Authorized) throw new DataValidationException("DEMO issuance is not authorized.");
            }
            public InvoiceDocument? Read(long id) => staged.TryGetValue(id, out var value) ? DraftSaveApplication.Detach(value) : null;
            public IReadOnlyList<InvoiceNumberReservation> ReadNumberedInvoices() =>
                staged.Values.Where(d => d.InvoiceNumber is not null).Select(d => new InvoiceNumberReservation(d.Id, d.InvoiceNumber!)).ToArray();
            public IReadOnlySet<long> ReadHistoricalNumbers() => new HashSet<long>(owner.Historical);
            public bool CustomerExists(long id) => owner.CustomerIds.Contains(id);
            public IssueSellerSnapshot CaptureSellerAndBank(long? selectedBankId)
            {
                if (!owner.CompanyAvailable) throw new DataValidationException("DEMO seller missing.");
                return owner.Sellers.TryGetValue(selectedBankId ?? 8, out var seller)
                    ? seller : throw new DataValidationException("DEMO bank missing.");
            }
            public long AllocateDocumentId() => staged.Count == 0 ? 1 : checked(staged.Keys.Max() + 1);
            public void Write(InvoiceDocument document)
            {
                staged[document.Id] = DraftSaveApplication.Detach(document);
                Fail("write");
            }
            public void AppendAudit(InvoiceIssuedAudit audit)
            {
                stagedAudits.Add(audit with { Document = DraftSaveApplication.Detach(audit.Document) });
                Fail("audit");
            }
        }
    }
}
