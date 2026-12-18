using System.IO;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class SandboxDraftPersistenceTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
    private static InvoiceDocument Draft() => new()
    {
        Date = new(2026, 11, 14), Customer = new() { Name = "DEMO علی", County = "شهرستان تاریخی", EconomicNumber = "" },
        CompanySnapshotJson = "{\"County\":\"legacy\",\"BankName\":\"DEMO\"}",
        Notes = "یادداشت\0", ProposedInvoiceNumber = 77,
        ReplacesInvoice = new(7, "۰۰۷", InvoiceStatus.Cancelled),
        Replacements = [new(8, null, InvoiceStatus.Cancelled)],
        Items = [new() { ProductName = "کالای DEMO", Unit = "عدد", QuantityMicros = 1_000_000,
            UnitPriceRials = 9007199254740993, DiscountRials = 0 }]
    };
    private static DraftSaveApplication Application(ISandboxDraftStorage store) => new(new SandboxDraftRepository(store));
    private static SandboxDraftSaveApplication EndpointApplication(IIdempotentSandboxDraftStorage store) => new(store);
    private static HttpContext Context(InvoiceDocument? document = null, bool? draftWrites = true) => new DefaultHttpContext
    {
        RequestServices = new ServiceCollection().AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SandboxDraft:Enabled"] = "true", ["SandboxProducts:WritesEnabled"] = "true",
                ["SandboxDraft:WritesEnabled"] = draftWrites?.ToString()
            }).Build()).BuildServiceProvider(),
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "SERVER\\synthetic")], "OfflineTest")),
        Request = { Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(document is null ? "{" : DraftStorageJson.Encode(document))),
            Headers = { ["Idempotency-Key"] = Guid.NewGuid().ToString("D") } }
    };

    [Fact]
    public void SaveAndReopenPreserveSnapshotsOrderNullZeroAndLongAmounts()
    {
        var store = new MemoryStorage();
        var input = Draft();
        var saved = Application(store).SaveDraft(input, "server", At);
        var reopened = store.Atomic(tx => tx.Read(saved.Id))!;
        Assert.Equal(DraftStorageJson.Encode(saved), DraftStorageJson.Encode(reopened.Document));
        Assert.Equal("شهرستان تاریخی", reopened.Document.Customer.County);
        Assert.Equal(input.CompanySnapshotJson, reopened.Document.CompanySnapshotJson);
        Assert.Null(reopened.Document.Customer.CustomerId);
        Assert.Null(reopened.Document.Items[0].ProductId);
        Assert.Null(reopened.Document.Items[0].StoredAmounts);
        Assert.Equal(0, reopened.Document.Items[0].DiscountRials);
        Assert.Equal(9007199254740993, reopened.Document.Totals.Final);
        Assert.Contains("\"Final\":\"9007199254740993\"", DraftStorageJson.Encode(reopened.Document));
        Assert.Equal("IRR", reopened.Metadata.CurrencyCode);
        Assert.Equal(1, store.AuditCount);
        Assert.Equal(2000, store.NumberCounter);
        Assert.Null(saved.InvoiceNumber);
        Assert.Equal(0, input.Id);
    }

    [Fact]
    public void IncompleteDraftCanBeSavedAndReopened()
    {
        var store = new MemoryStorage();
        var saved = Application(store).SaveDraft(new() { Date = new(2026, 11, 14) }, "server", At);
        Assert.Empty(saved.Items);
        Assert.Equal(InvoiceTotals.Zero, saved.Totals);
        Assert.Equal(saved.Id, store.Atomic(tx => tx.Read(saved.Id))!.Document.Id);
    }

    [Fact]
    public void ExistingMetadataSurvivesDraftUpdate()
    {
        var store = new MemoryStorage();
        var saved = Application(store).SaveDraft(Draft(), "server", At);
        var first = store.Atomic(tx => tx.Read(saved.Id))!;
        var updated = Application(store).SaveDraft(saved with { Notes = "اصلاح DEMO" }, "server", At.AddDays(1));
        var second = store.Atomic(tx => tx.Read(saved.Id))!;
        Assert.Equal(first.Metadata.CreatedAt, second.Metadata.CreatedAt);
        Assert.Null(second.Metadata.IssuedAt);
        Assert.Null(second.Metadata.IssuedBy);
        Assert.NotEqual(first.Metadata.UpdatedAt, second.Metadata.UpdatedAt);
        Assert.Equal(first.Metadata.CurrencyCode, second.Metadata.CurrencyCode);
        Assert.Equal(1, updated.Revision);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void InvalidQuantityIsRejectedBeforeRepositoryTransaction(long quantity)
    {
        var store = new MemoryStorage();
        var input = Draft() with { Items = [new() { QuantityMicros = quantity }] };
        Assert.Throws<DataValidationException>(() => Application(store).SaveDraft(input, "server", At));
        Assert.Equal(0, store.Transactions);
        Assert.Equal(0, store.AuditCount);
    }

    [Fact]
    public void NonDraftAndMissingOrStaleIdentityAreRejected()
    {
        var store = new MemoryStorage();
        var app = Application(store);
        Assert.Throws<DataValidationException>(() => app.SaveDraft(Draft() with { Status = InvoiceStatus.Issued }, "server", At));
        Assert.Throws<DataValidationException>(() => app.SaveDraft(Draft() with { Id = 999 }, "server", At));
        var saved = app.SaveDraft(Draft(), "server", At);
        app.SaveDraft(saved, "server", At);
        Assert.Throws<DataValidationException>(() => app.SaveDraft(saved, "server", At));
        Assert.Equal(2, store.AuditCount);
    }

    [Fact]
    public async Task TwoConcurrentUpdatesAtSameRevisionHaveOneWinner()
    {
        var store = new MemoryStorage();
        var app = Application(store);
        var saved = app.SaveDraft(Draft(), "server", At);
        bool Attempt()
        {
            try { app.SaveDraft(saved, "server", At); return true; }
            catch (DataValidationException) { return false; }
        }
        var results = await Task.WhenAll(Task.Run(Attempt), Task.Run(Attempt));
        Assert.Single(results, success => success);
        Assert.Single(results, success => !success);
        Assert.Equal(2, store.AuditCount);
        Assert.Equal(1, store.Atomic(tx => tx.Read(saved.Id))!.Document.Revision);
    }

    [Fact]
    public void AuditFailureRollsBackDocumentAndIdAllocation()
    {
        var store = new MemoryStorage { FailAudit = true };
        Assert.Throws<InvalidOperationException>(() => Application(store).SaveDraft(Draft(), "server", At));
        Assert.Null(store.Atomic(tx => tx.Read(1)));
        Assert.Equal(0, store.AuditCount);
        store.FailAudit = false;
        Assert.Equal(1, Application(store).SaveDraft(Draft(), "server", At).Id);
    }

    [Fact]
    public void SqlAdapterDisabledDoesNotCreateConnection()
    {
        var count = 0;
        var store = new SandboxDraftSqlStore(() => { count++; throw new InvalidOperationException(); });
        Assert.Throws<InvalidOperationException>(() => store.Atomic(tx => tx.Read(1)));
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task EndpointAuthorizationPrecedesBodyAndStorage()
    {
        var store = new MemoryStorage();
        var denied = new Authorization(false);
        var result = await SandboxDraftApi.SaveAsync(Context(), denied, EndpointApplication(store), TimeProvider.System);
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        result = await SandboxDraftApi.ReopenAsync(1, Context(), denied, store);
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, store.Transactions);
    }

    [Fact]
    public async Task EndpointsSaveAndReopenUsingServerActorAndCore()
    {
        var store = new MemoryStorage();
        var result = await SandboxDraftApi.SaveAsync(Context(Draft()), new Authorization(true), EndpointApplication(store), TimeProvider.System);
        var saved = Assert.IsType<JsonHttpResult<InvoiceDocument>>(result).Value!;
        Assert.Equal(9007199254740993, saved.Totals.Final);
        Assert.Equal("SERVER\\synthetic", store.Actor);
        result = await SandboxDraftApi.ReopenAsync(saved.Id, Context(), new Authorization(true), store);
        Assert.Equal(DraftStorageJson.Encode(saved), DraftStorageJson.Encode(Assert.IsType<JsonHttpResult<InvoiceDocument>>(result).Value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task ProductWritesDoNotEnableDraftMutations(bool? draftWrites)
    {
        var store = new MemoryStorage();
        var context = Context(draftWrites: draftWrites); // Malformed body must never be read.
        var result = await SandboxDraftApi.SaveAsync(context, new Authorization(true), EndpointApplication(store), TimeProvider.System);
        Assert.Equal(503, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, store.Transactions);
        Assert.Equal(0, context.Request.Body.Position);

        var products = new ProductStore();
        result = await SandboxProductApi.List(context, new Authorization(true), products, true);
        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode ?? 200);
        context.Request.Body = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new ProductWriteRequest("AddUnit", Unit: "واحد DEMO"), SandboxDraftApi.WireJson));
        result = await SandboxProductApi.Write(context, new Authorization(true), products, true);
        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode ?? 200);
        Assert.Equal(1, products.Reads);
        Assert.Equal(1, products.Writes);
    }

    [Fact]
    public async Task DraftReadAndEditorRemainAvailableWithWritesDisabled()
    {
        var store = new MemoryStorage();
        var saved = Application(store).SaveDraft(Draft(), "server", At);
        var context = Context(draftWrites: false);
        var result = await SandboxDraftApi.ReopenAsync(saved.Id, context, new Authorization(true), store);
        Assert.Equal(DraftStorageJson.Encode(saved), DraftStorageJson.Encode(Assert.IsType<JsonHttpResult<InvoiceDocument>>(result).Value));
        result = await SandboxDraftApi.EditorAsync(saved.Id, context, new Authorization(true), store);
        Assert.Equal(saved.Id, Assert.IsType<JsonHttpResult<SandboxDraftApi.EditorDocument>>(result).Value!.Document.Id);
        Assert.Equal(1, store.AuditCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnonymousAccessDeniedRegardlessOfWriteGate(bool draftWrites)
    {
        var store = new MemoryStorage();
        var context = Context(Draft(), draftWrites);
        context.User = new ClaimsPrincipal(new ClaimsIdentity());
        var result = await SandboxDraftApi.SaveAsync(context, new Authorization(true), EndpointApplication(store), TimeProvider.System);
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        result = await SandboxDraftApi.ReopenAsync(1, context, new Authorization(true), store);
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        result = await SandboxDraftApi.EditorAsync(1, context, new Authorization(true), store);
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        var products = new ProductStore();
        result = await SandboxProductApi.List(context, new Authorization(false), products, true);
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        result = await SandboxProductApi.Write(context, new Authorization(false), products, true);
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, store.Transactions);
        Assert.Equal(0, products.Reads + products.Writes);
    }

    private sealed class ProductStore : ISandboxProductStore
    {
        public int Reads, Writes;
        public ProductCatalog Read() { Reads++; return new([], []); }
        public ProductWriteResult Write(Guid key, string actor, ProductWriteCommand command)
        { Writes++; return new(null, command.Unit, 1); }
    }

    [Fact]
    public async Task MalformedJsonAndInvalidCoreFieldsReturn400WithoutStorage()
    {
        var store = new MemoryStorage();
        var auth = new Authorization(true);
        var result = await SandboxDraftApi.SaveAsync(Context(), auth, EndpointApplication(store), TimeProvider.System);
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        var invalid = Draft() with { CompanySnapshotJson = "{" };
        result = await SandboxDraftApi.SaveAsync(Context(invalid), auth, EndpointApplication(store), TimeProvider.System);
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        result = await SandboxDraftApi.SaveAsync(Context(Draft() with { CompanySnapshotJson = null! }), auth, EndpointApplication(store), TimeProvider.System);
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, store.Transactions);
    }

    [Fact]
    public async Task DefaultHostPolicyDeniesEvenAuthenticatedClaims()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSandboxDrafts(new ConfigurationBuilder().Build(), new EnvironmentStub());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        Assert.False((await auth.AuthorizeAsync(Context().User, null, SandboxDraftApi.Policy)).Succeeded);
        var store = scope.ServiceProvider.GetRequiredService<ISandboxDraftStorage>();
        Assert.Throws<InvalidOperationException>(() => store.Atomic(tx => tx.Read(1)));
    }

    [Fact]
    public void ProductionOptInIsRejected()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["SandboxDraft:Enabled"] = "true", ["SandboxDraft:AllowedUserSids:0"] = "S-1-5-21-123" }).Build();
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddSandboxDrafts(configuration,
            new EnvironmentStub { EnvironmentName = "Production" }));
    }

    [Fact]
    public void LostCreateReplyRetriesOriginalResultWithoutSecondAuditOrId()
    {
        var store = new MemoryStorage { LoseResponse = true };
        var app = EndpointApplication(store);
        var key = Guid.NewGuid();
        Assert.Throws<TimeoutException>(() => app.SaveDraft(key, Draft(), "server", At));
        var replay = app.SaveDraft(key, Draft(), "server", At.AddDays(1));
        Assert.Equal(1, replay.Id);
        Assert.Equal(0, replay.Revision);
        Assert.Equal(1, store.AuditCount);
        store.LoseResponse = false;
        Assert.Equal(2, app.SaveDraft(Guid.NewGuid(), Draft(), "server", At).Id);
        Assert.Equal(2000, store.NumberCounter);
    }

    [Fact]
    public async Task ConcurrentSameKeyCreatesOneDraftAndReplaysSameResponse()
    {
        var store = new MemoryStorage();
        var app = EndpointApplication(store);
        var key = Guid.NewGuid();
        var results = await Task.WhenAll(Task.Run(() => app.SaveDraft(key, Draft(), "server", At)),
            Task.Run(() => app.SaveDraft(key, Draft(), "server", At)));
        Assert.Equal(DraftStorageJson.Encode(results[0]), DraftStorageJson.Encode(results[1]));
        Assert.Equal(1, results[0].Id);
        Assert.Equal(1, store.AuditCount);
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("یادداشت\0 ")]
    [InlineData("یادداشت\0\0")]
    public void SameKeyDifferentFullPayloadIsRejected(string notes)
    {
        var store = new MemoryStorage();
        var app = EndpointApplication(store);
        var key = Guid.NewGuid();
        app.SaveDraft(key, Draft(), "server", At);
        Assert.Throws<DraftRequestConflictException>(() => app.SaveDraft(key, Draft() with { Notes = notes }, "server", At));
        Assert.Equal(1, store.AuditCount);
    }

    [Fact]
    public void SameKeyDifferentActorIsRejected()
    {
        var store = new MemoryStorage();
        var app = EndpointApplication(store);
        var key = Guid.NewGuid();
        app.SaveDraft(key, Draft(), "server", At);
        Assert.Throws<DraftRequestConflictException>(() => app.SaveDraft(key, Draft(), "Server", At));
        Assert.Equal(1, store.AuditCount);
    }

    [Fact]
    public void FailedAuditDoesNotReserveKeyOrIdentity()
    {
        var store = new MemoryStorage { FailAudit = true };
        var app = EndpointApplication(store);
        var key = Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(() => app.SaveDraft(key, Draft(), "server", At));
        store.FailAudit = false;
        Assert.Equal(1, app.SaveDraft(key, Draft(), "server", At).Id);
        Assert.Equal(1, store.AuditCount);
    }

    [Fact]
    public void ReplayedOldResponseIsImmutableAfterLaterUpdate()
    {
        var store = new MemoryStorage();
        var app = EndpointApplication(store);
        var createKey = Guid.NewGuid();
        var created = app.SaveDraft(createKey, Draft(), "server", At);
        var update = created with { Notes = "updated" };
        var updateKey = Guid.NewGuid();
        var updated = app.SaveDraft(updateKey, update, "server", At);
        Assert.Equal(1, updated.Revision);
        Assert.Equal(0, app.SaveDraft(createKey, Draft(), "server", At).Revision);
        Assert.Equal(DraftStorageJson.Encode(updated), DraftStorageJson.Encode(app.SaveDraft(updateKey, update, "server", At)));
        Assert.Throws<DataValidationException>(() => app.SaveDraft(Guid.NewGuid(), update, "server", At));
        Assert.Equal(2, store.AuditCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-uuid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task MissingOrInvalidHttpKeyIsRejectedBeforeStorage(string key)
    {
        var store = new MemoryStorage();
        var context = Context(Draft());
        context.Request.Headers["Idempotency-Key"] = key;
        var result = await SandboxDraftApi.SaveAsync(context, new Authorization(true), EndpointApplication(store), TimeProvider.System);
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, store.Transactions);
    }

    [Fact]
    public async Task HttpKeyPayloadConflictReturns409()
    {
        var store = new MemoryStorage();
        var key = Guid.NewGuid().ToString("D");
        var first = Context(Draft()); first.Request.Headers["Idempotency-Key"] = key;
        var second = Context(Draft() with { Notes = "different" }); second.Request.Headers["Idempotency-Key"] = key;
        await SandboxDraftApi.SaveAsync(first, new Authorization(true), EndpointApplication(store), TimeProvider.System);
        var result = await SandboxDraftApi.SaveAsync(second, new Authorization(true), EndpointApplication(store), TimeProvider.System);
        Assert.Equal(409, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(1, store.AuditCount);
        Assert.Equal(key, second.Response.Headers["Idempotency-Key"].ToString());
    }

    [Fact]
    public async Task HttpUncertainCommitReturns503AndSameKeyRetryReplays200()
    {
        var store = new MemoryStorage { LoseResponse = true };
        var key = Guid.NewGuid().ToString("D");
        var first = Context(Draft()); first.Request.Headers["Idempotency-Key"] = key;
        var retry = Context(Draft()); retry.Request.Headers["Idempotency-Key"] = key;
        var result = await SandboxDraftApi.SaveAsync(first, new Authorization(true), EndpointApplication(store), TimeProvider.System);
        Assert.Equal(503, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        result = await SandboxDraftApi.SaveAsync(retry, new Authorization(true), EndpointApplication(store), TimeProvider.System);
        Assert.Equal(1, Assert.IsType<JsonHttpResult<InvoiceDocument>>(result).Value!.Id);
        Assert.Equal(1, store.AuditCount);
    }

    [Fact]
    public void EditorProjectionPreservesExactRawTextAndLegacySnapshot()
    {
        var source = Draft() with { Id = 1, Revision = 9, Items = [new() { ProductName = "DEMO",
            Unit = "عدد", QuantityMicros = 1234567, UnitPriceRials = 9007199254740993, DiscountRials = 0 }] };
        var editor = SandboxDraftApi.ToEditor(source);
        Assert.Same(source, editor.Document);
        Assert.Equal("1.234567", editor.Input.Items![0]!.QuantityText);
        Assert.Equal("9007199254740993", editor.Input.Items[0]!.UnitPriceText);
        Assert.Equal("0", editor.Input.Items[0]!.DiscountText);
        Assert.Null(editor.Input.Items[0]!.ProductId);
        Assert.Null(editor.Input.Customer!.CustomerId);
        Assert.Equal(source.Customer.County, editor.Input.Customer.County);
        Assert.Equal(source.CompanySnapshotJson, editor.Input.CompanySnapshotJson);
        Assert.Equal(source.Date, InvoiceDates.ParsePersian(editor.Input.DateText!));
    }

    [Fact]
    public async Task CamelCaseBrowserContractSavesAndStaleRevisionReturns409()
    {
        var store = new MemoryStorage();
        HttpContext Browser(InvoiceDocument value)
        {
            var context = Context();
            context.Request.Body = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, SandboxDraftApi.WireJson));
            return context;
        }
        var result = await SandboxDraftApi.SaveAsync(Browser(Draft()), new Authorization(true), EndpointApplication(store), TimeProvider.System);
        var saved = Assert.IsType<JsonHttpResult<InvoiceDocument>>(result).Value!;
        result = await SandboxDraftApi.SaveAsync(Browser(saved), new Authorization(true), EndpointApplication(store), TimeProvider.System);
        Assert.Equal(1, Assert.IsType<JsonHttpResult<InvoiceDocument>>(result).Value!.Revision);
        result = await SandboxDraftApi.SaveAsync(Browser(saved), new Authorization(true), EndpointApplication(store), TimeProvider.System);
        Assert.Equal(409, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(2, store.AuditCount);
    }

    private sealed class Authorization(bool allow) : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
        {
            Assert.Equal(SandboxDraftApi.Policy, policyName);
            return Task.FromResult(allow ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        }
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource,
            IEnumerable<IAuthorizationRequirement> requirements) => throw new NotSupportedException();
    }

    private sealed class EnvironmentStub : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "OfflineDraftTest";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    // Synthetic transaction fixture, not a runtime persistence implementation.
    private sealed class MemoryStorage : IIdempotentSandboxDraftStorage
    {
        private readonly object gate = new();
        private Dictionary<long, string> rows = [];
        private long next = 1;
        private readonly Dictionary<Guid, (string Actor, string Request, string Response)> requests = [];
        public bool LoseResponse { get; set; }
        public InvoiceDocument SaveOnce(Guid key, string actor, string request,
            Func<ISandboxDraftTransaction, InvoiceDocument> operation)
        {
            lock (gate)
            {
                if (requests.TryGetValue(key, out var previous))
                {
                    if (!string.Equals(actor, previous.Actor, StringComparison.Ordinal)
                        || !string.Equals(request, previous.Request, StringComparison.Ordinal)) throw new DraftRequestConflictException();
                    return System.Text.Json.JsonSerializer.Deserialize<InvoiceDocument>(previous.Response, DraftStorageJson.Options)!;
                }
                var result = Atomic(operation);
                requests.Add(key, (actor, request, DraftStorageJson.Encode(result)));
                if (LoseResponse) throw new TimeoutException("Synthetic reply lost AFTER commit.");
                return result;
            }
        }
        public bool FailAudit { get; set; }
        public int Transactions { get; private set; }
        public int AuditCount { get; private set; }
        public int NumberCounter => 2000;
        public string? Actor { get; private set; }
        public T Atomic<T>(Func<ISandboxDraftTransaction, T> operation)
        {
            lock (gate)
            {
                Transactions++;
                var session = new Session(this, new(rows), next);
                var result = operation(session);
                if (session.Pending is not null && !session.Audited) throw new InvalidOperationException("Missing audit.");
                rows = session.Rows; next = session.Next;
                if (session.Audited) { AuditCount++; Actor = session.Actor; }
                return result;
            }
        }
        private sealed class Session(MemoryStorage owner, Dictionary<long, string> rows, long next) : ISandboxDraftTransaction
        {
            public Dictionary<long, string> Rows { get; } = rows;
            public long Next { get; private set; } = next;
            public InvoiceDocument? Pending { get; private set; }
            public bool Audited { get; private set; }
            public string? Actor { get; private set; }
            public InvoicePersistenceDocument? Read(long id) => Rows.TryGetValue(id, out var value) ? DraftStorageJson.Decode(value) : null;
            public long AllocateId() => Next++;
            public void Write(InvoiceDocument document) => Pending = document;
            public void Audit(string actor, DateTimeOffset at, InvoiceDocument document)
            {
                if (owner.FailAudit) throw new InvalidOperationException("Synthetic audit failure.");
                var old = Read(document.Id);
                var time = at.ToString("O");
                var metadata = old is null ? new InvoiceHistoricalMetadata(document.Id, null, null, time, time, "IRR")
                    : old.Metadata with { UpdatedAt = time };
                var persistence = new InvoicePersistenceDocument(document, metadata,
                    document.Items.Select((_, i) => new InvoiceItemHistoricalMetadata(document.Id, i + 1, time, time)).ToArray());
                Rows[document.Id] = DraftStorageJson.Encode(InvoicePersistenceMapper.ToRows(persistence));
                Audited = true; Actor = actor;
            }
        }
    }
}
