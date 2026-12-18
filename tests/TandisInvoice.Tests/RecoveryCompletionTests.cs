using Microsoft.AspNetCore.Http;
using TandisInvoice.Api;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using TandisInvoice.Infrastructure.Backup;
namespace TandisInvoice.Tests;
public sealed class RecoveryCompletionTests
{
    [Fact] public async Task RecoveryConsentIsActorBoundAndPreparationDoesNotCutOver()
    {
        using var f=new Fixture();await f.Upload();var id=f.Id;
        f.Api.RequestRecoveryPreparation(id,Fixture.Actor);var calls=0;
        Assert.True(f.Operator.ProcessRecoveryNext((_,_,hash,_)=>new("TandisWeb_RestoreCheck_"+Guid.NewGuid().ToString("N"),hash,new string('A',64),new string('B',64),true,true),(_,_,_,_)=>{calls++;throw new Exception("Cutover must never execute");},false,CancellationToken.None));
        var status=f.Api.ReadRecovery(id,Fixture.Actor);Assert.Equal("AwaitingConfirmation",status.State);Assert.False(status.CanConfirm);Assert.Equal(0,calls);
        Assert.Throws<InvalidOperationException>(()=>f.Api.ConfirmRecovery(id,Fixture.Actor,status.ConfirmationToken!.Value,f.Hash,"بازیابی"));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Api.ReadRecovery(id,"another actor"));
    }
    [Fact] public async Task MaintenanceDrainsThenPublishesNewEpochWithoutExposingPrivateArtifacts()
    {
        using var f=new Fixture();await f.Upload();f.Operator.InitializeMaintenance();using var api=new RestoreMaintenanceCoordinator(()=>f.Api);api.Start();
        Assert.True(api.TryEnter(out var running));f.Prepare();var status=f.Api.ReadRecovery(f.Id,Fixture.Actor);
        Assert.Throws<InvalidOperationException>(()=>f.Api.ConfirmRecovery(f.Id,Fixture.Actor,Guid.NewGuid(),f.Hash,"بازیابی"));
        Assert.Throws<InvalidOperationException>(()=>f.Api.ConfirmRecovery(f.Id,Fixture.Actor,status.ConfirmationToken!.Value,new string('F',64),"بازیابی"));
        Assert.Throws<InvalidOperationException>(()=>f.Api.ConfirmRecovery(f.Id,Fixture.Actor,status.ConfirmationToken!.Value,f.Hash,"wrong confirmation"));
        f.Api.ConfirmRecovery(f.Id,Fixture.Actor,status.ConfirmationToken!.Value,f.Hash,"بازیابی");var called=false;
        var task=Task.Run(()=>f.Operator.ProcessRecoveryNext((_,_,_,_)=>throw new Exception(),(_,id,lease,_)=>{f.Operator.AssertRecoveryExclusion(id,lease);called=true;return new("private-proof-path",true,20,false);},true,CancellationToken.None));
        for(var i=0;i<100&&f.Operator.ReadMaintenance()?.State=="Released";i++)await Task.Delay(10);
        api.Poll();Assert.False(called);Assert.False(api.TryEnter(out _));running!.Dispose();
        for(var i=0;i<100&&!task.IsCompleted;i++){api.Poll();await Task.Delay(10);}
        Assert.True(await task.WaitAsync(TimeSpan.FromSeconds(3)));Assert.True(called);Assert.NotEqual(Guid.Empty,f.Api.ReadDatabaseEpoch());Assert.Equal("Released",f.Operator.ReadMaintenance()!.State);
        var result=f.Api.ReadRecovery(f.Id,Fixture.Actor);Assert.Equal("Complete",result.State);Assert.DoesNotContain("private-proof-path",JsonSerializer.Serialize(result));
        var next=0;var middleware=new RestoreMaintenanceMiddleware(_=>{next++;return Task.CompletedTask;});
        var stale=new DefaultHttpContext();stale.Request.Method="POST";stale.Request.Path="/api/sandbox/invoices/issue";stale.Request.Headers["X-Tandis-Database-Epoch"]=Guid.Empty.ToString("D");stale.Response.Body=new MemoryStream();
        await middleware.InvokeAsync(stale,api);Assert.Equal(409,stale.Response.StatusCode);Assert.Equal(0,next);Assert.Equal(0,api.Active);
        var fresh=new DefaultHttpContext();fresh.Request.Method="POST";fresh.Request.Path=stale.Request.Path;fresh.Request.Headers["X-Tandis-Database-Epoch"]=f.Api.ReadDatabaseEpoch().ToString("D");
        await middleware.InvokeAsync(fresh,api);Assert.Equal(1,next);Assert.Equal(0,api.Active);
        var read=new DefaultHttpContext();read.Request.Method="GET";read.Request.Path="/api/sandbox/invoices";
        await middleware.InvokeAsync(read,api);Assert.Equal(2,next);Assert.Equal(f.Api.ReadDatabaseEpoch().ToString("D"),read.Response.Headers["X-Tandis-Database-Epoch"].ToString());
    }
    [Fact] public async Task UncertainFailureRetainsMaintenanceAndCannotReplayCutover()
    {
        using var f=new Fixture();await f.Upload();f.Operator.InitializeMaintenance();using var api=new RestoreMaintenanceCoordinator(()=>f.Api);api.Start();f.Prepare();var status=f.Api.ReadRecovery(f.Id,Fixture.Actor);
        f.Api.ConfirmRecovery(f.Id,Fixture.Actor,status.ConfirmationToken!.Value,f.Hash,"بازیابی");var calls=0;
        var task=Task.Run(()=>f.Operator.ProcessRecoveryNext((_,_,_,_)=>throw new Exception(),(_,_,_,_)=>{calls++;throw new IOException("Synthetic uncertain failure");},true,CancellationToken.None));
        for(var i=0;i<100&&!task.IsCompleted;i++){api.Poll();await Task.Delay(10);}await task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("MaintenanceHeld",f.Api.ReadRecovery(f.Id,Fixture.Actor).Error);Assert.False(api.TryEnter(out _));Assert.Equal(1,calls);
        Assert.False(f.Operator.ProcessRecoveryNext((_,_,_,_)=>throw new Exception(),(_,_,_,_)=>{calls++;throw new Exception();},true,CancellationToken.None));Assert.Equal(1,calls);
    }
    [Fact] public async Task AwaitingRecoveryExpirationOldRequestRetainsEvidenceAndAllowsFreshRequest()
    {
        using var f=new Fixture();await f.Upload();f.Prepare(false);Age(f);
        using var owner=f.Operator.AcquireOperatorLease();
        var result=Path.Combine(f.Root,"Results",f.Id.ToString("N")+".recovery.result.json");
        var evidence=Directory.GetFiles(f.Root,"*",SearchOption.AllDirectories).Where(p=>p!=result&&!p.EndsWith(".lock",StringComparison.Ordinal))
            .ToDictionary(p=>p,p=>SHA256.HashData(File.ReadAllBytes(p)));
        Assert.True(Expire(f));
        var status=f.Api.ReadRecovery(f.Id,Fixture.Actor);
        Assert.Equal("Failed",status.State);Assert.Equal("RequestExpired",status.Error);Assert.False(status.CanConfirm);
        foreach(var file in evidence)Assert.Equal(file.Value,SHA256.HashData(File.ReadAllBytes(file.Key)));
        var next=Guid.NewGuid();await f.Upload(next);
        Assert.Equal("Queued",f.Api.RequestRecoveryPreparation(next,Fixture.Actor).State);
        Assert.True(File.Exists(result));
    }
    [Fact] public async Task AwaitingRecoveryExpirationRecentRequestIsUnchanged()
    {
        using var f=new Fixture();await f.Upload();f.Prepare(false);
        using var owner=f.Operator.AcquireOperatorLease();var before=f.Api.ReadRecovery(f.Id,Fixture.Actor);
        Assert.False(Expire(f));Assert.Equal(before,f.Api.ReadRecovery(f.Id,Fixture.Actor));
    }
    [Fact] public async Task AwaitingRecoveryExpirationCutoverEvidencePreventsExpiration()
    {
        using var f=new Fixture();await f.Upload();f.Prepare(false);Age(f);
        var marker=Path.Combine(f.Root,"Results",f.Id.ToString("N")+".recovery.cutover.started.json");
        File.WriteAllText(marker,"retained cutover evidence");
        using var owner=f.Operator.AcquireOperatorLease();
        Assert.False(Expire(f));Assert.Equal("AwaitingConfirmation",f.Api.ReadRecovery(f.Id,Fixture.Actor).State);
        Assert.Equal("retained cutover evidence",File.ReadAllText(marker));
    }
    [Fact] public async Task AwaitingRecoveryExpirationSharedLockDefersAndValidConsentWins()
    {
        using var f=new Fixture();await f.Upload();f.Prepare();Age(f);
        using var owner=f.Operator.AcquireOperatorLease();
        var before=f.Api.ReadRecovery(f.Id,Fixture.Actor);
        using(var gate=File.Open(Path.Combine(f.Root,"Requests","recovery-enqueue.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
        {Assert.False(Expire(f));Assert.Equal(before,f.Api.ReadRecovery(f.Id,Fixture.Actor));}
        f.Api.ConfirmRecovery(f.Id,Fixture.Actor,before.ConfirmationToken!.Value,f.Hash,"بازیابی");
        var consent=Path.Combine(f.Root,"Requests",f.Id.ToString("N")+".recovery.confirm.json");
        var bytes=File.ReadAllBytes(consent);
        File.WriteAllText(Path.Combine(f.Root,"Results",f.Id.ToString("N")+".recovery.cutover.started.json"),"retained");
        Assert.True(Expire(f,true));
        Assert.Equal("MaintenanceHeld",f.Api.ReadRecovery(f.Id,Fixture.Actor).Error);
        Assert.Equal(bytes,File.ReadAllBytes(consent));
    }
    [Theory]
    [InlineData("upload","restore-enqueue.lock")][InlineData("upload","recovery-enqueue.lock")]
    [InlineData("prepare","recovery-enqueue.lock")][InlineData("confirm","recovery-enqueue.lock")]
    public async Task RecoveryApiContentionReleaseCompletesOnce(string operation,string lockName)
    {
        using var f=new Fixture();await SetupContention(f,operation);
        var gate=HoldGate(f,lockName);
        var task=RunContended(f,operation,CancellationToken.None);
        try{await Task.Delay(100);Assert.False(task.IsCompleted);AssertNotPublished(f,operation);}
        finally{gate.Dispose();}
        await task.WaitAsync(TimeSpan.FromSeconds(5));
        await RunContended(f,operation,CancellationToken.None); // Same key remains idempotent.
        var suffix=operation switch{"upload"=>".restore.json","prepare"=>".recovery.request.json",_=>".recovery.confirm.json"};
        Assert.Single(Directory.GetFiles(Path.Combine(f.Root,"Requests"),"*"+suffix));
    }
    [Theory]
    [InlineData("upload","restore-enqueue.lock")][InlineData("upload","recovery-enqueue.lock")]
    [InlineData("prepare","recovery-enqueue.lock")][InlineData("confirm","recovery-enqueue.lock")]
    public async Task RecoveryApiContentionTimeoutPreservesEvidence(string operation,string lockName)
    {
        using var f=new Fixture();await SetupContention(f,operation);
        using(var gate=HoldGate(f,lockName))
        {
            var before=ContentionEvidence(f);
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var error=await Assert.ThrowsAsync<IOException>(()=>RunContended(f,operation,CancellationToken.None));
            Assert.Contains(error.HResult,new[]{unchecked((int)0x80070020),unchecked((int)0x80070021)});
            Assert.InRange(watch.Elapsed,TimeSpan.FromSeconds(2.5),TimeSpan.FromSeconds(8));
            AssertNotPublished(f,operation);AssertEvidenceUnchanged(f,before);
        }
        await RunContended(f,operation,CancellationToken.None); // No leaked first lock.
    }
    [Theory]
    [InlineData("upload","restore-enqueue.lock")][InlineData("upload","recovery-enqueue.lock")]
    [InlineData("prepare","recovery-enqueue.lock")][InlineData("confirm","recovery-enqueue.lock")]
    public async Task RecoveryApiContentionCancellationPreservesEvidence(string operation,string lockName)
    {
        using var f=new Fixture();await SetupContention(f,operation);
        using(var gate=HoldGate(f,lockName))
        using(var stop=new CancellationTokenSource())
        {
            var before=ContentionEvidence(f);var task=RunContended(f,operation,stop.Token);
            Assert.False(task.IsCompleted);stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>task.WaitAsync(TimeSpan.FromSeconds(2)));
            AssertNotPublished(f,operation);AssertEvidenceUnchanged(f,before);
        }
        await RunContended(f,operation,CancellationToken.None);
    }
    private static async Task SetupContention(Fixture f,string operation)
    {if(operation!="upload")await f.Upload();if(operation=="confirm")f.Prepare();}
    private static FileStream HoldGate(Fixture f,string name)=>File.Open(Path.Combine(f.Root,"Requests",name),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    private static async Task RunContended(Fixture f,string operation,CancellationToken cancellation)
    {
        if(operation=="upload")
        {
            using var body=new MemoryStream(new byte[1024]);
            await f.Api.UploadRestore(f.Id,Fixture.Actor,"synthetic.bak",1024,f.Hash,body,cancellation);
        }
        else if(operation=="prepare")await f.Api.RequestRecoveryPreparationAsync(f.Id,Fixture.Actor,cancellation);
        else
        {
            var status=f.Api.ReadRecovery(f.Id,Fixture.Actor);
            await f.Api.ConfirmRecoveryAsync(f.Id,Fixture.Actor,status.ConfirmationToken!.Value,f.Hash,"بازیابی",cancellation);
        }
    }
    private static void AssertNotPublished(Fixture f,string operation)
    {
        var suffix=operation switch{"upload"=>".restore.json","prepare"=>".recovery.request.json",_=>".recovery.confirm.json"};
        Assert.False(File.Exists(Path.Combine(f.Root,"Requests",f.Id.ToString("N")+suffix)));
        Assert.Empty(Directory.GetFiles(Path.Combine(f.Root,"Requests"),"*.upload.tmp"));
    }
    private static Dictionary<string,byte[]> ContentionEvidence(Fixture f)=>Directory.GetFiles(f.Root,"*",SearchOption.AllDirectories)
        .Where(p=>!p.EndsWith(".lock",StringComparison.Ordinal)).ToDictionary(p=>p,p=>File.ReadAllBytes(p));
    private static void AssertEvidenceUnchanged(Fixture f,Dictionary<string,byte[]> before)
    {
        var after=ContentionEvidence(f);Assert.Equal(before.Keys.Order(),after.Keys.Order());
        foreach(var file in before)Assert.Equal(file.Value,after[file.Key]);
    }
    private static bool Expire(Fixture f,bool live=false)=>f.Operator.ProcessRecoveryNext(
        (_,_,_,_)=>throw new Exception("Must not prepare"),
        (_,_,_,_)=>throw new Exception("Must not cut over"),live,CancellationToken.None);
    private static void Age(Fixture f)
    {
        var path=Path.Combine(f.Root,"Requests",f.Id.ToString("N")+".recovery.request.json");
        var data=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        data["at"]=DateTimeOffset.UtcNow.AddMinutes(-16);
        File.WriteAllText(path,data.ToJsonString());
    }
    private sealed class Fixture:IDisposable
    {
        internal const string Actor="operator";public Guid Id{get;}=Guid.NewGuid();private readonly byte[] bytes=new byte[1024];
        public string Hash=>Convert.ToHexString(SHA256.HashData(bytes));private readonly string root=Path.Combine(Path.GetTempPath(),"TandisRecoveryCompletion-"+Guid.NewGuid().ToString("N"));
        public string Root=>root;public ManualBackupChannel Api{get;}public ManualBackupChannel Operator{get;}
        public Fixture(){Directory.CreateDirectory(root);Directory.CreateDirectory(Path.Combine(root,"Requests"));Directory.CreateDirectory(Path.Combine(root,"Results"));Api=new(root,(_,_,_)=>{});Operator=new(root,(_,_,_)=>{},true);Operator.PublishWorkerHeartbeat(123,456,true,true);}
        public async Task Upload(Guid? uploadId=null){using var body=new MemoryStream(bytes);await Api.UploadRestore(uploadId??Id,Actor,"synthetic.bak",bytes.Length,Hash,body,CancellationToken.None);Operator.ProcessRestoreNext((_,length,hash,_)=>new("TandisWeb_Sandbox","16","2026-11-29",length,hash,true,true,true),CancellationToken.None);}
        public void Prepare(bool live=true){Api.RequestRecoveryPreparation(Id,Actor);Operator.ProcessRecoveryNext((_,_,hash,_)=>new("TandisWeb_RestoreCheck_"+Guid.NewGuid().ToString("N"),hash,new string('A',64),new string('B',64),true,true),(_,_,_,_)=>throw new Exception(),live,CancellationToken.None);}
        public void Dispose(){if(!root.StartsWith(Path.Combine(Path.GetTempPath(),"TandisRecoveryCompletion-"),StringComparison.Ordinal))throw new InvalidOperationException();Directory.Delete(root,true);}
    }
}
