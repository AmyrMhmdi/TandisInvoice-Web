using System.IO;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly ApplicationPaths _paths = new(Path.Combine(Path.GetTempPath(), "TandisInvoice.Tests", Guid.NewGuid().ToString("N")));

    private SqliteConnection Initialize()
    {
        new DatabaseInitializer(_paths).Initialize();
        return new SqliteConnectionFactory(_paths).OpenConnection();
    }

    private static object? Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void AddInvoice(SqliteConnection connection) => Execute(connection, """
        INSERT INTO Invoices (InvoiceNumber, CustomerNameSnapshot, InvoiceDate)
        VALUES ('INV-001', 'خریدار نمونه', '2026-10-16');
        """);

    [Fact]
    public void Initialize_CreatesDatabaseDirectoriesAndCoreTables()
    {
        using var connection = Initialize();
        Assert.True(File.Exists(_paths.DatabasePath));
        Assert.True(Directory.Exists(_paths.BackupDirectory));
        foreach (var table in new[] { "CompanySettings", "Customers", "Products", "Invoices", "InvoiceItems", "InvoiceStatusHistory", "AuditLogs" })
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$name";
            command.Parameters.AddWithValue("$name", table);
            Assert.Equal(1L, command.ExecuteScalar());
        }
        Assert.Equal(7L, Execute(connection, "PRAGMA user_version"));
        Assert.Equal("ok", Execute(connection, "PRAGMA integrity_check"));
        Assert.Equal(1L, Execute(connection, "PRAGMA foreign_keys"));
    }

    [Fact]
    public void Initialize_IsIdempotentAndPreservesData()
    {
        using var connection = Initialize();
        AddInvoice(connection);
        for (var i = 0; i < 3; i++) new DatabaseInitializer(_paths).Initialize();
        Assert.Equal(1L, Execute(connection, "SELECT count(*) FROM Invoices"));
        Assert.Equal(1L, Execute(connection, "SELECT count(*) FROM CompanySettings"));
        Assert.Equal(1L, Execute(connection, "SELECT count(*) FROM InvoiceStatusHistory"));
    }

    [Fact]
    public void InvoiceNumber_IsUniqueAndImmutable()
    {
        using var connection = Initialize();
        AddInvoice(connection);
        AssertConstraint(() => AddInvoice(connection));
        AssertConstraint(() => Execute(connection, "UPDATE Invoices SET InvoiceNumber='OTHER'"));
    }

    [Fact]
    public void CancelledInvoice_IsRetainedAndNumberCannotBeReused()
    {
        using var connection = Initialize();
        AddInvoice(connection);
        Execute(connection, "UPDATE Invoices SET Status='Issued',IssuedAt='2026-10-16T11:00:00Z'");
        Execute(connection, """
            UPDATE Invoices SET Status='Cancelled', CancelledAt='2026-10-16T12:00:00Z',
                CancellationReason='اشتباه در ثبت', CancelledBy='کاربر آزمایش' WHERE Id=1;
            """);
        Assert.Equal(nameof(InvoiceStatus.Cancelled), Execute(connection, "SELECT Status FROM Invoices WHERE Id=1"));
        Assert.Equal(3L, Execute(connection, "SELECT count(*) FROM InvoiceStatusHistory WHERE InvoiceId=1"));
        AssertConstraint(() => AddInvoice(connection));
        AssertConstraint(() => Execute(connection, "DELETE FROM Invoices WHERE Id=1"));
        AssertConstraint(() => Execute(connection, "UPDATE Invoices SET Status='Draft', CancelledAt=NULL, CancellationReason=NULL, CancelledBy=NULL"));
        Assert.Equal(1L, Execute(connection, "SELECT count(*) FROM Invoices"));
    }

    [Theory]
    [InlineData("UPDATE Invoices SET Status='Unknown'")]
    [InlineData("UPDATE Invoices SET Status='Cancelled'")]
    [InlineData("UPDATE Invoices SET Status='Issued'")]
    [InlineData("UPDATE Invoices SET ReplacesInvoiceId=999")]
    [InlineData("UPDATE Invoices SET ReplacesInvoiceId=Id")]
    [InlineData("UPDATE Invoices SET TotalMinor=10")]
    public void InvalidInvoiceData_IsRejected(string sql)
    {
        using var connection = Initialize();
        AddInvoice(connection);
        AssertConstraint(() => Execute(connection, sql));
    }

    [Fact]
    public void Snapshots_SurviveMasterChangesAndAreLockedAfterIssue()
    {
        using var connection = Initialize();
        Execute(connection, """
            INSERT INTO Customers (Name) VALUES ('Original buyer');
            INSERT INTO Products (Name, Unit, DefaultUnitPriceMinor) VALUES ('Original product', 'عدد', 1200);
            INSERT INTO Invoices (InvoiceNumber, CustomerId, CustomerNameSnapshot, InvoiceDate)
                SELECT 'INV-001', Id, Name, '2026-10-16' FROM Customers WHERE Id=1;
            INSERT INTO InvoiceItems (InvoiceId, LineNumber, ProductId, ProductNameSnapshot, UnitSnapshot,
                QuantityMicros, UnitPriceMinor, SubtotalMinor, TotalMinor)
                SELECT 1, 1, Id, Name, Unit, 1000000, DefaultUnitPriceMinor, 1200, 1200 FROM Products WHERE Id=1;
            UPDATE Invoices SET SubtotalMinor=1200, TotalMinor=1200, Status='Issued', IssuedAt='2026-10-16T12:00:00Z';
            UPDATE Customers SET Name='Changed buyer';
            UPDATE Products SET Name='Changed product', DefaultUnitPriceMinor=9999;
            """);
        Assert.Equal("Original buyer", Execute(connection, "SELECT CustomerNameSnapshot FROM Invoices"));
        Assert.Equal("Original product", Execute(connection, "SELECT ProductNameSnapshot FROM InvoiceItems"));
        Assert.Equal(1200L, Execute(connection, "SELECT UnitPriceMinor FROM InvoiceItems"));
        AssertConstraint(() => Execute(connection, "UPDATE Invoices SET CustomerNameSnapshot='Tampered'"));
        AssertConstraint(() => Execute(connection, "UPDATE InvoiceItems SET UnitPriceMinor=9999"));
        AssertConstraint(() => Execute(connection, "DELETE FROM InvoiceItems"));
        AssertConstraint(() => Execute(connection, "DELETE FROM Customers"));
        AssertConstraint(() => Execute(connection, "DELETE FROM Products"));
    }

    [Fact]
    public void NewerSchema_IsRejectedWithoutChangingVersion()
    {
        using var connection = Initialize();
        Execute(connection, "PRAGMA user_version=8");
        Assert.Throws<InvalidOperationException>(() => new DatabaseInitializer(_paths).Initialize());
        Assert.Equal(8L, Execute(connection, "PRAGMA user_version"));
    }

    [Fact]
    public void FailedMigration_RollsBackAndCanBeRetried()
    {
        _paths.EnsureDirectories();
        using var connection = new SqliteConnectionFactory(_paths).OpenConnection();
        Execute(connection, "CREATE TABLE Customers (Id INTEGER PRIMARY KEY)");
        Assert.Throws<SqliteException>(() => new DatabaseInitializer(_paths).Initialize());
        Assert.Equal(0L, Execute(connection, "PRAGMA user_version"));
        Assert.Equal(0L, Execute(connection, "SELECT count(*) FROM sqlite_master WHERE name='CompanySettings'"));
        Execute(connection, "DROP TABLE Customers");
        new DatabaseInitializer(_paths).Initialize();
        Assert.Equal(7L, Execute(connection, "PRAGMA user_version"));
    }

    [Fact]
    public void HistoryAndAudit_AreAppendOnly()
    {
        using var connection = Initialize();
        AddInvoice(connection);
        Execute(connection, "INSERT INTO AuditLogs (EntityType, EntityId, Action) VALUES ('Invoice', '1', 'Test')");
        AssertConstraint(() => Execute(connection, "DELETE FROM InvoiceStatusHistory"));
        AssertConstraint(() => Execute(connection, "UPDATE InvoiceStatusHistory SET Reason='changed'"));
        AssertConstraint(() => Execute(connection, "DELETE FROM AuditLogs"));
        AssertConstraint(() => Execute(connection, "UPDATE AuditLogs SET Action='changed'"));
    }

    private static void AssertConstraint(Action action) => Assert.Equal(19, Assert.Throws<SqliteException>(action).SqliteErrorCode);

    public void Dispose()
    {
        if (Directory.Exists(_paths.RootDirectory)) Directory.Delete(_paths.RootDirectory, recursive: true);
    }
}
