using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

// Explicit additive extension; never applied automatically to production or previous demos.
public static class BusinessWorkflowMigration
{
    internal static bool HasSchema(SqliteConnection db,SqliteTransaction? tx=null)
    {
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='BusinessWorkflowSchema'";
        if(Convert.ToInt64(q.ExecuteScalar())==0)return false;
        q.CommandText="SELECT Version FROM BusinessWorkflowSchema WHERE Id=1";
        if(Convert.ToInt64(q.ExecuteScalar())!=1)throw new DataValidationException("نسخهٔ ساختار گردش کار پشتیبانی نمی‌شود.");return true;
    }
    internal static void RequireTest(SqliteConnection db,SqliteConnectionFactory factory,ExcelPilotFiles files)
    {
        files.ValidatePilotDatabaseRoot(factory.Paths.RootDirectory);DeploymentPolicy.EnsureWritable(db,factory.Paths);
        using var q=db.CreateCommand();q.CommandText="SELECT Mode FROM DeploymentState WHERE Id=1";
        if((string?)q.ExecuteScalar()!="Pilot")throw new DataValidationException("این گردش کار فقط در پایگاه TEST موجود و محلی مجاز است.");
    }
    internal static void RequireProduction(SqliteConnection db,SqliteConnectionFactory factory)
    {
        var paths=factory.Paths;DeploymentPolicy.RequireLocal(paths.DatabasePath);
        if(paths.PortableRoot is not null || paths.RootDirectory.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).Any(p=>p.Equals("TestOutput",StringComparison.OrdinalIgnoreCase)) || File.Exists(Path.Combine(paths.RootDirectory,"RecoveryReview.json")))
            throw new DataValidationException("گردش کار تولیدی در TEST، DEMO یا محیط بررسی بازیابی مجاز نیست.");
        DeploymentPolicy.EnsureWritable(db,paths);
        using var q=db.CreateCommand();q.CommandText="PRAGMA user_version";
        if(Convert.ToInt64(q.ExecuteScalar())!=7)throw new DataValidationException("این ارتقا فقط برای پایگاه تولیدی سازگار با schema 7 است.");
        q.CommandText="SELECT Mode FROM DeploymentState WHERE Id=1";
        if((string?)q.ExecuteScalar()!="Active")throw new DataValidationException("فقط پایگاه تولیدی فعال روی رایانه و مسیر اصلی مجاز است؛ این فرمان نصب را فعال یا جابه‌جا نمی‌کند.");
    }
    internal static void RequireAccess(SqliteConnection db,SqliteConnectionFactory factory,ExcelPilotFiles? files)
    {
        using var q=db.CreateCommand();q.CommandText="SELECT Mode FROM DeploymentState WHERE Id=1";
        if((string?)q.ExecuteScalar()=="Pilot" && files is not null)RequireTest(db,factory,files);
        else RequireProduction(db,factory);
    }
    public static string ApplyExistingTest(SqliteConnectionFactory factory,ExcelPilotFiles files)
    {
        files.ValidatePilotDatabaseRoot(factory.Paths.RootDirectory);
        using(var check=factory.OpenConnection()) {RequireTest(check,factory,files);if(HasSchema(check))return "Already enabled";}
        var backups=new BackupRecoveryService(factory,files);var backup=backups.CreatePreservingExisting();backups.Verify(backup.Directory);
        using var db=factory.OpenConnection();RequireTest(db,factory,files);using var tx=db.BeginTransaction(deferred:false);
        if(HasSchema(db,tx))return backup.Directory;
        ApplySchema(db,tx);
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="INSERT INTO AuditLogs(EntityType,EntityId,Action,Actor,DetailsJson) VALUES('Workflow','1','WorkflowExtensionEnabled',$actor,$details)";q.Parameters.AddWithValue("$actor",Environment.UserName);q.Parameters.AddWithValue("$details",System.Text.Json.JsonSerializer.Serialize(new {Stage="9.2",Backup=backup.Directory}));q.ExecuteNonQuery();
        q.CommandText="PRAGMA foreign_key_check";using(var r=q.ExecuteReader())if(r.Read())throw new DataValidationException("اعتبارسنجی ساختار ناموفق بود؛ تغییرات برگردانده شدند.");
        tx.Commit();return backup.Directory;
    }
    internal static void ApplySchema(SqliteConnection db,SqliteTransaction tx)
    {
        if(HasSchema(db,tx))return;
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="""
            CREATE TABLE BusinessWorkflowSchema(Id INTEGER PRIMARY KEY CHECK(Id=1),Version INTEGER NOT NULL CHECK(Version=1)) STRICT;
            INSERT INTO BusinessWorkflowSchema VALUES(1,1);
            CREATE TABLE CompanyBankAccounts(Id INTEGER PRIMARY KEY,BankName TEXT NOT NULL,IBAN TEXT NOT NULL,CardNumber TEXT NOT NULL,Information TEXT NOT NULL DEFAULT '',IsDefault INTEGER NOT NULL CHECK(IsDefault IN(0,1)),Revision INTEGER NOT NULL DEFAULT 0) STRICT;
            CREATE UNIQUE INDEX OneDefaultBank ON CompanyBankAccounts(IsDefault) WHERE IsDefault=1;
            CREATE TRIGGER BankAccountNoDelete BEFORE DELETE ON CompanyBankAccounts BEGIN SELECT RAISE(ABORT,'Bank accounts are retained'); END;
            INSERT INTO CompanyBankAccounts(BankName,IBAN,CardNumber,Information,IsDefault)
                SELECT coalesce(BankName,''),coalesce(IBAN,''),coalesce(CardNumber,''),coalesce(BankInformation,''),1 FROM CompanySettings
                WHERE length(coalesce(BankName,'')||coalesce(IBAN,'')||coalesce(CardNumber,'')||coalesce(BankInformation,''))>0;
            ALTER TABLE Invoices ADD COLUMN BankAccountId INTEGER REFERENCES CompanyBankAccounts(Id);
            CREATE TRIGGER InvoiceBankSnapshotImmutable BEFORE UPDATE OF BankAccountId ON Invoices
                WHEN OLD.Status<>'Draft' AND NEW.BankAccountId IS NOT OLD.BankAccountId
                BEGIN SELECT RAISE(ABORT,'Finalized bank selection is immutable'); END;
            CREATE TABLE InvoiceReportingStates(Kind TEXT NOT NULL CHECK(Kind IN('Application','Historical')),RecordId INTEGER NOT NULL,Status TEXT NOT NULL CHECK(Status IN('اعلام شده','اعلام نشده')),EverReported INTEGER NOT NULL CHECK(EverReported IN(0,1)),Revision INTEGER NOT NULL DEFAULT 0,PRIMARY KEY(Kind,RecordId),CHECK(Status<>'اعلام شده' OR EverReported=1)) STRICT;
            CREATE TRIGGER TaxIdentityPermanent BEFORE UPDATE OF Kind,RecordId ON InvoiceReportingStates WHEN NEW.Kind<>OLD.Kind OR NEW.RecordId<>OLD.RecordId BEGIN SELECT RAISE(ABORT,'Tax record identity is immutable'); END;
            CREATE TRIGGER TaxReportedHistoryPermanent BEFORE UPDATE ON InvoiceReportingStates WHEN OLD.EverReported=1 AND NEW.EverReported=0 BEGIN SELECT RAISE(ABORT,'Reported history is permanent'); END;
            CREATE TRIGGER TaxStateNoDelete BEFORE DELETE ON InvoiceReportingStates BEGIN SELECT RAISE(ABORT,'Tax history cannot be deleted'); END;
            """;q.ExecuteNonQuery();
    }
}
