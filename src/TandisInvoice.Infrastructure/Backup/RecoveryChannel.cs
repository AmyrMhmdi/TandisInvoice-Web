using System.Security.Cryptography;
namespace TandisInvoice.Infrastructure.Backup;
public sealed record RecoveryStatus(Guid Id,string State,string Stage,Guid? ConfirmationToken=null,bool CanConfirm=false,bool? Reconciled=null,string? Error=null);
public sealed record RecoveryConsent(Guid Id,string Actor,Guid Token,string Sha256,string Confirmation,DateTimeOffset At);
public sealed partial class ManualBackupChannel
{
    private sealed record DatabaseEpoch(Guid Epoch);
    public Guid ReadDatabaseEpoch()
    {
        Ensure();var path=Path.Combine(results,"recovery.epoch.json");
        return File.Exists(path)?ReadMaintenanceFile<DatabaseEpoch>(path,false).Epoch:Guid.Empty;
    }
    private void PublishDatabaseEpoch(Guid epoch)
    {MaintenanceOperator();if(epoch==Guid.Empty)throw new InvalidOperationException("Epoch required.");Atomic(Path.Combine(results,"recovery.epoch.json"),new DatabaseEpoch(epoch),true);}
    private sealed record RecoveryRequest(Guid Id,string Actor,DateTimeOffset At);
    private sealed record RecoveryResult(string Actor,RecoveryStatus Status);
    private string RecoveryPath(Guid id,string suffix){Id(id);return Path.Combine(results,id.ToString("N")+".recovery."+suffix);}
    private string RecoveryRequestPath(Guid id)=>Path.Combine(inbox,id.ToString("N")+".recovery.request.json");
    private string RecoveryConsentPath(Guid id)=>Path.Combine(inbox,id.ToString("N")+".recovery.confirm.json");
    public RecoveryStatus RequestRecoveryPreparation(Guid id,string actor)=>RequestRecoveryPreparationAsync(id,actor).GetAwaiter().GetResult();
    public async Task<RecoveryStatus> RequestRecoveryPreparationAsync(Guid id,string actor,CancellationToken cancellation=default)
    {
        Ensure();if(operatorSide)throw new UnauthorizedAccessException();
        using var gate=await AcquireRecoveryApiGate(Path.Combine(inbox,"recovery-enqueue.lock"),Environment.TickCount64+3000,cancellation).ConfigureAwait(false);
        var status=ReadRestore(id,actor);if(status.State!="FileVerified")throw new InvalidOperationException("Verified file required.");
        var path=RecoveryRequestPath(id);
        if(File.Exists(path)){var previous=ReadMaintenanceFile<RecoveryRequest>(path,true);if(previous.Actor!=actor||previous.Id!=id)throw new UnauthorizedAccessException();return ReadRecovery(id,actor);}
        if(!RecoveryWorkerReady())throw new InvalidOperationException("Recovery operator unavailable.");
        foreach(var pending in Directory.EnumerateFiles(inbox,"*.recovery.request.json"))
        {var request=ReadMaintenanceFile<RecoveryRequest>(pending,true);var state=ReadRecovery(request.Id,request.Actor).State;if(state is not ("Complete" or "Failed" or "RolledBack" or "Interrupted"))throw new InvalidOperationException("Another recovery is pending.");}
        Atomic(path,new RecoveryRequest(id,actor,DateTimeOffset.UtcNow),false,true);return new(id,"Queued","Queued");
    }
    public RecoveryStatus ReadRecovery(Guid id,string actor)
    {
        Ensure();_ = ReadRestore(id,actor);
        var path=RecoveryRequestPath(id);var request=ReadMaintenanceFile<RecoveryRequest>(path,true);
        if(request.Id!=id||!request.Actor.Equals(actor,StringComparison.OrdinalIgnoreCase))throw new UnauthorizedAccessException();
        var resultPath=RecoveryPath(id,"result.json");if(!File.Exists(resultPath))return new(id,"Queued","Queued");
        var result=ReadMaintenanceFile<RecoveryResult>(resultPath,false);
        if(result.Actor!=request.Actor||result.Status.Id!=id||result.Status.State is not ("Processing" or "AwaitingConfirmation" or "Complete" or "Failed" or "RolledBack" or "Interrupted"))throw new InvalidDataException("Invalid recovery result.");
        return result.Status;
    }
    public RecoveryStatus ConfirmRecovery(Guid id,string actor,Guid token,string sha256,string confirmation)=>ConfirmRecoveryAsync(id,actor,token,sha256,confirmation).GetAwaiter().GetResult();
    public async Task<RecoveryStatus> ConfirmRecoveryAsync(Guid id,string actor,Guid token,string sha256,string confirmation,CancellationToken cancellation=default)
    {
        Ensure();if(operatorSide)throw new UnauthorizedAccessException();
        using var gate=await AcquireRecoveryApiGate(Path.Combine(inbox,"recovery-enqueue.lock"),Environment.TickCount64+3000,cancellation).ConfigureAwait(false);
        var status=ReadRecovery(id,actor);var file=ReadRestore(id,actor);
        var path=RecoveryConsentPath(id);
        if(File.Exists(path))
        {var old=ReadMaintenanceFile<RecoveryConsent>(path,true);if(old.Actor!=actor||old.Token!=token||old.Sha256!=sha256||old.Confirmation!=confirmation)throw new InvalidDataException("Conflicting recovery consent.");return status;}
        if(status.State!="AwaitingConfirmation"||!status.CanConfirm||status.ConfirmationToken!=token||file.Summary?.Sha256!=sha256||confirmation!="بازیابی"||!RecoveryWorkerReady(true))throw new InvalidOperationException("Explicit fresh live consent required.");
        Atomic(path,new RecoveryConsent(id,actor,token,sha256,confirmation,DateTimeOffset.UtcNow),false,true);return status;
    }
    public void RollbackInterruptedRecovery(string proofRoot,string service)
    {
        MaintenanceOperator();var state=ReadMaintenance();
        if(state is null||state.State is not ("Requested" or "Ready"))throw new InvalidOperationException("Pending recovery maintenance required; never roll back a released database.");
        using(var exclusion=TryAcquireMaintenanceReady(state.Id)??throw new InvalidOperationException("Drain not proved."))
            new SqlSandboxBackup(()=>System.Data.Common.DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()!).RollbackInterruptedRecovery(this,proofRoot,service,state.Id,exclusion,true);
        PublishDatabaseEpoch(state.Id);ReleaseMaintenance(state.Id);
        foreach(var path in Directory.EnumerateFiles(results,"*.recovery.maintenance.json"))
        {
            var linked=ReadMaintenanceFile<RestoreMaintenanceState>(path,false);if(linked.Id!=state.Id)continue;
            if(!Guid.TryParseExact(Path.GetFileName(path)[..32],"N",out var id))throw new InvalidDataException("Invalid recovery link.");
            var result=ReadMaintenanceFile<RecoveryResult>(RecoveryPath(id,"result.json"),false);
            Atomic(RecoveryPath(id,"result.json"),new RecoveryResult(result.Actor,new(id,"RolledBack","RolledBack")),true);
        }
    }
    // Existing global operator lease is held by the caller throughout preparation/cutover.
    public bool ProcessRecoveryNext(Func<Stream,long,string,Action<string>,RecoveryCandidateEvidence> prepare,
        Func<RecoveryCandidateEvidence,Guid,FileStream,Action<string>,RecoverySwitchResult> recover,bool allowLive,CancellationToken stop)
    {
        MaintenanceOperator();
        foreach(var path in Directory.EnumerateFiles(inbox,"*.recovery.request.json").Order(StringComparer.Ordinal))
        {
            stop.ThrowIfCancellationRequested();var request=ReadMaintenanceFile<RecoveryRequest>(path,true);Id(request.Id);
            if(Path.GetFullPath(path)!=Path.GetFullPath(RecoveryRequestPath(request.Id))||string.IsNullOrWhiteSpace(request.Actor))throw new InvalidDataException("Invalid recovery request.");
            var id=request.Id;var current=ReadRecovery(id,request.Actor);
            if(current.State is "Complete" or "Failed" or "RolledBack" or "Interrupted")continue;
            void Publish(string state,string stage,Guid? token=null,bool canConfirm=false,bool? reconciled=null,string? error=null)=>Atomic(RecoveryPath(id,"result.json"),new RecoveryResult(request.Actor,new(id,state,stage,token,canConfirm,reconciled,error)),true);
            if(current.State=="AwaitingConfirmation")
            {
                var consentPath=RecoveryConsentPath(id);
                if(!File.Exists(consentPath))
                {
                    FileStream expiryGate;
                    try{expiryGate=new FileStream(Path.Combine(inbox,"recovery-enqueue.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
                    catch(IOException e)when(IsMaintenanceSharingViolation(e)){continue;}
                    using(expiryGate)
                    {
                        current=ReadRecovery(id,request.Actor);
                        if(current.State=="AwaitingConfirmation"&&!File.Exists(consentPath)
                            &&!File.Exists(RecoveryPath(id,"cutover.started.json"))
                            &&(request.At<DateTimeOffset.UtcNow.AddMinutes(-15)||request.At>DateTimeOffset.UtcNow.AddMinutes(1)))
                        {Publish("Failed","Failed",error:"RequestExpired");return true;}
                    }
                    continue;
                }
                var consent=ReadMaintenanceFile<RecoveryConsent>(consentPath,true);var validated=ReadRestore(id,request.Actor);
                if(!allowLive||consent.Id!=id||consent.Actor!=request.Actor||consent.Token!=current.ConfirmationToken||consent.Sha256!=validated.Summary?.Sha256||consent.Confirmation!="بازیابی"||consent.At<DateTimeOffset.UtcNow.AddMinutes(-5)||consent.At>DateTimeOffset.UtcNow.AddMinutes(1))
                {Publish("Failed","Failed",error:"ConsentExpired");return true;}
                var started=RecoveryPath(id,"cutover.started.json");
                if(File.Exists(started)){Publish("Interrupted","Interrupted",error:"MaintenanceHeld");return true;}
                Atomic(started,new{id,at=DateTimeOffset.UtcNow},false);
                RestoreMaintenanceState? maintenance=null;FileStream? access=null;
                try
                {
                    var candidate=ReadMaintenanceFile<RecoveryCandidateEvidence>(RecoveryPath(id,"candidate.json"),false);
                    maintenance=RequestMaintenance();Atomic(RecoveryPath(id,"maintenance.json"),maintenance,false);
                    Publish("Processing","Draining");var deadline=DateTimeOffset.UtcNow.AddSeconds(60);
                    while(DateTimeOffset.UtcNow<deadline&&!stop.IsCancellationRequested)
                    {access=TryAcquireMaintenanceReady(maintenance.Id);if(access is not null)break;stop.WaitHandle.WaitOne(200);}
                    if(access is null)throw new InvalidOperationException("Drain unproved; retain maintenance.");
                    var result=recover(candidate,maintenance.Id,access,stage=>Publish("Processing",stage));
                    access.Dispose();access=null;PublishDatabaseEpoch(maintenance.Id);ReleaseMaintenance(maintenance.Id);
                    Publish("Complete","Complete",reconciled:result.Reconciled);
                }
                catch(RecoveryRolledBackException)
                {
                    access?.Dispose();access=null;
                    if(maintenance is null)throw;
                    PublishDatabaseEpoch(maintenance.Id);ReleaseMaintenance(maintenance.Id);Publish("RolledBack","RolledBack");
                }
                catch(Exception e)when(e is not OutOfMemoryException)
                {Publish("Failed","Failed",error:maintenance is null?"OperatorFailure":"MaintenanceHeld");}
                finally{access?.Dispose();}
                return true;
            }
            var marker=RecoveryPath(id,"prepare.started.json");
            if(File.Exists(marker)){Publish("Interrupted","Interrupted");return true;}
            if(request.At<DateTimeOffset.UtcNow.AddMinutes(-15)||request.At>DateTimeOffset.UtcNow.AddMinutes(1)){Publish("Failed","Failed",error:"RequestExpired");return true;}
            Atomic(marker,new{id,request.Actor,at=DateTimeOffset.UtcNow},false);
            try
            {
                var validated=ReadRestore(id,request.Actor);if(validated.State!="FileVerified"||validated.Summary is not {} summary)throw new InvalidDataException("File verification missing.");
                var upload=RestoreUploadPath(id);guard(upload,false,true);using var file=File.Open(upload,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(file.Length!=summary.Length||Convert.ToHexString(SHA256.HashData(file))!=summary.Sha256)throw new InvalidDataException("Upload changed.");file.Position=0;
                Publish("Processing","IsolatedRestore");var candidate=prepare(file,summary.Length,summary.Sha256,stage=>Publish("Processing",stage));
                if(!candidate.CheckDbPassed||!candidate.ReadOnly||candidate.BackupSha256!=summary.Sha256)throw new InvalidDataException("Candidate evidence missing.");
                Atomic(RecoveryPath(id,"candidate.json"),candidate,false);Publish("AwaitingConfirmation","AwaitingConfirmation",Guid.NewGuid(),allowLive);
            }
            catch(Exception e)when(e is not OutOfMemoryException){Publish("Failed","Failed",error:"OperatorFailure");}
            return true;
        }
        return false;
    }
}
