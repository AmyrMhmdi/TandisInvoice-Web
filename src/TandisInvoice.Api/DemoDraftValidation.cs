using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Api;

// In-memory preview only. No repository, issuance policy or sequence is invoked.
public static class DemoDraftValidation
{
    private static readonly JsonSerializerOptions InputJson = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };
    private static readonly JsonSerializerOptions OutputJson = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.WriteAsString,
        Converters = { new JsonStringEnumConverter() }
    };
    public sealed record Request(string? RequestId, Draft? Draft);
    public sealed record Draft
    {
        public string? Id { get; init; }
        public string? Revision { get; init; }
        public string? BankAccountId { get; init; }
        public string? ReplacesInvoiceId { get; init; }
        public string? ProposedInvoiceNumber { get; init; }
        public CustomerSnapshot? Customer { get; init; }
        public string? CompanySnapshotJson { get; init; } = "{}";
        public string? DateText { get; init; }
        public int? TaxBasisPoints { get; init; }
        public string? SaleType { get; init; } = "Cash";
        public string ContractNumber { get; init; } = "";
        public string Description { get; init; } = "";
        public string Notes { get; init; } = "";
        public Item?[]? Items { get; init; }
    }
    public sealed record Item(string? ProductId, string? Name, string? ProductCode, string? Sstid,
        string? Unit, string? QuantityText, string? UnitPriceText, string? DiscountText);
    public sealed record FieldError(string Field, string Message);
    public sealed record Response(bool Demo, bool Synthetic, bool PreviewOnly, string? RequestId, bool Valid,
        Draft? Input, InvoiceDocument? Document, IReadOnlyList<FieldError> Errors,
        bool NumberingValidated = false, bool ConcurrencyValidated = false, bool IssuePermissionValidated = false,
        string Notice = "فقط پیش‌نمایش؛ شماره‌گذاری، هم‌زمانی و مجوز صدور بررسی نشده‌اند. هیچ داده‌ای ذخیره یا صادر نشده است.");

    public static async Task<IResult> HandleAsync(HttpContext context)
    {
        Request? request;
        try { request = await JsonSerializer.DeserializeAsync<Request>(context.Request.Body, InputJson, context.RequestAborted); }
        catch (JsonException) { return Reply(null, null, [new("request", "ساختار JSON یا نوع فیلدها معتبر نیست.")], 400); }
        if (request?.RequestId is null || request.Draft is null)
            return Reply(request, null, [new("request", "requestId و draft الزامی‌اند.")], 400);
        var input = request.Draft;
        var errors = new List<FieldError>();
        T Check<T>(string field, Func<T> parse, T fallback)
        {
            try { return parse(); }
            catch (DataValidationException exception) { errors.Add(new(field, exception.Message)); return fallback; }
        }
        long? Id(string field, string? text, bool required = false)
        {
            if (text is null && !required) return null;
            if (text is null || !long.TryParse(PersianInput.NormalizeDigits(text), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var value))
            { errors.Add(new(field, "شناسه یا نسخه باید عدد صحیح نامنفی در محدودهٔ ۶۴ بیتی باشد.")); return null; }
            return value;
        }
        var customer = input.Customer is null ? new CustomerSnapshot() : input.Customer with { };
        _ = Check("customer.nationalIdentifier", () => MasterDataValidation.BuyerIdentifier(customer.NationalIdentifier, customer.PersonType), "");
        var date = Check("dateText", () => InvoiceDates.ParsePersian(input.DateText ?? ""), new DateOnly(2026, 10, 16));
        var id = Id("id", input.Id, true);
        var revision = Id("revision", input.Revision, true);
        var bankId = Id("bankAccountId", input.BankAccountId);
        var parentId = Id("replacesInvoiceId", input.ReplacesInvoiceId);
        var proposal = Id("proposedInvoiceNumber", input.ProposedInvoiceNumber);
        if (proposal is <= 0) errors.Add(new("proposedInvoiceNumber", "شمارهٔ پیشنهادی فاکتور باید یک عدد صحیح مثبت باشد."));
        var sale = input.SaleType switch { "Cash" => SaleType.Cash, "Credit" => SaleType.Credit, _ => (SaleType)(-1) };
        if (!Enum.IsDefined(sale)) errors.Add(new("saleType", "نوع فروش معتبر نیست."));
        if (input.TaxBasisPoints is null) errors.Add(new("taxBasisPoints", "نرخ مالیات الزامی است؛ null با صفر برابر نیست."));
        else _ = Check<LineAmounts?>("taxBasisPoints", () => InvoiceCalculator.Calculate(new InvoiceLine(), input.TaxBasisPoints.Value), null);
        if (input.CompanySnapshotJson is null) errors.Add(new("companySnapshotJson", "snapshot فروشنده نباید null باشد؛ رشتهٔ خالی با null برابر نیست."));
        else if (input.CompanySnapshotJson.Length > 0)
        {
            try { using var json = JsonDocument.Parse(input.CompanySnapshotJson); }
            catch (JsonException) { errors.Add(new("companySnapshotJson", "اطلاعات شرکت در فاکتور معتبر نیست.")); }
        }
        if (input.Items is null) errors.Add(new("items", "فهرست ردیف‌ها الزامی است؛ برای پیش‌نویس خالی از [] استفاده کنید."));
        var lines = new List<InvoiceLine>();
        for (var index = 0; index < (input.Items?.Length ?? 0); index++)
        {
            var item = input.Items![index]; var field = $"items[{index}]";
            if (item is null) { errors.Add(new(field, "ردیف نباید null باشد.")); continue; }
            var productId = Id(field + ".productId", item.ProductId);
            var quantity = Check(field + ".quantityText", () => InvoiceCalculator.ParseQuantity(item.QuantityText ?? ""), 0L);
            var price = Check(field + ".unitPriceText", () => PersianInput.ParseRials(item.UnitPriceText ?? ""), 0L);
            var discount = string.IsNullOrWhiteSpace(item.DiscountText) ? 0 :
                Check(field + ".discountText", () => PersianInput.ParseRials(item.DiscountText), 0L);
            var line = new InvoiceLine { ProductId = productId, ProductName = item.Name ?? "", ProductCode = item.ProductCode ?? "",
                Sstid = item.Sstid ?? "", Unit = item.Unit ?? "", QuantityMicros = quantity, UnitPriceRials = price, DiscountRials = discount };
            // Core document validation includes required line name/unit, while product ID may be absent in a draft.
            if (!errors.Any(error => error.Field.StartsWith(field, StringComparison.Ordinal)) && input.TaxBasisPoints is >= 0 and <= 10000)
                _ = Check<InvoiceTotals?>(field, () => InvoiceCalculator.Calculate(new InvoiceDocument { Date = date, SaleType = sale,
                    TaxBasisPoints = input.TaxBasisPoints.Value, Items = [line] }), null);
            lines.Add(line);
        }
        if (errors.Count > 0) return Reply(request, null, errors);
        var document = new InvoiceDocument { Id = id!.Value, Revision = revision!.Value, BankAccountId = bankId,
            ReplacesInvoiceId = parentId, ProposedInvoiceNumber = proposal, Customer = customer,
            CompanySnapshotJson = input.CompanySnapshotJson!, Date = date, TaxBasisPoints = input.TaxBasisPoints!.Value,
            SaleType = sale, ContractNumber = input.ContractNumber, Description = input.Description, Notes = input.Notes, Items = lines };
        var totals = Check<InvoiceTotals?>("totals", () => InvoiceCalculator.Calculate(document), null);
        return Reply(request, errors.Count == 0 ? document with { Totals = totals! } : null, errors);
    }
    private static IResult Reply(Request? request, InvoiceDocument? document, IReadOnlyList<FieldError> errors, int status = 200) =>
        Results.Json(new Response(true, true, true, request?.RequestId, document is not null && errors.Count == 0,
            request?.Draft, document, errors), OutputJson, statusCode: status);
}
