using System.Text.Json;
using System.Data.Common;
using System.IO;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;

public static class SandboxInvoiceLifecycleApi
{
    public static void AddSandboxInvoiceLifecycle(this IServiceCollection services,IConfiguration config,IHostEnvironment env)
    {
        if(config.GetValue<bool>("SandboxInvoiceLifecycle:WritesEnabled")&&(!env.IsDevelopment()
            ||!config.GetValue<bool>("SandboxDraft:Enabled")||!config.GetValue<bool>("SandboxDraft:WindowsHttp")))
            throw new InvalidOperationException("Authenticated local sandbox required for lifecycle writes.");
        // Intentionally no SQL fallback. A future reviewed adapter and VERIFIED
        // checkpoint service must be registered explicitly; a flag cannot invent them.
        var storage=config.GetValue<bool>("SandboxInvoiceLifecycle:StorageEnabled");
        var atomicCorrection=config.GetValue<bool>("SandboxInvoiceLifecycle:AtomicCorrectionEnabled");
        if(atomicCorrection&&(!storage||!config.GetValue<bool>("SandboxInvoiceLifecycle:WritesEnabled")))
            throw new InvalidOperationException("Atomic correction requires explicitly enabled authenticated lifecycle storage and writes.");
        if(storage&&(!env.IsDevelopment()||!config.GetValue<bool>("SandboxDraft:Enabled")||!config.GetValue<bool>("SandboxDraft:WindowsHttp")))
            throw new InvalidOperationException("Local authenticated sandbox required for lifecycle storage.");
        DbConnection Connection()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()
            ??throw new InvalidOperationException("SQL provider unavailable.");
        services.TryAddScoped(_=>new SandboxInvoiceOutputGate(Connection,storage));
        services.TryAddScoped<IInvoiceLifecycleRepository>(s=>storage
            ?new SandboxInvoiceLifecycleStore(Connection,true,s.GetRequiredService<SandboxInvoiceOutputGate>(),atomicCorrection,config.GetValue<bool>("SandboxExcel:StorageEnabled"))
            :new UnavailableInvoiceLifecycleRepository());
        services.TryAddScoped<IVerifiedInvoiceLifecycleBackup>(s=>storage
            ?new SandboxLifecycleCheckpoint(Connection,s.GetRequiredService<SandboxInvoiceOutputGate>(),
                config["SandboxInvoiceLifecycle:CheckpointDirectory"]??"",config.GetValue<bool>("SandboxInvoiceLifecycle:VerifiedCheckpointsEnabled"))
            :new UnavailableInvoiceLifecycleBackup());
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<InvoiceLifecycleApplication>();
    }
    public static void MapSandboxInvoiceLifecycle(this WebApplication app)
    {
        app.MapGet("/api/sandbox/invoices/{id:long}/lifecycle",(long id,HttpContext c,IAuthorizationService auth,
            ISandboxDraftStorage invoices,InvoiceLifecycleApplication application)=>CapabilitiesAsync(id,c,auth,invoices,application,
                app.Configuration.GetValue<bool>("SandboxInvoiceLifecycle:WritesEnabled")));
        app.MapPost("/api/sandbox/invoices/lifecycle",(HttpContext c,IAuthorizationService auth,InvoiceLifecycleApplication application,
            TimeProvider clock)=>WriteAsync(c,auth,application,app.Configuration.GetValue<bool>("SandboxInvoiceLifecycle:WritesEnabled"),clock.GetUtcNow()));
        app.MapGet("/api/sandbox/invoices/{id:long}/lifecycle-history",HistoryAsync);
        app.MapGet("/api/sandbox/invoices/{id:long}/lifecycle-history/{index:int}/print-preview",ArchivePrintAsync);
    }
    private static async Task<bool> Allowed(HttpContext c,IAuthorizationService auth)=>
        !string.IsNullOrWhiteSpace(c.User.Identity?.Name)&&(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded;

    public static async Task<IResult> CapabilitiesAsync(long id,HttpContext c,IAuthorizationService auth,
        ISandboxDraftStorage invoices,InvoiceLifecycleApplication application,bool enabled)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        if(id<=0)return Results.BadRequest();
        var document=invoices.Atomic(tx=>tx.Read(id)?.Document);
        if(document is null)return Results.NotFound();
        var blocker=!application.StorageReady?application.StorageBlocker:!enabled?"ثبت lifecycle در این session غیرفعال است.":"";
        var cancelAccess=blocker.Length==0?application.Access(id,"Cancel",DateTimeOffset.UtcNow):new CorrectionAccess(false,blocker);
        var replaceAccess=blocker.Length==0?application.Access(id,"Replace",DateTimeOffset.UtcNow):new CorrectionAccess(false,blocker);
        var correctAccess=blocker.Length==0?application.Access(id,"Correct",DateTimeOffset.UtcNow):new CorrectionAccess(false,blocker);
        var excelReady=document.ExcelSync is null or {State:ExcelSyncState.Completed};
        var excelBlocker=excelReady?"":"وضعیت همگام‌سازی قدیمی Excel به بررسی ایمن نیاز دارد.";
        return Results.Json(new{document.Id,document.Revision,document.Status,
            cancel=new{enabled=cancelAccess.Allowed&&excelReady&&document.Status==InvoiceStatus.Issued,
                reason=!cancelAccess.Allowed?cancelAccess.Message:excelBlocker.Length>0?excelBlocker:""},
            replace=new{enabled=replaceAccess.Allowed&&excelReady&&document.Status==InvoiceStatus.Cancelled,
                reason=!replaceAccess.Allowed?replaceAccess.Message:excelBlocker.Length>0?excelBlocker:""},
            correct=new{enabled=correctAccess.Allowed&&application.CorrectionReady&&document.Status==InvoiceStatus.Issued,
                reason=correctAccess.Message},
            backupReady=application.CorrectionReady,backupBlocker=application.BackupBlocker,historyAvailable=application.StorageReady},SandboxDraftApi.WireJson);
    }
    public static async Task<IResult> WriteAsync(HttpContext c,IAuthorizationService auth,InvoiceLifecycleApplication application,bool enabled,DateTimeOffset at)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        if(!enabled||!application.StorageReady)return Results.Json(new{code="unavailable",error=!application.StorageReady?application.StorageBlocker:"ثبت lifecycle غیرفعال است."},statusCode:503);
        var origin=c.Request.Headers.Origin.ToString();
        if(origin.Length>0&&!string.Equals(origin,$"{c.Request.Scheme}://{c.Request.Host}",StringComparison.OrdinalIgnoreCase))return Results.StatusCode(403);
        if(c.Request.Headers["Idempotency-Key"].Count!=1||!Guid.TryParseExact(c.Request.Headers["Idempotency-Key"],"D",out var key)||key==Guid.Empty)return Results.BadRequest(new{error="کلید معتبر لازم است."});
        try
        {
            var request=await JsonSerializer.DeserializeAsync<InvoiceLifecycleRequest>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);
            if(request is null)return Results.BadRequest();
            var saved=application.Execute(key,c.User.Identity!.Name!,request,at);
            return Results.Json(SandboxDraftApi.ToEditor(saved.Document),SandboxDraftApi.WireJson);
        }
        catch(JsonException){return Results.BadRequest(new{error="ساختار درخواست lifecycle معتبر نیست."});}
        catch(DataValidationException e){return Results.BadRequest(new{error=e.Message});}
        catch(InvoiceLifecycleConflictException){return Results.Conflict(new{code="revision_conflict",error="فاکتور یا پشتیبان مبنا تغییر کرده است؛ نسخهٔ تازه را باز کنید."});}
        catch(InvoiceLifecycleRequestConflictException){return Results.Conflict(new{code="idempotency_conflict",error="کلید متعلق به محتوای یا هویت دیگری است؛ درخواست تازه نسازید."});}
        catch(InvalidOperationException e){return Results.Json(new{code="unavailable",error=application.StorageReady?"پیش‌نیاز ایمن lifecycle فراهم نیست؛ کلید و محتوای درخواست را حفظ کنید.":e.Message},statusCode:503);}
        catch(Exception e)when(e is DbException or IOException or TimeoutException or UnauthorizedAccessException)
        {return Results.Json(new{code="unavailable",error="نتیجه قطعی نیست؛ فقط همان کلید و محتوا را حفظ کنید. خودکار تکرار نشد."},statusCode:503);}
    }
    public static async Task<IResult> HistoryAsync(long id,HttpContext c,IAuthorizationService auth,IInvoiceLifecycleRepository repository)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        if(id<=0)return Results.BadRequest();
        if(!repository.Available)return Results.Json(new{error=repository.Blocker},statusCode:503);
        return repository.Atomic(tx=>{
            if(tx.Read(id) is null)return (IResult)Results.NotFound();
            tx.VerifyArchive(id);return Results.Json(new{id,history=tx.History(id)},SandboxDraftApi.WireJson);
        });
    }
    public static async Task<IResult> ArchivePrintAsync(long id,int index,HttpContext c,IAuthorizationService auth,IInvoiceLifecycleRepository repository)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);c.Response.Headers.CacheControl="no-store";
        if(id<=0||index<0)return Results.BadRequest();if(!repository.Available)return Results.Json(new{error="بایگانی در دسترس نیست."},statusCode:503);
        try{return repository.Atomic<IResult>(tx=>{if(tx.Read(id) is null)return Results.NotFound();var history=tx.History(id);return index>=history.Count?Results.NotFound():Results.Json(InvoicePrintProjection.Archive(id,index,history[index],history),SandboxDraftApi.WireJson);});}
        catch(Exception e)when(e is DataValidationException or DbException or JsonException or InvalidOperationException or ArgumentException or System.IO.InvalidDataException){return Results.Json(new{error="نسخهٔ بایگانی قابل تأیید نیست؛ چاپ متوقف شد."},statusCode:503);}
    }
}
