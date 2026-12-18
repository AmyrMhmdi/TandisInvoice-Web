using System.Data.Common;
using System.Globalization;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;

public static class SandboxDraftApi
{
    public const string Policy = "TandisSandboxDraftPersistence";
    public static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString
            | System.Text.Json.Serialization.JsonNumberHandling.WriteAsString,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public static void AddSandboxDrafts(this IServiceCollection services,
        IConfiguration configuration, IHostEnvironment environment)
    {
        var enabled = configuration.GetValue<bool>("SandboxDraft:Enabled");
        if (enabled && (!environment.IsDevelopment() || !configuration.GetValue<bool>("SandboxDraft:WindowsHttp")))
            throw new InvalidOperationException("Draft persistence requires the local Development Windows-authenticated host.");
        DbProviderFactory? provider = null;
        if (enabled)
        {
            // Only an already deployed local provider; never download or fall back.
            DbProviderFactories.RegisterFactory("Microsoft.Data.SqlClient",
                "Microsoft.Data.SqlClient.SqlClientFactory, Microsoft.Data.SqlClient");
            provider = DbProviderFactories.GetFactory("Microsoft.Data.SqlClient");
        }
        services.AddAuthorization(options => options.AddPolicy(Policy, policy =>
            policy.RequireAuthenticatedUser().RequireAssertion(context =>
            {
                if (!enabled || !environment.IsDevelopment() || !OperatingSystem.IsWindows()) return false;
                var identities = context.User.Identities.Where(identity => identity.IsAuthenticated).ToArray();
                // V1: all authenticated staff have the same application features.
                // SQL least privilege applies to the host identity, not per-user UI roles.
                return identities is [WindowsIdentity identity] && !string.IsNullOrWhiteSpace(identity.Name);
            })));
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IIdempotentSandboxDraftStorage>(_ => new SandboxDraftSqlStore(
            () => provider?.CreateConnection() ?? throw new InvalidOperationException("SQL provider is unavailable."), enabled));
        services.AddScoped<ISandboxDraftStorage>(provider => provider.GetRequiredService<IIdempotentSandboxDraftStorage>());
        services.AddScoped<IDraftSaveRepository, SandboxDraftRepository>();
        services.AddScoped<DraftSaveApplication>();
        services.AddScoped<SandboxDraftSaveApplication>();
    }

    public static void MapSandboxDrafts(this IEndpointRouteBuilder endpoints)
    {
        // Authorization is checked explicitly BEFORE deserialization/storage.
        // No challenge handler/process identity fallback is needed on local Kestrel.
        endpoints.MapPost("/api/sandbox/drafts", SaveAsync);
        endpoints.MapGet("/api/sandbox/drafts/{id:long}", ReopenAsync);
        endpoints.MapGet("/api/sandbox/drafts/{id:long}/editor", EditorAsync);
        endpoints.MapGet("/api/sandbox/drafts/capabilities", async (HttpContext context, IAuthorizationService auth) =>
            await Authorized(context, auth)
                ? (IResult)Results.Ok(new { enabled = true, writesEnabled = DraftWritesEnabled(context), actor = context.User.Identity!.Name, scope = "local-sql-sandbox", masterDataAvailable = false })
                : Results.StatusCode(403));
    }

    private static async Task<bool> Authorized(HttpContext context, IAuthorizationService authorization) =>
        context.User.Identities.Count(identity => identity.IsAuthenticated) == 1
        && (await authorization.AuthorizeAsync(context.User, null, Policy)).Succeeded;

    private static bool DraftWritesEnabled(HttpContext context) =>
        context.RequestServices.GetService<IConfiguration>()?.GetValue<bool>("SandboxDraft:WritesEnabled") == true;

    public static async Task<IResult> SaveAsync(HttpContext context, IAuthorizationService authorization,
        SandboxDraftSaveApplication application, TimeProvider clock)
    {
        if (!await Authorized(context, authorization)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!DraftWritesEnabled(context))
            return Results.Json(new { error = "ذخیرهٔ پیش‌نویس در این نشست غیرفعال است." }, statusCode: 503);
        var identity = context.User.Identities.Single(value => value.IsAuthenticated);
        if (string.IsNullOrWhiteSpace(identity.Name)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (context.Request.Headers["Idempotency-Key"].Count != 1
            || !Guid.TryParseExact(context.Request.Headers["Idempotency-Key"].ToString(), "D", out var key)
            || key == Guid.Empty) return Results.BadRequest(new { error = "A nonempty UUID Idempotency-Key header is required; reuse it only for the same request." });
        context.Response.Headers["Idempotency-Key"] = key.ToString("D");
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            using var json = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            if (json.RootElement.ValueKind != JsonValueKind.Object
                || !(json.RootElement.TryGetProperty("Date", out _) || json.RootElement.TryGetProperty("date", out _))
                || !(json.RootElement.TryGetProperty("Customer", out _) || json.RootElement.TryGetProperty("customer", out _))
                || !(json.RootElement.TryGetProperty("Items", out _) || json.RootElement.TryGetProperty("items", out _)))
                return Results.BadRequest(new { error = "Date, Customer and Items must be explicit." });
            var input = json.Deserialize<InvoiceDocument>(WireJson);
            if (input is null || input.Customer is null || input.Items is null || input.Replacements is null
                || input.Items.Any(item => item is null || item.ProductName is null || item.ProductCode is null
                    || item.Sstid is null || item.Unit is null)
                || input.Replacements.Any(reference => reference is null)
                || new[] { input.CompanySnapshotJson, input.ContractNumber, input.Description, input.Notes,
                    input.CancellationReason, input.CancelledBy, input.Customer.Name, input.Customer.PersonType,
                    input.Customer.NationalIdentifier, input.Customer.EconomicNumber, input.Customer.PostalCode,
                    input.Customer.Province, input.Customer.County, input.Customer.City, input.Customer.Address,
                    input.Customer.Phone }.Any(value => value is null)) return Results.BadRequest();
            _ = InvoiceRowMapper.FromRows(InvoiceRowMapper.ToRows(input)); // Structural shape, not new business rules.
            var result = application.SaveDraft(key, input, identity.Name, clock.GetUtcNow());
            return Results.Json(result, WireJson);
        }
        catch (JsonException) { return Results.BadRequest(new { error = "Invalid draft JSON." }); }
        catch (DraftRequestConflictException error) { return Results.Conflict(new { code = "idempotency_conflict", error = error.Message }); }
        catch (DataValidationException error) when (error.Message == DraftSaveApplication.RevisionConflictMessage)
        { return Results.Conflict(new { code = "revision_conflict", error = error.Message }); }
        catch (DataValidationException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (Exception error) when (error is DbException or TimeoutException)
        {
            return Results.Json(new { error = "Save outcome may be unknown. Retry the identical request with the SAME Idempotency-Key; do not create a new key." }, statusCode: 503);
        }
    }

    public static async Task<IResult> ReopenAsync(long id, HttpContext context,
        IAuthorizationService authorization, ISandboxDraftStorage storage)
    {
        if (!await Authorized(context, authorization)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (id <= 0) return Results.BadRequest();
        var document = storage.Atomic(transaction => transaction.Read(id)?.Document);
        if (document is null) return Results.NotFound();
        if (document.Status != InvoiceStatus.Draft) return Results.Conflict(new { error = "Invoice is not a draft." });
        return Results.Json(document, WireJson);
    }

    public sealed record EditorDocument(InvoiceDocument Document, DemoDraftValidation.Draft Input,
        string? AmountInWords = null, string? TaxPercentText = null);

    public static EditorDocument ToEditor(InvoiceDocument document)
    {
        string? Id(long? value) => value?.ToString(CultureInfo.InvariantCulture);
        return new(document, new()
        {
            Id = Id(document.Id), Revision = Id(document.Revision), BankAccountId = Id(document.BankAccountId),
            ReplacesInvoiceId = Id(document.ReplacesInvoiceId), ProposedInvoiceNumber = Id(document.ProposedInvoiceNumber),
            Customer = document.Customer with { }, CompanySnapshotJson = document.CompanySnapshotJson,
            DateText = InvoiceDates.ToPersian(document.Date), TaxBasisPoints = document.TaxBasisPoints,
            SaleType = document.SaleType.ToString(), ContractNumber = document.ContractNumber,
            Description = document.Description, Notes = document.Notes,
            Items = document.Items.Select(item => new DemoDraftValidation.Item(Id(item.ProductId), item.ProductName,
                item.ProductCode, item.Sstid, item.Unit,
                ((decimal)item.QuantityMicros / InvoiceCalculator.QuantityScale).ToString("0.######", CultureInfo.InvariantCulture),
                item.UnitPriceRials.ToString(CultureInfo.InvariantCulture), item.DiscountRials.ToString(CultureInfo.InvariantCulture))).ToArray()
        }, document.Items.Count == 0 && document.Totals.Final == 0 ? "" : PersianNumberWords.ToRials(document.Totals.Final),
            ((decimal)document.TaxBasisPoints / 100).ToString("0.##", CultureInfo.InvariantCulture));
    }

    public static async Task<IResult> EditorAsync(long id, HttpContext context, IAuthorizationService authorization,
        ISandboxDraftStorage storage)
    {
        if (!await Authorized(context, authorization)) return Results.StatusCode(403);
        if (id <= 0) return Results.BadRequest();
        var document = storage.Atomic(transaction => transaction.Read(id)?.Document);
        if (document is null) return Results.NotFound();
        if (document.Status is not (InvoiceStatus.Draft or InvoiceStatus.Issued or InvoiceStatus.Cancelled))
            return Results.Conflict(new { error = "وضعیت فاکتور پشتیبانی نمی‌شود." });
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(ToEditor(document), WireJson);
    }
}
