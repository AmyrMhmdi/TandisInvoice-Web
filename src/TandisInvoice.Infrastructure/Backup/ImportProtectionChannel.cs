using System.Text.RegularExpressions;
namespace TandisInvoice.Infrastructure.Backup;

public sealed record ImportProtectionRequest(Guid Id,string Actor,Guid Epoch,long Revision,string Digest,string FileSha256,string StateHash,string Kind,DateTimeOffset At);
public sealed record ImportProtectionStatus(ImportProtectionRequest Request,string State,string Stage,Guid? ReceiptId=null);
// Separate filenames and protocol. DatabaseBackupOnly validation/permissions are untouched.
public sealed partial class ManualBackupChannel
{
    private sealed record ImportWorker(int HostId,long Ticks,DateTimeOffset At);
    public void PublishImportWorker(int hostId,long ticks)
    {MaintenanceOperator();Atomic(Path.Combine(results,"import-worker-ready.json"),new ImportWorker(hostId,ticks,DateTimeOffset.UtcNow),true);}
    private bool ImportWorkerReady()
    {
        var path=Path.Combine(results,"import-worker-ready.json");if(!File.Exists(path))return false;
        var worker=ReadMaintenanceFile<ImportWorker>(path,false);var age=DateTimeOffset.UtcNow-worker.At;
        return age>=TimeSpan.FromSeconds(-2)&&age<TimeSpan.FromSeconds(10)&&WorkerReady(worker.HostId,worker.Ticks);
    }
    private string ImportRequestPath(Guid id){Id(id);return Path.Combine(inbox,id.ToString("N")+".import.request.json");}
    private string ImportResultPath(Guid id)=>Path.Combine(results,id.ToString("N")+".import.result.json");
    private void CheckImport(ImportProtectionRequest r)
    {
        Id(r.Id);
        if(string.IsNullOrWhiteSpace(r.Actor)||r.Actor.Length>256||r.Revision<0||r.At==default||r.Kind is not ("Import" or "Details")||
            new[]{r.Digest,r.FileSha256,r.StateHash}.Any(h=>!Regex.IsMatch(h??"","^[A-F0-9]{64}$")))throw new InvalidDataException("Invalid Import binding.");
    }
    public ImportProtectionStatus RequestImportProtection(ImportProtectionRequest request)
    {
        Ensure();if(operatorSide)throw new UnauthorizedAccessException();CheckImport(request);
        if(request.Epoch!=ReadDatabaseEpoch())throw new InvalidOperationException("Import epoch changed.");
        using var gate=new FileStream(Path.Combine(inbox,"import-enqueue.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var path=ImportRequestPath(request.Id);
        if(File.Exists(path))
        {
            var old=ReadMaintenanceFile<ImportProtectionRequest>(path,true);
            if((old with{At=request.At})!=request)throw new InvalidDataException("Import request identity conflict.");
            return ReadImportProtection(request.Id,request.Actor);
        }
        if(!ImportWorkerReady()||ReadMaintenance() is not {State:"Released"})throw new InvalidOperationException("Import operator not ready.");
        foreach(var pending in Directory.EnumerateFiles(inbox,"*.import.request.json"))
        {
            var r=ReadMaintenanceFile<ImportProtectionRequest>(pending,true);
            if(ReadImportProtection(r.Id,r.Actor).State is "Queued" or "Processing")throw new InvalidOperationException("Import protection already pending.");
        }
        Atomic(path,request,false,true);return new(request,"Queued","Queued");
    }
    public ImportProtectionStatus ReadImportProtection(Guid id,string actor)
    {
        Ensure();var request=ReadMaintenanceFile<ImportProtectionRequest>(ImportRequestPath(id),true);CheckImport(request);
        if(request.Id!=id||!request.Actor.Equals(actor,StringComparison.OrdinalIgnoreCase))throw new UnauthorizedAccessException();
        var path=ImportResultPath(id);if(!File.Exists(path))return new(request,"Queued","Queued");
        var value=ReadMaintenanceFile<ImportProtectionStatus>(path,false);
        if(value.Request!=request||value.State is not ("Processing" or "Ready" or "Failed" or "Interrupted")||value.State=="Ready"&&value.ReceiptId is null)throw new InvalidDataException("Invalid Import result.");
        return value;
    }
    public Guid RequireImportProtection(ImportProtectionRequest binding)
    {
        var result=ReadImportProtection(binding.Id,binding.Actor);
        if(result.State!="Ready"||(result.Request with{At=binding.At})!=binding||binding.Epoch!=ReadDatabaseEpoch())throw new InvalidOperationException("Matching Import protection unavailable.");
        return result.ReceiptId!.Value;
    }
    // Caller holds the EXISTING global operator lease. No retries or cleanup.
    public bool ProcessImportProtectionNext(Func<ImportProtectionRequest,Action<string>,Guid> protect,CancellationToken stop)
    {
        MaintenanceOperator();
        foreach(var path in Directory.EnumerateFiles(inbox,"*.import.request.json").Order(StringComparer.Ordinal))
        {
            stop.ThrowIfCancellationRequested();var r=ReadMaintenanceFile<ImportProtectionRequest>(path,true);CheckImport(r);
            if(Path.GetFullPath(path)!=Path.GetFullPath(ImportRequestPath(r.Id)))throw new InvalidDataException();
            var current=ReadImportProtection(r.Id,r.Actor);if(current.State is "Ready" or "Failed" or "Interrupted")continue;
            void Publish(string state,string stage,Guid? receipt=null)=>Atomic(ImportResultPath(r.Id),new ImportProtectionStatus(r,state,stage,receipt),true);
            var marker=Path.Combine(results,r.Id.ToString("N")+".import.started");
            if(File.Exists(marker)){Publish("Interrupted","Interrupted");return true;}
            using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.WriteByte(1);file.Flush(true);}
            try
            {
                if(r.At<DateTimeOffset.UtcNow.AddMinutes(-15)||r.At>DateTimeOffset.UtcNow.AddMinutes(1)||r.Epoch!=ReadDatabaseEpoch()||ReadMaintenance() is not {State:"Released"})throw new InvalidOperationException("Import stale or maintenance active.");
                Publish("Processing","Validating");var receipt=protect(r,stage=>Publish("Processing",stage));
                if(receipt==Guid.Empty||r.Epoch!=ReadDatabaseEpoch())throw new InvalidOperationException("Import epoch/result mismatch.");
                Publish("Ready","Complete",receipt);
            }
            catch{Publish("Failed","Failed");}
            return true;
        }
        return false;
    }
}
