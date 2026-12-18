using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

// Versioned snapshot extension. This DEMO entry remains restricted; the explicit normal
// import reuses its additive schema within a backed-up transaction. Core schema stays 7.
public static class HistoricalImportDemo
{
    public const string MarkerFile="HistoricalImportDemo.json";
    private sealed record Marker(int Format,string DatabaseId);
    public static void MarkNewPackage(string root,string databaseId)
    {
        PortablePaths.ValidateMarker(root,databaseId);
        if(Directory.Exists(Path.Combine(root,"TestOutput")) || Directory.Exists(Path.Combine(root,"App"))) throw new DataValidationException("واردکردن فقط در بستهٔ DEMO تازه فعال می‌شود؛ محیط قبلی تغییر نکرد.");
        using var output=new FileStream(Path.Combine(root,MarkerFile),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(output,new Marker(1,databaseId));output.Flush(true);
    }
    private static bool Marked(ApplicationPaths paths)
    {
        if(paths.PortableRoot is not { } root || paths.PortableDatabaseId is not { } id) return false;
        try
        {
            PortablePaths.ValidateMarker(root,id);var path=PortablePaths.Resolve(root,MarkerFile);
            if(!File.Exists(path) || new FileInfo(path).Length>4096) return false;
            return JsonSerializer.Deserialize<Marker>(File.ReadAllText(path)) is {Format:1} marker && marker.DatabaseId==id;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or DataValidationException) {return false;}
    }
    internal static void RequireDemo(SqliteConnection connection,ApplicationPaths paths,SqliteTransaction? transaction=null)
    {
        if(transaction is null)DeploymentPolicy.EnsureWritable(connection,paths);
        using var query=connection.CreateCommand();query.Transaction=transaction;query.CommandText="SELECT DatabaseId,Mode,HostName,DataRoot FROM DeploymentState WHERE Id=1";
        using var reader=query.ExecuteReader();
        if(!Marked(paths) || !reader.Read() || reader.GetString(1)!="Pilot" || reader.GetString(0)!=paths.PortableDatabaseId || reader.GetString(2)!="PORTABLE-PILOT" || reader.GetString(3)!=PortablePaths.Store(paths,paths.RootDirectory))
            throw new DataValidationException("واردکردن خلاصهٔ تاریخی فقط در DEMO جدید و اختصاصی Stage 8.2 مجاز است.");
    }
    public static bool HasSchema(SqliteConnectionFactory factory)
    {
        using var db=factory.OpenConnection();return HasSchema(db,null);
    }
    internal static bool HasSchema(SqliteConnection db,SqliteTransaction? transaction)
    {
        using var q=db.CreateCommand();q.Transaction=transaction;q.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='HistoricalImportSchema'";
        if(Convert.ToInt64(q.ExecuteScalar())==0)return false;
        q.CommandText="SELECT Version FROM HistoricalImportSchema WHERE Id=1";
        if(Convert.ToInt64(q.ExecuteScalar())!=1)throw new DataValidationException("نسخهٔ ساختار خلاصه‌های تاریخی پشتیبانی نمی‌شود.");
        return true;
    }
    public static void InitializeNewDemo(SqliteConnectionFactory factory)
    {
        using var db=factory.OpenConnection();RequireDemo(db,factory.Paths);
        using var transaction=db.BeginTransaction(deferred:false);CreateSchema(db,transaction);transaction.Commit();
    }
    // Shared versioned, additive schema; callers must authorize writes and own the transaction.
    internal static void CreateSchema(SqliteConnection db,SqliteTransaction transaction)
    {
        using var q=db.CreateCommand();q.Transaction=transaction;
        q.CommandText="""
            CREATE TABLE HistoricalImportSchema(Id INTEGER PRIMARY KEY CHECK(Id=1),Version INTEGER NOT NULL CHECK(Version=1)) STRICT;
            INSERT INTO HistoricalImportSchema VALUES(1,1);
            CREATE TABLE HistoricalImportBatches(
                Id INTEGER PRIMARY KEY, SourceSha256 TEXT NOT NULL UNIQUE CHECK(length(SourceSha256)=64),
                SourceName TEXT NOT NULL, OriginalPath TEXT NOT NULL, SourceLength INTEGER NOT NULL, SourceSheet TEXT NOT NULL,
                SummarySha256 TEXT NOT NULL, ImportedAt TEXT NOT NULL, ImportedBy TEXT NOT NULL, Host TEXT NOT NULL,
                HeadersJson TEXT NOT NULL, ValidationJson TEXT NOT NULL, BackupPath TEXT NOT NULL, BackupManifestSha256 TEXT NOT NULL,
                RowCount INTEGER NOT NULL, ImportedCount INTEGER NOT NULL, SkippedCount INTEGER NOT NULL) STRICT;
            CREATE TABLE HistoricalInvoiceSummaries(
                Id INTEGER PRIMARY KEY, BatchId INTEGER NOT NULL REFERENCES HistoricalImportBatches(Id), SourceRow INTEGER NOT NULL,
                NumberKey TEXT NOT NULL UNIQUE, Fingerprint TEXT NOT NULL, Year INTEGER NOT NULL, Period INTEGER NOT NULL CHECK(Period BETWEEN 1 AND 4),
                InvoiceNumberOriginal TEXT NOT NULL, Customer TEXT NOT NULL, Status TEXT NOT NULL CHECK(Status IN ('اعلام شده','اعلام نشده','باطل شده')),
                Contract TEXT NOT NULL, Description TEXT NOT NULL, DateText TEXT NOT NULL,
                Net INTEGER NOT NULL CHECK(Net>=0), Tax INTEGER NOT NULL CHECK(Tax>=0), Total INTEGER NOT NULL CHECK(Total>=0),
                Rate TEXT NOT NULL, RawCellsJson TEXT NOT NULL) STRICT;
            CREATE TRIGGER HistoricalRowsNoUpdate BEFORE UPDATE ON HistoricalInvoiceSummaries BEGIN SELECT RAISE(ABORT,'Historical summaries are immutable'); END;
            CREATE TRIGGER HistoricalRowsNoDelete BEFORE DELETE ON HistoricalInvoiceSummaries BEGIN SELECT RAISE(ABORT,'Historical summaries are immutable'); END;
            CREATE TRIGGER HistoricalBatchesNoUpdate BEFORE UPDATE ON HistoricalImportBatches BEGIN SELECT RAISE(ABORT,'Import metadata is immutable'); END;
            CREATE TRIGGER HistoricalBatchesNoDelete BEFORE DELETE ON HistoricalImportBatches BEGIN SELECT RAISE(ABORT,'Import metadata is immutable'); END;
            """;
        q.ExecuteNonQuery();
    }
}
