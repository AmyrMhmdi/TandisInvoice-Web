using System.IO;
using TandisInvoice.Infrastructure.Backup;
namespace TandisInvoice.Tests;
public sealed class ImportProtectionChannelTests
{
    private sealed class Fixture:IDisposable
    {
        public readonly string Root=Path.Combine(Path.GetTempPath(),"TandisImportBridge-"+Guid.NewGuid().ToString("N"));
        public ManualBackupChannel Api{get;} public ManualBackupChannel Op{get;}
        public ImportProtectionRequest Request{get;}=new(Guid.NewGuid(),"staff",Guid.Empty,3,new('A',64),new('B',64),new('C',64),"Import",DateTimeOffset.UtcNow);
        public Fixture(){Directory.CreateDirectory(Root);Directory.CreateDirectory(Path.Combine(Root,"Requests"));Directory.CreateDirectory(Path.Combine(Root,"Results"));Api=new(Root,(_,_,_)=>{});Op=new(Root,(_,_,_)=>{},true);Op.InitializeMaintenance();Op.PublishWorkerHeartbeat(123,456);Op.PublishImportWorker(123,456);}
        public void Dispose(){Directory.Delete(Root,true);}
    }
    [Fact] public void QueuedProtectionDoesNotExecuteUntilOperatorProcessesAndReceiptBindsExactly()
    {
        using var f=new Fixture();var calls=0;var receipt=Guid.NewGuid();
        Assert.Equal("Queued",f.Api.RequestImportProtection(f.Request).State);
        Assert.Throws<InvalidOperationException>(()=>f.Api.RequireImportProtection(f.Request));Assert.Equal(0,calls);
        Assert.True(f.Op.ProcessImportProtectionNext((r,stage)=>{Assert.Equal(f.Request,r);calls++;stage("Backup");stage("Restore");stage("CheckDb");stage("Receipt");return receipt;},CancellationToken.None));
        Assert.Equal(receipt,f.Api.RequireImportProtection(f.Request));
        Assert.Equal("Ready",f.Api.RequestImportProtection(f.Request with{At=DateTimeOffset.UtcNow}).State);
        Assert.False(f.Op.ProcessImportProtectionNext((_,_)=>throw new Exception("No duplicate execution"),CancellationToken.None));Assert.Equal(1,calls);
    }
    [Fact] public void ActorDigestRevisionEpochAndKindCannotBeSubstituted()
    {
        using var f=new Fixture();f.Api.RequestImportProtection(f.Request);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Api.ReadImportProtection(f.Request.Id,"other"));
        foreach(var changed in new[]{f.Request with{Actor="other"},f.Request with{Digest=new('D',64)},f.Request with{Revision=4},f.Request with{FileSha256=new('E',64)},f.Request with{StateHash=new('F',64)},f.Request with{Kind="Details"}})
            Assert.Throws<InvalidDataException>(()=>f.Api.RequestImportProtection(changed));
        Assert.Throws<InvalidOperationException>(()=>f.Api.RequestImportProtection(f.Request with{Epoch=Guid.NewGuid()}));
    }
    [Fact] public void InterruptedStartedMarkerAndProtectionFailuresNeverRetry()
    {
        using var f=new Fixture();f.Api.RequestImportProtection(f.Request);
        File.WriteAllText(Path.Combine(f.Root,"Results",f.Request.Id.ToString("N")+".import.started"),"retained");
        Assert.True(f.Op.ProcessImportProtectionNext((_,_)=>throw new Exception("Must not execute"),CancellationToken.None));
        Assert.Equal("Interrupted",f.Api.ReadImportProtection(f.Request.Id,"staff").State);
        Assert.False(f.Op.ProcessImportProtectionNext((_,_)=>throw new Exception(),CancellationToken.None));
        Assert.Throws<InvalidOperationException>(()=>f.Api.RequireImportProtection(f.Request));
    }
    [Fact] public void StaleRequestAndEngineFailureAreTerminalWithoutReceipt()
    {
        foreach(var stale in new[]{true,false}){
            using var f=new Fixture();var r=stale?f.Request with{At=DateTimeOffset.UtcNow.AddMinutes(-16)}:f.Request;
            f.Api.RequestImportProtection(r);var calls=0;
            f.Op.ProcessImportProtectionNext((_,_)=>{calls++;throw new IOException("uncertain");},CancellationToken.None);
            Assert.Equal(stale?0:1,calls);Assert.Equal("Failed",f.Api.ReadImportProtection(r.Id,r.Actor).State);
            Assert.False(f.Op.ProcessImportProtectionNext((_,_)=>throw new Exception(),CancellationToken.None));
        }
    }
    [Fact] public void ExistingBackupQueueCannotAuthorizeImportProtectionAndPrivilegesRemainSeparated()
    {
        using var f=new Fixture();var id=Guid.NewGuid();f.Api.Request(id,"staff");
        Assert.False(f.Op.ProcessImportProtectionNext((_,_)=>throw new Exception(),CancellationToken.None));
        Assert.Equal("Queued",f.Api.Read(id,"staff").State);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Op.RequestImportProtection(f.Request));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Api.ProcessImportProtectionNext((_,_)=>Guid.NewGuid(),CancellationToken.None));
    }
}
