using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoiceMigrationTests
{
    [Fact]
    public void VersionTwoMigrationPreservesLegacyNumbersIdsSnapshotsHistoryAndForeignKeys()
    {
        using var database=new TestDatabase(schemaVersion:2);
        database.Scalar("""
            INSERT INTO Customers (Name,Address) VALUES ('Legacy buyer','Original address');
            INSERT INTO Products (Name,Unit,DefaultUnitPriceMinor) VALUES ('Legacy product','عدد',100);
            INSERT INTO Invoices (InvoiceNumber,Status,CustomerId,CustomerNameSnapshot,CustomerAddressSnapshot,InvoiceDate,
                IssuedAt,CompanySnapshotJson,SubtotalMinor,TaxMinor,TotalMinor)
                VALUES ('2126','Issued',1,'Snapshot buyer','Snapshot address','2026-10-16','2026-10-16T00:00:00Z','{"CompanyName":"Legacy"}',100,10,110);
            INSERT INTO Invoices (InvoiceNumber,CustomerNameSnapshot,InvoiceDate,ReplacesInvoiceId) VALUES ('2127','Replacement draft','2026-10-16',1);
            """);
        // The previous schema protects finalized items, so the migration fixture seeds the item before finalization.
        database.Scalar("""
            INSERT INTO Invoices (InvoiceNumber,CustomerNameSnapshot,InvoiceDate) VALUES ('2128','Draft buyer','2026-10-16');
            INSERT INTO InvoiceItems (InvoiceId,LineNumber,ProductId,ProductNameSnapshot,UnitSnapshot,QuantityMicros,UnitPriceMinor,SubtotalMinor,TaxBasisPoints,TaxMinor,TotalMinor)
                VALUES (3,1,1,'Snapshot product','عدد',1000000,100,100,1000,10,110);
            INSERT INTO AuditLogs (EntityType,EntityId,Action) VALUES ('Invoice','1','Legacy');
            """);
        var history=database.Scalar("SELECT count(*) FROM InvoiceStatusHistory");
        new DatabaseInitializer(database.Paths).Initialize();
        new DatabaseInitializer(database.Paths).Initialize();
        Assert.Equal(7L, database.Scalar("PRAGMA user_version"));
        Assert.Equal(history,database.Scalar("SELECT count(*) FROM InvoiceStatusHistory"));
        Assert.Equal(1L,database.Scalar("SELECT count(*) FROM AuditLogs"));
        Assert.Equal("2126",database.Scalar("SELECT InvoiceNumber FROM Invoices WHERE Id=1"));
        Assert.Equal(1L,database.Scalar("SELECT ReplacesInvoiceId FROM Invoices WHERE Id=2"));
        Assert.Equal("Snapshot address",database.Scalar("SELECT CustomerAddressSnapshot FROM Invoices WHERE Id=1"));
        Assert.Equal("Snapshot product",database.Scalar("SELECT ProductNameSnapshot FROM InvoiceItems"));
        Assert.Equal(1000L,database.Scalar("SELECT AppliedTaxBasisPoints FROM Invoices WHERE Id=3"));
        Assert.Null(database.Scalar("PRAGMA foreign_key_check"));
        Assert.Throws<SqliteException>(()=>database.Scalar("DELETE FROM Invoices WHERE Id=1"));
        Assert.Throws<SqliteException>(()=>database.Scalar("UPDATE Invoices SET InvoiceNumber='9999' WHERE Id=1"));
        Assert.Throws<SqliteException>(()=>database.Scalar("UPDATE Invoices SET CustomerNameSnapshot='Tamper' WHERE Id=1"));
        database.Scalar("INSERT INTO Invoices (CustomerNameSnapshot,InvoiceDate) VALUES ('New draft','2026-10-16')");
        Assert.Equal(DBNull.Value,database.Scalar("SELECT InvoiceNumber FROM Invoices WHERE Id=4"));
        Assert.Null(database.Store.GetCompanySettings().NextInvoiceNumber);
    }

    [Fact]
    public void MigrationWithForeignKeyViolationRollsBackTheSchemaAndCanBeRetriedAfterRepair()
    {
        using var database=new TestDatabase(schemaVersion:2);
        using (var connection=new SqliteConnectionFactory(database.Paths).OpenConnection())
        {
            using var command=connection.CreateCommand();
            command.CommandText="""
                PRAGMA foreign_keys=OFF;
                INSERT INTO InvoiceItems (InvoiceId,LineNumber,ProductNameSnapshot,UnitSnapshot,QuantityMicros,UnitPriceMinor,SubtotalMinor,TotalMinor)
                    VALUES (999,1,'Orphan','عدد',1000000,1,1,1);
                """;
            command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(()=>new DatabaseInitializer(database.Paths).Initialize());
        Assert.Equal(2L,database.Scalar("PRAGMA user_version"));
        Assert.Equal(0L,database.Scalar("SELECT count(*) FROM pragma_table_info('CompanySettings') WHERE name='NextInvoiceNumber'"));
        Assert.Equal(1L,database.Scalar("SELECT count(*) FROM InvoiceItems"));
        database.Scalar("DELETE FROM InvoiceItems WHERE InvoiceId=999");
        new DatabaseInitializer(database.Paths).Initialize();
        Assert.Equal(7L, database.Scalar("PRAGMA user_version"));
    }

    [Fact]
    public void UnitDeletionRejectsReferencedIncludingInactiveAndLegacyWhitespace()
    {
        using var database=new TestDatabase();
        database.Store.AddUnit("متر طول");
        database.Store.SaveProduct(new Product {Name="Used",Unit="متر طول",IsActive=false});
        database.Scalar("UPDATE Products SET Unit='  متر   طول  '");
        var failure=Assert.Throws<DataValidationException>(()=>database.Store.DeleteUnit("متر طول"));
        Assert.Contains("استفاده شده",failure.Message);
        Assert.Equal("  متر   طول  ",Assert.Single(database.Store.SearchProducts()).Unit);
    }

    [Fact]
    public void DeletingUnusedUnitLeavesHistoricalItemSnapshotsIntact()
    {
        using var database=new TestDatabase();
        database.Store.AddUnit("پالت");
        database.Scalar("""
            INSERT INTO Invoices (CustomerNameSnapshot,InvoiceDate) VALUES ('Buyer','2026-10-16');
            INSERT INTO InvoiceItems (InvoiceId,LineNumber,ProductNameSnapshot,UnitSnapshot,QuantityMicros,UnitPriceMinor,SubtotalMinor,TotalMinor)
                VALUES (1,1,'Historical product','پالت',1000000,100,100,100);
            UPDATE Invoices SET Status='Issued',InvoiceNumber='2128',IssuedAt='2026-10-16T00:00:00Z',SubtotalMinor=100,TotalMinor=100;
            """);
        database.Store.DeleteUnit("  پالت ");
        Assert.DoesNotContain("پالت",database.Store.GetUnits());
        Assert.Equal("پالت",database.Scalar("SELECT UnitSnapshot FROM InvoiceItems"));
        Assert.Equal("2128",database.Scalar("SELECT InvoiceNumber FROM Invoices"));
        new DatabaseInitializer(database.Paths).Initialize();
        Assert.DoesNotContain("پالت",database.Store.GetUnits());
    }
}
