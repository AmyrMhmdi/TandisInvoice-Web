using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

// DEMO provisioning remains opt-in. The explicit normal import reuses this versioned
// snapshot schema transactionally; startup never provisions it automatically.
public static class HistoricalDetailDemo
{
    public const string MarkerFile="HistoricalDetailsDemo.json";
    public static void MarkNewPackage(string root,string id)
    {
        PortablePaths.ValidateMarker(root,id);
        if(Directory.Exists(Path.Combine(root,"TestOutput")) || Directory.Exists(Path.Combine(root,"App")))throw new DataValidationException("ذخیرهٔ جزئیات فقط در بستهٔ DEMO تازه فعال می‌شود.");
        using var file=new FileStream(Path.Combine(root,MarkerFile),FileMode.CreateNew,FileAccess.Write,FileShare.None);JsonSerializer.Serialize(file,id);file.Flush(true);
    }
    internal static void RequireDemo(SqliteConnection db,ApplicationPaths paths,SqliteTransaction? tx=null)
    {
        HistoricalImportDemo.RequireDemo(db,paths,tx);
        try
        {
            var marker=PortablePaths.Resolve(paths.PortableRoot!,MarkerFile);
            if(new FileInfo(marker).Length>4096 || JsonSerializer.Deserialize<string>(File.ReadAllText(marker))!=paths.PortableDatabaseId)throw new DataValidationException("شناسهٔ DEMO جزئیات معتبر نیست.");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) {throw new DataValidationException("ذخیرهٔ جزئیات در این محیط فعال نیست؛ از DEMO تازهٔ Stage 8.5B استفاده کنید.");}
    }
    public static bool HasSchema(SqliteConnectionFactory factory) {using var db=factory.OpenConnection();return HasSchema(db);}
    internal static bool HasSchema(SqliteConnection db,SqliteTransaction? tx=null)
    {
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='HistoricalDetailSchema'";
        if(Convert.ToInt64(q.ExecuteScalar())==0)return false;
        q.CommandText="SELECT Version FROM HistoricalDetailSchema WHERE Id=1";
        if(Convert.ToInt64(q.ExecuteScalar())!=1)throw new DataValidationException("نسخهٔ جزئیات تاریخی پشتیبانی نمی‌شود.");return true;
    }
    public static void InitializeNewDemo(SqliteConnectionFactory factory)
    {
        using var db=factory.OpenConnection();RequireDemo(db,factory.Paths);
        if(!HistoricalImportDemo.HasSchema(db,null))throw new DataValidationException("ساختار خلاصهٔ تاریخی لازم است.");
        using var tx=db.BeginTransaction(deferred:false);CreateSchema(db,tx);tx.Commit();
    }
    // Shared versioned, additive schema; callers must authorize writes and own the transaction.
    internal static void CreateSchema(SqliteConnection db,SqliteTransaction tx)
    {
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="""
            CREATE TABLE HistoricalDetailSchema(Id INTEGER PRIMARY KEY CHECK(Id=1),Version INTEGER NOT NULL CHECK(Version=1)) STRICT;
            INSERT INTO HistoricalDetailSchema VALUES(1,1);
            CREATE TABLE HistoricalInvoiceDetails(
                SummaryId INTEGER PRIMARY KEY REFERENCES HistoricalInvoiceSummaries(Id),
                SourceSha256 TEXT NOT NULL CHECK(length(SourceSha256)=64), SheetName TEXT NOT NULL,
                ParserVersion INTEGER NOT NULL CHECK(ParserVersion=1), SnapshotJson TEXT NOT NULL CHECK(json_valid(SnapshotJson)),
                PayloadSha256 TEXT NOT NULL CHECK(length(PayloadSha256)=64),
                ImportedAt TEXT NOT NULL, ImportedBy TEXT NOT NULL, Host TEXT NOT NULL,
                BackupPath TEXT NOT NULL, BackupManifestSha256 TEXT NOT NULL CHECK(length(BackupManifestSha256)=64),
                UNIQUE(SourceSha256,SheetName)) STRICT;
            CREATE TRIGGER HistoricalDetailsNoUpdate BEFORE UPDATE ON HistoricalInvoiceDetails BEGIN SELECT RAISE(ABORT,'Historical details are immutable'); END;
            CREATE TRIGGER HistoricalDetailsNoDelete BEFORE DELETE ON HistoricalInvoiceDetails BEGIN SELECT RAISE(ABORT,'Historical details are immutable'); END;
            CREATE TRIGGER HistoricalDetailsIdentity BEFORE INSERT ON HistoricalInvoiceDetails
            WHEN NOT EXISTS(SELECT 1 FROM HistoricalInvoiceSummaries h JOIN HistoricalImportBatches b ON b.Id=h.BatchId
                WHERE h.Id=NEW.SummaryId AND b.SourceSha256=NEW.SourceSha256
                AND h.NumberKey=CAST(json_extract(NEW.SnapshotJson,'$.Number') AS TEXT)
                AND h.SourceRow=json_extract(NEW.SnapshotJson,'$.SummaryRow')
                AND NEW.SheetName=json_extract(NEW.SnapshotJson,'$.SheetName'))
            BEGIN SELECT RAISE(ABORT,'Historical detail source identity mismatch'); END;
            """;
        q.ExecuteNonQuery();
    }
}
