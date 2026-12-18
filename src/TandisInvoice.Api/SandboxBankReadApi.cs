using System.Data;
using System.Data.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;

public static class SandboxBankReadApi
{
    public static void AddSandboxBankReads(this IServiceCollection services, IConfiguration config) =>
        services.AddScoped<ISandboxBankAccountReader>(_ => new SandboxBankAccountReader(
            () => DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!,
            config.GetValue<bool>("SandboxDraft:Enabled")));
    public static void MapSandboxBankReads(this WebApplication app) =>
        app.MapGet("/api/sandbox/bank-accounts", (HttpContext c, IAuthorizationService auth, ISandboxBankAccountReader reader) =>
            ReadAsync(c, auth, reader, app.Configuration.GetValue<bool>("SandboxBank:WritesEnabled")));
    public static async Task<IResult> ReadAsync(HttpContext c, IAuthorizationService auth, ISandboxBankAccountReader reader, bool writesEnabled = false)
    {
        if (!(await auth.AuthorizeAsync(c.User, null, SandboxDraftApi.Policy)).Succeeded) return Results.StatusCode(403);
        c.Response.Headers.CacheControl = "no-store";
        try
        {
            // Same final-WPF order. No current-culture text sorting, normalization or default substitution.
            var banks = reader.Read().OrderByDescending(b => b.IsDefault).ThenBy(b => b.Id).Select(b => new
            { b.Id,b.Revision,b.BankName,b.IBAN,b.CardNumber,b.Information,b.IsDefault,b.Label,
                ibanDigits = PersianInput.IbanDigitsForEditing(b.IBAN) }).ToArray();
            return Results.Json(new { scope = "local-sql-sandbox", readOnly = true, writesEnabled, actor = c.User.Identity?.Name, banks }, SandboxDraftApi.WireJson);
        }
        catch (Exception e) when (e is DbException or DataException or InvalidOperationException or InvalidCastException)
        { return Results.Json(new { error = "فهرست حساب‌های SQL در دسترس نیست؛ نصب جداگانهٔ 011 لازم است. حساب DEMO جایگزین نشد." }, statusCode: 503); }
    }
}
