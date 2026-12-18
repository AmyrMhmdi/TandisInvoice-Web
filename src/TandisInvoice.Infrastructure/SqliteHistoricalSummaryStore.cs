using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public sealed class SqliteHistoricalSummaryStore(SqliteConnectionFactory factory,ExcelPilotFiles? files=null,IBackupRecovery? backupService=null) : IHistoricalSummaryImportStore
{
    internal Action<string>? Checkpoint {get;set;}
    public bool CanImport
    {
        get {try {using var db=factory.OpenConnection();HistoricalImportDemo.RequireDemo(db,factory.Paths);return HistoricalImportDemo.HasSchema(factory);}catch(Exception e) when(e is DataValidationException or SqliteException or IOException or UnauthorizedAccessException){return false;}}
    }
    private static string Digest(object value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    private static string Snapshot(HistoricalSummaryPreview preview)=>Digest(new {preview.Headers,Rows=preview.Rows.Select(r=>new {r.ExcelRow,r.Cells,r.Year,r.Period,r.Number,r.Net,r.Tax,r.Total,r.Rate,r.Status})});
    internal static string Fingerprint(HistoricalSummaryRow row)=>Digest(new {row.Year,row.Period,row.Number,row.Net,row.Tax,row.Total,row.Rate,row.Status,Customer=row.Cells[3],Contract=row.Cells[5],Description=row.Cells[6],Date=row.Cells[7],OriginalNumber=row.Cells[2],Raw=row.Cells});
    public HistoricalImportPlan Prepare(string path)
    {
        try
        {
            using var lease=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var hash=Convert.ToHexString(SHA256.HashData(lease));
            var preview=new HistoricalSummaryReader().Read(path,string.Equals(Path.GetFileName(path),"Tandis_100_Invoices_Clean.xlsx",StringComparison.OrdinalIgnoreCase) ? SummaryExpectation.CleanSample : null);
            return new(Path.GetFullPath(path),hash,lease.Length,Snapshot(preview),preview);
        }
        catch(DataValidationException){throw;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){throw new DataValidationException("خواندن فایل انتخابی برای واردکردن انجام نشد؛ فایل را ببندید و دوباره انتخاب کنید.");}
    }
    public HistoricalImportResult Import(HistoricalImportPlan approved)
    {
        var verifiedBackup="";
        try
        {
            using var db=factory.OpenConnection();HistoricalImportDemo.RequireDemo(db,factory.Paths);
            if(!HistoricalImportDemo.HasSchema(factory))throw new DataValidationException("ساختار واردکردن در این DEMO آماده نیست.");
            // Hold a read-only source lease from revalidation through COMMIT. Neither
            // Excel nor another writer can change/delete the confirmed bytes meanwhile.
            using var source=new FileStream(approved.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var current=Prepare(approved.Path);
            if(current.SourceSha256!=approved.SourceSha256 || current.SummarySha256!=approved.SummarySha256 || Snapshot(approved.Preview)!=approved.SummarySha256 || current.SourceLength!=approved.SourceLength)
                throw new DataValidationException("فایل پس از پیش‌نمایش تغییر کرده است؛ دوباره انتخاب و تأیید کنید.");
            var preview=current.Preview;
            var errors=preview.Issues.Where(i=>i.IsError).Select(i=>i.Label).ToArray();
            if(preview.Rows.Count==0 || errors.Length>0 || preview.Rejected>0) return new(0,0,0,Math.Max(1,errors.Length),errors.Length>0 ? errors : ["هیچ ردیف معتبر برای واردکردن وجود ندارد."]);
            using var gate=new FileStream(Path.Combine(factory.Paths.RootDirectory,"historical-import.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            var before=Version(db);
            var backups=backupService ?? new BackupRecoveryService(factory,files);
            var backup=backups.Create();backups.Verify(backup.Directory);verifiedBackup=backup.Directory;
            var seal=BackupPackage.Hash(Path.Combine(verifiedBackup,"manifest.json"));
            Checkpoint?.Invoke("Backup");
            using var transaction=db.BeginTransaction(deferred:false);
            if(Version(db,transaction)!=before)throw new DataValidationException("پایگاه داده پس از تهیهٔ پشتیبان تغییر کرد؛ هیچ خلاصه‌ای وارد نشد. دوباره تلاش کنید.");
            HistoricalImportDemo.RequireDemo(db,factory.Paths,transaction);
            var complete=new HashSet<long>();
            using(var q=Command(db,transaction,"SELECT InvoiceNumber FROM Invoices WHERE InvoiceNumber IS NOT NULL"))
            using(var r=q.ExecuteReader())while(r.Read())if(ExcelXml.Number(r.GetString(0)) is { } n)complete.Add(n);
            var existing=new Dictionary<string,string>();
            using(var q=Command(db,transaction,"SELECT NumberKey,Fingerprint FROM HistoricalInvoiceSummaries"))
            using(var r=q.ExecuteReader())while(r.Read())existing.Add(r.GetString(0),r.GetString(1));
            var additions=new List<HistoricalSummaryRow>();var skipped=0;var conflicts=new List<string>();
            foreach(var row in preview.Rows)
            {
                var key=row.Number!.Value.ToString(CultureInfo.InvariantCulture);
                if(complete.Contains(row.Number.Value)) {conflicts.Add($"ردیف {row.ExcelRow}: شمارهٔ {key} با فاکتور موجود در برنامه تعارض دارد.");continue;}
                if(existing.TryGetValue(key,out var fingerprint))
                {
                    if(fingerprint==Fingerprint(row))skipped++;else conflicts.Add($"ردیف {row.ExcelRow}: شمارهٔ {key} قبلاً با خلاصهٔ متفاوت وارد شده است؛ بازنویسی نشد.");
                }
                else additions.Add(row);
            }
            var warning=Warning(db,transaction,preview.Rows.Select(r=>r.Number!.Value));
            if(conflicts.Count>0)return new(0,skipped,conflicts.Count,0,conflicts,verifiedBackup,warning);
            using(var prior=Command(db,transaction,"SELECT count(*) FROM HistoricalImportBatches WHERE SourceSha256=$sha",("sha",current.SourceSha256)))
                if(Convert.ToInt64(prior.ExecuteScalar())>0) return new(0,preview.Rows.Count,0,0,["همین فایل قبلاً وارد شده است؛ رکورد تکراری ساخته نشد."],verifiedBackup,warning);
            using(var batch=Command(db,transaction,"""
                INSERT INTO HistoricalImportBatches(SourceSha256,SourceName,OriginalPath,SourceLength,SourceSheet,SummarySha256,ImportedAt,ImportedBy,Host,HeadersJson,ValidationJson,BackupPath,BackupManifestSha256,RowCount,ImportedCount,SkippedCount)
                VALUES($sha,$name,$path,$length,'فاکتور کل',$digest,$at,$actor,$host,$headers,$validation,$backup,$seal,$count,$imported,$skipped)
                """,("sha",current.SourceSha256),("name",Path.GetFileName(current.Path)),("path",current.Path),("length",current.SourceLength),("digest",current.SummarySha256),
                ("at",DateTimeOffset.UtcNow.ToString("O")),("actor",Environment.UserName),("host",Environment.MachineName),("headers",JsonSerializer.Serialize(preview.Headers)),("validation",JsonSerializer.Serialize(preview.Issues)),
                ("backup",PortablePaths.Store(factory.Paths,verifiedBackup)),("seal",seal),("count",preview.Rows.Count),("imported",additions.Count),("skipped",skipped)))batch.ExecuteNonQuery();
            long batchId;using(var q=Command(db,transaction,"SELECT last_insert_rowid()"))batchId=Convert.ToInt64(q.ExecuteScalar());
            Checkpoint?.Invoke("Batch");
            foreach(var row in additions)
            {
                using var q=Command(db,transaction,"""
                    INSERT INTO HistoricalInvoiceSummaries(BatchId,SourceRow,NumberKey,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson)
                    VALUES($batch,$row,$number,$fingerprint,$year,$period,$original,$customer,$status,$contract,$description,$date,$net,$tax,$total,$rate,$raw)
                    """,("batch",batchId),("row",row.ExcelRow),("number",row.Number!.Value.ToString(CultureInfo.InvariantCulture)),("fingerprint",Fingerprint(row)),("year",row.Year),("period",row.Period),
                    ("original",row.Cells[2]),("customer",row.Cells[3]),("status",row.Status),("contract",row.Cells[5]),("description",row.Cells[6]),("date",row.Cells[7]),
                    ("net",row.Net),("tax",row.Tax),("total",row.Total),("rate",row.Rate!.Value.ToString(CultureInfo.InvariantCulture)),("raw",JsonSerializer.Serialize(row.Cells)));
                q.ExecuteNonQuery();Checkpoint?.Invoke("Row");
            }
            Checkpoint?.Invoke("BeforeCommit");transaction.Commit();
            return new(additions.Count,skipped,0,0,["خلاصه‌ها در DEMO ذخیره شدند؛ اقلام فاکتور ساخته نشد و شمارندهٔ صدور تغییر نکرد."],verifiedBackup,warning);
        }
        catch(Exception e) when(e is DataValidationException or IOException or UnauthorizedAccessException or SqliteException)
        {
            var detail=e is DataValidationException ? e.Message : "واردکردن انجام نشد؛ فایل، قفل برنامه و مقصد پشتیبان را بررسی کنید. هیچ ثبت ناقصی ذخیره نشد.";
            return new(0,0,0,1,[detail],verifiedBackup);
        }
    }
    private static long Version(SqliteConnection db,SqliteTransaction? transaction=null) {using var q=db.CreateCommand();q.Transaction=transaction;q.CommandText="PRAGMA data_version";return Convert.ToInt64(q.ExecuteScalar());}
    internal static SqliteCommand Command(SqliteConnection db,SqliteTransaction? transaction,string sql,params (string Name,object? Value)[] values)
    {
        var q=db.CreateCommand();q.Transaction=transaction;q.CommandText=sql;foreach(var (name,value) in values)q.Parameters.AddWithValue("$"+name,value ?? DBNull.Value);return q;
    }
    public HistoricalSummaryPreview List()
    {
        using var db=factory.OpenConnection();return List(db,null);
    }
    internal static HistoricalSummaryPreview List(SqliteConnection db,SqliteTransaction? transaction)
    {
        var rows=new List<HistoricalSummaryRow>();if(!HistoricalImportDemo.HasSchema(db,transaction))return new(HistoricalSummaryReader.ExpectedHeaders,rows,[],0,0);
        var detailColumn=HistoricalDetailDemo.HasSchema(db,transaction) ? "EXISTS(SELECT 1 FROM HistoricalInvoiceDetails d WHERE d.SummaryId=h.Id)" : "0";
        using var q=Command(db,transaction,"SELECT "+detailColumn+" AS HasDetails,h.*,b.SourceName,b.ImportedAt,b.SourceSha256,b.OriginalPath FROM HistoricalInvoiceSummaries h JOIN HistoricalImportBatches b ON b.Id=h.BatchId ORDER BY h.Id");
        using var r=q.ExecuteReader();
        while(r.Read())
        {
            var cells=JsonSerializer.Deserialize<string[]>(r.GetString(r.GetOrdinal("RawCellsJson")))!;
            var row=new HistoricalSummaryRow {HistoricalSummaryId=r.GetInt64(r.GetOrdinal("Id")),HasStoredDetails=r.GetInt64(r.GetOrdinal("HasDetails"))!=0,SourceWorkbookPath=r.GetString(r.GetOrdinal("OriginalPath")),SourceWorkbookSha256=r.GetString(r.GetOrdinal("SourceSha256")),Source=SummaryRecordSource.Historical,ExcelRow=r.GetInt32(r.GetOrdinal("SourceRow")),Cells=cells,Year=r.GetInt32(r.GetOrdinal("Year")),Period=r.GetInt32(r.GetOrdinal("Period")),Number=long.Parse(r.GetString(r.GetOrdinal("NumberKey")),CultureInfo.InvariantCulture),Net=r.GetInt64(r.GetOrdinal("Net")),Tax=r.GetInt64(r.GetOrdinal("Tax")),Total=r.GetInt64(r.GetOrdinal("Total")),Rate=decimal.Parse(r.GetString(r.GetOrdinal("Rate")),CultureInfo.InvariantCulture),Status=r.GetString(r.GetOrdinal("Status")),SourceInfo=$"خلاصهٔ تاریخی — {(r.GetInt64(r.GetOrdinal("HasDetails"))!=0 ? "جزئیات ذخیره‌شده" : "بدون اقلام")}\n{r.GetString(r.GetOrdinal("SourceName"))}\n{r.GetString(r.GetOrdinal("ImportedAt"))}\nSHA-256: {r.GetString(r.GetOrdinal("SourceSha256"))}"};
            rows.Add(row);
        }
        return new(HistoricalSummaryReader.ExpectedHeaders,rows,[],0,0);
    }
    public string NumberingWarning()
    {
        if(!HistoricalImportDemo.HasSchema(factory))return "";
        using var db=factory.OpenConnection();var numbers=new List<long>();using(var q=Command(db,null,"SELECT NumberKey FROM HistoricalInvoiceSummaries"))using(var r=q.ExecuteReader())while(r.Read())numbers.Add(long.Parse(r.GetString(0),CultureInfo.InvariantCulture));
        return Warning(db,null,numbers);
    }
    private static string Warning(SqliteConnection db,SqliteTransaction? transaction,IEnumerable<long> numbers)
    {
        using var q=Command(db,transaction,"SELECT NextInvoiceNumber FROM CompanySettings WHERE Id=1");var next=q.ExecuteScalar();
        var list=numbers.ToHashSet();var collisions=new List<string>();using(var invoices=Command(db,transaction,"SELECT InvoiceNumber FROM Invoices WHERE InvoiceNumber IS NOT NULL"))using(var r=invoices.ExecuteReader())while(r.Read())if(ExcelXml.Number(r.GetString(0)) is { } n && list.Contains(n))collisions.Add(n.ToString(CultureInfo.InvariantCulture));
        if(collisions.Count>0)return "تعارض شماره با فاکتورهای برنامه: "+string.Join("، ",collisions)+"؛ تطبیق آینده لازم است. هیچ شماره‌ای بازنویسی نشد.";
        return list.Count>0 && (next is null or DBNull || list.Any(n=>n>=Convert.ToInt64(next))) ? "شماره‌های تاریخی به بازهٔ شمارنده می‌رسند؛ این شماره‌ها، شامل ابطال‌ها، قابل صدور مجدد نیستند. پیشنهاد خودکار اولین شمارهٔ آزاد است؛ نمایش و اعتبارسنجی شمارنده را تغییر نمی‌دهد." : "";
    }
}
