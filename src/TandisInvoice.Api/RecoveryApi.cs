using System.IO;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using TandisInvoice.Infrastructure.Backup;
namespace TandisInvoice.Api;
public static class RecoveryApi
{
    private const string Base="/api/sandbox/backup/recovery/";
    private sealed record Confirmation(Guid Token,string Sha256,string ConfirmationText);
    private static ManualBackupChannel Channel(IConfiguration config)=>ManualBackupChannel.Open(config["ManualBackup:ChannelRoot"]??"",config["ManualBackup:OperatorIdentity"]??"");
    public static void MapRecovery(this WebApplication app)
    {
        app.MapGet("/api/sandbox/backup/recovery",async(HttpContext c)=>
        {
            c.Response.Headers.CacheControl="no-store";if(!await Allowed(c))return Results.StatusCode(403);
            return Results.Ok(new{enabled=app.Configuration.GetValue<bool>("Recovery:Enabled"),live=app.Configuration.GetValue<bool>("Recovery:AllowLiveCutover")});
        });
        app.MapGet(Base+"epoch",async(HttpContext c,RestoreMaintenanceCoordinator coordinator)=>!await Allowed(c)?Results.StatusCode(403):Results.Ok(new{epoch=coordinator.DatabaseEpoch}));
        app.MapPost(Base+"{id:guid}/prepare",async(Guid id,HttpContext c)=>
        {
            if(!await Allowed(c)||!ReconstructionApi.SameOrigin(c))return Results.StatusCode(403);
            if(!app.Configuration.GetValue<bool>("Recovery:Enabled"))return Results.StatusCode(503);
            if(!Key(c,id)||c.Request.ContentLength is >0)return Results.BadRequest();
            try{return Results.Json(await Channel(app.Configuration).RequestRecoveryPreparationAsync(id,c.User.Identity!.Name!,c.RequestAborted),statusCode:202);}
            catch(Exception e)when(Expected(e)){return Failure();}
        });
        app.MapPost(Base+"{id:guid}/confirm",async(Guid id,HttpContext c)=>
        {
            if(!await Allowed(c)||!ReconstructionApi.SameOrigin(c))return Results.StatusCode(403);
            if(!app.Configuration.GetValue<bool>("Recovery:Enabled")||!app.Configuration.GetValue<bool>("Recovery:AllowLiveCutover"))return Results.StatusCode(503);
            if(!Key(c,id))return Results.BadRequest();
            try
            {
                var input=await JsonSerializer.DeserializeAsync<Confirmation>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);if(input is null)return Results.BadRequest();
                return Results.Json(await Channel(app.Configuration).ConfirmRecoveryAsync(id,c.User.Identity!.Name!,input.Token,input.Sha256,input.ConfirmationText,c.RequestAborted),statusCode:202);
            }
            catch(Exception e)when(Expected(e)){return Failure();}
        });
    }
    // Exact authenticated GET-only control plane: protected file status, no SQL or write access.
    // It terminates the request itself and never invokes downstream endpoints outside the drain counter.
    public static async Task<bool> TryHandleStatus(HttpContext c)
    {
        var path=c.Request.Path.Value??"";
        var readiness=path==Base+"readiness";Guid id=Guid.Empty;
        if(!HttpMethods.IsGet(c.Request.Method)||(!readiness&&(!path.StartsWith(Base,StringComparison.Ordinal)||!Guid.TryParseExact(path[Base.Length..],"D",out id)||id==Guid.Empty)))return false;
        c.Response.Headers.CacheControl="no-store";c.Response.Headers.XContentTypeOptions="nosniff";
        if(c.User.Identity?.IsAuthenticated!=true)
        {try{var authenticated=await c.AuthenticateAsync();if(authenticated.Succeeded)c.User=authenticated.Principal!;}catch(InvalidOperationException){c.Response.StatusCode=403;return true;}}
        if(!await Allowed(c)){c.Response.StatusCode=403;return true;}
        if(readiness)
        {
            try
            {
                var snapshot=c.RequestServices.GetRequiredService<RestoreMaintenanceCoordinator>().Readiness();
                c.Response.StatusCode=snapshot.MaintenanceReady?200:503;await c.Response.WriteAsJsonAsync(snapshot);
            }
            catch(Exception e)when(Expected(e)){c.Response.StatusCode=503;await c.Response.WriteAsJsonAsync(new{error="آمادگی نگه‌داری تأیید نشد؛ نوشتن همچنان بسته است."});}
            return true;
        }
        try{await c.Response.WriteAsJsonAsync(Channel(c.RequestServices.GetRequiredService<IConfiguration>()).ReadRecovery(id,c.User.Identity!.Name!));}
        catch(Exception e)when(Expected(e)){c.Response.StatusCode=503;await c.Response.WriteAsJsonAsync(new{error="نتیجهٔ بازیابی هنوز تأیید نشده است؛ درخواست تازه نفرستید."});}
        return true;
    }
    private static bool Key(HttpContext c,Guid id)=>c.Request.Headers["Idempotency-Key"].Count==1&&Guid.TryParseExact(c.Request.Headers["Idempotency-Key"],"D",out var key)&&key==id&&id!=Guid.Empty;
    private static bool Expected(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or System.Security.Principal.IdentityNotMappedException;
    private static IResult Failure()=>Results.Json(new{error="عملیات بازیابی تأیید نشد؛ همان درخواست را نگه دارید و آمادگی اپراتور یا وضعیت نگه‌داری را بررسی کنید."},statusCode:503);
    private static async Task<bool> Allowed(HttpContext c)=>c.User.Identity?.IsAuthenticated==true&&(await c.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded;
}
