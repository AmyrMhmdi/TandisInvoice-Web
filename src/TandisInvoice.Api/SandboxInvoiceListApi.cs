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

public static class SandboxInvoiceListApi
{
    public static void AddSandboxInvoiceList(this IServiceCollection services,IConfiguration config)
        =>services.AddScoped<ISandboxInvoiceSummaryReader>(_=>new SandboxInvoiceSummaryStore(
            ()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!,config.GetValue<bool>("SandboxDraft:Enabled"),config.GetValue<bool>("SandboxExcel:StorageEnabled")));
    public static void MapSandboxInvoiceList(this WebApplication app)
        =>app.MapGet("/api/sandbox/invoices",HandleAsync);
    public static InvoiceSummaryQuery Parse(IQueryCollection input)
    {
        string Value(string key)=>input[key].ToString();
        var status=Value("status") switch {""=>(InvoiceStatus?)null,"Draft"=>InvoiceStatus.Draft,"Issued"=>InvoiceStatus.Issued,
            "Cancelled"=>InvoiceStatus.Cancelled,_=>throw new DataValidationException("وضعیت فاکتور معتبر نیست.")};
        var sizeText=PersianInput.NormalizeDigits(Value("pageSize"));var size=25;
        if(sizeText.Length>0&&!int.TryParse(sizeText,NumberStyles.None,CultureInfo.InvariantCulture,out size))throw new DataValidationException("اندازهٔ صفحه معتبر نیست.");
        var beforeText=PersianInput.NormalizeDigits(Value("beforeId"));long? before=null;
        if(beforeText.Length>0){if(!long.TryParse(beforeText,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var id))throw new DataValidationException("نشانگر صفحه معتبر نیست.");before=id;}
        DateOnly? Date(string key)=>string.IsNullOrWhiteSpace(Value(key))?null:InvoiceDates.ParsePersian(Value(key));
        return new InvoiceSummaryQuery(Value("search"),status,Date("from"),Date("to"),before,size).Normalize();
    }
    private static string? PersianDate(DateOnly value)
    {try{return InvoiceDates.ToPersian(value);}catch(ArgumentOutOfRangeException){return null;}}
    public static async Task<IResult> HandleAsync(HttpContext context,IAuthorizationService authorization,ISandboxInvoiceSummaryReader reader)
    {
        if(!(await authorization.AuthorizeAsync(context.User,null,SandboxDraftApi.Policy)).Succeeded)return Results.StatusCode(403);
        context.Response.Headers.CacheControl="no-store";
        try
        {
            var query=Parse(context.Request.Query);
            var facets=context.Request.Query["facets"]=="1";
            string[]? Selection(string key){
                var raw=context.Request.Query[key].ToString();if(raw.Length==0)return null;
                if(raw.Length>32768)throw new DataValidationException("انتخاب‌های فیلتر بیش از حد بزرگ است.");
                string[]? values;try{values=JsonSerializer.Deserialize<string[]>(raw);}catch(JsonException){throw new DataValidationException("انتخاب‌های فیلتر معتبر نیست.");}
                if(values is not null&&(values.Length>1024||values.Any(v=>v is null||v.Length>16384)))throw new DataValidationException("انتخاب‌های فیلتر معتبر نیست.");return values;
            }
            var names=Selection("names");var statuses=Selection("statuses");
            var all=facets||names is not null||statuses is not null?reader.ReadAll(query):null;
            var rows=all is null?reader.Read(query):all.Where(row=>(names is null||names.Contains(row.Buyer.Name,StringComparer.Ordinal))&&(statuses is null||statuses.Contains(row.Status.ToString(),StringComparer.Ordinal))&&(!query.BeforeId.HasValue||row.Id<query.BeforeId.Value)).Take(query.PageSize+1).ToArray();
            var page=InvoiceSummaryPage.Create(query,rows);
            var choices=all is null?null:new{names=all.Select(row=>row.Buyer.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCulture).ToArray(),statuses=all.Select(row=>row.Status.ToString()).Distinct(StringComparer.Ordinal).ToArray()};
            var items=page.Items.Select(row=>new {row.Id,number=row.Number,row.Status,row.Revision,buyer=row.Buyer,date=row.Date,
                persianDate=PersianDate(row.Date),totals=row.Totals,finalRialsText=PersianInput.FormatRials(row.Totals.Final),
                row.TaxStatusAvailable,row.TaxStatusOriginal,row.LocalTaxStatus,
                canReopen=row.Id>0&&row.Status is InvoiceStatus.Draft or InvoiceStatus.Issued or InvoiceStatus.Cancelled}).ToArray();
            return Results.Json(new {items,choices,page.NextCursor,page.HasMore,pageSize=query.PageSize,order="Id DESC"},SandboxDraftApi.WireJson);
        }
        catch(DataValidationException e){return Results.BadRequest(new {error=e.Message});}
        catch(Exception e)when(e is DbException or InvalidOperationException or DataException or JsonException)
        {return Results.Json(new {error="فهرست SQL در دسترس نیست؛ اتصال و نصب جداگانهٔ مهاجرت 007 را بررسی کنید."},statusCode:503);}
    }
}
