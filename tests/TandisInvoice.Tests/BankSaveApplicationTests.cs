using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class BankSaveApplicationTests
{
    private static BankSaveRequest Input(long? id = null, long revision = 0) =>
        new(id, revision, " بانک نمونه ", "", "", " توضیح DEMO ", false);

    private static ClaimsIdentity Identity(string name = "SERVER\\demo") =>
        new([new Claim(ClaimTypes.Name, name)], "OfflineTest");

    private static BankSaveApplication App(MemoryStore store, bool allowed = true,
        ClaimsPrincipal? principal = null) => new(store, new Authorization(allowed),
            new HttpContextAccessor { HttpContext = new DefaultHttpContext
            { User = principal ?? new ClaimsPrincipal(Identity()) } });

    [Fact]
    public async Task NormalizesUsingCoreWithoutMutatingInputAndUsesServerActor()
    {
        var store = new MemoryStore();
        var input = Input() with { CardNumber = "۶۰۳۷۹۹۱۲۳۴۵۶۷۸۹۰" };
        var saved = await App(store).SaveAsync(input);
        Assert.Equal("بانک نمونه", saved.BankName);
        Assert.Equal("6037991234567890", saved.CardNumber);
        Assert.Equal("توضیح DEMO", saved.Information);
        Assert.Equal(" بانک نمونه ", input.BankName);
        Assert.Equal("SERVER\\demo", store.Actor);
        Assert.Null(typeof(BankSaveRequest).GetProperty("Actor"));
        Assert.Equal(1, store.Calls);
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("بانک", "IR12", "")]
    [InlineData("بانک", "", "123")]
    public async Task InvalidCoreFieldsNeverReachStorage(string name, string iban, string card)
    {
        var store = new MemoryStore();
        await Assert.ThrowsAsync<DataValidationException>(() => App(store).SaveAsync(
            Input() with { BankName = name, IBAN = iban, CardNumber = card }));
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task DeniedPolicyNeverReachesStorage()
    {
        var store = new MemoryStore();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => App(store, false).SaveAsync(Input()));
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task UnauthenticatedNameCannotBecomeActor()
    {
        var store = new MemoryStore();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "forged")]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => App(store, principal: principal).SaveAsync(Input()));
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task IgnoresNameOnUnauthenticatedIdentity()
    {
        var store = new MemoryStore();
        var principal = new ClaimsPrincipal([
            new ClaimsIdentity([new Claim(ClaimTypes.Name, "forged")]), Identity("trusted")]);
        await App(store, principal: principal).SaveAsync(Input());
        Assert.Equal("trusted", store.Actor);
    }

    [Fact]
    public async Task AmbiguousAuthenticatedIdentitiesFailClosed()
    {
        var store = new MemoryStore();
        var principal = new ClaimsPrincipal([Identity("one"), Identity("two")]);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => App(store, principal: principal).SaveAsync(Input()));
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task ZeroIdIsRejectedButNullCreates()
    {
        var store = new MemoryStore();
        await Assert.ThrowsAsync<DataValidationException>(() => App(store).SaveAsync(Input(0)));
        Assert.Equal(0, store.Calls);
        var saved = await App(store).SaveAsync(Input());
        Assert.Equal(1, saved.Id);
        Assert.Equal(0, saved.Revision);
    }

    [Fact]
    public async Task CreateWithRevisionIsRejected()
    {
        var store = new MemoryStore();
        await Assert.ThrowsAsync<BankRevisionConflictException>(() => App(store).SaveAsync(Input(revision: 1)));
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task RevisionAndIdentityArePassedUnchangedAndConflictsPropagate()
    {
        var store = new MemoryStore();
        await App(store).SaveAsync(Input());
        var updated = await App(store).SaveAsync(Input(1, 0));
        Assert.Equal(1, updated.Revision);
        await Assert.ThrowsAsync<BankRevisionConflictException>(() => App(store).SaveAsync(Input(1, 0)));
        await Assert.ThrowsAsync<BankRevisionConflictException>(() => App(store).SaveAsync(Input(999, 0)));
        Assert.Equal(1, store.Saved!.Revision);
    }

    [Fact]
    public async Task TwoUpdatesAtSameRevisionHaveOneWinner()
    {
        var store = new MemoryStore();
        var app = App(store);
        await app.SaveAsync(Input());
        async Task<bool> Attempt()
        {
            try { await app.SaveAsync(Input(1, 0)); return true; }
            catch (BankRevisionConflictException) { return false; }
        }
        var results = await Task.WhenAll(Task.Run(Attempt), Task.Run(Attempt));
        Assert.Single(results, success => success);
        Assert.Single(results, success => !success);
        Assert.Equal(1, store.Saved!.Revision);
    }

    [Fact]
    public async Task SqlAdapterIsDisabledBeforeConnectionCreation()
    {
        var connections = 0;
        var adapter = new SandboxSqlBankStore(() => { connections++; throw new InvalidOperationException(); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.SaveAsync(Input(), "trusted"));
        Assert.Equal(0, connections);
    }

    [Fact]
    public async Task EnabledAdapterStillRejectsZeroOrMissingActorBeforeConnecting()
    {
        var connections = 0;
        var adapter = new SandboxSqlBankStore(() => { connections++; throw new InvalidOperationException(); }, true);
        await Assert.ThrowsAsync<ArgumentException>(() => adapter.SaveAsync(Input(0), "trusted"));
        await Assert.ThrowsAsync<ArgumentException>(() => adapter.SaveAsync(Input(), ""));
        Assert.Equal(0, connections);
    }

    private sealed class Authorization(bool allowed) : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
        {
            Assert.Equal(BankSaveApplication.WritePolicy, policyName);
            return Task.FromResult(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        }
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource,
            IEnumerable<IAuthorizationRequirement> requirements) => throw new NotSupportedException();
    }

    // Synthetic contract fixture only: no DB, SQL provider, credentials or I/O.
    private sealed class MemoryStore : ISandboxBankStore
    {
        private readonly object gate = new();
        public int Calls { get; private set; }
        public string? Actor { get; private set; }
        public CompanyBankAccount? Saved { get; private set; }
        public Task<CompanyBankAccount> SaveAsync(BankSaveRequest value, string actor,
            CancellationToken cancellationToken = default)
        {
            lock (gate)
            {
                Calls++;
                if (value.Id is not null && (Saved?.Id != value.Id || Saved.Revision != value.Revision))
                    throw new BankRevisionConflictException();
                Actor = actor;
                Saved = new()
                {
                    Id = value.Id ?? 1, Revision = value.Id is null ? 0 : value.Revision + 1,
                    BankName = value.BankName, IBAN = value.IBAN, CardNumber = value.CardNumber,
                    Information = value.Information, IsDefault = value.IsDefault
                };
                return Task.FromResult(Saved with { });
            }
        }
    }
}
