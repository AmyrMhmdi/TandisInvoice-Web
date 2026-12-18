using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.SqliteHistoricalSummaryStore;

namespace TandisInvoice.Infrastructure;

// Normal-mode legacy snapshot import. Never creates application invoices or master-data IDs.
public sealed class SqliteLegacyHistoryImportStore(SqliteConnectionFactory factory,ExcelPilotFiles? files=null,IBackupRecovery? backupService=null) : ILegacyHistoryImportStore
{
    internal Action<string>? Checkpoint {get;set;}
    internal Action<string,TimeSpan>? Timing {get;set;}
    public bool CanImport
    {
        get {try {DeploymentPolicy.RequireLocal(factory.Paths.RootDirectory);DeploymentPolicy.EnsureIssuingAuthorized(factory);return true;}
            catch(Exception e) when(e is DataValidationException or SqliteException or IOException or UnauthorizedAccessException){return false;}}
    }
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Digest(HistoricalImportPlan summary,HistoricalDetailPreview details)=>Hash(JsonSerializer.Serialize(new {summary,details}));
    public LegacyHistoryImportPlan Prepare(string path)
    {
        using var timing=new OperationTiming("LegacyImport.Prepare",(phase,elapsed)=>Timing?.Invoke("Prepare."+phase,elapsed));
        // Reuse the legacy summary reader: standalone/current invoice exports are not accepted.
        var summary=new SqliteHistoricalSummaryStore(factory).Prepare(path);
        timing.Mark("SummaryReadAndValidation");
        if(summary.Preview.Rows.Count==0 || summary.Preview.Rejected>0 || summary.Preview.Issues.Any(i=>i.IsError))
        {
            var errors=summary.Preview.Issues.Where(i=>i.IsError).Select(i=>i.Label).Distinct().ToArray();
            throw new DataValidationException("برگهٔ «فاکتور کل» قابل ثبت نیست؛ هیچ سابقه‌ای ثبت نشد.\n"+
                (errors.Length>0 ? string.Join("\n",errors) : "هیچ ردیف معتبر فاکتوری یافت نشد."));
        }
        var details=new HistoricalInvoiceDetailReader().Read(summary.Path,summary.Preview);
        timing.Mark("DetailReadAndValidation");
        var invalid=details.Sheets.Where(d=>!d.Parsed || d.Mismatched || !d.SummaryRow.HasValue || d.Items.Count==0 || d.Issues.Any(i=>i.Kind==DetailIssueKind.Incomplete && i.BlocksPersistence)).ToArray();
        if(invalid.Length>0)throw new DataValidationException("جزئیات موجود قابل نگاشت مطمئن نیست؛ کل فایل ثبت نشد. "+string.Join("؛ ",invalid.SelectMany(d=>d.Issues).Select(i=>i.Label).Take(5)));
        var plan=new LegacyHistoryImportPlan(summary,details,Digest(summary,details));
        timing.Mark("DigestValidation");return plan;
    }
    private static long Version(SqliteConnection db,SqliteTransaction? tx=null)
    {using var q=Command(db,tx,"PRAGMA data_version");return Convert.ToInt64(q.ExecuteScalar());}
    private static string Comparable(HistoricalDetailSnapshot snapshot)=>JsonSerializer.Serialize(snapshot with {SummaryRow=0});
    public HistoricalImportResult Import(LegacyHistoryImportPlan approved)
    {
        using var timing=new OperationTiming("LegacyImport",(phase,elapsed)=>Timing?.Invoke("Import."+phase,elapsed));
        var backupPath="";
        try
        {
            DeploymentPolicy.RequireLocal(factory.Paths.RootDirectory);DeploymentPolicy.EnsureIssuingAuthorized(factory);
            using var source=new FileStream(approved.Summary.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var current=Prepare(approved.Summary.Path);
            if(approved.Digest!=Digest(approved.Summary,approved.Details) || current.Digest!=approved.Digest)
                throw new DataValidationException("فایل یا پیش‌نمایش پس از تأیید تغییر کرده است؛ دوباره انتخاب و بررسی کنید.");
            timing.Mark("Revalidation");
            using var gate=new FileStream(Path.Combine(factory.Paths.RootDirectory,"historical-import.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            using var db=factory.OpenConnection();var version=Version(db);
            var backups=backupService ?? new BackupRecoveryService(factory,files);
            var saved=backupService is null?((BackupRecoveryService)backups).CreatePreservingExisting():backups.Create();
            backups.Verify(saved.Directory);backupPath=saved.Directory;var seal=BackupPackage.Hash(Path.Combine(backupPath,"manifest.json"));Checkpoint?.Invoke("Backup");
            timing.Mark("Backup");
            DeploymentPolicy.EnsureIssuingAuthorized(factory);
            using var tx=db.BeginTransaction(deferred:false);
            if(Version(db,tx)!=version)throw new DataValidationException("دیتابیس پس از پشتیبان تغییر کرد؛ هیچ سابقه‌ای ثبت نشد. دوباره تلاش کنید.");
            // Version-1 optional schemas are installed only in this explicitly confirmed transaction.
            if(!HistoricalImportDemo.HasSchema(db,tx))HistoricalImportDemo.CreateSchema(db,tx);
            if(!HistoricalDetailDemo.HasSchema(db,tx))HistoricalDetailDemo.CreateSchema(db,tx);
            Checkpoint?.Invoke("Schema");
            var existing=List(db,tx).Rows.ToDictionary(r=>r.Number!.Value);
            var application=new HashSet<long>();
            using(var q=Command(db,tx,"SELECT InvoiceNumber FROM Invoices WHERE InvoiceNumber IS NOT NULL"))
            using(var r=q.ExecuteReader())while(r.Read())if(ExcelXml.Number(r.GetString(0)) is {} number)application.Add(number);
            var additions=new List<HistoricalSummaryRow>();var skipped=0;var conflicts=new List<string>();
            var snapshots=current.Details.Sheets.ToDictionary(d=>d.Number,HistoricalDetailSnapshot.From);
            foreach(var row in current.Summary.Preview.Rows)
            {
                var number=row.Number!.Value;
                if(application.Contains(number)){conflicts.Add($"شمارهٔ {number} با فاکتور برنامه تعارض دارد؛ بازنویسی نشد.");continue;}
                if(!existing.TryGetValue(number,out var prior)){additions.Add(row);continue;}
                var exact=Fingerprint(row)==Fingerprint(prior);var old=SqliteHistoricalDetailStore.ReadStored(db,tx,prior);
                snapshots.TryGetValue(number,out var next);
                exact&=old is null?next is null:next is not null && Comparable(old.Snapshot)==Comparable(next);
                if(exact)skipped++;else conflicts.Add($"شمارهٔ {number} قبلاً با خلاصه یا جزئیات متفاوت ذخیره شده است؛ هیچ داده‌ای بازنویسی نشد.");
            }
            if(conflicts.Count>0)return new(0,skipped,conflicts.Count,0,conflicts,backupPath);
            timing.Mark("DuplicateChecks");
            if(additions.Count==0)return new(0,skipped,0,0,["همهٔ سوابق یکسان قبلاً ذخیره شده‌اند؛ رکورد تکراری ساخته نشد."],backupPath);
            using(var batch=Command(db,tx,"""
                INSERT INTO HistoricalImportBatches(SourceSha256,SourceName,OriginalPath,SourceLength,SourceSheet,SummarySha256,ImportedAt,ImportedBy,Host,HeadersJson,ValidationJson,BackupPath,BackupManifestSha256,RowCount,ImportedCount,SkippedCount)
                VALUES($sha,$name,$path,$length,'فاکتور کل',$digest,$at,$actor,$host,$headers,$validation,$backup,$seal,$count,$imported,$skipped)
                """,("sha",current.Summary.SourceSha256),("name",Path.GetFileName(current.Summary.Path)),("path",current.Summary.Path),("length",current.Summary.SourceLength),("digest",current.Summary.SummarySha256),
                ("at",DateTimeOffset.UtcNow.ToString("O")),("actor",Environment.UserName),("host",Environment.MachineName),("headers",JsonSerializer.Serialize(current.Summary.Preview.Headers)),
                ("validation",JsonSerializer.Serialize(new {current.Summary.Preview.Issues,DetailIssues=current.Details.Issues})),("backup",PortablePaths.Store(factory.Paths,backupPath)),("seal",seal),
                ("count",current.Summary.Preview.Rows.Count),("imported",additions.Count),("skipped",skipped)))batch.ExecuteNonQuery();
            long batchId;using(var q=Command(db,tx,"SELECT last_insert_rowid()"))batchId=Convert.ToInt64(q.ExecuteScalar());
            Checkpoint?.Invoke("Batch");var detailCount=0;
            using var insert=Command(db,tx,"""
                INSERT INTO HistoricalInvoiceSummaries(BatchId,SourceRow,NumberKey,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson)
                VALUES($batch,$row,$number,$fingerprint,$year,$period,$original,$customer,$status,$contract,$description,$date,$net,$tax,$total,$rate,$raw)
                """);
            foreach(var name in new[]{"batch","row","number","fingerprint","year","period","original","customer","status","contract","description","date","net","tax","total","rate","raw"})
                insert.Parameters.AddWithValue("$"+name,DBNull.Value);
            insert.Prepare();
            using var identity=Command(db,tx,"SELECT last_insert_rowid()");
            foreach(var row in additions)
            {
                // Rebind every value; retain the exact INSERT and the single atomic transaction.
                foreach(var (name,value) in new (string,object?)[]{("batch",batchId),("row",row.ExcelRow),("number",row.Number!.Value.ToString(CultureInfo.InvariantCulture)),("fingerprint",Fingerprint(row)),("year",row.Year),("period",row.Period),
                    ("original",row.Cells[2]),("customer",row.Cells[3]),("status",row.Status),("contract",row.Cells[5]),("description",row.Cells[6]),("date",row.Cells[7]),
                    ("net",row.Net),("tax",row.Tax),("total",row.Total),("rate",row.Rate!.Value.ToString(CultureInfo.InvariantCulture)),("raw",JsonSerializer.Serialize(row.Cells))})
                    insert.Parameters["$"+name].Value=value ?? DBNull.Value;
                insert.ExecuteNonQuery();
                var id=Convert.ToInt64(identity.ExecuteScalar());
                Checkpoint?.Invoke("Summary");
                if(snapshots.TryGetValue(row.Number.Value,out var snapshot))
                {
                    var json=JsonSerializer.Serialize(snapshot);
                    using var q=Command(db,tx,"""
                        INSERT INTO HistoricalInvoiceDetails(SummaryId,SourceSha256,SheetName,ParserVersion,SnapshotJson,PayloadSha256,ImportedAt,ImportedBy,Host,BackupPath,BackupManifestSha256)
                        VALUES($id,$source,$sheet,1,$json,$hash,$at,$actor,$host,$backup,$seal)
                        """,("id",id),("source",current.Summary.SourceSha256),("sheet",snapshot.SheetName),("json",json),("hash",Hash(json)),("at",DateTimeOffset.UtcNow.ToString("O")),
                        ("actor",Environment.UserName),("host",Environment.MachineName),("backup",PortablePaths.Store(factory.Paths,backupPath)),("seal",seal));q.ExecuteNonQuery();detailCount++;
                    Checkpoint?.Invoke("Detail");
                }
            }
            timing.Mark("Writes");Checkpoint?.Invoke("BeforeCommit");tx.Commit();timing.Mark("Commit");
            return new(additions.Count,skipped,0,0,[$"جزئیات ذخیره‌شده: {detailCount}؛ خلاصهٔ بدون برگهٔ جزئیات: {additions.Count-detailCount}. مقادیر غایب ساخته نشدند؛ شماره‌گذاری تغییر نکرد."],backupPath);
        }
        catch(Exception e) when(e is DataValidationException or SqliteException or IOException or UnauthorizedAccessException or JsonException or OverflowException)
        {return new(0,0,0,1,[e is DataValidationException?e.Message:"افزودن سوابق انجام نشد؛ هیچ ثبت ناقصی باقی نماند. پشتیبان و دسترسی فایل را بررسی کنید."],backupPath);}
    }
}
