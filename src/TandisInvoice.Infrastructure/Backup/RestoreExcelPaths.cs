using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using static TandisInvoice.Infrastructure.Backup.BackupPackage;

namespace TandisInvoice.Infrastructure.Backup;

// Original paths are opaque manifest keys. Never probe the original machine.
internal sealed class RestoreExcelPaths
{
    private sealed record Reference(string Table,string Key,long Id,string Field,string Path,string Role);
    private sealed record Job(long Id,string Path,string Status,string? Base,string? Output,string? Temp,string? Backup,string? Retired);
    private readonly List<Reference> references=[];
    internal Dictionary<string,string> Mapping {get;}=new(StringComparer.OrdinalIgnoreCase);
    internal int MetadataOnly {get;private set;}
    internal RestoreExcelPaths(string database,string root,BackupManifest manifest)
    {
        var roles=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        void Add(string table,string key,long id,string field,string? path,string role)
        {
            if(path is null)return;
            if(roles.TryGetValue(path,out var prior) && prior!=role)throw new DataValidationException("نقش مسیر Excel در پشتیبان مبهم است؛ بازیابی متوقف شد.");
            roles[path]=role;references.Add(new(table,key,id,field,path,role));
        }
        using var db=OpenDatabase(database);
        string? configured=null,configuredHash=null;
        using(var q=db.CreateCommand())
        {
            q.CommandText="SELECT WorkbookPath,ExpectedSha256 FROM ExcelConnection WHERE Id=1";using var r=q.ExecuteReader();
            if(r.Read()){configured=r.GetString(0);configuredHash=r.GetString(1);Add("ExcelConnection","Id",1,"WorkbookPath",configured,"Workbook");}
        }
        var jobs=new List<Job>();
        using(var q=db.CreateCommand())
        {
            q.CommandText="SELECT InvoiceId,WorkbookPath,Status,BaseHash,OutputHash,TemporaryPath,BackupPath,RetiredPath FROM ExcelSyncJobs";
            using var r=q.ExecuteReader();while(r.Read())
            {
                string? Optional(int i)=>r.IsDBNull(i)?null:r.GetString(i);
                var job=new Job(r.GetInt64(0),r.GetString(1),r.GetString(2),Optional(3),Optional(4),Optional(5),Optional(6),Optional(7));jobs.Add(job);
                Add("ExcelSyncJobs","InvoiceId",job.Id,"WorkbookPath",job.Path,"Workbook");Add("ExcelSyncJobs","InvoiceId",job.Id,"TemporaryPath",job.Temp,"Stage");
                Add("ExcelSyncJobs","InvoiceId",job.Id,"BackupPath",job.Backup,"Backup");Add("ExcelSyncJobs","InvoiceId",job.Id,"RetiredPath",job.Retired,"Backup");
            }
        }
        var payloads=manifest.Files.ToDictionary(f=>f.OriginalPath,StringComparer.OrdinalIgnoreCase);
        BackupFile? Payload(string? path)=>path is not null && payloads.TryGetValue(path,out var file) && file.Kind!="Database"?file:null;
        bool Has(string? path,string? hash)=>Payload(path) is { } file && file.Sha256==hash;
        void Require(string? path,string? hash,string field)
        {
            if(path is null || hash is null || !Has(path,hash))throw new DataValidationException($"فایل عملیاتی Excel یا هش متناظر {field} در پشتیبان موجود نیست؛ بازیابی متوقف شد.");
        }
        var index=0;
        void Map(string path,string role)
        {
            if(Mapping.ContainsKey(path))return;
            var directory=role switch {"Workbook"=>"TestOutput", "Stage"=>"TestOutput/ExcelStaging",_=>"TestOutput/ExcelBackups"};
            Mapping.Add(path,Resolve(root,$"{directory}/{++index:D5}.xlsx"));
        }
        foreach(var file in manifest.Files.Where(f=>f.Kind!="Database"))
        {
            var role=roles.GetValueOrDefault(file.OriginalPath);
            if(file.Kind=="Workbook") {if(role is not (null or "Workbook"))throw new DataValidationException("نوع فایل Excel با نقش مسیر سازگار نیست.");role="Workbook";}
            else if(role is not ("Stage" or "Backup"))throw new DataValidationException("نگاشت فایل بازیابی Excel مبهم است.");
            Map(file.OriginalPath,role);
        }
        // Full packages must contain every actual recovery INPUT. Unpublished/retired
        // output destinations may legitimately have no file yet; map those locally.
        if(manifest.Purpose=="Full")
        {
            foreach(var job in jobs)
            {
                if(job.Status=="Completed")continue;
                if(job.Output is null){if(Payload(job.Path) is null)throw new DataValidationException($"فایل عملیاتی WorkbookPath برای فاکتور {job.Id} در پشتیبان موجود نیست.");continue;}
                Require(job.Backup,job.Base,$"BackupPath فاکتور {job.Id}");
                var workbook=Payload(job.Path);
                if(workbook is null)
                {Require(job.Retired,job.Base,$"RetiredPath فاکتور {job.Id}");Require(job.Temp,job.Output,$"TemporaryPath فاکتور {job.Id}");Map(job.Path,"Workbook");}
                else
                {
                    if(workbook.Sha256!=job.Base && workbook.Sha256!=job.Output)throw new DataValidationException("هش فایل کاری با وضعیت همگام‌سازی ناتمام سازگار نیست.");
                    if(workbook.Sha256!=job.Output)Require(job.Temp,job.Output,$"TemporaryPath فاکتور {job.Id}");
                }
                if(job.Retired is not null && Payload(job.Retired) is null)Map(job.Retired,"Backup");
            }
            if(configured is not null && !Has(configured,configuredHash) && !jobs.Any(j=>j.Status!="Completed" && j.Output is not null && j.Path.Equals(configured,StringComparison.OrdinalIgnoreCase) && (Has(configured,j.Output) || Payload(configured) is null && Mapping.ContainsKey(configured))))
                throw new DataValidationException("فایل اتصال Excel یا هش آن در پشتیبان قابل تطبیق نیست.");
        }
        foreach(var job in jobs)
            foreach(var pair in new[]{(job.Backup,job.Base),(job.Retired,job.Base),(job.Temp,job.Output)})
                if(Payload(pair.Item1) is { } file && file.Sha256!=pair.Item2)throw new DataValidationException("هش فایل بازیابی Excel با سابقهٔ همگام‌سازی سازگار نیست.");
        MetadataOnly=references.Count(r=>!Mapping.ContainsKey(r.Path));
    }
    internal void Apply(SqliteConnection db,SqliteTransaction tx)
    {
        var updates=references.Where(r=>Mapping.ContainsKey(r.Path)).ToArray();
        var changeTarget=updates.Any(r=>r.Table=="ExcelSyncJobs" && r.Field=="WorkbookPath");string? trigger=null;
        using var q=db.CreateCommand();q.Transaction=tx;
        if(changeTarget)
        {
            q.CommandText="SELECT sql FROM sqlite_master WHERE type='trigger' AND name='ExcelSync_TargetImmutable'";trigger=q.ExecuteScalar() as string;
            if(trigger is null)throw new DataValidationException("حفاظت مسیر همگام‌سازی در پشتیبان موجود نیست.");
            // Only the detached restore copy, inside this transaction. Restore the exact
            // original trigger before commit; any failure rolls back DDL and path edits.
            q.CommandText="DROP TRIGGER ExcelSync_TargetImmutable";q.ExecuteNonQuery();
        }
        foreach(var item in updates)
        {
            q.Parameters.Clear();q.CommandText=$"UPDATE {item.Table} SET {item.Field}=$path WHERE {item.Key}=$id";
            q.Parameters.AddWithValue("$path",Mapping[item.Path]);q.Parameters.AddWithValue("$id",item.Id);q.ExecuteNonQuery();
        }
        if(trigger is not null){q.Parameters.Clear();q.CommandText=trigger;q.ExecuteNonQuery();}
    }
}
