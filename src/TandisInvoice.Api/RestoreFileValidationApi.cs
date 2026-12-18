using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Api;

public static class RestoreFileValidationApi
{
    public static void MapRestoreFileValidation(this WebApplication app)
    {
        var enabled=app.Configuration.GetValue<bool>("ManualRestoreValidation:Enabled");
        ManualBackupChannel Channel()=>ManualBackupChannel.Open(app.Configuration["ManualBackup:ChannelRoot"]??"",app.Configuration["ManualBackup:OperatorIdentity"]??"");
        app.MapGet("/api/sandbox/backup/restore-validation",async(HttpContext c,IAuthorizationService auth)=>
        {
            if(!await Allowed(c,auth))return Results.StatusCode(403);
            return Results.Ok(new{enabled,maxBytes=(long?)null,actor=c.User.Identity!.Name,liveRestoreEnabled=false});
        });
        app.MapPost("/api/sandbox/backup/restore-validation",(HttpContext c,IAuthorizationService auth)=>Upload(c,auth,enabled,Channel));
        app.MapGet("/api/sandbox/backup/restore-validation/{id}",async(string id,HttpContext c,IAuthorizationService auth)=>
        {
            if(!await Allowed(c,auth))return Results.StatusCode(403);if(!enabled)return Unavailable();
            if(!Guid.TryParseExact(id,"D",out var key)||key==Guid.Empty)return Results.BadRequest();
            try{return Results.Json(Channel().ReadRestore(key,c.User.Identity!.Name!));}
            catch(FileNotFoundException){return Results.NotFound(new{error="درخواست بررسی یافت نشد؛ فایل دوباره خودکار ارسال نشد."});}
            catch(UnauthorizedAccessException){return Results.StatusCode(403);}
            catch(Exception e)when(Expected(e)){return Unavailable();}
        });
    }
    private static async Task<bool> Allowed(HttpContext c,IAuthorizationService auth)
    {
        c.Response.Headers.CacheControl="no-store";c.Response.Headers.XContentTypeOptions="nosniff";
        return c.User.Identity?.IsAuthenticated==true&&!string.IsNullOrWhiteSpace(c.User.Identity.Name)&&(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded;
    }
    private static bool Expected(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or System.Security.Principal.IdentityNotMappedException or PlatformNotSupportedException;
    private static IResult Unavailable()=>Results.Json(new{error="بررسی فایل در دسترس نیست؛ فعال‌سازی کانال و اپراتور را از مسئول سیستم بخواهید."},statusCode:503);
    public static async Task<IResult> Upload(HttpContext c,IAuthorizationService auth,bool enabled,Func<ManualBackupChannel> channel)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);if(!enabled)return Unavailable();
        var origin=c.Request.Headers.Origin.ToString();
        if(origin.Length>0&&!origin.Equals($"{c.Request.Scheme}://{c.Request.Host}",StringComparison.OrdinalIgnoreCase))return Results.StatusCode(403);
        if(c.Request.ContentType!="application/octet-stream"||c.Request.Headers["Idempotency-Key"].Count!=1||!Guid.TryParseExact(c.Request.Headers["Idempotency-Key"],"D",out var id)||id==Guid.Empty||!long.TryParse(c.Request.Headers["X-File-Length"],out var length)||length<512||c.Request.ContentLength is {} actual&&actual!=length||c.Request.Query["name"].Count!=1)return Results.BadRequest(new{error="فایل .bak با اندازهٔ حداقل ۵۱۲ بایت و مشخصات معتبر انتخاب کنید."});
        var limit=c.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if(limit is null||limit.IsReadOnly)return Unavailable();
        try{limit.MaxRequestBodySize=length;}catch(InvalidOperationException){return Unavailable();}
        try{return Results.Json(await channel().UploadRestore(id,c.User.Identity!.Name!,c.Request.Query["name"].ToString(),length,c.Request.Headers["X-File-Sha256"].ToString(),c.Request.Body,c.RequestAborted),statusCode:202);}
        catch(OverflowException){return Results.BadRequest(new{error="اندازهٔ فایل یا ظرفیت موردنیاز خارج از محدودهٔ پردازش امن است؛ فایل منتشر نشد."});}
        catch(InvalidDataException){return Results.BadRequest(new{error="نام، اندازه یا هش فایل معتبر نیست یا با درخواست قبلی تطابق ندارد؛ فایل منتشر نشد."});}
        catch(OperationCanceledException){return Results.Json(new{error="بارگذاری به‌علت توقف پیشرفت یا لغو درخواست متوقف شد؛ نتیجه را با همان کلید بررسی کنید."},statusCode:408);}
        catch(UnauthorizedAccessException){return Results.StatusCode(403);}
        catch(Exception e)when(Expected(e)){return Unavailable();}
    }
}
