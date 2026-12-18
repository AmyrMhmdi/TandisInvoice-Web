using System.Security.Cryptography;
using System.Data.Common;
using System.Text.RegularExpressions;

namespace TandisInvoice.Infrastructure.Backup;

public sealed record RestoreFileSummary(string Database,string SqlVersion,string BackupDate,long Length,string Sha256,bool HeaderPassed,bool ChecksumVerified,bool IsolatedPlanPrepared)
{
    public bool IsolatedRestoreVerified=>false;
    public bool CheckDbPassed=>false;
    public bool LiveRestoreEnabled=>false;
    public string Coverage=>"DATABASE-ONLY";
}
public sealed record RestoreValidationStatus(Guid Id,string State,string Stage,RestoreFileSummary? Summary=null,string? Error=null);

public sealed partial class ManualBackupChannel
{
    // Retry only exclusive lock acquisition, never a request body or a state transition.
    private static async Task<FileStream> AcquireRecoveryApiGate(string path,long deadline,CancellationToken cancellation)
    {
        while(true)
        {
            cancellation.ThrowIfCancellationRequested();
            FileStream lease;
            try{lease=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException e)when(IsMaintenanceSharingViolation(e))
            {
                var remaining=deadline-Environment.TickCount64;
                if(remaining<=0)throw;
                await Task.Delay((int)Math.Min(50,remaining),cancellation).ConfigureAwait(false);
                continue;
            }
            if(cancellation.IsCancellationRequested){lease.Dispose();cancellation.ThrowIfCancellationRequested();}
            return lease;
        }
    }
    private sealed record RestoreRequest(Guid Id,string Actor,string Name,long Length,string Sha256,DateTimeOffset CreatedAt);
    private sealed record RestoreResult(string Actor,RestoreValidationStatus Status);
    private string RestoreRequestPath(Guid id){Id(id);return Path.Combine(inbox,id.ToString("N")+".restore.json");}
    private string RestoreUploadPath(Guid id){Id(id);return Path.Combine(inbox,id.ToString("N")+".upload.bak");}
    private string RestoreResultPath(Guid id){Id(id);return Path.Combine(results,id.ToString("N")+".restore.json");}
    private static void CheckRestore(RestoreRequest r,Guid id,string actor)
    {
        if(r.Id!=id||id==Guid.Empty||string.IsNullOrWhiteSpace(r.Actor)||r.Actor.Length>256||r.CreatedAt==default||r.Length<512||!Regex.IsMatch(r.Sha256??"","^[0-9A-F]{64}$")||string.IsNullOrEmpty(r.Name)||r.Name.Length is <5 or >160||r.Name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||Path.GetFileName(r.Name)!=r.Name||!r.Name.EndsWith(".bak",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Invalid restore upload metadata.");
        if(!r.Actor.Equals(actor,StringComparison.OrdinalIgnoreCase))throw new UnauthorizedAccessException("Restore request belongs to another user.");
    }
    // A queued upload is NOT a valid SQL backup. Only the separate operator can attest file checks.
    public async Task<RestoreValidationStatus> UploadRestore(Guid id,string actor,string name,long length,string sha256,Stream body,CancellationToken cancellation)
    {
        if(operatorSide)throw new InvalidOperationException("Application upload context required.");
        Ensure();var request=new RestoreRequest(id,actor,name,length,sha256,DateTimeOffset.UtcNow);CheckRestore(request,id,actor);
        var deadline=Environment.TickCount64+3000;
        using var gate=await AcquireRecoveryApiGate(Path.Combine(inbox,"restore-enqueue.lock"),deadline,cancellation).ConfigureAwait(false);
        var manifest=RestoreRequestPath(id);var upload=RestoreUploadPath(id);var repeat=File.Exists(manifest);
        if(repeat)
        {
            guard(manifest,false,true);using var existing=File.Open(manifest,FileMode.Open,FileAccess.Read,FileShare.Read);
            var old=Decode<RestoreRequest>(existing);CheckRestore(old,id,actor);
            if(old.Name!=name||old.Length!=length||old.Sha256!=sha256)throw new InvalidDataException("Conflicting upload key.");
        }
        else
        {
            using var recoveryGate=await AcquireRecoveryApiGate(Path.Combine(inbox,"recovery-enqueue.lock"),deadline,cancellation).ConfigureAwait(false);
            var active=Directory.EnumerateFiles(inbox,"*.upload.tmp").Count();
            foreach(var staged in Directory.EnumerateFiles(inbox,"*.upload.bak"))
            {
                if(!Guid.TryParseExact(Path.GetFileName(staged)[..^11],"N",out var stagedId))throw new InvalidDataException("Unknown staged upload.");
                var prior=ReadMaintenanceFile<RestoreRequest>(RestoreRequestPath(stagedId),true);CheckRestore(prior,stagedId,prior.Actor);
                if(!InactiveRestoreUpload(prior,ReadRestore(stagedId,prior.Actor)))active++;
            }
            if(File.Exists(upload)||active>=4)throw new InvalidOperationException("Active restore staging is full or requires operator review.");
            RequireRestoreUploadSpace(RestoreCapacity.Available(inbox),length);
        }
        var temporary=Path.Combine(inbox,id.ToString("N")+"."+Guid.NewGuid().ToString("N")+".upload.tmp");
        using var inactivity=new RestoreUploadInactivity(cancellation);
        try
        {
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using(var output=repeat?null:new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                var buffer=new byte[65536];long total=0;int count;
                while((count=await body.ReadAsync(buffer,inactivity.Token))>0)
                {
                    total=checked(total+count);if(total>length)throw new InvalidDataException("Upload exceeds declared length.");
                    hash.AppendData(buffer,0,count);if(output is not null)await output.WriteAsync(buffer.AsMemory(0,count),inactivity.Token);
                    inactivity.Progress(count);
                }
                if(total!=length||Convert.ToHexString(hash.GetHashAndReset())!=sha256)throw new InvalidDataException("Upload length or SHA-256 mismatch.");
                if(output is not null){await output.FlushAsync(inactivity.Token);output.Flush(true);}
            }
            inactivity.Token.ThrowIfCancellationRequested();
            if(!repeat){guard(temporary,false,true);File.Move(temporary,upload,false);Atomic(manifest,request,false,true);}
            return ReadRestore(id,actor);
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    public RestoreValidationStatus ReadRestore(Guid id,string actor)
    {
        Ensure();var manifest=RestoreRequestPath(id);guard(manifest,false,true);
        using var file=File.Open(manifest,FileMode.Open,FileAccess.Read,FileShare.Read);var request=Decode<RestoreRequest>(file);CheckRestore(request,id,actor);
        var path=RestoreResultPath(id);if(!File.Exists(path))return new(id,"Queued","Queued");
        guard(path,false,false);using var result=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        var value=Decode<RestoreResult>(result);
        if(!value.Actor.Equals(actor,StringComparison.OrdinalIgnoreCase)||value.Status.Id!=id||value.Status.State is not ("Processing" or "FileVerified" or "Failed" or "Expired" or "Interrupted"))throw new InvalidDataException("Invalid operator result.");
        if(value.Status.State=="FileVerified"&&(value.Status.Summary is not {} s||!s.HeaderPassed||!s.ChecksumVerified||!s.IsolatedPlanPrepared||s.Database!="TandisWeb_Sandbox"||s.Length!=request.Length||s.Sha256!=request.Sha256))throw new InvalidDataException("Incomplete file verification.");
        return value.Status;
    }
    internal static void RequireRestoreUploadSpace(long available,long length)
    {
        if(length<512||available<0)throw new InvalidDataException("Invalid restore capacity metadata.");
        if(available<checked(length*3))throw new InvalidOperationException("فضای آزاد کافی برای بارگذاری امن پشتیبان وجود ندارد.");
    }
    private bool InactiveRestoreUpload(RestoreRequest request,RestoreValidationStatus status)
    {
        if(status.State is "Queued" or "Processing" or "Interrupted")return false;
        var terminalRecovery=false;
        if(File.Exists(RecoveryRequestPath(request.Id)))
        {
            var recovery=ReadRecovery(request.Id,request.Actor);
            // Protected terminal outcomes resolve their historical consent and cutover evidence.
            if(recovery.State is "Complete" or "RolledBack")return true;
            if(recovery.State!="Failed"||recovery.Error=="MaintenanceHeld")return false;
            terminalRecovery=true;
        }
        if(File.Exists(RecoveryConsentPath(request.Id))||File.Exists(RecoveryPath(request.Id,"cutover.started.json"))
            ||File.Exists(RecoveryPath(request.Id,"maintenance.json")))return false;
        if(!terminalRecovery&&(File.Exists(RecoveryPath(request.Id,"prepare.started.json"))
            ||File.Exists(RecoveryPath(request.Id,"candidate.json"))))return false;
        return terminalRecovery||status.State is "Failed" or "Expired"
            ||status.State=="FileVerified"&&(DateTimeOffset.UtcNow-request.CreatedAt>TimeSpan.FromMinutes(15)||request.CreatedAt>DateTimeOffset.UtcNow.AddMinutes(1));
    }
    private bool RestoreRetirementMaintenancePending()
    {
        var maintenance=ReadMaintenance();
        return maintenance is not null&&maintenance.State!="Released";
    }
    private sealed record StagingRetirement(Guid Id,string Actor,long Length,string Sha256,DateTimeOffset At,bool Completed);
    private string StagingRetirementPath(Guid id)=>Path.Combine(results,id.ToString("N")+".restore.staging-retirement.json");
    // Caller owns the existing operator lease. Lock order is restore, then recovery.
    private bool ReclaimInactiveRestoreUploads()
    {
        FileStream? uploadGate=null,recoveryGate=null;var reclaimed=false;
        try
        {
            try
            {
                uploadGate=new FileStream(Path.Combine(inbox,"restore-enqueue.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                recoveryGate=new FileStream(Path.Combine(inbox,"recovery-enqueue.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            }
            catch(IOException e)when(IsMaintenanceSharingViolation(e)){return false;}
            if(RestoreRetirementMaintenancePending())return false;
            var ids=new HashSet<Guid>();
            foreach(var file in Directory.EnumerateFiles(inbox,"*.upload.bak"))
                if(Guid.TryParseExact(Path.GetFileName(file)[..^11],"N",out var id)&&file==RestoreUploadPath(id))ids.Add(id);
            // Pending receipts must also be revisited after a crash following deletion.
            foreach(var file in Directory.EnumerateFiles(results,"*.restore.staging-retirement.json"))
            {
                var name=Path.GetFileName(file);
                if(name.Length>=32&&Guid.TryParseExact(name[..32],"N",out var id)&&file==StagingRetirementPath(id))ids.Add(id);
            }
            foreach(var id in ids)
            {
                try
                {
                    var request=ReadMaintenanceFile<RestoreRequest>(RestoreRequestPath(id),true);CheckRestore(request,id,request.Actor);
                    var status=ReadRestore(id,request.Actor);
                    if(RestoreRetirementMaintenancePending()||!InactiveRestoreUpload(request,status))continue;
                    var file=RestoreUploadPath(id);var receiptPath=StagingRetirementPath(id);
                    StagingRetirement? receipt=null;
                    if(File.Exists(receiptPath))
                    {
                        receipt=ReadMaintenanceFile<StagingRetirement>(receiptPath,false);
                        if(receipt.Id!=id||receipt.Actor!=request.Actor||receipt.Length!=request.Length
                            ||receipt.Sha256!=request.Sha256||receipt.At==default)continue;
                    }
                    if(!File.Exists(file))
                    {
                        // Completed means absence observed under these locks, never an assumed deletion.
                        if(receipt is {Completed:false}&&status.State is ("Failed" or "Expired")
                            &&!RestoreRetirementMaintenancePending()&&InactiveRestoreUpload(request,ReadRestore(id,request.Actor)))
                        {Atomic(receiptPath,receipt with{Completed=true},true);reclaimed=true;}
                        continue;
                    }
                    if(receipt is {Completed:true})continue; // Unexpected reappearing payload: retain.
                    guard(file,false,true);
                    // Read/write sharing is denied. Delete sharing permits unlink while retaining this handle.
                    using var held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Delete);
                    if(held.Length!=request.Length||Convert.ToHexString(SHA256.HashData(held))!=request.Sha256)continue;
                    if(receipt is null)
                    {
                        receipt=new(id,request.Actor,request.Length,request.Sha256,DateTimeOffset.UtcNow,false);
                        Atomic(receiptPath,receipt,false);
                    }
                    if(status.State=="FileVerified")
                        Atomic(RestoreResultPath(id),new RestoreResult(request.Actor,status with{State="Expired",Stage="Expired",Error="StagingRetired"}),true);
                    if(RestoreRetirementMaintenancePending()||!InactiveRestoreUpload(request,ReadRestore(id,request.Actor)))continue;
                    guard(file,false,true);File.Delete(file);held.Dispose();
                    Atomic(receiptPath,receipt with{Completed=true},true);reclaimed=true;
                }
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                { /* Uncertainty retains payload/evidence or a resumable pending receipt. */ }
            }
            return reclaimed;
        }
        finally{recoveryGate?.Dispose();uploadGate?.Dispose();}
    }
    // Caller holds the existing exclusive operator lease. No retry after a durable started marker.
    public bool ProcessRestoreNext(Func<Stream,long,string,Action<string>,RestoreFileSummary> validate,CancellationToken stop,Func<Exception,int?>? sqlErrorNumber=null)
    {
        if(!operatorSide)throw new UnauthorizedAccessException("Operator context required.");Ensure();
        var reclaimed=ReclaimInactiveRestoreUploads();
        foreach(var path in Directory.EnumerateFiles(inbox,"*.restore.json").Order(StringComparer.Ordinal))
        {
            stop.ThrowIfCancellationRequested();
            if(!Guid.TryParseExact(Path.GetFileName(path).Replace(".restore.json","",StringComparison.Ordinal),"N",out var id))continue;
            guard(path,false,true);using var manifest=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var request=Decode<RestoreRequest>(manifest);CheckRestore(request,id,request.Actor);
            var current=ReadRestore(id,request.Actor);if(current.State is "FileVerified" or "Failed" or "Expired" or "Interrupted")continue;
            void Publish(string state,string stage,RestoreFileSummary? summary=null,string? error=null)=>Atomic(RestoreResultPath(id),new RestoreResult(request.Actor,new(id,state,stage,summary,error)),true);
            var marker=Path.Combine(results,id.ToString("N")+".restore.started");
            if(File.Exists(marker)){Publish("Interrupted","Interrupted");return true;}
            if(DateTimeOffset.UtcNow-request.CreatedAt>TimeSpan.FromMinutes(15)||request.CreatedAt>DateTimeOffset.UtcNow.AddMinutes(1)){Publish("Expired","Expired");return true;}
            Atomic(marker,new{id,request.Sha256,request.Length},false);
            var stage="Staging.Acl";
            void Progress(string next)
            {
                stage=next;
                // Detailed operator stages must not change the existing browser status contract.
                var group=next.Split('.')[0];
                Publish("Processing",group switch{"Header"=>"Header","VerifyOnly"=>"VerifyOnly","FileList" or "Plan"=>"Plan",_=>"Copy"});
            }
            void Failure(Exception exception,string code)
            {
                var errors=new List<object>();
                for(Exception? e=exception;e is not null&&errors.Count<8;e=e.InnerException)
                {
                    var number=sqlErrorNumber?.Invoke(e);
                    var category=number is not null?"SqlError":e switch
                    {
                        UnauthorizedAccessException=>"AccessDenied",
                        IOException when e.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)=>"SharingViolation",
                        InvalidDataException=>"InvalidData",
                        IOException=>"FileIoFailure",
                        InvalidCastException=>"UnexpectedValueType",
                        IndexOutOfRangeException=>"MissingColumnOrIndex",
                        DbException=>"DatabaseProviderFailure",
                        _=>"ValidationFailure"
                    };
                    errors.Add(new{type=e.GetType().FullName,hResult=$"0x{e.HResult:X8}",category,sqlErrorNumber=number});
                }
                // Sidecar stays in the existing protected Results directory. ReadRestore exposes
                // only the unchanged status file; never serialize exception messages or stacks.
                try{Atomic(Path.Combine(results,id.ToString("N")+".restore.diagnostic.json"),new{id,failedStage=stage,at=DateTimeOffset.UtcNow,errors},false);}
                finally{Publish("Failed","Failed",error:code);}
            }
            try
            {
                var upload=RestoreUploadPath(id);guard(upload,false,true);
                stage="Staging.Open";
                using var source=File.Open(upload,FileMode.Open,FileAccess.Read,FileShare.Read);
                stage="Staging.Hash";
                if(source.Length!=request.Length||Convert.ToHexString(SHA256.HashData(source))!=request.Sha256)throw new InvalidDataException("Staged upload changed.");source.Position=0;
                Progress("Copy");
                var summary=validate(source,request.Length,request.Sha256,Progress);
                stage="Result.Check";
                if(summary.Length!=request.Length||summary.Sha256!=request.Sha256||!summary.HeaderPassed||!summary.ChecksumVerified||!summary.IsolatedPlanPrepared)throw new InvalidDataException("Incomplete verification result.");
                stage="Result.Publish";
                Publish("FileVerified","FileVerified",summary);
            }
            catch(RestoreFileValidationException e){Failure(e,e.Code);}
            catch(Exception e)when(e is not OutOfMemoryException){Failure(e,"OperatorFailure");}
            return true;
        }
        return reclaimed;
    }
}

public sealed class RestoreFileValidationException(string code):Exception("Restore file validation failed: "+code)
{
    public string Code{get;}=code;
}
