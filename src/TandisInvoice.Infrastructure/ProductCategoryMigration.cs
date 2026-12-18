using Microsoft.Data.Sqlite;

namespace TandisInvoice.Infrastructure;

// Additive, independently versioned catalogue extension; invoice/schema-7 contracts stay intact.
internal static class ProductCategoryMigration
{
    internal static bool HasSchema(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='ProductCategorySchema'";
        if (Convert.ToInt64(command.ExecuteScalar()) == 0) return false;
        command.CommandText = "SELECT Version FROM ProductCategorySchema WHERE Id=1";
        if (Convert.ToInt64(command.ExecuteScalar()) != 1)
            throw new InvalidOperationException("Unsupported product category schema.");
        return true;
    }

    internal static void Apply(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (HasSchema(connection, transaction)) return;
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        // ALTER's default classifies every existing row without changing IDs, timestamps or snapshots.
        command.CommandText = """
            ALTER TABLE Products ADD COLUMN Category TEXT NOT NULL DEFAULT 'قطعات بتنی'
                CHECK(Category IN ('قطعات بتنی','کالای موقت'));
            CREATE TABLE ProductCategorySchema(Id INTEGER PRIMARY KEY CHECK(Id=1),Version INTEGER NOT NULL CHECK(Version=1)) STRICT;
            INSERT INTO ProductCategorySchema VALUES(1,1);
            """;
        command.ExecuteNonQuery();
    }
}
