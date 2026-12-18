using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
namespace TandisInvoice.Infrastructure;

// Reuses the existing installed profile and integrity pins; no account administration.
public static class InstallationRunner
{
    public static string Name=>Resolve().Name;
    public static string Sid=>Resolve().Sid;
    private static (string Name,string Sid) Resolve()
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        const string root=@"D:\TandisInvoice-Web";
        var path=Path.Combine(root,@"tools\TandisInvoice.LocalHost\InstallationProfile.json");
        var name=Environment.MachineName+@"\TandisSandboxRunner";
        string? pinnedSid=null;
        if(File.Exists(path))
        {
            var profileBytes=File.ReadAllBytes(path);
            using var profile=JsonDocument.Parse(profileBytes);
            if(profile.RootElement.TryGetProperty("RunnerSid",out var suppliedSid)&&!string.IsNullOrEmpty(suppliedSid.GetString())&&
                (!profile.RootElement.TryGetProperty("RunnerIdentity",out var suppliedName)||string.IsNullOrEmpty(suppliedName.GetString())))
                throw new InvalidOperationException("Runner identity missing for pinned SID.");
            if(profile.RootElement.TryGetProperty("RunnerIdentity",out var account)&&!string.IsNullOrEmpty(account.GetString()))
            {
                using var pins=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"VMInstallation.json")));
                var rows=pins.RootElement.GetProperty("Files").EnumerateArray().Where(x=>string.Equals(x.GetProperty("Path").GetString(),@"tools\TandisInvoice.LocalHost\InstallationProfile.json",StringComparison.OrdinalIgnoreCase)).ToArray();
                if(rows.Length!=1||rows[0].GetProperty("SHA256").GetString()!=Convert.ToHexString(SHA256.HashData(profileBytes)))throw new InvalidOperationException("Runner profile integrity mismatch.");
                if(!string.Equals(profile.RootElement.GetProperty("ExpectedMachine").GetString(),Environment.MachineName,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Runner machine mismatch.");
                name=account.GetString()!;pinnedSid=profile.RootElement.GetProperty("RunnerSid").GetString();
                if(string.IsNullOrEmpty(pinnedSid)||name.IndexOf((char)92)<0)throw new InvalidOperationException("Pinned runner identity/SID required.");
                var operatorSid=((SecurityIdentifier)new NTAccount(profile.RootElement.GetProperty("OperatorIdentity").GetString()!).Translate(typeof(SecurityIdentifier))).Value;
                var serviceSid=((SecurityIdentifier)new NTAccount(profile.RootElement.GetProperty("SqlServiceIdentity").GetString()!).Translate(typeof(SecurityIdentifier))).Value;
                if(pinnedSid==operatorSid||pinnedSid==serviceSid)throw new InvalidOperationException("Runner/operator/SQL identities must be separate.");
            }
        }
        var sid=(SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier));
        if(pinnedSid is not null&&sid.Value!=pinnedSid)throw new InvalidOperationException("Runner SID mismatch.");
        return (((NTAccount)sid.Translate(typeof(NTAccount))).Value,sid.Value);
    }
}
