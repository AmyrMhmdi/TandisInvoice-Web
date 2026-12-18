using System.IO;
using Microsoft.Data.Sqlite;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

internal sealed class TestDatabase : IDisposable
{
    private readonly string _testRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "TandisInvoice.Tests")) + Path.DirectorySeparatorChar;
    public ApplicationPaths Paths { get; }
    public SqliteMasterDataStore Store { get; }
    public TestDatabase(int schemaVersion = 7)
    {
        Paths = new ApplicationPaths(Path.Combine(_testRoot, Guid.NewGuid().ToString("N")));
        if (schemaVersion == 7) new DatabaseInitializer(Paths,pilot:true).Initialize();
        else
        {
            Paths.EnsureDirectories();
            using var connection = new SqliteConnectionFactory(Paths).OpenConnection();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = InitialSchema.Sql;
            command.ExecuteNonQuery();
            if (schemaVersion >= 2) UnitsMigration.Apply(connection, transaction);
            if (schemaVersion >= 3) InvoiceMigration.Apply(connection, transaction);
            if (schemaVersion >= 4) ProposedNumberMigration.Apply(connection, transaction);
            if (schemaVersion >= 5) CancellationMigration.Apply(connection, transaction);
            if (schemaVersion >= 6) ExcelSyncMigration.Apply(connection, transaction);
            command.CommandText = $"PRAGMA user_version={schemaVersion}";
            command.ExecuteNonQuery(); transaction.Commit();
        }
        Store = new SqliteMasterDataStore(new SqliteConnectionFactory(Paths));
    }
    public object? Scalar(string sql)
    {
        using var connection = new SqliteConnectionFactory(Paths).OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
    public void Dispose()
    {
        var target = Path.GetFullPath(Paths.RootDirectory);
        if (!target.StartsWith(_testRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe test cleanup path.");
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
    }
}
