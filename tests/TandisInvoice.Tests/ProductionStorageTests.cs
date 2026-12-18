using System.IO;
using System.Security.Cryptography;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class ProductionStorageTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "TandisInvoice.ProductionTests", Guid.NewGuid().ToString("N"));
    private string LocalData => Path.Combine(root, "LocalData");
    private ApplicationPaths Production() => ApplicationPaths.ForProduction(LocalData, Path.Combine(root, "Install"));
    private static void Initialize(ApplicationPaths paths)=>new ProductionSetup().Initialize(paths,new(true,true));
    private static object? Sql(ApplicationPaths paths, string sql)
    {
        using var db = new SqliteConnectionFactory(paths).OpenConnection();
        using var command = db.CreateCommand(); command.CommandText = sql;
        return command.ExecuteScalar();
    }
    private static byte[] Hash(string path) => SHA256.HashData(File.ReadAllBytes(path));

    [Fact]
    public void FreshProductionIsEmptyOutsideInstallAndCannotUsePilotInitialization()
    {
        var paths = Production();
        Assert.Equal(Path.Combine(LocalData, "TandisInvoice", "Production", "Data", "company.db"), paths.DatabasePath);
        Assert.Throws<InvalidOperationException>(() => new DatabaseInitializer(paths, pilot: true).Initialize());
        Assert.False(Directory.Exists(paths.RootDirectory));
        Initialize(paths);
        foreach (var table in new[] { "Customers", "Products", "Invoices", "InvoiceItems", "ExcelConnection", "ExcelSyncJobs" })
            Assert.Equal(0L, Sql(paths, "SELECT count(*) FROM " + table));
        Assert.Equal("", Sql(paths, "SELECT CompanyName FROM CompanySettings"));
        Assert.False(DeploymentPolicy.IsUnconfigured(new(paths)));
        Assert.True(Directory.Exists(paths.BackupDirectory));
    }

    [Fact]
    public void RestartPreservesIssuedSnapshotsCounterIdentityAndBytes()
    {
        var paths = Production(); Initialize(paths);
        Sql(paths, """
            UPDATE CompanySettings SET CompanyName='Synthetic',NextInvoiceNumber=4501;
            INSERT INTO Invoices(InvoiceNumber,CustomerNameSnapshot,InvoiceDate,Status,IssuedAt)
            VALUES('4500','Historical synthetic buyer','2026-11-06','Issued','2026-11-06T00:00:00Z');
            """);
        var before = Hash(paths.DatabasePath);
        var id = Sql(paths, "SELECT DatabaseId FROM DeploymentState");
        var restarted = Production(); new DatabaseInitializer(restarted).Initialize();
        Assert.Equal(before, Hash(paths.DatabasePath));
        Assert.Equal(id, Sql(restarted, "SELECT DatabaseId FROM DeploymentState"));
        Assert.Equal(4501L, Sql(restarted, "SELECT NextInvoiceNumber FROM CompanySettings"));
        Assert.Equal("Historical synthetic buyer", Sql(restarted, "SELECT CustomerNameSnapshot FROM Invoices WHERE InvoiceNumber='4500'"));
    }

    [Fact]
    public void SeparateTestDataIsNeverImportedOrChanged()
    {
        var test = new ApplicationPaths(Path.Combine(root, "SyntheticProject", "TestOutput", "Pilot"));
        new DatabaseInitializer(test, pilot: true).Initialize();
        Sql(test, "INSERT INTO Customers(Name) VALUES('TEST only')");
        var before = Hash(test.DatabasePath);
        var production = Production(); Initialize(production);
        Assert.Equal(0L, Sql(production, "SELECT count(*) FROM Customers"));
        Assert.NotEqual(Sql(test, "SELECT DatabaseId FROM DeploymentState"), Sql(production, "SELECT DatabaseId FROM DeploymentState"));
        Assert.Equal(before, Hash(test.DatabasePath));
    }

    [Theory]
    [InlineData("pilot")]
    [InlineData("older")]
    [InlineData("invalid")]
    public void UnexpectedExistingProductionIsRejectedWithoutChangingBytes(string kind)
    {
        var production = Production();
        if (kind == "invalid")
        {
            production.EnsureDirectories(); File.WriteAllText(production.DatabasePath, "Synthetic non-database data");
        }
        else
        {
            var explicitPaths = new ApplicationPaths(production.RootDirectory);
            new DatabaseInitializer(explicitPaths, pilot: kind == "pilot").Initialize();
            if (kind == "older") Sql(explicitPaths, "PRAGMA user_version=6");
        }
        var before = Hash(production.DatabasePath);
        Assert.ThrowsAny<Exception>(() => new DatabaseInitializer(production).Initialize());
        Assert.Equal(before, Hash(production.DatabasePath));
    }

    [Fact]
    public void LegacyDatabaseStopsParallelProductionCreationWithoutOpeningLegacy()
    {
        var legacy = new ApplicationPaths(Path.Combine(LocalData, "TandisInvoice"));
        new DatabaseInitializer(legacy).Initialize();
        var before = Hash(legacy.DatabasePath);
        Assert.Throws<DataValidationException>(() => Production());
        Assert.Equal(before, Hash(legacy.DatabasePath));
        Assert.False(Directory.Exists(Path.Combine(legacy.RootDirectory, "Production")));
    }

    [Fact]
    public void InstallAndNetworkPathsAreRejectedBeforeCreatingData()
    {
        Assert.Throws<DataValidationException>(() => ApplicationPaths.ForProduction(LocalData, root));
        Assert.Throws<DataValidationException>(() => ApplicationPaths.ForProduction(@"\\server\share", Path.Combine(root, "Install")));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void OrphanedRecoveryFilesPreventFreshDatabaseCreation()
    {
        var paths = Production(); paths.EnsureDirectories();
        var journal = paths.DatabasePath + "-wal";
        File.WriteAllText(journal, "Synthetic recovery artifact");
        var before = Hash(journal);
        Assert.Throws<InvalidOperationException>(() => new DatabaseInitializer(paths).Initialize());
        Assert.False(File.Exists(paths.DatabasePath));
        Assert.Equal(before, Hash(journal));
    }

    [Fact]
    public void ProductionOnlineBackupAndIsolatedRestorePreserveSource()
    {
        var paths = Production(); Initialize(paths);
        Sql(paths, "INSERT INTO Customers(Name) VALUES('Synthetic backup customer')");
        var service = new BackupRecoveryService(new(paths));
        var backup = service.Create(); service.Verify(backup.Directory);
        var before = Hash(paths.DatabasePath);
        var restored = service.RestoreIsolated(backup.Directory);
        var review = RestoreReview.OpenPaths(restored.RootDirectory);
        Assert.NotEqual(paths.RootDirectory, review.RootDirectory);
        Assert.True(DeploymentPolicy.IsRestricted(new(review)));
        Assert.Equal(1L, Sql(review, "SELECT count(*) FROM Customers"));
        Assert.Equal(before, Hash(paths.DatabasePath));
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
