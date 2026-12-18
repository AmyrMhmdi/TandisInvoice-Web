using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Api;

public sealed record ReportExportRequest(ReportQuery Query,string Token,int[] Columns,string[]? Keys=null);
public static class UnifiedInvoiceReportApi
{
    public static void AddUnifiedReports(this IServiceCollection services,IConfiguration config)=>services.AddScoped<IUnifiedInvoiceReportSource>(_=>
        new SandboxUnifiedInvoiceReport(()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!,config.GetValue<bool>("SandboxDraft:Enabled")&&config.GetValue<bool>("SandboxExcel:StorageEnabled")));
    public static void MapUnifiedReports(this WebApplication app)
    {
        app.MapPost("/api/sandbox/reports/summary/query",(HttpContext c,IAuthorizationService a,IUnifiedInvoiceReportSource s)=>Handle(c,a,s,false));
        app.MapPost("/api/sandbox/reports/summary/export",(HttpContext c,IAuthorizationService a,IUnifiedInvoiceReportSource s)=>Handle(c,a,s,true));
        app.MapPost("/api/sandbox/reports/summary/filter",ValidateFilter);
    }
    private static async Task<bool> Allowed(HttpContext c,IAuthorizationService auth)
    {
        var origin=c.Request.Headers.Origin.ToString();
        return c.User.Identity?.IsAuthenticated==true&&!string.IsNullOrWhiteSpace(c.User.Identity.Name)&&
            (origin.Length==0||origin==$"{c.Request.Scheme}://{c.Request.Host}")&&(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded;
    }
    private static void Limit(HttpContext c)
    {
        c.Response.Headers.CacheControl="no-store";
        if(c.Request.ContentLength>262144)throw new DataValidationException("درخواست گزارش بیش از حد بزرگ است.");
        var size=c.Features.Get<IHttpMaxRequestBodySizeFeature>();if(size is {IsReadOnly:false})size.MaxRequestBodySize=262144;
    }
    public static async Task<IResult> ValidateFilter(HttpContext c,IAuthorizationService auth)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        try{Limit(c);var f=await JsonSerializer.DeserializeAsync<ReportColumn>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);if(f is null)return Results.BadRequest();UnifiedInvoiceReport.Filter(new([],""),new(Filters:[f]));return Results.Ok(new{valid=true});}
        catch(Exception e)when(e is DataValidationException or JsonException or ArgumentException){return Results.BadRequest(new{error=e is DataValidationException?e.Message:"فیلتر معتبر نیست."});}
    }
    public static async Task<IResult> Handle(HttpContext c,IAuthorizationService auth,IUnifiedInvoiceReportSource source,bool export)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        using var diagnostic=export?WebExcelWorkflows.BeginExportDiagnostics("unified-summary",c.TraceIdentifier):null;
        var stage="request";
        try
        {
            Limit(c);
            var request=export?await JsonSerializer.DeserializeAsync<ReportExportRequest>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted):null;
            var query=export?request?.Query:await JsonSerializer.DeserializeAsync<ReportQuery>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);
            if(query is null||export&&(request?.Columns is null||request.Token is null))return Results.BadRequest();
            // Validate the full query before opening storage, even when the database is empty.
            UnifiedInvoiceReport.Filter(new([],""),query);
            stage="snapshot_read";
            return source.Read<IResult>(snapshot=>
            {
                if(export)
                {
                    stage="export_selection";
                    var selected=UnifiedInvoiceReport.Export(snapshot,query,request!.Token,request.Keys);
                    stage="workbook_creation";
                    var file=WebExcelWorkflows.ExportSnapshotInMemory(selected,request.Columns);
                    return Results.File(file.Bytes,"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","گزارش فاکتور کل.xlsx");
                }
                var all=UnifiedInvoiceReport.Filter(snapshot,query);var page=all.Skip((int)Math.Min((long)query.Page*query.PageSize,int.MaxValue)).Take(query.PageSize);
                var choices=Enumerable.Range(0,12).Select(column=>snapshot.Entries.Select(e=>ReportColumnPredicate.ExactValue(e.Row,column)).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCulture).ToArray()).ToArray();
                return Results.Json(new{readOnly=true,token=snapshot.Token,headers=HistoricalSummaryReader.ExpectedHeaders,choices,
                    matched=all.Count,validCount=all.Count(e=>e.Row.Accepted&&!e.Row.Cancelled),cancelledCount=all.Count(e=>e.Row.Cancelled),problemCount=all.Count(e=>!e.Row.Accepted),
                    validTotal=UnifiedInvoiceReport.ValidTotal(all).ToString(CultureInfo.InvariantCulture),page=query.Page,pageSize=query.PageSize,
                    rows=page.Select(e=>new{e.Key,e.Revision,source=e.Row.Source.ToString(),invoiceId=e.Row.ApplicationInvoiceId,historyId=e.Row.HistoricalSummaryId,
                        values=WebExcelWorkflows.DisplayValues(e.Row.Values),e.Row.Cancelled,e.Row.Accepted,e.Row.IsDuplicate,problem=e.Row.Problem,e.Row.HasStoredDetails,
                        localTaxStatus=e.Row.Cancelled?null:InvoiceLocalTaxStatus.Label(e.Row.Status,e.Row.Source==SummaryRecordSource.Application),
                        lifecycle=e.Row.LifecycleStatus?.ToString(),canOpen=e.Row.ApplicationInvoiceId is >0||e.Row.HasStoredDetails})},SandboxDraftApi.WireJson);
            });
        }
        catch(InvoiceLifecycleConflictException){return Results.Conflict(new{error="اطلاعات گزارش تغییر کرده است؛ دوباره بارگذاری و سپس خروجی بگیرید."});}
        catch(Exception e)when(e is DataValidationException or JsonException or FormatException or OverflowException or ArgumentException){return Results.BadRequest(new{error=e is DataValidationException?e.Message:"درخواست یا مقدار گزارش معتبر نیست."});}
        catch(Exception e)when(e is DbException or DataException or InvalidOperationException or IOException or UnauthorizedAccessException){
            if(export)WebExcelWorkflows.ReportExportFailure("unified-summary",stage,e,c.TraceIdentifier);
            return Results.Json(new{error="گزارش در دسترس نیست؛ هیچ داده‌ای تغییر نکرد.",traceId=c.TraceIdentifier},statusCode:503);
        }
    }
}
