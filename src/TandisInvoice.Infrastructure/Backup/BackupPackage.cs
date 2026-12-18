using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure.Backup;

internal sealed record BackupFile(string RelativePath,string OriginalPath,string Sha256,long Length,string Kind);
internal sealed record BackupManifest(int Format,string CreatedAt,string DatabaseId,string SourceRoot,int Schema,IReadOnlyList<BackupFile> Files,
    string Purpose="Full",IReadOnlyList<string>? UnavailableArtifacts=null);

// A proof of XML validity for these exact bytes, scoped to ONE backup operation/correction save, never persisted.
// Callers must verify the file's SHA-256 before using the proof (including every package re-verification).
internal sealed class WorkbookValidationScope
{
    private readonly HashSet<string> _validated=new(StringComparer.Ordinal);
    internal int ValidatedCount=>_validated.Count;
    internal void ValidateVerifiedContent(string path,string sha256)
    {
        if(_validated.Contains(sha256))return;
        BackupPackage.ValidateWorkbook(path);_validated.Add(sha256);
    }
}
internal static class BackupPackage
{
    internal static readonly JsonSerializerOptions Json=new() { WriteIndented=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow };
    internal static string Hash(string path) {using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read); return Convert.ToHexString(SHA256.HashData(file));}
    internal static SqliteConnection OpenDatabase(string path,bool writable=false)
    {
        var connection=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=path,Mode=writable ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,Pooling=false,ForeignKeys=true,DefaultTimeout=15}.ToString());
        connection.Open(); return connection;
    }
    internal static object? Scalar(SqliteConnection connection,string sql)
    {using var command=connection.CreateCommand(); command.CommandText=sql; return command.ExecuteScalar();}
    internal static void ValidateDatabase(string path)
    {
        using var connection=OpenDatabase(path);
        if((string?)Scalar(connection,"PRAGMA integrity_check")!="ok" || Convert.ToInt64(Scalar(connection,"PRAGMA user_version"))!=7)
            throw new InvalidDataException("Backup database integrity/schema failed.");
        using var check=connection.CreateCommand(); check.CommandText="PRAGMA foreign_key_check";
        using var reader=check.ExecuteReader(); if(reader.Read()) throw new InvalidDataException("Backup foreign keys failed.");
    }
    internal static string Resolve(string root,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative) || relative.Contains('\\') || relative.Contains(':') || relative.StartsWith('/') || relative.Split('/').Any(part=>part is "" or "." or "..")) throw new InvalidDataException("Unsafe manifest path.");
        var path=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!path.StartsWith(Path.GetFullPath(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unsafe manifest path.");
        ExcelPilotFiles.CheckPath(path); return path;
    }
    internal static BackupManifest ReadVerified(string directory,WorkbookValidationScope? workbooks=null,Action<string,TimeSpan>? timing=null)
    {
        using var measured=timing is null ? null : new OperationTiming("BackupVerification",timing);
        directory=Path.GetFullPath(directory); ExcelPilotFiles.CheckPath(directory);
        var manifestPath=Path.Combine(directory,"manifest.json"); var seal=Path.Combine(directory,"manifest.sha256");
        ExcelPilotFiles.CheckPath(manifestPath); ExcelPilotFiles.CheckPath(seal);
        if(new FileInfo(manifestPath).Length>2*1024*1024 || new FileInfo(seal).Length>128 || Hash(manifestPath)!=File.ReadAllText(seal).Trim()) throw new InvalidDataException("Backup manifest hash failed.");
        var manifest=JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath),Json) ?? throw new InvalidDataException("Backup manifest missing.");
        if(manifest.Format!=1 || manifest.Schema!=7 || !Guid.TryParseExact(manifest.DatabaseId,"N",out _) || !DateTimeOffset.TryParse(manifest.CreatedAt,out _) || manifest.Files is null || manifest.Files.Count is <1 or >10000) throw new InvalidDataException("Unsupported backup manifest.");
        if(manifest.Purpose is not ("Full" or "CorrectionCheckpoint" or "SqliteCorrectionCheckpoint") || manifest.Purpose=="Full" && manifest.UnavailableArtifacts is {Count:>0})throw new InvalidDataException("Unsupported backup scope.");
        if(manifest.Purpose=="SqliteCorrectionCheckpoint" && (manifest.Files.Count!=1 || manifest.Files[0] is not {Kind:"Database"} || manifest.UnavailableArtifacts is {Count:>0}))
            throw new InvalidDataException("SQLite correction checkpoints must contain the complete database only.");
        measured?.Mark("Manifest");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase); var originals=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in manifest.Files)
        {
            if(file is null || string.IsNullOrWhiteSpace(file.OriginalPath) || file.Sha256 is null) throw new InvalidDataException("Invalid backup payload metadata.");
            var path=Resolve(directory,file.RelativePath);
            if(!names.Add(file.RelativePath) || !originals.Add(file.OriginalPath) || file.Length<0 || file.Sha256.Length!=64 || new FileInfo(path).Length!=file.Length || Hash(path)!=file.Sha256) throw new InvalidDataException("Backup payload hash failed.");
            if(file.Kind is not ("Database" or "Workbook" or "SyncArtifact")) throw new InvalidDataException("Unknown backup file kind.");
        }
        measured?.Mark("PayloadHashes");
        if(manifest.Files.Count(f=>f.Kind=="Database")!=1 || manifest.Files.Single(f=>f.Kind=="Database").RelativePath!="database/company.db") throw new InvalidDataException("Backup database missing.");
        var allowed=names.Select(name=>Resolve(directory,name)).Append(manifestPath).Append(seal).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var file in EnumerateSafe(directory)) if(!allowed.Contains(file)) throw new InvalidDataException("Unexpected backup file.");
        ValidateDatabase(Resolve(directory,"database/company.db"));
        using var db=OpenDatabase(Resolve(directory,"database/company.db"));
        if((string?)Scalar(db,"SELECT DatabaseId FROM DeploymentState WHERE Id=1")!=manifest.DatabaseId) throw new InvalidDataException("Backup identity mismatch.");
        measured?.Mark("DatabaseAndInventory");
        foreach(var file in manifest.Files.Where(f=>f.Kind!="Database"))
        {
            var path=Resolve(directory,file.RelativePath);
            if(workbooks is null)ValidateWorkbook(path);
            else workbooks.ValidateVerifiedContent(path,file.Sha256); // All payload hashes were freshly checked above.
        }
        measured?.Mark("WorkbookXml");
        return manifest;
    }
    internal static void ValidateWorkbook(string path)
    {
            using var archive=System.IO.Compression.ZipFile.OpenRead(path);
            // Workbook and recovery packages must have intact readable XML/relationships.
            _=ExcelXml.Sheets(archive);
            foreach(var part in archive.Entries)
            {
                using var stream=part.Open();
                if(part.FullName.EndsWith(".xml",StringComparison.Ordinal) || part.FullName.EndsWith(".rels",StringComparison.Ordinal))
                {using var reader=ExcelXml.Reader(stream); while(reader.Read()) { }}
                else stream.CopyTo(Stream.Null);
            }
    }
    internal static IEnumerable<string> EnumerateSafe(string root)
    {
        ExcelPilotFiles.CheckPath(root);
        foreach(var file in Directory.EnumerateFiles(root)) {ExcelPilotFiles.CheckPath(file); yield return Path.GetFullPath(file);}
        foreach(var directory in Directory.EnumerateDirectories(root)) foreach(var file in EnumerateSafe(directory)) yield return file;
    }
    internal static void DeleteOwned(string directory,string parent)
    {
        var full=Path.GetFullPath(directory);
        if(!string.Equals(Path.GetDirectoryName(full),Path.GetFullPath(parent),StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("TandisBackup-",StringComparison.Ordinal)) throw new InvalidDataException("Unsafe backup cleanup.");
        _=EnumerateSafe(full).ToArray(); Directory.Delete(full,true);
    }
}
