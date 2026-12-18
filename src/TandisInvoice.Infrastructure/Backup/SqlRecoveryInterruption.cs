using System.Data.Common;
using System.Security.Principal;
using System.Text.Json;
namespace TandisInvoice.Infrastructure.Backup;
public sealed partial class SqlSandboxBackup
{
    public void RollbackInterruptedRecovery(ManualBackupChannel channel,string root,string service,Guid maintenanceId,FileStream exclusion,bool separatelyApproved)
    {
        Require(separatelyApproved,"Separate interrupted-recovery rollback approval required.");channel.AssertRecoveryExclusion(maintenanceId,exclusion);
        RollbackInterruptedCore(root,service,maintenanceId,true);
    }
    internal void RollbackInterruptedRehearsal(string root,string service,Guid operation)=>RollbackInterruptedCore(root,service,operation,false);
    private void RollbackInterruptedCore(string root,string service,Guid operation,bool live)
    {
        Require(operation!=Guid.Empty,"Recovery operation required.");new SqlBackupPlan("Import",root,service).Validate();
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var actor=WindowsIdentity.GetCurrent();Require(actor.IsAuthenticated&&!actor.Name.Equals(InstallationRunner.Name,StringComparison.OrdinalIgnoreCase),"Independent operator required.");
        var sqlSid=((SecurityIdentifier)new NTAccount(service).Translate(typeof(SecurityIdentifier))).Value;
        var folder=Path.Combine(Path.GetFullPath(root),operation.ToString("N"));
        for(var d=new DirectoryInfo(folder);d is not null;d=d.Parent)
        {Require((d.Attributes&FileAttributes.ReparsePoint)==0,"Redirected recovery path.");CheckProtectedAcl(d.FullName,actor.User!.Value,sqlSid,true,d.FullName!=folder&&d.FullName!=Path.GetFullPath(root));}
        var complete=Path.Combine(folder,"SwitchJournal.json");var path=File.Exists(complete)?complete:Path.Combine(folder,"SwitchIntent.json");
        Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,"Redirected journal.");CheckProtectedAcl(path,actor.User!.Value,sqlSid,false);
        using var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);Require(input.Length is >0 and <65536,"Invalid journal length.");
        var journal=JsonSerializer.Deserialize<RecoverySwitchJournal>(input,DraftStorageJson.Options)??throw new InvalidDataException("Journal missing.");
        Require(journal.MaintenanceId==operation.ToString("D")&&journal.SourceId>0&&journal.CandidateId>0&&journal.SourceId!=journal.CandidateId
            &&journal.Rollback=="TandisWeb_RestoreCheck_"+operation.ToString("N")&&IsIsolatedName(journal.Candidate)
            &&(live?journal.Source==Source:IsIsolatedName(journal.Source))&&journal.OriginalAccess==(live?"MULTI_USER":"RESTRICTED_USER"),"Recovery journal scope mismatch.");
        using var master=OpenRecoveryMaster();
        Require(string.Equals((string)Scalar(master,"SELECT CONCAT(CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),':',CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),':',CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),':',ORIGINAL_LOGIN());"),Environment.MachineName+":TANDIS_TEST:Shared memory:"+actor.Name,StringComparison.OrdinalIgnoreCase),"Local SQL operator identity mismatch.");
        if(File.Exists(complete))
        {
            Require(System.Text.RegularExpressions.Regex.IsMatch(journal.OriginalDigest,"^[A-F0-9]{64}$"),"Original checkpoint missing.");
            RollbackRecoveryMapping(master,journal);
            Run(master,"ALTER DATABASE "+QuoteRecovery(journal.Source)+" SET READ_ONLY WITH NO_WAIT;");
            using(var source=Open(journal.Source))Require(Digest(source)==journal.OriginalDigest,"Rollback digest differs; retain maintenance.");
        }
        else Require(DatabaseId(master,journal.Source)==journal.SourceId&&DatabaseId(master,journal.Candidate)==journal.CandidateId&&DatabaseId(master,journal.Rollback)==0&&!File.Exists(Path.Combine(folder,"ReadyToSwitch.json")),"Ambiguous interrupted preparation; retain maintenance.");
        Run(master,"ALTER DATABASE "+QuoteRecovery(journal.Source)+" SET READ_WRITE WITH NO_WAIT; ALTER DATABASE "+QuoteRecovery(journal.Source)+" SET "+journal.OriginalAccess+" WITH NO_WAIT;");
        var receipt=Path.Combine(folder,"InterruptedRolledBack.json");if(!File.Exists(receipt))WriteNew(receipt,new{operation,verified=true,at=DateTimeOffset.UtcNow});
    }
    internal static string RecoveryDigest(DbConnection connection)=>Digest(connection);
    internal static RecoveryCandidateEvidence InspectRehearsalCandidate(DbConnection connection,string sha256)
    {
        var name=(string)Scalar(connection,"SELECT DB_NAME();");Require(IsIsolatedName(name),"Isolated candidate required.");CheckRecoveryCandidate(connection);
        Require((string)Scalar(connection,"SELECT CONCAT(is_read_only,':',user_access_desc) FROM sys.databases WHERE database_id=DB_ID();")=="1:RESTRICTED_USER","Non-issuing candidate required.");
        return new(name,sha256,Digest(connection),RecoverySchema(connection),true,true);
    }
}
