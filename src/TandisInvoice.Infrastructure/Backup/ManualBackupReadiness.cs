using System.Text.Json;
namespace TandisInvoice.Infrastructure.Backup;

public sealed partial class ManualBackupChannel
{
    public bool RequireWorkerReadiness {get;set;}
    private sealed record WorkerHeartbeat(int HostId,long HostStartTicks,DateTimeOffset At,bool Recovery=false,bool Live=false);
    public void PublishWorkerHeartbeat(int hostId,long hostStartTicks,bool recovery=false,bool live=false)
    {
        if(!operatorSide)throw new UnauthorizedAccessException("Operator context required.");
        Ensure();Atomic(Path.Combine(results,"worker-ready.json"),new WorkerHeartbeat(hostId,hostStartTicks,DateTimeOffset.UtcNow,recovery,live),true);
    }
    public void WithdrawWorkerHeartbeat(int hostId,long hostStartTicks)
    {
        MaintenanceOperator();
        Atomic(Path.Combine(results,"worker-ready.json"),new WorkerHeartbeat(hostId,hostStartTicks,DateTimeOffset.MinValue),true);
    }
    public bool RecoveryWorkerReady(bool live=false)
    {
        if(!WorkerReady())return false;
        var path=Path.Combine(results,"worker-ready.json");guard(path,false,false);
        using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        var heartbeat=Decode<WorkerHeartbeat>(file);return heartbeat.Recovery&&(!live||heartbeat.Live);
    }
    public bool WorkerReady(int? hostId=null,long? hostStartTicks=null)
    {
        Ensure();var path=Path.Combine(results,"worker-ready.json");if(!File.Exists(path))return false;
        guard(path,false,false);
        using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        var value=Decode<WorkerHeartbeat>(file);var age=DateTimeOffset.UtcNow-value.At;
        return value.HostId>0&&value.HostStartTicks>0&&age>=TimeSpan.FromSeconds(-2)&&age<TimeSpan.FromSeconds(10)
            &&(hostId is null||value.HostId==hostId)&&(hostStartTicks is null||value.HostStartTicks==hostStartTicks);
    }
}
