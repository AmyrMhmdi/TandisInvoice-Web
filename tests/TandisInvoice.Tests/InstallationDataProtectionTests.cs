using System.Security.AccessControl;
using System.Security.Principal;
using TandisInvoice.Api;

namespace TandisInvoice.Tests;

public sealed class InstallationDataProtectionTests
{
    [Fact]
    public void KeyAcl_AllowsReadOnlyCapabilityButRejectsUntrustedMutation()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string runner = "S-1-5-21-111-222-333-1001";
        var acl = new DirectorySecurity();
        acl.SetOwner(new SecurityIdentifier(runner));
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(runner), FileSystemRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-15-3-1"), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        InstallationDataProtection.ValidateAcl(acl, runner);
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-1-0"), FileSystemRights.Write, AccessControlType.Allow));
        Assert.Throws<InvalidOperationException>(() => InstallationDataProtection.ValidateAcl(acl, runner));
    }

    [Fact]
    public void KeyApplicationName_IsStableAcrossReleases()
        => Assert.Equal("TandisInvoice.Web.v1", InstallationDataProtection.ApplicationName);
}
