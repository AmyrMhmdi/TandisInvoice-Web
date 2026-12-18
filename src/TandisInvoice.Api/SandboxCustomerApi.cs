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

public static class SandboxCustomerApi
{
    public static void AddSandboxCustomers(this IServiceCollection services,IConfiguration config,IHostEnvironment env)
    {
        var enabled=config.GetValue<bool>("SandboxCustomers:WritesEnabled");
        if(enabled&&(!env.IsDevelopment()||!config.GetValue<bool>("SandboxDraft:Enabled")||!config.GetValue<bool>("SandboxDraft:WindowsHttp")))
            throw new InvalidOperationException("Customer writes require the authenticated local Development sandbox.");
        services.AddScoped<ISandboxCustomerWriter>(_=>new SandboxCustomerWriteStore(
            ()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!,enabled));
    }
    public static void MapSandboxCustomers(this WebApplication app)
    {
        app.MapGet("/api/sandbox/customers", (HttpContext context, IAuthorizationService auth, SandboxInvoiceCatalog catalog) =>
            HandleAsync(context, auth, catalog.Read,app.Configuration.GetValue<bool>("SandboxCustomers:WritesEnabled")));
        app.MapPost("/api/sandbox/customers",(HttpContext context,IAuthorizationService auth,ISandboxCustomerWriter writer)=>
            SaveAsync(context,auth,writer,app.Configuration.GetValue<bool>("SandboxCustomers:WritesEnabled")));
    }

    // The existing catalogue owns the SQL transaction/lock and calls only installed procedures.
    // Core search returns detached read models; read and write authorization share the trusted Windows policy.
    public static async Task<IResult> HandleAsync(HttpContext context, IAuthorizationService auth, Func<SandboxCatalogRows> read,bool writesEnabled=false)
    {
        if (!(await auth.AuthorizeAsync(context.User, null, SandboxDraftApi.Policy)).Succeeded)
            return Results.StatusCode(403);
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            var customers = CustomerSearch.Search(read().Customers, context.Request.Query["search"].ToString());
            return Results.Json(new { scope = "local-sql-sandbox", readOnly = true, writesEnabled,actor=context.User.Identity?.Name,customers }, SandboxDraftApi.WireJson);
        }
        catch (Exception error) when (error is DbException or InvalidOperationException or JsonException)
        {
            return Results.Json(new { error = "دریافت خریداران SQL انجام نشد؛ ورود ویندوز و اتصال آزمایشی را بررسی کنید." }, statusCode:503);
        }
    }

    public static async Task<IResult> SaveAsync(HttpContext c,IAuthorizationService auth,ISandboxCustomerWriter writer,bool enabled)
    {
        if(!(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded||string.IsNullOrWhiteSpace(c.User.Identity?.Name))return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        if(!enabled)return Results.Json(new {error="ثبت خریدار SQL به‌صورت پیش‌فرض غیرفعال است."},statusCode:503);
        // Custom request key + same-origin browser requests; never accept client actor fields.
        var origin=c.Request.Headers.Origin.ToString();
        if(origin.Length>0&&!string.Equals(origin,$"{c.Request.Scheme}://{c.Request.Host}",StringComparison.OrdinalIgnoreCase))return Results.StatusCode(403);
        if(c.Request.Headers["Idempotency-Key"].Count!=1||!Guid.TryParseExact(c.Request.Headers["Idempotency-Key"],"D",out var key)||key==Guid.Empty)
            return Results.BadRequest(new {error="کلید یکتای معتبر لازم است؛ برای تکرار فقط همان کلید و محتوا را بفرستید."});
        try
        {
            var options=new JsonSerializerOptions(SandboxDraftApi.WireJson){UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow};
            var request=await JsonSerializer.DeserializeAsync<CustomerSaveRequest>(c.Request.Body,options,c.RequestAborted);
            if(request is null)return Results.BadRequest(new {error="اطلاعات خریدار لازم است."});
            var saved=writer.Save(key,c.User.Identity!.Name!,request.Prepare());
            return Results.Json(new {customer=saved,saved=true},SandboxDraftApi.WireJson);
        }
        catch(DataValidationException e){return Results.BadRequest(new {error=e.Message});}
        catch(JsonException){return Results.BadRequest(new {error="ساختار اطلاعات خریدار معتبر نیست."});}
        catch(CustomerWriteConflictException){return Results.Conflict(new {error="رکورد تغییر کرده یا کلید درخواست با محتوای دیگری ثبت شده؛ فهرست را دوباره بخوانید."});}
        catch(Exception e)when(e is DbException or InvalidOperationException or TimeoutException or System.Data.DataException)
        {return Results.Json(new {error="نتیجهٔ ذخیره نامشخص است؛ فقط همان درخواست را دوباره ارسال کنید. نصب جداگانهٔ 008 لازم است."},statusCode:503);}
    }
}
