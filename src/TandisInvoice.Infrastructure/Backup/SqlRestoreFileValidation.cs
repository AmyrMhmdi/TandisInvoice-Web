using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Principal;

namespace TandisInvoice.Infrastructure.Backup;

public sealed partial class SqlSandboxBackup
{
    // Operator-only file validation. Deliberately contains no RESTORE DATABASE, DBCC or receipt write.
    public RestoreFileSummary ValidateUploadedBackup(Stream upload,long length,string sha256,string root,string sqlServiceIdentity,Action<string> progress,Action<System.Data.Common.DbConnection,string,string,string,Guid>? verifyIsolated=null)
    {
        progress("Guard.Platform");
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows operator required.");
        progress("Guard.Destination");
        var plan=new SqlBackupPlan("Import",root,sqlServiceIdentity);plan.Validate();
        progress("Guard.Identity");
        using var actor=WindowsIdentity.GetCurrent();
        var appSid=InstallationRunner.Sid;
        var serviceSid=((SecurityIdentifier)new NTAccount(sqlServiceIdentity).Translate(typeof(SecurityIdentifier))).Value;
        Require(actor.IsAuthenticated&&actor.User!.Value!=appSid&&serviceSid!=appSid,"Separate authenticated operator and SQL service required.");
        progress("Guard.Acl");
        for(var d=new DirectoryInfo(Path.GetFullPath(root));d is not null;d=d.Parent)CheckProtectedAcl(d.FullName,actor.User!.Value,serviceSid,true,d.FullName!=Path.GetFullPath(root));
        Require(upload.CanSeek&&upload.Position==0&&length>=512,"Declared upload length required.");
        progress("Guard.Capacity");
        ManualBackupChannel.RequireRestoreUploadSpace(RestoreCapacity.Available(root),length);
        progress("Source.Open");using var source=Open(Source);
        Guid family;int version;
        progress("Source.Identity");
        using(var q=Command(source,"SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),ORIGINAL_LOGIN(),d.state_desc,d.is_trustworthy_on,d.is_db_chaining_on,r.family_guid,CONVERT(int,SERVERPROPERTY('ProductMajorVersion')) FROM sys.databases d JOIN sys.database_recovery_status r ON d.database_id=r.database_id WHERE d.database_id=DB_ID();"))
        using(var r=q.ExecuteReader())
        {
            Require(r.Read()&&r.GetString(0)==Source&&r.GetString(1)=="TANDIS_TEST"&&r.GetString(2).Equals(Environment.MachineName,StringComparison.OrdinalIgnoreCase)&&r.GetString(3)=="Shared memory"&&r.GetString(4).Equals(actor.Name,StringComparison.OrdinalIgnoreCase)&&r.GetString(5)=="ONLINE"&&!r.GetBoolean(6)&&!r.GetBoolean(7),"Exact local sandbox/operator guard failed.");
            family=r.GetGuid(8);version=r.GetInt32(9);Require(version>=16,"Existing local operator requires SQL 2022+.");
        }
        progress("Source.ServiceIdentity");
        Require(((string)Scalar(source,"SELECT service_account FROM sys.dm_server_services WHERE servicename=N'SQL Server (TANDIS_TEST)';")).Equals(sqlServiceIdentity,StringComparison.OrdinalIgnoreCase),"SQL service identity mismatch.");
        var operation=Guid.NewGuid();var folder=Path.Combine(Path.GetFullPath(root),operation.ToString("N"));
        progress("ProtectedCopy.Directory");Require(!Directory.Exists(folder)&&!File.Exists(folder),"No overwrite permitted.");
        Directory.CreateDirectory(folder);CheckProtectedAcl(folder,actor.User!.Value,serviceSid,true);
        var backup=Path.Combine(folder,"Uploaded.bak");
        progress("ProtectedCopy.Write");
        using(var output=new FileStream(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            var buffer=new byte[65536];long total=0;int n;
            while((n=upload.Read(buffer))>0){total=checked(total+n);Require(total<=length,"Upload exceeded bound.");output.Write(buffer,0,n);}
            Require(total==length,"Upload length changed.");output.Flush(true);
        }
        progress("ProtectedCopy.Acl");CheckProtectedAcl(backup,actor.User!.Value,serviceSid,false);
        progress("ProtectedCopy.Open");using var held=File.Open(backup,FileMode.Open,FileAccess.Read,FileShare.Read);
        progress("ProtectedCopy.Hash");
        Require(held.Length==length&&Convert.ToHexString(SHA256.HashData(held))==sha256,"Protected copy hash mismatch.");
        var target=plan.RestoreName(operation);
        var summary=InspectUploadedBackup(source,backup,length,sha256,family,version,target,folder,progress);
        verifyIsolated?.Invoke(source,folder,backup,target,family);
        progress("Plan.Evidence");
        WriteNew(Path.Combine(folder,"RestoreFileValidated.json"),new{operation,backup,target,summary,isolatedRestoreVerified=false,checkDbPassed=false,receiptCreated=false});
        return summary;
    }

    internal static RestoreFileSummary InspectUploadedBackup(DbConnection source,string backup,long length,string hash,Guid family,int engine,string target,string folder,Action<string> progress)
    {
        static void Valid(bool condition,string code){if(!condition)throw new RestoreFileValidationException(code);}
        progress("Header.Execute");string sqlVersion;string date;
        using(var q=Command(source,"RESTORE HEADERONLY FROM DISK=@file;",null,("@file",backup)))
        using(var r=q.ExecuteReader())
        {
            progress("Header.ReadValues");
            Valid(r.Read(),"InvalidMedia");
            Valid(Convert.ToInt32(r["BackupType"],CultureInfo.InvariantCulture)==1&&Convert.ToInt32(r["Position"],CultureInfo.InvariantCulture)==1,"FullBackupRequired");
            Valid((string)r["DatabaseName"]==Source&&(Guid)r["FamilyGUID"]==family,"WrongDatabase");
            Valid(((string)r["MachineName"]).Equals(Environment.MachineName,StringComparison.OrdinalIgnoreCase)&&((string)r["ServerName"]).Equals(Environment.MachineName+@"\TANDIS_TEST",StringComparison.OrdinalIgnoreCase),"WrongServer");
            Valid(Convert.ToBoolean(r["HasBackupChecksums"],CultureInfo.InvariantCulture)&&!Convert.ToBoolean(r["IsDamaged"],CultureInfo.InvariantCulture),"ChecksumRequired");
            progress("Header.Version");var major=Convert.ToInt32(r["SoftwareVersionMajor"],CultureInfo.InvariantCulture);Valid(major<=engine,"NewerSqlVersion");
            progress("Header.Date");
            sqlVersion=major.ToString(CultureInfo.InvariantCulture);date=Convert.ToDateTime(r["BackupFinishDate"],CultureInfo.InvariantCulture).ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
            Valid(!r.Read(),"SingleBackupRequired");
        }
        progress("VerifyOnly.Execute");Run(source,"RESTORE VERIFYONLY FROM DISK=@file WITH FILE=1,CHECKSUM,STOP_ON_ERROR;",null,("@file",backup));
        progress("FileList.Execute");var files=new List<object>();var rows=new List<(string Type,string Logical,long Size)>();long required=0;var logicals=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var data=0;var logs=0;
        using(var q=Command(source,"RESTORE FILELISTONLY FROM DISK=@file WITH FILE=1;",null,("@file",backup)))
        using(var r=q.ExecuteReader())
        {
            while(r.Read())
            {
                progress("FileList.ReadRow");
                var type=(string)r["Type"];var logical=(string)r["LogicalName"];var size=Convert.ToInt64(r["Size"],CultureInfo.InvariantCulture);
                Valid(type is "D" or "L"&&logicals.Add(logical)&&logical.Length is >0 and <=128&&size>0,"UnsupportedFiles");
                rows.Add((type,logical,size));
            }
        }
        // MARS remains disabled: close FILELISTONLY before using this connection again.
        foreach(var (type,logical,size) in rows)
        {
            var number=type=="D"?++data:++logs;var path=Path.Combine(folder,target+"_"+type+number+(type=="L"?".ldf":number==1?".mdf":".ndf"));
            progress("Plan.FileTarget");Valid(!File.Exists(path)&&!Directory.Exists(path),"TargetExists");
            Valid(Convert.ToInt32(Scalar(source,"SELECT COUNT(*) FROM sys.master_files WHERE physical_name=@path;",null,("@path",path)),CultureInfo.InvariantCulture)==0,"TargetExists");
            required=checked(required+size);files.Add(new{logical,path,type,size});
        }
        Valid(data>0&&logs>0,"UnsupportedFiles");
        progress("Plan.DatabaseTarget");
        Valid(Convert.ToInt32(Scalar(source,"SELECT COUNT(*) FROM sys.databases WHERE name=@name;",null,("@name",target)),CultureInfo.InvariantCulture)==0,"TargetExists");
        progress("Plan.Capacity");RestoreCapacity.RequireSpace([(folder,checked(required+length))]);
        // Private plan only. Future restore must recheck nonexistence and obtain separate authorization.
        progress("Plan.Write");WriteNew(Path.Combine(folder,"IsolatedRestorePlan.json"),new{target,files,requiresSeparateApproval=true,sourceDatabase=Source,noReplace=true});
        return new(Source,sqlVersion,date,length,hash,true,true,true);
    }
}
