using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Api;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class RestoreFileValidationTests
{
    private const string Actor="HOST\\staff";
    private static readonly byte[] Bytes=Enumerable.Range(0,1024).Select(n=>(byte)n).ToArray();
    private static readonly string Hash=Convert.ToHexString(SHA256.HashData(Bytes));
    [Theory][InlineData(false,true)][InlineData(true,false)]
    public async Task AuthenticationAndDisabledGateRejectBeforeStaging(bool authenticated,bool enabled)
    {
        var c=new DefaultHttpContext();if(authenticated)c.User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,Actor)],"offline"));
        var touched=false;var result=await RestoreFileValidationApi.Upload(c,new Authorization(),enabled,()=>{touched=true;throw new Exception("Must not access staging");});
        Assert.False(touched);Assert.Equal(authenticated?503:403,Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
    }
    [Fact] public async Task QueuedFileIsNotVerifiedAndLegacyBackupWorkerCannotExecuteIt()
    {
        using var f=new Fixture();var id=Guid.NewGuid();await f.Upload(id);
        Assert.Equal("Queued",f.Api.ReadRestore(id,Actor).State);
        Assert.False(f.Operator.ProcessNext(f.Root,(_,_)=>throw new Exception("Wrong workflow"),CancellationToken.None));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Api.ReadRestore(id,"HOST\\other"));
        Assert.False(f.Api.ReadRestore(id,Actor).Summary?.LiveRestoreEnabled??false);
    }
    [Fact] public async Task UploadIdempotencyIsBoundToActorHashAndFileMetadata()
    {
        using var f=new Fixture();var id=Guid.NewGuid();await f.Upload(id);await f.Upload(id);
        Assert.Single(Directory.GetFiles(f.Requests,"*.upload.bak"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Api.UploadRestore(id,"HOST\\other","sample.bak",Bytes.Length,Hash,new MemoryStream(Bytes),default));
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Api.UploadRestore(id,Actor,"other.bak",Bytes.Length,Hash,new MemoryStream(Bytes),default));
        Assert.Empty(Directory.GetFiles(f.Requests,"*.tmp"));
    }
    [Theory][InlineData("../sample.bak",1024,false)][InlineData("sample.xlsx",1024,false)][InlineData("sample.bak",0,false)][InlineData("sample.bak",134217729,false)][InlineData("sample.bak",1024,true)][InlineData("sample.bak",1025,false)]
    public async Task InvalidOrTruncatedUploadsNeverPublishRequests(string name,long size,bool badHash)
    {
        using var f=new Fixture();await Assert.ThrowsAsync<InvalidDataException>(()=>f.Api.UploadRestore(Guid.NewGuid(),Actor,name,size,badHash?new string('A',64):Hash,new MemoryStream(Bytes),default));
        Assert.Empty(Directory.GetFiles(f.Requests,"*.restore.json"));Assert.Empty(Directory.GetFiles(f.Requests,"*.upload.bak"));Assert.Empty(Directory.GetFiles(f.Requests,"*.tmp"));
    }
    [Fact] public async Task StagingIsBoundedWithoutDeletingRetainedEvidence()
    {
        using var f=new Fixture();for(var n=0;n<4;n++)await f.Upload(Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Upload(Guid.NewGuid()));Assert.Equal(4,Directory.GetFiles(f.Requests,"*.upload.bak").Length);
    }
    [Fact] public async Task ProtectedOperatorResultDoesNotClaimRestoreCheckDbOrReceipt()
    {
        using var f=new Fixture();var id=Guid.NewGuid();await f.Upload(id);var calls=0;
        Assert.True(f.Operator.ProcessRestoreNext((stream,len,hash,progress)=>{calls++;Assert.Equal(Hash,Convert.ToHexString(SHA256.HashData(stream)));progress("Header");progress("VerifyOnly");return new("TandisWeb_Sandbox","16","2026-11-25 10:00:00",len,hash,true,true,true);},default));
        var status=f.Api.ReadRestore(id,Actor);Assert.Equal("FileVerified",status.State);Assert.NotNull(status.Summary);Assert.False(status.Summary.IsolatedRestoreVerified);Assert.False(status.Summary.CheckDbPassed);Assert.False(status.Summary.LiveRestoreEnabled);
        Assert.False(f.Operator.ProcessRestoreNext((_,_,_,_)=>throw new Exception("No replay"),default));Assert.Equal(1,calls);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task TamperedOrInterruptedUploadFailsClosedWithoutRetry(bool interrupted)
    {
        using var f=new Fixture();var id=Guid.NewGuid();await f.Upload(id);
        if(interrupted)File.WriteAllText(Path.Combine(f.Root,"Results",id.ToString("N")+".restore.started"),"1");
        else File.WriteAllBytes(Path.Combine(f.Requests,id.ToString("N")+".upload.bak"),[1]);
        f.Operator.ProcessRestoreNext((_,_,_,_)=>throw new Exception("Must not execute"),default);
        Assert.Equal(interrupted?"Interrupted":"Failed",f.Api.ReadRestore(id,Actor).State);
        Assert.False(f.Operator.ProcessRestoreNext((_,_,_,_)=>throw new Exception("No retry"),default));
    }
    [Fact] public async Task ExpiredAndFailedValidationNeverAuthorizeRestore()
    {
        using var f=new Fixture();var id=Guid.NewGuid();await f.Upload(id);
        f.Operator.ProcessRestoreNext((_,_,_,_)=>throw new RestoreFileValidationException("WrongDatabase"),default);
        var result=f.Api.ReadRestore(id,Actor);Assert.Equal("Failed",result.State);Assert.Equal("WrongDatabase",result.Error);Assert.Null(result.Summary);
        var expired=Guid.NewGuid();await f.Upload(expired);var path=Path.Combine(f.Requests,expired.ToString("N")+".restore.json");var json=JsonNode.Parse(File.ReadAllText(path))!;json["createdAt"]=DateTimeOffset.UtcNow.AddHours(-1);File.WriteAllText(path,json.ToJsonString());
        f.Operator.ProcessRestoreNext((_,_,_,_)=>throw new Exception("Expired must not run"),default);Assert.Equal("Expired",f.Api.ReadRestore(expired,Actor).State);
    }
    [Fact] public async Task RestoreDiagnosticsCaptureInnerSqlNumberWithoutExposingSecretsOrChangingPublicFailure()
    {
        using var f=new Fixture();var id=Guid.NewGuid();await f.Upload(id);
        var secret="Password=private; C:\\sensitive\\invoice.bak; token=private";
        f.Operator.ProcessRestoreNext((_,_,_,progress)=>
        {
            progress("Header.Execute");
            Assert.Equal("Header",f.Api.ReadRestore(id,Actor).Stage);
            throw new InvalidOperationException(secret,new SyntheticSqlException(secret,3201));
        },default,e=>e is SyntheticSqlException sql?sql.Number:null);
        var status=f.Api.ReadRestore(id,Actor);Assert.Equal("Failed",status.State);Assert.Equal("Failed",status.Stage);Assert.Equal("OperatorFailure",status.Error);
        var diagnostic=File.ReadAllText(Path.Combine(f.Root,"Results",id.ToString("N")+".restore.diagnostic.json"));var json=JsonNode.Parse(diagnostic)!;
        Assert.Equal(id.ToString(),json["id"]!.GetValue<string>());Assert.Equal("Header.Execute",json["failedStage"]!.GetValue<string>());
        Assert.Equal(3201,json["errors"]![1]!["sqlErrorNumber"]!.GetValue<int>());Assert.Equal("SqlError",json["errors"]![1]!["category"]!.GetValue<string>());
        Assert.Equal("0x80131904",json["errors"]![1]!["hResult"]!.GetValue<string>());
        foreach(var text in new[]{"Password","sensitive","token","stackTrace",secret})Assert.DoesNotContain(text,diagnostic);
        var publicJson=JsonSerializer.Serialize(status);Assert.DoesNotContain("3201",publicJson);Assert.DoesNotContain("Header.Execute",publicJson);Assert.DoesNotContain("SyntheticSqlException",publicJson);
        using var owner=f.Operator.AcquireOperatorLease();
        var staged=Path.Combine(f.Requests,id.ToString("N")+".upload.bak");
        var receipt=Path.Combine(f.Root,"Results",id.ToString("N")+".restore.staging-retirement.json");
        var evidence=Directory.GetFiles(f.Root,"*",SearchOption.AllDirectories)
            .Where(p=>p!=staged&&!p.EndsWith(".lock",StringComparison.Ordinal)).ToDictionary(p=>p,p=>File.ReadAllBytes(p));
        var retries=0;
        RestoreFileSummary NoRetry(Stream _,long length,string hash,Action<string> progress){retries++;throw new Exception("No validation retry permitted");}
        Assert.True(f.Operator.ProcessRestoreNext(NoRetry,default)); // Eligible staged copy retired, not validation replayed.
        Assert.Equal(0,retries);Assert.False(File.Exists(staged));Assert.Equal(status,f.Api.ReadRestore(id,Actor));
        foreach(var file in evidence)Assert.Equal(file.Value,File.ReadAllBytes(file.Key));
        Assert.Equal(evidence.Keys.Append(receipt).Order(),Directory.GetFiles(f.Root,"*",SearchOption.AllDirectories).Where(p=>!p.EndsWith(".lock",StringComparison.Ordinal)).Order());
        var retired=JsonNode.Parse(File.ReadAllText(receipt))!;
        Assert.Equal(id.ToString(),retired["id"]!.GetValue<string>());Assert.Equal(Actor,retired["actor"]!.GetValue<string>());
        Assert.Equal(Bytes.Length,retired["length"]!.GetValue<long>());Assert.Equal(Hash,retired["sha256"]!.GetValue<string>());
        Assert.True(retired["completed"]!.GetValue<bool>());Assert.True(DateTimeOffset.TryParse(retired["at"]!.GetValue<string>(),out _));
        var receiptBytes=File.ReadAllBytes(receipt);
        Assert.False(f.Operator.ProcessRestoreNext(NoRetry,default));Assert.Equal(0,retries);
        Assert.Equal(receiptBytes,File.ReadAllBytes(receipt));
        foreach(var file in evidence)Assert.Equal(file.Value,File.ReadAllBytes(file.Key));
        Assert.Equal(diagnostic,File.ReadAllText(Path.Combine(f.Root,"Results",id.ToString("N")+".restore.diagnostic.json")));
    }
    [Theory][InlineData("ProtectedCopy.Hash","Copy")][InlineData("Header.ReadValues","Header")][InlineData("VerifyOnly.Execute","VerifyOnly")][InlineData("FileList.ReadRow","Plan")][InlineData("Plan.DatabaseTarget","Plan")][InlineData("Plan.Write","Plan")]
    public async Task RestoreDiagnosticsRetainDetailedStageButKeepPublicProgressCompatible(string failedStage,string publicStage)
    {
        using var f=new Fixture();var id=Guid.NewGuid();await f.Upload(id);
        f.Operator.ProcessRestoreNext((_,_,_,progress)=>{progress(failedStage);Assert.Equal(publicStage,f.Api.ReadRestore(id,Actor).Stage);throw new InvalidCastException("private file path");},default);
        var diagnostic=JsonNode.Parse(File.ReadAllText(Path.Combine(f.Root,"Results",id.ToString("N")+".restore.diagnostic.json")))!;
        Assert.Equal(failedStage,diagnostic["failedStage"]!.GetValue<string>());Assert.Equal("UnexpectedValueType",diagnostic["errors"]![0]!["category"]!.GetValue<string>());
        Assert.Null(diagnostic["errors"]![0]!["sqlErrorNumber"]);Assert.Equal("Failed",f.Api.ReadRestore(id,Actor).State);
    }
    [Fact] public async Task RestoreDiagnosticsPreserveKnownValidationCodeAndRecordStagingIntegrityFailures()
    {
        using var f=new Fixture();var known=Guid.NewGuid();await f.Upload(known);
        f.Operator.ProcessRestoreNext((_,_,_,progress)=>{progress("Header.ReadValues");throw new RestoreFileValidationException("WrongDatabase");},default);
        Assert.Equal("WrongDatabase",f.Api.ReadRestore(known,Actor).Error);
        var corrupt=Guid.NewGuid();await f.Upload(corrupt);File.WriteAllBytes(Path.Combine(f.Requests,corrupt.ToString("N")+".upload.bak"),[1]);
        f.Operator.ProcessRestoreNext((_,_,_,_)=>throw new Exception("Must not validate corrupt upload"),default);
        var diagnostic=JsonNode.Parse(File.ReadAllText(Path.Combine(f.Root,"Results",corrupt.ToString("N")+".restore.diagnostic.json")))!;
        Assert.Equal("Staging.Hash",diagnostic["failedStage"]!.GetValue<string>());Assert.Equal("InvalidData",diagnostic["errors"]![0]!["category"]!.GetValue<string>());
    }
    [Fact] public async Task StagingRetirementReclaimsFourRetainedUploadsAndAllowsEightAttempts()
    {
        using var f=new Fixture();using var owner=f.Operator.AcquireOperatorLease();
        var ids=new List<Guid>();
        for(var n=0;n<4;n++){var id=Guid.NewGuid();ids.Add(id);await f.Upload(id);VerifyStaging(f);}
        foreach(var id in ids)AgeStaging(f,id);
        var original=Path.Combine(f.Root,"original.bak");var protectedBackup=Path.Combine(f.Root,"Results","protected-backup.bak");
        File.WriteAllBytes(original,Bytes);File.WriteAllBytes(protectedBackup,Bytes);
        var evidence=ids.SelectMany(id=>new[]{Path.Combine(f.Requests,id.ToString("N")+".restore.json"),Path.Combine(f.Root,"Results",id.ToString("N")+".restore.started")})
            .Append(original).Append(protectedBackup).ToDictionary(p=>p,File.ReadAllBytes);
        SweepStaging(f);Assert.Empty(Directory.GetFiles(f.Requests,"*.upload.bak"));
        foreach(var file in evidence)Assert.Equal(file.Value,File.ReadAllBytes(file.Key));
        foreach(var id in ids)
        {
            var status=f.Api.ReadRestore(id,Actor);Assert.Equal("Expired",status.State);Assert.Equal(Hash,status.Summary!.Sha256);
            Assert.True(JsonNode.Parse(File.ReadAllText(RetirementPath(f,id)))!["completed"]!.GetValue<bool>());
        }
        Assert.Equal("Expired",(await f.Upload(ids[0])).State);
        Assert.False(File.Exists(UploadPath(f,ids[0])));
        for(var n=0;n<4;n++){var id=Guid.NewGuid();await f.Upload(id);VerifyStaging(f);AgeStaging(f,id);SweepStaging(f);}
        Assert.Equal(8,Directory.GetFiles(f.Requests,"*.restore.json").Length);
        Assert.Empty(Directory.GetFiles(f.Requests,"*.upload.bak"));
        var completed=Directory.GetFiles(Path.Combine(f.Root,"Results"),"*.restore.staging-retirement.json").ToDictionary(p=>p,File.ReadAllBytes);
        SweepStaging(f);
        foreach(var file in completed)Assert.Equal(file.Value,File.ReadAllBytes(file.Key));
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task StagingRetirementProtectsActiveRequestsAndValidConsent(bool consent)
    {
        using var f=new Fixture();using var owner=f.Operator.AcquireOperatorLease();
        var id=Guid.NewGuid();await f.Upload(id);VerifyStaging(f);PrepareStaging(f,id);
        if(consent){var status=f.Api.ReadRecovery(id,Actor);f.Api.ConfirmRecovery(id,Actor,status.ConfirmationToken!.Value,Hash,"بازیابی");}
        AgeStaging(f,id);
        for(var n=0;n<3;n++){await f.Upload(Guid.NewGuid());VerifyStaging(f);}
        var evidence=StagingEvidence(f);SweepStaging(f);
        foreach(var file in evidence)Assert.Equal(file.Value,File.ReadAllBytes(file.Key));
        Assert.Equal("AwaitingConfirmation",f.Api.ReadRecovery(id,Actor).State);
        Assert.True(File.Exists(UploadPath(f,id)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Upload(Guid.NewGuid()));
    }
    [Theory][InlineData("Complete")][InlineData("RolledBack")]
    public async Task StagingRetirementTerminalRecoveriesPreserveHistoricalEvidence(string state)
    {
        using var f=new Fixture();using var owner=f.Operator.AcquireOperatorLease();
        var id=Guid.NewGuid();await f.Upload(id);VerifyStaging(f);PrepareStaging(f,id);
        var status=f.Api.ReadRecovery(id,Actor);f.Api.ConfirmRecovery(id,Actor,status.ConfirmationToken!.Value,Hash,"بازیابی");
        File.WriteAllText(Path.Combine(f.Root,"Results",id.ToString("N")+".recovery.result.json"),
            JsonSerializer.Serialize(new{actor=Actor,status=new RecoveryStatus(id,state,state)},new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
        File.WriteAllText(Path.Combine(f.Root,"Results",id.ToString("N")+".recovery.cutover.started.json"),"retained historical cutover");
        File.WriteAllText(Path.Combine(f.Root,"Results",id.ToString("N")+".recovery.maintenance.json"),"retained historical maintenance");
        f.Operator.InitializeMaintenance();
        var excluded=Path.Combine(f.Root,"Results",id.ToString("N")+".restore.json");
        var evidence=StagingEvidence(f).Where(p=>p.Key!=excluded&&p.Key!=UploadPath(f,id)).ToDictionary(p=>p.Key,p=>p.Value);
        SweepStaging(f);Assert.False(File.Exists(UploadPath(f,id)));Assert.Equal(state,f.Api.ReadRecovery(id,Actor).State);
        foreach(var file in evidence)Assert.Equal(file.Value,File.ReadAllBytes(file.Key));
        Assert.True(JsonNode.Parse(File.ReadAllText(RetirementPath(f,id)))!["completed"]!.GetValue<bool>());
    }
    [Theory][InlineData("maintenance")][InlineData("cutover")][InlineData("lock")][InlineData("open-file")]
    public async Task StagingRetirementUncertaintyAndContentionRetainUploads(string protection)
    {
        using var f=new Fixture();using var owner=f.Operator.AcquireOperatorLease();
        var id=Guid.NewGuid();await f.Upload(id);VerifyStaging(f);AgeStaging(f,id);
        if(protection=="maintenance"){f.Operator.InitializeMaintenance();f.Operator.RequestMaintenance();}
        if(protection=="cutover")File.WriteAllText(Path.Combine(f.Root,"Results",id.ToString("N")+".recovery.cutover.started.json"),"uncertain");
        using var held=protection=="lock"?File.Open(Path.Combine(f.Requests,"recovery-enqueue.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)
            :protection=="open-file"?File.Open(UploadPath(f,id),FileMode.Open,FileAccess.Read,FileShare.Read):null;
        SweepStaging(f);Assert.True(File.Exists(UploadPath(f,id)));
        Assert.Equal("FileVerified",f.Api.ReadRestore(id,Actor).State);Assert.False(File.Exists(RetirementPath(f,id)));
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task StagingRetirementReceiptResumesAcrossCrashBoundary(bool afterDeletion)
    {
        using var f=new Fixture();using var owner=f.Operator.AcquireOperatorLease();
        var id=Guid.NewGuid();await f.Upload(id);VerifyStaging(f);AgeStaging(f,id);
        var receipt=RetirementPath(f,id);var upload=UploadPath(f,id);var failed=false;
        var result=Path.Combine(f.Root,"Results",id.ToString("N")+".restore.json");
        var interrupted=new ManualBackupChannel(f.Root,(p,_,_)=>{
            if(!failed&&(afterDeletion?p.StartsWith(receipt+".",StringComparison.Ordinal)&&!File.Exists(upload)
                :p.StartsWith(result+".",StringComparison.Ordinal)&&File.Exists(receipt)))
            {failed=true;throw new IOException("Isolated interruption");}
        },true);
        interrupted.ProcessRestoreNext((_,_,_,_)=>throw new Exception("No validation"),default);
        Assert.True(failed);Assert.Equal(!afterDeletion,File.Exists(upload));
        var intent=JsonNode.Parse(File.ReadAllText(receipt))!;
        Assert.False(intent["completed"]!.GetValue<bool>());var originalAt=intent["at"]!.ToJsonString();
        SweepStaging(f);
        var completed=JsonNode.Parse(File.ReadAllText(receipt))!;
        Assert.True(completed["completed"]!.GetValue<bool>());Assert.Equal(originalAt,completed["at"]!.ToJsonString());
        Assert.False(File.Exists(upload));Assert.Equal("Expired",f.Api.ReadRestore(id,Actor).State);
        var bytes=File.ReadAllBytes(receipt);SweepStaging(f);Assert.Equal(bytes,File.ReadAllBytes(receipt));
    }
    [Theory][InlineData(0)][InlineData(3071)]
    public void StagingRetirementInsufficientDiskSpaceIsRejected(long available)
    {
        Assert.Throws<InvalidOperationException>(()=>ManualBackupChannel.RequireRestoreUploadSpace(available,Bytes.Length));
        ManualBackupChannel.RequireRestoreUploadSpace(Bytes.Length*3,Bytes.Length);
    }
    private static string UploadPath(Fixture f,Guid id)=>Path.Combine(f.Requests,id.ToString("N")+".upload.bak");
    private static string RetirementPath(Fixture f,Guid id)=>Path.Combine(f.Root,"Results",id.ToString("N")+".restore.staging-retirement.json");
    private static void VerifyStaging(Fixture f)=>Assert.True(f.Operator.ProcessRestoreNext(
        (_,length,hash,_)=>new("TandisWeb_Sandbox","16","2026-11-30",length,hash,true,true,true),default));
    private static void SweepStaging(Fixture f)=>f.Operator.ProcessRestoreNext((_,_,_,_)=>throw new Exception("No validation expected"),default);
    private static Dictionary<string,byte[]> StagingEvidence(Fixture f)=>Directory.GetFiles(f.Root,"*",SearchOption.AllDirectories)
        .Where(p=>!p.EndsWith(".lock",StringComparison.Ordinal)).ToDictionary(p=>p,File.ReadAllBytes);
    private static void PrepareStaging(Fixture f,Guid id)
    {
        f.Operator.PublishWorkerHeartbeat(123,456,true,true);f.Api.RequestRecoveryPreparation(id,Actor);
        Assert.True(f.Operator.ProcessRecoveryNext((_,_,hash,_)=>new("TandisWeb_RestoreCheck_"+Guid.NewGuid().ToString("N"),hash,new string('A',64),new string('B',64),true,true),
            (_,_,_,_)=>throw new Exception("Must not cut over"),true,default));
    }
    private static void AgeStaging(Fixture f,Guid id)
    {
        var path=Path.Combine(f.Requests,id.ToString("N")+".restore.json");
        var data=JsonNode.Parse(File.ReadAllText(path))!;data["createdAt"]=DateTimeOffset.UtcNow.AddMinutes(-16);
        File.WriteAllText(path,data.ToJsonString());
    }
    private sealed class SyntheticSqlException:DbException
    {
        public int Number{get;}
        public SyntheticSqlException(string message,int number):base(message){Number=number;HResult=unchecked((int)0x80131904);}
    }
    private sealed class Fixture:IDisposable
    {
        public string Root{get;}=Path.Combine(Path.GetTempPath(),"TandisRestoreTests-"+Guid.NewGuid().ToString("N"));
        public string Requests=>Path.Combine(Root,"Requests");
        public ManualBackupChannel Api{get;}public ManualBackupChannel Operator{get;}
        public Fixture(){Directory.CreateDirectory(Requests);Directory.CreateDirectory(Path.Combine(Root,"Results"));Api=new(Root,(_,_,_)=>{});Operator=new(Root,(_,_,_)=>{},true);}
        public Task<RestoreValidationStatus> Upload(Guid id)=>Api.UploadRestore(id,Actor,"sample.bak",Bytes.Length,Hash,new MemoryStream(Bytes),default);
        public void Dispose(){if(Path.GetFullPath(Root).StartsWith(Path.Combine(Path.GetTempPath(),"TandisRestoreTests-"),StringComparison.Ordinal))Directory.Delete(Root,true);}
    }
    private sealed class Authorization:IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>Task.FromResult(AuthorizationResult.Success());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policy)=>Task.FromResult(AuthorizationResult.Success());
    }
}
