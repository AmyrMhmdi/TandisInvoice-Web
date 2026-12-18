using Microsoft.Data.Sqlite;
namespace TandisInvoice.Infrastructure;

internal static class ExcelSyncMigration
{
    internal static void Apply(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command=connection.CreateCommand(); command.Transaction=transaction;
        command.CommandText="""
            CREATE TABLE ExcelConnection (
                Id INTEGER PRIMARY KEY CHECK(Id=1), WorkbookPath TEXT NOT NULL,
                ExpectedSha256 TEXT NOT NULL CHECK(length(ExpectedSha256)=64)) STRICT;
            CREATE TABLE ExcelSyncJobs (
                InvoiceId INTEGER PRIMARY KEY REFERENCES Invoices(Id) ON DELETE RESTRICT,
                WorkbookPath TEXT NOT NULL, Status TEXT NOT NULL CHECK(Status IN ('Pending','Completed','Failed')),
                Error TEXT NOT NULL DEFAULT '', UpdatedAt TEXT NOT NULL,
                BaseHash TEXT, OutputHash TEXT, TemporaryPath TEXT, BackupPath TEXT, RetiredPath TEXT,
                CHECK(Status<>'Completed' OR OutputHash IS NOT NULL),
                CHECK((OutputHash IS NULL AND BaseHash IS NULL AND TemporaryPath IS NULL AND BackupPath IS NULL AND RetiredPath IS NULL)
                   OR (OutputHash IS NOT NULL AND length(OutputHash)=64 AND BaseHash IS NOT NULL AND length(BaseHash)=64 AND TemporaryPath IS NOT NULL AND BackupPath IS NOT NULL AND RetiredPath IS NOT NULL))) STRICT;
            CREATE TRIGGER ExcelSync_FinalizedOnly BEFORE INSERT ON ExcelSyncJobs
            WHEN (SELECT Status FROM Invoices WHERE Id=NEW.InvoiceId) <> 'Issued'
            BEGIN SELECT RAISE(ABORT,'Only issued invoices can be queued for Excel.'); END;
            CREATE TRIGGER ExcelSync_Retain BEFORE DELETE ON ExcelSyncJobs
            BEGIN SELECT RAISE(ABORT,'Excel synchronization records must be retained.'); END;
            CREATE TRIGGER ExcelSync_TargetImmutable BEFORE UPDATE OF InvoiceId,WorkbookPath ON ExcelSyncJobs
            BEGIN SELECT RAISE(ABORT,'Excel synchronization target is immutable.'); END;
            """;
        command.ExecuteNonQuery();
    }
}
