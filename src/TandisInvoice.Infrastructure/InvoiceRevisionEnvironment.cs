using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

// Versioned Stage 8.9 archive/trigger extension; v2 permits guarded normal-mode corrections.
public static class InvoiceRevisionEnvironment
{
    private const string Marker="InvoiceRevisions.TEST.json";
    internal static bool HasSchema(SqliteConnection db,SqliteTransaction? tx=null)
    {
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='InvoiceRevisionSchema'";
        if(Convert.ToInt64(q.ExecuteScalar())==0)return false;
        q.CommandText="SELECT Version FROM InvoiceRevisionSchema WHERE Id=1";
        if(Convert.ToInt64(q.ExecuteScalar()) is not (1 or 2))throw new DataValidationException("نسخهٔ ساختار اصلاح پشتیبانی نمی‌شود.");
        return true;
    }
    internal static bool HasRevisions(SqliteConnection db,long id,SqliteTransaction? tx=null)
    {
        if(!HasSchema(db,tx))return false;
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT count(*) FROM InvoiceCorrections WHERE InvoiceId=$id";q.Parameters.AddWithValue("$id",id);return Convert.ToInt64(q.ExecuteScalar())>0;
    }
    internal static void RequireTest(SqliteConnection db,ApplicationPaths paths,ExcelPilotFiles files,SqliteTransaction? tx=null)
    {
        files.ValidatePilotDatabaseRoot(paths.RootDirectory);DeploymentPolicy.EnsureWritable(db,paths);
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT DatabaseId FROM DeploymentState WHERE Id=1 AND Mode='Pilot'";
        var id=q.ExecuteScalar() as string;
        var marker=Path.Combine(paths.RootDirectory,Marker);ExcelPilotFiles.CheckPath(marker);
        try
        {
            if(id is null || !File.Exists(marker) || new FileInfo(marker).Length>4096 || JsonSerializer.Deserialize<string>(File.ReadAllText(marker))!=id)
                throw new DataValidationException("اصلاح هم‌شماره فقط در TEST تازه و تأییدشده مجاز است؛ این پایگاه فعال نیست.");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) {throw new DataValidationException("شناسهٔ TEST اصلاح معتبر نیست؛ ثبت اصلاح مسدود است.");}
    }
    internal static bool IsNormalSchema(SqliteConnection db,SqliteTransaction? tx=null)
    {
        if(!HasSchema(db,tx))return false;
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT Version FROM InvoiceRevisionSchema WHERE Id=1";
        return Convert.ToInt64(q.ExecuteScalar())==2;
    }
    internal static void Apply(SqliteConnection db,SqliteTransaction tx)
    {
        if(IsNormalSchema(db,tx))return;
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="SELECT sql FROM sqlite_master WHERE type='trigger' AND name='Invoices_SnapshotsImmutable'";
        var original=q.ExecuteScalar() as string ?? throw new DataValidationException("قفل فاکتور یافت نشد؛ تغییر ساختار انجام نشد.");
        const string condition="WHEN OLD.Status<>'Draft'";
        if(!original.Contains(condition,StringComparison.Ordinal))throw new DataValidationException("ساختار قفل فاکتور پشتیبانی نمی‌شود.");
        var guarded=original.Contains("tandis_revision_gate()=1",StringComparison.Ordinal) ? original :
            original.Replace(condition,condition+" AND NOT (OLD.Status='Issued' AND NEW.Status='Issued' AND tandis_revision_gate()=1)",StringComparison.Ordinal);
        q.CommandText="""
            DROP TABLE IF EXISTS InvoiceRevisionSchema;
            CREATE TABLE InvoiceRevisionSchema(Id INTEGER PRIMARY KEY CHECK(Id=1),Version INTEGER NOT NULL CHECK(Version=2)) STRICT;
            INSERT INTO InvoiceRevisionSchema VALUES(1,2);
            CREATE TABLE IF NOT EXISTS InvoiceTaxReview(InvoiceId INTEGER PRIMARY KEY REFERENCES Invoices(Id),State TEXT NOT NULL CHECK(State IN ('NotReported','Reported','Unknown')),Evidence TEXT NOT NULL) STRICT;
            CREATE TRIGGER IF NOT EXISTS InvoiceTaxReviewNoUpdate BEFORE UPDATE ON InvoiceTaxReview BEGIN SELECT RAISE(ABORT,'Tax review is immutable'); END;
            CREATE TRIGGER IF NOT EXISTS InvoiceTaxReviewNoDelete BEFORE DELETE ON InvoiceTaxReview BEGIN SELECT RAISE(ABORT,'Tax review is immutable'); END;
            CREATE TABLE IF NOT EXISTS InvoiceCorrections(
                InvoiceId INTEGER NOT NULL REFERENCES Invoices(Id),Number INTEGER NOT NULL CHECK(Number>0),
                At TEXT NOT NULL,Actor TEXT NOT NULL,Reason TEXT NOT NULL CHECK(length(trim(Reason))>0),
                BeforeJson TEXT NOT NULL CHECK(json_valid(BeforeJson)),AfterJson TEXT NOT NULL CHECK(json_valid(AfterJson)),
                BeforeHash TEXT NOT NULL CHECK(length(BeforeHash)=64),AfterHash TEXT NOT NULL CHECK(length(AfterHash)=64),
                BackupPath TEXT NOT NULL,BackupHash TEXT NOT NULL CHECK(length(BackupHash)=64),PRIMARY KEY(InvoiceId,Number)) STRICT;
            CREATE TRIGGER IF NOT EXISTS InvoiceCorrectionsNoUpdate BEFORE UPDATE ON InvoiceCorrections BEGIN SELECT RAISE(ABORT,'Invoice revisions are immutable'); END;
            CREATE TRIGGER IF NOT EXISTS InvoiceCorrectionsNoDelete BEFORE DELETE ON InvoiceCorrections BEGIN SELECT RAISE(ABORT,'Invoice revisions are immutable'); END;
            CREATE TRIGGER IF NOT EXISTS InvoiceCorrectionsControlledInsert BEFORE INSERT ON InvoiceCorrections
            WHEN tandis_revision_gate()<>1 BEGIN SELECT RAISE(ABORT,'Only controlled corrections may archive revisions'); END;
            DROP TRIGGER Invoices_SnapshotsImmutable;
            DROP TRIGGER InvoiceItems_InsertDraft;
            DROP TRIGGER InvoiceItems_DeleteDraft;
            CREATE TRIGGER InvoiceItems_InsertDraft BEFORE INSERT ON InvoiceItems
            WHEN (SELECT Status FROM Invoices WHERE Id=NEW.InvoiceId)<>'Draft'
            AND NOT ((SELECT Status FROM Invoices WHERE Id=NEW.InvoiceId)='Issued' AND tandis_revision_gate()=1)
            BEGIN SELECT RAISE(ABORT,'Only controlled corrections may add finalized items'); END;
            CREATE TRIGGER InvoiceItems_DeleteDraft BEFORE DELETE ON InvoiceItems
            WHEN (SELECT Status FROM Invoices WHERE Id=OLD.InvoiceId)<>'Draft'
            AND NOT ((SELECT Status FROM Invoices WHERE Id=OLD.InvoiceId)='Issued' AND tandis_revision_gate()=1)
            BEGIN SELECT RAISE(ABORT,'Finalized items are immutable'); END;
            """;
        q.ExecuteNonQuery();q.CommandText=guarded;q.ExecuteNonQuery();
    }
    // Isolated test-fixture helper only. Normal startup needs neither this marker nor tax seeding.
    public static void InitializeNewTest(SqliteConnectionFactory factory,ExcelPilotFiles files)
    {
        var paths=factory.Paths;files.ValidatePilotDatabaseRoot(paths.RootDirectory);
        using var db=factory.OpenConnection();DeploymentPolicy.EnsureWritable(db,paths);
        using var tx=db.BeginTransaction(deferred:false);using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="SELECT count(*) FROM Invoices";
        if(Convert.ToInt64(q.ExecuteScalar())!=0)throw new DataValidationException("فقط TEST خالی و تازه قابل فعال‌سازی است؛ داده‌های قبلی تغییر نکردند.");
        q.CommandText="SELECT DatabaseId FROM DeploymentState WHERE Id=1 AND Mode='Pilot'";
        var id=q.ExecuteScalar() as string ?? throw new DataValidationException("پایگاه تولیدی مجاز نیست.");
        Apply(db,tx);
        var marker=Path.Combine(paths.RootDirectory,Marker);
        using(var f=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {JsonSerializer.Serialize(f,id);f.Flush(true);}
        tx.Commit();
    }
    // Developer seed only: no UI infers "not reported" from issuance. Unknown stays blocked.
    public static void SeedFictionalTaxState(SqliteConnectionFactory factory,ExcelPilotFiles files,long invoiceId,bool reported)
    {
        using var db=factory.OpenConnection();RequireTest(db,factory.Paths,files);
        using var q=db.CreateCommand();q.CommandText="INSERT INTO InvoiceTaxReview VALUES($id,$state,'Fictional isolated TEST seed; not a production tax assertion')";
        q.Parameters.AddWithValue("$id",invoiceId);q.Parameters.AddWithValue("$state",reported ? "Reported" : "NotReported");q.ExecuteNonQuery();
    }
}
