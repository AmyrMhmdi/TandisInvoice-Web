using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;

namespace TandisInvoice.Tests;

public sealed class DemoInvoiceCalculationContractTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static DemoInvoiceCalculation.Item Item(string quantity = "1.234567", string price = "1,000,000",
        string? discount = "34,567", string id = "row-1", string name = "DEMO", string unit = "عدد") =>
        new(id, name, unit, quantity, price, discount);

    private static async Task<(int Status, JsonElement Body)> Send(string json)
    {
        // Execute the mapped handler/result with real HTTP abstractions; no listener or TestServer.
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = "POST";
        context.Request.Path = "/api/demo/invoice-calculation";
        context.Request.ContentType = "application/json";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(json));
        using var output = new MemoryStream();
        context.Request.Body = input; context.Response.Body = output;
        var result = await DemoInvoiceCalculation.HandleAsync(context);
        await result.ExecuteAsync(context);
        using var document = JsonDocument.Parse(output.ToArray());
        return (context.Response.StatusCode, document.RootElement.Clone());
    }

    private static Task<(int Status, JsonElement Body)> Send(int tax, params DemoInvoiceCalculation.Item[] items) =>
        Send(JsonSerializer.Serialize(new DemoInvoiceCalculation.Request("request-42", tax, items), Json));

    private static void Amounts(JsonElement value, params string[] expected)
    {
        var keys = new[] { "grossRials", "discountRials", "netRials", "taxRials", "finalRials" };
        Assert.Equal(5, expected.Length);
        for (var i = 0; i < keys.Length; i++)
        {
            Assert.Equal(JsonValueKind.String, value.GetProperty(keys[i]).ValueKind);
            Assert.Equal(expected[i], value.GetProperty(keys[i]).GetString());
        }
    }

    [Fact]
    public async Task SixDecimalsAndPersianArabicInputMatchV113GoldenMaster()
    {
        foreach (var quantity in new[] { "1.234567", " ۱٫۲۳۴۵۶۷ ", "١/٢٣٤٥٦٧" })
        {
            var item = Item(quantity, " ۱٬۰۰۰٬۰۰۰ ", "۳۴٬۵۶۷");
            var (status, body) = await Send(1000, item);
            Assert.Equal(200, status);
            Assert.True(body.GetProperty("demo").GetBoolean());
            Assert.True(body.GetProperty("synthetic").GetBoolean());
            Assert.Equal("IRR", body.GetProperty("currency").GetString());
            Assert.Equal("request-42", body.GetProperty("requestId").GetString());
            Assert.Equal("row-1", body.GetProperty("items")[0].GetProperty("clientRowId").GetString());
            Amounts(body.GetProperty("items")[0].GetProperty("amounts"), "1234567", "34567", "1200000", "120000", "1320000");
            Amounts(body.GetProperty("totals"), "1234567", "34567", "1200000", "120000", "1320000");
            Assert.Equal(quantity, item.QuantityText); // Raw DTO is immutable and unmodified.
            Assert.Equal(" ۱٬۰۰۰٬۰۰۰ ", item.UnitPriceText);
        }
    }

    [Fact]
    public async Task RoundingIsPerRowAwayFromZeroAndTotalsSumRoundedRows()
    {
        var (_, body) = await Send(5000, Item("0.5", "1", "", "a"), Item("0.5", "1", " ", "b"));
        foreach (var row in body.GetProperty("items").EnumerateArray())
            Amounts(row.GetProperty("amounts"), "1", "0", "1", "1", "2");
        Amounts(body.GetProperty("totals"), "2", "0", "2", "2", "4");
    }

    [Theory]
    [InlineData(999, "0", "5")]
    [InlineData(1000, "1", "6")]
    [InlineData(1001, "1", "6")]
    [InlineData(10000, "5", "10")]
    public async Task TaxAppliesAfterDiscount(int rate, string tax, string final)
    {
        var (_, body) = await Send(rate, Item("1", "6", "1"));
        Amounts(body.GetProperty("totals"), "6", "1", "5", tax, final);
    }

    [Fact]
    public async Task EmptyItemsHaveZeroTotalsAndMaximumIntegerStaysExact()
    {
        var (_, empty) = await Send(1000);
        Amounts(empty.GetProperty("totals"), "0", "0", "0", "0", "0");
        var (_, maximum) = await Send(0, Item("1", "9223372036854775807", null));
        Amounts(maximum.GetProperty("totals"), "9223372036854775807", "0", "9223372036854775807", "0", "9223372036854775807");
    }

    [Theory]
    [InlineData("0", "1", "0")]
    [InlineData("1.0000001", "1", "0")]
    [InlineData("9223372036854.775808", "1", "0")]
    [InlineData("1", "-1", "0")]
    [InlineData("1", "12,34", "0")]
    [InlineData("1", "1/2", "0")]
    [InlineData("1", "9223372036854775808", "0")]
    [InlineData("1", "1", "-1")]
    [InlineData("1", "1", "2")]
    [InlineData("2", "9223372036854775807", "0")]
    [InlineData("1", "9223372036854775807", "0")]
    public async Task InvalidRowDoesNotHideValidRowsAndNullsTotals(string quantity, string price, string discount)
    {
        var (status, body) = await Send(1000, Item(id: "valid"), Item(quantity, price, discount, "invalid"));
        Assert.Equal(200, status);
        Assert.Equal(JsonValueKind.Object, body.GetProperty("items")[0].GetProperty("amounts").ValueKind);
        var row = body.GetProperty("items")[1];
        Assert.Equal("invalid", row.GetProperty("clientRowId").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("amounts").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("error").GetString()));
        Assert.Equal(JsonValueKind.Null, body.GetProperty("totals").ValueKind);
    }

    [Theory]
    [InlineData("", "عدد")]
    [InlineData("DEMO", " ")]
    public async Task RequiredNameAndUnitUseCoreValidation(string name, string unit)
    {
        var (_, body) = await Send(1000, Item(name: name, unit: unit));
        Assert.Equal("نام و واحد هر ردیف کالا الزامی است.", body.GetProperty("items")[0].GetProperty("error").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("totals").ValueKind);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10001)]
    public async Task InvalidTaxAlsoFailsForEmptyItems(int rate)
    {
        var (_, body) = await Send(rate);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("totals").ValueKind);
        Assert.Equal("درصد مالیات باید بین صفر و صد باشد.", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task SumOverflowPreservesSuccessfulRowsButNullsTotals()
    {
        var (_, body) = await Send(0, Item("1", "9223372036854775807", "0", "a"), Item("1", "1", "0", "b"));
        Assert.All(body.GetProperty("items").EnumerateArray(), row => Assert.Equal(JsonValueKind.Null, row.GetProperty("error").ValueKind));
        Assert.Equal(JsonValueKind.Null, body.GetProperty("totals").ValueKind);
        Assert.Equal("جمع فاکتور بیش از محدودهٔ مجاز ریال است.", body.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"requestId\":\"r\",\"taxBasisPoints\":1.5,\"items\":[]}")]
    [InlineData("{\"requestId\":\"r\",\"taxBasisPoints\":1000,\"items\":[null]}")]
    [InlineData("{\"requestId\":\"r\",\"taxBasisPoints\":1000,\"items\":[{\"clientRowId\":\"a\",\"unitPriceText\":123}]}")]
    public async Task InvalidJsonOrContractReturns400(string json)
    {
        var (status, body) = await Send(json);
        Assert.Equal(400, status);
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("error").GetString()));
    }
}
