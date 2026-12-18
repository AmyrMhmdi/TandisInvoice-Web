using System.Data.Common;
using System.Security.Claims;
using System.Security.Principal;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TandisInvoice.Api.Application;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api;

public static class SandboxBankHost
{
    public const string ProviderName = "Microsoft.Data.SqlClient";

    public static IServiceCollection AddSandboxBanks(this IServiceCollection services,
        IConfiguration configuration, IHostEnvironment environment)
    {
        var enabled = configuration.GetValue<bool>("SandboxBank:WritesEnabled");
        var development = environment.IsDevelopment();
        if (enabled && (!development || !configuration.GetValue<bool>("SandboxDraft:Enabled") || !configuration.GetValue<bool>("SandboxDraft:WindowsHttp")))
            throw new InvalidOperationException("Bank writes require the local Windows-authenticated Development sandbox.");

        // Deferred registration permits the read-only demo host to run offline.
        // An explicit write opt-in MUST load the real driver before host startup.
        DbProviderFactories.RegisterFactory(ProviderName,
            "Microsoft.Data.SqlClient.SqlClientFactory, Microsoft.Data.SqlClient");
        DbProviderFactory? provider = null;
        if (enabled)
        {
            try { provider = DbProviderFactories.GetFactory(ProviderName); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException
                or System.IO.FileNotFoundException or System.IO.FileLoadException or TypeLoadException)
            {
                throw new InvalidOperationException("SQL Server provider is unavailable; sandbox writes cannot start.", error);
            }
        }

        // IIS supplies WindowsIdentity with Windows Authentication enabled and
        // Anonymous disabled. No forwarded identity headers, fake local login,
        // process identity fallback, cookies or client-supplied actor are accepted.
        // No default remote-authentication handler is invented for Kestrel.
        services.AddAuthentication();
        services.AddAuthorization(options => options.AddPolicy(BankSaveApplication.WritePolicy,
            policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
                development && enabled && IsTrustedServerIdentity(context.User))));
        services.AddHttpContextAccessor();
        services.AddScoped<ISandboxBankStore>(_ => new SandboxSqlBankStore(
            () => provider?.CreateConnection()
                ?? throw new InvalidOperationException("SQL Server provider is unavailable."), enabled));
        services.AddScoped<BankSaveApplication>();
        return services;
    }

    internal static bool IsTrustedServerIdentity(ClaimsPrincipal user)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var authenticated = user.Identities.Where(identity => identity.IsAuthenticated).ToArray();
        return authenticated is [WindowsIdentity identity]
            && !string.IsNullOrWhiteSpace(identity.Name)
            && identity.User is not null;
    }
}
