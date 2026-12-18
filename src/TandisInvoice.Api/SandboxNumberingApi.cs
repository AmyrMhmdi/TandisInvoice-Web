using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;

public static class SandboxNumberingApi
{
    public static void AddSandboxNumbering(this IServiceCollection services,IConfiguration config,IHostEnvironment env)
    {
        var read=config.GetValue<bool>("SandboxDraft:Enabled");
        if((read||config.GetValue<bool>("SandboxNumbering:WritesEnabled"))&&(!env.IsDevelopment()||!read||!config.GetValue<bool>("SandboxDraft:WindowsHttp")))
            throw new InvalidOperationException("Authenticated local sandbox required for numbering.");
        services.AddScoped<ISandboxNumberingStore>(_=>new SandboxInvoiceNumberingStore(()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()
            ??throw new InvalidOperationException("Provider unavailable."),read));
    }
    public static void MapSandboxNumbering(this WebApplication app)
    {
        var writes=app.Configuration.GetValue<bool>("SandboxNumbering:WritesEnabled");
        app.MapGet("/api/sandbox/invoice-numbering",(HttpContext c,IAuthorizationService auth,ISandboxNumberingStore store)=>ReadAsync(c,auth,store,writes));
        app.MapPost("/api/sandbox/invoice-numbering/validate",(HttpContext c,IAuthorizationService auth,ISandboxNumberingStore store)=>EditAsync(c,auth,store,false,true));
        app.MapPost("/api/sandbox/invoice-numbering",(HttpContext c,IAuthorizationService auth,ISandboxNumberingStore store)=>EditAsync(c,auth,store,writes,false));
    }
    private static async Task<bool> Allowed(HttpContext c,IAuthorizationService auth)=>!string.IsNullOrWhiteSpace(c.User.Identity?.Name)
        &&(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded;
    public static async Task<IResult> ReadAsync(HttpContext c,IAuthorizationService auth,ISandboxNumberingStore store,bool writes)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);c.Response.Headers.CacheControl="no-store";
        try{return Results.Json(new{scope="local-sql-sandbox",actor=c.User.Identity!.Name,writesEnabled=writes,state=store.Read()},SandboxDraftApi.WireJson);}
        catch(Exception e)when(e is DbException or InvalidOperationException or TimeoutException){return Unavailable();}
    }
    public static async Task<IResult> EditAsync(HttpContext c,IAuthorizationService auth,ISandboxNumberingStore store,bool writes,bool validate)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);c.Response.Headers.CacheControl="no-store";
        if(!validate&&!writes)return Results.Json(new{error="ذخیرهٔ شماره‌گذاری در این نشست غیرفعال است."},statusCode:503);
        var origin=c.Request.Headers.Origin.ToString();if(origin.Length>0&&!string.Equals(origin,$"{c.Request.Scheme}://{c.Request.Host}",StringComparison.OrdinalIgnoreCase))return Results.StatusCode(403);
        Guid key=Guid.Empty;
        if(!validate&&(c.Request.Headers["Idempotency-Key"].Count!=1||!Guid.TryParseExact(c.Request.Headers["Idempotency-Key"],"D",out key)||key==Guid.Empty))return Results.BadRequest();
        try
        {
            var edit=await JsonSerializer.DeserializeAsync<NumberingEdit>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);
            if(edit is null||edit.NextText is null)return Results.BadRequest();
            var state=validate?store.Validate(edit):store.Save(key,c.User.Identity!.Name!,edit,DateTimeOffset.UtcNow);
            return Results.Json(new{valid=true,saved=!validate,state},SandboxDraftApi.WireJson);
        }
        catch(JsonException){return Results.BadRequest(new{error="ساختار شماره‌گذاری معتبر نیست."});}
        catch(DataValidationException e){return Results.BadRequest(new{error=e.Message});}
        catch(NumberingConflictException){return Results.Conflict(new{code="stale",error="شماره‌گذاری تغییر کرده است؛ نسخهٔ تازه را بخوانید."});}
        catch(NumberingRequestConflictException){return Results.Conflict(new{code="idempotency_conflict",error="کلید متعلق به محتوای یا هویت دیگری است؛ درخواست تازه نسازید."});}
        catch(Exception e)when(e is DbException or InvalidOperationException or TimeoutException){return Unavailable();}
    }
    private static IResult Unavailable()=>Results.Json(new{error="مسیر SQL شماره‌گذاری در دسترس نیست؛ مجوز/مهاجرت مستقل لازم است. نتیجهٔ ذخیره ممکن است نامشخص باشد؛ فقط همان کلید و محتوا را نگه دارید."},statusCode:503);
}
