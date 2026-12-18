using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TandisInvoice.Infrastructure.Backup;

public sealed record ManualBackupStatus(Guid Id,string State,string Stage,string? Sha256=null,long? Length=null,DateTimeOffset? VerifiedAt=null)
{
    public string Coverage=>"DATABASE-ONLY";
    public string? DownloadName=>State=="Ready"&&VerifiedAt is {} at?"Tandis-Database-"+at.UtcDateTime.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"-UTC.bak":null;
}
public sealed record ManualBackupDownload(Stream Stream,string FileName);
public interface IManualBackupChannel
{
    void Request(Guid id,string actor);
    ManualBackupStatus Read(Guid id,string actor);
    ManualBackupDownload Download(Guid id,string actor);
}

// Small local mailbox, not a SQL executor. Only the separately started operator
// can publish results. No browser-supplied command, source or destination path.
public sealed partial class ManualBackupChannel:IManualBackupChannel
{
    private sealed record RequestData(Guid Id,string Actor,DateTimeOffset CreatedAt,string Operation);
    private sealed record ResultData(string Actor,ManualBackupStatus Status);
    private static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=8};
    private readonly string root,inbox,results;
    private readonly Action<string,bool,bool> guard;
    private readonly bool operatorSide;
    internal ManualBackupChannel(string root,Action<string,bool,bool> guard,bool operatorSide=false)
    {this.root=Path.GetFullPath(root);inbox=Path.Combine(this.root,"Requests");results=Path.Combine(this.root,"Results");this.guard=guard;this.operatorSide=operatorSide;}

    public static ManualBackupChannel Open(string root,string operatorIdentity,bool operatorSide=false)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows channel security required.");
        if(!Path.IsPathFullyQualified(root)||root.StartsWith(@"\\",StringComparison.Ordinal)||Path.TrimEndingDirectorySeparator(root)==Path.TrimEndingDirectorySeparator(Path.GetPathRoot(root)!))throw new InvalidOperationException("Protected local channel directory required.");
        SqlBackupPlan.ValidateDrive(new DriveInfo(Path.GetPathRoot(root)!).DriveType);
        if(string.IsNullOrWhiteSpace(operatorIdentity))throw new InvalidOperationException("Operator identity is not configured.");
        var opSid=((SecurityIdentifier)new NTAccount(operatorIdentity).Translate(typeof(SecurityIdentifier))).Value;
        var appSid=InstallationRunner.Sid;
        if(opSid==appSid)throw new InvalidOperationException("Operator must be separate from the API identity.");
        using var identity=WindowsIdentity.GetCurrent();
        if(!identity.IsAuthenticated||identity.User?.Value!=(operatorSide?opSid:appSid))throw new UnauthorizedAccessException("Unexpected channel process identity.");
        if(!operatorSide&&(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)||new WindowsPrincipal(identity).IsInRole(new SecurityIdentifier(opSid))))throw new UnauthorizedAccessException("API must not inherit operator/administrator write access.");
        var allowed=new HashSet<string>(StringComparer.Ordinal){opSid,appSid,"S-1-5-18","S-1-5-32-544"};
        var channel=new ManualBackupChannel(root,(path,directory,request)=>
        {
            if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows ACLs required.");
            NoRedirect(path);
            if(directory&&path.Equals(Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase))
                for(var d=new DirectoryInfo(path).Parent;d is not null;d=d.Parent)SqlSandboxBackup.CheckProtectedAcl(d.FullName,opSid,opSid,true,true);
            SqlSandboxBackup.CheckProtectedAcl(path,opSid,request?appSid:opSid,directory);
            FileSystemSecurity acl=directory?new DirectoryInfo(path).GetAccessControl():new FileInfo(path).GetAccessControl();
            if(directory&&!acl.AreAccessRulesProtected)throw new InvalidOperationException("Channel directories require explicit protected ACLs.");
            foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                if(rule.AccessControlType==AccessControlType.Allow&&(rule.PropagationFlags&PropagationFlags.InheritOnly)==0&&!allowed.Contains(((SecurityIdentifier)rule.IdentityReference).Value))throw new UnauthorizedAccessException("Channel access granted to an unexpected principal.");
        },operatorSide);
        channel.Ensure();return channel;
    }
    private static void NoRedirect(string path)
    {
        for(var p=Path.GetFullPath(path);!string.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Redirected channel path rejected.");
    }
    private void Ensure()
    {
        foreach(var directory in new[]{root,inbox,results})
        {if(!Directory.Exists(directory))throw new DirectoryNotFoundException("Channel is not provisioned.");guard(directory,true,directory==inbox);}
    }
    private static void Id(Guid id){if(id==Guid.Empty)throw new InvalidDataException("Empty request ID.");}
    private string RequestPath(Guid id){Id(id);return Path.Combine(inbox,id.ToString("N")+".json");}
    private string ResultPath(Guid id){Id(id);return Path.Combine(results,id.ToString("N")+".json");}
    private string BackupPath(Guid id){Id(id);return Path.Combine(results,id.ToString("N")+".bak");}
    private FileStream OpenRequest(Guid id)
    {var path=RequestPath(id);guard(path,false,true);return File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);}
    private static T Decode<T>(Stream stream)
    {
        if(stream.Length<=0||stream.Length>8192)throw new InvalidDataException("Invalid channel message size.");
        return JsonSerializer.Deserialize<T>(stream,Json)??throw new InvalidDataException("Missing channel message.");
    }
    private static void Check(RequestData request,Guid id,string? actor=null)
    {
        if(request.Id!=id||request.Operation!="DatabaseBackupOnly"||string.IsNullOrWhiteSpace(request.Actor)||request.Actor.Length>256||request.CreatedAt==default)throw new InvalidDataException("Invalid backup request.");
        if(actor is not null&&!request.Actor.Equals(actor,StringComparison.OrdinalIgnoreCase))throw new UnauthorizedAccessException("Backup belongs to another authenticated session.");
    }
    private void Atomic(string path,object value,bool overwrite,bool request=false)
    {
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(file,value,Json);file.Flush(true);}
        guard(temp,false,request);File.Move(temp,path,overwrite);
    }
    private ResultData? Result(Guid id)
    {
        var path=ResultPath(id);if(!File.Exists(path))return null;
        guard(path,false,false);using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        var result=Decode<ResultData>(file);var s=result.Status;
        if(string.IsNullOrWhiteSpace(result.Actor)||s is null||s.Id!=id||s.State is not ("Processing" or "Ready" or "Failed" or "Interrupted" or "Expired")||s.Stage is not ("Validating" or "Backup" or "Header" or "VerifyOnly" or "Publishing" or "Complete" or "Failed" or "Interrupted" or "Expired"))throw new InvalidDataException("Invalid operator result.");
        if(s.State=="Ready"&&(s.Stage!="Complete"||s.Length is null or <=0||s.VerifiedAt is null||!Regex.IsMatch(s.Sha256??"","^[A-F0-9]{64}$")))throw new InvalidDataException("Incomplete backup result.");
        return result;
    }
    public void Request(Guid id,string actor)
    {
        Ensure();Id(id);var request=new RequestData(id,actor,DateTimeOffset.UtcNow,"DatabaseBackupOnly");Check(request,id);
        using var gate=new FileStream(Path.Combine(inbox,"enqueue.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if(File.Exists(RequestPath(id))){using var existing=OpenRequest(id);Check(Decode<RequestData>(existing),id,actor);return;}
        if(RequireWorkerReadiness&&!WorkerReady())throw new InvalidOperationException("Backup worker is unavailable.");
        var queued=Directory.EnumerateFiles(inbox,"*.json").Count(path=>Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out var key)&&(Result(key)?.Status.State is null or "Processing"));
        if(RequireWorkerReadiness&&Directory.EnumerateFiles(inbox,"*.json").Any(path=>
        {
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out var key)||Result(key)?.Status.State is not (null or "Processing"))return false;
            using var file=OpenRequest(key);var existing=Decode<RequestData>(file);Check(existing,key);
            return existing.Actor.Equals(actor,StringComparison.OrdinalIgnoreCase);
        }))throw new InvalidOperationException("An active backup request already exists for this actor.");
        if(queued>=4)throw new InvalidOperationException("Backup queue is full.");
        Atomic(RequestPath(id),request,false,true);
    }
    public ManualBackupStatus Read(Guid id,string actor)
    {
        Ensure();using var file=OpenRequest(id);Check(Decode<RequestData>(file),id,actor);
        var result=Result(id);if(result is null)return new(id,"Queued","Queued");
        if(!result.Actor.Equals(actor,StringComparison.OrdinalIgnoreCase))throw new UnauthorizedAccessException("Backup result owner mismatch.");
        return result.Status;
    }
    public ManualBackupDownload Download(Guid id,string actor)
    {
        var status=Read(id,actor);if(status.State!="Ready")throw new InvalidOperationException("Backup is not verified and ready.");
        var path=BackupPath(id);guard(path,false,false);
        var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if(file.Length!=status.Length||Convert.ToHexString(SHA256.HashData(file))!=status.Sha256)throw new InvalidDataException("Download integrity check failed.");
            file.Position=0;return new(file,status.DownloadName!);
        }
        catch{file.Dispose();throw;}
    }
    public IDisposable AcquireOperatorLease()
    {
        if(!operatorSide)throw new UnauthorizedAccessException("Operator context required.");Ensure();
        return new FileStream(Path.Combine(results,"operator.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    // Caller holds the operator lease for its manually started request-listener session.
    // A durable started marker prevents executing uncertain/interrupted work twice.
    public bool ProcessNext(string proofRoot,Func<Action<string,string>,Action<string>,SqlDatabaseBackupResult> backup,CancellationToken stop)
    {
        if(!operatorSide)throw new UnauthorizedAccessException("Operator context required.");Ensure();
        foreach(var path in Directory.EnumerateFiles(inbox,"*.json").Order(StringComparer.Ordinal))
        {
            if(stop.IsCancellationRequested)return false;
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out var id))continue;
            var old=Result(id);if(old?.Status.State is "Ready" or "Failed" or "Expired" or "Interrupted")continue;
            using var lease=OpenRequest(id);var request=Decode<RequestData>(lease);Check(request,id);
            var marker=Path.Combine(results,id.ToString("N")+".started");
            void Publish(string state,string stage)=>Atomic(ResultPath(id),new ResultData(request.Actor,new(id,state,stage)),true);
            if(File.Exists(marker)){Publish("Interrupted","Interrupted");return true;}
            using(var claim=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){claim.WriteByte(1);claim.Flush(true);}
            if(request.CreatedAt>DateTimeOffset.UtcNow.AddMinutes(1)||request.CreatedAt<DateTimeOffset.UtcNow.AddMinutes(-15)){Publish("Expired","Expired");return true;}
            try
            {
                Publish("Processing","Validating");
                var result=backup((stage,_)=>
                {
                    stop.ThrowIfCancellationRequested();
                    if(stage!="Backup"||request.CreatedAt<DateTimeOffset.UtcNow.AddMinutes(-15))throw new InvalidOperationException("Only a fresh application Backup request is approved.");
                    // The protected request is held read-only without write/delete sharing.
                    Ensure();Publish("Processing","Backup");
                },stage=>Publish("Processing",stage is "Header" or "VerifyOnly"?stage:"Backup"));
                Publish("Processing","Publishing");
                var source=Path.GetFullPath(result.BackupFile);
                if(!string.Equals(Path.GetDirectoryName(source),Path.TrimEndingDirectorySeparator(Path.GetFullPath(proofRoot)),StringComparison.OrdinalIgnoreCase)||!Regex.IsMatch(Path.GetFileName(source),"^TandisWeb_Sandbox_[0-9]{8}-[0-9]{6}_UTC_"+result.OperationId.ToString("N")+"\\.bak$")||result.RestoreVerified||result.ReceiptCreated)throw new InvalidDataException("Unexpected operator backup result.");
                NoRedirect(source);using var input=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(Convert.ToHexString(SHA256.HashData(input))!=result.BackupSha256)throw new InvalidDataException("Operator backup hash mismatch.");input.Position=0;
                var target=BackupPath(id);var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
                if(new DriveInfo(Path.GetPathRoot(results)!).AvailableFreeSpace<input.Length)throw new IOException("Insufficient result storage.");
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){input.CopyTo(output);output.Flush(true);}
                guard(temp,false,false);
                using(var output=File.Open(temp,FileMode.Open,FileAccess.Read,FileShare.Read))if(output.Length!=input.Length||Convert.ToHexString(SHA256.HashData(output))!=result.BackupSha256)throw new InvalidDataException("Published backup hash mismatch.");
                File.Move(temp,target,false);
                Atomic(ResultPath(id),new ResultData(request.Actor,new(id,"Ready","Complete",result.BackupSha256,input.Length,result.VerifiedAt)),true);
            }
            catch{Publish("Failed","Failed");} // No provider messages, source paths, retries or cleanup.
            return true;
        }
        return false;
    }
}
