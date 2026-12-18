using System.Data;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;

public sealed record BankEditInput(
    [property: JsonRequired] long? Id, [property: JsonRequired] long Revision,
    [property: JsonRequired] string BankName, [property: JsonRequired] string IbanDigits,
    [property: JsonRequired] string CardNumber, [property: JsonRequired] string Information,
    [property: JsonRequired] bool IsDefault)
{
    public BankSaveRequest Prepare()
    {
        if (BankName is null || IbanDigits is null || CardNumber is null || Information is null)
            throw new DataValidationException("تمام فیلدهای حساب باید صریح باشند.");
        static string Digits(string value)=>string.Concat(PersianInput.NormalizeDigits(value).Where(c=>!char.IsWhiteSpace(c)));
        return BankSaveApplication.Normalize(new(Id, Revision, BankName,
            PersianInput.IbanFromDigits(Digits(IbanDigits)), Digits(CardNumber), Information, IsDefault));
    }
}
public static class SandboxBankWriteApi
{
    public static void AddSandboxBankWrites(this IServiceCollection services, IConfiguration config, IHostEnvironment env)
    {
        var enabled = config.GetValue<bool>("SandboxBank:WritesEnabled");
        if (enabled && (!env.IsDevelopment() || !config.GetValue<bool>("SandboxDraft:Enabled") || !config.GetValue<bool>("SandboxDraft:WindowsHttp")))
            throw new InvalidOperationException("Authenticated local sandbox required for bank writes.");
        services.AddScoped<IIdempotentSandboxBankStore>(_ => new IdempotentSandboxBankStore(
            () => DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!, enabled));
    }
    public static void MapSandboxBankWrites(this WebApplication app)
    {
        app.MapPost("/api/sandbox/bank-accounts/validate", ValidateAsync);
        app.MapPost("/api/sandbox/bank-accounts", (HttpContext c, IAuthorizationService auth, BankSaveApplication application, IIdempotentSandboxBankStore store) =>
            SaveAsync(c, auth, application, store, app.Configuration.GetValue<bool>("SandboxBank:WritesEnabled")));
    }
    public static async Task<IResult> ValidateAsync(HttpContext c, IAuthorizationService auth)
    {
        if (!(await auth.AuthorizeAsync(c.User, null, SandboxDraftApi.Policy)).Succeeded) return Results.StatusCode(403);
        c.Response.Headers.CacheControl = "no-store";
        try
        {
            var input = await JsonSerializer.DeserializeAsync<BankEditInput>(c.Request.Body, SandboxDraftApi.WireJson, c.RequestAborted);
            return input is null ? Results.BadRequest() : Results.Json(new { valid = true, fields = input.Prepare() }, SandboxDraftApi.WireJson);
        }
        catch (DataValidationException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (BankRevisionConflictException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (JsonException) { return Results.BadRequest(new { error = "ساختار اطلاعات حساب معتبر نیست." }); }
    }
    public static async Task<IResult> SaveAsync(HttpContext c, IAuthorizationService auth, BankSaveApplication application, IIdempotentSandboxBankStore store, bool enabled)
    {
        if (!(await auth.AuthorizeAsync(c.User, null, SandboxDraftApi.Policy)).Succeeded || string.IsNullOrWhiteSpace(c.User.Identity?.Name)) return Results.StatusCode(403);
        c.Response.Headers.CacheControl = "no-store";
        if (!enabled) return Results.Json(new { error = "ذخیرهٔ حساب غیرفعال است؛ مجوز جداگانه لازم است." }, statusCode: 503);
        var origin = c.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !string.Equals(origin, $"{c.Request.Scheme}://{c.Request.Host}", StringComparison.OrdinalIgnoreCase)) return Results.StatusCode(403);
        if (c.Request.Headers["Idempotency-Key"].Count != 1 || !Guid.TryParseExact(c.Request.Headers["Idempotency-Key"], "D", out var key) || key == Guid.Empty)
            return Results.BadRequest(new { error = "کلید معتبر درخواست لازم است." });
        try
        {
            var input = await JsonSerializer.DeserializeAsync<BankEditInput>(c.Request.Body, SandboxDraftApi.WireJson, c.RequestAborted);
            if (input is null) return Results.BadRequest();
            var bank = await application.SaveOnceAsync(key, input.Prepare(), store, c.RequestAborted);
            return Results.Json(new { saved = true, bank }, SandboxDraftApi.WireJson);
        }
        catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
        catch (DataValidationException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (JsonException) { return Results.BadRequest(new { error = "ساختار اطلاعات حساب معتبر نیست." }); }
        catch (BankRevisionConflictException e) { return Results.Conflict(new { code = "stale", error = e.Message }); }
        catch (BankRequestConflictException) { return Results.Conflict(new { code = "request_conflict", error = "کلید درخواست متعلق به هویت یا محتوای دیگری است؛ کلید تازه نسازید." }); }
        catch (Exception e) when (e is DbException or DataException or InvalidOperationException or TimeoutException)
        { return Results.Json(new { error = "نتیجه نامشخص است؛ همان کلید و محتوا را نگه دارید. نصب جداگانهٔ 012 لازم است؛ 004 اجرا نمی‌شود." }, statusCode: 503); }
    }
}
