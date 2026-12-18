using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;

public static class SandboxDashboardApi
{
    public static void AddSandboxDashboard(this IServiceCollection services,IConfiguration config)=>
        services.AddScoped<ISandboxDashboardReader>(_=>new SandboxDashboardStore(
            ()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!,config.GetValue<bool>("SandboxDraft:Enabled")));
    public static void MapSandboxDashboard(this WebApplication app)=>app.MapGet("/api/sandbox/dashboard",HandleAsync);
    private static string? PersianDate(DateOnly date){try{return InvoiceDates.ToPersian(date);}catch(ArgumentOutOfRangeException){return null;}}
    public static async Task<IResult> HandleAsync(HttpContext c,IAuthorizationService auth,ISandboxDashboardReader reader,IConfiguration config)
    {
        if(c.User.Identity?.IsAuthenticated!=true||string.IsNullOrWhiteSpace(c.User.Identity.Name)||
           !(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded)return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        try
        {
            var s=reader.Read();
            return Results.Json(new{scope="local-sql-sandbox",readOnly=true,currency="IRR",
                canCreateDraft=config.GetValue<bool>("SandboxDraft:Enabled")&&config.GetValue<bool>("SandboxDraft:WritesEnabled"),
                s.RecordedCount,s.ValidSalesRials,validSalesText=s.ValidSalesRials.ToString("N0",CultureInfo.InvariantCulture),
                s.DraftCount,s.IssuedCount,s.CancelledCount,s.ConflictingNumbers,s.InvalidRecords,
                recent=s.RecentInvoices.Select(r=>new{r.Id,r.Revision,numberLabel=r.Number??"پیش‌نویس",r.Status,
                    statusLabel=r.Status switch{InvoiceStatus.Draft=>"پیش‌نویس",InvoiceStatus.Issued=>"صادرشده",_=>"باطل‌شده"},
                    date=r.Date,persianDate=PersianDate(r.Date),customerName=r.Buyer.Name??"",finalRials=r.Totals.Final,
                    finalRialsText=PersianInput.FormatRials(r.Totals.Final),canReopen=r.Id>0})},SandboxDraftApi.WireJson);
        }
        catch(Exception e)when(e is DbException or DataException or InvalidOperationException or JsonException or FormatException or OverflowException or ArgumentException)
        {return Results.Json(new{error="داشبورد SQL بارگذاری نشد؛ جمع ناقص یا DEMO جایگزین نمی‌شود. دسترسی به رویه‌های خواندنی نصب‌شده را بررسی کنید؛ مهاجرت‌ها تکرار نشوند."},statusCode:503);}
    }
}
