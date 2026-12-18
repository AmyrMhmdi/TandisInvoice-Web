using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
namespace TandisInvoice.Api;
public static class ReconstructionApi
{
    public static void MapReconstruction(this WebApplication app)
    {
        app.MapGet("/api/sandbox/reconstruction",async(HttpContext c)=>
        {
            c.Response.Headers.CacheControl="no-store";if(!await Allowed(c))return Results.StatusCode(403);
            if(!Enabled(app.Configuration))return Results.Ok(new{enabled=false});
            try
            {
                var catalog=ReconstructionCatalog.Read(Factory);
                return Results.Json(new{enabled=true,state=catalog.State,missing=catalog.Missing});
            }
            catch(Exception e)when(e is DbException or InvalidOperationException or JsonException){return Results.Json(new{error="دفتر شماره‌های بازیابی آماده نیست؛ بازسازی انجام نشد."},statusCode:503);}
        });
        app.MapPost("/api/sandbox/reconstruction",async(HttpContext c)=>
        {
            c.Response.Headers.CacheControl="no-store";if(!await Allowed(c))return Results.StatusCode(403);
            if(!Enabled(app.Configuration))return Results.StatusCode(503);
            if(!SameOrigin(c)||c.Request.Headers["Idempotency-Key"].Count!=1||!Guid.TryParseExact(c.Request.Headers["Idempotency-Key"],"D",out var key)||key==Guid.Empty)return Results.BadRequest();
            try
            {
                var input=await JsonSerializer.DeserializeAsync<ReconstructionRequest>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);if(input is null)return Results.BadRequest();
                var actor=c.User.Identity!.Name!;var at=DateTimeOffset.UtcNow;input=input with{Number=PersianInput.NormalizeDigits(input.Number)};
                var canonical=DraftStorageJson.Encode(new{Operation="Reconstruct",Input=input});
                var issue=new SandboxIssueApplication(new SandboxReconstructionStore(Factory,key,input,actor,at));
                var document=issue.Reconstruct(key,new(input.Id,input.Revision,input.Number),actor,at,canonical);
                return Results.Json(SandboxDraftApi.ToEditor(document),SandboxDraftApi.WireJson);
            }
            catch(Exception e)when(e is DataValidationException or DbException or InvalidOperationException or JsonException or DraftRequestConflictException)
            {
                var number=e is DbException?(int?)e.GetType().GetProperty("Number")?.GetValue(e):null;
                var rejected=e is DataValidationException||number is 52904 or 52907 or 52908 or 52909 or 52910 or 51406 or 51411;
                return Results.Json(new{code=rejected?"reconstruction_rejected":"reconstruction_uncertain",error=e is DataValidationException?e.Message:rejected?"درخواست بدون ثبت تغییر رد شد؛ شماره، تاریخ اصلی، پیش‌نویس و وضعیت تطبیق را بررسی کنید.":"نتیجهٔ بازسازی نامشخص است؛ همان کلید و درخواست را برای بررسی نگه دارید."},statusCode:rejected?400:409);
            }
        });
    }
    internal static bool Enabled(IConfiguration config)=>config.GetValue<bool>("Recovery:Enabled")
        &&config.GetValue<bool>("SandboxDraft:Enabled")&&config.GetValue<bool>("SandboxDraft:WindowsHttp")
        &&config.GetValue<bool>("SandboxDraft:WritesEnabled")&&config.GetValue<bool>("SandboxIssue:Enabled")
        &&config.GetValue<bool>("SandboxInvoiceTaxStatus:WritesEnabled");
    private static DbConnection Factory()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!;
    internal static bool SameOrigin(HttpContext c)=>c.Request.Headers.Origin.Count<=1&&(c.Request.Headers.Origin.Count==0||string.Equals(c.Request.Headers.Origin,$"{c.Request.Scheme}://{c.Request.Host}",StringComparison.OrdinalIgnoreCase));
    private static async Task<bool> Allowed(HttpContext c)=>c.User.Identity?.IsAuthenticated==true&&(await c.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded;
}
