namespace TandisInvoice.Infrastructure.Backup;

// A single enrolled API host; counts the full awaited HTTP pipeline (reads AND writes).
// No database commands, application retries, process termination or automatic release.
public sealed class RestoreMaintenanceCoordinator(Func<ManualBackupChannel>? channelFactory,Action? beforeDrainAck=null):IDisposable
{
    private readonly object gate=new();
    private readonly Guid instance=Guid.NewGuid();
    private ManualBackupChannel? channel;
    private FileStream? instanceLease,accessLease;
    private Guid? blockedId,acknowledgedId;
    private bool initialized,faulted,stopping;
    private int active;
    public Guid DatabaseEpoch{get{lock(gate){if(faulted)throw new InvalidOperationException("Maintenance fault.");return channel?.ReadDatabaseEpoch()??Guid.Empty;}}}
    // Pure status: never refreshes, acknowledges, releases admission or opens SQL.
    public MaintenanceReadiness Readiness()
    {
        lock(gate)
        {
            if(!initialized||faulted||stopping||channel is null)throw new InvalidOperationException("Maintenance readiness unavailable.");
            var state=channel.ReadMaintenance();
            var drained=state is {State:"Requested" or "Ready"}&&acknowledgedId==state.Id&&active==0&&accessLease is null;
            return new(state?.Id,state?.State??"Unenrolled",instance,Environment.ProcessId,active,drained,drained&&state?.State=="Ready",false);
        }
    }
    public int Active{get{lock(gate)return active;}}
    public bool Faulted{get{lock(gate)return faulted;}}
    public void Start()
    {
        lock(gate)
        {
            if(initialized)return;initialized=true;
            if(channelFactory is null)return;
            try{channel=channelFactory();instanceLease=channel.AcquireMaintenanceApiInstance();Refresh();}
            catch(Exception e)when(Expected(e)){FailClosed();}
        }
    }
    private static bool Expected(Exception e)=>e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or System.Security.Principal.IdentityNotMappedException or PlatformNotSupportedException;
    private void FailClosed()
    {
        faulted=true;
        if(active==0){accessLease?.Dispose();accessLease=null;}
    }
    // Caller owns gate: admission, drain and acknowledgment share one linearization point.
    private bool Refresh()
    {
        if(channel is null)throw new InvalidOperationException("Channel not initialized.");
        var state=channel.ReadMaintenance();
        if(state is not null)channel.RememberMaintenanceEnrollment();
        if(state is null)
        {
            if(blockedId is not null)throw new InvalidDataException("Active maintenance state disappeared.");
        }
        else if(state.State!="Released")
        {
            if(blockedId is {} previous&&previous!=state.Id)throw new InvalidDataException("Unreleased maintenance ID changed.");
            blockedId=state.Id;
            if(active==0)
            {
                accessLease?.Dispose();accessLease=null;
                if(acknowledgedId!=state.Id){beforeDrainAck?.Invoke();channel.AcknowledgeMaintenance(state.Id,instance,0);acknowledgedId=state.Id;}
            }
            return false;
        }
        else if(blockedId is {} previous)
        {
            if(state.Id!=previous)throw new InvalidDataException("Release is not bound to the blocked request.");
            blockedId=null;acknowledgedId=null;
        }
        if(stopping)return false;
        if(accessLease is null)
        {
            try{accessLease=channel.AcquireMaintenanceApiAccess();}
            catch(IOException e)when(ManualBackupChannel.IsMaintenanceSharingViolation(e)){return false;}
        }
        return true;
    }
    public bool TryEnter(out IDisposable? operation)
    {
        lock(gate)
        {
            operation=null;
            if(!initialized||faulted||stopping)return false;
            if(channelFactory is null){active++;operation=new Operation(this);return true;}
            try{if(!Refresh())return false;active++;operation=new Operation(this);return true;}
            catch(Exception e)when(Expected(e)){FailClosed();return false;}
        }
    }
    public void Poll()
    {
        lock(gate)
        {
            if(!initialized||faulted||stopping||channelFactory is null)return;
            try{Refresh();}catch(Exception e)when(Expected(e)){FailClosed();}
        }
    }
    private void Leave()
    {
        lock(gate)
        {
            active--;
            if(active!=0)return;
            if(channelFactory is not null&&!faulted)
                try{Refresh();}catch(Exception e)when(Expected(e)){FailClosed();}
            if(stopping||faulted){accessLease?.Dispose();accessLease=null;}
            if(stopping){instanceLease?.Dispose();instanceLease=null;}
        }
    }
    public void Dispose()
    {
        lock(gate)
        {
            stopping=true;
            // Shutdown must never advertise drain or release exclusion while a request runs.
            if(active==0){accessLease?.Dispose();accessLease=null;instanceLease?.Dispose();instanceLease=null;}
        }
    }
    private sealed class Operation(RestoreMaintenanceCoordinator owner):IDisposable
    {
        private RestoreMaintenanceCoordinator? current=owner;
        public void Dispose()=>Interlocked.Exchange(ref current,null)?.Leave();
    }
}

public sealed record MaintenanceReadiness(Guid? Id,string State,Guid InstanceId,int ProcessId,int Active,bool Drained,bool MaintenanceReady,bool ReadyForBusiness);
