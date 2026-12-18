using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Api;

// Stateless DEMO preview only. These inputs never authorize saving or issuing.
public static class DemoInvoiceCalculation
{
    private static readonly JsonSerializerOptions InputJson = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public sealed record Request(string? RequestId, int? TaxBasisPoints, Item?[]? Items);
    public sealed record Item(string? ClientRowId, string? Name, string? Unit,
        string? QuantityText, string? UnitPriceText, string? DiscountText);
    public sealed record Amounts(string GrossRials, string DiscountRials, string NetRials, string TaxRials, string FinalRials);
    public sealed record Row(string ClientRowId, Amounts? Amounts, string? Error);
    public sealed record Response(bool Demo, bool Synthetic, string Currency, string RequestId,
        int TaxBasisPoints, IReadOnlyList<Row> Items, Amounts? Totals, string? Error, string? AmountInWords = null, string? TaxPercentText = null);

    public static async Task<IResult> HandleAsync(HttpContext context)
    {
        Request? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<Request>(context.Request.Body, InputJson, context.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "ساختار JSON یا نوع فیلدهای درخواست معتبر نیست." });
        }
        if (request is null || request.RequestId is null || request.TaxBasisPoints is null ||
            request.Items is null || request.Items.Any(item => item?.ClientRowId is null))
            return Results.BadRequest(new { error = "requestId، taxBasisPoints، items و clientRowId هر ردیف الزامی‌اند." });

        var rate = request.TaxBasisPoints.Value;
        var rows = new List<Row>();
        var amounts = new List<LineAmounts>();
        string? error = null;
        // Validate even an empty request's tax rate through the original engine.
        try { InvoiceCalculator.Calculate(new InvoiceLine(), rate); }
        catch (DataValidationException exception) { error = exception.Message; }

        foreach (var input in request.Items)
        {
            var item = input!;
            try
            {
                var line = new InvoiceLine
                {
                    ProductName = item.Name ?? "", Unit = item.Unit ?? "",
                    QuantityMicros = InvoiceCalculator.ParseQuantity(item.QuantityText ?? ""),
                    UnitPriceRials = PersianInput.ParseRials(item.UnitPriceText ?? ""),
                    DiscountRials = string.IsNullOrWhiteSpace(item.DiscountText) ? 0 : PersianInput.ParseRials(item.DiscountText)
                };
                // The document overload owns required name/unit validation too.
                // Fixed date and Cash are calculation context, not invoice metadata validation.
                var calculated = InvoiceCalculator.Calculate(new InvoiceDocument
                {
                    Date = new DateOnly(2026, 10, 16), SaleType = SaleType.Cash,
                    TaxBasisPoints = rate, Items = [line]
                });
                var row = new LineAmounts(calculated.Gross, calculated.Discount, calculated.Net, calculated.Tax, calculated.Final);
                amounts.Add(row);
                rows.Add(new(item.ClientRowId!, Strings(row.Gross, row.Discount, row.Net, row.Tax, row.Final), null));
            }
            catch (DataValidationException exception)
            {
                rows.Add(new(item.ClientRowId!, null, exception.Message));
            }
        }

        Amounts? totals = null;
        string? amountInWords = null;
        if (error is null && rows.All(row => row.Error is null))
        {
            try
            {
                var sum = InvoiceCalculator.Sum(amounts);
                totals = Strings(sum.Gross, sum.Discount, sum.Net, sum.Tax, sum.Final);
                amountInWords = rows.Count == 0 && sum.Final == 0 ? "" : PersianNumberWords.ToRials(sum.Final);
            }
            catch (DataValidationException exception) { error = exception.Message; }
        }
        return Results.Ok(new Response(true, true, "IRR", request.RequestId, rate, rows, totals, error, amountInWords,
            ((decimal)rate / 100).ToString("0.##", CultureInfo.InvariantCulture)));
    }

    private static Amounts Strings(long gross, long discount, long net, long tax, long final) => new(
        gross.ToString(CultureInfo.InvariantCulture), discount.ToString(CultureInfo.InvariantCulture),
        net.ToString(CultureInfo.InvariantCulture), tax.ToString(CultureInfo.InvariantCulture), final.ToString(CultureInfo.InvariantCulture));
}
