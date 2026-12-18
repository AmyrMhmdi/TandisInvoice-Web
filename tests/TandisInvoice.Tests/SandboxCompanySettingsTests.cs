using System.Data;
using System.IO;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class SandboxCompanySettingsTests
{
    private static string Snapshot(long? next = long.MaxValue) => JsonSerializer.Serialize(new
    {
        Id = 1, CompanyName = "DEMO شرکت\0 ", EconomicNumber = (string?)null, NationalIdentifier = "00123",
        PostalCode = "0123456789", Province = "تهران", City = "تهران", Address = "نشانی\nدوم",
        Phone = "02100000000", BankName = "بانک DEMO", BankInformation = "اطلاعات قدیمی",
        IBAN = "IR000000000000000000000000", CardNumber = "0000000000000000",
        DefaultTaxBasisPoints = 925, NextInvoiceNumber = next,
        BankAccountNumber = "legacy", CurrencyCode = "IRR", CreatedAt = "old", UpdatedAt = "old"
    });

    [Fact]
    public void DecodePreservesCoreFieldsNullMappingAndRawHistoricalText()
    {
        var value = SandboxCompanySettingsReader.Decode(Snapshot());
        Assert.Equal("DEMO شرکت\0 ", value.CompanyName);
        Assert.Equal("", value.EconomicNumber);
        Assert.Equal("00123", value.NationalIdentifier);
        Assert.Equal("0123456789", value.PostalCode);
        Assert.Equal("تهران", value.Province); Assert.Equal("تهران", value.City);
        Assert.Equal("نشانی\nدوم", value.Address); Assert.Equal("02100000000", value.Phone);
        Assert.Equal("بانک DEMO", value.BankName); Assert.Equal("اطلاعات قدیمی", value.BankInformation);
        Assert.Equal("IR000000000000000000000000", value.IBAN); Assert.Equal("0000000000000000", value.CardNumber);
        Assert.Equal(925, value.DefaultTaxBasisPoints); Assert.Equal(long.MaxValue, value.NextInvoiceNumber);
        Assert.Null(SandboxCompanySettingsReader.Decode(Snapshot(null)).NextInvoiceNumber);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("null")] [InlineData("{}")] [InlineData("{\"Id\":2}")]
    public void MissingOrInvalidSingletonIsNeverReplacedWithDefaults(string? json) =>
        Assert.ThrowsAny<Exception>(() => SandboxCompanySettingsReader.Decode(json));

    [Fact]
    public void MissingColumnIsNotSilentlyDefaulted()
    {
        var row = JsonNode.Parse(Snapshot())!.AsObject(); row.Remove("Phone");
        Assert.Throws<KeyNotFoundException>(() => SandboxCompanySettingsReader.Decode(row.ToJsonString()));
    }

    [Fact]
    public void DisabledReaderNeverCreatesConnection()
    {
        var calls = 0;
        var reader = new SandboxCompanySettingsReader(() => { calls++; throw new Exception("No SQL"); });
        Assert.Throws<InvalidOperationException>(() => reader.Read()); Assert.Equal(0, calls);
    }

    [Fact]
    public async Task AuthorizationPrecedesStorage()
    {
        var reader = new Reader(() => throw new Exception("Must not read"));
        var result = await Get(false, reader);
        Assert.Equal(403, result.Status); Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public async Task ReadWorksIndependentlyOfWriteGatesWithInt64SafeTransport()
    {
        var result = await Get(true, new Reader(() => SandboxCompanySettingsReader.Decode(Snapshot())));
        Assert.Equal(200, result.Status);
        using var json = JsonDocument.Parse(result.Body);
        Assert.True(json.RootElement.GetProperty("readOnly").GetBoolean());
        Assert.Equal("9.25", json.RootElement.GetProperty("taxPercentText").GetString());
        Assert.Equal(long.MaxValue.ToString(), json.RootElement.GetProperty("settings").GetProperty("nextInvoiceNumber").GetString());
        Assert.Equal("", json.RootElement.GetProperty("settings").GetProperty("economicNumber").GetString());
        Assert.Equal("no-store", result.CacheControl);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ReadFailuresReturn503WithoutDemoFallbackOrInternalDetails(bool missing)
    {
        var result = await Get(true, new Reader(() => throw (missing
            ? new KeyNotFoundException("secret-details") : new DataException("secret-details"))));
        Assert.Equal(503, result.Status); Assert.DoesNotContain("secret-details", result.Body);
        Assert.DoesNotContain("settings", result.Body);
    }

    private static async Task<(int Status, string Body, string CacheControl)> Get(bool allowed, Reader reader)
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        using var output = new MemoryStream(); context.Response.Body = output;
        var result = await SandboxCompanySettingsApi.ReadAsync(context, new Authorization(allowed), reader);
        await result.ExecuteAsync(context);
        return (context.Response.StatusCode, System.Text.Encoding.UTF8.GetString(output.ToArray()), context.Response.Headers.CacheControl.ToString());
    }
    private sealed class Reader(Func<CompanySettings> read) : ISandboxCompanySettingsReader
    { public int Calls; public CompanySettings Read() { Calls++; return read(); } }
    private sealed class Authorization(bool allowed) : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
        { Assert.Equal(SandboxDraftApi.Policy, policyName); return Task.FromResult(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed()); }
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) => throw new NotSupportedException();
    }
}
