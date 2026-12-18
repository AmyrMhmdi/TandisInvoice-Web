using Microsoft.Data.Sqlite;
using TandisInvoice.Infrastructure;
namespace TandisInvoice.Tests;

public sealed class Stage32MigrationTests
{
    [Fact]
    public void VersionThreeMigrationPreservesRecordsAndProtectsFinalizedProposal()
    {
        using var database = new TestDatabase(schemaVersion: 3);
        database.Scalar("""
            INSERT INTO Invoices (InvoiceNumber,Status,CustomerNameSnapshot,InvoiceDate,IssuedAt,SubtotalMinor,TotalMinor,Notes)
                VALUES ('2128','Issued','Snapshot buyer','2026-10-16','2026-10-16',101,101,'Keep');
            INSERT INTO AuditLogs (EntityType,EntityId,Action) VALUES ('Invoice','1','Keep');
            """);
        var history = database.Scalar("SELECT count(*) FROM InvoiceStatusHistory");
        new DatabaseInitializer(database.Paths).Initialize(); new DatabaseInitializer(database.Paths).Initialize();
        Assert.Equal(7L, database.Scalar("PRAGMA user_version"));
        Assert.Equal("Snapshot buyer", database.Scalar("SELECT CustomerNameSnapshot FROM Invoices WHERE Id=1"));
        Assert.Equal("2128", database.Scalar("SELECT InvoiceNumber FROM Invoices WHERE Id=1"));
        Assert.Equal("Keep", database.Scalar("SELECT Notes FROM Invoices WHERE Id=1"));
        Assert.Equal(101L, database.Scalar("SELECT TotalMinor FROM Invoices WHERE Id=1"));
        Assert.Equal(history, database.Scalar("SELECT count(*) FROM InvoiceStatusHistory"));
        Assert.Equal(1L, database.Scalar("SELECT count(*) FROM AuditLogs"));
        Assert.Equal(DBNull.Value, database.Scalar("SELECT ProposedInvoiceNumber FROM Invoices"));
        Assert.Throws<SqliteException>(() => database.Scalar("UPDATE Invoices SET ProposedInvoiceNumber=2200 WHERE Id=1"));
        Assert.Null(database.Scalar("PRAGMA foreign_key_check"));
    }
    [Fact]
    public void FailedVersionFourMigrationRollsBackAddedColumnAndVersion()
    {
        using var database = new TestDatabase(schemaVersion: 3);
        using (var connection = new SqliteConnectionFactory(database.Paths).OpenConnection())
        {
            using var command = connection.CreateCommand(); command.CommandText = """
                PRAGMA foreign_keys=OFF;
                INSERT INTO InvoiceItems (InvoiceId,LineNumber,ProductNameSnapshot,UnitSnapshot,QuantityMicros,UnitPriceMinor,SubtotalMinor,TotalMinor)
                    VALUES (999,1,'Keep','عدد',1000000,1,1,1);
                """; command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => new DatabaseInitializer(database.Paths).Initialize());
        Assert.Equal(3L, database.Scalar("PRAGMA user_version"));
        Assert.Equal(0L, database.Scalar("SELECT count(*) FROM pragma_table_info('Invoices') WHERE name='ProposedInvoiceNumber'"));
        Assert.Equal(1L, database.Scalar("SELECT count(*) FROM InvoiceItems"));
    }
}
