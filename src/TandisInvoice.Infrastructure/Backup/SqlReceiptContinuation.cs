using System.Data;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure.Backup;

// Pins retained evidence, not an expired approval. Only Import receipts are supported here.
public sealed record SqlReceiptResume(Guid Operation,string StartedSha256,string BackupEvidenceSha256,string RestoreEvidenceSha256,string BackupSha256)
{
    public void Validate()
    {
        if(Operation==Guid.Empty||new[]{StartedSha256,BackupEvidenceSha256,RestoreEvidenceSha256,BackupSha256}.Any(h=>!Regex.IsMatch(h??"","^[0-9A-F]{64}$")))
            throw new InvalidOperationException("Receipt evidence pins are incomplete.");
    }
    public (string State,Guid Family,string Restore,string Backup) ReadEvidence(string started,string backup,string restored,string root)
    {
        Validate();
        using var a=JsonDocument.Parse(started);using var b=JsonDocument.Parse(backup);using var c=JsonDocument.Parse(restored);
        var s=a.RootElement;var v=b.RootElement;var r=c.RootElement;
        var restore=new SqlBackupPlan("Import",root,"").RestoreName(Operation);
        var family=s.GetProperty("family").GetGuid();var state=s.GetProperty("beforeHash").GetString()!;
        var backupId=s.TryGetProperty("resumedFrom",out var old)?old.GetGuid():Operation;
        var file=Path.Combine(root,backupId.ToString("N")+".bak");
        if(s.GetProperty("operation").GetGuid()!=Operation||s.GetProperty("Purpose").GetString()!="Import"||s.GetProperty("sourceDatabase").GetString()!="TandisWeb_Sandbox"||s.GetProperty("instance").GetString()!="TANDIS_TEST"||s.GetProperty("restore").GetString()!=restore||!Path.GetFullPath(s.GetProperty("proofRoot").GetString()!).Equals(root,StringComparison.OrdinalIgnoreCase)
            ||v.GetProperty("database").GetString()!="TandisWeb_Sandbox"||v.GetProperty("instance").GetString()!="TANDIS_TEST"||v.GetProperty("family").GetGuid()!=family||v.GetProperty("sha256").GetString()!=BackupSha256||!Path.GetFullPath(v.GetProperty("backup").GetString()!).Equals(file,StringComparison.OrdinalIgnoreCase)
            ||r.GetProperty("restore").GetString()!=restore||r.GetProperty("family").GetGuid()!=family)
            throw new InvalidOperationException("Retained receipt identity/scope mismatch.");
        new SqlBackupEvidence(state,r.GetProperty("restoredHash").GetString()!,state,v.GetProperty("headerPassed").GetBoolean(),v.GetProperty("verifyOnlyPassed").GetBoolean(),r.GetProperty("checkDbPassed").GetBoolean(),r.GetProperty("isolatedReadOnly").GetBoolean()).RequireComplete();
        return(state,family,restore,file);
    }
}

public sealed partial class SqlSandboxBackup
{
    // No BACKUP, RESTORE or DBCC execution is reachable from this entry point.
    public SqlBackupOperationResult ExecuteReceiptOnly(SqlBackupPlan plan,SqlReceiptResume resume,bool separatelyApproved,Action<string,string>? approveStage)
    {
        Require(separatelyApproved&&approveStage is not null,"Fresh separate receipt approval is required.");resume.Validate();
        Require(plan.Purpose=="Import"&&plan.InvoiceId is null,"Receipt-only supports retained Import evidence only.");
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();plan.Validate();
        using var identity=WindowsIdentity.GetCurrent();var actor=identity.Name;var app=InstallationRunner.Name;
        Require(identity.IsAuthenticated&&!actor.Equals(app,StringComparison.OrdinalIgnoreCase),"Authenticated operator required; web identity rejected.");
        var actorSid=identity.User!.Value;var serviceSid=((SecurityIdentifier)new NTAccount(plan.SqlServiceIdentity).Translate(typeof(SecurityIdentifier))).Value;
        Require(serviceSid!=((SecurityIdentifier)new NTAccount(app).Translate(typeof(SecurityIdentifier))).Value,"SQL service cannot be the application identity.");
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.Root));
        for(var d=new DirectoryInfo(root);d is not null;d=d.Parent)CheckProtectedAcl(d.FullName,actorSid,serviceSid,true,!d.FullName.Equals(root,StringComparison.OrdinalIgnoreCase));
        var retained=Path.Combine(root,resume.Operation.ToString("N"));
        Require((File.GetAttributes(retained)&FileAttributes.ReparsePoint)==0,"Evidence directory redirected.");CheckProtectedAcl(retained,actorSid,serviceSid,true);
        var paths=new[]{Path.Combine(retained,"Started.json"),Path.Combine(retained,"BackupVerified.json"),Path.Combine(retained,"RestoreVerified.json")};
        var pins=new[]{resume.StartedSha256,resume.BackupEvidenceSha256,resume.RestoreEvidenceSha256};
        var leases=new List<FileStream>();
        try
        {
            for(var i=0;i<paths.Length;i++){Require((File.GetAttributes(paths[i])&FileAttributes.ReparsePoint)==0,"Evidence file redirected.");CheckProtectedAcl(paths[i],actorSid,serviceSid,false);leases.Add(File.Open(paths[i],FileMode.Open,FileAccess.Read,FileShare.Read));Require(Hash(paths[i])==pins[i],"Retained evidence hash mismatch.");}
            var e=resume.ReadEvidence(File.ReadAllText(paths[0]),File.ReadAllText(paths[1]),File.ReadAllText(paths[2]),root);
            Require((File.GetAttributes(e.Backup)&FileAttributes.ReparsePoint)==0,"Backup redirected.");CheckProtectedAcl(e.Backup,actorSid,serviceSid,false);
            using var backupLease=File.Open(e.Backup,FileMode.Open,FileAccess.Read,FileShare.Read);Require(Hash(e.Backup)==resume.BackupSha256,"Backup hash mismatch.");
            using var source=Open(Source);
            using(var q=Command(source,"SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),ORIGINAL_LOGIN(),d.state_desc,d.is_trustworthy_on,d.is_db_chaining_on,r.family_guid FROM sys.databases d JOIN sys.database_recovery_status r ON d.database_id=r.database_id WHERE d.database_id=DB_ID();"))
            using(var r=q.ExecuteReader())Require(r.Read()&&r.GetString(0)==Source&&r.GetString(1)=="TANDIS_TEST"&&r.GetString(2).Equals(Environment.MachineName,StringComparison.OrdinalIgnoreCase)&&r.GetString(3)=="Shared memory"&&r.GetString(4).Equals(actor,StringComparison.OrdinalIgnoreCase)&&r.GetString(5)=="ONLINE"&&!r.GetBoolean(6)&&!r.GetBoolean(7)&&r.GetGuid(8)==e.Family,"Exact source identity/options changed.");
            Require(((string)Scalar(source,"SELECT service_account FROM sys.dm_server_services WHERE servicename=N'SQL Server (TANDIS_TEST)';")).Equals(plan.SqlServiceIdentity,StringComparison.OrdinalIgnoreCase),"SQL service identity mismatch.");
            Require(Convert.ToInt32(Scalar(source,"SELECT CASE WHEN IS_SRVROLEMEMBER('sysadmin',@app)=0 AND IS_SRVROLEMEMBER('dbcreator',@app)=0 AND EXISTS(SELECT 1 FROM sys.database_principals p WHERE p.sid=SUSER_SID(@app) AND IS_ROLEMEMBER('db_owner',p.name)=0) AND EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND owner_sid<>SUSER_SID(@app)) THEN 1 ELSE 0 END;",null,("@app",app)))==1,"Application privilege boundary changed.");
            Require(Convert.ToInt32(Scalar(source,"SELECT HAS_PERMS_BY_NAME('dbo.SandboxExcelCheckpoints','OBJECT','INSERT');"))==1,"Operator receipt INSERT permission missing.");
            Require(Convert.ToInt32(Scalar(source,"SELECT CONVERT(int,SERVERPROPERTY('ProductMajorVersion'));"))>=16,"SQL Server 2022+ required.");
            void VerifyState()
            {
                using(var restored=Open(e.Restore))
                {
                    Require((Guid)Scalar(restored,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();")==e.Family,"Restored family mismatch.");
                    Require(Convert.ToInt32(Scalar(restored,"SELECT COUNT(*) FROM sys.databases WHERE database_id=DB_ID() AND state_desc='ONLINE' AND is_read_only=1 AND user_access_desc='RESTRICTED_USER' AND is_broker_enabled=0;"))==1,"Restored isolation changed.");
                    new SqlBackupEvidence(e.State,Digest(restored),e.State,true,true,true,true).RequireComplete();
                }
            }
            VerifyState();
            using(var tx=source.BeginTransaction(IsolationLevel.Serializable)){Gate(source,tx);new SqlBackupEvidence(e.State,e.State,Digest(source,tx),true,true,true,true).RequireComplete();Require(Convert.ToInt32(Scalar(source,"SELECT COUNT(*) FROM dbo.SandboxExcelCheckpoints WHERE Purpose='Import' AND StateHash=@hash;",tx,("@hash",e.State)))==0,"Matching receipt exists; no duplicate allowed.");tx.Commit();}
            var session=Guid.NewGuid();var folder=Path.Combine(root,session.ToString("N"));Directory.CreateDirectory(folder);CheckProtectedAcl(folder,actorSid,serviceSid,true);
            WriteNew(Path.Combine(folder,"ReceiptSource.json"),new{resume,actor,restore=e.Restore,sourceState=e.State});
            approveStage!("Receipt",folder); // fresh PID/token/15-minute approval; never old markers
            VerifyState();Require(Hash(e.Backup)==resume.BackupSha256,"Backup changed before receipt.");
            using var finalTx=source.BeginTransaction(IsolationLevel.Serializable);Gate(source,finalTx);
            new SqlBackupEvidence(e.State,e.State,Digest(source,finalTx),true,true,true,true).RequireComplete();
            Require(Convert.ToInt32(Scalar(source,"SELECT COUNT(*) FROM dbo.SandboxExcelCheckpoints WHERE Purpose='Import' AND StateHash=@hash;",finalTx,("@hash",e.State)))==0,"Matching receipt exists; no duplicate allowed.");
            var at=(DateTimeOffset)Scalar(source,"SELECT SYSDATETIMEOFFSET();",finalTx);var manifestName=session.ToString("N")+".json";var manifest=Path.Combine(root,manifestName);
            WriteNew(manifest,new ExcelRestoreManifest("local:TANDIS_TEST/TandisWeb_Sandbox","Import",e.State,Path.GetFileName(e.Backup),resume.BackupSha256,e.Restore,at,actor,true));
            CheckProtectedAcl(manifest,actorSid,serviceSid,false);using var manifestLease=File.Open(manifest,FileMode.Open,FileAccess.Read,FileShare.Read);var manifestHash=Hash(manifest);var receipt=Guid.NewGuid();
            Run(source,"INSERT dbo.SandboxExcelCheckpoints(ReceiptId,Purpose,StateHash,ManifestName,ManifestHash,BackupHash,VerifiedAt,VerifiedBy) VALUES(@id,'Import',@state,@name,@manifest,@backup,@at,@actor);",finalTx,("@id",receipt),("@state",e.State),("@name",manifestName),("@manifest",manifestHash),("@backup",resume.BackupSha256),("@at",at.ToString("O")),("@actor",actor));
            finalTx.Commit();var result=new SqlBackupOperationResult(receipt,"Import",folder,root,e.Restore,manifestHash,resume.BackupSha256,at);WriteNew(Path.Combine(folder,"Completed.json"),result);return result;
        }
        finally{foreach(var lease in leases)lease.Dispose();}
    }
}
