using System.Data.Common;
using System.Globalization;
using System.Security.Principal;

namespace TandisInvoice.Infrastructure.Backup;

public sealed record SqlDatabaseBackupResult(Guid OperationId,string BackupFile,string BackupSha256,DateTimeOffset VerifiedAt)
{
    public string Coverage=>"DATABASE-ONLY";
    public string Scope=>"local:TANDIS_TEST/TandisWeb_Sandbox";
    public bool RestoreVerified=>false;
    public bool CheckDbPassed=>false;
    public bool ReceiptCreated=>false;
}

public sealed partial class SqlSandboxBackup
{
    // Reuses the existing destination validator, SQL commands and operator approval.
    // No restore database, digest/receipt authorization or privileged web entry point.
    public SqlDatabaseBackupResult ExecuteBackupOnly(string root,string sqlServiceIdentity,bool separatelyApproved,Action<string,string>? approveStage,Action<string>? progress=null)
    {
        Require(separatelyApproved&&approveStage is not null,"Separate Backup approval is required.");
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows authentication/ACL verification required.");
        // Import here selects only the existing common path validator; no Import operation runs.
        var destination=new SqlBackupPlan("Import",root,sqlServiceIdentity);destination.Validate();
        using var identity=WindowsIdentity.GetCurrent();var actor=identity.Name;
        var app=InstallationRunner.Name;
        Require(identity.IsAuthenticated&&!actor.Equals(app,StringComparison.OrdinalIgnoreCase),"Authenticated operator required; web identity rejected.");
        var actorSid=identity.User!.Value;
        var serviceSid=((SecurityIdentifier)new NTAccount(sqlServiceIdentity).Translate(typeof(SecurityIdentifier))).Value;
        Require(serviceSid!=((SecurityIdentifier)new NTAccount(app).Translate(typeof(SecurityIdentifier))).Value,"SQL service identity cannot be the application account.");
        var proofRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        void CheckPaths()
        {
            destination.Validate();
            for(var d=new DirectoryInfo(proofRoot);d is not null;d=d.Parent)
                CheckProtectedAcl(d.FullName,actorSid,serviceSid,true,!d.FullName.Equals(proofRoot,StringComparison.OrdinalIgnoreCase));
        }
        CheckPaths();
        using var source=Open(Source);
        Require(Convert.ToInt32(Scalar(source,"SELECT CASE WHEN IS_SRVROLEMEMBER('sysadmin',@app)=0 AND IS_SRVROLEMEMBER('dbcreator',@app)=0 AND EXISTS(SELECT 1 FROM sys.database_principals p WHERE p.sid=SUSER_SID(@app) AND IS_ROLEMEMBER('db_owner',p.name)=0) AND EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND owner_sid<>SUSER_SID(@app)) THEN 1 ELSE 0 END;",null,("@app",app)))==1,"Web account must remain non-owner and without administrative SQL roles.");
        Guid expectedFamily;
        using(var q=Command(source,"SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),ORIGINAL_LOGIN(),d.state_desc,d.is_trustworthy_on,d.is_db_chaining_on,r.family_guid FROM sys.databases d JOIN sys.database_recovery_status r ON d.database_id=r.database_id WHERE d.database_id=DB_ID();"))
        using(var r=q.ExecuteReader())
        {
            Require(r.Read()&&r.GetString(0)==Source&&r.GetString(1)=="TANDIS_TEST"&&r.GetString(2).Equals(Environment.MachineName,StringComparison.OrdinalIgnoreCase)&&r.GetString(3)=="Shared memory"&&r.GetString(4).Equals(actor,StringComparison.OrdinalIgnoreCase)&&r.GetString(5)=="ONLINE"&&!r.GetBoolean(6)&&!r.GetBoolean(7),"Exact sandbox, trusted Windows operator or safe source options not verified.");
            expectedFamily=r.GetGuid(8);
        }
        Require(Convert.ToInt32(Scalar(source,"SELECT HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','BACKUP DATABASE');"))==1,"Operator BACKUP DATABASE permission is required.");
        Require(Convert.ToInt32(Scalar(source,"SELECT CONVERT(int,SERVERPROPERTY('ProductMajorVersion'));"))>=16,"SQL Server 2022+ required.");
        Require(((string)Scalar(source,"SELECT service_account FROM sys.dm_server_services WHERE servicename=N'SQL Server (TANDIS_TEST)';")).Equals(sqlServiceIdentity,StringComparison.OrdinalIgnoreCase),"SQL service identity mismatch or metadata access unavailable.");
        var required=Convert.ToDecimal(Scalar(source,"SELECT SUM(CONVERT(bigint,size))*8192 FROM sys.database_files;"))*3;
        Require(new DriveInfo(Path.GetPathRoot(proofRoot)!).AvailableFreeSpace>=required,"Insufficient space for the existing conservative backup capacity budget.");
        var operation=Guid.NewGuid();var started=DateTimeOffset.UtcNow;
        var folder=Path.Combine(proofRoot,operation.ToString("N"));
        Require(!Directory.Exists(folder),"Operation directory exists; no overwrite.");
        Directory.CreateDirectory(folder);CheckProtectedAcl(folder,actorSid,serviceSid,true);
        var backup=Path.Combine(proofRoot,"TandisWeb_Sandbox_"+started.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"_UTC_"+operation.ToString("N")+".bak");
        var stage="Approval";
        try
        {
            WriteNew(Path.Combine(folder,"BackupOnlyStarted.json"),new{operation,coverage="DATABASE-ONLY",sourceDatabase=Source,instance="TANDIS_TEST",actor,backup,family=expectedFamily,started});
            Require(!File.Exists(backup)&&!Directory.Exists(backup),"Backup destination exists; no overwrite.");
            approveStage!("Backup",folder);
            CheckPaths();CheckProtectedAcl(folder,actorSid,serviceSid,true);
            Require(!File.Exists(backup)&&!Directory.Exists(backup),"Backup destination appeared; no overwrite.");
            Require((string)Scalar(source,"SELECT CASE WHEN DB_NAME()=N'TandisWeb_Sandbox' AND SERVERPROPERTY('InstanceName')=N'TANDIS_TEST' AND DATABASEPROPERTYEX(DB_NAME(),'Status')='ONLINE' THEN 'SAFE' ELSE 'UNSAFE' END;")=="SAFE","Immediate backup target guard failed.");
            Require((Guid)Scalar(source,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();")==expectedFamily,"Immediate source database family guard failed.");
            CreateAndVerifyBackupOnly(source,backup,expectedFamily,s=>{stage=s;progress?.Invoke(s);});
            stage="Evidence";CheckProtectedAcl(backup,actorSid,serviceSid,false);
            using var lease=File.Open(backup,FileMode.Open,FileAccess.Read,FileShare.Read);
            var result=new SqlDatabaseBackupResult(operation,backup,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(lease)),DateTimeOffset.UtcNow);
            // Local operator evidence only; not the protected receipt/manifest format.
            WriteNew(Path.Combine(folder,"BackupOnlyCompleted.json"),result);
            return result;
        }
        catch(Exception error)
        {
            try{WriteNew(Path.Combine(folder,"BackupOnlyFailed.json"),new{stage,type=error.GetType().FullName,hresult=$"0x{error.HResult:X8}",automaticRetry=false});}
            catch { /* Preserve the original failure, including disk/permission failures. */ }
            throw;
        }
    }
    internal static Guid CreateAndVerifyBackupOnly(DbConnection source,string backup,Guid expectedFamily,Action<string>? stage=null)
    {
        stage?.Invoke("Backup");CreateChecksumBackup(source,backup);
        return VerifyChecksumBackup(source,backup,expectedFamily,stage);
    }
}
