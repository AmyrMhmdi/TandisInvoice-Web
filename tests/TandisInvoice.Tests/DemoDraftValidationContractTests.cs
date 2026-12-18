using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Tests;

public sealed class DemoDraftValidationContractTests
{
    private static DemoDraftValidation.Draft Empty() => new()
    { Id = "0", Revision = "0", DateText = "۱۴۰۵/۰۷/۲۴", TaxBasisPoints = 0, Items = [] };
    private static async Task<(int Status, JsonElement Body)> Send(DemoDraftValidation.Draft? draft, string? raw = null)
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(raw ?? JsonSerializer.Serialize(new DemoDraftValidation.Request("demo-42", draft), new JsonSerializerOptions(JsonSerializerDefaults.Web))));
        using var output = new MemoryStream();
        context.Request.Body = input; context.Response.Body = output;
        await (await DemoDraftValidation.HandleAsync(context)).ExecuteAsync(context);
        using var parsed = JsonDocument.Parse(output.ToArray());
        return (context.Response.StatusCode, parsed.RootElement.Clone());
    }
    private static void Limits(JsonElement body)
    {
        Assert.True(body.GetProperty("previewOnly").GetBoolean());
        Assert.False(body.GetProperty("numberingValidated").GetBoolean());
        Assert.False(body.GetProperty("concurrencyValidated").GetBoolean());
        Assert.False(body.GetProperty("issuePermissionValidated").GetBoolean());
        Assert.Contains("بررسی نشده", body.GetProperty("notice").GetString());
    }
    [Fact]
    public async Task IncompleteDraftIsValidAndDoesNotAuthorizeIssue()
    {
        var (status, body) = await Send(Empty());
        Assert.Equal(200, status); Assert.True(body.GetProperty("valid").GetBoolean()); Limits(body);
        var document = body.GetProperty("document");
        Assert.Equal("Draft", document.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, document.GetProperty("customer").GetProperty("customerId").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.GetProperty("invoiceNumber").ValueKind);
        Assert.Equal("0", document.GetProperty("totals").GetProperty("final").GetString());
    }
    [Fact]
    public async Task PreservesSnapshotsCountyIdsRevisionRawTextAndGoldenTotals()
    {
        const string seller = "{\"CompanyName\":\"DEMO seller\",\"County\":\"legacy county\",\"unknown\":null,\"zero\":0}";
        var customer = new CustomerSnapshot { CustomerId = 9007199254740993, Name = " DEMO buyer ", PersonType = "Natural",
            NationalIdentifier = "۰۰۱۲۳۴۵۶۷۸", EconomicNumber = "000123", PostalCode = "0000000001", Province = "province",
            County = "legacy buyer county", City = "city", Address = "address\nline", Phone = "00000000001" };
        var draft = Empty() with { Id = "9007199254740993", Revision = "7", BankAccountId = "0", Customer = customer,
            CompanySnapshotJson = seller, TaxBasisPoints = 1000, ContractNumber = " C ", Description = " D ", Notes = " N ",
            Items = [new("9007199254740994", "DEMO item", "001", "", "عدد", " ١/٢٣٤٥٦٧ ", "۱٬۰۰۰٬۰۰۰", "۳۴٬۵۶۷")] };
        var (_, body) = await Send(draft); Limits(body); Assert.True(body.GetProperty("valid").GetBoolean());
        var document = body.GetProperty("document");
        Assert.Equal("9007199254740993", document.GetProperty("id").GetString());
        Assert.Equal("7", document.GetProperty("revision").GetString());
        Assert.Equal("0", document.GetProperty("bankAccountId").GetString());
        Assert.Equal(seller, document.GetProperty("companySnapshotJson").GetString());
        var returned = JsonSerializer.Deserialize<CustomerSnapshot>(document.GetProperty("customer"), new JsonSerializerOptions(JsonSerializerDefaults.Web) { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString });
        Assert.Equal(customer, returned);
        Assert.Equal("2026-10-16", document.GetProperty("date").GetString());
        Assert.Equal("1000", document.GetProperty("taxBasisPoints").GetString());
        Assert.Equal(" C ", document.GetProperty("contractNumber").GetString());
        Assert.Equal(" D ", document.GetProperty("description").GetString());
        Assert.Equal(" N ", document.GetProperty("notes").GetString());
        var line = document.GetProperty("items")[0];
        Assert.Equal("9007199254740994", line.GetProperty("productId").GetString());
        Assert.Equal("1234567", line.GetProperty("quantityMicros").GetString());
        Assert.Equal("1000000", line.GetProperty("unitPriceRials").GetString());
        Assert.Equal("1320000", document.GetProperty("totals").GetProperty("final").GetString());
        Assert.Equal(" ١/٢٣٤٥٦٧ ", body.GetProperty("input").GetProperty("items")[0].GetProperty("quantityText").GetString());
        Assert.Equal("legacy buyer county", customer.County);
    }
    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    public async Task NullableIdsStayDistinctFromZeroAndDraftProductCanBeMissing(string? id)
    {
        var draft = Empty() with { BankAccountId = id, Customer = new() { CustomerId = id is null ? null : 0 },
            Items = [new(id, "DEMO", "", "", "عدد", "1", "0", null)] };
        var (_, body) = await Send(draft); Assert.True(body.GetProperty("valid").GetBoolean());
        var document = body.GetProperty("document");
        foreach (var value in new[] { document.GetProperty("bankAccountId"), document.GetProperty("customer").GetProperty("customerId"), document.GetProperty("items")[0].GetProperty("productId") })
            if (id is null) Assert.Equal(JsonValueKind.Null, value.ValueKind); else Assert.Equal("0", value.GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("input").GetProperty("items")[0].GetProperty("discountText").ValueKind);
        Assert.Equal("0", document.GetProperty("items")[0].GetProperty("discountRials").GetString());
    }
    [Theory]
    [InlineData("dateText")]
    [InlineData("customer.nationalIdentifier")]
    [InlineData("companySnapshotJson")]
    [InlineData("revision")]
    [InlineData("taxBasisPoints")]
    [InlineData("items[0].quantityText")]
    [InlineData("items[0].unitPriceText")]
    [InlineData("items[0]")]
    [InlineData("totals")]
    public async Task ReportsFieldErrorsWithoutReturningPartialDocument(string field)
    {
        var item = new DemoDraftValidation.Item(null, "DEMO", "", "", "عدد", "1", "1", "0");
        var draft = Empty() with { Items = [item] };
        draft = field switch
        {
            "dateText" => draft with { DateText = "1404/12/30" },
            "customer.nationalIdentifier" => draft with { Customer = new() { PersonType = "Natural", NationalIdentifier = "123" } },
            "companySnapshotJson" => draft with { CompanySnapshotJson = "{" },
            "revision" => draft with { Revision = "-1" },
            "taxBasisPoints" => draft with { TaxBasisPoints = null },
            "items[0].quantityText" => draft with { Items = [item with { QuantityText = "1.0000001" }] },
            "items[0].unitPriceText" => draft with { Items = [item with { UnitPriceText = "12,34" }] },
            "items[0]" => draft with { Items = [item with { DiscountText = "2" }] },
            _ => draft with { Items = [item with { UnitPriceText = "9223372036854775807" }, item] }
        };
        var (_, body) = await Send(draft); Limits(body);
        Assert.False(body.GetProperty("valid").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("document").ValueKind);
        Assert.Contains(body.GetProperty("errors").EnumerateArray(), error => error.GetProperty("field").GetString() == field);
    }
    [Fact]
    public async Task MalformedJsonReturns400AndStillStatesPreviewLimits()
    {
        var (status, body) = await Send(null, "{"); Assert.Equal(400, status); Limits(body);
        Assert.False(body.GetProperty("valid").GetBoolean());
    }
}
