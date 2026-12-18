using System.Security.Principal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.HttpSys;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.FileProviders;

namespace TandisInvoice.Api;

public static class SandboxWindowsHost
{
    public const string Url = "http://127.0.0.1:5190/";

    public static bool Configure(WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue<bool>("SandboxDraft:WindowsHttp")) return false;
        if (!OperatingSystem.IsWindows() || !builder.Environment.IsDevelopment())
            throw new InvalidOperationException("Windows sandbox hosting is Development-only.");
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User?.Value != TandisInvoice.Infrastructure.InstallationRunner.Sid
            || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
            || HasPrivilegedGroup(identity))
            throw new InvalidOperationException("Run the SQL sandbox host as the verified standard TandisSandboxRunner account.");
        InstallationDataProtection.Configure(builder, identity);
        if(builder.Configuration.GetValue<bool>("SandboxDraft:Lan:Enabled") &&
            !builder.Configuration.GetValue<bool>("SandboxDraft:Lan:InternalOnlyConfirmed"))
            throw new InvalidOperationException("Installer confirmation of internal-only LAN reachability required; firewall restrictions are not assumed.");
        var lan=builder.Configuration.GetValue<bool>("SandboxDraft:Lan:Enabled")
            ? LanEndpoint.Validate(builder.Configuration["SandboxDraft:Lan:Prefix"]??"",builder.Configuration["SandboxDraft:Lan:Address"]??"") : null;
        builder.WebHost.UseHttpSys(options =>
        {
            options.UrlPrefixes.Add(Url);
            if(lan is not null)options.UrlPrefixes.Add(lan);
            options.Authentication.Schemes = AuthenticationSchemes.NTLM;
            options.Authentication.AllowAnonymous = false;
        });
        return true;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool HasPrivilegedGroup(WindowsIdentity identity)
    {
        if(identity.Groups is not {} groups)return true;
        foreach(var group in groups)
            if(System.Text.RegularExpressions.Regex.IsMatch(group.Value,@"-(512|518|519|520)$|^S-1-5-32-(544|548|549|550|551|552)$"))return true;
        return false;
    }
    public static void ServeFrontend(WebApplication app)
    {
        var path = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "../TandisInvoice.Frontend/dist"));
        if (!File.Exists(Path.Combine(path, "index.html")))
            throw new InvalidOperationException("Build the existing frontend before starting the sandbox host.");
        var files = new PhysicalFileProvider(path);
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        app.MapFallback(async context =>
        {
            if (context.Request.Path.StartsWithSegments("/api")) { context.Response.StatusCode = 404; return; }
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync(Path.Combine(path, "index.html"));
        });
    }
}
