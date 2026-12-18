using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public sealed class SqliteHistoricalDetailStore(SqliteConnectionFactory factory,ExcelPilotFiles? files=null,IBackupRecovery? backupService=null) : IHistoricalDetailImportStore
{
    internal Action<string>? Checkpoint {get;set;}
    public bool CanImport
    {
        get {try {using var db=factory.OpenConnection();HistoricalDetailDemo.RequireDemo(db,factory.Paths);return HistoricalDetailDemo.HasSchema(db);}catch(Exception e) when(e is DataValidationException or SqliteException or IOException or UnauthorizedAccessException){return false;}}
    }
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Digest(HistoricalDetailPreview p)=>Hash(JsonSerializer.Serialize(new {p.SourceSha256,p.Sheets,p.Issues}));
    public HistoricalDetailImportPlan Prepare(HistoricalDetailPreview preview)=>new(preview,Digest(preview));
    private static SqliteCommand Query(SqliteConnection db,SqliteTransaction? tx,string sql,params (string Name,object? Value)[] values)
    {
        var q=db.CreateCommand();q.Transaction=tx;q.CommandText=sql;foreach(var (name,value) in values)q.Parameters.AddWithValue("$"+name,value ?? DBNull.Value);return q;
    }
    private static long Version(SqliteConnection db,SqliteTransaction? tx=null) {using var q=Query(db,tx,"PRAGMA data_version");return Convert.ToInt64(q.ExecuteScalar());}
    public HistoricalDetailImportResult Import(HistoricalDetailImportPlan plan,bool confirmed=false)
    {
        var backupPath="";
        try
        {
            if(!confirmed)throw new DataValidationException("ذخیرهٔ جزئیات به تأیید صریح کاربر نیاز دارد.");
            using var db=factory.OpenConnection();HistoricalDetailDemo.RequireDemo(db,factory.Paths);
            if(!HistoricalDetailDemo.HasSchema(db))throw new DataValidationException("ساختار جزئیات در DEMO آماده نیست.");
            using var source=new FileStream(plan.Preview.SourcePath,FileMode.Open,FileAccess.Read,FileShare.Read);
            var current=new HistoricalInvoiceDetailReader().Read(plan.Preview.SourcePath,new HistoricalSummaryReader().Read(plan.Preview.SourcePath));
            if(current.SourceSha256!=plan.Preview.SourceSha256 || Digest(current)!=plan.Digest || Digest(plan.Preview)!=plan.Digest)
                throw new DataValidationException("فایل یا پیش‌نمایش پس از تأیید تغییر کرده است؛ دوباره انتخاب و بررسی کنید.");
            using var gate=new FileStream(Path.Combine(factory.Paths.RootDirectory,"historical-import.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            var version=Version(db);var backup=backupService ?? new BackupRecoveryService(factory,files);
            var saved=backup.Create();backup.Verify(saved.Directory);backupPath=saved.Directory;
            var seal=BackupPackage.Hash(Path.Combine(backupPath,"manifest.json"));Checkpoint?.Invoke("Backup");
            using var tx=db.BeginTransaction(deferred:false);
            if(Version(db,tx)!=version)throw new DataValidationException("پایگاه داده پس از پشتیبان تغییر کرد؛ هیچ جزئیاتی ذخیره نشد.");
            HistoricalDetailDemo.RequireDemo(db,factory.Paths,tx);
            var rows=SqliteHistoricalSummaryStore.List(db,tx).Rows;
            var numbers=new HashSet<long>();using(var q=Query(db,tx,"SELECT InvoiceNumber FROM Invoices WHERE InvoiceNumber IS NOT NULL"))using(var r=q.ExecuteReader())while(r.Read())if(ExcelXml.Number(r.GetString(0)) is {} n)numbers.Add(n);
            var additions=new List<(long Id,HistoricalDetailSnapshot Snapshot,string Json)>();var conflicts=0;var rejected=0;var skipped=0;var messages=new List<string>();
            foreach(var d in current.Sheets)
            {
                if(!d.Parsed || d.Mismatched || !d.SummaryRow.HasValue || d.Items.Count==0 || d.Issues.Any(i=>i.Kind==DetailIssueKind.Incomplete && i.BlocksPersistence))
                {rejected++;messages.Add($"برگهٔ {d.SheetName}: رد شد؛ "+string.Join("؛ ",d.Issues.Where(i=>i.Kind!=DetailIssueKind.Information).Select(i=>i.Label)));continue;}
                var matches=rows.Where(r=>r.Number==d.Number && r.SourceWorkbookSha256==current.SourceSha256 && r.ExcelRow==d.SummaryRow).ToArray();
                if(matches.Length!=1 || numbers.Contains(d.Number)) {conflicts++;messages.Add($"برگهٔ {d.SheetName}: تعارض شماره یا هویت منبع؛ خلاصهٔ متناظرِ همین فایل لازم است. فاکتور برنامه بازنویسی نشد.");continue;}
                var snapshot=HistoricalDetailSnapshot.From(d);var json=JsonSerializer.Serialize(snapshot);var id=matches[0].HistoricalSummaryId!.Value;
                using var prior=Query(db,tx,"SELECT SourceSha256,PayloadSha256,SnapshotJson FROM HistoricalInvoiceDetails WHERE SummaryId=$id",("id",id));using var reader=prior.ExecuteReader();
                if(reader.Read())
                {
                    if(reader.GetString(0)==current.SourceSha256 && reader.GetString(1)==Hash(json) && Hash(reader.GetString(2))==reader.GetString(1))skipped++;
                    else {conflicts++;messages.Add($"برگهٔ {d.SheetName}: جزئیات قبلی متفاوت یا ناسالم است؛ بازنویسی نشد.");}
                }
                else additions.Add((id,snapshot,json));
            }
            rejected+=current.Issues.Count(i=>i.Sheet=="فاکتور کل");
            messages.AddRange(current.Issues.Where(i=>i.Sheet=="فاکتور کل").Select(i=>i.Label));
            if(current.Sheets.Count==0) {rejected++;messages.Add("هیچ برگهٔ شماره‌دار برای ذخیره وجود ندارد.");}
            if(conflicts>0 || rejected>0)return new(0,skipped,current.Incomplete,conflicts,rejected,0,messages,backupPath);
            foreach(var entry in additions)
            {
                using var q=Query(db,tx,"""
                    INSERT INTO HistoricalInvoiceDetails(SummaryId,SourceSha256,SheetName,ParserVersion,SnapshotJson,PayloadSha256,ImportedAt,ImportedBy,Host,BackupPath,BackupManifestSha256)
                    VALUES($id,$source,$sheet,1,$json,$hash,$at,$actor,$host,$backup,$seal)
                    """,("id",entry.Id),("source",current.SourceSha256),("sheet",entry.Snapshot.SheetName),("json",entry.Json),("hash",Hash(entry.Json)),("at",DateTimeOffset.UtcNow.ToString("O")),("actor",Environment.UserName),("host",Environment.MachineName),("backup",PortablePaths.Store(factory.Paths,backupPath)),("seal",seal));
                q.ExecuteNonQuery();Checkpoint?.Invoke("Row");
            }
            Checkpoint?.Invoke("BeforeCommit");tx.Commit();
            return new(additions.Count,skipped,current.Incomplete,0,0,0,["اطلاعات اصلی و موارد ناقص بدون اصلاح ذخیره شدند؛ جزئیات فقط خواندنی است و شماره‌گذاری تغییر نکرد."],backupPath);
        }
        catch(Exception e) when(e is DataValidationException or IOException or UnauthorizedAccessException or SqliteException or JsonException)
        {return new(0,0,0,0,0,1,[e is DataValidationException ? e.Message : "ذخیرهٔ جزئیات انجام نشد؛ هیچ ثبت ناقصی باقی نماند. پشتیبان و دسترسی فایل را بررسی کنید."],backupPath);}
    }
    public StoredHistoricalDetail? Get(HistoricalSummaryRow row)
    {
        if(row.Source!=SummaryRecordSource.Historical || row.HistoricalSummaryId is null)return null;
        using var db=factory.OpenConnection();return ReadStored(db,null,row);
    }
    internal static StoredHistoricalDetail? ReadStored(SqliteConnection db,SqliteTransaction? tx,HistoricalSummaryRow row)
    {
        if(row.Source!=SummaryRecordSource.Historical || row.HistoricalSummaryId is null || !HistoricalDetailDemo.HasSchema(db,tx))return null;
        using var q=Query(db,tx,"""
            SELECT d.SnapshotJson,d.PayloadSha256,d.SourceSha256,b.SourceName,d.ImportedAt,d.ParserVersion,h.NumberKey,h.SourceRow,b.SourceSha256
            FROM HistoricalInvoiceDetails d JOIN HistoricalInvoiceSummaries h ON h.Id=d.SummaryId JOIN HistoricalImportBatches b ON b.Id=h.BatchId WHERE h.Id=$id
            """,("id",row.HistoricalSummaryId));using var r=q.ExecuteReader();if(!r.Read())return null;
        try
        {
            var json=r.GetString(0);var snapshot=JsonSerializer.Deserialize<HistoricalDetailSnapshot>(json) ?? throw new JsonException();
            if(snapshot.Cells is null || snapshot.Items is null || snapshot.Issues is null || snapshot.Items.Any(i=>i.Cells is null) || r.GetInt32(5)!=1 || Hash(json)!=r.GetString(1) || row.SourceWorkbookSha256!=r.GetString(2) || r.GetString(2)!=r.GetString(8) || snapshot.Number!=row.Number || snapshot.Number.ToString(CultureInfo.InvariantCulture)!=r.GetString(6) || snapshot.SummaryRow!=row.ExcelRow || snapshot.SummaryRow!=r.GetInt32(7))throw new JsonException();
            return new(snapshot,r.GetString(2),r.GetString(3),r.GetString(4));
        }
        catch(JsonException) {throw new DataValidationException("یکپارچگی جزئیات تاریخی تأیید نشد؛ دادهٔ ناسالم نمایش داده یا با Excel جایگزین نشد.");}
    }
}
