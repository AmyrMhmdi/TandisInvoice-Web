using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;
public static class SandboxProductApi
{
    public static void AddSandboxProducts(this IServiceCollection services,IConfiguration config,IHostEnvironment env)
    {
        var writes=config.GetValue<bool>("SandboxProducts:WritesEnabled");
        var units=config.GetValue<bool>("SandboxProducts:UnitManagementEnabled");
        var deactivate=config.GetValue<bool>("SandboxProducts:UnitDeactivationEnabled");
        var lifecycle=config.GetValue<bool>("SandboxProducts:UnitLifecycleEnabled");
        if(lifecycle&&!units)throw new InvalidOperationException("Unit lifecycle requires installed 021 and enabled unit management.");
        if(deactivate&&!units)throw new InvalidOperationException("Unit deactivation requires separately installed 020 and enabled unit management.");
        if(units&&!writes)throw new InvalidOperationException("Unit management requires explicitly enabled sandbox product writes.");
        if(writes&&(!env.IsDevelopment()||!config.GetValue<bool>("SandboxDraft:Enabled")||!config.GetValue<bool>("SandboxDraft:WindowsHttp")))
            throw new InvalidOperationException("Product writes require the local authenticated Development sandbox.");
        services.AddScoped<ISandboxProductStore>(_=>new SandboxProductStore(()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!,writes,units,deactivate,lifecycle));
    }
    public static void MapSandboxProducts(this WebApplication app)
    {
        var writes=app.Configuration.GetValue<bool>("SandboxProducts:WritesEnabled");
        app.MapGet("/api/sandbox/products",(HttpContext c,IAuthorizationService auth,ISandboxProductStore store)=>List(c,auth,store,writes));
        app.MapPost("/api/sandbox/products",(HttpContext c,IAuthorizationService auth,ISandboxProductStore store)=>Write(c,auth,store,writes));
    }
    public static async Task<IResult> List(HttpContext c,IAuthorizationService auth,ISandboxProductStore store,bool writes=false)
    {
        if(!(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded)return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        try
        {
            var category=c.Request.Query["category"].ToString();if(category.Length==0)category=ProductCategories.Concrete;
            if(category!=ProductSearch.AllCategories&&!ProductCategories.IsValid(category))throw new DataValidationException("دستهٔ کالا معتبر نیست.");
            var rows=store.Read();
            return Results.Json(new {scope="local-sql-sandbox",actor=c.User.Identity?.Name,writesEnabled=writes,unitDeleteEnabled=false,
                unitDeactivateEnabled=writes&&store.UnitDeactivationEnabled,
                unitLifecycleEnabled=writes&&store.UnitLifecycleEnabled,managementUnits=rows.ManagementUnits,
                categories=ProductCategories.All,categoryFilters=new[]{ProductSearch.AllCategories}.Concat(ProductCategories.All),
                products=ProductSearch.Search(rows.Products,c.Request.Query["search"],category),units=rows.Units},SandboxDraftApi.WireJson);
        }
        catch(DataValidationException e){return Results.BadRequest(new {error=e.Message});}
        catch(Exception e)when(e is DbException or InvalidOperationException or JsonException)
        {return Unavailable();}
    }
    public static async Task<IResult> Write(HttpContext c,IAuthorizationService auth,ISandboxProductStore store,bool enabled)
    {
        if(!(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded||string.IsNullOrWhiteSpace(c.User.Identity?.Name))return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        if(!enabled)return Results.Json(new {error="ثبت کالا به‌صورت پیش‌فرض غیرفعال است."},statusCode:503);
        var origin=c.Request.Headers.Origin.ToString();
        if(origin.Length>0&&!string.Equals(origin,$"{c.Request.Scheme}://{c.Request.Host}",StringComparison.OrdinalIgnoreCase))return Results.StatusCode(403);
        if(c.Request.Headers["Idempotency-Key"].Count!=1||!Guid.TryParseExact(c.Request.Headers["Idempotency-Key"],"D",out var key)||key==Guid.Empty)
            return Results.BadRequest(new {error="کلید یکتای درخواست لازم است."});
        var elapsed=Stopwatch.StartNew();var deactivating=false;var deleting=false;var stage="read_request";
        try
        {
            var options=new JsonSerializerOptions(SandboxDraftApi.WireJson){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
            var input=await JsonSerializer.DeserializeAsync<ProductWriteRequest>(c.Request.Body,options,c.RequestAborted);
            if(input is null)return Results.BadRequest(new {error="اطلاعات کالا لازم است."});
            deactivating=input.Operation=="DeactivateUnit";deleting=input.Operation=="DeleteUnit";
            // Release deferral: retain SQL/store implementation, but never dispatch deletion.
            if(deleting)return Results.BadRequest(new{code="unit_delete_deferred",error="حذف دائمی واحد در این نسخه غیرفعال است؛ از غیرفعال‌سازی استفاده کنید."});
            if(input.Operation=="DeleteUnit"&&!store.UnitManagementEnabled)return Results.Json(new{error="حذف واحد تا نصب و فعال‌سازی جداگانهٔ مدیریت واحدها غیرفعال است."},statusCode:503);
            if((input.UnitRevision is not null||input.Operation is "RenameUnit" or "ReactivateUnit")&&!store.UnitLifecycleEnabled)return Results.Json(new{error="مدیریت کامل واحدها هنوز فعال نشده است."},statusCode:503);
            if(input.Operation=="DeactivateUnit"&&!store.UnitDeactivationEnabled&&!store.UnitLifecycleEnabled)return Results.Json(new{error="کنارگذاشتن واحد تا نصب و فعال‌سازی جداگانهٔ 020 غیرفعال است."},statusCode:503);
            stage="prepare";var command=input.Prepare();
            stage="store_write";var result=store.Write(key,c.User.Identity!.Name!,command);
            stage="create_response";
            return Results.Json(result,SandboxDraftApi.WireJson);
        }
        catch(DataValidationException e){return Results.BadRequest(new {error=e.Message});}
        catch(JsonException){return Results.BadRequest(new {error="ساختار درخواست معتبر نیست."});}
        catch(DuplicateProductCodeException){return Results.Conflict(new {code="duplicate_code",error="کد کالا تکراری است؛ کد دیگری وارد کنید یا آن را خالی بگذارید."});}
        catch(ProductUnitConflictException){return Results.Conflict(new {code="unit_stale",error="واحد تغییر کرده یا یافت نشد؛ فهرست واحدها را دوباره بارگذاری کنید."});}
        catch(ProductWriteConflictException){return Results.Conflict(new {code="stale",error="کالا تغییر کرده یا یافت نشد؛ پیش از ذخیره دوباره باز کنید."});}
        catch(ProductRequestConflictException){return Results.Conflict(new {code="request_conflict",error="کلید با درخواست دیگری ثبت شده؛ درخواست تازه نسازید و نتیجهٔ قبلی را بررسی کنید."});}
        catch(Exception e)when(e is DbException or InvalidOperationException or TimeoutException or System.Data.DataException or JsonException)
        {
            if(deactivating||deleting)LogDeactivationFailure(c,key,stage,elapsed.ElapsedMilliseconds,e,deleting);
            return Unavailable();
        }
    }
    private static void LogDeactivationFailure(HttpContext c,Guid key,string stage,long elapsedMs,Exception error,bool deleting=false)
    {
        try
        {
            // Metadata only: exception messages/payloads may contain business data.
            var chain=new List<object>();
            for(Exception? e=error;e is not null&&chain.Count<8;e=e.InnerException)
                chain.Add(new{type=e.GetType().FullName,hresult=$"0x{e.HResult:X8}",
                    sqlNumber=e is DbException?e.GetType().GetProperty("Number")?.GetValue(e) as int?:null,
                    nativeError=e is System.ComponentModel.Win32Exception native?(int?)native.NativeErrorCode:null});
            var logger=c.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(deleting?"TandisInvoice.UnitDeletion":"TandisInvoice.UnitDeactivation");
            if(deleting)logger?.LogError(
                "TANDIS_UNIT_DELETION_FAILURE RequestKey={RequestKey} Stage={Stage} ElapsedMs={ElapsedMs} ExceptionType={ExceptionType} Exceptions={Exceptions}",
                key,stage,elapsedMs,error.GetType().FullName,JsonSerializer.Serialize(chain));
            else logger?.LogError(
                "TANDIS_UNIT_DEACTIVATION_FAILURE RequestKey={RequestKey} Stage={Stage} ElapsedMs={ElapsedMs} ExceptionType={ExceptionType} Exceptions={Exceptions}",
                key,stage,elapsedMs,error.GetType().FullName,JsonSerializer.Serialize(chain));
        }
        catch { /* Diagnostics must not change the existing response. */ }
    }
    private static IResult Unavailable()=>Results.Json(new {error="خواندن یا ذخیرهٔ کالا و واحد کامل نشد. اگر ثبت معلق است، درخواست تازه نسازید و ابتدا نتیجهٔ آن را بررسی کنید."},statusCode:503);
}
