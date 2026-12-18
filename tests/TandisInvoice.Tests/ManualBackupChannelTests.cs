using System.IO;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Api;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class ManualBackupChannelTests
{
    private const string Actor="HOST\\staff";
    [Fact] public void ProtectedRequestRoundTripIsIdempotentAndPublishesOnlyVerifiedBytes()
    {
        using var f=new Fixture();var id=Guid.NewGuid();f.Api.Request(id,Actor);f.Api.Request(id,Actor);
        Assert.Single(Directory.GetFiles(Path.Combine(f.Root,"Requests"),"*.json"));
        Assert.Equal("Queued",f.Api.Read(id,Actor).State);Assert.Throws<InvalidOperationException>(()=>f.Api.Download(id,Actor));
        var calls=0;using var worker=f.Operator.AcquireOperatorLease();
        Assert.True(f.Operator.ProcessNext(f.Proof,(approve,progress)=>{calls++;approve("Backup",f.Proof);progress("Header");progress("VerifyOnly");return f.Backup();},CancellationToken.None));
        Assert.Equal(1,calls);Assert.False(f.Operator.ProcessNext(f.Proof,(_,_)=>throw new Exception("No replay allowed"),CancellationToken.None));
        var status=f.Api.Read(id,Actor);Assert.Equal("Ready",status.State);Assert.Equal("DATABASE-ONLY",status.Coverage);
        using var download=f.Api.Download(id,Actor).Stream;using var output=new MemoryStream();download.CopyTo(output);Assert.Equal(Fixture.Bytes,output.ToArray());
        var json=JsonSerializer.Serialize(status);Assert.DoesNotContain(f.Root,json);Assert.DoesNotContain(f.Proof,json);Assert.DoesNotContain(".exe",json);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Api.Read(id,"HOST\\other"));
    }
    [Fact] public void DownloadRejectsCorruptionAndUntrustedDestination()
    {
        using var f=new Fixture();var id=Guid.NewGuid();f.Api.Request(id,Actor);
        using var worker=f.Operator.AcquireOperatorLease();
        f.Operator.ProcessNext(f.Proof,(approve,_)=>{approve("Backup",f.Proof);return f.Backup();},CancellationToken.None);
        File.WriteAllBytes(Path.Combine(f.Root,"Results",id.ToString("N")+".bak"),[99]);
        Assert.Throws<InvalidDataException>(()=>f.Api.Download(id,Actor));
        var other=Guid.NewGuid();f.Api.Request(other,Actor);
        f.Operator.ProcessNext(f.Proof,(_,_)=>f.Backup() with{BackupFile=Path.Combine(f.Root,"outside.bak")},CancellationToken.None);
        Assert.Equal("Failed",f.Api.Read(other,Actor).State);
        Assert.Throws<InvalidOperationException>(()=>f.Api.Download(other,Actor));
    }
    [Theory][InlineData(false)][InlineData(true)]
    public void FailureAndWrongStageNeverPublishSuccessOrSecrets(bool wrongStage)
    {
        using var f=new Fixture();var id=Guid.NewGuid();f.Api.Request(id,Actor);
        using var worker=f.Operator.AcquireOperatorLease();
        f.Operator.ProcessNext(f.Proof,(approve,_)=>{if(wrongStage)approve("Restore",f.Proof);throw new IOException("secret credential/path");},CancellationToken.None);
        Assert.Equal("Failed",f.Api.Read(id,Actor).State);
        Assert.DoesNotContain("secret",File.ReadAllText(Path.Combine(f.Root,"Results",id.ToString("N")+".json")));
        Assert.False(f.Operator.ProcessNext(f.Proof,(_,_)=>throw new Exception("Must not retry"),CancellationToken.None));
    }
    [Theory][InlineData(false)][InlineData(true)]
    public void ExpiredOrInterruptedJobsAreNotExecutedAgain(bool interrupted)
    {
        using var f=new Fixture();var id=Guid.NewGuid();f.Api.Request(id,Actor);
        if(interrupted)File.WriteAllText(Path.Combine(f.Root,"Results",id.ToString("N")+".started"),"1");
        else{var path=Path.Combine(f.Root,"Requests",id.ToString("N")+".json");var data=JsonNode.Parse(File.ReadAllText(path))!;data["createdAt"]=DateTimeOffset.UtcNow.AddMinutes(-16);File.WriteAllText(path,data.ToJsonString());}
        using var worker=f.Operator.AcquireOperatorLease();
        f.Operator.ProcessNext(f.Proof,(_,_)=>throw new Exception("Must not execute"),CancellationToken.None);
        Assert.Equal(interrupted?"Interrupted":"Expired",f.Api.Read(id,Actor).State);
    }
    [Theory][InlineData("operation")][InlineData("path")]
    public void RequestCannotSelectAnOperationOrFilesystemPath(string field)
    {
        using var f=new Fixture();var id=Guid.NewGuid();f.Api.Request(id,Actor);
        var path=Path.Combine(f.Root,"Requests",id.ToString("N")+".json");var data=JsonNode.Parse(File.ReadAllText(path))!;data[field]="RestoreDatabase";File.WriteAllText(path,data.ToJsonString());
        var calls=0;using var worker=f.Operator.AcquireOperatorLease();
        Assert.ThrowsAny<Exception>(()=>f.Operator.ProcessNext(f.Proof,(_,_)=>{calls++;return f.Backup();},CancellationToken.None));Assert.Equal(0,calls);
    }
    [Fact] public void ApiCannotBecomeOperatorAndOnlyOneListenerOwnsTheChannel()
    {
        using var f=new Fixture();Assert.Throws<UnauthorizedAccessException>(()=>f.Api.AcquireOperatorLease());
        Assert.Throws<UnauthorizedAccessException>(()=>f.Api.ProcessNext(f.Proof,(_,_)=>f.Backup(),CancellationToken.None));
        using var lease=f.Operator.AcquireOperatorLease();Assert.Throws<IOException>(()=>f.Operator.AcquireOperatorLease());
        var denied=new ManualBackupChannel(f.Root,(_,_,_)=>throw new UnauthorizedAccessException("ACL refused"));
        Assert.Throws<UnauthorizedAccessException>(()=>denied.Request(Guid.NewGuid(),Actor));Assert.Empty(Directory.GetFiles(Path.Combine(f.Root,"Requests"),"*.json"));
    }
    [Theory][InlineData(false,true)][InlineData(true,false)]
    public async Task ApiRejectsUnauthorizedAndDisabledRequestsBeforeChannelAccess(bool authenticated,bool enabled)
    {
        var c=Context(authenticated?Actor:null);var called=false;IManualBackupChannel Factory(){called=true;throw new Exception("No access allowed");}
        var r=await ManualBackupApi.Request(c,new Auth(),enabled,Factory);Assert.Equal(authenticated?503:403,Assert.IsAssignableFrom<IStatusCodeHttpResult>(r).StatusCode);
        await ManualBackupApi.Status(Guid.NewGuid().ToString("D"),c,new Auth(),enabled,Factory);
        await ManualBackupApi.Download(Guid.NewGuid().ToString("D"),c,new Auth(),enabled,Factory);Assert.False(called);
    }
    [Theory][InlineData("HOST\\Alice")][InlineData("HOST\\Bob")]
    public async Task AllAuthenticatedUsersHaveTheSameRequestAndDownloadPolicy(string actor)
    {
        var c=Context(actor);var store=new Fake();var id=Guid.NewGuid();c.Request.Headers["Idempotency-Key"]=id.ToString("D");
        var r=await ManualBackupApi.Request(c,new Auth(),true,()=>store);Assert.Equal(202,Assert.IsAssignableFrom<IStatusCodeHttpResult>(r).StatusCode);Assert.Equal(actor,store.Actor);
        var file=await ManualBackupApi.Download(id.ToString("D"),c,new Auth(),true,()=>store);var response=Assert.IsAssignableFrom<IFileHttpResult>(file);
        Assert.Equal("application/octet-stream",response.ContentType);Assert.Equal("Tandis-Database-20261125-120000-UTC.bak",response.FileDownloadName);store.Stream.Dispose();
        Assert.Equal("no-store",c.Response.Headers.CacheControl.ToString());
    }
    [Fact] public async Task ForeignOriginAndInvalidIdsCannotTouchChannel()
    {
        var c=Context(Actor);c.Request.Headers.Origin="https://other.invalid";c.Request.Headers["Idempotency-Key"]=Guid.NewGuid().ToString("D");
        IManualBackupChannel Factory()=>throw new Exception("Channel must not be touched");
        var r=await ManualBackupApi.Request(c,new Auth(),true,Factory);Assert.Equal(403,Assert.IsAssignableFrom<IStatusCodeHttpResult>(r).StatusCode);
        r=await ManualBackupApi.Download("../secret.bak",c,new Auth(),true,Factory);Assert.Equal(400,Assert.IsAssignableFrom<IStatusCodeHttpResult>(r).StatusCode);
    }
    [Fact] public void ManagedReadinessFailsClosedAndPreventsDuplicateRequests()
    {
        using var f=new Fixture();f.Api.RequireWorkerReadiness=true;var id=Guid.NewGuid();
        Assert.False(f.Api.WorkerReady());Assert.Throws<InvalidOperationException>(()=>f.Api.Request(id,Actor));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Api.PublishWorkerHeartbeat(123,456));
        using var lease=f.Operator.AcquireOperatorLease();f.Operator.PublishWorkerHeartbeat(123,456);
        Assert.True(f.Api.WorkerReady(123,456));Assert.False(f.Api.WorkerReady(124,456));
        f.Api.Request(id,Actor);f.Api.Request(id,Actor);
        Assert.Throws<InvalidOperationException>(()=>f.Api.Request(Guid.NewGuid(),Actor));
        var heartbeat=Path.Combine(f.Root,"Results","worker-ready.json");
        var data=JsonNode.Parse(File.ReadAllText(heartbeat))!;data["at"]=DateTimeOffset.UtcNow.AddSeconds(-20);File.WriteAllText(heartbeat,data.ToJsonString());
        Assert.False(f.Api.WorkerReady());f.Api.Request(id,Actor);Assert.Equal("Queued",f.Api.Read(id,Actor).State);
        Assert.Single(Directory.GetFiles(Path.Combine(f.Root,"Requests"),"*.json"));
    }
    private static DefaultHttpContext Context(string? actor)
    {var c=new DefaultHttpContext();c.Request.Scheme="http";c.Request.Host=new("127.0.0.1",5190);if(actor is not null)c.User=new(new ClaimsIdentity([new Claim(ClaimTypes.Name,actor)],"offline"));return c;}
    private sealed class Auth:IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? resource,string policy){Assert.Equal(SandboxDraftApi.Policy,policy);return Task.FromResult(p.Identity?.IsAuthenticated==true?AuthorizationResult.Success():AuthorizationResult.Failed());}
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>Task.FromResult(AuthorizationResult.Failed());
    }
    private sealed class Fake:IManualBackupChannel
    {
        public string? Actor;public MemoryStream Stream {get;}=new([1,2,3]);
        public void Request(Guid id,string actor)=>Actor=actor;
        public ManualBackupStatus Read(Guid id,string actor)=>new(id,"Queued","Queued");
        public ManualBackupDownload Download(Guid id,string actor)=>new(Stream,"Tandis-Database-20261125-120000-UTC.bak");
    }
    private sealed class Fixture:IDisposable
    {
        public static readonly byte[] Bytes=[1,2,3,4,5]; // Synthetic bytes, never a SQL backup.
        public string Root {get;}=Path.Combine(Path.GetTempPath(),"TandisManualBackupTests-"+Guid.NewGuid().ToString("N"));
        public string Proof {get;}
        public ManualBackupChannel Api {get;} public ManualBackupChannel Operator {get;}
        public Fixture(){Directory.CreateDirectory(Root);Directory.CreateDirectory(Path.Combine(Root,"Requests"));Directory.CreateDirectory(Path.Combine(Root,"Results"));Proof=Path.Combine(Root,"proof");Directory.CreateDirectory(Proof);Api=new(Root,(_,_,_)=>{});Operator=new(Root,(_,_,_)=>{},true);}
        public SqlDatabaseBackupResult Backup()
        {var op=Guid.NewGuid();var name="TandisWeb_Sandbox_20261125-120000_UTC_"+op.ToString("N")+".bak";var file=Path.Combine(Proof,name);File.WriteAllBytes(file,Bytes);return new(op,file,Convert.ToHexString(SHA256.HashData(Bytes)),DateTimeOffset.UtcNow);}
        public void Dispose(){if(!Root.StartsWith(Path.Combine(Path.GetTempPath(),"TandisManualBackupTests-"),StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException();Directory.Delete(Root,true);}
    }
}
