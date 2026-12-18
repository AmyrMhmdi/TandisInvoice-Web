using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.Backup.BackupPackage;

namespace TandisInvoice.Infrastructure.Backup;

public sealed class BackupRecoveryService(SqliteConnectionFactory connections,ExcelPilotFiles? excelFiles=null) : IBackupRecovery
{
    internal Action<string>? Checkpoint {get;set;}
    internal Action<string,TimeSpan>? Timing {get;set;}
    private ApplicationPaths Paths=>connections.Paths;
    public BackupOptions Options()
    {
        using var connection=connections.OpenConnection(); using var command=connection.CreateCommand(); command.CommandText="SELECT Destination,KeepLast,Automatic,IntervalHours FROM BackupPreferences WHERE Id=1";
        using var reader=command.ExecuteReader(); return reader.Read() ? new(PortablePaths.Load(connection,reader.GetString(0)),reader.GetInt32(1),reader.GetBoolean(2),reader.GetInt32(3)) : new(Paths.BackupDirectory);
    }
    public void SaveOptions(BackupOptions options)
    {
        ValidateDestination(options.Destination);
        if(options.KeepLast is <2 or >365 || options.IntervalHours is <1 or >168) throw new DataValidationException("تعداد نسخه‌ها باید ۲ تا ۳۶۵ و فاصلهٔ پشتیبان‌گیری ۱ تا ۱۶۸ ساعت باشد.");
        DeploymentPolicy.EnsureWritable(connections);
        using var connection=connections.OpenConnection(); using var command=connection.CreateCommand();
        command.CommandText="INSERT INTO BackupPreferences VALUES(1,$path,$keep,$auto,$hours) ON CONFLICT(Id) DO UPDATE SET Destination=$path,KeepLast=$keep,Automatic=$auto,IntervalHours=$hours";
        command.Parameters.AddWithValue("$path",PortablePaths.Store(Paths,Path.GetFullPath(options.Destination))); command.Parameters.AddWithValue("$keep",options.KeepLast); command.Parameters.AddWithValue("$auto",options.Automatic); command.Parameters.AddWithValue("$hours",options.IntervalHours); command.ExecuteNonQuery();
    }
    private void ValidateDestination(string destination)
    {
        var full=Path.GetFullPath(destination); ExcelPilotFiles.CheckPath(full);
        if(Within(full,Paths.DataDirectory) || Within(full,Paths.RestoreDirectory) || excelFiles is not null && Within(full,Path.Combine(Path.GetDirectoryName(excelFiles.OutputDirectory)!,"Reference")))
            throw new DataValidationException("پوشهٔ پشتیبان باید جدا از دادهٔ زنده، محیط بازیابی و Reference باشد.");
        for(var parent=new DirectoryInfo(full);parent is not null;parent=parent.Parent)
            if(File.Exists(Path.Combine(parent.FullName,"manifest.sha256"))) throw new DataValidationException("یک پوشهٔ پشتیبان موجود را به عنوان مقصد جدید انتخاب نکنید.");
    }
    private static bool Within(string path,string root)=>string.Equals(path,root,StringComparison.OrdinalIgnoreCase) || path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public BackupResult Create()=>Create(retain:true);
    // One-off migrations must preserve every existing recovery artifact.
    internal BackupResult CreatePreservingExisting()=>Create(retain:false);
    internal BackupResult CreateForCorrection(WorkbookValidationScope workbooks)=>Create(retain:false,correction:true,workbooks);
    // A SQLite-only correction never changes Excel. Its complete recovery boundary is the entire database,
    // including immutable revisions, snapshots, audit, reporting and all legacy synchronization metadata.
    internal BackupResult CreateCorrectionDatabaseCheckpoint()=>Create(retain:false,correction:true,databaseOnly:true);
    private BackupResult Create(bool retain,bool correction=false,WorkbookValidationScope? workbooks=null,bool databaseOnly=false)
    {
        try {return CreateCore(retain,correction,workbooks,databaseOnly);}
        catch(DataValidationException) {throw;}
        catch(Exception error) when(IsFailure(error)) {throw new DataValidationException("پشتیبان کامل ساخته نشد؛ مقصد، دسترسی و بسته بودن Excel را بررسی کنید. نسخه‌های قبلی محفوظ‌اند.");}
    }
    private BackupResult CreateCore(bool retain,bool correction,WorkbookValidationScope? workbooks,bool databaseOnly)
    {
        using var timing=new OperationTiming(correction ? "InvoiceBackup" : "FullBackup",Timing);
        // Reuse structural validation only for identical SHA-256 content in THIS full-backup
        // operation, including its retention scan. ReadVerified still hashes every payload
        // afresh; all paths/copies remain in the manifest. Never persist this proof cache.
        if(!correction)workbooks ??=new WorkbookValidationScope();
        DeploymentPolicy.RequireLocal(Paths.RootDirectory);ExcelPilotFiles.CheckPath(Paths.DatabasePath);
        var review=File.Exists(Path.Combine(Paths.RootDirectory,"RecoveryReview.json"));
        // Only sealed RestoreReview copies may export a backup without write permission.
        // Deny writers for the entire read/hash/copy interval; never change the review DB.
        using var reviewLease=review?new FileStream(Paths.DatabasePath,FileMode.Open,FileAccess.Read,FileShare.Read):null;
        var restored=review?RestoreReview.ReadBackupSource(Paths.RootDirectory):null;
        if(review && correction)throw new DataValidationException("اصلاح اطلاعات در محیط بازیابی مجاز نیست.");
        if(!review)DeploymentPolicy.EnsureWritable(connections);
        RecoveryActivation.Context? activated=null;
        if(!review){using var db=connections.OpenConnection();activated=RecoveryActivation.ReadContext(db,Paths);}
        if(review)retain=false;
        var options=review?new BackupOptions(Paths.BackupDirectory):Options(); ValidateDestination(options.Destination);
        var destination=Path.GetFullPath(options.Destination); Directory.CreateDirectory(destination); ExcelPilotFiles.CheckPath(destination);
        // Both processes backing up this database use a local gate, even when the destination is SMB.
        var gatePath=Path.Combine(Paths.RootDirectory,"backup.lock"); ExcelPilotFiles.CheckPath(gatePath);
        using var backupGate=new FileStream(gatePath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var created=DateTimeOffset.UtcNow; var id=Guid.NewGuid().ToString("N"); var name=$"TandisBackup-{created:yyyyMMdd-HHmmss}-{id}";
        var staging=Path.Combine(destination,name+".incomplete"); var final=Path.Combine(destination,name);
        Directory.CreateDirectory(staging); var published=false;
        var leases=new List<ExclusiveWorkbook>(); FileStream? excelGate=null;
        try
        {
            ExcelPilotFiles? files=review || activated is not null?new ExcelPilotFiles(Paths.RootDirectory):excelFiles;
            using(var probe=connections.OpenConnection()) if(!review && activated is null && !correction && ExcelSyncRepository.Connection(probe) is not null)
            {
                files ??= ExcelPilotFiles.ForApplication(); files.PrepareDirectories();
                var lockPath=Path.Combine(files.StageDirectory,"pilot.lock"); ExcelPilotFiles.CheckPath(lockPath);
                excelGate=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            }
            using var barrier=connections.OpenConnection(); if(!review)DeploymentPolicy.EnsureWritable(barrier,Paths);
            using var freeze=barrier.BeginTransaction(deferred:review);
            timing.Mark("SetupAndWriterBarrier");
            var database=Path.Combine(staging,"database","company.db"); Directory.CreateDirectory(Path.GetDirectoryName(database)!);
            // Separate source connection: never copy the main file/WAL and never invoke the
            // online API on a connection holding a write transaction. The barrier allows readers.
            using(var source=OpenDatabase(Paths.DatabasePath))
            using(var target=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=database,Pooling=false}.ToString()))
            {
                target.Open(); source.BackupDatabase(target);
                // The online API also preserves the source's WAL journal mode. Normalize
                // only this detached destination so the sealed backup is one standalone
                // database, with no unmanifested WAL/SHM files created on verification.
                if(!string.Equals((string?)Scalar(target,"PRAGMA journal_mode=DELETE"),"delete",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Backup could not be made standalone.");
            }
            timing.Mark("OnlineDatabaseCopy");ValidateDatabase(database);timing.Mark("DatabaseIntegrity");Checkpoint?.Invoke("Database");
            string databaseId; List<SourceFile> expected;var unavailable=new List<string>();
            using(var snapshot=OpenDatabase(database))
            {
                PortablePaths.Register(snapshot,Paths);databaseId=(string)Scalar(snapshot,"SELECT DatabaseId FROM DeploymentState WHERE Id=1")!;
                if(restored is not null)expected=restored.Manifest.Files.Where(f=>f.Kind!="Database")
                    .Select(f=>new SourceFile(restored.Mapping[f.OriginalPath],f.Kind,[f.Sha256],true)).ToList();
                else if(databaseOnly)expected=[]; // Do not enumerate, stat, open, hash, copy or parse legacy Excel paths.
                else if(activated is not null)
                {
                    expected=[];
                    foreach(var file in activated.Artifacts)
                    {
                        if(file.Kind=="Workbook")files!.WorkingPath(file.OriginalPath);
                        else if(file.Kind=="SyncArtifact")files!.CheckArtifact(file.OriginalPath,string.Equals(Path.GetDirectoryName(file.OriginalPath),files.StageDirectory,StringComparison.OrdinalIgnoreCase)?files.StageDirectory:files.BackupDirectory);
                        else throw new InvalidDataException("Unknown recovery archive kind.");
                        expected.Add(new(file.OriginalPath,file.Kind,[file.Sha256],true));
                    }
                }
                else try
                {
                    if(correction && files is null && Convert.ToInt64(Scalar(snapshot,"SELECT (SELECT count(*) FROM ExcelConnection)+(SELECT count(*) FROM ExcelSyncJobs)"))>0)files=ExcelPilotFiles.ForApplication();
                    expected=CollectFiles(snapshot,files,correction,unavailable);
                }
                catch(Exception error) when(correction && IsFailure(error)) {expected=[];unavailable.Add("Legacy artifact inventory unavailable; all original sync metadata is retained in SQLite. "+error.Message);}
            }
            var hashStart=Stopwatch.GetTimestamp();var databaseHash=Hash(database);timing.Record("DatabaseHash",Stopwatch.GetElapsedTime(hashStart));
            var payloads=new List<BackupFile> {new("database/company.db",PortablePaths.Store(Paths,Paths.DatabasePath),databaseHash,new FileInfo(database).Length,"Database")};
            timing.Mark("ArtifactInventory");
            if(expected.Count>0)Directory.CreateDirectory(Path.Combine(staging,"files"));var index=0;
            if(databaseOnly)
            {
                timing.Record("WorkbookHash",TimeSpan.Zero);timing.Record("WorkbookCopyAndDestinationHash",TimeSpan.Zero);
                timing.Record("WorkbookXml",TimeSpan.Zero);
            }
            foreach(var (path,kind,hashes,required) in expected)
            {
                ExclusiveWorkbook lease;string hash;
                try
                {
                    if(correction && !File.Exists(path)) {if(required)unavailable.Add(path+" — unavailable");continue;}
                    if(!File.Exists(path)) {if(required) throw new IOException("Required Excel recovery file missing."); else continue;}
                    lease=new ExclusiveWorkbook(path);leases.Add(lease);var started=Stopwatch.GetTimestamp();hash=lease.Hash();
                    timing.Record("WorkbookHash",Stopwatch.GetElapsedTime(started));
                    if(hashes.Count>0 && !hashes.Contains(hash)) throw new DataValidationException("فایل Excel یا فایل بازیابی با وضعیت ثبت‌شده یکسان نیست؛ پشتیبان کامل ساخته نشد. فایل را ببندید و همگام‌سازی ناتمام را بررسی کنید.");
                }
                catch(Exception error) when(correction && IsFailure(error))
                {unavailable.Add(path+" — "+error.Message);continue;}
                var relative=$"files/{++index:D5}.xlsx"; var target=Resolve(staging,relative);
                // Destination/copy failures must still abort the checkpoint, not masquerade as a missing source.
                var copyStart=Stopwatch.GetTimestamp();ExcelPilotFiles.VerifiedCopy(lease.Stream,target,hash,
                    (phase,elapsed)=>timing.Record("Workbook."+phase,elapsed));
                timing.Record("WorkbookCopyAndDestinationHash",Stopwatch.GetElapsedTime(copyStart));
                try
                {
                    var xmlStart=Stopwatch.GetTimestamp();if(correction)workbooks!.ValidateVerifiedContent(target,hash);
                    timing.Record("WorkbookXml",Stopwatch.GetElapsedTime(xmlStart));
                } // VerifiedCopy checked the destination hash.
                catch(Exception error) when(correction && error is InvalidDataException or System.Xml.XmlException or KeyNotFoundException or FormatException or InvalidOperationException or ArgumentException)
                {
                    File.Delete(target); // Only this new checkpoint's invalid copied workbook.
                    unavailable.Add(path+" — "+error.Message);continue;
                }
                payloads.Add(new(relative,PortablePaths.Store(Paths,path),hash,new FileInfo(target).Length,kind));
            }
            Checkpoint?.Invoke("Files");
            timing.Mark("ArtifactCopyAndXml");
            // The consistent snapshot is now self-contained. Release writer/file locks before
            // the slower full XML/hash validation and retention scan.
            freeze.Rollback();
            foreach(var lease in leases) lease.Dispose(); leases.Clear(); excelGate?.Dispose(); excelGate=null;
            var manifest=new BackupManifest(1,created.ToString("O"),databaseId,PortablePaths.Store(Paths,Paths.RootDirectory),7,payloads,
                restored?.Manifest.Purpose ?? (databaseOnly ? "SqliteCorrectionCheckpoint" : correction ? "CorrectionCheckpoint" : "Full"),restored?.Manifest.UnavailableArtifacts ?? (correction ? unavailable : null));
            WriteFlushed(Path.Combine(staging,"manifest.json"),JsonSerializer.Serialize(manifest,Json));
            WriteFlushed(Path.Combine(staging,"manifest.sha256"),Hash(Path.Combine(staging,"manifest.json")));
            _=ReadVerified(staging,workbooks,(phase,elapsed)=>timing.Record("Seal."+phase,elapsed));timing.Mark("SealAndVerify");Checkpoint?.Invoke("Verified");
            Directory.Move(staging,final); published=true;
            if(retain)try {Retain(destination,databaseId,options.KeepLast,workbooks,(phase,elapsed)=>timing.Record("Retention."+phase,elapsed));} catch(Exception error) when(IsFailure(error)) {System.Diagnostics.Trace.TraceWarning("Backup retention skipped: {0}",error.Message);}
            timing.Mark("PublishAndRetention");return new(final,manifest.CreatedAt,payloads.Count,databaseId);
        }
        catch(DataValidationException) {throw;}
        catch(Exception error) when(IsFailure(error))
        {
            System.Diagnostics.Trace.TraceError("Backup failed: {0}",error);
            throw new DataValidationException("پشتیبان کامل ساخته نشد؛ دسترسی، فضای مقصد و بسته بودن Excel را بررسی کنید. دادهٔ زنده و نسخه‌های قبلی محفوظ‌اند.");
        }
        finally
        {
            foreach(var lease in leases) lease.Dispose(); excelGate?.Dispose();
            if(!published && Directory.Exists(staging)) try {DeleteOwned(staging,destination);} catch(Exception error) when(IsFailure(error)) {System.Diagnostics.Trace.TraceWarning("Incomplete backup retained: {0}",error.Message);}
        }
    }
    private sealed record SourceFile(string Path,string Kind,HashSet<string> Hashes,bool Required);
    private static List<SourceFile> CollectFiles(SqliteConnection snapshot,ExcelPilotFiles? files,bool correction=false,List<string>? unavailable=null)
    {
        var result=new Dictionary<string,SourceFile>(StringComparer.OrdinalIgnoreCase);
        void Add(string path,string kind,string? expected,bool required)
        {
            try
            {
            if(kind=="Workbook") files!.WorkingPath(path);
            else if(string.Equals(Path.GetDirectoryName(path),files!.StageDirectory,StringComparison.OrdinalIgnoreCase)) files.CheckArtifact(path,files.StageDirectory);
            else files.CheckArtifact(path,files.BackupDirectory);
            }
            catch(Exception error) when(correction && IsFailure(error)) {unavailable!.Add(path+" — "+error.Message);return;}
            if(!result.TryGetValue(path,out var file)) result[path]=file=new(path,kind,[],required);
            else if(required && !file.Required) result[path]=file=file with {Required=true};
            if(expected is not null) file.Hashes.Add(expected);
        }
        var configured=ExcelSyncRepository.Connection(snapshot);
        var jobs=new List<ExcelSyncJob>();
        using(var command=snapshot.CreateCommand())
        {
            command.CommandText="SELECT InvoiceId FROM ExcelSyncJobs"; using var reader=command.ExecuteReader();
            while(reader.Read()) jobs.Add(ExcelSyncRepository.Job(snapshot,reader.GetInt64(0))!);
        }
        var prepared=jobs.Where(j=>j.State!=ExcelSyncState.Completed && j.OutputHash is not null).ToArray();
        if(configured is null && jobs.Count==0)return [];
        if(files is null) throw new InvalidDataException("Excel pilot root missing.");
        if(configured is not null)Add(configured.Path,"Workbook",configured.Hash,prepared.Length==0 || File.Exists(configured.Path));
        foreach(var job in jobs)
        {
            Add(job.Path,"Workbook",null,false);
            var active=prepared.Contains(job);
            if(job.BackupPath is not null) Add(job.BackupPath,"SyncArtifact",job.BaseHash,active);
            if(job.RetiredPath is not null) Add(job.RetiredPath,"SyncArtifact",job.BaseHash,active && !File.Exists(configured?.Path ?? job.Path));
            if(job.TemporaryPath is not null) Add(job.TemporaryPath,"SyncArtifact",job.OutputHash,active && (correction || !File.Exists(job.Path) || Hash(job.Path)!=job.OutputHash));
            if(active && configured is not null && string.Equals(job.Path,configured.Path,StringComparison.OrdinalIgnoreCase) && result.TryGetValue(configured.Path,out var workbook))workbook.Hashes.Add(job.OutputHash!);
        }
        return result.Values.ToList();
    }
    internal static void WriteFlushed(string path,string text)
    {using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None); var bytes=Encoding.UTF8.GetBytes(text); stream.Write(bytes); stream.Flush(true);}
    private static void Retain(string destination,string databaseId,int keep,WorkbookValidationScope? workbooks=null,Action<string,TimeSpan>? timing=null)
    {
        var valid=new List<(string Path,DateTimeOffset Time)>();
        foreach(var directory in Directory.EnumerateDirectories(destination,"TandisBackup-*"))
        {
            if(directory.EndsWith(".incomplete",StringComparison.Ordinal)) continue;
            try {var manifest=ReadVerified(directory,workbooks,timing); if(manifest.Purpose=="Full" && manifest.DatabaseId==databaseId) valid.Add((directory,DateTimeOffset.Parse(manifest.CreatedAt)));}
            catch(Exception error) when(IsFailure(error)) { /* Unrecognized/corrupt backups are never deleted automatically. */ }
        }
        foreach(var entry in valid.OrderByDescending(v=>v.Time).ThenByDescending(v=>v.Path,StringComparer.Ordinal).Skip(Math.Max(2,keep))) DeleteOwned(entry.Path,destination);
    }
    public BackupResult Verify(string backupDirectory)=>VerifyCore(backupDirectory,null);
    internal BackupResult VerifyForCorrection(string backupDirectory,WorkbookValidationScope workbooks)=>VerifyCore(backupDirectory,workbooks);
    private static BackupResult VerifyCore(string backupDirectory,WorkbookValidationScope? workbooks)
    {
        try {var m=ReadVerified(backupDirectory,workbooks); return new(Path.GetFullPath(backupDirectory),m.CreatedAt,m.Files.Count,m.DatabaseId);}
        catch(Exception error) when(IsFailure(error)) {throw new DataValidationException("اعتبارسنجی پشتیبان ناموفق بود؛ فایل ناقص، تغییرکرده یا ناسازگار است. بازیابی انجام نشد.");}
    }
    public BackupResult? CreateIfDue()
    {
        var options=Options(); if(!options.Automatic || DeploymentPolicy.IsRestricted(connections)) return null;
        var last=DateTimeOffset.MinValue;
        using var connection=connections.OpenConnection(); var id=(string)Scalar(connection,"SELECT DatabaseId FROM DeploymentState WHERE Id=1")!;
        if(Directory.Exists(options.Destination)) foreach(var directory in Directory.EnumerateDirectories(options.Destination,"TandisBackup-*"))
        {
            if(directory.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase)) continue;
            try {var m=ReadVerified(directory); if(m.Purpose=="Full" && m.DatabaseId==id) last=DateTimeOffset.Compare(last,DateTimeOffset.Parse(m.CreatedAt))>0 ? last : DateTimeOffset.Parse(m.CreatedAt);}
            catch(Exception error) when(IsFailure(error)) { }
        }
        return DateTimeOffset.UtcNow-last<TimeSpan.FromHours(options.IntervalHours) ? null : Create();
    }
    private static bool IsFailure(Exception error)=>error is DataValidationException or IOException or UnauthorizedAccessException or InvalidDataException or SqliteException or JsonException or ArgumentException or InvalidOperationException or System.Xml.XmlException or KeyNotFoundException or FormatException;
    public RestoreResult RestoreIsolated(string backupDirectory)=>RestoreReview.Create(Paths,backupDirectory,Checkpoint);
}
