using System.Data.Common;
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Api;

public static class InvoicePrintExcelApi
{
    public static void MapInvoicePrintExcel(this WebApplication app)
    {
        app.MapGet("/api/sandbox/invoices/{id:long}/excel",ReadAsync);
    }
    public static async Task<IResult> ReadAsync(long id,HttpContext c,
        ISandboxDraftStorage storage,SandboxInvoiceOutputGate output)
    {
            if(!(await c.RequestServices.GetRequiredService<IAuthorizationService>()
                .AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded)return Results.StatusCode(403);
            c.Response.Headers.CacheControl="no-store";
            try
            {
                using var lease=output.Enabled?output.Acquire(id,false):null;
                var lifecycle=c.RequestServices.GetService<IInvoiceLifecycleRepository>();
                if(lifecycle is {Available:true})return lifecycle.Atomic<IResult>(tx=>
                {
                    var saved=tx.Read(id)?.Document;
                    return saved is null?Results.NotFound():Download(InvoicePrintProjection.Create(saved,tx.History(id)));
                });
                var document=storage.Atomic(tx=>tx.Read(id)?.Document);
                return document is null?Results.NotFound():Download(InvoicePrintProjection.Create(document));
            }
            catch(DataValidationException e){return Results.BadRequest(new{error=e.Message});}
            catch(Exception e)when(e is JsonException or DbException or InvalidOperationException or TimeoutException or IOException or System.Xml.XmlException)
            {return Results.Json(new{error="ساخت فایل فاکتور انجام نشد؛ دوباره بارگذاری کنید و در صورت تداوم با مسئول سامانه تماس بگیرید."},statusCode:503);}
    }
    public static byte[] CreateBytes(InvoicePrintProjection.Sheet s)=>InvoicePrintWorkbook.CreateBytes(new(
        s.Number,s.Date,s.Status,s.Seller,s.Buyer,s.Rows,s.Totals,s.Notes,s.Contract,s.Description,
        s.AmountWords,s.TaxFormula,s.TaxCaption,s.SaleType,s.BankText,s.Caution,s.HideSupplementaryFields));
    public static string FileName(InvoicePrintProjection.Sheet s)
    {
        var number=new string((s.Number??"").Where(c=>!char.IsControl(c)&&!"\\/:*?\"<>|".Contains(c)).Take(80).ToArray());
        return number.Length==0?"فاکتور.xlsx":"فاکتور-"+number+".xlsx";
    }
    private static IResult Download(InvoicePrintProjection.Sheet s)=>Results.File(CreateBytes(s),
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",FileName(s));
}
