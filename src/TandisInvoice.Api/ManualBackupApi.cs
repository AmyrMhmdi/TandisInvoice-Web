using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Api;

public static class ManualBackupApi
{
    public static void MapManualBackup(this WebApplication app)
    {
        var enabled=app.Configuration.GetValue<bool>("ManualBackup:Enabled");
        IManualBackupChannel Channel(){var channel=ManualBackupChannel.Open(app.Configuration["ManualBackup:ChannelRoot"]??"",app.Configuration["ManualBackup:OperatorIdentity"]??"");channel.RequireWorkerReadiness=true;return channel;}
        app.MapGet("/api/sandbox/backup/manual",(HttpContext c,IAuthorizationService auth)=>Capabilities(c,auth,enabled,Channel));
        app.MapPost("/api/sandbox/backup/manual",(HttpContext c,IAuthorizationService auth)=>Request(c,auth,enabled,Channel));
        app.MapGet("/api/sandbox/backup/manual/{id}",(string id,HttpContext c,IAuthorizationService auth)=>Status(id,c,auth,enabled,Channel));
        app.MapGet("/api/sandbox/backup/manual/{id}/file",(string id,HttpContext c,IAuthorizationService auth)=>Download(id,c,auth,enabled,Channel));
    }
    private static async Task<bool> Allowed(HttpContext c,IAuthorizationService auth)
    {
        c.Response.Headers.CacheControl="no-store";
        c.Response.Headers.XContentTypeOptions="nosniff";
        return c.User.Identity?.IsAuthenticated==true&&!string.IsNullOrWhiteSpace(c.User.Identity.Name)&&(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded;
    }
    private static IResult Unavailable()=>Results.Json(new{error="سرویس پشتیبان آماده نیست یا ارتباط آن قطع شده است؛ کلید درخواست حفظ می‌شود. راه‌انداز برنامه را دوباره اجرا کنید؛ درخواست نامشخص را تکرار نکنید."},statusCode:503);
    private static bool Expected(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or System.Security.Principal.IdentityNotMappedException or PlatformNotSupportedException;
    private static bool Key(string text,out Guid id)=>Guid.TryParseExact(text,"D",out id)&&id!=Guid.Empty;
    public static async Task<IResult> Capabilities(HttpContext c,IAuthorizationService auth,bool enabled,Func<IManualBackupChannel> channel)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        if(!enabled)return Results.Ok(new{enabled=false,coverage="DATABASE-ONLY",actor=c.User.Identity!.Name,message="پشتیبان دستی هنوز توسط مسئول سیستم آماده‌سازی نشده است."});
        try{_ = channel();return Results.Ok(new{enabled=true,coverage="DATABASE-ONLY",actor=c.User.Identity!.Name,message="پشتیبان فقط شامل داده‌های دیتابیس است."});}
        catch(Exception e)when(Expected(e)){return Unavailable();}
    }
    public static async Task<IResult> Request(HttpContext c,IAuthorizationService auth,bool enabled,Func<IManualBackupChannel> channel)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        if(!enabled)return Unavailable();
        var origin=c.Request.Headers.Origin.ToString();
        if(origin.Length>0&&!string.Equals(origin,$"{c.Request.Scheme}://{c.Request.Host}",StringComparison.OrdinalIgnoreCase))return Results.StatusCode(403);
        if(c.Request.Headers["Idempotency-Key"].Count!=1||!Key(c.Request.Headers["Idempotency-Key"].ToString(),out var id)||c.Request.ContentLength is >0)return Results.BadRequest(new{error="کلید معتبر برای درخواست پشتیبان لازم است؛ مسیر یا فرمانی پذیرفته نمی‌شود."});
        try{var store=channel();store.Request(id,c.User.Identity!.Name!);return Results.Json(store.Read(id,c.User.Identity.Name!),statusCode:202);}
        catch(UnauthorizedAccessException){return Results.StatusCode(403);}
        catch(Exception e)when(Expected(e)){return Unavailable();}
    }
    public static async Task<IResult> Status(string key,HttpContext c,IAuthorizationService auth,bool enabled,Func<IManualBackupChannel> channel)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        if(!enabled)return Unavailable();if(!Key(key,out var id))return Results.BadRequest();
        try{return Results.Json(channel().Read(id,c.User.Identity!.Name!));}
        catch(FileNotFoundException){return Results.NotFound(new{error="درخواست پشتیبان یافت نشد؛ درخواست تازه خودکار ایجاد نشد."});}
        catch(UnauthorizedAccessException){return Results.StatusCode(403);}
        catch(Exception e)when(Expected(e)){return Unavailable();}
    }
    public static async Task<IResult> Download(string key,HttpContext c,IAuthorizationService auth,bool enabled,Func<IManualBackupChannel> channel)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        if(!enabled)return Unavailable();if(!Key(key,out var id))return Results.BadRequest();
        try{var file=channel().Download(id,c.User.Identity!.Name!);return Results.File(file.Stream,"application/octet-stream",file.FileName,enableRangeProcessing:false);}
        catch(FileNotFoundException){return Results.NotFound();}
        catch(UnauthorizedAccessException){return Results.StatusCode(403);}
        catch(Exception e)when(Expected(e)){return Unavailable();}
    }
}
