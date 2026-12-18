using System.Data.Common;
using System.Security.Claims;
using System.Security.Principal;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class BankSaveHostTests
{
    private static ServiceCollection Services(Dictionary<string, string?>? settings = null,
        string environment = "Development")
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSandboxBanks(new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build(),
            new EnvironmentStub { EnvironmentName = environment });
        return services;
    }

    [Fact]
    public async Task DefaultsRegisterServicesButDenyWritesBeforeStorage()
    {
        using var provider = Services().BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Contains(SandboxBankHost.ProviderName, DbProviderFactories.GetProviderInvariantNames());
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "spoofed")], "IIS"));
        var context = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        context.HttpContext = new DefaultHttpContext { User = user };
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        Assert.False((await authorization.AuthorizeAsync(user, null, BankSaveApplication.WritePolicy)).Succeeded);
        var app = scope.ServiceProvider.GetRequiredService<BankSaveApplication>();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => app.SaveAsync(new(null, 0, "DEMO", "", "", "", false)));
        var store = scope.ServiceProvider.GetRequiredService<ISandboxBankStore>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(new(null, 0, "DEMO", "", "", "", false), "server"));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void WriteOptInOutsideDevelopmentFailsAtComposition(string environment)
    {
        Assert.Throws<InvalidOperationException>(() => Services(new()
        {
            ["SandboxBank:WritesEnabled"] = "true",
            ["SandboxBank:AllowedWriterSids:0"] = "S-1-5-21-123"
        }, environment));
    }

    [Fact]
    public void WriteOptInWithoutAuthenticatedSandboxFailsAtComposition()
    {
        Assert.Throws<InvalidOperationException>(() => Services(new() { ["SandboxBank:WritesEnabled"] = "true" }));
    }

    [Fact]
    public void MissingSqlProviderPreventsWriteEnabledHostStartup()
    {
        // Test only missing-provider behavior, without opening SQL.
        if (Type.GetType("Microsoft.Data.SqlClient.SqlClientFactory, Microsoft.Data.SqlClient") is not null) return;
        var error = Assert.Throws<InvalidOperationException>(() => Services(new()
        {
            ["SandboxBank:WritesEnabled"] = "true",
            ["SandboxDraft:Enabled"] = "true",
            ["SandboxDraft:WindowsHttp"] = "true"
        }));
        Assert.Contains("provider is unavailable", error.Message);
    }

    [Fact]
    public void AuthenticationTypeAndSidClaimsCannotImpersonateWindowsToken()
    {
        var sid = "S-1-5-21-123";
        var fake = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.Name, "server"), new Claim(ClaimTypes.PrimarySid, sid)], "Windows"));
        Assert.False(SandboxBankHost.IsTrustedServerIdentity(fake));
        Assert.False(SandboxBankHost.IsTrustedServerIdentity(new ClaimsPrincipal()));
    }

    [Fact]
    public void AuthenticatedWindowsStaffShareTheSameFeaturesWithoutPerUserAllowlist()
    {
        if (!OperatingSystem.IsWindows()) return;
        // Current local token only, not credentials or an impersonation operation.
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new ClaimsPrincipal(identity);
        Assert.True(SandboxBankHost.IsTrustedServerIdentity(principal));
    }

    [Fact]
    public async Task UnavailableAuthenticationDoesNotFallBackToProcessIdentity()
    {
        using var provider = Services().BuildServiceProvider();
        using var scope = provider.CreateScope();
        // No HttpContext or authenticated request identity: do not use the host user.
        var app = scope.ServiceProvider.GetRequiredService<BankSaveApplication>();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => app.SaveAsync(new(null, 0, "DEMO", "", "", "", false)));
    }

    private sealed class EnvironmentStub : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "OfflineBankHostTest";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
