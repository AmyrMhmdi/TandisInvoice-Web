using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;

public static class SandboxInvoiceSubmissionApi
{
    public static void AddInvoiceSubmission(this IServiceCollection services,IConfiguration config)
    {
        services.AddScoped<ISandboxInvoiceSubmissionStore>(s=>new SandboxInvoiceSubmissionStore(
            ()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!,
            config.GetValue<bool>("SandboxDraft:Enabled")&&config.GetValue<bool>("SandboxDraft:WritesEnabled")&&config.GetValue<bool>("SandboxIssue:Enabled"),
            s.GetService<TandisInvoice.Infrastructure.Excel.IExcelIssueGuard>()));
        services.AddScoped<InvoiceSubmissionApplication>();
    }
    public static void MapInvoiceSubmission(this WebApplication app)
    {
        app.MapPost("/api/sandbox/invoices/submit-preview",(HttpContext c,IAuthorizationService a,SandboxIssueApplication issue,InvoiceSubmissionApplication submit,TimeProvider clock)=>Handle(c,a,app.Configuration,issue,submit,clock,false));
        app.MapPost("/api/sandbox/invoices/submit",(HttpContext c,IAuthorizationService a,SandboxIssueApplication issue,InvoiceSubmissionApplication submit,TimeProvider clock)=>Handle(c,a,app.Configuration,issue,submit,clock,true));
    }
    public static async Task<IResult> Handle(HttpContext c,IAuthorizationService auth,IConfiguration config,SandboxIssueApplication issue,InvoiceSubmissionApplication submit,TimeProvider clock,bool write)
    {
        if(string.IsNullOrWhiteSpace(c.User.Identity?.Name)||!(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded)return Results.StatusCode(403);
        if(!config.GetValue<bool>("SandboxDraft:WritesEnabled")||!config.GetValue<bool>("SandboxIssue:Enabled"))return Results.Json(new{error="صدور مستقیم در این نشست غیرفعال است."},statusCode:503);
        var origin=c.Request.Headers.Origin.ToString();if(origin.Length>0&&origin!=$"{c.Request.Scheme}://{c.Request.Host}")return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        if(c.Request.ContentLength>2*1024*1024)return Results.BadRequest(new{error="فاکتور بیش از ظرفیت درخواست است."});
        try
        {
            var request=await JsonSerializer.DeserializeAsync<InvoiceSubmissionRequest>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);
            if(request?.Document is null)return Results.BadRequest();
            if(!write){var preview=issue.PreviewProposal(request.Document,c.User.Identity!.Name!,clock.GetUtcNow());return Results.Json(new{number=preview.InvoiceNumber,finalRials=preview.Totals.Final,buyer=preview.Customer.Name},SandboxDraftApi.WireJson);}
            if(c.Request.Headers["Idempotency-Key"].Count!=1||!Guid.TryParseExact(c.Request.Headers["Idempotency-Key"],"D",out var key)||key==Guid.Empty)return Results.BadRequest(new{error="کلید یکتای صدور لازم است."});
            return Results.Json(SandboxDraftApi.ToEditor(submit.Submit(key,request,c.User.Identity!.Name!,clock.GetUtcNow())),SandboxDraftApi.WireJson);
        }
        catch(DraftRequestConflictException e){return Results.Conflict(new{code="idempotency_conflict",error=e.Message});}
        catch(DataValidationException e){return e.Message.Contains("تغییر",StringComparison.Ordinal)?Results.Conflict(new{code="revision_conflict",error=e.Message}):Results.BadRequest(new{error=e.Message});}
        catch(Exception e)when(e is JsonException or ArgumentException){return Results.BadRequest(new{error="ساختار فاکتور معتبر نیست."});}
        catch(Exception e)when(e is DbException or InvalidOperationException or TimeoutException){return Results.Json(new{error="نتیجهٔ صدور تأیید نشد؛ همان کلید و محتوای درخواست را حفظ کنید و خودکار تکرار نکنید."},statusCode:503);}
    }
}
