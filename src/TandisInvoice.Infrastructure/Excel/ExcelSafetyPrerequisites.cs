using System.Data;
using System.Data.Common;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure.Excel;

public sealed record ExcelRestoreManifest(string Scope,string Purpose,string StateHash,string BackupFileName,string BackupSha256,string RestoreDatabase,DateTimeOffset RestoredAt,string VerifiedBy,bool CheckDbPassed);
public static class ExcelRestoreProofRules
{
    public static void Validate(ExcelRestoreManifest m,ExcelBackupReceipt r,string stateHash,string appIdentity,DateTimeOffset now)
    {
        if(m.Scope!="local:TANDIS_TEST/TandisWeb_Sandbox"||m.Purpose!=r.Purpose||m.StateHash!=stateHash||r.StateHash!=stateHash||m.BackupSha256!=r.BackupHash||!m.CheckDbPassed||string.IsNullOrWhiteSpace(m.RestoreDatabase)||!m.RestoreDatabase.StartsWith("TandisWeb_RestoreCheck_",StringComparison.OrdinalIgnoreCase)||m.VerifiedBy!=r.VerifiedBy||string.Equals(m.VerifiedBy,appIdentity,StringComparison.OrdinalIgnoreCase)||!DateTimeOffset.TryParse(r.VerifiedAt,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var verified)||m.RestoredAt!=verified||m.RestoredAt>now.AddMinutes(5))throw new InvalidOperationException("Real isolated restore attestation mismatch.");
    }
}
public sealed class ProtectedExcelBackup(string root,bool enabled=false):IExcelBackupPrerequisite
{
    public ExcelBackupReceipt Verify(ExcelPersistentState state,string purpose)
    {
        if(!enabled||string.IsNullOrWhiteSpace(root)||state.StateHash is null)throw new InvalidOperationException("Real SQL backup/isolated restore/DBCC and protected matching-state receipt are not available.");
        if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Windows ACL verification is required for SQL backup proof.");
        var receipts=state.Receipts.Where(r=>r.Purpose==purpose&&r.StateHash==state.StateHash).ToArray();
        if(receipts.Length!=1)throw new InvalidOperationException("Exactly one protected matching-state backup receipt required.");var r=receipts[0];
        var directory=Path.GetFullPath(root);if(directory.StartsWith(@"\\",StringComparison.Ordinal))throw new InvalidOperationException("Backup proof root must be local.");
        using var identity=WindowsIdentity.GetCurrent();var principal=new WindowsPrincipal(identity);
        string FilePath(string name)
        {
            if(name!=Path.GetFileName(name)||name.Contains(':')||name.Contains('/')||name.Contains('\\')||name is "" or "." or "..")throw new InvalidOperationException("Protected proof filename required.");
            for(var d=new DirectoryInfo(directory);d is not null;d=d.Parent){if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Proof cannot traverse reparse points.");ReadOnly(d.GetAccessControl(),true);}
            var path=Path.Combine(directory,name);if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Proof cannot be a reparse point.");
            void ReadOnly(FileSystemSecurity acl,bool ancestor=false)
            {
                if(acl.GetOwner(typeof(SecurityIdentifier)) is {} owner&&owner.Equals(identity.User))throw new InvalidOperationException("Application cannot own backup proof.");
                var write=FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership;
                // Modify also contains read/execute bits; test only modification capabilities.
                if(!ancestor)write|=FileSystemRights.WriteData|FileSystemRights.AppendData|FileSystemRights.WriteExtendedAttributes|FileSystemRights.WriteAttributes;
                foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                    if((rule.PropagationFlags&PropagationFlags.InheritOnly)==0&&rule.AccessControlType==AccessControlType.Allow&&(rule.FileSystemRights&write)!=0&&(rule.IdentityReference.Equals(identity.User)||principal.IsInRole((SecurityIdentifier)rule.IdentityReference)))throw new InvalidOperationException("Application can modify backup proof; fail closed.");
            }
            ReadOnly(new DirectoryInfo(directory).GetAccessControl());ReadOnly(new FileInfo(path).GetAccessControl());return path;
        }
        using var manifest=File.Open(FilePath(r.ManifestName),FileMode.Open,FileAccess.Read,FileShare.Read);
        if(manifest.Length>16384||Convert.ToHexString(SHA256.HashData(manifest))!=r.ManifestHash)throw new InvalidOperationException("Backup manifest hash/size mismatch.");manifest.Position=0;
        var m=JsonSerializer.Deserialize<ExcelRestoreManifest>(manifest,DraftStorageJson.Options)??throw new InvalidOperationException("Missing restore proof.");
        ExcelRestoreProofRules.Validate(m,r,state.StateHash,identity.Name,DateTimeOffset.UtcNow);
        using var backup=File.Open(FilePath(m.BackupFileName),FileMode.Open,FileAccess.Read,FileShare.Read);
        if(Convert.ToHexString(SHA256.HashData(backup))!=r.BackupHash)throw new InvalidOperationException("Backup bytes no longer match proof.");return r;
    }
}
public interface IExcelIssueLease:IDisposable { string? WorkbookHash {get;} }
public interface IExcelIssueGuard { bool Enabled {get;} IExcelIssueLease Acquire(DbConnection connection,DbTransaction transaction); }
public sealed class SandboxExcelIssueGuard(IExcelTestArtifacts files,bool enabled=false):IExcelIssueGuard
{
    public bool Enabled=>enabled;
    public IExcelIssueLease Acquire(DbConnection c,DbTransaction tx)
    {
        if(!enabled)return new Lease(null,null,null);
        using var q=c.CreateCommand();q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandText="dbo.ReadSandboxExcelContext";q.CommandTimeout=30;
        var state=JsonSerializer.Deserialize<ExcelPersistentState>((string)q.ExecuteScalar()!,DraftStorageJson.Options)??throw new InvalidOperationException("Excel context missing.");
        if(state.Settings.WorkbookPath is null)return new Lease(null,null,null);
        if((state.Jobs??[]).Any(j=>j.Status!="Completed"&&j.OutputHash is not null))throw new DataValidationException("ابتدا Excel ناتمام را بازیابی کنید؛ شماره مصرف نشد.");
        IDisposable? gate=null;
        try{gate=files.Lock();return new Lease(gate,files.VerifyConnection(state.Settings),state.Settings.WorkbookHash);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){gate?.Dispose();throw new DataValidationException("بررسی انحصاری Excel انجام نشد؛ شماره مصرف نشد.");}
        catch{gate?.Dispose();throw;}
    }
    private sealed class Lease(IDisposable? gate,IDisposable? workbook,string? hash):IExcelIssueLease
    {public string? WorkbookHash=>hash;public void Dispose(){workbook?.Dispose();gate?.Dispose();}}
}
public sealed class ApprovedInvoiceTemplate(string path,bool enabled=false)
{
    public bool Available=>enabled&&!string.IsNullOrWhiteSpace(path);
    public ExcelDownload Export(InvoiceDocument invoice)
    {
        if(!Available)throw new InvalidOperationException("Approved company template is not provisioned; no substitute or hash bypass is permitted.");
        var full=Path.GetFullPath(path);var allowed=@"D:\TandisInvoice-Web\TestOutput\";
        if(!full.StartsWith(allowed,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Approved template copy must be explicitly provisioned under this worktree's TestOutput.");
        for(var d=new FileInfo(full).Directory;d is not null;d=d.Parent)if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Template path is redirected.");
        if((File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Template cannot be a reparse point.");
        WebExcelWorkflows.Financial([invoice]);var directory=Directory.CreateTempSubdirectory("TandisInvoiceExcel-").FullName;
        try{var target=Path.Combine(directory,"invoice.xlsx");new InvoiceExcelExport(full).Save(target,invoice);return new(File.ReadAllBytes(target),"invoice.xlsx");}
        finally{Directory.Delete(directory,true);}
    }
}
