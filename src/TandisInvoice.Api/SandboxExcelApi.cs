using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Api;

public sealed record ExcelRequest([property:JsonRequired] ExcelSelection[] Selection,string Kind="summary",int[]? Columns=null,ExcelIdentifier[]? Identifiers=null);
public static class SandboxExcelApi
{
    private const string Mime="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public static void AddSandboxExcel(this IServiceCollection services)
        =>services.AddScoped<IWebExcelSource>(s=>new SandboxWebExcelSource(s.GetRequiredService<IInvoiceLifecycleRepository>(),s.GetRequiredService<SandboxInvoiceOutputGate>()));
    public static void MapSandboxExcel(this WebApplication app)
    {
        app.MapGet("/api/sandbox/excel/invoices",ListAsync);
        app.MapPost("/api/sandbox/excel/selection",(HttpContext c,IAuthorizationService auth,IWebExcelSource source)=>SelectedAsync(c,auth,source,null,false));
        app.MapPost("/api/sandbox/excel/export",(HttpContext c,IAuthorizationService auth,IWebExcelSource source,ISandboxCompanySettingsReader company,ApprovedInvoiceTemplate template)=>SelectedAsync(c,auth,source,company,true,template));
        app.MapPost("/api/sandbox/excel/workbook/{operation}",WorkbookAsync);
        app.MapExcelPersistence();
    }
    private static async Task<bool> Allowed(HttpContext c,IAuthorizationService auth)
        =>!string.IsNullOrWhiteSpace(c.User.Identity?.Name)&&(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded;
    private static bool SameOrigin(HttpContext c)
    {var value=c.Request.Headers.Origin.ToString();return value.Length==0||string.Equals(value,$"{c.Request.Scheme}://{c.Request.Host}",StringComparison.OrdinalIgnoreCase);}
    private static IResult Download(ExcelDownload d)=>Results.File(d.Bytes,Mime,d.Name switch{"tax.xlsx"=>"جزئیات مؤدیان.xlsx","tax-details.xlsx"=>"اطلاعات کل مؤدیان.xlsx",_=>d.Name});
    public static async Task<IResult> ListAsync(HttpContext c,IAuthorizationService auth,ISandboxInvoiceSummaryReader reader,IWebExcelSource source)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        try
        {
            var query=SandboxInvoiceListApi.Parse(c.Request.Query);
            // Tax status is read with the selected documents below, under their
            // output leases/transaction. Do not fetch the same full context here.
            var page=InvoiceSummaryPage.Create(query,reader.ReadHeaders(query));
            var selected=page.Items.Where(r=>r.Status is InvoiceStatus.Issued or InvoiceStatus.Cancelled).Select(r=>new ExcelSelection(r.Id,r.Revision)).ToArray();
            IResult Project(ExcelSavedSnapshot snapshot)
            {
                var rows=snapshot.Documents.Select(d=>UnifiedInvoiceReport.Application(d,snapshot.TaxStatuses.GetValueOrDefault(d.Id)??"")).ToArray();
                foreach(var group in rows.Where(r=>r.Number.HasValue).GroupBy(r=>r.Number).Where(g=>g.Count()>1))foreach(var row in group){row.IsDuplicate=true;row.Issues.Add(new(0,"","شمارهٔ تکراری؛ نیازمند بررسی."));}
                return Results.Json(new{items=snapshot.Documents.Select((d,n)=>new{d.Id,d.Revision,number=d.InvoiceNumber,status=d.Status.ToString(),buyer=d.Customer,
                    persianDate=InvoiceDates.ToPersian(d.Date),totals=d.Totals,itemCount=d.Items.Count.ToString(CultureInfo.InvariantCulture),
                    summaryValues=WebExcelWorkflows.DisplayValues(rows[n].Values),accepted=rows[n].Accepted,problem=rows[n].Problem,
                    canTaxExport=d.Id>0&&rows[n].Accepted&&d.Status==InvoiceStatus.Issued&&!d.Replacements.Any(r=>r.Status==InvoiceStatus.Issued)}),
                    headers=HistoricalSummaryReader.ExpectedHeaders,page.NextCursor,page.HasMore,readOnly=true},SandboxDraftApi.WireJson);
            }
            return selected.Length==0?Project(new([],new Dictionary<long,string>())):source.Read(selected,Project);
        }
        catch(InvoiceLifecycleConflictException){return Results.Conflict(new{error="نسخهٔ فاکتور تغییر کرده است؛ گزارش را دوباره بخوانید."});}
        catch(Exception e)when(e is DataValidationException or FormatException or OverflowException or ArgumentOutOfRangeException){return Results.BadRequest(new{error=e is DataValidationException?e.Message:"دادهٔ گزارش معتبر نیست؛ مقادیر جایگزین نشدند."});}
        catch(Exception e)when(e is DbException or InvalidOperationException or IOException or UnauthorizedAccessException){return Results.Json(new{error="گزارش خوانده نشد؛ snapshotها، مجوز خواندن و قفل خروجی بررسی شوند."},statusCode:503);}
    }
    public static async Task<IResult> SelectedAsync(HttpContext c,IAuthorizationService auth,IWebExcelSource source,ISandboxCompanySettingsReader? company,bool export,ApprovedInvoiceTemplate? template=null)
    {
        if(!await Allowed(c,auth)||!SameOrigin(c))return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        var stage="request";
        IDisposable? diagnostic=null;string? diagnosticKind=null;
        try
        {
            if(c.Request.ContentLength is >2097152)return Results.BadRequest(new{error="خروجی انتخابی بیش از ظرفیت درخواست است؛ انتخاب را در چند فایل تقسیم کنید."});
            var size=c.Features.Get<IHttpMaxRequestBodySizeFeature>();if(size is {IsReadOnly:false})size.MaxRequestBodySize=2097152;
            var request=await JsonSerializer.DeserializeAsync<ExcelRequest>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);
            if(request?.Selection is null||request.Selection.Any(x=>x is null)||request.Identifiers?.Any(x=>x is null||x.Value is null)==true)return Results.BadRequest();
            WebExcelWorkflows.Selection(request.Selection);
            if(export){diagnosticKind=request.Kind;diagnostic=WebExcelWorkflows.BeginExportDiagnostics(diagnosticKind,c.TraceIdentifier);}
            // Current seller ID is the final WPF tax-details convention; invoice buyer/items remain saved snapshots.
            stage="company_read";
            var seller=export&&request.Kind=="tax-details"?company?.Read().NationalIdentifier??throw new InvalidOperationException("Company reader required."):"";
            stage="snapshot_read";
            return source.Read(request.Selection,s=>
            {
                stage="financial_validation";
                WebExcelWorkflows.Financial(s.Documents);
                stage=export?"workbook_creation":"selection_projection";
                if(export&&request.Kind=="invoice")return Download((template??throw new InvalidOperationException("Approved template unavailable.")).Export(s.Documents.Count==1?s.Documents[0]:throw new DataValidationException("یک فاکتور انتخاب شود.")));
                if(export)return Download(WebExcelWorkflows.Export(s.Documents,request.Kind,request.Columns??Enumerable.Range(0,12).ToArray(),request.Identifiers??[],seller,s.TaxStatuses));
                return Results.Json(new{scope="local-sql-sandbox",readOnly=true,headers=HistoricalSummaryReader.ExpectedHeaders,
                    summary=WebExcelWorkflows.Summary(s.Documents,s.TaxStatuses).Rows.Select(r=>new{values=r.Values.Select(v=>Convert.ToString(v,CultureInfo.InvariantCulture)??""),r.Cancelled,r.IncludedInSales}),
                    documents=s.Documents.Select(d=>new{d.Id,d.Revision,number=d.InvoiceNumber,status=d.Status.ToString(),items=d.Items.Select((i,n)=>new{lineNumber=n+1,i.ProductId,i.ProductName,i.Sstid})}),
                    provisionalIdentifier=TaxSystemExport.ProvisionalDefaultIdentifier,
                    limits="حداکثر ۲۰۰۰ فاکتور در هر خروجی؛ خروجی سامانه فقط صادرشده و معتبر است؛ ارسال به سامانه انجام نمی‌شود."},SandboxDraftApi.WireJson);
            });
        }
        catch(InvoiceLifecycleConflictException){return Results.Conflict(new{error="نسخهٔ فاکتور تغییر کرده است؛ انتخاب و خروجی را دوباره بررسی کنید."});}
        catch(Exception e)when(e is DataValidationException or JsonException or InvalidDataException or FormatException or OverflowException){return Results.BadRequest(new{error=e is DataValidationException?e.Message:"ساختار یا محتوای خروجی معتبر نیست."});}
        catch(Exception e)when(e is DbException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            WebExcelWorkflows.ReportExportFailure(diagnosticKind,stage,e,c.TraceIdentifier);
            // Record actionable categories, never invoice data, SQL text, credentials or raw exception messages.
            var sqlNumber=e is DbException?e.GetType().GetProperty("Number")?.GetValue(e):null;
            c.RequestServices?.GetService<ILoggerFactory>()?.CreateLogger("TandisInvoice.ExcelExport").LogWarning(
                "Excel export failed: Stage={Stage} Type={Type} HResult={HResult} SqlNumber={SqlNumber} TraceId={TraceId}",stage,e.GetType().Name,e.HResult,sqlNumber,c.TraceIdentifier);
            return Results.Json(new{error=(stage=="workbook_creation"?"ساخت فایل Excel انجام نشد.":"خواندن اطلاعات خروجی انجام نشد.")+" داده‌ای تغییر نکرد؛ کد پیگیری: "+c.TraceIdentifier,code=stage,traceId=c.TraceIdentifier},statusCode:503);
        }
        finally{diagnostic?.Dispose();}
    }
    public static Task<IResult> WorkbookAsync(string operation,HttpContext c,IAuthorizationService auth)
        =>WorkbookCoreAsync(operation,c,auth,ExcelImportFile.CreateAsync);
    internal static async Task<IResult> WorkbookCoreAsync(string operation,HttpContext c,IAuthorizationService auth,Func<CancellationToken,Task<ExcelImportFile>> create)
    {
        if(!await Allowed(c,auth)||!SameOrigin(c))return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        if(operation is not ("preview" or "summary-export"))return Results.BadRequest();
        try
        {
            var upload=await ExcelWorkbookUpload.ReadAsync(c,create);var form=upload.Form;
            var preview=WebExcelWorkflows.Preview(upload.File);
            var criteria=form["query"].ToString();
            if(criteria.Length>32768)throw new DataValidationException("فیلتر پیش‌نمایش بیش از حد بزرگ است.");
            var query=criteria.Length==0?null:JsonSerializer.Deserialize<WorkbookPreviewQuery>(criteria,SandboxDraftApi.WireJson);
            if(operation=="summary-export")
            {
                var columns=JsonSerializer.Deserialize<int[]>(form["columns"].ToString())??[];
                return Download(WebExcelWorkflows.ExportPreview(preview,columns,query));
            }
            var p=preview.Summary with{Rows=WebExcelWorkflows.PreviewRows(preview,query)};
            return Results.Json(new{readOnly=true,p.Headers,p.Report,p.Accepted,p.Rejected,p.Duplicates,p.Cancelled,validTotal=p.ValidTotal.ToString(CultureInfo.InvariantCulture),
                totalRows=preview.Summary.Rows.Count,choices=Enumerable.Range(0,12).Select(column=>ReportColumnPredicate.Kind(column)=="exact"?preview.Summary.Rows.Select(r=>ReportColumnPredicate.ExactValue(r,column)).Distinct().Order(StringComparer.CurrentCulture).ToArray():Array.Empty<string>()).ToArray(),
                rows=p.Rows.Select(r=>new{r.ExcelRow,values=r.Values.Select(v=>Convert.ToString(v,CultureInfo.InvariantCulture)??""),displayValues=WebExcelWorkflows.DisplayValues(r.Values),r.Cancelled,r.IsDuplicate,r.Accepted,r.Problem}),
                issues=p.Issues.Select(i=>i.Label),details=new{preview.Details.Report,sheets=preview.Details.Sheets.Select(s=>new{s.SheetName,number=s.Number.ToString(CultureInfo.InvariantCulture),s.Parsed,s.Incomplete,s.Mismatched,s.Cells,s.Items,issues=s.Issues.Select(i=>i.Label)})},
                persistenceEnabled=false,limits="پیش‌نمایش مستقل از SQL؛ تکرار/تعارض با پایگاه داده تأیید نشده است. واردکردن، رزرو شماره و همگام‌سازی غیرفعال‌اند."},SandboxDraftApi.WireJson);
        }
        catch(Exception e)when(e is DataValidationException or JsonException or InvalidDataException or XmlException or IOException or ArgumentException or OverflowException or KeyNotFoundException or IndexOutOfRangeException)
        {return Results.BadRequest(new{error=e is DataValidationException?e.Message:"فایل Excel خوانده نشد؛ ساختار، سرستون‌ها و مقادیر را بررسی کنید. هیچ فرمولی اجرا و داده‌ای ثبت نشد."});}
    }
}
