using System.IO;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.AspNetCore.DataProtection;

namespace TandisInvoice.Api;

public static class InstallationDataProtection
{
    public const string ApplicationName = "TandisInvoice.Web.v1";

    [SupportedOSPlatform("windows")]
    public static void Configure(WebApplicationBuilder builder, WindowsIdentity identity)
    {
        var expected = builder.Configuration["Installation:ExpectedMachine"];
        if (!string.IsNullOrEmpty(expected) && !string.Equals(expected, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Installation machine identity mismatch.");
        var local = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var configured = builder.Configuration["Installation:DataProtectionKeyDirectory"];
        var path = string.IsNullOrEmpty(configured) ? Path.Combine(local, "TandisInvoice", "DataProtection-Keys") : configured;
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.IndexOf(':', 2) >= 0)
            throw new InvalidOperationException("Local Data Protection directory required.");
        path = Path.GetFullPath(path);
        // Keys remain inside the actual runner's private profile, never a release or shared proof directory.
        if (!path.StartsWith(local.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Data Protection keys must be inside the runner's LocalAppData.");
        for (var parent = new DirectoryInfo(local); parent is not null; parent = parent.Parent)
            if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Redirected runner profile.");
        CheckPrivateDirectory(new DirectoryInfo(local), identity.User!.Value);
        var directory = new DirectoryInfo(local);
        foreach (var segment in Path.GetRelativePath(local, path).Split(Path.DirectorySeparatorChar))
        {
            directory = new DirectoryInfo(Path.Combine(directory.FullName, segment));
            if (!directory.Exists) directory.Create(); // Inherits the already verified private parent ACL.
            CheckPrivateDirectory(directory, identity.User.Value);
        }
        builder.Services.AddDataProtection().SetApplicationName(ApplicationName)
            .PersistKeysToFileSystem(directory).ProtectKeysWithDpapi(protectToLocalMachine: false);
    }

    [SupportedOSPlatform("windows")]
    public static void CheckPrivateDirectory(DirectoryInfo directory, string runnerSid)
    {
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Redirected key directory.");
        ValidateAcl(directory.GetAccessControl(), runnerSid);
    }

    [SupportedOSPlatform("windows")]
    public static void ValidateAcl(DirectorySecurity acl, string runnerSid)
    {
        var trusted = new[] { runnerSid, "S-1-5-18", "S-1-5-32-544" };
        if (!trusted.Contains(acl.GetOwner(typeof(SecurityIdentifier))?.Value ?? throw new InvalidOperationException("Missing key directory owner."))) throw new InvalidOperationException("Untrusted key directory owner.");
        const FileSystemRights mutation = FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || (rule.FileSystemRights & mutation) == 0) continue;
            if (!trusted.Contains(rule.IdentityReference.Value) && !(rule.IdentityReference.Value == "S-1-3-0" && (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0))
                throw new InvalidOperationException("Untrusted mutation grant on key directory.");
        }
    }
}
