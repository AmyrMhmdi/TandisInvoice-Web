using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class UnitTests
{
    [Fact]
    public void DefaultsAndCustomUnits_PersistAndProductsCanUseThem()
    {
        using var database = new TestDatabase();
        Assert.Contains("عدد", database.Store.GetUnits());
        Assert.Contains("متر مربع", database.Store.GetUnits());
        var name = database.Store.AddUnit("  متر   طول  ");
        Assert.Equal("متر طول", name);
        var reopened = new SqliteMasterDataStore(new SqliteConnectionFactory(database.Paths));
        Assert.Contains(name, reopened.GetUnits());
        var product = reopened.SaveProduct(new Product { Name = "کالا", Unit = name, DefaultUnitPriceMinor = 6400000 });
        Assert.Equal(name, Assert.Single(reopened.SearchProducts()).Unit);
        Assert.Equal(6400000L, product.DefaultUnitPriceMinor);
        Assert.Throws<DataValidationException>(() => reopened.AddUnit("متر\t طول"));
        Assert.Single(reopened.GetUnits(), unit => unit == name);
        Assert.Throws<DataValidationException>(() => reopened.AddUnit("   "));
    }

    [Fact]
    public void VersionOneMigration_PreservesProductsSettingsAndSnapshotsAndIsIdempotent()
    {
        using var database = new TestDatabase(schemaVersion: 1);
        database.Scalar("""
            INSERT INTO Products (Name,Unit,DefaultUnitPriceMinor) VALUES ('Legacy','  متر   طول  ',6400000);
            INSERT INTO Products (Name,Unit,DefaultUnitPriceMinor) VALUES ('Legacy 2','مترمربع',100);
            UPDATE CompanySettings SET CompanyName='Existing company',Phone='+98 legacy';
            INSERT INTO Invoices (InvoiceNumber,CustomerNameSnapshot,InvoiceDate) VALUES ('INV-001','Buyer','2026-10-16');
            INSERT INTO InvoiceItems (InvoiceId,LineNumber,ProductNameSnapshot,UnitSnapshot,QuantityMicros,UnitPriceMinor,SubtotalMinor,TotalMinor)
                VALUES (1,1,'Product','  متر   طول  ',1000000,6400000,6400000,6400000);
            """);
        var initializer = new DatabaseInitializer(database.Paths);
        initializer.Initialize();
        initializer.Initialize();
        Assert.Equal(7L, database.Scalar("PRAGMA user_version"));
        Assert.Equal("  متر   طول  ", database.Scalar("SELECT Unit FROM Products WHERE Id=1"));
        Assert.Equal("  متر   طول  ", database.Scalar("SELECT UnitSnapshot FROM InvoiceItems"));
        Assert.Equal("+98 legacy", database.Store.GetCompanySettings().Phone);
        Assert.Equal(6400000L, database.Scalar("SELECT DefaultUnitPriceMinor FROM Products WHERE Id=1"));
        Assert.Contains("متر طول", database.Store.GetUnits());
        Assert.Contains("مترمربع", database.Store.GetUnits());
        Assert.Equal(4, database.Store.GetUnits().Count);
        Assert.Equal("ok", database.Scalar("PRAGMA integrity_check"));
    }

    [Fact]
    public void MigrationFailure_RollsBackVersionAndPreservesDataForRetry()
    {
        using var database = new TestDatabase(schemaVersion: 1);
        database.Scalar("CREATE TABLE Units (Legacy TEXT); INSERT INTO Products (Name,Unit) VALUES ('Keep','تن')");
        Assert.Throws<SqliteException>(() => new DatabaseInitializer(database.Paths).Initialize());
        Assert.Equal(1L, database.Scalar("PRAGMA user_version"));
        Assert.Equal("Keep", Assert.Single(database.Store.SearchProducts()).Name);
        database.Scalar("DROP TABLE Units");
        new DatabaseInitializer(database.Paths).Initialize();
        Assert.Contains("تن", database.Store.GetUnits());
        Assert.Equal(7L, database.Scalar("PRAGMA user_version"));
    }

    [Fact]
    public void FailedProductSave_DoesNotLeavePartiallyRegisteredUnit()
    {
        using var database = new TestDatabase();
        database.Store.SaveProduct(new Product { Name = "Original", Unit = "عدد", ProductCode = "X" });
        Assert.Throws<DataValidationException>(() => database.Store.SaveProduct(new Product { Name = "Duplicate", Unit = "واحد موقت", ProductCode = "X" }));
        Assert.DoesNotContain("واحد موقت", database.Store.GetUnits());
    }
}
