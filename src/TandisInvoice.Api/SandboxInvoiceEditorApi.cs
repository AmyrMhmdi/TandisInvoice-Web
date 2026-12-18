using System.Data;
using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;

// Read-only initialization; existing 006/011 readers, no allocation or write procedure.
public static class SandboxInvoiceEditorApi
{
    public sealed record Start(string Scope, string DateText, int TaxBasisPoints,
        string CompanySnapshotJson, long? DefaultBankId, long? NextInvoiceNumber,
        IReadOnlyList<CompanyBankAccount> Banks);

    public static Start Project(CompanySettings company, IReadOnlyList<CompanyBankAccount> banks, DateOnly today)
    {
        var ordered = banks.OrderByDescending(b => b.IsDefault).ThenBy(b => b.Id).ToArray();
        return new("local-sql-sandbox", InvoiceDates.ToPersian(today), company.DefaultTaxBasisPoints,
            JsonSerializer.Serialize(company), ordered.FirstOrDefault(b => b.IsDefault)?.Id,
            company.NextInvoiceNumber, ordered);
    }

    public static void MapSandboxInvoiceEditor(this WebApplication app)
    {
        app.MapGet("/api/sandbox/invoice-editor/start", ReadAsync);
        app.MapGet("/api/sandbox/invoice-editor/last-sale-prices/{customerId:long}",PricesAsync);
    }

    public static async Task<IResult> PricesAsync(long customerId,HttpContext c,IAuthorizationService auth,ICustomerSalePriceReader reader)
    {
        if(!(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded)return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        if(customerId<=0)return Results.BadRequest(new{error="شناسهٔ خریدار معتبر لازم است."});
        try
        {
            var rows=reader.LastSalePrices(customerId).OrderBy(p=>p.Key).Select(p=>new{productId=p.Key,unitPriceRials=p.Value.UnitPriceRials,
                invoiceId=p.Value.InvoiceId,p.Value.InvoiceNumber,dateText=InvoiceDates.ToPersian(p.Value.InvoiceDate)}).ToArray();
            return Results.Json(new{customerId,source="issued-sql-history",prices=rows},SandboxDraftApi.WireJson);
        }
        catch(Exception e) when(e is DbException or DataException or InvalidOperationException or FormatException or OverflowException)
        {return Results.Json(new{error="سابقهٔ قیمت خوانده نشد؛ اتصال و مجوز خواندن (013) را بررسی کنید. خطا به معنی نبود سابقه نیست؛ قیمت دستی وارد کنید یا دوباره بررسی کنید."},statusCode:503);}
    }

    public static async Task<IResult> ReadAsync(HttpContext c, IAuthorizationService auth,
        ISandboxCompanySettingsReader company, ISandboxBankAccountReader banks)
    {
        if (!(await auth.AuthorizeAsync(c.User, null, SandboxDraftApi.Policy)).Succeeded)
            return Results.StatusCode(403);
        c.Response.Headers.CacheControl = "no-store";
        try
        {
            // WPF captures current company/default tax only when creating a document.
            // Existing documents must use ToEditor and their own saved snapshots instead.
            return Results.Json(Project(company.Read(), banks.Read(), DateOnly.FromDateTime(DateTime.Today)), SandboxDraftApi.WireJson);
        }
        catch (Exception e) when (e is DbException or DataException or InvalidOperationException or JsonException or FormatException or OverflowException or KeyNotFoundException or InvalidCastException)
        { return Results.Json(new { error = "تنظیمات شروع فاکتور خوانده نشد؛ فاکتور جدید ساخته نشد و دادهٔ DEMO جایگزین نشد." }, statusCode: 503); }
    }
}
