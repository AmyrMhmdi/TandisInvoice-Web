using Microsoft.Extensions.Configuration;
using TandisInvoice.Api;
namespace TandisInvoice.Tests;
public sealed class RecoveryWriteGateTests
{
    private static readonly string[] Keys=["Recovery:Enabled","SandboxDraft:Enabled","SandboxDraft:WindowsHttp","SandboxDraft:WritesEnabled","SandboxIssue:Enabled","SandboxInvoiceTaxStatus:WritesEnabled"];
    [Fact] public void ReconstructionRequiresAllExistingWriteGates()
    {
        var allowed=Keys.ToDictionary(k=>k,k=>(string?)"true");
        Assert.True(ReconstructionApi.Enabled(new ConfigurationBuilder().AddInMemoryCollection(allowed).Build()));
        foreach(var key in Keys)
        {
            var blocked=new Dictionary<string,string?>(allowed){[key]="false"};
            Assert.False(ReconstructionApi.Enabled(new ConfigurationBuilder().AddInMemoryCollection(blocked).Build()));
        }
        Assert.False(ReconstructionApi.Enabled(new ConfigurationBuilder().Build()));
    }
}
