using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;

namespace TandisInvoice.Infrastructure;

// Session locks never return to the pool. Correction commits on the SAME SQL
// session so SQL can independently require the exclusive output lock.
public sealed class SandboxInvoiceOutputGate(Func<DbConnection> factory,bool enabled=false)
{
    private readonly AsyncLocal<DbConnection?> current=new();
    public bool Enabled=>enabled;
    public DbConnection? Current=>current.Value;
    public IDisposable Acquire(long id,bool exclusive)
        =>AcquireMany([id],exclusive);
    public IDisposable AcquireMany(IEnumerable<long> ids,bool exclusive=false)
    {
        if(!enabled)throw new InvalidOperationException("SQL output coordination is disabled.");
        if(current.Value is not null)throw new InvalidOperationException("Nested output lease is not allowed.");
        var selected=ids.Distinct().Order().ToArray();
        if(selected.Length is <1 or >200||selected.Any(id=>id<=0))throw new ArgumentException("Invalid output selection.",nameof(ids));
        var c=factory();
        try
        {
            c.ConnectionString=SandboxDraftSqlStore.ConnectionString+";Pooling=False";c.Open();
            foreach(var id in selected)
            {
                using var q=c.CreateCommand();q.CommandType=CommandType.StoredProcedure;q.CommandText="dbo.OpenSandboxInvoiceOutput";q.CommandTimeout=10;
                Parameter(q,"@Id",DbType.Int64,id);Parameter(q,"@Exclusive",DbType.Boolean,exclusive);q.ExecuteNonQuery();
            }
            current.Value=c;return new Lease(()=>{current.Value=null;c.Dispose();});
        }
        catch{c.Dispose();throw;}
    }
    internal static void Parameter(DbCommand q,string name,DbType type,object value)
    {var p=q.CreateParameter();p.ParameterName=name;p.DbType=type;p.Value=value;if(type==DbType.String)p.Size=-1;q.Parameters.Add(p);}
    private sealed class Lease(Action release):IDisposable
    {private Action? action=release;public void Dispose()=>Interlocked.Exchange(ref action,null)?.Invoke();}
}

public sealed record SqlRestoreManifest(string Scope,long InvoiceId,long Revision,string BeforeHash,string BackupFileName,
    string BackupSha256,string RestoreDatabase,DateTimeOffset RestoredAt,string VerifiedBy,bool CheckDbPassed);

public static class SqlRestoreEvidence
{
    // No credentials, arbitrary paths, client assertions or write/restore commands.
    // The root is server configuration, reference a single file name from a
    // privileged immutable SQL receipt. Neither is accepted from an HTTP request.
    public static void Verify(string root,string reference,string manifestHash,string backupHash,long id,long revision,
        string beforeHash,DateTimeOffset verifiedAt)
    {
        var directory=Path.GetFullPath(root);
        string FilePath(string name)
        {
            if(string.IsNullOrWhiteSpace(name)||name!=Path.GetFileName(name)||name is "." or ".."
                ||name.Contains(':')||name.Contains('/')||name.Contains('\\'))throw new InvalidOperationException("Checkpoint reference must be a file name.");
            var p=Path.Combine(directory,name);
            // Disallow reparse points anywhere in the configured path.
            for(var d=new DirectoryInfo(directory);d is not null;d=d.Parent)
                if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Checkpoint root cannot traverse a reparse point.");
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Checkpoint cannot be a reparse point.");
            return p;
        }
        using var manifest=File.Open(FilePath(reference),FileMode.Open,FileAccess.Read,FileShare.Read);
        if(Convert.ToHexString(SHA256.HashData(manifest))!=manifestHash)throw new InvalidOperationException("Checkpoint manifest hash mismatch.");
        manifest.Position=0;
        var m=JsonSerializer.Deserialize<SqlRestoreManifest>(manifest,DraftStorageJson.Options)??throw new InvalidOperationException("Missing restore manifest.");
        if(m.Scope!="local:TANDIS_TEST/TandisWeb_Sandbox"||m.InvoiceId!=id||m.Revision!=revision||m.BeforeHash!=beforeHash
            ||m.BackupSha256!=backupHash||!m.CheckDbPassed||m.RestoredAt>verifiedAt
            ||!m.RestoreDatabase.StartsWith("TandisWeb_RestoreVerify_",StringComparison.Ordinal)||string.IsNullOrWhiteSpace(m.VerifiedBy))
            throw new InvalidOperationException("Checkpoint is not bound to a verified isolated restore of this invoice revision.");
        using var backup=File.Open(FilePath(m.BackupFileName),FileMode.Open,FileAccess.Read,FileShare.Read);
        if(Convert.ToHexString(SHA256.HashData(backup))!=backupHash)throw new InvalidOperationException("Verified SQL backup content changed.");
    }
}

// Uses a PRE-EXISTING, privileged restore attestation, never self-attests or
// grants backup/restore privileges to the application. Missing evidence fails closed.
public sealed class SandboxLifecycleCheckpoint(Func<DbConnection> factory,SandboxInvoiceOutputGate gate,string root,bool enabled=false):IVerifiedInvoiceLifecycleBackup
{
    public bool Available=>enabled&&!string.IsNullOrWhiteSpace(root);
    public string Blocker=>"A privileged SQL backup, isolated restore/DBCC verification and protected manifest/receipt are required for this exact revision.";
    public IDisposable AcquireOutputGate(long invoiceId)=>gate.Acquire(invoiceId,true);
    public string? BlockerFor(InvoicePersistenceDocument source,DateTimeOffset at)
    {try{_=CreateAndVerify(source,InvoiceLifecycleRules.Hash(InvoiceLifecycleRules.Encode(source)),at);return null;}
     catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException or DbException or JsonException){return Blocker;}}
    public LifecycleBackupProof CreateAndVerify(InvoicePersistenceDocument source,string beforeHash,DateTimeOffset at)
    {
        if(!Available)throw new InvalidOperationException(Blocker);
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var q=c.CreateCommand();q.CommandType=CommandType.StoredProcedure;q.CommandText="dbo.ReadSandboxLifecycleCheckpoint";q.CommandTimeout=10;
        SandboxInvoiceOutputGate.Parameter(q,"@Id",DbType.Int64,source.Document.Id);
        SandboxInvoiceOutputGate.Parameter(q,"@Revision",DbType.Int64,source.Document.Revision);
        SandboxInvoiceOutputGate.Parameter(q,"@BeforeHash",DbType.String,beforeHash);
        using var r=q.ExecuteReader();if(!r.Read())throw new InvalidOperationException(Blocker);
        var reference=r.GetString(0);var manifest=r.GetString(1);var backup=r.GetString(2);var verified=r.GetFieldValue<DateTimeOffset>(3);
        if(verified>at||at-verified>TimeSpan.FromMinutes(15))throw new InvalidOperationException("Restore checkpoint expired.");
        SqlRestoreEvidence.Verify(root,reference,manifest,backup,source.Document.Id,source.Document.Revision,beforeHash,verified);
        return new("local:TANDIS_TEST/TandisWeb_Sandbox",source.Document.Id,source.Document.Revision,beforeHash,reference,manifest,verified);
    }
}
