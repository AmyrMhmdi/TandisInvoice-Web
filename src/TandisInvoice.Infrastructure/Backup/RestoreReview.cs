using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.Backup.BackupPackage;

namespace TandisInvoice.Infrastructure.Backup;

public static class RestoreReview
{
    private sealed record Seal(int Format,string DatabaseId,string SourceBackup,string RestoredAt,string DatabaseSha256,string ManifestSha256,string MappingSha256);
    internal sealed record BackupSource(BackupManifest Manifest,Dictionary<string,string> Mapping);
    internal static RestoreResult Create(ApplicationPaths live,string backupDirectory,Action<string>? checkpoint,string? bindingRoot=null)
    {
        string? root=null;
        try
        {
            var manifest=ReadVerified(backupDirectory);
            DeploymentPolicy.RequireLocal(live.RestoreDirectory); ExcelPilotFiles.CheckPath(live.RestoreDirectory); Directory.CreateDirectory(live.RestoreDirectory);
            root=Path.Combine(live.RestoreDirectory,"Review-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            var mapping=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var database=Path.Combine(root,"Data","company.db");Directory.CreateDirectory(Path.GetDirectoryName(database)!);
            var databaseFile=manifest.Files.Single(f=>f.Kind=="Database");
            using(var input=new FileStream(Resolve(backupDirectory,databaseFile.RelativePath),FileMode.Open,FileAccess.Read,FileShare.Read))ExcelPilotFiles.VerifiedCopy(input,database,databaseFile.Sha256);
            mapping.Add(databaseFile.OriginalPath,bindingRoot is null?database:Path.Combine(bindingRoot,"Data","company.db"));
            var paths=new RestoreExcelPaths(database,bindingRoot ?? root,manifest);
            foreach(var pair in paths.Mapping)mapping.Add(pair.Key,pair.Value);
            foreach(var file in manifest.Files.Where(f=>f.Kind!="Database"))
            {
                var output=bindingRoot is null?mapping[file.OriginalPath]:Resolve(root,Path.GetRelativePath(bindingRoot,mapping[file.OriginalPath]).Replace('\\','/')); Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                using(var source=new FileStream(Resolve(backupDirectory,file.RelativePath),FileMode.Open,FileAccess.Read,FileShare.Read))
                {ExcelPilotFiles.VerifiedCopy(source,output,file.Sha256);}
            }
            ValidateDatabase(database); checkpoint?.Invoke("RestoreCopied");
            using(var connection=OpenDatabase(database,writable:true))
            using(var transaction=connection.BeginTransaction())
            using(var update=connection.CreateCommand())
            {
                paths.Apply(connection,transaction);checkpoint?.Invoke("RestoreRemapped");
                update.Transaction=transaction; update.CommandText="UPDATE DeploymentState SET Mode='RestoreReview',HostName=$host,DataRoot=$root WHERE Id=1";
                update.Parameters.AddWithValue("$host",Environment.MachineName); update.Parameters.AddWithValue("$root",root); update.ExecuteNonQuery(); transaction.Commit();
            }
            ValidateDatabase(database);
            BackupRecoveryService.WriteFlushed(Path.Combine(root,"BackupManifest.json"),JsonSerializer.Serialize(manifest,Json));
            BackupRecoveryService.WriteFlushed(Path.Combine(root,"RecoveryFiles.json"),JsonSerializer.Serialize(mapping,Json));
            var report=$"بازیابی آزمایشی اعتبارسنجی شد. زمان پشتیبان: {manifest.CreatedAt}\nمحیط جداگانه فقط برای مشاهده است؛ صدور، تغییر داده و نوشتن Excel غیرفعال است.\n{root}";
            if(paths.MetadataOnly>0)report+=$"\n{paths.MetadataOnly} مسیر فاقد فایل همراه، فقط به‌عنوان سابقه نگهداری شد؛ هیچ دسترسی به مسیرهای مبدأ انجام نمی‌شود.";
            if(manifest.Purpose=="CorrectionCheckpoint")report+="\nاین نسخه پشتیبان اصلاح SQLite است؛ فایل‌های Excel در دسترس و تأییدشده ضمیمه‌اند. موارد در دسترس نبودن: "+(manifest.UnavailableArtifacts?.Count ?? 0);
            if(manifest.Purpose=="SqliteCorrectionCheckpoint")report+="\nاین نسخه برای بازیابی اصلاح SQLite است و تمام اطلاعات، نسخه‌ها و سوابق همگام‌سازی پایگاه داده را دارد. فایل‌های Excel جداگانه محفوظ‌اند؛ برای بازیابی آن‌ها از پشتیبان کامل استفاده کنید.";
            BackupRecoveryService.WriteFlushed(Path.Combine(root,"RecoveryReport.txt"),report);
            // This marker is written last; incomplete restores can never be opened as reviews.
            BackupRecoveryService.WriteFlushed(Path.Combine(root,"RecoveryReview.json"),JsonSerializer.Serialize(new Seal(1,manifest.DatabaseId,Path.GetFullPath(backupDirectory),DateTimeOffset.UtcNow.ToString("O"),Hash(database),Hash(Path.Combine(root,"BackupManifest.json")),Hash(Path.Combine(root,"RecoveryFiles.json"))),Json));
            return new(root,report);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or JsonException or InvalidOperationException or ArgumentException or System.Xml.XmlException or KeyNotFoundException or FormatException)
        {throw new DataValidationException("بازیابی آزمایشی کامل نشد؛ پشتیبان را اعتبارسنجی کنید. دادهٔ زنده و فایل‌های اصلی تغییر نکردند.");}
    }
    // A read-only backup export uses only the sealed, local inventory, never old DB
    // journal paths or SourceBackup. This also preserves partial checkpoint scope.
    internal static BackupSource ReadBackupSource(string root)
    {
        var paths=OpenPaths(root);var marker=Resolve(root,"RecoveryReview.json");var manifestPath=Resolve(root,"BackupManifest.json");var mappingPath=Resolve(root,"RecoveryFiles.json");
        if(new FileInfo(marker).Length>4096 || new FileInfo(manifestPath).Length>2*1024*1024 || new FileInfo(mappingPath).Length>4*1024*1024)throw new InvalidDataException("Oversized review metadata.");
        var seal=JsonSerializer.Deserialize<Seal>(File.ReadAllText(marker),Json) ?? throw new InvalidDataException("Missing review seal.");
        if(seal.Format!=1 || seal.DatabaseSha256!=Hash(paths.DatabasePath) || seal.ManifestSha256!=Hash(manifestPath) || seal.MappingSha256!=Hash(mappingPath))throw new DataValidationException("محیط بازیابی تغییر کرده یا قدیمی است؛ برای تهیهٔ پشتیبان، دوباره از نسخهٔ معتبر بازیابی کنید.");
        var manifest=JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath),Json) ?? throw new InvalidDataException();
        var mapping=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(mappingPath),Json) ?? throw new InvalidDataException();
        if(manifest.DatabaseId!=seal.DatabaseId || manifest.Schema!=7 || manifest.Format!=1)throw new InvalidDataException("Review identity mismatch.");
        var files=new ExcelPilotFiles(root);
        foreach(var file in manifest.Files.Where(f=>f.Kind!="Database"))
        {
            if(!mapping.TryGetValue(file.OriginalPath,out var path))throw new InvalidDataException("Missing review mapping.");
            if(file.Kind=="Workbook")files.WorkingPath(path);
            else if(file.Kind=="SyncArtifact")files.CheckArtifact(path,string.Equals(Path.GetDirectoryName(path),files.StageDirectory,StringComparison.OrdinalIgnoreCase)?files.StageDirectory:files.BackupDirectory);
            else throw new InvalidDataException("Unknown review artifact.");
            if(new FileInfo(path).Length!=file.Length || Hash(path)!=file.Sha256)throw new InvalidDataException("Review artifact changed.");
        }
        return new(manifest,mapping);
    }
    public static ApplicationPaths OpenPaths(string root)
    {
        DeploymentPolicy.RequireLocal(root); var paths=new ApplicationPaths(root);
        if(!File.Exists(Path.Combine(root,"RecoveryReview.json"))) throw new DataValidationException("این پوشه یک بازیابی آزمایشی کامل نیست.");
        using var connection=OpenDatabase(paths.DatabasePath);
        if((string?)Scalar(connection,"SELECT Mode FROM DeploymentState WHERE Id=1")!="RestoreReview") throw new DataValidationException("صدور از محیط بازیابی مجاز نیست.");
        ValidateDatabase(paths.DatabasePath); return paths;
    }
}
