namespace TandisInvoice.Infrastructure.Backup;

public sealed record RestoreMaintenanceState(int Version,Guid Id,string State,DateTimeOffset At);
public sealed record RestoreMaintenanceAck(int Version,Guid RequestId,Guid InstanceId,int ProcessId,int Active,bool Drained);

public sealed partial class ManualBackupChannel
{
    private string MaintenanceStatePath=>Path.Combine(results,"maintenance.state.json");
    private string MaintenanceEnrollmentPath=>Path.Combine(inbox,"maintenance.enrolled.json");
    private string MaintenanceAckPath=>Path.Combine(inbox,"maintenance.api.json");
    private static bool MaintenanceFileExists(string path)
    {
        try{if((File.GetAttributes(path)&FileAttributes.Directory)!=0)throw new InvalidDataException("Maintenance file is a directory.");return true;}
        catch(FileNotFoundException){return false;}
    }
    private T ReadMaintenanceFile<T>(string path,bool request)
    {
        guard(path,false,request);
        using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        return Decode<T>(file);
    }
    public RestoreMaintenanceState? ReadMaintenance()
    {
        Ensure();var enrolled=MaintenanceFileExists(MaintenanceEnrollmentPath);var state=MaintenanceFileExists(MaintenanceStatePath);
        if(enrolled&&ReadMaintenanceFile<int>(MaintenanceEnrollmentPath,true)!=1)throw new InvalidDataException("Invalid maintenance enrollment.");
        if(!state){if(enrolled)throw new InvalidDataException("Enrolled maintenance state is missing.");return null;}
        var value=ReadMaintenanceFile<RestoreMaintenanceState>(MaintenanceStatePath,false);
        if(value.Version!=1||value.Id==Guid.Empty||value.At==default||value.State is not ("Released" or "Requested" or "Ready"))throw new InvalidDataException("Invalid maintenance state.");
        return value;
    }
    private void MaintenanceOperator()
    {if(!operatorSide)throw new UnauthorizedAccessException("Maintenance changes require the existing operator identity.");Ensure();}
    // All operator transitions require the existing exclusive operator lease at the caller.
    public void InitializeMaintenance()
    {
        MaintenanceOperator();
        if(MaintenanceFileExists(MaintenanceEnrollmentPath)||MaintenanceFileExists(MaintenanceStatePath))throw new InvalidOperationException("Maintenance already initialized; no overwrite.");
        Atomic(MaintenanceStatePath,new RestoreMaintenanceState(1,Guid.NewGuid(),"Released",DateTimeOffset.UtcNow),false);
    }
    internal void RememberMaintenanceEnrollment()
    {
        if(operatorSide)throw new UnauthorizedAccessException("API context required.");
        if(!MaintenanceFileExists(MaintenanceEnrollmentPath))Atomic(MaintenanceEnrollmentPath,1,false,true);
        else if(ReadMaintenanceFile<int>(MaintenanceEnrollmentPath,true)!=1)throw new InvalidDataException("Invalid maintenance enrollment.");
    }
    public RestoreMaintenanceState RequestMaintenance()
    {
        MaintenanceOperator();
        // A request can quiesce an existing worker before acquiring its global
        // lease. Serialize this state transition; SQL still needs global/exclusion leases.
        var transition=Path.Combine(results,"maintenance.transition.lock");
        using var control=new FileStream(transition,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);guard(transition,false,false);
        var previous=ReadMaintenance();
        if(previous?.State!="Released")throw new InvalidOperationException("Initialized, explicitly released maintenance required.");
        var next=new RestoreMaintenanceState(1,Guid.NewGuid(),"Requested",DateTimeOffset.UtcNow);
        Atomic(MaintenanceStatePath,next,true);return next;
    }
    private FileStream MaintenanceLease(string name,FileAccess access,FileShare share)
    {
        Ensure();var path=Path.Combine(inbox,name);
        if(MaintenanceFileExists(path))guard(path,false,true);
        var lease=new FileStream(path,FileMode.OpenOrCreate,access,share);
        try{guard(path,false,true);return lease;}catch{lease.Dispose();throw;}
    }
    public FileStream AcquireMaintenanceApiInstance()
    {
        if(operatorSide)throw new UnauthorizedAccessException("API context required.");
        // One enrolled API per channel. Multiple concurrent HTTP users are supported.
        return MaintenanceLease("maintenance.instance.lock",FileAccess.ReadWrite,FileShare.Read);
    }
    public FileStream AcquireMaintenanceApiAccess()
    {
        if(operatorSide)throw new UnauthorizedAccessException("API context required.");
        return MaintenanceLease("maintenance.access.lock",FileAccess.Read,FileShare.Read);
    }
    public void AcknowledgeMaintenance(Guid request,Guid instance,int active)
    {
        if(operatorSide||request==Guid.Empty||instance==Guid.Empty||active<0)throw new InvalidOperationException("Valid API acknowledgment required.");
        var state=ReadMaintenance();
        if(state?.Id!=request||state.State is not ("Requested" or "Ready"))throw new InvalidOperationException("Maintenance request changed.");
        Atomic(MaintenanceAckPath,new RestoreMaintenanceAck(1,request,instance,Environment.ProcessId,active,active==0),true,true);
    }
    private bool MaintenanceAcknowledged(Guid id)
    {
        if(!MaintenanceFileExists(MaintenanceAckPath))return false;
        var ack=ReadMaintenanceFile<RestoreMaintenanceAck>(MaintenanceAckPath,true);
        if(ack.Version!=1||ack.RequestId==Guid.Empty||ack.InstanceId==Guid.Empty||ack.ProcessId<=0||ack.Active<0||ack.Drained!=(ack.Active==0))throw new InvalidDataException("Invalid maintenance acknowledgment.");
        return ack.RequestId==id&&ack.Drained&&ack.Active==0;
    }
    public FileStream? TryAcquireMaintenanceReady(Guid id)
    {
        MaintenanceOperator();var state=ReadMaintenance();
        if(state?.Id!=id||state.State is not ("Requested" or "Ready"))throw new InvalidOperationException("Exact maintenance request required.");
        if(!MaintenanceAcknowledged(id))return null;
        FileStream lease;
        try{lease=MaintenanceLease("maintenance.access.lock",FileAccess.ReadWrite,FileShare.None);}
        catch(IOException e)when(IsMaintenanceSharingViolation(e)){return null;}
        try
        {
            state=ReadMaintenance();
            if(state?.Id!=id||state.State is not ("Requested" or "Ready")||!MaintenanceAcknowledged(id))throw new InvalidOperationException("Drain evidence changed.");
            if(state.State=="Requested")Atomic(MaintenanceStatePath,state with{State="Ready",At=DateTimeOffset.UtcNow},true);
            return lease; // Caller MUST retain this exclusion lease for the entire protected window.
        }
        catch{lease.Dispose();throw;}
    }
    internal void AssertRecoveryExclusion(Guid id,FileStream lease)
    {
        MaintenanceOperator();var state=ReadMaintenance();
        if(state?.Id!=id||state.State!="Ready"||!lease.CanRead||!lease.CanWrite||!string.Equals(Path.GetFullPath(lease.Name),Path.Combine(inbox,"maintenance.access.lock"),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Exact ready maintenance exclusion required.");
        try{using var probe=File.Open(lease.Name,FileMode.Open,FileAccess.Read,FileShare.Read);}
        catch(IOException e)when(IsMaintenanceSharingViolation(e)){return;}
        throw new InvalidOperationException("Maintenance exclusion is not exclusive.");
    }
    public void ReleaseMaintenance(Guid id)
    {
        MaintenanceOperator();var state=ReadMaintenance();
        if(state?.Id!=id||state.State is not ("Requested" or "Ready"))throw new InvalidOperationException("Exact pending maintenance ID required; no automatic release.");
        using var lease=MaintenanceLease("maintenance.access.lock",FileAccess.ReadWrite,FileShare.None);
        Atomic(MaintenanceStatePath,state with{State="Released",At=DateTimeOffset.UtcNow},true);
    }
    internal static bool IsMaintenanceSharingViolation(IOException e)=>e.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021);
}
