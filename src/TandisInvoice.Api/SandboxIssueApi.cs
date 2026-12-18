using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;

public static class SandboxIssueApi
{
    public static void AddSandboxIssuing(this IServiceCollection services, IConfiguration config, IHostEnvironment env)
    {
        var enabled = config.GetValue<bool>("SandboxIssue:Enabled");
        if (enabled && (!env.IsDevelopment() || !config.GetValue<bool>("SandboxDraft:Enabled") || !config.GetValue<bool>("SandboxDraft:WindowsHttp")))
            throw new InvalidOperationException("Issuing requires the authenticated local sandbox host.");
        services.AddScoped<ISandboxIssueStorage>(s => new SandboxIssueSqlStore(
            () => DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!, enabled,s.GetService<TandisInvoice.Infrastructure.Excel.IExcelIssueGuard>()));
        services.AddScoped<SandboxIssueApplication>();
        services.AddScoped(_ => new SandboxInvoiceCatalog(
            () => DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!, config.GetValue<bool>("SandboxDraft:Enabled")));
        services.AddScoped<ICustomerSalePriceReader>(_=>new SandboxCustomerSalePriceReader(
            ()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!,config.GetValue<bool>("SandboxDraft:Enabled")));
    }
    private static async Task<bool> Allowed(HttpContext c) => (await c.RequestServices.GetRequiredService<IAuthorizationService>()
        .AuthorizeAsync(c.User, null, SandboxDraftApi.Policy)).Succeeded;
    public static void MapSandboxIssuing(this WebApplication app)
    {
        app.MapInvoicePrintExcel();
        app.MapGet("/api/sandbox/invoice-catalog", async (HttpContext c, string? search, SandboxInvoiceCatalog catalog) =>
        {
            if (!await Allowed(c)) return Results.StatusCode(403);
            c.Response.Headers.CacheControl="no-store";
            try
            {
                var rows=catalog.Read();
                var buyers=CustomerSearch.Search(rows.Customers,search).Select(b=>new { customerId=b.Id,b.Name,b.PersonType,
                    b.NationalIdentifier,b.EconomicNumber,b.PostalCode,b.Province,county="",b.City,b.Address,b.Phone,b.IsActive });
                var products=rows.Products.Select(p=>new {p.Id,p.Name,code=p.ProductCode,p.Category,p.Unit,
                    priceRials=p.DefaultUnitPriceMinor.ToString(System.Globalization.CultureInfo.InvariantCulture),p.IsActive,p.Sstid});
                return Results.Json(new {buyers,products},SandboxDraftApi.WireJson);
            }
            catch (Exception e) when (e is DbException or InvalidOperationException) { return Failure(e); }
        });
        app.MapGet("/api/sandbox/issue/capabilities", async (HttpContext c, IConfiguration config) =>
            !await Allowed(c) ? Results.StatusCode(403) : Results.Ok(new { enabled = config.GetValue<bool>("SandboxIssue:Enabled") }));
        app.MapGet("/api/sandbox/invoices/{id:long}/issue-preview", async (long id, long revision, HttpContext c, SandboxIssueApplication application) =>
        {
            if (!await Allowed(c)) return Results.StatusCode(403);
            c.Response.Headers.CacheControl = "no-store";
            try
            {
                var issued = application.Preview(id, revision, c.User.Identity!.Name!);
                return Results.Json(new { id = issued.Id, revision, number = issued.InvoiceNumber, finalRials = issued.Totals.Final }, SandboxDraftApi.WireJson);
            }
            catch (Exception e) when (e is DataValidationException or DbException or InvalidOperationException) { return Failure(e); }
        });
        app.MapPost("/api/sandbox/invoices/issue", async (HttpContext c, SandboxIssueApplication application, TimeProvider clock) =>
        {
            if (!await Allowed(c)) return Results.StatusCode(403);
            var origin = c.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && !string.Equals(origin, $"{c.Request.Scheme}://{c.Request.Host}", StringComparison.OrdinalIgnoreCase))
                return Results.StatusCode(403);
            if (c.Request.Headers["Idempotency-Key"].Count != 1 || !Guid.TryParseExact(c.Request.Headers["Idempotency-Key"], "D", out var key) || key == Guid.Empty)
                return Results.BadRequest(new { error = "کلید یکتای درخواست لازم است." });
            c.Response.Headers.CacheControl = "no-store";
            try
            {
                var input = await JsonSerializer.DeserializeAsync<SavedIssueRequest>(c.Request.Body, SandboxDraftApi.WireJson, c.RequestAborted);
                if (input is null) return Results.BadRequest();
                var issued = application.Issue(key, input, c.User.Identity!.Name!, clock.GetUtcNow());
                return Results.Json(SandboxDraftApi.ToEditor(issued), SandboxDraftApi.WireJson);
            }
            catch (JsonException) { return Results.BadRequest(new { error = "JSON صدور معتبر نیست." }); }
            catch (Exception e) when (e is DataValidationException or DbException or InvalidOperationException or DraftRequestConflictException or TimeoutException) { return Failure(e); }
        });
        app.MapGet("/api/sandbox/invoices/{id:long}/print-preview", async (long id, HttpContext c, ISandboxDraftStorage storage,SandboxInvoiceOutputGate output) =>
        {
            if (!await Allowed(c)) return Results.StatusCode(403);
            c.Response.Headers.CacheControl = "no-store";
            try
            {
                using var lease=output.Enabled?output.Acquire(id,false):null;
                var lifecycle=c.RequestServices.GetService<IInvoiceLifecycleRepository>();
                if(lifecycle is {Available:true})return lifecycle.Atomic<IResult>(tx=>{
                    var saved=tx.Read(id)?.Document;
                    return saved is null?Results.NotFound():Results.Json(InvoicePrintProjection.Create(saved,tx.History(id)),SandboxDraftApi.WireJson);
                });
                var document = storage.Atomic(tx => tx.Read(id)?.Document);
                return document is null ? Results.NotFound() : Results.Json(InvoicePrintProjection.Create(document), SandboxDraftApi.WireJson);
            }
            catch(Exception e)when(e is DataValidationException or JsonException or DbException or InvalidOperationException or TimeoutException){return Failure(e);}
        });
    }
    private static IResult Failure(Exception e)
    {
        if (e is DraftRequestConflictException) return Results.Conflict(new { code = "idempotency_conflict", error = e.Message });
        if (e is DataValidationException)
            return e.Message.Contains("تغییر کرده", StringComparison.Ordinal)
                ? Results.Conflict(new { code = "revision_conflict", error = e.Message }) : Results.BadRequest(new { error = e.Message });
        return Results.Json(new { error = "صدور تأیید نشد؛ نتیجه ممکن است نامشخص باشد. همان کلید و درخواست را نگه دارید؛ خودکار تکرار نکنید. نصب مهاجرت و تنظیم فعال‌سازی را بررسی کنید." }, statusCode: 503);
    }
}
