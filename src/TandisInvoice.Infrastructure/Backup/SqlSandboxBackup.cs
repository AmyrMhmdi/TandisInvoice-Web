using System.Data;
using System.Data.Common;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure.Backup;

public sealed record SqlBackupPlan(string Purpose,string Root,string SqlServiceIdentity,long? InvoiceId=null)
{
    public static void ValidateDrive(DriveType type){if(type!=DriveType.Fixed)throw new InvalidOperationException("مقصد backup/restore باید دیسک محلی ثابت باشد؛ درایو شبکه‌ای map‌شده مجاز نیست.");}
    public void Validate()
    {
        if(Purpose is not ("Import" or "Sync" or "Correction")||(Purpose=="Correction"?InvoiceId is null or <=0:InvoiceId is not null))throw new InvalidOperationException("هدف یا شناسهٔ فاکتور معتبر نیست.");
        if(!Path.IsPathFullyQualified(Root)||Root.StartsWith(@"\\",StringComparison.Ordinal)||!Directory.Exists(Root)||Path.GetPathRoot(Root)==Path.TrimEndingDirectorySeparator(Root))throw new InvalidOperationException("پوشهٔ محلیِ از قبل آماده‌شده لازم است؛ ریشهٔ درایو یا شبکه مجاز نیست.");
        ValidateDrive(new DriveInfo(Path.GetPathRoot(Root)!).DriveType);
        if(string.IsNullOrWhiteSpace(SqlServiceIdentity))throw new InvalidOperationException("هویت واقعی سرویس SQL باید توسط مسئول سیستم تعیین شود.");
        for(var d=new DirectoryInfo(Path.GetFullPath(Root));d is not null;d=d.Parent)if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("مسیر پشتیبان نباید junction یا symbolic link داشته باشد.");
    }
    public string RestoreName(Guid id)=>(Purpose=="Correction"?"TandisWeb_RestoreVerify_":"TandisWeb_RestoreCheck_")+id.ToString("N");
}
public sealed record SqlBackupEvidence(string SourceHash,string RestoredHash,string FinalHash,bool HeaderPassed,bool VerifyOnlyPassed,bool CheckDbPassed,bool IsolatedReadOnly)
{
    public void RequireComplete()
    {
        if(!Regex.IsMatch(SourceHash??"", "^[0-9A-F]{64}$")||SourceHash!=RestoredHash||SourceHash!=FinalHash||!HeaderPassed||!VerifyOnlyPassed||!CheckDbPassed||!IsolatedReadOnly)
            throw new InvalidOperationException("تأیید backup/restore کامل نیست یا داده تغییر کرده است؛ رسید مجاز صادر نمی‌شود.");
    }
}
public sealed record SqlBackupOperationResult(Guid ReceiptId,string Purpose,string Directory,string ProofRoot,string RestoreDatabase,string ManifestSha256,string BackupSha256,DateTimeOffset VerifiedAt);
public sealed record SqlBackupResume(Guid OriginalOperation,string BackupSha256,string StartedSha256,string VerificationSha256);

// Operator-only; NOT registered in ASP.NET DI. No elevation/credential/grant/cleanup mechanism.
// Calling Execute requires separately approved backup, new isolated DB and receipt INSERT scope.
public sealed partial class SqlSandboxBackup(Func<DbConnection> factory)
{
    private const string Source="TandisWeb_Sandbox";
    private static void Require(bool ok,string error){if(!ok)throw new InvalidOperationException(error);}
    private DbConnection Open(string database)
    {
        Require(database==Source||Regex.IsMatch(database,"^TandisWeb_Restore(?:Verify|Check)_[0-9a-f]{32}$"),"Unsafe database target.");
        var c=factory();var b=new DbConnectionStringBuilder{ConnectionString=SandboxDraftSqlStore.ConnectionString};b["Initial Catalog"]=database;b["Pooling"]=false;c.ConnectionString=b.ConnectionString;
        try{c.Open();return c;}catch{c.Dispose();throw;}
    }
    private static DbCommand Command(DbConnection c,string sql,DbTransaction? tx=null,params (string Name,object Value)[] args)
    {
        var q=c.CreateCommand();q.CommandText=sql;q.CommandTimeout=600;q.Transaction=tx;
        foreach(var a in args){var p=q.CreateParameter();p.ParameterName=a.Name;p.Value=a.Value;if(a.Value is string){p.DbType=DbType.String;p.Size=-1;}q.Parameters.Add(p);}return q;
    }
    private static void Run(DbConnection c,string sql,DbTransaction? tx=null,params (string Name,object Value)[] args){using var q=Command(c,sql,tx,args);q.ExecuteNonQuery();}
    private static void CreateChecksumBackup(DbConnection source,string backup)
        =>Run(source,"BACKUP DATABASE [TandisWeb_Sandbox] TO DISK=@file WITH COPY_ONLY,CHECKSUM,STOP_ON_ERROR,NOINIT;",null,("@file",backup));
    private static Guid VerifyChecksumBackup(DbConnection source,string backup,Guid expectedFamily,Action<string>? stage=null)
    {
        stage?.Invoke("Header");
        var family=(Guid)Scalar(source,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();");
        Require(family==expectedFamily,"Source database family changed.");
        using(var q=Command(source,"RESTORE HEADERONLY FROM DISK=@file;",null,("@file",backup)))using(var r=q.ExecuteReader())
        {
            Require(r.Read()&&Equals(r["DatabaseName"],Source)&&((string)r["MachineName"]).Equals(Environment.MachineName,StringComparison.OrdinalIgnoreCase)&&((string)r["ServerName"]).Equals(Environment.MachineName+@"\TANDIS_TEST",StringComparison.OrdinalIgnoreCase)&&Convert.ToInt32(r["BackupType"])==1&&Convert.ToInt32(r["Position"])==1&&Convert.ToBoolean(r["IsCopyOnly"])&&Convert.ToBoolean(r["HasBackupChecksums"])&&!Convert.ToBoolean(r["IsDamaged"])&&(Guid)r["FamilyGUID"]==family&&!r.Read(),"Backup header/identity/checksum evidence failed.");
        }
        stage?.Invoke("VerifyOnly");
        Run(source,"RESTORE VERIFYONLY FROM DISK=@file WITH FILE=1,CHECKSUM,STOP_ON_ERROR;",null,("@file",backup));
        return family;
    }
    private static object Scalar(DbConnection c,string sql,DbTransaction? tx=null,params (string Name,object Value)[] args){using var q=Command(c,sql,tx,args);return q.ExecuteScalar()??throw new InvalidOperationException("SQL evidence missing.");}
    private static string Digest(DbConnection c,DbTransaction? tx=null)
    {
        var recovery=Convert.ToInt32(Scalar(c,"SELECT CASE WHEN OBJECT_ID(N'dbo.RecoveryState',N'U') IS NULL THEN 0 ELSE 1 END;",tx))==1;
        using var input=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream(recovery?"TandisInvoice.Infrastructure.Backup.SqlRecoveryDigestV2.sql":"TandisInvoice.Infrastructure.Backup.SqlSandboxDigest.sql")??throw new InvalidOperationException("Digest contract missing.");
        using var text=new StreamReader(input);return (string)Scalar(c,text.ReadToEnd(),tx);
    }
    private static void Gate(DbConnection c,DbTransaction tx)=>Run(c,"DECLARE @id bigint; EXEC dbo.OpenSandboxDraftTransaction @Allocate=0,@Id=@id OUTPUT;",tx);
    private static string Invoice(DbConnection c,long id,DbTransaction tx)
        =>(string)Scalar(c,"EXEC dbo.ReadSandboxInvoice @Id=@id;",tx,("@id",id));
    private static string Hash(string file){using var input=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);return Convert.ToHexString(SHA256.HashData(input));}
    private static void WriteNew(string path,object value){using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);JsonSerializer.Serialize(file,value,DraftStorageJson.Options);file.Flush(true);}
    public static void CheckProtectedAcl(string path,string actorSid,string serviceSid,bool directory,bool ancestor=false)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows ACLs required.");
        var allowed=new HashSet<string>(StringComparer.Ordinal){actorSid,serviceSid,"S-1-5-18","S-1-5-32-544"};
        FileSystemSecurity acl=directory?new DirectoryInfo(path).GetAccessControl():new FileInfo(path).GetAccessControl();
        Require(acl.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner&&(allowed.Contains(owner.Value)||TrustedInstallerAncestor(path,owner.Value,directory,ancestor)),"مالک مسیر رسید باید اپراتور یا حساب سیستمی مجاز باشد.");
        var unsafeRights=FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership;
        // Modify includes read/execute bits; only actual modification rights are unsafe.
        if(!ancestor)unsafeRights|=FileSystemRights.WriteData|FileSystemRights.AppendData|FileSystemRights.WriteExtendedAttributes|FileSystemRights.WriteAttributes;
        foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
            if((rule.PropagationFlags&PropagationFlags.InheritOnly)==0&&rule.AccessControlType==AccessControlType.Allow&&(rule.FileSystemRights&unsafeRights)!=0)
                Require(allowed.Contains(((SecurityIdentifier)rule.IdentityReference).Value),"ACL پوشه یا رسید به حساب غیرمجاز امکان تغییر می‌دهد؛ هیچ ACL خودکار تغییر نکرد.");
    }
    public static bool TrustedInstallerAncestor(string path,string ownerSid,bool directory,bool ancestor)
    {
        // Owner-only exception for the two reviewed system ancestors; never added to ACL writers.
        if(!directory||!ancestor||ownerSid!="S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")return false;
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return (full.Equals(@"C:\",StringComparison.OrdinalIgnoreCase)||full.Equals(@"C:\ProgramData",StringComparison.OrdinalIgnoreCase))
            &&Directory.Exists(full)&&(File.GetAttributes(full)&FileAttributes.ReparsePoint)==0;
    }
    public SqlBackupOperationResult Execute(SqlBackupPlan plan,bool separatelyApproved,Action<string,string>? approveStage=null,SqlBackupResume? resume=null)
    {
        Require(separatelyApproved,"عملیات واقعی اجرا نشد؛ مجوز جداگانه لازم است.");
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows authentication/ACL verification required.");plan.Validate();
        using var identity=WindowsIdentity.GetCurrent();var actor=identity.Name;
        Require(identity.IsAuthenticated&&!actor.Equals(InstallationRunner.Name,StringComparison.OrdinalIgnoreCase),"حساب وب نمی‌تواند backup/restore یا رسید را ایجاد کند.");
        var actorSid=identity.User!.Value;var serviceSid=((SecurityIdentifier)new NTAccount(plan.SqlServiceIdentity).Translate(typeof(SecurityIdentifier))).Value;
        Require(serviceSid!=InstallationRunner.Sid,"SQL service identity cannot be the application account.");
        var proofRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.Root));
        for(var d=new DirectoryInfo(proofRoot);d is not null;d=d.Parent)CheckProtectedAcl(d.FullName,actorSid,serviceSid,true,!d.FullName.Equals(proofRoot,StringComparison.OrdinalIgnoreCase));
        string? retainedState=null;Guid? retainedFamily=null;
        if(resume is not null)
        {
            Require(approveStage is not null&&plan.Purpose=="Import"&&plan.InvoiceId is null,"Restore-only continuation requires independent stage approvals and retained Import scope.");
            var old=Path.Combine(proofRoot,resume.OriginalOperation.ToString("N"));
            Require((File.GetAttributes(old)&FileAttributes.ReparsePoint)==0,"Retained evidence directory redirected.");
            var started=Path.Combine(old,"Started.json");var verified=Path.Combine(old,"BackupVerified.json");
            CheckProtectedAcl(started,actorSid,serviceSid,false);CheckProtectedAcl(verified,actorSid,serviceSid,false);
            Require(Hash(started)==resume.StartedSha256&&Hash(verified)==resume.VerificationSha256,"Retained evidence hash mismatch.");
            using var a=JsonDocument.Parse(File.ReadAllText(started));using var b=JsonDocument.Parse(File.ReadAllText(verified));
            Require(a.RootElement.GetProperty("operation").GetGuid()==resume.OriginalOperation&&a.RootElement.GetProperty("Purpose").GetString()==plan.Purpose&&a.RootElement.GetProperty("sourceDatabase").GetString()==Source&&a.RootElement.GetProperty("instance").GetString()=="TANDIS_TEST","Retained source identity/scope mismatch.");
            retainedState=a.RootElement.GetProperty("beforeHash").GetString();retainedFamily=a.RootElement.GetProperty("family").GetGuid();
            Require(b.RootElement.GetProperty("database").GetString()==Source&&b.RootElement.GetProperty("instance").GetString()=="TANDIS_TEST"&&b.RootElement.GetProperty("family").GetGuid()==retainedFamily&&b.RootElement.GetProperty("sha256").GetString()==resume.BackupSha256&&b.RootElement.GetProperty("headerPassed").GetBoolean()&&b.RootElement.GetProperty("verifyOnlyPassed").GetBoolean(),"Retained backup verification evidence incomplete.");
        }
        using var source=Open(Source);
        Require(Convert.ToInt32(Scalar(source,"SELECT CASE WHEN IS_SRVROLEMEMBER('sysadmin',@app)=0 AND IS_SRVROLEMEMBER('dbcreator',@app)=0 AND EXISTS(SELECT 1 FROM sys.database_principals p WHERE p.sid=SUSER_SID(@app) AND IS_ROLEMEMBER('db_owner',p.name)=0) AND EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND owner_sid<>SUSER_SID(@app)) THEN 1 ELSE 0 END;",null,("@app",InstallationRunner.Name)))==1,"حساب وب نباید مالک دیتابیس یا عضو نقش‌های restore/مدیریت باشد.");
        using(var q=Command(source,"SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),ORIGINAL_LOGIN(),d.state_desc,d.is_trustworthy_on,d.is_db_chaining_on,r.family_guid FROM sys.databases d JOIN sys.database_recovery_status r ON d.database_id=r.database_id WHERE d.database_id=DB_ID();"))
        using(var r=q.ExecuteReader())
        {
            Require(r.Read()&&r.GetString(0)==Source&&r.GetString(1)=="TANDIS_TEST"&&r.GetString(2).Equals(Environment.MachineName,StringComparison.OrdinalIgnoreCase)&&r.GetString(4)=="Shared memory"&&r.GetString(5).Equals(actor,StringComparison.OrdinalIgnoreCase)&&r.GetString(6)=="ONLINE"&&!r.GetBoolean(7)&&!r.GetBoolean(8),"Exact sandbox, trusted Windows operator or safe source options not verified.");
        }
        Require(Convert.ToInt32(Scalar(source,"SELECT HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','BACKUP DATABASE');"))==1,"اپراتور مجوز BACKUP DATABASE ندارد.");
        Require(Convert.ToInt32(Scalar(source,"SELECT CONVERT(int,SERVERPROPERTY('ProductMajorVersion'));"))>=16,"SQL Server 2022+ required.");
        Require(((string)Scalar(source,"SELECT service_account FROM sys.dm_server_services WHERE servicename=N'SQL Server (TANDIS_TEST)';")).Equals(plan.SqlServiceIdentity,StringComparison.OrdinalIgnoreCase),"هویت اعلام‌شدهٔ سرویس با سرویس واقعی SQL یکسان نیست؛ دسترسی خواندن metadata سرویس نیز لازم است.");
        var capacityFiles=RecoveryFiles(source);
        var allocation=RecoveryAllocation(capacityFiles);var required=checked(allocation*3);
        // The workspace helper already budgets restore files and their data snapshots.
        // Add only the remaining copies reserve, retaining the original three-allocation budget.
        var copies=checked(required-allocation-RecoveryAllocation(capacityFiles.Where(f=>f.Data)));
        RequireRecoveryWorkspace(source,capacityFiles.Select(f=>(Path.Combine(proofRoot,Path.GetFileName(f.Path)),f.Bytes)).ToArray(),[(proofRoot,copies)]);
        Require(Convert.ToInt32(Scalar(source,"SELECT CASE WHEN IS_SRVROLEMEMBER('sysadmin')=1 OR IS_SRVROLEMEMBER('dbcreator')=1 OR HAS_PERMS_BY_NAME(NULL,NULL,'CREATE ANY DATABASE')=1 THEN 1 ELSE 0 END;"))==1,"مجوز ساخت/restore دیتابیس جدا موجود نیست؛ هیچ مجوزی تغییر نکرد.");
        var receiptTable=plan.Purpose=="Correction"?"SandboxLifecycleCheckpoints":"SandboxExcelCheckpoints";
        Require(Convert.ToInt32(Scalar(source,"SELECT HAS_PERMS_BY_NAME(@name,'OBJECT','INSERT');",null,("@name","dbo."+receiptTable)))==1,"مجوز مستقل درج رسید محافظت‌شده وجود ندارد.");
        string before;InvoicePersistenceDocument? invoice=null;
        using(var tx=source.BeginTransaction(IsolationLevel.Serializable)){Gate(source,tx);before=Digest(source,tx);if(plan.InvoiceId is {} id)invoice=DraftStorageJson.Decode(Invoice(source,id,tx));tx.Commit();}
        if(resume is not null)Require(before==retainedState,"Source state differs from retained backup checkpoint; continuation blocked without changing source.");
        var operation=Guid.NewGuid();var restore=plan.RestoreName(operation);var folder=Path.Combine(Path.GetFullPath(plan.Root),operation.ToString("N"));
        Require(!Directory.Exists(folder),"Operation directory exists; no overwrite.");Directory.CreateDirectory(folder);CheckProtectedAcl(folder,actorSid,serviceSid,true);
        var backupName=(resume?.OriginalOperation??operation).ToString("N")+".bak";var manifestName=operation.ToString("N")+".json";
        var backup=Path.Combine(proofRoot,backupName);var manifest=Path.Combine(proofRoot,manifestName);
        try
        {
            var expectedFamily=(Guid)Scalar(source,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();");
            if(resume is not null){Require(expectedFamily==retainedFamily,"Retained database family mismatch.");CheckProtectedAcl(backup,actorSid,serviceSid,false);Require(Hash(backup)==resume.BackupSha256,"Existing verified backup hash mismatch.");}
            WriteNew(Path.Combine(folder,"Started.json"),new{operation,plan.Purpose,restore,sourceDatabase=Source,instance="TANDIS_TEST",actor,proofRoot,beforeHash=before,family=expectedFamily,resumedFrom=resume?.OriginalOperation,started=DateTimeOffset.UtcNow});
            if(resume is null)
            {
            Require(!File.Exists(backup),"Backup destination exists.");
            approveStage?.Invoke("Backup",folder);
            CheckProtectedAcl(proofRoot,actorSid,serviceSid,true);
            Require((string)Scalar(source,"SELECT CASE WHEN DB_NAME()=N'TandisWeb_Sandbox' AND SERVERPROPERTY('InstanceName')=N'TANDIS_TEST' AND DATABASEPROPERTYEX(DB_NAME(),'Status')='ONLINE' THEN 'SAFE' ELSE 'UNSAFE' END;")=="SAFE","Immediate backup target guard failed.");
            Require((Guid)Scalar(source,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();")==expectedFamily,"Immediate source database family guard failed.");
            CreateChecksumBackup(source,backup);
            }
            var family=VerifyChecksumBackup(source,backup,expectedFamily);
            CheckProtectedAcl(backup,actorSid,serviceSid,false);var stageBackupHash=Hash(backup);
            WriteNew(Path.Combine(folder,"BackupVerified.json"),new{database=Source,instance="TANDIS_TEST",family,backup,sha256=stageBackupHash,headerPassed=true,verifyOnlyPassed=true,at=DateTimeOffset.UtcNow});
            var moves=new List<string>();var args=new List<(string,object)>{("@file",backup)};
            using(var q=Command(source,"RESTORE FILELISTONLY FROM DISK=@file WITH FILE=1;",null,("@file",backup)))using(var r=q.ExecuteReader())
            {
                while(r.Read())
                {
                    var type=(string)r["Type"];Require(type is "D" or "L","FILESTREAM/other file types need a separately reviewed restore plan.");
                    var n=moves.Count;var target=Path.Combine(folder,"restore-"+n+(type=="L"?".ldf":".mdf"));Require(!File.Exists(target),"Restore file exists.");
                    moves.Add("MOVE @logical"+n+" TO @target"+n);args.Add(("@logical"+n,(string)r["LogicalName"]));args.Add(("@target"+n,target));
                }
            }
            Require(moves.Count>=2,"Backup file list incomplete.");
            approveStage?.Invoke("Restore",folder);
            Require(Hash(backup)==stageBackupHash,"Verified backup changed before restore.");
            foreach(var a in args.Where(a=>a.Item1.StartsWith("@target",StringComparison.Ordinal)))Require(!File.Exists((string)a.Item2),"Restore file appeared; stop without overwrite.");
            Require(Convert.ToInt32(Scalar(source,"SELECT COUNT(*) FROM sys.databases WHERE name=@name;",null,("@name",restore)))==0,"Restore target already exists; never overwrite.");
            // Name is generated internally. No REPLACE, drop, repair, user path interpolation or service changes.
            Run(source,"RESTORE DATABASE ["+restore+"] FROM DISK=@file WITH FILE=1,CHECKSUM,STOP_ON_ERROR,RECOVERY,RESTRICTED_USER,"+string.Join(',',moves)+";",null,args.ToArray());
            Run(source,"ALTER DATABASE ["+restore+"] SET DISABLE_BROKER; ALTER DATABASE ["+restore+"] SET READ_ONLY;");
            string restored;
            using(var check=Open(restore))
            {
                Require((Guid)Scalar(check,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();")==family,"Restored database family differs.");
                Require((string)Scalar(check,"SELECT CASE WHEN DB_NAME()=@name AND DATABASEPROPERTYEX(DB_NAME(),'Status')='ONLINE' AND DATABASEPROPERTYEX(DB_NAME(),'Updateability')='READ_ONLY' AND DATABASEPROPERTYEX(DB_NAME(),'UserAccess')='RESTRICTED_USER' THEN 'SAFE' ELSE 'UNSAFE' END;",null,("@name",restore))=="SAFE","Restored database is not isolated/read-only.");
                approveStage?.Invoke("CheckDb",folder);
                using var q=Command(check,"DBCC CHECKDB WITH NO_INFOMSGS,ALL_ERRORMSGS,TABLERESULTS;");using(var r=q.ExecuteReader()){do{Require(!r.Read(),"DBCC CHECKDB reported errors; no receipt.");}while(r.NextResult());}
                Require((Guid)Scalar(check,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();")==family,"Restored database family does not match source backup.");
                Require(Convert.ToInt32(Scalar(check,"SELECT CONVERT(int,is_broker_enabled) FROM sys.databases WHERE database_id=DB_ID();"))==0,"Restored Service Broker must remain disabled.");
                restored=Digest(check);
            }
            new SqlBackupEvidence(before,restored,before,true,true,true,true).RequireComplete();
            WriteNew(Path.Combine(folder,"RestoreVerified.json"),new{restore,family,restoredHash=restored,checkDbPassed=true,isolatedReadOnly=true,at=DateTimeOffset.UtcNow});
            approveStage?.Invoke("Receipt",folder);
            CheckProtectedAcl(backup,actorSid,serviceSid,false);var backupHash=Hash(backup);Require(backupHash==stageBackupHash,"Backup changed before receipt approval.");
            using var backupLease=File.Open(backup,FileMode.Open,FileAccess.Read,FileShare.Read);
            using var txFinal=source.BeginTransaction(IsolationLevel.Serializable);Gate(source,txFinal);var final=Digest(source,txFinal);
            new SqlBackupEvidence(before,restored,final,true,true,true,true).RequireComplete();
            var at=(DateTimeOffset)Scalar(source,"SELECT SYSDATETIMEOFFSET();",txFinal);
            object proof;
            var invoiceHash="";
            if(invoice is not null)
            {
                var fresh=DraftStorageJson.Decode(Invoice(source,invoice.Document.Id,txFinal));invoiceHash=InvoiceLifecycleRules.Hash(InvoiceLifecycleRules.Encode(invoice));
                Require(InvoiceLifecycleRules.Hash(InvoiceLifecycleRules.Encode(fresh))==invoiceHash,"Invoice revision/content changed.");
                proof=new SqlRestoreManifest("local:TANDIS_TEST/TandisWeb_Sandbox",invoice.Document.Id,invoice.Document.Revision,invoiceHash,backupName,backupHash,restore,at,actor,true);
            }
            else proof=new ExcelRestoreManifest("local:TANDIS_TEST/TandisWeb_Sandbox",plan.Purpose,final,backupName,backupHash,restore,at,actor,true);
            WriteNew(manifest,proof);CheckProtectedAcl(manifest,actorSid,serviceSid,false);var manifestHash=Hash(manifest);
            using var manifestLease=File.Open(manifest,FileMode.Open,FileAccess.Read,FileShare.Read);
            var receipt=Guid.NewGuid();
            if(invoice is not null)Run(source,"INSERT dbo.SandboxLifecycleCheckpoints(ReceiptId,InvoiceId,Revision,BeforeHash,Reference,ManifestSha256,BackupSha256,VerifiedAt,RestoredAt,VerifiedBy,RestoreDatabase,CheckDbPassed) VALUES(@key,@id,@rev,@before,@name,@manifest,@backup,@at,@at,@actor,@restore,1);",txFinal,("@key",receipt),("@id",invoice.Document.Id),("@rev",invoice.Document.Revision),("@before",invoiceHash),("@name",manifestName),("@manifest",manifestHash),("@backup",backupHash),("@at",at),("@actor",actor),("@restore",restore));
            else
            {
                Require(Convert.ToInt32(Scalar(source,"SELECT COUNT(*) FROM dbo.SandboxExcelCheckpoints WHERE Purpose=@purpose AND StateHash=@hash;",txFinal,("@purpose",plan.Purpose),("@hash",final)))==0,"A matching receipt already exists; do not duplicate it.");
                Run(source,"INSERT dbo.SandboxExcelCheckpoints(ReceiptId,Purpose,StateHash,ManifestName,ManifestHash,BackupHash,VerifiedAt,VerifiedBy) VALUES(@key,@purpose,@hash,@name,@manifest,@backup,@at,@actor);",txFinal,("@key",receipt),("@purpose",plan.Purpose),("@hash",final),("@name",manifestName),("@manifest",manifestHash),("@backup",backupHash),("@at",at.ToString("O")),("@actor",actor));
            }
            txFinal.Commit();var result=new SqlBackupOperationResult(receipt,plan.Purpose,folder,proofRoot,restore,manifestHash,backupHash,at);
            WriteNew(Path.Combine(folder,"Completed.json"),result);return result;
        }
        catch
        {
            // Retain partial backup/isolated DB/evidence. Never retry, delete, repair or claim success.
            if(!File.Exists(Path.Combine(folder,"Failed.txt")))File.WriteAllText(Path.Combine(folder,"Failed.txt"),"Verification incomplete or outcome uncertain. No automatic retry/cleanup. Inspect SQL receipt and retained evidence before further action.");
            throw;
        }
    }
}
