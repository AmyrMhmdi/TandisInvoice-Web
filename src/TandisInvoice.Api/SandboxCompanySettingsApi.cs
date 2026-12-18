using System.Data;
using System.Data.Common;
using System.Globalization;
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

public static class SandboxCompanySettingsApi
{
    public static void AddSandboxCompanySettings(this IServiceCollection services, IConfiguration config, IHostEnvironment environment)
    {
        var writes = config.GetValue<bool>("SandboxCompanySettings:WritesEnabled");
        if (writes && (!environment.IsDevelopment()
            || !config.GetValue<bool>("SandboxDraft:Enabled") || !config.GetValue<bool>("SandboxDraft:WindowsHttp")))
            throw new InvalidOperationException("Company writes require the authenticated local Development sandbox.");
        services.AddScoped<ISandboxCompanySettingsReader>(_ => new SandboxCompanySettingsReader(
            () => DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!,
            config.GetValue<bool>("SandboxDraft:Enabled")));
        services.AddScoped<ISandboxCompanySettingsWriter>(_ => new SandboxCompanySettingsWriter(
            () => DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!, writes));
    }

    public static void MapSandboxCompanySettings(this WebApplication app)
    {
        var writes = app.Configuration.GetValue<bool>("SandboxCompanySettings:WritesEnabled");
        app.MapGet("/api/sandbox/company-settings", (HttpContext c, IAuthorizationService auth, ISandboxCompanySettingsReader reader) => ReadAsync(c, auth, reader, writes));
        app.MapPost("/api/sandbox/company-settings/validate", ValidateAsync);
        app.MapPost("/api/sandbox/company-settings", (HttpContext c, IAuthorizationService auth, ISandboxCompanySettingsWriter writer) => SaveAsync(c, auth, writer, writes));
    }

    public static async Task<IResult> ReadAsync(HttpContext context, IAuthorizationService authorization,
        ISandboxCompanySettingsReader reader, bool writesEnabled = false)
    {
        if (!(await authorization.AuthorizeAsync(context.User, null, SandboxDraftApi.Policy)).Succeeded)
            return Results.StatusCode(403);
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            var settings = reader.Read();
            return Results.Json(new { scope = "local-sql-sandbox", readOnly = true, writesEnabled, actor = context.User.Identity?.Name, settings,
                taxPercentText = ((decimal)settings.DefaultTaxBasisPoints / 100).ToString("0.##", CultureInfo.InvariantCulture) },
                SandboxDraftApi.WireJson);
        }
        catch (Exception e) when (e is DbException or DataException or InvalidOperationException or JsonException or KeyNotFoundException or FormatException or OverflowException)
        {
            return Results.Json(new { error = "تنظیمات SQL خوانده نشد؛ رکورد شرکت یا اتصال در دسترس نیست. دادهٔ نمایشی جایگزین نشد." }, statusCode: 503);
        }
    }

    public static async Task<IResult> ValidateAsync(HttpContext c, IAuthorizationService auth)
    {
        if (!(await auth.AuthorizeAsync(c.User, null, SandboxDraftApi.Policy)).Succeeded) return Results.StatusCode(403);
        c.Response.Headers.CacheControl = "no-store";
        try
        {
            var input = await JsonSerializer.DeserializeAsync<CompanyEditInput>(c.Request.Body, SandboxDraftApi.WireJson, c.RequestAborted);
            if (input is null) return Results.BadRequest();
            var fieldErrors = input.ValidateFields();
            if (fieldErrors.Count > 0) return Results.BadRequest(new { error = "فیلدهای مشخص‌شده را اصلاح کنید.", fieldErrors });
            return Results.Json(new { valid = true, fields = input.Normalize() }, SandboxDraftApi.WireJson);
        }
        catch (DataValidationException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (JsonException) { return Results.BadRequest(new { error = "ساختار اطلاعات شرکت معتبر نیست." }); }
    }

    public static async Task<IResult> SaveAsync(HttpContext c, IAuthorizationService auth, ISandboxCompanySettingsWriter writer, bool enabled)
    {
        if (!(await auth.AuthorizeAsync(c.User, null, SandboxDraftApi.Policy)).Succeeded || string.IsNullOrWhiteSpace(c.User.Identity?.Name)) return Results.StatusCode(403);
        c.Response.Headers.CacheControl = "no-store";
        if (!enabled) return Results.Json(new { error = "ذخیرهٔ شرکت غیرفعال است؛ مجوز جداگانه لازم است." }, statusCode: 503);
        var origin = c.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !string.Equals(origin, $"{c.Request.Scheme}://{c.Request.Host}", StringComparison.OrdinalIgnoreCase)) return Results.StatusCode(403);
        if (c.Request.Headers["Idempotency-Key"].Count != 1 || !Guid.TryParseExact(c.Request.Headers["Idempotency-Key"], "D", out var key) || key == Guid.Empty)
            return Results.BadRequest(new { error = "کلید معتبر درخواست لازم است." });
        try
        {
            var request = await JsonSerializer.DeserializeAsync<CompanySaveRequest>(c.Request.Body, SandboxDraftApi.WireJson, c.RequestAborted);
            if (request is null) return Results.BadRequest();
            if (request.Input is { } input)
            {
                var fieldErrors = input.ValidateFields();
                if (fieldErrors.Count > 0) return Results.BadRequest(new { error = "فیلدهای مشخص‌شده را اصلاح کنید.", fieldErrors });
            }
            var fields = writer.Save(key, c.User.Identity!.Name!, request.Prepare());
            return Results.Json(new { saved = true, fields }, SandboxDraftApi.WireJson);
        }
        catch (DataValidationException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (JsonException) { return Results.BadRequest(new { error = "ساختار اطلاعات شرکت معتبر نیست." }); }
        catch (CompanySettingsStaleException) { return Results.Conflict(new { code = "stale", error = "تنظیمات شرکت تغییر کرده یا یافت نشد؛ ویرایش محلی حفظ شد. دوباره بخوانید." }); }
        catch (CompanySettingsRequestConflictException) { return Results.Conflict(new { code = "request_conflict", error = "کلید درخواست متعلق به هویت یا محتوای دیگری است؛ درخواست تازه نسازید." }); }
        catch (Exception e) when (e is DbException or DataException or InvalidOperationException or TimeoutException)
        { return Results.Json(new { error = "نتیجهٔ ذخیره نامشخص است؛ فقط همان کلید و محتوا را دستی تکرار کنید. درخواست تازه نسازید." }, statusCode: 503); }
    }
}
